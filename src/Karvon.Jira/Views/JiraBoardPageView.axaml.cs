using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Karvon.Jira.ViewModels;

namespace Karvon.Jira.Views;

/// <summary>
/// A board's page (see <see cref="JiraBoardPageViewModel"/>), its cards as Jira's: a card dragged to another column moves
/// its issue there (by the transition to that column's status); a double click opens it. It is drawn larger or smaller.
/// </summary>
public partial class JiraBoardPageView : UserControl
{
    (JiraIssueSummary Issue, JiraColumn From)? _dragged;

    // The drag as it goes: the card pressed, where, its picture under the pointer, the column it would go to.
    Border? _pressedCard;
    Point _pressedAt, _grab;
    Image? _ghost;
    Border? _dropColumn;
    TopLevel? _dragTop;
    const double DragThreshold = 6;

    public JiraBoardPageView()
    {
        InitializeComponent();
        Columns.AddHandler(PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel);
        Columns.AddHandler(PointerReleasedEvent, OnReleased, RoutingStrategies.Tunnel);
        Columns.AddHandler(PointerMovedEvent, OnMoved, RoutingStrategies.Tunnel);
        Columns.AddHandler(PointerCaptureLostEvent, (_, _) => EndDrag(), RoutingStrategies.Bubble);
        Columns.AddHandler(DoubleTappedEvent, OnDoubleTapped, RoutingStrategies.Bubble);
        // Larger or smaller as the editor is: Ctrl and the wheel, Ctrl+= (or the keypad's + and -), Ctrl+0.
        BoardScroll.AddHandler(PointerWheelChangedEvent, OnWheel, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        DataContextChanged += (_, _) =>
        {
            if (Vm is { } vm)
            {
                vm.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(JiraBoardPageViewModel.Zoom))
                        Scale();
                };
                Scale();
            }
        };
    }

    void Scale() => Scaled.LayoutTransform = Vm is { Zoom: var zoom } && zoom != 1 ? new Avalonia.Media.ScaleTransform(zoom, zoom) : null;

    void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control) || Vm is not { } vm || e.Delta.Y == 0)
            return;
        if (e.Delta.Y > 0)
            vm.ZoomIn();
        else
            vm.ZoomOut();
        e.Handled = true;
    }

    void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.Control || Vm is not { } vm)
            return;
        switch (e.Key)
        {
            case Key.OemPlus or Key.Add:
                vm.ZoomIn();
                break;
            case Key.Subtract:
                vm.ZoomOut();
                break;
            case Key.D0 or Key.NumPad0:
                vm.ResetZoom();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    JiraBoardPageViewModel? Vm => DataContext as JiraBoardPageViewModel;

    static (JiraIssueSummary, JiraColumn)? CardAt(Visual? visual) =>
        visual?.FindAncestorOfType<Border>(includeSelf: true) is { } border && border.Classes.Contains("card")
            && border.Tag is JiraIssueSummary issue && ColumnAt(border) is { } column
            ? (issue, column)
            : null;

    static JiraColumn? ColumnAt(Visual? visual)
    {
        for (var v = visual; v is not null; v = v.GetVisualParent())
            if (v is Control { DataContext: JiraColumn column })
                return column;
        return null;
    }

    void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || e.ClickCount != 1)
            return;
        _dragged = CardAt(e.Source as Visual);
        _pressedCard = _dragged is null ? null : (e.Source as Visual)?.FindAncestorOfType<Border>(includeSelf: true) is { } b && b.Classes.Contains("card") ? b
            : (e.Source as Visual)?.GetVisualAncestors().OfType<Border>().FirstOrDefault(a => a.Classes.Contains("card"));
        _pressedAt = e.GetPosition(this);
    }

    /// <summary>Past a few pixels the card comes off the board: its picture follows the pointer, the column under it lights up.</summary>
    void OnMoved(object? sender, PointerEventArgs e)
    {
        if (_dragged is null || _pressedCard is not { } card)
            return;
        var at = e.GetPosition(this);
        if (_ghost is null)
        {
            if (Math.Abs(at.X - _pressedAt.X) < DragThreshold && Math.Abs(at.Y - _pressedAt.Y) < DragThreshold)
                return;
            BeginDrag(card, e);
        }
        if (_ghost is null)
            return;
        Canvas.SetLeft(_ghost, at.X - _grab.X);
        Canvas.SetTop(_ghost, at.Y - _grab.Y);
        var column = ColumnBorderAt(e.GetPosition(Columns));
        if (column != _dropColumn)
        {
            _dropColumn?.Classes.Remove("dropTarget");
            _dropColumn = column is { DataContext: JiraColumn c } && c != _dragged?.From ? column : null;
            _dropColumn?.Classes.Add("dropTarget");
        }
    }

    void BeginDrag(Border card, PointerEventArgs e)
    {
        var zoom = Vm?.Zoom ?? 1;
        var size = card.Bounds.Size;
        if (size.Width < 1 || size.Height < 1)
            return;
        var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(
            new PixelSize((int)Math.Ceiling(size.Width * scaling), (int)Math.Ceiling(size.Height * scaling)), new Vector(96 * scaling, 96 * scaling));
        bitmap.Render(card);
        var origin = card.TranslatePoint(default, this) ?? _pressedAt;
        _grab = new Point(_pressedAt.X - origin.X, _pressedAt.Y - origin.Y);
        _ghost = new Image
        {
            Source = bitmap,
            Width = size.Width * zoom,
            Height = size.Height * zoom,
            Opacity = 0.95,
            RenderTransform = new Avalonia.Media.RotateTransform(2),
        };
        DragLayer.Children.Add(_ghost);
        card.Classes.Add("dragged");
        e.Pointer.Capture(Columns);
        // Esc puts it back, wherever the focus is.
        _dragTop = TopLevel.GetTopLevel(this);
        _dragTop?.AddHandler(KeyDownEvent, OnDragKey, RoutingStrategies.Tunnel);
    }

    void OnDragKey(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || _ghost is null)
            return;
        _dragged = null;
        EndDrag();
        e.Handled = true;
    }

    Border? ColumnBorderAt(Point at)
    {
        for (var v = Columns.InputHitTest(at) as Visual; v is not null; v = v.GetVisualParent())
            if (v is Border { DataContext: JiraColumn } border && border.Classes.Contains("column"))
                return border;
        return null;
    }

    void EndDrag()
    {
        _dragTop?.RemoveHandler(KeyDownEvent, OnDragKey);
        _dragTop = null;
        if (_ghost is not null)
        {
            DragLayer.Children.Remove(_ghost);
            _ghost = null;
        }
        _pressedCard?.Classes.Remove("dragged");
        _pressedCard = null;
        _dropColumn?.Classes.Remove("dropTarget");
        _dropColumn = null;
    }

    async void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        var dragging = _ghost is not null;
        if (dragging)
            e.Pointer.Capture(null);
        EndDrag();
        if (_dragged is not { } dragged || Vm is not { } vm)
            return;
        _dragged = null;
        var target = ColumnAt(Columns.InputHitTest(e.GetPosition(Columns)) as Visual);
        if (target is not null && target != dragged.From)
            await vm.MoveAsync(dragged.Issue, target);
    }

    void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (CardAt(e.Source as Visual) is { } card)
            Vm?.OpenCommand.Execute(card.Item1);
    }
}
