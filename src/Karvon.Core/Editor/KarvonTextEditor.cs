using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using AvaloniaEdit;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;

namespace Karvon.Editor;

/// <summary>
/// AvaloniaEdit's editor, with a text view that does not scroll past its end while it lays itself out. A selection
/// dragged to the end of a line wider than the view froze Karvon. The caret is brought into view with a 5 px border,
/// past the 3 px the view leaves after its widest line. Each layout pulled the offset back, that moved the dragged
/// selection, which scrolled out again, for ever, and the window's input (the button's release) waited behind it.
/// </summary>
public class KarvonTextEditor : TextEditor
{
    public KarvonTextEditor()
        : base(new KarvonTextArea())
    {
    }

    protected override Type StyleKeyOverride => typeof(TextEditor);
}

/// <summary>
/// AvaloniaEdit's text area with <see cref="BoundedTextView"/>, and its template with the watermark shown by the text's
/// length: 12.0.0's read the whole text (a copy of it) at each change, and a build's Output of tens of thousands of lines
/// took minutes to write.
/// </summary>
public class KarvonTextArea : TextArea
{
    static readonly IValueConverter IsEmpty = new FuncValueConverter<int, bool>(length => length == 0);

    public KarvonTextArea()
        : base(new BoundedTextView())
    {
        Template = new FuncControlTemplate<KarvonTextArea>(Build);
        // As TextArea's own constructor does (its protected one does not): the stacked input handlers (a snippet's
        // Tab through its fields) see the keys first.
        AddHandler(KeyDownEvent, (_, e) => Preview(e, (h, k) => h.OnPreviewKeyDown(k)), RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, (_, e) => Preview(e, (h, k) => h.OnPreviewKeyUp(k)), RoutingStrategies.Tunnel);
    }

    /// <summary>AvaloniaEdit 12.0.0's TextArea template, but for the watermark's binding.</summary>
    static Control Build(KarvonTextArea area, INameScope scope)
    {
        var margins = new ItemsControl
        {
            Focusable = false,
            ItemsSource = area.LeftMargins,
            ItemsPanel = new FuncTemplate<Panel?>(() => new StackPanel { Orientation = Orientation.Horizontal }),
        };
        DockPanel.SetDock(margins, Dock.Left);
        var presenter = new ContentPresenter
        {
            Name = "PART_CP",
            Cursor = new Cursor(StandardCursorType.Ibeam),
            Focusable = false,
            [!ContentPresenter.BackgroundProperty] = area[!BackgroundProperty],
        }.RegisterInNameScope(scope);
        var watermark = new TextBlock
        {
            Name = "PART_Watermark",
            Opacity = 0.5,
            [!TextBlock.TextProperty] = area[!WatermarkProperty],
            [!TextBlock.ForegroundProperty] = area[!ForegroundProperty],
        }.RegisterInNameScope(scope);
        watermark.Bind(IsVisibleProperty, new Binding("Document.TextLength") { Source = area, Converter = IsEmpty, FallbackValue = false });
        return new DockPanel
        {
            Focusable = false,
            [!Panel.BackgroundProperty] = area[!BackgroundProperty],
            Children = { margins, new Panel { Children = { presenter, watermark } } },
        };
    }

    void Preview(KeyEventArgs e, Action<TextAreaStackedInputHandler, KeyEventArgs> handle)
    {
        foreach (var handler in StackedInputHandlers)
        {
            if (e.Handled)
                break;
            handle(handler, e);
        }
    }

    protected override Type StyleKeyOverride => typeof(TextArea);
}

/// <summary>A text view that, while it is arranged, brings into view no further than its extent's end (see <see cref="KarvonTextEditor"/>).</summary>
public class BoundedTextView : TextView
{
    bool _arranging;
    Size _arranged;

    protected override Type StyleKeyOverride => typeof(TextView);

    protected override Size ArrangeOverride(Size finalSize)
    {
        _arranging = true;
        _arranged = finalSize;
        try
        {
            return base.ArrangeOverride(finalSize);
        }
        finally
        {
            _arranging = false;
        }
    }

    public override void MakeVisible(Rect rectangle)
    {
        // Only from the layout (its offset just kept within the extent, which is up to date then): elsewhere the extent
        // may be of other lines (going to a line not shown yet), and the layout that follows keeps it within.
        if (_arranging)
        {
            // The layout keeps the offset at most at the extent less the size it is arranged in; the view scrolls a
            // rectangle in by its viewport, which may be another size: so as far as that offset, by that viewport.
            var scrollable = (IScrollable)this;
            var right = Math.Max(0, scrollable.Extent.Width - _arranged.Width) + scrollable.Viewport.Width;
            var bottom = Math.Max(0, scrollable.Extent.Height - _arranged.Height) + scrollable.Viewport.Height;
            var width = Math.Min(rectangle.Width, right);
            var height = Math.Min(rectangle.Height, bottom);
            rectangle = new Rect(Math.Max(0, Math.Min(rectangle.X, right - width)), Math.Max(0, Math.Min(rectangle.Y, bottom - height)), width, height);
        }
        base.MakeVisible(rectangle);
    }
}
