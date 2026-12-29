using System.Text.Json;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Karvon.ViewModels;
using Karvon.Ui;

namespace Karvon.Docker.ViewModels;

public enum DockerSection
{
    Containers,
    Images,
    Volumes,
    Networks,
}

/// <summary>What the Docker Explorer asks of Karvon: the solution's folder, the browser, Output, the Database Explorer, Claude.</summary>
public interface IDockerHost
{
    /// <summary>The open solution's folder (its compose file, its stack), or null.</summary>
    string? SolutionDirectory { get; }

    void OpenUrl(string url);

    /// <summary>A line in Output's "Docker" pane (compose, pull).</summary>
    void WriteOutput(string line);

    void ShowOutput();

    /// <summary>A database container as a data source of the solution's Database Explorer; why it cannot, or null.</summary>
    string? OpenInDatabaseExplorer(DockerContainer container, JsonElement inspect);

    /// <summary>Claude Code, with this prompt ready to send.</summary>
    void AskClaude(string prompt);

    /// <summary>The explorer's documents open in the document well.</summary>
    IEnumerable<DockerDocument> Documents { get; }

    /// <summary>Opens the document in the document well (when it is not open yet) and brings it to the front.</summary>
    void ShowDocument(DockerDocument document);

    void CloseDocument(DockerDocument document);
}

/// <summary>
/// The Docker Explorer tool window (View > Docker Explorer), as the Database Explorer: a tree of the engine's
/// containers (compose projects as stacks), images, volumes and networks that follows its events. What it opens is a
/// document: a section's table as Docker Desktop's (CPU and memory from the stats stream), or a container's page
/// (logs, inspect, mounts, a shell, stats), an image's, a volume's or a network's. The engine is the docker command
/// line (<see cref="DockerEngine"/>); when it is not running the explorer says why and tries again every few seconds.
/// </summary>
public sealed partial class DockerExplorerViewModel : ObservableObject, IDisposable
{
    static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(5);

    readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    readonly DispatcherTimer _retryTimer = new() { Interval = RetryInterval };
    DockerStream? _events;
    DockerStream? _stats;
    bool _containersDirty;
    bool _diskDirty;
    bool _networksDirty;
    bool _connecting;
    bool _disposed;
    int _watchers;

    public DockerExplorerViewModel(DockerEngine engine, IDockerHost host)
    {
        Engine = engine;
        Host = host;
        Containers = new ContainersPage(this);
        Images = new ImagesPage(this);
        Volumes = new VolumesPage(this);
        Networks = new NetworksPage(this);
        Sections =
        [
            new DockerSectionNode(this, DockerSection.Containers, "DockerContainer") { IsTreeExpanded = true },
            new DockerSectionNode(this, DockerSection.Images, "DockerImage"),
            new DockerSectionNode(this, DockerSection.Volumes, "DockerVolume"),
            new DockerSectionNode(this, DockerSection.Networks, "DockerNetwork"),
        ];
        _refreshTimer.Tick += (_, _) =>
        {
            _refreshTimer.Stop();
            _ = RefreshDirtyAsync();
        };
        _retryTimer.Tick += (_, _) =>
        {
            if (EngineState != "running")
                _ = ConnectAsync();
        };
    }

    public DockerEngine Engine { get; }

    internal IDockerHost Host { get; }

    public ContainersPage Containers { get; }

    public ImagesPage Images { get; }

    public VolumesPage Volumes { get; }

    public NetworksPage Networks { get; }

    /// <summary>The tree's top level: Containers, Images, Volumes, Networks.</summary>
    public IReadOnlyList<DockerSectionNode> Sections { get; }

    /// <summary>The tree's search: names that contain it (a stack's containers when the stack's does).</summary>
    [ObservableProperty]
    public partial string Filter { get; set; } = "";

    partial void OnFilterChanged(string value) => SyncTree();

    /// <summary>"starting" (first look), "running", or "stopped" (not installed, not running, no access).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEngineRunning), nameof(IsEngineStopped), nameof(IsEngineStarting), nameof(EngineStatusText))]
    public partial string EngineState { get; set; } = "starting";

    partial void OnEngineStateChanged(string value) => UpdateStatsStream();

    public bool IsEngineRunning => EngineState == "running";

    public bool IsEngineStopped => EngineState == "stopped";

    public bool IsEngineStarting => EngineState == "starting";

    public string EngineStatusText => EngineState switch
    {
        "running" => L.T("Engine running"),
        "starting" => L.T("Engine starting"),
        _ => L.T("Engine stopped"),
    };

    /// <summary>Why the engine cannot be used, as the engine said it.</summary>
    [ObservableProperty]
    public partial string? EngineMessage { get; set; }

    /// <summary>What to do about it.</summary>
    [ObservableProperty]
    public partial string? EngineHint { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VersionText), nameof(MachineText))]
    public partial DockerInfo? Info { get; set; }

    public string VersionText => (Info is { Version.Length: > 0 } info ? $"{Engine.Name} {info.Version}" : Engine.Name) + (Engine.IsWsl ? L.T(" in WSL") : "");

    public string MachineText => Info is { } info
        ? string.Join(" · ", new[] { info.OperatingSystem, info.Cpus > 0 ? L.F("{0} CPUs", info.Cpus) : null, info.Memory > 0 ? DockerFormat.Size(info.Memory) : null }.Where(s => s is { Length: > 0 }))
        : "";

    /// <summary>The dialog over the page (a confirmation, Run, Create), or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDialog))]
    public partial OverlayDialog? Dialog { get; set; }

    public bool HasDialog => Dialog is not null;

    /// <summary>What the engine said when something failed (the red banner).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; set; }

    public bool HasError => Error is not null;

    /// <summary>The status bar's totals, as Docker Desktop's: memory and CPU of the running containers, and the disk used.</summary>
    [ObservableProperty]
    public partial string RamText { get; set; } = "";

    [ObservableProperty]
    public partial string CpuText { get; set; } = "";

    [ObservableProperty]
    public partial string DiskText { get; set; } = "";

    // ---- Connecting -------------------------------------------------------------------------------------------

    public Task InitializeAsync() => ConnectAsync();

    /// <summary>Asks the engine who it is; running, reads everything and follows its events and stats.</summary>
    async Task ConnectAsync()
    {
        if (_connecting || _disposed)
            return;
        _connecting = true;
        try
        {
            Info = await Engine.InfoAsync();
        }
        catch (DockerException ex)
        {
            SetStopped(ex);
            return;
        }
        finally
        {
            _connecting = false;
        }
        if (_disposed)
            return;
        EngineState = "running";
        EngineMessage = EngineHint = null;
        _retryTimer.Stop();
        await RefreshAllAsync();
        StartStreams();
    }

    void SetStopped(DockerException ex)
    {
        StopStreams();
        EngineState = "stopped";
        EngineMessage = ex.Message;
        EngineHint = ex.Problem switch
        {
            DockerProblem.NotInstalled when Engine.IsWsl => L.T("Install Docker Engine in WSL's default distribution, or Docker Desktop (or Podman) on Windows, or set KARVON_DOCKER_PATH to its command line, then retry."),
            DockerProblem.NotInstalled => L.T("Install Docker Engine (or Podman), or set KARVON_DOCKER_PATH to its command line, then retry."),
            DockerProblem.PermissionDenied when Engine.IsWsl => L.T("Your user in WSL may not use the Docker socket. There, add it to the docker group (sudo usermod -aG docker $USER), then run wsl --shutdown in Windows and retry."),
            DockerProblem.PermissionDenied => L.T("Your user may not use the Docker socket. Add it to the docker group (sudo usermod -aG docker $USER), sign in again, then retry."),
            DockerProblem.NotRunning when Engine.IsWsl => L.T("Start the Docker daemon in WSL (wsl -u root systemctl start docker). Karvon connects as soon as it is up."),
            DockerProblem.NotRunning => L.T("Start the Docker daemon (sudo systemctl start docker), or Docker Desktop. Karvon connects as soon as it is up."),
            _ => null,
        };
        // The rows stay, for the documents open on them; the tree and the documents say the engine is away meanwhile. A
        // docker missing in WSL is not looked for again by itself: each look would keep WSL running.
        if (!_disposed && !(Engine.IsWsl && ex.Problem == DockerProblem.NotInstalled))
            _retryTimer.Start();
    }

    [RelayCommand]
    Task Retry() => ConnectAsync();

    /// <summary>Everything again: containers, images and volumes (with their disk use), networks. A failure is said again.</summary>
    [RelayCommand]
    public Task RefreshAllAsync()
    {
        _failuresSaid.Clear();
        return Task.WhenAll(RefreshContainersAsync(), RefreshDiskAsync(), RefreshNetworksAsync());
    }

    /// <summary>
    /// A read of the engine's that runs one at a time: asked while it runs (each event asks), it runs once more after, and
    /// that ask ends with it. An engine slow to answer is not asked the same again and again meanwhile.
    /// </summary>
    sealed class OneAtATime(Func<Task> read)
    {
        bool _running;
        TaskCompletionSource? _again;

        public async Task RunAsync()
        {
            if (_running)
            {
                _again ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                await _again.Task;
                return;
            }
            _running = true;
            try
            {
                await read();
                while (_again is { } again)
                {
                    _again = null;
                    try
                    {
                        await read();
                    }
                    finally
                    {
                        again.TrySetResult();
                    }
                }
            }
            finally
            {
                _running = false;
            }
        }
    }

    OneAtATime? _containersReading, _diskReading, _networksReading;

    /// <summary>
    /// The reads (containers, disk, networks) that failed and were said so, since each last went well: one is not said
    /// again with each event (an engine that does not answer would bring the toast back every few seconds). Refresh says
    /// it again.
    /// </summary>
    readonly HashSet<string> _failuresSaid = [];

    /// <summary>A read's failure: the engine gone is the page's; anything else the toast, once until that read goes well.</summary>
    void ReportRead(string read, DockerException ex)
    {
        if (ex.Problem != DockerProblem.Failed)
        {
            SetStopped(ex);
            return;
        }
        if (_failuresSaid.Add(read))
            Error = ex.Message;
    }

    void ReadWell(string read) => _failuresSaid.Remove(read);

    /// <summary>
    /// Each refresh's number, by what it reads, and the newest one shown: a refresh that ends after a later one was shown
    /// (the engine answered it slower) is older than what shows, and is dropped.
    /// </summary>
    int _containersRead, _diskRead, _networksRead, _containersShown, _diskShown, _networksShown;

    internal Task RefreshContainersAsync() => (_containersReading ??= new OneAtATime(ReadContainersAsync)).RunAsync();

    async Task ReadContainersAsync()
    {
        try
        {
            var read = ++_containersRead;
            var containers = await Engine.ContainersAsync();
            if (read < _containersShown)
                return;
            _containersShown = read;
            ReadWell("containers");
            Containers.Apply(containers);
            Networks.ApplyContainers(containers);
            UpdateTotals();
            SyncTree();
            CloseGone();
        }
        catch (DockerException ex)
        {
            ReportRead("containers", ex);
        }
    }

    internal Task RefreshDiskAsync() => (_diskReading ??= new OneAtATime(ReadDiskAsync)).RunAsync();

    async Task ReadDiskAsync()
    {
        try
        {
            var read = ++_diskRead;
            var usage = await Engine.DiskUsageAsync();
            if (read < _diskShown)
                return;
            _diskShown = read;
            ReadWell("disk");
            Images.Apply(usage);
            Volumes.Apply(usage.Volumes);
            DiskText = L.F("Disk {0} used", DockerFormat.Size(usage.Total));
            SyncTree();
            CloseGone();
        }
        catch (DockerException ex)
        {
            ReportRead("disk", ex);
        }
    }

    internal Task RefreshNetworksAsync() => (_networksReading ??= new OneAtATime(ReadNetworksAsync)).RunAsync();

    async Task ReadNetworksAsync()
    {
        try
        {
            var read = ++_networksRead;
            var networks = await Engine.NetworksAsync();
            if (read < _networksShown)
                return;
            _networksShown = read;
            ReadWell("networks");
            Networks.Apply(networks);
            SyncTree();
            CloseGone();
        }
        catch (DockerException ex)
        {
            ReportRead("networks", ex);
        }
    }

    /// <summary>The engine went away: the page says so; anything else is the red banner.</summary>
    internal void Report(DockerException ex)
    {
        if (ex.Problem != DockerProblem.Failed)
            SetStopped(ex);
        else
            Error = ex.Message;
    }

    internal void Report(DockerResult result, string what)
    {
        if (!result.Succeeded)
            Report(Engine.Failure($"{what}: {result.Message}"));
    }

    [RelayCommand]
    void DismissError() => Error = null;

    // ---- Events and stats ---------------------------------------------------------------------------------------

    void StartStreams()
    {
        StopStreams();
        try
        {
            _events = Engine.Stream(["events", "--format", "{{json .}}"], line => Dispatcher.UIThread.Post(() => OnEvent(line)),
                _ => Dispatcher.UIThread.Post(OnEventsEnded));
        }
        catch (DockerException ex)
        {
            Report(ex);
        }
        UpdateStatsStream();
    }

    void StopStreams()
    {
        _events?.Dispose();
        _events = null;
        _stats?.Dispose();
        _stats = null;
    }

    /// <summary>
    /// A view of the explorer (the tool window, a document) shows (+1) or goes (-1). The stats stream, which has the
    /// engine sample every running container each second, runs only while one shows.
    /// </summary>
    internal void Watch(int change)
    {
        _watchers = Math.Max(_watchers + change, 0);
        UpdateStatsStream();
    }

    void UpdateStatsStream()
    {
        var wanted = _watchers > 0 && IsEngineRunning && _events is not null && !_disposed;
        if (wanted == _stats is not null)
            return;
        if (!wanted)
        {
            _stats!.Dispose();
            _stats = null;
            return;
        }
        try
        {
            _stats = Engine.Stream(["stats", "--format", "{{json .}}"], line =>
            {
                if (DockerEngine.ParseStats(line) is { } stats)
                    Dispatcher.UIThread.Post(() => OnStats(stats));
            });
        }
        catch (DockerException ex)
        {
            Report(ex);
        }
    }

    /// <summary>One engine event: what it concerns is read again a moment later (several events come together).</summary>
    void OnEvent(string line)
    {
        if (_disposed || !line.TrimStart().StartsWith('{'))
            return;
        string type, action;
        try
        {
            using var json = JsonDocument.Parse(line);
            type = DockerFormat.Str(json.RootElement, "Type");
            action = DockerFormat.Str(json.RootElement, "Action");
        }
        catch (JsonException)
        {
            return;
        }
        // Health checks run a command in the container every few seconds; only their verdict changes anything.
        if (action.StartsWith("exec_", StringComparison.Ordinal) || action == "top")
            return;
        switch (type)
        {
            case "container":
                _containersDirty = true;
                // Created or removed containers change which images and volumes are in use.
                if (action is "create" or "destroy")
                    _diskDirty = true;
                break;
            case "image" or "volume":
                _diskDirty = true;
                break;
            case "network":
                _networksDirty = true;
                _containersDirty |= action is "connect" or "disconnect";
                break;
            default:
                return;
        }
        _refreshTimer.Stop();
        _refreshTimer.Start();
    }

    async Task RefreshDirtyAsync()
    {
        var tasks = new List<Task>();
        if (_containersDirty)
            tasks.Add(RefreshContainersAsync());
        if (_diskDirty)
            tasks.Add(RefreshDiskAsync());
        if (_networksDirty)
            tasks.Add(RefreshNetworksAsync());
        _containersDirty = _diskDirty = _networksDirty = false;
        await Task.WhenAll(tasks);
    }

    /// <summary>The events stream ends when the daemon stops: look again in a moment.</summary>
    void OnEventsEnded()
    {
        if (_disposed || EngineState != "running")
            return;
        _events = null;
        _stats?.Dispose();
        _stats = null;
        DispatcherTimer.RunOnce(() => _ = ReconnectAsync(), TimeSpan.FromSeconds(1));
    }

    async Task ReconnectAsync()
    {
        if (_disposed)
            return;
        try
        {
            Info = await Engine.InfoAsync();
            StartStreams();
            await RefreshAllAsync();
        }
        catch (DockerException ex)
        {
            SetStopped(ex);
        }
    }

    void OnStats(DockerStats stats)
    {
        if (_disposed)
            return;
        Containers.ApplyStats(stats);
        UpdateTotals();
    }

    void UpdateTotals()
    {
        var running = Containers.AllRows.Where(r => r.Container.IsRunning).ToList();
        var memory = running.Sum(r => r.Memory ?? 0);
        var cpu = running.Sum(r => r.Cpu ?? 0);
        var cpus = Math.Max(Info?.Cpus ?? 1, 1);
        RamText = Info?.Memory > 0 ? L.F("RAM {0} / {1}", DockerFormat.Size(memory), DockerFormat.Size(Info.Memory)) : L.F("RAM {0}", DockerFormat.Size(memory));
        CpuText = L.F("CPU {0}%", (cpu / cpus).ToString("0.00", System.Globalization.CultureInfo.CurrentCulture));
        Containers.UpdateSummary(cpu, memory, cpus, Info?.Memory ?? 0);
    }

    // ---- The tree ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// The tree shows what the engine has, the search's matches: the solution's stack first, then stacks and lone
    /// containers by name; images by name, untagged last; named volumes before anonymous; the engine's networks first.
    /// </summary>
    void SyncTree()
    {
        var filter = Filter.Trim();
        bool Match(string name) => filter.Length == 0 || name.Contains(filter, StringComparison.OrdinalIgnoreCase);
        var containers = new List<DockerTreeItem>();
        foreach (var stack in Containers.Stacks.OrderByDescending(s => s.IsThisSolution).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
        {
            var children = stack.Children.Where(c => Match(stack.Name) || Match(c.Name)).OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
            ObservableSync.Sync(stack.TreeChildren, children);
            if (children.Count > 0)
                containers.Add(stack);
        }
        containers.AddRange(Containers.AllRows.Where(r => r.Container.Project is null && Match(r.Name)).OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase));
        Show(Sections[0], containers, Containers.Count);
        Sections[0].HasCompose = Containers.HasComposeFile;
        Show(Sections[1], Images.AllRows.Where(r => Match(r.Reference)).OrderBy(r => r.Image.IsDangling).ThenBy(r => r.Reference, StringComparer.OrdinalIgnoreCase), Images.Count);
        Show(Sections[2], Volumes.AllRows.Where(r => Match(r.Name)).OrderBy(r => r.Volume.IsAnonymous).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase), Volumes.Count);
        Show(Sections[3], Networks.AllRows.Where(r => Match(r.Name)).OrderBy(r => !r.Network.IsBuiltIn).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase), Networks.Count);

        void Show(DockerSectionNode section, IEnumerable<DockerTreeItem> items, int count)
        {
            ObservableSync.Sync(section.Items, items.ToList());
            section.Count = count;
            // Searching opens the sections it finds something in.
            if (filter.Length > 0 && section.Items.Count > 0)
                section.IsTreeExpanded = true;
        }
    }

    [RelayCommand]
    void CollapseAll()
    {
        foreach (var section in Sections)
            section.IsTreeExpanded = false;
    }

    /// <summary>Double-click or Enter in the tree: a section's table, or a container's, image's, volume's or network's page.</summary>
    public void Open(DockerTreeItem item)
    {
        switch (item)
        {
            case DockerSectionNode section:
                OpenSection(section.Section);
                break;
            case ContainerRow container:
                OpenContainer(container);
                break;
            case ImageRow image:
                OpenImage(image);
                break;
            case VolumeRow volume:
                OpenVolume(volume);
                break;
            case NetworkRow network:
                OpenNetwork(network);
                break;
            case StackRow stack:
                stack.IsTreeExpanded = !stack.IsTreeExpanded;
                break;
        }
    }

    // ---- Documents ----------------------------------------------------------------------------------------------

    /// <summary>The document with this key, brought to the front; made by <paramref name="create"/> when it is not open.</summary>
    DockerDocument Show(string key, Func<DockerDocument> create)
    {
        var document = Host.Documents.FirstOrDefault(d => d.Key == key) ?? create();
        Host.ShowDocument(document);
        return document;
    }

    /// <summary>A section's table as a document: Docker Desktop's Containers, Images, Volumes or Networks.</summary>
    public DockerDocument OpenSection(DockerSection section)
    {
        var key = "docker:" + section.ToString().ToLowerInvariant();
        var tip = section switch
        {
            DockerSection.Containers => L.F("Docker containers ({0})", Engine.Name),
            DockerSection.Images => L.F("Docker images ({0})", Engine.Name),
            DockerSection.Volumes => L.F("Docker volumes ({0})", Engine.Name),
            _ => L.F("Docker networks ({0})", Engine.Name),
        };
        return Show(key, () => new DockerDocument(this, key, L.T(section.ToString()), tip, section switch
        {
            DockerSection.Containers => Containers,
            DockerSection.Images => Images,
            DockerSection.Volumes => Volumes,
            _ => Networks,
        }));
    }

    /// <summary>A container's page, on its logs (or on <paramref name="tab"/>: "inspect", "mounts", "exec", "stats").</summary>
    internal DockerDocument OpenContainer(ContainerRow row, string? tab = null)
    {
        var key = "docker:container:" + row.Container.Id;
        var document = Show(key, () =>
        {
            var detail = new ContainerDetailViewModel(this, row);
            detail.Initialize();
            return new DockerDocument(this, key, row.Name, L.F("Container {0} ({1})", row.Name, row.Image), detail);
        });
        if (tab is not null && document.Content is ContainerDetailViewModel page)
            page.Tab = tab;
        return document;
    }

    internal void OpenContainer(string idOrName)
    {
        if (Containers.AllRows.FirstOrDefault(r => r.Container.Id.StartsWith(idOrName, StringComparison.Ordinal) || r.Container.Name == idOrName) is { } row)
            OpenContainer(row);
    }

    internal DockerDocument OpenImage(ImageRow row)
    {
        var key = "docker:image:" + row.Image.Id + "|" + row.Image.Reference;
        return Show(key, () =>
        {
            var detail = new ImageDetailViewModel(this, row);
            _ = detail.LoadAsync();
            return new DockerDocument(this, key, row.Image.IsDangling ? row.ShortId : row.Image.Reference, L.F("Image {0}", row.Reference), detail);
        });
    }

    /// <summary>
    /// Claude Code about a container: its state, what the compose file gets wrong for it and its last log lines (secrets
    /// hidden), in the prompt, ready to send.
    /// </summary>
    internal async Task AskClaudeAsync(ContainerRow row)
    {
        var lines = new List<string>();
        try
        {
            await Engine.RunAsync(["logs", "--tail", "60", row.Container.Id], onLine: line =>
            {
                lock (lines)
                    lines.Add(line);
            });
        }
        catch (DockerException ex)
        {
            Report(ex);
        }
        Host.AskClaude(ClaudePrompt(row, lines));
    }

    /// <summary>The prompt about a container, with its last log lines.</summary>
    internal static string ClaudePrompt(ContainerRow row, IEnumerable<string> logLines)
    {
        var c = row.Container;
        var lines = logLines.Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).TakeLast(60).Select(Claude.Tools.Redaction.Text).ToList();
        var prompt = new System.Text.StringBuilder();
        prompt.Append($"The Docker container {c.Name} (image {c.Image}{(c.Project is { } p ? $", compose project {p}, service {c.Service}" : "")}) is {row.StateText.ToLowerInvariant()}.");
        foreach (var problem in row.Problems)
            prompt.Append("\nThe compose file: ").Append(problem.Text);
        if (lines.Count > 0)
            prompt.Append("\nIts last log lines:\n```\n").Append(string.Join("\n", lines)).Append("\n```");
        prompt.Append(row.IsFailing || row.HasProblems ? "\nWhy does it fail, and how do I fix it?" : "\n");
        return prompt.ToString();
    }

    /// <summary>The image a container runs, by the reference it was started with.</summary>
    internal void OpenImage(string reference)
    {
        if (Images.Find(reference) is { } row)
            OpenImage(row);
        else
            Error = L.F("{0} is not a local image any more.", reference);
    }

    internal DockerDocument OpenVolume(VolumeRow row)
    {
        var key = "docker:volume:" + row.Name;
        return Show(key, () =>
        {
            var detail = new VolumeDetailViewModel(this, row);
            _ = detail.LoadAsync();
            return new DockerDocument(this, key, row.TreeName, L.F("Volume {0}", row.Name), detail);
        });
    }

    internal void OpenVolume(string name)
    {
        if (Volumes.AllRows.FirstOrDefault(v => v.Volume.Name == name) is { } row)
            OpenVolume(row);
    }

    internal DockerDocument OpenNetwork(NetworkRow row)
    {
        var key = "docker:network:" + row.Network.Id;
        return Show(key, () =>
        {
            var detail = new NetworkDetailViewModel(this, row);
            _ = detail.LoadAsync();
            return new DockerDocument(this, key, row.Name, L.F("Network {0} ({1})", row.Name, row.Driver), detail);
        });
    }

    /// <summary>A container, image, volume or network that is gone (deleted here or elsewhere) takes its page with it.</summary>
    void CloseGone()
    {
        foreach (var document in Host.Documents.Where(d => d.Explorer == this).ToList())
            if (document.Content switch
                {
                    ContainerDetailViewModel c => !Containers.Contains(c.Row),
                    ImageDetailViewModel i => !Images.Contains(i.Row),
                    VolumeDetailViewModel v => !Volumes.Contains(v.Row),
                    NetworkDetailViewModel n => !Networks.Contains(n.Row),
                    _ => false,
                })
                Host.CloseDocument(document);
    }

    // ---- Actions ------------------------------------------------------------------------------------------------

    /// <summary>start, stop, restart, pause or unpause containers, each row busy meanwhile; rm asks first.</summary>
    internal async Task ActAsync(string verb, IReadOnlyList<ContainerRow> rows)
    {
        if (rows.Count == 0)
            return;
        if (verb == "rm")
        {
            var running = rows.Count(r => r.Container.IsUp);
            var what = rows.Count == 1 ? rows[0].Container.Name : L.F("{0} containers", rows.Count);
            if (!await ConfirmAsync(L.F("Delete {0}?", what),
                    (running > 0 ? (rows.Count == 1 ? L.T("It is running and will be stopped. ") : L.F("{0} of them are running and will be stopped. ", running)) : "")
                    + (rows.Count == 1 ? L.T("Its writable layer goes with it; named volumes stay.") : L.T("Their writable layers go with them; named volumes stay.")),
                    L.T("Delete"), danger: true))
                return;
        }
        var busy = verb switch
        {
            "start" => "Starting…",
            "stop" => "Stopping…",
            "restart" => "Restarting…",
            "pause" => "Pausing…",
            "unpause" => "Resuming…",
            _ => "Deleting…",
        };
        foreach (var row in rows)
            row.BusyText = busy;
        try
        {
            var result = await Engine.ContainersAsync(verb, rows.Select(r => r.Container.Id));
            Report(result, $"{verb} {(rows.Count == 1 ? rows[0].Container.Name : $"{rows.Count} containers")}");
        }
        catch (DockerException ex)
        {
            Report(ex);
        }
        finally
        {
            foreach (var row in rows)
                row.BusyText = null;
        }
        await RefreshContainersAsync();
        if (verb == "rm")
            await RefreshDiskAsync();
    }

    internal async Task<bool> ConfirmAsync(string title, string message, string confirm, bool danger = false)
    {
        var dialog = new ConfirmDialog(title, message, confirm, danger);
        Dialog = dialog;
        try
        {
            return await dialog.Result;
        }
        finally
        {
            if (Dialog == dialog)
                Dialog = null;
        }
    }

    internal async Task<T?> ShowAsync<T>(T dialog) where T : OverlayDialog
    {
        Dialog = dialog;
        try
        {
            return await dialog.Result ? dialog : null;
        }
        finally
        {
            if (Dialog == dialog)
                Dialog = null;
        }
    }

    /// <summary>
    /// Docker Desktop's Run: the optional settings (name, the image's exposed ports, volumes, variables), then
    /// <c>docker run -d</c>; the new container's page opens on its logs.
    /// </summary>
    internal async Task RunImageAsync(string reference)
    {
        var exposed = new List<string>();
        try
        {
            var inspect = await Engine.InspectAsync("image", reference);
            if (inspect.TryGetProperty("Config", out var config) && config.ValueKind == JsonValueKind.Object
                && config.TryGetProperty("ExposedPorts", out var ports) && ports.ValueKind == JsonValueKind.Object)
                exposed.AddRange(ports.EnumerateObject().Select(p => p.Name));
        }
        catch (DockerException)
        {
            // Run without suggested ports.
        }
        if (await ShowAsync(new RunDialog(reference, exposed)) is not { } run)
            return;
        DockerResult result;
        try
        {
            result = await Engine.RunContainerAsync(reference, run.ContainerName, run.PortsToPublish(), run.VolumesToMount(), run.Variables());
        }
        catch (DockerException ex)
        {
            Report(ex);
            return;
        }
        if (!result.Succeeded)
        {
            Report(Engine.Failure($"run {reference}: {result.Message}"));
            await RefreshContainersAsync();
            return;
        }
        var id = result.Output.Split('\n').LastOrDefault()?.Trim() ?? "";
        await RefreshContainersAsync();
        await RefreshDiskAsync();
        if (id.Length > 0)
            OpenContainer(id);
    }

    public void Dispose()
    {
        _disposed = true;
        _refreshTimer.Stop();
        _retryTimer.Stop();
        StopStreams();
        Dialog?.Cancel();
    }
}
