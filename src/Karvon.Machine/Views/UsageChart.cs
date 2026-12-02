using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Karvon.Machine.Views;

/// <summary>The last looks' shares (0 to 100) as a line over its filled area, the newest at the right.</summary>
public sealed class UsageChart : Control
{
    public static readonly StyledProperty<IReadOnlyList<double>?> ValuesProperty = AvaloniaProperty.Register<UsageChart, IReadOnlyList<double>?>(nameof(Values));

    public static readonly StyledProperty<IBrush?> StrokeProperty = AvaloniaProperty.Register<UsageChart, IBrush?>(nameof(Stroke), new SolidColorBrush(Karvon.Views.KarvonTheme.Color("#4DAAFC")));

    /// <summary>How many looks fill its width.</summary>
    public int Length { get; set; } = 120;

    static UsageChart() => AffectsRender<UsageChart>(ValuesProperty, StrokeProperty);

    public IReadOnlyList<double>? Values
    {
        get => GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    public IBrush? Stroke
    {
        get => GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != ValuesProperty)
            return;
        if (change.OldValue is INotifyCollectionChanged old)
            old.CollectionChanged -= OnChanged;
        if (change.NewValue is INotifyCollectionChanged now)
            now.CollectionChanged += OnChanged;
    }

    void OnChanged(object? sender, NotifyCollectionChangedEventArgs e) => InvalidateVisual();

    public override void Render(DrawingContext context)
    {
        // The design's chart: the shares at the left, the time under it, the newest at the right with a dot.
        const double Left = 40, Top = 6, Bottom = 20;
        var (width, height) = (Math.Max(0, Bounds.Width - Left), Math.Max(0, Bounds.Height - Top - Bottom));
        var grid = new Pen(new SolidColorBrush(Karvon.Views.KarvonTheme.Color("#38383E")), 1);
        var dim = new SolidColorBrush(Karvon.Views.KarvonTheme.Color("#75757D"));
        FormattedText Label(string text) => new(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 11, dim);
        for (var i = 0; i <= 4; i++)
        {
            var y = Top + height * i / 4;
            context.DrawLine(grid, new Point(Left, Math.Round(y) + 0.5), new Point(Left + width, Math.Round(y) + 0.5));
            var label = Label($"{100 - i * 25}%");
            context.DrawText(label, new Point(Left - 8 - label.Width, y - label.Height / 2));
        }
        var ago = Label(L.T("5 min ago"));
        context.DrawText(ago, new Point(Left, Top + height + 4));
        var now = Label(L.T("now"));
        context.DrawText(now, new Point(Left + width - now.Width, Top + height + 4));
        if (Values is not { Count: > 1 } values || Stroke is not ISolidColorBrush stroke)
            return;
        var step = width / Math.Max(1, Length - 1);
        var start = Left + width - step * (values.Count - 1);
        var points = values.Select((v, i) => new Point(start + i * step, Top + height - Math.Clamp(v, 0, 100) / 100 * height)).ToList();
        var line = new StreamGeometry();
        using (var g = line.Open())
        {
            g.BeginFigure(points[0], false);
            foreach (var p in points.Skip(1))
                g.LineTo(p);
        }
        var area = new StreamGeometry();
        using (var g = area.Open())
        {
            g.BeginFigure(new Point(points[0].X, Top + height), true);
            foreach (var p in points)
                g.LineTo(p);
            g.LineTo(new Point(points[^1].X, Top + height));
        }
        context.DrawGeometry(new SolidColorBrush(stroke.Color, 0.16), null, area);
        context.DrawGeometry(null, new Pen(stroke, 1.8, lineJoin: PenLineJoin.Round), line);
        context.DrawEllipse(stroke, null, points[^1], 3.5, 3.5);
    }
}
