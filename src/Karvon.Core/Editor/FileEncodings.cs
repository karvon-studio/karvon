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
    public static FileEncoding Windows1251 { get; } = new("windows-1251", "Windows-1251", 1251, false, static () => Encoding.GetEncoding(1251));
    public static FileEncoding Cp866 { get; } = new("cp866", "CP866", 866, false, static () => Encoding.GetEncoding(866));
    public static FileEncoding Iso88591 { get; } = new("iso-8859-1", "ISO-8859-1", 28591, false, static () => Encoding.GetEncoding(28591));
    public static FileEncoding Utf16Le { get; } = new("utf-16-le", "UTF-16 LE", 1200, true, static () => new UnicodeEncoding(false, true));
    public static FileEncoding Utf16Be { get; } = new("utf-16-be", "UTF-16 BE", 1201, true, static () => new UnicodeEncoding(true, true));

    public static IReadOnlyList<FileEncoding> All { get; } =
    [
        Utf8,
        Utf8Bom,
        Windows1251,
        Cp866,
        Iso88591,
        Utf16Le,
        Utf16Be,
    ];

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
            _ => null!,
        };
        return encoding is not null;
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
        if (!configured.IsUtf8 || !prefs.AutoDetect)
            return new DecodedFileText(DecodeWith(bytes, configured), configured, false);

        if (IsValidUtf8(bytes))
            return new DecodedFileText(DecodeWith(bytes, Utf8), Utf8, false);

        return new DecodedFileText(DecodeWith(bytes, prefs.Fallback), prefs.Fallback, true);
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

    public static bool HasUnrepresentableCharacters(string text, FileEncoding encoding)
    {
        EnsureRegistered();
        if (encoding.IsUtf8 || encoding.IsUtf16)
            return false;
        try
        {
            var strict = Encoding.GetEncoding(encoding.CodePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            _ = strict.GetByteCount(text);
            return false;
        }
        catch (EncoderFallbackException)
        {
            return true;
        }
    }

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
                error = "Unknown encoding. Supported: UTF-8, UTF-8 with BOM, Windows-1251, CP866, ISO-8859-1, UTF-16 LE, UTF-16 BE.";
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
