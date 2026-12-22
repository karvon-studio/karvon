using System.Diagnostics;
using System.Text.Json;
using Karvon.Claude;
using Karvon.Claude.Tools;

namespace Karvon.Tests;

/// <summary>git and packages through Karvon's tools: what Karvon's sandbox keeps from the agents' shell, done with the user's own access.</summary>
public class GitPackageToolsTests
{
    static JsonElement Input(object value) => JsonSerializer.SerializeToElement(value);

    static string Git(string folder, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var arg in args)
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, output);
        return output.Trim();
    }

    [Fact]
    public async Task Git_is_read_at_once_and_committed_branched_and_pushed_when_the_user_says_so()
    {
        var ct = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("karvon-git-").FullName;
        var remote = Path.Combine(root, "remote.git");
        var work = Path.Combine(root, "work");
        Directory.CreateDirectory(work);
        Git(root, "init", "--bare", "--initial-branch=main", remote);
        Git(work, "init", "--initial-branch=main");
        Git(work, "config", "user.name", "Dev");
        Git(work, "config", "user.email", "dev@example.test");
        Git(work, "config", "commit.gpgsign", "false");
        Git(work, "remote", "add", "origin", remote);
        File.WriteAllText(Path.Combine(work, "a.txt"), "one\n");
        var tools = GitClaudeTools.Create(() => work).ToDictionary(t => t.Name);
        async Task<ClaudeToolOutput> Call(string tool, object input) => await tools[tool].CallAsync(Input(input), ct);

        Assert.Equal(["git_branch", "git_commit", "git_diff", "git_fetch", "git_log", "git_merge", "git_pull", "git_push", "git_show", "git_status"], tools.Keys.Order());
        Assert.Equal(ToolAccess.Read, tools["git_status"].Plan(Input(new { })).Access);
        Assert.Equal(ToolAccess.Read, tools["git_diff"].Plan(Input(new { })).Access);
        Assert.Equal(ToolAccess.Read, tools["git_log"].Plan(Input(new { })).Access);
        Assert.Equal(ToolAccess.Run, tools["git_fetch"].Plan(Input(new { })).Access);
        foreach (var asks in new[] { "git_commit", "git_branch", "git_pull", "git_push" })
            Assert.Equal(ToolAccess.Write, tools[asks].Plan(Input(new { message = "m", action = "create", name = "x" })).Access);

        Assert.Equal("Branch main (no remote branch yet)\nU a.txt", (await Call("git_status", new { })).Text);
        Assert.Equal("Nothing is staged: give the files to commit, or all: true.", (await Call("git_commit", new { message = "First" })).Text);
        var commit = tools["git_commit"].Plan(Input(new { message = "First\n\nThe file.", files = new[] { "a.txt" } }));
        Assert.Equal(("Commit", "First", "Make this commit?"), (commit.Title, commit.Subject, commit.Question));
        Assert.Equal("First\n\nThe file.\n\na.txt", commit.Code);
        Assert.StartsWith("Committed.", (await Call("git_commit", new { message = "First\n\nThe file.", files = new[] { "a.txt" } })).Text);
        Assert.EndsWith("Dev: First", (await Call("git_log", new { })).Text);

        File.AppendAllText(Path.Combine(work, "a.txt"), "two\n");
        Assert.Contains("+two", (await Call("git_diff", new { })).Text);
        Assert.Equal("No changes.", (await Call("git_diff", new { staged = true })).Text);
        Assert.StartsWith("Committed.", (await Call("git_commit", new { message = "Second", all = true })).Text);

        // A branch of its own, pushed (its remote branch made), then fetched and pulled again.
        Assert.StartsWith("On the new branch feature.", (await Call("git_branch", new { action = "create", name = "feature" })).Text);
        var pushed = await Call("git_push", new { });
        Assert.False(pushed.IsError, pushed.Text);
        Assert.StartsWith("Pushed feature.", pushed.Text);
        Assert.Equal("Branch feature → origin/feature (ahead 0, behind 0)\nNo changes.", (await Call("git_status", new { })).Text);
        Assert.False((await Call("git_fetch", new { })).IsError);
        Assert.StartsWith("Pulled.", (await Call("git_pull", new { })).Text);
        Assert.Equal("Second", Git(remote, "log", "-1", "--format=%s", "feature"));

        // The shell's git that writes or reaches a remote is sent to them.
        Assert.Contains(IdeClaudeTools.ShellRules, r => r.Name == "git" && r.Matches("git push origin feature") && r.Matches("cd x && git commit -m y")
            && r.Matches("git merge --no-edit nbk") && !r.Matches("git status"));
    }

    [Fact]
    public async Task A_folder_of_several_repositories_names_the_one_to_work_on()
    {
        var ct = TestContext.Current.CancellationToken;
        var folder = Directory.CreateTempSubdirectory("karvon-repos-").FullName;
        foreach (var name in new[] { "os", "store" })
        {
            var repo = Directory.CreateDirectory(Path.Combine(folder, name)).FullName;
            Git(repo, "init", "--initial-branch=main");
            Git(repo, "config", "user.name", "Dev");
            Git(repo, "config", "user.email", "dev@example.test");
            Git(repo, "config", "commit.gpgsign", "false");
            File.WriteAllText(Path.Combine(repo, name + ".txt"), name + "\n");
        }
        var tools = GitClaudeTools.Create(() => folder).ToDictionary(t => t.Name);
        async Task<ClaudeToolOutput> Call(string tool, object input) => await tools[tool].CallAsync(Input(input), ct);

        // Each tool takes repo; without it, the folder's repositories are said.
        Assert.All(tools.Values, t => Assert.True(t.InputSchema["properties"]!.AsObject().ContainsKey("repo"), t.Name));
        var none = await Call("git_status", new { });
        Assert.True(none.IsError);
        Assert.Equal("The folder open in Karvon holds several repositories: give the one to work on as repo (os, store).", none.Text);
        Assert.Equal("Branch main (no remote branch yet)\nU store.txt", (await Call("git_status", new { repo = "store" })).Text);
        Assert.Equal("Branch main (no remote branch yet)\nU os.txt", (await Call("git_status", new { repo = Path.Combine(folder, "os") })).Text);

        // A commit in one, its card saying which.
        var plan = tools["git_commit"].Plan(Input(new { repo = "os", message = "First", all = true }));
        Assert.Equal(("os: First", "Make this commit?"), (plan.Subject, plan.Question));
        Assert.StartsWith("Committed.", (await Call("git_commit", new { repo = "os", message = "First", all = true })).Text);
        Assert.EndsWith("Dev: First", (await Call("git_log", new { repo = "os" })).Text);
        Assert.Equal("Branch main (no remote branch yet)\nU store.txt", (await Call("git_status", new { repo = "store" })).Text);

        // Nothing outside the folder, nor a folder that is no repository.
        Assert.StartsWith("../ is not in the folder open in Karvon", (await Call("git_status", new { repo = "../" })).Text);
        Directory.CreateDirectory(Path.Combine(folder, "notes"));
        Assert.Equal("notes is not in a git repository.", (await Call("git_log", new { repo = "notes" })).Text);
    }

    [Fact]
    public async Task Branches_ranges_a_commit_and_a_merge_are_done_without_the_shell()
    {
        var ct = TestContext.Current.CancellationToken;
        var work = Directory.CreateTempSubdirectory("karvon-git-").FullName;
        Git(work, "init", "--initial-branch=dev");
        Git(work, "config", "user.name", "Dev");
        Git(work, "config", "user.email", "dev@example.test");
        Git(work, "config", "commit.gpgsign", "false");
        File.WriteAllText(Path.Combine(work, "a.txt"), "one\n");
        Git(work, "add", "a.txt");
        Git(work, "commit", "-m", "First");
        Git(work, "switch", "-c", "nbk");
        File.WriteAllText(Path.Combine(work, "a.txt"), "one\ntwo\n");
        Git(work, "commit", "-am", "Second on nbk");
        var second = Git(work, "rev-parse", "--short", "HEAD");
        Git(work, "switch", "dev");
        var tools = GitClaudeTools.Create(() => work).ToDictionary(t => t.Name);
        async Task<ClaudeToolOutput> Call(string tool, object input) => await tools[tool].CallAsync(Input(input), ct);

        // What nbk has that dev has not, and the diff between them, read at once.
        Assert.Equal(ToolAccess.Read, tools["git_log"].Plan(Input(new { revision = "dev..nbk" })).Access);
        var range = await Call("git_log", new { revision = "dev..nbk" });
        Assert.EndsWith("Dev: Second on nbk", range.Text);
        Assert.DoesNotContain("First", range.Text);
        Assert.Contains("+two", (await Call("git_diff", new { from = "dev", to = "nbk" })).Text);
        Assert.Contains("a.txt | 1 +", (await Call("git_diff", new { from = "dev", to = "nbk", stat = true })).Text);
        Assert.Equal("Give from too: to is compared with it.", (await Call("git_diff", new { to = "nbk" })).Text);

        // A commit whole, a file as it was, the branches that hold a commit.
        Assert.Contains("Second on nbk", (await Call("git_show", new { revision = "nbk" })).Text);
        Assert.Equal("one\ntwo\n", (await Call("git_show", new { revision = "nbk", path = "a.txt" })).Text);
        Assert.Equal("one\n", (await Call("git_show", new { revision = "dev", path = "a.txt" })).Text);
        Assert.True((await Call("git_show", new { revision = "dev", path = "../outside.txt" })).IsError);
        Assert.Equal(ToolAccess.Read, tools["git_branch"].Plan(Input(new { action = "list" })).Access);
        Assert.Contains("* dev", (await Call("git_branch", new { action = "list" })).Text);
        Assert.Equal("nbk", (await Call("git_branch", new { action = "list", contains = second })).Text.Trim());

        // Nothing that would read as an option reaches git.
        foreach (var (tool, input) in new (string, object)[] { ("git_log", new { revision = "--output=/tmp/x" }), ("git_diff", new { from = "-p" }),
            ("git_show", new { revision = "--format=%H" }), ("git_branch", new { action = "list", contains = "--merged" }), ("git_merge", new { branch = "--abort" }) })
            Assert.True((await Call(tool, input)).IsError, tool);

        // A merge, asked first.
        var plan = tools["git_merge"].Plan(Input(new { branch = "nbk" }));
        Assert.Equal((ToolAccess.Write, "Merge", "Merge nbk into the current branch?"), (plan.Access, plan.Title, plan.Question));
        var merged = await Call("git_merge", new { branch = "nbk" });
        Assert.False(merged.IsError, merged.Text);
        Assert.StartsWith("Merged nbk into dev.", merged.Text);
        Assert.Equal("one\ntwo\n", File.ReadAllText(Path.Combine(work, "a.txt")));

        // One in conflict says which files, and is given up with abort.
        Git(work, "switch", "-c", "other", "HEAD~1");
        File.WriteAllText(Path.Combine(work, "a.txt"), "one\nthree\n");
        Git(work, "commit", "-am", "Third on other");
        Git(work, "switch", "dev");
        var conflict = await Call("git_merge", new { branch = "other" });
        Assert.True(conflict.IsError);
        Assert.Contains("1 conflict(s): a.txt", conflict.Text);
        Assert.Equal(ToolAccess.Write, tools["git_merge"].Plan(Input(new { abort = true })).Access);
        Assert.StartsWith("The merge was given up.", (await Call("git_merge", new { abort = true })).Text);
        Assert.Equal("one\ntwo\n", File.ReadAllText(Path.Combine(work, "a.txt")));
        Assert.Equal("No merge is in progress.", (await Call("git_merge", new { abort = true })).Text);
    }

    [Fact]
    public async Task Packages_are_added_and_restored_by_the_projects_own_manager_without_install_scripts()
    {
        var ct = TestContext.Current.CancellationToken;
        string Folder(params (string Name, string Text)[] files)
        {
            var folder = Directory.CreateTempSubdirectory("karvon-packages-").FullName;
            foreach (var (name, text) in files)
                File.WriteAllText(Path.Combine(folder, name), text);
            return folder;
        }

        Assert.Equal("nuget", PackageClaudeTools.Detect(Folder(("App.csproj", "<Project />"))));
        Assert.Equal("npm", PackageClaudeTools.Detect(Folder(("package.json", "{}"))));
        Assert.Equal("pip", PackageClaudeTools.Detect(Folder(("requirements.txt", ""))));
        Assert.Equal("cargo", PackageClaudeTools.Detect(Folder(("Cargo.toml", ""))));
        Assert.Equal("go", PackageClaudeTools.Detect(Folder(("go.mod", "module x"))));
        Assert.Null(PackageClaudeTools.Detect(Folder()));

        var dotnet = Folder(("App.csproj", "<Project />"));
        Assert.Equal(("dotnet", "add App.csproj package Newtonsoft.Json --version 13.0.3"),
            Line(PackageClaudeTools.Command("nuget", dotnet, "Newtonsoft.Json", "13.0.3", "App.csproj")));
        Assert.Equal(("dotnet", "restore"), Line(PackageClaudeTools.Command("nuget", dotnet, null, null, null)));
        Assert.Equal(("pnpm", "add zod@3 --ignore-scripts"), Line(PackageClaudeTools.Command("npm", Folder(("package.json", "{}"), ("pnpm-lock.yaml", "")), "zod", "3", null)));
        Assert.Equal(("npm", "ci --ignore-scripts"), Line(PackageClaudeTools.Command("npm", Folder(("package.json", "{}"), ("package-lock.json", "{}")), null, null, null)));
        Assert.Equal(("npm", "install left-pad --ignore-scripts"), Line(PackageClaudeTools.Command("npm", Folder(("package.json", "{}")), "left-pad", null, null)));
        Assert.Equal(("cargo", "add serde@1"), Line(PackageClaudeTools.Command("cargo", Folder(("Cargo.toml", "")), "serde", "1", null)));
        Assert.Equal(("go", "get golang.org/x/text@v0.20.0"), Line(PackageClaudeTools.Command("go", Folder(("go.mod", "module x")), "golang.org/x/text", "v0.20.0", null)));
        Assert.Equal("The project has no virtual environment (.venv) yet.", PackageClaudeTools.Command("pip", Folder(("requirements.txt", "")), "rich", null, null).Problem);

        // A package's install scripts do not run, whichever manager it is.
        var said = await PackageClaudeTools.RunAsync("bash", ["-c", "echo $npm_config_ignore_scripts"], dotnet, ct);
        Assert.Equal("bash -c echo $npm_config_ignore_scripts: done.\ntrue", said.Text);

        var tools = PackageClaudeTools.Create(() => dotnet).ToDictionary(t => t.Name);
        var add = tools["package_add"].Plan(Input(new { name = "Newtonsoft.Json", version = "13.0.3" }));
        Assert.Equal((ToolAccess.Write, "Add package", "Newtonsoft.Json 13.0.3"), (add.Access, add.Title, add.Subject));
        Assert.Equal(ToolAccess.Run, tools["package_restore"].Plan(Input(new { })).Access);

        // pip: the project's own environment, made the first time; nothing to install from an empty requirements.txt.
        var python = Folder(("requirements.txt", ""));
        var restored = await PackageClaudeTools.Create(() => python).Single(t => t.Name == "package_restore").CallAsync(Input(new { }), ct);
        Assert.False(restored.IsError, restored.Text);
        Assert.NotNull(PackageClaudeTools.VirtualEnvironmentPython(python));

        // The shell's installs are sent to them.
        Assert.Contains(IdeClaudeTools.ShellRules, r => r.Name == "package install" && r.Matches("npm install lodash") && r.Matches("dotnet add package X")
            && r.Matches("pip install requests") && !r.Matches("npm test"));
    }

    static (string Program, string Arguments) Line((string Program, List<string> Arguments, string? Problem) command)
    {
        Assert.Null(command.Problem);
        return (command.Program, string.Join(' ', command.Arguments));
    }
}
