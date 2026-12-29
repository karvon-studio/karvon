using System.Text.Json;
using System.Text.RegularExpressions;

namespace Karvon.Claude;

public sealed record ClaudeConversation(string SessionId, string Title, DateTime Modified, string FilePath)
{
    /// <summary>"Working" or "Waiting for you" while Claude works on it in the background; null otherwise.</summary>
    public string? Status { get; init; }

    public bool HasStatus => Status is not null;

    /// <summary>The agent's id when it is another agent's conversation (Karvon's transcript of it); null for Claude Code's.</summary>
    public string? AgentId { get; init; }

    /// <summary>The agent's name, shown beside the title (Codex, OpenRouter...).</summary>
    public string? Agent { get; init; }

    public bool HasAgent => Agent is not null;
}

/// <summary>Past conversations of a folder, read from the transcripts Claude Code saves for each session.</summary>
public static partial class ClaudeHistory
{
    /// <summary>A prompt without the editor context Karvon appends to it.</summary>
    public static string StripContext(string text) => ContextPattern().Replace(text, "").Trim();

    [GeneratedRegex(@"<ide_context>.*?</ide_context>", RegexOptions.Singleline)]
    private static partial Regex ContextPattern();

    /// <summary>Newest first; each titled by its summary or first prompt.</summary>
    public static IReadOnlyList<ClaudeConversation> List(string workingDirectory, int max = 50, string? configDirectory = null)
    {
        var dir = ClaudeCli.ProjectDirectory(workingDirectory, configDirectory);
        if (!Directory.Exists(dir))
            return [];
        var list = new List<ClaudeConversation>();
        foreach (var file in new DirectoryInfo(dir).EnumerateFiles("*.jsonl").OrderByDescending(f => f.LastWriteTimeUtc).Take(max))
        {
            if (Title(file.FullName) is { } title)
                list.Add(new ClaudeConversation(Path.GetFileNameWithoutExtension(file.Name), title, file.LastWriteTime, file.FullName));
        }
        return list;
    }

    /// <summary>Deletes a conversation for good: its transcript, and the folder Claude Code keeps beside it (subagents' transcripts, large tool results).</summary>
    public static void Delete(ClaudeConversation conversation)
    {
        File.Delete(conversation.FilePath);
        var beside = Path.ChangeExtension(conversation.FilePath, null);
        if (Directory.Exists(beside))
            Directory.Delete(beside, recursive: true);
    }

    /// <summary>The conversation's events in order, for showing a resumed conversation.</summary>
    public static IReadOnlyList<ClaudeEvent> Load(string transcriptPath) => Load(transcriptPath, 0);

    /// <summary>
    /// The conversation's events from its last compaction on, which is what Claude works from too (a long conversation's
    /// whole transcript runs to hundreds of megabytes); <c>Earlier</c> says whether it has messages before them.
    /// </summary>
    public static (IReadOnlyList<ClaudeEvent> Events, bool Earlier) LoadRecent(string transcriptPath)
    {
        var from = LastCompaction(transcriptPath);
        return (Load(transcriptPath, from), from > 0);
    }

    /// <summary>
    /// The subagents Claude started before the transcript's last compaction, for the agent map of a conversation shown from
    /// there on: each one's call, its result and the end of one sent to the background. Nothing else of those messages.
    /// </summary>
    public static IReadOnlyList<ClaudeEvent> EarlierSubagents(string transcriptPath)
    {
        var until = LastCompaction(transcriptPath);
        var events = new List<ClaudeEvent>();
        if (until == 0)
            return events;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in ReadLines(transcriptPath).Take(until))
        {
            // Most lines are neither: not parsed.
            if (!line.Contains("\"Agent\"", StringComparison.Ordinal) && !line.Contains("\"Task\"", StringComparison.Ordinal)
                && !line.Contains("tool_result", StringComparison.Ordinal) && !line.Contains("task-notification", StringComparison.Ordinal))
                continue;
            using var doc = TryParse(line);
            if (doc is null || IsSideChainOrMeta(doc.RootElement))
                continue;
            foreach (var ev in ClaudeProtocol.Parse(doc.RootElement))
                switch (ev)
                {
                    case ClaudeAssistant { ParentToolUseId: null } assistant
                        when assistant.Blocks.OfType<ClaudeToolUseBlock>().Where(b => b.Name is "Agent" or "Task").ToList() is { Count: > 0 } started:
                        foreach (var block in started)
                            ids.Add(block.Id);
                        events.Add(assistant with { Blocks = started });
                        break;
                    case ClaudeToolResults { ParentToolUseId: null } results when results.Results.Where(r => ids.Contains(r.ToolUseId)).ToList() is { Count: > 0 } ended:
                        events.Add(results with { Results = ended });
                        break;
                    case ClaudeUserText user when ClaudeProtocol.TaskNotificationOf(user.Text) is { ToolUseId: { } tool } done && ids.Contains(tool):
                        events.Add(done);
                        break;
                }
        }
        return events;
    }

    /// <summary>The line of the transcript's last compaction (of its main conversation, not a subagent's), or 0.</summary>
    static int LastCompaction(string path)
    {
        var (last, number) = (0, 0);
        foreach (var line in ReadLines(path))
        {
            if (line.Contains("\"compact_boundary\"", StringComparison.Ordinal) && TryParse(line) is { } doc)
                using (doc)
                {
                    var root = doc.RootElement;
                    if (ClaudeProtocol.Str(root, "type") == "system" && ClaudeProtocol.Str(root, "subtype") == "compact_boundary" && !IsSideChainOrMeta(root))
                        last = number;
                }
            number++;
        }
        return last;
    }

    static IReadOnlyList<ClaudeEvent> Load(string transcriptPath, int fromLine)
    {
        var events = new List<ClaudeEvent>();
        foreach (var line in ReadLines(transcriptPath).Skip(fromLine))
        {
            using var doc = TryParse(line);
            if (doc is null || IsSideChainOrMeta(doc.RootElement))
                continue;
            foreach (var ev in ClaudeProtocol.Parse(doc.RootElement))
            {
                if (ev is ClaudeUserText user && !IsPrompt(user.Text))
                {
                    // Not the user's, but a background subagent's end, which the agent map shows.
                    if (ClaudeProtocol.TaskNotificationOf(user.Text) is { } ended)
                        events.Add(ended);
                    continue;
                }
                events.Add(ev);
            }
        }
        return events;
    }

    static string? Title(string path)
    {
        string? firstPrompt = null;
        foreach (var line in ReadLines(path).Take(400))
        {
            using var doc = TryParse(line);
            if (doc is null)
                continue;
            var root = doc.RootElement;
            var type = ClaudeProtocol.Str(root, "type");
            if (type is "summary" or "custom-title" or "ai-title"
                && (ClaudeProtocol.Str(root, "customTitle") ?? ClaudeProtocol.Str(root, "summary") ?? ClaudeProtocol.Str(root, "title")) is { Length: > 0 } named)
                return named;
            if (firstPrompt is null && type == "user" && !IsSideChainOrMeta(root))
                foreach (var ev in ClaudeProtocol.Parse(root))
                    if (ev is ClaudeUserText user && IsPrompt(user.Text))
                        firstPrompt = OneLine(StripContext(user.Text));
        }
        return firstPrompt;
    }

    /// <summary>Command echoes, caveats and reminders are stored as user turns but are not something the user typed.</summary>
    static bool IsPrompt(string text) => text.Trim().Length > 0 && !text.TrimStart().StartsWith('<');

    static bool IsSideChainOrMeta(JsonElement root) =>
        root.TryGetProperty("isSidechain", out var side) && side.ValueKind == JsonValueKind.True
        || root.TryGetProperty("isMeta", out var meta) && meta.ValueKind == JsonValueKind.True;

    static string OneLine(string text)
    {
        var line = string.Join(" ", text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0));
        return line.Length > 120 ? line[..117] + "..." : line;
    }

    /// <summary>
    /// The transcript's lines, read as they are taken: a long session's transcript runs to hundreds of megabytes, and its title
    /// is in its first lines. The CLI may be writing it meanwhile; what cannot be read ends it.
    /// </summary>
    static IEnumerable<string> ReadLines(string path)
    {
        StreamReader reader;
        try
        {
            reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            yield break;
        }
        using (reader)
        {
            while (true)
            {
                string? line;
                try
                {
                    line = reader.ReadLine();
                }
                catch (IOException)
                {
                    line = null;
                }
                if (line is null)
                    yield break;
                yield return line;
            }
        }
    }

    static JsonDocument? TryParse(string line)
    {
        if (!line.StartsWith('{'))
            return null;
        try
        {
            return JsonDocument.Parse(line);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
