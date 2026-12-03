using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Karvon.Postman.ViewModels;

namespace Karvon.Postman.Views;

/// <summary>
/// The Postman tool window (see <see cref="PostmanExplorerViewModel"/>): a double click or Enter opens a request or an
/// environment; F2 renames, Delete removes, Ctrl+C copies a request or a folder and Ctrl+V pastes it.
/// </summary>
public partial class PostmanExplorerView : UserControl
{
    public PostmanExplorerView()
    {
        InitializeComponent();
        Tree.AddHandler(DoubleTappedEvent, OnTreeDoubleTapped, RoutingStrategies.Bubble, handledEventsToo: true);
        Tree.AddHandler(KeyDownEvent, OnTreeKeyDown, RoutingStrategies.Tunnel);
        HistoryList.DoubleTapped += (_, _) => Vm?.OpenHistory(HistoryList.SelectedItem as PostmanHistoryRow);
        HistoryList.KeyDown += (_, e) =>
        {
            if (HistoryList.SelectedItem is not PostmanHistoryRow row || Vm is not { } vm)
                return;
            if (e.Key == Key.Enter)
                vm.OpenHistory(row);
            else if (e.Key == Key.Delete)
                vm.RemoveHistoryCommand.Execute(row);
            else
                return;
            e.Handled = true;
        };
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (Vm is { } vm)
            vm.CopyText ??= async text =>
            {
                if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
                    await clipboard.SetTextAsync(text);
            };
    }

    PostmanExplorerViewModel? Vm => DataContext as PostmanExplorerViewModel;

    void OnTreeDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is not Visual source || source.FindAncestorOfType<ToggleButton>(includeSelf: true) is not null)
            return;
        if (source.FindAncestorOfType<TreeViewItem>(includeSelf: true)?.DataContext is PostmanNode { IsContainer: false, IsHeading: false } node)
        {
            Vm?.Open(node);
            e.Handled = true;
        }
    }

    void OnTreeKeyDown(object? sender, KeyEventArgs e)
    {
        if (Tree.SelectedItem is not PostmanNode node || Vm is not { } vm)
            return;
        switch (e.Key)
        {
            case Key.Enter:
                vm.Open(node);
                break;
            case Key.F2 when !node.IsHeading && !node.IsProblem:
                vm.RenameCommand.Execute(node);
                break;
            case Key.Delete when !node.IsHeading:
                vm.DeleteCommand.Execute(node);
                break;
            case Key.C when Karvon.Views.PlatformKeys.HasCommand(e.KeyModifiers) && node.IsItem:
                vm.CopyCommand.Execute(node);
                break;
            case Key.V when Karvon.Views.PlatformKeys.HasCommand(e.KeyModifiers) && node.CanPasteIn:
                vm.PasteCommand.Execute(node);
                break;
            default:
                return;
        }
        e.Handled = true;
    }
}
