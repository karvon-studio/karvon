using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Folding;
using AvaloniaEdit.Rendering;
using AvaloniaEdit.TextMate;
using Karvon.Debugging;
using Karvon.Lsp;

namespace Karvon.Editor;

/// <summary>
/// One open file: the AvaloniaEdit control plus its language-server session (sync, IntelliSense, squiggles,
/// hover, navigation). Kept alive per document so undo history and scroll position survive tab switches.
/// </summary>
public sealed partial class EditorHost : IDisposable, IDebugLineSource
{
    static readonly IBrush EditorBackground = new SolidColorBrush(Karvon.Views.KarvonTheme.Color("#222225"));
    static readonly IBrush EditorForeground = new SolidColorBrush(Karvon.Views.KarvonTheme.Color("#D4D4D4"));
    static readonly IBrush LineNumberBrush = new SolidColorBrush(Karvon.Views.KarvonTheme.Color("#5E5E66"));
    static readonly IBrush SelectionBrush = new SolidColorBrush(Karvon.Views.KarvonTheme.Color("#264F78"));

    static EditorHost() => FindPanel.Install();

    readonly DiagnosticRenderer _diagnostics;
    readonly TextMate.Installation? _textMate;
    readonly TextEditor _primary;
    readonly Grid _viewGrid;
    TextEditor _active;
    readonly List<LspContentChange> _pendingChanges = [];
    FileEncoding _encoding;

    /// <summary>What a file that is no longer valid UTF-8 is read in when another program changed it (the settings' fallback).</summary>
    readonly FileEncoding _fallbackEncoding;

    /// <summary>The file's active encoding.</summary>
    public FileEncoding CurrentEncoding => _encoding;

    /// <summary>The file's encoding as the status bar says it.</summary>
    public string EncodingName => _encoding.DisplayName;

    /// <summary>True when opening the file fell back from invalid UTF-8 to the fallback encoding.</summary>
    public bool UsedEncodingFallback { get; private set; }

    /// <summary>Raised when the active encoding changes (reopen, save with encoding, external BOM change).</summary>
    public event Action? EncodingChanged;
    LspClient? _lsp;
    /// <summary>The linters on the file beside its server (ESLint beside TypeScript's): its text and their diagnostics only.</summary>
    readonly List<LspClient> _linters = [];
    /// <summary>Each server's diagnostics of the file, as last pulled: Ctrl+. asks each for the fixes of its own.</summary>
    Dictionary<LspClient, IReadOnlyList<LspDiagnostic>> _diagnosticsBy = [];
    int _version = 1;
    bool _flushScheduled;
    bool _chordCtrlK;
    bool _chordCtrlM;

    /// <summary>Ctrl+K or Ctrl+M was pressed: the next key is the chord's (Ctrl+M, Ctrl+O, not the window's Ctrl+O).</summary>
    public bool IsInChord => _chordCtrlK || _chordCtrlM;
    CompletionWindow? _completionWindow;
    OverloadInsightWindow? _insightWindow;
    CancellationTokenSource? _diagnosticsCts;
    CancellationTokenSource? _completionCts;
    CancellationTokenSource? _hoverCts;
    BreakpointStore? _breakpoints;
    string[]? _gitBaseline;
    IReadOnlyList<Git.LineChange> _gitChanges = [];
    DispatcherTimer? _gitTimer;
    readonly List<TextAnchor> _breakpointAnchors = [];
    int? _executionLine;

    /// <summary>Editor font size at 100 % (Cascadia Mono 10 pt, Visual Studio's default).</summary>
    public const double BaseFontSize = 13.33;

    public const double MinZoom = 0.2, MaxZoom = 4.0;

    /// <summary>Zoom applied to newly opened documents; follows the last zoom the user picked.</summary>
    public static double DefaultZoom { get; set; } = 1.0;

    public EditorHost(string filePath, FileEncodingPreferences? encodingPreferences = null, FileEncoding? explicitEncoding = null)
    {
        FilePath = filePath;
        _fallbackEncoding = encodingPreferences?.Fallback ?? FileEncodings.Windows1251;
        var bytes = File.ReadAllBytes(filePath);
        string text;
        if (explicitEncoding is not null)
        {
            _encoding = explicitEncoding;
            UsedEncodingFallback = false;
            text = FileEncodings.DecodeWith(bytes, explicitEncoding);
        }
        else
        {
            var decoded = FileEncodings.Decode(filePath, bytes, encodingPreferences);
            _encoding = decoded.Encoding;
            UsedEncodingFallback = decoded.UsedFallback;
            text = decoded.Text;
        }
        LastWriteTimeUtc = File.GetLastWriteTimeUtc(filePath);

        Document = new TextDocument(text) { FileName = filePath };
        Document.UndoStack.ClearAll();
        _diagnostics = new DiagnosticRenderer(Document);
        _primary = _active = CreateView(BaseFontSize * DefaultZoom, out _textMate);
        _viewGrid = new Grid();
        _viewGrid.Children.Add(_primary);

        Document.Changing += OnDocumentChanging;
        Document.Changed += (_, _) =>
        {
            SyncBreakpointsFromAnchors();
            ScheduleGitChanges();
            ScheduleBlame();
            LineBlameEdited();
            ScheduleHints(800);
        };
        Document.UndoStack.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(UndoStack.IsOriginalFile))
                DirtyChanged?.Invoke();
        };
        InitializeOutlining();
        InitializeSemanticColors();
        InitializeViewState();
        InitializeInlineCompletion();
    }

    /// <summary>A pane on the document, with everything the editor does: the first one, and the second after Window > Split.</summary>
    TextEditor CreateView(double fontSize, out TextMate.Installation? textMate)
    {
        var editor = new KarvonTextEditor
        {
            Document = Document,
            ShowLineNumbers = true,
            FontFamily = Application.Current?.FindResource("VsCodeFont") as FontFamily ?? new FontFamily("monospace"),
            FontSize = fontSize,
            Background = EditorBackground,
            Foreground = EditorForeground,
            LineNumbersForeground = LineNumberBrush,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Visible,
        };
        editor.Options.ConvertTabsToSpaces = true;
        editor.Options.IndentationSize = 4;
        editor.Options.HighlightCurrentLine = true;
        editor.Options.EnableHyperlinks = false;
        editor.Options.EnableEmailHyperlinks = false;
        editor.Options.CutCopyWholeLine = true;
        editor.TextArea.SelectionBrush = SelectionBrush;
        editor.TextArea.TextView.CurrentLineBackground = Brushes.Transparent;
        editor.TextArea.TextView.CurrentLineBorder = new Pen(new SolidColorBrush(Karvon.Views.KarvonTheme.Color("#464646")), 2);

        editor.LineNumbersMargin = new Thickness(12, 0, 10, 0);

        textMate = TextMateSupport.Install(editor, FilePath);
        editor.TextArea.TextView.BackgroundRenderers.Add(_diagnostics);
        InstallHints(editor);
        InstallInlineCompletion(editor);
        InstallStickyScroll(editor);
        InstallMultiCaret(editor);

        // The pane clicked or tabbed into is the one commands, the caret and the status bar follow.
        editor.AddHandler(InputElement.PointerPressedEvent, (_, _) => Activate(editor), RoutingStrategies.Tunnel, handledEventsToo: true);
        editor.TextArea.GotFocus += (_, _) => Activate(editor);
        editor.TextArea.TextEntering += OnTextEntering;
        editor.TextArea.TextEntered += OnTextEntered;
        editor.TextArea.Caret.PositionChanged += (_, _) =>
        {
            if (editor == _active)
            {
                CaretMoved?.Invoke();
                ScheduleCaretScopes();
            }
        };
        editor.PointerHover += OnPointerHover;
        editor.PointerHoverStopped += (_, _) => ToolTip.SetIsOpen(editor, false);
        // Quick Info as wide as Visual Studio's: the theme's tooltips stop at 320 pixels.
        editor.Resources["ToolTipContentMaxWidth"] = QuickInfo.MaxWidth;
        editor.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        editor.AddHandler(InputElement.PointerWheelChangedEvent, OnPointerWheel, RoutingStrategies.Tunnel);
        editor.TextArea.AddHandler(InputElement.PointerPressedEvent, (_, e) => OnMultiCaretPointer(e), RoutingStrategies.Tunnel);
        editor.TextArea.AddHandler(InputElement.PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel);
        editor.TextArea.RightClickMovesCaret = true;
        editor.ContextMenu = BuildContextMenu();
        return editor;
    }

    public string FilePath { get; }
    public TextDocument Document { get; }
    /// <summary>The editor the user works in: after Window > Split, the pane last clicked or tabbed into.</summary>
    public TextEditor Editor => _active;

    /// <summary>Every pane on the document: the editor, and the second one after Window > Split.</summary>
    IEnumerable<TextEditor> Views => _second is null ? [_primary] : [_second, _primary];
    public DateTime LastWriteTimeUtc { get; private set; }
    public bool IsDirty => !Document.UndoStack.IsOriginalFile;
    public bool HasLanguageServer => _lsp is not null;
    public IReadOnlyList<LspDiagnostic> Diagnostics { get; private set; } = [];

    public event Action? DirtyChanged;
    public event Action? Saved;

    /// <summary>Git > Compare with Unmodified for this document.</summary>
    public event Action? CompareRequested;

    /// <summary>Ask Claude about this file or selection (opens the Claude Code window).</summary>
    public event Action? AskClaudeRequested;

    public bool HasGitBaseline => _gitBaseline is not null;

    /// <summary>A module's pane beside the editor (see <see cref="EditorPane"/>), set by the workbench when the file opens.</summary>
    public EditorPane? Pane { get; set; }

    readonly List<Func<AbstractMargin>> _margins = [];

    /// <summary>A margin of a module's, left of the others, in each pane of the editor (and the second one after a split).</summary>
    public void AddMargin(Func<AbstractMargin> make)
    {
        _margins.Add(make);
        foreach (var view in Views)
            view.TextArea.LeftMargins.Insert(0, make());
    }

    void AddModuleMargins(TextEditor view)
    {
        foreach (var make in _margins)
            view.TextArea.LeftMargins.Insert(0, make());
    }
    public event Action? CaretMoved;
    public event Action? DiagnosticsChanged;
    public event Action<IReadOnlyList<LspLocation>>? DefinitionsFound;
    public event Action<string, IReadOnlyList<LspLocation>>? ReferencesFound;
    public event Action<string>? StatusMessage;
    public event Func<IReadOnlyDictionary<string, IReadOnlyList<LspTextEdit>>, Task>? WorkspaceEditRequested;
    public event Func<string, Task<string?>>? PromptRequested;

    /// <summary>Applies a code action's edit, which may touch other files or create/rename them.</summary>
    public event Func<IReadOnlyList<LspFileOperation>, Task>? WorkspaceOperationsRequested;

    /// <summary>The modules' own Quick Actions for the file's problems at the caret (shown before the server's).</summary>
    public Func<string, IReadOnlyList<LspDiagnostic>, IReadOnlyList<EditorQuickAction>>? ModuleQuickActions { get; set; }

    // ---- Zoom (Ctrl+wheel, Ctrl+Shift+. / Ctrl+Shift+,) ------------------------------------------------------

    public double Zoom => _primary.FontSize / BaseFontSize;

    public event Action? ZoomChanged;

    public void SetZoom(double zoom)
    {
        zoom = Math.Clamp(Math.Round(zoom, 2), MinZoom, MaxZoom);
        if (Math.Abs(zoom - Zoom) < 0.001)
            return;
        foreach (var view in Views)
            view.FontSize = BaseFontSize * zoom;
        DefaultZoom = zoom;
        ZoomChanged?.Invoke();
    }

    /// <summary>Steps by 10 % like VS: up from 100 % to 110 %, down to 90 %.</summary>
    public void ZoomIn() => SetZoom(Math.Floor(Zoom * 10 + 0.001) / 10 + 0.1);

    public void ZoomOut() => SetZoom(Math.Ceiling(Zoom * 10 - 0.001) / 10 - 0.1);

    void OnPointerWheel(object? sender, PointerWheelEventArgs e)
    {
        if (!Karvon.Views.PlatformKeys.HasCommand(e.KeyModifiers) || e.Delta.Y == 0)
            return;
        if (e.Delta.Y > 0)
            ZoomIn();
        else
            ZoomOut();
        e.Handled = true;
    }

    // ---- Git change margin ---------------------------------------------------------------------------------

    public IReadOnlyList<Git.LineChange> GitChanges => _gitChanges;

    /// <summary>
    /// Sets the HEAD version to compare against: null hides the margin (file outside a repository),
    /// an empty string marks every line as added (untracked file).
    /// </summary>
    public void SetGitBaseline(string? headText)
    {
        _gitBaseline = headText is null ? null : headText.Length == 0 ? [] : Git.LineDiff.SplitLines(headText);
        foreach (var view in Views)
            AddGitMargin(view);
        RecomputeGitChanges();
    }

    void AddGitMargin(TextEditor view)
    {
        if (_gitBaseline is null || view.TextArea.LeftMargins.OfType<GitChangeMargin>().Any())
            return;
        // Change bars sit between the line numbers and the outlining margin, as in VS.
        var margins = view.TextArea.LeftMargins;
        var folding = margins.OfType<FoldingMargin>().FirstOrDefault();
        margins.Insert(folding is null ? margins.Count : margins.IndexOf(folding), new GitChangeMargin(() => _gitChanges));
    }

    void ScheduleGitChanges()
    {
        if (_gitBaseline is null)
            return;
        _gitTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) =>
        {
            _gitTimer!.Stop();
            RecomputeGitChanges();
        });
        _gitTimer.Stop();
        _gitTimer.Start();
    }

    void RecomputeGitChanges()
    {
        _gitChanges = _gitBaseline is null ? [] : Git.LineDiff.Compute(_gitBaseline, Git.LineDiff.SplitLines(Document.Text));
        foreach (var margin in Views.SelectMany(v => v.TextArea.LeftMargins.OfType<GitChangeMargin>()))
            margin.InvalidateVisual();
    }

    // ---- Debugging ------------------------------------------------------------------------------------------

    /// <summary>Evaluates an expression for a hover data tip while the debugger is in break mode.</summary>
    public Func<string, Task<string?>>? DataTipProvider { get; set; }

    public static bool SupportsBreakpoints(string path) =>
        path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".razor", StringComparison.OrdinalIgnoreCase);

    public void AttachBreakpoints(BreakpointStore store)
    {
        if (!SupportsBreakpoints(FilePath) || _breakpoints is not null)
            return;
        _breakpoints = store;
        store.Changed += OnBreakpointsChanged;
        store.VerificationChanged += OnVerificationChanged;
        foreach (var view in Views)
            AddDebugAdornments(view);
        RebuildBreakpointAnchors();
    }

    void AddDebugAdornments(TextEditor view)
    {
        if (_breakpoints is null || view.TextArea.LeftMargins.OfType<BreakpointMargin>().Any())
            return;
        view.TextArea.LeftMargins.Insert(0, new BreakpointMargin(this));
        view.TextArea.TextView.BackgroundRenderers.Add(new DebugLineRenderer(this));
    }

    public IReadOnlyCollection<int> BreakpointLines => _breakpoints?.For(FilePath) ?? [];

    public bool? IsBreakpointVerified(int line) => _breakpoints?.IsVerified(FilePath, line);

    public int? ExecutionLine => _executionLine;

    public void ToggleBreakpoint(int line) => _breakpoints?.Toggle(FilePath, line);

    public BreakpointSettings BreakpointSettingsAt(int line) => _breakpoints?.SettingsOf(FilePath, line) ?? BreakpointSettings.Default;

    /// <summary>A breakpoint's Conditions... or Actions... (true): the workbench shows its settings to edit.</summary>
    public event Action<int, bool>? BreakpointEditRequested;

    public void ShowBreakpointMenu(int line, Control target)
    {
        if (_breakpoints is not { } store)
            return;
        var settings = store.SettingsOf(FilePath, line);
        MenuItem Item(string text, Action action)
        {
            var item = new MenuItem { Header = text };
            item.Click += (_, _) => action();
            return item;
        }
        var menu = new ContextMenu
        {
            ItemsSource = new object[]
            {
                Item("Conditions...", () => BreakpointEditRequested?.Invoke(line, false)),
                Item("Actions...", () => BreakpointEditRequested?.Invoke(line, true)),
                new Separator(),
                Item(settings.Enabled ? L.T("Disable Breakpoint") : L.T("Enable Breakpoint"), () => store.SetEnabled(FilePath, line, !settings.Enabled)),
                Item("Delete Breakpoint", () => store.Remove(FilePath, line)),
            },
        };
        menu.Open(target);
    }

    /// <summary>Shows (or clears) the yellow current-statement marker and brings it into view.</summary>
    public void SetExecutionLine(int? line)
    {
        _executionLine = line;
        RedrawDebugAdornments();
        if (line is { } l && l >= 1 && l <= Document.LineCount)
        {
            RevealOffset(Document.GetLineByNumber(l).Offset);
            Editor.CaretOffset = Document.GetLineByNumber(l).Offset;
            Editor.ScrollToLine(l);
        }
    }

    void OnBreakpointsChanged(string file, bool fromEditor)
    {
        if (file != FilePath)
            return;
        if (!fromEditor)
            RebuildBreakpointAnchors();
        RedrawDebugAdornments();
    }

    void OnVerificationChanged(string file)
    {
        if (file == FilePath)
            RedrawDebugAdornments();
    }

    void RebuildBreakpointAnchors()
    {
        _breakpointAnchors.Clear();
        foreach (var line in BreakpointLines.Where(l => l >= 1 && l <= Document.LineCount))
        {
            var anchor = Document.CreateAnchor(Document.GetLineByNumber(line).Offset);
            anchor.MovementType = AnchorMovementType.BeforeInsertion;
            anchor.SurviveDeletion = true;
            _breakpointAnchors.Add(anchor);
        }
    }

    /// <summary>Breakpoints follow their code when lines are inserted or removed above them.</summary>
    void SyncBreakpointsFromAnchors()
    {
        if (_breakpoints is null || _breakpointAnchors.Count == 0)
            return;
        _breakpoints.Replace(FilePath, _breakpointAnchors.Select(a => a.Line));
    }

    void RedrawDebugAdornments()
    {
        foreach (var view in Views)
        {
            view.TextArea.TextView.InvalidateLayer(KnownLayer.Background);
            foreach (var margin in view.TextArea.LeftMargins.OfType<BreakpointMargin>())
                margin.InvalidateVisual();
        }
    }

    /// <summary>The expression under the pointer for a data tip: identifiers joined by dots (this.Order.Total).</summary>
    string? ExpressionAt(int offset)
    {
        if (offset >= Document.TextLength || !IsIdentifierChar(Document.GetCharAt(offset)))
            return null;
        var start = offset;
        while (start > 0 && (IsIdentifierChar(Document.GetCharAt(start - 1)) || Document.GetCharAt(start - 1) == '.'))
            start--;
        var end = offset;
        while (end < Document.TextLength && IsIdentifierChar(Document.GetCharAt(end)))
            end++;
        var text = Document.GetText(start, end - start).Trim('.');
        return text.Length == 0 || char.IsDigit(text[0]) ? null : text;
    }

    // ---- Language server session ------------------------------------------------------------------------

    /// <summary>
    /// The file served by a language server from now on (opened in it). Once only: a server that starts while the file
    /// opens attaches it both ways, and a second didOpen would be an error to the server (Roslyn ends on one).
    /// </summary>
    public void Attach(LspClient lsp)
    {
        if (!lsp.Handles(FilePath) || _lsp == lsp)
            return;
        Detach();
        // What was typed and not sent yet goes to the linters, which have the file already; the server opens it as it is.
        FlushChanges();
        _lsp = lsp;
        lsp.DiagnosticsPublished += OnDiagnosticsPublished;
        _ = lsp.DidOpenAsync(FilePath, Document.Text);
        lsp.HintsRefreshRequested += OnHintsRefreshRequested;
        ScheduleDiagnostics(200);
        ScheduleOutlining(300);
        ScheduleSemanticTokens(300);
        _symbols = null;
        ScheduleCaretScopes(400);
        ScheduleHints(500);
    }

    void OnHintsRefreshRequested() => Dispatcher.UIThread.Post(() => ScheduleHints(100));

    public void Detach()
    {
        if (_lsp is { } lsp)
        {
            lsp.DiagnosticsPublished -= OnDiagnosticsPublished;
            lsp.HintsRefreshRequested -= OnHintsRefreshRequested;
        }
        _lsp = null;
        if (_linters.Count == 0)
            _pendingChanges.Clear();
    }

    /// <summary>
    /// A linter on the file from now on, its diagnostics beside its server's (ESLint's beside TypeScript's): it gets the
    /// file's text and edits too. Once only, as <see cref="Attach"/>.
    /// </summary>
    public void AttachLinter(LspClient linter)
    {
        if (!linter.Handles(FilePath) || _linters.Contains(linter) || _lsp == linter)
            return;
        FlushChanges();
        _linters.Add(linter);
        linter.DiagnosticsPublished += OnDiagnosticsPublished;
        _ = linter.DidOpenAsync(FilePath, Document.Text);
        ScheduleDiagnostics(200);
    }

    /// <summary>A linter that stopped: its diagnostics go.</summary>
    public void DetachLinter(LspClient linter)
    {
        if (!_linters.Remove(linter))
            return;
        linter.DiagnosticsPublished -= OnDiagnosticsPublished;
        if (_lsp is null && _linters.Count == 0)
        {
            _pendingChanges.Clear();
            ShowDiagnostics([]);
        }
        else
            ScheduleDiagnostics(0);
    }

    /// <summary>The linters on the file (for the tests).</summary>
    internal IReadOnlyList<LspClient> Linters => _linters;

    /// <summary>A server that pushes its diagnostics sent this file's: they show at once.</summary>
    void OnDiagnosticsPublished(string path)
    {
        if (path == FilePath)
            Dispatcher.UIThread.Post(() => ScheduleDiagnostics(0));
    }

    void OnDocumentChanging(object? sender, DocumentChangeEventArgs e)
    {
        if (_lsp is null && _linters.Count == 0)
            return;
        // Positions are computed against the pre-change text, as LSP incremental sync requires.
        var start = TextPositions.ToPosition(Document, e.Offset);
        var end = TextPositions.ToPosition(Document, e.Offset + e.RemovalLength);
        _pendingChanges.Add(new LspContentChange(new LspRange(start, end), e.InsertedText.Text));
        if (!_flushScheduled)
        {
            _flushScheduled = true;
            Dispatcher.UIThread.Post(FlushChanges, DispatcherPriority.Background);
        }
    }

    /// <summary>Sends buffered edits; called before every request so the server sees what the user sees.</summary>
    public void FlushChanges()
    {
        _flushScheduled = false;
        if (_pendingChanges.Count == 0 || _lsp is null && _linters.Count == 0)
            return;
        var changes = _pendingChanges.ToList();
        _pendingChanges.Clear();
        _version++;
        IReadOnlyList<LspContentChange> For(LspClient server) => server.WantsWholeDocument ? [new LspContentChange(null, Document.Text)] : changes;
        if (_lsp is { } lsp)
            _ = lsp.DidChangeAsync(FilePath, _version, For(lsp));
        foreach (var linter in _linters)
            _ = linter.DidChangeAsync(FilePath, _version, For(linter));
        ScheduleDiagnostics();
    }

    public void ScheduleDiagnostics(int delayMs = 600)
    {
        if (_lsp is null && _linters.Count == 0)
            return;
        _diagnosticsCts?.Cancel();
        var cts = _diagnosticsCts = new CancellationTokenSource();
        _ = PullDiagnosticsAsync(delayMs, cts.Token);
    }

    async Task PullDiagnosticsAsync(int delayMs, CancellationToken ct)
    {
        try
        {
            await Task.Delay(delayMs, ct);
            FlushChanges();
            var servers = new[] { _lsp }.Concat(_linters).OfType<LspClient>().ToList();
            if (servers.Count == 0)
                return;
            // The server's and each linter's: one that fails keeps its last ones off, the others still show.
            async Task<IReadOnlyList<LspDiagnostic>?> Of(LspClient server)
            {
                try
                {
                    return await server.DiagnosticsAsync(FilePath, ct);
                }
                catch (Exception ex) when (ex is LspException or IOException)
                {
                    return null;
                }
            }
            var lists = await Task.WhenAll(servers.Select(Of));
            if (ct.IsCancellationRequested || lists.All(l => l is null))
                return;
            _diagnosticsBy = servers.Zip(lists).Where(p => p.Second is not null).ToDictionary(p => p.First, p => p.Second!);
            ShowDiagnostics([.. lists.OfType<IReadOnlyList<LspDiagnostic>>().SelectMany(l => l)]);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is LspException or IOException)
        {
        }
    }

    void ShowDiagnostics(IReadOnlyList<LspDiagnostic> list)
    {
        Diagnostics = list;
        _diagnostics.SetDiagnostics(list);
        foreach (var view in Views)
            view.TextArea.TextView.InvalidateLayer(KnownLayer.Selection);
        DiagnosticsChanged?.Invoke();
    }

    // ---- Typing: IntelliSense --------------------------------------------------------------------------

    static bool IsIdentifierChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    bool IsRazor => FilePath.EndsWith(".razor", StringComparison.OrdinalIgnoreCase) || FilePath.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase);

    void OnTextEntering(object? sender, TextInputEventArgs e)
    {
        // Several carets: what is typed goes in at each.
        if (_carets.Count > 0 && e.Text is { Length: > 0 } typed)
        {
            InsertAtCarets(typed);
            e.Handled = true;
            return;
        }
        if (_completionWindow is null || string.IsNullOrEmpty(e.Text))
            return;
        var c = e.Text[0];
        if (IsIdentifierChar(c))
            return;
        // VS commits the hard-selected item on punctuation, but only once the user has typed a filter.
        var typedFilter = Editor.CaretOffset > _completionWindow.StartOffset;
        if (typedFilter && ".;,()[]<>=+-*/&|!?: ".Contains(c) && _completionWindow.CompletionList.SelectedItem is not null)
            _completionWindow.CompletionList.RequestInsertion(e);
        else
            _completionWindow.Close();
    }

    void OnTextEntered(object? sender, TextInputEventArgs e)
    {
        if (string.IsNullOrEmpty(e.Text))
            return;
        ScheduleInlineCompletion();
        if (_lsp is null)
            return;
        var c = e.Text[^1];
        if (c == '.' || (IsRazor && (c == '<' || c == '@')))
        {
            RequestCompletion(c.ToString());
        }
        else if (IsIdentifierChar(c) && !char.IsDigit(c) && _completionWindow is null)
        {
            var before = Editor.CaretOffset - 2;
            if (before < 0 || !IsIdentifierChar(Document.GetCharAt(before)))
                RequestCompletion(null);
        }

        if (c is '(' or ',')
            RequestSignatureHelp();
        else if (c == ')')
            _insightWindow?.Close();
    }

    int FindWordStart(int offset)
    {
        var start = offset;
        while (start > 0 && IsIdentifierChar(Document.GetCharAt(start - 1)))
            start--;
        return start;
    }

    public async void RequestCompletion(string? triggerCharacter)
    {
        if (_lsp is not { } lsp)
            return;
        FlushChanges();
        var caret = Editor.CaretOffset;
        var line = Document.GetLineByOffset(caret).LineNumber;
        _completionCts?.Cancel();
        var cts = _completionCts = new CancellationTokenSource();
        LspCompletionList list;
        try
        {
            list = await lsp.CompletionAsync(FilePath, TextPositions.ToPosition(Document, caret), triggerCharacter, cts.Token);
        }
        catch (Exception ex) when (ex is OperationCanceledException or LspException or IOException)
        {
            return;
        }
        if (cts.IsCancellationRequested || list.Items.Count == 0)
            return;
        var now = Editor.CaretOffset;
        if (now < caret - 1 || Document.GetLineByOffset(now).LineNumber != line)
            return;

        var start = list.Items[0].TextEdit is { } edit
            ? Math.Min(TextPositions.ToOffset(Document, edit.Range.Start), now)
            : FindWordStart(caret);
        if (triggerCharacter is null)
            list = list with { Items = [.. list.Items, .. SnippetCompletions(start)] };
        ShowCompletion(list, start);
    }

    void ShowCompletion(LspCompletionList list, int start)
    {
        _completionWindow?.Close();
        DismissInlineSuggestion();
        var window = new CompletionWindow(Editor.TextArea)
        {
            StartOffset = start,
            EndOffset = Editor.CaretOffset,
            CloseWhenCaretAtBeginning = false,
            CloseAutomatically = true,
        };
        var data = window.CompletionList.CompletionData;
        foreach (var item in list.Items.OrderBy(i => i.SortText ?? i.Label, StringComparer.Ordinal))
            data.Add(new CompletionData(item, OnCompletionCommitted));
        window.Closed += (_, _) =>
        {
            if (_completionWindow == window)
                _completionWindow = null;
        };
        window.CompletionList.SelectionChanged += (_, _) => ResolveSelected(window);
        _completionWindow = window;
        window.Show();
        var typed = Document.GetText(start, Math.Max(0, Editor.CaretOffset - start));
        if (typed.Length > 0)
            window.CompletionList.SelectItem(typed);
    }

    async void ResolveSelected(CompletionWindow window)
    {
        if (_lsp is not { } lsp || window.CompletionList.SelectedItem is not CompletionData data || !data.Item.NeedsResolve)
            return;
        try
        {
            var (resolved, doc) = await lsp.ResolveCompletionAsync(data.Item, CancellationToken.None);
            data.SetDocumentation(resolved, doc);
        }
        catch (Exception ex) when (ex is LspException or IOException)
        {
        }
    }

    /// <summary>After insertion, resolve the item for extra edits such as the "using" directive VS adds.</summary>
    async void OnCompletionCommitted(LspCompletionItem item, int insertionStart)
    {
        if (_lsp is not { } lsp)
            return;
        var edits = item.AdditionalTextEdits;
        if (edits.Count == 0 && item.NeedsResolve)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                edits = (await lsp.ResolveCompletionAsync(item, cts.Token)).Item.AdditionalTextEdits;
            }
            catch (Exception ex) when (ex is OperationCanceledException or LspException or IOException)
            {
                return;
            }
        }
        // Positions refer to the text before insertion; only edits above the insertion point are still valid.
        var applicable = edits
            .Select(e => (Edit: e, Start: TextPositions.ToOffset(Document, e.Range.Start), End: TextPositions.ToOffset(Document, e.Range.End)))
            .Where(e => e.End <= insertionStart)
            .OrderByDescending(e => e.Start)
            .ToList();
        if (applicable.Count == 0)
            return;
        Document.BeginUpdate();
        try
        {
            foreach (var (edit, s, e) in applicable)
                Document.Replace(s, e - s, edit.NewText);
        }
        finally
        {
            Document.EndUpdate();
        }
    }

    async void RequestSignatureHelp()
    {
        if (_lsp is not { } lsp)
            return;
        FlushChanges();
        LspSignatureHelp? help;
        try
        {
            help = await lsp.SignatureHelpAsync(FilePath, TextPositions.ToPosition(Document, Editor.CaretOffset), CancellationToken.None);
        }
        catch (Exception ex) when (ex is LspException or IOException)
        {
            return;
        }
        if (help is null)
        {
            _insightWindow?.Close();
            return;
        }
        if (_insightWindow is { } existing)
        {
            existing.Provider = new SignatureProvider(help);
            return;
        }
        var window = new OverloadInsightWindow(Editor.TextArea) { Provider = new SignatureProvider(help) };
        window.Closed += (_, _) => _insightWindow = null;
        _insightWindow = window;
        window.Show();
    }

    // ---- Hover --------------------------------------------------------------------------------------------

    async void OnPointerHover(object? sender, PointerEventArgs e)
    {
        var editor = sender as TextEditor ?? Editor;
        var pos = editor.GetPositionFromPoint(e.GetPosition(editor));
        if (pos is not { } p)
            return;
        var offset = Document.GetOffset(p.Location);
        var diagnostics = _diagnostics.At(offset).ToList();
        string? dataTip = null;
        if (DataTipProvider is { } provider && ExpressionAt(offset) is { } expression && await provider(expression) is { } value)
            dataTip = $"{expression} = {value}";
        string? hover = null;
        if (_lsp is { } lsp)
        {
            FlushChanges();
            _hoverCts?.Cancel();
            var cts = _hoverCts = new CancellationTokenSource();
            try
            {
                hover = await lsp.HoverAsync(FilePath, TextPositions.ToPosition(Document, offset), cts.Token);
            }
            catch (Exception ex) when (ex is OperationCanceledException or LspException or IOException)
            {
                return;
            }
            if (cts.IsCancellationRequested)
                return;
        }
        if (string.IsNullOrWhiteSpace(hover) && diagnostics.Count == 0 && dataTip is null)
            return;
        ToolTip.SetTip(editor, QuickInfo.Build(hover, diagnostics, dataTip));
        ToolTip.SetIsOpen(editor, true);
    }

    // ---- Commands -------------------------------------------------------------------------------------------

    void OnKeyDown(object? sender, KeyEventArgs e)
    {
        // A chord's second key is the chord's, even Escape or Tab while a suggestion shows.
        if (!_chordCtrlK && !_chordCtrlM && OnSuggestionKey(e) || OnMultiCaretKey(e))
        {
            e.Handled = true;
            return;
        }
        // The command modifier: Ctrl, Cmd on a Mac.
        var ctrl = Karvon.Views.PlatformKeys.HasCommand(e.KeyModifiers);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        if (_chordCtrlM)
        {
            _chordCtrlM = false;
            e.Handled = true;
            if (!ctrl || !HandleOutliningChord(e.Key))
                StatusMessage?.Invoke(L.F("The key combination (Ctrl+M, {0}) is not a command.", e.Key));
            return;
        }
        if (_chordCtrlK)
        {
            _chordCtrlK = false;
            e.Handled = true;
            switch (e.Key)
            {
                case Key.D when ctrl: _ = FormatDocumentAsync(); break;
                case Key.C when ctrl: ToggleLineComment(comment: true); break;
                case Key.U when ctrl: ToggleLineComment(comment: false); break;
                case Key.OemQuestion or Key.Divide when ctrl: ToggleLineComment(comment: null); break;
                default: StatusMessage?.Invoke(L.F("The key combination (Ctrl+K, {0}) is not a command.", e.Key)); break;
            }
            return;
        }

        switch (e.Key)
        {
            case Key.M when ctrl && !shift:
                _chordCtrlM = true;
                StatusMessage?.Invoke("(Ctrl+M) was pressed. Waiting for second key of chord...");
                e.Handled = true;
                break;
            case Key.K when ctrl && !shift:
                _chordCtrlK = true;
                StatusMessage?.Invoke("(Ctrl+K) was pressed. Waiting for second key of chord...");
                e.Handled = true;
                break;
            case Key.Space when ctrl && shift:
                RequestSignatureHelp();
                e.Handled = true;
                break;
            case Key.Space when ctrl:
            case Key.J when ctrl:
                RequestCompletion(null);
                e.Handled = true;
                break;
            case Key.Tab when e.KeyModifiers == KeyModifiers.None && ExpandSnippet():
                e.Handled = true;
                break;
            case Key.F12 when shift:
                _ = FindReferencesAsync(Editor.CaretOffset);
                e.Handled = true;
                break;
            case Key.F12 when ctrl:
                _ = GoToAsync(Editor.CaretOffset, implementation: true);
                e.Handled = true;
                break;
            case Key.F12:
                _ = GoToAsync(Editor.CaretOffset, implementation: false);
                e.Handled = true;
                break;
            case Key.F2:
                _ = RenameAsync();
                e.Handled = true;
                break;
            case Key.OemPeriod when ctrl && !shift:
            case Key.Enter when e.KeyModifiers == KeyModifiers.Alt:
                ShowQuickActions();
                e.Handled = true;
                break;
            case Key.OemPeriod when ctrl && shift:
            case Key.OemPlus when ctrl:
            case Key.Add when ctrl:
                ZoomIn();
                e.Handled = true;
                break;
            case Key.OemComma when ctrl && shift:
            case Key.Subtract when ctrl:
                ZoomOut();
                e.Handled = true;
                break;
            case Key.D0 when ctrl:
            case Key.NumPad0 when ctrl:
                SetZoom(1.0);
                e.Handled = true;
                break;
            case Key.F9 when _breakpoints is not null:
                ToggleBreakpoint(Editor.TextArea.Caret.Line);
                e.Handled = true;
                break;
            // Visual Studio's text editing keys (EditorHost.EditCommands.cs).
            case Key.D when ctrl && !shift && !alt:
                Duplicate();
                e.Handled = true;
                break;
            case Key.Up or Key.Down when e.KeyModifiers == KeyModifiers.Alt:
                MoveSelectedLines(down: e.Key == Key.Down);
                e.Handled = true;
                break;
            case Key.L when ctrl && !alt:
                if (shift)
                    DeleteLines();
                else
                    CutLines();
                e.Handled = true;
                break;
            case Key.Enter when ctrl && !alt:
                OpenLine(below: shift);
                e.Handled = true;
                break;
            case Key.U when ctrl && !alt:
                ChangeCase(upper: shift);
                e.Handled = true;
                break;
            case Key.OemCloseBrackets when ctrl && !alt:
                GoToMatchingBrace(select: shift);
                e.Handled = true;
                break;
            case Key.W when ctrl && !shift && !alt:
                SelectCurrentWord();
                e.Handled = true;
                break;
            case Key.F3 when ctrl && !alt:
                FindNextSelected(backward: shift);
                e.Handled = true;
                break;
        }
    }

    void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!Karvon.Views.PlatformKeys.HasCommand(e.KeyModifiers) || !e.GetCurrentPoint(Editor).Properties.IsLeftButtonPressed)
            return;
        var pos = Editor.GetPositionFromPoint(e.GetPosition(Editor));
        if (pos is { } p)
        {
            e.Handled = true;
            _ = GoToAsync(Document.GetOffset(p.Location), implementation: false);
        }
    }

    // ---- Quick Actions (Ctrl+.) ---------------------------------------------------------------------------

    /// <summary>The problems Quick Actions are for: the one under the caret, else those on its line.</summary>
    List<LspDiagnostic> CaretDiagnostics()
    {
        var caret = Editor.CaretOffset;
        var line = Document.GetLineByOffset(caret).LineNumber - 1;
        var diagnostics = _diagnostics.At(caret).ToList();
        return diagnostics.Count > 0 ? diagnostics : Diagnostics.Where(d => d.Range.Start.Line <= line && d.Range.End.Line >= line).ToList();
    }

    /// <summary>The modules' Quick Actions for the problems at the caret.</summary>
    internal IReadOnlyList<EditorQuickAction> GetModuleQuickActions() =>
        ModuleQuickActions is { } provider && CaretDiagnostics() is { Count: > 0 } diagnostics ? provider(FilePath, diagnostics) : [];

    /// <summary>Code actions for the selection, or for the diagnostic under (or on the line of) the caret.</summary>
    internal async Task<IReadOnlyList<LspCodeAction>> GetQuickActionsAsync()
    {
        var servers = new[] { _lsp }.Concat(_linters).OfType<LspClient>().ToList();
        if (servers.Count == 0)
            return [];
        FlushChanges();
        var caret = Editor.CaretOffset;
        var diagnostics = CaretDiagnostics();
        LspRange range;
        var selection = Editor.TextArea.Selection;
        if (!selection.IsEmpty)
            range = new LspRange(TextPositions.ToPosition(Document, selection.SurroundingSegment.Offset),
                TextPositions.ToPosition(Document, selection.SurroundingSegment.EndOffset));
        else if (diagnostics.Count > 0 && _diagnostics.At(caret).Any())
            range = diagnostics[0].Range;
        else
            range = new LspRange(TextPositions.ToPosition(Document, caret), TextPositions.ToPosition(Document, caret));
        // The file's server's, then each linter's for its own problems there.
        var actions = new List<LspCodeAction>();
        foreach (var server in servers)
        {
            var own = _diagnosticsBy.TryGetValue(server, out var its) ? diagnostics.Where(its.Contains).ToList() : diagnostics;
            if (server != _lsp && (own.Count == 0 || !server.ProvidesCodeActions))
                continue;
            try
            {
                actions.AddRange(await server.CodeActionsAsync(FilePath, range, own, CancellationToken.None));
            }
            catch (Exception ex) when (ex is LspException or IOException)
            {
                if (server == _lsp)
                    StatusMessage?.Invoke(ex.Message);
            }
        }
        return actions;
    }

    public async void ShowQuickActions() => await ShowQuickActionsAsync();

    /// <summary>Opens the Quick Actions menu at the caret; returns it (null when there is nothing to offer).</summary>
    internal async Task<ContextMenu?> ShowQuickActionsAsync()
    {
        var own = GetModuleQuickActions();
        var actions = await GetQuickActionsAsync();
        if (actions.Count == 0 && own.Count == 0)
        {
            StatusMessage?.Invoke(L.T("No quick actions available here."));
            return null;
        }
        var menu = new ContextMenu { ItemsSource = own.Select(ModuleActionItem).Concat(actions.Select(QuickActionItem)).ToList() };
        var view = Editor.TextArea.TextView;
        var caret = Editor.TextArea.Caret.CalculateCaretRectangle();
        var anchor = view.TranslatePoint(new Point(caret.X - view.HorizontalOffset, caret.Y - view.VerticalOffset), Editor) ?? default;
        menu.Placement = PlacementMode.Bottom;
        menu.PlacementRect = new Rect(anchor.X, anchor.Y, 1, caret.Height);
        menu.Opened += (_, _) =>
        {
            if (menu.ItemsView.Count > 0 && menu.ContainerFromIndex(0) is MenuItem first)
                first.Focus(NavigationMethod.Directional);
        };
        menu.Closed += (_, _) => Editor.TextArea.Focus();
        menu.Open(Editor);
        return menu;
    }

    static MenuItem ModuleActionItem(EditorQuickAction action)
    {
        var item = new MenuItem
        {
            Header = action.Title,
            Icon = new TextBlock { Text = "💡", FontSize = 11, VerticalAlignment = VerticalAlignment.Center },
        };
        item.Click += (_, _) => _ = action.RunAsync();
        return item;
    }

    MenuItem QuickActionItem(LspCodeAction action)
    {
        var item = new MenuItem
        {
            Header = action.Title,
            Icon = new TextBlock { Text = "💡", FontSize = 11, VerticalAlignment = VerticalAlignment.Center },
        };
        if (action.Children.Count > 0)
            item.ItemsSource = action.Children.Select(QuickActionItem).ToList();
        else if (action.IsFixAll)
        {
            // Visual Studio's Fix all occurrences in: Document, Project, Solution.
            item.ItemsSource = action.FixAllScopes.Select(scope =>
            {
                var choice = new MenuItem { Header = L.F("Fix all occurrences in {0}", scope) };
                choice.Click += (_, _) => _ = ApplyFixAllAsync(action, scope);
                return choice;
            }).ToList();
        }
        else
            item.Click += (_, _) => _ = ApplyCodeActionAsync(action);
        return item;
    }

    /// <summary>A Fix All applied in a scope (the files it touches edited, opened or not).</summary>
    internal async Task ApplyFixAllAsync(LspCodeAction action, string scope)
    {
        if ((action.Server ?? _lsp) is not { } lsp)
            return;
        FlushChanges();
        IReadOnlyList<LspFileOperation> ops;
        try
        {
            ops = await lsp.ResolveFixAllAsync(action, scope, CancellationToken.None);
        }
        catch (Exception ex) when (ex is LspException or IOException)
        {
            StatusMessage?.Invoke(ex.Message);
            return;
        }
        if (ops.Count == 0)
        {
            StatusMessage?.Invoke($"Nothing to fix in the {scope.ToLowerInvariant()}.");
            return;
        }
        if (WorkspaceOperationsRequested is not null)
            await WorkspaceOperationsRequested.Invoke(ops);
        else
            foreach (var op in ops.Where(o => o.Kind == "edit" && o.Path == FilePath))
                ApplyEdits(op.Edits);
        StatusMessage?.Invoke($"Fixed in the {scope.ToLowerInvariant()} ({ops.Count} file{(ops.Count == 1 ? "" : "s")}): {action.Title}");
    }

    internal async Task ApplyCodeActionAsync(LspCodeAction action)
    {
        if ((action.Server ?? _lsp) is not { } lsp)
            return;
        IReadOnlyList<LspFileOperation> ops;
        try
        {
            // One that runs a command of the server's (ESLint's fixes) has no edit to resolve: the command makes it.
            ops = action.HasCommand && !action.Raw.TryGetProperty("edit", out _) ? [] : await lsp.ResolveCodeActionAsync(action, CancellationToken.None);
        }
        catch (Exception ex) when (ex is LspException or IOException)
        {
            StatusMessage?.Invoke(ex.Message);
            return;
        }
        if (ops.Count == 0 && !action.HasCommand)
            return;
        if (WorkspaceOperationsRequested is not null)
            await WorkspaceOperationsRequested.Invoke(ops);
        else
            foreach (var op in ops.Where(o => o.Kind == "edit" && o.Path == FilePath))
                ApplyEdits(op.Edits);
        if (action.HasCommand)
        {
            FlushChanges();
            try
            {
                await lsp.RunCommandAsync(action, CancellationToken.None);
            }
            catch (Exception ex) when (ex is LspException or IOException)
            {
                StatusMessage?.Invoke(ex.Message);
                return;
            }
        }
        StatusMessage?.Invoke($"Applied: {action.Title}");
    }

    ContextMenu BuildContextMenu()
    {
        static object Header(string text, string gesture) => new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Children =
            {
                new TextBlock { Text = text },
                new TextBlock { Text = gesture, Margin = new Thickness(32, 0, 0, 0), Foreground = Brushes.Gray, [Grid.ColumnProperty] = 1 },
            },
        };
        MenuItem Item(string text, string gesture, Action action)
        {
            var item = new MenuItem { Header = Header(text, gesture) };
            item.Click += (_, _) => action();
            return item;
        }
        var compare = Item(L.T("Compare with Unmodified"), "", () => CompareRequested?.Invoke());
        var blame = Item("Blame (Annotate)", "", () => _ = ToggleBlameAsync());
        blame.ToggleType = MenuItemToggleType.CheckBox;
        var menu = new ContextMenu
        {
            ItemsSource = new object[]
            {
                Item("Ask Claude", "Ctrl+Esc", () => AskClaudeRequested?.Invoke()),
                new Separator(),
                Item(L.T("Quick Actions and Refactorings..."), "Ctrl+.", ShowQuickActions),
                Item("Rename...", "F2", () => _ = RenameAsync()),
                new Separator(),
                Item("Go To Definition", "F12", () => _ = GoToAsync(Editor.CaretOffset, implementation: false)),
                Item("Go To Implementation", "Ctrl+F12", () => _ = GoToAsync(Editor.CaretOffset, implementation: true)),
                Item("Find All References", "Shift+F12", () => _ = FindReferencesAsync(Editor.CaretOffset)),
                new Separator(),
                Item("Format Document", "Ctrl+K, Ctrl+D", () => _ = FormatDocumentAsync()),
                Item("Toggle Breakpoint", "F9", () => ToggleBreakpoint(Editor.TextArea.Caret.Line)),
                new MenuItem
                {
                    Header = L.T("Breakpoint"),
                    ItemsSource = new object[]
                    {
                        Item("Insert Conditional Breakpoint...", "", () => BreakpointEditRequested?.Invoke(Editor.TextArea.Caret.Line, false)),
                        Item("Insert Tracepoint...", "", () => BreakpointEditRequested?.Invoke(Editor.TextArea.Caret.Line, true)),
                    },
                },
                new MenuItem
                {
                    Header = L.T("Outlining"),
                    ItemsSource = new object[]
                    {
                        Item("Toggle Outlining Expansion", "Ctrl+M, Ctrl+M", ToggleOutliningExpansion),
                        Item("Toggle All Outlining", "Ctrl+M, Ctrl+L", ToggleAllOutlining),
                        Item("Collapse to Definitions", "Ctrl+M, Ctrl+O", CollapseToDefinitions),
                        Item("Expand All Outlining", "Ctrl+M, Ctrl+X", ExpandAllOutlining),
                    },
                },
                new Separator(),
                compare,
                blame,
                new Separator(),
                Item("Cut", "Ctrl+X", () => Editor.Cut()),
                Item("Copy", "Ctrl+C", () => Editor.Copy()),
                Item("Paste", "Ctrl+V", () => Editor.Paste()),
            },
        };
        menu.Opening += (_, _) =>
        {
            compare.IsEnabled = HasGitBaseline;
            blame.IsEnabled = HasGitBaseline && BlameProvider is not null;
            blame.IsChecked = IsBlameShown;
        };
        return menu;
    }

    public async Task GoToAsync(int offset, bool implementation)
    {
        if (_lsp is not { } lsp)
            return;
        FlushChanges();
        try
        {
            var pos = TextPositions.ToPosition(Document, offset);
            var locations = implementation
                ? await lsp.ImplementationAsync(FilePath, pos, CancellationToken.None)
                : await lsp.DefinitionAsync(FilePath, pos, CancellationToken.None);
            if (locations.Count == 0)
                StatusMessage?.Invoke(L.T("Cannot navigate to the symbol under the caret."));
            else
                DefinitionsFound?.Invoke(locations);
        }
        catch (Exception ex) when (ex is LspException or IOException)
        {
            StatusMessage?.Invoke(ex.Message);
        }
    }

    public async Task FindReferencesAsync(int offset)
    {
        if (_lsp is not { } lsp)
            return;
        FlushChanges();
        var start = FindWordStart(offset);
        var end = offset;
        while (end < Document.TextLength && IsIdentifierChar(Document.GetCharAt(end)))
            end++;
        var symbol = Document.GetText(start, end - start);
        StatusMessage?.Invoke($"Finding references to '{symbol}'...");
        try
        {
            var refs = await lsp.ReferencesAsync(FilePath, TextPositions.ToPosition(Document, offset), CancellationToken.None);
            ReferencesFound?.Invoke(symbol, refs);
        }
        catch (Exception ex) when (ex is LspException or IOException)
        {
            StatusMessage?.Invoke(ex.Message);
        }
    }

    public async Task FormatDocumentAsync()
    {
        if (_lsp is not { } lsp)
            return;
        FlushChanges();
        try
        {
            var edits = await lsp.FormatAsync(FilePath, Document.Text, Editor.Options.IndentationSize, Editor.Options.ConvertTabsToSpaces, CancellationToken.None);
            ApplyEdits(edits);
        }
        catch (Exception ex) when (ex is LspException or IOException)
        {
            StatusMessage?.Invoke(ex.Message);
        }
    }

    async Task RenameAsync()
    {
        if (_lsp is not { } lsp || PromptRequested is null)
            return;
        var offset = Editor.CaretOffset;
        var start = FindWordStart(offset);
        var end = offset;
        while (end < Document.TextLength && IsIdentifierChar(Document.GetCharAt(end)))
            end++;
        if (end == start)
            return;
        var newName = await PromptRequested.Invoke(Document.GetText(start, end - start));
        if (string.IsNullOrWhiteSpace(newName))
            return;
        FlushChanges();
        try
        {
            var edits = await lsp.RenameAsync(FilePath, TextPositions.ToPosition(Document, offset), newName, CancellationToken.None);
            if (edits is null || edits.Count == 0)
                StatusMessage?.Invoke(L.T("This symbol cannot be renamed."));
            else if (WorkspaceEditRequested is not null)
                await WorkspaceEditRequested.Invoke(edits);
        }
        catch (Exception ex) when (ex is LspException or IOException)
        {
            StatusMessage?.Invoke(ex.Message);
        }
    }

    /// <summary>Applies LSP edits (all relative to the current text) as a single undo step.</summary>
    public void ApplyEdits(IReadOnlyList<LspTextEdit> edits)
    {
        if (edits.Count == 0)
            return;
        var resolved = edits
            .Select(e => (e.NewText, Start: TextPositions.ToOffset(Document, e.Range.Start), End: TextPositions.ToOffset(Document, e.Range.End)))
            .OrderByDescending(e => e.Start)
            .ToList();
        Document.BeginUpdate();
        try
        {
            foreach (var (text, s, e) in resolved)
                Document.Replace(s, e - s, text);
        }
        finally
        {
            Document.EndUpdate();
        }
    }

    /// <summary>Ctrl+K, Ctrl+C: the selected lines commented out; Ctrl+K, Ctrl+U: back in; Ctrl+K, Ctrl+/ (null): out unless all are.</summary>
    public void ToggleLineComment(bool? comment)
    {
        if (CommentSyntax(FilePath) is not var (prefix, suffix))
            return;
        var selection = Editor.TextArea.Selection;
        var startLine = Document.GetLineByOffset(selection.IsEmpty ? Editor.CaretOffset : selection.SurroundingSegment.Offset).LineNumber;
        var endLine = Document.GetLineByOffset(selection.IsEmpty ? Editor.CaretOffset : selection.SurroundingSegment.EndOffset).LineNumber;
        var commentOut = comment ?? Enumerable.Range(startLine, endLine - startLine + 1).Select(n => Document.GetText(Document.GetLineByNumber(n)).TrimStart())
            .Any(text => text.Length > 0 && !text.StartsWith(prefix, StringComparison.Ordinal));
        Document.BeginUpdate();
        try
        {
            for (var n = endLine; n >= startLine; n--)
            {
                var line = Document.GetLineByNumber(n);
                var text = Document.GetText(line);
                var indent = text.Length - text.TrimStart().Length;
                if (commentOut)
                {
                    if (text.Trim().Length == 0)
                        continue;
                    if (suffix.Length > 0)
                        Document.Insert(line.EndOffset, suffix);
                    Document.Insert(line.Offset + indent, prefix);
                }
                else if (text.TrimStart().StartsWith(prefix, StringComparison.Ordinal))
                {
                    if (suffix.Length > 0 && text.TrimEnd().EndsWith(suffix, StringComparison.Ordinal))
                    {
                        var end = line.Offset + text.TrimEnd().Length - suffix.Length;
                        Document.Remove(end, suffix.Length);
                    }
                    Document.Remove(line.Offset + indent, prefix.Length);
                }
            }
        }
        finally
        {
            Document.EndUpdate();
        }
    }

    // ---- File I/O & navigation ---------------------------------------------------------------------------

    public void Save()
    {
        File.WriteAllText(FilePath, Document.Text, _encoding.CreateEncoding());
        LastWriteTimeUtc = File.GetLastWriteTimeUtc(FilePath);
        Document.UndoStack.MarkAsOriginalFile();
        if (_lsp is { } lsp)
        {
            FlushChanges();
            _ = lsp.DidSaveAsync(FilePath);
        }
        Saved?.Invoke();
    }

    /// <summary>Reopens the file from disk using <paramref name="encoding"/> without modifying disk bytes.</summary>
    public void ReopenWithEncoding(FileEncoding encoding)
    {
        var bytes = File.ReadAllBytes(FilePath);
        var text = FileEncodings.DecodeWith(bytes, encoding);
        var (line, column) = CaretPosition;
        _encoding = encoding;
        UsedEncodingFallback = false;
        LastWriteTimeUtc = File.GetLastWriteTimeUtc(FilePath);
        if (text != Document.Text)
            Document.Replace(0, Document.TextLength, text);
        Document.UndoStack.ClearAll();
        Document.UndoStack.MarkAsOriginalFile();
        DirtyChanged?.Invoke();
        var clampedLine = Math.Clamp(line, 1, Document.LineCount);
        var lineLen = Document.GetLineByNumber(clampedLine).Length;
        Editor.TextArea.Caret.Position = new TextViewPosition(clampedLine, Math.Clamp(column, 1, lineLen + 1));
        EncodingChanged?.Invoke();
    }

    /// <summary>Converts and writes the buffer to disk using <paramref name="encoding"/>.</summary>
    public void SaveWithEncoding(FileEncoding encoding)
    {
        _encoding = encoding;
        UsedEncodingFallback = false;
        Save();
        EncodingChanged?.Invoke();
    }

    /// <summary>Reloads from disk when another tool (git, a formatter) changed the file and we have no edits.</summary>
    public bool ReloadIfChangedOnDisk()
    {
        if (!File.Exists(FilePath) || IsDirty)
            return false;
        var stamp = File.GetLastWriteTimeUtc(FilePath);
        if (stamp == LastWriteTimeUtc)
            return false;
        LastWriteTimeUtc = stamp;
        var bytes = File.ReadAllBytes(FilePath);
        var previousEncoding = _encoding;
        // Read again as the new bytes are (a checkout may bring the file in another encoding): one read wrongly would be
        // written back so.
        var decoded = FileEncodings.Redecode(bytes, _encoding, _fallbackEncoding);
        _encoding = decoded.Encoding;
        var text = decoded.Text;
        if (previousEncoding != _encoding)
            EncodingChanged?.Invoke();
        if (text == Document.Text)
            return false;
        var caret = Editor.CaretOffset;
        Document.Replace(0, Document.TextLength, text);
        Document.UndoStack.MarkAsOriginalFile();
        Editor.CaretOffset = Math.Min(caret, Document.TextLength);
        return true;
    }

    public void NavigateTo(LspRange range)
    {
        var start = TextPositions.ToOffset(Document, range.Start);
        var end = TextPositions.ToOffset(Document, range.End);
        RevealOffset(start);
        Editor.Select(start, Math.Max(0, end - start));
        Editor.CaretOffset = start;
        var loc = Document.GetLocation(start);
        Editor.ScrollTo(loc.Line, loc.Column);
        Dispatcher.UIThread.Post(() => Editor.TextArea.Focus(), DispatcherPriority.Background);
    }

    public (int Line, int Column) CaretPosition => (Editor.TextArea.Caret.Line, Editor.TextArea.Caret.Column);

    internal int CompletionItemCount => _completionWindow?.CompletionList.CompletionData.Count ?? 0;

    internal IEnumerable<string> CompletionLabels =>
        _completionWindow?.CompletionList.CompletionData.OfType<CompletionData>().Select(d => d.Item.Label) ?? [];

    internal void CloseCompletion() => _completionWindow?.Close();

    public void Dispose()
    {
        DisposeOutlining();
        _suggestionTimer?.Stop();
        _suggestionCts?.Cancel();
        _diagnosticsCts?.Cancel();
        _completionCts?.Cancel();
        _hoverCts?.Cancel();
        _completionWindow?.Close();
        _insightWindow?.Close();
        if (_lsp is { } lsp)
        {
            lsp.DiagnosticsPublished -= OnDiagnosticsPublished;
            _ = lsp.DidCloseAsync(FilePath);
        }
        _lsp = null;
        foreach (var linter in _linters)
        {
            linter.DiagnosticsPublished -= OnDiagnosticsPublished;
            _ = linter.DidCloseAsync(FilePath);
        }
        _linters.Clear();
        _semanticCts?.Cancel();
        _textMate?.Dispose();
        Pane?.Dispose();
        RemoveSplit();
        _gitTimer?.Stop();
        if (_breakpoints is not null)
        {
            _breakpoints.Changed -= OnBreakpointsChanged;
            _breakpoints.VerificationChanged -= OnVerificationChanged;
        }
    }
}

/// <summary>Builds the Quick Info tooltip (hover text + diagnostics) in VS style.</summary>
public static class QuickInfo
{
    /// <summary>How wide it grows before its lines wrap.</summary>
    public const double MaxWidth = 720;

    public static Control Build(string? markdown, IReadOnlyList<LspDiagnostic> diagnostics, string? dataTip = null)
    {
        var panel = new StackPanel { Spacing = 6, MaxWidth = MaxWidth };
        if (dataTip is not null)
            panel.Children.Add(new SelectableTextBlock
            {
                Text = dataTip,
                FontFamily = Application.Current?.FindResource("VsCodeFont") as FontFamily ?? FontFamily.Default,
                Foreground = new SolidColorBrush(Karvon.Views.KarvonTheme.Color("#E0B341")),
                TextWrapping = TextWrapping.Wrap,
            });
        if (!string.IsNullOrWhiteSpace(markdown))
        {
            var parts = markdown.Split("```");
            for (var i = 0; i < parts.Length; i++)
            {
                var part = parts[i];
                if (i % 2 == 1)
                {
                    // Code fence: drop the language tag on the first line.
                    var nl = part.IndexOf('\n');
                    var code = (nl >= 0 ? part[(nl + 1)..] : part).Trim();
                    if (code.Length > 0)
                        panel.Children.Add(new SelectableTextBlock
                        {
                            Text = code,
                            FontFamily = Application.Current?.FindResource("VsCodeFont") as FontFamily ?? FontFamily.Default,
                            Foreground = new SolidColorBrush(Karvon.Views.KarvonTheme.Color("#D4D4D4")),
                            TextWrapping = TextWrapping.Wrap,
                        });
                }
                else
                {
                    var prose = CleanMarkdown(part);
                    if (prose.Length > 0)
                        panel.Children.Add(new TextBlock { Text = prose, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Karvon.Views.KarvonTheme.Color("#C8C8C8")) });
                }
            }
        }
        foreach (var d in diagnostics)
        {
            var color = d.Severity switch
            {
                DiagnosticSeverity.Error => "#F14C4C",
                DiagnosticSeverity.Warning => "#4CC24C",
                _ => "#3794FF",
            };
            // The code, then the message wrapped in the width left (a row of a stack panel never wraps: it was cut off).
            var message = new TextBlock { Text = d.Message, TextWrapping = TextWrapping.Wrap };
            Grid.SetColumn(message, 1);
            panel.Children.Add(new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                ColumnSpacing = 6,
                Children =
                {
                    new TextBlock { Text = d.Code, Foreground = new SolidColorBrush(Karvon.Views.KarvonTheme.Color(color)), FontWeight = FontWeight.SemiBold },
                    message,
                },
            });
        }
        if (diagnostics.Count > 0)
            panel.Children.Add(new TextBlock { Text = L.T("Show potential fixes (Ctrl+.)"), Foreground = new SolidColorBrush(Karvon.Views.KarvonTheme.Color("#3794FF")) });
        return panel;
    }

    static string CleanMarkdown(string text)
    {
        var sb = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\\' && i + 1 < text.Length && char.IsPunctuation(text[i + 1]))
            {
                sb.Append(text[++i]);
                continue;
            }
            if (c is '*' or '`')
                continue;
            sb.Append(c);
        }
        return string.Join("\n", sb.ToString().Split('\n').Select(l => l.TrimEnd()).Where(l => l.Length > 0)).Trim();
    }
}
