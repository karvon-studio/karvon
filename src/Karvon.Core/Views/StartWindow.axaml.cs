using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Karvon.ViewModels;

namespace Karvon.Views;

/// <summary>Visual Studio's start window: shown at launch and from File > Start Window / New Project / Clone Repository.</summary>
public partial class StartWindow : Window
{
    bool _finished;

    public StartWindow()
    {
        InitializeComponent();
        CaptionButtons.UseOwnTitleBar(this, TitleBar);
        DataContextChanged += (_, _) =>
        {
            if (Vm is not { } vm)
                return;
            vm.SolutionChosen += path => Finish(path);
            vm.ContinueRequested += () => Finish(null);
            vm.PickSolution = PickSolutionAsync;
            vm.PickFolder = PickFolderAsync;
            vm.PropertyChanged += OnViewModelPropertyChanged;
        };
        RecentList.AddHandler(ContextRequestedEvent, OnRecentContextRequested);
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        Opened += (_, _) => FocusForPage();
    }

    StartViewModel? Vm => DataContext as StartViewModel;

    /// <summary>Raised once: the solution or project to open, or null for "Continue without code". Not when its X closes it.</summary>
    public event Action<string?>? Finished;

    void Finish(string? path)
    {
        if (_finished)
            return;
        _finished = true;
        Finished?.Invoke(path);
        Close(path);
    }

    /// <summary>
    /// The update's notification in the corner: Restart and update closes Karvon Studio (no IDE window after it), the
    /// update installs as it exits and it starts again; its notes are the release's page.
    /// </summary>
    public void ShowUpdates(Updates.Updater updater)
    {
        NotificationLayer.Children.Clear();
        NotificationLayer.Children.Add(new UpdateNotification(updater, () =>
        {
            Updates.AppUpdates.OnExit = Updates.ExitAction.RestartUpdated;
            Updates.AppUpdates.RestartArguments = [];
            _finished = true;
            Close();
        }, () => Services.DesktopShell.Open(updater.Latest?.PageUrl ?? $"https://github.com/{Updates.UpdateFeed.Repository}/releases")));
    }

    void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(StartViewModel.Page))
            Dispatcher.UIThread.Post(FocusForPage, DispatcherPriority.Background);
    }

    void FocusForPage()
    {
        switch (Vm?.Page)
        {
            case StartPage.Home:
                RecentSearchBox.Focus();
                break;
            case StartPage.NewProject:
                TemplateSearchBox.Focus();
                break;
            case StartPage.Configure:
                ProjectNameBox.Focus();
                ProjectNameBox.SelectAll();
                break;
            case StartPage.Clone:
                CloneUrlBox.Focus();
                break;
        }
    }

    void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (Vm is not { } vm)
            return;
        if (e.Key == Key.Escape && !vm.IsHome && !vm.IsBusy)
        {
            vm.BackCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.S && e.KeyModifiers == KeyModifiers.Alt)
        {
            (vm.IsNewProject ? TemplateSearchBox : RecentSearchBox).Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && vm.IsNewProject && vm.NextCommand.CanExecute(null))
        {
            vm.NextCommand.Execute(null);
            e.Handled = true;
        }
    }

    void OnTemplateDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (Vm is { } vm && vm.NextCommand.CanExecute(null))
            vm.NextCommand.Execute(null);
    }

    void OnRecentContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (Vm is not { } vm)
            return;
        var element = e.Source as StyledElement;
        while (element is not null && element.DataContext is not RecentItem)
            element = element.Parent;
        if (element is not Control { DataContext: RecentItem item } target)
            return;
        e.Handled = true;
        OpenRecentMenu(item, target);
    }

    void OpenRecentMenu(RecentItem item, Control target)
    {
        if (Vm is not { } vm)
            return;
        MenuItem Item(string header, Action action)
        {
            var menuItem = new MenuItem { Header = header };
            menuItem.Click += (_, _) => action();
            return menuItem;
        }
        new ContextMenu
        {
            ItemsSource = new object[]
            {
                Item(L.T("Open"), () => vm.OpenRecentCommand.Execute(item)),
                Item(item.IsPinned ? L.T("Unpin") : L.T("Pin"), () => vm.TogglePinCommand.Execute(item)),
                Item(L.T("Copy Path"), () => _ = Clipboard is { } clipboard ? clipboard.SetTextAsync(item.Path) : Task.CompletedTask),
                new Separator(),
                Item(L.T("Remove From List"), () => vm.RemoveRecentCommand.Execute(item)),
            },
        }.Open(target);
    }

    /// <summary>The badge's letters: one larger, two smaller.</summary>
    public static readonly Avalonia.Data.Converters.IValueConverter BadgeFontSize =
        new Avalonia.Data.Converters.FuncValueConverter<int, double>(length => length > 1 ? 11.5 : 14);

    void OnWhatsNew(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm)
            Services.DesktopShell.Open(vm.WhatsNewUrl);
    }

    /// <summary>A recent entry's "...": the menu its right click opens.</summary>
    void OnRecentMore(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Control { DataContext: RecentItem item } button)
            OpenRecentMenu(item, button);
    }

    async Task<string?> PickSolutionAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L.T("Open Project/Solution"),
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(L.T("All Project Files")) { Patterns = ["*.sln", "*.slnx", "*.csproj", "*.fsproj", "*.vbproj"] },
                new FilePickerFileType(L.T("Solution Files")) { Patterns = ["*.sln", "*.slnx"] },
                new FilePickerFileType(L.T("Project Files")) { Patterns = ["*.csproj", "*.fsproj", "*.vbproj"] },
                new FilePickerFileType(L.T("All files")) { Patterns = ["*"] },
            ],
        });
        return files.Count == 0 ? null : files[0].TryGetLocalPath();
    }

    async Task<string?> PickFolderAsync(string title)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = L.T(title), AllowMultiple = false });
        return folders.Count == 0 ? null : folders[0].TryGetLocalPath();
    }
}
