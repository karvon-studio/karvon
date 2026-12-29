using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Avalonia.Headless.XUnit;
using Karvon.Claude;
using Karvon.Documents;
using Karvon.Views;
using static Karvon.Tests.UiTests;

namespace Karvon.Tests;

/// <summary>Documents shown and turned into PDF, pictures or text by MuCraft: previews and document_convert, no engine downloaded.</summary>
public class DocumentConvertTests
{
    static JsonElement Input(object value) => JsonSerializer.SerializeToElement(value);

    static List<int> DocumentPages(string selection, int count) => DocumentConvertTool.PagesOf(selection, count);

    static void Zip(string file, params (string Name, string Text)[] parts)
    {
        using var zip = ZipFile.Open(file, ZipArchiveMode.Create);
        foreach (var (name, text) in parts)
            using (var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false)))
                writer.Write(text);
    }

    /// <summary>A workbook of one sheet: Uzbek Cyrillic in its cells, a number with its format.</summary>
    internal static string Workbook(string folder, string name = "Report.xlsx")
    {
        var file = Path.Combine(folder, name);
        const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        const string Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        Zip(file,
            ("[Content_Types].xml", """<?xml version="1.0" encoding="UTF-8"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/></Types>"""),
            ("_rels/.rels", $"""<?xml version="1.0" encoding="UTF-8"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="{Rel}/officeDocument" Target="xl/workbook.xml"/></Relationships>"""),
            ("xl/workbook.xml", $"""<?xml version="1.0" encoding="UTF-8"?><workbook xmlns="{Main}" xmlns:r="{Rel}"><sheets><sheet name="Ҳисобот" sheetId="1" r:id="rId1"/></sheets></workbook>"""),
            ("xl/_rels/workbook.xml.rels", $"""<?xml version="1.0" encoding="UTF-8"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="{Rel}/worksheet" Target="worksheets/sheet1.xml"/></Relationships>"""),
            ("xl/worksheets/sheet1.xml", $"""<?xml version="1.0" encoding="UTF-8"?><worksheet xmlns="{Main}"><sheetData><row r="1"><c r="A1" t="inlineStr"><is><t>Қорақалпоғистон</t></is></c><c r="B1"><v>2019</v></c></row><row r="2"><c r="A2" t="inlineStr"><is><t>Ўзбекистон</t></is></c><c r="B2"><v>35</v></c></row></sheetData></worksheet>"""));
        return file;
    }

    internal static string WordDocument(string folder, string name = "Letter.docx")
    {
        var file = Path.Combine(folder, name);
        Zip(file,
            ("[Content_Types].xml", """<?xml version="1.0" encoding="UTF-8"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/></Types>"""),
            ("_rels/.rels", """<?xml version="1.0" encoding="UTF-8"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/></Relationships>"""),
            ("word/document.xml", """<?xml version="1.0" encoding="UTF-8"?><w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body><w:p><w:r><w:rPr><w:b/></w:rPr><w:t>Hisobot</w:t></w:r></w:p><w:p><w:r><w:t>Karvon reads this letter.</w:t></w:r></w:p></w:body></w:document>"""));
        return file;
    }

    [Fact]
    public void Documents_are_shown_as_their_pages_and_text_stays_in_the_editor()
    {
        foreach (var file in new[] { "a.pdf", "a.docx", "a.doc", "a.xlsx", "a.xls", "a.ods", "a.pptx", "a.ppt", "a.odp", "a.pages", "a.numbers", "a.key", "a.vsdx", "a.epub", "A.XLSX" })
            Assert.True(Documents.Documents.Shows(file), file);
        foreach (var file in new[] { "a.csv", "a.md", "a.html", "a.txt", "a.png", "a.svg", "a.cs", "a.json" })
            Assert.False(Documents.Documents.Shows(file), file);
        Assert.Equal("Excel", Documents.Documents.KindOf("a.xlsx", "XLSX"));
        Assert.Equal("PowerPoint", Documents.Documents.KindOf("a.ppt", "PPT"));
        Assert.Equal("PAGES", Documents.Documents.KindOf("a.pages", "PAGES"));
    }

    [Fact]
    public void A_package_with_MuCrafts_library_apart_has_it_found_there()
    {
        // Windows' packages: MuCraft.dll and the native mucraft.dll are one file by their names there.
        var package = Directory.CreateTempSubdirectory("karvon-package-").FullName;
        File.WriteAllText(Path.Combine(package, "MuCraft.dll"), "");
        Assert.Null(MuCraftLibrary.In(package));
        var native = Path.Combine(Directory.CreateDirectory(Path.Combine(package, "native")).FullName, "mucraft.dll");
        File.WriteAllText(native, "");
        Assert.Equal(native, MuCraftLibrary.In(package));
        Directory.Delete(package, recursive: true);
    }

    [Fact]
    public async Task Claude_turns_any_document_into_a_pdf_pictures_or_text()
    {
        var folder = Directory.CreateTempSubdirectory("karvon-convert-").FullName;
        Workbook(folder);
        WordDocument(folder);
        using var sessions = new DocumentSessions(_ => throw new InvalidOperationException("No engine is needed to convert."));
        var convert = DocumentClaudeTools.Create(sessions, () => folder).Single(t => t.Name == "document_convert");

        // Pictures, seen: reading, asked of no one.
        Assert.Equal(ToolAccess.Read, convert.Plan(Input(new { path = "Report.xlsx" })).Access);
        var pictures = await convert.CallAsync(Input(new { path = "Report.xlsx" }), default);
        Assert.False(pictures.IsError, pictures.Text);
        Assert.StartsWith("Report.xlsx (XLSX): its 1 page(s), at 110 dpi.", pictures.Text);
        var png = Convert.FromBase64String(Assert.Single(pictures.Images!).Data);
        Assert.Equal([0x89, (byte)'P', (byte)'N', (byte)'G'], png[..4]);

        // Its text, Cyrillic and all.
        var text = await convert.CallAsync(Input(new { path = "Report.xlsx", to = "text" }), default);
        Assert.Contains("Қорақалпоғистон", text.Text);
        Assert.Contains("Ўзбекистон", text.Text);
        Assert.Contains("Karvon reads this letter.", (await convert.CallAsync(Input(new { path = "Letter.docx", to = "markdown" }), default)).Text);

        // A PDF: written beside it, asked first.
        var plan = convert.Plan(Input(new { path = "Report.xlsx", to = "pdf" }));
        Assert.Equal((ToolAccess.Write, "Write Report.pdf from Report.xlsx?"), (plan.Access, plan.Question));
        var pdf = await convert.CallAsync(Input(new { path = "Report.xlsx", to = "pdf" }), default);
        Assert.StartsWith($"Wrote {Path.Combine(folder, "Report.pdf")} (XLSX, 1 page(s), ", pdf.Text);
        Assert.Equal("%PDF", Encoding.ASCII.GetString(File.ReadAllBytes(Path.Combine(folder, "Report.pdf"))[..4]));
        // Pictures written: asked first too.
        Assert.Equal(ToolAccess.Write, convert.Plan(Input(new { path = "Report.pdf", output = "out/page.png" })).Access);
        Assert.StartsWith("Wrote ", (await convert.CallAsync(Input(new { path = "Report.pdf", output = "out/page.png" }), default)).Text);
        Assert.True(File.Exists(Path.Combine(folder, "out", "page.png")));

        // What is not there, or a page it has not.
        Assert.True((await convert.CallAsync(Input(new { path = "Nowhere.xlsx" }), default)).IsError);
        var beyond = await convert.CallAsync(Input(new { path = "Report.xlsx", pages = "3" }), default);
        Assert.Equal("'3' is not among its 1 page(s).", beyond.Text);
        Assert.NotNull(convert.Refusal(Input(new { path = "secrets.env" })) ?? convert.Refusal(Input(new { path = Path.Combine(Karvon.Services.Settings.ConfigDirectory, "vault.db") })));
    }

    [Fact]
    public void A_selection_of_pages_counts_from_one()
    {
        Assert.Equal([0, 1, 2, 6], DocumentPages("1-3,7", 9));
        Assert.Equal([7, 8], DocumentPages("8-", 9));
        Assert.Equal([0, 1], DocumentPages("-2", 9));
        Assert.Equal([8], DocumentPages("last", 9));
        Assert.Equal([0, 2, 4], DocumentPages("odd", 5));
        Assert.Equal([1, 3], DocumentPages("even", 5));
        Assert.Throws<InvalidOperationException>(() => DocumentPages("x", 5));
    }

    [Fact]
    public async Task A_password_protected_pdf_is_converted_with_the_password_the_user_gives_which_Claude_never_sees()
    {
        var folder = Directory.CreateTempSubdirectory("karvon-convert-locked-").FullName;
        using (var open = MuCraft.Document.Open(Workbook(folder)))
        {
            var encrypt = new MuCraft.Operation("encrypt");
            encrypt["userPassword"] = "right one";
            using var pdf = MuCraft.Document.Open(open.ToPdf(), "Plain.pdf");
            using var locked = pdf.Apply(encrypt);
            locked.Save(Path.Combine(folder, "Locked.pdf"));
        }
        List<string?> problems = [];
        var answers = new Queue<string?>(["wrong", "right one"]);
        using var sessions = new DocumentSessions(_ => throw new InvalidOperationException("No engine is needed to convert."))
        {
            AskPassword = (_, problem, _) =>
            {
                problems.Add(problem);
                return Task.FromResult(answers.Dequeue());
            },
        };
        var convert = DocumentClaudeTools.Create(sessions, () => folder).Single(t => t.Name == "document_convert");
        var text = await convert.CallAsync(Input(new { path = "Locked.pdf", to = "text" }), default);
        Assert.Contains("Ўзбекистон", text.Text);
        Assert.Equal([null, "That password does not open it."], problems);
        Assert.DoesNotContain("right one", text.Text);

        // Not given: not opened.
        sessions.AskPassword = (_, _, _) => Task.FromResult<string?>(null);
        var refused = await convert.CallAsync(Input(new { path = "Locked.pdf", to = "text" }), default);
        Assert.Equal("Locked.pdf is protected with a password, which the user did not give.", refused.Text);
    }

    [AvaloniaFact]
    public async Task Word_Excel_and_PDF_files_open_in_Karvon_drawn_by_MuCraft_and_drawn_again_when_they_change()
    {
        var folder = Directory.CreateTempSubdirectory("karvon-preview-mucraft-").FullName;
        Workbook(folder);
        WordDocument(folder);
        using (var document = MuCraft.Document.Open(Path.Combine(folder, "Report.xlsx")))
            document.Save(Path.Combine(folder, "Report.pdf"));
        var vm = NewViewModel();
        var module = vm.Module<DocumentsModule>()!;
        // No engine is downloaded for what is only shown.
        module.Engines = _ => throw new InvalidOperationException("A preview needs no engine.");
        var main = new MainWindow { DataContext = vm, Width = 1400, Height = 900 };
        main.Show();
        async Task<DocumentPreviewTab> Open(string file)
        {
            vm.OpenDocument(Path.Combine(folder, file));
            var tab = Assert.IsType<DocumentPreviewTab>(vm.ActiveDocument);
            await WaitUntil(() => tab.Pages.Count > 0 && tab.Pages[0].Image is not null, TimeSpan.FromSeconds(20));
            Assert.True(tab.Pages[0].Image is not null, tab.Status);
            return tab;
        }
        try
        {
            var excel = await Open("Report.xlsx");
            Assert.Equal(("Report.xlsx", "Excel", "1 page"), (excel.Title, excel.KindText, excel.Status));
            // Claude is told the user has it open, as an editor's file.
            Assert.Equal(Path.Combine(folder, "Report.xlsx"), ((Karvon.Modules.IWorkbench)vm).ActiveEditorSelection()?.FilePath);
            var word = await Open("Letter.docx");
            Assert.Equal("Word", word.KindText);
            var pdf = await Open("Report.pdf");
            Assert.Equal("PDF", pdf.KindText);
            Snapshot(main, "documents-mucraft-pdf");

            // Written again while it is shown (Claude saved it): drawn again, from what it is now.
            var before = pdf.Pages[0].Image;
            using (var document = MuCraft.Document.Open(Path.Combine(folder, "Letter.docx")))
                File.WriteAllBytes(Path.Combine(folder, "Report.pdf"), document.ToPdf());
            await WaitUntil(() => pdf.Pages.Count > 0 && pdf.Pages[0].Image is { } image && image != before, TimeSpan.FromSeconds(20));
            Assert.NotSame(before, pdf.Pages[0].Image);

            // Gone from the disk: read again, it says so in its tab.
            File.Delete(Path.Combine(folder, "Letter.docx"));
            await word.LoadAsync();
            Assert.StartsWith("Letter.docx could not be shown: ", word.Status);
        }
        finally
        {
            main.Close();
        }
    }
}
