using System.Text.Json;

namespace Karvon.Claude;

/// <summary>
/// Claude Code's own sandbox for its shell (bubblewrap on Linux, Seatbelt on macOS), as Karvon starts it when the user turns
/// it on: what holds secrets not readable (<see cref="SecretFiles.UserPlaces"/>), no way out of the sandbox for a command,
/// Bash asking as before, and the package registries and code hosts reached without a prompt (any other host asks). On
/// Linux no Unix socket is reached from it, the keyring's D-Bus and ssh-agent's among them: a push over SSH does not work
/// from it (it would have to run outside the sandbox, which these settings refuse), and is done from Git Changes.
/// </summary>
public static class ClaudeSandbox
{
    /// <summary>The hosts a build, a restore or a clone reaches.</summary>
    static readonly string[] Domains =
    [
        "nuget.org", "*.nuget.org", "builds.dotnet.microsoft.com", "dotnetcli.azureedge.net", "aka.ms",
        "registry.npmjs.org", "*.npmjs.org", "registry.yarnpkg.com", "pypi.org", "files.pythonhosted.org",
        "crates.io", "*.crates.io", "proxy.golang.org", "sum.golang.org", "repo.maven.apache.org", "repo1.maven.org",
        "plugins.gradle.org", "services.gradle.org", "github.com", "*.github.com", "*.githubusercontent.com", "gitlab.com",
    ];

    /// <summary>
    /// The settings Claude Code is given with --settings for Karvon's strict sandbox (<paramref name="project"/>): the home
    /// folder and the user's other places not read but for the project, the toolchains, caches and git's settings; only
    /// the project (and the folders the user gave) written; and Claude Code refuses its shell where the sandbox cannot start.
    /// </summary>
    public static string Settings(ProjectSandbox project) => JsonSerializer.Serialize(new
    {
        sandbox = new
        {
            enabled = true,
            failIfUnavailable = true,
            allowUnsandboxedCommands = false,
            autoAllowBashIfSandboxed = false,
            filesystem = new
            {
                denyRead = project.Hidden.Concat(SecretFiles.UserPlaces(project.Home)).Concat(project.Sealed).Distinct().ToArray(),
                allowRead = project.Readable.ToArray(),
                allowWrite = project.Writable.ToArray(),
                denyWrite = project.Protected.ToArray(),
            },
            network = new { allowedDomains = Domains },
        },
    });

    /// <summary>
    /// The settings for Claude Code in WSL2 (Windows), as Linux has its paths: the distribution's home folder's secrets and
    /// the user's Windows ones (under /mnt), and the project's sealed files, not read. With <paramref name="strict"/>, Karvon's
    /// strict sandbox there: the distribution's home folder and /mnt hidden but for the project (and the folders the user
    /// gave), the toolchains, caches and git's settings of the distribution's home read, the project alone written.
    /// </summary>
    public static string Settings(ClaudeWsl.Target wsl, WslPaths paths, string workspace, ProjectSandbox? strict)
    {
        string Home(string relative) => wsl.Home.TrimEnd('/') + "/" + relative;
        IEnumerable<string> Guest(IEnumerable<string> windows) => windows.Select(paths.ToGuest);
        var linuxSecrets = SecretFiles.Folders.Concat(SecretFiles.Files).Append(".ssh").Append(".claude/.credentials.json").Select(Home);
        var windowsSecrets = Guest(SecretFiles.UserPlaces());
        if (strict is null)
            return JsonSerializer.Serialize(new
            {
                sandbox = new
                {
                    enabled = true,
                    failIfUnavailable = false,
                    allowUnsandboxedCommands = false,
                    autoAllowBashIfSandboxed = false,
                    filesystem = new { denyRead = linuxSecrets.Concat(windowsSecrets).Concat(Guest(SealedFiles.In(workspace))).Distinct().ToArray() },
                    network = new { allowedDomains = Domains },
                },
            });
        var readable = Guest(strict.Readable)
            .Concat(ProjectSandbox.Toolchains.Concat(ProjectSandbox.Caches).Concat(ProjectSandbox.GitSettings).Select(Home).Where(wsl.Has))
            .Append(Home(".claude/shell-snapshots"));
        var hidden = new[] { wsl.Home }.Concat(ProjectSandbox.SystemHidden);
        var secretsInside = ProjectSandbox.SecretsInside.Select(Home).Concat(Guest(ProjectSandbox.SecretsInside.Select(p => Path.Combine(strict.Home, p))));
        return JsonSerializer.Serialize(new
        {
            sandbox = new
            {
                enabled = true,
                failIfUnavailable = true,
                allowUnsandboxedCommands = false,
                autoAllowBashIfSandboxed = false,
                filesystem = new
                {
                    denyRead = hidden.Concat(linuxSecrets).Concat(windowsSecrets).Concat(secretsInside).Concat(Guest(strict.Sealed)).Distinct().ToArray(),
                    allowRead = readable.Distinct().ToArray(),
                    allowWrite = Guest(strict.Writable).ToArray(),
                    denyWrite = Guest(strict.Protected).ToArray(),
                },
                network = new { allowedDomains = Domains },
            },
        });
    }

    /// <summary>What Claude Code's shell reads besides, in Karvon's strict sandbox: its snapshot of the user's shell, run before each command.</summary>
    /// <param name="configDirectory">The account's folder (~/.claude).</param>
    public static IEnumerable<string> ShellSnapshots(string configDirectory) => [Path.Combine(configDirectory, "shell-snapshots")];

    /// <summary>The settings Claude Code is given with --settings.</summary>
    public static string Settings(string? workspace = null) => JsonSerializer.Serialize(new
    {
        sandbox = new
        {
            enabled = true,
            // A machine whose sandbox cannot start runs Claude Code without it; Karvon says why (Problem).
            failIfUnavailable = false,
            allowUnsandboxedCommands = false,
            autoAllowBashIfSandboxed = false,
            filesystem = new { denyRead = SecretFiles.UserPlaces().Concat(workspace is null ? [] : SealedFiles.In(workspace)).ToArray() },
            network = new { allowedDomains = Domains },
        },
    });

    // Kept once it is fine; a problem is looked at again each time (the user may have fixed it meanwhile).
    static volatile bool _fine, _bubblewrapFine;

    /// <summary>Why the sandbox cannot start on this machine, with what to do; null when nothing stops it that Karvon knows of (asked once).</summary>
    public static string? Problem()
    {
        if (_fine)
            return null;
        var problem = Check();
        _fine = problem is null;
        return problem;
    }

    /// <summary>Why bubblewrap cannot make a sandbox on this machine (Linux), with what to do; null when it can (asked once).</summary>
    public static string? BubblewrapProblem()
    {
        if (_bubblewrapFine)
            return null;
        var problem = CheckBubblewrap();
        _bubblewrapFine = problem is null;
        return problem;
    }

    /// <summary>What lets user namespaces be made after a restart too (Ubuntu's restriction off), as a file of sysctl's.</summary>
    const string KeepAfterRestart =
        "echo 'kernel.apparmor_restrict_unprivileged_userns=0' | sudo tee /etc/sysctl.d/60-claude-sandbox.conf && sudo sysctl --system";

    /// <summary>
    /// Ubuntu's AppArmor profile for bubblewrap, taken off (after a restart too): it puts what runs in bubblewrap under
    /// unpriv_bwrap, which denies every capability, so no user namespace is mapped inside it, whatever the sysctl says.
    /// </summary>
    const string BubblewrapProfileOff =
        "sudo mkdir -p /etc/apparmor.d/disable && sudo ln -sf /etc/apparmor.d/bwrap-userns-restrict /etc/apparmor.d/disable/ "
        + "&& sudo apparmor_parser -R /etc/apparmor.d/bwrap-userns-restrict";

    static string? Check()
    {
        // On Windows Claude Code's sandbox runs in WSL2 (it does not on Windows itself): what stops it there, once it was looked at.
        if (OperatingSystem.IsWindows())
            return ClaudeWsl.Problem;
        if (OperatingSystem.IsMacOS())
            return File.Exists("/usr/bin/sandbox-exec") ? null : "macOS's sandbox-exec is not there.";
        if (BubblewrapProblem() is { } problem)
            return problem;
        // Claude Code's sandbox reaches the network through its proxy over socat: without it, it does not start.
        return Workspace.TaskVariables.Find("socat", Environment.GetEnvironmentVariable("PATH") ?? "", Environment.CurrentDirectory) is null
            ? "socat is not installed (Claude Code's sandbox needs it beside bubblewrap): sudo apt install socat (or your distribution's package)."
            : null;
    }

    static string? CheckBubblewrap()
    {
        if (!OperatingSystem.IsLinux())
            return "bubblewrap is Linux's.";
        if (Workspace.TaskVariables.Find("bwrap", Environment.GetEnvironmentVariable("PATH") ?? "", Environment.CurrentDirectory) is not { } bwrap)
            return "bubblewrap is not installed: sudo apt install bubblewrap (or your distribution's package).";
        // What the sandbox does first: a user namespace of its own, which AppArmor may refuse (Ubuntu's restriction).
        if (!Starts(bwrap, ["--ro-bind", "/", "/", "--unshare-user", "--unshare-pid", "true"]))
            return "bubblewrap cannot make its user namespace here (AppArmor's restriction of unprivileged user namespaces, on Ubuntu): "
                + "add bubblewrap's AppArmor profile (https://code.claude.com/docs/en/sandboxing), or let them be made: " + KeepAfterRestart
                + " (sudo sysctl -w kernel.apparmor_restrict_unprivileged_userns=0 lasts until a restart only).";
        // Then Claude Code makes another inside it, to apply its seccomp filter: Ubuntu's AppArmor profile for bubblewrap lets
        // bubblewrap make its own and refuses one in it ("nested userns is capability-restricted"), and every command fails.
        if (Workspace.TaskVariables.Find("unshare", Environment.GetEnvironmentVariable("PATH") ?? "", Environment.CurrentDirectory) is { } unshare
            && !Starts(bwrap, ["--ro-bind", "/", "/", "--dev", "/dev", "--proc", "/proc", "--unshare-user", "--unshare-pid", unshare, "--user", "--map-root-user", "true"]))
            return "bubblewrap starts, but not a user namespace inside it, which Claude Code's sandbox makes for its seccomp filter: "
                + "Ubuntu's AppArmor profile for bubblewrap (bwrap-userns-restrict) denies what runs in it every capability, so every "
                + "command of Claude's shell would fail. Take that profile off, after a restart too: " + BubblewrapProfileOff
                + (UserNamespacesRestricted() ? "; and let user namespaces be made: " + KeepAfterRestart : "")
                + ". Then start a new conversation.";
        return null;
    }

    /// <summary>Ubuntu's restriction of unprivileged user namespaces is on (bubblewrap needs its profile, or the restriction off).</summary>
    static bool UserNamespacesRestricted()
    {
        try
        {
            return File.ReadAllText("/proc/sys/kernel/apparmor_restrict_unprivileged_userns").Trim() == "1";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    static bool Starts(string program, string[] arguments)
    {
        try
        {
            var start = new System.Diagnostics.ProcessStartInfo(program)
            {
                RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
            };
            foreach (var argument in arguments)
                start.ArgumentList.Add(argument);
            using var process = System.Diagnostics.Process.Start(start);
            if (process is null)
                return false;
            if (!process.WaitForExit(5000))
            {
                process.Kill();
                return false;
            }
            return process.ExitCode == 0;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }
}
