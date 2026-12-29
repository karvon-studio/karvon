using System.Diagnostics;
using System.Text.Json;
using Avalonia.Headless.XUnit;
using Karvon.Claude;
using Karvon.Views;
using static Karvon.Tests.UiTests;

namespace Karvon.Tests;

/// <summary>The searches over a folder's files end, whatever is in it: a named pipe left by a test run is not opened.</summary>
public class WorkspaceSearchTests
{
    /// <summary>A folder with a text file and a named pipe no one writes to (opening it would wait for a writer, forever).</summary>
    static string FolderWithPipe()
    {
        var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "karvon-pipe-" + Guid.NewGuid().ToString("N"))).FullName;
        File.WriteAllText(Path.Combine(dir, "notes.txt"), "the needle is here\n");
        Directory.CreateDirectory(Path.Combine(dir, "build"));
        using var mkfifo = Process.Start(new ProcessStartInfo("mkfifo", [Path.Combine(dir, "build", "port.in")]) { UseShellExecute = false })!;
        mkfifo.WaitForExit();
        Assert.Equal(0, mkfifo.ExitCode);
        return dir;
    }

    [AvaloniaFact]
    public async Task Find_in_files_shows_what_is_around_a_match_in_a_long_line()
    {
        var dir = Directory.CreateTempSubdirectory("karvon-long-").FullName;
        // A log or a bundled script: a line of a megabyte is not what was asked for.
        File.WriteAllText(Path.Combine(dir, "bundle.js"), new string('a', 400_000) + " before needle after " + new string('b', 400_000) + "\n  short needle  \n");
        var vm = NewViewModel();
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 800 };
        window.Show();
        await vm.OpenSolutionAsync(dir);
        var found = (await ClaudeIdeToolsTests.Text(ClaudeOf(vm).Claude.Tools!, "find_in_files", new { query = "needle" })).Split('\n');
        Assert.Equal(2, found.Length);
        Assert.Matches(@"^bundle\.js:1:400009: …a+ before needle after b+…$", found[0]);
        Assert.InRange(found[0].Length, 200, 400);
        Assert.Equal("bundle.js:2:9: short needle", found[1]);
        window.Close();
        await TestTools.DeleteFolderAsync(dir);
    }

    [AvaloniaFact]
    public async Task Find_in_files_ends_in_a_folder_with_a_named_pipe()
    {
        if (OperatingSystem.IsWindows())
            return;
        var dir = FolderWithPipe();
        var vm = NewViewModel();
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 800 };
        window.Show();
        await vm.OpenSolutionAsync(dir);
        var tools = ClaudeOf(vm).Claude.Tools!;

        // Claude's find_in_files.
        var call = Task.Run(() => tools.HandleAsync(ClaudeIdeToolsTests.Allowed(tools, "find_in_files", new { query = "needle" }), CancellationToken.None));
        Assert.True(await Task.WhenAny(call, Task.Delay(TimeSpan.FromSeconds(20))) == call, "find_in_files waits on the named pipe");
        Assert.StartsWith("notes.txt:1:5: the needle is here", (await call)["result"]!["content"]![0]!["text"]!.GetValue<string>());

        // Find in Files (Ctrl+Shift+F).
        var find = vm.FindInFilesAsync("needle");
        Assert.True(await Task.WhenAny(find, Task.Delay(TimeSpan.FromSeconds(20))) == find, "Find in Files waits on the named pipe");
        Assert.Single(vm.FindResults);

        // The other agents' Grep.
        var grep = Task.Run(() => ModelTools.RunAsync("Grep", JsonSerializer.SerializeToElement(new { pattern = "needle" }), dir, CancellationToken.None));
        Assert.True(await Task.WhenAny(grep, Task.Delay(TimeSpan.FromSeconds(20))) == grep, "Grep waits on the named pipe");
        Assert.Contains("notes.txt:1:", (await grep).Output);
        window.Close();
    }
}
