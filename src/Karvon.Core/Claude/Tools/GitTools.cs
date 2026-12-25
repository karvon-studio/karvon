using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Karvon.Git;
using static Karvon.Claude.Tools.ToolInput;

namespace Karvon.Claude.Tools;

/// <summary>
/// git for Claude, through Karvon: the status, a diff (of the working tree, or between branches and commits), the history
/// (of a branch or a range), a commit or a file as it was, and the branches read at once; a commit, a branch made or
/// switched to, a merge, a pull and a push asked first. They run as the user's git does (the user's settings, hooks, credential helpers and ssh-agent), outside
/// Karvon's sandbox, which keeps the agents' own shell from the repository's settings and from the user's keys: a push
/// over SSH works from here, never from the sandbox.
/// </summary>
public static class GitClaudeTools
{
    /// <param name="folders">The workspace's other folders (added beside the solution's own), whose repositories repo may name too.</param>
    public static IEnumerable<IClaudeTool> Create(Func<string?> workspace, Func<IReadOnlyList<string>>? folders = null) => Tools(workspace, folders ?? (() => []));

    static IEnumerable<IClaudeTool> Tools(Func<string?> workspace, Func<IReadOnlyList<string>> others) =>
    [
        new GitStatusTool(workspace, others),
        new GitDiffTool(workspace, others),
        new GitLogTool(workspace, others),
        new GitShowTool(workspace, others),
        new GitCommitTool(workspace, others),
        new GitBranchTool(workspace, others),
        new GitMergeTool(workspace, others),
        new GitFetchTool(workspace, others),
        new GitPullTool(workspace, others),
        new GitPushTool(workspace, others),
    ];

    /// <summary>The shell's git that writes or reaches a remote, which these tools do.</summary>
    public static IEnumerable<ClaudeShellRule> ShellRules =>
    [
        ClaudeShellRule.Command("git", @"git\s+(?:-C\s+\S+\s+)?(commit|push|pull|fetch|merge)\b",
            "Karvon does git for you with your own credentials: use mcp__karvon__git_commit, git_merge, git_push, git_pull or git_fetch "
            + "(git_status, git_diff, git_log, git_show and git_branch's list read, branches and ranges too; repo names one of the folder's "
            + "repositories), not the shell: in Karvon's sandbox the shell cannot change .git or reach your keys."),
    ];
}

abstract class GitTool(Func<string?> workspace, Func<IReadOnlyList<string>> others) : IClaudeTool
{
    const int MaxOutput = 60_000;

    public abstract string Name { get; }

    public abstract string Description { get; }

    /// <summary>The tool's own input; every git tool takes repo besides.</summary>
    protected virtual JsonObject ToolSchema => Schema("""{"type":"object","properties":{}}""");

    public JsonObject InputSchema
    {
        get
        {
            var schema = ToolSchema;
            ((JsonObject)schema["properties"]!)["repo"] = new JsonObject
            {
                ["type"] = "string",
                ["description"] = "The repository, when the workspace holds several: its folder, relative to the folder open in Karvon (bek-os, ../other) or a full path, in it or in a folder added to the workspace.",
            };
            return schema;
        }
    }

    protected abstract ClaudeToolPlan ToolPlan(JsonElement input);

    /// <summary>The call's plan, which says the repository when it is named.</summary>
    public ClaudeToolPlan Plan(JsonElement input) => ToolPlan(input) is var plan && Str(input, "repo") is { Length: > 0 } repo
        ? plan with { Subject = plan.Subject is { Length: > 0 } subject ? $"{repo}: {subject}" : repo }
        : plan;

    public string? Refusal(JsonElement input) => workspace() is null ? "No folder is open in Karvon." : null;

    public async Task<ClaudeToolOutput> CallAsync(JsonElement input, CancellationToken cancellationToken)
    {
        if (workspace() is not { } folder)
            return ClaudeToolOutput.Error("No folder is open in Karvon.");
        if (Str(input, "repo") is { Length: > 0 } repo)
        {
            var path = System.IO.Path.GetFullPath(System.IO.Path.IsPathRooted(repo) ? repo : System.IO.Path.Combine(folder, repo));
            if (!others().Prepend(folder).Any(root => Karvon.Services.FilePaths.IsSameOrUnder(path, root)))
                return ClaudeToolOutput.Error($"{repo} is not in the folder open in Karvon ({folder}), nor in one added to the workspace.");
            return await GitRepository.OpenAsync(path) is { } named
                ? await RunAsync(named, input, cancellationToken)
                : ClaudeToolOutput.Error($"{repo} is not in a git repository.");
        }
        if (await GitRepository.OpenAsync(folder) is { } repository)
            return await RunAsync(repository, input, cancellationToken);
        // A folder of several repositories: which one is said with repo (those of the workspace's other folders too).
        var nested = await Task.Run(() => GitRepository.Nested(folder).Concat(others().Where(Directory.Exists)
            .SelectMany(f => Directory.Exists(System.IO.Path.Combine(f, ".git")) || File.Exists(System.IO.Path.Combine(f, ".git")) ? [f, .. GitRepository.Nested(f)] : GitRepository.Nested(f))).ToList(), cancellationToken);
        return ClaudeToolOutput.Error(nested.Count == 0
            ? "The folder open in Karvon is not in a git repository."
            : "The folder open in Karvon holds several repositories: give the one to work on as repo ("
              + string.Join(", ", nested.Select(n => System.IO.Path.GetRelativePath(folder, n).Replace('\\', '/')).Order(StringComparer.OrdinalIgnoreCase)) + ").");
    }

    protected abstract Task<ClaudeToolOutput> RunAsync(GitRepository repository, JsonElement input, CancellationToken cancellationToken);

    /// <summary>What git said, or why it failed.</summary>
    protected static ClaudeToolOutput Said(GitResult result, string done)
    {
        var output = result.Output.Trim();
        if (output.Length > MaxOutput)
            output = output[..MaxOutput] + "\n… (cut)";
        return result.Success
            ? new ClaudeToolOutput(output.Length > 0 ? $"{done}\n{output}" : done)
            : ClaudeToolOutput.Error(output.Length > 0 ? output : $"git failed (exit code {result.ExitCode}).");
    }

    /// <summary>An array of strings in the input (none when it is not there).</summary>
    protected static List<string> Strings(JsonElement input, string name) =>
        input.ValueKind == JsonValueKind.Object && input.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array
            ? [.. value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!).Where(v => v.Length > 0)]
            : [];

    protected static string Cut(string text) => text.Length > MaxOutput ? text[..MaxOutput] + "\n… (cut: narrow it with path)" : text;
}

/// <summary><c>git_status</c>: the branch, its remote and the changed files.</summary>
sealed class GitStatusTool(Func<string?> workspace, Func<IReadOnlyList<string>> folders) : GitTool(workspace, folders)
{
    public override string Name => "git_status";

    public override string Description =>
        "The repository's branch, the remote branch it follows (ahead and behind), and each changed file: its status letter (M modified, "
        + "A added, D deleted, R renamed, U untracked, C conflicted) and whether it is staged.";

    protected override ClaudeToolPlan ToolPlan(JsonElement input) => new(ToolAccess.Read, "Git status", null, "");

    protected override async Task<ClaudeToolOutput> RunAsync(GitRepository repository, JsonElement input, CancellationToken cancellationToken)
    {
        var status = await repository.StatusAsync();
        var branch = status.Branch;
        var text = new StringBuilder($"Branch {branch.Branch ?? "(detached)"}");
        text.Append(branch.Upstream is { } upstream ? $" → {upstream} (ahead {branch.Ahead}, behind {branch.Behind})" : " (no remote branch yet)").AppendLine();
        if (status.Changes.Count == 0)
            text.AppendLine("No changes.");
        foreach (var change in status.Changes)
            text.Append(change.Letter).Append(' ').Append(change.RelativePath.Replace('\\', '/'))
                .Append(change.OriginalPath is { } from ? $" (from {from})" : "").AppendLine(change.Staged ? " (staged)" : "");
        return new ClaudeToolOutput(text.ToString().TrimEnd());
    }
}

/// <summary><c>git_diff</c>: the changes not staged, or the staged ones, of one path or all.</summary>
sealed class GitDiffTool(Func<string?> workspace, Func<IReadOnlyList<string>> folders) : GitTool(workspace, folders)
{
    public override string Name => "git_diff";

    public override string Description =>
        "The changes as a diff: those not staged yet, or the staged ones (staged: true), or between two branches or commits (from, and "
        + "to: from: dev, to: nbk; without to, from against the working tree); of one file or folder (path) or all. stat: true gives "
        + "only the files changed and how much (git diff --stat), for a large one.";

    protected override JsonObject ToolSchema => Schema("""
        {"type":"object","properties":{
          "staged":{"type":"boolean","description":"The staged changes (what a commit records) instead of those not staged"},
          "from":{"type":"string","description":"A branch, tag or commit to compare from (origin/dev, a hash)"},
          "to":{"type":"string","description":"A branch, tag or commit to compare to; the working tree when not given"},
          "stat":{"type":"boolean","description":"Only the files changed and their counts"},
          "path":{"type":"string","description":"A file or folder, relative to the repository"}}}
        """);

    protected override ClaudeToolPlan ToolPlan(JsonElement input) => new(ToolAccess.Read, "Git diff",
        Str(input, "from") is { Length: > 0 } from ? $"{from}..{Str(input, "to") ?? "(working tree)"}" + (Str(input, "path") is { Length: > 0 } p ? $" {p}" : "") : Str(input, "path"), "");

    protected override async Task<ClaudeToolOutput> RunAsync(GitRepository repository, JsonElement input, CancellationToken cancellationToken)
    {
        var from = Str(input, "from");
        var to = Str(input, "to");
        if (from is { Length: > 0 } && !GitRepository.IsRevision(from) || to is { Length: > 0 } && !GitRepository.IsRevision(to))
            return ClaudeToolOutput.Error("from and to are a branch, tag or commit (not beginning with -, without spaces).");
        if (to is { Length: > 0 } && from is not { Length: > 0 })
            return ClaudeToolOutput.Error("Give from too: to is compared with it.");
        var result = from is { Length: > 0 }
            ? await repository.DiffBetweenAsync(from, to, Str(input, "path"), Bool(input, "stat"))
            : await repository.DiffAsync(Bool(input, "staged"), Str(input, "path"), Bool(input, "stat"));
        if (!result.Success)
            return ClaudeToolOutput.Error(result.Output.Trim());
        return new ClaudeToolOutput(result.Output.Trim() is { Length: > 0 } diff ? Cut(diff) : "No changes.");
    }
}

/// <summary><c>git_log</c>: the latest commits, of one file when given.</summary>
sealed class GitLogTool(Func<string?> workspace, Func<IReadOnlyList<string>> folders) : GitTool(workspace, folders)
{
    public override string Name => "git_log";

    public override string Description =>
        "The latest commits, newest first: hash, date, author, subject. Of the current branch, or of another branch, tag or commit "
        + "(revision: origin/dev), or of a range (revision: origin/dev..nbk, what nbk has that origin/dev has not); of one file when "
        + "path is given.";

    protected override JsonObject ToolSchema => Schema("""
        {"type":"object","properties":{
          "revision":{"type":"string","description":"A branch, tag or commit, or a range A..B; the current branch when not given"},
          "count":{"type":"integer","description":"How many (20 when not given, 100 at most)"},
          "path":{"type":"string","description":"A file, relative to the repository"}}}
        """);

    protected override ClaudeToolPlan ToolPlan(JsonElement input) => new(ToolAccess.Read, "Git log",
        string.Join(" ", new[] { Str(input, "revision"), Str(input, "path") }.Where(s => s is { Length: > 0 })) is { Length: > 0 } subject ? subject : null, "");

    protected override async Task<ClaudeToolOutput> RunAsync(GitRepository repository, JsonElement input, CancellationToken cancellationToken)
    {
        var count = Int(input, "count", 20, 1, 100);
        var path = Str(input, "path") is { Length: > 0 } p ? Path.GetFullPath(p, repository.Root) : null;
        IReadOnlyList<GitCommit> commits;
        if (Str(input, "revision") is { Length: > 0 } revision)
        {
            if (!GitRepository.IsRevision(revision))
                return ClaudeToolOutput.Error("revision is a branch, tag or commit, or a range A..B (not beginning with -, without spaces).");
            var (found, error) = await repository.LogOfAsync(revision, count, path);
            if (error is not null)
                return ClaudeToolOutput.Error(error.Length > 0 ? error : $"git log {revision} failed.");
            commits = found;
        }
        else
            commits = await repository.LogAsync(0, count, allRefs: false, path);
        return new ClaudeToolOutput(commits.Count == 0 ? "No commits."
            : string.Join("\n", commits.Select(c => $"{c.ShortHash} {c.Date:yyyy-MM-dd} {c.Author}: {c.Subject}")));
    }
}

/// <summary><c>git_commit</c>: the given files (or every change) committed with the message; asked first.</summary>
sealed class GitCommitTool(Func<string?> workspace, Func<IReadOnlyList<string>> folders) : GitTool(workspace, folders)
{
    public override string Name => "git_commit";

    public override string Description =>
        "Commits with the message: the given files (staged first), or every change (all: true), or what is staged already. The user "
        + "is asked first. The repository's hooks run, as the user's git runs them.";

    protected override JsonObject ToolSchema => Schema("""
        {"type":"object","properties":{
          "message":{"type":"string","description":"The commit message"},
          "files":{"type":"array","items":{"type":"string"},"description":"Files to commit, relative to the repository"},
          "all":{"type":"boolean","description":"Every change, new files too"}},
         "required":["message"]}
        """);

    protected override ClaudeToolPlan ToolPlan(JsonElement input)
    {
        var files = Strings(input, "files");
        return new ClaudeToolPlan(ToolAccess.Write, "Commit", FirstLine(Str(input, "message")), "Make this commit?")
        {
            Code = (Str(input, "message") ?? "") + (files.Count > 0 ? "\n\n" + string.Join("\n", files) : Bool(input, "all") ? "\n\n(every change)" : "\n\n(what is staged)"),
        };
    }

    protected override async Task<ClaudeToolOutput> RunAsync(GitRepository repository, JsonElement input, CancellationToken cancellationToken)
    {
        if (Str(input, "message") is not { Length: > 0 } message)
            return ClaudeToolOutput.Error("Give the commit's message.");
        var files = Strings(input, "files");
        if (files.Count > 0)
        {
            var staged = await repository.StageAsync(files.Select(f => Path.GetFullPath(f, repository.Root)));
            if (!staged.Success)
                return ClaudeToolOutput.Error(staged.Output.Trim());
        }
        else if (!Bool(input, "all") && (await repository.StatusAsync()).Changes.All(c => !c.Staged))
            return ClaudeToolOutput.Error("Nothing is staged: give the files to commit, or all: true.");
        return Said(await repository.CommitAsync(message, Bool(input, "all") && files.Count == 0), "Committed.");
    }

    static string? FirstLine(string? text) => text?.Split('\n')[0].Trim();
}

/// <summary><c>git_branch</c>: a branch made (and switched to), or another one switched to; asked first.</summary>
sealed class GitBranchTool(Func<string?> workspace, Func<IReadOnlyList<string>> folders) : GitTool(workspace, folders)
{
    public override string Name => "git_branch";

    public override string Description =>
        "Lists the local and remote branches, the current one marked *, each with the branch it follows and how far ahead or behind "
        + "(action: list; with contains: a commit, only the branches that hold it), at once. Makes a branch from the current commit "
        + "and switches to it (action: create), or switches to another branch (action: switch): the user is asked first.";

    protected override JsonObject ToolSchema => Schema("""
        {"type":"object","properties":{
          "action":{"type":"string","enum":["list","create","switch"]},
          "name":{"type":"string","description":"The branch (create, switch)"},
          "contains":{"type":"string","description":"A commit: only the branches that hold it (list)"}},
         "required":["action"]}
        """);

    protected override ClaudeToolPlan ToolPlan(JsonElement input) => Str(input, "action") switch
    {
        "list" => new(ToolAccess.Read, "Branches", Str(input, "contains"), ""),
        "create" => new(ToolAccess.Write, "Create branch", Str(input, "name"), $"Create the branch {Str(input, "name")} and switch to it?"),
        _ => new(ToolAccess.Write, "Switch branch", Str(input, "name"), $"Switch to the branch {Str(input, "name")}?"),
    };

    protected override async Task<ClaudeToolOutput> RunAsync(GitRepository repository, JsonElement input, CancellationToken cancellationToken)
    {
        if (Str(input, "action") == "list")
        {
            var contains = Str(input, "contains");
            if (contains is { Length: > 0 } && !GitRepository.IsRevision(contains))
                return ClaudeToolOutput.Error("contains is a commit, branch or tag (not beginning with -, without spaces).");
            var listed = await repository.BranchListAsync(contains);
            return listed.Success
                ? new ClaudeToolOutput(listed.Output.Trim() is { Length: > 0 } branches ? Cut(branches) : contains is { Length: > 0 } ? $"No branch holds {contains}." : "No branches.")
                : ClaudeToolOutput.Error(listed.Output.Trim());
        }
        if (Str(input, "name") is not { Length: > 0 } name)
            return ClaudeToolOutput.Error("Give the branch's name.");
        return Str(input, "action") switch
        {
            "create" => Said(await repository.CreateBranchAsync(name), $"On the new branch {name}."),
            "switch" => Said(await repository.SwitchAsync(name), $"On the branch {name}."),
            _ => ClaudeToolOutput.Error("action is list, create or switch."),
        };
    }
}

/// <summary><c>git_show</c>: a commit whole (message, author, files, diff), or a file as it was at a revision.</summary>
sealed class GitShowTool(Func<string?> workspace, Func<IReadOnlyList<string>> folders) : GitTool(workspace, folders)
{
    public override string Name => "git_show";

    public override string Description =>
        "A commit whole: its message, author, committer, the files it changed and its diff (revision: a hash, a branch, HEAD~1). With "
        + "path, that file's text as it was at the revision instead (revision: origin/dev, path: src/App.cs).";

    protected override JsonObject ToolSchema => Schema("""
        {"type":"object","properties":{
          "revision":{"type":"string","description":"A commit, branch or tag"},
          "path":{"type":"string","description":"A file, relative to the repository: its text at the revision"}},
         "required":["revision"]}
        """);

    protected override ClaudeToolPlan ToolPlan(JsonElement input) => new(ToolAccess.Read, "Git show",
        Str(input, "path") is { Length: > 0 } path ? $"{Str(input, "revision")}:{path}" : Str(input, "revision"), "");

    protected override async Task<ClaudeToolOutput> RunAsync(GitRepository repository, JsonElement input, CancellationToken cancellationToken)
    {
        if (Str(input, "revision") is not { } revision || !GitRepository.IsRevision(revision) || revision.Contains("..", StringComparison.Ordinal))
            return ClaudeToolOutput.Error("revision is one commit, branch or tag (not beginning with -, without spaces).");
        if (Str(input, "path") is { Length: > 0 } path)
        {
            var relative = Path.GetRelativePath(repository.Root, Path.GetFullPath(path, repository.Root));
            if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
                return ClaudeToolOutput.Error("path is a file of the repository.");
            return await repository.ShowAtAsync(revision, relative) is { } text
                ? new ClaudeToolOutput(Cut(text))
                : ClaudeToolOutput.Error($"{relative} is not in {revision}.");
        }
        var shown = await repository.ShowCommitAsync(revision);
        return shown.Success ? new ClaudeToolOutput(Cut(shown.Output.Trim())) : ClaudeToolOutput.Error(shown.Output.Trim());
    }
}

/// <summary><c>git_merge</c>: a branch merged into the current one (or a merge in conflict given up); asked first.</summary>
sealed class GitMergeTool(Func<string?> workspace, Func<IReadOnlyList<string>> folders) : GitTool(workspace, folders)
{
    public override string Name => "git_merge";

    public override string Description =>
        "Merges a branch (or a tag or commit) into the current branch: git merge --no-edit, a merge commit always with no_ff: true. "
        + "Conflicts stop it: they are listed, for the user to resolve in Karvon (Git Changes, the merge editor), or abort: true gives "
        + "the merge up (git merge --abort). The user is asked first. It does not push.";

    protected override JsonObject ToolSchema => Schema("""
        {"type":"object","properties":{
          "branch":{"type":"string","description":"The branch, tag or commit to merge into the current branch"},
          "no_ff":{"type":"boolean","description":"A merge commit even when it could fast-forward"},
          "abort":{"type":"boolean","description":"Give up the merge in conflict (git merge --abort) instead"}}}
        """);

    protected override ClaudeToolPlan ToolPlan(JsonElement input) => Bool(input, "abort")
        ? new(ToolAccess.Write, "Abort merge", null, "Give up the merge in progress (git merge --abort)?")
        {
            Warning = "What the merge brought, and the conflicts' resolutions so far, go.",
        }
        : new(ToolAccess.Write, "Merge", Str(input, "branch"), $"Merge {Str(input, "branch")} into the current branch?")
        {
            Code = "git merge --no-edit" + (Bool(input, "no_ff") ? " --no-ff " : " ") + Str(input, "branch"),
        };

    protected override async Task<ClaudeToolOutput> RunAsync(GitRepository repository, JsonElement input, CancellationToken cancellationToken)
    {
        if (Bool(input, "abort"))
            return repository.InProgress() == GitOperation.Merge
                ? Said(await repository.AbortAsync(GitOperation.Merge), "The merge was given up.")
                : ClaudeToolOutput.Error("No merge is in progress.");
        if (Str(input, "branch") is not { } branch || !GitRepository.IsRevision(branch) || branch.Contains("..", StringComparison.Ordinal))
            return ClaudeToolOutput.Error("Give the branch to merge (not beginning with -, without spaces).");
        var status = await repository.StatusAsync();
        if (status.Branch.Branch is null)
            return ClaudeToolOutput.Error("HEAD is detached: switch to the branch to merge into first (git_branch).");
        var merged = await repository.MergeAsync(branch, Bool(input, "no_ff"));
        if (merged.Success)
            return Said(merged, $"Merged {branch} into {status.Branch.Branch}.");
        var conflicts = (await repository.StatusAsync()).Changes.Where(c => c.Kind == GitChangeKind.Conflicted).Select(c => c.RelativePath.Replace('\\', '/')).ToList();
        return conflicts.Count > 0
            ? ClaudeToolOutput.Error($"The merge of {branch} into {status.Branch.Branch} stopped at {conflicts.Count} conflict(s): {string.Join(", ", conflicts)}. "
                + "The user resolves them in Karvon (Git Changes, the merge editor), then commits; or git_merge with abort: true gives it up.\n" + merged.Output.Trim())
            : ClaudeToolOutput.Error(merged.Output.Trim() is { Length: > 0 } said ? said : $"git merge failed (exit code {merged.ExitCode}).");
    }
}

/// <summary><c>git_fetch</c>: the remotes' branches fetched (nothing of the user's changes).</summary>
sealed class GitFetchTool(Func<string?> workspace, Func<IReadOnlyList<string>> folders) : GitTool(workspace, folders)
{
    public override string Name => "git_fetch";

    public override string Description => "Fetches the remotes' branches (git fetch --prune), with the user's credentials; nothing of the working tree changes.";

    protected override ClaudeToolPlan ToolPlan(JsonElement input) => new(ToolAccess.Run, "Git fetch", null, "");

    protected override async Task<ClaudeToolOutput> RunAsync(GitRepository repository, JsonElement input, CancellationToken cancellationToken) =>
        Said(await repository.FetchAsync(), "Fetched.");
}

/// <summary><c>git_pull</c>: the remote branch's commits brought in (fast-forward only); asked first.</summary>
sealed class GitPullTool(Func<string?> workspace, Func<IReadOnlyList<string>> folders) : GitTool(workspace, folders)
{
    public override string Name => "git_pull";

    public override string Description => "Brings in the commits of the branch's remote branch, fast-forward only (git pull --ff-only), with the user's credentials. The user is asked first.";

    protected override ClaudeToolPlan ToolPlan(JsonElement input) => new(ToolAccess.Write, "Git pull", null, "Pull the remote branch's commits into this one (fast-forward only)?");

    protected override async Task<ClaudeToolOutput> RunAsync(GitRepository repository, JsonElement input, CancellationToken cancellationToken) =>
        Said(await repository.PullAsync(), "Pulled.");
}

/// <summary><c>git_push</c>: the branch's commits pushed (its remote branch made the first time); asked first, never forced.</summary>
sealed class GitPushTool(Func<string?> workspace, Func<IReadOnlyList<string>> folders) : GitTool(workspace, folders)
{
    public override string Name => "git_push";

    public override string Description =>
        "Pushes the current branch's commits to its remote branch (made on origin the first time), with the user's credentials. Never "
        + "forced. The user is asked first.";

    protected override ClaudeToolPlan ToolPlan(JsonElement input) => new(ToolAccess.Write, "Git push", null, "Push this branch's commits to its remote?")
    {
        Warning = "The commits become public on the remote: taking them back needs a force push.",
    };

    protected override async Task<ClaudeToolOutput> RunAsync(GitRepository repository, JsonElement input, CancellationToken cancellationToken)
    {
        var status = await repository.StatusAsync();
        if (status.Branch.Branch is null)
            return ClaudeToolOutput.Error("HEAD is detached: switch to a branch first (git_branch).");
        return Said(await repository.PushAsync(status.Branch), $"Pushed {status.Branch.Branch}.");
    }
}
