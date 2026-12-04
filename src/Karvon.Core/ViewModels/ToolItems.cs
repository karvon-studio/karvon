using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Threading;
using AvaloniaEdit.Document;
using CommunityToolkit.Mvvm.ComponentModel;
using Karvon.Lsp;

namespace Karvon.ViewModels;

/// <summary>A row in the Error List.</summary>
public sealed record ErrorItem(
    DiagnosticSeverity Severity,
    string Code,
    string Description,
    string Project,
    string? FilePath,
    int Line,
    int Column,
    string Source)
{
    public string File => FilePath is null ? "" : Path.GetFileName(FilePath);

    public string LineText => Line > 0 ? Line.ToString() : "";

    /// <summary><see cref="Views.VsIcon"/> kind for the severity column.</summary>
    public string SeverityIcon => Severity switch
    {
        DiagnosticSeverity.Error => "Error",
        DiagnosticSeverity.Warning => "Warning",
        _ => "Info",
    };
}

/// <summary>The Error List's rows, given anew at once (a list of thousands is not told of each row it gets).</summary>
public sealed class ErrorItems : ObservableCollection<ErrorItem>
{
    public void ReplaceAll(IEnumerable<ErrorItem> items)
    {
        CheckReentrancy();
        Items.Clear();
        foreach (var item in items)
            Items.Add(item);
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}

/// <summary>A row in the Find Symbol Results / Find References window.</summary>
public sealed record FindResultItem(string FilePath, int Line, int Column, string Preview, LspRange Range)
{
    public string Display => $"{Path.GetFileName(FilePath)}({Line},{Column}): {Preview}";
}

/// <summary>
/// An Output window channel ("Show output from: Build"). Appends are marshalled to the UI thread. ANSI colors in the
/// text (a program's console logger) become <see cref="Spans"/>, drawn like the integrated terminal draws them.
/// </summary>
public sealed partial class OutputChannel : ObservableObject
{
    const int MaxLength = 2_000_000;

    readonly AnsiText _ansi = new();
    readonly List<OutputSpan> _spans = [];
    readonly Lock _gate = new();
    TextDocument? _document;

    /// <summary>Text from other threads that the UI thread has yet to write.</summary>
    System.Text.StringBuilder? _pending;

    public OutputChannel(string name) => Name = name;

    public string Name { get; }

    /// <summary>Made at its first use, on the UI thread: a document answers only to the thread that made it, and a channel may be made on any.</summary>
    public TextDocument Document => _document ??= new();

    /// <summary>The colored runs of the text, in order.</summary>
    public IReadOnlyList<OutputSpan> Spans => _spans;

    public event Action? Appended;

    /// <summary>The text was emptied (a new run).</summary>
    public event Action? Cleared;

    public void Append(string line) => Write(line + "\n");

    /// <summary>Appends text as-is (debuggee output already carries its own newlines).</summary>
    public void AppendRaw(string text) => Write(text);

    /// <summary>
    /// From the UI thread at once; from another, with what else comes before the UI thread takes it, in one go: a line at a
    /// time a build's tens of thousands of warnings kept the window busy for long after it had ended.
    /// </summary>
    void Write(string text)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            lock (_gate)
            {
                if (_pending is { } pending)
                {
                    text = pending.Append(text).ToString();
                    _pending = null;
                }
            }
            AppendText(text);
            return;
        }
        System.Text.StringBuilder batch;
        lock (_gate)
        {
            if (_pending is not null)
            {
                _pending.Append(text);
                return;
            }
            batch = _pending = new System.Text.StringBuilder(text);
        }
        Dispatcher.UIThread.Post(() => Flush(batch));
    }

    /// <summary>What came since the batch began, unless the UI thread wrote it already or the channel was cleared meanwhile.</summary>
    void Flush(System.Text.StringBuilder batch)
    {
        string text;
        lock (_gate)
        {
            if (_pending != batch)
                return;
            _pending = null;
            text = batch.ToString();
        }
        AppendText(text);
    }

    void AppendText(string text)
    {
        var (plain, spans) = _ansi.Parse(text);
        var at = Document.TextLength;
        // The runs go in before the text so the editor colors the new lines when it draws them.
        foreach (var span in spans)
            _spans.Add(span with { Start = span.Start + at });
        Document.Insert(at, plain);
        if (Document.TextLength > MaxLength)
            Trim(Document.TextLength - MaxLength / 2);
        Appended?.Invoke();
    }

    void Trim(int length)
    {
        Document.Remove(0, length);
        for (var i = _spans.Count - 1; i >= 0; i--)
        {
            var span = _spans[i];
            var end = span.Start + span.Length - length;
            if (end <= 0)
                _spans.RemoveAt(i);
            else
                _spans[i] = span with { Start = Math.Max(span.Start - length, 0), Length = end - Math.Max(span.Start - length, 0) };
        }
    }

    public void Clear()
    {
        // What waits to be written goes too.
        lock (_gate)
            _pending = null;
        if (Dispatcher.UIThread.CheckAccess())
            ClearCore();
        else
            Dispatcher.UIThread.Post(ClearCore);
    }

    void ClearCore()
    {
        _spans.Clear();
        _ansi.Reset();
        Document.Text = "";
        Cleared?.Invoke();
    }

    public override string ToString() => L.T(Name);
}
