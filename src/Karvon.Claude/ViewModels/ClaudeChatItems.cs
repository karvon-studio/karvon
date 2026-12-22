using System.Collections.ObjectModel;
using System.Text.Json;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using Karvon.Claude;

namespace Karvon.ViewModels;

/// <summary>A row in the Claude Code conversation.</summary>
public abstract class ChatItem : ObservableObject
{
    /// <summary>Who the panel talks to ("Claude", "Codex"...): what a card says it of (the panel sets it as the item comes).</summary>
    public string Agent { get; set; } = "Claude";

    /// <summary>Claude's words with the panel's agent in them.</summary>
    protected string Say(string text) => Agent == "Claude" ? text : text.Replace("Claude", Agent, StringComparison.Ordinal);

    public string DenyPlaceholder => Say("No, and tell Claude what to do differently");

    public string PlanTitle => Say("Here is Claude’s plan:");

    public string PlanPlaceholder => Say("No, keep planning (tell Claude what to change)");

    public string KeptTitle => Say("Kept from Claude, for now");
}

public sealed partial class UserChatItem(string text, string? context, IReadOnlyList<ClaudeAttachment>? images = null) : ChatItem
{
    const int PreviewLines = 8;
    const int PreviewChars = 800;

    public string Text { get; } = text;

    public bool HasText => Text.Length > 0;

    /// <summary>A long prompt (a pasted log, a stack trace, a file) shows its first lines until it is expanded.</summary>
    public bool IsLong => Text.Length > PreviewChars + 200 || Text.Count(c => c == '\n') >= PreviewLines + 2;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShownText))]
    public partial bool IsExpanded { get; set; }

    public string ShownText => !IsLong || IsExpanded ? Text : Preview();

    string Preview()
    {
        var preview = string.Join("\n", Text.Split('\n').Take(PreviewLines));
        return (preview.Length > PreviewChars ? preview[..PreviewChars] : preview).TrimEnd() + " …";
    }

    public IReadOnlyList<ClaudeAttachment> Images { get; } = images ?? [];

    public bool HasImages => Images.Count > 0;

    /// <summary>The editor context sent with the prompt ("Program.cs:10-12"), if any.</summary>
    public string? Context { get; } = context;

    public bool HasContext => Context is not null;

    /// <summary>Sent from claude.ai/code or the Claude app (Remote Control), not typed here.</summary>
    public bool IsRemote { get; init; }
}

/// <summary>Assistant text (Markdown); grows while it streams.</summary>
public sealed partial class TextChatItem(string text) : ChatItem
{
    [ObservableProperty]
    public partial string Text { get; set; } = text;

    internal string? StreamKey { get; set; }
}

/// <summary>Under an answer: the whole of it (each text block of the turn, as Markdown) copied with one click.</summary>
public sealed partial class AnswerChatItem(string text) : ChatItem
{
    public string Text { get; } = text;

    /// <summary>It was copied a moment ago (the button says so).</summary>
    [ObservableProperty]
    public partial bool IsCopied { get; set; }

    /// <summary>
    /// The answers in <paramref name="items"/>, each after the last item of its turn: the text blocks since the prompt
    /// before them, joined (an answer already there is not added again). From <paramref name="from"/> on.
    /// </summary>
    public static void AddTo(IList<ChatItem> items, int from = 0)
    {
        var texts = new List<string>();
        void End(int at)
        {
            if (texts.Count > 0 && !(at > 0 && items[at - 1] is AnswerChatItem))
                items.Insert(at, new AnswerChatItem(string.Join("\n\n", texts)));
            texts.Clear();
        }
        // The turn the range begins in starts at its prompt.
        var start = from;
        while (start > 0 && items[start - 1] is not UserChatItem)
            start--;
        for (var i = start; i < items.Count; i++)
        {
            switch (items[i])
            {
                case UserChatItem when i > start:
                    var before = items.Count;
                    End(i);
                    i += items.Count - before;
                    break;
                case AnswerChatItem:
                    texts.Clear();
                    break;
                case TextChatItem { Text: { Length: > 0 } text }:
                    texts.Add(text.Trim());
                    break;
            }
        }
        End(items.Count);
    }
}

public sealed partial class ThinkingChatItem(string text) : ChatItem
{
    [ObservableProperty]
    public partial string Text { get; set; } = text;

    [ObservableProperty]
    public partial bool IsExpanded { get; set; }

    internal string? StreamKey { get; set; }
}

public enum ToolState
{
    Running,
    WaitingForApproval,
    Done,
    Error,

    /// <summary>Karvon sent the command to its tools: it did not run, and nothing failed.</summary>
    Redirected,
}

public sealed record TodoEntry(string Content, string Status)
{
    public bool IsDone => Status == "completed";

    public bool IsActive => Status == "in_progress";
}

/// <summary>A tool call, shown the way Claude Code shows it: "Update(Program.cs)", then its result.</summary>
public sealed partial class ToolChatItem : ChatItem
{
    public ToolChatItem(string toolUseId, string name, string title, string? target, string? filePath)
    {
        ToolUseId = toolUseId;
        Name = name;
        Title = title;
        Target = target;
        FilePath = filePath;
    }

    public string ToolUseId { get; }

    public string Name { get; }

    /// <summary>"Read", "Update", "Bash", "Search"...</summary>
    public string Title { get; }

    /// <summary>The file, command or pattern it acts on.</summary>
    public string? Target { get; }

    /// <summary>The file it reads or changes (clickable).</summary>
    public string? FilePath { get; }

    /// <summary>It is about a file: its name is a link that opens it in Karvon.</summary>
    public bool HasFile => FilePath is not null;

    /// <summary>The images its result gave Claude (a picture it read): shown under it, as Claude saw them.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPictures))]
    public partial IReadOnlyList<ClaudeAttachment> Pictures { get; set; } = [];

    public bool HasPictures => Pictures.Count > 0;

    public bool HasTarget => Target is { Length: > 0 };

    public string? Code { get; init; }

    public bool HasCode => Code is { Length: > 0 };

    public IReadOnlyList<DiffLine> Diff { get; init; } = [];

    public bool HasDiff => Diff.Count > 0;

    /// <summary>While its approval card is open the card shows the diff, so the row does not repeat it.</summary>
    public bool ShowDiff => HasDiff && State != ToolState.WaitingForApproval;

    /// <summary>The user said no on the approval card.</summary>
    public bool WasDenied { get; set; }

    public IReadOnlyList<TodoEntry> Todos { get; init; } = [];

    public bool HasTodos => Todos.Count > 0;

    /// <summary>For Agent / Task: the subagent's own tool calls, nested under it.</summary>
    public ObservableCollection<ToolChatItem> Children { get; } = [];

    /// <summary>For Agent / Task: the subagent it runs, as the agent map shows it.</summary>
    public SubagentRun? Subagent { get; init; }

    /// <summary>The Agent / Task call whose subagent made this call; null for the conversation's own.</summary>
    public ToolChatItem? ParentTool { get; private set; }

    /// <summary>The subagents this one's subagent started, in the order it did.</summary>
    public ObservableCollection<ToolChatItem> SubagentChildren { get; } = [];

    /// <summary>The last of the subagents it is among (the agent map's line ends at it).</summary>
    [ObservableProperty]
    public partial bool IsLastSubagent { get; set; }

    public bool HasChildren => Children.Count > 0;

    /// <summary>The last few steps while collapsed (as Claude Code shows a running subagent), all when expanded.</summary>
    public IEnumerable<ToolChatItem> VisibleChildren => IsExpanded ? Children : Children.TakeLast(3);

    public string? MoreChildrenText => !IsExpanded && Children.Count > 3 ? $"+{Children.Count - 3} more tool uses" : null;

    public bool HasMoreChildren => MoreChildrenText is not null;

    public void AddChild(ToolChatItem child)
    {
        child.ParentTool = this;
        Children.Add(child);
        if (child.Subagent is not null)
        {
            if (SubagentChildren.Count > 0)
                SubagentChildren[^1].IsLastSubagent = false;
            SubagentChildren.Add(child);
            child.IsLastSubagent = true;
        }
        if (IsRunning)
            Summary = $"{Children.Count} tool use{(Children.Count == 1 ? "" : "s")}";
        OnPropertyChanged(nameof(HasChildren));
        OnChildrenShown();
    }

    void OnChildrenShown()
    {
        OnPropertyChanged(nameof(VisibleChildren));
        OnPropertyChanged(nameof(MoreChildrenText));
        OnPropertyChanged(nameof(HasMoreChildren));
    }

    partial void OnIsExpandedChanged(bool value) => OnChildrenShown();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRunning), nameof(IsError), nameof(IsDone), nameof(IsRedirected), nameof(ShowDiff))]
    public partial ToolState State { get; set; }

    public bool IsRunning => State is ToolState.Running or ToolState.WaitingForApproval;

    public bool IsError => State == ToolState.Error;

    public bool IsDone => State == ToolState.Done;

    public bool IsRedirected => State == ToolState.Redirected;

    /// <summary>A subagent's call that has its result has its subagent done, unless the subagent went on in the background.</summary>
    partial void OnStateChanged(ToolState value)
    {
        if (Subagent is { IsRunning: true, IsBackground: false } subagent && value is not (ToolState.Running or ToolState.WaitingForApproval))
            subagent.Status = value == ToolState.Done ? SubagentStatus.Completed : SubagentStatus.Failed;
    }

    /// <summary>The one-line outcome under the call ("Read 42 lines", the first output line...).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSummary))]
    public partial string? Summary { get; set; }

    public bool HasSummary => Summary is { Length: > 0 };

    /// <summary>The full result text, shown when expanded.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMoreResult))]
    public partial string? Result { get; set; }

    public bool HasMoreResult => Result is { Length: > 0 } r && r.Trim() != Summary?.Trim();

    /// <summary>What in a result others wrote reads as instructions to Claude (<see cref="Karvon.Claude.Tools.OutsideText.Find"/>): shown under the row.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInstructions))]
    public partial string? Instructions { get; set; }

    public bool HasInstructions => Instructions is { Length: > 0 };

    [ObservableProperty]
    public partial bool IsExpanded { get; set; }
}

public enum SubagentStatus
{
    Running,
    Completed,
    Failed,
    Stopped,
}

/// <summary>
/// A subagent Claude started (an Agent / Task call), as the agent map shows it: what it was asked, how it is or ended, how
/// long it took and how many tokens it used. The CLI tells it as the subagent goes (its task's progress) and when it ends.
/// </summary>
public sealed partial class SubagentRun : ObservableObject
{
    public SubagentRun(string description, string? type, string? prompt, DateTimeOffset? startedAt)
    {
        Description = description;
        Type = type;
        Prompt = prompt;
        StartedAt = startedAt;
    }

    /// <summary>What Claude called it ("i18n work area").</summary>
    public string Description { get; }

    /// <summary>Its kind ("Explore", "general-purpose"...), when Claude said one.</summary>
    public string? Type { get; }

    public bool HasType => Type is { Length: > 0 };

    /// <summary>What Claude asked of it.</summary>
    public string? Prompt { get; }

    public bool HasPrompt => Prompt is { Length: > 0 };

    /// <summary>When Karvon saw it start; null in a conversation read back, which says only how long it took.</summary>
    public DateTimeOffset? StartedAt { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRunning), nameof(IsCompleted), nameof(IsFailed), nameof(IsStopped), nameof(StatusText), nameof(DurationText),
        nameof(StatsText), nameof(HasActivity))]
    public partial SubagentStatus Status { get; set; }

    public bool IsRunning => Status == SubagentStatus.Running;

    public bool IsCompleted => Status == SubagentStatus.Completed;

    public bool IsFailed => Status == SubagentStatus.Failed;

    public bool IsStopped => Status == SubagentStatus.Stopped;

    /// <summary>It went on in the background, its call answered at once: it runs until the CLI says it ended.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial bool IsBackground { get; set; }

    public string StatusText => (Status, IsBackground) switch
    {
        (SubagentStatus.Running, true) => "Running in the background",
        (SubagentStatus.Running, false) => "Running",
        (SubagentStatus.Completed, _) => "Completed",
        (SubagentStatus.Failed, _) => "Ended with an error",
        _ => "Stopped",
    };

    /// <summary>The tokens it used, as the CLI last said.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TokensText), nameof(HasTokens), nameof(StatsText))]
    public partial int? Tokens { get; set; }

    public bool HasTokens => Tokens is not null;

    /// <summary>"287.0k tokens".</summary>
    public string TokensText => Tokens is { } tokens ? ClaudeViewModel.ShortTokens(tokens) + " tokens" : "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToolUsesText), nameof(HasToolUses))]
    public partial int? ToolUses { get; set; }

    public bool HasToolUses => ToolUses is not null;

    /// <summary>"12 tool uses".</summary>
    public string? ToolUsesText => ToolUses is { } uses ? $"{uses} tool use{(uses == 1 ? "" : "s")}" : null;

    /// <summary>How long it took, as the CLI said (so far, while it runs).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DurationText), nameof(StatsText))]
    public partial long? DurationMs { get; set; }

    /// <summary>"9m 48s · 287.0k tokens", as its box on the map says it.</summary>
    public string StatsText => string.Join(" · ", new[] { DurationText, TokensText }.Where(t => t.Length > 0));

    /// <summary>"9m 48s": how long it took, or has been running (by the clock, between what the CLI says).</summary>
    public string DurationText
    {
        get
        {
            var ms = DurationMs ?? 0;
            if (IsRunning && StartedAt is { } started)
                ms = Math.Max(ms, (long)(DateTimeOffset.Now - started).TotalMilliseconds);
            return ms > 0 || IsRunning ? Duration(TimeSpan.FromMilliseconds(ms)) : "";
        }
    }

    /// <summary>"42s", "9m 48s", "1h 5m".</summary>
    internal static string Duration(TimeSpan took) =>
        took.TotalHours >= 1 ? $"{(int)took.TotalHours}h {took.Minutes}m" : took.TotalMinutes >= 1 ? $"{took.Minutes}m {took.Seconds}s" : $"{took.Seconds}s";

    /// <summary>The model it ran on, when the CLI said.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasModel), nameof(KindText), nameof(HasKind))]
    public partial string? Model { get; set; }

    public bool HasModel => Model is { Length: > 0 };

    /// <summary>" · Explore · claude-opus-5-5": its kind and model after its status, when known.</summary>
    public string? KindText => new[] { Type, Model }.Where(t => t is { Length: > 0 }).ToList() is { Count: > 0 } known ? " · " + string.Join(" · ", known) : null;

    public bool HasKind => KindText is not null;

    /// <summary>What it is doing now, as the CLI says (its last tool, a line of what it does).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActivity))]
    public partial string? Activity { get; set; }

    public bool HasActivity => IsRunning && Activity is { Length: > 0 };

    /// <summary>The one the agent map shows the details of.</summary>
    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    /// <summary>The clock moved: a running one's time shows it.</summary>
    public void Tick()
    {
        if (!IsRunning)
            return;
        OnPropertyChanged(nameof(DurationText));
        OnPropertyChanged(nameof(StatsText));
    }

    /// <summary>What its call's result says of it.</summary>
    public void Apply(ClaudeSubagentOutcome outcome)
    {
        if (outcome.Status == "async_launched")
            IsBackground = true;
        DurationMs = outcome.DurationMs ?? DurationMs;
        Tokens = outcome.Tokens ?? Tokens;
        ToolUses = outcome.ToolUses ?? ToolUses;
        Model = outcome.Model ?? Model;
    }

    /// <summary>What the CLI says of its task: begun (in the background or not), how far it is, how it ended.</summary>
    public void Apply(ClaudeTask task)
    {
        if (task.IsBackgrounded == true)
            IsBackground = true;
        DurationMs = task.DurationMs ?? DurationMs;
        Tokens = task.Tokens ?? Tokens;
        ToolUses = task.ToolUses ?? ToolUses;
        if (task.Kind == "progress")
            Activity = task.Summary is { Length: > 0 } summary ? summary : task.LastTool ?? Activity;
        if (task.Kind == "notification")
            Status = task.Status switch
            {
                "completed" => SubagentStatus.Completed,
                "failed" => SubagentStatus.Failed,
                _ => SubagentStatus.Stopped,
            };
    }
}

/// <summary>The "Allow Claude to...?" card for a tool that needs approval.</summary>
public sealed partial class PermissionChatItem : ChatItem
{
    public PermissionChatItem(ClaudePermissionRequest request, string question, string? sessionLabel)
    {
        Request = request;
        Question = question;
        SessionLabel = sessionLabel;
    }

    public ClaudePermissionRequest Request { get; }

    public string Question { get; }

    public string? Description { get; init; }

    public bool HasDescription => Description is { Length: > 0 };

    public string? Code { get; init; }

    public bool HasCode => Code is { Length: > 0 };

    public IReadOnlyList<DiffLine> Diff { get; init; } = [];

    public bool HasDiff => Diff.Count > 0;

    /// <summary>For edits: the file and its proposed content, to open as a side-by-side diff.</summary>
    public (string Path, string Before, string After)? Proposal { get; init; }

    public bool CanOpenDiff => Proposal is not null;

    /// <summary>"Yes, allow all edits during this session" when the CLI suggests a rule or mode.</summary>
    public string? SessionLabel { get; }

    public bool HasSessionOption => SessionLabel is not null;

    [ObservableProperty]
    public partial string Feedback { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPending))]
    public partial bool IsResolved { get; set; }

    public bool IsPending => !IsResolved;

    [ObservableProperty]
    public partial string? Outcome { get; set; }
}

public sealed partial class QuestionOption(string label, string? description) : ObservableObject
{
    public string Label { get; } = label;

    public string? Description { get; } = description;

    public bool HasDescription => Description is { Length: > 0 };

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

public sealed partial class QuestionEntry : ObservableObject
{
    public QuestionEntry(string question, string? header, bool multiSelect, IEnumerable<QuestionOption> options)
    {
        Question = question;
        Header = header;
        MultiSelect = multiSelect;
        Options = new ObservableCollection<QuestionOption>(options);
        foreach (var option in Options)
            option.PropertyChanged += (_, e) =>
            {
                // Single choice: picking one clears the others.
                if (e.PropertyName == nameof(QuestionOption.IsSelected) && option.IsSelected && !MultiSelect)
                    foreach (var other in Options.Where(o => o != option))
                        other.IsSelected = false;
            };
    }

    public string Question { get; }

    public string? Header { get; }

    public bool HasHeader => Header is { Length: > 0 };

    public bool MultiSelect { get; }

    public ObservableCollection<QuestionOption> Options { get; }

    /// <summary>A typed answer instead of the options ("Other").</summary>
    [ObservableProperty]
    public partial string Other { get; set; } = "";

    public string? Answer
    {
        get
        {
            if (Other.Trim().Length > 0)
                return Other.Trim();
            var picked = Options.Where(o => o.IsSelected).Select(o => o.Label).ToList();
            return picked.Count == 0 ? null : string.Join(", ", picked);
        }
    }
}

/// <summary>AskUserQuestion: Claude's clarifying questions with their options.</summary>
public sealed partial class QuestionChatItem(ClaudePermissionRequest request, IReadOnlyList<QuestionEntry> questions) : ChatItem
{
    public ClaudePermissionRequest Request { get; } = request;

    public IReadOnlyList<QuestionEntry> Questions { get; } = questions;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPending))]
    public partial bool IsResolved { get; set; }

    public bool IsPending => !IsResolved;

    [ObservableProperty]
    public partial string? Outcome { get; set; }
}

/// <summary>ExitPlanMode: the plan Claude wants to carry out.</summary>
public sealed partial class PlanChatItem(ClaudePermissionRequest request, string plan) : ChatItem
{
    public ClaudePermissionRequest Request { get; } = request;

    public string Plan { get; } = plan;

    [ObservableProperty]
    public partial string Feedback { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPending))]
    public partial bool IsResolved { get; set; }

    public bool IsPending => !IsResolved;

    [ObservableProperty]
    public partial string? Outcome { get; set; }
}

/// <summary>
/// A prompt held back before it went to Claude: it (or the editor's selection sent with it) holds what looks like a
/// secret; the user sends it with them hidden, as it is, or not at all (it goes back into the prompt box).
/// </summary>
public sealed partial class SecretCheckChatItem(string text, ClaudeEditorContext? context, IReadOnlyList<ClaudeAttachment> images,
    IReadOnlyList<string> found, string agent = "Claude") : ChatItem
{
    public string Text { get; } = text;

    public ClaudeEditorContext? Context { get; } = context;

    public IReadOnlyList<ClaudeAttachment> Images { get; } = images;

    /// <summary>What was found ("a GitHub token", "a password in a connection string").</summary>
    public IReadOnlyList<string> Found { get; } = found;

    public string Question => Found.Count == 1
        ? $"Your message holds what looks like {Found[0]}. Send it to {agent}?"
        : $"Your message holds what looks like {string.Join(", ", Found.Take(Found.Count - 1))} and {Found[^1]}. Send it to {agent}?";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPending))]
    public partial bool IsResolved { get; set; }

    public bool IsPending => !IsResolved;

    [ObservableProperty]
    public partial string? Outcome { get; set; }
}

/// <summary>An image (or other file) attached to a prompt.</summary>
public sealed class ClaudeAttachment(string name, string mediaType, byte[] data)
{
    /// <summary>The API's per-image limit.</summary>
    public const int MaxBytes = 5 * 1024 * 1024;

    Bitmap? _thumbnail;
    bool _thumbnailLoaded;
    Bitmap? _preview;
    bool _previewLoaded;

    public string Name { get; } = name;

    public string MediaType { get; } = mediaType;

    public byte[] Data { get; } = data;

    public string SizeText => Data.Length >= 1024 * 1024 ? $"{Data.Length / 1024.0 / 1024:0.0} MB" : $"{Math.Max(1, Data.Length / 1024)} KB";

    public ClaudeImage ToImage() => new(MediaType, Convert.ToBase64String(Data));

    public Bitmap? Thumbnail
    {
        get
        {
            if (!_thumbnailLoaded)
                (_thumbnail, _thumbnailLoaded) = (Decode(160), true);
            return _thumbnail;
        }
    }

    /// <summary>As a tool's result shows it: 480 pixels wide at most (a smaller one as it is).</summary>
    public Bitmap? Preview
    {
        get
        {
            if (_previewLoaded)
                return _preview;
            _previewLoaded = true;
            try
            {
                using var stream = new MemoryStream(Data);
                var whole = new Bitmap(stream);
                PixelSize = whole.PixelSize;
                if (whole.PixelSize.Width <= 480)
                    return _preview = whole;
                using (whole)
                    return _preview = whole.CreateScaledBitmap(new Avalonia.PixelSize(480, Math.Max(1, whole.PixelSize.Height * 480 / whole.PixelSize.Width)));
            }
            catch (Exception)
            {
                return null;
            }
        }
    }

    /// <summary>Its size, once its <see cref="Preview"/> was made.</summary>
    public Avalonia.PixelSize? PixelSize { get; private set; }

    Bitmap? Decode(int width)
    {
        try
        {
            using var stream = new MemoryStream(Data);
            return Bitmap.DecodeToWidth(stream, width);
        }
        catch (Exception)
        {
            // Formats the decoder does not read (e.g. some WebP files) are shown without a preview.
            return null;
        }
    }

    /// <summary>The image type Claude accepts, from the file's signature; null for anything else.</summary>
    public static string? ImageMediaType(ReadOnlySpan<byte> data) => data switch
    {
        [0x89, 0x50, 0x4E, 0x47, ..] => "image/png",
        [0xFF, 0xD8, 0xFF, ..] => "image/jpeg",
        [0x47, 0x49, 0x46, 0x38, ..] => "image/gif",
        [0x52, 0x49, 0x46, 0x46, _, _, _, _, 0x57, 0x45, 0x42, 0x50, ..] => "image/webp",
        _ => null,
    };
}

/// <summary>The conversation was compacted: the summary that replaced it, folded until it is opened.</summary>
public sealed partial class CompactChatItem : ChatItem
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSummary))]
    public partial string Summary { get; set; } = "";

    public bool HasSummary => Summary.Length > 0;

    [ObservableProperty]
    public partial bool IsExpanded { get; set; }
}

/// <summary>The usage limit stopped Claude: it is told to go on when the limit resets, unless the user says not to.</summary>
public sealed partial class LimitChatItem(DateTimeOffset resetsAt) : ChatItem
{
    public DateTimeOffset ResetsAt { get; } = resetsAt;

    /// <summary>"The usage limit resets at 19:20: ...", the day said when it is not today's.</summary>
    public string Text => L.F("The usage limit resets at {0}: Karvon tells Claude to go on then.",
        ResetsAt.ToLocalTime().Date == DateTime.Today ? ResetsAt.ToLocalTime().ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)
            : ResetsAt.ToLocalTime().ToString("MMM d, HH:mm", System.Globalization.CultureInfo.InvariantCulture));

    [ObservableProperty]
    public partial bool IsWaiting { get; set; } = true;

    [ObservableProperty]
    public partial string? Outcome { get; set; }

    internal Avalonia.Threading.DispatcherTimer? Timer { get; set; }

    public void Stop(string outcome)
    {
        if (!IsWaiting)
            return;
        Timer?.Stop();
        IsWaiting = false;
        Outcome = outcome;
    }
}

/// <summary>Atop a past conversation shown from its last compaction on: the messages before it are not shown.</summary>
public sealed class EarlierChatItem(ClaudeConversation conversation) : ChatItem
{
    public ClaudeConversation Conversation { get; } = conversation;
}

public sealed class NoticeChatItem(string text, bool isError) : ChatItem
{
    public string Text { get; } = text;

    public bool IsError { get; } = isError;
}

public sealed record ClaudeModelChoice(
    string Value,
    string Label,
    string? Description,
    bool SupportsEffort = false,
    IReadOnlyList<string>? SupportedEffortLevels = null,
    bool SupportsAutoMode = false)
{
    /// <summary>How much context the model has, when its agent says (a model of OpenRouter's, of Ollama's).</summary>
    public int? ContextWindow { get; init; }

    /// <summary>The largest window it takes, when its window is the user's to choose (an Ollama model's own).</summary>
    public int? MaxContextWindow { get; init; }

    public IReadOnlyList<string> EffortLevels => SupportedEffortLevels ?? [];

    /// <summary>The label without its note ("Default (recommended)" → "Default"), for the compact picker.</summary>
    public string ShortLabel => Label.IndexOf(" (", StringComparison.Ordinal) is var i and > 0 ? Label[..i] : Label;

    public bool HasDescription => Description is { Length: > 0 };

    public override string ToString() => Label;
}

public sealed record ClaudeCommand(string Name, string Description, string? ArgumentHint)
{
    public string Display => "/" + Name;
}

/// <summary>A "/" command or "@" file offered while typing.</summary>
public sealed record ClaudeSuggestion(string Insert, string Label, string? Detail, bool IsFile);

/// <summary>What the editor shows right now, sent with a prompt like the VS Code extension does.</summary>
public sealed record ClaudeEditorContext(string FilePath, int? StartLine, int? EndLine, string? SelectedText)
{
    public string Label => StartLine is { } s && EndLine is { } e
        ? $"{Path.GetFileName(FilePath)}:{s}{(e != s ? "-" + e : "")}"
        : Path.GetFileName(FilePath);
}

internal static class ClaudeJson
{
    public static string? Str(JsonElement e, string name) => ClaudeProtocol.Str(e, name);

    public static bool Bool(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}
