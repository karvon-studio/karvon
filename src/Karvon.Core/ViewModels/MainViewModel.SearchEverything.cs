using Karvon.Lsp;
using Karvon.Modules;

namespace Karvon.ViewModels;

/// <summary>
/// One thing Go To All (Ctrl+T) found: its kind (Files, Code, Commands, Settings), what it shows, and what opening it
/// does. Its title is cut where the search matched, so the match shows in the accent.
/// </summary>
public sealed record SearchHit(string Category, string? Icon, string Title, string? Detail, string? Shortcut, Action Open,
    string? PreviewFile = null, int PreviewLine = 0, string? PreviewText = null)
{
    public string Before { get; init; } = "";

    public string Match { get; init; } = "";

    public string After { get; init; } = "";

    /// <summary>A hit whose title is cut at the first place it holds <paramref name="query"/> (ignoring case).</summary>
    public static SearchHit Of(string category, string? icon, string title, string? detail, string? shortcut, Action open, string query,
        string? previewFile = null, int previewLine = 0, string? previewText = null)
    {
        var at = title.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        return new SearchHit(category, icon, title, detail, shortcut, open, previewFile, previewLine, previewText)
        {
            Before = at < 0 ? title : title[..at],
            Match = at < 0 ? "" : title.Substring(at, query.Length),
            After = at < 0 ? "" : title[(at + query.Length)..],
        };
    }
}

/// <summary>A group's name over its hits in Go To All's list ("FILES", "CODE"...).</summary>
public sealed record SearchGroupHeader(string Title);

public partial class MainViewModel
{
    /// <summary>The menu's commands Go To All finds: each its path, its keys and what it does (the window gives them).</summary>
    public Func<IEnumerable<(string Title, string Path, string? Gesture, Action Run)>>? MenuCommands { get; set; }

    /// <summary>
    /// What Go To All finds for <paramref name="query"/>: the solution's files, the code's declarations (the running
    /// language servers'), the menu's commands and the settings, each kind's first ones.
    /// </summary>
    public async Task<IReadOnlyList<SearchHit>> SearchEverythingAsync(string query, CancellationToken cancellationToken)
    {
        query = query.Trim();
        var hits = new List<SearchHit>();
        if (query.Length == 0)
            return hits;

        if (query.Length >= 2)
        {
            var files = await Task.Run(() => SearchFiles(query).Take(20).ToList(), cancellationToken);
            foreach (var file in files.OrderBy(f => !f.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase)).ThenBy(f => f.Name.Length))
                if (file.Path is { } path)
                    hits.Add(SearchHit.Of("Files", file.ThemeIcon, file.Name, file.Detail, null, () => OpenNode(file), query, path));
        }

        if (query.Length >= 2)
            foreach (var lsp in await LanguageServersForClaudeAsync())
            {
                IReadOnlyList<LspSymbol> symbols;
                try
                {
                    symbols = await lsp.WorkspaceSymbolsAsync(query, cancellationToken);
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException or System.Text.Json.JsonException)
                {
                    continue;
                }
                foreach (var symbol in symbols.Where(s => s.Name.Contains(query, StringComparison.OrdinalIgnoreCase)).Take(20))
                {
                    var location = symbol.Location;
                    var where = string.Join(" · ", new[] { KindName(symbol.Kind), symbol.Container }.Where(s => s is { Length: > 0 }));
                    hits.Add(SearchHit.Of("Code", SymbolIcon(symbol.Kind), symbol.Name, where, null, () => NavigateTo(location), query,
                        location.FilePath, location.Range.Start.Line + 1));
                }
            }

        foreach (var (title, path, gesture, run) in MenuCommands?.Invoke() ?? [])
            if (title.Contains(query, StringComparison.OrdinalIgnoreCase))
                hits.Add(SearchHit.Of("Commands", null, title, path, gesture, run, query, previewText: $"{path} › {title}"));

        foreach (var page in SettingsPage.Merge([.. SettingsPages(), .. Modules.SelectMany(m => m.SettingsPages())]))
            foreach (var group in page.Groups)
                foreach (var setting in group.Settings.Where(s => s.Title.Contains(query, StringComparison.OrdinalIgnoreCase)))
                {
                    var id = page.Id;
                    var title = setting.Title;
                    hits.Add(SearchHit.Of("Settings", page.Icon, title, $"{page.Title} › {group.Title}", null, () => ShowSettingFound(id, title), query,
                        previewText: setting.Description));
                }
        return hits;
    }

    /// <summary>Settings on the page, searched for the setting (so it is the one shown).</summary>
    void ShowSettingFound(string page, string title)
    {
        ShowSettings(page);
        if (Documents.OfType<SettingsDocument>().FirstOrDefault() is { } settings)
            settings.Search = title;
    }

    static string KindName(LspSymbolKind kind) => kind switch
    {
        LspSymbolKind.Class => "class",
        LspSymbolKind.Struct => "struct",
        LspSymbolKind.Interface => "interface",
        LspSymbolKind.Enum => "enum",
        LspSymbolKind.Method or LspSymbolKind.Function => "method",
        LspSymbolKind.Constructor => "constructor",
        LspSymbolKind.Property => "property",
        LspSymbolKind.Field => "field",
        LspSymbolKind.Event => "event",
        LspSymbolKind.Namespace => "namespace",
        _ => kind.ToString().ToLowerInvariant(),
    };

    static string SymbolIcon(LspSymbolKind kind) => kind switch
    {
        LspSymbolKind.Class or LspSymbolKind.Object => "Class",
        LspSymbolKind.Struct => "Struct",
        LspSymbolKind.Interface => "Interface",
        LspSymbolKind.Enum => "Enum",
        LspSymbolKind.EnumMember => "EnumMember",
        LspSymbolKind.Method or LspSymbolKind.Function or LspSymbolKind.Constructor => "Method",
        LspSymbolKind.Property => "Property",
        LspSymbolKind.Field => "Field",
        LspSymbolKind.Event => "Event",
        LspSymbolKind.Namespace => "Namespace",
        _ => "CodeBrackets",
    };
}
