using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Karvon.Documents;

/// <summary>
/// What Karvon looks at in a call that runs an engine's commands, before the engine gets it. The engines leave out a
/// parameter they do not know, act on what is selected instead (or delete what was to be replaced), and answer that it
/// is done: clearing {cells: "A1"} cleared the selected cell. Here such a call is refused, with the command's own
/// parameters, and nothing of it runs.
/// </summary>
static class DocumentCommands
{
    /// <summary>The parameters a command takes though its description does not say so ("*": every command of the kind).</summary>
    static readonly Dictionary<string, HashSet<string>> Undescribed = new()
    {
        ["excel *"] = ["sheet"],
        ["excel data.sortAscending"] = ["header"],
        ["excel data.sortDescending"] = ["header"],
        ["excel edit.pasteSpecial"] = ["at"],
        ["slides animation.set"] = ["duration"],
        ["slides design.headerFooter"] = ["dateFormat"],
        ["slides edit.delete"] = ["id"],
        ["slides insert.chart"] = ["title"],
        ["slides insert.table"] = ["data"],
        ["slides shape.insert"] = ["flip"],
    };

    /// <summary>
    /// Excel's buttons that take their style away from cells that have it. A call that names the cells and not whether
    /// it goes on or off asks for the style: bolding a heading that was bold took its bold away.
    /// </summary>
    static readonly HashSet<string> Styles =
    [
        "home.bold", "home.italic", "home.underline", "home.doubleUnderline", "home.strikethrough", "home.superscript", "home.subscript",
        "home.alignLeft", "home.alignCenter", "home.alignRight", "home.justify", "home.wrapText", "home.shrinkToFit", "home.lockCell",
    ];

    /// <summary>The engine's list of its commands, each with its parameters as it describes them.</summary>
    public static Dictionary<string, string> Read(string listed)
    {
        var commands = new Dictionary<string, string>();
        JsonNode? json;
        try
        {
            json = JsonNode.Parse(listed);
        }
        catch (JsonException)
        {
            return commands;
        }
        foreach (var command in (json as JsonArray ?? (json as JsonObject)?["commands"] as JsonArray ?? []).OfType<JsonObject>())
            if (Text(command["id"]) is { } id && Text(command["params"]) is { } described)
                commands[id] = described;
        return commands;
    }

    static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    /// <summary>Whether a tool of the engine runs its commands: one, or several in turn.</summary>
    public static bool Runs(DocumentKind kind, string tool) => kind.Commands is { } commands && (tool == commands.Tool || tool == "batch");

    /// <summary>
    /// Why the commands of a call are not to run; null when they may. What can mean one thing only is set right in
    /// <paramref name="arguments"/> instead: a range given as a list of ranges, a row as a number, a style for named cells.
    /// </summary>
    public static string? Problem(DocumentKind kind, string tool, JsonObject arguments, IReadOnlyDictionary<string, string> commands)
    {
        if (tool != "batch")
            return ProblemOf(kind, arguments, commands);
        var list = (arguments["commands"] as JsonArray ?? []).ToList();
        for (var i = 0; i < list.Count; i++)
            if (list[i] is JsonObject one && ProblemOf(kind, one, commands) is { } problem)
                return $"Command {i + 1} of {list.Count}: {problem} None of them ran.";
        return null;
    }

    static string? ProblemOf(DocumentKind kind, JsonObject call, IReadOnlyDictionary<string, string> commands)
    {
        if (Text(call["command"]) is not { } command || !commands.TryGetValue(command, out var described) || call["params"] is not JsonObject given)
            return null;
        var all = Described(command, commands, []);
        foreach (var (name, _) in given.ToList())
            if (!Takes(kind, command, all, name))
                return $"{command} takes no '{name}', and without it would act on what is selected: nothing was done. Its params: {described}."
                    + (kind == DocumentKind.Slides && name is "id" or "ids" ? " It works on the selected shapes: select them first (the select tool), then call it without the ids." : "");
        // Replacing with nothing given deletes every match.
        if (kind == DocumentKind.Word && command is "edit.replaceAll" or "edit.replace" && Text(given["text"]) is not null && Text(given["with"]) is null)
            return $"{command} needs 'with', the text to put in (\"\" to delete what is found): nothing was done. Its params: {described}.";
        if (kind != DocumentKind.Excel)
            return null;
        var problem = Places(command, all, given);
        if (problem is null && Styles.Contains(command) && !given.ContainsKey("on") && (given["range"] ?? given["cell"]) is not null)
            given["on"] = true;
        return problem;
    }

    /// <summary>A command's description with those of the commands it refers to ("…options of edit.find").</summary>
    static string Described(string command, IReadOnlyDictionary<string, string> commands, HashSet<string> seen)
    {
        seen.Add(command);
        var text = commands[command];
        foreach (Match other in Regex.Matches(text, @"\b[a-z][A-Za-z]*\.[a-zA-Z]+\b"))
            if (!seen.Contains(other.Value) && commands.ContainsKey(other.Value))
                text += " " + Described(other.Value, commands, seen);
        return text;
    }

    static bool Says(string described, string name) => Regex.IsMatch(described, $@"(?<!\w){Regex.Escape(name)}(?!\w)");

    static bool Takes(DocumentKind kind, string command, string described, string name) =>
        Says(described, name)
        || kind == DocumentKind.Excel && name == "on" && Styles.Contains(command)
        || Undescribed.GetValueOrDefault($"{kind.Id} *")?.Contains(name) == true
        || Undescribed.GetValueOrDefault($"{kind.Id} {command}")?.Contains(name) == true
        // GridCraft takes a cell for a range; WordCraft's switches a value ("{}" is what they say); DeckCraft an id for ids.
        || kind == DocumentKind.Excel && name == "cell" && Says(described, "range")
        || kind == DocumentKind.Word && name == "value" && described.Trim() == "{}"
        || kind == DocumentKind.Slides && name == "id" && Says(described, "ids");

    /// <summary>GridCraft's ranges, rows and columns are text: another kind of value it leaves out, and takes the selection.</summary>
    static string? Places(string command, string described, JsonObject given)
    {
        foreach (var name in new[] { "range", "cell", "rows", "cols" })
        {
            if (!given.TryGetPropertyValue(name, out var value) || value is null || Text(value) is not null)
                continue;
            // A PivotTable's rows are a list of its fields.
            if (name is "rows" or "cols" && Regex.IsMatch(described, $@"(?<!\w){name}\??\s*:\s*\["))
                continue;
            if (value is JsonArray list && list.Count > 0 && list.All(v => Text(v) is not null))
                given[name] = string.Join(',', list.Select(v => Text(v)));
            else if (name is "rows" or "cols" && value is JsonValue number && number.GetValueKind() == JsonValueKind.Number)
                given[name] = number.ToJsonString();
            else
                return $"{command}'s '{name}' is text (\"A1:B2\", \"A1:B2,D4\"; rows \"3:5\", columns \"B:C\"), not {value.ToJsonString()}: nothing was done.";
        }
        return null;
    }
}
