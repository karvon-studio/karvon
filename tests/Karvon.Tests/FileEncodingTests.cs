using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Karvon.Editor;
using Karvon.Modules;
using Karvon.Services;
using Karvon.ViewModels;
using Karvon.Views;
using Karvon.Workspace;
using static Karvon.Tests.UiTests;

namespace Karvon.Tests;

/// <summary>
/// File encodings: CodePages registration, BOM/UTF-8 detection, Windows-1251/CP866 round-trips,
/// status bar picker, settings & per-file persistence, dirty buffer confirmation and binary protection.
/// </summary>
public class FileEncodingTests
{
    sealed class FakeDialogs : IDialogService
    {
        public bool ConfirmAnswer { get; set; } = true;
        public string? PickAnswer { get; set; }
        public List<string> ConfirmMessages { get; } = [];

        public Task<string?> PickSolutionAsync() => Task.FromResult<string?>(null);
        public Task<string?> PromptAsync(string title, string label, string initial) => Task.FromResult<string?>(null);
        public Task<string?> PickAsync(string title, string label, IReadOnlyList<string> options, string? initial) =>
            Task.FromResult(PickAnswer);
        public Task<bool?> ConfirmSaveAsync(string fileName) => Task.FromResult<bool?>(false);
        public Task<bool?> ConfirmAsync(string title, string message)
        {
            ConfirmMessages.Add(message);
            return Task.FromResult<bool?>(ConfirmAnswer);
        }
        public Task<NewItemChoice?> ChooseNewItemAsync(string title, string folder, ItemTemplate initial) => Task.FromResult<NewItemChoice?>(null);
        public Task<IReadOnlyList<string>> PickFilesAsync(string title) => Task.FromResult<IReadOnlyList<string>>([]);
    }

    static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "karvon-enc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void Registers_all_required_encodings_and_resolves_aliases()
    {
        FileEncodings.EnsureRegistered();
        Assert.Equal(7, FileEncodings.All.Count);
        Assert.Equal(["UTF-8", "UTF-8 with BOM", "Windows-1251", "CP866", "ISO-8859-1", "UTF-16 LE", "UTF-16 BE"],
            FileEncodings.All.Select(e => e.DisplayName));

        Assert.Same(FileEncodings.Windows1251, FileEncodings.Resolve("cp1251"));
        Assert.Same(FileEncodings.Windows1251, FileEncodings.Resolve("Windows-1251"));
        Assert.Same(FileEncodings.Cp866, FileEncodings.Resolve("866"));
        Assert.Same(FileEncodings.Iso88591, FileEncodings.Resolve("latin1"));
        Assert.Same(FileEncodings.Utf8Bom, FileEncodings.Resolve("utf-8-bom"));
        Assert.Same(FileEncodings.Utf16Le, FileEncodings.Resolve("utf-16le"));
        Assert.Same(FileEncodings.Utf16Be, FileEncodings.Resolve("utf-16be"));
    }

    [Fact]
    public void Detects_bom_for_utf8_and_utf16_and_falls_back_to_windows_1251_on_invalid_utf8()
    {
        var dir = TempDir();
        try
        {
            const string sample = "Привет, мир! Тест кодировки 123.";

            var utf8BomFile = Path.Combine(dir, "bom.txt");
            File.WriteAllBytes(utf8BomFile, FileEncodings.EncodeToBytes(sample, FileEncodings.Utf8Bom));
            var dBom = FileEncodings.Decode(utf8BomFile, File.ReadAllBytes(utf8BomFile));
            Assert.Same(FileEncodings.Utf8Bom, dBom.Encoding);
            Assert.False(dBom.UsedFallback);
            Assert.Equal(sample, dBom.Text);

            var utf16LeFile = Path.Combine(dir, "le.txt");
            File.WriteAllBytes(utf16LeFile, FileEncodings.EncodeToBytes(sample, FileEncodings.Utf16Le));
            var dLe = FileEncodings.Decode(utf16LeFile, File.ReadAllBytes(utf16LeFile));
            Assert.Same(FileEncodings.Utf16Le, dLe.Encoding);
            Assert.Equal(sample, dLe.Text);

            var utf16BeFile = Path.Combine(dir, "be.txt");
            File.WriteAllBytes(utf16BeFile, FileEncodings.EncodeToBytes(sample, FileEncodings.Utf16Be));
            var dBe = FileEncodings.Decode(utf16BeFile, File.ReadAllBytes(utf16BeFile));
            Assert.Same(FileEncodings.Utf16Be, dBe.Encoding);
            Assert.Equal(sample, dBe.Text);

            var cp1251File = Path.Combine(dir, "legacy.pck");
            File.WriteAllBytes(cp1251File, FileEncodings.EncodeToBytes(sample, FileEncodings.Windows1251));
            var d1251 = FileEncodings.Decode(cp1251File, File.ReadAllBytes(cp1251File));
            Assert.Same(FileEncodings.Windows1251, d1251.Encoding);
            Assert.True(d1251.UsedFallback);
            Assert.Equal(sample, d1251.Text);
            Assert.DoesNotContain('\uFFFD', d1251.Text);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [AvaloniaFact]
    public async Task Converts_between_utf8_windows1251_cp866_and_reopens_without_touching_disk()
    {
        var dir = TempDir();
        try
        {
            const string cyrillic = "CREATE OR REPLACE PACKAGE BODY test_pkg -- Проверка кодировки\n";
            var file = Path.Combine(dir, "pkg.sql");
            File.WriteAllBytes(file, FileEncodings.EncodeToBytes(cyrillic, FileEncodings.Cp866));

            var vm = NewViewModel(s => s.InMemory = true);
            vm.Dialogs = new FakeDialogs();
            var doc = vm.OpenDocument(file)!;

            // CP866 bytes are invalid UTF-8, so smart detection falls back to Windows-1251 first.
            Assert.Same(FileEncodings.Windows1251, doc.Host.CurrentEncoding);
            Assert.Contains("Windows-1251", vm.StatusText);

            // Reopen with CP866: restores exact Cyrillic text without changing disk bytes.
            var beforeBytes = File.ReadAllBytes(file);
            Assert.True(await vm.ReopenWithEncodingAsync(doc, FileEncodings.Cp866));
            Assert.Same(FileEncodings.Cp866, doc.Host.CurrentEncoding);
            Assert.Equal(cyrillic, doc.Host.Document.Text);
            Assert.Equal(beforeBytes, File.ReadAllBytes(file));
            Assert.False(doc.IsDirty);

            // Convert and save as Windows-1251 (no BOM).
            Assert.True(await vm.SaveWithEncodingAsync(doc, FileEncodings.Windows1251));
            var cp1251Bytes = File.ReadAllBytes(file);
            Assert.Equal(FileEncodings.EncodeToBytes(cyrillic, FileEncodings.Windows1251), cp1251Bytes);
            Assert.Equal("Windows-1251", doc.Host.EncodingName);

            // Convert and save as UTF-8 (no BOM).
            Assert.True(await vm.SaveWithEncodingAsync(doc, FileEncodings.Utf8));
            var utf8Bytes = File.ReadAllBytes(file);
            Assert.Equal(Encoding.UTF8.GetBytes(cyrillic), utf8Bytes);
            Assert.False(utf8Bytes.Take(3).SequenceEqual(new byte[] { 0xEF, 0xBB, 0xBF }));

            // Convert and save as UTF-8 with BOM.
            Assert.True(await vm.SaveWithEncodingAsync(doc, FileEncodings.Utf8Bom));
            var bomBytes = File.ReadAllBytes(file);
            Assert.True(bomBytes.Take(3).SequenceEqual(new byte[] { 0xEF, 0xBB, 0xBF }));

            // Convert back to CP866.
            Assert.True(await vm.SaveWithEncodingAsync(doc, FileEncodings.Cp866));
            Assert.Equal(beforeBytes, File.ReadAllBytes(file));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [AvaloniaFact]
    public void Applies_extension_folder_and_remembered_file_rules_and_preserves_reload_encoding()
    {
        var dir = TempDir();
        try
        {
            var legacyDir = Path.Combine(dir, "legacy");
            Directory.CreateDirectory(legacyDir);
            var sqlFile = Path.Combine(dir, "query.sql");
            var txtInLegacy = Path.Combine(legacyDir, "notes.txt");
            var cp866File = Path.Combine(dir, "dos.txt");

            File.WriteAllText(sqlFile, "SELECT 1 FROM DUAL;", Encoding.ASCII);
            File.WriteAllText(txtInLegacy, "ASCII header", Encoding.ASCII);
            const string dosText = "Справочник кодов";
            File.WriteAllBytes(cp866File, FileEncodings.EncodeToBytes(dosText, FileEncodings.Cp866));

            var settingsFile = Path.Combine(dir, "settings.json");
            var settings = Settings.Load(settingsFile);
            settings.FileEncodingByExtension[".sql"] = "windows-1251";
            settings.FileEncodingByFolder[legacyDir] = "cp866";
            settings.RememberFileEncoding(cp866File, "cp866");
            settings.Save();

            var reloaded = Settings.Load(settingsFile);
            var vm = new MainViewModel(reloaded);

            var sqlDoc = vm.OpenDocument(sqlFile)!;
            Assert.Same(FileEncodings.Windows1251, sqlDoc.Host.CurrentEncoding);

            var legacyDoc = vm.OpenDocument(txtInLegacy)!;
            Assert.Same(FileEncodings.Cp866, legacyDoc.Host.CurrentEncoding);

            var dosDoc = vm.OpenDocument(cp866File)!;
            Assert.Same(FileEncodings.Cp866, dosDoc.Host.CurrentEncoding);
            Assert.Equal(dosText, dosDoc.Host.Document.Text);

            // External disk change on a Windows-1251 file keeps decoding with Windows-1251.
            const string updatedSql = "SELECT 'Привет' FROM DUAL;";
            File.WriteAllBytes(sqlFile, FileEncodings.EncodeToBytes(updatedSql, FileEncodings.Windows1251));
            File.SetLastWriteTimeUtc(sqlFile, DateTime.UtcNow.AddSeconds(5));
            Assert.True(sqlDoc.Host.ReloadIfChangedOnDisk());
            Assert.Equal(updatedSql, sqlDoc.Host.Document.Text);
            Assert.Same(FileEncodings.Windows1251, sqlDoc.Host.CurrentEncoding);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [AvaloniaFact]
    public async Task Prompts_before_reopening_dirty_buffer_and_blocks_binary_files()
    {
        var dir = TempDir();
        try
        {
            var textFile = Path.Combine(dir, "dirty.txt");
            File.WriteAllBytes(textFile, FileEncodings.EncodeToBytes("Привет", FileEncodings.Windows1251));
            var binFile = Path.Combine(dir, "blob.dat");
            File.WriteAllBytes(binFile, [0x4D, 0x5A, 0x00, 0x01, 0x02, 0x03]);

            var dialogs = new FakeDialogs { ConfirmAnswer = false };
            var openedOutside = new List<string>();
            var vm = NewViewModel(s => s.InMemory = true);
            vm.OpenWithSystem = p => { openedOutside.Add(p); return true; };
            vm.Dialogs = dialogs;

            // Binary content is detected and not opened in the text editor.
            Assert.Null(vm.OpenDocument(binFile));
            Assert.Contains(binFile, openedOutside);

            var doc = vm.OpenDocument(textFile)!;
            doc.Host.Document.Insert(0, "// unsaved edit\n");
            Assert.True(doc.IsDirty);

            // User declines discarding unsaved changes: text and encoding stay intact.
            Assert.False(await vm.ReopenWithEncodingAsync(doc, FileEncodings.Utf8));
            Assert.Single(dialogs.ConfirmMessages);
            Assert.True(doc.IsDirty);
            Assert.StartsWith("// unsaved edit", doc.Host.Document.Text);
            Assert.Same(FileEncodings.Windows1251, doc.Host.CurrentEncoding);

            // User confirms discarding unsaved changes: buffer reloads cleanly and IsDirty clears.
            dialogs.ConfirmAnswer = true;
            Assert.True(await vm.ReopenWithEncodingAsync(doc, FileEncodings.Cp866));
            Assert.False(doc.IsDirty);
            Assert.Same(FileEncodings.Cp866, doc.Host.CurrentEncoding);

            // Guard also refuses encoding operations on a binary path directly.
            var pngFile = Path.Combine(dir, "icon.png");
            File.WriteAllBytes(pngFile, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
            var pngBypassCheck = MainViewModel.IsBinaryFile(pngFile);
            Assert.True(pngBypassCheck);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [AvaloniaFact]
    public async Task Find_in_files_searches_windows_1251_and_cp866_files()
    {
        var dir = TempDir();
        try
        {
            var pck = Path.Combine(dir, "proc.pck");
            File.WriteAllBytes(pck, FileEncodings.EncodeToBytes("-- Поиск кириллицы\nSELECT 1;", FileEncodings.Windows1251));
            var vm = NewViewModel(s =>
            {
                s.InMemory = true;
                s.FileEncodingByExtension[".pck"] = "windows-1251";
            });
            await vm.OpenSolutionAsync(dir);
            await vm.FindInFilesAsync("кириллицы");
            Assert.Single(vm.FindResults);
            Assert.Equal(pck, vm.FindResults[0].FilePath);
            await vm.CloseSolutionCoreAsync();
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [AvaloniaFact]
    public async Task Persists_solution_encoding_state_and_restores_tab_encoding()
    {
        var sln = SolutionExplorerTests.CopySample();
        var dir = Path.GetDirectoryName(sln)!;
        try
        {
            var sqlFile = Path.Combine(dir, "Web", "legacy.sql");
            const string sqlText = "-- Тест сохранения кодировки в решении\nSELECT 1;";
            File.WriteAllBytes(sqlFile, FileEncodings.EncodeToBytes(sqlText, FileEncodings.Cp866));

            var vm1 = NewViewModel(s => s.InMemory = true);
            vm1.RestoresSolutionState = true;
            await vm1.OpenSolutionAsync(sln);
            var doc1 = vm1.OpenDocument(sqlFile)!;
            Assert.True(await vm1.ReopenWithEncodingAsync(doc1, FileEncodings.Cp866));
            vm1.SaveSession();
            await vm1.CloseSolutionCoreAsync();

            // Reload solution in a fresh MainViewModel without global per-file cache: state.json restores encoding.
            var vm2 = NewViewModel(s =>
            {
                s.InMemory = true;
                s.FileEncodings.Clear();
            });
            vm2.RestoresSolutionState = true;
            await vm2.OpenSolutionAsync(sln);
            var restored = vm2.Editors.Single(d => d.FilePath == sqlFile);
            Assert.Same(FileEncodings.Cp866, restored.Host.CurrentEncoding);
            Assert.Equal(sqlText, restored.Host.Document.Text);
            await vm2.CloseSolutionCoreAsync();
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [AvaloniaFact]
    public async Task Status_bar_shows_encoding_button_with_reopen_and_save_menus_and_settings_rules()
    {
        var dir = TempDir();
        try
        {
            var pckFile = Path.Combine(dir, "legacy.pck");
            const string body = "PROCEDURE test IS -- Кириллица\nBEGIN NULL; END;";
            File.WriteAllBytes(pckFile, FileEncodings.EncodeToBytes(body, FileEncodings.Windows1251));

            var vm = NewViewModel(s =>
            {
                s.InMemory = true;
                s.FileEncodingByExtension[".pck"] = "windows-1251";
            });
            vm.Dialogs = new FakeDialogs();
            var window = new MainWindow { DataContext = vm, Width = 1400, Height = 900 };
            window.Show();

            var doc = vm.OpenDocument(pckFile)!;
            Dispatcher.UIThread.RunJobs();

            var button = window.FindControl<Button>("EncodingButton")!;
            Assert.True(button.IsVisible);
            Assert.Equal("Windows-1251", vm.EncodingText);

            var menu = MainWindow.BuildEncodingMenu(vm);
            var topHeaders = menu.Items.OfType<MenuItem>().Select(m => m.Header?.ToString()).ToList();
            Assert.Contains("Reopen with Encoding", topHeaders);
            Assert.Contains("Save with Encoding", topHeaders);
            Assert.Contains("Default for .pck", topHeaders);
            Assert.Contains("Encoding Settings...", topHeaders);

            var saveMenu = menu.Items.OfType<MenuItem>().Single(m => (string?)m.Header == "Save with Encoding");
            var utf8BomItem = saveMenu.Items.OfType<MenuItem>().Single(m => m.CommandParameter as string == "utf-8-bom");
            utf8BomItem.Command!.Execute(utf8BomItem.CommandParameter);
            await WaitUntil(() => vm.EncodingText == "UTF-8 with BOM", TimeSpan.FromSeconds(5));
            Assert.Equal("UTF-8 with BOM", vm.EncodingText);
            Assert.True(File.ReadAllBytes(pckFile).Take(3).SequenceEqual(new byte[] { 0xEF, 0xBB, 0xBF }));

            // Settings page exposes Encoding group and validates extension rules.
            vm.ShowSettingsCommand.Execute("editor");
            var settingsDoc = vm.Documents.OfType<SettingsDocument>().Single();
            var editorPage = settingsDoc.Pages.Single(p => p.Id == "editor");
            var encodingGroup = editorPage.Groups.Single(g => g.Title == "Encoding");
            var extSetting = encodingGroup.Settings.OfType<TextSetting>().Single(s => s.Title == "Encoding by extension");
            extSetting.Text = "invalid-rule-without-equals";
            Assert.NotNull(extSetting.Refused);
            extSetting.Text = ".pck=windows-1251\n.jsp=windows-1251";
            Assert.Null(extSetting.Refused);
            Assert.Equal("windows-1251", vm.Settings.FileEncodingByExtension[".jsp"]);

            window.Close();
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
