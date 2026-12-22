using Avalonia.Threading;
using Karvon.Services;

namespace Karvon.Views;

/// <summary>
/// The window stopped drawing (<see cref="RenderWatch"/>): it does not show what it does any more, though it takes the
/// keys. The desktop says so, and Karvon Studio opens again with the solution (and its conversation) as soon as nothing
/// would be lost by it: no file unsaved (Ctrl+Shift+S saves them, unseen), no agent at work.
/// </summary>
public partial class MainWindow
{
    DispatcherTimer? _reopening;

    /// <summary>How often it is checked whether the window may be opened again.</summary>
    internal TimeSpan ReopenCheck { get; set; } = TimeSpan.FromSeconds(2);

    void WatchRendering()
    {
        if (RenderWatch.Current is { } watch)
            watch.Failed += error => Dispatcher.UIThread.Post(() => OnRenderingFailed(error));
    }

    /// <summary>The window draws no more: said, and it opens again once nothing is lost by it.</summary>
    internal void OnRenderingFailed(Exception? error)
    {
        if (_reopening is not null)
            return;
        // It stopped again soon after it was opened for this: the next start draws without the graphics card.
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var again = long.TryParse(Environment.GetEnvironmentVariable("KARVON_RENDER_REOPENED"), out var before) && now - before < 600;
        Environment.SetEnvironmentVariable("KARVON_RENDER_REOPENED", now.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (again)
            Environment.SetEnvironmentVariable("KARVON_RENDERING", "software");
        ErrorReports.Log("The window stopped drawing" + (again ? " again: it opens again drawing without the graphics card" : ""), error?.ToString() ?? "");
        DesktopNotification.Show(L.T("Karvon Studio's window stopped drawing"),
            L.T("Its graphics context failed. It opens again by itself, with the solution and its conversation, as soon as no file is unsaved and no agent is at work: Ctrl+Shift+S saves every file."));
        _reopening = new DispatcherTimer { Interval = ReopenCheck };
        _reopening.Tick += (_, _) =>
        {
            if (!CanReopen)
                return;
            _reopening.Stop();
            Restart(Updates.ExitAction.Restart);
        };
        _reopening.Start();
    }

    /// <summary>Nothing is lost by opening it again: no file unsaved, no agent at work.</summary>
    bool CanReopen => Vm is not { } vm || !vm.Editors.Any(d => d.IsDirty) && !vm.Modules.Any(m => m.IsAtWork);
}
