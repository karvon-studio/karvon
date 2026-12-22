using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Karvon.Claude;
using Karvon.ViewModels;
using Karvon.Views;
using static Karvon.Tests.UiTests;

namespace Karvon.Tests;

/// <summary>While the user is away: a call not answered in time does not run and Claude goes on; the usage limit's end goes on with the work.</summary>
public class ClaudeAwayTests
{
    static (ClaudeViewModel Vm, Window Window, string Dir, string Log) Panel(Action<Karvon.Services.Settings>? set = null)
    {
        var (dir, log) = FakeClaude.Workspace();
        var settings = new Karvon.Services.Settings { ClaudeSandbox = false, StrictSandbox = false };
        set?.Invoke(settings);
        var vm = new ClaudeViewModel(settings, () => dir, () => null, () => [], () => FakeClaude.Executable);
        var window = new Window { Width = 520, Height = 760, Content = new ClaudeView { DataContext = vm } };
        window.Show();
        return (vm, window, dir, log);
    }

    [AvaloniaFact]
    public async Task A_call_not_answered_in_time_does_not_run_and_Claude_goes_on_without_it()
    {
        var (vm, window, dir, log) = Panel();
        Assert.Equal(TimeSpan.FromMinutes(10), vm.ApprovalWait);
        vm.ApprovalWait = TimeSpan.FromSeconds(1);
        vm.Prompt = "write a file";
        await vm.SendCommand.ExecuteAsync(null);
        await WaitUntil(() => vm.Items.OfType<PermissionChatItem>().Any(), TimeSpan.FromSeconds(10));
        var card = vm.Items.OfType<PermissionChatItem>().Single();
        await WaitUntil(() => card.IsResolved && !vm.IsRunning, TimeSpan.FromSeconds(10));
        Assert.Equal("Not answered in time: Claude was told to go on without it", card.Outcome);
        var decision = FakeClaude.LastDecision(log);
        Assert.Equal("deny", decision.GetProperty("behavior").GetString());
        Assert.StartsWith("The user did not answer this request in 1 seconds: they are likely away", decision.GetProperty("message").GetString());
        Assert.False(decision.TryGetProperty("interrupt", out var interrupt) && interrupt.GetBoolean());
        Assert.Contains(vm.Items.OfType<TextChatItem>(), t => t.Text == "OK, I won't.");
        Assert.False(File.Exists(Path.Combine(dir, "hello.txt")));

        // Until you answer: the card waits.
        vm.ApprovalWait = null;
        var (waiting, waitingWindow, _, _) = Panel(s => s.ClaudeApprovalWaitMinutes = 0);
        Assert.Null(waiting.ApprovalWait);
        waitingWindow.Close();
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_conversation_the_usage_limit_stopped_goes_on_when_it_resets()
    {
        var (vm, window, _, log) = Panel(s => s.ClaudeCompactWindow = 200_000);
        vm.LimitWait = TimeSpan.FromSeconds(1);
        vm.Prompt = "hitlimit";
        await vm.SendCommand.ExecuteAsync(null);
        await WaitUntil(() => vm.Items.OfType<LimitChatItem>().Any(), TimeSpan.FromSeconds(10));
        var limit = vm.Items.OfType<LimitChatItem>().Single();
        Assert.StartsWith("The usage limit resets at ", limit.Text);
        await WaitUntil(() => vm.Items.OfType<UserChatItem>().Any(u => u.Text == ClaudeViewModel.GoOnPrompt) && !vm.IsRunning, TimeSpan.FromSeconds(10));
        Assert.Equal("Claude was told to go on.", limit.Outcome);
        Assert.Contains(vm.Items.OfType<TextChatItem>(), t => t.Text.StartsWith("## Answer", StringComparison.Ordinal));
        // The size it compacts near, as Karvon was told.
        Assert.Equal("200000", FakeClaude.Log(log).Last(e => e.Kind == "compact window").Data.GetString());

        // Told not to: it stays stopped.
        vm.LimitWait = TimeSpan.FromSeconds(1);
        vm.Prompt = "hitlimit again";
        await vm.SendCommand.ExecuteAsync(null);
        await WaitUntil(() => vm.Items.OfType<LimitChatItem>().Count() == 2, TimeSpan.FromSeconds(10));
        var second = vm.Items.OfType<LimitChatItem>().Last();
        vm.StayStoppedCommand.Execute(second);
        await WaitUntil(() => false, TimeSpan.FromSeconds(2));
        Assert.Equal("It stays stopped.", second.Outcome);
        Assert.Single(vm.Items.OfType<UserChatItem>(), u => u.Text == ClaudeViewModel.GoOnPrompt);
        window.Close();

        // Off: no wait at all; and Claude Code's own compaction size when none is chosen.
        var (off, offWindow, _, offLog) = Panel(s => s.ClaudeContinueAfterLimit = false);
        off.Prompt = "hitlimit";
        await off.SendCommand.ExecuteAsync(null);
        await WaitUntil(() => off.Items.OfType<NoticeChatItem>().Any() && !off.IsRunning, TimeSpan.FromSeconds(10));
        Assert.Empty(off.Items.OfType<LimitChatItem>());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, FakeClaude.Log(offLog).Last(e => e.Kind == "compact window").Data.ValueKind);
        offWindow.Close();
    }

    [Fact]
    public void The_limits_reset_is_read_from_what_Claude_Code_says()
    {
        var tashkent = TimeSpan.FromHours(5);
        DateTimeOffset At(int month, int day, int hour, int minute) => new(2026, month, day, hour, minute, 0, tashkent);
        Assert.Equal(At(11, 3, 19, 20), ClaudeViewModel.LimitResetsAt("You've hit your 5-hour limit · resets 7:20pm (Asia/Tashkent)", At(11, 3, 16, 12)));
        // Past it today: tomorrow's.
        Assert.Equal(At(11, 4, 19, 20), ClaudeViewModel.LimitResetsAt("You've hit your 5-hour limit · resets 7:20pm (Asia/Tashkent)", At(11, 3, 20, 0)));
        Assert.Equal(At(11, 20, 14, 0), ClaudeViewModel.LimitResetsAt("You've hit your 5-hour limit · resets 2pm (Asia/Tashkent)", At(11, 20, 12, 10)));
        Assert.Equal(At(12, 20, 2, 0), ClaudeViewModel.LimitResetsAt("You've hit your weekly limit · resets Dec 20, 2am (Asia/Tashkent)", At(12, 18, 18, 9)));
        // In another zone, the same moment.
        Assert.Equal(At(11, 3, 19, 20), ClaudeViewModel.LimitResetsAt("You've hit your 5-hour limit · resets 3:20pm (Europe/Berlin)", At(11, 3, 16, 12)));
        Assert.Null(ClaudeViewModel.LimitResetsAt("The build failed: it resets 7pm", At(11, 3, 16, 12)));
        Assert.Null(ClaudeViewModel.LimitResetsAt("You've hit your 5-hour limit", At(11, 3, 16, 12)));
    }
}
