using System.Text.Json;
using Karvon.Claude;

namespace Karvon.Tests;

/// <summary>On Windows Claude Code runs in WSL2 with a sandbox: its paths across, its sandbox's settings as Linux has them, started by wsl.exe.</summary>
public class ClaudeWslTests
{
    static readonly ClaudeWsl.Target Ubuntu = new("wsl.exe", "Ubuntu", "/home/ada/.local/bin/claude", "/home/ada")
    {
        Exists = path => path is "/home/ada/.dotnet" or "/home/ada/.nuget/packages" or "/home/ada/.gitconfig",
    };

    [Fact]
    public void Paths_go_across_as_wsl_has_them_and_what_came_in_goes_back_as_it_came()
    {
        var paths = new WslPaths(Ubuntu, [@"C:\Users\ada\work", @"C:\Users\ada"]);
        Assert.Equal("/mnt/c/Users/ada/work/a.cs", paths.ToGuest(@"C:\Users\ada\work\a.cs"));
        Assert.Equal("/mnt/d", paths.ToGuest(@"D:\"));
        Assert.Equal("/home/ada/.ssh", paths.ToGuest(@"\\wsl.localhost\Ubuntu\home\ada\.ssh"));
        Assert.Equal("/tmp/x", paths.ToGuest("/tmp/x"));
        Assert.Equal(@"D:\data\x.txt", paths.ToHost("/mnt/d/data/x.txt"));
        Assert.Equal(@"\\wsl.localhost\Ubuntu\home\ada\.ssh\id_ed25519", paths.ToHost("/home/ada/.ssh/id_ed25519"));

        // In: a tool's path as Windows has it (one of the distribution's own as Windows reaches it, so Karvon's checks see it);
        // /mnt paths in a text too, a Windows path in a file's text as it is.
        var line = """{"type":"control_request","request":{"subtype":"can_use_tool","tool_name":"Write","input":{"file_path":"/mnt/c/Users/ada/work/a.cs","content":"// from C:\\Users\\ada\\work\\old.cs and /mnt/c/Users/ada/work/b.cs"}}}""";
        var came = JsonDocument.Parse(paths.In(line)).RootElement.GetProperty("request").GetProperty("input");
        Assert.Equal(@"C:\Users\ada\work\a.cs", came.GetProperty("file_path").GetString());
        Assert.Equal(@"// from C:\Users\ada\work\old.cs and C:\Users\ada\work\b.cs", came.GetProperty("content").GetString());
        var home = JsonDocument.Parse(paths.In("""{"input":{"file_path":"/home/ada/.aws/credentials","pattern":"/api/v1"}}""")).RootElement.GetProperty("input");
        Assert.Equal(@"\\wsl.localhost\Ubuntu\home\ada\.aws\credentials", home.GetProperty("file_path").GetString());
        Assert.Equal("/api/v1", home.GetProperty("pattern").GetString());

        // Out: what came in goes back exactly (the permission's input); what Karvon says has its paths as WSL has them.
        var answer = JsonSerializer.Serialize(new { behavior = "allow", updatedInput = came });
        var back = JsonDocument.Parse(paths.Out(answer)).RootElement.GetProperty("updatedInput");
        Assert.Equal("/mnt/c/Users/ada/work/a.cs", back.GetProperty("file_path").GetString());
        Assert.Equal(@"// from C:\Users\ada\work\old.cs and /mnt/c/Users/ada/work/b.cs", back.GetProperty("content").GetString());
        var said = JsonDocument.Parse(paths.Out(JsonSerializer.Serialize(new { text = @"Build failed: C:\Users\ada\work\a.cs(3,5): error CS1002. D:\other stays." })));
        Assert.Equal("Build failed: /mnt/c/Users/ada/work/a.cs(3,5): error CS1002. D:\\other stays.", said.RootElement.GetProperty("text").GetString());
    }

    [Fact]
    public void Its_sandbox_hides_the_distributions_secrets_and_strict_keeps_it_to_the_project()
    {
        var project = Directory.CreateTempSubdirectory("karvon-wsl-project-").FullName;
        var home = Directory.CreateTempSubdirectory("karvon-wsl-home-").FullName;
        var paths = new WslPaths(Ubuntu, [project]);
        JsonElement Sandbox(string json) => JsonDocument.Parse(json).RootElement.GetProperty("sandbox");
        List<string?> List(JsonElement sandbox, string name) => [.. sandbox.GetProperty("filesystem").GetProperty(name).EnumerateArray().Select(p => p.GetString())];

        var plain = Sandbox(ClaudeSandbox.Settings(Ubuntu, paths, project, null));
        Assert.False(plain.GetProperty("failIfUnavailable").GetBoolean());
        Assert.Contains("/home/ada/.ssh", List(plain, "denyRead"));
        Assert.Contains("/home/ada/.aws/credentials", List(plain, "denyRead"));
        Assert.Contains("/home/ada/.claude/.credentials.json", List(plain, "denyRead"));

        var strict = Sandbox(ClaudeSandbox.Settings(Ubuntu, paths, project, new ProjectSandbox(project, home: home)));
        Assert.True(strict.GetProperty("failIfUnavailable").GetBoolean());
        Assert.Contains("/home/ada", List(strict, "denyRead"));
        Assert.Contains("/mnt", List(strict, "denyRead"));
        var readable = List(strict, "allowRead");
        Assert.Contains(project, readable);
        Assert.Contains("/home/ada/.dotnet", readable);
        Assert.Contains("/home/ada/.nuget/packages", readable);
        Assert.Contains("/home/ada/.claude/shell-snapshots", readable);
        Assert.DoesNotContain("/home/ada/.cargo/bin", readable);
        Assert.Equal([project], List(strict, "allowWrite"));
        Assert.Contains(Path.Combine(project, ".git"), List(strict, "denyWrite"));
    }

    [Fact]
    public async Task Wsl_starts_it_in_the_project_with_the_sandbox_as_linux_has_it_and_without_windows_own_servers()
    {
        // wsl.exe as the tests have it: -d <distro> --cd <folder> --exec bash -lc '...' <claude> <arguments>.
        var tools = Directory.CreateTempSubdirectory("karvon-fake-wsl-").FullName;
        var wsl = Path.Combine(tools, "wsl");
        File.WriteAllText(wsl, """
            #!/bin/sh
            [ "$1" = "-d" ] && [ "$3" = "--cd" ] && [ "$5" = "--exec" ] && [ "$6" = "bash" ] || exit 3
            cd "$4" || exit 4
            shift 8
            exec "$@"
            """.ReplaceLineEndings("\n"));
        File.SetUnixFileMode(wsl, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var (dir, log) = FakeClaude.Workspace();
        var target = Ubuntu with { Wsl = wsl, Claude = FakeClaude.Executable };
        await using (await ClaudeSession.StartAsync(new ClaudeStartOptions("claude.exe", dir, Sandbox: true, McpConfigFile: "/tmp/servers.json", Wsl: target),
            TestContext.Current.CancellationToken))
        {
            var argv = FakeClaude.Log(log).First(e => e.Kind == "argv").Data.EnumerateArray().Select(a => a.GetString()).ToList();
            var settings = JsonDocument.Parse(File.ReadAllText(argv[argv.IndexOf("--settings") + 1]!)).RootElement.GetProperty("sandbox");
            Assert.Contains("/home/ada/.ssh", settings.GetProperty("filesystem").GetProperty("denyRead").EnumerateArray().Select(p => p.GetString()));
            Assert.DoesNotContain("/tmp/servers.json", argv);
        }
    }
}
