using System.Text;
using System.Text.Json.Nodes;
using AvaloniaEdit;
using AvaloniaEdit.TextMate;
using TextMateSharp.Grammars;
using TextMateSharp.Internal.Grammars.Reader;
using TextMateSharp.Internal.Themes.Reader;
using TextMateSharp.Internal.Types;
using TextMateSharp.Registry;
using TextMateSharp.Themes;

namespace Karvon.Editor;

/// <summary>
/// A language's TextMate grammar that a module brings (one TextMateSharp does not have: Kotlin's): its scope, the file
/// extensions it colors (".kt"), and its JSON.
/// </summary>
public sealed record SyntaxGrammar(string ScopeName, IReadOnlyList<string> Extensions, Func<Stream> Open);

/// <summary>Shared TextMate registry: VS Code's "Visual Studio Dark" theme plus Karvon's Visual Studio overrides.</summary>
public static class TextMateSupport
{
    static readonly Lazy<RegistryOptions> _registry = new(() => new RegistryOptions(Karvon.Views.KarvonTheme.IsLight ? ThemeName.VisualStudioLight : ThemeName.VisualStudioDark));
    static readonly Lazy<KarvonRegistryOptions> _karvonRegistry = new(() => new KarvonRegistryOptions(_registry.Value));
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SyntaxGrammar> _grammars = new(StringComparer.Ordinal);

    public static RegistryOptions Registry => _registry.Value;

    /// <summary>A module's grammar, for the files of its extensions (over the stock one of the same extension).</summary>
    public static void Add(SyntaxGrammar grammar) => _grammars[grammar.ScopeName] = grammar;

    /// <summary>A grammar as the editor loads it (the tests tokenize lines with it).</summary>
    internal static TextMateSharp.Grammars.IGrammar? LoadGrammar(string scopeName) => new TextMateSharp.Registry.Registry(_karvonRegistry.Value).LoadGrammar(scopeName);

    /// <summary>Token colors layered on top of the stock theme so editors look like Visual Studio, not VS Code.</summary>
    static readonly (string Scope, string Foreground, string FontStyle)[] Overrides =
    [
        // Visual Studio 2022 Dark's colors where VS Code's differ (C# gets Roslyn's classifications on top, see
        // SemanticColorizer; these also cover other languages and the moment before the server answers).
        ("comment", "#57A64A", ""),
        ("punctuation.definition.comment", "#57A64A", ""),
        ("string", "#D69D85", ""),
        ("constant.character.escape", "#FFD68F", ""),
        ("constant.numeric", "#B5CEA8", ""),
        ("keyword.control", "#D8A0DF", ""),
        ("meta.preprocessor", "#9B9B9B", ""),
        ("keyword.preprocessor", "#9B9B9B", ""),
        ("entity.name.function", "#DCDCAA", ""),
        ("entity.name.type", "#4EC9B0", ""),
        // The HTML grammar flags capitalised tags as illegal (red + underline); in Razor they are components.
        ("invalid.illegal.unrecognized-tag.html", "#4EC9B0", ""),
        // Diff view (Git > Compare): the stock theme leaves these uncolored.
        ("markup.inserted", "#89D185", ""),
        ("markup.deleted", "#F48771", ""),
        ("markup.changed", "#569CD6", ""),
        ("meta.diff.range", "#C586C0", ""),
        ("meta.diff.header", "#569CD6", ""),
        ("meta.diff.index", "#808080", ""),
    ];

    public static TextMate.Installation? Install(TextEditor editor, string filePath)
    {
        var scope = ScopeFor(filePath);
        if (scope is null)
            return null;
        var installation = editor.InstallTextMate(_karvonRegistry.Value);
        installation.SetGrammar(scope);
        return installation;
    }

    public static string? ScopeFor(string filePath)
    {
        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        ext = ext switch
        {
            ".csproj" or ".props" or ".targets" or ".resx" or ".config" or ".slnx" or ".xaml" or ".axaml" => ".xml",
            ".razor" => ".cshtml",
            _ => ext,
        };
        if (Path.GetFileName(filePath).Equals("Dockerfile", StringComparison.OrdinalIgnoreCase) || filePath.EndsWith(".Dockerfile", StringComparison.OrdinalIgnoreCase))
            ext = ".dockerfile";
        if (_grammars.Values.FirstOrDefault(g => g.Extensions.Contains(ext, StringComparer.OrdinalIgnoreCase)) is { } added)
            return added.ScopeName;
        var language = Registry.GetLanguageByExtension(ext);
        return language is null ? null : Registry.GetScopeByLanguageId(language.Id);
    }

    static IRawTheme BuildTheme()
    {
        var name = Karvon.Views.KarvonTheme.IsLight ? "light" : "dark";
        using var stream = typeof(RegistryOptions).Assembly.GetManifestResourceStream($"TextMateSharp.Grammars.Resources.Themes.visual-studio-{name}-theme.json")
            ?? throw new InvalidOperationException($"Visual Studio {name} theme resource not found.");
        var theme = JsonNode.Parse(stream, documentOptions: new System.Text.Json.JsonDocumentOptions
        {
            CommentHandling = System.Text.Json.JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        })!.AsObject();
        var rules = (theme["tokenColors"] ?? theme["settings"])!.AsArray();
        foreach (var (scope, foreground, fontStyle) in Overrides)
            rules.Add(new JsonObject
            {
                ["scope"] = scope,
                ["settings"] = new JsonObject { ["foreground"] = Karvon.Views.KarvonTheme.Hex(foreground), ["fontStyle"] = fontStyle },
            });
        using var reader = new StreamReader(new MemoryStream(Encoding.UTF8.GetBytes(theme.ToJsonString())));
        return ThemeReader.ReadThemeSync(reader);
    }

    /// <summary>Delegates grammars to the stock registry (the modules' first) but serves our patched theme.</summary>
    sealed class KarvonRegistryOptions(RegistryOptions inner) : IRegistryOptions
    {
        readonly Lazy<IRawTheme> _theme = new(BuildTheme);

        public IRawTheme GetTheme(string scopeName) => inner.GetTheme(scopeName);

        public IRawGrammar GetGrammar(string scopeName)
        {
            if (!_grammars.TryGetValue(scopeName, out var grammar))
                return inner.GetGrammar(scopeName);
            using var reader = new StreamReader(grammar.Open());
            return GrammarReader.ReadGrammarSync(reader);
        }

        public ICollection<string> GetInjections(string scopeName) => inner.GetInjections(scopeName);

        public IRawTheme GetDefaultTheme() => _theme.Value;
    }
}
