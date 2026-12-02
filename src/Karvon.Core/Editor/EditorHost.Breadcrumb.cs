using Avalonia.Threading;
using Karvon.Lsp;

namespace Karvon.Editor;

/// <summary>
/// The declarations the caret is in (its namespace, type, member), outermost first: what the breadcrumb under the tab
/// shows. The language server's document symbols, asked again once the document changed.
/// </summary>
public sealed partial class EditorHost
{
    IReadOnlyList<LspDocumentSymbol>? _symbols;
    int _symbolsVersion = -1;
    CancellationTokenSource? _scopesCts;

    /// <summary>The declarations the caret is in, outermost first; none without a language server.</summary>
    public IReadOnlyList<LspDocumentSymbol> CaretScopes { get; private set; } = [];

    public event Action? CaretScopesChanged;

    /// <summary>Asks for them a little after the caret stops (a move or a change of the document).</summary>
    public void ScheduleCaretScopes(int delayMs = 250)
    {
        _scopesCts?.Cancel();
        var cts = _scopesCts = new CancellationTokenSource();
        _ = UpdateCaretScopesAsync(delayMs, cts.Token);
    }

    async Task UpdateCaretScopesAsync(int delayMs, CancellationToken ct)
    {
        try
        {
            await Task.Delay(delayMs, ct);
            if (_lsp is not { } lsp)
            {
                SetCaretScopes([]);
                return;
            }
            FlushChanges();
            if (_symbols is null || _symbolsVersion != _version)
            {
                var version = _version;
                _symbols = await lsp.DocumentSymbolsAsync(FilePath, ct);
                _symbolsVersion = version;
            }
            ct.ThrowIfCancellationRequested();
            var (line, column) = CaretPosition;
            SetCaretScopes(ScopesAt(_symbols, new LspPosition(line - 1, column - 1)));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.Text.Json.JsonException or TimeoutException)
        {
            // The server went away or did not answer: the breadcrumb keeps the file only.
            SetCaretScopes([]);
        }
    }

    void SetCaretScopes(IReadOnlyList<LspDocumentSymbol> scopes)
    {
        if (scopes.Select(s => (s.Name, s.Kind)).SequenceEqual(CaretScopes.Select(s => (s.Name, s.Kind))))
            return;
        Dispatcher.UIThread.Post(() =>
        {
            CaretScopes = scopes;
            CaretScopesChanged?.Invoke();
        });
    }

    /// <summary>The symbols whose whole range holds the position, outermost first.</summary>
    public static IReadOnlyList<LspDocumentSymbol> ScopesAt(IReadOnlyList<LspDocumentSymbol> symbols, LspPosition at)
    {
        var chain = new List<LspDocumentSymbol>();
        for (var level = symbols; level.FirstOrDefault(s => Holds(s.Range, at)) is { } inside; level = inside.Children)
            chain.Add(inside);
        return chain;
    }

    static bool Holds(LspRange range, LspPosition at) =>
        (range.Start.Line < at.Line || range.Start.Line == at.Line && range.Start.Character <= at.Character)
        && (range.End.Line > at.Line || range.End.Line == at.Line && range.End.Character >= at.Character);
}
