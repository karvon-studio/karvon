using System.Collections.ObjectModel;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Karvon.Claude;
using Karvon.Claude.Tools;
using Karvon.Services;

namespace Karvon.ViewModels;

/// <summary>
/// The Claude Code tool window: a conversation with the Claude Code CLI running in the solution folder, with its
/// tool calls, inline diffs, permission prompts, clarifying questions and plans, like the VS Code extension.
/// </summary>
public sealed partial class ClaudeViewModel : ObservableObject, IAsyncDisposable
{
    static readonly string[] FileChangingTools = ["Write", "Edit", "MultiEdit", "NotebookEdit", "Bash", "PowerShell", "Patch"];

    static readonly ClaudeModelChoice[] DefaultModels =
    [
        new("default", "Default (recommended)", null),
        new("opus", "Opus", null),
        new("sonnet", "Sonnet", null),
        new("haiku", "Haiku", null),
    ];

    readonly Settings _settings;
    readonly Func<string> _workingDirectory;
    readonly Func<ClaudeEditorContext?> _editorContext;
    readonly Func<IEnumerable<string>> _projectFiles;
    readonly Func<string?> _findCli;
    readonly Dictionary<string, ToolChatItem> _tools = [];
    readonly DispatcherTimer _timer;
    IAgentSession? _session;
    Task<IAgentSession>? _starting;
    string? _sessionCwd;
    string? _resumeId;
    DateTime _turnStarted;
    int _tokens;
    bool _thinking;
    string _streamingMessage = "";
    bool _compacting;
    bool _interrupting;
    string? _pendingModelCommand;
    bool _changingModeFromCli;

    public ClaudeViewModel(Settings settings, Func<string> workingDirectory, Func<ClaudeEditorContext?> editorContext,
        Func<IEnumerable<string>> projectFiles, Func<string?>? findCli = null)
    {
        _settings = settings;
        _workingDirectory = workingDirectory;
        _editorContext = editorContext;
        _projectFiles = projectFiles;
        _findCli = findCli ?? ClaudeCli.FindExecutable;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => UpdateStatus();
        foreach (var model in DefaultModels)
            Models.Add(model);
        SelectedModel = Models.FirstOrDefault(m => m.Value == settings.ClaudeModel) ?? Models[0];
        PermissionMode = KnownMode(settings.ClaudePermissionMode);
        // A folder may be trusted no longer (Settings).
        settings.Saved += () => Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(IsFolderTrusted)));
        Effort = settings.ClaudeEffort;
        RefreshModes();
        RefreshEffortSteps();
        LoadAccounts();
        Items.CollectionChanged += (_, e) =>
        {
            OnPropertyChanged(nameof(IsEmpty));
            // A card says it of the panel's agent.
            foreach (var item in e.NewItems?.OfType<ChatItem>() ?? [])
                item.Agent = AgentName;
            TrackSubagents(e);
        };
        Attachments.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasAttachments));
            SendCommand.NotifyCanExecuteChanged();
        };
        CheckCli();
    }

    public ObservableCollection<ChatItem> Items { get; } = [];

    /// <summary>The model the CLI said the session runs on.</summary>
    string? _sessionModel;

    public ObservableCollection<ClaudeConversation> History { get; } = [];

    public ObservableCollection<ClaudeModelChoice> Models { get; } = [];

    public ObservableCollection<ClaudeCommand> Commands { get; } = [];

    public ObservableCollection<ClaudeSuggestion> Suggestions { get; } = [];

    /// <summary>Images waiting to go with the next prompt.</summary>
    public ObservableCollection<ClaudeAttachment> Attachments { get; } = [];

    /// <summary>Why the last file could not be attached.</summary>
    [ObservableProperty]
    public partial string? AttachmentError { get; set; }

    public bool IsEmpty => Items.Count == 0;

    /// <summary>Open a file (and line) in the editor.</summary>
    public event Action<string, int?>? OpenFileRequested;

    /// <summary>Show a proposed change side by side: path, current text, proposed text.</summary>
    public event Action<string, string, string>? DiffRequested;

    /// <summary>Claude changed files (or may have, through Bash): reload editors and Git status.</summary>
    public event Action? FilesChanged;

    /// <summary>Claude is waiting for the user: bring the tool window forward.</summary>
    public event Action? AttentionRequested;

    public event Action? FocusInputRequested;

    /// <summary>A web link in an answer was clicked.</summary>
    public event Action<string>? OpenUrlRequested;

    /// <summary>A session started without the variables of Karvon's environment that hold a secret: their names.</summary>
    public event Action<IReadOnlyList<string>>? VariablesHidden;

    /// <summary>
    /// The host's own tools for Claude (Karvon: the Database Explorer's data sources and the Docker engine), given to each CLI
    /// it starts; null for none.
    /// </summary>
    public ClaudeToolServer? Tools
    {
        get => _toolServer;
        set
        {
            _toolServer = value;
            // What the user's rules ask for and Claude Code did not ask (Bypass permissions, auto mode): asked on a card here.
            if (value is not null)
            {
                value.Ask = AskAboutToolAsync;
                value.Trusted = caller => WorkspaceTrust.IsTrusted(_settings.TrustedFolders, (caller as IAgentSession)?.WorkingDirectory ?? _workingDirectory());
            }
        }
    }

    ClaudeToolServer? _toolServer;

    /// <summary>For a session's folder: a file of MCP servers the session gets beside its own (--mcp-config), or null.</summary>
    public Func<string, string?>? McpServers { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCliMissing))]
    public partial string? CliPath { get; set; }

    public bool IsCliMissing => CliPath is null;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    public partial string Prompt { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStop))]
    public partial bool IsRunning { get; set; }

    public bool CanStop => IsRunning;

    [ObservableProperty]
    public partial string StatusText { get; set; } = "";

    /// <summary>"default" (ask before edits), "acceptEdits", "plan", "auto" or "bypassPermissions".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ModeLabel), nameof(ModeIcon))]
    public partial string PermissionMode { get; set; } = "default";

    public string ModeLabel => AllModes.FirstOrDefault(m => m.Value == PermissionMode).Label ?? "Manual";

    public string ModeIcon => AllModes.FirstOrDefault(m => m.Value == PermissionMode).Icon ?? "Hand";

    [ObservableProperty]
    public partial ClaudeModelChoice? SelectedModel { get; set; }

    [ObservableProperty]
    public partial bool IncludeContext { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEditorContext), nameof(ContextLabel))]
    public partial ClaudeEditorContext? EditorContext { get; set; }

    public bool HasEditorContext => EditorContext is not null;

    public string ContextLabel => EditorContext?.Label ?? "";

    [ObservableProperty]
    public partial bool IsHistoryOpen { get; set; }

    /// <summary>Signed-in account, from the CLI ("Claude Pro · name@example.com").</summary>
    [ObservableProperty]
    public partial string? Account { get; set; }

    /// <summary>The conversation id, once the CLI started one.</summary>
    public string? SessionId => _session?.SessionId ?? _resumeId;

    // ---- Lifecycle -----------------------------------------------------------------------------------------

    [RelayCommand]
    public void CheckCli() => CliPath = _backend is { } backend ? backend.Find() : _findCli();

    /// <summary>The running CLI for the current folder, starting it once even when asked twice (warm-up, then Send).</summary>
    Task<IAgentSession> EnsureSessionAsync()
    {
        var cwd = _workingDirectory();
        if (_session is { HasExited: false } running && _sessionCwd == cwd)
            return Task.FromResult(running);
        return _starting ??= StartSessionAsync(cwd);
    }

    /// <summary>The running Claude Code CLI: what only it has (its usage, its MCP servers, Remote Control) needs it.</summary>
    async Task<ClaudeSession> EnsureClaudeSessionAsync() =>
        await EnsureSessionAsync() as ClaudeSession ?? throw new InvalidOperationException("Only Claude Code has this.");

    bool _toldSandboxFailed;

    /// <summary>
    /// A command of Claude's shell failed because its sandbox could not start (bubblewrap, or the user namespace Claude Code
    /// makes in it): said once a conversation, with what to do, instead of Claude going round it outside the sandbox unseen.
    /// </summary>
    void ToldSandboxFailed(ClaudeToolResults results)
    {
        if (_toldSandboxFailed || !results.Results.Any(r => r.IsError && (r.Content.Contains("apply-seccomp:", StringComparison.Ordinal)
            || r.Content.Contains("bwrap: ", StringComparison.Ordinal))))
            return;
        _toldSandboxFailed = true;
        var problem = ClaudeSandbox.Problem() ?? "its sandbox could not start (see Claude's error above).";
        Items.Add(new NoticeChatItem(L.F("Claude's shell cannot run its commands here: {0}", problem), isError: true));
    }

    async Task<IAgentSession> StartSessionAsync(string cwd)
    {
        try
        {
            if (_backend is { } backend)
                return await StartAgentAsync(backend, cwd);
            await StopSessionAsync();
            // On Windows Claude Code's sandbox runs in WSL2: Claude Code starts there (what stops it, said below).
            ClaudeWsl.Target? wsl = null;
            if (OperatingSystem.IsWindows() && (_settings.ClaudeSandbox || _settings.StrictSandbox))
                (wsl, _) = await ClaudeWsl.PrepareAsync(CancellationToken.None);
            // Karvon's strict sandbox: Claude Code does not start without it.
            if (_settings.StrictSandbox && ClaudeSandbox.Problem() is { } strict)
                throw new InvalidOperationException($"Karvon's sandbox cannot start here, so Claude Code is not started: {strict} "
                    + "Or turn the strict sandbox off (MCP Servers > karvon).");
            var session = await ClaudeSession.StartAsync(new ClaudeStartOptions(CliPath!, cwd, SelectedModel?.Value, PermissionMode, _resumeId, SelectedAccount, Tools, McpServersFor(cwd),
                _settings.ClaudeKeepSecretsAway, _settings.ClaudeSandbox, WorkspaceTrust.IsTrusted(_settings.TrustedFolders, cwd),
                Path.Combine(Settings.ConfigDirectory, "audit"), _settings.ClaudeScanRequests,
                _settings.SandboxFor(cwd, ClaudeSandbox.ShellSnapshots(SelectedAccount?.ConfigDirectory ?? ClaudeCli.ConfigDirectory),
                    wsl is null ? null : [wsl.Unc(wsl.Home)], WorkspaceFolders()), wsl, _settings.ClaudeCompactWindow, WorkspaceFolders()));
            session.Event += ev => Dispatcher.UIThread.Post(() => Handle(session, ev));
            _session = session;
            _sessionCwd = cwd;
            OnPropertyChanged(nameof(IsFolderTrusted));
            OnPropertyChanged(nameof(AuditFile));
            if (session.HiddenVariables.Count > 0)
                VariablesHidden?.Invoke(session.HiddenVariables);
            if (_settings.ClaudeSandbox && !_settings.StrictSandbox && ClaudeSandbox.Problem() is { } problem)
                Items.Add(new NoticeChatItem(L.T("Claude's shell is not in a sandbox here: ") + problem, isError: true));
            if (session.GatewayProblem is { } gateway)
                Items.Add(new NoticeChatItem(L.T("Karvon's gateway could not start, so Claude Code talks to the API directly this time: ") + gateway, isError: true));
            ApplyInitialization(session.Initialization);
            await ApplySessionSettingsAsync(session);
            _ = RefreshLimitsAsync(session);
            ResumeRemoteControl(session);
            return session;
        }
        finally
        {
            _starting = null;
        }
    }

    /// <summary>
    /// Starts the CLI when the panel is shown, as the VS Code extension does, so slash commands and models are
    /// there before the first prompt. Initializing does not call the model.
    /// </summary>
    public void WarmUp()
    {
        if (CliPath is null || _session is not null || _starting is not null)
            return;
        _ = WarmUpAsync();
    }

    async Task WarmUpAsync()
    {
        try
        {
            await EnsureSessionAsync();
        }
        catch (Exception)
        {
            // Reported when the user sends a prompt.
        }
    }

    void ApplyInitialization(JsonElement init)
    {
        if (init.ValueKind != JsonValueKind.Object)
            return;
        if (init.TryGetProperty("models", out var models) && models.ValueKind == JsonValueKind.Array && models.GetArrayLength() > 0)
        {
            var selected = SelectedModel?.Value;
            var list = models.EnumerateArray()
                .Select(m => new ClaudeModelChoice(ClaudeJson.Str(m, "value") ?? "", ClaudeJson.Str(m, "displayName") ?? ClaudeJson.Str(m, "value") ?? "",
                    ClaudeJson.Str(m, "description"), ClaudeJson.Bool(m, "supportsEffort"),
                    m.TryGetProperty("supportedEffortLevels", out var levels) && levels.ValueKind == JsonValueKind.Array
                        ? levels.EnumerateArray().Select(l => l.GetString() ?? "").Where(l => l.Length > 0).ToList()
                        : null,
                    ClaudeJson.Bool(m, "supportsAutoMode"))
                {
                    ContextWindow = m.TryGetProperty("contextWindow", out var window) && window.TryGetInt32(out var size) && size > 0 ? size : null,
                    // Null for a provider whose windows are not the user's to choose.
                    MaxContextWindow = m.TryGetProperty("maxContextWindow", out var most) && most.ValueKind == JsonValueKind.Number && most.TryGetInt32(out var largest) && largest > 0 ? largest : null,
                })
                .Where(m => m.Value.Length > 0)
                .ToList();
            Models.Clear();
            foreach (var model in list)
                Models.Add(model);
            _changingModeFromCli = true;
            // The one chosen, else the one the agent answers with now (another agent's), else the first.
            SelectedModel = Models.FirstOrDefault(m => m.Value == selected) ?? Models.FirstOrDefault(m => m.Value == ClaudeJson.Str(init, "currentModel"))
                ?? Models.FirstOrDefault();
            _changingModeFromCli = false;
        }
        if (init.TryGetProperty("account", out var accountInfo))
            _account = accountInfo.Clone();
        if (init.TryGetProperty("commands", out var commands) && commands.ValueKind == JsonValueKind.Array)
        {
            Commands.Clear();
            foreach (var c in commands.EnumerateArray())
                if (ClaudeJson.Str(c, "name") is { Length: > 0 } name && !name.StartsWith("__", StringComparison.Ordinal))
                    Commands.Add(new ClaudeCommand(name, ClaudeJson.Str(c, "description") ?? "", ClaudeJson.Str(c, "argumentHint")));
            // Karvon's own, as the VS Code extension has it (headless, the CLI does not list it).
            if (ClaudeJson.Bool(init, "remote_control_available") && Commands.All(c => c.Name != "remote-control"))
                Commands.Add(RemoteControlCommand());
        }
        if (init.TryGetProperty("account", out var account))
            Account = string.Join(" · ", new[] { ClaudeJson.Str(account, "subscriptionType"), ClaudeJson.Str(account, "email") }.Where(s => s is { Length: > 0 }));
    }

    async Task StopSessionAsync()
    {
        if (_session is not { } session)
            return;
        _resumeId = session.SessionId ?? _resumeId;
        _session = null;
        OnPropertyChanged(nameof(AuditFile));
        _backgroundTasks = 0;
        if (_remoteSession == session)
            ClearRemoteControl();
        await session.DisposeAsync();
    }

    /// <summary>The solution changed: conversations belong to a folder, so start a fresh one there.</summary>
    public async Task OnWorkingDirectoryChangedAsync()
    {
        if (_sessionCwd == _workingDirectory() || _session is null && Items.Count == 0)
            return;
        await ResetAsync();
        _sessionCwd = null;
    }

    public void RequestFocus() => FocusInputRequested?.Invoke();

    public async ValueTask DisposeAsync()
    {
        _timer.Stop();
        _limitsTimer?.Stop();
        await StopSessionAsync();
        await StopBackgroundAsync();
    }

    // ---- Sending -------------------------------------------------------------------------------------------

    bool CanSend => Prompt.Trim().Length > 0 || Attachments.Count > 0;

    public bool HasAttachments => Attachments.Count > 0;

    [RelayCommand(CanExecute = nameof(CanSend))]
    public async Task Send()
    {
        var text = Prompt.Trim();
        if (text.Length == 0 && Attachments.Count == 0)
            return;
        if (text is "/clear" or "/new")
        {
            Prompt = "";
            await NewConversationAsync();
            return;
        }
        CheckCli();
        if (CliPath is null)
            return;
        if (IsSlashCommand(text) && await HandleLocalCommandAsync(text))
        {
            Prompt = "";
            Suggestions.Clear();
            return;
        }
        Prompt = "";
        Suggestions.Clear();
        IsHistoryOpen = false;
        IsAccountsOpen = false;
        IsModesOpen = false;
        AttachmentError = null;
        // A slash command goes on its own; attachments wait for the next prompt.
        var isCommand = IsSlashCommand(text);
        var images = isCommand ? [] : Attachments.ToList();
        if (!isCommand)
            Attachments.Clear();
        var context = IncludeContext && !isCommand ? _editorContext() : null;
        // A secret in the prompt, or in the selection that goes with it, waits for the user's say before it goes.
        if (!isCommand && _settings.ClaudeKeepSecretsAway
            && Redaction.Find(text + "\n" + context?.SelectedText) is { Count: > 0 } found)
        {
            Items.Add(new SecretCheckChatItem(text, context, images, found, AgentName));
            return;
        }
        await SendPromptAsync(text, context, images, isCommand);
    }

    async Task SendPromptAsync(string text, ClaudeEditorContext? context, IReadOnlyList<ClaudeAttachment> images, bool isCommand, bool remote = false)
    {
        Items.Add(new UserChatItem(text, context?.Label, images) { IsRemote = remote });
        _pendingModelCommand = isCommand && text.StartsWith("/model ", StringComparison.Ordinal) ? text[7..].Trim() : null;
        BeginTurn();
        try
        {
            var session = await EnsureSessionAsync();
            Remote?.Prompted(this, session, RemoteKind, text);
            // Another agent's conversation: Karvon's transcript keeps the prompt (the agent does not tell it back).
            if (_transcripts.TryGetValue(session, out var transcript))
                transcript.Prompt(text, images.Select(i => i.ToImage()));
            if (isCommand)
                await session.SendCommandAsync(text);
            else
                // A Postman environment mentioned (@file) stays a name: the CLI would put its text in by itself.
                await session.SendUserMessageAsync(SealedFiles.Unmention(text, _workingDirectory()), context is null ? null : [ContextBlock(context)], images.Select(i => i.ToImage()));
        }
        catch (Exception ex)
        {
            // Whatever goes wrong, the panel reports it; an exception out of a command would bring the IDE down.
            EndTurn();
            Items.Add(new NoticeChatItem(Say("Claude Code could not be started: ") + ex.Message, isError: true));
        }
    }

    /// <summary>The held prompt goes, its secrets hidden (each by what it is) in it and in the selection that goes with it.</summary>
    [RelayCommand]
    async Task SendHidden(SecretCheckChatItem? item)
    {
        if (item is not { IsPending: true })
            return;
        item.IsResolved = true;
        item.Outcome = "Sent with the secrets hidden.";
        var context = item.Context is { SelectedText: { } selected } c ? c with { SelectedText = Redaction.Text(selected) } : item.Context;
        await SendPromptAsync(Redaction.Text(item.Text), context, item.Images, isCommand: false);
    }

    /// <summary>The held prompt goes as the user wrote it.</summary>
    [RelayCommand]
    async Task SendAsIs(SecretCheckChatItem? item)
    {
        if (item is not { IsPending: true })
            return;
        item.IsResolved = true;
        item.Outcome = "Sent as it is.";
        await SendPromptAsync(item.Text, item.Context, item.Images, isCommand: false);
    }

    /// <summary>The held prompt does not go: it is back in the prompt box, its images attached again.</summary>
    [RelayCommand]
    void DontSend(SecretCheckChatItem? item)
    {
        if (item is not { IsPending: true })
            return;
        item.IsResolved = true;
        item.Outcome = "Not sent.";
        Prompt = item.Text;
        foreach (var image in item.Images)
            Attachments.Add(image);
        FocusInputRequested?.Invoke();
    }

    /// <summary>"/name args" with no line breaks, as Claude Code reads slash commands.</summary>
    internal static bool IsSlashCommand(string text) =>
        text.Length > 1 && text[0] == '/' && char.IsLetter(text[1]) && !text.Contains('\n');

    /// <summary>The editor context, appended to the prompt like the VS Code extension's selection context.</summary>
    internal static string ContextBlock(ClaudeEditorContext context)
    {
        var sb = new StringBuilder("<ide_context>\nThe user has ").Append(context.FilePath).Append(" open in the editor");
        if (context.StartLine is { } start && context.EndLine is { } end && context.SelectedText is { Length: > 0 } selected)
        {
            sb.Append($" and selected lines {start}-{end}:\n```\n").Append(selected.TrimEnd('\n')).Append("\n```");
        }
        else
        {
            sb.Append('.');
        }
        return sb.Append("\n</ide_context>").ToString();
    }


    [RelayCommand]
    async Task Stop()
    {
        if (_session is not { } session || !IsRunning)
            return;
        CancelPendingCards("Cancelled");
        _interrupting = true;
        try
        {
            await session.InterruptAsync();
        }
        catch (InvalidOperationException)
        {
        }
    }

    [RelayCommand]
    public async Task NewConversationAsync()
    {
        _toldSandboxFailed = false;
        await ResetAsync();
        FocusInputRequested?.Invoke();
    }

    /// <summary>
    /// A session still starting (the panel's warm-up) has started, or failed, before the conversation changes: else it would
    /// come up afterwards as the next conversation's (another agent's, too).
    /// </summary>
    async Task SettleStartingAsync()
    {
        if (_starting is not { } starting)
            return;
        try
        {
            await starting;
        }
        catch (Exception)
        {
            // One that failed to start leaves nothing to stop.
        }
    }

    async Task ResetAsync()
    {
        await SettleStartingAsync();
        // A conversation Claude is working on keeps working in the background.
        if (!MoveToBackground())
            await StopSessionAsync();
        _resumeId = null;
        EndTurn();
        Items.Clear();
        _tools.Clear();
        IsHistoryOpen = false;
        ContextTokens = null;
    }

    void BeginTurn()
    {
        IsRunning = true;
        CompactCommand.NotifyCanExecuteChanged();
        ShowContextCommand.NotifyCanExecuteChanged();
        _turnStarted = DateTime.Now;
        _tokens = 0;
        _thinking = false;
        _compacting = false;
        UpdateStatus();
        _timer.Start();
    }

    void EndTurn()
    {
        IsRunning = false;
        _compacting = false;
        _timer.Stop();
        StatusText = "";
        CompactCommand.NotifyCanExecuteChanged();
        ShowContextCommand.NotifyCanExecuteChanged();
    }

    void UpdateStatus()
    {
        if (!IsRunning)
            return;
        var waiting = Items.Any(i => i is PermissionChatItem { IsPending: true } or QuestionChatItem { IsPending: true } or PlanChatItem { IsPending: true });
        var verb = waiting ? "Waiting for you" : _compacting ? "Compacting the conversation" : _thinking ? "Thinking" : "Working";
        var seconds = (int)(DateTime.Now - _turnStarted).TotalSeconds;
        StatusText = _tokens > 0 ? $"{verb}... ({seconds}s · {FormatTokens(_tokens)} tokens)" : $"{verb}... ({seconds}s)";
    }

    static string FormatTokens(int n) => n >= 1000 ? $"{n / 1000.0:0.0}k" : n.ToString();

    // ---- Events from the CLI -------------------------------------------------------------------------------

    void Handle(IAgentSession session, ClaudeEvent ev)
    {
        Report(session, ev);
        if (session != _session)
        {
            HandleInBackground(session, ev);
            return;
        }
        Apply(ev, live: true);
    }

    /// <summary>Applies one event to the conversation; <paramref name="live"/> is false when replaying a saved transcript.</summary>
    void Apply(ClaudeEvent ev, bool live)
    {
        // A turn the CLI starts by itself (to take up what a background task reported) is a turn as any other.
        if (live && !IsRunning && ev is ClaudeBlockStart or ClaudeAssistant { ParentToolUseId: null } or ClaudeCompaction { Result: null })
            BeginTurn();
        switch (ev)
        {
            case ClaudeInit init:
                _resumeId = init.SessionId;
                _sessionModel = init.Model;
                OnPropertyChanged(nameof(SessionId));
                break;

            case ClaudeUserText user when user.ParentToolUseId is null && user.Text.StartsWith("[Request interrupted", StringComparison.Ordinal):
                // The CLI records an interrupt as a user turn; live, the result already says so.
                if (!live)
                    Items.Add(new NoticeChatItem("Interrupted.", isError: false));
                break;

            case ClaudeUserText when live:
                // Prompts are shown as they are sent; anything else the CLI echoes as a user turn is bookkeeping.
                break;

            case ClaudeRemotePrompt remote:
                ApplyRemotePrompt(remote);
                break;

            case ClaudePermissionCancelled cancelled:
                ApplyAnsweredElsewhere(cancelled.RequestId, cancelled.Outcome ?? "Answered on another device");
                break;

            case ClaudeModeChanged modeChanged when KnownMode(modeChanged.Mode) != PermissionMode:
                // Changed on claude.ai, or by the CLI itself (an approved plan).
                SetModeFromCli(modeChanged.Mode);
                break;

            case ClaudeBridgeState bridge:
                ApplyBridgeState(bridge);
                break;

            case ClaudeUserText user when user.ParentToolUseId is null:
                var text = ClaudeHistory.StripContext(user.Text);
                var images = user.Images.Select((image, i) => new ClaudeAttachment($"image {i + 1}", image.MediaType, SafeBase64(image.Base64))).ToList();
                if (text.Length > 0 || images.Count > 0)
                    Items.Add(new UserChatItem(text, user.Text.Contains("<ide_context>", StringComparison.Ordinal) ? "editor context" : null, images));
                break;

            case ClaudeAssistant subagent when subagent.ParentToolUseId is { } parentId:
                // A subagent's own steps go under its Agent / Task call.
                if (_tools.TryGetValue(parentId, out var agent))
                    foreach (var block in subagent.Blocks.OfType<ClaudeToolUseBlock>())
                    {
                        var step = BuildTool(block, live);
                        _tools[block.Id] = step;
                        agent.AddChild(step);
                    }
                break;

            case ClaudeMessageStart started:
                _streamingMessage = started.MessageId;
                break;

            case ClaudeBlockStart start:
                _thinking = start.BlockType == "thinking";
                // Claude answers again: a compaction that did not say how it ended is over.
                _compacting = false;
                if (start.BlockType == "text")
                    Items.Add(new TextChatItem("") { StreamKey = StreamKey(start.MessageId, start.Index) });
                UpdateStatus();
                break;

            case ClaudeBlockDelta delta:
                var key = StreamKey(delta.MessageId, delta.Index);
                if (delta.Kind == "text" && Items.OfType<TextChatItem>().LastOrDefault(t => t.StreamKey == key) is { } streaming)
                {
                    streaming.Text += delta.Text;
                }
                else if (delta.Kind == "thinking" && delta.Text.Length > 0)
                {
                    if (Items.OfType<ThinkingChatItem>().LastOrDefault(t => t.StreamKey == key) is { } thinking)
                        thinking.Text += delta.Text;
                    else
                        Items.Add(new ThinkingChatItem(delta.Text) { StreamKey = key });
                }
                break;

            case ClaudeContextUsage usage when live:
                ContextTokens = usage.Tokens;
                if (usage.Window is { } window)
                    ContextWindow = window;
                break;

            case ClaudeTokens tokens:
                _tokens = Math.Max(_tokens, tokens.OutputTokens);
                UpdateStatus();
                break;

            case ClaudeAssistant assistant when assistant.ParentToolUseId is null:
                foreach (var block in assistant.Blocks)
                    AddBlock(assistant.MessageId, block, live);
                _thinking = false;
                break;

            case ClaudeToolResults results:
                var changed = false;
                ToldSandboxFailed(results);
                foreach (var result in results.Results)
                {
                    if (!_tools.TryGetValue(result.ToolUseId, out var tool))
                        continue;
                    // What the result says of a subagent: how long it took, its tokens; one gone to the background runs on.
                    if (results.Subagent is { } outcome && results.Results.Count == 1 && tool.Subagent is { } run)
                        run.Apply(outcome);
                    var redirect = result.IsError ? ClaudeSession.RedirectOf(result.Content) : null;
                    tool.State = redirect is not null ? ToolState.Redirected : result.IsError ? ToolState.Error : ToolState.Done;
                    // What others wrote, as Claude got it marked: the text shown, and what in it reads as instructions to Claude.
                    var content = redirect ?? result.Content;
                    if (OutsideText.Read(content) is { } outside)
                    {
                        content = outside.Text;
                        if (OutsideText.Find(content) is { Count: > 0 } found)
                            tool.Instructions = $"Text in {outside.Source} reads as instructions to Claude, which was told not to follow them: "
                                + string.Join("; ", found.Select(f => $"«{f}»"));
                    }
                    tool.Result = content;
                    if (result.Images is { Count: > 0 } pictures)
                        tool.Pictures = [.. pictures.Select((picture, i) => new ClaudeAttachment(
                            pictures.Count == 1 ? Path.GetFileName(tool.FilePath ?? "image") : $"image {i + 1}", picture.MediaType, SafeBase64(picture.Base64)))];
                    tool.Summary = tool.WasDenied ? "Denied by you" : redirect is not null ? "Not run: Karvon has a tool for this" : Summarize(tool, content, result.IsError);
                    foreach (var step in tool.Children.Where(c => c.IsRunning))
                        step.State = ToolState.Done;
                    if (tool.Subagent is { IsBackground: false } stopped && result.IsError && result.Content.StartsWith("[Request interrupted", StringComparison.Ordinal))
                        stopped.Status = SubagentStatus.Stopped;
                    changed |= !result.IsError && FileChangingTools.Contains(tool.Name);
                }
                if (changed && live)
                    FilesChanged?.Invoke();
                break;

            case ClaudePermissionRequest request when PermissionMode == "plan" && Tools?.Plan(request.ToolName, request.Input) is { Access: ToolAccess.Write or ToolAccess.Destructive }:
                // Planning changes nothing: a database or container change waits for the plan to be accepted.
                _ = RespondAsync(request, ClaudePermissionDecision.Deny(
                    "Plan mode: Karvon does not change databases or containers while Claude plans. Put the change in the plan for the user instead."), "plan mode");
                break;

            case ClaudePermissionRequest request:
                AddPermissionCard(request);
                UpdateStatus();
                AttentionRequested?.Invoke();
                if (live)
                    ExpireUnanswered(request);
                break;

            case ClaudeNotice { Text: "Conversation compacted" }:
                Items.Add(new CompactChatItem());
                ContextTokens = null;
                break;

            case ClaudeCompactSummary summary:
                // The boundary comes first; its summary folds under it.
                if (Items.Count > 0 && Items[^1] is CompactChatItem { HasSummary: false } compacted)
                    compacted.Summary = summary.Text;
                else
                    Items.Add(new CompactChatItem { Summary = summary.Text });
                break;

            case ClaudeNotice notice:
                Items.Add(new NoticeChatItem(notice.Text, notice.IsError));
                break;

            case ClaudeRateLimits limits when live:
                ApplyRateLimits(limits);
                break;

            case ClaudeTask task when task.ToolUseId is { } taskTool && _tools.TryGetValue(taskTool, out var owner) && owner.Subagent is { } subagentRun:
                subagentRun.Apply(task);
                break;

            case ClaudeBackgroundTasks tasks when live:
                _backgroundTasks = tasks.Descriptions.Count;
                break;

            case ClaudeCompaction compaction when live:
                // A compaction writes a summary of the whole conversation, which takes a while: the status line says so
                // meanwhile, and a failure is shown.
                _compacting = compaction.Result is null;
                UpdateStatus();
                if (compaction.Result == "failed")
                    Items.Add(new NoticeChatItem(compaction.Error is { Length: > 0 } error
                        ? "Compacting the conversation failed: " + error
                        : "Compacting the conversation failed.", isError: true));
                break;

            case ClaudeResult result:
                _resumeId = result.SessionId ?? _resumeId;
                if (result.ContextTokens is { } contextTokens)
                    ContextTokens = contextTokens;
                if (result.ContextWindow is { } contextWindow)
                    ContextWindow = contextWindow;
                CancelPendingCards("Cancelled");
                // Drop text blocks that never received content (a stream cut short).
                foreach (var empty in Items.OfType<TextChatItem>().Where(t => t.Text.Length == 0).ToList())
                    Items.Remove(empty);
                if (result.IsError || result.Subtype != "success")
                {
                    // The CLI appends internal diagnostics ("[ede_diagnostic] ...") to an execution error.
                    var detail = string.Join("\n", (result.Text ?? "").Split('\n')
                        .Where(l => l.Trim().Length > 0 && !l.TrimStart().StartsWith("[ede_diagnostic]", StringComparison.Ordinal)));
                    var message = result.Subtype switch
                    {
                        "error_max_turns" => Say("Claude stopped: the maximum number of turns was reached."),
                        "error_during_execution" when _interrupting || detail.Length == 0 => "Interrupted.",
                        _ => detail.Length > 0 ? detail : Say("Claude Code reported an error."),
                    };
                    // The CLI often sends the error as an answer too ("Your organization has disabled..."): show it once, as an error.
                    if (Items.LastOrDefault() is TextChatItem echoed && echoed.Text.Trim() == message.Trim())
                        Items.Remove(echoed);
                    Items.Add(new NoticeChatItem(message, isError: message != "Interrupted."));
                }
                else if (_backend is null && _pendingModelCommand is { } model && Models.FirstOrDefault(m => m.Value == model) is { } choice)
                {
                    // "/model sonnet" switched the CLI's model; keep the picker in step without sending it again.
                    _changingModeFromCli = true;
                    SelectedModel = choice;
                    _changingModeFromCli = false;
                    _settings.ClaudeModel = choice.Value;
                    _settings.Save();
                }
                // The answer, to be copied whole.
                AnswerChatItem.AddTo(Items, Math.Max(0, Items.Count - 1));
                _interrupting = false;
                _pendingModelCommand = null;
                if (live)
                    ContinueAfterLimit(result);
                if (live)
                    Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                    {
                        AfterTurnForFolders();
                        AfterTurnForMessages();
                    }, Avalonia.Threading.DispatcherPriority.Background);
                foreach (var tool in _tools.Values.Where(t => t.IsRunning))
                {
                    tool.State = ToolState.Error;
                    // The turn ended under it (interrupted): stopped, not failed.
                    if (tool.Subagent is { IsBackground: false } cut)
                        cut.Status = SubagentStatus.Stopped;
                }
                EndTurn();
                break;

            case ClaudeExited exited:
                _session = null;
                // Its background subagents ended with it.
                foreach (var run in _tools.Values.Select(t => t.Subagent).OfType<SubagentRun>().Where(r => r.IsRunning))
                    run.Status = SubagentStatus.Stopped;
                OnPropertyChanged(nameof(AuditFile));
                _backgroundTasks = 0;
                ClearRemoteControl();
                if (IsRunning || exited.ExitCode != 0)
                {
                    var tail = string.Join("\n", exited.Stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries).TakeLast(4));
                    Items.Add(new NoticeChatItem(Say($"Claude Code stopped (exit code {exited.ExitCode}).") + $"{(tail.Length > 0 ? "\n" + tail : "")}", isError: true));
                }
                CancelPendingCards("Cancelled");
                EndTurn();
                break;
        }
    }

    /// <summary>Which streamed block an event is about: its response's id, as the event says or as the response's start said.</summary>
    string StreamKey(string messageId, int index) => $"{(messageId.Length > 0 ? messageId : _streamingMessage)}:{index}";

    void AddBlock(string messageId, ClaudeBlock block, bool live)
    {
        switch (block)
        {
            case ClaudeTextBlock text when text.Text.Trim().Length > 0:
                // The streamed copy of this block gets its final text; otherwise (replay, no streaming) add it. Its id may have
                // told nothing (a response whose stream had none): then a copy still streaming with this very text is the one.
                if ((Items.OfType<TextChatItem>().FirstOrDefault(t => t.StreamKey?.StartsWith(messageId + ":", StringComparison.Ordinal) == true)
                    ?? Items.OfType<TextChatItem>().FirstOrDefault(t => t.StreamKey is not null && t.Text == text.Text)) is { } streamed)
                {
                    streamed.Text = text.Text;
                    streamed.StreamKey = null;
                }
                else
                {
                    Items.Add(new TextChatItem(text.Text));
                }
                break;
            case ClaudeThinkingBlock thinking when thinking.Text.Trim().Length > 0:
                if (Items.OfType<ThinkingChatItem>().FirstOrDefault(t => t.StreamKey?.StartsWith(messageId + ":", StringComparison.Ordinal) == true) is { } streamedThought)
                {
                    streamedThought.Text = thinking.Text;
                    streamedThought.StreamKey = null;
                }
                else
                {
                    Items.Add(new ThinkingChatItem(thinking.Text));
                }
                break;
            case ClaudeToolUseBlock tool when tool.Name is not ("AskUserQuestion" or "ExitPlanMode"):
                var item = BuildTool(tool, live);
                _tools[tool.Id] = item;
                Items.Add(item);
                break;
        }
    }

    // ---- Tool calls ----------------------------------------------------------------------------------------

    string Relative(string? path) => path is null ? "" : RelativeTo(_sessionCwd ?? _workingDirectory(), path);

    /// <summary>The host's file of MCP servers for a session; a file that cannot be written leaves them out.</summary>
    string? McpServersFor(string cwd)
    {
        try
        {
            return McpServers?.Invoke(cwd);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>A path inside <paramref name="folder"/> relative to it; any other path as it is.</summary>
    internal static string RelativeTo(string folder, string path)
    {
        // Windows paths ignore case (and take either separator); Linux paths keep theirs.
        var comparison = Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return path.Length > folder.Length + 1 && path.StartsWith(folder, comparison)
            && (path[folder.Length] == Path.DirectorySeparatorChar || path[folder.Length] == Path.AltDirectorySeparatorChar)
            ? path[(folder.Length + 1)..]
            : path;
    }

    /// <summary>A file as an @mention says it: relative to the folder, with '/' (as Claude Code writes its own, on Windows too).</summary>
    internal static string MentionOf(string folder, string path) =>
        OperatingSystem.IsWindows() ? RelativeTo(folder, path).Replace('\\', '/') : RelativeTo(folder, path);

    static string FirstLine(string? text, int max = 100)
    {
        var line = (text ?? "").Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
        return line.Length > max ? line[..(max - 3)] + "..." : line;
    }

    ToolChatItem BuildTool(ClaudeToolUseBlock tool, bool live)
    {
        var input = tool.Input;
        string? Str(string name) => ClaudeJson.Str(input, name);
        switch (tool.Name)
        {
            case "Read":
                return new ToolChatItem(tool.Id, tool.Name, "Read", Relative(Str("file_path")), Str("file_path"));
            case "Write":
            {
                var path = Str("file_path");
                var content = Str("content") ?? "";
                var before = live && path is not null && File.Exists(path) ? SafeRead(path) : null;
                return new ToolChatItem(tool.Id, tool.Name, "Write", Relative(path), path)
                {
                    Diff = before is null ? UnifiedDiff.Added(content, 60) : UnifiedDiff.Compute(before, content, maxLines: 60),
                };
            }
            case "Edit":
            {
                var path = Str("file_path");
                return new ToolChatItem(tool.Id, tool.Name, "Update", Relative(path), path)
                {
                    Diff = UnifiedDiff.Compute(Str("old_string") ?? "", Str("new_string") ?? "", context: 1, maxLines: 60),
                };
            }
            case "MultiEdit":
            {
                var path = Str("file_path");
                var diff = new List<DiffLine>();
                if (input.TryGetProperty("edits", out var edits) && edits.ValueKind == JsonValueKind.Array)
                    foreach (var edit in edits.EnumerateArray())
                    {
                        if (diff.Count > 0)
                            diff.Add(new DiffLine(DiffLineKind.Gap, "..."));
                        diff.AddRange(UnifiedDiff.Compute(ClaudeJson.Str(edit, "old_string") ?? "", ClaudeJson.Str(edit, "new_string") ?? "", context: 1, maxLines: 30));
                    }
                return new ToolChatItem(tool.Id, tool.Name, "Update", Relative(path), path) { Diff = diff };
            }
            case "Patch":
            {
                var (paths, diff) = PatchOf(input, 60);
                var kind = paths.Count == 1 && input.GetProperty("changes")[0].TryGetProperty("kind", out var k) ? ClaudeJson.Str(k, "type") : null;
                return new ToolChatItem(tool.Id, tool.Name, kind switch { "add" => "Write", "delete" => "Delete", _ => "Update" },
                    paths.Count == 1 ? Relative(paths[0]) : $"{paths.Count} files", paths.Count == 1 ? paths[0] : null) { Diff = diff };
            }
            case "NotebookEdit":
                return new ToolChatItem(tool.Id, tool.Name, "Edit Notebook", Relative(Str("notebook_path")), Str("notebook_path"));
            case "Bash" or "PowerShell":
            {
                var command = Str("command") ?? "";
                return new ToolChatItem(tool.Id, tool.Name, tool.Name, FirstLine(command, 80), null)
                {
                    Code = command.Contains('\n') || command.Length > 80 ? command : null,
                };
            }
            case "Glob":
                return new ToolChatItem(tool.Id, tool.Name, "Search", Str("pattern") + (Str("path") is { } p ? " in " + Relative(p) : ""), null);
            case "Grep":
                return new ToolChatItem(tool.Id, tool.Name, "Search", $"\"{Str("pattern")}\"" + (Str("path") is { } gp ? " in " + Relative(gp) : ""), null);
            case "WebFetch":
                return new ToolChatItem(tool.Id, tool.Name, "Fetch", Str("url"), null);
            case "WebSearch":
                return new ToolChatItem(tool.Id, tool.Name, "Web Search", Str("query"), null);
            case "Task" or "Agent":
            {
                var kind = Str("subagent_type") is { Length: > 0 } type && type != "general-purpose" ? $" ({type})" : "";
                return new ToolChatItem(tool.Id, tool.Name, tool.Name, Str("description") + kind, null)
                {
                    Code = Str("prompt"),
                    Subagent = new SubagentRun(Str("description") ?? "", Str("subagent_type"), Str("prompt"), live ? DateTimeOffset.Now : null),
                };
            }
            case "TodoWrite":
            {
                var todos = input.TryGetProperty("todos", out var list) && list.ValueKind == JsonValueKind.Array
                    ? list.EnumerateArray().Select(t => new TodoEntry(ClaudeJson.Str(t, "content") ?? "", ClaudeJson.Str(t, "status") ?? "pending")).ToList()
                    : [];
                return new ToolChatItem(tool.Id, tool.Name, "Update Todos", null, null) { Todos = todos };
            }
            case var _ when Tools?.Plan(tool.Name, input) is { } own:
                return new ToolChatItem(tool.Id, tool.Name, own.Title, own.Subject, null) { Code = own.Code };
            default:
            {
                var title = tool.Name;
                if (tool.Name.StartsWith("mcp__", StringComparison.Ordinal) && tool.Name.Split("__") is { Length: >= 3 } parts)
                    title = $"{parts[1]} - {string.Join("__", parts.Skip(2))}";
                var json = input.ValueKind == JsonValueKind.Undefined ? "" : input.GetRawText();
                return new ToolChatItem(tool.Id, tool.Name, title, json.Length > 90 ? json[..87] + "..." : json, null)
                {
                    Code = json.Length > 90 ? Pretty(input) : null,
                };
            }
        }
    }

    static string Summarize(ToolChatItem tool, string content, bool isError)
    {
        if (isError)
            return FirstLine(content, 140);
        var lines = content.Split('\n').Count(l => l.Trim().Length > 0);
        return tool.Name switch
        {
            "Read" when tool.HasPictures => tool.Pictures[0] is { Preview: not null, PixelSize: { } size } ? $"Read the image ({size.Width} × {size.Height})" : "Read the image",
            "Read" => $"Read {lines} line{(lines == 1 ? "" : "s")}",
            "Write" or "Edit" or "MultiEdit" or "Patch" => ChangeSummary(tool),
            "Glob" => lines == 0 || content.StartsWith("No files", StringComparison.Ordinal) ? "No files found" : $"Found {lines} file{(lines == 1 ? "" : "s")}",
            "Grep" => lines == 0 || content.StartsWith("No ", StringComparison.Ordinal) ? "No matches" : $"Found {lines} line{(lines == 1 ? "" : "s")}",
            "TodoWrite" => "",
            "Bash" or "PowerShell" => lines == 0 ? "(No output)" : FirstLine(content, 140),
            "Task" or "Agent" => $"Done ({tool.Children.Count} tool use{(tool.Children.Count == 1 ? "" : "s")})",
            _ => FirstLine(content, 140),
        };
    }

    static string ChangeSummary(ToolChatItem tool)
    {
        var added = tool.Diff.Count(d => d.Kind == DiffLineKind.Added);
        var removed = tool.Diff.Count(d => d.Kind == DiffLineKind.Removed);
        if (tool.Name == "Write" && removed == 0)
            return $"Wrote {added} line{(added == 1 ? "" : "s")}";
        return $"{added} addition{(added == 1 ? "" : "s")}, {removed} removal{(removed == 1 ? "" : "s")}";
    }

    static string Pretty(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Undefined)
            return "";
        var text = JsonSerializer.Serialize(element, new JsonSerializerOptions { WriteIndented = true });
        return text.Length > 4000 ? text[..4000] + "\n..." : text;
    }

    static string? SafeRead(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    [RelayCommand]
    void ToggleExpand(ChatItem? item)
    {
        if (item is ToolChatItem tool)
            tool.IsExpanded = !tool.IsExpanded;
        else if (item is ThinkingChatItem thinking)
            thinking.IsExpanded = !thinking.IsExpanded;
        else if (item is UserChatItem { IsLong: true } user)
            user.IsExpanded = !user.IsExpanded;
        else if (item is CompactChatItem { HasSummary: true } compact)
            compact.IsExpanded = !compact.IsExpanded;
    }

    [RelayCommand]
    void OpenFile(ToolChatItem? tool)
    {
        if (tool?.FilePath is { } path && File.Exists(path))
            OpenFileRequested?.Invoke(path, null);
    }

    // ---- Permission prompts, questions and plans -----------------------------------------------------------

    void AddPermissionCard(ClaudePermissionRequest request)
    {
        var input = request.Input;
        if (request.ToolName == "AskUserQuestion")
        {
            var questions = input.TryGetProperty("questions", out var qs) && qs.ValueKind == JsonValueKind.Array
                ? qs.EnumerateArray().Select(q => new QuestionEntry(ClaudeJson.Str(q, "question") ?? "", ClaudeJson.Str(q, "header"), ClaudeJson.Bool(q, "multiSelect"),
                    q.TryGetProperty("options", out var opts) && opts.ValueKind == JsonValueKind.Array
                        ? opts.EnumerateArray().Select(o => new QuestionOption(ClaudeJson.Str(o, "label") ?? "", ClaudeJson.Str(o, "description")))
                        : [])).ToList()
                : [];
            Items.Add(new QuestionChatItem(request, questions));
            return;
        }
        if (request.ToolName == "ExitPlanMode")
        {
            Items.Add(new PlanChatItem(request, ClaudeJson.Str(input, "plan") ?? ""));
            return;
        }
        if (request.ToolUseId is { } id && _tools.TryGetValue(id, out var tool))
            tool.State = ToolState.WaitingForApproval;
        var card = BuildPermission(request);
        Items.Add(request.AgentId is null ? card : new PermissionChatItem(request, "A subagent asks: " + card.Question, card.SessionLabel)
        {
            Description = card.Description,
            Code = card.Code,
            Diff = card.Diff,
            Proposal = card.Proposal,
        });
    }

    PermissionChatItem BuildPermission(ClaudePermissionRequest request)
    {
        var input = request.Input;
        string? Str(string name) => ClaudeJson.Str(input, name);
        // Karvon's own tools ask for one call at a time: "don't ask again" would let a later DROP through with an UPDATE.
        if (Tools?.Plan(request.ToolName, input) is { } own)
            return new PermissionChatItem(request, own.Question, null) { Code = own.Code, Description = own.Warning ?? own.Subject };
        var sessionLabel = SessionLabel(request.Suggestions);
        var file = Str("file_path") ?? Str("notebook_path");
        var name = file is null ? null : Path.GetFileName(file);
        switch (request.ToolName)
        {
            case "Patch":
            {
                var (paths, diff) = PatchOf(input, 40);
                return new PermissionChatItem(request, paths.Count == 1 ? $"Allow {AgentName} to make this edit to {Path.GetFileName(paths[0])}?" : $"Allow {AgentName} to change {paths.Count} files?", sessionLabel)
                {
                    Description = string.Join(", ", paths.Select(Relative)),
                    Diff = diff,
                };
            }
            case "Bash" or "PowerShell":
                return new PermissionChatItem(request, $"Allow {AgentName} to run this command?", sessionLabel)
                {
                    Code = Str("command"),
                    Description = Str("description"),
                };
            case "Write" when file is not null:
            {
                var before = File.Exists(file) ? SafeRead(file) : null;
                var after = Str("content") ?? "";
                return new PermissionChatItem(request, before is null ? $"Allow {AgentName} to create {name}?" : $"Allow {AgentName} to overwrite {name}?", sessionLabel)
                {
                    Description = Relative(file),
                    Diff = before is null ? UnifiedDiff.Added(after, 40) : UnifiedDiff.Compute(before, after, maxLines: 40),
                    Proposal = (file, before ?? "", after),
                };
            }
            case "Edit" or "MultiEdit" when file is not null:
            {
                var before = SafeRead(file) ?? "";
                var after = ApplyEdits(before, input, request.ToolName);
                return new PermissionChatItem(request, $"Allow {AgentName} to make this edit to {name}?", sessionLabel)
                {
                    Description = Relative(file),
                    Diff = UnifiedDiff.Compute(before, after, maxLines: 40),
                    Proposal = (file, before, after),
                };
            }
            case "WebFetch":
                return new PermissionChatItem(request, $"Allow {AgentName} to fetch this page?", sessionLabel) { Code = Str("url"), Description = Str("prompt") };
            default:
                return new PermissionChatItem(request, $"Allow {AgentName} to use {request.DisplayName ?? request.ToolName}?", sessionLabel)
                {
                    Description = request.Description,
                    Code = Pretty(input),
                };
        }
    }

    /// <summary>The files a patch (Codex's) changes, and its lines as the card shows them.</summary>
    static (List<string> Paths, List<DiffLine> Diff) PatchOf(JsonElement input, int maxLines)
    {
        var changes = input.TryGetProperty("changes", out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray().ToList() : [];
        var paths = changes.Select(c => ClaudeJson.Str(c, "path")).OfType<string>().ToList();
        var diff = new List<DiffLine>();
        foreach (var change in changes)
        {
            if (changes.Count > 1)
                diff.Add(new DiffLine(DiffLineKind.Gap, ClaudeJson.Str(change, "path") ?? ""));
            var kind = change.TryGetProperty("kind", out var k) ? ClaudeJson.Str(k, "type") : null;
            var text = ClaudeJson.Str(change, "diff") ?? "";
            diff.AddRange(kind == "delete" && !text.Contains("@@", StringComparison.Ordinal)
                ? text.Replace("\r\n", "\n").TrimEnd('\n').Split('\n').Select(l => new DiffLine(DiffLineKind.Removed, l)).Take(maxLines)
                : UnifiedDiff.Parse(text, maxLines));
        }
        return (paths, diff);
    }

    /// <summary>The file as it will be after an Edit / MultiEdit, for the diff preview.</summary>
    internal static string ApplyEdits(string text, JsonElement input, string toolName)
    {
        IEnumerable<JsonElement> edits = toolName == "MultiEdit" && input.TryGetProperty("edits", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray()
            : [input];
        foreach (var edit in edits)
        {
            var oldString = ClaudeJson.Str(edit, "old_string") ?? "";
            var newString = ClaudeJson.Str(edit, "new_string") ?? "";
            if (oldString.Length == 0)
                continue;
            if (ClaudeJson.Bool(edit, "replace_all"))
            {
                text = text.Replace(oldString, newString);
            }
            else
            {
                var at = text.IndexOf(oldString, StringComparison.Ordinal);
                if (at >= 0)
                    text = text[..at] + newString + text[(at + oldString.Length)..];
            }
        }
        return text;
    }

    /// <summary>The "don't ask again" option the CLI suggests, worded like Claude Code's own prompt.</summary>
    internal static string? SessionLabel(IReadOnlyList<JsonElement> suggestions)
    {
        foreach (var s in suggestions)
        {
            switch (ClaudeJson.Str(s, "type"))
            {
                case "setMode" when ClaudeJson.Str(s, "mode") == "acceptEdits":
                    return "Yes, allow all edits during this session";
                case "setMode" when ClaudeJson.Str(s, "mode") is { } mode:
                    return $"Yes, and switch to {mode} mode";
                case "addRules" when s.TryGetProperty("rules", out var rules) && rules.ValueKind == JsonValueKind.Array && rules.GetArrayLength() > 0:
                    var rule = rules[0];
                    var toolName = ClaudeJson.Str(rule, "toolName") ?? "this tool";
                    var where = ClaudeJson.Str(s, "destination") is "session" ? "this session" : "this project";
                    return ClaudeJson.Str(rule, "ruleContent") is { Length: > 0 } content
                        ? $"Yes, and don't ask again for {toolName}({content}) in {where}"
                        : $"Yes, and don't ask again for {toolName} in {where}";
                case "addDirectories" when s.TryGetProperty("directories", out var dirs) && dirs.ValueKind == JsonValueKind.Array && dirs.GetArrayLength() > 0:
                    return $"Yes, and allow access to {dirs[0].GetString()}";
            }
        }
        return null;
    }

    async Task RespondAsync(ClaudePermissionRequest request, ClaudePermissionDecision decision, string by = "the user")
    {
        // Karvon's own question: its tool server waits for the answer, not Claude Code.
        if (_asks.TryRemove(request.RequestId, out var asked))
        {
            asked.TrySetResult(decision.Allow);
            UpdateStatus();
            return;
        }
        if (_session is not { } session)
            return;
        try
        {
            await session.RespondToPermissionAsync(request.RequestId, decision, by);
        }
        catch (InvalidOperationException ex)
        {
            Items.Add(new NoticeChatItem(ex.Message, isError: true));
        }
        UpdateStatus();
    }

    [RelayCommand]
    async Task Allow(PermissionChatItem? item)
    {
        if (item is not { IsPending: true })
            return;
        Resolve(item, "Allowed");
        Approved(item.Request);
        await RespondAsync(item.Request, ClaudePermissionDecision.AllowOnce(item.Request.Input));
    }

    [RelayCommand]
    async Task AllowForSession(PermissionChatItem? item)
    {
        if (item is not { IsPending: true })
            return;
        Resolve(item, item.SessionLabel?.Replace("Yes, ", "Allowed, ") ?? "Allowed");
        if (item.Request.Suggestions.FirstOrDefault(s => ClaudeJson.Str(s, "type") == "setMode") is { ValueKind: JsonValueKind.Object } mode
            && ClaudeJson.Str(mode, "mode") is { } newMode)
            SetModeFromCli(newMode);
        await RespondAsync(item.Request, new ClaudePermissionDecision(true, item.Request.Input, item.Request.Suggestions));
    }

    [RelayCommand]
    async Task Deny(PermissionChatItem? item)
    {
        if (item is not { IsPending: true })
            return;
        var feedback = item.Feedback.Trim();
        Resolve(item, feedback.Length > 0 ? $"Denied: {feedback}" : "Denied");
        if (item.Request.ToolUseId is { } id && _tools.TryGetValue(id, out var tool))
        {
            tool.WasDenied = true;
            tool.State = ToolState.Error;
        }
        // Without feedback Claude stops and waits, as when you press "No" in Claude Code.
        await RespondAsync(item.Request, feedback.Length > 0
            ? ClaudePermissionDecision.Deny("The user doesn't want to proceed with this tool use. They said: " + feedback)
            : new ClaudePermissionDecision(false, Message: "The user doesn't want to proceed with this tool use. Wait for their next instruction.", Interrupt: true));
    }

    void Resolve(PermissionChatItem item, string outcome)
    {
        item.IsResolved = true;
        item.Outcome = outcome;
        RemoteAnswered(item.Request.RequestId, outcome + " in Karvon");
        if (item.Request.ToolUseId is { } id && _tools.TryGetValue(id, out var tool) && tool.State == ToolState.WaitingForApproval)
            tool.State = ToolState.Running;
    }

    [RelayCommand]
    void OpenDiff(PermissionChatItem? item)
    {
        if (item?.Proposal is { } p)
            DiffRequested?.Invoke(p.Path, p.Before, p.After);
    }

    [RelayCommand]
    async Task SubmitAnswers(QuestionChatItem? item)
    {
        if (item is not { IsPending: true })
            return;
        if (item.Questions.Any(q => q.Answer is null))
        {
            item.Outcome = "Answer each question first.";
            return;
        }
        var answers = new JsonObject();
        foreach (var q in item.Questions)
            answers[q.Question] = q.Answer;
        var updated = JsonNode.Parse(item.Request.Input.GetRawText()) as JsonObject ?? new JsonObject();
        updated["answers"] = answers;
        item.IsResolved = true;
        item.Outcome = string.Join("\n", item.Questions.Select(q => $"{q.Question} {q.Answer}"));
        RemoteAnswered(item.Request.RequestId, "Answered in Karvon");
        using var doc = JsonDocument.Parse(updated.ToJsonString());
        await RespondAsync(item.Request, ClaudePermissionDecision.AllowOnce(doc.RootElement.Clone()));
    }

    [RelayCommand]
    async Task ApprovePlan(PlanChatItem? item) => await ResolvePlanAsync(item, approve: true, autoAccept: true);

    [RelayCommand]
    async Task ApprovePlanManually(PlanChatItem? item) => await ResolvePlanAsync(item, approve: true, autoAccept: false);

    [RelayCommand]
    async Task KeepPlanning(PlanChatItem? item) => await ResolvePlanAsync(item, approve: false, autoAccept: false);

    async Task ResolvePlanAsync(PlanChatItem? item, bool approve, bool autoAccept)
    {
        if (item is not { IsPending: true })
            return;
        item.IsResolved = true;
        RemoteAnswered(item.Request.RequestId, approve ? "Approved in Karvon" : "Kept planning, in Karvon");
        if (!approve)
        {
            var feedback = item.Feedback.Trim();
            item.Outcome = feedback.Length > 0 ? $"Keep planning: {feedback}" : "Keep planning";
            await RespondAsync(item.Request, feedback.Length > 0
                ? ClaudePermissionDecision.Deny("The user wants to keep planning. They said: " + feedback)
                : new ClaudePermissionDecision(false, Message: "The user wants to keep planning. Wait for their next instruction.", Interrupt: true));
            return;
        }
        item.Outcome = autoAccept ? "Approved, editing automatically" : "Approved, asking before edits";
        var mode = autoAccept ? "acceptEdits" : "default";
        SetModeFromCli(mode);
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(new[] { new { type = "setMode", mode, destination = "session" } }));
        await RespondAsync(item.Request, new ClaudePermissionDecision(true, item.Request.Input, doc.RootElement.EnumerateArray().Select(e => e.Clone()).ToList()));
    }

    void CancelPendingCards(string outcome)
    {
        foreach (var item in Items)
        {
            switch (item)
            {
                case PermissionChatItem { IsPending: true } p:
                    p.IsResolved = true;
                    p.Outcome = outcome;
                    RemoteAnswered(p.Request.RequestId, outcome);
                    break;
                case QuestionChatItem { IsPending: true } q:
                    q.IsResolved = true;
                    q.Outcome = outcome;
                    RemoteAnswered(q.Request.RequestId, outcome);
                    break;
                case PlanChatItem { IsPending: true } plan:
                    plan.IsResolved = true;
                    plan.Outcome = outcome;
                    RemoteAnswered(plan.Request.RequestId, outcome);
                    break;
            }
        }
    }

    // ---- Mode, model, context ------------------------------------------------------------------------------

    /// <summary>
    /// Shift+Tab: the next mode the model offers. Bypass permissions is not on the way round: it is only ever chosen in
    /// the menu, never by a key pressed once too often (from it, Shift+Tab goes back to Manual).
    /// </summary>
    [RelayCommand]
    void CycleMode()
    {
        var modes = Modes.Select(m => m.Value).Where(m => m != "bypassPermissions" || m == PermissionMode).ToList();
        PermissionMode = modes[(modes.IndexOf(PermissionMode) + 1) % modes.Count];
    }

    /// <summary>A mode Karvon offers; anything else ("manual", "dontAsk"...) is shown as Manual.</summary>
    static string KnownMode(string? mode) => AllModes.Any(m => m.Value == mode) ? mode! : "default";

    void SetModeFromCli(string mode)
    {
        _changingModeFromCli = true;
        PermissionMode = KnownMode(mode);
        _changingModeFromCli = false;
    }

    partial void OnPermissionModeChanged(string oldValue, string newValue)
    {
        foreach (var mode in Modes)
            mode.IsSelected = mode.Value == newValue;
        SavedPermissionMode = newValue;
        _settings.Save();
        if (!_changingModeFromCli && _session is { HasExited: false } session)
            _ = SetPermissionModeAsync(session, newValue, oldValue ?? "default");
    }

    /// <summary>A mode the CLI refuses (bypass permissions turned off by policy...) is reported, and the previous one comes back.</summary>
    async Task SetPermissionModeAsync(IAgentSession session, string mode, string previous)
    {
        try
        {
            await session.SetPermissionModeAsync(mode);
        }
        catch (InvalidOperationException ex)
        {
            Items.Add(new NoticeChatItem(ex.Message, isError: true));
            if (_session == session && PermissionMode == mode)
                SetModeFromCli(previous);
        }
    }

    partial void OnSelectedModelChanged(ClaudeModelChoice? value)
    {
        RefreshModes();
        RefreshEffortSteps();
        if (value is null || _changingModeFromCli)
            return;
        if (_backend is { } backend)
            _settings.AgentModels[backend.Id] = value.Value;
        else
            _settings.ClaudeModel = value.Value;
        _settings.Save();
        if (_session is { HasExited: false } session)
            _ = SendControlAsync(() => session.SetModelAsync(value.Value));
    }

    async Task SendControlAsync(Func<Task> request)
    {
        try
        {
            await request();
        }
        catch (InvalidOperationException ex)
        {
            Items.Add(new NoticeChatItem(ex.Message, isError: true));
        }
    }

    [RelayCommand]
    void ToggleContext() => IncludeContext = !IncludeContext;

    /// <summary>Re-reads the active editor and selection for the context chip.</summary>
    public void RefreshContext()
    {
        EditorContext = _editorContext();
        OnPropertyChanged(nameof(IsFolderTrusted));
    }

    // ---- History -------------------------------------------------------------------------------------------

    [RelayCommand]
    void ToggleHistory()
    {
        IsHistoryOpen = !IsHistoryOpen;
        if (IsHistoryOpen)
            RefreshHistory();
    }

    public void RefreshHistory()
    {
        History.Clear();
        var conversations = _backend is null
            ? ClaudeHistory.List(_workingDirectory(), configDirectory: SelectedAccount?.ConfigDirectory)
            : AgentTranscripts.List(AgentsDirectory, _workingDirectory());
        foreach (var conversation in conversations)
            History.Add(WithStatus(conversation));
    }

    /// <summary>Asks the user yes or no, in the window's dialog: what cannot be undone is asked first (a title, then the question).</summary>
    public Func<string, string, Task<bool?>>? Confirm { get; set; }

    /// <summary>Why the last conversation could not be deleted.</summary>
    [ObservableProperty]
    public partial string? HistoryProblem { get; set; }

    /// <summary>
    /// Deletes a past conversation when the user says so. The one showing goes with it, its CLI stopped so that it writes no
    /// more. One working in the background is not deleted: opened again, it can be stopped.
    /// </summary>
    [RelayCommand]
    public async Task DeleteConversationAsync(ClaudeConversation? conversation)
    {
        if (conversation is null || WithStatus(conversation).HasStatus || Confirm is not { } confirm)
            return;
        var language = ClaudeLanguage.Instance;
        var showing = SessionId == conversation.SessionId;
        var question = conversation.Title + "\n\n" + language.Translate("It will be deleted for good.")
            + (showing && IsRunning ? " " + language.Translate(Say("Claude is working on it, and stops.")) : "");
        if (await confirm(language.Translate("Delete conversation"), question) != true)
            return;
        if (showing)
        {
            await StopSessionAsync();
            await ResetAsync();
            IsHistoryOpen = true;
        }
        try
        {
            if (conversation.AgentId is not null)
                AgentTranscripts.Delete(conversation);
            else
                ClaudeHistory.Delete(conversation);
            HistoryProblem = null;
            Remote?.Deleted(conversation.SessionId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            HistoryProblem = language.Translate("Could not delete it:") + " " + ex.Message;
        }
        RefreshHistory();
    }

    /// <summary>The messages before its last compaction too: the conversation read again whole, once Claude is not at work in it.</summary>
    [RelayCommand]
    async Task ShowWholeConversation(EarlierChatItem? item)
    {
        if (item is null || IsRunning || _backgroundTasks > 0)
            return;
        await LoadConversationAsync(item.Conversation, whole: true);
    }

    [RelayCommand]
    public async Task ResumeConversationAsync(ClaudeConversation? conversation)
    {
        if (conversation is null)
            return;
        await LoadConversationAsync(conversation);
        FocusInputRequested?.Invoke();
    }

    /// <summary>
    /// Reopening a solution brings back the conversation it closed with (it continues when the user sends); false
    /// when its transcript is gone or a conversation is already showing.
    /// </summary>
    public async Task<bool> RestoreConversationAsync(string sessionId)
    {
        if (Items.Count > 0 || sessionId.Length == 0 || sessionId is "." or ".." || sessionId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return false;
        var agent = _backend is null ? null : AgentTranscripts.Find(AgentsDirectory, _workingDirectory(), sessionId);
        var file = agent?.FilePath ?? Path.Combine(ClaudeCli.ProjectDirectory(_workingDirectory(), SelectedAccount?.ConfigDirectory), sessionId + ".jsonl");
        if (!File.Exists(file) || _backend is not null && agent is null)
            return false;
        await LoadConversationAsync(agent ?? new ClaudeConversation(sessionId, "", File.GetLastWriteTime(file), file));
        return true;
    }

    /// <summary>A past conversation shown again (from its last compaction on, unless <paramref name="whole"/>), to go on with.</summary>
    async Task LoadConversationAsync(ClaudeConversation conversation, bool whole = false)
    {
        await SettleStartingAsync();
        // A conversation Claude is working on keeps working in the background.
        if (!MoveToBackground())
            await StopSessionAsync();
        EndTurn();
        Items.Clear();
        _tools.Clear();
        if (BringBack(conversation.SessionId))
        {
            IsHistoryOpen = false;
            return;
        }
        _sessionCwd = _workingDirectory();
        // Another agent's: the panel talks to that agent again, and shows what Karvon's transcript kept.
        if (conversation.AgentId is { } agentId && _backends.FirstOrDefault(b => b.Id == agentId) is { } backend && backend != _backend)
            UseAgent(backend);
        // Read beside the window: a long conversation's transcript takes seconds.
        var (events, earlier) = await Task.Run(() => conversation.AgentId is not null ? (AgentTranscripts.Load(conversation.FilePath), false)
            : whole ? (ClaudeHistory.Load(conversation.FilePath), false)
            : ClaudeHistory.LoadRecent(conversation.FilePath));
        if (earlier)
        {
            // The subagents before the compaction stay on the agent map, their rows not in the conversation shown.
            foreach (var ev in await Task.Run(() => ClaudeHistory.EarlierSubagents(conversation.FilePath)))
                Apply(ev, live: false);
            KeepEarlierSubagents();
            Items.Add(new EarlierChatItem(conversation));
        }
        foreach (var ev in events)
            Apply(ev, live: false);
        // Calls that never got a result in the transcript are shown as finished, not as still running.
        foreach (var tool in _tools.Values.Where(t => t.IsRunning))
            tool.State = ToolState.Done;
        // So are subagents gone to the background whose end it does not tell: the session that ran them is over.
        foreach (var run in _tools.Values.Select(t => t.Subagent).OfType<SubagentRun>().Where(r => r.IsRunning))
            run.Status = SubagentStatus.Completed;
        AnswerChatItem.AddTo(Items);
        _resumeId = conversation.SessionId;
        OnPropertyChanged(nameof(SessionId));
        IsHistoryOpen = false;
    }

    // ---- Attachments ---------------------------------------------------------------------------------------

    static byte[] SafeBase64(string data)
    {
        try
        {
            return Convert.FromBase64String(data);
        }
        catch (FormatException)
        {
            return [];
        }
    }

    /// <summary>Attaches an image (PNG, JPEG, GIF or WebP up to 5 MB); returns why not otherwise.</summary>
    public string? AddImage(string name, byte[] data)
    {
        var mediaType = ClaudeAttachment.ImageMediaType(data);
        AttachmentError = mediaType is null ? $"{name} is not a PNG, JPEG, GIF or WebP image."
            : data.Length > ClaudeAttachment.MaxBytes ? $"{name} is larger than 5 MB."
            : null;
        if (AttachmentError is null)
            Attachments.Add(new ClaudeAttachment(name, mediaType!, data));
        return AttachmentError;
    }

    /// <summary>Dropped or picked files: images are attached, other files are mentioned (@path) so Claude reads them.</summary>
    public void AddFiles(IEnumerable<string> paths)
    {
        var cwd = _workingDirectory();
        foreach (var path in paths)
        {
            if (Directory.Exists(path) || !File.Exists(path))
            {
                Mention(path);
                continue;
            }
            var info = new FileInfo(path);
            if (info.Length <= ClaudeAttachment.MaxBytes * 2)
            {
                var head = new byte[12];
                using (var stream = File.OpenRead(path))
                    _ = stream.Read(head, 0, head.Length);
                if (ClaudeAttachment.ImageMediaType(head) is not null)
                {
                    AddImage(info.Name, File.ReadAllBytes(path));
                    continue;
                }
            }
            Mention(path);
        }
        FocusInputRequested?.Invoke();

        void Mention(string path)
        {
            var shown = MentionOf(cwd, path);
            var mention = "@" + (shown.Contains(' ') ? $"\"{shown}\"" : shown) + " ";
            Prompt = Prompt.Length == 0 || Prompt.EndsWith(' ') || Prompt.EndsWith('\n') ? Prompt + mention : Prompt + " " + mention;
        }
    }

    [RelayCommand]
    void RemoveAttachment(ClaudeAttachment? attachment)
    {
        if (attachment is not null)
            Attachments.Remove(attachment);
        AttachmentError = null;
    }

    // ---- Links in answers ----------------------------------------------------------------------------------

    /// <summary>
    /// A link in an answer: web links open in the browser; file references (Program.cs, src/A.cs:42,
    /// A.cs#L10-L20, file:///...) open in the editor at that line.
    /// </summary>
    [RelayCommand]
    public void OpenLink(string? target)
    {
        if (string.IsNullOrWhiteSpace(target))
            return;
        target = target.Trim();
        if (target.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || target.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || target.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
        {
            OpenUrlRequested?.Invoke(target);
            return;
        }
        if (ResolveFileLink(target) is { } file)
            OpenFileRequested?.Invoke(file.Path, file.Line);
    }

    /// <summary>The file and line a link points at, if it names a file that exists.</summary>
    public (string Path, int? Line)? ResolveFileLink(string target)
    {
        if (target.StartsWith("file://", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(target, UriKind.Absolute, out var uri))
            target = uri.LocalPath + uri.Fragment;
        int? line = null;
        var match = FileLinkLine().Match(target);
        if (match.Success)
        {
            line = int.Parse(match.Groups[1].Value);
            target = target[..match.Index];
        }
        if (target.Length == 0)
            return null;
        // ~/x: the home folder's.
        if (target == "~" || target.StartsWith("~/", StringComparison.Ordinal) || target.StartsWith("~\\", StringComparison.Ordinal))
            target = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), target.Length > 2 ? target[2..] : "");
        var cwd = _sessionCwd ?? _workingDirectory();
        if (Path.IsPathRooted(target))
            return File.Exists(target) ? (target, line) : null;
        // From the folder Claude works in, or from a folder added to the workspace.
        foreach (var root in WorkspaceFolders().Prepend(cwd))
            if (Path.GetFullPath(Path.Combine(root, target)) is var path && File.Exists(path))
                return (path, line);
        // A file this conversation's calls read or wrote ("7_rollback.sql", "ANT-1/7_rollback.sql" said of one it wrote out of
        // the project), the latest first; else a bare name of exactly one project file.
        var tail = target.Replace('\\', '/');
        if (Items.OfType<ToolChatItem>().Select(t => t.FilePath).Concat(_earlierSubagents.Select(t => t.FilePath)).OfType<string>().Reverse()
                .FirstOrDefault(f => f.Replace('\\', '/').EndsWith("/" + tail, StringComparison.Ordinal) && File.Exists(f)) is { } touched)
            return (touched, line);
        if (target.IndexOfAny(['/', Path.DirectorySeparatorChar]) < 0)
        {
            var candidates = _projectFiles().Where(f => Path.GetFileName(f).Equals(target, StringComparison.Ordinal)).Take(2).ToList();
            if (candidates.Count == 1)
                return (candidates[0], line);
        }
        return null;
    }

    [GeneratedRegex(@"(?::|#L)(\d+)(?:(?:-L?|:)\d+)?$")]
    private static partial Regex FileLinkLine();

    // ---- Completion ----------------------------------------------------------------------------------------

    partial void OnPromptChanged(string value) => UpdateSuggestions();

    void UpdateSuggestions()
    {
        Suggestions.Clear();
        var prompt = Prompt;
        if (prompt.StartsWith('/') && !prompt.Contains(' ') && !prompt.Contains('\n'))
        {
            var typed = prompt[1..];
            foreach (var c in Commands.Where(c => c.Name.StartsWith(typed, StringComparison.OrdinalIgnoreCase)).Take(8))
                Suggestions.Add(new ClaudeSuggestion("/" + c.Name + " ", "/" + c.Name, c.Description, IsFile: false));
            return;
        }
        if (FileMention().Match(prompt) is { Success: true } mention)
        {
            var typed = mention.Groups[1].Value;
            var cwd = _workingDirectory();
            var files = _projectFiles()
                .Select(f => MentionOf(cwd, f))
                .Where(f => typed.Length == 0 || f.Contains(typed, StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => Path.GetFileName(f).StartsWith(typed, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(f => f.Length)
                .Take(8);
            foreach (var file in files)
                Suggestions.Add(new ClaudeSuggestion("@" + file + " ", Path.GetFileName(file), file, IsFile: true));
        }
    }

    [GeneratedRegex(@"(?:^|\s)@(\S*)$")]
    private static partial Regex FileMention();

    [RelayCommand]
    void ApplySuggestion(ClaudeSuggestion? suggestion)
    {
        if (suggestion is null)
            return;
        Prompt = suggestion.IsFile
            ? Prompt[..Prompt.LastIndexOf('@')] + suggestion.Insert
            : suggestion.Insert;
        Suggestions.Clear();
        FocusInputRequested?.Invoke();
    }
}
