using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Avalonia.Threading;
using Karvon.Claude.Tools;
using Karvon.Modules;
using Karvon.ViewModels;
using Karvon.Views;
using static Karvon.Claude.Tools.ToolInput;

namespace Karvon.Claude;

/// <summary>
/// Claude Code: the CLI's conversation in a tool window (see <see cref="ClaudeViewModel"/>). It runs in the solution's
/// folder, sees the editor in front and what is selected in it, and uses Karvon's tools (the core's and the modules') as
/// the user's own; what they do shows where the user would have done it. The other modules reach it as
/// <see cref="IClaudeService"/>.
/// </summary>
public sealed class ClaudeModule : AgentPanelModule, IClaudeService
{
    public const string ToolWindowId = "Claude";

    /// <summary>The conversation the solution had open, kept with it.</summary>
    const string ConversationKey = "claude.conversation";

    ClaudeViewModel? _claude;

    public override string Id => "claude";

    public override string Name => "Claude Code";


    public override string Icon => "claude";

    public override string Description =>
        "Claude Code's conversation in Karvon: your own CLI, account and settings; the editor's file and selection, Ask Claude, "
        + "Karvon's tools for the build, tests, debugger, databases, containers and servers.";

    public override IReadOnlyList<ToolWindowInfo> ToolWindows =>
        [new(ToolWindowId, "Claude Code", "Claude Code", "Claude", DockSide.Right, () => new ClaudeView { DataContext = Claude }) { Gesture = "Ctrl+Escape", Show = Show }];

    /// <summary>The conversation, made the first time it is needed.</summary>
    public ClaudeViewModel Claude => _claude ??= Create();

    public override bool IsAtWork => _claude?.IsAtWork == true;

    /// <summary>Output (Claude): every call of Karvon's tools, what it was about and what it gave.</summary>
    protected override string OutputName => "Claude";

    protected override void Started()
    {
        _ = Output;
        Workbench.ActiveDocumentChanged += _ => _claude?.RefreshContext();
        UseTelegram("claude", () => Claude);
        Remote.Changed += () => Dispatcher.UIThread.Post(ShowTelegramState);
        ShowTelegramState();
    }

    /// <summary>Telegram's button in the toolbar, before Settings: its window, and how it is.</summary>
    public override ModuleToolbarButton ToolbarButton => _toolbarButton ??= new("Telegram")
    {
        Menu =
        [
            new ModuleToolbarMenuItem("Telegram On", () =>
            {
                Remote.IsPaused = !Remote.IsPaused;
                return Task.CompletedTask;
            }) { IsCheckable = true },
            new ModuleToolbarMenuItem("Unlock the Vault...", () => Workbench.OpenSealedAsync()) { IsVisible = false },
            new ModuleToolbarMenuItem("Set Up...", ShowTelegramSetupAsync),
        ],
    };

    ModuleToolbarButton? _toolbarButton;

    /// <summary>The button as Telegram is now: its dot while it is used, dimmed while it is off, its menu's tick.</summary>
    void ShowTelegramState()
    {
        var button = ToolbarButton;
        button.IsOn = Remote.IsActive;
        button.IsDimmed = Remote.Token is null || Remote.IsPaused;
        button.ToolTip = L.T("Telegram remote control: ") + Remote.State;
        button.Menu![0].IsChecked = !Remote.IsPaused;
        button.Menu[0].IsVisible = Remote.Token is not null;
        button.Menu[1].IsVisible = Remote.IsVaultLocked;
    }

    /// <summary>In Settings' Claude page: Telegram's remote control, set up in its window, and how it works.</summary>
    public override IReadOnlyList<SettingsPage> SettingsPages()
    {
        var settings = Workbench.Settings;
        bool SetUp() => Remote.Token is not null;
        return
        [
            new("claude", "Claude and Agents", "Claude",
            [
                new("Remote Control (Telegram)",
                [
                    new ActionSetting("Telegram",
                        "Your conversations in a Telegram group of yours: each in its topic, what it does as it goes, its questions with Allow and "
                        + "Deny, its answer; a message there is a prompt. The bot's token is kept in the vault's sealed part, which no agent reaches.",
                        () => Remote.State,
                        new SettingAction("Set Up...", ShowTelegramSetupAsync),
                        new SettingAction("Forget", ForgetTelegramAsync) { ShownWhen = SetUp }) { Keywords = "remote phone mobile bot" },
                    new SwitchSetting("Use Telegram", "Off (in every Karvon window), nothing is told there and what it shows of the turns that run goes; "
                        + "the bot stays set up. The Telegram button by Settings turns it on and off too.", () => !Remote.IsPaused, on => Remote.IsPaused = !on)
                    { ShownWhen = SetUp },
                    new SwitchSetting("Answer questions from Telegram",
                        "Allow and Deny on an agent's questions there. Karvon's own about a destructive call (a DROP, a pod deleted, a command outside the sandbox) come with Karvon's warning, and are allowed once, never for the session.",
                        () => settings.TelegramApproves, on =>
                        {
                            settings.TelegramApproves = on;
                            settings.Save();
                        }) { ShownWhen = SetUp, Keywords = nameof(settings.TelegramApproves) },
                    new SwitchSetting("Show progress", "One message a turn, edited as the agent works, without a sound; off, only its questions and its answer.",
                        () => settings.TelegramProgress, on =>
                        {
                            settings.TelegramProgress = on;
                            settings.Save();
                        }) { ShownWhen = SetUp, Keywords = nameof(settings.TelegramProgress) },
                ]),
            ]),
        ];
    }

    async Task ShowTelegramSetupAsync()
    {
        // It is kept in the vault: locked, the window would show it as never set up.
        if (Remote.IsVaultLocked && !await Workbench.OpenSealedAsync())
            return;
        var lifetime = Avalonia.Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime;
        var owner = lifetime?.Windows.FirstOrDefault(w => w.IsActive) ?? lifetime?.MainWindow;
        var window = new TelegramSetupWindow(Remote);
        if (owner is null)
            window.Show();
        else
            await window.ShowDialog(owner);
    }

    async Task ForgetTelegramAsync()
    {
        if (await Workbench.ConfirmAsync("Forget Telegram", "Karvon forgets the bot and its group; the topics stay in Telegram. Set it up again to use it.") == true)
            await Remote.ForgetAsync();
    }

    /// <summary>The panel's agent on the agents' network (<see cref="Network.AgentNetwork"/>), named by the folder open.</summary>
    Network.AgentSeat? _seat;

    ClaudeViewModel Create()
    {
        var claude = new ClaudeViewModel(Workbench.Settings, WorkingDirectory, EditorContext, Files)
        {
            Tools = NewToolServer(Network.AgentTools.Create(() => _seat, Network.AgentNetwork.Shared)),
            McpServers = cwd => ExtraMcpServers?.Invoke(cwd),
        };
        _seat = Network.AgentNetwork.Shared.Join(WorkingDirectory(), claude.ReceiveAgentMessageAsync);
        Workbench.WorkspaceChanged += () => _seat?.MoveTo(WorkingDirectory());
        Wire(claude, ToolWindowId, "Claude Code", () => "Claude", "claude");
        claude.Remote = Remote;
        claude.RemoteKind = "claude";
        claude.SignInWith = account => SignInAsync(claude, account);
        // Another account has other servers (its own .claude.json) and its own skills.
        claude.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ClaudeViewModel.SelectedAccount))
                Changed?.Invoke();
        };
        return claude;
    }

    /// <summary>
    /// The CLI's own sign-in to an account, in a console of the Terminal window: the browser opens, its code may be pasted
    /// there. Away from the folder: what a repository has for Claude Code plays no part in it.
    /// </summary>
    async Task<int> SignInAsync(ClaudeViewModel claude, ClaudeAccount account)
    {
        var console = await Workbench.StartHereInConsoleAsync($"Claude Code: {account.Name}", claude.CliPath!, ["auth", "login"],
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), new Dictionary<string, string?>
            {
                ["CLAUDECODE"] = null,
                ["CLAUDE_CONFIG_DIR"] = account.IsDefault ? null : account.ConfigDirectory,
            });
        return await console.Exited;
    }

    /// <summary>Another folder: the conversation runs there; a solution opened gets back the conversation it had.</summary>
    public override async Task WorkspaceChangedAsync()
    {
        ForgetFiles();
        if (_claude is { } claude)
            await claude.OnWorkingDirectoryChangedAsync();
        if (Workbench.WorkspaceState.GetValueOrDefault(ConversationKey) is { Length: > 0 } conversation)
            await Claude.RestoreConversationAsync(conversation);
    }

    /// <summary>The conversation open now, kept with the solution (one never opened this time keeps the one it would restore).</summary>
    public override void SaveWorkspaceState(IDictionary<string, string> state)
    {
        if (_claude is not { } claude)
            return;
        if (claude.SessionId is { } session)
            state[ConversationKey] = session;
        else
            state.Remove(ConversationKey);
    }

    public override async ValueTask DisposeAsync()
    {
        _seat?.Leave();
        _seat = null;
        if (_claude is { } claude)
            await claude.DisposeAsync();
    }

    // ---- IClaudeService -------------------------------------------------------------------------------------------

    public event Action? Changed;

    string IClaudeService.ToolWindowId => ToolWindowId;

    /// <summary>The chosen account's folder (CLAUDE_CONFIG_DIR or ~/.claude otherwise); always the home's in a home of the tests'.</summary>
    public string ConfigDirectory => Environment.GetEnvironmentVariable("KARVON_USER_HOME") is not null ? Path.Combine(Services.UserHome.Path, ".claude")
        : _claude?.SelectedAccount?.ConfigDirectory ?? ClaudeCli.ConfigDirectory;

    /// <summary>The chosen account's settings (~/.claude.json for the default one); always the home's in a home of the tests'.</summary>
    public string? SettingsFile =>
        Environment.GetEnvironmentVariable("KARVON_USER_HOME") is null && _claude?.SelectedAccount is { IsDefault: false } account
            ? Path.Combine(account.ConfigDirectory, ".claude.json") : null;

    public IReadOnlyList<IClaudeTool> BuiltInTools => Workbench.Settings.ClaudeKarvonTools ? ToolServer().Tools : [];

    public Func<string, string?>? ExtraMcpServers { get; set; }

    /// <summary>View > Claude Code (Ctrl+Esc), and Ask Claude in the editor.</summary>
    public void Show()
    {
        Workbench.ShowToolWindow(ToolWindowId);
        Claude.RefreshContext();
        Claude.RequestFocus();
    }

    public void Ask(string prompt)
    {
        Workbench.ShowToolWindow(ToolWindowId);
        Claude.Prompt = prompt;
        Claude.RequestFocus();
    }

    /// <summary>Solution Explorer > Ask Claude: the files, folders or projects go into the prompt as @mentions.</summary>
    public void AskAbout(IReadOnlyList<string> paths)
    {
        Workbench.ShowToolWindow(ToolWindowId);
        Claude.RefreshContext();
        Claude.AddFiles(paths);
    }

    public Task<string> AuthenticateMcpAsync(string name, Action<string?>? finished = null) => Claude.AuthenticateMcpAsync(name, finished);

    public async Task<string?> AddMcpServerAsync(string name, string transport, string target, string scope)
    {
        var problem = await Claude.AddMcpServerAsync(name, transport, target, scope);
        Changed?.Invoke();
        return problem;
    }

    /// <summary>claude -p with a fast model and no tools, as the chosen account; the run is not kept as a session.</summary>
    public async Task<string> PrintAsync(string directory, string prompt)
    {
        var claude = Claude;
        claude.CheckCli();
        if (claude.CliPath is not { } cli)
            throw new InvalidOperationException("Claude Code is not installed: the claude command was not found.");
        var psi = new ProcessStartInfo(cli)
        {
            WorkingDirectory = directory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in new[] { "-p", "--model", "haiku", "--tools", "", "--no-session-persistence", "--output-format", "text" })
            psi.ArgumentList.Add(arg);
        // Not a nested session of the Claude Code Karvon may itself be running in.
        psi.Environment.Remove("CLAUDECODE");
        claude.SelectedAccount?.Apply(psi.Environment);
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("claude could not be started.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await using (var stdin = new StreamWriter(process.StandardInput.BaseStream, new UTF8Encoding(false)))
            await stdin.WriteAsync(prompt);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw new InvalidOperationException("claude did not answer within 2 minutes.");
        }
        var (text, problem) = (await output, (await error).Trim());
        if (process.ExitCode != 0)
            throw new InvalidOperationException(problem.Length > 0 ? problem : $"exit code {process.ExitCode}");
        return text;
    }
}
