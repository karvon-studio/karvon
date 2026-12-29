using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Karvon.Claude;

/// <summary>
/// How much a tool call may change: reads and runs (a build, the tests, a debugger step: nothing of the user's changes)
/// go at once; writes ask; destructive changes ask and are never remembered.
/// </summary>
public enum ToolAccess
{
    Read,
    Run,
    Write,
    Destructive,
}

/// <summary>
/// What a call will do, before it runs: its access, its row in the conversation ("Query", "shop: SELECT ..."), and for a
/// change the approval card's question and warning.
/// </summary>
public sealed record ClaudeToolPlan(ToolAccess Access, string Title, string? Subject, string Question)
{
    /// <summary>The SQL or command, shown in full on the card and the row.</summary>
    public string? Code { get; init; }

    /// <summary>Under the question: what the change does, or why it cannot be undone.</summary>
    public string? Warning { get; init; }

    /// <summary>
    /// Destructive, yet an Allow the user gave this tool lets it run at once: a tool that is destructive whatever it is given
    /// (run_outside_sandbox), where Allow can mean nothing else. A tool destructive only for some input (a DROP, a production
    /// server) asks for that input whatever its rule.
    /// </summary>
    public bool AllowedByItsRule { get; init; }
}

public sealed record ClaudeToolOutput(string Text, bool IsError = false)
{
    /// <summary>What the call produced for the host to show (a query's result sets, the matches of a search); never sent to Claude.</summary>
    public object? Detail { get; init; }

    /// <summary>
    /// What the text is when others wrote it ("Jira issue ABC-1", "the pod's logs", "the query's rows"): Claude gets it
    /// marked as data (<see cref="Tools.OutsideText"/>).
    /// </summary>
    public string? Outside { get; init; }

    /// <summary>The pictures it returns after its text (a page drawn), for Claude to look at.</summary>
    public IReadOnlyList<ClaudeToolImage> Images { get; init; } = [];

    public static ClaudeToolOutput Error(string message) => new(message, true);
}

/// <summary>A picture a tool returns: its type (image/png) and its bytes in base64.</summary>
public sealed record ClaudeToolImage(string MimeType, string Data);

/// <summary>
/// A shell command one of Karvon's tools does (dotnet build, docker ps, psql, ssh to a server, Jira's API by curl): Claude's
/// Bash call of it does not run, and Claude is told the tool to use instead (a PreToolUse hook Karvon answers), as long as
/// the user keeps that setting on.
/// </summary>
/// <param name="Name">What it is ("dotnet build"), for Karvon's log.</param>
/// <param name="Matches">Whether a Bash command (all of it, its lines and pipelines) runs it.</param>
/// <param name="Use">What Claude is told instead: the tool, and why.</param>
public sealed record ClaudeShellRule(string Name, Func<string, bool> Matches, string Use)
{
    /// <summary>
    /// The workspace's own build, tests or run: a command that does it in another folder (cd went there, or it names a
    /// project there) is not the rule's, as Karvon's tools work only on the workspace.
    /// </summary>
    public bool InWorkspace { get; init; }

    /// <summary>
    /// Whether <paramref name="command"/> is the rule's, run in <paramref name="workspace"/> (null: wherever). A loop that
    /// sleeps is waiting for something, which none of Karvon's tools does: it is the shell's.
    /// </summary>
    public bool Applies(string command, string? workspace) => Applies(command, workspace, powerShell: false);

    /// <summary>The same of a command of <paramref name="powerShell"/>'s (Claude Code's shell on Windows), read as the rules read Bash's.</summary>
    public bool Applies(string command, string? workspace, bool powerShell)
    {
        if (powerShell)
            command = ShellCommand.AsBash(command);
        // What a here-document only writes (a README's "git push") is no command of it.
        command = ShellCommand.WithoutWrittenText(command);
        return Matches(command) && !ShellCommand.Polls(command) && !(InWorkspace && workspace is not null && ShellCommand.RunsElsewhere(command, workspace, Matches));
    }

    /// <summary>
    /// A rule that reads a command whole: the command as written, and its simple commands in order, each with its words
    /// (quotes kept together, without the assignments and the sudo before it, nor what is redirected).
    /// </summary>
    public static ClaudeShellRule Whole(string name, Func<string, IReadOnlyList<IReadOnlyList<string>>, bool> matches, string use) =>
        new(name, command => matches(command, [.. ShellCommand.Words(command)]), use);

    /// <summary>
    /// A rule for a program run as a command: at a line's start, after ; &amp;&amp; || | ( ` $( or a newline, after a loop's
    /// do or a condition's then and else, after sudo and variables set before it (A=1 dotnet build). <paramref name="pattern"/>
    /// is the program and what follows it. The text of a script given to python3 or node is none of the shell's commands.
    /// </summary>
    public static ClaudeShellRule Command(string name, string pattern, string use)
    {
        var regex = new Regex(@"(?:^|[;&|(\n`]|\$\()\s*(?:(?:do|then|else)\s+)?(?:sudo\s+)?(?:[A-Za-z_][A-Za-z0-9_]*=\S*\s+)*(?:" + pattern + ")",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
        return new ClaudeShellRule(name, command =>
        {
            try
            {
                return regex.IsMatch(ShellCommand.WithoutWrittenText(command, programs: true));
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }, use);
    }
}

/// <summary>A tool of Karvon's own that Claude can call (mcp__karvon__name).</summary>
public interface IClaudeTool
{
    string Name { get; }

    string Description { get; }

    /// <summary>The input's JSON Schema (an object).</summary>
    JsonObject InputSchema { get; }

    /// <summary>What the call would do; computed again for the approval card and when it runs.</summary>
    ClaudeToolPlan Plan(JsonElement input);

    /// <summary>
    /// What the call reaches (a data source, a server, a cluster's context), as the tool finds it when the input names
    /// none: what the user's rules for a target (<c>server_exec@prod-1</c>) are matched with; null for none.
    /// </summary>
    string? Target(JsonElement input) => null;

    /// <summary>
    /// Why the call cannot run at all (a server Claude may not reach here, a data source of a folder not trusted yet), so
    /// that no one is asked about it; null when it can.
    /// </summary>
    string? Refusal(JsonElement input) => null;

    Task<ClaudeToolOutput> CallAsync(JsonElement input, CancellationToken cancellationToken);
}

/// <summary>What the user's rules say of a call of one of Karvon's tools.</summary>
public enum ToolRule
{
    Allow,
    Ask,
    Deny,
}

/// <summary>
/// The user's rules for Karvon's tools (Settings' <c>ClaudeToolRules</c>: a tool's name, or its name and a target as
/// <c>db_query@shop</c>, to allow, ask or deny), as Karvon's tool server enforces them whatever Claude Code's permission
/// mode and its allow rules say. Without a rule a call goes as its access says: reading and running at once, a change
/// asks; a destructive call asks every time, whatever a rule says (but where its plan says an Allow lets it through:
/// <see cref="ClaudeToolPlan.AllowedByItsRule"/>), and a rule can deny anything. In a folder not trusted
/// yet (<see cref="WorkspaceTrust"/>) only reading goes at once: building, testing, running its code and changes ask.
/// </summary>
public static class ClaudeToolPolicy
{
    public static ToolRule Decide(IClaudeTool tool, ClaudeToolPlan plan, string? target, IReadOnlyDictionary<string, string>? rules, bool trusted = true)
    {
        var rule = (target is { Length: > 0 } ? Rule(rules, $"{tool.Name}@{target}") : null) ?? Rule(rules, tool.Name);
        if (rule == ToolRule.Deny)
            return ToolRule.Deny;
        if (plan.Access == ToolAccess.Destructive && !(plan.AllowedByItsRule && rule == ToolRule.Allow) || !trusted && plan.Access != ToolAccess.Read)
            return ToolRule.Ask;
        return rule ?? (plan.Access is ToolAccess.Read or ToolAccess.Run ? ToolRule.Allow : ToolRule.Ask);
    }

    /// <summary>A rule's value as settings.json has it ("allow", "ask", "deny"); null for any other.</summary>
    public static ToolRule? Parse(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "allow" => ToolRule.Allow,
        "ask" => ToolRule.Ask,
        "deny" => ToolRule.Deny,
        _ => null,
    };

    static ToolRule? Rule(IReadOnlyDictionary<string, string>? rules, string key)
    {
        if (rules is null)
            return null;
        if (rules.TryGetValue(key, out var exact))
            return Parse(exact);
        // A target as the user wrote it: data sources and servers are found by name whatever its case.
        foreach (var (name, value) in rules)
            if (string.Equals(name, key, StringComparison.OrdinalIgnoreCase))
                return Parse(value);
        return null;
    }
}

/// <summary>The name Karvon's tools have in Claude Code: its MCP server's, and the prefix of each tool (mcp__karvon__db_query).</summary>
public static class KarvonToolNames
{
    public const string Server = "karvon";

    public const string Prefix = "mcp__" + Server + "__";
}
