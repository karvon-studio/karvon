using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Karvon.Claude;

/// <summary>Something the CLI reported on its stream-json output (or a line of a saved transcript).</summary>
public abstract record ClaudeEvent;

/// <summary>system/init: the session started (or resumed).</summary>
public sealed record ClaudeInit(string SessionId, string? Model, string? PermissionMode, string? Cwd) : ClaudeEvent;

/// <summary>A response started streaming: the id its blocks' events belong to when they do not say it themselves.</summary>
public sealed record ClaudeMessageStart(string MessageId) : ClaudeEvent;

/// <summary>A content block started streaming (text, thinking or tool_use).</summary>
public sealed record ClaudeBlockStart(string MessageId, int Index, string BlockType) : ClaudeEvent;

/// <summary>Streamed text or thinking for an open block.</summary>
public sealed record ClaudeBlockDelta(string MessageId, int Index, string Kind, string Text) : ClaudeEvent;

/// <summary>Running output-token count of the current response, for the status line.</summary>
public sealed record ClaudeTokens(int OutputTokens) : ClaudeEvent;

/// <summary>A complete assistant message (the CLI sends one per content block).</summary>
public sealed record ClaudeAssistant(string MessageId, IReadOnlyList<ClaudeBlock> Blocks, string? ParentToolUseId) : ClaudeEvent;

/// <summary>
/// Results of tool calls, as the user turn that follows them; <paramref name="Subagent"/> is what an Agent / Task call's
/// result says of its subagent (the CLI's tool_use_result).
/// </summary>
public sealed record ClaudeToolResults(IReadOnlyList<ClaudeToolResult> Results, string? ParentToolUseId, ClaudeSubagentOutcome? Subagent = null) : ClaudeEvent;

/// <summary>A subagent as its call's result tells of it: "completed", or "async_launched" for one gone to the background.</summary>
public sealed record ClaudeSubagentOutcome(string? Status, long? DurationMs, int? Tokens, int? ToolUses, string? Model);

/// <summary>
/// system/task_started, task_progress and task_notification: a task the CLI runs (a subagent, a command in the background)
/// began (<paramref name="Kind"/> "started"), how far it is ("progress": its tokens, tool uses and time so far), or how it
/// ended ("notification", <paramref name="Status"/> "completed", "failed" or "stopped").
/// </summary>
public sealed record ClaudeTask(string Kind, string TaskId, string? ToolUseId, string? Description, bool? IsBackgrounded,
    int? Tokens, int? ToolUses, long? DurationMs, string? Status, string? Summary, string? LastTool) : ClaudeEvent;

/// <summary>
/// A prompt: the user's (in saved transcripts; live prompts are shown when sent), or the prompt a subagent was
/// given (<paramref name="ParentToolUseId"/> set).
/// </summary>
public sealed record ClaudeUserText(string Text, IReadOnlyList<ClaudeImage> Images, string? ParentToolUseId = null) : ClaudeEvent
{
    public ClaudeUserText(string text)
        : this(text, [])
    {
    }
}

/// <summary>
/// A prompt Karvon did not send, taken up by the CLI: typed at claude.ai/code or in the Claude app while Remote Control is
/// on (the CLI echoes every prompt it takes up; Karvon's own are already shown).
/// </summary>
public sealed record ClaudeRemotePrompt(string Text, IReadOnlyList<ClaudeImage> Images) : ClaudeEvent;

/// <summary>An image sent with a prompt (base64, as in the Messages API).</summary>
public sealed record ClaudeImage(string MediaType, string Base64);

/// <summary>control_request can_use_tool: Claude needs approval (or answers, for AskUserQuestion / ExitPlanMode).</summary>
public sealed record ClaudePermissionRequest(
    string RequestId,
    string ToolName,
    string? DisplayName,
    JsonElement Input,
    string? Description,
    IReadOnlyList<JsonElement> Suggestions,
    string? ToolUseId,
    string? AgentId = null) : ClaudeEvent;

/// <summary>control_cancel_request: a question Karvon was asked is answered elsewhere (on claude.ai, with Remote Control).</summary>
public sealed record ClaudePermissionCancelled(string RequestId, string? Outcome = null) : ClaudeEvent;

/// <summary>system/status with a permission mode: the mode changed (from claude.ai, or by an approved plan).</summary>
public sealed record ClaudeModeChanged(string Mode) : ClaudeEvent;

/// <summary>
/// system/status of a compaction (/compact, or the CLI's own when the context fills up): <paramref name="Result"/> is null
/// while it runs, then "success" or "failed" (with <paramref name="Error"/>).
/// </summary>
public sealed record ClaudeCompaction(string? Result, string? Error) : ClaudeEvent;

/// <summary>system/bridge_state: how Remote Control's connection to claude.ai is ("connected", "reconnecting", "failed"...).</summary>
public sealed record ClaudeBridgeState(string State, string? Detail) : ClaudeEvent;

/// <summary>
/// system/background_tasks_changed: every task Claude runs in the background (a command, an agent) after a change, the
/// CLI's own housekeeping left out. They run in its CLI, and what they report starts a turn of its own.
/// </summary>
public sealed record ClaudeBackgroundTasks(IReadOnlyList<string> Descriptions) : ClaudeEvent;

/// <summary>
/// The end of a turn; <paramref name="ContextTokens"/> is how much context the last model call used, <paramref name="ContextWindow"/>
/// how much the model has (its window), when the agent says.
/// </summary>
public sealed record ClaudeResult(string Subtype, bool IsError, long DurationMs, double? CostUsd, string? Text, string? SessionId, int? ContextTokens = null,
    int? ContextWindow = null) : ClaudeEvent;

/// <summary>How much context a model call of the turn used, and the model's window when known (each step, for the meter).</summary>
public sealed record ClaudeContextUsage(int Tokens, int? Window) : ClaudeEvent;

/// <summary>rate_limit_event: the plan's limits after a model call (session and weekly windows).</summary>
public sealed record ClaudeRateLimits(IReadOnlyList<ClaudeRateWindow> Windows) : ClaudeEvent;

/// <summary>One limit window: "five_hour", "seven_day"...; <paramref name="Utilization"/> is 0..1.</summary>
public sealed record ClaudeRateWindow(string Name, double Utilization, DateTimeOffset? ResetsAt);

/// <summary>A system message worth showing (permission denied, compaction, API retry...).</summary>
public sealed record ClaudeNotice(string Text, bool IsError) : ClaudeEvent;

/// <summary>The summary a compaction put in place of the conversation (stored as a user turn, not typed by the user).</summary>
public sealed record ClaudeCompactSummary(string Text) : ClaudeEvent;

/// <summary>The CLI process ended.</summary>
public sealed record ClaudeExited(int ExitCode, string Stderr) : ClaudeEvent;

public abstract record ClaudeBlock;

public sealed record ClaudeTextBlock(string Text) : ClaudeBlock;

public sealed record ClaudeThinkingBlock(string Text) : ClaudeBlock;

public sealed record ClaudeToolUseBlock(string Id, string Name, JsonElement Input) : ClaudeBlock;

/// <summary>A tool's result: its text, and the images in it (a picture Read gives back), when it has some.</summary>
public sealed record ClaudeToolResult(string ToolUseId, string Content, bool IsError, IReadOnlyList<ClaudeImage>? Images = null);

/// <summary>Turns stream-json lines into <see cref="ClaudeEvent"/>s.</summary>
public static partial class ClaudeProtocol
{
    public static IEnumerable<ClaudeEvent> Parse(JsonElement root)
    {
        switch (Str(root, "type"))
        {
            case "system":
                if (Str(root, "subtype") == "init")
                    yield return new ClaudeInit(Str(root, "session_id") ?? "", Str(root, "model"), Str(root, "permissionMode"), Str(root, "cwd"));
                else if (Str(root, "subtype") is "permission_denied" && Str(root, "message") is { } denied)
                    yield return new ClaudeNotice(denied, IsError: true);
                else if (Str(root, "subtype") is "compact_boundary")
                    yield return new ClaudeNotice("Conversation compacted", IsError: false);
                else if (Str(root, "subtype") is "thinking_tokens" && root.TryGetProperty("estimated_tokens", out var est) && est.TryGetInt32(out var thinking))
                    yield return new ClaudeTokens(thinking);
                else if (Str(root, "subtype") is "status")
                {
                    if (Str(root, "permissionMode") is { Length: > 0 } mode)
                        yield return new ClaudeModeChanged(mode);
                    if (Str(root, "compact_result") is { } compacted)
                        yield return new ClaudeCompaction(compacted, Str(root, "compact_error"));
                    else if (Str(root, "status") == "compacting")
                        yield return new ClaudeCompaction(null, null);
                }
                else if (Str(root, "subtype") is "bridge_state" && Str(root, "state") is { Length: > 0 } state)
                    yield return new ClaudeBridgeState(state, Str(root, "detail"));
                else if (Str(root, "subtype") is "task_started" or "task_progress" or "task_notification" && Str(root, "task_id") is { Length: > 0 } taskId)
                {
                    var taskUsage = root.TryGetProperty("usage", out var tu) && tu.ValueKind == JsonValueKind.Object ? tu : default;
                    yield return new ClaudeTask(Str(root, "subtype")!["task_".Length..], taskId, Str(root, "tool_use_id"), Str(root, "description"),
                        root.TryGetProperty("is_backgrounded", out var bg) && bg.ValueKind is JsonValueKind.True or JsonValueKind.False ? bg.GetBoolean() : null,
                        Int(taskUsage, "total_tokens"), Int(taskUsage, "tool_uses"), Long(taskUsage, "duration_ms") ?? Long(root, "duration_ms"),
                        Str(root, "status"), Str(root, "summary"), Str(root, "last_tool_name"));
                }
                else if (Str(root, "subtype") is "background_tasks_changed" && root.TryGetProperty("tasks", out var tasks) && tasks.ValueKind == JsonValueKind.Array)
                    yield return new ClaudeBackgroundTasks([.. tasks.EnumerateArray().Where(t => !Bool(t, "ambient")).Select(t => Str(t, "description") ?? "")]);
                break;

            case "control_cancel_request" when Str(root, "request_id") is { } cancelled:
                yield return new ClaudePermissionCancelled(cancelled);
                break;

            case "stream_event":
                if (!root.TryGetProperty("event", out var ev) || root.TryGetProperty("parent_tool_use_id", out var parent) && parent.ValueKind == JsonValueKind.String)
                    break;
                // Claude Code's own, internal key: older versions do not send it, and it can be absent (its schema says so).
                var messageId = Str(root, "api_message_id") ?? "";
                var index = ev.TryGetProperty("index", out var i) && i.TryGetInt32(out var n) ? n : 0;
                switch (Str(ev, "type"))
                {
                    case "message_start" when ev.TryGetProperty("message", out var started):
                        yield return new ClaudeMessageStart(Str(started, "id") ?? "");
                        break;
                    case "content_block_start" when ev.TryGetProperty("content_block", out var block):
                        yield return new ClaudeBlockStart(messageId, index, Str(block, "type") ?? "");
                        break;
                    case "content_block_delta" when ev.TryGetProperty("delta", out var delta):
                        if (Str(delta, "type") == "text_delta")
                            yield return new ClaudeBlockDelta(messageId, index, "text", Str(delta, "text") ?? "");
                        else if (Str(delta, "type") == "thinking_delta")
                            yield return new ClaudeBlockDelta(messageId, index, "thinking", Str(delta, "thinking") ?? "");
                        break;
                    case "message_delta" when ev.TryGetProperty("usage", out var usage) && usage.TryGetProperty("output_tokens", out var ot) && ot.TryGetInt32(out var tokens):
                        yield return new ClaudeTokens(tokens);
                        break;
                }
                break;

            case "assistant" when root.TryGetProperty("message", out var message):
                var blocks = new List<ClaudeBlock>();
                if (message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
                {
                    foreach (var b in content.EnumerateArray())
                    {
                        switch (Str(b, "type"))
                        {
                            case "text":
                                blocks.Add(new ClaudeTextBlock(Str(b, "text") ?? ""));
                                break;
                            case "thinking":
                                blocks.Add(new ClaudeThinkingBlock(Str(b, "thinking") ?? ""));
                                break;
                            case "tool_use":
                                blocks.Add(new ClaudeToolUseBlock(Str(b, "id") ?? "", Str(b, "name") ?? "",
                                    b.TryGetProperty("input", out var input) ? input.Clone() : default));
                                break;
                        }
                    }
                }
                yield return new ClaudeAssistant(Str(message, "id") ?? "", blocks, ParentToolUseId(root));
                break;

            case "user" when root.TryGetProperty("message", out var user) && user.TryGetProperty("content", out var userContent):
                if (Bool(root, "isCompactSummary"))
                {
                    yield return new ClaudeCompactSummary(userContent.ValueKind == JsonValueKind.String
                        ? userContent.GetString() ?? ""
                        : string.Join("\n", userContent.EnumerateArray().Where(b => Str(b, "type") == "text").Select(b => Str(b, "text"))));
                    break;
                }
                if (userContent.ValueKind == JsonValueKind.String)
                {
                    yield return new ClaudeUserText(userContent.GetString() ?? "", [], ParentToolUseId(root));
                    break;
                }
                if (userContent.ValueKind != JsonValueKind.Array)
                    break;
                var results = new List<ClaudeToolResult>();
                var images = new List<ClaudeImage>();
                var text = new StringBuilder();
                foreach (var b in userContent.EnumerateArray())
                {
                    if (Str(b, "type") == "tool_result")
                        results.Add(new ClaudeToolResult(Str(b, "tool_use_id") ?? "", ResultText(b), Bool(b, "is_error"), ResultImages(b)));
                    else if (Str(b, "type") == "text")
                        text.Append(text.Length > 0 ? "\n" : "").Append(Str(b, "text"));
                    else if (Str(b, "type") == "image" && b.TryGetProperty("source", out var source) && Str(source, "type") == "base64"
                             && Str(source, "data") is { } data)
                        images.Add(new ClaudeImage(Str(source, "media_type") ?? "image/png", data));
                }
                if (results.Count > 0)
                    yield return new ClaudeToolResults(results, ParentToolUseId(root), SubagentOutcome(root));
                else if (text.Length > 0 || images.Count > 0)
                    yield return new ClaudeUserText(text.ToString(), images, ParentToolUseId(root));
                break;

            case "control_request" when root.TryGetProperty("request", out var request) && Str(request, "subtype") == "can_use_tool":
                var suggestions = request.TryGetProperty("permission_suggestions", out var s) && s.ValueKind == JsonValueKind.Array
                    ? s.EnumerateArray().Select(x => x.Clone()).ToList()
                    : [];
                yield return new ClaudePermissionRequest(Str(root, "request_id") ?? "", Str(request, "tool_name") ?? "", Str(request, "display_name"),
                    request.TryGetProperty("input", out var toolInput) ? toolInput.Clone() : default, Str(request, "description"), suggestions,
                    Str(request, "tool_use_id"), Str(request, "agent_id"));
                break;

            case "rate_limit_event" when root.TryGetProperty("rate_limit_info", out var info)
                                          && info.TryGetProperty("unifiedWindows", out var windows) && windows.ValueKind == JsonValueKind.Object:
                var rateWindows = new List<ClaudeRateWindow>();
                foreach (var window in windows.EnumerateObject())
                {
                    if (window.Value.ValueKind != JsonValueKind.Object || !window.Value.TryGetProperty("utilization", out var u) || !u.TryGetDouble(out var used))
                        continue;
                    DateTimeOffset? resets = window.Value.TryGetProperty("resetsAt", out var r) && r.TryGetInt64(out var seconds)
                        ? DateTimeOffset.FromUnixTimeSeconds(seconds)
                        : null;
                    rateWindows.Add(new ClaudeRateWindow(window.Name, used, resets));
                }
                if (rateWindows.Count > 0)
                    yield return new ClaudeRateLimits(rateWindows);
                break;

            case "result":
                var resultText = Str(root, "result");
                if (resultText is null && root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array)
                    resultText = string.Join("\n", errors.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.String ? e.GetString() : e.GetRawText()));
                yield return new ClaudeResult(Str(root, "subtype") ?? "", Bool(root, "is_error"),
                    root.TryGetProperty("duration_ms", out var d) && d.TryGetInt64(out var ms) ? ms : 0,
                    root.TryGetProperty("total_cost_usd", out var c) && c.TryGetDouble(out var cost) ? cost : null,
                    resultText, Str(root, "session_id"), ContextTokens(root), ContextWindow(root));
                break;
        }
    }

    /// <summary>
    /// The context the turn's last model call used (its input, cached input and output), from the result's usage;
    /// null for local commands, which call no model.
    /// </summary>
    static int? ContextTokens(JsonElement result)
    {
        if (!result.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object)
            return null;
        // A turn of several calls lists each in iterations; the last one is the context as it stands.
        if (usage.TryGetProperty("iterations", out var iterations) && iterations.ValueKind == JsonValueKind.Array && iterations.GetArrayLength() > 0)
            usage = iterations[iterations.GetArrayLength() - 1];
        int Count(string name) => usage.TryGetProperty(name, out var v) && v.TryGetInt32(out var n) ? n : 0;
        var total = Count("input_tokens") + Count("cache_read_input_tokens") + Count("cache_creation_input_tokens") + Count("output_tokens");
        return total > 0 ? total : null;
    }

    /// <summary>
    /// The context window of the model the conversation runs on (200k, or 1M where it is on), from the result's modelUsage:
    /// the model that read the most of it (a subagent's smaller model reads less); null when the CLI does not say.
    /// </summary>
    static int? ContextWindow(JsonElement result)
    {
        if (!result.TryGetProperty("modelUsage", out var models) || models.ValueKind != JsonValueKind.Object)
            return null;
        int Count(JsonElement usage, string name) => usage.TryGetProperty(name, out var v) && v.TryGetInt32(out var n) ? n : 0;
        var main = models.EnumerateObject().Select(m => m.Value).Where(m => m.ValueKind == JsonValueKind.Object && Count(m, "contextWindow") > 0)
            .OrderByDescending(m => (long)Count(m, "inputTokens") + Count(m, "cacheReadInputTokens") + Count(m, "cacheCreationInputTokens"))
            .FirstOrDefault();
        return main.ValueKind == JsonValueKind.Object ? Count(main, "contextWindow") : null;
    }

    /// <summary>
    /// What an Agent / Task call's result says of its subagent: the CLI's tool_use_result (toolUseResult in a saved
    /// transcript), when it is one of a subagent's; null for any other tool's.
    /// </summary>
    static ClaudeSubagentOutcome? SubagentOutcome(JsonElement root)
    {
        if (!root.TryGetProperty("tool_use_result", out var result) && !root.TryGetProperty("toolUseResult", out result) || result.ValueKind != JsonValueKind.Object
            || !result.TryGetProperty("agentId", out _) && !result.TryGetProperty("totalDurationMs", out _))
            return null;
        return new ClaudeSubagentOutcome(Str(result, "status"), Long(result, "totalDurationMs"), Int(result, "totalTokens"), Int(result, "totalToolUseCount"),
            Str(result, "resolvedModel"));
    }

    /// <summary>
    /// How Claude Code tells Claude that a task in the background ended (a user turn of
    /// &lt;task-notification&gt;...&lt;tool-use-id&gt;...&lt;status&gt;completed&lt;/status&gt;): the task's end, for a saved
    /// conversation, where the CLI's own task events are not; null for any other text.
    /// </summary>
    public static ClaudeTask? TaskNotificationOf(string text)
    {
        if (!text.Contains("<task-notification>", StringComparison.Ordinal) || TaskNotification().Match(text) is not { Success: true } m)
            return null;
        return new ClaudeTask("notification", m.Groups["task"].Value, m.Groups["tool"].Value, null, null, null, null, null, m.Groups["status"].Value, null, null);
    }

    [GeneratedRegex(@"(?:<task-id>\s*(?<task>[^<\s]*)\s*</task-id>.*?)?<tool-use-id>\s*(?<tool>[^<\s]+)\s*</tool-use-id>.*?<status>\s*(?<status>\w+)\s*</status>", RegexOptions.Singleline)]
    private static partial Regex TaskNotification();

    static int? Int(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : null;

    static long? Long(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : null;

    /// <summary>A tool result's text: a plain string, or the text parts of a content array.</summary>
    /// <summary>A tool result's images (base64, as in the Messages API); null when it has none.</summary>
    static List<ClaudeImage>? ResultImages(JsonElement block)
    {
        if (!block.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
            return null;
        List<ClaudeImage> images = [.. content.EnumerateArray()
            .Where(part => Str(part, "type") == "image" && part.TryGetProperty("source", out var source) && Str(source, "type") == "base64")
            .Select(part => new ClaudeImage(Str(part.GetProperty("source"), "media_type") ?? "image/png", Str(part.GetProperty("source"), "data") ?? ""))
            .Where(image => image.Base64.Length > 0)];
        return images.Count > 0 ? images : null;
    }

    static string ResultText(JsonElement block)
    {
        if (!block.TryGetProperty("content", out var content))
            return "";
        if (content.ValueKind == JsonValueKind.String)
            return content.GetString() ?? "";
        if (content.ValueKind != JsonValueKind.Array)
            return content.GetRawText();
        return string.Join("\n", content.EnumerateArray()
            .Select(part => Str(part, "type") == "text" ? Str(part, "text") : Str(part, "type") == "image" ? "[image]" : null)
            .OfType<string>());
    }

    /// <summary>
    /// A prompt as the user typed it: a slash command the CLI expanded ("&lt;command-name&gt;/compact&lt;/command-name&gt;...")
    /// as the command and its arguments, anything else without the editor context Karvon appends; null for the CLI's own
    /// bookkeeping (caveats, command output).
    /// </summary>
    public static string? PromptText(string text)
    {
        if (CommandName().Match(text) is { Success: true } command)
        {
            var args = CommandArgs().Match(text) is { Success: true } a ? a.Groups[1].Value.Trim() : "";
            return args.Length > 0 ? command.Groups[1].Value.Trim() + " " + args : command.Groups[1].Value.Trim();
        }
        var prompt = ClaudeHistory.StripContext(text);
        return prompt.StartsWith('<') ? null : prompt;
    }

    [GeneratedRegex(@"<command-name>(.*?)</command-name>", RegexOptions.Singleline)]
    private static partial Regex CommandName();

    [GeneratedRegex(@"<command-args>(.*?)</command-args>", RegexOptions.Singleline)]
    private static partial Regex CommandArgs();

    static string? ParentToolUseId(JsonElement root) =>
        root.TryGetProperty("parent_tool_use_id", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    internal static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static bool Bool(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}
