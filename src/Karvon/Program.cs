using Avalonia;

namespace Karvon;

static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        // The window's watchdog reading a dump of Karvon's threads: here, out of the process it reads (UiWatchdog).
        if (args is ["--read-stack", var dump, var thread] && int.TryParse(thread, System.Globalization.CultureInfo.InvariantCulture, out var id))
        {
            foreach (var frame in Services.UiWatchdog.ReadStack(dump, id))
                Console.WriteLine(frame);
            return;
        }
        App.StartupArgs = args;
        // What the window cannot show (it stopped drawing) the desktop does: Karvon Studio's own start only, as the tests start App too.
        Services.DesktopNotification.IsOn = true;
        // Child tools that look up `dotnet` on PATH (vstest.console, MSBuild nodes) must find the same SDK Karvon uses,
        // not a distro package that happens to be first on a desktop session's PATH.
        Build.DotnetCli.ApplyToCurrentProcess();
        DotNet.DevCertificates.ApplyToCurrentProcess();
        // The components removed in Tools > Get Tools and Features go before anything can run them.
        Modules.ModuleComponent.RemovePending(Services.Settings.Load(), Modules.ModuleComponent.DataRoot);
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .With(new X11PlatformOptions { WmClass = "Karvon", RenderingMode = RenderingModes(Environment.GetEnvironmentVariable("KARVON_RENDERING")) })
        .WithInterFont()
        .LogToTrace()
        // A window that stops drawing is noticed (MainWindow opens it again).
        .AfterSetup(_ => Services.RenderWatch.Install());

    /// <summary>
    /// How Karvon draws on X11: EGL first, whose lost context Avalonia makes again (a GLX one that fails stays failed),
    /// then GLX where EGL is not, then without the graphics card. KARVON_RENDERING (egl, glx, software, comma-separated)
    /// chooses otherwise.
    /// </summary>
    internal static IReadOnlyList<X11RenderingMode> RenderingModes(string? chosen)
    {
        var modes = (chosen ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(m => m.ToLowerInvariant() switch { "egl" => X11RenderingMode.Egl, "glx" => X11RenderingMode.Glx, "software" => X11RenderingMode.Software, _ => (X11RenderingMode?)null })
            .OfType<X11RenderingMode>().Distinct().ToList();
        return modes.Count > 0 ? modes : [X11RenderingMode.Egl, X11RenderingMode.Glx, X11RenderingMode.Software];
    }
}
