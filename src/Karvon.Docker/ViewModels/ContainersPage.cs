using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Karvon.Ui;

namespace Karvon.Docker.ViewModels;

/// <summary>A row of the Containers table: one container, alone or in its compose stack.</summary>
public sealed partial class ContainerRow : DockerTreeItem
{
    const int HistoryLength = 60;

    readonly ContainersPage _page;

    internal ContainerRow(ContainersPage page, DockerContainer container)
    {
        _page = page;
        Container = container;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Name), nameof(Image), nameof(ShortId), nameof(FirstPort), nameof(HasPorts), nameof(MorePortsText), nameof(HasMorePorts),
        nameof(PortsTip), nameof(LastStartedText), nameof(StateKind), nameof(StateText), nameof(StateLabel), nameof(IsUp), nameof(IsRunning), nameof(IsPaused), nameof(CpuText),
        nameof(MemoryText), nameof(StartStopTip), nameof(PauseResumeText), nameof(IsFailing), nameof(Ports), nameof(TreeText))]
    public partial DockerContainer Container { get; set; }

    /// <summary>In a compose stack: shown under it, indented.</summary>
    public bool IsChild => Container.Project is not null;

    public string Name => Container.Name;

    public string Image => Container.Image;

    public string ShortId => Container.ShortId;

    public IReadOnlyList<DockerPort> Ports => Container.Ports.Where(p => p.HostPort is not null).ToList();

    /// <summary>The first published port, shown as a link ("8080:80").</summary>
    public DockerPort? FirstPort => Ports.FirstOrDefault();

    public bool HasPorts => FirstPort is not null;

    public string MorePortsText => Ports.Count > 1 ? $"+{Ports.Count - 1}" : "";

    public bool HasMorePorts => Ports.Count > 1;

    public string PortsTip => string.Join("\n", Container.Ports.Select(p => p.Text + "/" + p.Protocol));

    public string LastStartedText => Container.StartedAt is { } started ? DockerFormat.Ago(started) : "";

    public bool IsUp => Container.IsUp;

    public bool IsRunning => Container.IsRunning;

    public bool IsPaused => Container.IsPaused;

    public bool IsFailing => Container.IsFailing;

    /// <summary>The dot's color: running (green), paused (amber), failing (red), stopped (gray).</summary>
    public string StateKind => Container.IsFailing ? "failing" : Container.IsRunning ? "running" : Container.IsPaused ? "paused" : "stopped";

    public string StateText
    {
        get
        {
            var c = Container;
            var state = c.State switch
            {
                "running" => "Running",
                "paused" => "Paused",
                "exited" => c.ExitCode is { } code ? $"Exited ({code})" : "Exited",
                "created" => "Created",
                "restarting" => "Restarting",
                "dead" => "Dead",
                "removing" => "Removing",
                _ => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(c.State),
            };
            return c.Health is { } health && c.IsRunning ? $"{state} ({health})" : state;
        }
    }

    /// <summary><see cref="StateText"/> in Karvon's language, for the user (StateText, in English, is what Claude reads).</summary>
    public string StateLabel
    {
        get
        {
            var c = Container;
            var state = c.State switch
            {
                "running" => L.T("Running"),
                "paused" => L.T("Paused"),
                "exited" => c.ExitCode is { } code ? L.F("Exited ({0})", code) : L.T("Exited"),
                "created" => L.T("Created"),
                "restarting" => L.T("Restarting"),
                "dead" => L.T("Dead"),
                "removing" => L.T("Removing"),
                _ => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(c.State),
            };
            return c.Health is { } health && c.IsRunning ? $"{state} ({L.T(health)})" : state;
        }
    }

    public string StartStopTip => IsUp ? "Stop" : "Start";

    /// <summary>Beside its name in the tree: where it listens, or how it ended.</summary>
    public string TreeText => IsRunning && FirstPort is { } port ? port.Text : IsRunning ? "" : StateLabel;

    public string PauseResumeText => IsPaused ? "Resume" : "Pause";

    /// <summary>What the solution's compose file gets wrong for its service.</summary>
    public IReadOnlyList<ComposeProblem> Problems => _page.ProblemsFor(Container);

    public bool HasProblems => Problems.Count > 0;

    public string ProblemsText => string.Join("\n", Problems.Select(p => p.Shown));

    internal void ProblemsChanged()
    {
        OnPropertyChanged(nameof(Problems));
        OnPropertyChanged(nameof(HasProblems));
        OnPropertyChanged(nameof(ProblemsText));
    }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    /// <summary>"Stopping…" while an action runs on it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy), nameof(IsIdle))]
    public partial string? BusyText { get; set; }

    public bool IsBusy => BusyText is not null;

    public bool IsIdle => BusyText is null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CpuText))]
    public partial double? Cpu { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MemoryText))]
    public partial long? Memory { get; set; }

    public long MemoryLimit { get; private set; }

    public string CpuText => IsRunning && Cpu is { } cpu ? cpu.ToString("0.00", CultureInfo.InvariantCulture) + "%" : IsRunning ? "" : L.T("N/A");

    public string MemoryText => IsRunning && Memory is { } memory
        ? MemoryLimit > 0 ? $"{DockerFormat.Size(memory)} / {DockerFormat.Size(MemoryLimit)}" : DockerFormat.Size(memory)
        : "";

    /// <summary>The last minute of samples, for the Stats tab's charts (CPU %, memory, and I/O rates per second).</summary>
    public List<double> CpuHistory { get; } = [];

    public List<double> MemoryHistory { get; } = [];

    public List<double> NetReceiveHistory { get; } = [];

    public List<double> NetSendHistory { get; } = [];

    public List<double> DiskReadHistory { get; } = [];

    public List<double> DiskWriteHistory { get; } = [];

    /// <summary>Changes with each sample, so the charts draw again.</summary>
    [ObservableProperty]
    public partial int StatsVersion { get; set; }

    public DockerStats? LastStats { get; private set; }

    DateTime _lastSample;

    internal void ApplyStats(DockerStats stats)
    {
        var now = DateTime.UtcNow;
        var seconds = LastStats is null ? 0 : Math.Max((now - _lastSample).TotalSeconds, 0.5);
        double Rate(long current, long? previous) => seconds > 0 && previous is { } p ? Math.Max(current - p, 0) / seconds : 0;
        Add(CpuHistory, stats.Cpu);
        Add(MemoryHistory, stats.Memory);
        Add(NetReceiveHistory, Rate(stats.NetReceived, LastStats?.NetReceived));
        Add(NetSendHistory, Rate(stats.NetSent, LastStats?.NetSent));
        Add(DiskReadHistory, Rate(stats.BlockRead, LastStats?.BlockRead));
        Add(DiskWriteHistory, Rate(stats.BlockWritten, LastStats?.BlockWritten));
        LastStats = stats;
        _lastSample = now;
        MemoryLimit = stats.MemoryLimit;
        Cpu = stats.Cpu;
        Memory = stats.Memory;
        StatsVersion++;
        OnPropertyChanged(nameof(NetRateText));
        OnPropertyChanged(nameof(DiskRateText));
        OnPropertyChanged(nameof(PidsText));
    }

    /// <summary>The Stats tab's figures: bytes a second received and sent, read and written, and the processes.</summary>
    public string NetRateText => L.F("{0} received · {1} sent", Rate(NetReceiveHistory), Rate(NetSendHistory));

    public string DiskRateText => L.F("{0} read · {1} written", Rate(DiskReadHistory), Rate(DiskWriteHistory));

    public string PidsText => LastStats is { } stats ? L.F(stats.Pids == 1 ? "{0} process" : "{0} processes", stats.Pids) : "";

    static string Rate(List<double> history) => (history.Count == 0 ? "0 B" : DockerFormat.Size((long)history[^1])) + "/s";

    static void Add(List<double> history, double value)
    {
        history.Add(value);
        if (history.Count > HistoryLength)
            history.RemoveAt(0);
    }

    /// <summary>Stopped: no samples any more, and the charts start again when it runs.</summary>
    internal void ClearStats()
    {
        if (LastStats is null && Cpu is null)
            return;
        LastStats = null;
        Cpu = null;
        Memory = null;
        foreach (var history in new[] { CpuHistory, MemoryHistory, NetReceiveHistory, NetSendHistory, DiskReadHistory, DiskWriteHistory })
            history.Clear();
        StatsVersion++;
    }

    partial void OnIsSelectedChanged(bool value) => _page.SelectionChanged();

    [RelayCommand]
    void Open() => _page.Open(this);

    /// <summary>Its page on a tab: "logs", "inspect", "mounts", "exec" or "stats".</summary>
    [RelayCommand]
    void OpenTab(string tab) => _page.Open(this, tab);

    [RelayCommand]
    Task StartStop() => _page.StartStopAsync(this);

    [RelayCommand]
    Task Restart() => _page.RestartAsync(this);

    [RelayCommand]
    Task PauseResume() => _page.PauseResumeAsync(this);

    [RelayCommand]
    Task Delete() => _page.DeleteAsync(this);

    [RelayCommand]
    void OpenPort(DockerPort? port) => _page.OpenPort(port ?? FirstPort);

    [RelayCommand]
    void OpenImage() => _page.OpenImage(this);

    /// <summary>Claude Code, with its state, compose problems and last log lines in the prompt.</summary>
    [RelayCommand]
    Task AskClaude() => _page.AskClaudeAsync(this);
}

/// <summary>A compose project: its containers under it, started, stopped and deleted together (Docker Desktop's stack).</summary>
public sealed partial class StackRow : DockerTreeItem
{
    readonly ContainersPage _page;

    internal StackRow(ContainersPage page, string name)
    {
        _page = page;
        Name = name;
        IsTreeExpanded = true;
    }

    public string Name { get; }

    /// <summary>All its containers (whether the filters show them or not).</summary>
    public List<ContainerRow> Children { get; } = [];

    /// <summary>Its containers in the Docker Explorer's tree (those its search finds).</summary>
    public ObservableCollection<ContainerRow> TreeChildren { get; } = [];

    [ObservableProperty]
    public partial bool IsExpanded { get; set; } = true;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    /// <summary>The open solution's own stack (compose ran in its folder): listed first.</summary>
    [ObservableProperty]
    public partial bool IsThisSolution { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy), nameof(IsIdle))]
    public partial string? BusyText { get; set; }

    public bool IsBusy => BusyText is not null;

    public bool IsIdle => BusyText is null;

    public int RunningCount => Children.Count(c => c.IsRunning);

    public bool IsUp => Children.Any(c => c.IsUp);

    public string StateKind => Children.Any(c => c.IsFailing) ? "failing" : RunningCount > 0 ? "running" : Children.Any(c => c.IsPaused) ? "paused" : "stopped";

    public string StateText => RunningCount == Children.Count ? L.T("Running") : RunningCount > 0 ? L.F("Running ({0}/{1})", RunningCount, Children.Count)
        : Children.Any(c => c.IsFailing) ? L.T("Exited with errors") : L.T("Exited");

    public string CpuText => RunningCount > 0 ? Children.Where(c => c.IsRunning).Sum(c => c.Cpu ?? 0).ToString("0.00", CultureInfo.InvariantCulture) + "%" : L.T("N/A");

    public string LastStartedText => Children.Max(c => c.Container.StartedAt) is { } started ? DockerFormat.Ago(started) : "";

    public string StartStopTip => IsUp ? "Stop" : "Start";

    public string TreeText => L.F("{0}/{1} running", RunningCount, Children.Count);

    /// <summary>The solution's compose file's problems, on its own stack.</summary>
    public IReadOnlyList<ComposeProblem> Problems => IsThisSolution ? _page.ComposeProblems : [];

    public bool HasProblems => Problems.Count > 0;

    public string ProblemsText => string.Join("\n", Problems.Select(p => p.Shown));

    /// <summary>The stack's numbers follow its containers.</summary>
    internal void Refresh()
    {
        OnPropertyChanged(nameof(Problems));
        OnPropertyChanged(nameof(HasProblems));
        OnPropertyChanged(nameof(ProblemsText));
        OnPropertyChanged(nameof(TreeText));
        OnPropertyChanged(nameof(RunningCount));
        OnPropertyChanged(nameof(IsUp));
        OnPropertyChanged(nameof(StateKind));
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(CpuText));
        OnPropertyChanged(nameof(LastStartedText));
        OnPropertyChanged(nameof(StartStopTip));
    }

    partial void OnIsSelectedChanged(bool value)
    {
        foreach (var child in Children)
            child.IsSelected = value;
        _page.SelectionChanged();
    }

    partial void OnIsExpandedChanged(bool value) => _page.Rebuild();

    [RelayCommand]
    void Toggle() => IsExpanded = !IsExpanded;

    [RelayCommand]
    Task StartStop() => _page.StartStopAsync(this);

    [RelayCommand]
    Task Restart() => _page.RestartAsync(this);

    [RelayCommand]
    Task Delete() => _page.DeleteAsync(this);
}

/// <summary>
/// Docker Desktop's Containers page: CPU and memory of the running containers, search and "only running", and the
/// table, compose projects as stacks with their containers under them. Rows are kept across refreshes (by id), so
/// what is selected, expanded or busy stays.
/// </summary>
public sealed partial class ContainersPage : ObservableObject
{
    readonly DockerExplorerViewModel _explorer;
    readonly Dictionary<string, ContainerRow> _rows = [];
    readonly Dictionary<string, StackRow> _stacks = [];
    bool _selecting;

    internal ContainersPage(DockerExplorerViewModel explorer) => _explorer = explorer;

    /// <summary>What the table shows, in order: stacks, their containers when expanded, and lone containers.</summary>
    public ObservableCollection<object> Rows { get; } = [];

    public IEnumerable<ContainerRow> AllRows => _rows.Values;

    public bool Contains(ContainerRow row) => _rows.TryGetValue(row.Container.Id, out var kept) && kept == row;

    public IEnumerable<StackRow> Stacks => _stacks.Values;

    [ObservableProperty]
    public partial string Search { get; set; } = "";

    [ObservableProperty]
    public partial bool OnlyRunning { get; set; }

    /// <summary>"name", "image", "started" or "cpu"; clicking the header again turns the order round.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NameSort), nameof(ImageSort), nameof(StartedSort), nameof(CpuSort))]
    public partial string SortColumn { get; set; } = "name";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NameSort), nameof(ImageSort), nameof(StartedSort), nameof(CpuSort))]
    public partial bool SortAscending { get; set; } = true;

    public string NameSort => Arrow("name");

    public string ImageSort => Arrow("image");

    public string StartedSort => Arrow("started");

    public string CpuSort => Arrow("cpu");

    string Arrow(string column) => SortColumn == column ? SortAscending ? "↑" : "↓" : "";

    public int Count => _rows.Count;

    public bool IsEmpty => _rows.Count == 0;

    /// <summary>Containers exist, but the search or "only running" hides them all.</summary>
    public bool HasNoMatches => _rows.Count > 0 && Rows.Count == 0;

    public string CountText => L.F("Showing {0} of {1} containers", Rows.OfType<ContainerRow>().Count(), _rows.Count);

    [ObservableProperty]
    public partial string CpuUsageText { get; set; } = "0.00%";

    [ObservableProperty]
    public partial string CpuLimitText { get; set; } = "";

    [ObservableProperty]
    public partial string MemoryUsageText { get; set; } = "0 B";

    [ObservableProperty]
    public partial string MemoryLimitText { get; set; } = "";

    /// <summary>The containers ticked (themselves or with their stack), for the selection bar.</summary>
    public IReadOnlyList<ContainerRow> Selected => _rows.Values.Where(r => r.IsSelected).ToList();

    public int SelectedCount => Selected.Count;

    public bool HasSelection => SelectedCount > 0;

    public string SelectionText => SelectedCount == 1 ? L.T("1 item selected") : L.F("{0} items selected", SelectedCount);

    /// <summary>The header's box: every container shown is ticked.</summary>
    public bool AllSelected
    {
        get => Rows.Count > 0 && Rows.OfType<ContainerRow>().All(r => r.IsSelected);
        set
        {
            _selecting = true;
            foreach (var row in Rows)
            {
                if (row is ContainerRow c)
                    c.IsSelected = value;
                else if (row is StackRow s)
                    s.IsSelected = value;
            }
            _selecting = false;
            SelectionChanged();
        }
    }

    internal void SelectionChanged()
    {
        if (_selecting)
            return;
        OnPropertyChanged(nameof(Selected));
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(SelectionText));
        OnPropertyChanged(nameof(AllSelected));
    }

    /// <summary>The open solution's compose file, for the banner's Compose up / down.</summary>
    public string? ComposeFile => _explorer.Host.SolutionDirectory is { } dir ? Compose.FileIn(dir) : null;

    public bool HasComposeFile => ComposeFile is not null;

    /// <summary>What the solution's compose file gets wrong (a service that reaches another through localhost...).</summary>
    public IReadOnlyList<ComposeProblem> ComposeProblems { get; private set; } = [];

    public bool HasComposeProblems => ComposeProblems.Count > 0;

    /// <summary>The problems of a container's service, when compose started it from the solution's file.</summary>
    internal IReadOnlyList<ComposeProblem> ProblemsFor(DockerContainer container) =>
        container.Service is { } service && _explorer.Host.SolutionDirectory is { } dir && Compose.IsInFolder(_explorer.Engine, container.WorkingDir, dir)
            ? ComposeProblems.Where(p => p.Service == service).ToList()
            : [];

    public string ComposeFileName => ComposeFile is { } file ? Path.GetFileName(file) : "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsComposeBusy))]
    public partial string? ComposeBusyText { get; set; }

    public bool IsComposeBusy => ComposeBusyText is not null;

    partial void OnSearchChanged(string value) => Rebuild();

    partial void OnOnlyRunningChanged(bool value) => Rebuild();

    partial void OnSortColumnChanged(string value) => Rebuild();

    partial void OnSortAscendingChanged(bool value) => Rebuild();

    /// <summary>A new list from the engine: rows are updated in place, added and removed.</summary>
    public void Apply(IReadOnlyList<DockerContainer> containers)
    {
        var ids = containers.Select(c => c.Id).ToHashSet();
        foreach (var gone in _rows.Keys.Where(id => !ids.Contains(id)).ToList())
            _rows.Remove(gone);
        foreach (var container in containers)
        {
            if (_rows.TryGetValue(container.Id, out var row))
                row.Container = container;
            else
                _rows[container.Id] = row = new ContainerRow(this, container);
            if (!container.IsRunning)
                row.ClearStats();
        }
        var solution = _explorer.Host.SolutionDirectory;
        ComposeProblems = ComposeFile is { } composeFile ? Compose.Inspect(composeFile) : [];
        OnPropertyChanged(nameof(ComposeProblems));
        OnPropertyChanged(nameof(HasComposeProblems));
        foreach (var row in _rows.Values)
            row.ProblemsChanged();
        foreach (var stack in _stacks.Values)
            stack.Children.Clear();
        foreach (var row in _rows.Values.Where(r => r.Container.Project is not null))
        {
            var project = row.Container.Project!;
            if (!_stacks.TryGetValue(project, out var stack))
                _stacks[project] = stack = new StackRow(this, project);
            stack.Children.Add(row);
        }
        foreach (var empty in _stacks.Where(s => s.Value.Children.Count == 0).Select(s => s.Key).ToList())
            _stacks.Remove(empty);
        foreach (var stack in _stacks.Values)
        {
            stack.IsThisSolution = solution is not null && stack.Children.Any(c => Compose.IsInFolder(_explorer.Engine, c.Container.WorkingDir, solution));
            stack.Refresh();
        }
        OnPropertyChanged(nameof(Count));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(ComposeFile));
        OnPropertyChanged(nameof(HasComposeFile));
        OnPropertyChanged(nameof(ComposeFileName));
        Rebuild();
        SelectionChanged();
    }

    /// <summary>A stats sample: the container's CPU and memory, and its stack's.</summary>
    public void ApplyStats(DockerStats stats)
    {
        var row = _rows.Values.FirstOrDefault(r => r.Container.Id.StartsWith(stats.Id, StringComparison.Ordinal) || r.Container.Name == stats.Id);
        if (row is null || !row.Container.IsRunning)
            return;
        row.ApplyStats(stats);
        if (row.Container.Project is { } project && _stacks.TryGetValue(project, out var stack))
            stack.Refresh();
    }

    internal void UpdateSummary(double cpu, long memory, int cpus, long memoryTotal)
    {
        CpuUsageText = cpu.ToString("0.00", CultureInfo.InvariantCulture) + "%";
        CpuLimitText = L.F("/ {0}% ({1} CPUs available)", cpus * 100, cpus);
        MemoryUsageText = DockerFormat.Size(memory);
        MemoryLimitText = memoryTotal > 0 ? "/ " + DockerFormat.Size(memoryTotal) : "";
    }

    bool Matches(ContainerRow row, string search) =>
        (!OnlyRunning || row.IsUp)
        && (search.Length == 0 || row.Container.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
            || row.Container.Image.Contains(search, StringComparison.OrdinalIgnoreCase)
            || row.Container.Id.StartsWith(search, StringComparison.OrdinalIgnoreCase)
            || row.Container.Project?.Contains(search, StringComparison.OrdinalIgnoreCase) == true);

    /// <summary>The rows in the table's order, filtered; the open solution's stack first.</summary>
    internal void Rebuild()
    {
        var search = Search.Trim();
        var items = new List<(object Item, string Name, string Image, DateTimeOffset? Started, double Cpu, bool First, IReadOnlyList<ContainerRow> Children)>();
        foreach (var stack in _stacks.Values)
        {
            var children = stack.Children.Where(c => Matches(c, search)).OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
            if (children.Count == 0)
                continue;
            items.Add((stack, stack.Name, "", children.Max(c => c.Container.StartedAt), children.Sum(c => c.Cpu ?? 0), stack.IsThisSolution, children));
        }
        foreach (var row in _rows.Values.Where(r => r.Container.Project is null && Matches(r, search)))
            items.Add((row, row.Name, row.Image, row.Container.StartedAt, row.Cpu ?? 0, false, []));
        IOrderedEnumerable<(object Item, string Name, string Image, DateTimeOffset? Started, double Cpu, bool First, IReadOnlyList<ContainerRow> Children)> ordered =
            items.OrderByDescending(i => i.First);
        ordered = (SortColumn, SortAscending) switch
        {
            ("image", true) => ordered.ThenBy(i => i.Image, StringComparer.OrdinalIgnoreCase),
            ("image", false) => ordered.ThenByDescending(i => i.Image, StringComparer.OrdinalIgnoreCase),
            ("started", true) => ordered.ThenBy(i => i.Started ?? DateTimeOffset.MinValue),
            ("started", false) => ordered.ThenByDescending(i => i.Started ?? DateTimeOffset.MinValue),
            ("cpu", true) => ordered.ThenBy(i => i.Cpu),
            ("cpu", false) => ordered.ThenByDescending(i => i.Cpu),
            (_, false) => ordered.ThenByDescending(i => i.Name, StringComparer.OrdinalIgnoreCase),
            _ => ordered.ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase),
        };
        var flat = new List<object>();
        foreach (var item in ordered)
        {
            flat.Add(item.Item);
            if (item.Item is StackRow { IsExpanded: true })
                flat.AddRange(item.Children);
        }
        ObservableSync.Sync(Rows, flat);
        OnPropertyChanged(nameof(HasNoMatches));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(AllSelected));
    }

    // ---- Commands ---------------------------------------------------------------------------------------------

    [RelayCommand]
    void SortBy(string column)
    {
        if (SortColumn == column)
            SortAscending = !SortAscending;
        else
        {
            SortColumn = column;
            SortAscending = column is "name" or "image";
        }
    }

    /// <summary>The row's start / stop button: a stack starts or stops all of its containers.</summary>
    internal Task StartStopAsync(object? row) => row switch
    {
        ContainerRow c => _explorer.ActAsync(c.IsPaused ? "unpause" : c.IsUp ? "stop" : "start", [c]),
        StackRow s => Stack(s, s.IsUp ? "stop" : "start"),
        _ => Task.CompletedTask,
    };

    internal Task RestartAsync(object? row) => row switch
    {
        ContainerRow c => _explorer.ActAsync("restart", [c]),
        StackRow s => Stack(s, "restart"),
        _ => Task.CompletedTask,
    };

    internal Task PauseResumeAsync(ContainerRow? row) => row is null ? Task.CompletedTask : _explorer.ActAsync(row.IsPaused ? "unpause" : "pause", [row]);

    internal Task DeleteAsync(object? row) => row switch
    {
        ContainerRow c => _explorer.ActAsync("rm", [c]),
        StackRow s => Stack(s, "rm"),
        _ => Task.CompletedTask,
    };

    async Task Stack(StackRow stack, string verb)
    {
        var children = stack.Children.Where(c => verb switch { "start" => !c.IsUp, "stop" => c.IsUp, _ => true }).ToList();
        if (verb == "rm" && !await _explorer.ConfirmAsync(L.F("Delete {0}?", stack.Name),
                L.F(stack.Children.Count == 1 ? "Its {0} container will be stopped and deleted; named volumes stay." : "Its {0} containers will be stopped and deleted; named volumes stay.",
                    stack.Children.Count), L.T("Delete"), danger: true))
            return;
        stack.BusyText = verb switch { "start" => "Starting…", "stop" => "Stopping…", "restart" => "Restarting…", _ => "Deleting…" };
        try
        {
            // The stack's confirmation was asked above; its containers go without asking again.
            if (verb == "rm")
            {
                var result = await _explorer.Engine.ContainersAsync("rm", children.Select(c => c.Container.Id));
                _explorer.Report(result, $"delete {stack.Name}");
                await _explorer.RefreshContainersAsync();
                await _explorer.RefreshDiskAsync();
            }
            else
            {
                await _explorer.ActAsync(verb, children);
            }
        }
        finally
        {
            stack.BusyText = null;
        }
    }

    internal void Open(ContainerRow row, string? tab = null) => _explorer.OpenContainer(row, tab);

    internal void OpenPort(DockerPort? port)
    {
        if (port?.Url is { } url)
            _explorer.Host.OpenUrl(url);
    }

    internal void OpenImage(ContainerRow row) => _explorer.OpenImage(row.Container.Image);

    internal Task AskClaudeAsync(ContainerRow row) => _explorer.AskClaudeAsync(row);

    [RelayCommand]
    Task StartSelected() => _explorer.ActAsync("start", Selected.Where(r => !r.IsUp).ToList());

    [RelayCommand]
    Task StopSelected() => _explorer.ActAsync("stop", Selected.Where(r => r.IsUp).ToList());

    [RelayCommand]
    Task DeleteSelected() => _explorer.ActAsync("rm", Selected);

    [RelayCommand]
    void ClearSelection() => AllSelected = false;

    [RelayCommand]
    void ClearSearch() => Search = "";

    /// <summary>docker compose up -d in the solution's folder (its output in Output > Docker).</summary>
    [RelayCommand]
    Task ComposeUp() => ComposeAsync("Starting…", ["up", "-d"]);

    [RelayCommand]
    async Task ComposeDown()
    {
        if (await _explorer.ConfirmAsync(L.T("Compose down?"), L.F("The containers and networks of {0} are stopped and removed; named volumes stay.", ComposeFileName),
                L.T("Compose down"), danger: true))
            await ComposeAsync("Stopping…", ["down"]);
    }

    async Task ComposeAsync(string busy, string[] args)
    {
        if (_explorer.Host.SolutionDirectory is not { } folder || ComposeFile is null)
            return;
        ComposeBusyText = busy;
        _explorer.Host.WriteOutput($"> {_explorer.Engine.Name} compose {string.Join(' ', args)}");
        try
        {
            var result = await _explorer.Engine.ComposeAsync(folder, args, _explorer.Host.WriteOutput);
            if (!result.Succeeded)
            {
                _explorer.Report(_explorer.Engine.Failure($"compose {args[0]}: {result.Message.Split('\n').LastOrDefault()}"));
                _explorer.Host.ShowOutput();
            }
        }
        catch (DockerException ex)
        {
            _explorer.Report(ex);
        }
        finally
        {
            ComposeBusyText = null;
        }
        await _explorer.RefreshAllAsync();
    }
}
