using System.Net;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bengine.Introspection.Servers;
using Karvon.Completions;
using Karvon.Completions.ViewModels;
using Karvon.Editor;
using Karvon.Views;
using static Karvon.Tests.UiTests;

namespace Karvon.Tests;

/// <summary>The tests' Anthropic API and Ollama: each request (its body read), answered as the test says.</summary>
sealed class FakeCompletionsHttp(Func<HttpRequestMessage, string, HttpResponseMessage> answer) : HttpMessageHandler
{
    public List<(HttpRequestMessage Request, string Body)> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        lock (Requests)
            Requests.Add((request, body));
        return answer(request, body);
    }

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    /// <summary>A Messages API answer: a thinking block with nothing shown of it, then the text.</summary>
    public static HttpResponseMessage Message(string text, string stop = "end_turn") => Json(JsonSerializer.Serialize(new
    {
        id = "msg_test",
        type = "message",
        role = "assistant",
        model = "claude-opus-5-5",
        content = new object[] { new { type = "thinking", thinking = "", signature = "sig" }, new { type = "text", text } },
        stop_reason = stop,
        stop_sequence = (string?)null,
        usage = new { input_tokens = 120, output_tokens = 12 },
    }));
}

/// <summary>Inline completions from Claude and from Ollama: what is asked, what comes back, the module's settings and status.</summary>
public class CompletionsTests
{
    static T Named<T>(Window window, string name) where T : Control => window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    static readonly InlineCompletionRequest Request = new("/work/src/Hello.cs", "class Hello\n{\n    void Say() => Console.", "\n}\n");

    [Fact]
    public async Task Claude_is_asked_for_the_text_at_the_marker_with_little_thinking_and_its_fallback()
    {
        var api = new FakeCompletionsHttp((_, _) => FakeCompletionsHttp.Message("```csharp\nWriteLine(\"hi\");\n```"));
        var source = new ClaudeCompletionSource("sk-ant-test", "claude-opus-5-5", new HttpClient(api));

        Assert.Equal("WriteLine(\"hi\");", await source.CompleteAsync(Request, "src/Hello.cs", TestContext.Current.CancellationToken));

        var (request, body) = Assert.Single(api.Requests);
        Assert.Equal("api.anthropic.com", request.RequestUri!.Host);
        Assert.Equal("/v1/messages", request.RequestUri.AbsolutePath);
        // The API version the SDK speaks takes the key as a bearer token.
        Assert.Equal("Bearer sk-ant-test", request.Headers.Authorization?.ToString());
        Assert.Contains("server-side-fallback-2026-07-01", string.Join(",", request.Headers.GetValues("anthropic-beta")));
        using var json = JsonDocument.Parse(body);
        var root = json.RootElement;
        Assert.Equal("claude-opus-5-5", root.GetProperty("model").GetString());
        Assert.Equal("low", root.GetProperty("output_config").GetProperty("effort").GetString());
        Assert.Equal("default", root.GetProperty("fallbacks").GetString());
        Assert.Equal(ClaudeCompletionSource.SystemPrompt, root.GetProperty("system").GetString());
        Assert.False(root.TryGetProperty("temperature", out _));
        Assert.False(root.TryGetProperty("thinking", out _));
        Assert.Equal("user", Assert.Single(root.GetProperty("messages").EnumerateArray()).GetProperty("role").GetString());
        Assert.Equal("<file path=\"src/Hello.cs\">\nclass Hello\n{\n    void Say() => Console.<CURSOR/>\n}\n\n</file>", PromptOf(body));
    }

    /// <summary>The user's message a Messages API request sends.</summary>
    static string? PromptOf(string body)
    {
        using var json = JsonDocument.Parse(body);
        var content = json.RootElement.GetProperty("messages")[0].GetProperty("content");
        return content.ValueKind == JsonValueKind.String ? content.GetString() : content[0].GetProperty("text").GetString();
    }

    [Fact]
    public async Task A_declined_or_cut_off_answer_gives_no_line_it_cannot_stand_behind()
    {
        var answers = new Queue<HttpResponseMessage>([
            FakeCompletionsHttp.Message("", "refusal"),
            FakeCompletionsHttp.Message("WriteLine(1);\n    var x = Compu", "max_tokens"),
        ]);
        var source = new ClaudeCompletionSource("sk-ant-test", "claude-haiku-5-5", new HttpClient(new FakeCompletionsHttp((_, _) => answers.Dequeue())));
        Assert.Null(await source.CompleteAsync(Request, "Hello.cs", TestContext.Current.CancellationToken));
        Assert.Equal("WriteLine(1);", await source.CompleteAsync(Request, "Hello.cs", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Ollama_fills_in_the_middle_with_the_text_before_and_after_the_caret()
    {
        var ollama = new FakeCompletionsHttp((_, _) => FakeCompletionsHttp.Json("""{"model":"qwen2.5-coder:1.5b","response":"WriteLine();\n","done":true,"done_reason":"stop"}"""));
        var source = new OllamaCompletionSource(new HttpClient(ollama), "http://localhost:11434/", "qwen2.5-coder:1.5b");

        Assert.Equal("WriteLine();", await source.CompleteAsync(Request, "src/Hello.cs", TestContext.Current.CancellationToken));
        var (request, body) = Assert.Single(ollama.Requests, r => r.Body.Contains("\"prompt\"", StringComparison.Ordinal));
        Assert.Equal("http://localhost:11434/api/generate", request.RequestUri!.ToString());
        using var json = JsonDocument.Parse(body);
        Assert.Equal("qwen2.5-coder:1.5b", json.RootElement.GetProperty("model").GetString());
        Assert.Equal(Request.Prefix, json.RootElement.GetProperty("prompt").GetString());
        Assert.Equal(Request.Suffix, json.RootElement.GetProperty("suffix").GetString());
        Assert.False(json.RootElement.GetProperty("stream").GetBoolean());
        // Room for the whole request: Ollama's default context would cut its start.
        Assert.Equal(8192, json.RootElement.GetProperty("options").GetProperty("num_ctx").GetInt32());
    }

    [Fact]
    public async Task Ollama_loads_the_model_in_a_request_of_its_own_that_typing_does_not_cancel()
    {
        var ct = TestContext.Current.CancellationToken;
        var loaded = false;
        using var release = new ManualResetEventSlim();
        var ollama = new FakeCompletionsHttp((request, body) =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/ps")
                return FakeCompletionsHttp.Json(loaded ? """{"models":[{"name":"qwen2.5-coder:latest","model":"qwen2.5-coder:latest","context_length":8192}]}""" : """{"models":[]}""");
            if (!body.Contains("\"prompt\"", StringComparison.Ordinal))
            {
                // Loading a model takes a while.
                release.Wait(TimeSpan.FromSeconds(10));
                loaded = true;
                return FakeCompletionsHttp.Json("""{"model":"qwen2.5-coder:1.5b","response":"","done":true,"done_reason":"load"}""");
            }
            return FakeCompletionsHttp.Json("""{"response":"WriteLine();","done":true,"done_reason":"stop"}""");
        });
        var source = new OllamaCompletionSource(new HttpClient(ollama), "http://localhost:11434", "qwen2.5-coder");
        var states = new List<bool>();
        source.Loading += loading =>
        {
            lock (states)
                states.Add(loading);
        };
        List<string> Asked()
        {
            lock (ollama.Requests)
                return [.. ollama.Requests.Select(r => r.Request.RequestUri!.AbsolutePath + (r.Body.Contains("\"prompt\"", StringComparison.Ordinal) ? " prompt" : ""))];
        }

        // The model is not loaded: the first suggestion waits for its load, and typing on cancels it; the load goes on.
        using var typing = new CancellationTokenSource();
        var first = source.CompleteAsync(Request, "src/Hello.cs", typing.Token);
        for (var i = 0; i < 200 && Asked().Count < 2; i++)
            await Task.Delay(25, ct);
        typing.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        // The next one waits for the same load, then is answered.
        var second = source.CompleteAsync(Request, "src/Hello.cs", ct);
        release.Set();
        Assert.Equal("WriteLine();", await second);
        Assert.Equal(["/api/ps", "/api/generate", "/api/generate prompt"], Asked());
        using (var load = JsonDocument.Parse(ollama.Requests[1].Body))
        {
            Assert.Equal("qwen2.5-coder", load.RootElement.GetProperty("model").GetString());
            Assert.Equal("30m", load.RootElement.GetProperty("keep_alive").GetString());
            Assert.Equal(8192, load.RootElement.GetProperty("options").GetProperty("num_ctx").GetInt32());
        }
        lock (states)
            Assert.Equal([true, false], states);

        // Loaded (qwen2.5-coder is Ollama's qwen2.5-coder:latest): no load again.
        Assert.Equal("WriteLine();", await source.CompleteAsync(Request, "src/Hello.cs", ct));
        Assert.Equal(["/api/ps", "/api/generate", "/api/generate prompt", "/api/ps", "/api/generate prompt"], Asked());
    }

    [Fact]
    public async Task Ollama_uses_the_model_as_another_app_loaded_it_with_more_context()
    {
        var ollama = new FakeCompletionsHttp((request, _) => request.RequestUri!.AbsolutePath == "/api/ps"
            ? FakeCompletionsHttp.Json("""{"models":[{"name":"qwen2.5-coder:latest","model":"qwen2.5-coder:latest","context_length":32768}]}""")
            : FakeCompletionsHttp.Json("""{"response":"WriteLine();","done":true,"done_reason":"stop"}"""));
        var source = new OllamaCompletionSource(new HttpClient(ollama), "http://localhost:11434", "qwen2.5-coder");

        Assert.Equal("WriteLine();", await source.CompleteAsync(Request, "src/Hello.cs", TestContext.Current.CancellationToken));
        // Another context would load it again.
        var (_, body) = Assert.Single(ollama.Requests, r => r.Request.RequestUri!.AbsolutePath == "/api/generate");
        using var json = JsonDocument.Parse(body);
        Assert.Equal(32768, json.RootElement.GetProperty("options").GetProperty("num_ctx").GetInt32());
    }

    [Fact]
    public void No_suggestion_is_asked_for_in_a_file_that_holds_secrets()
    {
        foreach (var file in new[] { ".env", ".env.local", "prod.env", "appsettings.json", "appsettings.Development.json", "secrets.json", "client_secret.json",
            "id_rsa", "server.key", "cert.pem", "store.pfx", ".npmrc", "credentials" })
            Assert.True(CompletionsModule.HoldsSecrets("/w/" + file), file);
        foreach (var file in new[] { "Program.cs", "app.ts", "package.json", "environment.ts", "keys.py", "README.md" })
            Assert.False(CompletionsModule.HoldsSecrets("/w/" + file), file);
    }

    sealed class LockedKeyring : ICredentialStore
    {
        public string Name => "Locked";
        public string? Get(string key) => throw new System.ComponentModel.Win32Exception("The keyring is locked.");
        public bool Set(string key, string label, string secret) => false;
        public void Delete(string key) => throw new TimeoutException();
    }

    [Fact]
    public void A_keyring_that_does_not_answer_is_no_error_and_is_not_kept_from_being_asked_later()
    {
        var secrets = new CompletionSecrets(new LockedKeyring(), () => null);
        Assert.Null(secrets.ApiKey);
        // Not read: asked again later (once it is unlocked), not taken as having no key for good.
        Assert.False(secrets.IsRead);
        // Kept for the session, though not in the keyring, and said so.
        Assert.False(secrets.Set("sk-ant-1", keep: true));
        Assert.Equal("sk-ant-1", secrets.ApiKey);
        Assert.False(secrets.Forget());
        Assert.Null(secrets.ApiKey);
    }

    [Fact]
    public void A_models_text_is_cleaned_into_a_suggestion()
    {
        Assert.Equal("a();\nb();", CompletionText.Clean("```js\na();\nb();\n```"));
        Assert.Equal("x", CompletionText.Clean("x<CURSOR/>"));
        Assert.Null(CompletionText.Clean("```\n```"));
        Assert.Null(CompletionText.Clean("  "));
        Assert.Equal(CompletionText.MaxLines, CompletionText.Clean(string.Join("\n", Enumerable.Range(0, 50)))!.Split('\n').Length);
    }

    [AvaloniaFact]
    public async Task The_module_suggests_from_Claude_in_the_editor_says_its_problems_and_keeps_its_settings()
    {
        var status = HttpStatusCode.OK;
        var api = new FakeCompletionsHttp((request, _) => request.RequestUri!.Host == "api.anthropic.com"
            ? status == HttpStatusCode.OK
                ? FakeCompletionsHttp.Message("WriteLine(\"hi\");")
                : FakeCompletionsHttp.Json("""{"type":"error","error":{"type":"authentication_error","message":"invalid x-api-key"}}""", status)
            : FakeCompletionsHttp.Json("""{"response":"Write(\"local\");","done":true}"""));
        var dir = Directory.CreateTempSubdirectory("karvon-completions-").FullName;
        var file = Path.Combine(dir, "Hello.cs");
        File.WriteAllText(file, "Console\n");
        var vm = NewViewModel();
        EditorHost.InlineCompletionDelay = TimeSpan.FromMilliseconds(50);
        var completions = vm.Module<CompletionsModule>()!;
        // Off until turned on: nothing of the code goes anywhere, and nothing shows in the status bar.
        Assert.False(completions.Settings.Enabled);
        Assert.False(completions.StatusItem.IsVisible);
        completions.Settings.Enabled = true;
        completions.Keyring = null;
        // No key yet: the status bar says so, and nothing is asked.
        Assert.Equal("Inline Completions", completions.StatusItem.Text);
        completions.EnvironmentKey = () => "sk-ant-env";
        completions.Http = new HttpClient(api);
        Assert.Equal("Claude", completions.StatusItem.Text);
        var window = new MainWindow { DataContext = vm, Width = 1400, Height = 900 };
        window.Show();
        await vm.OpenSolutionAsync(dir);
        var host = vm.OpenDocument(file)!.Host;
        await WaitUntil(() => host.Editor.TextArea.IsEffectivelyVisible, TimeSpan.FromSeconds(5));
        host.Editor.TextArea.Focus();
        host.Editor.CaretOffset = "Console".Length;

        host.Editor.TextArea.PerformTextInput(".");
        await WaitUntil(() => host.InlineSuggestion is not null, TimeSpan.FromSeconds(5));
        Assert.Equal("WriteLine(\"hi\");", host.InlineSuggestion);
        var (_, body) = Assert.Single(api.Requests);
        Assert.StartsWith("<file path=\"Hello.cs\">\nConsole.<CURSOR/>", PromptOf(body));
        Assert.Equal("Bearer sk-ant-env", api.Requests[0].Request.Headers.Authorization?.ToString());

        // A key Anthropic does not take: no suggestion, the status bar and Output say why.
        host.DismissInlineSuggestion();
        status = HttpStatusCode.Unauthorized;
        Assert.False(await host.RequestInlineCompletionAsync());
        Assert.Equal("Claude: error", completions.StatusItem.Text);
        Assert.Contains("did not take the API key", completions.StatusItem.ToolTip);
        Assert.Contains("did not take the API key", vm.OutputChannels.Single(c => c.Name == "Inline Completions").Document.Text);

        // Tools > Inline Completions: Ollama instead, kept in completions.json; its suggestions come from there.
        var shown = completions.ShowSettingsAsync();
        var dialog = Assert.IsType<CompletionsSettingsDialog>(completions.Dialogs.Dialog);
        // Over the window: the key's box is there, the Ollama boxes are not while Claude is chosen.
        Dispatcher.UIThread.RunJobs();
        Assert.True(Named<TextBox>(window, "KeyBox").IsEffectivelyVisible);
        Assert.False(Named<TextBox>(window, "OllamaModelBox").IsEffectivelyVisible);
        Assert.True(dialog.IsClaude);
        Assert.Equal("claude-haiku-5-5", dialog.ClaudeModel);
        Snapshot(window, "completions-settings");
        // Its providers are cards: the Ollama one clicked chooses it.
        dialog.ChooseProviderCommand.Execute("ollama");
        Assert.True(dialog.IsOllama);
        Dispatcher.UIThread.RunJobs();
        Assert.True(Named<TextBox>(window, "OllamaModelBox").IsEffectivelyVisible);
        dialog.ChooseProviderCommand.Execute("claude");
        Assert.True(dialog.IsClaude);
        dialog.ProviderIndex = 1;
        dialog.OllamaModel = "qwen2.5-coder:7b";
        dialog.Confirm();
        await shown;
        Assert.Equal("Ollama", completions.StatusItem.Text);
        Assert.Contains("\"provider\": \"ollama\"", File.ReadAllText(completions.SettingsFile));
        Assert.Equal(CompletionProvider.Ollama, CompletionSettings.Load(completions.SettingsFile).Provider);
        Assert.True(await host.RequestInlineCompletionAsync());
        Assert.Equal("Write(\"local\");", host.InlineSuggestion);
        Assert.Contains("qwen2.5-coder:7b", api.Requests[^1].Body);

        // Turned off: nothing is asked, and its status bar item goes.
        host.DismissInlineSuggestion();
        shown = completions.ShowSettingsAsync();
        dialog = Assert.IsType<CompletionsSettingsDialog>(completions.Dialogs.Dialog);
        dialog.Enabled = false;
        dialog.Confirm();
        await shown;
        var asked = api.Requests.Count;
        Assert.False(await host.RequestInlineCompletionAsync());
        Assert.Equal(asked, api.Requests.Count);
        Assert.False(completions.StatusItem.IsVisible);
        window.Close();
    }
}
