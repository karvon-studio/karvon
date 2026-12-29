using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Karvon.Claude;
using Karvon.ViewModels;
using Karvon.Views;
using static Karvon.Tests.UiTests;

namespace Karvon.Tests;

/// <summary>How the Claude panel shows a conversation: where it opens, folded summaries and prompts, scroll bars that hide nothing.</summary>
public class ClaudeChatViewTests
{
    static string Json(object value) => JsonSerializer.Serialize(value);

    /// <summary>A long conversation that was compacted, with a pasted log in it.</summary>
    static string WriteLongTranscript()
    {
        var dir = Path.Combine(Path.GetTempPath(), "karvon-chat-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var lines = new List<string>
        {
            Json(new { type = "system", subtype = "compact_boundary", content = "Conversation compacted" }),
            Json(new { type = "user", isCompactSummary = true, message = new { role = "user", content = "This session is being continued from a previous conversation.\n\n## Summary\n- The build was fixed.\n- Tests pass." } }),
        };
        for (var i = 1; i <= 30; i++)
        {
            lines.Add(Json(new { type = "user", message = new { role = "user", content = $"Question {i}" } }));
            lines.Add(Json(new { type = "assistant", message = new { id = $"m{i}", role = "assistant", content = new[] { new { type = "text", text = $"Answer {i}: " + string.Join(" ", Enumerable.Repeat("words", 40)) } } } }));
        }
        var log = string.Join("\n", Enumerable.Range(1, 60).Select(n => $"at Shop.Orders.Handler.Step{n}() in /src/Orders/Handler.cs:line {n}"));
        lines.Add(Json(new { type = "user", message = new { role = "user", content = "Why does this fail?\n" + log } }));
        lines.Add(Json(new { type = "assistant", message = new { id = "last", role = "assistant", content = new[] { new { type = "text", text = "The last answer." } } } }));
        var path = Path.Combine(dir, "long.jsonl");
        File.WriteAllLines(path, lines);
        return path;
    }

    [AvaloniaFact]
    public async Task An_old_conversation_opens_at_its_end_with_its_summary_and_long_prompts_folded()
    {
        var (dir, _) = FakeClaude.Workspace();
        var vm = new ClaudeViewModel(new Karvon.Services.Settings { ClaudeSandbox = false, StrictSandbox = false }, () => dir, () => null, () => [], () => FakeClaude.Executable);
        var view = new ClaudeView { DataContext = vm };
        var window = new Window { Width = 520, Height = 760, Content = view };
        window.Show();
        await WaitUntil(() => vm.Commands.Count > 0, TimeSpan.FromSeconds(10));

        await vm.ResumeConversationAsync(new ClaudeConversation("long", "", DateTime.Now, WriteLongTranscript()));
        var scroll = view.FindControl<ScrollViewer>("ChatScroll")!;
        bool AtEnd() => scroll.Extent.Height > scroll.Viewport.Height && scroll.Offset.Y >= scroll.Extent.Height - scroll.Viewport.Height - 2;
        await WaitUntil(AtEnd, TimeSpan.FromSeconds(5));
        var jump = view.FindControl<Button>("JumpToBottomButton")!;
        Assert.False(jump.IsVisible);

        // The compaction is one folded line; its summary opens under it.
        var compact = Assert.IsType<CompactChatItem>(vm.Items[0]);
        Assert.Contains("The build was fixed", compact.Summary);
        Assert.False(compact.IsExpanded);
        Assert.DoesNotContain(vm.Items.OfType<UserChatItem>(), u => u.Text.Contains("being continued", StringComparison.Ordinal));
        vm.ToggleExpandCommand.Execute(compact);
        Assert.True(compact.IsExpanded);

        // A pasted log shows its first lines until it is opened.
        var pasted = vm.Items.OfType<UserChatItem>().Last();
        Assert.True(pasted.IsLong);
        Assert.EndsWith(" …", pasted.ShownText);
        Assert.Equal(8, pasted.ShownText.Split('\n').Length);
        vm.ToggleExpandCommand.Execute(pasted);
        Assert.Equal(pasted.Text, pasted.ShownText);
        vm.ToggleExpandCommand.Execute(pasted);
        Assert.False(vm.Items.OfType<UserChatItem>().First().IsLong);
        await WaitUntil(AtEnd, TimeSpan.FromSeconds(5));

        // Scrolled up with the wheel: the conversation stays where the user is, and a button goes back to the end. (The
        // offset moving by itself, as the layout settles, is not the user's scrolling: the conversation still follows.)
        for (var i = 0; i < 6; i++)
            window.MouseWheel(new Point(200, 300), new Vector(0, 3));
        await WaitUntil(() => jump.IsVisible, TimeSpan.FromSeconds(5));
        var read = scroll.Offset.Y;
        Assert.True(read < scroll.Extent.Height - scroll.Viewport.Height - 100, $"scrolled to {read}");
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(400));
        Assert.Equal(read, scroll.Offset.Y);
        Snapshot(window, "claude-jump-to-bottom");
        jump.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitUntil(() => AtEnd() && !jump.IsVisible, TimeSpan.FromSeconds(5));

        // The last message keeps some room under it.
        var last = view.GetVisualDescendants().OfType<MarkdownView>().Last(m => m.Markdown == "The last answer.");
        var bottom = last.TranslatePoint(new Point(0, last.Bounds.Height), scroll)!.Value.Y;
        Assert.InRange(scroll.Viewport.Height - bottom, 20, 80);
        await vm.DisposeAsync();
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_compacted_conversation_keeps_its_earlier_subagents_on_the_map_and_its_files_open_from_links()
    {
        var (dir, _) = FakeClaude.Workspace();
        var vm = new ClaudeViewModel(new Karvon.Services.Settings { ClaudeSandbox = false, StrictSandbox = false }, () => dir, () => null, () => [], () => FakeClaude.Executable);
        var window = new Window { Width = 520, Height = 760, Content = new ClaudeView { DataContext = vm } };
        window.Show();
        await WaitUntil(() => vm.Commands.Count > 0, TimeSpan.FromSeconds(10));
        // A file Claude wrote outside the folder it works in, and one in the home folder.
        var away = Directory.CreateTempSubdirectory("karvon-away-").FullName;
        var written = Path.Combine(away, "7_rollback.sql");
        File.WriteAllText(written, "-- undo\n");
        var path = Path.Combine(Directory.CreateTempSubdirectory("karvon-chat-").FullName, "agents.jsonl");
        object Agent(string id, string description) => new { type = "assistant", message = new { id = "m" + id, role = "assistant",
            content = new object[] { new { type = "tool_use", id, name = "Agent", input = new { description, subagent_type = "general-purpose", prompt = "look" } } } } };
        object Done(string id) => new { type = "user", message = new { role = "user", content = new object[] { new { type = "tool_result", tool_use_id = id, content = "found it" } } } };
        File.WriteAllLines(path,
        [
            Json(new { type = "user", message = new { role = "user", content = "Look into it" } }),
            Json(Agent("a1", "Search the code")),
            Json(Done("a1")),
            Json(new { type = "assistant", message = new { id = "w1", role = "assistant", content = new object[] { new { type = "tool_use", id = "w1", name = "Write", input = new { file_path = written, content = "-- undo\n" } } } } }),
            Json(new { type = "user", message = new { role = "user", content = new object[] { new { type = "tool_result", tool_use_id = "w1", content = "File created" } } } }),
            Json(new { type = "system", subtype = "compact_boundary", content = "Conversation compacted" }),
            Json(new { type = "user", isCompactSummary = true, message = new { role = "user", content = "This session is being continued from a previous conversation.\n\n## Summary\n- Searched." } }),
            Json(new { type = "user", message = new { role = "user", content = "Now the tests" } }),
            Json(Agent("a2", "Run the tests")),
            Json(Done("a2")),
        ]);

        await vm.ResumeConversationAsync(new ClaudeConversation("agents", "", DateTime.Now, path));
        Assert.True(vm.HasSubagents);
        Assert.Equal(["Search the code", "Run the tests"], vm.Subagents.Select(s => s.Subagent!.Description));
        // The earlier one is on the map, not in the conversation shown.
        Assert.Single(vm.Items.OfType<ToolChatItem>(), t => t.Subagent is not null);
        Assert.IsType<EarlierChatItem>(vm.Items[0]);

        // Links: a bare name of a file this conversation's calls wrote, a path of the home folder; and none that is not there.
        vm.Items.Insert(1, new ToolChatItem("w1", "Write", "Write", written, written));
        Assert.Equal(written, vm.ResolveFileLink("7_rollback.sql")?.Path);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (Path.GetRelativePath(home, written) is var fromHome && !fromHome.StartsWith("..", StringComparison.Ordinal))
            Assert.Equal(written, vm.ResolveFileLink("~/" + fromHome.Replace('\\', '/'))?.Path);
        Assert.Null(vm.ResolveFileLink("8_nowhere.sql"));

        // Another conversation: the map is its own.
        await vm.NewConversationAsync();
        Assert.False(vm.HasSubagents);
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_compacted_conversation_opens_from_its_last_compaction_and_shows_the_rest_when_asked()
    {
        var (dir, _) = FakeClaude.Workspace();
        var vm = new ClaudeViewModel(new Karvon.Services.Settings { ClaudeSandbox = false, StrictSandbox = false }, () => dir, () => null, () => [], () => FakeClaude.Executable);
        var view = new ClaudeView { DataContext = vm };
        var window = new Window { Width = 520, Height = 760, Content = view };
        window.Show();
        await WaitUntil(() => vm.Commands.Count > 0, TimeSpan.FromSeconds(10));
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "karvon-chat-" + Guid.NewGuid().ToString("N"))).FullName, "weeks.jsonl");
        File.WriteAllLines(path,
        [
            Json(new { type = "user", message = new { role = "user", content = "The first week's question" } }),
            Json(new { type = "assistant", message = new { id = "a1", role = "assistant", content = new[] { new { type = "text", text = "The first week's answer." } } } }),
            // A subagent's compaction is not the conversation's.
            Json(new { type = "system", subtype = "compact_boundary", isSidechain = true, content = "Conversation compacted" }),
            Json(new { type = "system", subtype = "compact_boundary", content = "Conversation compacted" }),
            Json(new { type = "user", isCompactSummary = true, message = new { role = "user", content = "This session is being continued from a previous conversation.\n\n## Summary\n- The first week." } }),
            Json(new { type = "user", message = new { role = "user", content = "This week's question" } }),
            Json(new { type = "assistant", message = new { id = "a2", role = "assistant", content = new[] { new { type = "text", text = "This week's answer." } } } }),
        ]);

        // What Claude works from: the last compaction on, the rest said to be there.
        var (recent, earlier) = ClaudeHistory.LoadRecent(path);
        Assert.True(earlier);
        Assert.DoesNotContain(recent, e => e is ClaudeUserText u && u.Text.Contains("first week's question", StringComparison.Ordinal));
        Assert.Contains(ClaudeHistory.Load(path), e => e is ClaudeUserText u && u.Text.Contains("first week's question", StringComparison.Ordinal));
        await vm.ResumeConversationAsync(new ClaudeConversation("weeks", "", DateTime.Now, path));
        Assert.IsType<EarlierChatItem>(vm.Items[0]);
        Assert.IsType<CompactChatItem>(vm.Items[1]);
        Assert.DoesNotContain(vm.Items.OfType<UserChatItem>(), u => u.Text.Contains("first week", StringComparison.Ordinal));
        Assert.Contains(vm.Items.OfType<UserChatItem>(), u => u.Text == "This week's question");

        // Its button: the whole conversation.
        await WaitUntil(() => view.GetVisualDescendants().OfType<Button>().Any(b => b.Command == vm.ShowWholeConversationCommand), TimeSpan.FromSeconds(5));
        var show = view.GetVisualDescendants().OfType<Button>().Single(b => b.Command == vm.ShowWholeConversationCommand);
        Assert.True(show.IsEnabled);
        show.Command!.Execute(show.CommandParameter);
        await WaitUntil(() => vm.Items.OfType<UserChatItem>().Any(u => u.Text == "The first week's question"), TimeSpan.FromSeconds(5));
        Assert.Contains(vm.Items.OfType<UserChatItem>(), u => u.Text == "The first week's question");
        Assert.DoesNotContain(vm.Items, i => i is EarlierChatItem);
        Assert.Contains(vm.Items.OfType<UserChatItem>(), u => u.Text == "This week's question");
        window.Close();
    }

    /// <summary>The layout's warnings of a control measured again and again in one pass.</summary>
    sealed class LayoutCycles : Avalonia.Logging.ILogSink
    {
        public int Count;

        public List<string> Sources { get; } = [];

        public bool IsEnabled(Avalonia.Logging.LogEventLevel level, string area) => area == Avalonia.Logging.LogArea.Layout;

        public void Log(Avalonia.Logging.LogEventLevel level, string area, object? source, string messageTemplate) => Log(level, area, source, messageTemplate, []);

        public void Log(Avalonia.Logging.LogEventLevel level, string area, object? source, string messageTemplate, params object?[] propertyValues)
        {
            if (!messageTemplate.Contains("cycle", StringComparison.Ordinal))
                return;
            Count++;
            Sources.Add(string.Join("/", propertyValues.Select(v => v?.GetType().Name)));
        }
    }

    [AvaloniaFact]
    public async Task An_answer_streams_at_the_end_of_a_long_conversation_without_a_layout_loop()
    {
        // A long conversation of messages as unlike as Claude's (paragraphs, wide code blocks, tables, lists), whose heights
        // a virtualizing panel guessed: at its end, as an answer streamed, the guesses and the end chased each other, the
        // conversation jumped up and Avalonia ended Karvon ("Infinite layout loop detected").
        var cycles = new LayoutCycles();
        var sink = Avalonia.Logging.Logger.Sink;
        Avalonia.Logging.Logger.Sink = cycles;
        try
        {
            var (dir, _) = FakeClaude.Workspace();
            var vm = new ClaudeViewModel(new Karvon.Services.Settings { ClaudeSandbox = false, StrictSandbox = false }, () => dir, () => null, () => [], () => FakeClaude.Executable);
            var view = new ClaudeView { DataContext = vm };
            var window = new Window { Width = 480, Height = 700, Content = view };
            window.Show();
            await WaitUntil(() => vm.Commands.Count > 0, TimeSpan.FromSeconds(10));
            var random = new Random(7);
            string Message(int i) => (i % 4) switch
            {
                0 => "Some text " + string.Join(" ", Enumerable.Repeat("word", random.Next(5, 120))),
                1 => "```kotlin\n" + string.Join("\n", Enumerable.Range(0, random.Next(2, 30)).Select(_ => new string('x', random.Next(10, 160)))) + "\n```",
                2 => "| A | B | C |\n|---|---|---|\n" + string.Join("\n", Enumerable.Range(0, random.Next(1, 8)).Select(_ => $"| {new string('a', random.Next(1, 60))} | b | {new string('c', random.Next(1, 80))} |")),
                _ => "- one\n- " + new string('y', random.Next(1, 200)) + "\n\n> " + new string('z', random.Next(1, 150)),
            };
            for (var i = 0; i < 250; i++)
                vm.Items.Add(new TextChatItem(Message(i)));
            var scroll = view.FindControl<ScrollViewer>("ChatScroll")!;
            bool AtEnd() => scroll.Offset.Y >= scroll.Extent.Height - scroll.Viewport.Height - 1;
            await WaitUntil(AtEnd, TimeSpan.FromSeconds(5));
            Assert.Equal(ClaudeView.ShownStep, view.ShownItems.Count);
            Assert.Same(vm.Items[^1], view.ShownItems[^1]);

            var ups = 0;
            var last = scroll.Offset.Y;
            scroll.ScrollChanged += (_, e) =>
            {
                // Up and away from the end (the end itself coming nearer, as the content gets shorter, is no jump).
                if (ReferenceEquals(e.Source, scroll) && scroll.Offset.Y < last - 1 && !AtEnd())
                    ups++;
                last = scroll.Offset.Y;
            };
            foreach (var width in new[] { 470, 455, 500, 399, 620 })
            {
                window.Width = width;
                var answer = new TextChatItem("");
                vm.Items.Add(answer);
                for (var step = 0; step < 40; step++)
                {
                    answer.Text += step % 7 == 0 ? "\n\n```\n" + new string('q', random.Next(5, 200)) + "\n```\n\n" : " streamed words " + new string('w', random.Next(1, 30));
                    Dispatcher.UIThread.RunJobs();
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                }
                await WaitUntil(AtEnd, TimeSpan.FromSeconds(5));
                Assert.True(AtEnd(), $"at {scroll.Offset.Y} of {scroll.Extent.Height - scroll.Viewport.Height}, {width} wide");
            }
            Assert.True(cycles.Count == 0, $"{cycles.Count} layout cycles: {string.Join(", ", cycles.Sources.Distinct())}");
            Assert.True(ups == 0, $"it went up {ups} times");
            Assert.Equal(ClaudeView.ShownStep, view.ShownItems.Count);

            // Show earlier messages: a hundred more above, the message read before where it was on screen.
            var first = view.ShownItems[0];
            var container = view.FindControl<ItemsControl>("ChatItems")!.ContainerFromItem(first)!;
            scroll.Offset = new Vector(0, 0);
            await WaitUntil(() => false, TimeSpan.FromMilliseconds(200));
            var top = container.TranslatePoint(default, scroll)!.Value.Y;
            view.FindControl<Button>("ShowEarlierButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitUntil(() => view.ShownItems.Count == 2 * ClaudeView.ShownStep, TimeSpan.FromSeconds(5));
            await WaitUntil(() => false, TimeSpan.FromMilliseconds(200));
            Assert.Same(vm.Items[^(2 * ClaudeView.ShownStep)], view.ShownItems[0]);
            Assert.InRange(container.TranslatePoint(default, scroll)!.Value.Y - top, -2, 2);
            await vm.DisposeAsync();
            window.Close();
        }
        finally
        {
            Avalonia.Logging.Logger.Sink = sink;
        }
    }

    [AvaloniaFact]
    public async Task A_wide_code_block_or_table_scrolls_under_its_last_line_not_over_it()
    {
        var markdown = "```\n" + string.Join("\n", Enumerable.Range(1, 3).Select(i => $"line {i} " + new string('x', 120))) + "\n```\n\n"
            + "| Name | Region | Count | Total | Comment |\n|---|---|---|---|---|\n"
            + string.Join("\n", Enumerable.Range(1, 4).Select(i => $"| row {i} | a region with a long name | {i * 10} | {i * 100} | a comment that is long enough to overflow |"));
        var view = new MarkdownView { Markdown = markdown };
        var window = new Window { Width = 300, Height = 600, Content = new ScrollViewer { Content = view } };
        window.Show();
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(200));
        Snapshot(window, "markdown-scroll-bars");

        var sideways = view.GetVisualDescendants().OfType<ScrollViewer>().Where(s => s.Extent.Width > s.Viewport.Width + 1).ToList();
        Assert.Equal(2, sideways.Count);
        foreach (var scroller in sideways)
        {
            var bar = scroller.GetVisualDescendants().OfType<ScrollBar>().Single(b => b.Orientation == Orientation.Horizontal);
            var content = scroller.GetVisualDescendants().OfType<ScrollContentPresenter>().First();
            Assert.True(bar.IsVisible);
            var barTop = bar.TranslatePoint(default, scroller)!.Value.Y;
            var contentBottom = content.TranslatePoint(new Point(0, content.Bounds.Height), scroller)!.Value.Y;
            Assert.True(contentBottom <= barTop + 0.5, $"The scroll bar (top {barTop}) covers the content (bottom {contentBottom}).");
        }
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_long_question_and_its_options_wrap_inside_the_card()
    {
        var (dir, _) = FakeClaude.Workspace();
        var vm = new ClaudeViewModel(new Karvon.Services.Settings { ClaudeSandbox = false, StrictSandbox = false }, () => dir, () => null, () => [], () => FakeClaude.Executable);
        var window = new Window { Width = 480, Height = 700, Content = new ClaudeView { DataContext = vm } };
        window.Show();
        var question = string.Join(" ", Enumerable.Repeat("The report counts every record of the category, members of both programs too.", 3));
        var label = string.Join(" ", Enumerable.Repeat("Count them separately", 6));
        using var input = JsonDocument.Parse("{}");
        vm.Items.Add(new QuestionChatItem(new ClaudePermissionRequest("q1", "AskUserQuestion", null, input.RootElement.Clone(), null, [], null),
            [new QuestionEntry(question, "Reports", false, [new QuestionOption(label, "A description."), new QuestionOption("Keep it", null)])]));
        await WaitUntil(() => false, TimeSpan.FromMilliseconds(300));

        // Each is as wide as the card at most, on several lines.
        var card = window.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("card") && b.DataContext is QuestionChatItem);
        foreach (var text in new[] { question, label })
        {
            var block = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == text);
            var right = block.TranslatePoint(new Point(block.Bounds.Width, 0), card)!.Value.X;
            Assert.True(right <= card.Bounds.Width, $"'{text[..20]}...' ends at {right}, past the card's {card.Bounds.Width}.");
            Assert.True(block.Bounds.Height > block.FontSize * 2, $"'{text[..20]}...' is on one line ({block.Bounds.Height}).");
        }
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_compaction_says_so_while_it_runs_and_when_it_fails()
    {
        var (dir, _) = FakeClaude.Workspace();
        var vm = new ClaudeViewModel(new Karvon.Services.Settings { ClaudeSandbox = false, StrictSandbox = false }, () => dir, () => null, () => Directory.EnumerateFiles(dir), () => FakeClaude.Executable);
        await WaitUntil(() => vm.Commands.Count > 0, TimeSpan.FromSeconds(10));

        // While the summary is written, the status line says what Claude is doing (in English and in Uzbek)...
        var hold = Path.Combine(dir, ".fake-claude-compact-hold");
        File.WriteAllText(hold, "");
        await vm.CompactCommand.ExecuteAsync(null);
        await WaitUntil(() => vm.StatusText.StartsWith("Compacting the conversation... (", StringComparison.Ordinal), TimeSpan.FromSeconds(10));
        var language = ClaudeLanguage.Instance.Language;
        ClaudeLanguage.Instance.Language = "uz";
        Assert.StartsWith("Suhbat ixchamlanmoqda... (", ClaudeLanguage.Instance.Translate(vm.StatusText));
        ClaudeLanguage.Instance.Language = language;

        // ...and once it is done, the conversation shows where it was compacted.
        File.Delete(hold);
        await WaitUntil(() => !vm.IsRunning, TimeSpan.FromSeconds(10));
        Assert.Contains("the build was fixed", Assert.IsType<CompactChatItem>(vm.Items.Last()).Summary);

        // A compaction that fails says why.
        vm.Prompt = "/compact fail";
        await vm.SendCommand.ExecuteAsync(null);
        await WaitUntil(() => !vm.IsRunning, TimeSpan.FromSeconds(10));
        var failed = Assert.IsType<NoticeChatItem>(vm.Items.Last());
        Assert.True(failed.IsError);
        Assert.Equal("Compacting the conversation failed: Not enough messages to compact.", failed.Text);
        await vm.DisposeAsync();
    }
}
