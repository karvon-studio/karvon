using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using Karvon.Claude;

namespace Karvon.ViewModels;

/// <summary>
/// While the user is away: a call that waits for their approval longer than they chose does not run, and Claude is told to
/// go on with what needs none; a conversation the usage limit stopped is told to go on when the limit resets.
/// </summary>
public partial class ClaudeViewModel
{
    /// <summary>What the card of a call not answered in time says.</summary>
    const string NotAnswered = "Not answered in time: Claude was told to go on without it";

    /// <summary>What Claude is told when the limit that stopped it resets.</summary>
    internal const string GoOnPrompt = "The usage limit has reset: go on with the work where you stopped.";

    TimeSpan? _approvalWait;

    /// <summary>How long a call waits for the user's approval; null: until it is answered (Settings, or a test's own).</summary>
    internal TimeSpan? ApprovalWait
    {
        get => _approvalWait ?? (_settings.ClaudeApprovalWaitMinutes > 0 ? TimeSpan.FromMinutes(_settings.ClaudeApprovalWaitMinutes) : null);
        set => _approvalWait = value;
    }

    /// <summary>A test's wait instead of the one until the limit resets.</summary>
    internal TimeSpan? LimitWait { get; set; }

    /// <summary>A call that asks for approval: left unanswered for the wait, it is answered for the user (a question or a plan waits for them).</summary>
    void ExpireUnanswered(ClaudePermissionRequest request)
    {
        if (request.ToolName is "AskUserQuestion" or "ExitPlanMode" || ApprovalWait is not { } wait)
            return;
        DispatcherTimer.RunOnce(() => _ = ExpireAsync(request.RequestId, wait), wait);
    }

    /// <summary>Telegram asks it too, and may answer it: the user is away with their phone, which is what it is for.</summary>
    bool TelegramAnswers => Remote is { IsActive: true } remote && remote.Approves();

    async Task ExpireAsync(string requestId, TimeSpan waited)
    {
        // Asked in Telegram: it waits for the answer there (looked at again after another wait, in case Telegram goes off).
        if (TelegramAnswers)
        {
            if (Items.OfType<PermissionChatItem>().Any(p => p.IsPending && p.Request.RequestId == requestId) || _asks.ContainsKey(requestId)
                || WaitingInBackground(requestId) is not null)
                DispatcherTimer.RunOnce(() => _ = ExpireAsync(requestId, waited), waited);
            return;
        }
        var said = waited.TotalMinutes >= 1 ? $"{Math.Round(waited.TotalMinutes)} minutes" : $"{Math.Round(waited.TotalSeconds)} seconds";
        var message = $"The user did not answer this request in {said}: they are likely away from the computer, so it did not run. Do not wait for "
            + "them: go on with the work that needs no approval, and ask again when that is done (or list it in your report).";
        const string by = "Karvon, as no one answered in time";
        var card = Items.OfType<PermissionChatItem>().FirstOrDefault(p => p.IsPending && p.Request.RequestId == requestId);
        var background = WaitingInBackground(requestId);
        if (card is not null)
            Close(card);
        if (_asks.TryRemove(requestId, out var asked))
            // Karvon's own question: its tool server tells Claude the same.
            asked.TrySetException(new TimeoutException(message));
        else if (card is not null)
            await RespondAsync(card.Request, ClaudePermissionDecision.Deny(message), by);
        else if (background is var (waiting, _))
            await waiting.Session.RespondToPermissionAsync(requestId, ClaudePermissionDecision.Deny(message), by);
        else
            return;
        if (background is var (conversation, _))
            AnsweredInBackground(conversation, requestId, NotAnswered);
        RemoteAnswered(requestId, NotAnswered);
        UpdateStatus();
    }

    /// <summary>A card shown here, closed as not answered in time; its call not run.</summary>
    void Close(PermissionChatItem card)
    {
        card.IsResolved = true;
        card.Outcome = NotAnswered;
        if (card.Request.ToolUseId is { } id && _tools.TryGetValue(id, out var tool))
        {
            tool.WasDenied = true;
            tool.State = ToolState.Error;
        }
    }

    // ---- The usage limit ----------------------------------------------------------------------------------------------

    LimitChatItem? _limitWait;

    /// <summary>A turn the usage limit ended: Claude is told to go on when it resets, unless the user says not to.</summary>
    void ContinueAfterLimit(ClaudeResult result)
    {
        if (!_settings.ClaudeContinueAfterLimit)
            return;
        var said = result.Text is { } text && LimitPattern().IsMatch(text) ? text : LastAnswer();
        if (said is null || !LimitPattern().IsMatch(said))
            return;
        var now = DateTimeOffset.Now;
        var resets = LimitResetsAt(said, now) ?? LiveLimits.Where(l => l.Percent >= 100 && l.ResetsAt > now).Max(l => l.ResetsAt);
        if (resets is not { } at || at <= now)
            return;
        _limitWait?.Stop("It stays stopped.");
        var item = _limitWait = new LimitChatItem(at);
        Items.Add(item);
        var due = LimitWait is { } wait ? now + wait : at + TimeSpan.FromMinutes(1);
        // Checked as time goes (a computer asleep meanwhile wakes up past it), not slept for.
        var timer = new DispatcherTimer { Interval = LimitWait is null ? TimeSpan.FromSeconds(30) : TimeSpan.FromMilliseconds(200) };
        timer.Tick += async (_, _) =>
        {
            if (item.IsWaiting && DateTimeOffset.Now < due)
                return;
            timer.Stop();
            await GoOnAsync(item);
        };
        item.Timer = timer;
        timer.Start();
    }

    /// <summary>The answer the turn ended with: its text after the user's last prompt.</summary>
    string? LastAnswer()
    {
        for (var i = Items.Count - 1; i >= 0 && Items[i] is not UserChatItem; i--)
            if (Items[i] is TextChatItem { Text.Length: > 0 } answer)
                return answer.Text;
            else if (Items[i] is NoticeChatItem { IsError: true } notice)
                return notice.Text;
        return null;
    }

    async Task GoOnAsync(LimitChatItem item)
    {
        // Not said not to; the conversation still shown, and not gone on with already.
        if (!item.IsWaiting || !Items.Contains(item))
            return;
        if (IsRunning)
        {
            item.Stop("You went on already.");
            return;
        }
        item.Stop("Claude was told to go on.");
        if (_limitWait == item)
            _limitWait = null;
        await SendPromptAsync(GoOnPrompt, null, [], isCommand: false);
    }

    [RelayCommand]
    void StayStopped(LimitChatItem? item) => item?.Stop("It stays stopped.");

    /// <summary>"You've hit your 5-hour limit · resets 7:20pm (Asia/Tashkent)", "...your weekly limit · resets Dec 20, 2am (...)".</summary>
    [GeneratedRegex(@"hit your [^\n]{0,40}?\blimit\b", RegexOptions.IgnoreCase)]
    private static partial Regex LimitPattern();

    [GeneratedRegex(@"\bresets\s+(?<when>[^()\n·]+?)\s*(?:\((?<zone>[^)\n]+)\))?\s*(?:$|[\n·.])", RegexOptions.IgnoreCase)]
    private static partial Regex ResetPattern();

    /// <summary>When the limit a message says was hit resets, in the time zone it names (this machine's when it names none); null when it says no time.</summary>
    internal static DateTimeOffset? LimitResetsAt(string text, DateTimeOffset now)
    {
        if (!LimitPattern().IsMatch(text) || ResetPattern().Match(text) is not { Success: true } m)
            return null;
        var zone = TimeZoneInfo.Local;
        if (m.Groups["zone"].Success)
            try
            {
                zone = TimeZoneInfo.FindSystemTimeZoneById(m.Groups["zone"].Value.Trim());
            }
            catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
            {
            }
        var when = Regex.Replace(m.Groups["when"].Value.Trim(), "(am|pm)$", x => x.Value.ToUpperInvariant(), RegexOptions.IgnoreCase);
        var local = TimeZoneInfo.ConvertTime(now, zone).DateTime;
        DateTime at;
        if (DateTime.TryParseExact(when, ["h:mmtt", "htt", "h:mm tt", "h tt", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var time))
        {
            at = local.Date + time.TimeOfDay;
            if (at <= local)
                at = at.AddDays(1);
        }
        else if (DateTime.TryParseExact(when, ["MMM d, h:mmtt", "MMM d, htt", "MMM d h:mmtt", "MMM d htt", "MMM d"], CultureInfo.InvariantCulture,
                     DateTimeStyles.AllowWhiteSpaces, out var day))
        {
            at = new DateTime(local.Year, day.Month, day.Day, day.Hour, day.Minute, 0);
            if (at < local.AddDays(-1))
                at = at.AddYears(1);
        }
        else
            return null;
        return new DateTimeOffset(at, zone.GetUtcOffset(at));
    }
}
