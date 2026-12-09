using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Karvon.Terminal;

namespace Karvon.ViewModels;

/// <summary>The integrated terminal tool window (View > Terminal, Ctrl+`): its shells, one shown at a time.</summary>
public partial class MainViewModel
{
    /// <summary>The shells (the Terminal window's +), numbered as their list shows them.</summary>
    public ObservableCollection<TerminalItem> Terminals { get; } = [];

    /// <summary>The shell shown, chosen in the Terminal window's list.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Terminal), nameof(ShownTerminal), nameof(TerminalTitle))]
    public partial TerminalItem? SelectedTerminal { get; set; }

    /// <summary>More than one shell: the Terminal window lists them, to choose the one shown.</summary>
    public bool HasManyTerminals => Terminals.Count > 1;

    /// <summary>The list in place of the title, while a shell (not a program's console) is shown.</summary>
    public bool ShowsTerminalList => HasManyTerminals && (ProgramConsole is null || IsShellShown);

    /// <summary>The shell chosen. The first is created on first use; a shell starts when it is first laid out.</summary>
    public TerminalSession Terminal
    {
        get
        {
            if (SelectedTerminal is null)
            {
                if (Terminals.Count > 0)
                    SelectedTerminal = Terminals[0];
                else
                    AddTerminal();
            }
            return SelectedTerminal!.Session;
        }
    }

    /// <summary>
    /// A program's own console, as Visual Studio's console window: a console app run (Ctrl+F5) or debugged (F5) in a
    /// terminal of its own, its output there and the keyboard its input. The Terminal window shows it instead of the
    /// shell while it is there (Switch goes to the shell and back); after the program exits, Enter closes it.
    /// </summary>
    public TerminalSession? ProgramConsole { get; private set; }

    public bool HasProgramConsole => ProgramConsole is not null;

    /// <summary>The shell shown while there is a program's console.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShownTerminal), nameof(TerminalTitle), nameof(ShowsTerminalList))]
    public partial bool IsShellShown { get; set; }

    /// <summary>What the Terminal window shows: the program's console, else the shell.</summary>
    public TerminalSession ShownTerminal => ProgramConsole is { } console && !IsShellShown ? console : Terminal;

    public string TerminalTitle => ShownTerminal.Title;

    TaskCompletionSource<int>? _consoleExited;

    /// <summary>A shell more, in <paramref name="folder"/> (else the solution's), and shown.</summary>
    TerminalItem AddTerminal(string? folder = null)
    {
        // A copy of a machine's folder: the shell is on the machine, in the folder.
        var remote = Remote;
        var terminal = remote is not null && remote.Terminal(folder ?? Solution!.Directory) is var (program, arguments)
            ? new TerminalSession(program, arguments)
            : new TerminalSession();
        if ((folder ?? Solution?.Directory) is { } start)
            terminal.WorkingDirectory = start;
        terminal.StateChanged += () => OnPropertyChanged(nameof(TerminalTitle));
        var item = new TerminalItem(terminal, remote?.Name);
        Terminals.Add(item);
        Renumber();
        SelectedTerminal = item;
        return item;
    }

    /// <summary>A shell closed, its process tree ended; the one beside it shown (none left: a new one, when one is asked for).</summary>
    async Task CloseTerminalAsync(TerminalItem item)
    {
        var at = Terminals.IndexOf(item);
        // The one shown next chosen before it goes: its list would choose none.
        if (SelectedTerminal == item)
            SelectedTerminal = Terminals.Count > 1 ? Terminals[at == Terminals.Count - 1 ? at - 1 : at + 1] : null;
        Terminals.Remove(item);
        Renumber();
        await item.Session.DisposeAsync();
    }

    void Renumber()
    {
        for (var i = 0; i < Terminals.Count; i++)
            Terminals[i].Number = i + 1;
        OnPropertyChanged(nameof(HasManyTerminals));
        OnPropertyChanged(nameof(ShowsTerminalList));
    }

    /// <summary>A shell chosen while a program's console is shown: the shell shown.</summary>
    partial void OnSelectedTerminalChanged(TerminalItem? value)
    {
        if (value is not null && ProgramConsole is not null)
            IsShellShown = true;
    }

    /// <summary>A program in a console of its own (the one there before closed): started, its exit to come.</summary>
    async Task<(TerminalSession Console, Task<int> Exited)> OpenProgramConsoleAsync(string name, string program, IReadOnlyList<string> arguments,
        string workingDirectory, IReadOnlyDictionary<string, string?> environment)
    {
        await CloseProgramConsoleAsync();
        var exited = _consoleExited = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var console = new TerminalSession(program, arguments)
        {
            Name = name,
            WorkingDirectory = workingDirectory,
            Variables = environment,
            RestartHint = L.T("Press Enter to close this console."),
            EnterAfterExit = () => _ = CloseProgramConsoleAsync(),
        };
        console.Exited += code => exited.TrySetResult(code);
        console.StateChanged += () => OnPropertyChanged(nameof(TerminalTitle));
        ProgramConsole = console;
        IsShellShown = false;
        OnPropertyChanged(nameof(ProgramConsole));
        OnPropertyChanged(nameof(HasProgramConsole));
        OnPropertyChanged(nameof(ShownTerminal));
        OnPropertyChanged(nameof(TerminalTitle));
        OnPropertyChanged(nameof(ShowsTerminalList));
        ShowToolWindow(ToolWindows.Terminal);
        await console.EnsureStartedAsync();
        if (console.ProcessId is null)
        {
            exited.TrySetResult(-1);
            throw new InvalidOperationException($"{Path.GetFileName(program)} could not start in its console.");
        }
        return (console, exited.Task);
    }

    /// <summary>The program's console closed (its program, if it runs, ended): the shell shown again.</summary>
    async Task CloseProgramConsoleAsync()
    {
        if (ProgramConsole is not { } console)
            return;
        ProgramConsole = null;
        IsShellShown = false;
        OnPropertyChanged(nameof(ProgramConsole));
        OnPropertyChanged(nameof(HasProgramConsole));
        OnPropertyChanged(nameof(ShownTerminal));
        OnPropertyChanged(nameof(TerminalTitle));
        OnPropertyChanged(nameof(ShowsTerminalList));
        _consoleExited?.TrySetResult(-1);
        await console.DisposeAsync();
    }

    /// <summary>The program's console ended (Stop): its process tree killed, its console kept with what it wrote.</summary>
    void KillProgramConsole()
    {
        if (ProgramConsole?.ProcessId is not { } pid)
            return;
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Gone already.
        }
    }

    /// <summary>The Terminal window from the program's console to the shell, and back.</summary>
    [RelayCommand]
    void SwitchTerminal() => IsShellShown = !IsShellShown;

    /// <summary>The workspace's machine is another than shells' (a remote folder opened or closed): theirs closed, a shell where it is now.</summary>
    async Task FollowRemoteTerminalAsync()
    {
        foreach (var item in Terminals.Where(t => t.Remote != Remote?.Name).ToList())
            await CloseTerminalAsync(item);
    }

    /// <summary>
    /// A solution opened: shells start in its folder from now on, and one started in another folder (before the solution
    /// opened, or for the one before) that waits at its prompt starts again there. One a program runs in (a server, a
    /// build) is left running where it is; one started in this folder is left too, wherever the user went in it.
    /// </summary>
    async Task FollowSolutionTerminalsAsync(string folder)
    {
        foreach (var item in Terminals.ToList())
        {
            var shell = item.Session;
            shell.WorkingDirectory = folder;
            if (shell.StartedIn is { } started && !SameFolder(started, folder) && shell.IsIdle)
                await shell.RestartAsync();
        }

        static bool SameFolder(string a, string b) => string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
    }

    [RelayCommand]
    async Task ShowTerminal()
    {
        await FollowRemoteTerminalAsync();
        ShowToolWindow(ToolWindows.Terminal);
        Dispatcher.UIThread.Post(() => ShownTerminal.Control.Focus(), DispatcherPriority.Loaded);
    }

    /// <summary>A shell more, in the solution folder, shown; those there run on.</summary>
    [RelayCommand]
    async Task NewTerminal()
    {
        await FollowRemoteTerminalAsync();
        AddTerminal();
        IsShellShown = true;
        await ShowTerminal();
    }

    /// <summary>The one shown ended: a program's console's program; a shell closed, the last one killed (Enter starts it again).</summary>
    [RelayCommand]
    async Task KillTerminal()
    {
        if (ProgramConsole is { } console && !IsShellShown)
            await console.KillAsync();
        else if (SelectedTerminal is { } shell)
        {
            if (Terminals.Count > 1)
            {
                await CloseTerminalAsync(shell);
                Dispatcher.UIThread.Post(() => ShownTerminal.Control.Focus(), DispatcherPriority.Loaded);
            }
            else
                await shell.Session.KillAsync();
        }
    }

    public async Task ShutdownTerminalAsync()
    {
        await CloseProgramConsoleAsync();
        foreach (var item in Terminals.ToList())
            await item.Session.DisposeAsync();
    }
}

/// <summary>One of the Terminal window's shells, as its list shows it: "2: user@host: ~/src/app".</summary>
public sealed partial class TerminalItem : ObservableObject
{
    public TerminalItem(TerminalSession session, string? remote)
    {
        Session = session;
        Remote = remote;
        session.StateChanged += () => OnPropertyChanged(nameof(Label));
    }

    public TerminalSession Session { get; }

    /// <summary>The machine its shell is on (null: here).</summary>
    public string? Remote { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Label))]
    public partial int Number { get; set; }

    public string Label => $"{Number}: {Session.Title}";
}
