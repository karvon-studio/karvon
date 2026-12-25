using Avalonia.Threading;
using Karvon.Claude.Network;

namespace Karvon.ViewModels;

/// <summary>
/// A message from another Karvon agent (<see cref="AgentNetwork"/>): a prompt of this conversation, said to be the other
/// agent's, not the user's; while Claude is at work it waits for the turn to end.
/// </summary>
public partial class ClaudeViewModel
{
    readonly Queue<string> _agentInbox = new();

    /// <summary>Taken: sent as a prompt now, or once Claude is done with what it does.</summary>
    public Task<bool> ReceiveAgentMessageAsync(AgentMessage message) => Dispatcher.UIThread.InvokeAsync(async () =>
    {
        var prompt = $"[A message from {message.From}, the Karvon agent working in {message.FromFolder}]\n\n{message.Text}\n\n"
            + $"(It came from that agent, not from the user. To answer it, send {message.From} a message with mcp__karvon__agent_send: "
            + "the user approves it.)";
        if (IsRunning || _agentInbox.Count > 0)
            _agentInbox.Enqueue(prompt);
        else
            await SendPromptAsync(prompt, null, [], isCommand: false);
        return true;
    });

    /// <summary>A turn ended: the next message waiting goes.</summary>
    void AfterTurnForMessages()
    {
        if (IsRunning || !_agentInbox.TryDequeue(out var prompt))
            return;
        _ = SendPromptAsync(prompt, null, [], isCommand: false);
    }
}
