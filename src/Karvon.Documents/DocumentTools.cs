using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Karvon.Claude;
using static Karvon.Claude.Tools.ToolInput;

namespace Karvon.Documents;

/// <summary>
/// Claude Code's tools for documents: a PDF, Word, Excel or PowerPoint file opened in Karvon's document engines (in its
/// own process), their tools called on it in memory, saved where the user says yes to. A few tools with the engines' own
/// behind them, their arguments asked for when needed: fewer tokens than scripts that read and write the files.
/// </summary>
public static class DocumentClaudeTools
{
    public static IEnumerable<IClaudeTool> Create(DocumentSessions sessions, Func<string?> workspace) =>
    [
        new DocumentOpenTool(sessions, workspace), new DocumentToolsTool(sessions, workspace), new DocumentCallTool(sessions, workspace),
        new DocumentSaveTool(sessions, workspace), new DocumentCloseTool(sessions, workspace), new DocumentConvertTool(sessions, workspace),
    ];

    /// <summary>The engine's tools, each on its line: its name, title and whether it changes the document.</summary>
    internal static string ToolList(OpenDocument document) =>
        string.Join("\n", document.Tools.Where(t => !document.Kind.Hidden.Contains(t.Name))
            .Select(t => $"- {t.Name}: {(t.Title.Length > 0 ? t.Title : OneLine(t.Description, 60))}{(t.ReadOnly ? " (reads)" : "")}"));
}

abstract class DocumentTool(DocumentSessions sessions, Func<string?> workspace) : IClaudeTool
{
    protected DocumentSessions Sessions => sessions;

    public abstract string Name { get; }

    public abstract string Description { get; }

    public abstract JsonObject InputSchema { get; }

    public abstract ClaudeToolPlan Plan(JsonElement input);

    public virtual string? Target(JsonElement input) => null;

    public virtual string? Refusal(JsonElement input) => null;

    public async Task<ClaudeToolOutput> CallAsync(JsonElement input, CancellationToken cancellationToken)
    {
        try
        {
            return await RunAsync(input, cancellationToken);
        }
        catch (InvalidOperationException ex)
        {
            return ClaudeToolOutput.Error(ex.Message);
        }
    }

    protected abstract Task<ClaudeToolOutput> RunAsync(JsonElement input, CancellationToken cancellationToken);

    /// <summary>A path Claude gives: ~ the home folder, relative to the solution's folder.</summary>
    protected string FullPath(string path) =>
        Path.GetFullPath(path.StartsWith('~') ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + path[1..] : path,
            workspace() ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    protected static int? Id(JsonElement input)
    {
        if (!input.TryGetProperty("document", out var d))
            return null;
        if (d.ValueKind == JsonValueKind.Number && d.TryGetInt32(out var n))
            return n;
        return d.ValueKind == JsonValueKind.String && int.TryParse(d.GetString(), out var s) ? s : null;
    }

    protected OpenDocument? DocumentOf(JsonElement input) => Id(input) is { } id ? sessions.Find(id) : null;

    protected OpenDocument Document(JsonElement input) =>
        DocumentOf(input) ?? throw new InvalidOperationException(Id(input) is { } id
            ? $"No document {id} is open (open documents: {Opened()}). Open it with document_open."
            : "'document' is required: the id document_open gave.");

    string Opened() => sessions.Open is { Count: > 0 } open ? string.Join(", ", open.Select(d => $"{d.Id} {d.Title}")) : "none";

    /// <summary>The characters of a text Claude gets at most from one call: a workbook read whole is millions.</summary>
    protected const int MaxText = 100_000;

    protected static string Cut(string text, string more) =>
        text.Length > MaxText ? text[..MaxText] + $"\n… ({text.Length - MaxText} more characters: {more})" : text;

    protected static JsonObject DocumentProperty => new() { ["type"] = "integer", ["description"] = "The document's id from document_open." };

    /// <summary>What the engine said, as Claude gets it: its text, its pictures.</summary>
    protected static ClaudeToolOutput Output(EngineResult result, string? before = null) =>
        new((before is null ? "" : before + "\n") + (result.Text.Length > 0 ? result.Text : result.IsError ? "The engine failed." : "Done."), result.IsError)
        {
            Images = [.. result.Images.Select(data => new ClaudeToolImage("image/png", data))],
        };
}

/// <summary><c>document_open</c>: a file opened in its engine (or a new document), in memory.</summary>
sealed class DocumentOpenTool(DocumentSessions sessions, Func<string?> workspace) : DocumentTool(sessions, workspace)
{
    public override string Name => "document_open";

    public override string Description =>
        "Opens a PDF, Word (.docx, .doc, .odt, .rtf), Excel (.xlsx, .xls, .ods, .csv) or PowerPoint (.pptx) file in Karvon's document "
        + "engines, or starts a new Word, Excel or PowerPoint document. Use these document tools instead of scripts (python-docx, "
        + "openpyxl, python-pptx, pypdf) to read or change such files. Returns the document's id and its engine's tools, which "
        + "document_call runs on it in memory; nothing is written until document_save.";

    public override JsonObject InputSchema => Schema("""
        {"type":"object","properties":{
          "path":{"type":"string","description":"The file to open; relative to the solution's folder."},
          "kind":{"type":"string","enum":["word","excel","powerpoint"],"description":"For a new document (no path): its kind."},
          "template":{"type":"string","description":"For a new document: Word's template (blank, letter, resume, report), Excel's sample (budget, sales, grades) or PowerPoint's theme."}}}
        """);

    public override ClaudeToolPlan Plan(JsonElement input) =>
        new(ToolAccess.Read, "Open document", Str(input, "path") is { Length: > 0 } path ? FullPath(path) : $"a new {Str(input, "kind")} document", "");

    public override string? Target(JsonElement input) => Str(input, "path") is { Length: > 0 } path ? FullPath(path) : null;

    protected override async Task<ClaudeToolOutput> RunAsync(JsonElement input, CancellationToken cancellationToken)
    {
        string? path = null;
        DocumentKind kind;
        JsonObject? arguments = null;
        if (Str(input, "path") is { Length: > 0 } given)
        {
            path = FullPath(given);
            kind = DocumentKind.Of(path) ?? throw new InvalidOperationException(
                $"{Path.GetFileName(path)} is no document Karvon opens: it opens {string.Join(", ", DocumentKind.All.SelectMany(k => k.Extensions))}.");
            if (!File.Exists(path))
                throw new InvalidOperationException($"{path} does not exist. For a new document give its kind (word, excel, powerpoint) and no path.");
        }
        else
        {
            kind = DocumentKind.Named(Str(input, "kind")) is { NewTool: not null } named ? named
                : throw new InvalidOperationException("Give the file's path, or for a new document its kind: word, excel or powerpoint.");
            if (Str(input, "template") is { Length: > 0 } template && kind.NewArgument is { } argument)
                arguments = new JsonObject { [argument] = template };
        }
        // Another of its kind is open: its tools were listed then.
        var like = Sessions.Open.FirstOrDefault(d => d.Kind == kind);
        var (document, opened) = await Sessions.OpenAsync(kind, path, arguments, cancellationToken);
        var text = new StringBuilder($"Document {document.Id}: {path ?? $"a new {kind.Name} document"} ({kind.Name}).\n");
        if (opened.Text.Length > 0 && opened.Text != "Done.")
            text.Append(opened.Text).Append('\n');
        text.Append(like is null ? $"Its tools (document_call; document_tools gives one's arguments):\n{DocumentClaudeTools.ToolList(document)}"
            : $"Its tools are those of document {like.Id} (document_tools lists them).");
        return new ClaudeToolOutput(text.ToString());
    }
}

/// <summary><c>document_tools</c>: the engine's tools for a document, or one's description and arguments.</summary>
sealed class DocumentToolsTool(DocumentSessions sessions, Func<string?> workspace) : DocumentTool(sessions, workspace)
{
    public override string Name => "document_tools";

    public override string Description =>
        "The tools of an open document's engine, or with 'tool' that tool's description and arguments (its JSON Schema), to call with document_call.";

    public override JsonObject InputSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["document"] = DocumentProperty,
            ["tool"] = new JsonObject { ["type"] = "string", ["description"] = "A tool's name, for its description and arguments." },
        },
        ["required"] = new JsonArray("document"),
    };

    public override ClaudeToolPlan Plan(JsonElement input) =>
        new(ToolAccess.Read, "Document tools", DocumentOf(input) is { } document ? $"{document.Title}{(Str(input, "tool") is { } tool ? ": " + tool : "")}" : null, "");

    protected override Task<ClaudeToolOutput> RunAsync(JsonElement input, CancellationToken cancellationToken)
    {
        var document = Document(input);
        if (Str(input, "tool") is not { Length: > 0 } name)
            return Task.FromResult(new ClaudeToolOutput($"{document.Title} ({document.Kind.Name}):\n{DocumentClaudeTools.ToolList(document)}"));
        var tool = document.Tools.FirstOrDefault(t => t.Name == name && !document.Kind.Hidden.Contains(t.Name))
            ?? throw new InvalidOperationException($"The {document.Kind.Name} engine has no tool {name} here. Its tools:\n{DocumentClaudeTools.ToolList(document)}");
        var schema = tool.InputSchema.DeepClone().AsObject();
        // The document's own id goes in by itself.
        if (document.EngineDocument is not null && schema["properties"] is JsonObject properties)
        {
            properties.Remove("doc");
            if (schema["required"] is JsonArray required && required.FirstOrDefault(r => r?.GetValue<string>() == "doc") is { } doc)
                required.Remove(doc);
        }
        return Task.FromResult(new ClaudeToolOutput($"{tool.Name}: {tool.Description}{(tool.ReadOnly ? " (reads only)" : "")}\nArguments: {schema.ToJsonString()}"));
    }
}

/// <summary><c>document_call</c>: one of the engine's tools on an open document, in memory.</summary>
sealed class DocumentCallTool(DocumentSessions sessions, Func<string?> workspace) : DocumentTool(sessions, workspace)
{
    /// <summary>The arguments that name a file (one a tool writes, or reads into the document), at any depth.</summary>
    static readonly HashSet<string> FileArguments = ["path", "out", "out_dir", "output", "file", "folder", "dir"];

    public override string Name => "document_call";

    public override string Description =>
        "Runs one of an open document's engine tools on it (document_open lists them; document_tools gives one's arguments), e.g. "
        + "Word's get_text, inspect_document or execute {command, params}; Excel's read_range or write_range; PowerPoint's inspect_slide "
        + "or add_slide; PDF's text_extract or page_render. Changes stay in memory until document_save. A tool that draws a page "
        + "returns the picture. list_commands with a filter finds an engine's commands; a parameter a command does not have is refused.";

    public override JsonObject InputSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["document"] = DocumentProperty,
            ["tool"] = new JsonObject { ["type"] = "string", ["description"] = "The engine's tool." },
            ["arguments"] = new JsonObject { ["type"] = "object", ["description"] = "Its arguments, as document_tools gives them." },
        },
        ["required"] = new JsonArray("document", "tool"),
    };

    /// <summary>
    /// The files a call of a tool that changes things names (a picture it writes or puts in, the pages it takes out, a
    /// command's file): Karvon cannot tell which it writes, so it asks. None for a tool that only reads.
    /// </summary>
    List<string> Files(JsonElement input, EngineTool? tool)
    {
        List<string> files = [];
        if (tool is { ReadOnly: true } || !input.TryGetProperty("arguments", out var arguments))
            return files;
        void Walk(JsonElement e, int depth)
        {
            if (depth > 8)
                return;
            if (e.ValueKind == JsonValueKind.Object)
                foreach (var p in e.EnumerateObject())
                {
                    if (FileArguments.Contains(p.Name) && p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() is { Length: > 0 } file)
                        files.Add(FullPath(file));
                    else
                        Walk(p.Value, depth + 1);
                }
            else if (e.ValueKind == JsonValueKind.Array)
                foreach (var item in e.EnumerateArray())
                    Walk(item, depth + 1);
        }
        Walk(arguments, 0);
        return files;
    }

    public override ClaudeToolPlan Plan(JsonElement input)
    {
        var document = DocumentOf(input);
        var name = Str(input, "tool") ?? "";
        var tool = document?.Tools.FirstOrDefault(t => t.Name == name);
        var subject = document is null ? name : $"{document.Title}: {name}";
        var code = input.TryGetProperty("arguments", out var a) && a.ValueKind == JsonValueKind.Object ? a.GetRawText() : null;
        if (Files(input, tool) is [var file, ..] files)
            return new(ToolAccess.Write, "Document", $"{subject} → {file}", $"Allow Claude's {name} on {document?.Title} to use {Path.GetFileName(file)}?")
            {
                Code = code,
                Warning = $"It may write {string.Join(", ", files)}" + (files.Any(File.Exists) ? ", which exists." : "."),
            };
        // A change of the document in memory: nothing on disk until document_save, which asks.
        return new(tool is { ReadOnly: true } ? ToolAccess.Read : ToolAccess.Run, "Document", subject, "") { Code = code };
    }

    public override string? Target(JsonElement input) => DocumentOf(input)?.Path;

    public override string? Refusal(JsonElement input)
    {
        if (DocumentOf(input) is not { } document || Str(input, "tool") is not { } tool)
            return null;
        // PdfCraft's tool_call runs another of its tools by name.
        if (tool == "tool_call" && input.TryGetProperty("arguments", out var a) && a.ValueKind == JsonValueKind.Object && Str(a, "name") is { } inner)
            tool = inner;
        return document.Kind.Hidden.Contains(tool)
            ? $"{tool} is not called directly: document_open opens a file, document_save saves it (as another format too, by its extension)."
            : null;
    }

    protected override async Task<ClaudeToolOutput> RunAsync(JsonElement input, CancellationToken cancellationToken)
    {
        var document = Document(input);
        var tool = Str(input, "tool") is { Length: > 0 } name ? name : throw new InvalidOperationException("'tool' is required: one of the document's engine tools.");
        var arguments = input.TryGetProperty("arguments", out var a) && a.ValueKind == JsonValueKind.Object ? JsonNode.Parse(a.GetRawText())!.AsObject() : new JsonObject();
        Absolute(arguments, 0);
        if (document.Tools.All(t => t.Name != tool))
            throw new InvalidOperationException($"The {document.Kind.Name} engine has no tool {tool}. Its tools:\n{DocumentClaudeTools.ToolList(document)}");
        var result = await Sessions.CallCheckedAsync(document, tool, arguments, cancellationToken);
        return Output(result with { Text = Cut(result.Text, document.Kind == DocumentKind.Excel ? "read a smaller range, such as \"A1:T200\""
            : "ask for less, or document_convert the saved file to text with 'pages' or an 'output' file") });
    }

    /// <summary>The files the arguments name, made full (relative to the solution's folder, as Claude's are), as the plan asked about them.</summary>
    void Absolute(JsonNode? node, int depth)
    {
        if (depth > 8)
            return;
        if (node is JsonObject o)
            foreach (var (key, value) in o.ToList())
            {
                if (FileArguments.Contains(key) && value is JsonValue v && v.TryGetValue<string>(out var file) && file.Length > 0)
                    o[key] = FullPath(file);
                else
                    Absolute(value, depth + 1);
            }
        else if (node is JsonArray a)
            foreach (var item in a)
                Absolute(item, depth + 1);
    }
}

/// <summary><c>document_save</c>: an open document written to its file, or to another (its format by the extension).</summary>
sealed class DocumentSaveTool(DocumentSessions sessions, Func<string?> workspace) : DocumentTool(sessions, workspace)
{
    public override string Name => "document_save";

    public override string Description =>
        "Saves an open document: to the file it was opened from, or to 'path', whose extension gives the format (Word: .docx, .pdf, "
        + ".odt, .rtf, .html, .md, .txt; Excel: .xlsx, .csv; PowerPoint: .pptx, .pdf; PDF: .pdf; an Excel PDF: document_convert the saved "
        + "file). The user is asked first. A file that changed on disk since it was opened is not written over unless 'overwrite' says so.";

    public override JsonObject InputSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["document"] = DocumentProperty,
            ["path"] = new JsonObject { ["type"] = "string", ["description"] = "Where to save it; relative to the solution's folder. Default: the file it was opened from." },
            ["overwrite"] = new JsonObject { ["type"] = "boolean", ["description"] = "Write over what another program (or another open document) changed in the file since it was opened. Default false." },
        },
        ["required"] = new JsonArray("document"),
    };

    string? PathOf(JsonElement input) => Str(input, "path") is { Length: > 0 } path ? FullPath(path) : DocumentOf(input)?.Path;

    /// <summary>A save that would write over what something else wrote in the document's file since it was opened.</summary>
    public override string? Refusal(JsonElement input) =>
        DocumentOf(input) is { ChangedOutside: true } document && string.Equals(PathOf(input), document.Path, Karvon.Services.FilePaths.Comparison) && !Bool(input, "overwrite")
            ? $"{Path.GetFileName(document.Path)} changed on disk since document {document.Id} was opened from it (another program, or another document "
                + "open here, wrote it): saving would lose that. Open it again and make your changes there, save to another path, or, if the user "
                + "wants this version kept, call it again with overwrite: true."
            : null;

    public override ClaudeToolPlan Plan(JsonElement input)
    {
        var path = PathOf(input);
        var document = DocumentOf(input);
        return new(ToolAccess.Write, "Save document", path, path is null ? "" : document?.Path == path
            ? $"Allow Claude to save its changes to {Path.GetFileName(path)}?"
            : $"Allow Claude to write {Path.GetFileName(path)} ({document?.Title})?")
        {
            Warning = path is null || !File.Exists(path) ? null
                : document?.Path != path ? $"{path} exists: it is written over."
                : document.ChangedOutside ? $"{path} changed since it was opened: those changes are written over." : null,
        };
    }

    public override string? Target(JsonElement input) => PathOf(input);

    protected override async Task<ClaudeToolOutput> RunAsync(JsonElement input, CancellationToken cancellationToken)
    {
        var document = Document(input);
        var path = PathOf(input) ?? throw new InvalidOperationException($"{document.Title} has no file yet: give the path to save it to.");
        if (!document.Kind.Saves.Contains(Path.GetExtension(path).ToLowerInvariant()))
            throw new InvalidOperationException($"The {document.Kind.Name} engine saves {string.Join(", ", document.Kind.Saves)}, not {Path.GetExtension(path)}."
                + (document.Kind == DocumentKind.Excel && Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase)
                    ? " Save it as .xlsx, then document_convert that file to \"pdf\"." : ""));
        // Changed while the user was asked.
        if (Refusal(input) is { } changed)
            throw new InvalidOperationException(changed);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var saved = await Sessions.SaveAsync(document, path, cancellationToken);
        // What there is to say of it (the engine's own answer is where it wrote it).
        return saved.IsError ? Output(saved) : new ClaudeToolOutput($"Saved {path}." + (saved.Text.StartsWith("It is in ", StringComparison.Ordinal) ? "\n" + saved.Text : "")
            + (await PicturesOf(document, path, cancellationToken) is { } lost ? "\n" + lost : ""));
    }

    /// <summary>The pictures of a Word document saved as Markdown: WordCraft names files it does not write (<c>image.png</c>).</summary>
    static async Task<string?> PicturesOf(OpenDocument document, string path, CancellationToken cancellationToken)
    {
        if (document.Kind != DocumentKind.Word || !Path.GetExtension(path).Equals(".md", StringComparison.OrdinalIgnoreCase))
            return null;
        var pictures = Regex.Count(await File.ReadAllTextAsync(path, cancellationToken), @"(?<!\\)!\[(?:\\.|[^\]\\])*\]\((?:image\.\w+)?\)");
        return pictures == 0 ? null : $"Its {pictures} picture{(pictures == 1 ? " is" : "s are")} not in it, only named: .docx, .html and .pdf keep them.";
    }
}

/// <summary><c>document_close</c>: an open document closed, its unsaved changes gone.</summary>
sealed class DocumentCloseTool(DocumentSessions sessions, Func<string?> workspace) : DocumentTool(sessions, workspace)
{
    public override string Name => "document_close";

    public override string Description => "Closes an open document; changes not saved with document_save go.";

    public override JsonObject InputSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject { ["document"] = DocumentProperty },
        ["required"] = new JsonArray("document"),
    };

    public override ClaudeToolPlan Plan(JsonElement input) => new(ToolAccess.Read, "Close document", DocumentOf(input)?.Title, "");

    protected override Task<ClaudeToolOutput> RunAsync(JsonElement input, CancellationToken cancellationToken)
    {
        var document = Document(input);
        Sessions.Close(document.Id);
        return Task.FromResult(new ClaudeToolOutput($"Closed {document.Title}."));
    }
}

/// <summary>
/// <c>document_convert</c>: any document MuCraft opens (an Excel workbook, a Pages or Visio file, a PDF...) as a PDF file,
/// pictures of its pages (seen by Claude, or written) or its text; what writes a file is asked first.
/// </summary>
sealed class DocumentConvertTool(DocumentSessions sessions, Func<string?> workspace) : DocumentTool(sessions, workspace)
{
    /// <summary>The pages Claude sees at most in one call.</summary>
    const int MaxPictures = 6;

    public override string Name => "document_convert";

    public override string Description =>
        "Turns a document of any kind (PDF; Word, Excel, PowerPoint, old and new; OpenDocument; Pages, Numbers, Keynote; Visio, "
        + "CorelDRAW; EPUB; XPS; HTML, Markdown...) into a PDF file, pictures of its pages, or its text, in Karvon (no LibreOffice "
        + "needed). png without output: you see the pages (at most 6 a call). pdf, or an output for png or text, writes a file: "
        + "the user is asked first.";

    public override JsonObject InputSchema => Schema("""
        {"type":"object","properties":{
          "path":{"type":"string","description":"The document; relative to the solution's folder."},
          "to":{"type":"string","enum":["pdf","png","text","markdown","html"],"description":"Default png: pictures of its pages."},
          "pages":{"type":"string","description":"Which pages, counting from 1: \"1-3,7\", \"2-\", \"last\"; default all (png: the first 6)."},
          "output":{"type":"string","description":"The file to write (pdf: default the document's name with .pdf beside it; png: page N goes to name-N.png when there are several)."},
          "dpi":{"type":"integer","minimum":36,"maximum":300,"description":"png: default 110."}},
         "required":["path"]}
        """);

    static string To(JsonElement input) => Str(input, "to")?.ToLowerInvariant() is "pdf" or "text" or "markdown" or "html" ? Str(input, "to")!.ToLowerInvariant() : "png";

    /// <summary>The file it writes; null when it writes none (pictures seen, text read).</summary>
    string? Output(JsonElement input) =>
        Str(input, "output") is { Length: > 0 } output ? FullPath(output)
        : To(input) == "pdf" && Str(input, "path") is { Length: > 0 } path ? Path.ChangeExtension(FullPath(path), ".pdf")
        : null;

    public override ClaudeToolPlan Plan(JsonElement input)
    {
        var source = Str(input, "path") is { Length: > 0 } path ? FullPath(path) : null;
        return Output(input) is { } output
            ? new(ToolAccess.Write, "Convert document", $"{source} → {output}", $"Write {Path.GetFileName(output)} from {Path.GetFileName(source)}?")
            : new(ToolAccess.Read, "Convert document", $"{source} ({To(input)})", "");
    }

    public override string? Target(JsonElement input) => Str(input, "path") is { Length: > 0 } path ? FullPath(path) : null;

    public override string? Refusal(JsonElement input) =>
        new[] { Target(input), Output(input) }.OfType<string>().FirstOrDefault(Karvon.Claude.SealedFiles.Is) is { } sealedFile
            ? $"{sealedFile} holds secrets: no agent reads or writes it." : null;

    protected override async Task<ClaudeToolOutput> RunAsync(JsonElement input, CancellationToken cancellationToken)
    {
        var path = Target(input) ?? throw new InvalidOperationException("'path' is required: the document to convert.");
        if (!File.Exists(path))
            throw new InvalidOperationException($"{path} does not exist.");
        var to = To(input);
        var output = Output(input);
        var pages = Str(input, "pages") is { Length: > 0 } selection ? selection : null;
        MuCraft.Document? document;
        try
        {
            document = await Documents.OpenAsync(path, Sessions.AskPassword, cancellationToken);
        }
        catch (Exception ex) when (ex is MuCraft.MuCraftException or IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"{Path.GetFileName(path)} could not be opened: {ex.Message}");
        }
        if (document is null)
            throw new InvalidOperationException($"{Path.GetFileName(path)} is protected with a password, which the user did not give.");
        using (document)
        {
            try
            {
                return to switch
                {
                    "pdf" => await Task.Run(() => Pdf(document, output!, pages, cancellationToken), cancellationToken),
                    "png" => await Task.Run(() => Pictures(document, path, output, pages, Int(input, "dpi", 110, 36, 300)), cancellationToken),
                    _ => await Task.Run(() => Text(document, output, pages, to), cancellationToken),
                };
            }
            catch (MuCraft.MuCraftException ex)
            {
                throw new InvalidOperationException($"{Path.GetFileName(path)} could not be converted: {ex.Message}");
            }
        }
    }

    static ClaudeToolOutput Pdf(MuCraft.Document document, string output, string? pages, CancellationToken ct)
    {
        var bytes = document.ToPdf(pages, null, ct);
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        File.WriteAllBytes(output, bytes);
        return new($"Wrote {output} ({document.Format}, {(pages is null ? $"{document.PageCount} page(s)" : "pages " + pages)}, {bytes.Length / 1024} KB).");
    }

    /// <summary>The pages a selection names ("1-3,7", "2-", "-3", "odd", "even", "last"), in order, 0-based; all when none.</summary>
    internal static List<int> PagesOf(string? selection, int count)
    {
        if (selection is null)
            return [.. Enumerable.Range(0, count)];
        var pages = new List<int>();
        foreach (var raw in selection.ToLowerInvariant().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (raw is "odd" or "even")
            {
                pages.AddRange(Enumerable.Range(0, count).Where(i => i % 2 == 0 == (raw == "odd")));
                continue;
            }
            var part = raw.Replace("last", count.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
            var (from, to) = part.Split('-') is [var a, var b] ? (Number(a, 1), Number(b, count)) : (Number(part, 0), Number(part, 0));
            if (from < 1 || to > count || from > to)
                throw new InvalidOperationException($"'{raw}' is not among its {count} page(s).");
            pages.AddRange(Enumerable.Range(from - 1, to - from + 1));
        }
        return [.. pages.Distinct()];

        static int Number(string text, int empty) => text.Trim().Length == 0 ? empty
            : int.TryParse(text.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n
            : throw new InvalidOperationException($"'{text}' is no page number.");
    }

    static ClaudeToolOutput Pictures(MuCraft.Document document, string path, string? output, string? selection, int dpi)
    {
        var pages = PagesOf(selection, document.PageCount);
        if (output is null && pages.Count > MaxPictures)
            pages = pages[..MaxPictures];
        var images = new List<ClaudeToolImage>();
        var written = new List<string>();
        foreach (var index in pages)
        {
            using var page = document[index];
            using var pixmap = page.Render(dpi, 0, false, true, null);
            var png = pixmap.Encode("png", 0);
            if (output is null)
            {
                images.Add(new ClaudeToolImage("image/png", Convert.ToBase64String(png)));
                continue;
            }
            var file = pages.Count == 1 ? output : Path.Combine(Path.GetDirectoryName(output)!, $"{Path.GetFileNameWithoutExtension(output)}-{index + 1}.png");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file, png);
            written.Add(file);
        }
        if (output is not null)
            return new($"Wrote {written[0]} ({written.Count} page picture(s){(written.Count > 1 ? $": {string.Join(", ", written.Select(Path.GetFileName))}" : "")}).");
        var shown = pages.Count == document.PageCount ? $"its {pages.Count} page(s)" : $"page(s) {string.Join(", ", pages.Select(p => p + 1))} of {document.PageCount}";
        return new ClaudeToolOutput($"{Path.GetFileName(path)} ({document.Format}): {shown}, at {dpi} dpi.") { Images = images };
    }

    static ClaudeToolOutput Text(MuCraft.Document document, string? output, string? pages, string to)
    {
        var format = to switch { "markdown" => MuCraft.TextFormat.Markdown, "html" => MuCraft.TextFormat.Html, _ => MuCraft.TextFormat.Text };
        var text = document.GetText(format, pages);
        if (output is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            File.WriteAllText(output, text);
            return new($"Wrote {output} ({text.Length} characters).");
        }
        return new(Cut(text, "give pages, or an output file"));
    }
}

