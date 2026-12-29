using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bengine.Enums;
using Bengine.Introspection.Servers;
using Microsoft.Data.Sqlite;
using Karvon.Claude;
using Karvon.Claude.Tools;
using Karvon.Docker;
using Karvon.ViewModels;
using Karvon.Views;
using static Karvon.Tests.UiTests;

namespace Karvon.Tests;

/// <summary>A data source list (never the user's) and a fake docker, as Karvon gives them to its tools.</summary>
sealed class TestToolHost(string? solution, DockerEngine docker, params ServerProfile[] servers) : Karvon.Database.IDatabaseToolHost, Karvon.Docker.IDockerToolHost
{
    /// <summary>Karvon's tools over this host: the databases', (with <paramref name="explorer"/>) the servers', the containers'.</summary>
    public ClaudeToolServer Tools(Func<Karvon.Servers.ViewModels.ServersExplorerViewModel>? explorer = null) => KarvonTools.Create(
        [.. Karvon.Database.DatabaseClaudeTools.Create(this), .. explorer is null ? [] : Karvon.Servers.ServerClaudeTools.Create(explorer), .. Karvon.Docker.DockerClaudeTools.Create(this)]);

    public string? SolutionDirectory { get; } = solution;

    public string? Workspace => SolutionDirectory;

    readonly List<ServerProfile> _servers = [.. servers];

    public IReadOnlyList<ServerProfile> DataSources() => _servers;

    public ServerProfile AddDataSource(ServerProfile profile)
    {
        _servers.Add(profile);
        return profile;
    }

    public Task<string?> PasswordForAsync(ServerProfile server) => Task.FromResult(server.Password);

    public DockerEngine Docker { get; } = docker;

    public bool AllContainers { get; set; }

    /// <summary>A SQLite file with three users.</summary>
    public static string NewDatabase()
    {
        var file = Path.Combine(Path.GetTempPath(), "karvon-tools-" + Guid.NewGuid().ToString("N") + ".db");
        using (var connection = new SqliteConnection($"Data Source={file}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE users (id INTEGER PRIMARY KEY, email TEXT NOT NULL UNIQUE, age INTEGER);
                INSERT INTO users (email, age) VALUES ('a@x.io', 31), ('b@x.io', 27), ('c@x.io', 45);
                """;
            command.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();
        return file;
    }

    public static long Scalar(string file, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={file};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (long)command.ExecuteScalar()!;
    }
}

public class ClaudeKarvonToolsTests
{
    static async Task<JsonObject> Call(ClaudeToolServer server, string tool, object arguments)
    {
        return (await server.HandleAsync(ClaudeIdeToolsTests.Allowed(server, tool, arguments), CancellationToken.None))["result"]!.AsObject();
    }

    static string Text(JsonObject result) => result["content"]![0]!["text"]!.GetValue<string>();

    static bool IsError(JsonObject result) => result["isError"]!.GetValue<bool>();

    static ClaudeToolPlan Plan(ClaudeToolServer server, string tool, object input) =>
        server.Plan(ClaudeToolServer.Prefix + tool, JsonSerializer.SerializeToElement(input))!;

    [AvaloniaFact]
    public async Task Claude_reads_a_database_at_once_and_asks_before_it_changes_it()
    {
        var (dir, log) = FakeClaude.Workspace();
        var file = TestToolHost.NewDatabase();
        var (docker, _, _) = FakeDocker.Create();
        var host = new TestToolHost(dir, new DockerEngine(docker), new ServerProfile { Name = "shop", Provider = DatabaseProvider.Sqlite, FilePath = file });
        var vm = new ClaudeViewModel(new Karvon.Services.Settings { ClaudeSandbox = false, StrictSandbox = false }, () => dir, () => null, () => [], () => FakeClaude.Executable) { Tools = host.Tools() };
        var window = new Window { Width = 560, Height = 900, Content = new ClaudeView { DataContext = vm } };
        window.Show();
        await WaitUntil(() => vm.Commands.Count > 0, TimeSpan.FromSeconds(10));

        vm.Prompt = "use karvontools on the shop database";
        await vm.SendCommand.ExecuteAsync(null);

        // The SELECT ran without a card; the UPDATE asks, once, with no "don't ask again".
        var update = await WaitFor<PermissionChatItem>(vm, c => c.IsPending);
        Assert.Equal("Allow Claude to change data in shop?", update.Question);
        Assert.Equal("UPDATE users SET age = 32 WHERE id = 1", update.Code);
        Assert.False(update.HasSessionOption);
        var select = vm.Items.OfType<ToolChatItem>().First();
        Assert.Equal(("Query", "shop: SELECT email FROM users ORDER BY id"), (select.Title, select.Target));
        Assert.Contains("a@x.io", select.Result);
        Snapshot(window, "claude-karvon-tools");
        await vm.AllowCommand.ExecuteAsync(update);

        // DELETE without WHERE is destructive: it asks again, and is denied.
        var delete = await WaitFor<PermissionChatItem>(vm, c => c.IsPending && c != update);
        Assert.Equal("Allow Claude to run destructive SQL on shop?", delete.Question);
        Assert.StartsWith("DROP, TRUNCATE", delete.Description);
        await vm.DenyCommand.ExecuteAsync(delete);
        await WaitUntil(() => !vm.IsRunning, TimeSpan.FromSeconds(10));

        Assert.Equal(32, TestToolHost.Scalar(file, "SELECT age FROM users WHERE id = 1"));
        Assert.Equal(3, TestToolHost.Scalar(file, "SELECT COUNT(*) FROM users"));
        var entries = FakeClaude.Log(log);
        var argv = entries.First(e => e.Kind == "argv").Data.EnumerateArray().Select(a => a.GetString()).ToList();
        Assert.Equal("""{"mcpServers":{"karvon":{"type":"sdk","name":"karvon"}}}""", argv[argv.IndexOf("--mcp-config") + 1]);
        // Without shell rules the only hook is the one that keeps the secrets away.
        var only = Assert.Single(Initialize(entries).GetProperty("hooks").GetProperty("PreToolUse").EnumerateArray());
        Assert.Equal(ClaudeSession.SecretsHook, only.GetProperty("hookCallbackIds")[0].GetString());
        var mcp = entries.Where(e => e.Kind == "mcp").Select(e => e.Data).ToList();
        Assert.Equal("karvon", mcp[0].GetProperty("response").GetProperty("result").GetProperty("serverInfo").GetProperty("name").GetString());
        Assert.Equal(14, mcp[2].GetProperty("response").GetProperty("result").GetProperty("tools").GetArrayLength());
        Assert.Contains("1 row(s) affected", mcp.Last().GetProperty("response").GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString());
        // The SELECT's approval was Karvon's own, without the user: allowed once, no rule remembered.
        var first = entries.First(e => e.Kind == "decision").Data;
        Assert.Equal("allow", first.GetProperty("behavior").GetString());
        Assert.False(first.TryGetProperty("updatedPermissions", out _));
        await vm.DisposeAsync();
        window.Close();
    }

    [AvaloniaFact]
    public async Task Claude_is_sent_to_Karvons_tools_before_the_shell_once()
    {
        var (dir, log) = FakeClaude.Workspace();
        var vm = new ClaudeViewModel(new Karvon.Services.Settings { ClaudeSandbox = false, StrictSandbox = false }, () => dir, () => null, () => [], () => FakeClaude.Executable)
        {
            Tools = KarvonTools.Create([], IdeClaudeTools.ShellRules),
        };
        var window = new Window { Width = 560, Height = 900, Content = new ClaudeView { DataContext = vm } };
        window.Show();
        await WaitUntil(() => vm.Commands.Count > 0, TimeSpan.FromSeconds(10));

        vm.Prompt = "shell first please";
        await vm.SendCommand.ExecuteAsync(null);

        // The build is sent to run_build without a card; the same build again, and ls, ask as any Bash does.
        var again = await WaitFor<PermissionChatItem>(vm, c => c.IsPending);
        Assert.Equal("cd src && dotnet build -c Release", again.Code);
        await vm.AllowCommand.ExecuteAsync(again);
        var ls = await WaitFor<PermissionChatItem>(vm, c => c.IsPending && c != again);
        Assert.Equal("ls -la", ls.Code);
        await vm.AllowCommand.ExecuteAsync(ls);
        await WaitUntil(() => !vm.IsRunning, TimeSpan.FromSeconds(10));
        var build = vm.Items.OfType<ToolChatItem>().First();
        Assert.Contains("mcp__karvon__run_build", build.Result);
        // Nothing failed: the row is neither red nor says it was an error.
        Assert.Equal((ToolState.Redirected, false, "Not run: Karvon has a tool for this"), (build.State, build.IsError, build.Summary));
        Assert.DoesNotContain("hook error", build.Result);
        Dispatcher.UIThread.RunJobs();
        var dots = window.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>().Where(e => e.Classes.Contains("dot")).ToList();
        Assert.True(dots[0].Classes.Contains("redirected"));
        Assert.DoesNotContain(dots, d => d.Classes.Contains("error"));

        var entries = FakeClaude.Log(log);
        var argv = entries.First(e => e.Kind == "argv").Data.EnumerateArray().Select(a => a.GetString()).ToList();
        Assert.Equal(KarvonTools.SystemPrompt, argv[argv.IndexOf("--append-system-prompt") + 1]);
        var hooks = Initialize(entries).GetProperty("hooks").GetProperty("PreToolUse").EnumerateArray().ToList();
        var shell = hooks.Single(h => h.GetProperty("matcher").GetString() == "Bash|PowerShell");
        Assert.Equal(ClaudeSession.ShellHook, shell.GetProperty("hookCallbackIds")[0].GetString());
        // Each command is asked of both hooks (the secrets' first): only the first build is denied, by the shell rules.
        var answers = entries.Where(e => e.Kind == "hook").Select(e => e.Data).ToList();
        Assert.Equal(6, answers.Count);
        var deny = Assert.Single(answers, a => a.TryGetProperty("hookSpecificOutput", out _)).GetProperty("hookSpecificOutput");
        Assert.Equal(("PreToolUse", "deny"), (deny.GetProperty("hookEventName").GetString(), deny.GetProperty("permissionDecision").GetString()));
        Assert.EndsWith("run the same command again: Karvon lets it through then, and the commands of this kind after it too.", deny.GetProperty("permissionDecisionReason").GetString());
        // An edit in the same command did not happen either: said, or it is taken for done.
        Assert.Contains("Nothing of this command ran", deny.GetProperty("permissionDecisionReason").GetString());
        Assert.True(answers.IndexOf(answers.First(a => a.TryGetProperty("hookSpecificOutput", out _))) == 1);
        await vm.DisposeAsync();
        window.Close();
    }

    [Fact]
    public void A_kind_of_command_Claude_ran_again_goes_through_from_then_on()
    {
        var redirects = new ShellRedirects();
        Assert.True(redirects.Redirects("ci cli", "gh run view 1 --log-failed"));
        Assert.True(redirects.Redirects("ci cli", "gh run list"));
        Assert.True(redirects.Redirects("docker", "docker ps"));
        // Claude ran it again: the tools could not do it, so that kind of command goes through from now on.
        Assert.False(redirects.Redirects("ci cli", "gh run view 1 --log-failed"));
        Assert.False(redirects.Redirects("ci cli", "gh run view 2 --log"));
        Assert.False(redirects.Redirects("ci cli", "gh run list"));
        // Another kind is still sent to its tools once.
        Assert.True(redirects.Redirects("dotnet build", "dotnet build"));
        Assert.False(redirects.Redirects("docker", "docker ps"));
    }

    [Fact]
    public void Only_Karvons_redirect_reads_as_one_a_refusal_stays_an_error()
    {
        const string use = "Use mcp__karvon__run_build. If they cannot do this one, run the same command again: Karvon lets it through then, and the "
            + "commands of this kind after it too.";
        Assert.Equal(use, ClaudeSession.RedirectOf("PreToolUse:Bash hook error: " + use));
        Assert.Null(ClaudeSession.RedirectOf("PreToolUse:Bash hook error: Karvon does not let Claude read this key."));
        Assert.Null(ClaudeSession.RedirectOf("Exit code 1"));
    }

    [Fact]
    public void Turned_off_a_session_is_told_nothing_and_sent_nowhere()
    {
        var first = false;
        var tools = KarvonTools.Create([], IdeClaudeTools.ShellRules, () => first);
        Assert.Null(tools.SystemPrompt);
        Assert.Empty(tools.ShellRules);
        Assert.Null(tools.ShellRuleFor("dotnet build"));

        // On again: the sessions started after have both.
        first = true;
        Assert.Equal(KarvonTools.SystemPrompt, tools.SystemPrompt);
        Assert.Equal("dotnet build", tools.ShellRuleFor("dotnet build")?.Name);
    }

    /// <summary>The initialize request Karvon sent the CLI.</summary>
    static JsonElement Initialize(List<(string Kind, JsonElement Data)> entries) => entries
        .Where(e => e.Kind == "in" && e.Data.GetProperty("type").GetString() == "control_request")
        .Select(e => e.Data.GetProperty("request"))
        .First(r => r.GetProperty("subtype").GetString() == "initialize");

    /// <summary>The shell's commands Karvon's built-in modules send to their tools (the ssh one is the Servers tests').</summary>
    static readonly ClaudeToolServer ShellRules = KarvonTools.Create([],
    [
        .. IdeClaudeTools.ShellRules, .. new Karvon.Database.DatabaseModule().ClaudeShellRules(),
        .. new Karvon.Docker.DockerModule().ClaudeShellRules(), .. new Karvon.Jira.JiraModule().ClaudeShellRules(),
    ]);

    [Theory]
    [InlineData("dotnet build", "dotnet build")]
    [InlineData("cd src && dotnet test --filter Unit", "dotnet build")]
    [InlineData("DOTNET_NOLOGO=1 dotnet run --project App", "dotnet build")]
    [InlineData("npm run test", "npm scripts")]
    [InlineData("pnpm build", "npm scripts")]
    [InlineData("PGPASSWORD=x psql -h db -U app -c 'select 1'", "database shells")]
    [InlineData("sudo mysql -e 'show databases'", "database shells")]
    [InlineData("docker ps -a", "docker")]
    [InlineData("docker compose up -d", "docker")]
    [InlineData("curl -s https://jira.example.com/rest/api/2/issue/ABC-1", "jira api")]
    [InlineData("acli jira workitem view ABC-1", "jira cli")]
    [InlineData("for i in 1 2 3; do dotnet test --no-build --filter Unit; done", "dotnet build")]
    [InlineData("if true; then npm test; fi", "npm scripts")]
    [InlineData("sleep 5; docker ps", "docker")]
    // A loop that sleeps is waiting for something, which no tool does.
    [InlineData("while true; do docker ps; sleep 5; done", null)]
    [InlineData("for i in $(seq 1 36); do out=$(docker ps 2>&1); if [ -n \"$out\" ]; then exit 0; fi; sleep 5; done", null)]
    [InlineData("dotnet --version", null)]
    [InlineData("dotnet add package Foo", "package install")]
    [InlineData("echo dotnet build", null)]
    [InlineData("npm install", "package install")]
    [InlineData("docker build -t app .", null)]
    [InlineData("mongod --dbpath data", null)]
    [InlineData("curl -s https://example.com/api/2/items", null)]
    [InlineData("git status", null)]
    public void Shell_rules_name_the_commands_Karvons_tools_do(string command, string? rule) =>
        Assert.Equal(rule, ShellRules.ShellRuleFor(command)?.Name);

    [Theory]
    // PowerShell, Claude Code's shell on Windows: its commands go to Karvon's tools as Bash's do.
    [InlineData("dotnet build", "dotnet build")]
    [InlineData("dotnet.exe test --no-build", "dotnet build")]
    [InlineData(@"& 'C:\Program Files\dotnet\dotnet.exe' build -c Release", "dotnet build")]
    [InlineData("Set-Location src; dotnet build", "dotnet build")]
    [InlineData("if ($ok) { npm test }", "npm scripts")]
    [InlineData("$out = (dotnet build 2>&1)", "dotnet build")]
    [InlineData("git push origin main", "git")]
    [InlineData("npm install lodash", "package install")]
    // A loop that waits, a command elsewhere, a word in a string: the shell's.
    [InlineData("while ($true) { docker ps; Start-Sleep 5 }", null)]
    [InlineData(@"Set-Location ..\..\other; dotnet build", null)]
    [InlineData("Write-Output 'dotnet build'", null)]
    [InlineData("dotnet --version", null)]
    public void PowerShells_commands_go_to_Karvons_tools_as_Bashs_do(string command, string? rule) =>
        Assert.Equal(rule, ShellRules.ShellRuleFor(command, Path.Combine(Path.GetTempPath(), "app", "ws"), powerShell: true)?.Name);

    [Theory]
    // The workspace's build, tests and run go to Karvon's tools, also from a folder in it or with output elsewhere...
    [InlineData("dotnet build /work/app/App.sln 2>&1 | tail -5", "dotnet build")]
    [InlineData("cd src && dotnet test", "dotnet build")]
    [InlineData("cd /work/app/src && dotnet build ../App.csproj", "dotnet build")]
    [InlineData("cd /tmp && ls; cd /work/app && dotnet build", "dotnet build")]
    [InlineData("dotnet build -o /tmp/out", "dotnet build")]
    [InlineData("dotnet test --results-directory=/tmp/results", "dotnet build")]
    [InlineData("dotnet build > /tmp/build.log 2>&1", "dotnet build")]
    [InlineData("npm run build", "npm scripts")]
    // ...but a project in another folder is the shell's: Karvon's tools build only the workspace.
    [InlineData("mkdir -p /tmp/probe && cd /tmp/probe && dotnet new console && dotnet build", null)]
    [InlineData("dotnet build /tmp/probe/Probe.csproj 2>&1 | tail -5", null)]
    [InlineData("dotnet run --project ~/other/App", null)]
    [InlineData("dotnet build \"../other app/Other.sln\"", null)]
    [InlineData("npm --prefix /tmp/site run build", null)]
    [InlineData("(cd /tmp/site && npm test)", null)]
    // The same end of two here-documents: what is between them is not their text.
    [InlineData("cd /tmp/probe && cat > Program.cs <<'E'\nvar s = $\"{a}: {b}\";\nE\ndotnet build -c Release -o out 2>&1 | grep -c error\npython3 - <<'E'\nprint(\"bo'yicha (18)\")\nE", null)]
    [InlineData("cat > Program.cs <<'E'\nvar s = 1;\nE\ndotnet build -c Release\npython3 - <<'E'\nprint(1)\nE", "dotnet build")]
    // A script's text is no command of the shell, a shell's is.
    [InlineData("python3 - <<'E'\ntext = \"\"\"\ndotnet build App.csproj\n\"\"\"\nE", null)]
    [InlineData("bash -s <<'E'\ndotnet build App.csproj\nE", "dotnet build")]
    // Other rules are not about the workspace.
    [InlineData("cd /tmp && docker ps", "docker")]
    public void Shell_rules_for_the_workspace_leave_other_folders_to_the_shell(string command, string? rule) =>
        Assert.Equal(rule, ShellRules.ShellRuleFor(command, "/work/app")?.Name);

    [Fact]
    public void Repeated_test_runs_tell_a_flaky_failure_from_one_that_always_fails()
    {
        var text = TestReport.Repeated([
            new(8, 2, 0, new Dictionary<string, string> { ["T.Flaky"] = "Timed out", ["T.Broken"] = "Expected 1" }),
            new(9, 1, 0, new Dictionary<string, string> { ["T.Broken"] = "Expected 1" }),
            new(9, 1, 0, new Dictionary<string, string> { ["T.Broken"] = "Expected 1" }),
        ]);
        Assert.Equal("Ran 3 times:\nrun 1: 8 passed, 2 failed, 0 skipped\nrun 2: 9 passed, 1 failed, 0 skipped\nrun 3: 9 passed, 1 failed, 0 skipped\n"
            + "Flaky, failed in 1 of 3 runs: T.Flaky: Timed out\nFailed in every run: T.Broken: Expected 1", text);
        Assert.EndsWith("No test failed in any run.", TestReport.Repeated([new(3, 0, 0, new Dictionary<string, string>()), new(3, 0, 0, new Dictionary<string, string>())]));
    }

    static async Task<T> WaitFor<T>(ClaudeViewModel vm, Func<T, bool> match) where T : ChatItem
    {
        T? found = null;
        await WaitUntil(() => (found = vm.Items.OfType<T>().FirstOrDefault(match)) is not null, TimeSpan.FromSeconds(10));
        return found!;
    }

    [Fact]
    public async Task Db_export_writes_every_row_to_a_file_and_tells_claude_only_where()
    {
        var file = TestToolHost.NewDatabase();
        using (var connection = new SqliteConnection($"Data Source={file};Pooling=False"))
        {
            connection.Open();
            using var insert = connection.CreateCommand();
            insert.CommandText = "WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 1500) "
                + "INSERT INTO users (email, age) SELECT 'u' || i || '@x.io', 20 FROM n";
            insert.ExecuteNonQuery();
        }
        var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "karvon-export-" + Guid.NewGuid().ToString("N"))).FullName;
        var (docker, _, _) = FakeDocker.Create();
        var host = new TestToolHost(dir, new DockerEngine(docker), new ServerProfile { Name = "shop", Provider = DatabaseProvider.Sqlite, FilePath = file });
        var server = host.Tools();

        // A new file is written at once: every row (more than db_query gives), in the solution's folder.
        Assert.Equal(ToolAccess.Run, Plan(server, "db_export", new { connection = "shop", sql = "SELECT id, email FROM users", path = "out/users.xlsx" }).Access);
        var xlsx = Path.Combine(dir, "out", "users.xlsx");
        var text = Text(await Call(server, "db_export", new { connection = "shop", sql = "SELECT id, email FROM users ORDER BY id", path = "out/users.xlsx" }));
        Assert.StartsWith($"Exported 1503 row(s) of 2 column(s) (id, email) to {xlsx} (", text);
        Assert.DoesNotContain("a@x.io", text);
        using (var zip = System.IO.Compression.ZipFile.OpenRead(xlsx))
        {
            using var sheet = new StreamReader(zip.GetEntry("xl/worksheets/sheet1.xml")!.Open());
            Assert.Equal(1504, System.Text.RegularExpressions.Regex.Count(sheet.ReadToEnd(), "<row "));
        }
        // Its format from the path; one that exists is replaced only when the user says so.
        Text(await Call(server, "db_export", new { connection = "shop", sql = "SELECT id, email FROM users ORDER BY id", path = "out/users.csv" }));
        var lines = File.ReadAllLines(Path.Combine(dir, "out", "users.csv"));
        Assert.Equal(1504, lines.Length);
        Assert.Equal("id,email", lines[0]);
        var replace = Plan(server, "db_export", new { connection = "shop", sql = "SELECT 1", path = "out/users.csv" });
        Assert.Equal((ToolAccess.Write, "Allow Claude to replace users.csv with the rows of shop?"), (replace.Access, replace.Question));
        // A change is no export: refused before anyone is asked.
        var change = server.Decide(ClaudeToolServer.Prefix + "db_export", JsonSerializer.SerializeToElement(new { connection = "shop", sql = "DELETE FROM users" }))!;
        Assert.Equal(ToolRule.Deny, change.Rule);
        Assert.StartsWith("db_export writes what a query reads", change.Refusal);
        Assert.Equal(1503, TestToolHost.Scalar(file, "SELECT COUNT(*) FROM users"));
    }

    [Fact]
    public async Task A_connection_string_of_the_solution_becomes_a_data_source_without_claude_seeing_its_password()
    {
        var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "karvon-appsettings-" + Guid.NewGuid().ToString("N"))).FullName;
        var api = Directory.CreateDirectory(Path.Combine(dir, "src", "Api")).FullName;
        var db = TestToolHost.NewDatabase();
        File.WriteAllText(Path.Combine(api, "appsettings.Development.json"), $$"""
            {
              // The developer's own
              "ConnectionStrings": {
                "Default": "Host=db.internal;Port=5433;Database=shop;Username=app;Password=pa55-word-xyz",
                "Local": "Data Source={{db}}",
              },
            }
            """);
        var (docker, _, _) = FakeDocker.Create();
        var host = new TestToolHost(dir, new DockerEngine(docker));
        var server = host.Tools();
        var settings = Path.Combine("src", "Api", "appsettings.Development.json");

        // Named as not added yet, without their passwords.
        var list = Text(await Call(server, "db_connections", new { }));
        Assert.Contains($"Default in {settings}, Local in {settings}", list);
        Assert.DoesNotContain("pa55", list);
        // The card says what is added, never the password; the user approves it.
        var plan = Plan(server, "db_add_connection", new { file = settings, name = "Default" });
        Assert.Equal((ToolAccess.Write, "PostgreSql, shop on db.internal:5433 as app"), (plan.Access, plan.Code));
        var added = Text(await Call(server, "db_add_connection", new { file = settings, name = "Default" }));
        Assert.StartsWith("Added the data source Default (PostgreSql, shop on db.internal:5433); its password is Karvon's.", added);
        Assert.DoesNotContain("pa55", added);
        var profile = host.DataSources().Single(s => s.Name == "Default");
        Assert.Equal(("db.internal", 5433, "shop", "app", "pa55-word-xyz", true), (profile.Host, profile.Port, profile.MaintenanceDatabase, profile.Username, profile.Password, profile.SavePassword));

        // A SQLite one is queried at once; neither is named as not added any more.
        Text(await Call(server, "db_add_connection", new { file = settings, name = "Local" }));
        Assert.Contains("a@x.io", Text(await Call(server, "db_query", new { connection = "Local", sql = "SELECT email FROM users" })));
        Assert.DoesNotContain("Not added yet", Text(await Call(server, "db_connections", new { })));
        // Only the solution's appsettings*.json are read.
        var elsewhere = await Call(server, "db_add_connection", new { file = "/etc/hosts", name = "x" });
        Assert.True(IsError(elsewhere));
        Assert.Equal("Only an appsettings*.json of the open solution is read for a connection.", Text(elsewhere));
    }

    [Fact]
    public async Task Database_tools_describe_query_and_refuse_changes_to_read_only_sources()
    {
        var file = TestToolHost.NewDatabase();
        var (docker, _, _) = FakeDocker.Create();
        var host = new TestToolHost(null, new DockerEngine(docker),
            new ServerProfile { Name = "shop", Provider = DatabaseProvider.Sqlite, FilePath = file, Comment = "Server=x;Password=hunter2" },
            new ServerProfile { Name = "reports", Provider = DatabaseProvider.Sqlite, FilePath = file, ReadOnly = true });
        var server = host.Tools();

        var connections = Text(await Call(server, "db_connections", new { }));
        Assert.Contains("shop: Sqlite, " + file + ", writable", connections);
        Assert.Contains("reports: Sqlite, " + file + ", read-only", connections);
        Assert.DoesNotContain("hunter2", connections);

        Assert.Contains("CREATE TABLE", Text(await Call(server, "db_schema", new { connection = "shop", table = "users" })));
        // Rows, which others wrote, reach Claude as data.
        var marked = OutsideText.Read(Text(await Call(server, "db_query", new { connection = "shop", sql = "SELECT id, email FROM users ORDER BY id", maxRows = 2 })));
        Assert.Equal("the rows of shop", marked?.Source);
        var rows = marked!.Value.Text;
        Assert.StartsWith("2+ row(s)", rows);
        Assert.Contains("id | email", rows);
        Assert.Contains("1 | a@x.io", rows);
        var missing = await Call(server, "db_query", new { connection = "nope", sql = "SELECT 1" });
        Assert.True(IsError(missing));
        Assert.Contains("Data sources: shop, reports", Text(missing));

        // What a statement may do decides whether it asks: every statement of the script counts.
        Assert.Equal(ToolAccess.Read, Plan(server, "db_query", new { connection = "shop", sql = "SELECT 1" }).Access);
        Assert.Equal(ToolAccess.Write, Plan(server, "db_query", new { connection = "shop", sql = "UPDATE users SET age = 1 WHERE id = 2" }).Access);
        Assert.Equal(ToolAccess.Destructive, Plan(server, "db_query", new { connection = "shop", sql = "SELECT 1; DROP TABLE users" }).Access);
        Assert.Equal(ToolAccess.Read, Plan(server, "db_explain", new { connection = "shop", sql = "DELETE FROM users" }).Access);
        Assert.Equal(ToolAccess.Destructive, Plan(server, "db_explain", new { connection = "shop", sql = "DELETE FROM users", analyze = true }).Access);
        Assert.Equal(ToolAccess.Read, Plan(server, "container_logs", new { name = "db" }).Access);
        Assert.Equal(ToolAccess.Destructive, Plan(server, "container_remove", new { name = "db" }).Access);
        Assert.Null(server.Plan("Bash", JsonSerializer.SerializeToElement(new { command = "ls" })));

        // A read-only source refuses a change before it runs, and before anyone is asked about it.
        var change = JsonSerializer.SerializeToElement(new { connection = "reports", sql = "UPDATE users SET age = 0" });
        Assert.Equal(ToolRule.Deny, server.Decide(ClaudeToolServer.Prefix + "db_query", change)!.Rule);
        Assert.Equal(ToolRule.Allow, server.Decide(ClaudeToolServer.Prefix + "db_query", JsonSerializer.SerializeToElement(new { connection = "reports", sql = "SELECT 1" }))!.Rule);
        var refused = await Call(server, "db_query", new { connection = "reports", sql = "UPDATE users SET age = 0" });
        Assert.True(IsError(refused));
        Assert.Contains("read-only", Text(refused));
        Assert.Equal(0, TestToolHost.Scalar(file, "SELECT COUNT(*) FROM users WHERE age = 0"));
        Assert.Contains("Plan (", Text(await Call(server, "db_explain", new { connection = "shop", sql = "SELECT * FROM users WHERE email = 'a@x.io'" })));
    }

    [Fact]
    public async Task Docker_tools_see_the_solutions_containers_with_secrets_hidden()
    {
        var solution = Path.Combine(Path.GetTempPath(), "karvon-tools-solution-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(solution);
        File.WriteAllText(Path.Combine(solution, "compose.yaml"),
            "services:\n  web:\n    image: nginx\n    environment:\n      API: http://localhost:8080\n  api:\n    image: shop-api\n    ports: ['5000:8080']\n");
        var sample = FakeDocker.Sample(solution);
        sample["containers"]![2]!["logs"]!.AsArray().Add("connecting to postgres://shop:not-a-secret@db:5432/shop");
        var (docker, state, _) = FakeDocker.Create(sample);
        var host = new TestToolHost(solution, new DockerEngine(docker));
        var server = host.Tools();

        // The solution's compose project only: the cache and the others are another project's.
        var list = Text(await Call(server, "container_list", new { }));
        Assert.Equal(["shop-web-1", "shop-api-1", "shop-db-1"], list.Split("\n\n")[0].Split('\n').Select(l => l[..l.IndexOf(' ')]));
        Assert.Contains("shop-db-1 (service db): running", list);
        Assert.Contains("ports 5432:5432", list);
        Assert.EndsWith("Problems of the compose file:\n- web: API uses localhost, which inside a container is web itself. Use the service name: api.", list);
        var other = await Call(server, "container_logs", new { name = "cache" });
        Assert.True(IsError(other));
        host.AllContainers = true;
        Assert.Contains("cache", Text(await Call(server, "container_list", new { })));
        host.AllContainers = false;

        // By compose service name; passwords in logs and variables hidden.
        var marked = OutsideText.Read(Text(await Call(server, "container_logs", new { name = "db", tail = 50 })));
        Assert.Equal("the logs of shop-db-1", marked?.Source);
        var logs = marked!.Value.Text;
        Assert.StartsWith("Logs of shop-db-1", logs);
        Assert.Contains("postgres://shop:***@db:5432/shop", logs);
        Assert.DoesNotContain("not-a-secret", logs);
        var inspect = JsonNode.Parse(Text(await Call(server, "container_inspect", new { name = "shop-db-1" })))!;
        Assert.Equal("db", inspect["service"]!.GetValue<string>());
        Assert.Contains("POSTGRES_PASSWORD=***", inspect["environment"]!.AsArray().Select(e => e!.GetValue<string>()));
        Assert.Contains("POSTGRES_USER=shop", inspect["environment"]!.AsArray().Select(e => e!.GetValue<string>()));
        var web = JsonNode.Parse(Text(await Call(server, "container_inspect", new { name = "web" })))!;
        Assert.StartsWith("web: API uses localhost", web["compose"]!["problems"]![0]!.GetValue<string>());

        // Changes: a restart, compose up in the solution's folder, a removal.
        Assert.StartsWith("shop-api-1:", Text(await Call(server, "container_restart", new { name = "api" })));
        Assert.False(IsError(await Call(server, "compose_up", new { service = "web" })));
        Assert.Equal("Removed shop-web-1.", Text(await Call(server, "container_remove", new { name = "web" })));
        var calls = FakeDocker.Read(state)["calls"]!.AsArray().Select(c => c!.ToJsonString()).ToList();
        Assert.Contains(calls, c => c == $"""["restart","{new string('b', 64)}"]""");
        Assert.Contains(calls, c => c.StartsWith("""["compose","up","-d","web"]""", StringComparison.Ordinal));
        Assert.Contains(calls, c => c == $"""["rm","-f","{new string('a', 64)}"]""");

        // A clean container of an image, its command run to its end with the project mounted; a command in a running one.
        var run = Plan(server, "container_run", new { image = "alpine:3.20", command = "make test", mounts = new[] { ".:/src" }, workdir = "/src", network = "host" });
        Assert.Equal((ToolAccess.Write, "Allow Claude to run a container of alpine:3.20?"), (run.Access, run.Question));
        Assert.StartsWith("docker run --rm --network host -w /src -v ", run.Code);
        var ran = Text(await Call(server, "container_run", new { image = "alpine:3.20", command = "make test", mounts = new[] { ".:/src" }, workdir = "/src" }));
        Assert.StartsWith("ran alpine:3.20: sh -c make test\nmounted ", ran);
        Assert.EndsWith(" at /src\nExit code 0", ran);
        Assert.Equal("ran in shop-api-1: dotnet --info\nExit code 0", Text(await Call(server, "container_exec", new { name = "api", command = "dotnet --info" })));
        Assert.Equal(ToolAccess.Write, Plan(server, "container_exec", new { name = "api", command = "ls" }).Access);
        // The home folder, a place with secrets, the engine's socket: not mounted.
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var mount in new[] { home + ":/h", Path.Combine(home, ".ssh") + ":/k:ro", "/var/run/docker.sock:/var/run/docker.sock" })
            Assert.Contains("is not mounted", Text(await Call(server, "container_run", new { image = "alpine:3.20", command = "ls", mounts = new[] { mount } })));
    }
}
