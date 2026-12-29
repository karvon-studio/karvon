using System.Diagnostics;
using Avalonia.Headless.XUnit;
using Karvon.ViewModels;
using Karvon.Views;
using static Karvon.Tests.UiTests;

namespace Karvon.Tests;

/// <summary>Folders added to the workspace beside the solution's own: in Solution Explorer, Git Changes, Find in Files and Claude's reach, kept in .vs until removed.</summary>
// With the sample's other tests, one at a time (their builds share the sample's build servers).
[Collection(SampleSolutionCollection.Name)]
public class WorkspaceFoldersTests
{
    static void Git(string folder, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var arg in args)
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    static async Task<(MainViewModel Vm, MainWindow Window)> OpenAsync(string folder)
    {
        var vm = NewViewModel();
        vm.RestoresSolutionState = true;
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 800 };
        window.Show();
        await vm.OpenSolutionAsync(folder);
        return (vm, window);
    }

    static List<string?> Argv(string log) =>
        [.. FakeClaude.Log(log).Last(e => e.Kind == "argv").Data.EnumerateArray().Select(a => a.GetString())];

    [AvaloniaFact]
    public async Task Claude_builds_a_solution_of_a_folder_added_to_the_workspace()
    {
        var (solution, _) = FakeClaude.Workspace();
        var other = Directory.CreateTempSubdirectory("karvon-other-").FullName;
        var lib = Directory.CreateDirectory(Path.Combine(other, "Lib")).FullName;
        File.WriteAllText(Path.Combine(lib, "Lib.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>\n");
        File.WriteAllText(Path.Combine(lib, "Greeter.cs"), "namespace Lib;\npublic static class Greeter { public static string Hello() => \"hi\"; }\n");
        var (vm, window) = await OpenAsync(solution);
        var tools = ClaudeOf(vm).Claude.Tools!;
        async Task<(string Text, bool IsError)> Build(string project)
        {
            var result = (await tools.HandleAsync(ClaudeIdeToolsTests.Allowed(tools, "run_build", new { project }), CancellationToken.None))["result"]!;
            return (result["content"]![0]!["text"]!.GetValue<string>(), result["isError"]!.GetValue<bool>());
        }
        var relative = Path.GetRelativePath(solution, Path.Combine(lib, "Lib.csproj")).Replace('\\', '/');

        // Not in the workspace yet: refused.
        var (refused, refusedFailed) = await Build(relative);
        Assert.True(refusedFailed);
        Assert.Contains("nor a solution or project file in its folder or in a folder added to the workspace", refused);

        // Added: built in its own folder, as the solution's are.
        Assert.Null(await vm.AddWorkspaceFolderAsync(other));
        var (built, failed) = await Build(relative);
        Assert.False(failed, built);
        Assert.StartsWith("Build of Lib.csproj succeeded", built);

        // Its errors point at its files.
        File.WriteAllText(Path.Combine(lib, "Broken.cs"), "namespace Lib;\npublic static class Broken { public static int X() => \"text\"; }\n");
        var (broken, brokenFailed) = await Build(Path.Combine(lib, "Lib.csproj"));
        Assert.True(brokenFailed);
        Assert.Contains("Broken.cs(2,", broken);
        Assert.Contains("error CS0029", broken);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Claude_builds_one_project_of_a_folder_opened_as_it_is()
    {
        var folder = Directory.CreateTempSubdirectory("karvon-folder-").FullName;
        foreach (var name in new[] { "Lib", "Other" })
        {
            var project = Directory.CreateDirectory(Path.Combine(folder, name)).FullName;
            File.WriteAllText(Path.Combine(project, name + ".csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>\n");
            File.WriteAllText(Path.Combine(project, "Greeter.cs"), $"namespace {name};\npublic static class Greeter {{ public static string Hello() => \"hi\"; }}\n");
        }
        // The folder's own build would fail on it; the project asked for has nothing to do with it.
        File.WriteAllText(Path.Combine(folder, "Other", "Broken.cs"), "namespace Other;\npublic static class Broken { public static int X() => \"text\"; }\n");
        var (vm, window) = await OpenAsync(folder);
        Assert.True(vm.IsFolderWorkspace);
        var tools = ClaudeOf(vm).Claude.Tools!;

        Assert.StartsWith("Build of Lib.csproj succeeded in ", await ClaudeIdeToolsTests.Text(tools, "run_build", new { project = "Lib/Lib.csproj" }));
        Assert.StartsWith("Clean of Lib.csproj succeeded in ", await ClaudeIdeToolsTests.Text(tools, "run_build", new { project = "Lib/Lib.csproj", verb = "clean" }));
        var (broken, failed) = await ClaudeIdeToolsTests.Call(tools, "run_build", new { project = "Other/Other.csproj" });
        Assert.True(failed);
        Assert.Contains("Other/Broken.cs(2,", broken);
        Assert.Contains("error CS0029", broken);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Claude_runs_the_tests_of_a_folder_added_to_the_workspace()
    {
        var (folder, _) = FakeClaude.Workspace();
        // The sample solution, beside the folder open: its tests are a folder's added to the workspace.
        var sample = Path.GetDirectoryName(SolutionExplorerTests.CopySample())!;
        var (vm, window) = await OpenAsync(folder);
        var tools = ClaudeOf(vm).Claude.Tools!;
        async Task<string> Run(object input) =>
            (await tools.HandleAsync(ClaudeIdeToolsTests.Allowed(tools, "run_tests", input), CancellationToken.None))["result"]!["content"]![0]!["text"]!.GetValue<string>();

        Assert.Null(await vm.AddWorkspaceFolderAsync(sample));
        var tests = await Run(new { filter = "GreetingTests" });
        Assert.StartsWith("5 test(s): 3 passed, 1 failed, 1 skipped", tests);
        Assert.Contains("Tests.GreetingTests.Deliberately_failing: failed (", tests);
        Assert.Contains("GreetingTests.cs:", tests);
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_folder_added_to_the_workspace_is_reached_everywhere_and_stays_until_removed()
    {
        var (solution, log) = FakeClaude.Workspace();
        var other = Directory.CreateTempSubdirectory("karvon-other-").FullName;
        File.WriteAllText(Path.Combine(other, "notes.txt"), "the needle is here\n");
        Git(other, "init", "--initial-branch=main");
        var (vm, window) = await OpenAsync(solution);
        var claude = ClaudeOf(vm).Claude;

        // A session before: no other folder.
        claude.Prompt = "hello";
        await claude.SendCommand.ExecuteAsync(null);
        await WaitUntil(() => !claude.IsRunning && claude.Items.OfType<TextChatItem>().Any(), TimeSpan.FromSeconds(15));
        Assert.DoesNotContain("--add-dir", Argv(log));

        // Added: a root of Solution Explorer of its own, kept in .vs.
        Assert.Null(await vm.AddWorkspaceFolderAsync(other));
        Assert.Equal([solution, other], vm.WorkspaceRoots);
        var root = vm.ExplorerRoots[1];
        Assert.True(root.IsWorkspaceFolder);
        Assert.Equal(other, root.Path);
        var state = File.ReadAllText(Karvon.Services.SolutionState.FileFor(solution));
        Assert.Contains(Path.GetRelativePath(solution, other).Replace("\\", "\\\\"), state);

        // Its repository in Git Changes; its files found by Find in Files, by Claude's find_in_files and open_document.
        await WaitUntil(() => vm.GitRepositories.Any(r => r.Root == other), TimeSpan.FromSeconds(10));
        Assert.Contains(vm.GitRepositories, r => r.Root == other);
        await vm.FindInFilesAsync("needle");
        Assert.Contains(vm.FindResults, r => r.FilePath == Path.Combine(other, "notes.txt"));
        var tools = claude.Tools!;
        var found = await tools.HandleAsync(ClaudeIdeToolsTests.Allowed(tools, "find_in_files", new { query = "needle" }), CancellationToken.None);
        Assert.StartsWith(Path.GetRelativePath(solution, Path.Combine(other, "notes.txt")).Replace('\\', '/') + ":1:5:", found["result"]!["content"]![0]!["text"]!.GetValue<string>());
        var read = await tools.HandleAsync(ClaudeIdeToolsTests.Allowed(tools, "open_document", new { path = Path.Combine(other, "notes.txt") }), CancellationToken.None);
        Assert.Contains("the needle is here", read["result"]!["content"]![0]!["text"]!.GetValue<string>());

        // Claude Code gets it: the session went, and the next prompt starts it again with --add-dir.
        claude.Prompt = "hello again";
        await claude.SendCommand.ExecuteAsync(null);
        await WaitUntil(() => !claude.IsRunning && claude.Items.OfType<TextChatItem>().Count() >= 2, TimeSpan.FromSeconds(15));
        var argv = Argv(log);
        Assert.Equal(other, argv[argv.IndexOf("--add-dir") + 1]);

        // Not twice, not the solution's own, not what is no folder.
        Assert.EndsWith("is in the workspace already.", await vm.AddWorkspaceFolderAsync(other));
        Assert.EndsWith("is in the solution's folder already.", await vm.AddWorkspaceFolderAsync(Directory.CreateDirectory(Path.Combine(solution, "sub")).FullName));
        Assert.EndsWith("is not a folder.", await vm.AddWorkspaceFolderAsync(Path.Combine(other, "nowhere")));
        window.Close();

        // Opened again: it is there.
        var (again, againWindow) = await OpenAsync(solution);
        Assert.Equal([solution, other], again.WorkspaceRoots);
        Assert.True(again.ExplorerRoots[1].IsWorkspaceFolder);

        // Removed: gone, and opened again it stays gone.
        await again.RemoveWorkspaceFolderAsync(other);
        Assert.Equal([solution], again.WorkspaceRoots);
        Assert.Single(again.ExplorerRoots);
        Assert.DoesNotContain(again.GitRepositories, r => r.Root == other);
        againWindow.Close();
        var (third, thirdWindow) = await OpenAsync(solution);
        Assert.Equal([solution], third.WorkspaceRoots);
        thirdWindow.Close();
    }
}
