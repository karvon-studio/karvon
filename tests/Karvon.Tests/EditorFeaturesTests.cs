using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using Karvon.Editor;
using Karvon.Modules;
using Karvon.ViewModels;
using Karvon.Views;
using static Karvon.Tests.UiTests;

namespace Karvon.Tests;

/// <summary>The tests' fake language server for .hint files, giving inlay hints, code lenses and a Fix All.</summary>
sealed class FakeHintsModule : KarvonModule
{
    public override string Id => "fake-hints";

    public override string Name => "Fake hints";

    public override string Description => "A language server with hints for the tests.";

    public override IReadOnlyList<LanguageServerInfo> LanguageServers =>
        [new("fake-hints", "Fake hints server", path => path.EndsWith(".hint", StringComparison.Ordinal), start => FakeLanguageClient.StartAsync(start, null, "--hints"))];
}

/// <summary>The editor's multiple carets, sticky scroll, minimap, inlay hints, CodeLens and Fix All.</summary>
public class EditorFeaturesTests
{
    /// <summary>A folder with a file in it (a folder with none is no workspace), opened.</summary>
    static async Task<(MainViewModel Vm, Window Window, string File)> OpenFolderAsync(string name, string text, params KarvonModule[] more)
    {
        var dir = Path.Combine(Path.GetTempPath(), "karvon-editor-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, name);
        File.WriteAllText(file, text);
        var vm = NewViewModel(modules: [.. Karvon.BuiltInModules.Create(), .. more]);
        var window = new MainWindow { DataContext = vm, Width = 1400, Height = 900 };
        window.Show();
        await vm.OpenSolutionAsync(dir);
        return (vm, window, file);
    }

    [AvaloniaFact]
    public async Task The_find_panels_buttons_find_replace_and_close_it()
    {
        var (vm, window, file) = await OpenFolderAsync("notes.txt", "foo bar foo baz foo\n");
        var host = vm.OpenDocument(file)!.Host;
        await WaitUntil(() => host.Editor.TextArea.IsEffectivelyVisible && TopLevel.GetTopLevel(host.Editor) is not null, TimeSpan.FromSeconds(5));
        var panel = host.Editor.SearchPanel;
        panel.Open();
        panel.IsReplaceMode = true;
        panel.SearchPattern = "foo";
        panel.ReplacePattern = "qux";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((0, 3), (host.Editor.SelectionStart, host.Editor.SelectionLength));

        // ↑, ↓, the X, Replace and Replace All, in the panel's order, clicked.
        var buttons = panel.GetVisualDescendants().OfType<Button>().Where(b => b.Command is CommunityToolkit.Mvvm.Input.IRelayCommand).ToList();
        Assert.Equal(5, buttons.Count);
        var (previous, next, close, replace, replaceAll) = (buttons[0], buttons[1], buttons[2], buttons[3], buttons[4]);
        await WaitUntil(() => buttons.All(b => b.Bounds.Width > 0), TimeSpan.FromSeconds(5));
        void Click(Button button)
        {
            Assert.True(button.IsEffectivelyEnabled);
            var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
        }
        Click(next);
        Click(next);
        Assert.Equal(16, host.Editor.SelectionStart);
        Click(previous);
        Assert.Equal(8, host.Editor.SelectionStart);
        Click(replace);
        Assert.Equal("foo bar qux baz foo\n", host.Document.Text);
        Click(replaceAll);
        Assert.Equal("qux bar qux baz qux\n", host.Document.Text);
        Click(close);
        Assert.True(panel.IsClosed);
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_selection_dragged_to_the_end_of_a_long_line_does_not_freeze_the_window()
    {
        var row = "| `2026-12-03_10-10-29` | 61.3 | longform | " + string.Join(" ", Enumerable.Repeat("so'z o'zbekcha matn, yana bir so'z", 20)) + " | — |";
        var (vm, window, file) = await OpenFolderAsync("report.md", "# Report\n\n| A | B | C | D | E |\n|---|---|---|---|---|\n" + row + "\n");
        var host = vm.OpenDocument(file)!.Host;
        await WaitUntil(() => host.Editor.TextArea.IsEffectivelyVisible && TopLevel.GetTopLevel(host.Editor) is not null, TimeSpan.FromSeconds(5));
        host.SetZoom(1.3);
        Dispatcher.UIThread.RunJobs();
        window.CaptureRenderedFrame();
        var view = host.Editor.TextArea.TextView;
        var line = host.Editor.Document.GetLineByNumber(5);
        var y = view.GetVisualPosition(new TextViewPosition(5, 1), VisualYPosition.LineMiddle).Y - view.VerticalOffset;
        var right = view.TranslatePoint(new Point(view.Bounds.Width + 30, y), window)!.Value;

        // Frozen, it scrolls back and forth for ever: past this many, the button is let go so that the test ends.
        var scrolls = 0;
        var released = false;
        view.ScrollOffsetChanged += (_, _) =>
        {
            if (++scrolls > 2000 && !released)
            {
                released = true;
                window.MouseUp(right, MouseButton.Left);
            }
        };
        window.MouseDown(view.TranslatePoint(new Point(10, y), window)!.Value, MouseButton.Left);
        for (var i = 0; i < 1000 && host.Editor.CaretOffset < line.EndOffset; i++)
        {
            window.MouseMove(right + new Point(i % 2, 0));
            Dispatcher.UIThread.RunJobs();
            window.CaptureRenderedFrame();
        }
        Assert.Equal(line.EndOffset, host.Editor.CaretOffset);
        // At the end, the caret brought into view with its border, as a drag does.
        window.MouseMove(right + new Point(2, 0));
        host.Editor.TextArea.Caret.BringCaretToView(5.0);
        Dispatcher.UIThread.RunJobs();
        window.CaptureRenderedFrame();
        Assert.False(released, $"The view scrolled {scrolls} times by itself (viewport {((Avalonia.Controls.Primitives.IScrollable)view).Viewport}, bounds {view.Bounds.Size}, extent {((Avalonia.Controls.Primitives.IScrollable)view).Extent}, offset {view.ScrollOffset}).");
        var settled = scrolls;
        window.CaptureRenderedFrame();
        Assert.Equal(settled, scrolls);
        window.MouseUp(right, MouseButton.Left);
        Assert.Equal(line.EndOffset, host.Editor.SelectionStart + host.Editor.SelectionLength);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Several_carets_type_and_delete_at_once()
    {
        var (vm, window, file) = await OpenFolderAsync("notes.txt", "foo bar foo baz foo\n");
        var host = vm.OpenDocument(file)!.Host;
        host.Editor.CaretOffset = 1;

        // Shift+Alt+.: the word at the caret, then its next match; Shift+Alt+;: every match.
        host.AddNextMatchCaret();
        Assert.Equal([(3, 0), (11, 8)], host.Carets);
        host.AddAllMatchCarets();
        Assert.Equal(3, host.Carets.Count);
        await WaitUntil(() => host.Editor.TextArea.IsEffectivelyVisible && TopLevel.GetTopLevel(host.Editor) is not null, TimeSpan.FromSeconds(5));
        host.Editor.TextArea.Focus();
        Dispatcher.UIThread.RunJobs();
        void Press(Key key, PhysicalKey physical) => window.KeyPress(key, RawInputModifiers.None, physical, null);
        host.Editor.TextArea.PerformTextInput("qux");
        Assert.Equal("qux bar qux baz qux\n", host.Document.Text);
        Assert.True(host.Editor.TextArea.IsKeyboardFocusWithin, "the editor has the focus");
        Assert.Equal(3, host.Carets.Count);
        Press(Key.Back, PhysicalKey.Backspace);
        Assert.Equal("qu bar qu baz qu\n", host.Document.Text);
        // Home: they come to the line's start, one caret there.
        Press(Key.Home, PhysicalKey.Home);
        Assert.Equal(1, host.Carets.Count);
        host.Editor.TextArea.PerformTextInput(">");
        Assert.Equal(">qu bar qu baz qu\n", host.Document.Text);

        // Ctrl+Alt+click's: a caret more where it is; Escape leaves the main one.
        host.ClearExtraCarets();
        host.Editor.CaretOffset = 0;
        host.AddCaret(host.Document.TextLength - 1);
        host.Editor.TextArea.PerformTextInput("!");
        Assert.Equal("!>qu bar qu baz qu!\n", host.Document.Text);
        Press(Key.Escape, PhysicalKey.Escape);
        Assert.False(host.HasExtraCarets);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Quick_info_shows_a_long_diagnostic_whole()
    {
        var (vm, window, file) = await OpenFolderAsync("drive.py", "from google.auth.transport.requests import Request\n");
        var view = vm.OpenDocument(file)!.Host.PrimaryView;
        var text = "Import \"google.auth.transport.requests\" could not be resolved from the source of the virtual environment's site-packages";
        var diagnostic = new Karvon.Lsp.LspDiagnostic(new(new(0, 5), new(0, 37)), Karvon.Lsp.DiagnosticSeverity.Error, "reportMissingImports", text, false);

        // The editor's tooltips may be as wide as Quick Info (the theme's stop at 320 pixels).
        Assert.Equal(Karvon.Editor.QuickInfo.MaxWidth, view.Resources["ToolTipContentMaxWidth"]);

        // Quick Info in a tooltip as the theme has it and as the editor has it: the message wrapped in it, never cut off.
        (ToolTip Tip, Control Info) Tip(bool editors)
        {
            var info = Karvon.Editor.QuickInfo.Build(null, [diagnostic]);
            var host = new Border { Child = new ToolTip { Content = info, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left } };
            if (editors)
                host.Resources["ToolTipContentMaxWidth"] = Karvon.Editor.QuickInfo.MaxWidth;
            return ((ToolTip)host.Child, info);
        }
        var (theme, editor) = (Tip(false), Tip(true));
        var tips = new Window { Width = 1200, Height = 500, Content = new StackPanel { Spacing = 20, Children = { (Control)theme.Tip.Parent!, (Control)editor.Tip.Parent! } } };
        tips.Show();
        Dispatcher.UIThread.RunJobs();
        foreach (var (_, info) in new[] { theme, editor })
        {
            var message = Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(info).OfType<TextBlock>().Single(t => t.Text == text);
            Assert.True(message.Bounds.Right <= ((Control)message.Parent!).Bounds.Width + 0.5, $"the message ends at {message.Bounds.Right}, its row at {((Control)message.Parent!).Bounds.Width}");
            Assert.True(message.Bounds.Height > message.FontSize * 1.8, "the message wraps");
        }
        Assert.True(theme.Info.Bounds.Width <= 320, $"the theme's is {theme.Info.Bounds.Width} wide");
        Assert.True(editor.Info.Bounds.Width > 400, $"the editor's is {editor.Info.Bounds.Width} wide");
        tips.Close();
        window.Close();
    }

    [AvaloniaFact]
    public async Task Sticky_scroll_keeps_the_scopes_lines_and_the_minimap_shows_the_file()
    {
        var body = string.Join("\n", Enumerable.Range(1, 60).Select(i => $"      step{i}();"));
        var (vm, window, file) = await OpenFolderAsync("app.js", $"function outer() {{\n  if (ready) {{\n    for (const x of xs) {{\n{body}\n    }}\n  }}\n}}\n");
        var doc = vm.OpenDocument(file)!;
        var view = doc.Host.PrimaryView;
        await WaitUntil(() => doc.Host.Outlines.Count >= 3 && view.TextArea.TextView.VisualLinesValid, TimeSpan.FromSeconds(10));
        Assert.Empty(doc.Host.StickyLines(view));

        view.ScrollToLine(40);
        Dispatcher.UIThread.RunJobs();
        await WaitUntil(() => doc.Host.StickyLines(view).Count == 3, TimeSpan.FromSeconds(5));
        Assert.Equal([1, 2, 3], doc.Host.StickyLines(view));

        vm.Minimap = true;
        Assert.True(doc.Host.ShowMinimap);
        Assert.Equal(90, view.Margin.Right);
        Snapshot(window, "editor-sticky-minimap");
        vm.Minimap = false;
        Assert.Equal(0, view.Margin.Right);
        vm.StickyScroll = false;
        Assert.Empty(doc.Host.StickyLines(view));
        vm.StickyScroll = true;
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_code_lens_is_as_indented_as_its_member_and_its_marks_are_beside_the_code()
    {
        var (vm, window, file) = await OpenFolderAsync("shop.hint", "class Shop {\n    def total {\n        call(1)\n    }\n}\n", new FakeHintsModule());
        var host = vm.OpenDocument(file)!.Host;
        await WaitUntil(() => host.CodeLenses.Count == 1, TimeSpan.FromSeconds(15));
        var textView = host.Editor.TextArea.TextView;
        await WaitUntil(() => textView.VisualLinesValid && EditorHost.HasLensRow(textView.GetOrConstructVisualLine(host.Document.GetLineByNumber(2))), TimeSpan.FromSeconds(5));
        var member = textView.GetOrConstructVisualLine(host.Document.GetLineByNumber(2));
        // The title starts over the member's first letter.
        var lensX = member.GetTextLineVisualXPosition(member.TextLines[0], 4);
        var codeX = member.GetTextLineVisualXPosition(member.TextLines[1], member.GetVisualColumn(4));
        Assert.Equal(codeX, lensX, 1);
        Snapshot(window, "editor-codelens");
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_servers_inlay_hints_CodeLens_and_Fix_All_show_in_the_editor()
    {
        var (vm, window, file) = await OpenFolderAsync("plan.hint", "call(42)\ndef thing\nTODO one\nTODO two\n", new FakeHintsModule());
        var host = vm.OpenDocument(file)!.Host;

        await WaitUntil(() => host.InlayHints.Count == 1 && host.CodeLenses.Count == 1, TimeSpan.FromSeconds(15));
        Assert.Equal((5, "value:"), host.InlayHints[0]);
        Assert.Equal((2, "2 references"), host.CodeLenses[0]);
        Snapshot(window, "editor-hints");

        // As in Visual Studio: the lens on a row of its own above the member, the code where it was below it.
        var editor = host.Editor;
        var textView = editor.TextArea.TextView;
        await WaitUntil(() => textView.VisualLinesValid && EditorHost.HasLensRow(textView.GetOrConstructVisualLine(host.Document.GetLineByNumber(2))), TimeSpan.FromSeconds(5));
        var member = textView.GetOrConstructVisualLine(host.Document.GetLineByNumber(2));
        Assert.Equal(2, member.TextLines.Count);
        Assert.False(EditorHost.HasLensRow(textView.GetOrConstructVisualLine(host.Document.GetLineByNumber(1))));
        Assert.True(EditorHost.CodeTop(member) > member.VisualTop);
        // Up and Down go over the lens's row; the caret never stops on it.
        await WaitUntil(() => editor.TextArea.IsEffectivelyVisible && TopLevel.GetTopLevel(editor) is not null, TimeSpan.FromSeconds(5));
        editor.TextArea.Focus();
        Dispatcher.UIThread.RunJobs();
        var caret = editor.TextArea.Caret;
        int Row() => textView.GetOrConstructVisualLine(host.Document.GetLineByNumber(caret.Line)) is var v ? v.TextLines.IndexOf(v.GetTextLine(caret.VisualColumn, caret.Position.IsAtEndOfLine)) : -1;
        void Key_(Key key, PhysicalKey physical)
        {
            window.KeyPress(key, RawInputModifiers.None, physical, null);
            Dispatcher.UIThread.RunJobs();
        }
        caret.Position = new TextViewPosition(1, 3);
        Key_(Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal((2, 1), (caret.Line, Row()));
        Key_(Key.Up, PhysicalKey.ArrowUp);
        Assert.Equal(1, caret.Line);
        Key_(Key.Down, PhysicalKey.ArrowDown);
        Key_(Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal(3, caret.Line);
        Key_(Key.Up, PhysicalKey.ArrowUp);
        Assert.Equal((2, 1), (caret.Line, Row()));
        // Home is the code's start, below the lens; Left from there the line above's end.
        caret.Position = new TextViewPosition(2, 5);
        Key_(Key.Home, PhysicalKey.Home);
        Assert.Equal((2, 1, 1), (caret.Line, caret.Column, Row()));
        Key_(Key.Left, PhysicalKey.ArrowLeft);
        Assert.Equal((1, 9), (caret.Line, caret.Column));
        // View > CodeLens takes it away, the line one row again.
        vm.CodeLens = false;
        await WaitUntil(() => textView.VisualLinesValid && !EditorHost.HasLensRow(textView.GetOrConstructVisualLine(host.Document.GetLineByNumber(2))), TimeSpan.FromSeconds(5));
        vm.CodeLens = true;
        await WaitUntil(() => host.CodeLenses.Count == 1, TimeSpan.FromSeconds(15));

        // The hint keeps its place as the line is edited before it.
        host.Document.Insert(0, "  ");
        Assert.Equal(7, host.InlayHints[0].Offset);

        // Ctrl+.: a Fix All asks in what scope, then fixes every place there.
        var menu = (await host.ShowQuickActionsAsync())!;
        var fixAll = menu.Items.OfType<MenuItem>().Single(i => i.Header as string == "Fix all TODOs");
        var scopes = fixAll.ItemsSource!.Cast<MenuItem>().ToList();
        Assert.Equal(["Fix all occurrences in Document", "Fix all occurrences in Project", "Fix all occurrences in Solution"], scopes.Select(s => s.Header as string));
        menu.Close();
        scopes[0].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await WaitUntil(() => host.Document.Text.Contains("DONE one") && host.Document.Text.Contains("DONE two"), TimeSpan.FromSeconds(10));

        vm.InlayHints = false;
        await WaitUntil(() => host.InlayHints.Count == 0, TimeSpan.FromSeconds(10));
        vm.InlayHints = true;
        window.Close();
    }
}
