using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;

namespace Karvon.Editor;

/// <summary>What the debug adornments need to know about the document they decorate.</summary>
public interface IDebugLineSource
{
    IReadOnlyCollection<int> BreakpointLines { get; }
    bool? IsBreakpointVerified(int line);
    int? ExecutionLine { get; }
    void ToggleBreakpoint(int line);

    /// <summary>A breakpoint's settings: its glyph says them (a condition's plus, a logpoint's diamond, an off one hollow).</summary>
    Debugging.BreakpointSettings BreakpointSettingsAt(int line) => Debugging.BreakpointSettings.Default;

    /// <summary>A breakpoint's menu (right-click on it): its conditions and actions, off, deleted.</summary>
    void ShowBreakpointMenu(int line, Control target)
    {
    }
}

/// <summary>Visual Studio's indicator margin: red breakpoint dots and the yellow current-statement arrow.</summary>
public sealed class BreakpointMargin(IDebugLineSource source) : AbstractMargin
{
    static readonly IBrush MarginBrush = new SolidColorBrush(Karvon.Views.KarvonTheme.Color("#2B2B2F"));
    static readonly IBrush BreakpointBrush = new SolidColorBrush(Karvon.Views.KarvonTheme.Color("#E5484D"));
    static readonly IPen BreakpointPen = new Pen(new SolidColorBrush(Karvon.Views.KarvonTheme.Color("#E5484D")), 1.5);
    static readonly IBrush ArrowBrush = new SolidColorBrush(Karvon.Views.KarvonTheme.Color("#E0B341"));
    static readonly IPen ArrowPen = new Pen(new SolidColorBrush(Karvon.Views.KarvonTheme.Color("#8A6A20")), 1);
    static readonly IPen PlusPen = new Pen(Brushes.White, 1.6);

    protected override Size MeasureOverride(Size availableSize) => new(18, 0);

    protected override void OnTextViewChanged(TextView? oldTextView, TextView? newTextView)
    {
        if (oldTextView is not null)
            oldTextView.VisualLinesChanged -= OnVisualLinesChanged;
        base.OnTextViewChanged(oldTextView, newTextView);
        if (newTextView is not null)
            newTextView.VisualLinesChanged += OnVisualLinesChanged;
        InvalidateVisual();
    }

    void OnVisualLinesChanged(object? sender, EventArgs e) => InvalidateVisual();

    public override void Render(DrawingContext dc)
    {
        dc.FillRectangle(MarginBrush, new Rect(Bounds.Size));
        var view = TextView;
        if (view is null || !view.VisualLinesValid)
            return;
        var breakpoints = source.BreakpointLines;
        var execution = source.ExecutionLine;
        foreach (var visual in view.VisualLines)
        {
            var line = visual.FirstDocumentLine.LineNumber;
            // Beside the line's code (below its code lens's row, when it has one).
            var top = EditorHost.CodeTop(visual) - view.VerticalOffset;
            var height = EditorHost.FirstRowHeight(visual, view.DefaultLineHeight);
            var center = new Point(9, top + height / 2);
            if (breakpoints.Contains(line))
            {
                var settings = source.BreakpointSettingsAt(line);
                if (settings.IsLogpoint)
                {
                    // A tracepoint's diamond, as in VS: it logs and goes on.
                    var diamond = new StreamGeometry();
                    using (var ctx = diamond.Open())
                    {
                        ctx.BeginFigure(new Point(center.X, center.Y - 6.5), true);
                        ctx.LineTo(new Point(center.X + 6.5, center.Y));
                        ctx.LineTo(new Point(center.X, center.Y + 6.5));
                        ctx.LineTo(new Point(center.X - 6.5, center.Y));
                        ctx.EndFigure(true);
                    }
                    dc.DrawGeometry(settings.Enabled ? BreakpointBrush : null, settings.Enabled ? null : BreakpointPen, diamond);
                }
                // Hollow when off, or until the debugger confirms the breakpoint binds to code, like VS.
                else if (!settings.Enabled || source.IsBreakpointVerified(line) == false)
                    dc.DrawEllipse(null, BreakpointPen, center, 5.5, 5.5);
                else
                    dc.DrawEllipse(BreakpointBrush, null, center, 6.5, 6.5);
                if (settings.HasConditions && settings.Enabled)
                {
                    // A condition's white plus on it.
                    dc.DrawLine(PlusPen, new Point(center.X - 3.5, center.Y), new Point(center.X + 3.5, center.Y));
                    dc.DrawLine(PlusPen, new Point(center.X, center.Y - 3.5), new Point(center.X, center.Y + 3.5));
                }
            }
            if (execution == line)
            {
                var arrow = new StreamGeometry();
                using (var ctx = arrow.Open())
                {
                    // Smaller than the dot so a breakpoint underneath stays visible, as in VS.
                    ctx.BeginFigure(new Point(4.5, center.Y - 2.5), true);
                    ctx.LineTo(new Point(9, center.Y - 2.5));
                    ctx.LineTo(new Point(9, center.Y - 5));
                    ctx.LineTo(new Point(14.5, center.Y));
                    ctx.LineTo(new Point(9, center.Y + 5));
                    ctx.LineTo(new Point(9, center.Y + 2.5));
                    ctx.LineTo(new Point(4.5, center.Y + 2.5));
                    ctx.EndFigure(true);
                }
                dc.DrawGeometry(ArrowBrush, ArrowPen, arrow);
            }
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var view = TextView;
        var point = e.GetCurrentPoint(this).Properties;
        if (view is null || !point.IsLeftButtonPressed && !point.IsRightButtonPressed)
            return;
        var visual = view.GetVisualLineFromVisualTop(e.GetPosition(this).Y + view.VerticalOffset);
        if (visual is null)
            return;
        var line = visual.FirstDocumentLine.LineNumber;
        if (point.IsRightButtonPressed)
        {
            if (!source.BreakpointLines.Contains(line))
                return;
            source.ShowBreakpointMenu(line, this);
        }
        else
            source.ToggleBreakpoint(line);
        e.Handled = true;
    }
}

/// <summary>Line backgrounds: dark red for breakpoints, yellow for the current statement.</summary>
public sealed class DebugLineRenderer(IDebugLineSource source) : IBackgroundRenderer
{
    static readonly IBrush BreakpointLineBrush = new SolidColorBrush(Karvon.Views.KarvonTheme.Color("#33E5636E"));
    static readonly IBrush ExecutionLineBrush = new SolidColorBrush(Karvon.Views.KarvonTheme.Color("#29D9A03F"));

    public KnownLayer Layer => KnownLayer.Background;

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (!textView.VisualLinesValid)
            return;
        var breakpoints = source.BreakpointLines;
        var execution = source.ExecutionLine;
        if (breakpoints.Count == 0 && execution is null)
            return;
        foreach (var visual in textView.VisualLines)
        {
            var line = visual.FirstDocumentLine.LineNumber;
            var brush = execution == line ? ExecutionLineBrush
                : breakpoints.Contains(line) && source.IsBreakpointVerified(line) != false && source.BreakpointSettingsAt(line) is { Enabled: true, IsLogpoint: false } ? BreakpointLineBrush
                : null;
            if (brush is null)
                continue;
            var top = EditorHost.CodeTop(visual) - textView.VerticalOffset;
            drawingContext.FillRectangle(brush, new Rect(0, top, textView.Bounds.Width, EditorHost.CodeHeight(visual)));
        }
    }
}

/// <summary>Git change bars between the line numbers and the text: added (green), modified (blue), deleted (red).</summary>
public sealed class GitChangeMargin(Func<IReadOnlyList<Karvon.Git.LineChange>> changes) : AbstractMargin
{
    static readonly IBrush AddedBrush = new SolidColorBrush(Karvon.Views.KarvonTheme.Color("#4FB97F"));
    static readonly IBrush ModifiedBrush = new SolidColorBrush(Karvon.Views.KarvonTheme.Color("#5B8DEF"));
    static readonly IBrush DeletedBrush = new SolidColorBrush(Karvon.Views.KarvonTheme.Color("#E5636E"));

    protected override Size MeasureOverride(Size availableSize) => new(5, 0);

    protected override void OnTextViewChanged(TextView? oldTextView, TextView? newTextView)
    {
        if (oldTextView is not null)
            oldTextView.VisualLinesChanged -= OnVisualLinesChanged;
        base.OnTextViewChanged(oldTextView, newTextView);
        if (newTextView is not null)
            newTextView.VisualLinesChanged += OnVisualLinesChanged;
        InvalidateVisual();
    }

    void OnVisualLinesChanged(object? sender, EventArgs e) => InvalidateVisual();

    public override void Render(DrawingContext dc)
    {
        var view = TextView;
        var list = changes();
        if (view is null || !view.VisualLinesValid || list.Count == 0)
            return;
        foreach (var visual in view.VisualLines)
        {
            var line = visual.FirstDocumentLine.LineNumber;
            var top = EditorHost.CodeTop(visual) - view.VerticalOffset;
            var height = EditorHost.CodeHeight(visual);
            foreach (var c in list)
            {
                if (c.Kind == Karvon.Git.LineChangeKind.Deleted)
                {
                    if (c.Line != line)
                        continue;
                    // A small wedge at the bottom of the line after which lines were removed.
                    var y = top + height;
                    var wedge = new StreamGeometry();
                    using (var ctx = wedge.Open())
                    {
                        ctx.BeginFigure(new Point(0, y - 4), true);
                        ctx.LineTo(new Point(5, y));
                        ctx.LineTo(new Point(0, y + 4));
                        ctx.EndFigure(true);
                    }
                    dc.DrawGeometry(DeletedBrush, null, wedge);
                }
                else if (line >= c.Line && line < c.Line + c.Count)
                {
                    dc.FillRectangle(c.Kind == Karvon.Git.LineChangeKind.Added ? AddedBrush : ModifiedBrush, new Rect(1, top, 3, height));
                }
            }
        }
    }
}
