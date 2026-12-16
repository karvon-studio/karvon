using System.Reflection;
using System.Runtime.InteropServices;

namespace Karvon.Updates;

/// <summary>
/// What Help > About says of this Karvon Studio: its version and the commit it was built from, how it was installed, and
/// what it runs on. Copy Info copies it as <see cref="Text"/>, for an issue.
/// </summary>
public sealed record AboutInfo(AppInstall Install, string? Commit, string Runtime, string Avalonia, string System)
{
    public static AboutInfo Current { get; } = new(AppInstall.Current, CommitOf(typeof(AppInstall).Assembly),
        RuntimeInformation.FrameworkDescription,
        typeof(global::Avalonia.Application).Assembly.GetName().Version?.ToString(3) ?? "",
        $"{RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant()})");

    /// <summary>The commit a build is of, short: its informational version's "+…" (SourceLink puts it there).</summary>
    public static string? CommitOf(Assembly assembly) =>
        assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion is { } version
        && version.IndexOf('+') is var plus and >= 0 && version[(plus + 1)..] is { Length: > 0 } commit
            ? commit[..Math.Min(commit.Length, 7)]
            : null;

    /// <summary>The release's page, where its notes are.</summary>
    public string ReleaseNotesUrl => $"https://github.com/{UpdateFeed.Repository}/releases/tag/v{Install.Version}";

    public static string RepositoryUrl => $"https://github.com/{UpdateFeed.Repository}";

    public static string IssuesUrl => $"https://github.com/{UpdateFeed.Repository}/issues";

    public static string LicenseUrl => $"https://github.com/{UpdateFeed.Repository}/blob/main/LICENSE";

    /// <summary>What Copy Info copies: in English, as an issue is written.</summary>
    public string Text => string.Join('\n', new[]
    {
        $"Karvon Studio {Install.Version} ({Install.Distribution.ToString().ToLowerInvariant()})",
        Commit is null ? null : $"Commit: {Commit}",
        $"Runtime: {Runtime}",
        $"Avalonia: {Avalonia}",
        $"OS: {System}",
    }.OfType<string>());
}
