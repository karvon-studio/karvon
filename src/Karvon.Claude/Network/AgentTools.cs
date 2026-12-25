using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using static Karvon.Claude.Tools.ToolInput;

namespace Karvon.Claude.Network;

/// <summary>
/// Claude's part in the agents' network (<see cref="AgentNetwork"/>): who is there (each Karvon window's Claude, named by
/// its folder), and a message to one of them, which the user approves before it goes.
/// </summary>
public static class AgentTools
{
    public static IEnumerable<IClaudeTool> Create(Func<AgentSeat?> me, AgentNetwork network) =>
    [
        new AgentsListTool(me, network),
        new AgentSendTool(me),
    ];
}

/// <summary><c>agents_list</c>: the agents on the network now.</summary>
sealed class AgentsListTool(Func<AgentSeat?> me, AgentNetwork network) : IClaudeTool
{
    public string Name => "agents_list";

    public string Description =>
        "The other Karvon agents on this computer: each Karvon window's Claude, named by the folder it works in (arche-agent_1), "
        + "and yours. To tell one of them something (\"tell the arche agent...\"), find it here, then agent_send.";

    public JsonObject InputSchema => Schema("""{"type":"object","properties":{}}""");

    public ClaudeToolPlan Plan(JsonElement input) => new(ToolAccess.Read, "Agents", null, "");

    public Task<ClaudeToolOutput> CallAsync(JsonElement input, CancellationToken cancellationToken)
    {
        var mine = me()?.Name;
        var agents = network.Agents;
        if (agents.Count == 0)
            return Task.FromResult(ClaudeToolOutput.Error("The agents' network is not reached yet: try again in a moment."));
        var text = new StringBuilder();
        foreach (var agent in agents)
            text.Append(agent.Name).Append("  ").Append(agent.Folder).AppendLine(agent.Name == mine ? "  (you)" : "");
        if (agents.Count == 1)
            text.AppendLine("No other agent is there: another Karvon window's Claude joins as its window opens.");
        return Task.FromResult(new ClaudeToolOutput(text.ToString().TrimEnd()));
    }
}

/// <summary><c>agent_send</c>: a message to another agent, asked of the user first; its answer, if any, comes as a message of its own.</summary>
sealed class AgentSendTool(Func<AgentSeat?> me) : IClaudeTool
{
    public string Name => "agent_send";

    public string Description =>
        "Sends another Karvon agent (a name from agents_list) a message, as the user asked; the user approves it first. It comes to "
        + "that agent as a prompt of its own; what it answers comes back to you the same way, later, as a message from it.";

    public JsonObject InputSchema => Schema("""
        {"type":"object","properties":{
          "to":{"type":"string","description":"The agent's name, as agents_list gives it (arche-agent_1)."},
          "message":{"type":"string","description":"What to tell it: whole, as it reads it with nothing else of this conversation."}},
         "required":["to","message"]}
        """);

    public ClaudeToolPlan Plan(JsonElement input) =>
        new(ToolAccess.Write, "Message an agent", Str(input, "to"), $"Send this message to {Str(input, "to")}?") { Code = Str(input, "message") };

    public async Task<ClaudeToolOutput> CallAsync(JsonElement input, CancellationToken cancellationToken)
    {
        if (me() is not { } seat)
            return ClaudeToolOutput.Error("This window is not on the agents' network.");
        var to = Str(input, "to") ?? "";
        var message = Str(input, "message") ?? "";
        return await seat.SendAsync(to, message, cancellationToken) is { } problem
            ? ClaudeToolOutput.Error(problem)
            : new ClaudeToolOutput($"Sent to {to}. Its answer, if it gives one, comes as a message from it.");
    }
}
