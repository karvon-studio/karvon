using System.Collections.ObjectModel;
using System.Collections.Specialized;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Karvon.Claude;

namespace Karvon.ViewModels;

/// <summary>
/// The agent map: the conversation and the subagents Claude started (and those they started), each with how it is or
/// ended, how long it took and how many tokens it used; one chosen shows what it was asked and what it answered.
/// </summary>
public partial class ClaudeViewModel
{
    DispatcherTimer? _agentMapClock;

    /// <summary>The subagents the conversation itself started, in order (those they started are under each).</summary>
    public ObservableCollection<ToolChatItem> Subagents { get; } = [];

    public bool HasSubagents => Subagents.Count > 0;

    /// <summary>All of them, those under others too.</summary>
    public int SubagentCount => Subagents.Sum(CountOf);

    static int CountOf(ToolChatItem tool) => 1 + tool.SubagentChildren.Sum(CountOf);

    [ObservableProperty]
    public partial bool IsAgentMapOpen { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedSubagent))]
    public partial ToolChatItem? SelectedSubagent { get; set; }

    public bool HasSelectedSubagent => SelectedSubagent is not null;

    /// <summary>The map's first box, the conversation: its first prompt's first line.</summary>
    public string AgentMapTitle =>
        Items.OfType<UserChatItem>().FirstOrDefault(u => u.HasText)?.Text.Split('\n')[0].Trim() is { Length: > 0 } first
            ? first.Length > 60 ? first[..57] + "..." : first
            : HeaderTitle;

    /// <summary>The model the conversation runs on, as the CLI said when it started; the one chosen until it says.</summary>
    public string AgentMapModel => _sessionModel is { Length: > 0 } model ? model : SelectedModel?.Label ?? "";

    /// <summary>"540.3k tokens in context", once an answer said it.</summary>
    public string? AgentMapContextText => ContextTokens is { } tokens ? ShortTokens(tokens) + " tokens in context" : null;

    public bool HasAgentMapContext => ContextTokens is not null;

    /// <summary>A subagent's row to be shown in the conversation (its call's, the map closed).</summary>
    public event Action<ToolChatItem>? ShowInChatRequested;

    [RelayCommand]
    void OpenAgentMap()
    {
        CloseDialogs();
        if (!HasSubagents)
            return;
        OnPropertyChanged(nameof(SubagentCount));
        OnPropertyChanged(nameof(AgentMapTitle));
        OnPropertyChanged(nameof(AgentMapModel));
        OnPropertyChanged(nameof(AgentMapContextText));
        OnPropertyChanged(nameof(HasAgentMapContext));
        IsAgentMapOpen = true;
    }

    [RelayCommand]
    void SelectSubagent(ToolChatItem? tool)
    {
        if (SelectedSubagent?.Subagent is { } before)
            before.IsSelected = false;
        SelectedSubagent = tool?.Subagent is null ? null : tool;
        if (SelectedSubagent?.Subagent is { } now)
            now.IsSelected = true;
    }

    /// <summary>The subagent's call in the conversation, opened (and the calls it is under).</summary>
    [RelayCommand]
    void ShowSubagentInChat(ToolChatItem? tool)
    {
        if (tool is null)
            return;
        IsAgentMapOpen = false;
        for (var at = tool; at is not null; at = at.ParentTool)
            at.IsExpanded = true;
        ShowInChatRequested?.Invoke(tool);
    }

    partial void OnIsAgentMapOpenChanged(bool value)
    {
        if (!value)
        {
            _agentMapClock?.Stop();
            SelectSubagent(null);
            return;
        }
        // A running one's time goes on between what the CLI says.
        _agentMapClock ??= new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) =>
        {
            foreach (var tool in Subagents)
                Tick(tool);
            OnPropertyChanged(nameof(SubagentCount));
        });
        _agentMapClock.Start();

        static void Tick(ToolChatItem tool)
        {
            tool.Subagent?.Tick();
            foreach (var child in tool.SubagentChildren)
                Tick(child);
        }
    }

    /// <summary>The subagents of a conversation shown from its last compaction on, from before it: on the map, their rows not shown.</summary>
    List<ToolChatItem> _earlierSubagents = [];

    bool _keepingEarlier;

    /// <summary>The rows made of the subagents before the compaction, taken out of the conversation and kept for the map.</summary>
    void KeepEarlierSubagents()
    {
        var rows = Items.OfType<ToolChatItem>().Where(t => t.Subagent is not null).ToList();
        _keepingEarlier = true;
        try
        {
            _earlierSubagents = rows;
            Items.Clear();
        }
        finally
        {
            _keepingEarlier = false;
        }
    }

    /// <summary>The conversation's own subagents kept as its rows come and go.</summary>
    void TrackSubagents(NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            // Another conversation (or none): those of before go too.
            if (!_keepingEarlier)
                _earlierSubagents = [];
            Subagents.Clear();
            foreach (var tool in _earlierSubagents.Concat(Items.OfType<ToolChatItem>().Where(t => t.Subagent is not null)))
                Subagents.Add(tool);
        }
        else
        {
            foreach (var gone in e.OldItems?.OfType<ToolChatItem>() ?? [])
                Subagents.Remove(gone);
            foreach (var tool in e.NewItems?.OfType<ToolChatItem>().Where(t => t.Subagent is not null) ?? [])
                Subagents.Add(tool);
        }
        for (var i = 0; i < Subagents.Count; i++)
            Subagents[i].IsLastSubagent = i == Subagents.Count - 1;
        OnPropertyChanged(nameof(HasSubagents));
        OnPropertyChanged(nameof(SubagentCount));
        if (!HasSubagents && IsAgentMapOpen)
            IsAgentMapOpen = false;
    }
}
