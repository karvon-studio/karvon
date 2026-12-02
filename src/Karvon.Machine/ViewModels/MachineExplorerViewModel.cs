using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Karvon.ViewModels;

namespace Karvon.Machine.ViewModels;

/// <summary>What This Computer asks of Karvon.</summary>
public interface IMachineHost
{
    Task<bool?> ConfirmAsync(string title, string message);

    void OpenUrl(string url);

    /// <summary>The explorer shows: what it lists is read again as it goes.</summary>
    bool IsShown { get; }

    IEnumerable<DocumentTab> Documents { get; }

    void ShowDocument(DocumentTab document);

    /// <summary>A file in Karvon's editor (what is not a picture, a video or a sound).</summary>
    void OpenFile(string path);
}

/// <summary>A section of the explorer (Ports, Processes, Resources): how much there is, and its page when it is chosen.</summary>
public sealed partial class MachineSection(MachineExplorerViewModel explorer, string id, string title, string icon, string description) : ObservableObject
{
    public string Id { get; } = id;

    public string Title { get; } = title;

    public string Icon { get; } = icon;

    public string Description { get; } = description;

    /// <summary>"44", "312", "12% CPU": after its title.</summary>
    [ObservableProperty]
    public partial string Detail { get; set; } = "";

    [RelayCommand]
    public void Open() => explorer.Open(this);
}

/// <summary>A section's page in the document well (as Docker Desktop's Containers): the explorer keeps it.</summary>
public sealed class MachineDocument(MachineExplorerViewModel explorer, MachineSection section, object page) : DocumentTab
{
    public MachineExplorerViewModel Explorer { get; } = explorer;

    public MachineSection Section { get; } = section;

    /// <summary>Its page: <see cref="PortsPage"/>, <see cref="ProcessesPage"/>, <see cref="ResourcesPage"/> or <see cref="DisksPage"/>.</summary>
    public object Content { get; } = page;

    public override string Key => "machine:" + Section.Id;

    public override string Title => L.T(Section.Title);

    public override string ToolTip => L.F("This Computer: {0}", L.T(Section.Title));
}

/// <summary>
/// This Computer's explorer: its sections (the ports it listens on, its processes, what it uses), each opening its page
/// in the document well; all of it read again every few seconds while the explorer or a page shows.
/// </summary>
public sealed partial class MachineExplorerViewModel : ObservableObject, IDisposable
{
    readonly IMachineHost _host;
    readonly DispatcherTimer _timer;
    readonly ProcessSampler _processes = new();
    readonly ResourceSampler _resources = new();
    bool _refreshing;
    IReadOnlyList<Volume> _volumes = [];
    DateTime _volumesAt;

    public MachineExplorerViewModel(IMachineHost host)
    {
        _host = host;
        Ports = new PortsPage(this);
        Processes = new ProcessesPage(this);
        Resources = new ResourcesPage();
        Disks = new DisksPage(this);
        Sections =
        [
            new(this, "ports", L.T("Ports"), "ToolPorts", L.T("The ports this computer listens on, each with the process that holds it.")),
            new(this, "processes", L.T("Processes"), "Processes", L.T("What runs on this computer: the CPU and memory each process uses.")),
            new(this, "resources", L.T("Resources"), "Activity", L.T("The CPU, memory, disks and network of this computer.")),
            new(this, "disks", L.T("Disks"), "Disk", L.T("Its disks, and their files: browsed, measured, pictures, videos and sounds opened in Karvon.")),
        ];
        ListPorts = Listening.All;
        SampleProcesses = _processes.Sample;
        SampleResources = _resources.Sample;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        _timer.Tick += async (_, _) =>
        {
            if (_host.IsShown || _host.Documents.OfType<MachineDocument>().Any())
                await RefreshAsync();
        };
        _timer.Start();
    }

    internal IMachineHost Host => _host;

    public IReadOnlyList<MachineSection> Sections { get; }

    public PortsPage Ports { get; }

    public ProcessesPage Processes { get; }

    public ResourcesPage Resources { get; }

    public DisksPage Disks { get; }

    /// <summary>How the machine is read (the tests' own).</summary>
    internal Func<IReadOnlyList<ListeningPort>> ListPorts { get; set; }

    internal Func<IReadOnlyList<ProcessInfo>> SampleProcesses { get; set; }

    internal Func<IReadOnlyList<ProcessInfo>, ResourceUsage> SampleResources { get; set; }

    /// <summary>The disks' file systems (lsblk): read again every few refreshes, they change seldom.</summary>
    internal Func<IReadOnlyList<Volume>> ListVolumes { get; set; } = Volumes.Read;

    /// <summary>A disk not mounted, mounted (udisks); why not, when it was not.</summary>
    internal Func<string, CancellationToken, Task<string?>> MountVolume { get; set; } = Volumes.MountAsync;

    /// <summary>The disks' file systems read again at the next refresh (one was mounted).</summary>
    internal void ForgetVolumes() => _volumesAt = default;

    /// <summary>The explorer's foot: what the machine uses now.</summary>
    [ObservableProperty]
    public partial string CpuText { get; set; } = "";

    [ObservableProperty]
    public partial string MemoryText { get; set; } = "";

    [ObservableProperty]
    public partial string UptimeText { get; set; } = "";

    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (_refreshing)
            return;
        _refreshing = true;
        try
        {
            var readVolumes = DateTime.UtcNow - _volumesAt > TimeSpan.FromSeconds(10);
            var (ports, processes, resources, volumes) = await Task.Run(() =>
            {
                var ports = ListPorts();
                var processes = SampleProcesses();
                return (ports, processes, SampleResources(processes), readVolumes ? ListVolumes() : null);
            });
            if (volumes is not null)
                (_volumes, _volumesAt) = (volumes, DateTime.UtcNow);
            Ports.Update(ports);
            Processes.Update(processes, ports, resources);
            Resources.Update(resources);
            Disks.Update(resources.Disks, _volumes);
            Sections[0].Detail = ports.Select(p => (p.Protocol, p.Port, p.Pid)).Distinct().Count().ToString(System.Globalization.CultureInfo.InvariantCulture);
            Sections[1].Detail = processes.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
            Sections[2].Detail = L.F("{0:0}% CPU", resources.Cpu.Total);
            Sections[3].Detail = resources.Disks.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
            CpuText = L.F("CPU {0:0}% of {1} cores", resources.Cpu.Total, Environment.ProcessorCount);
            MemoryText = resources.Memory.Total > 0
                ? L.F("Memory {0} of {1}", ResourceSampler.Bytes(resources.Memory.Used), ResourceSampler.Bytes(resources.Memory.Total)) : "";
            UptimeText = L.F("Up {0}", ResourcesPage.TookShown(resources.Uptime));
        }
        finally
        {
            _refreshing = false;
        }
    }

    /// <summary>A section's page, in front in the document well (the one it had, when it is still open).</summary>
    public void Open(MachineSection section)
    {
        var document = _host.Documents.OfType<MachineDocument>().FirstOrDefault(d => d.Section == section)
            ?? new MachineDocument(this, section, section.Id switch
            {
                "ports" => Ports,
                "processes" => Processes,
                "disks" => Disks,
                _ => (object)Resources,
            });
        _host.ShowDocument(document);
        _ = RefreshAsync();
    }

    /// <summary>A file opened: a picture, a video or a sound in a page of its own (the one it has, when open), the rest in the editor.</summary>
    public void OpenFile(string path)
    {
        if (Files.KindOf(path) is FileKind.Other or FileKind.Folder)
        {
            _host.OpenFile(path);
            return;
        }
        _host.ShowDocument(_host.Documents.OfType<MachineFileDocument>().FirstOrDefault(d => d.Key == path) ?? DocumentFor(path));
    }

    /// <summary>A picture's, a video's or a sound's page (Solution Explorer's opened file's too).</summary>
    public DocumentTab DocumentFor(string path)
    {
        if (Files.KindOf(path) == FileKind.Image)
            return new MachineFileDocument(path, new ImagePage(path));
        var media = new MediaPage(path);
        var document = new MachineFileDocument(path, media);
        // From the mini player: its page in front, opened again (on the same player) when it was closed.
        media.Reveal = () =>
        {
            if (media.IsPageClosed)
            {
                media.PageOpened();
                document = new MachineFileDocument(path, media);
            }
            _host.ShowDocument(document);
        };
        return document;
    }

    /// <summary>A process ended; why not, when it could not be (in Karvon's language <paramref name="forUser"/>, else in English for Claude).</summary>
    internal static string? StopProcess(int pid, bool forUser = false)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            process.Kill();
            process.WaitForExit(3000);
            return null;
        }
        catch (ArgumentException)
        {
            // Gone already.
            return null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
        {
            return forUser ? L.F("Process {0} could not be stopped: {1}", pid, ex.Message) : $"Process {pid} could not be stopped: {ex.Message}";
        }
    }

    public void Dispose() => _timer.Stop();
}
