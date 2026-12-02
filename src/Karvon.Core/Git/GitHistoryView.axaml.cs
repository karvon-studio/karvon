using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Media;
using Karvon.Ui;

namespace Karvon.Git;

/// <summary>A repository's or a file's history (see <see cref="GitHistoryViewModel"/>): more commits load at the end of the list; a file opens as a diff.</summary>
public partial class GitHistoryView : UserControl
{
    GitHistoryViewModel? _vm;

    public GitHistoryView()
    {
        InitializeComponent();
        CommitList.AddHandler(ScrollViewer.ScrollChangedEvent, (_, _) => LoadMoreAtTheEnd());
        // A commit selected from elsewhere (Blame) comes into view.
        CommitList.SelectionChanged += (_, _) =>
        {
            if (CommitList.SelectedItem is { } row)
                CommitList.ScrollIntoView(row);
        };
        FileList.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && FileList.SelectedItem is GitCommitFile file)
                _vm?.OpenFileCommand.Execute(file);
        };
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null)
            _vm.CopyRequested -= Copy;
        _vm = DataContext as GitHistoryViewModel;
        if (_vm is not null)
            _vm.CopyRequested += Copy;
    }

    void Copy(string text) => ExplorerViews.Copy(this, text);

    void LoadMoreAtTheEnd()
    {
        if (_vm is { HasMore: true } && CommitList.Scroll is ScrollViewer scroll && scroll.Offset.Y + scroll.Viewport.Height >= scroll.Extent.Height - 200)
            _ = _vm.LoadMoreAsync();
    }

    void OnFileDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (FileList.SelectedItem is GitCommitFile file)
            _vm?.OpenFileCommand.Execute(file);
    }
}

/// <summary>How the history's refs and files look.</summary>
public static class GitHistoryConverters
{
    public static readonly IValueConverter IsRemote = new FuncValueConverter<GitRefKind, bool>(k => k == GitRefKind.Remote);

    public static readonly IValueConverter IsTag = new FuncValueConverter<GitRefKind, bool>(k => k == GitRefKind.Tag);

    public static readonly IValueConverter IsNotTag = new FuncValueConverter<GitRefKind, bool>(k => k != GitRefKind.Tag);

    public static readonly IValueConverter LetterBrush = new FuncValueConverter<string, IBrush>(letter => new SolidColorBrush(Karvon.Views.KarvonTheme.Color(letter switch
    {
        "A" => "#4FB97F",
        "D" => "#E5636E",
        "R" or "C" => "#5B8DEF",
        _ => "#E0B341",
    })));

    public static readonly IValueConverter HasRest = new FuncValueConverter<string?, bool>(m => (m ?? "").Trim().Contains('\n'));

    public static readonly IValueConverter HeadWeight = new FuncValueConverter<bool, FontWeight>(head => head ? FontWeight.SemiBold : FontWeight.Normal);

    /// <summary>A message's first line (its subject), and the rest of it.</summary>
    public static readonly IValueConverter FirstLine = new FuncValueConverter<string?, string>(m => (m ?? "").Split('\n')[0].Trim());

    public static readonly IValueConverter RestLines = new FuncValueConverter<string?, string>(m =>
        (m ?? "").IndexOf('\n') is var i and >= 0 ? m![(i + 1)..].Trim() : "");

    /// <summary>An author's initials and the color of the circle they are in (the same for the same name).</summary>
    public static readonly IValueConverter Initials = new FuncValueConverter<string?, string>(name =>
        string.Concat((name ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(w => char.ToUpperInvariant(w[0]))));

    static readonly string[] AvatarColors = ["#5C6BC0", "#B07A4F", "#8E5D7A", "#4F8A78", "#5A7FB0", "#6E8B4E", "#9A6FB0", "#B0605F"];

    public static readonly IValueConverter AvatarBrush = new FuncValueConverter<string?, IBrush>(name =>
        new SolidColorBrush(Karvon.Views.KarvonTheme.Color(AvatarColors[(int)((uint)(name ?? "").Aggregate(17, (h, c) => h * 31 + c) % AvatarColors.Length)])));

    public static readonly IValueConverter FileName = new FuncValueConverter<string?, string>(p => System.IO.Path.GetFileName(p ?? ""));

    public static readonly IValueConverter FileFolder = new FuncValueConverter<string?, string>(p => System.IO.Path.GetDirectoryName(p ?? "")?.Replace('\\', '/') ?? "");

    public static readonly IValueConverter FileIcon = new FuncValueConverter<string?, object?>(p =>
        Views.IconConverter.Instance.Convert("material:" + Views.MaterialIcons.ForFile(System.IO.Path.GetFileName(p ?? "")), typeof(object), null,
            System.Globalization.CultureInfo.InvariantCulture));
}
