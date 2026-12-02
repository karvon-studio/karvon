using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;

namespace Karvon.Views;

/// <summary>
/// A window's minimize, maximize and close buttons in its own title bar (the design's: small round plates). They are there on
/// Linux, where Karvon's windows have no system title bar (<see cref="UseOwnTitleBar"/>); elsewhere the system's has them.
/// </summary>
public sealed class CaptionButtons : StackPanel
{
    readonly VsIcon _maximizeIcon = new() { Kind = "WindowMaximize" };
    readonly Button _maximize;
    Window? _window;

    /// <summary>Karvon's windows draw their own title bars: on Linux. Windows and macOS keep the system's.</summary>
    public static bool OwnTitleBars => OperatingSystem.IsLinux();

    public CaptionButtons()
    {
        Orientation = Orientation.Horizontal;
        Spacing = 8;
        VerticalAlignment = VerticalAlignment.Center;
        IsVisible = OwnTitleBars;
        Children.Add(Make("MinimizeWindowButton", "Minimize", new VsIcon { Kind = "WindowMinimize" }, w => w.WindowState = WindowState.Minimized));
        Children.Add(_maximize = Make("MaximizeWindowButton", "Maximize", _maximizeIcon, ToggleMaximized));
        var close = Make("CloseWindowButton", "Close", new VsIcon { Kind = "WindowClose" }, w => w.Close());
        close.Classes.Add("close");
        Children.Add(close);
    }

    Button Make(string name, string tip, VsIcon icon, Action<Window> click)
    {
        var button = new Button { Name = name, Content = icon, Classes = { "caption" } };
        ToolTip.SetTip(button, tip);
        button.Click += (_, _) =>
        {
            if (_window is not null)
                click(_window);
        };
        return button;
    }

    /// <summary>Maximizes the window, or restores it when it is.</summary>
    public static void ToggleMaximized(Window window) =>
        window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    /// <summary>
    /// Takes the system's title bar off the window (on Linux): the window keeps the border Avalonia draws, and the edges it is
    /// resized by; the title bar given moves it, and a double click on it maximizes it or restores it.
    /// </summary>
    public static void UseOwnTitleBar(Window window, Control titleBar)
    {
        if (!OwnTitleBars)
            return;
        window.WindowDecorations = WindowDecorations.BorderOnly;
        titleBar.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(window).Properties.IsLeftButtonPressed)
                return;
            e.Handled = true;
            if (e.ClickCount == 2)
                ToggleMaximized(window);
            else
                window.BeginMoveDrag(e);
        };
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _window = TopLevel.GetTopLevel(this) as Window;
        if (_window is null)
            return;
        _window.PropertyChanged += OnWindowPropertyChanged;
        ShowState();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_window is not null)
            _window.PropertyChanged -= OnWindowPropertyChanged;
        _window = null;
        base.OnDetachedFromVisualTree(e);
    }

    void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.WindowStateProperty)
            ShowState();
    }

    void ShowState()
    {
        var maximized = _window?.WindowState == WindowState.Maximized;
        _maximizeIcon.Kind = maximized ? "WindowRestore" : "WindowMaximize";
        ToolTip.SetTip(_maximize, maximized ? "Restore Down" : "Maximize");
    }
}
