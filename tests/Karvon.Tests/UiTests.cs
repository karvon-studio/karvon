using System.Text.Json;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Karvon.Claude;
using Karvon.DotNet.NuGet;
using Karvon.Lsp;
using Karvon.Editor;
using AvaloniaEdit.Folding;
using Karvon.Modules;
using Karvon.ViewModels;
using Karvon.Testing;
using Karvon.Views;

[assembly: AvaloniaTestApplication(typeof(Karvon.Tests.TestAppBuilder))]
// One application for every test: a new one per test raced its render loop against the one before (a cleanup failure now and then).
[assembly: AvaloniaTestIsolation(AvaloniaTestIsolationLevel.PerAssembly)]

namespace Karvon.Tests;

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp()
    {
        SampleSolution.EnsureConfigIsolated();
        return AppBuilder.Configure<App>()
            .UseSkia()
            .WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
    }
}

/// <summary>Drives the real main window headlessly and saves screenshots for review.</summary>
[Collection(SampleSolutionCollection.Name)]
public class UiTests
{
    internal static async Task WaitUntil(Func<bool> condition, TimeSpan timeout)
    {
        // From a plain [Fact], off the UI thread, RunJobs would take another test's job off the queue and fail on it, losing it.
        var onUiThread = Dispatcher.UIThread.CheckAccess();
        var end = DateTime.UtcNow + timeout;
        while (!condition() && DateTime.UtcNow < end)
        {
            if (onUiThread)
                Dispatcher.UIThread.RunJobs();
            await Task.Delay(100);
        }
        if (onUiThread)
            Dispatcher.UIThread.RunJobs();
    }

    /// <summary>A view model with no remembered per-solution state, so tests do not depend on each other's order.</summary>
    /// <summary>The Claude Code module of a window's view model.</summary>
    internal static Karvon.Claude.ClaudeModule ClaudeOf(MainViewModel vm) => vm.Module<Karvon.Claude.ClaudeModule>()!;

    /// <summary>The Database Explorer module of a window's view model.</summary>
    internal static Karvon.Database.DatabaseModule Db(MainViewModel vm) => vm.Module<Karvon.Database.DatabaseModule>()!;

    /// <summary>The files the tests' view models opened with the system's program (none really is).</summary>
    internal static readonly List<string> OpenedOutside = [];

    internal static MainViewModel NewViewModel(Action<Karvon.Services.Settings>? configure = null, IReadOnlyList<Karvon.Modules.KarvonModule>? modules = null)
    {
        // The Claude Code window must never start the user's real CLI from a test.
        FakeClaude.Ensure();
        var settings = Karvon.Services.Settings.Load();
        // Every module on, and the IDE as it always was (not the OS view), unless the test says otherwise.
        settings.DisabledModules = [];
        settings.OsView = false;
        // Claude's sandboxes off unless a test is about them: on a machine without socat the first says so in the
        // conversation, and the strict one does not start Claude Code at all.
        settings.ClaudeSandbox = false;
        settings.StrictSandbox = false;
        configure?.Invoke(settings);
        var vm = new MainViewModel(settings, modules);
        // A file of bytes is never opened with the desktop's own program from a test.
        vm.OpenWithSystem = path => { lock (OpenedOutside) OpenedOutside.Add(path); return true; };
        // Other tests may be building in parallel: never shut down the shared build servers.
        if (vm.Module<Karvon.DotNet.DotNetModule>() is { } dotnet)
            dotnet.ShutdownBuildServers = () => Task.CompletedTask;
        // The Code Map maps no workspace (it would ask the tests' language servers for every file).
        if (vm.Module<Karvon.CodeMap.CodeMapModule>() is { } codeMap)
            codeMap.Indexes = false;
        // Postman's current values never go to the user's keyring from a test, nor its list to the user's.
        if (vm.Module<Karvon.Postman.PostmanModule>() is { } postman)
        {
            postman.Store = new Karvon.Services.SealedStore(() => null);
            postman.ListFile = Path.Combine(Path.GetTempPath(), "karvon-postman-" + Guid.NewGuid().ToString("N"), "postman.json");
        }
        // Inline completions never reach Anthropic or Ollama from a test, whatever the user's own settings and key.
        if (vm.Module<Karvon.Completions.CompletionsModule>() is { } completions)
        {
            completions.SettingsFile = Path.Combine(Path.GetTempPath(), "karvon-completions-" + Guid.NewGuid().ToString("N") + ".json");
            completions.Keyring = null;
            completions.EnvironmentKey = () => null;
        }
        // A test that wants suggestions at once says so after this.
        Karvon.Editor.EditorHost.InlineCompletionDelay = TimeSpan.FromMilliseconds(350);
        vm.Settings.Solutions.Clear();
        vm.Settings.Layout = new();
        // The Claude panel's language is shared by every window: each test starts in English.
        vm.Settings.UiLanguage = null;
        Karvon.Claude.ClaudeLanguage.Instance.Language = "en";
        // Each test starts from a clean solution state (the shared sample's .vs folder outlives a test).
        vm.RestoresSolutionState = false;
        vm.Settings.ClaudePermissionMode = null;
        vm.Settings.ClaudeModel = null;
        vm.Settings.EditorZoom = 1.0;
        vm.Settings.MarkdownPreview = true;
        vm.Settings.MarkdownPreviewBelow = false;
        vm.Settings.HotReload = true;
        Karvon.Editor.EditorHost.DefaultZoom = 1.0;
        return vm;
    }

    /// <summary>
    /// The window as it is drawn, into the artifacts folder. The frame lives to the end of its encoding and goes then: Skia
    /// encodes it outside the runtime, and a frame the collector took while that ran (nothing refers to it after the call)
    /// crashed the test host (exit code 139, in sk_pngencoder_encode, as a crash dump showed).
    /// </summary>
    internal static string Snapshot(Avalonia.Controls.Window window, string name)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        return SaveFrame(window, Path.Combine(SampleSolution.ArtifactsDir, name + ".png"));
    }

    /// <summary>The window's last drawn frame as a PNG, the frame alive until it is written (see <see cref="Snapshot"/>).</summary>
    internal static string SaveFrame(Avalonia.Controls.Window window, string path)
    {
        using var frame = window.CaptureRenderedFrame();
        frame?.Save(path, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        GC.KeepAlive(frame);
        return path;
    }

    [AvaloniaFact]
    public void Every_check_box_of_the_menus_turns_off_and_on_again()
    {
        var vm = NewViewModel();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        window.Show();
        // Avalonia's check box menu item runs its command when clicked, it does not check itself: each has one.
        var items = window.GetLogicalDescendants().OfType<Avalonia.Controls.MenuItem>().Where(i => i.ToggleType == Avalonia.Controls.MenuItemToggleType.CheckBox).ToList();
        Assert.Equal(8, items.Count);
        foreach (var item in items)
        {
            var was = item.IsChecked;
            Assert.True(item.Command?.CanExecute(item.CommandParameter), $"{item.Header} has a command");
            item.Command!.Execute(item.CommandParameter);
            Assert.Equal(!was, item.IsChecked);
            item.Command.Execute(item.CommandParameter);
            Assert.Equal(was, item.IsChecked);
        }
        window.Close();
    }

    [AvaloniaFact]
    public async Task Build_reports_errors_and_run_starts_web_app()
    {
        var sln = await SampleSolution.GetAsync();
        var vm = NewViewModel();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        window.Show();
        await vm.OpenSolutionAsync(sln);

        // A clean build succeeds.
        await vm.BuildSolutionCommand.ExecuteAsync(null);
        Assert.Contains("========== Build: succeeded", vm.BuildOutput.Document.Text);
        Assert.Equal(0, vm.ErrorCount);

        // The Output window follows the build with its last line at the bottom, not scrolled out of view.
        vm.ShowToolWindow(ToolWindows.Output);
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(300));
        var output = window.GetVisualDescendants().OfType<AvaloniaEdit.TextEditor>().Single(e => e.Name == "OutputEditor").TextArea.TextView;
        Assert.InRange(output.ScrollOffset.Y, 1, output.DocumentHeight - output.Bounds.Height + 1);

        // A compile error on disk lands in the Error List with file, line and project.
        var program = SampleSolution.PathOf(sln, "Web/Program.cs");
        var original = await File.ReadAllTextAsync(program, TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(program, original + "\nint broken = \"text\";\n", TestContext.Current.CancellationToken);
        try
        {
            await vm.BuildSolutionCommand.ExecuteAsync(null);
            Assert.Contains("========== Build: failed", vm.BuildOutput.Document.Text);
            var error = Assert.Single(vm.Errors, e => e.Code == "CS0029");
            Assert.Equal("Web", error.Project);
            Assert.Equal(program, error.FilePath);
            Assert.True(window.IsToolWindowShowing(ToolWindows.ErrorList));
        }
        finally
        {
            await File.WriteAllTextAsync(program, original, CancellationToken.None);
        }

        // Ctrl+F5 builds, starts the web host with the launch profile and Stop ends it.
        var run = vm.StartWithoutDebuggingCommand.ExecuteAsync(null);
        await WaitUntil(() => vm.DebugOutput.Document.Text.Contains("Now listening on: http://localhost:5280"), TimeSpan.FromMinutes(2));
        Assert.Contains("Now listening on: http://localhost:5280", vm.DebugOutput.Document.Text);
        Assert.True(vm.IsRunning);
        // The console logger's colors show as in the terminal ("info" in green), without escape codes in the text.
        Assert.Contains(vm.DebugOutput.Spans, s => vm.DebugOutput.Document.GetText(s.Start, s.Length) == "info" && s.Foreground == Karvon.ViewModels.AnsiText.Palette[2]);
        Assert.DoesNotContain('\u001b', vm.DebugOutput.Document.Text);
        vm.StopCommand.Execute(null);
        await run.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.False(vm.IsRunning);
        Assert.Contains("has exited with code", vm.DebugOutput.Document.Text);

        // Closing Karvon after building shuts down the compiler server and MSBuild nodes the builds left running.
        var shutdowns = 0;
        vm.Module<Karvon.DotNet.DotNetModule>()!.ShutdownBuildServers = () => { shutdowns++; return Task.CompletedTask; };
        window.Close();
        await WaitUntil(() => !window.IsVisible, TimeSpan.FromSeconds(30));
        Assert.Equal(1, shutdowns);
        Assert.False(vm.HasSolution);
    }

    [AvaloniaFact]
    public async Task F5_debugs_the_startup_project_and_the_frontend_that_starts_with_it()
    {
        var path = string.Join(Path.PathSeparator, Karvon.Build.NodeLocator.DirectoryOffPath() ?? "", Environment.GetEnvironmentVariable("PATH") ?? "");
        Assert.SkipUnless(Environment.GetEnvironmentVariable("KARVON_TYPESCRIPT_LIVE") == "1" && Workspace.TaskVariables.Find("npm", path, "/") is not null,
            "Set KARVON_TYPESCRIPT_LIVE=1, with Node.js installed, to debug a frontend under js-debug beside the startup project.");
        var sln = SolutionExplorerTests.CopySample();
        var dir = Path.GetDirectoryName(sln)!;
        // A port of its own, so no other test's web app is in the way.
        using (var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0))
        {
            probe.Start();
            var port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            var settings = Path.Combine(dir, "Web", "Properties", "launchSettings.json");
            File.WriteAllText(settings, File.ReadAllText(settings).Replace("5280", port.ToString()));
        }
        var frontend = Path.Combine(dir, "frontend");
        Directory.CreateDirectory(frontend);
        File.WriteAllText(Path.Combine(frontend, "package.json"), """{ "name": "frontend", "private": true, "scripts": { "dev": "node server.js" } }""");
        var server = Path.Combine(frontend, "server.js");
        File.WriteAllText(server, """
            function serve(port) {
              console.log("frontend on", port);
            }
            setTimeout(() => serve(5173), 1000);
            setTimeout(() => {}, 120000);
            """);
        var vm = NewViewModel();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        window.Show();
        await vm.OpenSolutionAsync(sln);
        var project = vm.ExplorerRoots.Single().Children.Single(n => n.Name == "frontend").WorkspaceProject!;
        vm.ToggleStartWithSolutionCommand.Execute(project);

        // F5: the startup project under netcoredbg, and the frontend's dev script under js-debug beside it, stopped in its code.
        vm.Breakpoints.Toggle(server, 2);
        await vm.StartDebuggingCommand.ExecuteAsync(null);
        await WaitUntil(() => vm.Mode == DebugMode.Break && vm.CallStack.Count > 0, TimeSpan.FromMinutes(3));
        Assert.True(vm.Mode == DebugMode.Break, vm.DebugOutput.Document.Text + "\n" + vm.BuildOutput.Document.Text[^Math.Min(2000, vm.BuildOutput.Document.TextLength)..]);
        Assert.Equal((server, 2), (vm.CallStack[0].SourcePath, vm.CallStack[0].Line));
        Assert.Contains("frontend starts with the solution, under the debugger", vm.DebugOutput.Document.Text);
        Assert.Contains("Debugging Web with netcoredbg", vm.DebugOutput.Document.Text);

        // Continue, then Stop: both go.
        await vm.StartDebuggingCommand.ExecuteAsync(null);
        await WaitUntil(() => vm.DebugOutput.Document.Text.Contains("frontend on 5173"), TimeSpan.FromSeconds(30));
        await vm.StopCommand.ExecuteAsync(null);
        await WaitUntil(() => vm.Mode == DebugMode.Design, TimeSpan.FromSeconds(60));
        Assert.True(vm.Mode == DebugMode.Design, vm.DebugOutput.Document.Text);
        Assert.True(await vm.CloseSolutionCoreAsync());
        window.Close();
        Directory.Delete(dir, recursive: true);
    }

    [AvaloniaFact]
    public async Task Debugs_with_breakpoints_locals_watch_and_stepping()
    {
        var sln = await SampleSolution.GetAsync();
        var vm = NewViewModel();
        var window = new MainWindow { DataContext = vm, Width = 1600, Height = 1000 };
        window.Show();
        await vm.OpenSolutionAsync(sln);
        var program = SampleSolution.PathOf(sln, "Web/Program.cs");
        var doc = vm.OpenDocument(program)!;
        var host = doc.Host;

        // Breakpoints follow their line when text is inserted above them (editor anchors).
        host.ToggleBreakpoint(4);
        host.Document.Insert(0, "// moved\n");
        Assert.Equal([5], vm.Breakpoints.For(program));
        host.Editor.Undo();
        Assert.Equal([4], vm.Breakpoints.For(program));
        host.ToggleBreakpoint(4);
        Assert.Empty(vm.Breakpoints.For(program));
        Assert.False(doc.IsDirty);

        // F9 equivalent on "var app = builder.Build();", then F5.
        host.ToggleBreakpoint(2);
        await vm.StartDebuggingCommand.ExecuteAsync(null);
        // Break mode is entered before the call stack arrives, which takes longer on a slow machine.
        await WaitUntil(() => vm.Mode == DebugMode.Break && vm.CallStack.Count > 0, TimeSpan.FromMinutes(2));
        Assert.True(vm.Mode == DebugMode.Break, "did not break; output:\n" + vm.DebugOutput.Document.Text);
        Assert.Equal(2, vm.CallStack[0].Line);
        Assert.Equal(vm.CallStack[0], vm.SelectedFrame);
        await WaitUntil(() => host.ExecutionLine == 2 && vm.Locals.Count > 0, TimeSpan.FromSeconds(10));
        Assert.Equal(2, host.ExecutionLine);
        Assert.Contains(vm.Locals, v => v.Name == "builder");
        Assert.True(vm.Breakpoints.IsVerified(program, 2));

        // Watch window and hover data tip evaluate in the selected frame.
        await vm.AddWatchCommand.ExecuteAsync("builder.Environment.EnvironmentName");
        Assert.Equal("\"Development\"", vm.Watches.Single().Value);
        Assert.Equal("\"Development\"", await host.DataTipProvider!("builder.Environment.EnvironmentName"));
        Snapshot(window, "debug-break");

        // F10 steps to the next statement.
        await vm.StepOverCommand.ExecuteAsync(null);
        await WaitUntil(() => vm.Mode == DebugMode.Break && vm.CallStack.Count > 0 && vm.CallStack[0].Line == 4, TimeSpan.FromSeconds(30));
        Assert.Equal(4, vm.CallStack[0].Line);
        await WaitUntil(() => host.ExecutionLine == 4, TimeSpan.FromSeconds(5));
        Assert.Equal(4, host.ExecutionLine);

        // F5 continues; the host starts; Shift+F5 stops and clears debug state.
        await vm.StartDebuggingCommand.ExecuteAsync(null);
        await WaitUntil(() => vm.DebugOutput.Document.Text.Contains("Now listening on: http://localhost:5280"), TimeSpan.FromSeconds(60));
        Assert.Equal(DebugMode.Running, vm.Mode);
        // Under the debugger the Debug logger would repeat every console line ("Category: Information: ...").
        Assert.DoesNotContain("Microsoft.Hosting.Lifetime: Information:", vm.DebugOutput.Document.Text);
        Assert.Null(host.ExecutionLine);
        await vm.StopCommand.ExecuteAsync(null);
        await WaitUntil(() => vm.Mode == DebugMode.Design, TimeSpan.FromSeconds(30));
        Assert.Equal(DebugMode.Design, vm.Mode);
        Assert.Empty(vm.CallStack);
        Assert.Contains("has exited with code", vm.DebugOutput.Document.Text);

        // Breakpoints and watches persist with the solution.
        host.ToggleBreakpoint(2);
        vm.RemoveWatchCommand.Execute(vm.Watches.Single());
        Assert.True(await vm.CloseSolutionCoreAsync());
    }

    [AvaloniaFact]
    public async Task Quick_action_adds_missing_using()
    {
        var sln = await SampleSolution.GetAsync();
        var vm = NewViewModel();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        window.Show();
        await vm.OpenSolutionAsync(sln);
        var doc = vm.OpenDocument(SampleSolution.PathOf(sln, "Components/Greeting.razor.cs"))!;
        var host = doc.Host;
        await WaitUntil(() => vm.ServerStatus == "IntelliSense: ready", TimeSpan.FromMinutes(5));

        var text = host.Document.Text;
        host.Editor.CaretOffset = text.IndexOf("    [Parameter]", StringComparison.Ordinal);
        host.Editor.TextArea.PerformTextInput("    public StringBuilder Sb { get; } = new();\n");
        await WaitUntil(() => host.Diagnostics.Any(d => d.Code == "CS0246"), TimeSpan.FromSeconds(60));
        host.Editor.CaretOffset = host.Document.Text.IndexOf("StringBuilder", StringComparison.Ordinal) + 3;

        // Ctrl+. opens the lightbulb menu at the caret.
        var menu = await host.ShowQuickActionsAsync();
        Assert.NotNull(menu);
        Assert.True(menu.IsOpen);
        Assert.Contains(menu.Items.OfType<Avalonia.Controls.MenuItem>(), i => (string?)i.Header == "using System.Text;");
        menu.Close();

        // Applying a fix edits the buffer as a single undo step.
        var actions = await host.GetQuickActionsAsync();
        Assert.Contains(actions, a => a.Title.StartsWith("Generate class", StringComparison.Ordinal));
        await host.ApplyCodeActionAsync(actions.Single(a => a.Title == "using System.Text;"));
        Assert.StartsWith("using System.Text;", host.Document.Text);
        await WaitUntil(() => !host.Diagnostics.Any(d => d.Code == "CS0246"), TimeSpan.FromSeconds(30));
        Assert.DoesNotContain(host.Diagnostics, d => d.Code == "CS0246");

        host.Editor.Undo();
        Assert.False(host.Document.Text.StartsWith("using System.Text;", StringComparison.Ordinal));
        while (host.Editor.CanUndo)
            host.Editor.Undo();
        Assert.False(doc.IsDirty);
        Assert.True(await vm.CloseSolutionCoreAsync());
    }

    [AvaloniaFact]
    public async Task Test_explorer_runs_tests_and_shows_results()
    {
        var sln = await SampleSolution.GetAsync();
        var vm = NewViewModel();
        var window = new MainWindow { DataContext = vm, Width = 1600, Height = 1000 };
        window.Show();
        await vm.OpenSolutionAsync(sln);

        await vm.RunAllTestsCommand.ExecuteAsync(null);
        Assert.True(window.IsToolWindowShowing(ToolWindows.TestExplorer));
        Assert.False(vm.IsTesting);
        Assert.Equal((3, 1, 1), (vm.PassedCount, vm.FailedCount, vm.SkippedCount));
        Assert.StartsWith("Test run finished: 5 test(s) (3 Passed, 1 Failed, 1 Skipped)", vm.TestSummary);

        // Project > Namespace > Class > tests, with theory rows grouped under their method.
        var project = Assert.Single(vm.TestRoots);
        Assert.Equal("Tests", project.Name);
        Assert.Equal(TestState.Failed, project.State);
        var cls = project.Children.Single().Children.Single();
        Assert.Equal("GreetingTests", cls.Name);
        var adds = cls.Children.Single(c => c.Name == "Adds");
        Assert.Equal(TestNodeKind.Method, adds.Kind);
        Assert.Equal(["Adds(a: 1, b: 2, sum: 3)", "Adds(a: 2, b: 2, sum: 4)"], adds.Children.Select(c => c.Name));
        Assert.Equal(TestState.Passed, adds.State);
        Assert.Equal(TestState.Skipped, cls.Children.Single(c => c.Name == "Skipped").State);
        var failing = cls.Children.Single(c => c.Name == "Deliberately_failing");
        Assert.Contains("Assert.Equal() Failure", failing.ErrorMessage);
        vm.SelectedTest = failing;
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(300));
        Snapshot(window, "test-explorer");

        // Run Failed reruns just that test; double-click navigates to it.
        await vm.RunFailedTestsCommand.ExecuteAsync(null);
        Assert.StartsWith("Test run finished: 1 test(s)", vm.TestSummary);
        vm.NavigateToTest(failing);
        await WaitUntil(() => vm.ActiveEditor?.FileName == "GreetingTests.cs", TimeSpan.FromSeconds(5));
        await WaitUntil(() => vm.ActiveEditor!.Host.CaretPosition.Line == 17, TimeSpan.FromSeconds(5));
        Assert.Equal(17, vm.ActiveEditor!.Host.CaretPosition.Line);

        Assert.True(await vm.CloseSolutionCoreAsync());
        Assert.Empty(vm.TestRoots);
    }

    [AvaloniaFact]
    public async Task Git_changes_margin_badges_commit_and_branches()
    {
        // A fresh repository holding the sample sources (no bin/obj), committed once.
        var dir = Path.Combine(Path.GetTempPath(), "karvon-gitui-" + Guid.NewGuid().ToString("N"));
        var source = Path.Combine(AppContext.BaseDirectory, "TestAssets", "BlazorSample");
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var dest = Path.Combine(dir, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest);
        }
        // Like any real .NET repository: build and restore output is ignored.
        File.WriteAllText(Path.Combine(dir, ".gitignore"), "bin/\nobj/\n");
        TempRepo.Git(dir, "init", "-q", "-b", "main");
        TempRepo.Git(dir, "config", "user.name", "Karvon Tests");
        TempRepo.Git(dir, "config", "user.email", "tests@example.invalid");
        TempRepo.Git(dir, "config", "commit.gpgsign", "false");
        TempRepo.Git(dir, "add", "-A");
        TempRepo.Git(dir, "commit", "-q", "-m", "initial");

        var vm = NewViewModel();
        var window = new MainWindow { DataContext = vm, Width = 1600, Height = 1000 };
        window.Show();
        await vm.OpenSolutionAsync(Path.Combine(dir, "BlazorSample.sln"));
        await WaitUntil(() => vm.HasGit && vm.GitBranch == "main", TimeSpan.FromSeconds(10));
        Assert.True(vm.GitChangeCount == 0, string.Join(", ", vm.UnstagedChanges.Concat(vm.StagedChanges).Select(c => c.Letter + " " + c.Change.RelativePath)));

        // Typing shows a green "added" bar before anything is saved.
        var program = Path.Combine(dir, "Web", "Program.cs");
        var doc = vm.OpenDocument(program)!;
        var host = doc.Host;
        await WaitUntil(() => host.Editor.TextArea.LeftMargins.OfType<Karvon.Editor.GitChangeMargin>().Any(), TimeSpan.FromSeconds(10));
        host.Document.Insert(host.Document.TextLength, "// changed\n");
        await WaitUntil(() => host.GitChanges.Any(c => c.Kind == Karvon.Git.LineChangeKind.Added), TimeSpan.FromSeconds(5));
        Assert.Contains(host.GitChanges, c => c.Kind == Karvon.Git.LineChangeKind.Added);
        host.Document.Insert(host.Document.GetLineByNumber(2).EndOffset, " // note");
        await WaitUntil(() => host.GitChanges.Any(c => c.Kind == Karvon.Git.LineChangeKind.Modified), TimeSpan.FromSeconds(5));
        Assert.Contains(host.GitChanges, c => c is { Kind: Karvon.Git.LineChangeKind.Modified, Line: 2 });
        Snapshot(window, "git-margin");

        // Saving lists the file under Changes and badges it in Solution Explorer.
        vm.SaveCommand.Execute(null);
        await WaitUntil(() => vm.UnstagedChanges.Any(c => c.FileName == "Program.cs"), TimeSpan.FromSeconds(10));
        var web = vm.ExplorerRoots[0].Children.First(n => n.Name == "Web");
        web.IsExpanded = true;
        Assert.Equal("M", web.Children.First(n => n.Name == "Program.cs").GitBadge);
        Assert.Equal("Commit All", vm.CommitButtonText);

        // Stage, then Commit Staged clears the list and the margin.
        await vm.StageCommand.ExecuteAsync(vm.UnstagedChanges.First(c => c.FileName == "Program.cs"));
        Assert.Single(vm.StagedChanges);
        Assert.Equal("Commit Staged", vm.CommitButtonText);
        vm.CommitMessage = "Edit Program.cs";
        await vm.CommitCommand.ExecuteAsync(null);
        Assert.Equal(0, vm.GitChangeCount);
        Assert.Equal("", vm.CommitMessage);
        await WaitUntil(() => host.GitChanges.Count == 0, TimeSpan.FromSeconds(5));
        Assert.Empty(host.GitChanges);

        // New branch, a change on it, and the read-only diff view.
        await vm.CreateBranchAsync("feature/x");
        Assert.Equal("feature/x", vm.GitBranch);
        Assert.Equal(["feature/x", "main"], vm.Branches);
        host.Document.Insert(0, "// top\n");
        vm.ActiveDocument = doc;
        vm.SaveCommand.Execute(null);
        await WaitUntil(() => vm.UnstagedChanges.Count == 1, TimeSpan.FromSeconds(10));
        host.Document.Replace(host.Document.GetLineByNumber(3).Offset, 3, "VAR");
        vm.SaveCommand.Execute(null);
        await vm.OpenDiffCommand.ExecuteAsync(vm.UnstagedChanges[0]);
        var diff = Assert.IsType<DiffViewModel>(vm.ActiveDocument);
        Assert.Equal("Program.cs (diff)", diff.Title);
        // Line 1 was inserted (filler on the left) and line 3 changed; unchanged lines stay side by side.
        Assert.Equal(new Karvon.Editor.DiffRow(-1, 0, Karvon.Editor.DiffRowKind.Added), diff.View.Rows[0]);
        Assert.Equal(new Karvon.Editor.DiffRow(0, 1, Karvon.Editor.DiffRowKind.Equal), diff.View.Rows[1]);
        Assert.Equal(new Karvon.Editor.DiffRow(1, 2, Karvon.Editor.DiffRowKind.Modified), diff.View.Rows[2]);
        Assert.Equal(2, diff.View.ChangeCount);
        Assert.Equal(diff.View.LeftText.Split('\n').Length, diff.View.RightText.Split('\n').Length);
        diff.View.Go(1);
        diff.View.Go(1);
        Assert.Equal(1, diff.View.CurrentChange);
        vm.ShowToolWindow(ToolWindows.GitChanges);
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(300));
        Snapshot(window, "git-changes");
        vm.ActiveDocument = doc;
        await vm.CompareActiveWithUnmodifiedCommand.ExecuteAsync(null);
        Assert.IsType<DiffViewModel>(vm.ActiveDocument);

        await vm.SwitchBranchCommand.ExecuteAsync("main");
        Assert.Equal("main", vm.GitBranch);

        // In a narrow Git Changes window long names are trimmed and the row buttons stay visible.
        window.MoveToolWindow(ToolWindows.GitChanges, DockSide.Left);
        vm.ShowToolWindow(ToolWindows.GitChanges);
        const string longName = "AVeryLongFileNameThatCannotFitIntoTheNarrowGitChangesWindow.cs";
        File.WriteAllText(Path.Combine(dir, "Web", longName), "class Long {}\n");
        await WaitUntil(() => vm.UnstagedChanges.Any(c => c.FileName == longName), TimeSpan.FromSeconds(10));
        Assert.Contains(vm.UnstagedChanges, c => c.FileName == longName);
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(300));
        var rowActions = window.GetVisualDescendants().OfType<Avalonia.Controls.StackPanel>().Where(p => p.Classes.Contains("rowActions") && p.IsEffectivelyVisible).ToList();
        Assert.NotEmpty(rowActions);
        foreach (var actions in rowActions)
        {
            var list = actions.FindAncestorOfType<Avalonia.Controls.ListBox>()!;
            var right = actions.TranslatePoint(new Point(actions.Bounds.Width, 0), list)!.Value.X;
            Assert.True(right <= list.Bounds.Width + 0.5, $"row buttons end at {right}, list is {list.Bounds.Width} wide");
        }
        Snapshot(window, "git-changes-narrow");

        // A commit and a checkout made outside Karvon (e.g. in the terminal) show up without any Karvon action,
        // and the open editor follows the checkout.
        TempRepo.Git(dir, "add", "-A");
        TempRepo.Git(dir, "commit", "-q", "-m", "outside");
        await WaitUntil(() => vm.GitChangeCount == 0, TimeSpan.FromSeconds(10));
        Assert.Equal(0, vm.GitChangeCount);
        Assert.StartsWith("// top", host.Document.Text);
        TempRepo.Git(dir, "switch", "-q", "feature/x");
        await WaitUntil(() => vm.GitBranch == "feature/x" && !host.Document.Text.StartsWith("// top", StringComparison.Ordinal), TimeSpan.FromSeconds(10));
        Assert.Equal("feature/x", vm.GitBranch);
        Assert.False(host.Document.Text.StartsWith("// top", StringComparison.Ordinal));
        Assert.False(doc.IsDirty);
        window.ResetWindowLayout();

        Assert.True(await vm.CloseSolutionCoreAsync());
        Assert.False(vm.HasGit);
    }

    [AvaloniaFact]
    public async Task Start_window_lists_recent_and_creates_a_project_from_a_template()
    {
        SampleSolution.EnsureConfigIsolated();
        var root = Path.Combine(Path.GetTempPath(), "karvon-start-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "Shop"));
        var existing = Path.Combine(root, "Shop", "Shop.slnx");
        File.WriteAllText(existing, "<Solution />");
        var missing = Path.Combine(root, "Gone", "Gone.sln");
        var now = DateTime.Now;
        var settings = new Karvon.Services.Settings { ClaudeSandbox = false, StrictSandbox = false, NewProjectLocation = root };
        settings.RecentSolutions.AddRange([existing, missing, "/home/user/source/repos/Api/Api.csproj"]);
        settings.RecentOpened[existing] = now.AddMinutes(-5);
        settings.RecentOpened[missing] = now.AddDays(-3);
        settings.PinnedSolutions.Add("/home/user/source/repos/Api/Api.csproj");

        var vm = new StartViewModel(settings, templates: [new(".NET", Karvon.DotNet.Templates.TemplateCatalog.LoadAsync)]);
        var window = new StartWindow { DataContext = vm, Width = 1060, Height = 700 };
        string? chosen = null;
        window.Finished += path => chosen = path;
        window.Show();
        Assert.Equal(["Pinned", "Today", "This week"], vm.RecentGroups.Select(g => g.Header));
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(200));
        Snapshot(window, "start-home");

        // A recent entry that no longer exists explains itself instead of opening.
        vm.OpenRecentCommand.Execute(vm.RecentGroups[2].Items[0]);
        Assert.Contains("could not be found", vm.Message);
        Assert.Null(chosen);

        // Create a new project: pick a template...
        vm.ShowNewProjectCommand.Execute(null);
        await WaitUntil(() => !vm.TemplatesLoading && vm.Templates.Count > 0, TimeSpan.FromMinutes(1));
        Assert.Contains("C#", vm.Languages);
        Assert.Equal("console", vm.Templates[0].Template.ShortName);
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(300));
        Snapshot(window, "start-templates");
        vm.TemplateSearch = "console";
        vm.LanguageFilter = "C#";
        vm.SelectedTemplate = Assert.Single(vm.Templates);
        Assert.Equal("Console App", vm.SelectedTemplate.Name);
        vm.NextCommand.Execute(null);

        // ...configure it (the solution name follows the project name until edited)...
        Assert.True(vm.IsConfigure);
        Assert.False(vm.CreateCommand.CanExecute(null));
        Assert.Equal("ConsoleApp1", vm.ProjectName);
        vm.ProjectName = "HelloKarvon";
        Assert.Equal("HelloKarvon", vm.SolutionName);
        Assert.Contains(Path.Combine(root, "HelloKarvon", "HelloKarvon"), vm.CreatedInText);
        Assert.Null(vm.ConfigureError);
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(200));
        Snapshot(window, "start-configure");
        vm.NextCommand.Execute(null);

        // ...and choose the additional information VS offers for it.
        Assert.True(vm.IsAdditionalInformation);
        var framework = vm.Options.First(o => o.Label == "Framework");
        Assert.StartsWith(".NET 10.0", framework.SelectedChoice!.Label);
        var programMain = vm.Options.First(o => o.Option.Symbol == "UseProgramMain");
        Assert.Equal("Do not use top-level statements", programMain.Label);
        programMain.IsChecked = true;
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(200));
        Snapshot(window, "start-additional");
        Assert.True(vm.CreateCommand.CanExecute(null));
        await vm.CreateCommand.ExecuteAsync(null);
        Assert.Null(vm.Message);

        Assert.Equal(Path.Combine(root, "HelloKarvon", "HelloKarvon.slnx"), chosen);
        Assert.Contains("static void Main", File.ReadAllText(Path.Combine(root, "HelloKarvon", "HelloKarvon", "Program.cs")));
        Assert.Equal(vm.Templates[0].Template.Identity, settings.RecentTemplates[0]);

        // The start window can also clone: a local repository holding a solution opens right away.
        var origin = Path.Combine(root, "origin");
        Directory.CreateDirectory(origin);
        File.WriteAllText(Path.Combine(origin, "Repo.slnx"), "<Solution />");
        TempRepo.Git(origin, "init", "-q", "-b", "main");
        TempRepo.Git(origin, "add", "-A");
        TempRepo.Git(origin, "-c", "user.name=Karvon Tests", "-c", "user.email=tests@example.invalid", "-c", "commit.gpgsign=false", "commit", "-q", "-m", "initial");
        var cloneVm = new StartViewModel(settings) { Page = StartPage.Clone };
        string? cloned = null;
        cloneVm.SolutionChosen += path => cloned = path;
        cloneVm.CloneUrl = origin;
        Assert.Equal(Path.Combine(StartViewModel.DefaultReposDirectory, "origin"), cloneVm.ClonePath);
        cloneVm.ClonePath = Path.Combine(root, "clones", "Repo");
        await cloneVm.CloneCommand.ExecuteAsync(null);
        Assert.Null(cloneVm.Message);
        Assert.Equal(Path.Combine(root, "clones", "Repo", "Repo.slnx"), cloned);

    }

    [AvaloniaFact]
    public void Start_window_s_X_closes_it_and_Karvon_without_opening_the_ide()
    {
        var closing = new StartWindow { DataContext = new StartViewModel(new Karvon.Services.Settings { ClaudeSandbox = false, StrictSandbox = false, InMemory = true }) };
        var finished = new List<string?>();
        closing.Finished += finished.Add;
        closing.Show();
        closing.Close();
        // Not as Continue without code, which opens the IDE: Karvon Studio has no window left, and ends.
        Assert.Empty(finished);
        Assert.False(closing.IsVisible);

        var going = new StartWindow { DataContext = new StartViewModel(new Karvon.Services.Settings { ClaudeSandbox = false, StrictSandbox = false, InMemory = true }) };
        going.Finished += finished.Add;
        going.Show();
        ((StartViewModel)going.DataContext!).ContinueWithoutCodeCommand.Execute(null);
        Assert.Equal([null], finished);
    }

    [AvaloniaFact]
    public async Task Opens_a_project_without_a_solution()
    {
        var sln = await SampleSolution.GetAsync();
        var vm = NewViewModel();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        window.Show();
        var project = SampleSolution.PathOf(sln, "Web/Web.csproj");
        await vm.OpenSolutionAsync(project);

        // VS shows the project under an implicit solution of the same name.
        Assert.True(vm.Solution!.IsProjectOnly);
        Assert.Equal("Web", Assert.Single(vm.Solution.Projects).Name);
        Assert.Equal("Solution 'Web'", vm.ExplorerRoots[0].Name);
        Assert.Equal(project, vm.Settings.RecentSolutions[0]);

        // Roslyn loads it (project/open) and IntelliSense works.
        var host = vm.OpenDocument(SampleSolution.PathOf(sln, "Web/Program.cs"))!.Host;
        await WaitUntil(() => vm.ServerStatus == "IntelliSense: ready", TimeSpan.FromMinutes(5));
        Assert.Equal("IntelliSense: ready", vm.ServerStatus);
        host.Document.Insert(host.Document.TextLength, "\nint broken = \"text\";\n");
        await WaitUntil(() => host.Diagnostics.Any(d => d.Code == "CS0029"), TimeSpan.FromSeconds(60));
        Assert.Contains(host.Diagnostics, d => d.Code == "CS0029");
        while (host.Editor.CanUndo)
            host.Editor.Undo();
        Assert.True(await vm.CloseSolutionCoreAsync());
    }

    [AvaloniaFact]
    public async Task Claude_panel_runs_conversations_with_tools_and_approvals()
    {
        var (dir, log) = FakeClaude.Workspace();
        var settings = new Karvon.Services.Settings { ClaudeSandbox = false, StrictSandbox = false };
        var context = new ClaudeEditorContext(Path.Combine(dir, "Program.cs"), 1, 1, "Console.WriteLine(\"Hello\");");
        var vm = new ClaudeViewModel(settings, () => dir, () => context, () => Directory.EnumerateFiles(dir), () => FakeClaude.Executable);
        var window = new Avalonia.Controls.Window { Width = 560, Height = 980, Content = new ClaudeView { DataContext = vm } };
        window.Show();

        // Showing the panel starts the CLI: commands and models arrive before the first prompt.
        await WaitUntil(() => vm.Commands.Count > 0, TimeSpan.FromSeconds(10));
        Assert.Equal(["Default (recommended)", "Haiku"], vm.Models.Select(m => m.Label));
        Assert.Equal("Claude Pro · tests@example.invalid", vm.Account);
        Snapshot(window, "claude-empty");
        vm.Prompt = "/co";
        Assert.Equal("/compact", Assert.Single(vm.Suggestions).Label);
        vm.ApplySuggestionCommand.Execute(vm.Suggestions[0]);
        Assert.Equal("/compact ", vm.Prompt);
        vm.Prompt = "look at @Prog";
        vm.ApplySuggestionCommand.Execute(Assert.Single(vm.Suggestions, s => s.Label == "Program.cs"));
        Assert.Equal("look at @Program.cs ", vm.Prompt);

        // A question: thinking, tool calls with their outcome, a todo list and a Markdown answer.
        vm.RefreshContext();
        Assert.Equal("Program.cs:1", vm.ContextLabel);
        vm.Prompt = "Explain this program";
        await vm.SendCommand.ExecuteAsync(null);
        await WaitUntil(() => !vm.IsRunning, TimeSpan.FromSeconds(10));
        Assert.Equal("Program.cs:1", Assert.IsType<UserChatItem>(vm.Items[0]).Context);
        Assert.Contains("look at the file", vm.Items.OfType<ThinkingChatItem>().Single().Text);
        var read = vm.Items.OfType<ToolChatItem>().Single(t => t.Name == "Read");
        Assert.Equal(("Program.cs", "Read 2 lines", true), (read.Target, read.Summary, read.IsDone));
        Assert.Equal(["Read Program.cs", "Explain it"], vm.Items.OfType<ToolChatItem>().Single(t => t.Name == "TodoWrite").Todos.Select(t => t.Content));
        Assert.StartsWith("## Answer", vm.Items.OfType<TextChatItem>().Last().Text);
        var prompt = FakeClaude.Log(log).Last(e => e.Kind == "in" && e.Data.GetProperty("type").GetString() == "user").Data;
        var content = prompt.GetProperty("message").GetProperty("content");
        Assert.Equal("Explain this program", content[0].GetProperty("text").GetString());
        Assert.Contains("selected lines 1-1", content[1].GetProperty("text").GetString());
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(300));
        Snapshot(window, "claude-answer");

        // Links in answers are clickable: a file reference opens the file at its line.
        (string Path, int? Line)? opened = null;
        vm.OpenFileRequested += (path, line) => opened = (path, line);
        var answerBlock = window.GetVisualDescendants().OfType<Avalonia.Controls.SelectableTextBlock>()
            .Single(b => b.Tag is IReadOnlyList<MdLink> l && l.Any(x => x.Target == "Program.cs#L1"));
        var fileLink = ((IReadOnlyList<MdLink>)answerBlock.Tag!).First(x => x.Target == "Program.cs#L1");
        var at = answerBlock.TextLayout.HitTestTextPosition(fileLink.Start + 1);
        var click = answerBlock.TranslatePoint(new Point(at.X + 2, at.Y + at.Height / 2), window)!.Value;
        Assert.Equal(fileLink, MarkdownView.LinkAt(answerBlock, new Point(at.X + 2, at.Y + at.Height / 2)));
        window.MouseDown(click, Avalonia.Input.MouseButton.Left);
        window.MouseUp(click, Avalonia.Input.MouseButton.Left);
        Assert.Equal((Path.Combine(dir, "Program.cs"), 1), opened);

        // Images can be attached (and pasted or dropped); other files are mentioned so Claude reads them.
        Assert.NotNull(vm.AddImage("notes.bin", [1, 2, 3]));
        Assert.Contains("not a PNG", vm.AttachmentError);
        Assert.Null(vm.AddImage("red.png", RedPng()));
        File.WriteAllText(Path.Combine(dir, "notes.txt"), "the secret word is pineapple\n");
        vm.AddFiles([Path.Combine(dir, "notes.txt")]);
        Assert.Equal("@notes.txt ", vm.Prompt);
        Assert.Single(vm.Attachments);
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(200));
        Snapshot(window, "claude-attachment");
        vm.Prompt = "describe this";
        await vm.SendCommand.ExecuteAsync(null);
        await WaitUntil(() => !vm.IsRunning, TimeSpan.FromSeconds(10));
        Assert.Empty(vm.Attachments);
        var withImage = vm.Items.OfType<UserChatItem>().Last();
        Assert.NotNull(Assert.Single(withImage.Images).Thumbnail);
        Assert.Equal("I see 1 image (image/png).", vm.Items.OfType<TextChatItem>().Last().Text);

        // A subagent's steps show under its Agent call; its approvals say they come from the subagent.
        var userBubbles = vm.Items.OfType<UserChatItem>().Count();
        vm.Prompt = "use an agent";
        await vm.SendCommand.ExecuteAsync(null);
        await WaitUntil(() => vm.Items.OfType<PermissionChatItem>().Any(), TimeSpan.FromSeconds(10));
        var agent = vm.Items.OfType<ToolChatItem>().Single(t => t.Name == "Agent");
        Assert.Equal(("Agent", "Find the secret word"), (agent.Title, agent.Target));
        Assert.Equal(["Search", "Read", "Bash"], agent.Children.Select(c => c.Title));
        Assert.True(agent.Children[2].IsRunning);
        Assert.Equal("3 tool uses", agent.Summary);
        var subagentCard = vm.Items.OfType<PermissionChatItem>().Single();
        Assert.Equal("A subagent asks: Allow Claude to run this command?", subagentCard.Question);
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(200));
        Snapshot(window, "claude-agent");
        await vm.AllowCommand.ExecuteAsync(subagentCard);
        await WaitUntil(() => !vm.IsRunning, TimeSpan.FromSeconds(10));
        Assert.Equal("Done (3 tool uses)", agent.Summary);
        Assert.All(agent.Children, c => Assert.True(c.IsDone));
        Assert.Equal(userBubbles + 1, vm.Items.OfType<UserChatItem>().Count());
        Assert.Equal("The subagent found **pineapple**.", vm.Items.OfType<TextChatItem>().Last().Text);
        vm.Items.Clear();

        // An edit needs approval: the card shows the diff; allowing it for the session switches to auto-accept.
        var filesChanged = 0;
        vm.FilesChanged += () => filesChanged++;
        vm.Prompt = "write a hello file";
        await vm.SendCommand.ExecuteAsync(null);
        await WaitUntil(() => vm.Items.OfType<PermissionChatItem>().Any(), TimeSpan.FromSeconds(10));
        var card = vm.Items.OfType<PermissionChatItem>().Single();
        Assert.Equal("Allow Claude to create hello.txt?", card.Question);
        Assert.Equal("Yes, allow all edits during this session", card.SessionLabel);
        Assert.Equal(["hi", "there"], card.Diff.Select(d => d.Text));
        var write = vm.Items.OfType<ToolChatItem>().Single(t => t.Name == "Write");
        Assert.True(write.IsRunning);
        Assert.False(write.ShowDiff);
        Assert.StartsWith("Waiting for you", vm.StatusText);
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(300));
        Snapshot(window, "claude-permission");
        await vm.AllowForSessionCommand.ExecuteAsync(card);
        await WaitUntil(() => !vm.IsRunning, TimeSpan.FromSeconds(10));
        Assert.Equal("hi\nthere\n", File.ReadAllText(Path.Combine(dir, "hello.txt")));
        Assert.Equal("acceptEdits", vm.PermissionMode);
        Assert.Equal("acceptEdits", settings.ClaudePermissionMode);
        Assert.Equal(1, filesChanged);
        var decision = FakeClaude.LastDecision(log);
        Assert.Equal("allow", decision.GetProperty("behavior").GetString());
        Assert.Equal("acceptEdits", decision.GetProperty("updatedPermissions")[0].GetProperty("mode").GetString());

        // Saying no with a reason passes the reason to Claude.
        vm.Prompt = "run bash";
        await vm.SendCommand.ExecuteAsync(null);
        await WaitUntil(() => vm.Items.OfType<PermissionChatItem>().Count() == 2, TimeSpan.FromSeconds(10));
        var bash = vm.Items.OfType<PermissionChatItem>().Last();
        Assert.Equal(("Allow Claude to run this command?", "echo hi"), (bash.Question, bash.Code));
        Assert.Equal("Yes, and don't ask again for Bash(echo:*) in this project", bash.SessionLabel);
        bash.Feedback = "use dotnet build instead";
        await vm.DenyCommand.ExecuteAsync(bash);
        await WaitUntil(() => !vm.IsRunning, TimeSpan.FromSeconds(10));
        decision = FakeClaude.LastDecision(log);
        Assert.Equal("deny", decision.GetProperty("behavior").GetString());
        Assert.Contains("use dotnet build instead", decision.GetProperty("message").GetString());
        var bashTool = vm.Items.OfType<ToolChatItem>().Single(t => t.Name == "Bash");
        Assert.Equal((true, "Denied by you"), (bashTool.IsError, bashTool.Summary));
        Assert.True(write.ShowDiff);

        // Clarifying questions come back as answers keyed by question.
        vm.Prompt = "ask me something";
        await vm.SendCommand.ExecuteAsync(null);
        await WaitUntil(() => vm.Items.OfType<QuestionChatItem>().Any(), TimeSpan.FromSeconds(10));
        var question = vm.Items.OfType<QuestionChatItem>().Single();
        await vm.SubmitAnswersCommand.ExecuteAsync(question);
        Assert.Equal("Answer each question first.", question.Outcome);
        question.Questions[0].Options[0].IsSelected = true;
        question.Questions[0].Options[1].IsSelected = true;
        Assert.False(question.Questions[0].Options[0].IsSelected);
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(200));
        Snapshot(window, "claude-question");
        await vm.SubmitAnswersCommand.ExecuteAsync(question);
        await WaitUntil(() => !vm.IsRunning, TimeSpan.FromSeconds(10));
        Assert.Equal("You picked SQLite.", vm.Items.OfType<TextChatItem>().Last().Text);

        // A plan is approved with the edit mode chosen on the card.
        vm.Prompt = "plan it";
        await vm.SendCommand.ExecuteAsync(null);
        await WaitUntil(() => vm.Items.OfType<PlanChatItem>().Any(), TimeSpan.FromSeconds(10));
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(200));
        Snapshot(window, "claude-plan");
        await vm.ApprovePlanManuallyCommand.ExecuteAsync(vm.Items.OfType<PlanChatItem>().Single());
        await WaitUntil(() => !vm.IsRunning, TimeSpan.FromSeconds(10));
        Assert.Equal("default", vm.PermissionMode);
        Assert.Equal("default", FakeClaude.LastDecision(log).GetProperty("updatedPermissions")[0].GetProperty("mode").GetString());
        Assert.Equal("Plan approved.", vm.Items.OfType<TextChatItem>().Last().Text);

        // Changing the mode while the CLI runs is sent to it.
        vm.CycleModeCommand.Execute(null);
        Assert.Equal("Edit automatically", vm.ModeLabel);
        await WaitUntil(() => FakeClaude.Log(log).Any(e => e.Kind == "in" && e.Data.ToString().Contains("\"set_permission_mode\"", StringComparison.Ordinal)), TimeSpan.FromSeconds(5));

        // Slash commands go to the CLI as the bare command (no editor context, attachments wait) and run there.
        Assert.Null(vm.AddImage("later.png", RedPng()));
        vm.Prompt = "/context";
        await vm.SendCommand.ExecuteAsync(null);
        await WaitUntil(() => !vm.IsRunning, TimeSpan.FromSeconds(10));
        var sentCommand = FakeClaude.Log(log).Last(e => e.Kind == "in" && e.Data.GetProperty("type").GetString() == "user").Data.GetProperty("message").GetProperty("content");
        Assert.Equal(JsonValueKind.String, sentCommand.ValueKind);
        Assert.Equal("/context", sentCommand.GetString());
        Assert.Null(vm.Items.OfType<UserChatItem>().Last().Context);
        Assert.StartsWith("## Context Usage", vm.Items.OfType<TextChatItem>().Last().Text);
        Assert.Single(vm.Attachments);
        vm.RemoveAttachmentCommand.Execute(vm.Attachments[0]);
        vm.Prompt = "/model haiku";
        await vm.SendCommand.ExecuteAsync(null);
        await WaitUntil(() => !vm.IsRunning, TimeSpan.FromSeconds(10));
        Assert.Equal("haiku", vm.SelectedModel!.Value);

        // Stop interrupts a running turn.
        vm.Prompt = "slow job";
        await vm.SendCommand.ExecuteAsync(null);
        await WaitUntil(() => vm.Items.OfType<TextChatItem>().LastOrDefault()?.Text == "Working on it", TimeSpan.FromSeconds(10));
        Assert.True(vm.IsRunning);
        await vm.StopCommand.ExecuteAsync(null);
        await WaitUntil(() => !vm.IsRunning, TimeSpan.FromSeconds(10));
        var interrupted = vm.Items.OfType<NoticeChatItem>().Last();
        Assert.Equal(("Interrupted.", false), (interrupted.Text, interrupted.IsError));
        // The CLI's own bookkeeping (an interrupt marker as a user turn, internal diagnostics) is not shown.
        Assert.DoesNotContain(vm.Items.OfType<UserChatItem>(), u => u.Text.StartsWith("[Request interrupted", StringComparison.Ordinal));
        Assert.DoesNotContain(vm.Items.OfType<NoticeChatItem>(), n => n.Text.Contains("ede_diagnostic", StringComparison.Ordinal));

        // Past conversations of the folder can be reopened and continued (--resume).
        await vm.NewConversationCommand.ExecuteAsync(null);
        Assert.Empty(vm.Items);
        FakeClaude.WriteTranscript(dir, "old-session");
        vm.ToggleHistoryCommand.Execute(null);
        Assert.True(vm.IsHistoryOpen);
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(200));
        Snapshot(window, "claude-history");
        var past = Assert.Single(vm.History);
        Assert.Equal("Fix the build", past.Title);
        await vm.ResumeConversationCommand.ExecuteAsync(past);
        Assert.Equal("Fix the build", Assert.IsType<UserChatItem>(vm.Items[0]).Text);
        Assert.Equal("Fixed.", vm.Items.OfType<TextChatItem>().Last().Text);
        Assert.True(vm.Items.OfType<ToolChatItem>().Single().IsDone);
        vm.Prompt = "thanks";
        await vm.SendCommand.ExecuteAsync(null);
        await WaitUntil(() => !vm.IsRunning, TimeSpan.FromSeconds(10));
        var argv = FakeClaude.Log(log).Last(e => e.Kind == "argv").Data.EnumerateArray().Select(a => a.GetString()).ToList();
        Assert.Equal("old-session", argv[argv.IndexOf("--resume") + 1]);
        Assert.Equal("acceptEdits", argv[argv.IndexOf("--permission-mode") + 1]);
        window.Close();
        await vm.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task Claude_modes_effort_usage_and_mcp_servers()
    {
        var (dir, log) = FakeClaude.Workspace();
        var settings = new Karvon.Services.Settings { ClaudeSandbox = false, StrictSandbox = false };
        var vm = new ClaudeViewModel(settings, () => dir, () => null, () => [], () => FakeClaude.Executable);
        var window = new Avalonia.Controls.Window { Width = 560, Height = 980, Content = new ClaudeView { DataContext = vm } };
        window.Show();
        // The modes come with what the CLI says of its model (Auto when it offers it): a slow machine says it later.
        await WaitUntil(() => vm.Commands.Count > 0 && vm.Effort is not null && vm.Modes.Any(m => m.Label == "Auto"), TimeSpan.FromSeconds(30));
        List<JsonElement> ControlRequests() => FakeClaude.Log(log).Where(e => e.Kind == "in" && e.Data.GetProperty("type").GetString() == "control_request")
            .Select(e => e.Data.GetProperty("request")).ToList();

        // Modes menu: the modes (Auto when the model offers it) and the effort slider the CLI reports.
        Assert.Equal(["Manual", "Edit automatically", "Plan", "Auto", "Bypass permissions"], vm.Modes.Select(m => m.Label));
        Assert.Equal("Effort (Extra high)", vm.EffortLabel);
        Assert.Equal(["low", "medium", "high", "xhigh", "max"], vm.EffortSteps.Select(s => s.Value));
        Assert.True(vm.EffortSteps[3].IsSelected);
        vm.ToggleModesCommand.Execute(null);
        Assert.True(vm.IsModesOpen);
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(250));
        Snapshot(window, "claude-modes");
        vm.SelectModeCommand.Execute(vm.Modes.Single(m => m.Value == "auto"));
        Assert.False(vm.IsModesOpen);
        Assert.Equal(("auto", "Auto"), (vm.PermissionMode, vm.ModeLabel));
        await vm.SetEffortCommand.ExecuteAsync(vm.EffortSteps[1]);
        Assert.Equal(("Effort (Medium)", "medium"), (vm.EffortLabel, settings.ClaudeEffort));
        Assert.Equal([true, true, false, false, false], vm.EffortSteps.Select(s => s.IsReached));
        Assert.Contains(ControlRequests(), r => r.GetProperty("subtype").GetString() == "apply_flag_settings"
            && r.GetProperty("settings").GetProperty("effortLevel").GetString() == "medium");
        Assert.Contains(ControlRequests(), r => r.GetProperty("subtype").GetString() == "set_permission_mode" && r.GetProperty("mode").GetString() == "auto");
        // A model with fewer levels gets a shorter slider; /effort sets it from the prompt.
        vm.SelectedModel = vm.Models.Single(m => m.Value == "haiku");
        Assert.Equal(["low", "medium", "high"], vm.EffortSteps.Select(s => s.Value));
        vm.Prompt = "/effort low";
        await vm.SendCommand.ExecuteAsync(null);
        Assert.Equal(("low", "Effort set to Low."), (vm.Effort, vm.Items.OfType<NoticeChatItem>().Last().Text));
        Assert.Empty(vm.Items.OfType<UserChatItem>());

        // /usage opens Account & Usage instead of going to Claude.
        vm.Prompt = "/usage";
        await vm.SendCommand.ExecuteAsync(null);
        Assert.True(vm.IsUsageOpen);
        Assert.Null(vm.UsageError);
        var usage = vm.Usage!;
        Assert.Contains(usage.Account, r => r is { Label: "Email", Value: "tests@example.invalid" });
        Assert.Equal(["Session (5hr)", "Weekly (7 day)", "Weekly Fable"], usage.Limits.Select(l => l.Label));
        Assert.Equal([false, true, false], usage.Limits.Select(l => l.IsHigh));
        Assert.StartsWith("97% of your usage", vm.UsagePeriodShown!.Insights[0].Text);
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(250));
        Snapshot(window, "claude-usage");
        vm.ShowUsagePeriodCommand.Execute("week");
        Assert.StartsWith("Last 7d · 10455 requests", vm.UsagePeriodShown!.Summary);
        string? opened = null;
        vm.OpenUrlRequested += url => opened = url;
        vm.OpenUrlCommand.Execute(ClaudeViewModel.UsagePageUrl);
        Assert.Equal("https://claude.ai/settings/usage", opened);
        vm.CloseDialogsCommand.Execute(null);
        Assert.False(vm.IsUsageOpen);

        // /mcp lists the servers by scope with their state; sign in, retry, disable and add.
        vm.Prompt = "/mcp";
        await vm.SendCommand.ExecuteAsync(null);
        Assert.True(vm.IsMcpOpen);
        Assert.Equal(["Local (1)", "User (2)", "claude.ai (1)"], vm.McpGroups.Select(g => g.Title));
        McpServerItem Server(string name) => vm.McpGroups.SelectMany(g => g.Servers).Single(s => s.Name == name);
        Assert.Equal(("Needs Auth", "Failed"), (Server("hamyon").StatusLabel, Server("broken").StatusLabel));
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(250));
        Snapshot(window, "claude-mcp");
        await vm.AuthenticateMcpCommand.ExecuteAsync(Server("hamyon"));
        Assert.Equal("https://auth.example.invalid/authorize?client=karvon", opened);
        Assert.True(Server("hamyon").IsConnected);
        await vm.ReconnectMcpCommand.ExecuteAsync(Server("broken"));
        Assert.True(Server("broken").IsConnected);
        await vm.ToggleMcpCommand.ExecuteAsync(Server("rea"));
        Assert.True(Server("rea").IsDisabled);
        vm.McpFilter = "re";
        Assert.Equal(["rea"], vm.McpGroups.SelectMany(g => g.Servers).Select(s => s.Name));
        vm.McpFilter = "";
        vm.StartAddMcpServerCommand.Execute(null);
        vm.McpDraft!.Name = "my docs";
        await vm.AddMcpServerCommand.ExecuteAsync(null);
        Assert.Contains("without spaces", vm.McpDraft!.Errors[0]);
        vm.McpDraft.Name = "docs";
        vm.McpDraft.Transport = "http";
        vm.McpDraft.Target = "https://docs.example.invalid/mcp";
        vm.McpDraft.Scope = McpScopeChoice.All.Single(s => s.Value == "user");
        await vm.AddMcpServerCommand.ExecuteAsync(null);
        Assert.Null(vm.McpDraft);
        Assert.Equal("Added docs.", vm.McpMessage);
        Assert.Equal("User (3)", vm.McpGroups.Single(g => g.Title.StartsWith("User", StringComparison.Ordinal)).Title);
        window.Close();
        await vm.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task Claude_prompt_pastes_images_and_text()
    {
        var (dir, _) = FakeClaude.Workspace();
        var vm = new ClaudeViewModel(new Karvon.Services.Settings { ClaudeSandbox = false, StrictSandbox = false }, () => dir, () => null, () => [], () => FakeClaude.Executable);
        var view = new ClaudeView { DataContext = vm };
        var window = new Avalonia.Controls.Window { Width = 480, Height = 700, Content = view };
        window.Show();
        var prompt = view.GetVisualDescendants().OfType<Avalonia.Controls.TextBox>().Single(t => t.Name == "PromptBox");
        prompt.Focus();

        // An image on the clipboard becomes an attachment...
        // The headless clipboard hands back this very bitmap, so it stays alive until the paste is done.
        using var image = new Avalonia.Media.Imaging.Bitmap(new MemoryStream(RedPng()));
        await Avalonia.Input.Platform.ClipboardExtensions.SetBitmapAsync(window.Clipboard!, image);
        Assert.True(prompt.IsFocused);
        window.KeyPress(Avalonia.Input.Key.V, TestTools.CommandKey, Avalonia.Input.PhysicalKey.V, "v");
        await WaitUntil(() => vm.Attachments.Count == 1, TimeSpan.FromSeconds(5));
        Assert.Equal(("pasted image 1.png", "image/png"), (vm.Attachments[0].Name, vm.Attachments[0].MediaType));

        // ...and text is pasted as text.
        await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(window.Clipboard!, "explain this");
        window.KeyPress(Avalonia.Input.Key.V, TestTools.CommandKey, Avalonia.Input.PhysicalKey.V, "v");
        await WaitUntil(() => vm.Prompt == "explain this", TimeSpan.FromSeconds(5));
        Assert.Equal("explain this", vm.Prompt);
        Assert.Single(vm.Attachments);
        window.Close();
        await vm.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task Code_blocks_collapse_and_expand_like_visual_studio()
    {
        var sln = await SampleSolution.GetAsync();
        var file = SampleSolution.PathOf(sln, "Components/Outlined.cs");
        File.WriteAllText(file, """
            namespace Components;

            /// <summary>
            /// Formats greetings.
            /// </summary>
            public class Outlined
            {
                #region Settings
                public string Prefix { get; set; } = "Hi";
                #endregion

                public string Greet(string name)
                {
                    if (name.Length == 0)
                    {
                        return Prefix;
                    }
                    return Prefix + " " + name;
                }

                public int Count() => 1;
            }
            """);
        try
        {
            var vm = NewViewModel();
            var window = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
            window.Show();
            await vm.OpenSolutionAsync(sln);
            var doc = vm.OpenDocument(file)!;
            var host = doc.Host;
            // Blocks are there at once (scanned), then come from Roslyn once it serves the file.
            Assert.NotEmpty(host.Outlines);
            await WaitUntil(() => vm.ServerStatus == "IntelliSense: ready", TimeSpan.FromMinutes(5));
            host.ScheduleOutlining(0);
            await WaitUntil(() => host.OutlinesFromServer, TimeSpan.FromSeconds(20));
            Assert.True(host.OutlinesFromServer);
            int LineOf(string text) => host.Document.Lines.First(l => host.Document.GetText(l).Trim() == text).LineNumber;
            FoldingSection At(string text) => host.Outlines.First(f => host.Document.GetLineByOffset(f.StartOffset).LineNumber == LineOf(text));
            Assert.Equal(OutlineKind.Definition, host.KindOf(At("public string Greet(string name)")));
            Assert.Equal(OutlineKind.Region, host.KindOf(At("#region Settings")));
            Assert.Equal("Settings", At("#region Settings").Title);

            // Ctrl+M, Ctrl+O: member bodies and regions collapse; the class stays open.
            host.Editor.TextArea.Focus();
            void Chord(Avalonia.Input.Key second, Avalonia.Input.PhysicalKey physical)
            {
                window.KeyPress(Avalonia.Input.Key.M, TestTools.CommandKey, Avalonia.Input.PhysicalKey.M, "m");
                window.KeyPress(second, TestTools.CommandKey, physical, null);
            }
            Chord(Avalonia.Input.Key.O, Avalonia.Input.PhysicalKey.O);
            Assert.True(At("public string Greet(string name)").IsFolded);
            Assert.True(At("#region Settings").IsFolded);
            Assert.False(At("public class Outlined").IsFolded);
            Assert.False(At("if (name.Length == 0)").IsFolded);
            await WaitUntil(() => false, TimeSpan.FromMilliseconds(300));
            Snapshot(window, "outlining-definitions");

            // Navigating into a collapsed block opens it.
            host.NavigateTo(new LspRange(new LspPosition(LineOf("return Prefix;") - 1, 0), new LspPosition(LineOf("return Prefix;") - 1, 0)));
            Assert.False(At("public string Greet(string name)").IsFolded);

            // Ctrl+M, Ctrl+L: something is collapsed, so everything expands; again, everything collapses.
            Chord(Avalonia.Input.Key.L, Avalonia.Input.PhysicalKey.L);
            Assert.All(host.Outlines, f => Assert.False(f.IsFolded));
            Chord(Avalonia.Input.Key.L, Avalonia.Input.PhysicalKey.L);
            Assert.All(host.Outlines, f => Assert.True(f.IsFolded));

            // Ctrl+M, Ctrl+M toggles the block on the caret's line.
            Chord(Avalonia.Input.Key.X, Avalonia.Input.PhysicalKey.X);
            host.Editor.CaretOffset = host.Document.GetLineByNumber(LineOf("public string Greet(string name)")).Offset;
            Chord(Avalonia.Input.Key.M, Avalonia.Input.PhysicalKey.M);
            Assert.True(At("public string Greet(string name)").IsFolded);
            Assert.Equal(1, host.Outlines.Count(f => f.IsFolded));
            Assert.True(await vm.CloseSolutionCoreAsync());
        }
        finally
        {
            File.Delete(file);
        }
    }

    [AvaloniaFact]
    public async Task Solution_explorer_uses_material_file_and_folder_icons()
    {
        var sln = await SampleSolution.GetAsync();
        var vm = NewViewModel();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        window.Show();
        await vm.OpenSolutionAsync(sln);
        var root = vm.ExplorerRoots[0];
        Assert.Equal("material:visualstudio", root.ThemeIcon);
        var web = root.Children.Single(n => n.Name == "Web");
        // A project is not the solution: it keeps the C# project icon.
        Assert.Equal("Project", web.ThemeIcon);
        web.IsExpanded = true;
        var properties = web.Children.Single(n => n.Name == "Properties");
        Assert.Equal("material:folder-config", properties.ThemeIcon);
        properties.IsExpanded = true;
        Assert.Equal("material:folder-config-open", properties.ThemeIcon);
        Assert.Equal("material:csharp", web.Children.Single(n => n.Name == "Program.cs").ThemeIcon);
        var components = root.Children.Single(n => n.Name == "Components");
        components.IsExpanded = true;
        Assert.Equal("material:razor", components.Children.First(n => n.Name.EndsWith(".razor", StringComparison.Ordinal)).ThemeIcon);
        // Dependencies keep the VS icons.
        Assert.Equal("Dependencies", web.Children.Single(n => n.Kind == Karvon.Workspace.NodeKind.Dependencies).ThemeIcon);
        vm.ShowToolWindow(ToolWindows.SolutionExplorer);
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(300));
        Assert.Contains(window.GetVisualDescendants().OfType<Avalonia.Controls.Image>(), i => i.Source is Avalonia.Media.DrawingImage && i.IsEffectivelyVisible);
        Snapshot(window, "explorer-material-icons");

        // A file with nested files (Greeting.razor > Greeting.razor.cs) opens on double-click; only its chevron expands it.
        var greeting = components.Children.Single(n => n.Name == "Greeting.razor");
        Assert.NotEmpty(greeting.Children);
        var item = window.GetVisualDescendants().OfType<Avalonia.Controls.TreeViewItem>().Single(i => i.DataContext == greeting);
        var label = item.GetVisualDescendants().OfType<Avalonia.Controls.TextBlock>().First(t => t.Text == "Greeting.razor");
        var center = label.TranslatePoint(new Point(label.Bounds.Width / 2, label.Bounds.Height / 2), window)!.Value;
        window.MouseDown(center, Avalonia.Input.MouseButton.Left);
        window.MouseUp(center, Avalonia.Input.MouseButton.Left);
        window.MouseDown(center, Avalonia.Input.MouseButton.Left);
        window.MouseUp(center, Avalonia.Input.MouseButton.Left);
        await WaitUntil(() => vm.ActiveEditor?.FileName == "Greeting.razor", TimeSpan.FromSeconds(5));
        Assert.Equal("Greeting.razor", vm.ActiveEditor?.FileName);
        Assert.False(greeting.IsExpanded);
        var chevron = item.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().First(t => t.IsEffectivelyVisible);
        var chevronCenter = chevron.TranslatePoint(new Point(chevron.Bounds.Width / 2, chevron.Bounds.Height / 2), window)!.Value;
        window.MouseDown(chevronCenter, Avalonia.Input.MouseButton.Left);
        window.MouseUp(chevronCenter, Avalonia.Input.MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.True(greeting.IsExpanded);

        // A project opens its project file on double-click or Enter, as in VS ("Open project files with double-click or
        // the Enter key"), and stays expanded as it was.
        var projectItem = window.GetVisualDescendants().OfType<Avalonia.Controls.TreeViewItem>().Single(i => i.DataContext == web);
        var projectLabel = projectItem.GetVisualDescendants().OfType<Avalonia.Controls.TextBlock>().First(t => t.Text == "Web");
        var projectCenter = projectLabel.TranslatePoint(new Point(projectLabel.Bounds.Width / 2, projectLabel.Bounds.Height / 2), window)!.Value;
        window.MouseDown(projectCenter, Avalonia.Input.MouseButton.Left);
        window.MouseUp(projectCenter, Avalonia.Input.MouseButton.Left);
        window.MouseDown(projectCenter, Avalonia.Input.MouseButton.Left);
        window.MouseUp(projectCenter, Avalonia.Input.MouseButton.Left);
        await WaitUntil(() => vm.ActiveEditor?.FileName == "Web.csproj", TimeSpan.FromSeconds(5));
        Assert.Equal("Web.csproj", vm.ActiveEditor?.FileName);
        Assert.True(web.IsExpanded);
        vm.OpenNode(greeting);
        Assert.Equal("Greeting.razor", vm.ActiveEditor?.FileName);
        window.ExplorerTree.SelectedItem = web;
        projectItem.Focus();
        window.KeyPress(Avalonia.Input.Key.Enter, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Enter, "\r");
        Assert.Equal("Web.csproj", vm.ActiveEditor?.FileName);
        Assert.True(web.IsExpanded);
        // Enter opens a file, and leaves its nested files as they were.
        window.ExplorerTree.SelectedItem = greeting;
        item.Focus();
        window.KeyPress(Avalonia.Input.Key.Enter, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Enter, "\r");
        Assert.Equal("Greeting.razor", vm.ActiveEditor?.FileName);
        Assert.True(greeting.IsExpanded);
        Assert.True(await vm.CloseSolutionCoreAsync());
    }

    [AvaloniaFact]
    public async Task Diff_sides_scroll_together()
    {
        // A long file where a block is re-indented, like a real change.
        var before = string.Join("\n", Enumerable.Range(1, 600).Select(i => $"line {i}"));
        var after = string.Join("\n", Enumerable.Range(1, 600).Select(i => i is > 300 and < 340 ? $"    line {i}" : $"line {i}"));
        var diff = new Karvon.Editor.DiffView("/x/Program.cs", before, after, "Program.cs;Index", "Program.cs;Working Tree");
        var window = new Avalonia.Controls.Window { Width = 1200, Height = 700, Content = diff };
        window.Show();
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(200));
        var editors = diff.GetVisualDescendants().OfType<AvaloniaEdit.TextEditor>().ToList();
        Assert.Equal(2, editors.Count);
        var (left, right) = (editors[0], editors[1]);

        // Mouse wheel over either side moves both.
        var overLeft = left.TranslatePoint(new Point(200, 200), window)!.Value;
        for (var i = 0; i < 25; i++)
        {
            window.MouseWheel(overLeft, new Vector(0, -3));
            Dispatcher.UIThread.RunJobs();
        }
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(200));
        Assert.True(left.VerticalOffset > 500, $"left {left.VerticalOffset}");
        Assert.Equal(left.VerticalOffset, right.VerticalOffset, 0.5);
        var overRight = right.TranslatePoint(new Point(200, 200), window)!.Value;
        for (var i = 0; i < 10; i++)
        {
            window.MouseWheel(overRight, new Vector(0, 3));
            Dispatcher.UIThread.RunJobs();
        }
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(200));
        Assert.Equal(right.VerticalOffset, left.VerticalOffset, 0.5);

        // Jumping (scroll bar, Next Change) keeps them together too.
        right.ScrollToVerticalOffset(4000);
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(200));
        Assert.Equal(right.VerticalOffset, left.VerticalOffset, 0.5);
        diff.Go(1);
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(200));
        Assert.Equal(left.VerticalOffset, right.VerticalOffset, 0.5);
        Snapshot(window, "diff-scrolled");
        window.Close();
    }

    /// <summary>A small red PNG, encoded by Avalonia.</summary>
    static byte[] RedPng()
    {
        using var bitmap = new Avalonia.Media.Imaging.WriteableBitmap(new PixelSize(24, 16), new Vector(96, 96),
            Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Premul);
        using (var buffer = bitmap.Lock())
        {
            var pixels = new byte[24 * 16 * 4];
            for (var i = 0; i < pixels.Length; i += 4)
                (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = ((byte)30, (byte)30, (byte)220, (byte)255);
            System.Runtime.InteropServices.Marshal.Copy(pixels, 0, buffer.Address, pixels.Length);
        }
        using var stream = new MemoryStream();
        bitmap.Save(stream, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        return stream.ToArray();
    }

    [AvaloniaFact]
    public async Task Claude_window_opens_from_the_ide_with_ctrl_esc()
    {
        var vm = NewViewModel();
        var window = new MainWindow { DataContext = vm, Width = 1500, Height = 900 };
        window.Show();
        window.KeyPress(Avalonia.Input.Key.Escape, TestTools.CommandKey, Avalonia.Input.PhysicalKey.Escape, null);
        Assert.True(window.IsToolWindowShowing(Karvon.Claude.ClaudeModule.ToolWindowId));
        // The panel starts the CLI (the fake here) as soon as it is shown.
        await WaitUntil(() => ClaudeOf(vm).Claude.Commands.Count > 0, TimeSpan.FromSeconds(10));
        Assert.Contains(ClaudeOf(vm).Claude.Commands, c => c.Name == "compact");
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(300));
        Snapshot(window, "claude-in-ide");
        await ClaudeOf(vm).DisposeAsync();
        window.Close();
    }

    [AvaloniaFact]
    public async Task Editor_zooms_with_ctrl_wheel_and_shortcuts()
    {
        var sln = await SampleSolution.GetAsync();
        var vm = NewViewModel();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        window.Show();
        await vm.OpenSolutionAsync(sln);
        var doc = vm.OpenDocument(SampleSolution.PathOf(sln, "Web/Program.cs"))!;
        var host = doc.Host;
        host.SetZoom(1.0);
        await WaitUntil(() => host.Editor.IsVisible && host.Editor.Bounds.Width > 0, TimeSpan.FromSeconds(5));
        Assert.Equal("100 %", doc.ZoomText);
        Assert.Equal("No issues found", doc.IssuesText);
        Assert.Equal("Ok", doc.IssuesIcon);

        // Ctrl + mouse wheel over the editor, like VS.
        var point = host.Editor.TranslatePoint(new Avalonia.Point(200, 100), window)!.Value;
        window.MouseWheel(point, new Avalonia.Vector(0, 1), TestTools.CommandKey);
        window.MouseWheel(point, new Avalonia.Vector(0, 1), TestTools.CommandKey);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1.2, host.Zoom, 3);
        Assert.Equal("120 %", doc.ZoomText);
        Assert.Equal(Karvon.Editor.EditorHost.BaseFontSize * 1.2, host.Editor.FontSize, 3);
        // A plain wheel still scrolls instead of zooming.
        window.MouseWheel(point, new Avalonia.Vector(0, -1), Avalonia.Input.RawInputModifiers.None);
        Assert.Equal(1.2, host.Zoom, 3);

        // Keyboard: Ctrl+Shift+, zooms out, Ctrl+0 resets.
        host.Editor.TextArea.Focus();
        window.KeyPress(Avalonia.Input.Key.OemComma, TestTools.CommandKey | Avalonia.Input.RawInputModifiers.Shift,
            Avalonia.Input.PhysicalKey.Comma, ",");
        Assert.Equal(1.1, host.Zoom, 3);
        window.KeyPress(Avalonia.Input.Key.D0, TestTools.CommandKey, Avalonia.Input.PhysicalKey.Digit0, "0");
        Assert.Equal(1.0, host.Zoom, 3);

        // The last zoom carries over to newly opened documents and is remembered in settings.
        host.SetZoom(1.5);
        Assert.Equal(1.5, vm.Settings.EditorZoom, 3);
        var other = vm.OpenDocument(SampleSolution.PathOf(sln, "Components/Greeting.razor.cs"))!;
        Assert.Equal(1.5, other.Host.Zoom, 3);
        Snapshot(window, "editor-zoom");

        host.SetZoom(1.0);
        other.Host.SetZoom(1.0);
        Assert.True(await vm.CloseSolutionCoreAsync());
    }

    [AvaloniaFact]
    public async Task Terminal_runs_the_shell_in_the_solution_folder()
    {
        var sln = await SampleSolution.GetAsync();
        var vm = NewViewModel();
        var window = new MainWindow { DataContext = vm, Width = 1400, Height = 900 };
        window.Show();
        await vm.OpenSolutionAsync(sln);

        // Ctrl+` opens the Terminal tool window; the shell starts once it has a size.
        window.KeyPress(Avalonia.Input.Key.OemTilde, Avalonia.Input.RawInputModifiers.Control, Avalonia.Input.PhysicalKey.Backquote, "`");
        Assert.True(window.IsToolWindowShowing(ToolWindows.Terminal));
        await WaitUntil(() => vm.Terminal.IsAlive, TimeSpan.FromSeconds(15));
        Assert.True(vm.Terminal.IsAlive);
        await WaitUntil(() => vm.Terminal.Control.IsFocused, TimeSpan.FromSeconds(5));

        // Typed through the real keyboard path; the shell evaluates it.
        window.KeyTextInput("echo KARVON_TERM_$((40+2)); pwd; dotnet --version");
        window.KeyPress(Avalonia.Input.Key.Enter, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Enter, "\r");
        await WaitUntil(() => vm.Terminal.ReadText().Contains("KARVON_TERM_42") && vm.Terminal.ReadText().Contains("10.0."), TimeSpan.FromSeconds(30));
        var text = vm.Terminal.ReadText();
        Assert.Contains("KARVON_TERM_42", text);
        Assert.Contains(Path.GetDirectoryName(sln)!, text);
        Assert.True(System.Text.RegularExpressions.Regex.IsMatch(text, @"(^|\n)10\.0\.\d+"), "terminal text:\n" + text);

        // Ctrl+R inside the terminal is the shell's reverse search (bash's reverse-i-search, zsh's and PowerShell's
        // bck-i-search), not VS's Ctrl+R, A "Run All Tests" chord.
        window.KeyPress(Avalonia.Input.Key.R, Avalonia.Input.RawInputModifiers.Control, Avalonia.Input.PhysicalKey.R, "r");
        window.KeyPress(Avalonia.Input.Key.A, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.A, "a");
        Dispatcher.UIThread.RunJobs();
        Assert.False(vm.IsTesting);
        Assert.Empty(vm.TestRoots);
        await WaitUntil(() => vm.Terminal.ReadText().Contains("-i-search"), TimeSpan.FromSeconds(10));
        Assert.Contains("-i-search", vm.Terminal.ReadText());
        window.KeyPress(Avalonia.Input.Key.C, Avalonia.Input.RawInputModifiers.Control, Avalonia.Input.PhysicalKey.C, "c");
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(400));
        Snapshot(window, "terminal");

        await vm.KillTerminalCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        await WaitUntil(() => !vm.Terminal.IsAlive, TimeSpan.FromSeconds(10));
        Assert.False(vm.Terminal.IsAlive);
        Assert.Contains("[Terminal killed", vm.Terminal.ReadText());

        Assert.True(await vm.CloseSolutionCoreAsync().WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
        await vm.ShutdownTerminalAsync().WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
    }

    [AvaloniaFact]
    public void Icon_gallery_renders_every_icon()
    {
        var panel = new Avalonia.Controls.WrapPanel { Margin = new Avalonia.Thickness(8) };
        foreach (var kind in VsIcon.AllKinds)
            panel.Children.Add(new Avalonia.Controls.StackPanel
            {
                Width = 96,
                Margin = new Avalonia.Thickness(4),
                Spacing = 4,
                Children =
                {
                    new Avalonia.Controls.StackPanel
                    {
                        Orientation = Avalonia.Layout.Orientation.Horizontal,
                        Spacing = 8,
                        Children = { new VsIcon { Kind = kind }, new VsIcon { Kind = kind, Width = 32, Height = 32 } },
                    },
                    new Avalonia.Controls.TextBlock { Text = kind, FontSize = 10, Foreground = Avalonia.Media.Brushes.Gray },
                },
            });
        var window = new Avalonia.Controls.Window
        {
            Width = 1100,
            Height = 560,
            Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#2D2D30")),
            Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#C5C5C5")),
            Content = panel,
        };
        window.Show();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        SaveFrame(window, Path.Combine(SampleSolution.ArtifactsDir, "icons.png"));
        Assert.True(File.Exists(Path.Combine(SampleSolution.ArtifactsDir, "icons.png")));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Document_tab_context_menu_commands()
    {
        var sln = await SampleSolution.GetAsync();
        var vm = NewViewModel();
        var window = new MainWindow { DataContext = vm, Width = 1400, Height = 900 };
        window.Show();
        await vm.OpenSolutionAsync(sln);
        string[] files = ["Web/Program.cs", "Components/Home.razor", "Components/Greeting.razor", "Components/Greeting.razor.cs"];
        var docs = files.Select(f => vm.OpenDocument(SampleSolution.PathOf(sln, f))!).ToList();
        string Names() => string.Join(",", vm.Documents.Select(d => d.Title));

        // Pinning moves the tab to the left edge.
        vm.TogglePinCommand.Execute(docs[2]);
        Assert.True(docs[2].IsPinned);
        Assert.Equal("Greeting.razor,Program.cs,Home.razor,Greeting.razor.cs", Names());

        // Right-clicking a tab header opens VS's tab menu.
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(200));
        var header = window.GetVisualDescendants().OfType<Avalonia.Controls.StackPanel>().First(p => p.DataContext == docs[0]);
        var args = new Avalonia.Input.ContextRequestedEventArgs { RoutedEvent = Avalonia.Controls.Control.ContextRequestedEvent };
        header.RaiseEvent(args);
        Assert.True(args.Handled);

        // "Close All Tabs to the Right" of Program.cs keeps pinned tabs and those on the left.
        await vm.CloseTabsToRightCommand.ExecuteAsync(docs[0]);
        Assert.Equal("Greeting.razor,Program.cs", Names());

        // "Close All But Pinned" leaves only the pinned tab; "Close All Documents" closes it too.
        await vm.CloseAllButPinnedCommand.ExecuteAsync(null);
        Assert.Equal("Greeting.razor", Names());
        vm.OpenDocument(SampleSolution.PathOf(sln, "Web/Program.cs"));
        await vm.CloseAllButThisCommand.ExecuteAsync(vm.Editors.Single(d => d.FileName == "Program.cs"));
        Assert.Equal("Program.cs", Names());
        await vm.CloseAllDocumentsCommand.ExecuteAsync(null);
        Assert.Empty(vm.Documents);

        Assert.True(await vm.CloseSolutionCoreAsync());
    }

    [AvaloniaFact]
    public async Task NuGet_manager_browses_installs_and_uninstalls()
    {
        using (var probe = new HttpClient { Timeout = TimeSpan.FromSeconds(5) })
        {
            var online = false;
            try
            {
                online = (await probe.GetAsync("https://api.nuget.org/v3/index.json", TestContext.Current.CancellationToken)).IsSuccessStatusCode;
            }
            catch (Exception)
            {
            }
            Assert.SkipUnless(online, "nuget.org is not reachable");
        }
        var sln = await SampleSolution.GetAsync();
        var vm = NewViewModel();
        var window = new MainWindow { DataContext = vm, Width = 1600, Height = 1000 };
        window.Show();
        await vm.OpenSolutionAsync(sln);
        var components = vm.Solution!.Projects.Single(p => p.Name == "Components");
        var csproj = File.ReadAllText(components.FilePath);

        await vm.Module<Karvon.DotNet.DotNetModule>()!.ManagePackagesAsync(components);
        var nuget = Assert.IsType<NuGetViewModel>(vm.ActiveDocument);
        Assert.Equal("NuGet: Components", nuget.Title);
        Assert.DoesNotContain(nuget.Packages, p => p.IsInstalled);

        // Browse: search, pick a version, install.
        nuget.SearchText = "Humanizer.Core";
        await nuget.SearchCommand.ExecuteAsync(null);
        var humanizer = nuget.Packages.First(p => p.Id == "Humanizer.Core");
        nuget.SelectedPackage = humanizer;
        await WaitUntil(() => nuget.Versions.Contains("2.14.1"), TimeSpan.FromSeconds(60));
        Assert.Contains("2.14.1", nuget.Versions);
        Assert.False(string.IsNullOrEmpty(humanizer.Description));
        nuget.SelectedVersion = "2.14.1";
        Assert.Equal("Install", nuget.InstallButtonText);
        await nuget.InstallCommand.ExecuteAsync(null);
        await WaitUntil(() => !nuget.IsBusy, TimeSpan.FromSeconds(60));
        Assert.True(File.ReadAllText(components.FilePath).Contains("Humanizer.Core"), nuget.Status);
        Assert.Equal("2.14.1", nuget.Packages.First(p => p.Id == "Humanizer.Core").InstalledVersion);
        Assert.True(nuget.UpdateCount >= 1);
        // Solution Explorer's Dependencies now list the package.
        Assert.Contains(vm.Solution!.Projects.Single(p => p.Name == "Components").Packages, p => p.Name == "Humanizer.Core");

        // Installed and Updates tabs.
        nuget.Tab = NuGetTab.Installed;
        await WaitUntil(() => !nuget.IsBusy && nuget.Packages.Any(p => p.Id == "Humanizer.Core"), TimeSpan.FromSeconds(30));
        nuget.Tab = NuGetTab.Updates;
        await WaitUntil(() => !nuget.IsBusy && nuget.Packages.Any(p => p.Id == "Humanizer.Core"), TimeSpan.FromSeconds(30));
        Assert.True(nuget.Packages.Single(p => p.Id == "Humanizer.Core").HasUpdate);
        await WaitUntil(() => nuget.Versions.Count > 0 && nuget.SelectedPackage?.Description is not null, TimeSpan.FromSeconds(60));
        Assert.Equal("Update", nuget.InstallButtonText);
        Snapshot(window, "nuget");

        // Uninstall restores the project file.
        nuget.SelectedPackage = nuget.Packages.Single(p => p.Id == "Humanizer.Core");
        await nuget.UninstallCommand.ExecuteAsync(null);
        await WaitUntil(() => !nuget.IsBusy, TimeSpan.FromSeconds(60));
        Assert.DoesNotContain("Humanizer.Core", File.ReadAllText(components.FilePath));
        File.WriteAllText(components.FilePath, csproj);

        Assert.True(await vm.CloseSolutionCoreAsync());
    }

    [AvaloniaFact]
    public async Task Debug_test_stops_at_breakpoint_in_test_code()
    {
        var sln = await SampleSolution.GetAsync();
        var vm = NewViewModel();
        var window = new MainWindow { DataContext = vm, Width = 1600, Height = 1000 };
        window.Show();
        await vm.OpenSolutionAsync(sln);

        await vm.RefreshTestsCommand.ExecuteAsync(null);
        var test = vm.TestRoots.Single().Children.Single().Children.Single().Children.Single(n => n.Name == "Default_name_is_world");
        var source = SampleSolution.PathOf(sln, "Tests/GreetingTests.cs");
        var doc = vm.OpenDocument(source)!;
        doc.Host.ToggleBreakpoint(9);

        vm.SelectedTest = test;
        var run = vm.DebugSelectedTestsCommand.ExecuteAsync(null);
        await WaitUntil(() => vm.Mode == DebugMode.Break && vm.CallStack.Count > 0, TimeSpan.FromSeconds(90));
        Assert.True(vm.Mode == DebugMode.Break, "did not break; debug output:\n" + vm.DebugOutput.Document.Text);
        Assert.Equal(source, vm.CallStack[0].SourcePath);
        Assert.Equal(9, vm.CallStack[0].Line);
        await WaitUntil(() => doc.Host.ExecutionLine == 9, TimeSpan.FromSeconds(10));
        Assert.Equal(9, doc.Host.ExecutionLine);
        Snapshot(window, "debug-test");

        // F5 continues; the test finishes green and debugging ends.
        await vm.StartDebuggingCommand.ExecuteAsync(null);
        await run.WaitAsync(TimeSpan.FromSeconds(90), TestContext.Current.CancellationToken);
        Assert.True(test.State == TestState.Passed, $"state {test.State}; summary: {vm.TestSummary}\nvstest:\n{vm.TestsOutput.Document.Text[^Math.Min(1500, vm.TestsOutput.Document.TextLength)..]}\ndebug:\n{vm.DebugOutput.Document.Text}");
        await WaitUntil(() => vm.Mode == DebugMode.Design, TimeSpan.FromSeconds(30));
        Assert.Equal(DebugMode.Design, vm.Mode);

        doc.Host.ToggleBreakpoint(9);
        Assert.True(await vm.CloseSolutionCoreAsync());
    }

    [AvaloniaFact]
    public async Task Tool_windows_dock_by_dragging_and_context_menu()
    {
        var vm = NewViewModel();
        vm.Settings.ToolLayout.Clear();
        var window = new MainWindow { DataContext = vm, Width = 1400, Height = 900 };
        window.Show();
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(200));
        Assert.Equal(DockSide.Bottom, window.SideOf(ToolWindows.ErrorList));
        var leftDock = window.GetVisualDescendants().OfType<Avalonia.Controls.Border>().Single(b => b.Name == "LeftDock");
        Assert.False(leftDock.IsVisible);

        // Drag the Error List tab onto the "Dock Left" guide.
        var tab = window.GetVisualDescendants().OfType<Avalonia.Controls.TabItem>().Single(t => (string?)t.Tag == ToolWindows.ErrorList);
        var start = tab.TranslatePoint(new Avalonia.Point(tab.Bounds.Width / 2, tab.Bounds.Height / 2), window)!.Value;
        window.MouseDown(start, Avalonia.Input.MouseButton.Left);
        window.MouseMove(start + new Avalonia.Point(20, -20), Avalonia.Input.RawInputModifiers.LeftMouseButton);
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(100));
        var zone = window.GetVisualDescendants().OfType<Avalonia.Controls.Border>().Single(b => b.Name == "DockZoneLeft");
        Assert.True(zone.IsEffectivelyVisible);
        var target = zone.TranslatePoint(new Avalonia.Point(zone.Bounds.Width / 2, zone.Bounds.Height / 2), window)!.Value;
        window.MouseMove(target, Avalonia.Input.RawInputModifiers.LeftMouseButton);
        Assert.Contains("hot", zone.Classes);
        Snapshot(window, "dock-guides");
        window.MouseUp(target, Avalonia.Input.MouseButton.Left);
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(200));

        Assert.Equal(DockSide.Left, window.SideOf(ToolWindows.ErrorList));
        Assert.True(leftDock.IsVisible);
        Assert.Equal("Left", vm.Settings.ToolLayout[ToolWindows.ErrorList]);
        Snapshot(window, "docked-left");

        // ShowToolWindow finds it in its new group; the context menu's Dock Right moves it again.
        vm.ShowToolWindow(ToolWindows.ErrorList);
        window.MoveToolWindow(ToolWindows.ErrorList, DockSide.Right);
        Assert.Equal(DockSide.Right, window.SideOf(ToolWindows.ErrorList));
        Assert.False(leftDock.IsVisible);

        // A new window restores the saved layout; Reset Window Layout puts everything back.
        var second = new MainWindow { DataContext = vm, Width = 1400, Height = 900 };
        second.Show();
        Assert.Equal(DockSide.Right, second.SideOf(ToolWindows.ErrorList));
        second.ResetWindowLayout();
        Assert.Equal(DockSide.Bottom, second.SideOf(ToolWindows.ErrorList));
        Assert.Empty(vm.Settings.ToolLayout);
        second.Close();
        window.Close();
    }

    [AvaloniaFact]
    public async Task Window_layout_comes_back_with_group_sizes_and_front_tabs()
    {
        var vm = NewViewModel();
        var window = new MainWindow { DataContext = vm, Width = 1400, Height = 900 };
        window.Show();
        Avalonia.Controls.Grid Grid(MainWindow w, string name) => w.GetVisualDescendants().OfType<Avalonia.Controls.Grid>().Single(g => g.Name == name);
        Avalonia.Controls.TabControl Tabs(MainWindow w, string name) => w.GetVisualDescendants().OfType<Avalonia.Controls.TabControl>().Single(t => t.Name == name);
        // Splitters dragged, other tabs in front.
        Grid(window, "MainGrid").ColumnDefinitions[4].Width = new Avalonia.Controls.GridLength(650);
        Grid(window, "LeftGrid").RowDefinitions[2].Height = new Avalonia.Controls.GridLength(320);
        vm.ShowToolWindow(ToolWindows.GitChanges);
        vm.ShowToolWindow(ToolWindows.Output);
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(100));
        window.Close();
        await WaitUntil(() => !window.IsVisible, TimeSpan.FromSeconds(10));

        var layout = vm.Settings.Layout;
        Assert.Equal((650.0, 320.0), (layout.RightWidth, layout.BottomHeight));
        Assert.Equal(ToolWindows.Git, layout.SelectedTools["Right"]);
        Assert.Equal(ToolWindows.GitChanges, layout.SelectedTools[ToolWindows.Git]);
        Assert.Equal(ToolWindows.Output, layout.SelectedTools["Bottom"]);
        Assert.Equal((1400.0, 900.0), (layout.Width, layout.Height));

        var second = new MainWindow { DataContext = vm };
        second.Show();
        Assert.Equal((1400.0, 900.0), (second.Width, second.Height));
        Assert.Equal(650, Grid(second, "MainGrid").ColumnDefinitions[4].Width.Value);
        Assert.Equal(320, Grid(second, "LeftGrid").RowDefinitions[2].Height.Value);
        Assert.Equal(ToolWindows.Git, (Tabs(second, "RightTabs").SelectedItem as Avalonia.Controls.TabItem)?.Tag);
        Assert.True(second.IsToolWindowShowing(ToolWindows.GitChanges));
        Assert.Equal(ToolWindows.Output, (Tabs(second, "BottomTabs").SelectedItem as Avalonia.Controls.TabItem)?.Tag);

        // Reset Window Layout forgets the sizes too.
        second.ResetWindowLayout();
        Assert.Equal(400, Grid(second, "MainGrid").ColumnDefinitions[4].Width.Value);
        Assert.Null(vm.Settings.Layout.RightWidth);
        second.Close();
    }

    [AvaloniaFact]
    public async Task Go_to_all_finds_files_commands_and_settings_and_opens_them()
    {
        var sln = await SampleSolution.GetAsync();
        var vm = NewViewModel();
        var window = new MainWindow { DataContext = vm, Width = 1400, Height = 900 };
        window.Show();
        await vm.OpenSolutionAsync(sln);

        // Ctrl+T: the solution's files that have the text, the menu's commands, the settings; each kind a filter.
        window.KeyPress(Avalonia.Input.Key.T, TestTools.CommandKey, Avalonia.Input.PhysicalKey.T, "t");
        var palette = Assert.IsType<SearchPalette>(window.Palette);
        palette.Text = "Program";
        await palette.SearchNowAsync();
        var program = Assert.Single(palette.Shown, h => h is { Category: "Files", Title: "Program.cs" });
        Assert.Equal(("", "Program", ".cs"), (program.Before, program.Match, program.After));
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(200));
        Snapshot(window, "go-to-all");

        palette.Text = "build solution";
        await palette.SearchNowAsync();
        var build = Assert.Single(palette.Shown, h => h is { Category: "Commands", Title: "Build Solution" });
        Assert.Equal("Ctrl+Shift+B", build.Shortcut);
        palette.Text = "inlay";
        await palette.SearchNowAsync();
        Assert.Contains(palette.Shown, h => h is { Category: "Settings", Title: "Inlay hints" });
        palette.Filter = "Files";
        Assert.Empty(palette.Shown);
        palette.Filter = "All";

        // Enter opens the one chosen and the palette goes; Esc closes it.
        palette.Text = "Program";
        await palette.SearchNowAsync();
        window.KeyPress(Avalonia.Input.Key.Enter, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Enter, null);
        Assert.Null(window.Palette);
        Assert.Equal("Program.cs", Assert.IsType<DocumentViewModel>(vm.ActiveDocument).FileName);
        window.ShowGoToAll();
        Dispatcher.UIThread.RunJobs();
        window.KeyPress(Avalonia.Input.Key.Escape, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Escape, null);
        Assert.Null(window.Palette);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Start_window_renders_without_solution()
    {
        var vm = NewViewModel();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        window.Show();
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(300));
        Assert.True(File.Exists(Snapshot(window, "start-window")));
        Assert.False(vm.HasSolution);
    }

    [AvaloniaFact]
    public async Task Colors_code_with_visual_studio_classifications()
    {
        var sln = await SampleSolution.GetAsync();
        var vm = NewViewModel();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        window.Show();
        await vm.OpenSolutionAsync(sln);
        var doc = vm.OpenDocument(SampleSolution.PathOf(sln, "Components/Greeting.razor.cs"))!;
        var host = doc.Host;
        await WaitUntil(() => vm.ServerStatus == "IntelliSense: ready", TimeSpan.FromMinutes(5));
        var text = host.Document.Text;
        host.Document.Insert(text.IndexOf('{', text.IndexOf("class ", StringComparison.Ordinal)) + 1,
            "\n    int Count(string text)\n    {\n        var total = 0;\n        if (text.Length > 0)\n            total = System.DateTime.Now.Day;\n        return total;\n    }\n");

        // What Roslyn classifies, in Visual Studio's Dark colors: locals and parameters, control keywords, structs vs
        // classes, methods, strings.
        string? ColorOf(string snippet)
        {
            var offset = host.Document.Text.IndexOf(snippet, StringComparison.Ordinal);
            var location = host.Document.GetLocation(offset);
            return host.SemanticColors!.ColorAt(location.Line, location.Column - 1) is Avalonia.Media.ISolidColorBrush b
                ? $"#{b.Color.R:X2}{b.Color.G:X2}{b.Color.B:X2}"
                : null;
        }
        await WaitUntil(() => ColorOf("total = 0") == "#9CDCFE", TimeSpan.FromSeconds(60));
        Assert.Equal("#9CDCFE", ColorOf("total = 0"));
        Assert.Equal("#9CDCFE", ColorOf("text.Length"));
        Assert.Equal("#D8A0DF", ColorOf("if (text"));
        Assert.Equal("#D8A0DF", ColorOf("return total"));
        Assert.Equal("#569CD6", ColorOf("var total"));
        Assert.Equal("#86C691", ColorOf("DateTime"));
        Assert.Equal("#D4D4D4", ColorOf("Now"));
        Assert.Equal("#DCDCAA", ColorOf("Count("));
        Assert.Equal("#4EC9B0", ColorOf("Greeting"));
        Assert.Equal("#D69D85", ColorOf("\"world\""));
        Assert.Equal("#B5CEA8", ColorOf("0;"));
        Snapshot(window, "vs-colors");

        while (host.Editor.CanUndo)
            host.Editor.Undo();
        Assert.True(await vm.CloseSolutionCoreAsync());
    }

    [AvaloniaFact]
    public async Task Opens_blazor_solution_with_intellisense()
    {
        var sln = await SampleSolution.GetAsync();
        var vm = NewViewModel();
        var window = new MainWindow { DataContext = vm, Width = 1600, Height = 1000 };
        window.Show();

        await vm.OpenSolutionAsync(sln);
        Assert.NotNull(vm.Solution);
        Assert.Equal("Web", vm.StartupProject?.Name);
        Assert.Equal(["http"], vm.LaunchProfiles);

        // Expand the component library in Solution Explorer like a user would.
        var root = vm.ExplorerRoots[0];
        root.Children.First(n => n.Name == "Components").IsExpanded = true;
        root.Children.First(n => n.Name == "Web").IsExpanded = true;

        var razorDoc = vm.OpenDocument(SampleSolution.PathOf(sln, "Components/Home.razor"))!;
        var csDoc = vm.OpenDocument(SampleSolution.PathOf(sln, "Components/Greeting.razor.cs"))!;
        Assert.Equal(csDoc, vm.ActiveDocument);

        await WaitUntil(() => vm.ServerStatus == "IntelliSense: ready", TimeSpan.FromMinutes(5));
        Assert.Equal("IntelliSense: ready", vm.ServerStatus);

        // Type a broken statement through the editor's input pipeline and wait for the squiggle.
        var host = csDoc.Host;
        var text = host.Document.Text;
        host.Editor.CaretOffset = text.IndexOf('{', text.IndexOf("class ", StringComparison.Ordinal)) + 1;
        host.Editor.TextArea.PerformTextInput("\n    int __bad = \"abc\";");
        await WaitUntil(() => host.Diagnostics.Any(d => d.Code == "CS0029"), TimeSpan.FromSeconds(60));
        Assert.Contains(host.Diagnostics, d => d.Code == "CS0029");
        Assert.Contains(vm.Errors, e => e.Code == "CS0029" && e.Project == "Components");
        Assert.True(csDoc.IsDirty);

        // Member completion pops up after typing "System.Console.".
        host.Editor.TextArea.PerformTextInput("\n    void __M() { System.Console.");
        await WaitUntil(() => host.CompletionItemCount > 0, TimeSpan.FromSeconds(30));
        Assert.Contains("WriteLine", host.CompletionLabels);
        Snapshot(window, "csharp-completion");
        host.CloseCompletion();

        // Undo everything so the document is clean again (tests never save).
        while (host.Editor.CanUndo)
            host.Editor.Undo();
        Assert.False(csDoc.IsDirty);

        vm.ActiveDocument = razorDoc;
        await WaitUntil(() => false, TimeSpan.FromSeconds(2));
        Assert.True(File.Exists(Snapshot(window, "razor-editor")));

        Assert.True(await vm.CloseSolutionCoreAsync());
    }

    [AvaloniaFact]
    public async Task Csharp_snippets_are_in_intellisense_and_tab_twice_inserts_one()
    {
        var sln = await SampleSolution.GetAsync();
        var vm = NewViewModel();
        var window = new MainWindow { DataContext = vm, Width = 1600, Height = 1000 };
        window.Show();
        await vm.OpenSolutionAsync(sln);
        var doc = vm.OpenDocument(SampleSolution.PathOf(sln, "Components/Greeting.razor.cs"))!;
        await WaitUntil(() => vm.ServerStatus == "IntelliSense: ready", TimeSpan.FromMinutes(5));
        var host = doc.Host;
        await WaitUntil(() => host.Editor.TextArea.IsEffectivelyVisible, TimeSpan.FromSeconds(5));
        host.Editor.TextArea.Focus();

        // "prop" typed in a class: IntelliSense lists the snippet; Tab takes it, Tab again inserts it, its type selected.
        var text = host.Document.Text;
        host.Editor.CaretOffset = text.IndexOf('{', text.IndexOf("class ", StringComparison.Ordinal)) + 1;
        host.Editor.TextArea.PerformTextInput("\n    ");
        foreach (var c in "prop")
            host.Editor.TextArea.PerformTextInput(c.ToString());
        await WaitUntil(() => host.CompletionLabels.Contains("prop"), TimeSpan.FromSeconds(30));
        Assert.Contains("prop", host.CompletionLabels);
        window.KeyPress(Avalonia.Input.Key.Tab, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Tab, null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, host.CompletionItemCount);
        window.KeyPress(Avalonia.Input.Key.Tab, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Tab, null);
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("\n    public int MyProperty { get; set; }", host.Document.Text);
        Assert.Equal("int", host.Editor.SelectedText);
        window.KeyPress(Avalonia.Input.Key.Escape, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Escape, null);

        while (host.Editor.CanUndo)
            host.Editor.Undo();
        Assert.False(doc.IsDirty);
        Assert.True(await vm.CloseSolutionCoreAsync());
    }
}
