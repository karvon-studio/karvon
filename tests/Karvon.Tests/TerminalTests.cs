using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Karvon.Terminal;
using Karvon.Views;
using static Karvon.Tests.UiTests;

namespace Karvon.Tests;

/// <summary>The terminal on its pseudo-terminal.</summary>
public class TerminalTests
{
    [AvaloniaFact]
    public async Task Shells_run_side_by_side_and_an_idle_one_follows_the_solution_to_its_folder()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS(), "A POSIX shell's processes.");
        var first = Directory.CreateTempSubdirectory("karvon-term-a-").FullName;
        var second = Directory.CreateTempSubdirectory("karvon-term-b-").FullName;
        var vm = NewViewModel();
        var window = new MainWindow { DataContext = vm, Width = 1400, Height = 900 };
        window.Show();
        try
        {
            await vm.OpenSolutionAsync(first);
            await vm.ShowTerminalCommand.ExecuteAsync(null);
            var idle = vm.Terminal;
            await WaitUntil(() => idle.IsAlive, TimeSpan.FromSeconds(15));
            Assert.Equal(first, idle.StartedIn);
            var list = window.FindControl<ComboBox>("TerminalList")!;
            Assert.False(list.IsVisible);

            // +: a second shell beside the first, shown; the first runs on, and the list shows both.
            await vm.NewTerminalCommand.ExecuteAsync(null);
            var busy = vm.Terminal;
            Assert.NotSame(idle, busy);
            Assert.Same(busy, vm.ShownTerminal);
            await WaitUntil(() => busy.IsAlive && busy.Control.IsFocused, TimeSpan.FromSeconds(15));
            Assert.True(idle.IsAlive);
            Assert.True(list.IsVisible);
            Assert.Equal(["1: ", "2: "], vm.Terminals.Select(t => t.Label[..3]));
            Assert.Equal(first, busy.StartedIn);

            // A program runs in the second.
            window.KeyTextInput("sleep 300");
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
            await WaitUntil(() => !busy.IsIdle, TimeSpan.FromSeconds(10));
            Assert.False(busy.IsIdle);
            var pid = busy.ProcessId;

            // The first chosen in the list: it is shown.
            list.SelectedIndex = 0;
            Assert.Same(idle, vm.ShownTerminal);
            Assert.True(idle.IsIdle);

            // Another solution: the idle shell starts again in its folder; the busy one runs on where it was.
            await vm.OpenSolutionAsync(second);
            await WaitUntil(() => idle.IsAlive && idle.StartedIn == second, TimeSpan.FromSeconds(15));
            Assert.Equal(second, idle.StartedIn);
            Assert.Equal((first, pid, true), (busy.StartedIn, busy.ProcessId, busy.IsAlive));

            // The bin on the second: it closes, its program ended; the first is shown, alone, and the list goes.
            list.SelectedIndex = 1;
            Assert.Same(busy, vm.ShownTerminal);
            await vm.KillTerminalCommand.ExecuteAsync(null);
            await WaitUntil(() => !busy.IsAlive, TimeSpan.FromSeconds(10));
            Assert.False(busy.IsAlive);
            Assert.Same(idle, Assert.Single(vm.Terminals).Session);
            Assert.Same(idle, vm.ShownTerminal);
            Assert.Equal("1: ", vm.Terminals[0].Label[..3]);
            Assert.False(list.IsVisible);
            Assert.True(idle.IsAlive);
        }
        finally
        {
            await vm.ShutdownTerminalAsync();
            await vm.CloseSolutionCoreAsync();
            window.Close();
            Directory.Delete(first, recursive: true);
            Directory.Delete(second, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task A_program_that_writes_faster_than_the_terminal_shows_waits_for_it()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS(), "A POSIX shell's flood.");
        // 4.4 MB of lines, then the last one.
        await using var terminal = new TerminalSession("/bin/sh", ["-c", "yes 0123456789 | head -n 400000; echo the-end"]);
        await terminal.EnsureStartedAsync();
        using var program = Process.GetProcessById(terminal.ProcessId!.Value);

        // The UI thread busy: what the terminal has not shown stays a backlog, and the program waits on its writes.
        Thread.Sleep(TimeSpan.FromSeconds(3));
        Assert.InRange(terminal.Control.QueuedBytes, 0, TerminalPty.Backlog + 16384);
        Assert.False(program.HasExited, "the program wrote all of it while the terminal showed none");

        await WaitUntil(() => terminal.ReadText().Contains("the-end", StringComparison.Ordinal), TimeSpan.FromSeconds(60));
        Assert.Contains("the-end", terminal.ReadText());
    }

    [AvaloniaFact]
    public async Task That_the_program_exited_shows_after_all_it_wrote()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS(), "A POSIX shell's output.");
        // A backlog's worth and a little more: the rest fits in the pty, and the program exits while the terminal is behind.
        await using var terminal = new TerminalSession("/bin/sh", ["-c", "yes 0123456789 | head -n 23000; echo the-end"]);
        var exited = new TaskCompletionSource<int>();
        terminal.Exited += code => exited.TrySetResult(code);
        await terminal.EnsureStartedAsync();
        using var program = Process.GetProcessById(terminal.ProcessId!.Value);
        Thread.Sleep(TimeSpan.FromSeconds(3));
        Assert.True(program.HasExited);

        await WaitUntil(() => exited.Task.IsCompleted && terminal.ReadText().Contains("[Process exited", StringComparison.Ordinal), TimeSpan.FromSeconds(30));
        Assert.Equal(0, await exited.Task.WaitAsync(TimeSpan.FromSeconds(1)));
        var text = terminal.ReadText();
        Assert.Contains("the-end", text);
        Assert.True(text.IndexOf("the-end", StringComparison.Ordinal) < text.IndexOf("[Process exited", StringComparison.Ordinal), text[^1000..]);
    }
}
