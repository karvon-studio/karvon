using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Karvon.Claude;

/// <summary>
/// WSL2 on Windows: Claude Code's sandbox does not run on Windows itself, so with a sandbox on Karvon starts Claude Code in
/// WSL2's default distribution, where it does (bubblewrap). Its paths go across as WSL has them (C:\work is /mnt/c/work).
/// </summary>
public static class ClaudeWsl
{
    /// <summary>Claude Code in a distribution: wsl.exe, the distribution, claude there, and its home folder.</summary>
    public sealed record Target(string Wsl, string Distro, string Claude, string Home)
    {
        /// <summary>A path of the distribution's as Windows reaches it (\\wsl.localhost\Ubuntu\home\ada).</summary>
        public string Unc(string linuxPath) => $@"\\wsl.localhost\{Distro}" + linuxPath.Replace('/', '\\');

        /// <summary>Whether a file or folder of the distribution's is there (the tests' own in theirs).</summary>
        public Func<string, bool>? Exists { get; init; }

        public bool Has(string linuxPath) => Exists?.Invoke(linuxPath) ?? (Directory.Exists(Unc(linuxPath)) || File.Exists(Unc(linuxPath)));
    }

    static string WslExe => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "wsl.exe");

    /// <summary>The default distribution when it is WSL2's (WSL1's has no sandbox); null when WSL is not there. Read from the registry: WSL is not started.</summary>
    public static string? DefaultDistro()
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(WslExe))
            return null;
        try
        {
            using var lxss = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss");
            if (lxss?.GetValue("DefaultDistribution") is not string id || lxss.OpenSubKey(id) is not { } distro)
                return null;
            using (distro)
                return distro.GetValue("Version") is int version && version == 2 && distro.GetValue("DistributionName") is string { Length: > 0 } name ? name : null;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    /// <summary>Whether Claude Code's sandbox can run on this Windows (WSL2 is there); true elsewhere, where it runs itself.</summary>
    public static bool HasSandbox => !OperatingSystem.IsWindows() || DefaultDistro() is not null;

    static Target? s_ready;
    static string? s_problem;

    /// <summary>Why Claude Code cannot run in WSL2, as it was found last (null when it can, or when it was not looked at yet).</summary>
    public static string? Problem => OperatingSystem.IsWindows() && DefaultDistro() is null ? NotInstalled : s_problem;

    const string NotInstalled = "WSL2 is not installed, and on Windows Claude Code's sandbox runs in it: wsl --install (then restart Windows).";

    /// <summary>
    /// Claude Code in WSL2, ready: the distribution, claude in it, bubblewrap and socat for its sandbox; or why not, with what
    /// to do. Asked of the distribution (it starts, a few seconds the first time); kept once it is ready.
    /// </summary>
    public static async Task<(Target? Target, string? Problem)> PrepareAsync(CancellationToken ct)
    {
        if (s_ready is { } ready)
            return (ready, null);
        if (DefaultDistro() is not { } distro)
            return (null, s_problem = NotInstalled);
        var start = new ProcessStartInfo(WslExe)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = new UTF8Encoding(false),
        };
        foreach (var argument in new[] { "-d", distro, "--exec", "bash", "-lc", "printf '%s\\n' \"$HOME\" \"$(command -v claude)\" \"$(command -v bwrap)\" \"$(command -v socat)\"" })
            start.ArgumentList.Add(argument);
        string[] lines;
        try
        {
            using var process = Process.Start(start) ?? throw new InvalidOperationException("wsl.exe did not start.");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            var output = await process.StandardOutput.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            lines = output.Replace("\r", "", StringComparison.Ordinal).Split('\n');
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or OperationCanceledException && !ct.IsCancellationRequested)
        {
            return (null, s_problem = $"WSL2 ({distro}) did not answer: {ex.Message}");
        }
        string Line(int i) => i < lines.Length ? lines[i].Trim() : "";
        if (!Line(0).StartsWith('/'))
            return (null, s_problem = $"WSL2 ({distro}) did not answer as a Linux shell does.");
        if (Line(1).Length == 0)
            return (null, s_problem = $"Claude Code is not installed in WSL2 ({distro}): in its terminal, curl -fsSL https://claude.ai/install.sh | bash, then claude to sign in.");
        if (Line(2).Length == 0 || Line(3).Length == 0)
            return (null, s_problem = $"Claude Code's sandbox needs bubblewrap and socat in WSL2 ({distro}): in its terminal, sudo apt install bubblewrap socat.");
        s_problem = null;
        return (s_ready = new Target(WslExe, distro, Line(1), Line(0)), null);
    }

    /// <summary>Whether WSL2 shares Windows' localhost (networkingMode=mirrored): Karvon's gateway is reached from it then.</summary>
    public static bool IsMirrored()
    {
        try
        {
            var config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".wslconfig");
            return File.Exists(config) && File.ReadAllLines(config).Any(l => Regex.IsMatch(l, @"^\s*networkingMode\s*=\s*mirrored\s*$", RegexOptions.IgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

/// <summary>
/// The paths of what goes between Karvon (Windows) and Claude Code in WSL2: in, /mnt/c/work is C:\work, and a path of the
/// distribution's own in a path field (a tool's file_path) is \\wsl.localhost\Ubuntu\..., so that Karvon's checks see
/// where it is; out, a path under Karvon's folders (the project, the user's) is /mnt/c/.... What came in goes back
/// exactly as it came (a file's text with a path in it is never changed on its way back).
/// </summary>
public sealed partial class WslPaths(ClaudeWsl.Target target, IEnumerable<string> roots)
{
    /// <summary>The Windows folders whose paths go out as WSL's, the longest first.</summary>
    readonly string[] _roots = [.. roots.Where(r => r.Length > 2 && r[1] == ':').Select(Path.TrimEndingDirectorySeparator).Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(r => r.Length)];

    /// <summary>What came in, by what Karvon made of it (and what came in as it was, when it would go out changed).</summary>
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _came = new(StringComparer.Ordinal);

    /// <summary>The fields whose value is one path (Claude Code's tools', and Karvon's).</summary>
    static readonly HashSet<string> PathFields = ["file_path", "notebook_path", "path", "cwd", "file", "folder", "directory"];

    /// <summary>C:\work\a.cs as WSL has it: /mnt/c/work/a.cs; \\wsl.localhost\Ubuntu\home is /home; anything else as it is.</summary>
    public string ToGuest(string path)
    {
        var unc = $@"\\wsl.localhost\{target.Distro}";
        if (path.StartsWith(unc + @"\", StringComparison.OrdinalIgnoreCase))
            return path[unc.Length..].Replace('\\', '/');
        return path.Length >= 2 && char.IsAsciiLetter(path[0]) && path[1] == ':' && (path.Length == 2 || path[2] is '\\' or '/')
            ? "/mnt/" + char.ToLowerInvariant(path[0]) + (path.Length > 3 ? "/" + path[3..].Replace('\\', '/').TrimEnd('/') : "")
            : path;
    }

    /// <summary>/mnt/c/work as Windows has it: C:\work; another path of the distribution's: \\wsl.localhost\Ubuntu\...; anything else as it is.</summary>
    public string ToHost(string path)
    {
        if (WholeMount().Match(path) is { Success: true } mounted)
            return Drive(mounted);
        return path.StartsWith('/') && !path.StartsWith("//", StringComparison.Ordinal) ? target.Unc(path) : path;
    }

    static string Drive(Match mounted) => char.ToUpperInvariant(mounted.Groups[1].Value[0]) + @":\" + mounted.Groups[2].Value.TrimStart('/').Replace('/', '\\');

    /// <summary>A line Claude Code wrote, with its paths as Windows has them.</summary>
    public string In(string line) => JsonNode.Parse(line) is { } root ? Map(root, null, incoming: true).ToJsonString() : line;

    /// <summary>A line Karvon writes, with its paths as WSL has them; what came in goes back as it came.</summary>
    public string Out(string line) => JsonNode.Parse(line) is { } root ? Map(root, null, incoming: false).ToJsonString() : line;

    /// <summary>A text Karvon gives Claude Code (an argument, a prompt), its paths as WSL has them.</summary>
    public string OutText(string text)
    {
        if (_came.TryGetValue(text, out var original))
            return original;
        foreach (var root in _roots)
            text = Regex.Replace(text, Regex.Escape(root) + @"(?=$|[\\/""'\s,;:)\]}])(?:[\\/][^\\/""'<>|*?:\r\n\t]*)*", m => ToGuest(m.Value), RegexOptions.IgnoreCase);
        return text;
    }

    string InText(string text, string? field)
    {
        string mapped;
        if (field is not null && PathFields.Contains(field) && text.StartsWith('/'))
            mapped = ToHost(text);
        else
            mapped = InlineMount().Replace(text, Drive);
        if (mapped != text)
            Keep(mapped, text);
        else if (OutText(text) != text)
            // It came with a Windows path in it (a file's text): it goes back as it came.
            Keep(text, text);
        return mapped;
    }

    void Keep(string mapped, string original)
    {
        if (_came.Count > 20_000)
            _came.Clear();
        _came[mapped] = original;
    }

    JsonNode Map(JsonNode node, string? field, bool incoming)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var name in o.Select(p => p.Key).ToList())
                    if (o[name] is { } child && Map(child, name, incoming) is var mapped && !ReferenceEquals(mapped, child))
                        o[name] = mapped;
                return o;
            case JsonArray a:
                for (var i = 0; i < a.Count; i++)
                    if (a[i] is { } item && Map(item, field, incoming) is var mapped && !ReferenceEquals(mapped, item))
                        a[i] = mapped;
                return a;
            case JsonValue v when v.GetValueKind() == System.Text.Json.JsonValueKind.String && v.GetValue<string>() is { } text:
                var to = incoming ? InText(text, field) : OutText(text);
                return to == text ? v : JsonValue.Create(to);
            default:
                return node;
        }
    }

    [GeneratedRegex(@"^/mnt/([a-zA-Z])(/.*)?$", RegexOptions.Singleline)]
    private static partial Regex WholeMount();

    [GeneratedRegex(@"/mnt/([a-zA-Z])(?=$|/)((?:/[^/""'<>|*?\r\n\t\s]*)*)")]
    private static partial Regex InlineMount();
}
