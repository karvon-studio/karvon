using Avalonia.Logging;
using Avalonia.Platform;

namespace Karvon.Services;

/// <summary>
/// Avalonia's log, watched for a window that stops drawing. Its compositor logs each frame it could not render ("Exception
/// when rendering"); a GLX context that failed (glXMakeContextCurrent) is never made again, so the window stays as it was
/// while it still takes the keys and the mouse. Many such frames in a row: <see cref="Failed"/>, once. A context EGL says
/// it lost is made again by Avalonia: not a failure.
/// </summary>
public sealed class RenderWatch(ILogSink? inner) : ILogSink
{
    readonly Queue<DateTime> _failed = new();
    readonly Lock _lock = new();
    bool _raised;

    /// <summary>The one Karvon Studio's log goes through (<see cref="Install"/>).</summary>
    public static RenderWatch? Current { get; private set; }

    /// <summary>How many frames not drawn, within <see cref="Within"/>, mean the window draws no more.</summary>
    public int Failures { get; init; } = 20;

    public TimeSpan Within { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>The window draws no more (raised on the render thread, once), with the last frame's exception.</summary>
    public event Action<Exception?>? Failed;

    /// <summary>Put in front of the log Avalonia writes to (the trace's): what it logs still goes there.</summary>
    public static void Install()
    {
        if (Logger.Sink is RenderWatch)
            return;
        Current = new RenderWatch(Logger.Sink);
        Logger.Sink = Current;
    }

    public bool IsEnabled(LogEventLevel level, string area) => IsRendering(level, area) || inner?.IsEnabled(level, area) == true;

    public void Log(LogEventLevel level, string area, object? source, string messageTemplate)
    {
        Observe(level, area, messageTemplate, null);
        if (inner?.IsEnabled(level, area) == true)
            inner.Log(level, area, source, messageTemplate);
    }

    public void Log(LogEventLevel level, string area, object? source, string messageTemplate, params object?[] propertyValues)
    {
        Observe(level, area, messageTemplate, propertyValues.OfType<Exception>().FirstOrDefault());
        if (inner?.IsEnabled(level, area) == true)
            inner.Log(level, area, source, messageTemplate, propertyValues);
    }

    static bool IsRendering(LogEventLevel level, string area) => level >= LogEventLevel.Error && area == LogArea.Visual;

    void Observe(LogEventLevel level, string area, string template, Exception? error)
    {
        if (!IsRendering(level, area) || error is PlatformGraphicsContextLostException
            || !(template.StartsWith("Exception when rendering", StringComparison.Ordinal) || template.StartsWith("Unable to make the render interface current", StringComparison.Ordinal)))
            return;
        Action<Exception?>? failed = null;
        lock (_lock)
        {
            var now = DateTime.UtcNow;
            _failed.Enqueue(now);
            while (now - _failed.Peek() > Within)
                _failed.Dequeue();
            if (!_raised && _failed.Count >= Failures)
            {
                _raised = true;
                failed = Failed;
            }
        }
        failed?.Invoke(error);
    }
}
