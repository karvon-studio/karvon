using System.IO.Compression;

namespace Karvon.Documents;

/// <summary>
/// Why a file does not open, as its reader needs it: which file, what is wrong with it and what to do about it (the engines
/// say "Could not find EOCD").
/// </summary>
static class DocumentProblem
{
    public static string Opening(DocumentKind kind, string path, string engine)
    {
        var name = Path.GetFileName(path);
        if (new FileInfo(path) is { Exists: true, Length: 0 })
            return $"{name} could not be opened: the file is empty (0 bytes). For a new document call document_open with its kind and no path, and save it to this path.";
        if (HeldKind(path) is { } held && held != kind)
            return $"{name} could not be opened: it holds {(held == DocumentKind.Excel ? "an Excel workbook" : $"a {held.Name} document")}, not what {Path.GetExtension(path)} says. "
                + $"Open a copy of it named {Path.GetFileNameWithoutExtension(path)}{held.Extensions[0]}.";
        var why = engine.Replace(path, name, StringComparison.Ordinal);
        if (why.Contains("zip", StringComparison.OrdinalIgnoreCase) || why.Contains("EOCD", StringComparison.Ordinal))
            return $"{name} could not be opened: it is damaged, or is no {kind.Name} file ({why}). Get it again from where it came, or open an older copy.";
        return why.Contains(name, StringComparison.Ordinal) ? why : $"{name} could not be opened: {why}";
    }

    /// <summary>The kind of document a file is by what is in it (its package's folders, a PDF's first bytes); null when that does not tell.</summary>
    static DocumentKind? HeldKind(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            Span<byte> start = stackalloc byte[4];
            if (file.ReadAtLeast(start, 4, throwOnEndOfStream: false) < 4)
                return null;
            if (start.SequenceEqual("%PDF"u8))
                return DocumentKind.Pdf;
            if (!start.SequenceEqual("PK\u0003\u0004"u8))
                return null;
            file.Position = 0;
            using var zip = new ZipArchive(file, ZipArchiveMode.Read);
            return zip.Entries.Select(e => e.FullName).FirstOrDefault(n => n is "word/document.xml" or "xl/workbook.xml" or "xl/workbook.bin" or "ppt/presentation.xml") switch
            {
                "word/document.xml" => DocumentKind.Word,
                "xl/workbook.xml" or "xl/workbook.bin" => DocumentKind.Excel,
                "ppt/presentation.xml" => DocumentKind.Slides,
                _ => null,
            };
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
