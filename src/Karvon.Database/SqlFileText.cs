using Bengine.Introspection.Projects;
using Karvon.Editor;

namespace Karvon.Database;

/// <summary>
/// SQL files read and written in their encoding, as Karvon's editor does (a Windows-1251 PL/SQL package stays Windows-1251),
/// by the rules of Settings > Editor > Encoding and the solution's: not as UTF-8 alone.
/// </summary>
public static class SqlFileText
{
    /// <summary>The workbench's encoding rules (the module sets them as it starts); BOM and UTF-8 detection until then.</summary>
    public static Func<FileEncodingPreferences>? Preferences { get; set; }

    /// <summary>A file's text, and the encoding it is in.</summary>
    public static (string Text, FileEncoding Encoding) Read(string path) => Decode(path, File.ReadAllBytes(path));

    /// <inheritdoc cref="Read"/>
    public static async Task<(string Text, FileEncoding Encoding)> ReadAsync(string path, CancellationToken cancellationToken = default) =>
        Decode(path, await File.ReadAllBytesAsync(path, cancellationToken));

    static (string Text, FileEncoding Encoding) Decode(string path, byte[] bytes)
    {
        var decoded = FileEncodings.Decode(path, bytes, Preferences?.Invoke());
        return (decoded.Text, decoded.Encoding);
    }

    /// <summary>The encoding a new file is written in: the rule for its kind or folder (.pkb=windows-1251), else the default.</summary>
    public static FileEncoding ForNewFile(string path) =>
        Preferences?.Invoke() is { } preferences ? preferences.GetConfiguredRule(path) ?? preferences.Default : FileEncodings.Utf8;

    /// <summary>Writes a file in <paramref name="encoding"/> and keeps the version in its local history (as <see cref="SqlFiles.Save"/> does).</summary>
    public static void Save(SqlFiles files, string path, string text, FileEncoding encoding)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllBytes(path, FileEncodings.EncodeToBytes(text, encoding));
        files.Snapshot(path, text);
    }
}
