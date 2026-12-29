using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Karvon.ViewModels;

namespace Karvon.Documents;

/// <summary>A page of a preview: its size, and its picture while it is in view.</summary>
public sealed partial class PreviewPage(int number, double width, double height) : ObservableObject
{
    public int Number => number;

    /// <summary>Its size at 100%, in device-independent pixels (a PDF point is 96/72 of one).</summary>
    public double Width { get; internal set; } = width;

    public double Height { get; internal set; } = height;

    [ObservableProperty]
    public partial double DisplayWidth { get; private set; } = width;

    [ObservableProperty]
    public partial double DisplayHeight { get; private set; } = height;

    /// <summary>Drawn while it is in view (or near it); null otherwise, so a long document takes little memory.</summary>
    [ObservableProperty]
    public partial Bitmap? Image { get; internal set; }

    internal bool Wanted { get; set; }

    internal void Scale(double zoom) => (DisplayWidth, DisplayHeight) = (Width * zoom, Height * zoom);
}

/// <summary>
/// A document (PDF, Word, Excel, PowerPoint, OpenDocument, Pages, Visio, EPUB... <see cref="Documents.Extensions"/>) shown in
/// a tab of its own: its pages drawn by MuCraft, each while it is in view, zoomed, and drawn again when the file changes
/// (Claude saved it, or another program did).
/// </summary>
public sealed partial class DocumentPreviewTab : DocumentTab
{
    /// <summary>The pictures' resolution: sharp at up to 150%.</summary>
    public const int Dpi = 144;

    /// <summary>The pages shown at most.</summary>
    public const int MaxPages = 2000;

    readonly string _path;
    readonly Func<string, string?, CancellationToken, Task<string?>>? _askPassword;
    readonly Stack<PreviewPage> _toDraw = [];
    readonly FileSystemWatcher? _watcher;
    readonly DispatcherTimer _changed;
    /// <summary>One at a time: a page drawn, the document opened in its place or let go.</summary>
    readonly SemaphoreSlim _gate = new(1, 1);
    CancellationTokenSource? _loading;
    MuCraft.Document? _document;
    string? _format;
    bool _drawing;
    bool _disposed;

    /// <param name="askPassword">A password-protected file's password, asked of the user; null: such a file is not opened.</param>
    public DocumentPreviewTab(string path, Func<string, string?, CancellationToken, Task<string?>>? askPassword = null)
    {
        if (!Documents.Shows(path))
            throw new ArgumentException($"{path} is no document Karvon shows.", nameof(path));
        _path = path;
        _askPassword = askPassword;
        Kind = DocumentKind.Of(path);
        // A change on disk is shown once it has settled (a save writes in steps).
        _changed = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _changed.Tick += (_, _) =>
        {
            _changed.Stop();
            _ = LoadAsync();
        };
        try
        {
            _watcher = new FileSystemWatcher(Path.GetDirectoryName(path)!, Path.GetFileName(path))
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                EnableRaisingEvents = true,
            };
            _watcher.Changed += (_, _) => Dispatcher.UIThread.Post(Changed);
            _watcher.Created += (_, _) => Dispatcher.UIThread.Post(Changed);
            _watcher.Renamed += (_, _) => Dispatcher.UIThread.Post(Changed);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            _watcher = null;
        }
        _ = LoadAsync();
    }

    public override string Key => _path;

    public override string? ShownFile => _path;

    public override string Title => Path.GetFileName(_path);

    public override string? TabIcon => "material:" + Karvon.Views.MaterialIcons.ForFile(Path.GetFileName(_path));

    /// <summary>Its document engine's kind (the one Claude changes it with), or null for one only shown.</summary>
    public DocumentKind? Kind { get; }

    public string KindText => Documents.KindOf(_path, _format);

    public ObservableCollection<PreviewPage> Pages { get; } = [];

    [ObservableProperty]
    public partial string Status { get; private set; } = "";

    [ObservableProperty]
    public partial bool IsLoading { get; private set; }

    [ObservableProperty]
    public partial double Zoom { get; set; } = 1;

    /// <summary>The widest page as wide as the view (as it opens, until zoomed).</summary>
    [ObservableProperty]
    public partial bool FitWidth { get; set; } = true;

    /// <summary>The view's width, for <see cref="FitWidth"/> (the view sets it).</summary>
    public double ViewportWidth
    {
        get;
        set
        {
            field = value;
            Fit();
        }
    }

    public string ZoomText => $"{Math.Round(Zoom * 100)} %";

    partial void OnZoomChanged(double value)
    {
        OnPropertyChanged(nameof(ZoomText));
        foreach (var page in Pages)
            page.Scale(value);
    }

    partial void OnFitWidthChanged(bool value) => Fit();

    void Fit()
    {
        // The pages' margins (16 at each side) and a vertical scroll bar's room.
        if (FitWidth && ViewportWidth > 64 && Pages.Count > 0)
            Zoom = Math.Clamp(Math.Round((ViewportWidth - 48) / Pages.Max(p => p.Width), 3), 0.25, 4);
    }

    [RelayCommand]
    void ZoomIn()
    {
        FitWidth = false;
        Zoom = Math.Min(4, Math.Round(Zoom * 1.25, 2));
    }

    [RelayCommand]
    void ZoomOut()
    {
        FitWidth = false;
        Zoom = Math.Max(0.25, Math.Round(Zoom / 1.25, 2));
    }

    [RelayCommand]
    void ActualSize()
    {
        FitWidth = false;
        Zoom = 1;
    }

    [RelayCommand]
    void FitToWidth() => FitWidth = true;

    [RelayCommand]
    Task ReloadAsync() => LoadAsync();

    /// <summary>The file in the program the system opens it with (LibreOffice, Word, a PDF reader).</summary>
    [RelayCommand]
    void OpenExternally() => Services.DesktopShell.Open(_path);

    void Changed()
    {
        if (_disposed)
            return;
        _changed.Stop();
        _changed.Start();
    }

    /// <summary>The file read again (a copy of it, so it may be written meanwhile), its pages' sizes known (each is drawn once it is in view).</summary>
    public async Task LoadAsync()
    {
        if (_disposed)
            return;
        _loading?.Cancel();
        var cts = _loading = new CancellationTokenSource();
        var ct = cts.Token;
        IsLoading = true;
        Status = L.F("Opening {0}...", Title);
        MuCraft.Document? document = null;
        try
        {
            document = await Documents.OpenAsync(_path, _askPassword, ct);
            if (document is null)
            {
                Status = L.F("{0} is protected with a password: it was not given.", Title);
                return;
            }
            var opened = document;
            var count = opened.PageCount;
            // Its pages' sizes, in points (a page is laid out as the document opens).
            var sizes = await Task.Run(() => Enumerable.Range(0, Math.Min(count, MaxPages)).Select(i =>
            {
                using var page = opened[i];
                return (Width: (double)page.Width, Height: (double)page.Height);
            }).ToList(), ct);
            ct.ThrowIfCancellationRequested();
            // The new pages in place of the old ones: what was drawn goes, what is in view is drawn again.
            await _gate.WaitAsync(ct);
            try
            {
                Release();
                (_document, document) = (document, null);
                _format = opened.Format;
            }
            finally
            {
                _gate.Release();
            }
            OnPropertyChanged(nameof(KindText));
            _toDraw.Clear();
            var pages = sizes.Select((s, i) => new PreviewPage(i + 1, s.Width * 96 / 72, s.Height * 96 / 72)).ToList();
            foreach (var page in pages)
                page.Scale(Zoom);
            Pages.Clear();
            foreach (var page in pages)
                Pages.Add(page);
            Fit();
            Status = count > MaxPages ? L.F("{0} pages (the first {1} shown)", count, MaxPages) : count == 1 ? L.T("1 page") : L.F("{0} pages", count);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is MuCraft.MuCraftException or InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            Status = L.F("{0} could not be shown: {1}", Title, ex.Message);
        }
        finally
        {
            document?.Dispose();
            if (_loading == cts)
                IsLoading = false;
        }
    }

    /// <summary>A page came into view: drawn (the latest first, as the view scrolls).</summary>
    public void Show(PreviewPage page)
    {
        page.Wanted = true;
        if (page.Image is not null)
            return;
        _toDraw.Push(page);
        if (!_drawing)
            _ = DrawAsync();
    }

    /// <summary>A page went out of view: its picture goes.</summary>
    public void Hide(PreviewPage page)
    {
        page.Wanted = false;
        var image = page.Image;
        page.Image = null;
        image?.Dispose();
    }

    async Task DrawAsync()
    {
        _drawing = true;
        try
        {
            while (!_disposed && _toDraw.TryPop(out var page))
            {
                if (!page.Wanted || page.Image is not null || _document is null || !Pages.Contains(page))
                    continue;
                byte[]? png = null;
                string? problem = null;
                await _gate.WaitAsync();
                try
                {
                    if (_document is { } document)
                        (png, problem) = await Task.Run(() =>
                        {
                            try
                            {
                                using var drawn = document[page.Number - 1];
                                using var pixmap = drawn.Render(Dpi, 0, false, true, null);
                                return (pixmap.Encode("png", 0), (string?)null);
                            }
                            catch (MuCraft.MuCraftException ex)
                            {
                                return (null, ex.Message);
                            }
                        });
                }
                finally
                {
                    _gate.Release();
                }
                if (png is null)
                {
                    if (problem is not null)
                        Status = L.F("Page {0} could not be drawn: {1}", page.Number, problem);
                    continue;
                }
                using var stream = new MemoryStream(png);
                var image = new Bitmap(stream);
                if (!page.Wanted || !Pages.Contains(page) || _disposed)
                {
                    image.Dispose();
                    continue;
                }
                // The size it is drawn at (a page turned is wider than its media box says).
                var width = page.Width;
                (page.Width, page.Height) = (image.PixelSize.Width * 96.0 / Dpi, image.PixelSize.Height * 96.0 / Dpi);
                page.Scale(Zoom);
                page.Image = image;
                if (Math.Abs(width - page.Width) > 1)
                    Fit();
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException or ArgumentException or ObjectDisposedException)
        {
        }
        finally
        {
            _drawing = false;
        }
    }

    /// <summary>What was drawn, and the document (with no page being drawn: under <see cref="_gate"/>, or once it is free).</summary>
    void Release()
    {
        foreach (var page in Pages)
        {
            page.Image?.Dispose();
            page.Image = null;
        }
        _document?.Dispose();
        _document = null;
    }

    public override void Dispose()
    {
        _disposed = true;
        _loading?.Cancel();
        _changed.Stop();
        _watcher?.Dispose();
        foreach (var page in Pages)
        {
            page.Image?.Dispose();
            page.Image = null;
        }
        // The document goes once the page being drawn is.
        _ = Task.Run(async () =>
        {
            await _gate.WaitAsync();
            _document?.Dispose();
            _document = null;
            _gate.Release();
        });
        base.Dispose();
    }
}
