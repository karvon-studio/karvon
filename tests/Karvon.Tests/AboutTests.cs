using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Karvon.Updates;
using Karvon.Views;
using static Karvon.Tests.UiTests;

namespace Karvon.Tests;

/// <summary>Help > About: the version and how Karvon Studio was installed, its links, and what it runs on, copied for an issue.</summary>
public class AboutTests
{
    [AvaloniaFact]
    public async Task About_says_the_version_how_it_was_installed_and_what_it_runs_on()
    {
        var info = new AboutInfo(new AppInstall(Distribution.Deb, "1.2.3", "/opt/karvon"), "abc1234", ".NET 10.0.1", "12.0.0", "Ubuntu 26.04 LTS (x64)");
        var opened = new List<string>();
        var window = new AboutWindow(info) { OpenUrl = url => { opened.Add(url); return true; } };
        window.Show();

        Assert.Equal("About Karvon Studio", window.Title);
        Assert.Equal("Version 1.2.3 · Debian package", window.FindControl<TextBlock>("VersionText")!.Text);
        Assert.Equal(".NET 10.0.1\nAvalonia 12.0.0\nUbuntu 26.04 LTS (x64)\nCommit abc1234", window.FindControl<SelectableTextBlock>("SystemText")!.Text);

        // The links: the repository, this version's release notes, the issues, the license.
        foreach (var link in new[] { "RepositoryLink", "ReleaseNotesLink", "IssuesLink", "LicenseLink" })
            window.FindControl<Button>(link)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(
        [
            "https://github.com/karvon-studio/karvon",
            "https://github.com/karvon-studio/karvon/releases/tag/v1.2.3",
            "https://github.com/karvon-studio/karvon/issues",
            "https://github.com/karvon-studio/karvon/blob/main/LICENSE",
        ], opened);

        // Copy Info: in English, as an issue is written.
        var copy = window.FindControl<Button>("CopyInfoButton")!;
        copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitUntil(() => Equals(copy.Content, "Copied"), TimeSpan.FromSeconds(5));
        Assert.Equal("Copied", copy.Content);
        Assert.Equal("Karvon Studio 1.2.3 (deb)\nCommit: abc1234\nRuntime: .NET 10.0.1\nAvalonia: 12.0.0\nOS: Ubuntu 26.04 LTS (x64)",
            await Avalonia.Input.Platform.ClipboardExtensions.TryGetTextAsync(window.Clipboard!));
        Snapshot(window, "about");
        window.Close();

        // This build's own: its version, and the commit it is of.
        Assert.StartsWith($"Karvon Studio {AppInstall.CurrentVersion} (", AboutInfo.Current.Text);
        Assert.Matches(@"^[0-9a-f]{7}$", AboutInfo.Current.Commit ?? "0000000");
    }
}
