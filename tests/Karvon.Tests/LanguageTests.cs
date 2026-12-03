using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Karvon.Claude;
using Karvon.ViewModels;
using Karvon.Views;
using static Karvon.Tests.UiTests;

namespace Karvon.Tests;

/// <summary>The language is Karvon's own (one for the process): switched alone, while no other test reads a text of Karvon's.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class LanguageCollection
{
    public const string Name = "Karvon's language";
}

/// <summary>Karvon Studio in English, Russian or Uzbek: the IDE and the Claude Code panel.</summary>
[Collection(LanguageCollection.Name)]
public partial class LanguageTests
{
    [AvaloniaFact]
    public async Task Claude_panel_switches_between_English_Russian_and_Uzbek()
    {
        var vm = NewViewModel();
        var window = new MainWindow { DataContext = vm, Width = 1300, Height = 850 };
        window.Show();
        vm.ShowClaude();
        await WaitUntil(() => window.GetVisualDescendants().OfType<ClaudeView>().Any(v => v.IsEffectivelyVisible), TimeSpan.FromSeconds(5));
        var view = window.GetVisualDescendants().OfType<ClaudeView>().First();
        var prompt = view.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "PromptBox");
        var english = prompt.PlaceholderText!;
        Assert.StartsWith("Ask Claude to edit", english);
        var language = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "LanguageButton");
        try
        {
            language.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(("ru", "ru"), (ClaudeLanguage.Instance.Language, vm.Settings.UiLanguage));
            Assert.Equal(ClaudeLanguage.Instance.Translate(english), prompt.PlaceholderText);
            Assert.NotEqual(english, prompt.PlaceholderText);
            Assert.NotEqual("Thinking... (3s)", ClaudeLanguage.Instance.Translate("Thinking... (3s)"));

            language.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(("uz", "uz"), (ClaudeLanguage.Instance.Language, vm.Settings.UiLanguage));
            Assert.StartsWith("Claude’dan tahrirlash", prompt.PlaceholderText);
            // Texts the shared view model builds are translated by their patterns, as in the extension.
            Assert.Equal("O‘ylayapti... (3s)", ClaudeLanguage.Instance.Translate("Thinking... (3s)"));
            await WaitUntil(() => false, TimeSpan.FromMilliseconds(100));
            Snapshot(window, "claude-uzbek");
            // The next window starts in the language chosen.
            Assert.Equal("uz", Services.Settings.Load().UiLanguage);

            language.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("en", ClaudeLanguage.Instance.Language);
        }
        finally
        {
            ClaudeLanguage.Instance.Language = "en";
            vm.Settings.UiLanguage = null;
            vm.Settings.Save();
        }
        Assert.Equal(english, prompt.PlaceholderText);
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_IDE_opens_in_its_language_and_follows_it_as_it_changes()
    {
        try
        {
            // Opened in Russian: Karvon's menus, and a module's item still after the one of Karvon's it names. (NewViewModel
            // starts every test in English: the window here is made after Russian is chosen.)
            var vm = NewViewModel();
            ClaudeLanguage.Instance.Language = "ru";
            var window = new MainWindow { DataContext = vm, Width = 1300, Height = 850 };
            window.Show();
            await WaitUntil(() => false, TimeSpan.FromMilliseconds(200));
            var menu = window.GetVisualDescendants().OfType<Menu>().Single(m => m.Name == "MainMenu");
            var file = menu.Items.OfType<MenuItem>().First();
            Assert.Equal("_File", Loc.GetHeader(file));
            Assert.Equal(ClaudeLanguage.Instance.Translate("_File"), file.Header);
            Assert.NotEqual("_File", file.Header);
            var tools = menu.Items.OfType<MenuItem>().Single(m => Loc.GetHeader(m) == "_Tools");
            var items = tools.Items.OfType<MenuItem>().ToList();
            var sync = items.FindIndex(i => Loc.GetHeader(i) == "_Settings Sync");
            Assert.Equal("Inline _Completions...", Loc.GetHeader(items[sync + 1]));
            Assert.NotEqual("Inline _Completions...", items[sync + 1].Header);
            Snapshot(window, "ide-russian");

            // Uzbek, live: what is open changes at once.
            ClaudeLanguage.Instance.Language = "uz";
            Assert.Equal(ClaudeLanguage.Instance.Translate("_File"), file.Header);
            Assert.NotEqual("_File", file.Header);
            vm.ShowSettingsCommand.Execute(null);
            await WaitUntil(() => false, TimeSpan.FromMilliseconds(300));
            Snapshot(window, "ide-uzbek-settings");

            ClaudeLanguage.Instance.Language = "en";
            Assert.Equal("_File", file.Header);
            window.Close();
        }
        finally
        {
            ClaudeLanguage.Instance.Language = "en";
            // The tests after start in English, whatever was saved meanwhile.
            var settings = Services.Settings.Load();
            if (settings.UiLanguage is not null)
            {
                settings.UiLanguage = null;
                settings.Save();
            }
        }
    }

    /// <summary>
    /// Every text of Karvon's own (its windows' and those its code puts through <c>L.T</c>, <c>L.F</c> and <c>Loc</c>) has
    /// its Russian and its Uzbek, with the same values in it ({0}...) and one access key where the English has one.
    /// </summary>
    [Fact]
    public void Every_text_of_Karvon_has_its_Russian_and_its_Uzbek()
    {
        var src = Path.Combine(RepositoryRoot(), "src");
        var keys = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(src, "*.axaml", SearchOption.AllDirectories).Where(f => !f.Contains("/obj/") && !f.Contains("/bin/")))
        {
            var text = File.ReadAllText(file);
            foreach (Match m in LocAttribute().Matches(text))
                keys.Add(System.Net.WebUtility.HtmlDecode(m.Groups[1].Value));
            foreach (Match m in LMarkup().Matches(text))
                keys.Add(System.Net.WebUtility.HtmlDecode(m.Groups[1].Value));
        }
        foreach (var file in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains("/obj/") && !f.Contains("/bin/")))
            foreach (Match m in CodeText().Matches(File.ReadAllText(file)))
                // A text written over several lines ("..." + "..."): the whole of it.
                keys.Add(string.Concat(Literal().Matches(m.Groups[1].Value).Select(l => Regex.Unescape(l.Groups[1].Value))));
        Assert.True(keys.Count > 1000, $"Only {keys.Count} texts were found: the patterns no longer match how they are written.");
        var ru = ClaudeLanguage.Strings("ru");
        var uz = ClaudeLanguage.Strings("uz");
        var missing = keys.Where(k => !ru.ContainsKey(k)).Select(k => "ru: " + k)
            .Concat(keys.Where(k => !uz.ContainsKey(k) && !ClaudeLanguage.Uzbek.ContainsKey(k)).Select(k => "uz: " + k)).ToList();
        Assert.True(missing.Count == 0, $"{missing.Count} texts without a translation:\n" + string.Join("\n", missing.Take(80)));

        var wrong = new List<string>();
        foreach (var (language, strings) in new[] { ("ru", ru), ("uz", uz) })
            foreach (var (english, translated) in strings)
            {
                if (!Placeholders(english).SetEquals(Placeholders(translated)))
                    wrong.Add($"{language}: {english} → {translated} (its values)");
                if (AccessKey().IsMatch(english) && !english.Contains("__", StringComparison.Ordinal) && english.Count(c => c == '_') == 1
                    && translated.Count(c => c == '_') != 1)
                    wrong.Add($"{language}: {english} → {translated} (its access key)");
            }
        Assert.True(wrong.Count == 0, string.Join("\n", wrong.Take(80)));
    }

    static HashSet<string> Placeholders(string text) => [.. Regex.Matches(text, @"\{\d+(?:[,:][^}]*)?\}").Select(m => m.Value)];

    static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Karvon.slnx")))
                return dir.FullName;
        throw new InvalidOperationException("Karvon.slnx not found above " + AppContext.BaseDirectory);
    }

    [GeneratedRegex(@"\s[vl]:Loc\.\w+=""([^""]*)""")]
    private static partial Regex LocAttribute();

    [GeneratedRegex(@"\{v:L '([^']*)'\}")]
    private static partial Regex LMarkup();

    /// <summary>L.T("…"), L.F("…", …), Loc.SetText(x, "…") and the like: a plain literal (not an interpolated one).</summary>
    [GeneratedRegex(@"(?:\bL\.[TF]\(|\bLoc\.Set\w+\([^,()]+,\s*)((?:""(?:[^""\\]|\\.)*""\s*\+\s*)*""(?:[^""\\]|\\.)*"")")]
    private static partial Regex CodeText();

    [GeneratedRegex(@"""((?:[^""\\]|\\.)*)""")]
    private static partial Regex Literal();

    [GeneratedRegex(@"_\p{L}")]
    private static partial Regex AccessKey();
}
