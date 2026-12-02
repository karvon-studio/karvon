using Anthropic.Exceptions;
using Avalonia.Controls.Templates;
using Bengine.Introspection.Servers;
using Karvon.Completions.ViewModels;
using Karvon.Completions.Views;
using Karvon.Editor;
using Karvon.Modules;
using Karvon.ViewModels;

namespace Karvon.Completions;

/// <summary>
/// Inline Completions: an AI's suggestion in gray after the caret as you type, as Visual Studio's Copilot shows one (the
/// editor's part is <see cref="EditorHost"/>'s): from Claude through Anthropic's API, or from a local model through Ollama.
/// Its status bar item says where they come from and opens its settings (Tools > Inline Completions too); the API key stays
/// in the system keyring.
/// </summary>
public sealed class CompletionsModule : KarvonModule
{
    readonly ModuleStatusItem _status = new() { Icon = "Sparkle", IsVisible = true };
    readonly CompletionsOverlay _overlay = new();
    CompletionSettings? _settings;
    CompletionSecrets? _secrets;
    string _settingsFile = Path.Combine(Services.Settings.ConfigDirectory, "completions.json");
    ICredentialStore? _keyring = Services.Keyring.System;
    Func<string?>? _environmentKey;
    HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };
    ICompletionSource? _source;
    string? _sourceFor;
    string? _problem;
    /// <summary>Ollama is loading the model: the first suggestion waits for it.</summary>
    bool _modelLoading;
    OutputChannel? _output;

    public CompletionsModule() => _status.Click = () => _ = ShowSettingsAsync();

    public override string Id => "completions";

    public override string Name => "Inline Completions";

    public override string Icon => "robot";

    public override string Description =>
        "An AI's code suggestions in the editor as you type, in gray after the caret: Tab takes one, Ctrl+Right its next word, "
        + "Esc dismisses it, Alt+\\ asks for one. From Claude through Anthropic's API (your API key, kept in the system keyring) "
        + "or from a local model through Ollama.";

    public override ModuleStatusItem StatusItem => _status;

    public override IReadOnlyList<ModuleMainMenuItem> MainMenus => [new("Tools", new("Inline _Completions...", ShowSettingsAsync) { After = "Settings Sync" })];

    /// <summary>In Settings' Editor page; the key is changed in the dialog only.</summary>
    public override IReadOnlyList<SettingsPage> SettingsPages()
    {
        bool From(CompletionProvider provider) => Settings.Enabled && Settings.Provider == provider;
        return
        [
            new("editor", "Editor", "Pencil",
            [
                new("Inline Completions",
                [
                    new SwitchSetting("Suggest code as you type", "An AI's suggestion in gray after the caret: Tab takes it. It sends the code around the caret to the provider.",
                        () => Settings.Enabled, on => Change(s => s.Enabled = on)) { Keywords = "ai copilot" },
                    new ChoiceSetting("Suggestions come from", null,
                        [new(nameof(CompletionProvider.Claude), CompletionsSettingsDialog.Providers[0]), new(nameof(CompletionProvider.Ollama), CompletionsSettingsDialog.Providers[1])],
                        () => Settings.Provider.ToString(), provider => Change(s => s.Provider = Enum.Parse<CompletionProvider>(provider))) { ShownWhen = () => Settings.Enabled },
                    new ChoiceSetting("Claude's model", null, [.. CompletionSettings.ClaudeModels.Select(m => new SettingChoice(m, m))],
                        () => Settings.ClaudeModel, model => Change(s => s.ClaudeModel = model)) { ShownWhen = () => From(CompletionProvider.Claude) },
                    new ActionSetting("Anthropic's API key", "Kept in the system keyring, never in a file.", null, new SettingAction("Change...", ShowSettingsAsync))
                    {
                        ShownWhen = () => From(CompletionProvider.Claude),
                    },
                    new TextSetting("Ollama's address", null, () => Settings.OllamaUrl, url => Change(s => s.OllamaUrl = url))
                    {
                        Placeholder = CompletionSettings.DefaultOllamaUrl,
                        ShownWhen = () => From(CompletionProvider.Ollama),
                        Check = CompletionsSettingsDialog.OllamaUrlProblem,
                    },
                    new TextSetting("Ollama's model", "One Ollama has pulled.", () => Settings.OllamaModel, model => Change(s => s.OllamaModel = model))
                    {
                        Placeholder = CompletionSettings.DefaultOllamaModel,
                        ShownWhen = () => From(CompletionProvider.Ollama),
                        Check = model => model.Length == 0 ? CompletionsSettingsDialog.NoOllamaModel : null,
                    },
                ]),
            ]),
        ];
    }

    /// <summary>A setting changed outside the dialog: kept, and in use at once.</summary>
    void Change(Action<CompletionSettings> change)
    {
        change(Settings);
        SaveSettings();
        Reset();
    }

    void SaveSettings()
    {
        try
        {
            Settings.Save(SettingsFile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Workbench.Status(L.F("Inline Completions' settings were not saved: {0}", ex.Message));
        }
    }

    public override IDataTemplate OverlayTemplate => Template<CompletionsOverlay>(_ => new CompletionsOverlayView());

    public override Func<InlineCompletionRequest, CancellationToken, Task<string?>>? InlineCompletions => CompleteAsync;

    /// <summary>Where the settings are kept (the tests' own).</summary>
    internal string SettingsFile
    {
        get => _settingsFile;
        set
        {
            _settingsFile = value;
            _settings = null;
            Reset();
        }
    }

    internal ICredentialStore? Keyring
    {
        get => _keyring;
        set
        {
            _keyring = value;
            _secrets = null;
            Reset();
        }
    }

    /// <summary>The environment's ANTHROPIC_API_KEY (the tests' own).</summary>
    internal Func<string?>? EnvironmentKey
    {
        get => _environmentKey;
        set
        {
            _environmentKey = value;
            _secrets = null;
            Reset();
        }
    }

    /// <summary>What reaches Anthropic's API and Ollama (the tests' fake).</summary>
    internal HttpClient Http
    {
        get => _http;
        set
        {
            _http = value;
            Reset();
        }
    }

    public CompletionSettings Settings => _settings ??= CompletionSettings.Load(SettingsFile);

    CompletionSecrets Secrets => _secrets ??= new(_keyring, _environmentKey);

    internal CompletionsOverlay Dialogs => _overlay;

    protected override void Started() => UpdateStatus();

    /// <summary>
    /// Files whose text holds secrets (.env, appsettings, keys, certificates, credentials, Postman's environments): no suggestion is asked for in them, so
    /// nothing of them leaves the machine.
    /// </summary>
    internal static bool HoldsSecrets(string path)
    {
        var name = Path.GetFileName(path).ToLowerInvariant();
        return Karvon.Claude.SealedFiles.Is(path) || name == ".env" || name.StartsWith(".env.", StringComparison.Ordinal) || name.EndsWith(".env", StringComparison.Ordinal)
            || name is ".npmrc" or ".netrc" or ".pgpass" or "credentials" or "credentials.json" || name.StartsWith("id_rsa", StringComparison.Ordinal)
            || name.StartsWith("id_ed25519", StringComparison.Ordinal) || name.Contains("secret", StringComparison.Ordinal)
            // Connection strings and their passwords.
            || name.StartsWith("appsettings", StringComparison.Ordinal) && name.EndsWith(".json", StringComparison.Ordinal)
            || Path.GetExtension(name) is ".pem" or ".key" or ".pfx" or ".p12" or ".jks" or ".keystore";
    }

    /// <summary>What was made from the settings and the key goes; it is made again as they are now.</summary>
    void Reset()
    {
        _sourceFor = null;
        _problem = null;
        if (IsStarted)
            UpdateStatus();
    }

    /// <summary>A suggestion for a request from where the settings say, or null (off, no key, an error: said in its status and Output).</summary>
    async Task<string?> CompleteAsync(InlineCompletionRequest request, CancellationToken ct)
    {
        if (!Settings.Enabled || HoldsSecrets(request.FilePath))
            return null;
        // The keyring read off the window's thread (it may wait), before the key is wanted; Ollama wants none.
        if (Settings.Provider == CompletionProvider.Claude)
            await Secrets.ReadAsync();
        if (Source() is not { } source)
            return null;
        // The file as the model sees it: its path in the folder open.
        var relative = Workbench.Workspace is { } workspace ? Path.GetRelativePath(workspace, request.FilePath) : "..";
        var path = relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative) ? Path.GetFileName(request.FilePath) : relative.Replace('\\', '/');
        try
        {
            var text = await source.CompleteAsync(request, path, ct);
            Problem(null);
            return text;
        }
        // Typing went on: whatever the request ended with, it was cancelled, and that is no problem.
        catch (Exception) when (ct.IsCancellationRequested)
        {
            throw new OperationCanceledException(ct);
        }
        catch (AnthropicUnauthorizedException)
        {
            Problem(L.T("Anthropic did not take the API key: set another in Tools > Inline Completions."));
        }
        catch (AnthropicRateLimitException)
        {
            Problem(L.T("Anthropic's rate limit for the key was reached: suggestions come again in a moment."));
        }
        // An address HttpClient cannot use (no http://) throws as its own: said as well, never lost.
        catch (Exception ex) when (ex is AnthropicException or HttpRequestException or TaskCanceledException or TimeoutException or System.Text.Json.JsonException
            or NotSupportedException or ArgumentException or InvalidOperationException or UriFormatException)
        {
            var why = ex is TaskCanceledException or TimeoutException ? L.T("no answer within 30 seconds") : ex.Message;
            Problem(Settings.Provider == CompletionProvider.Ollama
                ? L.F("Ollama at {0} did not answer ({1}). Is it running, with {2} pulled?", Settings.OllamaUrl, why, Settings.OllamaModel)
                : L.F("Claude did not answer: {0}", why));
        }
        return null;
    }

    /// <summary>The source the settings say, made again when they (or the key) change; null without a key for Claude.</summary>
    ICompletionSource? Source()
    {
        var settings = Settings;
        string key;
        if (settings.Provider == CompletionProvider.Ollama)
            key = $"ollama {settings.OllamaUrl} {settings.OllamaModel}";
        else if (Secrets.ApiKey is { } apiKey)
            key = $"claude {settings.ClaudeModel} {apiKey.GetHashCode()}";
        else
            return null;
        if (key != _sourceFor)
        {
            if (settings.Provider == CompletionProvider.Ollama)
            {
                var ollama = new OllamaCompletionSource(Http, settings.OllamaUrl, settings.OllamaModel);
                ollama.Loading += loading => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (_source != ollama)
                        return;
                    _modelLoading = loading;
                    UpdateStatus();
                });
                _source = ollama;
            }
            else
            {
                _source = new ClaudeCompletionSource(Secrets.ApiKey!, settings.ClaudeModel, Http);
            }
            _sourceFor = key;
            _modelLoading = false;
        }
        return _source;
    }

    /// <summary>What went wrong last (null: the last request went through): in the status bar's tooltip, and once in Output.</summary>
    void Problem(string? problem)
    {
        if (problem == _problem)
            return;
        _problem = problem;
        if (problem is not null)
        {
            _output ??= Workbench.Output("Inline Completions");
            _output.Append($"[{DateTime.Now:HH:mm:ss}] {problem}");
        }
        UpdateStatus();
    }

    void UpdateStatus()
    {
        var settings = Settings;
        var from = settings.Provider == CompletionProvider.Claude ? "Claude" : "Ollama";
        // The keyring is not asked on the window's thread: read on a thread of its own, the status is said again.
        if (settings.Enabled && settings.Provider == CompletionProvider.Claude && !Secrets.IsRead)
            _ = ReadKeyThenUpdateAsync();
        var noKey = settings.Provider == CompletionProvider.Claude && Secrets.KnownKey is null;
        // Turned off, it is out of the way: Tools > Inline Completions turns it on again.
        _status.IsVisible = settings.Enabled;
        var loading = _modelLoading && settings.Provider == CompletionProvider.Ollama;
        _status.Text = noKey ? L.T("Inline Completions") : loading ? L.F("{0}: loading", from) : _problem is not null ? L.F("{0}: error", from) : from;
        _status.ToolTip = noKey
            ? L.T("Inline completions need Anthropic's API key, or a local model through Ollama: click to set them up.")
            : L.F("Inline completions from {0} ({1}): Tab takes a suggestion, Ctrl+Right its next word, Esc dismisses it, "
              + "Alt+\\ asks for one. Click to change.", from, settings.Model)
              + (loading ? $"\n\nOllama is loading {settings.Model}: the first suggestion comes once it is loaded." : "")
              + (_problem is { } problem ? "\n\n" + problem : "");
    }

    async Task ReadKeyThenUpdateAsync()
    {
        await Secrets.ReadAsync();
        if (Secrets.IsRead)
            Avalonia.Threading.Dispatcher.UIThread.Post(UpdateStatus);
    }

    /// <summary>Tools > Inline Completions (and the status bar item): on or off, the provider, its model, the key.</summary>
    public async Task ShowSettingsAsync()
    {
        await Secrets.ReadAsync();
        var dialog = new CompletionsSettingsDialog(Settings, Secrets.HasOwnKey, Secrets.HasKeyring, Secrets.HasEnvironmentKey);
        dialog.OpenSite += Workbench.OpenUrl;
        // Nothing of the module's is made over the window before it is needed.
        Overlay ??= _overlay;
        if (await _overlay.ShowAsync(dialog) is not { } form)
            return;
        var settings = Settings;
        settings.Enabled = form.Enabled;
        settings.Provider = form.Provider;
        settings.ClaudeModel = form.ClaudeModel.Trim();
        settings.OllamaUrl = form.OllamaUrl.Trim();
        settings.OllamaModel = form.OllamaModel.Trim();
        SaveSettings();
        if (form.Forget)
        {
            if (!Secrets.Forget())
                Workbench.Status("The API key could not be taken out of the system keyring (is it locked?): Karvon no longer uses it.");
        }
        else if (form.Key.Trim() is { Length: > 0 } key && !Secrets.Set(key, form.Keep))
            Workbench.Status("The API key was not kept in the system keyring (is it locked?): it is kept for this session only.");
        Reset();
    }

    public override void Dispose() => _http.Dispose();
}
