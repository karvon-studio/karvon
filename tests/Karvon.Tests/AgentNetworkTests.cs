using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using Karvon.Claude;
using Karvon.Claude.Network;
using Karvon.ViewModels;
using Karvon.Views;
using static Karvon.Tests.UiTests;

namespace Karvon.Tests;

/// <summary>The Karvon windows' agents talking to each other: the first window hosts, the others join, each named by its folder.</summary>
public class AgentNetworkTests
{
    static async Task Until(Func<bool> condition, string what)
    {
        var end = DateTime.UtcNow + TimeSpan.FromSeconds(15);
        while (!condition() && DateTime.UtcNow < end)
            await Task.Delay(50);
        Assert.True(condition(), what);
    }

    [Fact]
    public async Task The_first_window_hosts_the_others_join_and_a_message_reaches_the_agent_it_is_for()
    {
        var folder = Directory.CreateTempSubdirectory("karvon-agents-").FullName;
        var a = new AgentNetwork(folder) { Retry = TimeSpan.FromMilliseconds(100) };
        var b = new AgentNetwork(folder) { Retry = TimeSpan.FromMilliseconds(100) };
        var c = new AgentNetwork(folder) { Retry = TimeSpan.FromMilliseconds(100) };
        List<AgentMessage> toA = [], toB = [];
        try
        {
            var seatA = a.Join("/work/arche", m => { lock (toA) toA.Add(m); return Task.FromResult(true); });
            await Until(() => a.IsHost && seatA.Name == "arche-agent_1", "the first hosts it");
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(folder, "agents.json")));
            var seatB = b.Join("/work/arche", m => { lock (toB) toB.Add(m); return Task.FromResult(true); });
            await Until(() => seatB.Name == "arche-agent_2" && a.Agents.Count == 2 && b.Agents.Count == 2, "the second joins, named after the first");
            Assert.False(b.IsHost);

            // Each way, through the host.
            Assert.Null(await seatB.SendAsync("arche-agent_1", "Is the build green?"));
            var got = Assert.Single(toA);
            Assert.Equal(new AgentMessage("arche-agent_2", "/work/arche", "arche-agent_1", "Is the build green?"), got);
            Assert.Null(await seatA.SendAsync("ARCHE-AGENT_2", "Yes."));
            Assert.Equal("Yes.", Assert.Single(toB).Text);
            Assert.StartsWith("No agent named nobody", await seatA.SendAsync("nobody", "x"));
            Assert.Equal("That is you.", await seatB.SendAsync("arche-agent_2", "x"));
            Assert.Equal("The message is empty.", await seatB.SendAsync("arche-agent_1", ""));

            // Without the key, nothing.
            var address = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "agents.json")))!;
            using var stranger = new ClientWebSocket();
            await Assert.ThrowsAnyAsync<WebSocketException>(() => stranger.ConnectAsync(new Uri(address["url"]!.GetValue<string>() + "?key=wrong"), CancellationToken.None));

            // The host closes: another window hosts it, its agent keeping its name; a third joins it, named by its own folder.
            await a.DisposeAsync();
            await Until(() => b.IsHost, "another hosts it");
            await Until(() => b.Agents.Count == 1 && seatB.Name == "arche-agent_2", "the one left keeps its name");
            var seatC = c.Join("/work/bek-os", _ => Task.FromResult(true));
            await Until(() => seatC.Name == "bek-os-agent_1" && b.Agents.Count == 2, "the third joins");
            Assert.Null(await seatC.SendAsync("arche-agent_2", "Hello."));
            Assert.Equal(new AgentMessage("bek-os-agent_1", "/work/bek-os", "arche-agent_2", "Hello."), toB.Last());

            // Another folder, another name; gone, gone from the list.
            seatC.MoveTo("/work/arche");
            await Until(() => seatC.Name == "arche-agent_1", "named by the folder it moved to");
            seatC.Leave();
            await Until(() => b.Agents.Count == 1, "it left");
        }
        finally
        {
            await a.DisposeAsync();
            await b.DisposeAsync();
            await c.DisposeAsync();
        }
    }

    [Fact]
    public async Task Claude_lists_the_agents_and_sends_one_a_message_the_user_approves()
    {
        var folder = Directory.CreateTempSubdirectory("karvon-agents-").FullName;
        await using var network = new AgentNetwork(folder) { Retry = TimeSpan.FromMilliseconds(100) };
        List<AgentMessage> got = [];
        var me = network.Join("/work/arche", _ => Task.FromResult(true));
        network.Join("/work/bek-os", m => { lock (got) got.Add(m); return Task.FromResult(true); });
        await Until(() => network.Agents.Count == 2 && me.Name is not null, "both are named");
        var tools = AgentTools.Create(() => me, network).ToDictionary(t => t.Name);
        var list = await tools["agents_list"].CallAsync(JsonSerializer.SerializeToElement(new { }), CancellationToken.None);
        Assert.Contains("arche-agent_1  /work/arche  (you)", list.Text);
        Assert.Contains("bek-os-agent_1  /work/bek-os", list.Text);

        var input = JsonSerializer.SerializeToElement(new { to = "bek-os-agent_1", message = "Run the phone's tests, please." });
        var plan = tools["agent_send"].Plan(input);
        Assert.Equal((ToolAccess.Write, "Send this message to bek-os-agent_1?", "Run the phone's tests, please."), (plan.Access, plan.Question, plan.Code));
        Assert.Equal(ToolAccess.Read, tools["agents_list"].Plan(input).Access);
        var sent = await tools["agent_send"].CallAsync(input, CancellationToken.None);
        Assert.False(sent.IsError);
        Assert.Equal("Run the phone's tests, please.", Assert.Single(got).Text);
        Assert.True((await tools["agent_send"].CallAsync(JsonSerializer.SerializeToElement(new { to = "ghost", message = "x" }), CancellationToken.None)).IsError);
    }

    [AvaloniaFact]
    public async Task A_message_from_another_agent_is_a_prompt_once_Claude_is_done()
    {
        var (dir, log) = FakeClaude.Workspace();
        var vm = new ClaudeViewModel(new Karvon.Services.Settings { ClaudeSandbox = false, StrictSandbox = false }, () => dir, () => null, () => [], () => FakeClaude.Executable);
        var window = new Avalonia.Controls.Window { Width = 520, Height = 760, Content = new ClaudeView { DataContext = vm } };
        window.Show();
        await WaitUntil(() => vm.Commands.Count > 0, TimeSpan.FromSeconds(10));

        // Idle: at once.
        Assert.True(await vm.ReceiveAgentMessageAsync(new AgentMessage("bek-os-agent_1", "/work/bek-os", "arche-agent_1", "Which branch are you on?")));
        await WaitUntil(() => !vm.IsRunning && vm.Items.OfType<TextChatItem>().Any(), TimeSpan.FromSeconds(15));
        var prompt = Assert.Single(vm.Items.OfType<UserChatItem>());
        Assert.StartsWith("[A message from bek-os-agent_1, the Karvon agent working in /work/bek-os]", prompt.Text);
        Assert.Contains("Which branch are you on?", prompt.Text);
        Assert.Contains("mcp__karvon__agent_send", prompt.Text);

        // At work: after its turn.
        vm.Prompt = "slow";
        await vm.SendCommand.ExecuteAsync(null);
        await WaitUntil(() => vm.IsRunning, TimeSpan.FromSeconds(10));
        Assert.True(await vm.ReceiveAgentMessageAsync(new AgentMessage("bek-os-agent_1", "/work/bek-os", "arche-agent_1", "And now?")));
        Assert.Equal(2, vm.Items.OfType<UserChatItem>().Count());
        await vm.StopCommand.ExecuteAsync(null);
        await WaitUntil(() => vm.Items.OfType<UserChatItem>().Count() == 3, TimeSpan.FromSeconds(15));
        Assert.Contains("And now?", vm.Items.OfType<UserChatItem>().Last().Text);
        window.Close();
    }
}
