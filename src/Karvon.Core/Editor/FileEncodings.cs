using System.Text;
using System.Text.Unicode;

namespace Karvon.Editor;

/// <summary>
/// A supported file text encoding with stable settings id, status bar display name, and BOM behavior.
/// </summary>
public sealed record FileEncoding(string Id, string DisplayName, int CodePage, bool HasBom, Func<Encoding> CreateEncoding)
{
    public bool IsUtf8 => CodePage == 65001;

    public bool IsUtf16 => CodePage is 1200 or 1201;

    /// <summary>UTF-16 or UTF-32: every character has its bytes, and ASCII text has NUL bytes in it.</summary>
    public bool IsWide => CodePage is 1200 or 1201 or 12000 or 12001;

    /// <summary>It writes every character there is (UTF-8, UTF-16, UTF-32).</summary>
    public bool IsUnicode => IsUtf8 || IsWide;

    /// <summary>The script it is for ("Cyrillic", "Western"...), as the encoding menus group them.</summary>
    public string Script { get; init; } = "Unicode";

    public override string ToString() => DisplayName;
}

/// <summary>Result of decoding bytes from disk with smart encoding detection.</summary>
public sealed record DecodedFileText(string Text, FileEncoding Encoding, bool UsedFallback);

/// <summary>
/// Encoding preferences resolved from global settings, solution overrides, folder/extension rules, and remembered files.
/// </summary>
public sealed record FileEncodingPreferences(
    FileEncoding Default,
    bool AutoDetect,
    FileEncoding Fallback,
    bool RememberPerFile,
    IReadOnlyDictionary<string, string>? ByExtension = null,
    IReadOnlyDictionary<string, string>? ByFolder = null,
    IReadOnlyDictionary<string, string>? RememberedFiles = null)
{
    public FileEncoding? GetRemembered(string filePath)
    {
        if (!RememberPerFile || RememberedFiles is null || RememberedFiles.Count == 0)
            return null;
        var full = NormalizePath(filePath);
        foreach (var (key, value) in RememberedFiles)
            if (PathsEqual(NormalizePath(key), full) && FileEncodings.TryParse(value, out var encoding))
                return encoding;
        return null;
    }

    public FileEncoding? GetConfiguredRule(string filePath)
    {
        if (ByFolder is { Count: > 0 })
        {
            var full = NormalizePath(filePath);
            var bestLen = -1;
            FileEncoding? best = null;
            foreach (var (folder, value) in ByFolder)
            {
                var normalizedFolder = NormalizePath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (normalizedFolder.Length == 0)
                    continue;
                if (IsUnderFolder(full, normalizedFolder) && normalizedFolder.Length > bestLen && FileEncodings.TryParse(value, out var enc))
                {
                    bestLen = normalizedFolder.Length;
                    best = enc;
                }
            }
            if (best is not null)
                return best;
        }

        if (ByExtension is { Count: > 0 })
        {
            var ext = Path.GetExtension(filePath);
            if (!string.IsNullOrEmpty(ext))
            {
                var bare = ext.TrimStart('.');
                foreach (var (ruleExt, value) in ByExtension)
                {
                    var normalizedRule = ruleExt.Trim().TrimStart('.');
                    if (normalizedRule.Equals(bare, StringComparison.OrdinalIgnoreCase) && FileEncodings.TryParse(value, out var enc))
                        return enc;
                }
            }
        }

        return null;
    }

    internal static string NormalizePath(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception)
        {
            return path;
        }
    }

    static bool PathsEqual(string a, string b) =>
        string.Equals(a, b, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    static bool IsUnderFolder(string filePath, string folderPath)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (PathsEqual(filePath, folderPath))
            return true;
        return filePath.StartsWith(folderPath + Path.DirectorySeparatorChar, comparison)
            || filePath.StartsWith(folderPath + Path.AltDirectorySeparatorChar, comparison);
    }
}

/// <summary>
/// Registry, BOM/UTF-8 detection, smart fallback, and encoding/decoding helpers for supported file encodings.
/// </summary>
public static class FileEncodings
{
    static FileEncodings()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    /// <summary>Ensures codepage encodings (Windows-1251, CP866, etc.) are registered with .NET.</summary>
    public static void EnsureRegistered()
    {
        // Triggering the static constructor registers CodePagesEncodingProvider.Instance once.
    }

    public static FileEncoding Utf8 { get; } = new("utf-8", "UTF-8", 65001, false, static () => new UTF8Encoding(false));
    public static FileEncoding Utf8Bom { get; } = new("utf-8-bom", "UTF-8 with BOM", 65001, true, static () => new UTF8Encoding(true));
    public static FileEncoding Windows1251 { get; } = CodePage("windows-1251", "Windows-1251", 1251, "Cyrillic");
    public static FileEncoding Cp866 { get; } = CodePage("cp866", "CP866", 866, "Cyrillic");
    public static FileEncoding Iso88591 { get; } = CodePage("iso-8859-1", "ISO-8859-1", 28591, "Western");
    public static FileEncoding Utf16Le { get; } = new("utf-16-le", "UTF-16 LE", 1200, true, static () => new UnicodeEncoding(false, true));
    public static FileEncoding Utf16Be { get; } = new("utf-16-be", "UTF-16 BE", 1201, true, static () => new UnicodeEncoding(true, true));
    public static FileEncoding Utf32Le { get; } = new("utf-32-le", "UTF-32 LE", 12000, true, static () => new UTF32Encoding(false, true));
    public static FileEncoding Utf32Be { get; } = new("utf-32-be", "UTF-32 BE", 12001, true, static () => new UTF32Encoding(true, true));

    /// <summary>A code page's encoding (a byte or two a character, no BOM).</summary>
    static FileEncoding CodePage(string id, string name, int codePage, string script) =>
        new(id, name, codePage, false, () => Encoding.GetEncoding(codePage)) { Script = script };

    /// <summary>Every encoding Karvon reads and writes files in, grouped by script as VS Code's list is.</summary>
    public static IReadOnlyList<FileEncoding> All { get; } =
    [
        Utf8,
        Utf8Bom,
        Utf16Le,
        Utf16Be,
        Utf32Le,
        Utf32Be,
        Windows1251,
        Cp866,
        CodePage("koi8-r", "KOI8-R", 20866, "Cyrillic"),
        CodePage("koi8-u", "KOI8-U", 21866, "Cyrillic"),
        CodePage("iso-8859-5", "ISO-8859-5", 28595, "Cyrillic"),
        CodePage("x-mac-cyrillic", "Mac Cyrillic", 10007, "Cyrillic"),
        CodePage("windows-1252", "Windows-1252", 1252, "Western"),
        Iso88591,
        CodePage("iso-8859-15", "ISO-8859-15", 28605, "Western"),
        CodePage("cp437", "CP437", 437, "Western"),
        CodePage("cp850", "CP850", 850, "Western"),
        CodePage("windows-1250", "Windows-1250", 1250, "Central European"),
        CodePage("iso-8859-2", "ISO-8859-2", 28592, "Central European"),
        CodePage("windows-1254", "Windows-1254", 1254, "Turkish"),
        CodePage("iso-8859-9", "ISO-8859-9", 28599, "Turkish"),
        CodePage("windows-1253", "Windows-1253", 1253, "Greek"),
        CodePage("windows-1257", "Windows-1257", 1257, "Baltic"),
        CodePage("windows-1255", "Windows-1255", 1255, "Hebrew"),
        CodePage("windows-1256", "Windows-1256", 1256, "Arabic"),
        CodePage("windows-1258", "Windows-1258", 1258, "Vietnamese"),
        CodePage("gb18030", "GB18030", 54936, "Chinese Simplified"),
        CodePage("gbk", "GBK", 936, "Chinese Simplified"),
        CodePage("big5", "Big5", 950, "Chinese Traditional"),
        CodePage("shift_jis", "Shift_JIS", 932, "Japanese"),
        CodePage("euc-jp", "EUC-JP", 51932, "Japanese"),
        CodePage("euc-kr", "EUC-KR", 51949, "Korean"),
    ];

    /// <summary>"Windows-1251 (Cyrillic)", as the encoding menus and settings list it.</summary>
    public static string MenuName(FileEncoding encoding) => $"{encoding.DisplayName}  ({ScriptName(encoding.Script)})";

    static string ScriptName(string script) => script switch
    {
        "Cyrillic" => Karvon.L.T("Cyrillic"),
        "Western" => Karvon.L.T("Western"),
        "Central European" => Karvon.L.T("Central European"),
        "Turkish" => Karvon.L.T("Turkish"),
        "Greek" => Karvon.L.T("Greek"),
        "Baltic" => Karvon.L.T("Baltic"),
        "Hebrew" => Karvon.L.T("Hebrew"),
        "Arabic" => Karvon.L.T("Arabic"),
        "Vietnamese" => Karvon.L.T("Vietnamese"),
        "Chinese Simplified" => Karvon.L.T("Chinese Simplified"),
        "Chinese Traditional" => Karvon.L.T("Chinese Traditional"),
        "Japanese" => Karvon.L.T("Japanese"),
        "Korean" => Karvon.L.T("Korean"),
        _ => "Unicode",
    };

    static readonly FileEncodingPreferences DefaultPreferences = new(Utf8, true, Windows1251, true);

    public static bool TryParse(string? value, out FileEncoding encoding)
    {
        EnsureRegistered();
        if (string.IsNullOrWhiteSpace(value))
        {
            encoding = Utf8;
            return false;
        }
        var key = value.Trim().ToLowerInvariant();
        encoding = key switch
        {
            "utf-8" or "utf8" or "65001" => Utf8,
            "utf-8-bom" or "utf-8 with bom" or "utf8-bom" or "utf8bom" or "utf8 with bom" => Utf8Bom,
            "windows-1251" or "cp1251" or "cp-1251" or "windows1251" or "1251" or "windows-1251 (cp1251)" => Windows1251,
            "cp866" or "cp-866" or "ibm866" or "dos-866" or "866" => Cp866,
            "iso-8859-1" or "iso8859-1" or "iso_8859-1" or "latin1" or "28591" => Iso88591,
            "utf-16-le" or "utf-16 le" or "utf-16le" or "utf16le" or "utf-16" or "utf16" or "1200" => Utf16Le,
            "utf-16-be" or "utf-16 be" or "utf-16be" or "utf16be" or "1201" => Utf16Be,
            "utf-32" or "utf32" or "utf-32le" or "utf-32 le" or "12000" => Utf32Le,
            "utf-32be" or "utf-32 be" or "12001" => Utf32Be,
            _ => Find(key)!,
        };
        return encoding is not null;
    }

    /// <summary>One of <see cref="All"/> by its id or name ("koi8-r", "KOI8-R"), its code page ("20866") or a name .NET knows it by ("cp1252").</summary>
    static FileEncoding? Find(string key)
    {
        if (All.FirstOrDefault(e => e.Id.Equals(key, StringComparison.OrdinalIgnoreCase) || e.DisplayName.Equals(key, StringComparison.OrdinalIgnoreCase)) is { } named)
            return named;
        // "1251", "cp1251", "ibm866": the code page's number; else a name .NET knows ("windows-1252", "koi8-u", "latin2").
        var digits = key.StartsWith("cp", StringComparison.Ordinal) ? key[2..] : key.StartsWith("ibm", StringComparison.Ordinal) ? key[3..] : key;
        if (!int.TryParse(digits, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var codePage))
        {
            try
            {
                codePage = Encoding.GetEncoding(key).CodePage;
            }
            catch (ArgumentException)
            {
                return null;
            }
        }
        return All.FirstOrDefault(e => e.CodePage == codePage && !e.HasBom) ?? All.FirstOrDefault(e => e.CodePage == codePage);
    }

    public static FileEncoding Resolve(string? value, FileEncoding? fallback = null) =>
        TryParse(value, out var enc) ? enc : fallback ?? Utf8;

    public static FileEncoding? DetectBom(ReadOnlySpan<byte> bytes, out int preambleLength)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            preambleLength = 3;
            return Utf8Bom;
        }
        // UTF-32's before UTF-16's: UTF-32 LE's begins as UTF-16 LE's does.
        if (bytes.Length >= 4 && bytes[0] == 0xFF && bytes[1] == 0xFE && bytes[2] == 0 && bytes[3] == 0)
        {
            preambleLength = 4;
            return Utf32Le;
        }
        if (bytes.Length >= 4 && bytes[0] == 0 && bytes[1] == 0 && bytes[2] == 0xFE && bytes[3] == 0xFF)
        {
            preambleLength = 4;
            return Utf32Be;
        }
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            preambleLength = 2;
            return Utf16Le;
        }
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            preambleLength = 2;
            return Utf16Be;
        }
        preambleLength = 0;
        return null;
    }

    public static bool IsValidUtf8(ReadOnlySpan<byte> bytes) => Utf8Validator.IsValid(bytes);

    /// <summary>
    /// Detects NUL bytes in non-UTF-16 files to avoid treating binary blobs as text.
    /// </summary>
    public static bool IsBinaryContent(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty)
            return false;
        if (DetectBom(bytes, out _) is not null)
            return false;
        var sample = bytes[..Math.Min(bytes.Length, 8192)];
        return sample.IndexOf((byte)0) >= 0;
    }

    public static DecodedFileText Decode(string filePath, ReadOnlySpan<byte> bytes, FileEncodingPreferences? preferences = null)
    {
        EnsureRegistered();
        var prefs = preferences ?? DefaultPreferences;

        if (DetectBom(bytes, out var preambleLength) is { } bomEncoding)
            return new DecodedFileText(bomEncoding.CreateEncoding().GetString(bytes[preambleLength..]), bomEncoding, false);

        if (prefs.GetRemembered(filePath) is { } remembered)
            return new DecodedFileText(DecodeWith(bytes, remembered), remembered, false);

        var configured = prefs.GetConfiguredRule(filePath) ?? prefs.Default;
        // A legacy encoding for the file's kind or folder (.pck=windows-1251) still opens UTF-8 text as UTF-8: bytes beyond
        // ASCII that are valid UTF-8 are UTF-8 (Cyrillic in Windows-1251 hardly ever is), and read as Windows-1251 they
        // would be "РџСЂРёРІРµС‚". Plain ASCII takes the rule, so what is typed in it later is saved as the rule says.
        if (!configured.IsUtf8 && prefs.AutoDetect && !configured.IsWide && !IsAscii(bytes) && IsValidUtf8(bytes))
            return new DecodedFileText(DecodeWith(bytes, Utf8), Utf8, false);
        if (!configured.IsUtf8 || !prefs.AutoDetect)
            return new DecodedFileText(DecodeWith(bytes, configured), configured, false);

        if (IsValidUtf8(bytes))
            return new DecodedFileText(DecodeWith(bytes, Utf8), Utf8, false);

        return new DecodedFileText(DecodeWith(bytes, prefs.Fallback), prefs.Fallback, true);
    }

    /// <summary>
    /// The file read again after another program changed it: in its BOM's encoding, else in the one it had unless the new
    /// bytes say otherwise (no longer valid UTF-8: <paramref name="fallback"/>; valid UTF-8 beyond ASCII where a legacy
    /// encoding was: UTF-8).
    /// </summary>
    public static DecodedFileText Redecode(ReadOnlySpan<byte> bytes, FileEncoding current, FileEncoding fallback)
    {
        EnsureRegistered();
        if (DetectBom(bytes, out var preambleLength) is { } bomEncoding)
            return new DecodedFileText(bomEncoding.CreateEncoding().GetString(bytes[preambleLength..]), bomEncoding, false);
        if (current.HasBom && current.IsUtf8)
            current = Utf8;
        if (current.IsUtf8 && !IsValidUtf8(bytes))
            return new DecodedFileText(DecodeWith(bytes, fallback), fallback, true);
        if (!current.IsUnicode && !IsAscii(bytes) && IsValidUtf8(bytes))
            return new DecodedFileText(DecodeWith(bytes, Utf8), Utf8, false);
        return new DecodedFileText(DecodeWith(bytes, current), current, false);
    }

    static bool IsAscii(ReadOnlySpan<byte> bytes) => System.Text.Ascii.IsValid(bytes);

    /// <summary>
    /// The characters of <paramref name="text"/> that <paramref name="encoding"/> has no bytes for ("ʻ" in Windows-1251),
    /// each once, at most <paramref name="most"/>: empty when it writes them all.
    /// </summary>
    public static IReadOnlyList<string> Unrepresentable(string text, FileEncoding encoding, int most = 5)
    {
        EnsureRegistered();
        if (encoding.IsUnicode)
            return [];
        var strict = Encoding.GetEncoding(encoding.CodePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        var seen = new HashSet<Rune>();
        var lost = new List<string>();
        Span<byte> bytes = stackalloc byte[16];
        Span<char> chars = stackalloc char[2];
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.IsAscii || !seen.Add(rune))
                continue;
            var length = rune.EncodeToUtf16(chars);
            try
            {
                strict.GetBytes(chars[..length], bytes);
            }
            catch (EncoderFallbackException)
            {
                lost.Add(rune.ToString());
                if (lost.Count == most)
                    break;
            }
        }
        return lost;
    }

    public static string DecodeWith(ReadOnlySpan<byte> bytes, FileEncoding encoding)
    {
        EnsureRegistered();
        var instance = encoding.CreateEncoding();
        var start = 0;
        if (encoding.HasBom)
        {
            var preamble = instance.GetPreamble();
            if (preamble.Length > 0 && bytes.Length >= preamble.Length && bytes[..preamble.Length].SequenceEqual(preamble))
                start = preamble.Length;
        }
        return instance.GetString(bytes[start..]);
    }

    public static byte[] EncodeToBytes(string text, FileEncoding encoding)
    {
        EnsureRegistered();
        var instance = encoding.CreateEncoding();
        var preamble = instance.GetPreamble();
        var payload = instance.GetBytes(text);
        if (preamble.Length == 0)
            return payload;
        var result = new byte[preamble.Length + payload.Length];
        preamble.CopyTo(result, 0);
        payload.CopyTo(result, preamble.Length);
        return result;
    }

    public static bool HasUnrepresentableCharacters(string text, FileEncoding encoding) => Unrepresentable(text, encoding, most: 1).Count > 0;

    public static string FormatRuleLines(IReadOnlyDictionary<string, string> rules) =>
        string.Join('\n', rules.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).Select(kv => $"{kv.Key}={kv.Value}"));

    public static string? ValidateRuleLines(string text, bool extensionRules) =>
        ParseRuleLines(text, extensionRules, out _, out var error) ? null : error;

    public static bool ParseRuleLines(string text, bool extensionRules, out Dictionary<string, string> rules, out string? error)
    {
        rules = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        error = null;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0)
                continue;
            var eq = line.IndexOf('=');
            if (eq <= 0 || eq == line.Length - 1)
            {
                error = extensionRules
                    ? "Use key=encoding per line, e.g. .pck=windows-1251"
                    : "Use folder=encoding per line, e.g. C:\\legacy=windows-1251";
                return false;
            }
            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim();
            if (!TryParse(value, out var encoding))
            {
                error = "Unknown encoding. Use one of the encodings the status bar's encoding menu lists (windows-1251, koi8-r, cp866, utf-8...).";
                return false;
            }
            if (extensionRules && !key.StartsWith('.'))
                key = "." + key;
            rules[key] = encoding.Id;
        }
        return true;
    }

    static class Utf8Validator
    {
        public static bool IsValid(ReadOnlySpan<byte> bytes) => System.Text.Unicode.Utf8.IsValid(bytes);
    }
}
