using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Karvon.ViewModels;

namespace Karvon.Views;

/// <summary>
/// Go To All (Ctrl+T), as the design draws it: one box that finds the solution's files, its code's declarations, the
/// menu's commands and the settings; its kinds as filters (Tab goes to the next one), what is chosen shown at the right.
/// </summary>
public partial class SearchPalette : UserControl
{
    static readonly string[] Kinds = ["All", "Files", "Code", "Commands", "Settings"];

    readonly MainViewModel _vm;
    IReadOnlyList<SearchHit> _hits = [];
    string _filter = "All";
    CancellationTokenSource? _search;

    /// <summary>For the designer and XAML loading.</summary>
    public SearchPalette() : this(null!)
    {
    }

    public SearchPalette(MainViewModel vm)
    {
        _vm = vm;
        InitializeComponent();
        Query.TextChanged += (_, _) => Search();
        Query.AddHandler(KeyDownEvent, OnQueryKeyDown, RoutingStrategies.Tunnel);
        Results.SelectionChanged += (_, _) => ShowPreview();
        Results.AddHandler(DoubleTappedEvent, (_, _) => OpenSelected(), RoutingStrategies.Bubble);
        Results.AddHandler(KeyDownEvent, OnQueryKeyDown, RoutingStrategies.Tunnel);
        FillFilters();
        ShowPreview();
    }

    /// <summary>Raised when it goes (Esc, a click outside it, or something opened).</summary>
    public event Action? Closed;

    public string Text
    {
        get => Query.Text ?? "";
        set => Query.Text = value;
    }

    public void FocusQuery() => Query.Focus();

    /// <summary>The search, a little after the typing stops; the list refilled with what it found.</summary>
    void Search()
    {
        _search?.Cancel();
        var cts = _search = new CancellationTokenSource();
        var text = Text;
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                await Task.Delay(120, cts.Token);
                var hits = _vm is null ? [] : await _vm.SearchEverythingAsync(text, cts.Token);
                if (cts.IsCancellationRequested)
                    return;
                _hits = hits;
                Refill();
            }
            catch (OperationCanceledException)
            {
            }
        });
    }

    /// <summary>The search, now (for tests and for opening it with a text).</summary>
    public async Task SearchNowAsync()
    {
        _search?.Cancel();
        _hits = _vm is null ? [] : await _vm.SearchEverythingAsync(Text, CancellationToken.None);
        Refill();
    }

    public IReadOnlyList<SearchHit> Shown => Results.Items.OfType<SearchHit>().ToList();

    public string Filter
    {
        get => _filter;
        set
        {
            _filter = value;
            Refill();
        }
    }

    void FillFilters()
    {
        Filters.Children.Clear();
        foreach (var kind in Kinds)
        {
            var count = kind == "All" ? _hits.Count : _hits.Count(h => h.Category == kind);
            var label = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 7 };
            label.Children.Add(new TextBlock { Text = L.T(kind) });
            if (kind != "All" && count > 0)
                label.Children.Add(new TextBlock { Text = count.ToString(System.Globalization.CultureInfo.InvariantCulture), Foreground = new Avalonia.Media.SolidColorBrush(Karvon.Views.KarvonTheme.Color("#75757D")) });
            var button = new ToggleButton { Classes = { "filter" }, Content = label, IsChecked = kind == _filter, Tag = kind, Focusable = false };
            button.Click += (_, _) =>
            {
                Filter = kind;
                Query.Focus();
            };
            Filters.Children.Add(button);
        }
    }

    void Refill()
    {
        FillFilters();
        var items = new List<object>();
        foreach (var kind in Kinds.Skip(1).Where(k => _filter == "All" || k == _filter))
        {
            var hits = _hits.Where(h => h.Category == kind).Take(_filter == "All" ? 6 : 40).ToList();
            if (hits.Count == 0)
                continue;
            items.Add(new SearchGroupHeader(L.T(kind.ToUpperInvariant())));
            items.AddRange(hits);
        }
        Results.ItemsSource = items;
        Results.SelectedItem = items.OfType<SearchHit>().FirstOrDefault();
        Summary.Text = Text.Length == 0 ? "" : _hits.Count == 0 ? L.T("Nothing found") : L.F("{0} found", _hits.Count);
        Dispatcher.UIThread.Post(() =>
        {
            foreach (var header in items.OfType<SearchGroupHeader>())
                if (Results.ContainerFromItem(header) is ListBoxItem container)
                {
                    container.IsEnabled = false;
                    container.Focusable = false;
                }
        }, DispatcherPriority.Loaded);
    }

    void OnQueryKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                Closed?.Invoke();
                break;
            case Key.Down or Key.Up:
                Move(e.Key == Key.Down ? 1 : -1);
                break;
            case Key.Enter:
                OpenSelected();
                break;
            case Key.Tab:
                var next = (Array.IndexOf(Kinds, _filter) + (e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? Kinds.Length - 1 : 1)) % Kinds.Length;
                Filter = Kinds[next];
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    /// <summary>The next hit (or the one before), over the groups' names.</summary>
    void Move(int by)
    {
        var items = Results.Items.Cast<object>().ToList();
        var at = Results.SelectedIndex;
        for (var i = at + by; i >= 0 && i < items.Count; i += by)
            if (items[i] is SearchHit)
            {
                Results.SelectedIndex = i;
                Results.ScrollIntoView(i);
                return;
            }
    }

    void OpenSelected()
    {
        if (Results.SelectedItem is not SearchHit hit)
            return;
        Closed?.Invoke();
        hit.Open();
    }

    void ShowPreview()
    {
        var hit = Results.SelectedItem as SearchHit;
        PreviewIcon.Content = hit?.Icon is { } icon ? IconConverter.Instance.Convert(icon, typeof(object), null, System.Globalization.CultureInfo.InvariantCulture) : null;
        PreviewTitle.Text = hit?.Title ?? (Text.Length == 0 ? L.T("Type to search") : "");
        PreviewDetail.Text = hit?.Detail ?? (Text.Length == 0 ? L.T("Files, code, commands and settings") : "");
        PreviewCode.Text = hit is null ? "" : hit.PreviewFile is { } file ? Excerpt(file, hit.PreviewLine) : hit.PreviewText ?? "";
    }

    /// <summary>The file's lines around the one found (its first ones for a file), numbered.</summary>
    static string Excerpt(string file, int line)
    {
        try
        {
            var first = Math.Max(1, line - 3);
            var lines = File.ReadLines(file).Skip(first - 1).Take(22).ToList();
            var width = (first + lines.Count).ToString(System.Globalization.CultureInfo.InvariantCulture).Length;
            return string.Join('\n', lines.Select((text, i) => $"{(first + i).ToString(System.Globalization.CultureInfo.InvariantCulture).PadLeft(width)}  {text.Replace("\t", "    ")}"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }
}
