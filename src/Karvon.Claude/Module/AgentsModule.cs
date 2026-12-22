using Karvon.Modules;
using Karvon.Services;
using Karvon.ViewModels;
using Karvon.Views;

namespace Karvon.Claude;

/// <summary>
/// Agents: a conversation with a coding agent other than Claude Code, in a tool window of its own (Claude Code keeps its
/// own). The agent and its model are chosen in a dialog (<see cref="AgentPickerViewModel"/>): Codex, a model Karvon drives
/// itself through Anthropic's API (Claude on an API key), OpenRouter, BytePlus ModelArk, DeepSeek, Groq, Mistral, Ollama or LM Studio, or an Agent Client Protocol agent (Gemini CLI, and the user's own). The
/// panel is Claude Code's (<see cref="ClaudeViewModel"/>), so the agents' answers, tool calls, diffs and questions show
/// alike, and they use Karvon's tools under the same rules.
/// </summary>
public sealed class AgentsModule : AgentPanelModule
{
    public const string ToolWindowId = "Agents";

    ClaudeViewModel? _agents;

    public override string Id => "agents";

    public override string Name => "Agents";

    public override string Icon => "robot";

    public override string Description =>
        "Other coding agents beside Claude Code: Codex, Claude on your API key, any model on OpenRouter, BytePlus ModelArk, DeepSeek, Groq or Mistral, a local "
        + "model in Ollama or LM Studio, and Agent Client Protocol agents (Gemini CLI, your own), with Karvon's tools.";

    public override IReadOnlyList<ToolWindowInfo> ToolWindows =>
        [new(ToolWindowId, "Agents", "_Agents", "Sparkle", DockSide.Right, () => new ClaudeView { DataContext = Agents }) { Show = Show }];

    /// <summary>The conversation, made the first time it is needed.</summary>
    public ClaudeViewModel Agents => _agents ??= Create();

    public override bool IsAtWork => _agents?.IsAtWork == true;

    protected override string OutputName => "Agents";

    protected override void Started()
    {
        _ = Output;
        Workbench.ActiveDocumentChanged += _ => _agents?.RefreshContext();
        UseTelegram("agents", () => Agents);
    }

    /// <summary>In Settings' Claude and Agents page: the window Ollama loads a model with (chosen beside the prompt too).</summary>
    public override IReadOnlyList<SettingsPage> SettingsPages() =>
    [
        new("claude", "Claude and Agents", "Claude",
        [
            new("Ollama",
            [
                new ChoiceSetting("Context window",
                    "What Ollama loads a model with: a larger window holds more of the conversation, and takes more memory. A model whose own window is smaller gets its own.",
                    [.. Karvon.Claude.OllamaChat.Choices.Select(n => new SettingChoice(n.ToString(System.Globalization.CultureInfo.InvariantCulture), ClaudeViewModel.WindowTokens(n)))],
                    () => (Workbench.Settings.OllamaContextWindow ?? Karvon.Claude.OllamaChat.DefaultContext).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    value =>
                    {
                        Workbench.Settings.OllamaContextWindow = int.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
                        Workbench.SaveSettings();
                    }) { Keywords = "ollama num_ctx context window tokens local model" },
            ]),
        ]),
    ];

    /// <summary>The agents the panel can talk to: those Karvon knows, then the user's own ACP agents.</summary>
    public static IReadOnlyList<IAgentBackend> Backends(Settings settings) =>
    [
        new CodexBackend(),
        new ModelBackend(ModelProvider.Claude, Keyring.System),
        new ModelBackend(ModelProvider.OpenRouter, Keyring.System),
        new ModelBackend(ModelProvider.BytePlus, Keyring.System),
        new ModelBackend(ModelProvider.DeepSeek, Keyring.System),
        new ModelBackend(ModelProvider.Groq, Keyring.System),
        new ModelBackend(ModelProvider.Mistral, Keyring.System),
        new ModelBackend(ModelProvider.Ollama) { ContextWindow = () => settings.OllamaContextWindow },
        new ModelBackend(ModelProvider.LmStudio),
        new AcpBackend(AcpAgent.GeminiCli),
        .. settings.AcpAgents.Where(a => a.Name.Length > 0 && a.Command.Length > 0).Select(a => new AcpBackend(
            new AcpAgent(a.Name.ToLowerInvariant().Replace(' ', '-'), a.Name, "An agent of yours, through the Agent Client Protocol", [a.Command], a.Arguments, [], null))),
    ];

    ClaudeViewModel Create()
    {
        var agents = new ClaudeViewModel(Workbench.Settings, WorkingDirectory, EditorContext, Files, () => null)
        {
            Tools = NewToolServer(),
            Backends = Backends(Workbench.Settings),
        };
        Wire(agents, ToolWindowId, "the agent", () => agents.AgentName, "agents");
        agents.Remote = Remote;
        agents.RemoteKind = "agents";
        return agents;
    }

    /// <summary>View > Agents.</summary>
    public void Show()
    {
        Workbench.ShowToolWindow(ToolWindowId);
        Agents.RefreshContext();
        Agents.RequestFocus();
    }

    /// <summary>The conversation the solution had open, kept with it.</summary>
    const string ConversationKey = "agents.conversation";

    /// <summary>Another folder: the conversation runs there; a solution opened gets back the conversation it had.</summary>
    public override async Task WorkspaceChangedAsync()
    {
        ForgetFiles();
        if (_agents is { } agents)
            await agents.OnWorkingDirectoryChangedAsync();
        if (Workbench.WorkspaceState.GetValueOrDefault(ConversationKey) is { Length: > 0 } conversation)
            await Agents.RestoreConversationAsync(conversation);
    }

    /// <summary>The conversation open now, kept with the solution (one never opened this time keeps the one it would restore).</summary>
    public override void SaveWorkspaceState(IDictionary<string, string> state)
    {
        if (_agents is not { } agents)
            return;
        if (agents.SessionId is { } session)
            state[ConversationKey] = session;
        else
            state.Remove(ConversationKey);
    }

    public override async ValueTask DisposeAsync()
    {
        if (_agents is { } agents)
            await agents.DisposeAsync();
    }
}
