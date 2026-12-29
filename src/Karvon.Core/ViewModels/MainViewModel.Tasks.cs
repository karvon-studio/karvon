using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text.Json;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Karvon.Build;
using Karvon.Lsp;
using Karvon.Modules;
using Karvon.Workspace;

namespace Karvon.ViewModels;

/// <summary>
/// The open folder's tasks: the modules' (its package.json scripts...) and its .vscode/tasks.json's; and its launch.json's
/// configurations. In a folder opened as it is, Build runs its build task, Run All Tests its test task, and F5 and Ctrl+F5
/// what is chosen on the toolbar (a launch configuration or a run task); Build > Run Task runs any task, in a solution too
/// (whose own build, run and tests are .NET's).
/// </summary>
public partial class MainViewModel
{
    /// <summary>The tasks of no kind and the background ones running now (a watch, a dev server), by name.</summary>
    readonly Dictionary<string, ProcessRunner> _otherTasks = new(StringComparer.Ordinal);

    OutputChannel? _tasksOutput;
    OutputChannel? _testsOutput;

    /// <summary>The run tasks started with the startup project (a frontend's dev server), by name: they stop with it.</summary>
    readonly HashSet<string> _startedWithSolution = new(StringComparer.Ordinal);

    /// <summary>The last test task run: its name and exit code (for Claude's run_tests).</summary>
    (string Task, int ExitCode)? _lastTestTask;

    public ObservableCollection<WorkspaceTask> WorkspaceTasks { get; } = [];

    /// <summary>A folder's launch configurations, then its run tasks: the toolbar's choice in place of a startup project.</summary>
    public ObservableCollection<StartupItem> StartupItems { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartWithoutDebuggingCommand), nameof(StartDebuggingCommand))]
    public partial StartupItem? StartupItem { get; set; }

    /// <summary>A folder opened as it is: its tasks build, run and test it (a solution or a project has .NET's).</summary>
    public bool IsFolderWorkspace => Solution is { IsFolder: true };

    /// <summary>The task Build runs in a folder: its default build task, else its first.</summary>
    public WorkspaceTask? BuildTask => DefaultOf(WorkspaceTaskKind.Build);

    /// <summary>The task Run All Tests runs in a folder.</summary>
    public WorkspaceTask? TestTask => DefaultOf(WorkspaceTaskKind.Test);

    WorkspaceTask? DefaultOf(WorkspaceTaskKind kind) =>
        WorkspaceTasks.Where(t => t.Kind == kind && !t.IsBackground).OrderByDescending(t => t.IsDefault).FirstOrDefault();

    /// <summary>Output (Tasks): the tasks of no kind and the background ones.</summary>
    public OutputChannel TasksOutput => _tasksOutput ??= ((IWorkbench)this).Output("Tasks");

    /// <summary>Output (Tests): a folder's test task.</summary>
    public OutputChannel TestsOutput => _testsOutput ??= ((IWorkbench)this).Output("Tests");

    public bool IsTaskRunning(WorkspaceTask task) => _otherTasks.ContainsKey(task.Name);

    partial void OnSolutionChanged(SolutionInfo? value) => OnPropertyChanged(nameof(IsFolderWorkspace));

    partial void OnStartupItemChanged(StartupItem? value)
    {
        if (Solution is not null && value is not null && !_restoringState)
        {
            _state.StartupTask = value.Name;
            SaveSession();
        }
    }

    /// <summary>The tasks and launch configurations read again (the folder opened, a file they come from saved); the startup item kept by its name.</summary>
    void RefreshWorkspaceTasks(string? startup = null)
    {
        startup ??= StartupItem?.Name;
        var tasks = new List<WorkspaceTask>();
        var launches = new List<DebugLaunch>();
        IReadOnlyList<VsCodeLaunch.Compound> compounds = [];
        if (Solution is { } solution)
        {
            if (IsFolderWorkspace)
            {
                try
                {
                    launches.AddRange(VsCodeLaunch.Read(solution.Directory));
                    compounds = VsCodeLaunch.ReadCompounds(solution.Directory, launches);
                }
                catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
                {
                    TasksOutput.Append($"{VsCodeLaunch.FileOf(solution.Directory)} could not be read: {ex.Message}");
                }
            }
            // tasks.json's first: one the user wrote wins over a module's of the same name.
            try
            {
                tasks.AddRange(VsCodeTasks.Read(solution.Directory));
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                TasksOutput.Append($"{VsCodeTasks.FileOf(solution.Directory)} could not be read: {ex.Message}");
            }
            foreach (var module in Modules)
            {
                try
                {
                    tasks.AddRange(module.WorkspaceTasks(solution.Directory).Where(t => tasks.All(known => known.Name != t.Name)));
                }
                catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
                {
                    TasksOutput.Append($"{module.Name} could not read the tasks: {ex.Message}");
                }
            }
            // The scripts of the projects beside it that are outside its folder (in the repository's root), where they run.
            var beside = solution.Root.Children.Select(n => n.WorkspaceProject).OfType<WorkspaceProject>()
                .Where(p => !Services.FilePaths.IsSameOrUnder(p.Directory, solution.Directory)).ToList();
            if (beside.Count > 0)
                foreach (var root in ProjectSearchRoots(solution).Skip(1))
                    foreach (var module in Modules)
                    {
                        try
                        {
                            tasks.AddRange(module.WorkspaceTasks(root).Where(t => beside.Any(p => Services.FilePaths.IsSameOrUnder(t.WorkingDirectory, p.Directory))
                                && tasks.All(known => known.Name != t.Name)));
                        }
                        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
                        {
                            TasksOutput.Append($"{module.Name} could not read the tasks: {ex.Message}");
                        }
                    }
        }
        WorkspaceTasks.Clear();
        StartupItems.Clear();
        foreach (var launch in launches)
            StartupItems.Add(StartupItem.Of(launch));
        foreach (var compound in compounds)
            StartupItems.Add(StartupItem.Of(compound));
        foreach (var task in tasks)
        {
            WorkspaceTasks.Add(task);
            if (IsFolderWorkspace && task.Kind == WorkspaceTaskKind.Run && StartupItems.All(i => i.Name != task.Name))
                StartupItems.Add(StartupItem.Of(task));
        }
        StartupItem = StartupItems.FirstOrDefault(i => i.Name == startup) ?? StartupItems.FirstOrDefault(i => i.Debug?.Source == VsCodeLaunch.Source)
            ?? StartupItems.FirstOrDefault(i => i.Task?.IsDefault == true) ?? StartupItems.FirstOrDefault();
        OnPropertyChanged(nameof(BuildTask));
        OnPropertyChanged(nameof(TestTask));
        BuildSolutionCommand.NotifyCanExecuteChanged();
        RebuildSolutionCommand.NotifyCanExecuteChanged();
        RefreshTestFrameworks();
        RunAllTestsCommand.NotifyCanExecuteChanged();
        AnalyzeCodeCoverageCommand.NotifyCanExecuteChanged();
        DebugAllTestsCommand.NotifyCanExecuteChanged();
        RunFailedTestsCommand.NotifyCanExecuteChanged();
        RunSelectedTestsCommand.NotifyCanExecuteChanged();
        RepeatLastTestRunCommand.NotifyCanExecuteChanged();
        RefreshTestsCommand.NotifyCanExecuteChanged();
        DebugSelectedTestsCommand.NotifyCanExecuteChanged();
        StartWithoutDebuggingCommand.NotifyCanExecuteChanged();
        StartDebuggingCommand.NotifyCanExecuteChanged();
    }

    /// <summary>A file was saved: one the tasks come from (tasks.json, launch.json, a module's package.json) reads them again.</summary>
    void OnWorkspaceFileSaved(string path)
    {
        var name = Path.GetFileName(path);
        if (Solution is not null && (path == VsCodeTasks.FileOf(Solution.Directory) || path == VsCodeLaunch.FileOf(Solution.Directory)
            || Modules.Any(m => m.WorkspaceTaskFiles.Contains(name))))
            RefreshWorkspaceTasks();
        RestartOnSave(path);
    }

    /// <summary>The workspace closes: what its tasks started stops.</summary>
    void StopWorkspaceTasks()
    {
        foreach (var runner in _otherTasks.Values)
            runner.Kill();
        _otherTasks.Clear();
        WorkspaceTasks.Clear();
        StartupItems.Clear();
        StartupItem = null;
    }

    /// <summary>
    /// Build > Run Task: a build task builds, a run task runs as the program, a test task tests; one of no kind or a
    /// background one runs in Output (Tasks) beside the rest, and run again while it runs, it stops.
    /// </summary>
    [RelayCommand]
    async Task RunTask(WorkspaceTask? task)
    {
        switch (task)
        {
            case null:
                return;
            case { Kind: WorkspaceTaskKind.Build, IsBackground: false }:
                await RunBuildTaskAsync(task);
                return;
            case { Kind: WorkspaceTaskKind.Run, IsBackground: false } when !IsRunning:
                if (StartupItems.FirstOrDefault(i => i.Task == task) is { } item)
                    StartupItem = item;
                StartedRun(() => RunTask(task));
                await RunProgramTaskAsync(task);
                return;
            case { Kind: WorkspaceTaskKind.Test, IsBackground: false }:
                await RunTestTaskAsync(task);
                return;
            default:
                await RunOtherTaskAsync(task);
                return;
        }
    }

    /// <summary>The modules' projects beside the solution's (a frontend's package.json folder), as Solution Explorer shows them.</summary>
    public IEnumerable<WorkspaceProject> WorkspaceProjects =>
        ExplorerRoots.FirstOrDefault()?.Children.Select(n => n.WorkspaceProject).OfType<WorkspaceProject>() ?? [];

    /// <summary>Whether a project beside the solution's starts with its startup project (Start with the Solution).</summary>
    public bool StartsWithSolution(WorkspaceProject project) => _state.StartWith.Contains(project.Directory);

    /// <summary>Solution Explorer's Start with the Solution, on a project beside the solution's: on, or off again.</summary>
    [RelayCommand]
    void ToggleStartWithSolution(WorkspaceProject? project)
    {
        if (project is null || Solution is null)
            return;
        if (!_state.StartWith.Remove(project.Directory))
            _state.StartWith.Add(project.Directory);
        SaveSession();
    }

    /// <summary>What a project beside the solution's runs: its run task (its dev or start script).</summary>
    public WorkspaceTask? RunTaskOf(WorkspaceProject project) => WorkspaceTasks
        .Where(t => t.Kind == WorkspaceTaskKind.Run && !t.IsBackground && t.WorkingDirectory == project.Directory)
        .OrderByDescending(t => t.IsDefault)
        .FirstOrDefault();

    /// <summary>
    /// F5 or Ctrl+F5 starts the startup project: the projects that start with it run beside it, in Output (Tasks), each
    /// by its run task, until it ends.
    /// </summary>
    internal void StartWithSolution(bool debugging = false)
    {
        foreach (var project in WorkspaceProjects.Where(StartsWithSolution).ToList())
        {
            if (RunTaskOf(project) is not { } task)
            {
                TasksOutput.Append($"{project.Name} starts with the solution, but it has no run task (a dev or start script).");
                continue;
            }
            // Under the debugger, one its module debugs starts under its own, beside the startup project's (DebugWithSolutionAsync).
            if (IsTaskRunning(task) || debugging && task.Debug is not null)
                continue;
            _startedWithSolution.Add(task.Name);
            DebugOutput.Append($"{project.Name} starts with the solution: {task.Name}, in Output (Tasks).");
            _ = RunOtherTaskAsync(task, show: false);
        }
    }

    /// <summary>The startup project ended: what started with it stops.</summary>
    internal void StopStartedWithSolution()
    {
        foreach (var name in _startedWithSolution)
            if (_otherTasks.Remove(name, out var runner))
                runner.Kill();
        _startedWithSolution.Clear();
    }

    /// <summary>The PATH of the tasks: the modules' tool folders (Node.js's bin...) before Karvon's own.</summary>
    string TaskPath() =>
        string.Join(Path.PathSeparator, Modules.SelectMany(m => m.ToolDirectories).Distinct().Append(Environment.GetEnvironmentVariable("PATH") ?? ""));

    /// <summary>Starts a task (the variables of the editor's file put in, its program found in the tasks' PATH).</summary>
    /// <summary>
    /// The workspace's machine, when the workspace is a copy of a folder there (Servers > a machine > Files > Open in
    /// Karvon): its tasks, builds and terminal run there.
    /// </summary>
    public RemoteWorkspace? Remote => Solution is { } solution ? Modules.Select(m => m.RemoteWorkspaceOf(solution.Directory)).FirstOrDefault(r => r is not null) : null;

    /// <summary>A task started: on the workspace's machine when it has one, what changed here sent there first.</summary>
    async Task<ProcessRunner> StartTaskAsync(WorkspaceTask task, Action<string> output)
    {
        if (Remote is { } remote)
            await remote.FlushAsync();
        return StartTask(task, output);
    }

    ProcessRunner StartTask(WorkspaceTask task, Action<string> output)
    {
        var (prepared, program, environment) = PrepareTask(task);
        return ProcessRunner.Start(program, prepared.Arguments, prepared.WorkingDirectory, output, environment);
    }

    /// <summary>A task as it runs: its variables put in, on the workspace's machine, its program found on the tasks' PATH.</summary>
    (WorkspaceTask Task, string Program, Dictionary<string, string> Environment) PrepareTask(WorkspaceTask task)
    {
        task = TaskVariables.ForFile(task, Solution?.Directory ?? task.WorkingDirectory, ActiveEditor?.FilePath);
        if (Remote is { } remote)
            task = remote.Run(task);
        var path = task.Environment?.GetValueOrDefault("PATH") ?? TaskPath();
        var program = TaskVariables.Find(task.Program, path, task.WorkingDirectory)
            ?? throw new InvalidOperationException($"'{task.Program}' was not found on the PATH.");
        var environment = new Dictionary<string, string>(task.Environment ?? new Dictionary<string, string>(), StringComparer.Ordinal) { ["PATH"] = path };
        // The agent is a file of this machine's: not for a run on another one.
        if (Settings.HotReload && Remote is null && task.HotReloadEnvironment is { } hotReload)
            foreach (var (name, value) in hotReload)
                environment[name] = value;
        return (task, program, environment);
    }

    /// <summary>A console program's run in its own console (the Terminal window's), until it exits.</summary>
    async Task RunInConsoleAsync(WorkspaceTask task, bool withSolution)
    {
        if (Remote is { } remote)
            await remote.FlushAsync();
        Task<int> exited;
        try
        {
            var (prepared, program, environment) = PrepareTask(task);
            (_, exited) = await OpenProgramConsoleAsync(task.Name, program, prepared.Arguments, prepared.WorkingDirectory,
                environment.ToDictionary(v => v.Key, v => (string?)v.Value));
        }
        catch (Exception ex) when (IsStartFailure(ex))
        {
            DebugOutput.Append($"{task.Name} could not start: {ex.Message}");
            SetStatus(L.F("{0} could not start: {1}", task.Name, ex.Message));
            return;
        }
        DebugOutput.Append($"{task.Name} runs in its console (the Terminal window).");
        if (withSolution)
            StartWithSolution();
        IsRunning = true;
        SetStatus(L.F("Running {0}", task.Name), StatusKind.Running);
        var exit = await exited;
        DebugOutput.Append($"The program '{task.Name}' has exited with code {exit} (0x{exit:x}).");
        _lastExitCode = exit;
        if (withSolution)
            StopStartedWithSolution();
        IsRunning = false;
        SetStatus("Ready", Solution is null ? StatusKind.NoSolution : StatusKind.Ready);
        RunEnded(task.Name, exit);
    }

    /// <summary>A path a command printed, as the workspace's copy has it when it ran on the workspace's machine.</summary>
    string LocalPathOf(string path) => Remote is { } remote ? remote.LocalPath(path) : path;

    static bool IsStartFailure(Exception ex) => ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException;

    /// <summary>
    /// The answers to the ${input:id} in some texts, asked once each as VS Code asks them (a text, or one of its options);
    /// null when one was cancelled, is not defined, or is of a type Karvon does not ask, why in <paramref name="output"/>.
    /// </summary>
    async Task<IReadOnlyDictionary<string, string>?> AskInputsAsync(IEnumerable<string> texts, IReadOnlyDictionary<string, TaskInput> inputs, Action<string> output)
    {
        var answers = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var id in TaskInputs.AskedIn(texts))
        {
            if (!inputs.TryGetValue(id, out var input))
            {
                output($"${{input:{id}}} is not an input of the folder's tasks.json or launch.json.");
                return null;
            }
            var label = input.Description ?? input.Id;
            var answer = input.Type switch
            {
                "promptString" => Dialogs is null ? null : await Dialogs.PromptAsync(input.Id, label, input.Default ?? "", input.Password),
                "pickString" when input.Options.Count > 0 => Dialogs is null ? null : await Dialogs.PickAsync(input.Id, label, input.Options, input.Default),
                "command" when input.Command == "shellCommand.execute" => await ShellCommandInputAsync(input, label, output),
                _ => null,
            };
            if (answer is null)
            {
                output(input.Type is "promptString" or "pickString" || input.Command == "shellCommand.execute"
                    ? $"${{input:{id}}} was not answered, so it does not start."
                    : $"${{input:{id}}} is the command {input.Command ?? "(none)"} of a VS Code extension, which Karvon does not run (it runs shellCommand.execute's).");
                return null;
            }
            answers[id] = answer;
        }
        return answers;
    }

    /// <summary>
    /// A "command" input of the Tasks Shell Input extension's (shellCommand.execute): its shell command run (in its cwd,
    /// with its env), and one of the lines it writes, picked (the first, or the only one, when the input says so); a
    /// line's value is its first field when it has a fieldSeparator.
    /// </summary>
    async Task<string?> ShellCommandInputAsync(TaskInput input, string label, Action<string> output)
    {
        if (input.Args is not { } args || args["command"]?.GetValue<string>() is not { Length: > 0 } command)
        {
            output($"${{input:{input.Id}}} has no command to run (its args' \"command\").");
            return null;
        }
        var workspace = Solution?.Directory ?? Environment.CurrentDirectory;
        string Expand(string text) => TaskVariables.Expand(text, workspace, ActiveEditor?.FilePath);
        var cwd = args["cwd"]?.GetValue<string>() is { Length: > 0 } dir ? Expand(dir) : workspace;
        var environment = new Dictionary<string, string>(StringComparer.Ordinal) { ["PATH"] = TaskPath() };
        if (args["env"] is System.Text.Json.Nodes.JsonObject env)
            foreach (var (name, value) in env)
                if (value?.GetValue<string>() is { } text)
                    environment[name] = Expand(text);
        var lines = new List<string>();
        try
        {
            using var runner = OperatingSystem.IsWindows()
                ? ProcessRunner.Start("cmd.exe", ["/c", Expand(command)], cwd, lines.Add, environment)
                : ProcessRunner.Start("/bin/sh", ["-c", Expand(command)], cwd, lines.Add, environment);
            if (await runner.WaitAsync(CancellationToken.None) != 0)
            {
                output($"${{input:{input.Id}}}: {Expand(command)} failed: {lines.LastOrDefault()}");
                return null;
            }
        }
        catch (Exception ex) when (IsStartFailure(ex))
        {
            output($"${{input:{input.Id}}}: {Expand(command)} could not start: {ex.Message}");
            return null;
        }
        var separator = args["fieldSeparator"]?.GetValue<string>();
        var values = lines.Where(l => l.Trim().Length > 0).Select(l => separator is { Length: > 0 } ? l.Split(separator)[0] : l).Distinct().ToList();
        bool Flag(string name) => args[name] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<bool>(out var on) && on;
        if (values.Count == 0)
        {
            output($"${{input:{input.Id}}}: {Expand(command)} wrote nothing to choose from.");
            return null;
        }
        if (Flag("useFirstResult") || Flag("useSingleResult") && values.Count == 1)
            return values[0];
        return Dialogs is null ? null : await Dialogs.PickAsync(input.Id, args["description"]?.GetValue<string>() ?? label, values, values[0]);
    }

    /// <summary>A task as it runs: its inputs asked (null when one was not answered).</summary>
    async Task<WorkspaceTask?> AnswerInputsAsync(WorkspaceTask task, Action<string> output) =>
        await AskInputsAsync(TaskInputs.TextsOf(task), task.Inputs, output) is { } answers ? TaskInputs.Put(task, answers) : null;

    /// <summary>
    /// A task's dependsOn, first: each in Output (Tasks), together or one after another (dependsOrder "sequence"), their
    /// own dependencies before them; a background one is started and not waited for (a watch). Whether all succeeded; why
    /// not goes to <paramref name="output"/>.
    /// </summary>
    async Task<bool> RunDependenciesAsync(WorkspaceTask task, Action<string> output, ImmutableStack<string>? chain = null, bool building = false)
    {
        if (task.DependsOn.Count == 0)
            return true;
        chain = (chain ?? ImmutableStack<string>.Empty).Push(task.Name);
        async Task<bool> RunOne(string name)
        {
            if (chain.Contains(name))
            {
                output($"The task '{task.Name}' depends on '{name}', which depends on it: neither runs.");
                return false;
            }
            if (WorkspaceTasks.FirstOrDefault(t => t.Name == name) is not { } dependency)
            {
                output($"The task '{task.Name}' depends on '{name}', which is not a task of the folder.");
                return false;
            }
            if (!await RunDependenciesAsync(dependency, output, chain, building))
                return false;
            if (dependency.IsCompound)
                return true;
            if (dependency.IsBackground)
            {
                if (!IsTaskRunning(dependency))
                    _ = RunOtherTaskAsync(dependency, show: false, withDependencies: false);
                return true;
            }
            if (await RunOtherTaskAsync(dependency, show: false, withDependencies: false, building ? ProblemsOf(dependency) : null) is 0)
                return true;
            output($"'{name}', which '{task.Name}' depends on, did not succeed, so '{task.Name}' does not run.");
            return false;
        }
        if (task.DependsInSequence)
        {
            foreach (var name in task.DependsOn)
                if (!await RunOne(name))
                    return false;
            return true;
        }
        return (await Task.WhenAll(task.DependsOn.Select(RunOne))).All(ok => ok);
    }

    /// <summary>
    /// What reads a building task's lines into the Error List. tsc writes file(line,col): error CODE: message, as MSBuild
    /// does, relative to where it ran (a module's task may read its own form). npm first echoes the script's command
    /// ("> tsc -p ."), which is no error even when it reads like one.
    /// </summary>
    Action<string> ProblemsOf(WorkspaceTask task)
    {
        var problems = task.ProblemReader?.Invoke() ?? task.Problems ?? BuildOutputParser.Parse;
        return line =>
        {
            if (!line.StartsWith("> ", StringComparison.Ordinal) && problems(line) is { } d)
                Dispatcher.UIThread.Post(() => AddBuildError(d with { File = d.File is null ? null : LocalPathOf(Path.GetFullPath(d.File, task.WorkingDirectory)) }));
        };
    }

    /// <summary>A folder's Build: its build task, the Output window and the Error List fed as by a .NET build.</summary>
    async Task<bool> RunBuildTaskAsync(WorkspaceTask task)
    {
        if (IsBuilding)
            return false;
        SaveAll();
        if (await AnswerInputsAsync(task, BuildOutput.Append) is not { } answered)
            return false;
        task = answered;
        var sw = Stopwatch.StartNew();
        // The tasks it depends on are the build too (a folder's projects, one after another): their time, and their errors.
        ClearBuildErrors();
        RefreshErrorList();
        var ready = await RunDependenciesAsync(task, BuildOutput.Append, building: true);
        if (!ready || task.IsCompound)
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            return ReportBuild("Build", task.Name, ready, sw.Elapsed, null);
        }
        IsBuilding = true;
        SelectedOutput = BuildOutput;
        ShowToolWindow(ToolWindows.Output);
        BuildOutput.Clear();
        SetStatus("Build started...", StatusKind.Busy);
        BuildOutput.Append($"Build started at {DateTime.Now:HH:mm}: {task.Name}");
        BuildOutput.Append("> " + task.CommandLine);
        var cts = _buildCts = new CancellationTokenSource();
        int exitCode;
        try
        {
            var problems = ProblemsOf(task);
            using var runner = await StartTaskAsync(task, line =>
            {
                BuildOutput.Append(line);
                problems(line);
            });
            exitCode = await runner.WaitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            BuildOutput.Append("Build was canceled.");
            exitCode = -1;
        }
        catch (Exception ex) when (IsStartFailure(ex))
        {
            BuildOutput.Append($"{task.Name} could not start: {ex.Message}");
            exitCode = -1;
        }
        finally
        {
            IsBuilding = false;
        }
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        return ReportBuild("Build", task.Name, exitCode == 0, sw.Elapsed, null);
    }

    /// <summary>
    /// A folder's Start Without Debugging: the run task as the program, its output in Output (Debug) until it ends or Stop
    /// (a note first, when there is one to say).
    /// </summary>
    async Task RunProgramTaskAsync(WorkspaceTask task, string? note = null, bool withSolution = false)
    {
        if (IsRunning || IsBuilding || Mode != DebugMode.Design)
            return;
        SaveAll();
        DebugOutput.Clear();
        SelectedOutput = DebugOutput;
        ShowToolWindow(ToolWindows.Output);
        if (note is not null)
            DebugOutput.Append(note);
        if (await AnswerInputsAsync(task, DebugOutput.Append) is not { } answered)
            return;
        task = answered;
        if (!await RunDependenciesAsync(task, DebugOutput.Append) || task.IsCompound)
            return;
        DebugOutput.Append("> " + task.CommandLine);
        _lastExitCode = null;
        if (task.RunsInConsole)
        {
            await RunInConsoleAsync(task, withSolution);
            return;
        }
        // A run that opens the browser once it listens (a web project's launch profile).
        var ready = task.ServerReadyAction is { } action ? Debugging.ServerReadyAction.From(action, DebugOutput.Append) : null;
        var read = task.OutputReader?.Invoke();
        ProcessRunner? runner = null;
        // The program's exit code, when the command that ran it goes on after it (dotnet watch waits for changes).
        int? ended = null;
        try
        {
            void End(int code)
            {
                ended = code;
                (runner ?? _runProcess)?.Kill();
            }
            runner = await StartTaskAsync(task, line =>
            {
                List<RunNews> agent = [];
                var text = Debugging.HotReloadMessages.Take(line, agent);
                foreach (var said in agent)
                    Dispatcher.UIThread.Post(() => OnRunNews(said, End));
                // A line that was only the agent's messages is not the program's.
                if (agent.Count > 0 && text.Length == 0)
                    return;
                DebugOutput.Append(text);
                if (ready?.Match(text) is { } url)
                    Dispatcher.UIThread.Post(() => OpenBrowser(url));
                if (read?.Invoke(text) is { } news)
                    Dispatcher.UIThread.Post(() => OnRunNews(news, End));
            });
        }
        catch (Exception ex) when (IsStartFailure(ex))
        {
            DebugOutput.Append($"{task.Name} could not start: {ex.Message}");
            SetStatus(L.F("{0} could not start: {1}", task.Name, ex.Message));
            return;
        }
        if (withSolution)
            StartWithSolution();
        IsRunning = true;
        IsHotReloading = task.HotReloads;
        SetStatus(L.F("Running {0}", task.Name), StatusKind.Running);
        _runProcess = runner;
        var exit = await runner.WaitAsync();
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        exit = ended ?? exit;
        DebugOutput.Append($"The program '{task.Name}' has exited with code {exit} (0x{exit:x}).");
        _lastExitCode = exit;
        if (_runProcess == runner)
            _runProcess = null;
        runner.Dispose();
        if (withSolution)
            StopStartedWithSolution();
        IsHotReloading = false;
        IsRunning = false;
        SetStatus("Ready", Solution is null ? StatusKind.NoSolution : StatusKind.Ready);
        RunEnded(task.Name, exit);
    }

    /// <summary>
    /// What a run's output said beside the program's own: a status (Hot Reload's results), a file the program applies
    /// changes to itself, a change it cannot apply (the run restarts), or that the program ended.
    /// </summary>
    void OnRunNews(RunNews news, Action<int> end)
    {
        if (news.Status is { } status)
            SetStatus(status, StatusKind.Running);
        if (news.Live is { } live)
            _liveFiles.Add(Path.GetFullPath(live));
        if (news.Restart is { } restart)
            _ = RestartRunAsync(restart);
        if (news.Ended is { } code)
            end(code);
    }

    /// <summary>A folder's Run All Tests: its test task, in Output (Tests); passed when it exits with 0.</summary>
    async Task RunTestTaskAsync(WorkspaceTask task)
    {
        if (IsTesting || IsBuilding)
            return;
        SaveAll();
        TestsOutput.Clear();
        if (await AnswerInputsAsync(task, TestsOutput.Append) is not { } answered)
            return;
        task = answered;
        if (!await RunDependenciesAsync(task, TestsOutput.Append) || task.IsCompound)
            return;
        IsTesting = true;
        SelectedOutput = TestsOutput;
        ShowToolWindow(ToolWindows.Output);
        TestsOutput.Append("> " + task.CommandLine);
        SetStatus(L.F("Running {0}...", task.Name), StatusKind.Busy);
        int exit;
        var cts = _testCts = new CancellationTokenSource();
        try
        {
            using var runner = await StartTaskAsync(task, TestsOutput.Append);
            exit = await runner.WaitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            TestsOutput.Append(L.T("The test run was canceled."));
            exit = -1;
        }
        catch (Exception ex) when (IsStartFailure(ex))
        {
            TestsOutput.Append($"{task.Name} could not start: {ex.Message}");
            exit = -1;
        }
        finally
        {
            IsTesting = false;
        }
        _lastTestTask = (task.Name, exit);
        TestsOutput.Append(exit == 0 ? $"========== {task.Name}: passed ==========" : $"========== {task.Name}: failed (exit code {exit}) ==========");
        SetStatus(exit == 0 ? L.T("Tests passed") : L.T("Tests failed"), Solution is null ? StatusKind.NoSolution : StatusKind.Ready);
    }

    /// <summary>
    /// A task of no kind or a background one, in Output (Tasks) beside the rest (put in front, unless it starts beside
    /// another); run again while it runs, it stops. Its exit code once it ends; null when it did not start, or was stopped.
    /// </summary>
    async Task<int?> RunOtherTaskAsync(WorkspaceTask task, bool show = true, bool withDependencies = true, Action<string>? read = null)
    {
        if (_otherTasks.Remove(task.Name, out var running))
        {
            running.Kill();
            return null;
        }
        SaveAll();
        if (show)
        {
            SelectedOutput = TasksOutput;
            ShowToolWindow(ToolWindows.Output);
        }
        if (await AnswerInputsAsync(task, TasksOutput.Append) is not { } answered)
            return null;
        task = answered;
        if (withDependencies && !await RunDependenciesAsync(task, TasksOutput.Append))
            return null;
        if (task.IsCompound)
            return 0;
        TasksOutput.Append($"> {task.Name}: {task.CommandLine}");
        ProcessRunner runner;
        try
        {
            runner = await StartTaskAsync(task, line =>
            {
                TasksOutput.Append(line);
                read?.Invoke(line);
            });
        }
        catch (Exception ex) when (IsStartFailure(ex))
        {
            TasksOutput.Append($"{task.Name} could not start: {ex.Message}");
            SetStatus(L.F("{0} could not start: {1}", task.Name, ex.Message));
            return null;
        }
        _otherTasks[task.Name] = runner;
        SetStatus(L.F("{0} started", task.Name));
        var exit = await runner.WaitAsync();
        TasksOutput.Append($"{task.Name} exited with code {exit}.");
        if (_otherTasks.GetValueOrDefault(task.Name) == runner)
            _otherTasks.Remove(task.Name);
        runner.Dispose();
        return exit;
    }

    /// <summary>
    /// A launch configuration's preLaunchTask, by its name: a build task builds (the Error List fed), a background one
    /// starts (a watch: the session does not wait for it), another runs to its end in Output (Tasks). Whether to go on.
    /// </summary>
    async Task<bool> RunPreLaunchTaskAsync(string name)
    {
        if (WorkspaceTasks.FirstOrDefault(t => t.Name == name) is not { } task)
            return PreLaunchFailed($"The preLaunchTask '{name}' is not a task of the folder (.vscode/tasks.json, package.json scripts).");
        if (task.IsBackground)
        {
            if (!IsTaskRunning(task))
                _ = RunOtherTaskAsync(task);
            return true;
        }
        if (IsTaskRunning(task))
            return PreLaunchFailed($"The preLaunchTask '{name}' is running already: start the session once it ends.");
        if (task.Kind == WorkspaceTaskKind.Build)
            return await RunBuildTaskAsync(task);
        if (await RunOtherTaskAsync(task) is 0)
            return true;
        return PreLaunchFailed($"The preLaunchTask '{name}' did not succeed, so the session does not start.");
    }

    bool PreLaunchFailed(string message)
    {
        DebugOutput.Append(message);
        SelectedOutput = DebugOutput;
        ShowToolWindow(ToolWindows.Output);
        SetStatus(message);
        return false;
    }
}
