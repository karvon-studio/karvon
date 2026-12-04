using CommunityToolkit.Mvvm.Input;
using Karvon.Editor;
using Karvon.Services;

namespace Karvon.ViewModels;

/// <summary>File encoding detection, status bar commands, per-file memory and workspace/extension rules.</summary>
public partial class MainViewModel
{
    FileEncodingPreferences Modules.IWorkbench.FileEncodingPreferences => EncodingPreferences();

    internal FileEncodingPreferences EncodingPreferences()
    {
        var defaultId = Solution is not null && !string.IsNullOrWhiteSpace(_state.DefaultEncoding)
            ? _state.DefaultEncoding
            : Settings.DefaultFileEncoding;
        var defaultEnc = FileEncodings.Resolve(defaultId, FileEncodings.Utf8);
        var fallbackEnc = FileEncodings.Resolve(Settings.FallbackFileEncoding, FileEncodings.Windows1251);

        var byExt = MergeDictionaries(Settings.FileEncodingByExtension, Solution is not null ? _state.FileEncodingByExtension : null);
        var byFolder = MergeDictionaries(Settings.FileEncodingByFolder, Solution is not null ? _state.FileEncodingByFolder : null);
        var remembered = MergeDictionaries(Settings.FileEncodings, Solution is not null ? _state.FileEncodings : null);

        return new FileEncodingPreferences(
            defaultEnc,
            Settings.AutoDetectFileEncoding,
            fallbackEnc,
            Settings.RememberFileEncodings,
            byExt,
            byFolder,
            remembered);
    }

    static Dictionary<string, string> MergeDictionaries(IReadOnlyDictionary<string, string> global, IReadOnlyDictionary<string, string>? local)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in global)
            result[k] = v;
        if (local is not null)
            foreach (var (k, v) in local)
                result[k] = v;
        return result;
    }

    internal static bool IsBinaryFile(string path, FileEncodingPreferences? preferences = null, FileEncoding? explicitEncoding = null)
    {
        if (IsBinary(path))
            return true;
        if (!File.Exists(path))
            return false;
        try
        {
            var sample = ReadSample(path, 8192);
            if (FileEncodings.DetectBom(sample, out _) is { IsWide: true })
                return false;
            var configured = explicitEncoding ?? preferences?.GetRemembered(path) ?? preferences?.GetConfiguredRule(path) ?? preferences?.Default;
            if (configured?.IsWide == true)
                return false;
            return FileEncodings.IsBinaryContent(sample);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    static byte[] ReadSample(string path, int maxBytes)
    {
        using var stream = File.OpenRead(path);
        var length = (int)Math.Min(maxBytes, stream.Length);
        var buffer = new byte[length];
        var total = 0;
        while (total < length)
        {
            var read = stream.Read(buffer, total, length - total);
            if (read == 0)
                break;
            total += read;
        }
        return total == length ? buffer : buffer[..total];
    }

    internal string DecodeFileText(string path)
    {
        var bytes = File.ReadAllBytes(path);
        return FileEncodings.Decode(path, bytes, EncodingPreferences()).Text;
    }

    [RelayCommand]
    async Task ReopenWithEncoding(string? encodingId)
    {
        if (ActiveEditor is not { } doc)
            return;
        var encoding = await ResolveTargetEncodingAsync(encodingId, "Reopen with Encoding", doc.Host.EncodingName);
        if (encoding is null)
            return;
        await ReopenWithEncodingAsync(doc, encoding);
    }

    [RelayCommand]
    async Task SaveWithEncoding(string? encodingId)
    {
        if (ActiveEditor is not { } doc)
            return;
        var encoding = await ResolveTargetEncodingAsync(encodingId, "Save with Encoding", doc.Host.EncodingName);
        if (encoding is null)
            return;
        await SaveWithEncodingAsync(doc, encoding);
    }

    [RelayCommand]
    void SetExtensionEncoding(string? encodingId)
    {
        if (ActiveEditor is not { } doc || !FileEncodings.TryParse(encodingId, out var encoding))
            return;
        var ext = Path.GetExtension(doc.FilePath);
        if (string.IsNullOrEmpty(ext))
            return;
        SetExtensionRule(Settings.FileEncodingByExtension, ext, encoding.Id);
        Settings.Save();
        if (Solution is not null)
        {
            SetExtensionRule(_state.FileEncodingByExtension, ext, encoding.Id);
            SaveSession();
        }
        SetStatus(L.F("Default encoding for {0} set to {1}.", ext, encoding.DisplayName));
    }

    [RelayCommand]
    void SetSolutionEncoding(string? encodingId)
    {
        if (Solution is null)
            return;
        if (string.IsNullOrWhiteSpace(encodingId))
        {
            _state.DefaultEncoding = null;
            SaveSession();
            SetStatus(L.T("Solution default encoding reset to global setting."));
            return;
        }
        if (!FileEncodings.TryParse(encodingId, out var encoding))
            return;
        _state.DefaultEncoding = encoding.Id;
        SaveSession();
        SetStatus(L.F("Solution default encoding set to {0}.", encoding.DisplayName));
    }

    public async Task<bool> ReopenWithEncodingAsync(DocumentViewModel doc, FileEncoding encoding)
    {
        if (!File.Exists(doc.FilePath))
        {
            SetStatus(L.F("File not found: {0}", doc.FileName));
            return false;
        }
        if (IsBinary(doc.FilePath) || (!encoding.IsWide && IsBinaryContentOnDisk(doc.FilePath)))
        {
            SetStatus(L.F("Cannot change encoding of binary file {0}.", doc.FileName));
            return false;
        }
        if (doc.IsDirty)
        {
            if (Dialogs is null)
                return false;
            var confirmed = await Dialogs.ConfirmAsync("Reopen with Encoding",
                L.F("Discard unsaved changes to {0} and reopen with {1}?", doc.FileName, encoding.DisplayName));
            if (confirmed != true)
                return false;
        }
        try
        {
            doc.Host.ReopenWithEncoding(encoding);
            RememberEncodingForFile(doc.FilePath, encoding);
            if (ActiveDocument == doc)
                UpdateCaretText();
            SetStatus(L.F("Reopened {0} with {1}.", doc.FileName, encoding.DisplayName));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus(ex.Message);
            return false;
        }
    }

    public async Task<bool> SaveWithEncodingAsync(DocumentViewModel doc, FileEncoding encoding)
    {
        if (IsBinary(doc.FilePath) || (!encoding.IsWide && File.Exists(doc.FilePath) && IsBinaryContentOnDisk(doc.FilePath)))
        {
            SetStatus(L.F("Cannot change encoding of binary file {0}.", doc.FileName));
            return false;
        }
        if (Dialogs is not null && FileEncodings.HasUnrepresentableCharacters(doc.Host.Document.Text, encoding))
        {
            var confirmed = await Dialogs.ConfirmAsync("Save with Encoding",
                L.F("Some characters in {0} cannot be represented in {1} and will be replaced with '?'. Continue?", doc.FileName, encoding.DisplayName));
            if (confirmed != true)
                return false;
        }
        try
        {
            doc.Host.SaveWithEncoding(encoding);
            RememberEncodingForFile(doc.FilePath, encoding);
            if (ActiveDocument == doc)
                UpdateCaretText();
            SetStatus(L.F("Saved {0} with {1}.", doc.FileName, encoding.DisplayName));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus(L.F("Save failed: {0}", ex.Message));
            return false;
        }
    }

    /// <summary>
    /// Saves a document with its characters kept. Its encoding may have no bytes for some of them (Windows-1251 has no
    /// "ʻ"): written so, they would become "?". The user is asked first whether it goes to UTF-8; if not, it is not saved
    /// (Save with Encoding writes it in its own encoding all the same, when that is what they want).
    /// </summary>
    internal async Task<bool> SaveKeepingCharactersAsync(DocumentViewModel doc)
    {
        var encoding = doc.Host.CurrentEncoding;
        if (FileEncodings.Unrepresentable(doc.Host.Document.Text, encoding) is { Count: > 0 } lost)
        {
            var characters = string.Join(" ", lost);
            if (Dialogs is not null && await Dialogs.ConfirmAsync(L.T("Save"),
                    L.F("{0} is in {1}, which has no {2}: saved so, they would become \"?\". Save it in UTF-8?", doc.FileName, encoding.DisplayName, characters)) == true)
                return await SaveWithEncodingAsync(doc, FileEncodings.Utf8);
            SetStatus(L.F("{0} is not saved: {1} has no {2}.", doc.FileName, encoding.DisplayName, characters));
            return false;
        }
        try
        {
            doc.Host.Save();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus(L.F("Save failed: {0}", ex.Message));
            return false;
        }
    }

    async Task<FileEncoding?> ResolveTargetEncodingAsync(string? encodingId, string title, string currentDisplayName)
    {
        if (!string.IsNullOrWhiteSpace(encodingId))
            return FileEncodings.TryParse(encodingId, out var parsed) ? parsed : null;
        if (Dialogs is null)
            return null;
        var options = FileEncodings.All.Select(FileEncodings.MenuName).ToList();
        var current = FileEncodings.All.FirstOrDefault(e => e.DisplayName == currentDisplayName) is { } shown ? FileEncodings.MenuName(shown) : null;
        var picked = await Dialogs.PickAsync(title, "Choose encoding:", options, current);
        return picked is not null && options.IndexOf(picked) is >= 0 and var index ? FileEncodings.All[index] : null;
    }

    static bool IsBinaryContentOnDisk(string path)
    {
        try
        {
            return FileEncodings.IsBinaryContent(ReadSample(path, 8192));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    void RememberEncodingForFile(string path, FileEncoding encoding)
    {
        if (!Settings.RememberFileEncodings)
            return;
        Settings.RememberFileEncoding(path, encoding.Id);
        Settings.Save();
        if (Solution is not null)
        {
            var full = FileEncodingPreferences.NormalizePath(path);
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            foreach (var existing in _state.FileEncodings.Keys.Where(k => string.Equals(FileEncodingPreferences.NormalizePath(k), full, comparison)).ToList())
                _state.FileEncodings.Remove(existing);
            _state.FileEncodings[full] = encoding.Id;
            SaveSession();
        }
    }

    static void SetExtensionRule(Dictionary<string, string> rules, string ext, string encodingId)
    {
        var normalized = ext.StartsWith('.') ? ext.ToLowerInvariant() : "." + ext.ToLowerInvariant();
        foreach (var existing in rules.Keys.Where(k => string.Equals(k.TrimStart('.'), normalized.TrimStart('.'), StringComparison.OrdinalIgnoreCase)).ToList())
            rules.Remove(existing);
        rules[normalized] = encodingId;
    }
}
