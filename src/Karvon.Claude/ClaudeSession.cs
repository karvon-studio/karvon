using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Karvon.Claude.Tools;

namespace Karvon.Claude;

public sealed record ClaudeStartOptions(
    string Executable,
    string WorkingDirectory,
    string? Model = null,
    string? PermissionMode = null,
    string? Resume = null,
    ClaudeAccount? Account = null,
    ClaudeToolServer? Tools = null,
    string? McpConfigFile = null,
    bool GuardSecrets = true,
    bool Sandbox = false,
    bool Trusted = true,
    string? AuditDirectory = null,
    bool Gateway = false,
    ProjectSandbox? Confine = null,
    ClaudeWsl.Target? Wsl = null,
    int? CompactWindow = null,
    IReadOnlyList<string>? AddDirectories = null);

/// <summary>
/// One running Claude Code CLI in headless streaming mode (the interface the Agent SDK uses): JSON lines on
/// stdin/stdout, prompts as user messages, permission prompts as can_use_tool control requests answered by Karvon,
/// and control requests (initialize, interrupt, set_permission_mode, set_model, remote_control) with matching responses.
/// The CLI echoes each prompt as it takes it up; those Karvon did not send come from claude.ai (Remote Control).
/// With <see cref="ClaudeStartOptions.Tools"/> it also serves Karvon's own tools (an "sdk" MCP server): calls that only
/// read are allowed here, the others ask as any tool does.
/// </summary>
public sealed class ClaudeSession : IAgentSession
{
    static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    readonly Process _process;
    readonly StreamWriter _stdin;
    readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> _pending = new();
    readonly ConcurrentDictionary<string, bool> _sent = new();
    readonly SemaphoreSlim _writeLock = new(1, 1);
    readonly StringBuilder _stderr = new();
    readonly Task _reader;
    readonly TaskCompletionSource<bool> _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly TaskCompletionSource<bool> _stderrDone = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly CancellationTokenSource _toolCalls = new();
    ClaudeToolServer? _tools;

    /// <summary>The folder the session works in (its Bash commands start there).</summary>
    string? _workingDirectory;

    /// <summary>Karvon's strict sandbox the session's file tools are kept to; null when it is off.</summary>
    ProjectSandbox? _confine;

    /// <summary>The guard of the secrets is on; off, only what no agent gets is kept (<see cref="SealedFiles"/>).</summary>
    bool _guardSecrets = true;

    /// <summary>A tool's output as the model gets it.</summary>
    string Hidden(string text) => SealedFiles.Filter(_guardSecrets ? SecretMasks.Hide(text) : SecretMasks.HideSealed(text));

    /// <summary>The folder it was started in.</summary>
    public string? WorkingDirectory => _workingDirectory;

    /// <summary>The gateway what it sends the model goes through (<see cref="ClaudeGateway"/>); null when it goes straight.</summary>
    public ClaudeGateway? Gateway { get; private init; }

    /// <summary>Why the gateway asked for could not start (the session went straight to the API); null when it did, or was not asked for.</summary>
    public string? GatewayProblem { get; private init; }

    static bool ThirdParty(IDictionary<string, string?> environment) =>
        new[] { "CLAUDE_CODE_USE_BEDROCK", "CLAUDE_CODE_USE_VERTEX", "CLAUDE_CODE_USE_FOUNDRY" }.Any(name =>
            environment.TryGetValue(name, out var value) && value is { Length: > 0 } and not "0" and not "false");

    /// <summary>Its audit trail: each tool call Claude asked for, what decided it, what ran; null when none is kept.</summary>
    public ClaudeAudit? Audit { get; private init; }

    /// <summary>The permission requests the user is asked (by Karvon's card), for the trail to say how each was answered.</summary>
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string? ToolUseId, string Tool)> _asked = new();

    int _requestCounter;
    bool _disposed;

    ClaudeSession(Process process)
    {
        _process = process;
        // UTF-8 whatever the console code page is (Windows), as JSON lines.
        _stdin = new StreamWriter(process.StandardInput.BaseStream, new UTF8Encoding(false)) { NewLine = "\n" };
        // The exit is awaited through Exited, not Process.WaitForExit: on .NET Framework that throws (NullReference in
        // AsyncStreamReader) while stderr is read asynchronously, which brought Visual Studio down.
        _process.EnableRaisingEvents = true;
        _process.Exited += (_, _) => _exited.TrySetResult(true);
        if (_process.HasExited)
            _exited.TrySetResult(true);
        _process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null)
            {
                _stderrDone.TrySetResult(true);
                return;
            }
            lock (_stderr)
            {
                _stderr.AppendLine(e.Data);
                if (_stderr.Length > 8000)
                    _stderr.Remove(0, _stderr.Length - 8000);
            }
        };
        _process.BeginErrorReadLine();
        _reader = Task.Run(ReadLoopAsync);
    }

    /// <summary>Raised on a background thread for everything the CLI reports.</summary>
    public event Action<ClaudeEvent>? Event;

    /// <summary>Raised on a background thread for each JSON line the CLI writes, as it is (the benchmark keeps them).</summary>
    public event Action<string>? Line;

    /// <summary>The initialize response: slash commands, models, account, current permission mode.</summary>
    public JsonElement Initialization { get; private set; }

    public string? SessionId { get; private set; }

    /// <summary>The variables of Karvon's environment that hold a secret, kept from the CLI (<see cref="ClaudeEnvironment"/>).</summary>
    public IReadOnlyList<string> HiddenVariables { get; private init; } = [];

    public bool HasExited => _process.HasExited;

    /// <summary>The id of the PreToolUse hook Karvon answers for Bash (its shell rules).</summary>
    public const string ShellHook = "karvon_shell";

    /// <summary>Said with each: an edit before the build in the same command is taken for done otherwise.</summary>
    const string NothingRan = "Nothing of this command ran: what else it does, run on its own.";

    const string RedirectNote = "If they cannot do this one, run the same command again: Karvon lets it through then, and the commands of "
        + "this kind after it too.";

    /// <summary>The id of the PreToolUse hook that keeps Claude Code's own tools away from the secrets (<see cref="SecretGuard"/>).</summary>
    public const string SecretsHook = "karvon_secrets";

    /// <summary>The PostToolUse hook that hides the secrets in what Claude Code's own tools give the model, so they can be given back.</summary>
    public const string MasksHook = "karvon_masks";

    /// <summary>The PreToolUse hook that keeps Claude Code's own file tools to the project, in Karvon's strict sandbox.</summary>
    public const string ConfineHook = "karvon_confine";

    /// <summary>JSON as it reads, «» and all (the marks are found in it).</summary>
    static readonly JsonSerializerOptions Unescaped = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The tools whose input a secret's mark is given its value again in (what writes or runs; Grep's pattern).</summary>
    static readonly HashSet<string> Revealed = new(StringComparer.Ordinal) { "Edit", "MultiEdit", "Write", "NotebookEdit", "Bash", "PowerShell", "Grep" };

    /// <summary>
    /// The hooks Karvon answers (as the Agent SDK's callbacks), before a call of Claude Code's own tools: whether it reaches
    /// a secret (with that off, what no agent gets), and a secret's marks given their values again; for Bash whether one of Karvon's tools
    /// does it (when there are shell rules); after a call, its output's secrets marked.
    /// </summary>
    static object Hooks(ClaudeToolServer? tools, bool confine = false)
    {
        List<object> preToolUse = [];
        if (confine)
            preToolUse.Add(new { matcher = ProjectSandbox.FileTools, hookCallbackIds = new[] { ConfineHook } });
        // Asked with the guard off too: what no agent gets is kept whatever the settings (SealedFiles).
        preToolUse.Add(new { matcher = SecretGuard.Tools, hookCallbackIds = new[] { SecretsHook } });
        if (tools is { ShellRules.Count: > 0 })
            preToolUse.Add(new { matcher = "Bash|PowerShell", hookCallbackIds = new[] { ShellHook } });
        return new Dictionary<string, object>
        {
            ["PreToolUse"] = preToolUse,
            // What every tool gives the model, its secrets marked (Karvon's own tools hide theirs already).
            ["PostToolUse"] = new[] { new { matcher = ".*", hookCallbackIds = new[] { MasksHook } } },
        };
    }

    /// <summary>The command-line arguments for <paramref name="options"/> (the SDK's streaming invocation).</summary>
    public static List<string> Arguments(ClaudeStartOptions options)
    {
        List<string> args =
        [
            "--output-format", "stream-json", "--verbose", "--input-format", "stream-json", "--include-partial-messages",
            // Permission prompts come back to Karvon as can_use_tool control requests instead of being denied.
            "--permission-prompt-tool", "stdio",
            // Every prompt is echoed as the CLI takes it up: Karvon's, and those sent from claude.ai with Remote Control.
            "--replay-user-messages",
            // Bypass permissions can be chosen during the session too (the CLI refuses it otherwise); it stays off until chosen.
            "--allow-dangerously-skip-permissions",
        ];
        if (options.PermissionMode is { Length: > 0 } mode && mode != "default")
            args.AddRange(["--permission-mode", mode]);
        if (options.Model is { Length: > 0 } model && model != "default")
            args.AddRange(["--model", model]);
        if (options.Resume is { Length: > 0 } resume)
            args.AddRange(["--resume", resume]);
        // The workspace's other folders: Claude Code's tools reach them as the project's own.
        foreach (var folder in options.AddDirectories ?? [])
            args.AddRange(["--add-dir", options.Wsl is { } guest ? PathsOf(options, guest).ToGuest(folder) : folder]);
        // Its shell in Claude Code's sandbox: Karvon's strict one (the project alone), or the secrets out of its reach (beside
        // the user's own settings).
        // In WSL2 (Windows) they are as Linux has its paths.
        if (options.Confine is { } project)
            args.AddRange(["--settings", options.Wsl is { } wsl ? ClaudeSandbox.Settings(wsl, PathsOf(options, wsl), options.WorkingDirectory, project) : ClaudeSandbox.Settings(project)]);
        else if (options.Sandbox)
            args.AddRange(["--settings", options.Wsl is { } wsl ? ClaudeSandbox.Settings(wsl, PathsOf(options, wsl), options.WorkingDirectory, null) : ClaudeSandbox.Settings(options.WorkingDirectory)]);
        // A folder not trusted yet: its .claude settings (hooks that run at once, allow rules, its .mcp.json approved) and its
        // .mcp.json servers are not read; the user's own are.
        if (!options.Trusted)
            args.AddRange(["--setting-sources", "user"]);
        // In Karvon its tools come before the shell, as the session's system prompt says (Claude Code's own prompt kept).
        if (options.Tools?.SystemPrompt is { Length: > 0 } prompt)
            args.AddRange(["--append-system-prompt", prompt]);
        // Karvon's tools, and the servers of the other agents' configurations given to it, beside the user's own MCP servers.
        // (In WSL2 not the other agents' servers: their commands are Windows'.)
        var servers = options.Wsl is null ? options.McpConfigFile : null;
        if (options.Tools is not null || servers is not null)
        {
            args.Add("--mcp-config");
            if (options.Tools is not null)
                args.Add(ClaudeToolServer.McpConfig);
            if (servers is not null)
                args.Add(servers);
        }
        return args;
    }

    /// <summary>The paths between Karvon and Claude Code in WSL2: those under the project, the user's folder, Karvon's and the temporary folder go across.</summary>
    static WslPaths PathsOf(ClaudeStartOptions options, ClaudeWsl.Target wsl) => new(wsl,
        [options.WorkingDirectory, .. options.AddDirectories ?? [], Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Karvon.Services.Settings.ConfigDirectory, Path.GetTempPath()]);

    public static async Task<ClaudeSession> StartAsync(ClaudeStartOptions options, CancellationToken ct = default)
    {
        // On Windows with a sandbox Claude Code runs in WSL2, where it has one: wsl.exe starts it in the project's folder.
        var wsl = options.Wsl;
        var paths = wsl is null ? null : PathsOf(options, wsl);
        var psi = new ProcessStartInfo(wsl?.Wsl ?? options.Executable)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            // No console window on Windows (Visual Studio is a GUI process).
            CreateNoWindow = true,
            WorkingDirectory = options.WorkingDirectory,
            StandardOutputEncoding = new UTF8Encoding(false),
        };
        var arguments = Arguments(options);
        // The sandbox's settings in a file: a strict sandbox's places would make the command line longer than Windows lets
        // one be (32,767 characters: "The filename or extension is too long").
        var settings = arguments.IndexOf("--settings");
        string? settingsFile = null;
        if (settings >= 0)
            arguments[settings + 1] = settingsFile = SettingsFile(arguments[settings + 1]);
        if (wsl is not null && paths is not null)
        {
            if (settingsFile is not null)
                arguments[settings + 1] = paths.ToGuest(settingsFile);
            if (arguments.IndexOf("--append-system-prompt") is var prompt and >= 0)
                arguments[prompt + 1] = paths.OutText(arguments[prompt + 1]);
            // Its own login shell's PATH (~/.local/bin, the toolchains its profile adds).
            foreach (var arg in new[] { "-d", wsl.Distro, "--cd", options.WorkingDirectory, "--exec", "bash", "-lc", "exec \"$0\" \"$@\"", wsl.Claude })
                psi.ArgumentList.Add(arg);
            // What Karvon's checks hold for the user's home folder holds for the distribution's.
            SecretFiles.AddHome(wsl.Unc(wsl.Home));
        }
        foreach (var arg in arguments)
            psi.ArgumentList.Add(arg);
        // A CLI started from inside another Claude Code session must not think it is nested.
        psi.Environment.Remove("CLAUDECODE");
        psi.Environment["PWD"] = options.WorkingDirectory;
        options.Account?.Apply(psi.Environment);
        // The context it compacts near, as the user chose in Karvon (a value of their own environment's stays).
        if (options.CompactWindow is { } window && !psi.Environment.ContainsKey("CLAUDE_CODE_AUTO_COMPACT_WINDOW"))
            psi.Environment["CLAUDE_CODE_AUTO_COMPACT_WINDOW"] = window.ToString(System.Globalization.CultureInfo.InvariantCulture);
        // What Claude Code sends the model goes through Karvon's gateway, which hides the secrets in it (not with Bedrock,
        // Vertex or Foundry, whose own base URLs Claude Code uses).
        ClaudeGateway? gateway = null;
        string? gatewayProblem = null;
        if (options.Gateway && wsl is not null)
            // It listens on Windows' own address, which WSL2 does not reach as its own; the hook still marks what the tools read.
            gatewayProblem = "Claude Code runs in WSL2, which does not reach it";
        else if (options.Gateway && !ThirdParty(psi.Environment))
        {
            try
            {
                gateway = ClaudeGateway.StartFor(psi.Environment);
            }
            catch (Exception ex) when (ex is System.Net.HttpListenerException or System.Net.Sockets.SocketException or IOException or UriFormatException
                or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
            {
                // Without it the session goes straight to the API (the hook still marks what the tools give the model).
                gatewayProblem = ex.Message;
            }
        }
        gateway?.Apply(psi.Environment);
        var hidden = ClaudeEnvironment.Clean(psi.Environment);
        if (wsl is not null)
            ShareWithWsl(psi.Environment);
        Process process;
        try
        {
            process = Process.Start(psi) ?? throw new InvalidOperationException("Claude Code could not be started.");
        }
        catch
        {
            Delete(settingsFile);
            if (gateway is not null)
                await gateway.DisposeAsync();
            throw;
        }
        var session = new ClaudeSession(process)
        {
            _settingsFile = settingsFile,
            _paths = paths,
            Gateway = gateway,
            GatewayProblem = gatewayProblem,
            SessionId = options.Resume, _tools = options.Tools, _workingDirectory = options.WorkingDirectory, _confine = options.Confine, _guardSecrets = options.GuardSecrets, HiddenVariables = hidden,
            Audit = options.AuditDirectory is { } audit ? ClaudeAudit.Start(audit) : null,
        };
        session.Audit?.SessionId = options.Resume;
        gateway?.Hidden += kinds => session.Audit?.Scanned(kinds);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            session.Initialization = await session.RequestAsync(new { subtype = "initialize", hooks = Hooks(options.Tools, options.Confine is not null) }, timeout.Token);
        }
        catch (Exception ex)
        {
            await session.DisposeAsync();
            // A CLI that quits at once (not signed in, no access...) says why on stderr; "the pipe has been ended" does not.
            if (session._exited.Task.IsCompleted && session.StderrTail(6) is { Length: > 0 } reason)
                throw new InvalidOperationException(reason, ex);
            throw;
        }
        return session;
    }

    /// <summary>
    /// Sends a prompt: images first (as the Messages API recommends), then the text, then extra text blocks such as
    /// the editor context.
    /// </summary>
    public Task SendUserMessageAsync(string text, IEnumerable<string>? extraBlocks = null, IEnumerable<ClaudeImage>? images = null)
    {
        var content = new List<object>();
        foreach (var image in images ?? [])
            content.Add(new { type = "image", source = new { type = "base64", media_type = image.MediaType, data = image.Base64 } });
        if (text.Length > 0)
            content.Add(new { type = "text", text });
        foreach (var block in extraBlocks ?? [])
            content.Add(new { type = "text", text = block });
        return WriteAsync(new
        {
            type = "user",
            message = new { role = "user", content },
            parent_tool_use_id = (string?)null,
            session_id = SessionId ?? "default",
            uuid = NewPromptId(),
        });
    }

    /// <summary>
    /// Runs a slash command (/context, /effort high, /model sonnet...). The CLI only treats a message as a
    /// command when its content is the plain command string, so nothing else may go with it.
    /// </summary>
    public Task SendCommandAsync(string command) =>
        WriteAsync(new
        {
            type = "user",
            message = new { role = "user", content = command },
            parent_tool_use_id = (string?)null,
            session_id = SessionId ?? "default",
            uuid = NewPromptId(),
        });

    /// <summary>An id for a prompt Karvon sends, so its echo is told apart from prompts sent from elsewhere.</summary>
    string NewPromptId()
    {
        var id = Guid.NewGuid().ToString();
        _sent[id] = true;
        return id;
    }

    /// <summary>
    /// Answers a can_use_tool request: allow (optionally with changed input / remembered rules) or deny, as
    /// <paramref name="by"/> decided (for the audit trail).
    /// </summary>
    public Task RespondToPermissionAsync(string requestId, ClaudePermissionDecision decision, string by = "the user")
    {
        if (_asked.TryRemove(requestId, out var call))
            Audit?.Decided(call.ToolUseId, call.Tool, decision.Allow ? "allow" : "deny", by, decision.Message);
        return WriteAsync(new
        {
            type = "control_response",
            response = new { subtype = "success", request_id = requestId, response = decision.ToResponse() },
        });
    }

    public Task InterruptAsync() => RequestAsync(new { subtype = "interrupt" });

    public Task SetPermissionModeAsync(string mode) => RequestAsync(new { subtype = "set_permission_mode", mode });

    /// <summary>
    /// Turns Remote Control on or off: on, the conversation can be continued from claude.ai/code or the Claude app, and the
    /// response carries its session_url there.
    /// </summary>
    public Task<JsonElement> SetRemoteControlAsync(bool enabled) => RequestAsync(new { subtype = "remote_control", enabled });

    /// <summary>Whether the signed-in account can use Remote Control (a claude.ai sign-in); null when the CLI does not say.</summary>
    public bool? IsRemoteControlAvailable =>
        Initialization.ValueKind == JsonValueKind.Object && Initialization.TryGetProperty("remote_control_available", out var available)
            ? available.ValueKind == JsonValueKind.True ? true : available.ValueKind == JsonValueKind.False ? false : null
            : null;

    public Task SetModelAsync(string? model) => RequestAsync(new { subtype = "set_model", model = model is null or "default" ? null : model });

    /// <summary>Plan limits (session / weekly windows), subscription and what drives usage.</summary>
    public Task<JsonElement> GetUsageAsync() => RequestAsync(new { subtype = "get_usage" });

    /// <summary>Effective settings and what is applied (model, effort...).</summary>
    public Task<JsonElement> GetSettingsAsync() => RequestAsync(new { subtype = "get_settings" });

    /// <summary>Applies settings for this session only, as command-line flags would (e.g. effortLevel).</summary>
    public Task ApplyFlagSettingsAsync(object settings) => RequestAsync(new { subtype = "apply_flag_settings", settings });

    public Task<JsonElement> McpStatusAsync() => RequestAsync(new { subtype = "mcp_status" });

    public Task McpReconnectAsync(string serverName) => RequestAsync(new { subtype = "mcp_reconnect", serverName });

    public Task McpToggleAsync(string serverName, bool enabled) => RequestAsync(new { subtype = "mcp_toggle", serverName, enabled });

    /// <summary>Starts a server's OAuth sign-in; the result carries the URL to open in the browser.</summary>
    public Task<JsonElement> McpAuthenticateAsync(string serverName) => RequestAsync(new { subtype = "mcp_authenticate", serverName });

    async Task<JsonElement> RequestAsync(object request, CancellationToken ct = default)
    {
        var id = $"req_{Interlocked.Increment(ref _requestCounter)}_{Random.Shared.Next():x8}";
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        using var registration = ct.Register(() => tcs.TrySetCanceled());
        try
        {
            await WriteAsync(new { type = "control_request", request_id = id, request });
            return await tcs.Task;
        }
        finally
        {
            // Not left waiting when it could not be sent: the CLI's exit would end it later with an error nobody awaits.
            _pending.TryRemove(id, out _);
        }
    }

    async Task WriteAsync(object message)
    {
        var line = JsonSerializer.Serialize(message, Json);
        if (_paths is { } paths)
            line = paths.Out(line);
        await _writeLock.WaitAsync();
        try
        {
            if (_process.HasExited)
                throw new InvalidOperationException("Claude Code is not running.");
            await _stdin.WriteLineAsync(line);
            await _stdin.FlushAsync();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // Its input closed under the write: it exited, or is exiting. Said as the callers know it.
            throw new InvalidOperationException("Claude Code is not running.", ex);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    async Task ReadLoopAsync()
    {
        try
        {
            while (await _process.StandardOutput.ReadLineAsync() is { } read)
            {
                if (!read.StartsWith('{'))
                    continue;
                string line;
                try
                {
                    line = _paths is { } paths ? paths.In(read) : read;
                }
                catch (JsonException)
                {
                    continue;
                }
                Line?.Invoke(line);
                JsonDocument doc;
                try
                {
                    doc = JsonDocument.Parse(line);
                }
                catch (JsonException)
                {
                    continue;
                }
                using (doc)
                    Dispatch(doc.RootElement);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }
        await WaitForExitAsync(CancellationToken.None);
        foreach (var pending in _pending.Values)
            pending.TrySetException(new InvalidOperationException("Claude Code exited."));
        string stderr;
        lock (_stderr)
            stderr = _stderr.ToString();
        if (!_disposed)
            Event?.Invoke(new ClaudeExited(_process.ExitCode, stderr));
    }

    void Dispatch(JsonElement root)
    {
        if (ClaudeProtocol.Str(root, "type") == "control_response" && root.TryGetProperty("response", out var response))
        {
            if (ClaudeProtocol.Str(response, "request_id") is { } id && _pending.TryRemove(id, out var tcs))
            {
                if (ClaudeProtocol.Str(response, "subtype") == "error")
                    tcs.TrySetException(new InvalidOperationException(ClaudeProtocol.Str(response, "error") ?? "Request failed."));
                else
                    tcs.TrySetResult(response.TryGetProperty("response", out var body) ? body.Clone() : default);
            }
            return;
        }
        if (ClaudeProtocol.Str(root, "type") == "user" && root.TryGetProperty("isReplay", out var replay) && replay.ValueKind == JsonValueKind.True
            && !(root.TryGetProperty("isCompactSummary", out var summary) && summary.ValueKind == JsonValueKind.True))
        {
            // The echo of a prompt Karvon sent (shown when it was sent), or one sent from claude.ai.
            if (ClaudeProtocol.Str(root, "uuid") is { } uuid && _sent.TryRemove(uuid, out _)
                || root.TryGetProperty("isSynthetic", out var synthetic) && synthetic.ValueKind == JsonValueKind.True)
                return;
            foreach (var ev in ClaudeProtocol.Parse(root))
                if (ev is ClaudeUserText { ParentToolUseId: null } user && ClaudeProtocol.PromptText(user.Text) is { } text
                    && (text.Length > 0 || user.Images.Count > 0))
                    Event?.Invoke(new ClaudeRemotePrompt(text, user.Images));
            return;
        }
        if (ClaudeProtocol.Str(root, "type") == "control_request" && root.TryGetProperty("request", out var control)
            && ClaudeProtocol.Str(control, "subtype") == "mcp_message" && control.TryGetProperty("message", out var message))
        {
            _ = AnswerMcpAsync(ClaudeProtocol.Str(root, "request_id"), ClaudeProtocol.Str(control, "server_name"), message.Clone());
            return;
        }
        if (ClaudeProtocol.Str(root, "type") == "control_request" && root.TryGetProperty("request", out var hook)
            && ClaudeProtocol.Str(hook, "subtype") == "hook_callback")
        {
            _ = AnswerHookAsync(ClaudeProtocol.Str(root, "request_id"), hook.Clone());
            return;
        }
        foreach (var ev in ClaudeProtocol.Parse(root))
        {
            if (ev is ClaudeInit init)
            {
                SessionId = init.SessionId;
                Audit?.SessionId = init.SessionId;
            }
            Trail(ev);
            // Reading or building through Karvon's tools needs no approval (as Read and Grep need none), nor what the user's
            // rules allow; what they deny is denied at once.
            if (ev is ClaudePermissionRequest request && _tools?.Decide(request.ToolName, request.Input, this) is { Rule: not ToolRule.Ask } decision)
            {
                Audit?.Decided(request.ToolUseId, request.ToolName, decision.Rule == ToolRule.Allow ? "allow" : "deny",
                    decision.Reason is null ? "the user's rules for Karvon's tools" : "the tool", decision.Rule == ToolRule.Deny ? decision.Refusal : null);
                _ = AnswerQuietlyAsync(request, decision.Rule == ToolRule.Allow
                    ? ClaudePermissionDecision.AllowOnce(request.Input)
                    : ClaudePermissionDecision.Deny(decision.Refusal));
                continue;
            }
            if (ev is ClaudePermissionRequest asked)
            {
                _asked[asked.RequestId] = (asked.ToolUseId, asked.ToolName);
                Audit?.Decided(asked.ToolUseId, asked.ToolName, "ask", "Claude Code, which asks the user");
            }
            Event?.Invoke(ev);
        }
    }

    /// <summary>What the trail keeps of what the CLI said: the calls Claude asked for, answers given elsewhere, what Claude got back.</summary>
    void Trail(ClaudeEvent ev)
    {
        if (Audit is not { } audit)
            return;
        switch (ev)
        {
            case ClaudeAssistant assistant:
                foreach (var use in assistant.Blocks.OfType<ClaudeToolUseBlock>())
                    audit.Requested(use.Id, use.Name, use.Input);
                break;
            case ClaudePermissionCancelled cancelled when _asked.TryRemove(cancelled.RequestId, out var call):
                audit.Decided(call.ToolUseId, call.Tool, "answered", "the user, on another device (Remote Control)");
                break;
            case ClaudeToolResults results:
                foreach (var result in results.Results)
                    audit.Result(result.ToolUseId, result.IsError, result.Content.Length);
                break;
        }
    }

    async Task AnswerQuietlyAsync(ClaudePermissionRequest request, ClaudePermissionDecision decision)
    {
        try
        {
            await RespondToPermissionAsync(request.RequestId, decision);
        }
        catch (InvalidOperationException)
        {
            // The CLI exited meanwhile.
        }
    }

    /// <summary>
    /// Karvon's PreToolUse hooks: a call that reaches a secret is denied, with why; a Bash command one of Karvon's tools does
    /// is denied the first time, its reason the tool to use instead; the same command again, and anything else, goes on
    /// as it would (nothing said).
    /// </summary>
    async Task AnswerHookAsync(string? requestId, JsonElement request)
    {
        object answer = new { };
        if (ClaudeProtocol.Str(request, "callback_id") == ConfineHook && _confine is { } project && request.TryGetProperty("input", out var confined)
            && ClaudeProtocol.Str(confined, "tool_name") is { } fileTool && confined.TryGetProperty("tool_input", out var fileInput)
            && project.Check(fileTool, fileInput) is { } outside)
        {
            Audit?.Decided(ClaudeProtocol.Str(confined, "tool_use_id") ?? ClaudeProtocol.Str(request, "tool_use_id"), fileTool, "deny", "Karvon's sandbox", outside);
            answer = new { hookSpecificOutput = new { hookEventName = "PreToolUse", permissionDecision = "deny", permissionDecisionReason = outside } };
        }
        else if (ClaudeProtocol.Str(request, "callback_id") == MasksHook && request.TryGetProperty("input", out var done)
            && ClaudeProtocol.Str(done, "tool_name") is { } doneTool && !doneTool.StartsWith(ClaudeToolServer.Prefix, StringComparison.Ordinal)
            && done.TryGetProperty("tool_response", out var response)
            && SecretMasks.Map(System.Text.Json.Nodes.JsonNode.Parse(response.GetRawText()), Hidden) is { } masked)
        {
            // The same shape as the tool's own output, every string of it with its secrets marked.
            Audit?.Scanned(SecretMasks.Kinds(masked.ToJsonString(Unescaped)));
            answer = new { hookSpecificOutput = new { hookEventName = "PostToolUse", updatedToolOutput = masked } };
        }
        else if (ClaudeProtocol.Str(request, "callback_id") == SecretsHook && request.TryGetProperty("input", out var called)
            && ClaudeProtocol.Str(called, "tool_name") is { } tool && called.TryGetProperty("tool_input", out var calledInput)
            && SecretGuard.Check(tool, calledInput, _workingDirectory, !_guardSecrets) is { } reason)
        {
            Audit?.Decided(ClaudeProtocol.Str(called, "tool_use_id") ?? ClaudeProtocol.Str(request, "tool_use_id"), tool, "deny", "Karvon's guard of the secrets", reason);
            answer = new { hookSpecificOutput = new { hookEventName = "PreToolUse", permissionDecision = "deny", permissionDecisionReason = reason } };
        }
        else if (_guardSecrets && ClaudeProtocol.Str(request, "callback_id") == SecretsHook && request.TryGetProperty("input", out var writing)
            && ClaudeProtocol.Str(writing, "tool_name") is { } writer && Revealed.Contains(writer) && writing.TryGetProperty("tool_input", out var written)
            && SecretMasks.Map(System.Text.Json.Nodes.JsonNode.Parse(written.GetRawText()), SecretMasks.Reveal) is { } revealed)
        {
            // What Claude writes or runs with a secret's mark in it gets the value: the file is not left with a mark, the
            // command runs with the password, and Claude never sees it (what the tool gives back is marked again).
            if (SecretGuard.Check(writer, JsonDocument.Parse(revealed.ToJsonString()).RootElement, _workingDirectory) is { } refused)
                answer = new { hookSpecificOutput = new { hookEventName = "PreToolUse", permissionDecision = "deny", permissionDecisionReason = refused } };
            else
                answer = new { hookSpecificOutput = new { hookEventName = "PreToolUse", updatedInput = revealed } };
        }
        else if (ClaudeProtocol.Str(request, "callback_id") == ShellHook && request.TryGetProperty("input", out var input)
            && ClaudeProtocol.Str(input, "tool_name") is "Bash" or "PowerShell" && input.TryGetProperty("tool_input", out var toolInput)
            && ClaudeProtocol.Str(toolInput, "command") is { } command
            && _tools?.ShellRuleFor(command, _workingDirectory, ClaudeProtocol.Str(input, "tool_name") == "PowerShell") is { } rule
            && Redirects(rule, command))
        {
            Audit?.Decided(ClaudeProtocol.Str(input, "tool_use_id") ?? ClaudeProtocol.Str(request, "tool_use_id"), ClaudeProtocol.Str(input, "tool_name")!,
                "deny", "Karvon's tools before the shell", rule.Name);
            answer = new { hookSpecificOutput = new { hookEventName = "PreToolUse", permissionDecision = "deny", permissionDecisionReason =
                rule.Use + " " + NothingRan + " " + RedirectNote } };
        }
        try
        {
            await WriteAsync(new { type = "control_response", response = new { subtype = "success", request_id = requestId, response = answer } });
        }
        catch (InvalidOperationException)
        {
            // The CLI exited meanwhile.
        }
    }

    /// <summary>
    /// What a Bash result is when Karvon's hook sent the command to its tools (the reason, without the CLI's "hook error"
    /// before it), or null for any other result: nothing failed then, the command just did not run.
    /// </summary>
    public static string? RedirectOf(string result)
    {
        if (!result.Contains(RedirectNote, StringComparison.Ordinal))
            return null;
        const string before = "hook error: ";
        var at = result.IndexOf(before, StringComparison.Ordinal);
        return at < 0 ? result : result[(at + before.Length)..];
    }

    bool Redirects(ClaudeShellRule rule, string command) => _shellRedirects.Redirects(rule.Name, command);

    readonly ShellRedirects _shellRedirects = new();

    /// <summary>A JSON-RPC message for Karvon's MCP server, answered when the tool is done (a query may take a while).</summary>
    async Task AnswerMcpAsync(string? requestId, string? serverName, JsonElement message)
    {
        var id = message.TryGetProperty("id", out var idValue) ? System.Text.Json.Nodes.JsonNode.Parse(idValue.GetRawText()) : null;
        System.Text.Json.Nodes.JsonObject response;
        try
        {
            response = _tools is { } tools && serverName == ClaudeToolServer.Name
                ? await tools.HandleAsync(message, _toolCalls.Token, this)
                : ClaudeToolServer.Failure(id, -32601, $"There is no MCP server {serverName} in Karvon.");
        }
        catch (Exception ex)
        {
            response = ClaudeToolServer.Failure(id, -32603, ex.Message);
        }
        try
        {
            await WriteAsync(new
            {
                type = "control_response",
                response = new { subtype = "success", request_id = requestId, response = new { mcp_response = response } },
            });
        }
        catch (InvalidOperationException)
        {
            // The CLI exited meanwhile.
        }
    }

    /// <summary>The last lines the CLI wrote to stderr.</summary>
    internal string StderrTail(int lines)
    {
        lock (_stderr)
            return string.Join("\n", _stderr.ToString().Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Trim().Length > 0).Reverse().Take(lines).Reverse());
    }

    /// <summary>Until the CLI exits (and its stderr is read to the end, briefly), or <paramref name="ct"/> is cancelled.</summary>
    async Task WaitForExitAsync(CancellationToken ct)
    {
        var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using (ct.Register(() => cancelled.TrySetCanceled()))
            await await Task.WhenAny(_exited.Task, cancelled.Task);
        await Task.WhenAny(_stderrDone.Task, Task.Delay(1000));
    }

    string? _settingsFile;

    /// <summary>The paths between Karvon and Claude Code in WSL2; null when it runs on this machine itself.</summary>
    WslPaths? _paths;

    /// <summary>
    /// What Karvon set for Claude Code goes into WSL2 too (WSLENV lists it; a Windows path as WSL has it): WSL gets no other
    /// variable of Windows'. Not its account's folder (the distribution's Claude Code has its own sign-in).
    /// </summary>
    static void ShareWithWsl(IDictionary<string, string?> environment)
    {
        var inherited = Environment.GetEnvironmentVariables();
        var shared = environment.Where(e => e.Value is { } value && e.Key is not ("PWD" or "PATH" or "CLAUDE_CONFIG_DIR" or "WSLENV") && !Equals(inherited[e.Key], value))
            .Select(e => e.Key + (e.Value is [var drive, ':', '\\', ..] && char.IsAsciiLetter(drive) ? "/p" : ""))
            .ToList();
        if (shared.Count > 0)
            environment["WSLENV"] = string.Join(':', new[] { environment.TryGetValue("WSLENV", out var before) ? before : null }.Concat(shared).Where(v => v is { Length: > 0 }));
    }

    /// <summary>The folder of the sessions' --settings files (Karvon's own, out of the agents' reach).</summary>
    static string SettingsFolder => Path.Combine(Karvon.Services.Settings.ConfigDirectory, "claude-settings");

    /// <summary>The settings written to a file of their own for this session, deleted when it ends; those left by a Karvon that crashed go too.</summary>
    static string SettingsFile(string json)
    {
        var folder = SettingsFolder;
        Directory.CreateDirectory(folder);
        foreach (var old in Directory.EnumerateFiles(folder, "*.json"))
            if (File.GetLastWriteTimeUtc(old) < DateTime.UtcNow.AddDays(-2))
                Delete(old);
        var file = Path.Combine(folder, $"{Guid.NewGuid():N}.json");
        File.WriteAllText(file, json);
        return file;
    }

    static void Delete(string? file)
    {
        if (file is null)
            return;
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Ends the CLI: closes its input, gives it a moment, then kills it. Never throws.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;
        _disposed = true;
        _toolCalls.Cancel();
        try
        {
            if (!_process.HasExited)
                _stdin.Close();
            using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await WaitForExitAsync(wait.Token);
        }
        catch (Exception)
        {
            try
            {
                if (!_process.HasExited)
                    _process.Kill(entireProcessTree: true);
            }
            catch (Exception)
            {
                // Already gone, or not ours to stop.
            }
        }
        try
        {
            await Task.WhenAny(_reader, Task.Delay(2000));
            _process.Dispose();
        }
        catch (Exception)
        {
        }
        if (Gateway is { } gateway)
            await gateway.DisposeAsync();
        Delete(_settingsFile);
    }
}

/// <summary>How Karvon answers a permission prompt.</summary>
public sealed record ClaudePermissionDecision(
    bool Allow,
    JsonElement? UpdatedInput = null,
    IReadOnlyList<JsonElement>? UpdatedPermissions = null,
    string? Message = null,
    bool Interrupt = false)
{
    public static ClaudePermissionDecision AllowOnce(JsonElement input) => new(true, input);

    public static ClaudePermissionDecision Deny(string message) => new(false, Message: message);

    internal object ToResponse() => Allow
        ? (object)new { behavior = "allow", updatedInput = UpdatedInput, updatedPermissions = UpdatedPermissions is { Count: > 0 } p ? p : null }
        : new { behavior = "deny", message = Message ?? "The user declined.", interrupt = Interrupt ? true : (bool?)null };
}

/// <summary>
/// Which shell commands a session sends to Karvon's tools: a command a rule covers, the first time; a command Claude runs
/// again goes through, as Claude found the tools could not do it, and so does every command of that rule from then on.
/// </summary>
public sealed class ShellRedirects
{
    readonly HashSet<string> _sent = new(StringComparer.Ordinal);
    readonly HashSet<string> _passed = new(StringComparer.Ordinal);

    public bool Redirects(string rule, string command)
    {
        lock (_sent)
        {
            if (_passed.Contains(rule))
                return false;
            if (_sent.Add(command.Trim()))
                return true;
            _passed.Add(rule);
            return false;
        }
    }
}
