using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Karvon.Services;
using Karvon.Updates;

namespace Karvon.Views;

/// <summary>Help > About Karvon: the product, its version and install, its links, and what it runs on.</summary>
public partial class AboutWindow : Window
{
    readonly AboutInfo _info;

    public AboutWindow() : this(AboutInfo.Current)
    {
    }

    public AboutWindow(AboutInfo info)
    {
        _info = info;
        InitializeComponent();
        VersionText.Text = L.F("Version {0}", info.Install.Version) + " · " + info.Install.Description;
        SystemText.Text = string.Join('\n', new[]
        {
            info.Runtime,
            "Avalonia " + info.Avalonia,
            info.System,
            info.Commit is null ? null : "Commit " + info.Commit,
        }.OfType<string>());
    }

    /// <summary>Opens a link's page: in the desktop's browser (tests keep it).</summary>
    public Func<string, bool> OpenUrl { get; init; } = DesktopShell.Open;

    void Open(string url) => OpenUrl(url);

    void OnRepository(object? sender, RoutedEventArgs e) => Open(AboutInfo.RepositoryUrl);

    void OnReleaseNotes(object? sender, RoutedEventArgs e) => Open(_info.ReleaseNotesUrl);

    void OnIssues(object? sender, RoutedEventArgs e) => Open(AboutInfo.IssuesUrl);

    void OnLicense(object? sender, RoutedEventArgs e) => Open(AboutInfo.LicenseUrl);

    async void OnCopyInfo(object? sender, RoutedEventArgs e)
    {
        if (Clipboard is { } clipboard)
            await clipboard.SetTextAsync(_info.Text);
        CopyInfoButton.Content = L.T("Copied");
        DispatcherTimer.RunOnce(() => CopyInfoButton.Content = L.T("Copy Info"), TimeSpan.FromSeconds(2));
    }

    void OnOk(object? sender, RoutedEventArgs e) => Close();
}
