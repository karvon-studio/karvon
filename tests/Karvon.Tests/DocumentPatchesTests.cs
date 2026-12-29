using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Karvon.Tests;

/// <summary>
/// What Karvon's patches of the engines (native/documents/patches) are for, through Claude's document tools: one that is
/// lost when an engine moves to a newer commit fails here. With the engines themselves, when built.
/// </summary>
public class DocumentPatchesTests
{
    static string Part(string file, string name)
    {
        using var zip = ZipFile.OpenRead(file);
        using var reader = new StreamReader(zip.GetEntry(name)!.Open());
        return reader.ReadToEnd();
    }

    static void Zip(string file, params (string Name, string Text)[] parts)
    {
        using var zip = ZipFile.Open(file, ZipArchiveMode.Create);
        foreach (var (name, text) in parts)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open());
            writer.Write("""<?xml version="1.0" encoding="UTF-8"?>""" + text);
        }
    }

    static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement;

    static Task<string> Excel(DocumentToolsTests.Live live, string command, object parameters) =>
        live.Engine(1, "execute_command", new { command, @params = parameters });

    static Task<string> Word(DocumentToolsTests.Live live, string command, object? parameters = null) =>
        live.Engine(1, "execute", new { command, @params = parameters ?? new { } });

    [Fact]
    public async Task Excel_formats_the_named_cells_as_asked_in_one_undo_step()
    {
        using var live = DocumentToolsTests.Engines();
        await live.CallAsync("document_open", new { kind = "excel" });
        await live.Engine(1, "write_range", new { range = "A1", values = new[] { new[] { "Title", "x" }, ["y", "z"] } });
        await Excel(live, "home.alignCenter", new { range = "A1" });
        await live.Engine(1, "select", new { range = "A1" });

        // The selected cell is centered already: that took the alignment of the others away.
        await live.Engine(1, "format_range", new { range = "B1:B2", horizontalAlign = "center", bold = true, fillColor = "#FFFF00" });
        string Style(string cell) => Json(cell).GetProperty("style").GetRawText();
        Assert.Contains("center", Style(await live.Engine(1, "get_cell", new { cell = "B2" })), StringComparison.OrdinalIgnoreCase);
        await Excel(live, "edit.undo", new { });
        var undone = Style(await live.Engine(1, "get_cell", new { cell = "B2" }));
        Assert.DoesNotContain("center", undone, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("FFFF00", undone, StringComparison.OrdinalIgnoreCase);

        // Asked twice, still on.
        await Excel(live, "home.bold", new { range = "B1" });
        await Excel(live, "home.bold", new { range = "B1" });
        Assert.Contains("\"bold\":true", Style(await live.Engine(1, "get_cell", new { cell = "B1" })).Replace(" ", ""));
    }

    [Fact]
    public async Task Excel_reads_dates_with_dots_day_first_and_says_what_a_merge_empties()
    {
        using var live = DocumentToolsTests.Engines();
        await live.CallAsync("document_open", new { kind = "excel" });
        await live.Engine(1, "write_range", new { range = "A1", values = new[] { new[] { "05.04.2026", "13.04.2026" } } });
        Assert.Contains("8", await live.Engine(1, "evaluate_formula", new { formula = "=B1-A1" }));
        Assert.Contains("4", await live.Engine(1, "evaluate_formula", new { formula = "=MONTH(A1)" }));

        await live.Engine(1, "write_range", new { range = "D1", values = new[] { new[] { "one", "two" }, ["three", "four"] } });
        var merged = Json(await Excel(live, "home.mergeCells", new { range = "D1:E2" }));
        Assert.Equal(["E1", "D2", "E2"], merged.GetProperty("cleared").EnumerateArray().Select(c => c.GetString()));
        await Excel(live, "home.mergeCenter", new { range = "A5:B5" });
        Assert.Contains("\"unmerged\"", await Excel(live, "home.mergeCenter", new { range = "A5:B5" }));

        // Uzbek and Russian by their alphabets, not by their codes.
        await live.Engine(1, "write_range", new { range = "G1", values = new[] { new[] { "Ҳосил" }, ["Янги"], ["Қовун"], ["Ёнғоқ"], ["Ғоз"], ["Гул"], ["Ўрик"], ["Узум"], ["Кино"] } });
        await Excel(live, "data.sortAscending", new { range = "G1:G9", header = false });
        var sorted = Regex.Matches(await live.Engine(1, "read_range", new { range = "G1:G9" }), @"\p{IsCyrillic}+").Select(m => m.Value).Distinct();
        Assert.Equal(["Гул", "Ғоз", "Ёнғоқ", "Кино", "Қовун", "Узум", "Ўрик", "Ҳосил", "Янги"], sorted);
    }

    [Fact]
    public async Task Excel_keeps_the_rows_and_the_paper_of_a_file_and_draws_its_charts_in_color()
    {
        using var live = DocumentToolsTests.Engines();
        const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        const string Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        Zip(live.At("Rows.xlsx"),
            ("[Content_Types].xml", """<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/><Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/></Types>"""),
            ("_rels/.rels", $"""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="{Rel}/officeDocument" Target="xl/workbook.xml"/></Relationships>"""),
            ("xl/workbook.xml", $"""<workbook xmlns="{Main}" xmlns:r="{Rel}"><sheets><sheet name="Data" sheetId="1" r:id="rId1"/></sheets></workbook>"""),
            ("xl/_rels/workbook.xml.rels", $"""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="{Rel}/worksheet" Target="worksheets/sheet1.xml"/><Relationship Id="rId2" Type="{Rel}/styles" Target="styles.xml"/></Relationships>"""),
            ("xl/styles.xml", $"""<styleSheet xmlns="{Main}"><fonts count="1"><font><sz val="11"/><name val="Calibri"/></font></fonts><fills count="2"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill></fills><borders count="1"><border/></borders><cellStyleXfs count="1"><xf/></cellStyleXfs><cellXfs count="2"><xf/><xf applyAlignment="1"><alignment wrapText="1"/></xf></cellXfs></styleSheet>"""),
            ("xl/worksheets/sheet1.xml", $"""<worksheet xmlns="{Main}"><cols><col min="1" max="1" width="6" customWidth="1"/></cols><sheetData><row r="1" ht="30"><c r="A1" s="1" t="inlineStr"><is><t>A long text in a narrow column, on many lines</t></is></c></row><row r="2"><c r="A2" t="inlineStr"><is><t>Jan</t></is></c><c r="B2"><v>3</v></c></row><row r="3"><c r="A3" t="inlineStr"><is><t>Feb</t></is></c><c r="B3"><v>5</v></c></row></sheetData></worksheet>"""));
        await live.CallAsync("document_open", new { path = "Rows.xlsx" });
        await live.Engine(1, "set_cell", new { cell = "C5", input = "new" });
        await live.Engine(1, "insert_chart", new { range = "A2:B3", type = "column" });
        await live.CallAsync("document_save", new { document = 1 });
        var sheet = Part(live.At("Rows.xlsx"), "xl/worksheets/sheet1.xml");
        Assert.Matches(@"<row r=""1""[^>]* ht=""30""", sheet);
        Assert.DoesNotMatch("""paperSize="1"(?!\d)""", sheet);
        Assert.DoesNotContain("""<c:style val="1"/>""", Part(live.At("Rows.xlsx"), "xl/charts/chart1.xml"));
    }

    [Fact]
    public async Task Excel_keeps_a_chart_as_another_program_made_it_with_the_values_of_now()
    {
        using var live = DocumentToolsTests.Engines();
        await live.CallAsync("document_open", new { kind = "excel" });
        await live.Engine(1, "write_range", new { range = "A1", values = new object[] { new object[] { "Month", "Sum" }, new object[] { "Jan", 3 }, new object[] { "Feb", 5 } } });
        await live.Engine(1, "insert_chart", new { range = "A1:B3", type = "column", title = "Sales" });
        await live.CallAsync("document_save", new { document = 1, path = "Chart.xlsx" });
        // What GridCraft knows nothing of: the background of the chart.
        const string Background = """<c:spPr><a:solidFill><a:srgbClr val="ABCDEF"/></a:solidFill></c:spPr>""";
        var chart = Part(live.At("Chart.xlsx"), "xl/charts/chart1.xml").Replace("</c:chartSpace>", Background + "</c:chartSpace>");
        using (var zip = ZipFile.Open(live.At("Chart.xlsx"), ZipArchiveMode.Update))
        {
            zip.GetEntry("xl/charts/chart1.xml")!.Delete();
            using var writer = new StreamWriter(zip.CreateEntry("xl/charts/chart1.xml").Open());
            writer.Write(chart);
        }

        await live.CallAsync("document_open", new { path = "Chart.xlsx" });
        await live.Engine(2, "set_cell", new { cell = "B2", input = "77" });
        await live.CallAsync("document_save", new { document = 2 });
        var saved = Part(live.At("Chart.xlsx"), "xl/charts/chart1.xml");
        Assert.Contains(Background, saved);
        Assert.Contains("<c:v>77</c:v>", saved);
        Assert.DoesNotContain("<c:v>3</c:v>", saved);

        // With another row above it is another chart: its cells are the ones that moved.
        await live.Engine(2, "execute_command", new { command = "home.insertRows", @params = new { rows = "1" } });
        await live.CallAsync("document_save", new { document = 2 });
        Assert.Contains("$B$3:$B$4", Part(live.At("Chart.xlsx"), "xl/charts/chart1.xml"));
    }

    [Fact]
    public async Task Word_keeps_what_a_file_has_when_one_word_of_it_changes()
    {
        using var live = DocumentToolsTests.Engines();
        const string W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        const string Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        Zip(live.At("Form.docx"),
            ("[Content_Types].xml", """<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/></Types>"""),
            ("_rels/.rels", $"""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="{Rel}/officeDocument" Target="word/document.xml"/></Relationships>"""),
            ("word/_rels/document.xml.rels", $"""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="{Rel}/hyperlink" Target="https://example.com/" TargetMode="External"/></Relationships>"""),
            ("word/document.xml", $"""
                <w:document xmlns:w="{W}" xmlns:r="{Rel}" xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006" xmlns:wp="http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing" xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main" xmlns:wps="http://schemas.microsoft.com/office/word/2010/wordprocessingShape"><w:body>
                <w:p><w:r><w:t>First</w:t></w:r></w:p>
                <w:p><w:hyperlink r:id="rId1" w:tooltip="Read this"><w:r><w:t>link</w:t></w:r></w:hyperlink></w:p>
                <w:p><w:r><w:drawing><wp:anchor distT="0" distB="0" distL="0" distR="0" simplePos="0" relativeHeight="1" behindDoc="0" locked="0" layoutInCell="1" allowOverlap="1"><wp:simplePos x="0" y="0"/><wp:positionH relativeFrom="column"><wp:posOffset>0</wp:posOffset></wp:positionH><wp:positionV relativeFrom="paragraph"><wp:posOffset>0</wp:posOffset></wp:positionV><wp:extent cx="1800000" cy="720000"/><wp:wrapNone/><wp:docPr id="1" name="Box"/><a:graphic><a:graphicData uri="http://schemas.microsoft.com/office/word/2010/wordprocessingShape"><wps:wsp><wps:cNvSpPr txBox="1"/><wps:spPr><a:xfrm><a:off x="0" y="0"/><a:ext cx="1800000" cy="720000"/></a:xfrm><a:prstGeom prst="roundRect"><a:avLst/></a:prstGeom></wps:spPr><wps:txbx><w:txbxContent><w:p><w:r><w:t>boxed</w:t></w:r></w:p></w:txbxContent></wps:txbx><wps:bodyPr/></wps:wsp></a:graphicData></a:graphic></wp:anchor></w:drawing></w:r></w:p>
                <w:tbl><w:tblPr><w:tblW w:w="0" w:type="auto"/></w:tblPr><w:tblGrid><w:gridCol w:w="3000"/></w:tblGrid><w:tr><w:tc><w:tcPr><w:tcW w:w="3000" w:type="dxa"/><w:shd w:val="pct50" w:color="000000" w:fill="FFFFFF"/></w:tcPr><w:p><w:r><w:t>gray</w:t></w:r></w:p></w:tc></w:tr></w:tbl>
                <w:p/>
                <w:sectPr><w:pgSz w:w="11906" w:h="16838"/><w:pgMar w:top="1134" w:right="1134" w:bottom="1134" w:left="1134" w:header="709" w:footer="709" w:gutter="0"/><w:pgBorders w:offsetFrom="page"><w:top w:val="single" w:sz="8" w:space="24" w:color="auto"/></w:pgBorders></w:sectPr></w:body></w:document>
                """));
        await live.CallAsync("document_open", new { path = "Form.docx" });
        await Word(live, "edit.replaceAll", new { text = "First", with = "Second" });
        await live.CallAsync("document_save", new { document = 1 });
        var saved = Part(live.At("Form.docx"), "word/document.xml");
        Assert.Contains("Second", saved);
        Assert.Contains("w:tooltip=\"Read this\"", saved);
        Assert.Contains("prst=\"roundRect\"", saved);
        Assert.Contains("w:offsetFrom=\"page\"", saved);
        // The pattern may go, what it looks like not: black over half of the white.
        Assert.Matches("""w:shd [^>]*(w:val="pct50"|w:fill="(7F7F7F|808080)")""", saved);
    }

    [Fact]
    public async Task Word_puts_a_header_on_every_section_and_in_rtf_and_keeps_inner_borders()
    {
        using var live = DocumentToolsTests.Engines();
        await live.CallAsync("document_open", new { kind = "word" });
        await live.Engine(1, "type_text", new { text = "one" });
        await Word(live, "layout.break", new { kind = "nextPage" });
        await live.Engine(1, "type_text", new { text = "two" });
        await Word(live, "insert.header", new { text = "KARVON" });
        await Word(live, "insert.pageNumber", new { position = "bottom" });
        await live.CallAsync("document_save", new { document = 1, path = "Sections.docx" });
        // The first section has it, and the second goes on with it.
        Assert.Matches(@"(?s)<w:headerReference.*<w:sectPr", Part(live.At("Sections.docx"), "word/document.xml"));
        await live.CallAsync("document_save", new { document = 1, path = "Sections.rtf" });
        var rtf = File.ReadAllText(live.At("Sections.rtf"));
        Assert.Matches(@"\\header[a-z]*\b[^{}]*(\{[^{}]*)*KARVON", rtf);
        // The number of each page, not the first one's.
        Assert.Matches(@"(?s)\\footer.*\\fldinst\{PAGE", rtf);

        await live.CallAsync("document_close", new { document = 1 });
        await live.CallAsync("document_open", new { kind = "word" });
        await live.Engine(2, "execute", new { command = "insert.table", @params = new { rows = 2, cols = 2 } });
        await live.Engine(2, "execute", new { command = "table.borders", @params = new { kind = "outside", width = 2.25 } });
        await live.CallAsync("document_save", new { document = 2, path = "Table.docx" });
        Assert.DoesNotMatch(@"<w:insideH [^>]*w:val=""(nil|none)""", Part(live.At("Table.docx"), "word/document.xml"));
    }

    [Fact]
    public async Task Word_refuses_a_place_that_is_not_there_undoes_a_batch_at_once_and_writes_notes_to_markdown()
    {
        using var live = DocumentToolsTests.Engines();
        await live.CallAsync("document_open", new { kind = "word" });
        await live.Engine(1, "type_text", new { text = "text" });
        Assert.Contains("no paragraph at `anchor`", await live.Fails("document_call", new
        {
            document = 1, tool = "execute", arguments = new { command = "select.range", @params = new { anchor = new { block = 40, off = 0 }, focus = new { block = 0, off = 1 } } },
        }));

        await live.Engine(1, "batch", new { commands = new object[] { new { command = "text.insert", @params = new { text = " a" } }, new { command = "text.newParagraph", @params = new { } }, new { command = "text.insert", @params = new { text = "b" } } } });
        Assert.Contains("text a", await live.Engine(1, "get_text"));
        await Word(live, "edit.undo");
        Assert.Contains("""{"text":"text"}""", await live.Engine(1, "get_text"));

        await Word(live, "references.footnote", new { text = "Where it is from" });
        await live.CallAsync("document_save", new { document = 1, path = "Notes.md" });
        var markdown = File.ReadAllText(live.At("Notes.md"));
        Assert.Contains("[^1]", markdown);
        Assert.Contains("[^1]: Where it is from", markdown);
    }

    [Fact]
    public async Task Word_has_as_many_lines_on_a_page_without_Offices_fonts()
    {
        using var live = DocumentToolsTests.Engines();
        await live.CallAsync("document_open", new { kind = "word" });
        // What inspect_document counts and what the preview and document_convert draw, a line more each time: where the
        // second page begins depends on how high a line of Aptos is, not on the font in its place.
        for (var lines = 1; lines <= 40; lines++)
        {
            await live.Engine(1, "type_text", new { text = lines == 1 ? "Line" : "\nLine", paragraphs = true });
            var pages = Json(await live.Engine(1, "inspect_document")).GetProperty("pages").GetInt32();
            await live.CallAsync("document_save", new { document = 1, path = $"Lines{lines}.docx" });
            using var drawn = MuCraft.Document.Open(live.At($"Lines{lines}.docx"));
            Assert.True(drawn.PageCount == pages, $"{lines} lines: {pages} pages, drawn on {drawn.PageCount}");
        }
        Assert.Equal(2, Json(await live.Engine(1, "inspect_document")).GetProperty("pages").GetInt32());
    }

    [Fact]
    public async Task PowerPoint_saves_shrunk_text_shrunk_and_says_when_a_layout_has_no_place_for_it()
    {
        using var live = DocumentToolsTests.Engines();
        await live.CallAsync("document_open", new { kind = "powerpoint" });
        var body = string.Join('\n', Enumerable.Range(1, 14).Select(i => $"Line {i}: a long line of a slide, long enough to go over to the next one of its box"));
        await live.Engine(1, "add_slide", new { layout = "titleAndContent", title = "Much", body });
        await live.CallAsync("document_save", new { document = 1, path = "Much.pptx" });
        Assert.Contains("fontScale=", string.Concat(new[] { 1, 2 }.Select(i => Try(live.At("Much.pptx"), $"ppt/slides/slide{i}.xml"))));

        Assert.Contains("title", await live.Fails("document_call", new { document = 1, tool = "add_slide", arguments = new { layout = "blank", title = "Lost" } }));

        // A master's own shapes, and one step back for a shape with its text and color.
        Assert.Contains("sldNum", await live.Engine(1, "inspect_slide", new { master = 0 }));
        int Shapes(string slide) => Json(slide).GetProperty("shapes").GetArrayLength();
        var before = Shapes(await live.Engine(1, "inspect_slide"));
        await live.Engine(1, "add_shape", new { preset = "rect", x = 10, y = 10, w = 80, h = 40, text = "x", fill = "#FF0000" });
        Assert.Equal(before + 1, Shapes(await live.Engine(1, "inspect_slide")));
        await live.Engine(1, "run_command", new { command = "edit.undo", @params = new { } });
        Assert.Equal(before, Shapes(await live.Engine(1, "inspect_slide")));

        static string Try(string file, string name)
        {
            using var zip = ZipFile.OpenRead(file);
            return zip.GetEntry(name) is null ? "" : Part(file, name);
        }
    }
}
