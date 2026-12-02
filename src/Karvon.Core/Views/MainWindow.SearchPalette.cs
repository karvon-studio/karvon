using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Karvon.Views;

/// <summary>Go To All (Ctrl+T, Edit > Go To All): <see cref="SearchPalette"/> over the IDE, a click outside it closes it.</summary>
public partial class MainWindow
{
    SearchPalette? _palette;

    public SearchPalette? Palette => _palette;

    void OnGoToAll(object? sender, RoutedEventArgs e) => ShowGoToAll();

    public SearchPalette? ShowGoToAll(string text = "")
    {
        if (Vm is not { } vm)
            return null;
        vm.MenuCommands ??= MenuCommands;
        if (_palette is not null)
        {
            _palette.FocusQuery();
            return _palette;
        }
        var palette = _palette = new SearchPalette(vm);
        var veil = new Border { Background = new SolidColorBrush(Karvon.Views.KarvonTheme.Color("#66000000")) };
        veil.PointerPressed += (_, _) => HideGoToAll();
        palette.Closed += HideGoToAll;
        PaletteLayer.Children.Clear();
        PaletteLayer.Children.Add(veil);
        PaletteLayer.Children.Add(palette);
        PaletteLayer.IsVisible = true;
        if (text.Length > 0)
            palette.Text = text;
        Avalonia.Threading.Dispatcher.UIThread.Post(palette.FocusQuery, Avalonia.Threading.DispatcherPriority.Loaded);
        return palette;
    }

    public void HideGoToAll()
    {
        if (_palette is null)
            return;
        _palette = null;
        PaletteLayer.Children.Clear();
        PaletteLayer.IsVisible = false;
        ActiveHost?.Editor.Focus();
    }

    bool IsInTerminal() =>
        FocusManager?.GetFocusedElement() is Visual focused
        && focused.GetSelfAndVisualAncestors().OfType<Exclr8.Terminal.TerminalControl>().Any();

    /// <summary>The menu's commands, for Go To All: each item that does something, with its path and keys.</summary>
    IEnumerable<(string Title, string Path, string? Gesture, Action Run)> MenuCommands()
    {
        var found = new List<(string, string, string?, Action)>();
        void Walk(IEnumerable<object?> items, string path)
        {
            foreach (var item in items.OfType<MenuItem>())
            {
                var header = (item.Header as string ?? (item.Header as TextBlock)?.Text ?? "").Replace("_", "", StringComparison.Ordinal).TrimEnd('.', '…').Trim();
                if (header.Length == 0 || !item.IsVisible)
                    continue;
                if (item.ItemCount > 0)
                    Walk(item.Items, path.Length == 0 ? header : $"{path} › {header}");
                else if (item.IsEnabled)
                {
                    var target = item;
                    found.Add((header, path, item.InputGesture?.ToString(), () =>
                    {
                        if (target.Command is { } command && command.CanExecute(target.CommandParameter))
                            command.Execute(target.CommandParameter);
                        else
                            target.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, target));
                    }));
                }
            }
        }
        Walk(MainMenu.Items, "");
        return found;
    }
}
