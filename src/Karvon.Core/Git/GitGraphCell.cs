using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Karvon.Git;

/// <summary>A row's part of the history's graph: its lines down and the commit's dot, in its lanes' colors.</summary>
public sealed class GitGraphCell : Control
{
    public const double LaneWidth = 18;

    // The design's lanes: soft blue, amber, green first.
    static readonly Color[] Palette =
    [
        Karvon.Views.KarvonTheme.Color("#6E9CF2"), Karvon.Views.KarvonTheme.Color("#D4A657"), Karvon.Views.KarvonTheme.Color("#6CB58A"), Karvon.Views.KarvonTheme.Color("#C586C0"),
        Karvon.Views.KarvonTheme.Color("#E5636E"), Karvon.Views.KarvonTheme.Color("#4EC9B0"), Karvon.Views.KarvonTheme.Color("#CE9178"), Karvon.Views.KarvonTheme.Color("#B5CEA8"),
    ];

    public static readonly StyledProperty<GitGraphRow?> RowProperty = AvaloniaProperty.Register<GitGraphCell, GitGraphRow?>(nameof(Row));

    public static readonly StyledProperty<bool> IsMergeProperty = AvaloniaProperty.Register<GitGraphCell, bool>(nameof(IsMerge));

    public static readonly StyledProperty<bool> IsHeadProperty = AvaloniaProperty.Register<GitGraphCell, bool>(nameof(IsHead));

    static GitGraphCell() => AffectsRender<GitGraphCell>(RowProperty, IsMergeProperty, IsHeadProperty);

    public GitGraphRow? Row
    {
        get => GetValue(RowProperty);
        set => SetValue(RowProperty, value);
    }

    public bool IsMerge
    {
        get => GetValue(IsMergeProperty);
        set => SetValue(IsMergeProperty, value);
    }

    /// <summary>The checked-out commit: its dot is ringed.</summary>
    public bool IsHead
    {
        get => GetValue(IsHeadProperty);
        set => SetValue(IsHeadProperty, value);
    }

    static double X(int lane) => LaneWidth / 2 + lane * LaneWidth + 4;

    static IBrush Brush(int color) => new SolidColorBrush(Palette[color % Palette.Length]);

    public override void Render(DrawingContext context)
    {
        if (Row is not { } row)
            return;
        var h = Bounds.Height;
        var middle = h / 2;
        foreach (var line in row.Top)
            Line(context, line, 0, middle);
        foreach (var line in row.Bottom)
            Line(context, line, middle, h);
        var center = new Point(X(row.Lane), middle);
        var brush = Brush(row.Color);
        // The design's commits: rings on the lane; the checked-out one with a dot in it, a merge smaller.
        var ring = new SolidColorBrush(Karvon.Views.KarvonTheme.Color("#222225"));
        if (IsMerge)
            context.DrawEllipse(ring, new Pen(brush, 2), center, 4, 4);
        else
            context.DrawEllipse(ring, new Pen(brush, 2), center, 5.5, 5.5);
        if (IsHead)
            context.DrawEllipse(brush, null, center, 2.5, 2.5);
    }

    static void Line(DrawingContext context, GitGraphLine line, double y1, double y2)
    {
        var pen = new Pen(Brush(line.Color), 2);
        Point from = new(X(line.From), y1), to = new(X(line.To), y2);
        if (line.From == line.To)
        {
            context.DrawLine(pen, from, to);
            return;
        }
        // A lane joining or leaving another: a curve, as Git Graph draws it.
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(from, false);
            g.CubicBezierTo(new Point(from.X, (y1 + y2) / 2), new Point(to.X, (y1 + y2) / 2), to);
            g.EndFigure(false);
        }
        context.DrawGeometry(null, pen, geometry);
    }
}
