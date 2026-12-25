using System.Text.Json;
using System.Text.Json.Nodes;

namespace Karvon.Services;

/// <summary>Per-user settings persisted to ~/.config/karvon/settings.json.</summary>
public sealed class Settings
{
    public string? LastSolution { get; set; }
    public double EditorZoom { get; set; } = 1.0;

    /// <summary>
    /// The OS view: the tool windows as apps, those pinned and open in a dock (as Ubuntu's), the rest in an apps grid over
    /// the IDE, instead of the activity bars. Off: the IDE as it always was.
    /// </summary>
    public bool OsView { get; set; }

    /// <summary>Where the OS view's dock is: "Left", "Right" or "Bottom".</summary>
    public string DockPosition { get; set; } = "Left";

    /// <summary>The apps (tool window ids) the OS view's dock keeps, in their order; null for the first ones it has.</summary>
    public List<string>? DockPinned { get; set; }

    /// <summary>The OS view's apps grid in the order its apps were dragged to; null for their names' order.</summary>
    public List<string>? AppsOrder { get; set; }

    /// <summary>Tool window id → dock side ("Left", "Right", "Bottom") for windows the user moved.</summary>
    public Dictionary<string, string> ToolLayout { get; set; } = [];

    /// <summary>Tool group sizes, their front tabs and the main window's size (per user, like Visual Studio's window layout).</summary>
    public WindowLayout Layout { get; set; } = new();

    public sealed class WindowLayout
    {
        public double? LeftWidth { get; set; }
        public double? RightWidth { get; set; }
        public double? BottomHeight { get; set; }

        /// <summary>A side group folded to its activity bar.</summary>
        public bool LeftCollapsed { get; set; }
        public bool RightCollapsed { get; set; }

        /// <summary>The bottom group minimized to its tabs, and on Auto Hide (shown over the documents only when asked for).</summary>
        public bool BottomCollapsed { get; set; }
        public bool BottomAutoHide { get; set; }

        /// <summary>Dock side ("Left", "Right", "Bottom") → the tool window in front.</summary>
        public Dictionary<string, string> SelectedTools { get; set; } = [];

        /// <summary>Dock side → its tool windows in the order they were dragged to (the default order otherwise).</summary>
        public Dictionary<string, List<string>> ToolOrder { get; set; } = [];

        /// <summary>Floating tool windows: tool window id → [x, y, width, height] of its window.</summary>
        public Dictionary<string, double[]> FloatingTools { get; set; } = [];

        /// <summary>The window's size when it is not maximized.</summary>
        public double? Width { get; set; }
        public double? Height { get; set; }
        public bool Maximized { get; set; }
    }
    public List<string> RecentSolutions { get; set; } = [];

    /// <summary>When each recent solution was last opened (for the start window's Today / This week groups).</summary>
    public Dictionary<string, DateTime> RecentOpened { get; set; } = [];

    /// <summary>Solutions pinned to the top of the start window's recent list.</summary>
    public List<string> PinnedSolutions { get; set; } = [];

    /// <summary>Template identities used for new projects, most recent first.</summary>
    public List<string> RecentTemplates { get; set; } = [];

    public string? NewProjectLocation { get; set; }

    /// <summary>Claude Code panel: model alias ("default", "opus"...) and permission mode.</summary>
    public string? ClaudeModel { get; set; }

    public string? ClaudePermissionMode { get; set; }

    /// <summary>Claude Code reasoning effort chosen in the Modes menu (low ... max).</summary>
    public string? ClaudeEffort { get; set; }

    /// <summary>Remote Control was left on: each conversation's CLI turns it on as it starts.</summary>
    public bool ClaudeRemoteControl { get; set; }

    /// <summary>An agent's questions may be answered from Telegram (Karvon's own about a destructive call too, with its warning, once).</summary>
    public bool TelegramApproves { get; set; } = true;

    /// <summary>What an agent does shows in Telegram as it goes (one message, edited); off, only its questions and its answer.</summary>
    public bool TelegramProgress { get; set; } = true;

    /// <summary>Claude Code gets Karvon's tools: the Database Explorer's data sources and the Docker engine (mcp__karvon__*).</summary>
    public bool ClaudeKarvonTools { get; set; } = true;

    /// <summary>
    /// Claude uses Karvon's tools for what they do: a Bash command they cover (dotnet build, docker, psql, ssh to a server,
    /// Jira's API) does not run, and Claude is told the tool instead.
    /// </summary>
    public bool ClaudeKarvonToolsFirst { get; set; } = true;

    /// <summary>
    /// Claude Code's own tools are kept away from the secrets on the machine: the files that hold them are not read or
    /// changed, and a shell command that reads one or asks a secret store does not run (Karvon's PreToolUse hook).
    /// </summary>
    public bool ClaudeKeepSecretsAway { get; set; } = true;

    /// <summary>
    /// Claude Code's shell runs in its own sandbox (bubblewrap on Linux, Seatbelt on macOS): what holds secrets not
    /// readable, no command out of it, the package registries reached without a prompt (<see cref="Karvon.Claude.ClaudeSandbox"/>).
    /// On at first, but on a Windows without WSL2 (there it runs in WSL2: Claude Code starts in it). Where it cannot start
    /// (bubblewrap or socat missing, AppArmor's restriction) Claude Code runs without it and Karvon says why; on Linux it
    /// shuts out every Unix socket (ssh-agent's too).
    /// </summary>
    public bool ClaudeSandbox { get; set; } = Karvon.Claude.ClaudeWsl.HasSandbox;

    /// <summary>
    /// Karvon's strict sandbox for the agents (<see cref="Karvon.Claude.ProjectSandbox"/>): their shells (Claude Code's in its
    /// own sandbox, the Agents panel's in bubblewrap) see the project, the toolchains and caches, and nothing else of the
    /// user's; their file tools are kept to the project. A command that needs more is run outside it only when the user
    /// says so (run_outside_sandbox). On at first (but on a Windows without WSL2): what the agents need beyond the project
    /// goes through Karvon's tools. Where the sandbox cannot start, Claude Code does not, and Karvon says why.
    /// </summary>
    public bool StrictSandbox { get; set; } = Karvon.Claude.ClaudeWsl.HasSandbox;

    /// <summary>
    /// The sandboxes' first values were made for this Windows (on where WSL2 is, off where it is not). 0.14.0 saved them on
    /// everywhere, though Claude Code could not start with them on a Windows without WSL2: they are made again once.
    /// </summary>
    public bool SandboxChecked { get; set; }

    /// <summary>The user's folders the agents may read besides the project, in the strict sandbox.</summary>
    public List<string> SandboxReadFolders { get; set; } = [];

    /// <summary>The user's folders the agents may change besides the project, in the strict sandbox.</summary>
    public List<string> SandboxWriteFolders { get; set; } = [];

    /// <summary>The strict sandbox for a project in <paramref name="workspace"/>, when it is on.</summary>
    /// <param name="workspaceFolders">The workspace's other folders: the agents change them as the project's own.</param>
    public Karvon.Claude.ProjectSandbox? SandboxFor(string workspace, IEnumerable<string>? extraReadable = null, IEnumerable<string>? extraHidden = null,
        IEnumerable<string>? workspaceFolders = null) =>
        StrictSandbox ? new Karvon.Claude.ProjectSandbox(workspace, SandboxReadFolders, SandboxWriteFolders.Concat(workspaceFolders ?? []), extraReadable: extraReadable, extraHidden: extraHidden) : null;

    /// <summary>
    /// What Claude Code sends the model goes through a gateway inside Karvon (its HTTPS proxy), which marks the
    /// secrets in it (Karvon.Claude's ClaudeGateway): beside the hook that marks what Claude Code's own tools give it,
    /// it covers what else a request holds (a file attached with @). On at first; a machine where the gateway cannot
    /// start goes straight to the API, and says so. (0.3.10's ClaudeGateway, off at first, is not read.)
    /// </summary>
    public bool ClaudeScanRequests { get; set; } = true;

    /// <summary>
    /// The user's rules for Karvon's tools: a tool's name ("db_query"), or its name and a target ("server_exec@prod-1",
    /// "db_query@shop", "k8s_scale@prod"), to "allow", "ask" or "deny"; enforced by Karvon's tool server whatever Claude
    /// Code's permission mode (<see cref="Karvon.Claude.ClaudeToolPolicy"/>).
    /// </summary>
    public Dictionary<string, string> ClaudeToolRules { get; set; } = [];

    /// <summary>
    /// The folders the user trusts, and what is in them: only there do Claude's sessions use what the repository brings, and
    /// build, test and run its code without asking (<see cref="Karvon.Claude.WorkspaceTrust"/>). This machine's, not synced.
    /// </summary>
    public List<string> TrustedFolders { get; set; } = [];

    /// <summary>What Claude does with Karvon's tools shows in Karvon: a query's results, a container's logs, the build, a search...</summary>
    public bool ClaudeShowToolActivity { get; set; } = true;

    /// <summary>
    /// How many minutes an agent's call waits for the user's approval (0: until it is answered). Not answered by then, the
    /// call does not run, and the agent is told to go on with what needs none: the user may be away.
    /// </summary>
    public int ClaudeApprovalWaitMinutes { get; set; } = 10;

    /// <summary>A conversation that stopped at the usage limit is told to go on when the limit resets.</summary>
    public bool ClaudeContinueAfterLimit { get; set; } = true;

    /// <summary>The context size, in tokens, Claude Code compacts a conversation near (CLAUDE_CODE_AUTO_COMPACT_WINDOW); null for its own.</summary>
    public int? ClaudeCompactWindow { get; set; }

    /// <summary>Updates: checked each time Karvon Studio starts, downloaded at once, installed as it closes.</summary>
    public bool UpdatesCheck { get; set; } = true;

    public bool UpdatesDownload { get; set; } = true;

    public bool UpdatesInstallOnClose { get; set; } = true;

    /// <summary>When the updates were last checked for.</summary>
    public DateTimeOffset? UpdatesLastCheck { get; set; }

    /// <summary>The ids of the modules turned off in Tools > Get Tools and Features.</summary>
    public List<string> DisabledModules { get; set; } = [];

    /// <summary>The folders of the components removed in Tools > Get Tools and Features: they go when Karvon Studio starts again.</summary>
    public List<string> RemovedComponents { get; set; } = [];

    /// <summary>
    /// The folders where ESLint may check the files (true) or may not (false), as the user answered: it runs a folder's
    /// own ESLint, configuration and plugins, its code. Kept here, never in the folder.
    /// </summary>
    public Dictionary<string, bool> EslintFolders { get; set; } = [];

    /// <summary>Karvon's Docker tools see every container, not only the open solution's compose project.</summary>
    public bool ClaudeAllContainers { get; set; }

    /// <summary>Where the skills marketplace finds skills: github:owner/repo[/folder][@ref], a registry's URL, or a registry on disk.</summary>
    public List<string> SkillSources { get; set; } = ["github:anthropics/skills"];

    /// <summary>The skills marketplace shows Agensi's (agensi.io), read from its MCP server.</summary>
    public bool SkillsAgensi { get; set; } = true;

    /// <summary>The memory file the others (AGENTS.md, GEMINI.md) are generated from.</summary>
    public string SkillsMemorySource { get; set; } = "CLAUDE.md";

    /// <summary>The generated memory files are written again when their source changes (never those written by hand).</summary>
    public bool SkillsSyncMemoryFiles { get; set; } = true;

    /// <summary>Karvon Studio's language (the agent panels' too): "en", "ru" or "uz" (English when not set).</summary>
    public string? UiLanguage { get; set; }

    /// <summary>Karvon's colors: "dark", "light" or "system" (the desktop's); dark when not set. Used from Karvon Studio's start.</summary>
    public string? ColorTheme { get; set; }

    /// <summary>Markdown files show their preview beside the editor, as in Visual Studio 2022's Markdown editor.</summary>
    public bool MarkdownPreview { get; set; } = true;

    /// <summary>The Markdown preview is below the editor instead of to its right.</summary>
    public bool MarkdownPreviewBelow { get; set; }

    /// <summary>
    /// Debug > Enable Hot Reload: a run whose language applies code changes while it runs does so (Ctrl+F5 of a .NET
    /// project runs under dotnet watch).
    /// </summary>
    public bool HotReload { get; set; } = true;

    /// <summary>The editor's inlay hints (parameter names, types), CodeLens, sticky scroll and minimap (View menu).</summary>
    public bool InlayHints { get; set; } = true;

    public bool CodeLens { get; set; } = true;

    public bool StickyScroll { get; set; } = true;

    public bool Minimap { get; set; }

    /// <summary>The caret line's commit after its text (Git > Show Line Blame).</summary>
    public bool LineBlame { get; set; } = true;

    /// <summary>Global default file encoding id ("utf-8", "utf-8-bom", "windows-1251", "cp866", "iso-8859-1", "utf-16-le", "utf-16-be").</summary>
    public string DefaultFileEncoding { get; set; } = "utf-8";

    /// <summary>Checks BOM and falls back when a file is not valid UTF-8.</summary>
    public bool AutoDetectFileEncoding { get; set; } = true;

    /// <summary>Fallback encoding id when bytes are not valid UTF-8.</summary>
    public string FallbackFileEncoding { get; set; } = "windows-1251";

    /// <summary>Remembers the last explicitly selected encoding per file.</summary>
    public bool RememberFileEncodings { get; set; } = true;

    /// <summary>Default encoding id by file extension (e.g. ".pck" -> "windows-1251").</summary>
    public Dictionary<string, string> FileEncodingByExtension { get; set; } = [];

    /// <summary>Default encoding id by folder prefix (not synced across machines).</summary>
    public Dictionary<string, string> FileEncodingByFolder { get; set; } = [];

    /// <summary>Last explicitly selected encoding id by normalized file path (not synced across machines).</summary>
    public Dictionary<string, string> FileEncodings { get; set; } = [];

    /// <summary>Exception Settings: the exceptions each debugger (by its type) breaks on, as chosen.</summary>
    public Dictionary<string, List<string>> ExceptionBreakpoints { get; set; } = [];

    /// <summary>The exceptions each debugger said it can break on, last time it ran (for Exception Settings before it runs).</summary>
    public Dictionary<string, List<Debugging.ExceptionFilter>> ExceptionFilters { get; set; } = [];

    /// <summary>The Claude Code account (its configuration folder) the panel runs with; null for the CLI's own choice.</summary>
    public string? ClaudeAccount { get; set; }

    /// <summary>The agent the Agents panel talks to ("codex", "openrouter", "ollama", "lmstudio", "acp:gemini"...); null for the first.</summary>
    public string? AgentBackend { get; set; }

    /// <summary>The Agents panel's permission mode (Claude Code's panel keeps its own).</summary>
    public string? AgentPermissionMode { get; set; }

    /// <summary>
    /// The context window Karvon asks Ollama to load a model with (its options.num_ctx), in tokens: chosen beside the Agents
    /// panel's prompt or in Settings > Claude and Agents; null for Karvon's own (the model's own window when smaller).
    /// </summary>
    public int? OllamaContextWindow { get; set; }

    /// <summary>The Agents panel's reasoning effort.</summary>
    public string? AgentEffort { get; set; }

    /// <summary>The model chosen for each agent besides Claude Code (by its id).</summary>
    public Dictionary<string, string> AgentModels { get; set; } = [];

    /// <summary>The user's own Agent Client Protocol agents for the Agents panel (Gemini CLI is there without one).</summary>
    public List<AcpAgentSetting> AcpAgents { get; set; } = [];
    /// <summary>
    /// Per-solution state of older Karvon versions; it now lives in each solution's .vs folder (see
    /// <see cref="Services.SolutionState"/>), which moves an entry out of here the first time the solution opens.
    /// </summary>
    public Dictionary<string, SolutionState> Solutions { get; set; } = [];

    public sealed class SolutionState
    {
        public List<string> OpenDocuments { get; set; } = [];
        public string? ActiveDocument { get; set; }
        public string? StartupProject { get; set; }
        public string? LaunchProfile { get; set; }
        public string Configuration { get; set; } = "Debug";
        public Dictionary<string, List<int>> Breakpoints { get; set; } = [];
        public List<string> Watches { get; set; } = [];
    }

    /// <summary>Karvon's configuration folder (~/.config/karvon, or KARVON_CONFIG_DIR).</summary>
    public static string ConfigDirectory =>
        Environment.GetEnvironmentVariable("KARVON_CONFIG_DIR") is { Length: > 0 } dir ? dir
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify), "karvon");

    static string FilePath => Path.Combine(ConfigDirectory, "settings.json");

    /// <summary>The file they are kept in.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string SettingsFile => _file ?? FilePath;

    const int MaxRecent = 20;

    public void AddRecent(string solutionPath)
    {
        LastSolution = solutionPath;
        RecentSolutions.Remove(solutionPath);
        RecentSolutions.Insert(0, solutionPath);
        RecentOpened[solutionPath] = DateTime.Now;
        // Pinned entries never fall off the list.
        while (RecentSolutions.Count > MaxRecent && RecentSolutions.LastOrDefault(p => !PinnedSolutions.Contains(p)) is { } oldest)
            RemoveRecent(oldest);
    }

    public void RemoveRecent(string solutionPath)
    {
        RecentSolutions.Remove(solutionPath);
        RecentOpened.Remove(solutionPath);
        PinnedSolutions.Remove(solutionPath);
        if (LastSolution == solutionPath)
            LastSolution = RecentSolutions.FirstOrDefault();
    }

    public void AddRecentTemplate(string identity)
    {
        RecentTemplates.Remove(identity);
        RecentTemplates.Insert(0, identity);
        if (RecentTemplates.Count > 5)
            RecentTemplates.RemoveRange(5, RecentTemplates.Count - 5);
    }

    const int MaxRememberedFileEncodings = 500;

    public void RememberFileEncoding(string path, string encodingId)
    {
        var full = Editor.FileEncodingPreferences.NormalizePath(path);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        foreach (var existing in FileEncodings.Keys.Where(k => string.Equals(Editor.FileEncodingPreferences.NormalizePath(k), full, comparison)).ToList())
            FileEncodings.Remove(existing);
        FileEncodings[full] = encodingId;
        while (FileEncodings.Count > MaxRememberedFileEncodings && FileEncodings.Keys.FirstOrDefault() is { } oldest)
            FileEncodings.Remove(oldest);
    }

    /// <summary>The settings file (the configuration folder's, or a test's own).</summary>
    string? _file;

    /// <summary>The settings as they were read or last written here: what changed since is what <see cref="Save"/> writes.</summary>
    JsonNode? _saved;

    static readonly Lock Gate = new();

    /// <summary>Whether Windows' sandbox can run (WSL2), as a test has it: Windows and its WSL2 elsewhere.</summary>
    internal static readonly AsyncLocal<bool?> WindowsSandbox = new();

    public static Settings Load(string? file = null)
    {
        file ??= FilePath;
        try
        {
            Settings? settings = null;
            if (File.Exists(file))
            {
                lock (Gate)
                using (Lock(file))
                    settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(file));
            }
            settings ??= new Settings();
            settings._file = file;
            // As the file has them: what is changed below is a change, written by the next Save (else SandboxChecked
            // was never written, and the sandbox the user turned off came back on at each start).
            settings._saved = JsonSerializer.SerializeToNode(settings);
            if (!settings.SandboxChecked && (WindowsSandbox.Value ?? (OperatingSystem.IsWindows() ? Karvon.Claude.ClaudeWsl.HasSandbox : null)) is { } sandbox)
            {
                settings.ClaudeSandbox = settings.StrictSandbox = sandbox;
                settings.SandboxChecked = true;
            }
            return settings;
        }
        catch (Exception)
        {
            // Corrupt settings should never block startup.
        }
        return new Settings { _file = file };
    }

    /// <summary>Settings Sync on this machine: null when it is off.</summary>
    public SettingsSyncState? Sync { get; set; }

    /// <summary>Saved (written, or not when in memory): Settings Sync sends what changed.</summary>
    public event Action? Saved;

    /// <summary>Kept in memory only: <see cref="Save"/> does not write it (a test's own settings, beside those the others share).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool InMemory { get; set; }

    /// <summary>
    /// Written: what changed here since it was read or last written, over the file as it is now. Another Karvon Studio
    /// may have written it since, and what that one changed stays (each writing its whole settings brought back what
    /// the other had changed, a setting turned off coming back on). The file is replaced whole, never seen half written.
    /// </summary>
    public void Save()
    {
        Saved?.Invoke();
        if (InMemory)
            return;
        var file = _file ?? FilePath;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var mine = JsonSerializer.SerializeToNode(this)!;
            lock (Gate)
            using (Lock(file))
            {
                var merged = _saved is not null && Read(file) is JsonObject theirs ? Merge(_saved, mine, theirs)! : mine;
                var temporary = $"{file}.{Environment.ProcessId}.tmp";
                File.WriteAllText(temporary, merged.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                File.Move(temporary, file, overwrite: true);
            }
            _saved = mine;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    static JsonNode? Read(string file)
    {
        try
        {
            return File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file)) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The file to this process until disposed: another Karvon Studio reading or writing it waits. Null when it cannot be
    /// had (a folder it cannot write, another holding it for seconds): read or written then all the same.
    /// </summary>
    static FileStream? Lock(string file)
    {
        for (var attempt = 0; attempt < 40; attempt++)
        {
            try
            {
                return new FileStream(file + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException)
            {
                Thread.Sleep(50);
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
        }
        return null;
    }

    /// <summary>Theirs with what changed here since <paramref name="saved"/>: an object member by member, anything else whole.</summary>
    static JsonNode? Merge(JsonNode? saved, JsonNode? mine, JsonNode? theirs)
    {
        if (JsonNode.DeepEquals(saved, mine))
            return theirs?.DeepClone();
        if (saved is not JsonObject before || mine is not JsonObject now || theirs is not JsonObject other)
            return mine?.DeepClone();
        var merged = new JsonObject();
        foreach (var name in now.Select(p => p.Key).Union(other.Select(p => p.Key)).Union(before.Select(p => p.Key)))
        {
            var was = before.TryGetPropertyValue(name, out var savedValue);
            var here = now.TryGetPropertyValue(name, out var value);
            var there = other.TryGetPropertyValue(name, out var theirValue);
            if (was == here && JsonNode.DeepEquals(savedValue, value))
            {
                // Not changed here: as the other left it.
                if (there)
                    merged[name] = theirValue?.DeepClone();
            }
            else if (here)
                merged[name] = was && there ? Merge(savedValue, value, theirValue) : value?.DeepClone();
        }
        return merged;
    }
}

/// <summary>An agent that speaks the Agent Client Protocol, as the user added it: its name, its program and what makes it speak ACP.</summary>
public sealed class AcpAgentSetting
{
    public string Name { get; set; } = "";

    /// <summary>The program: a name looked for as a terminal would, or a full path.</summary>
    public string Command { get; set; } = "";

    public List<string> Arguments { get; set; } = [];
}
