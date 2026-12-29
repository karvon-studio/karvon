namespace Karvon.Documents;

/// <summary>
/// Documents of any kind opened with MuCraft (MIT; Rust with nothing but std, in Karvon's own process), to draw their pages,
/// read their text and write them as PDF: what a preview shows and document_convert gives. Changing a Word, Excel or
/// PowerPoint document stays the document engines' (<see cref="DocumentSessions"/>).
/// </summary>
public static class Documents
{
    /// <summary>The files shown as their pages: documents, not text (a .csv, .md or .html stays in the editor), nor pictures.</summary>
    public static readonly IReadOnlySet<string> Extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".xps", ".oxps", ".ps", ".eps",
        // Word and the other word processors'.
        ".docx", ".docm", ".dotx", ".dotm", ".doc", ".dot", ".odt", ".ott", ".fodt", ".rtf", ".pages", ".wpd", ".wp", ".wp5", ".wps",
        ".wri", ".hwp", ".hwpx", ".lwp", ".abw", ".zabw", ".cwk", ".mw", ".mcw", ".602", ".uot", ".sxw", ".sdw",
        // Excel and the other spreadsheets'.
        ".xlsx", ".xlsm", ".xltx", ".xltm", ".xls", ".xlt", ".xlsb", ".ods", ".ots", ".fods", ".numbers", ".uos", ".sxc", ".sdc", ".qpw",
        ".wb1", ".wb2", ".wb3", ".wdb", ".pxl",
        // PowerPoint and the other presentations'.
        ".pptx", ".pptm", ".potx", ".potm", ".ppsx", ".ppsm", ".ppt", ".pot", ".pps", ".odp", ".otp", ".fodp", ".key", ".uop", ".sxi", ".sdd",
        // Drawings and publications.
        ".vsd", ".vsdx", ".vsdm", ".vdx", ".vss", ".vssx", ".vst", ".vstx", ".cdr", ".cmx", ".odg", ".otg", ".fodg", ".sxd", ".sda", ".pub",
        // Books.
        ".epub", ".mobi", ".azw", ".azw3", ".fb2", ".prc",
    };

    /// <summary>A file larger than this is not read: Open Externally shows it.</summary>
    public const long MaxBytes = 1L << 30;

    public static bool Shows(string path) => Extensions.Contains(Path.GetExtension(path));

    /// <summary>
    /// The file opened from a copy of it in memory: a file MuCraft opens by its path it maps, and a program that writes it
    /// meanwhile (Claude saving it) would cut it short under it. A password-protected one asks <paramref name="askPassword"/>
    /// until it opens (null: it is not opened); the password goes to MuCraft alone.
    /// </summary>
    public static async Task<MuCraft.Document?> OpenAsync(string path, Func<string, string?, CancellationToken, Task<string?>>? askPassword, CancellationToken ct)
    {
        var info = new FileInfo(path);
        if (!info.Exists)
            throw new IOException($"{path} does not exist.");
        if (info.Length > MaxBytes)
            throw new IOException($"{Path.GetFileName(path)} is larger than {MaxBytes >> 30} GB.");
        var bytes = await File.ReadAllBytesAsync(path, ct);
        MuCraftLibrary.Ready();
        var document = await Task.Run(() => MuCraft.Document.Open(bytes, Path.GetFileName(path), null, ct), ct);
        try
        {
            string? problem = null;
            while (document.NeedsPassword)
            {
                if (askPassword is null || await askPassword(path, problem, ct) is not { } password)
                {
                    document.Dispose();
                    return null;
                }
                if (!await Task.Run(() => document.Authenticate(password), ct))
                    problem = "That password does not open it.";
            }
            return document;
        }
        catch
        {
            document.Dispose();
            throw;
        }
    }

    /// <summary>What a file is, as the user says it: by its extension, else as MuCraft says (PAGES, EPUB...).</summary>
    public static string KindOf(string path, string? format) => DocumentKind.Of(path)?.Name ?? Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".doc" or ".docm" or ".dotx" or ".dotm" or ".dot" or ".odt" or ".ott" or ".fodt" or ".rtf" => "Word",
        ".xltx" or ".xltm" or ".xlt" or ".ots" or ".fods" => "Excel",
        ".pptm" or ".potx" or ".potm" or ".ppsx" or ".ppsm" or ".ppt" or ".pot" or ".pps" or ".odp" or ".otp" or ".fodp" => "PowerPoint",
        _ => format ?? Path.GetExtension(path).TrimStart('.').ToUpperInvariant(),
    };
}
