using Avalonia.Headless.XUnit;
using Avalonia.Logging;
using Avalonia.OpenGL;
using Avalonia.Platform;
using Avalonia;
using Karvon.Services;
using Karvon.Views;
using static Karvon.Tests.UiTests;

namespace Karvon.Tests;

/// <summary>A window that stops drawing (its graphics context failed) is noticed, and opened again once nothing is lost by it.</summary>
public class RenderWatchTests
{
    sealed class Kept : ILogSink
    {
        public List<string> Lines { get; } = [];

        public bool IsEnabled(LogEventLevel level, string area) => level >= LogEventLevel.Warning;

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate) => Lines.Add(messageTemplate);

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate, params object?[] propertyValues) => Lines.Add(messageTemplate);
    }

    [Fact]
    public void Many_frames_not_drawn_in_a_row_are_a_window_that_draws_no_more()
    {
        var kept = new Kept();
        var watch = new RenderWatch(kept) { Failures = 5, Within = TimeSpan.FromSeconds(30) };
        List<Exception?> failed = [];
        watch.Failed += failed.Add;
        void Frame(Exception error) => watch.Log(LogEventLevel.Error, LogArea.Visual, null, "Exception when rendering: {Error}", error);

        // A context EGL says it lost is made again: not counted.
        for (var i = 0; i < 10; i++)
            Frame(new PlatformGraphicsContextLostException());
        Assert.Empty(failed);
        for (var i = 0; i < 4; i++)
            Frame(new OpenGlException("glXMakeContextCurrent failed "));
        Assert.Empty(failed);
        Frame(new OpenGlException("glXMakeContextCurrent failed "));
        var error = Assert.Single(failed);
        Assert.Equal("glXMakeContextCurrent failed ", error!.Message);
        // Once.
        Frame(new OpenGlException("glXMakeContextCurrent failed "));
        Assert.Single(failed);
        // What Avalonia logs still goes where it went; another area's error is not a frame.
        Assert.Equal(16, kept.Lines.Count);
        watch.Log(LogEventLevel.Error, LogArea.Binding, null, "Exception when rendering: {Error}", new InvalidOperationException());
        Assert.True(watch.IsEnabled(LogEventLevel.Error, LogArea.Visual));
        Assert.False(watch.IsEnabled(LogEventLevel.Debug, LogArea.Binding));

        // Frames that fail now and then, far apart, are not one that draws no more.
        var seldom = new RenderWatch(null) { Failures = 3, Within = TimeSpan.FromMilliseconds(50) };
        var seldomFailed = false;
        seldom.Failed += _ => seldomFailed = true;
        for (var i = 0; i < 4; i++)
        {
            seldom.Log(LogEventLevel.Error, LogArea.Visual, null, "Exception when rendering: {Error}", new OpenGlException("x"));
            Thread.Sleep(80);
        }
        Assert.False(seldomFailed);
    }

    [Fact]
    public void X11_draws_with_EGL_then_GLX_then_without_the_graphics_card_unless_told_otherwise()
    {
        Assert.Equal([X11RenderingMode.Egl, X11RenderingMode.Glx, X11RenderingMode.Software], Program.RenderingModes(null));
        Assert.Equal([X11RenderingMode.Software], Program.RenderingModes("software"));
        Assert.Equal([X11RenderingMode.Glx, X11RenderingMode.Egl], Program.RenderingModes(" GLX, egl ,glx"));
        Assert.Equal([X11RenderingMode.Egl, X11RenderingMode.Glx, X11RenderingMode.Software], Program.RenderingModes("vulkan"));
    }

    [AvaloniaFact]
    public async Task A_window_that_stopped_drawing_opens_again_once_no_file_is_unsaved_and_no_agent_works()
    {
        // The tests never put a notification on the desktop.
        Assert.False(DesktopNotification.IsOn);
        var dir = Directory.CreateTempSubdirectory("karvon-claude-render-").FullName;
        var file = Path.Combine(dir, "notes.txt");
        File.WriteAllText(file, "one\n");
        var vm = NewViewModel();
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 800 };
        window.Show();
        await vm.OpenSolutionAsync(dir);
        window.ReopenCheck = TimeSpan.FromMilliseconds(100);
        var closed = false;
        window.Closed += (_, _) => closed = true;
        try
        {
            // A file not saved, and Claude at work: it waits.
            var doc = vm.OpenDocument(file)!;
            doc.Host.Document.Insert(0, "zero\n");
            Assert.True(doc.IsDirty);
            var claude = ClaudeOf(vm).Claude;
            claude.Prompt = "slow";
            await claude.SendCommand.ExecuteAsync(null);
            await WaitUntil(() => claude.IsRunning, TimeSpan.FromSeconds(10));
            window.OnRenderingFailed(new Exception("glXMakeContextCurrent failed"));
            Assert.NotNull(Environment.GetEnvironmentVariable("KARVON_RENDER_REOPENED"));
            Assert.Null(Environment.GetEnvironmentVariable("KARVON_RENDERING"));
            await WaitUntil(() => false, TimeSpan.FromMilliseconds(500));
            Assert.False(closed);
            vm.SaveAll();
            Assert.False(doc.IsDirty);
            await WaitUntil(() => false, TimeSpan.FromMilliseconds(500));
            Assert.False(closed);

            // Claude done: it closes, to start again with the solution.
            await claude.StopCommand.ExecuteAsync(null);
            await WaitUntil(() => closed, TimeSpan.FromSeconds(20));
            Assert.True(closed);
            Assert.Equal(Karvon.Updates.ExitAction.Restart, Karvon.Updates.AppUpdates.OnExit);
            Assert.Equal([vm.Solution?.FilePath ?? dir], Karvon.Updates.AppUpdates.RestartArguments);

            // Stopped again soon after: the next start draws without the graphics card.
            Karvon.Updates.AppUpdates.OnExit = Karvon.Updates.ExitAction.None;
            var again = new MainWindow { DataContext = NewViewModel(), Width = 800, Height = 600 };
            again.Show();
            again.OnRenderingFailed(new Exception("glXMakeContextCurrent failed"));
            Assert.Equal("software", Environment.GetEnvironmentVariable("KARVON_RENDERING"));
            again.Close();
        }
        finally
        {
            Karvon.Updates.AppUpdates.OnExit = Karvon.Updates.ExitAction.None;
            Karvon.Updates.AppUpdates.RestartArguments = [];
            Environment.SetEnvironmentVariable("KARVON_RENDER_REOPENED", null);
            Environment.SetEnvironmentVariable("KARVON_RENDERING", null);
            if (!closed)
                window.Close();
        }
    }
}
