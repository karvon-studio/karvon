using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Karvon.Claude;
using Karvon.ViewModels;
using Karvon.Views;
using static Karvon.Tests.UiTests;

namespace Karvon.Tests;

/// <summary>
/// The agent map: the subagents Claude started (one under another, one in the background) with how they are, their time
/// and tokens as the CLI tells them; one chosen shows what it was asked and answered, and its call in the conversation.
/// </summary>
public class ClaudeAgentMapTests
{
    [AvaloniaFact]
    public async Task The_agent_map_shows_the_subagents_as_the_CLI_tells_them_and_one_in_the_conversation()
    {
        var (dir, _) = FakeClaude.Workspace();
        var vm = new ClaudeViewModel(new Karvon.Services.Settings { ClaudeSandbox = false, StrictSandbox = false }, () => dir, () => null, () => [], () => FakeClaude.Executable);
        var view = new ClaudeView { DataContext = vm };
        var window = new Window { Width = 560, Height = 820, Content = view };
        window.Show();
        await WaitUntil(() => vm.Commands.Count > 0, TimeSpan.FromSeconds(10));
        var button = view.FindControl<Button>("AgentMapButton")!;
        Assert.False(button.IsVisible);

        vm.Prompt = "agentmap";
        vm.SendCommand.Execute(null);
        await WaitUntil(() => !vm.IsRunning && vm.Items.OfType<TextChatItem>().Any(t => t.Text.Contains("Two subagents", StringComparison.Ordinal)), TimeSpan.FromSeconds(10));
        Assert.True(button.IsVisible);

        // The conversation's own two, and the one the first started under it.
        Assert.Equal(["Translate the strings", "Read the decorations source"], vm.Subagents.Select(t => t.Subagent!.Description));
        var (translate, background) = (vm.Subagents[0], vm.Subagents[1]);
        var plurals = Assert.Single(translate.SubagentChildren);
        Assert.Equal("Check the plural forms", plurals.Subagent!.Description);
        Assert.Equal(3, vm.SubagentCount);

        // What their results said: done, how long, how many tokens, on what model.
        Assert.Equal(SubagentStatus.Completed, translate.Subagent!.Status);
        Assert.Equal("9m 48s · 287k tokens", translate.Subagent.StatsText);
        Assert.Equal((14, "claude-opus-5-5"), (translate.Subagent.ToolUses, translate.Subagent.Model));
        Assert.Equal("42s · 32k tokens", plurals.Subagent.StatsText);
        Assert.Equal(" · Explore · claude-haiku-5-5", plurals.Subagent.KindText);

        // The one in the background runs on after its call answered, until the CLI says it ended.
        Assert.True(background.IsDone);
        Assert.True(background.Subagent!.IsRunning);
        Assert.Equal("Running in the background", background.Subagent.StatusText);

        // The map: the conversation's box, then a box for each, the one under its own.
        button.Command!.Execute(null);
        Assert.True(vm.IsAgentMapOpen);
        var dialog = view.FindControl<Border>("AgentMapDialog")!;
        await WaitUntil(() => Boxes().Count == 3, TimeSpan.FromSeconds(5));
        Assert.Equal(["Translate the strings", "Check the plural forms", "Read the decorations source"],
            Boxes().Select(b => ((ToolChatItem)b.DataContext!).Subagent!.Description));
        Assert.Equal("3", view.FindControl<TextBlock>("SubagentCountText")!.Text);
        Assert.False(view.FindControl<Border>("SubagentDetails")!.IsVisible);

        // One chosen: its box marked, what it was asked and answered under the map.
        var box = Boxes()[1];
        box.Command!.Execute(box.CommandParameter);
        Assert.Same(plurals, vm.SelectedSubagent);
        Assert.True(plurals.Subagent.IsSelected);
        await WaitUntil(() => box.Classes.Contains("selected") && view.FindControl<Border>("SubagentDetails")!.IsVisible, TimeSpan.FromSeconds(5));
        var details = view.FindControl<Border>("SubagentDetails")!;
        var texts = details.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
        Assert.Contains("Completed", texts);
        Assert.Contains("Check every plural.", texts);
        Assert.Contains("Every plural is right.", texts);

        // The one in the background ends when the CLI says so.
        File.WriteAllText(Path.Combine(dir, ".fake-claude-agents-done"), "");
        await WaitUntil(() => background.Subagent.IsCompleted, TimeSpan.FromSeconds(10));
        Assert.Equal(("1m 15s · 54k tokens", 6), (background.Subagent.StatsText, background.Subagent.ToolUses));

        // Show in the conversation: the map closes, the call opens (and the one it is under).
        vm.ShowSubagentInChatCommand.Execute(plurals);
        Assert.False(vm.IsAgentMapOpen);
        Assert.Null(vm.SelectedSubagent);
        Assert.False(plurals.Subagent.IsSelected);
        Assert.True(translate.IsExpanded && plurals.IsExpanded);

        // A new conversation has none: the button goes.
        await vm.NewConversationAsync();
        Assert.Empty(vm.Subagents);
        Assert.False(button.IsVisible);

        List<Button> Boxes() => [.. dialog.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("agentNode") && b.IsEffectivelyVisible)];
    }

    [AvaloniaFact]
    public async Task A_saved_conversation_s_subagents_show_how_long_they_took_and_how_they_ended()
    {
        var (dir, _) = FakeClaude.Workspace();
        var vm = new ClaudeViewModel(new Karvon.Services.Settings { ClaudeSandbox = false, StrictSandbox = false }, () => dir, () => null, () => [], () => FakeClaude.Executable);
        static string Call(string id, string description, bool background) => System.Text.Json.JsonSerializer.Serialize(new
        {
            type = "assistant",
            message = new { id = "m" + id, role = "assistant", content = new[] { new { type = "tool_use", id, name = "Agent", input = new { description, prompt = "Do it.", run_in_background = background } } } },
        });
        static string Result(string id, object outcome) => System.Text.Json.JsonSerializer.Serialize(new
        {
            type = "user",
            message = new { role = "user", content = new[] { new { type = "tool_result", tool_use_id = id, content = "Done." } } },
            toolUseResult = outcome,
        });
        var path = Path.Combine(dir, "agents.jsonl");
        File.WriteAllLines(path,
        [
            """{"type":"user","message":{"role":"user","content":"Translate it"}}""",
            Call("toolu_a", "Translate the strings", false),
            Result("toolu_a", new { status = "completed", agentId = "a1", totalDurationMs = 588000, totalTokens = 287000, totalToolUseCount = 14 }),
            Call("toolu_b", "Read the source", true),
            Result("toolu_b", new { status = "async_launched", agentId = "a2" }),
            Call("toolu_c", "Watch the logs", true),
            Result("toolu_c", new { status = "async_launched", agentId = "a3" }),
            // How Claude Code tells Claude a background one ended: its end is in the transcript.
            """{"type":"user","message":{"role":"user","content":"<task-notification>\n<task-id>a2</task-id>\n<tool-use-id>toolu_b</tool-use-id>\n<status>failed</status>\n</task-notification>"}}""",
        ]);

        await vm.ResumeConversationAsync(new ClaudeConversation("agents", "", DateTime.Now, path));
        Assert.Equal(["Translate the strings", "Read the source", "Watch the logs"], vm.Subagents.Select(t => t.Subagent!.Description));
        Assert.Equal((SubagentStatus.Completed, "9m 48s · 287k tokens"), (vm.Subagents[0].Subagent!.Status, vm.Subagents[0].Subagent!.StatsText));
        Assert.Equal(SubagentStatus.Failed, vm.Subagents[1].Subagent!.Status);
        // One whose end the transcript does not tell is not running: the session that ran it is over.
        Assert.Equal(SubagentStatus.Completed, vm.Subagents[2].Subagent!.Status);
        Assert.Equal("Translate it", vm.AgentMapTitle);
    }

    [Fact]
    public void A_subagent_s_time_shows_as_it_runs_and_how_long_it_took_once_it_ended()
    {
        var run = new SubagentRun("Look around", "Explore", "Look.", DateTimeOffset.Now - TimeSpan.FromSeconds(75));
        Assert.Equal("1m 15s", run.StatsText);
        run.Apply(new ClaudeTask("progress", "t1", "toolu_1", "Look around", null, 2500, 3, 70_000, null, "Reading Program.cs", "Read"));
        Assert.Equal(("1m 15s · 2.5k tokens", "Reading Program.cs", "3 tool uses"), (run.StatsText, run.Activity, run.ToolUsesText));
        run.Apply(new ClaudeTask("notification", "t1", "toolu_1", "Look around", null, 3000, 4, 3_725_000, "failed", null, null));
        Assert.Equal((SubagentStatus.Failed, "1h 2m · 3.0k tokens", "Ended with an error"), (run.Status, run.StatsText, run.StatusText));
        Assert.False(run.HasActivity);
    }
}

/// <summary>The agent map's texts in Russian and Uzbek (the language is Karvon's own: switched alone).</summary>
[Collection(LanguageCollection.Name)]
public class ClaudeAgentMapLanguageTests
{
    [AvaloniaFact]
    public void The_agent_map_s_times_and_tokens_read_in_Russian_and_Uzbek()
    {
        var language = ClaudeLanguage.Instance;
        try
        {
            language.Language = "uz";
            Assert.Equal("9 daq 48 s · 287k token", language.Translate("9m 48s · 287k tokens"));
            Assert.Equal("1 soat 2 daq", language.Translate("1h 2m"));
            Assert.Equal("kontekstda 540.3k token", language.Translate("540.3k tokens in context"));
            Assert.Equal("Fonda ishlayapti", language.Translate("Running in the background"));
            language.Language = "ru";
            Assert.Equal("42 с · 31.5k токенов", language.Translate("42s · 31.5k tokens"));
            Assert.Equal("540.3k токенов в контексте", language.Translate("540.3k tokens in context"));
            Assert.Equal("Завершён с ошибкой", language.Translate("Ended with an error"));
        }
        finally
        {
            language.Language = "en";
        }
    }
}
