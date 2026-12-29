using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Karvon.Claude;
using Karvon.Documents;

namespace Karvon.Tests;

/// <summary>
/// What Karvon's document tools do around the engines: a command's wrong parameter refused rather than run on the selection,
/// a file changed meanwhile not written over, a .csv saved as it was. The last ones with the engines themselves, when built.
/// </summary>
public class DocumentToolsTests
{
    static JsonElement Input(object value) => JsonSerializer.SerializeToElement(value);

    static readonly Dictionary<string, string> Commands = new()
    {
        ["edit.clearContents"] = "{range?}",
        ["home.deleteRows"] = "{rows?}",
        ["home.bold"] = "{range?, on?: bool}",
        ["home.alignCenter"] = "{range?}",
        ["insert.pivotTable"] = "{source?: \"Sheet1!A1:E200\", rows?: [field], values?: [field]}",
        ["edit.find"] = "{\"text\": string, \"matchCase\"?: bool}",
        ["edit.replaceAll"] = "{\"text\": string, \"with\": string (^p ^t), …options of edit.find}",
        ["format.bold"] = "{on?: bool}",
        ["shape.fill"] = "{color?, ids?}",
        ["view.ruler"] = "{}",
    };

    static string? Problem(DocumentKind kind, string command, string parameters, out JsonObject call)
    {
        call = new JsonObject { ["command"] = command, ["params"] = JsonNode.Parse(parameters) };
        return DocumentCommands.Problem(kind, kind.Commands!.Value.Tool, call, Commands);
    }

    static string? Problem(DocumentKind kind, string command, string parameters) => Problem(kind, command, parameters, out _);

    [Fact]
    public void A_parameter_a_command_does_not_have_is_refused_with_the_ones_it_has()
    {
        Assert.Equal("edit.clearContents takes no 'cells', and without it would act on what is selected: nothing was done. Its params: {range?}.",
            Problem(DocumentKind.Excel, "edit.clearContents", """{"cells":"A1"}"""));
        Assert.Null(Problem(DocumentKind.Excel, "edit.clearContents", """{"range":"A1"}"""));
        Assert.Null(Problem(DocumentKind.Excel, "edit.clearContents", """{"cell":"A1","sheet":"Data"}"""));

        // PowerPoint's text formatting works on the selected shapes: the ids it was given went to another shape.
        Assert.EndsWith("select them first (the select tool), then call it without the ids.", Problem(DocumentKind.Slides, "format.bold", """{"on":true,"ids":[7]}"""));
        Assert.Null(Problem(DocumentKind.Slides, "shape.fill", """{"color":"#FF0000","id":7}"""));

        // Word: the options of the command it refers to are its own; a replacement left out deletes what is found.
        Assert.Null(Problem(DocumentKind.Word, "edit.replaceAll", """{"text":"a","with":"","matchCase":true}"""));
        Assert.Contains("takes no 'replace'", Problem(DocumentKind.Word, "edit.replaceAll", """{"text":"a","replace":"b"}"""));
        Assert.Contains("needs 'with'", Problem(DocumentKind.Word, "edit.replaceAll", """{"text":"a"}"""));
        Assert.Null(Problem(DocumentKind.Word, "view.ruler", """{"value":true}"""));

        // A command Karvon does not know is the engine's to answer.
        Assert.Null(Problem(DocumentKind.Word, "no.such", """{"x":1}"""));
    }

    [Fact]
    public void Places_in_a_sheet_are_text_and_what_can_only_mean_one_thing_is_set_right()
    {
        Assert.Null(Problem(DocumentKind.Excel, "edit.clearContents", """{"range":["A1:B2","D4"]}""", out var list));
        Assert.Equal("A1:B2,D4", list["params"]!["range"]!.GetValue<string>());
        Assert.Null(Problem(DocumentKind.Excel, "home.deleteRows", """{"rows":3}""", out var row));
        Assert.Equal("3", row["params"]!["rows"]!.GetValue<string>());
        Assert.Contains("'range' is text", Problem(DocumentKind.Excel, "edit.clearContents", """{"range":{"from":"A1"}}"""));
        // A PivotTable's rows are a list of fields.
        Assert.Null(Problem(DocumentKind.Excel, "insert.pivotTable", """{"rows":["Region"]}""", out var pivot));
        Assert.IsType<JsonArray>(pivot["params"]!["rows"]);
    }

    [Fact]
    public void A_style_asked_for_named_cells_is_put_on_them_not_switched()
    {
        Assert.Null(Problem(DocumentKind.Excel, "home.bold", """{"range":"A1:C1"}""", out var bold));
        Assert.True(bold["params"]!["on"]!.GetValue<bool>());
        Assert.Null(Problem(DocumentKind.Excel, "home.alignCenter", """{"cell":"A1"}""", out var centered));
        Assert.True(centered["params"]!["on"]!.GetValue<bool>());
        // Said, or of what is selected: as the button does.
        Assert.Null(Problem(DocumentKind.Excel, "home.bold", """{"range":"A1:C1","on":false}""", out var off));
        Assert.False(off["params"]!["on"]!.GetValue<bool>());
        Assert.Null(Problem(DocumentKind.Excel, "home.bold", "{}", out var selected));
        Assert.Empty(selected["params"]!.AsObject());
    }

    [Fact]
    public void A_batch_with_one_wrong_command_runs_none_of_them()
    {
        var batch = JsonNode.Parse("""{"commands":[{"command":"format.bold","params":{"on":true}},{"command":"format.bold","params":{"value":true}}]}""")!.AsObject();
        var problem = DocumentCommands.Problem(DocumentKind.Slides, "batch", batch, Commands);
        Assert.StartsWith("Command 2 of 2: format.bold takes no 'value'", problem);
        Assert.EndsWith("None of them ran.", problem);
    }

    [Fact]
    public void Columns_of_numbers_alone_become_numbers_when_they_are_written_the_same_again()
    {
        IReadOnlyList<IReadOnlyList<string?>> rows =
        [
            ["Code", "Price", "Count", "Id", "Version", "Date", "Mixed"],
            ["00123", "12.50", "5", "12345678901234", "1.9", "05.04.2026", "7"],
            ["00045", "7.25", null, "31234567890123", "1.10", "2026-04-05", "n/a"],
            ["17", "0.00", "-1000", "5", "2.0", "1-2", "8"],
        ];
        Assert.Equal([(1, "0.00"), (2, "General")], CsvFile.NumberColumns(rows).Select(c => (c.Index, c.Format)));
        Assert.Equal([5d, null, -1000d], CsvFile.NumberColumns(rows)[1].Values);
        Assert.Equal(1, CsvFile.NumberColumns(rows)[0].FirstRow);
        // Without a heading the first row is numbers too.
        Assert.Equal(0, Assert.Single(CsvFile.NumberColumns([["1"], ["2"]])).FirstRow);
        Assert.Empty(CsvFile.NumberColumns([]));
        Assert.Equal(["A", "Z", "AA", "AB"], new[] { 0, 25, 26, 27 }.Select(CsvFile.ColumnName));
    }

    [Fact]
    public void A_new_document_is_on_A4_unless_its_place_prints_on_Letter()
    {
        Assert.True(Paper.Letter("US", "America/New_York"));
        Assert.True(Paper.Letter("US", "UTC"));
        Assert.True(Paper.Letter("US", "Pacific Standard Time"));
        Assert.False(Paper.Letter("US", "Asia/Tashkent"));
        Assert.False(Paper.Letter("UZ", "Asia/Tashkent"));
        Assert.False(Paper.Letter("GB", "Europe/London"));
    }

    [Fact]
    public void A_file_that_does_not_open_is_said_with_what_to_do()
    {
        var folder = Directory.CreateTempSubdirectory("karvon-documents-problem-").FullName;
        try
        {
            string At(string name) => Path.Combine(folder, name);
            File.WriteAllText(At("Empty.xlsx"), "");
            File.WriteAllText(At("Broken.docx"), "PK not a package");
            File.Copy(DocumentConvertTests.Workbook(folder), At("Report.docx"));
            Assert.StartsWith("Empty.xlsx could not be opened: the file is empty (0 bytes).", DocumentProblem.Opening(DocumentKind.Excel, At("Empty.xlsx"), "x"));
            Assert.Equal("Report.docx could not be opened: it holds an Excel workbook, not what .docx says. Open a copy of it named Report.xlsx.",
                DocumentProblem.Opening(DocumentKind.Word, At("Report.docx"), "not a Word document: root element is ?:workbook"));
            var broken = DocumentProblem.Opening(DocumentKind.Word, At("Broken.docx"), "not a valid zip package: invalid Zip archive: Could not find EOCD");
            Assert.StartsWith("Broken.docx could not be opened: it is damaged, or is no Word file", broken);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // With the engines themselves.

    internal sealed class Live : IDisposable
    {
        readonly DocumentLibrary _library = new(DocumentsTests.BuiltLibrary()!);
        readonly DocumentSessions _sessions;
        readonly Dictionary<string, IClaudeTool> _tools;

        public string Folder { get; } = Directory.CreateTempSubdirectory("karvon-documents-tools-").FullName;

        public Live()
        {
            _sessions = new DocumentSessions(_ => Task.FromResult<IDocumentEngines>(_library));
            _tools = DocumentClaudeTools.Create(_sessions, () => Folder).ToDictionary(t => t.Name);
        }

        public string At(string name) => Path.Combine(Folder, name);

        /// <summary>The tool called as Karvon's server calls it: a refusal first.</summary>
        public async Task<ClaudeToolOutput> TryAsync(string tool, object input) =>
            _tools[tool].Refusal(Input(input)) is { } refused ? ClaudeToolOutput.Error(refused) : await _tools[tool].CallAsync(Input(input), default);

        public async Task<string> CallAsync(string tool, object input)
        {
            var output = await TryAsync(tool, input);
            Assert.False(output.IsError, output.Text);
            return output.Text;
        }

        public Task<string> Engine(int document, string tool, object? arguments = null) => CallAsync("document_call", new { document, tool, arguments = arguments ?? new { } });

        public async Task<string> Fails(string tool, object input)
        {
            var output = await TryAsync(tool, input);
            Assert.True(output.IsError, output.Text);
            return output.Text;
        }

        public void Dispose()
        {
            _sessions.Dispose();
            _library.Dispose();
            Directory.Delete(Folder, recursive: true);
        }
    }

    internal static Live Engines()
    {
        Assert.SkipUnless(DocumentsTests.BuiltLibrary() is not null, "Build native/documents (cargo build --release) or set KARVON_DOCUMENTS_LIBRARY to try the engines.");
        return new Live();
    }

    [Fact]
    public async Task A_document_does_not_write_over_what_something_else_wrote_in_its_file()
    {
        using var live = Engines();
        await live.CallAsync("document_open", new { kind = "excel" });
        await live.Engine(1, "set_cell", new { cell = "A1", input = "first" });
        await live.CallAsync("document_save", new { document = 1, path = "Report.xlsx" });
        // Its own saves are no change from outside.
        await live.Engine(1, "set_cell", new { cell = "A2", input = "second" });
        await live.CallAsync("document_save", new { document = 1 });

        // The same file open twice: the second save would lose the first one's work.
        await live.CallAsync("document_open", new { path = "Report.xlsx" });
        await live.Engine(1, "set_cell", new { cell = "A3", input = "third" });
        await live.CallAsync("document_save", new { document = 1 });
        await live.Engine(2, "set_cell", new { cell = "A4", input = "lost?" });
        Assert.StartsWith("Report.xlsx changed on disk since document 2 was opened", await live.Fails("document_save", new { document = 2 }));
        await live.CallAsync("document_open", new { path = "Report.xlsx" });
        Assert.Contains("third", await live.Engine(3, "read_range"));

        // To another path, or over it when it is said.
        await live.CallAsync("document_save", new { document = 2, path = "Copy.csv" });
        await live.CallAsync("document_save", new { document = 2, overwrite = true });
        await live.CallAsync("document_save", new { document = 2 });
    }

    [Fact]
    public async Task A_csv_opened_and_saved_holds_what_it_held()
    {
        using var live = Engines();
        const string Rows = "Code;Id;Date;Price;Count;Note\r\n00123;12345678901234;05.04.2026;12.50;5;1-2\r\n00045;31234567890123;25.04.2026;7.25;1000;\"a;b\"\r\n";
        File.WriteAllText(live.At("Codes.csv"), Rows);
        var opened = await live.CallAsync("document_open", new { path = "Codes.csv" });
        Assert.Contains("columns D, E hold numbers alone and are numbers.", opened);
        // The numbers are numbers: they add up.
        Assert.Contains("1005", await live.Engine(1, "evaluate_formula", new { formula = "=SUM(E2:E3)" }));
        await live.CallAsync("document_save", new { document = 1 });
        Assert.Equal(Rows, File.ReadAllText(live.At("Codes.csv")));

        // Windows-1251, as Excel writes it here: read right and saved so; a letter it has no byte for makes it UTF-8, and it is said.
        FileEncodings1251();
        var cyrillic = Encoding.GetEncoding(1251);
        File.WriteAllBytes(live.At("City.csv"), cyrillic.GetBytes("Шаҳар;1\r\nТошкент;2\r\n".Replace('ҳ', 'х')));
        Assert.Contains("It is in Windows-1251", await live.CallAsync("document_open", new { path = "City.csv" }));
        Assert.Contains("Тошкент", await live.Engine(2, "read_range"));
        await live.CallAsync("document_save", new { document = 2 });
        Assert.Contains("Тошкент", cyrillic.GetString(File.ReadAllBytes(live.At("City.csv"))));
        await live.Engine(2, "set_cell", new { cell = "A3", input = "Қарши" });
        Assert.EndsWith("It is in UTF-8 now: Windows-1251 has no Қ.", await live.CallAsync("document_save", new { document = 2 }));
        Assert.Contains("Қарши", File.ReadAllText(live.At("City.csv")));

        static void FileEncodings1251() => Karvon.Editor.FileEncodings.EnsureRegistered();
    }

    [Fact]
    public async Task A_wrong_parameter_leaves_the_document_as_it_was()
    {
        using var live = Engines();
        await live.CallAsync("document_open", new { kind = "excel" });
        await live.Engine(1, "set_cell", new { cell = "D4", input = "kept" });
        await live.Engine(1, "select", new { range = "D4" });
        Assert.Contains("takes no 'cells'", await live.Fails("document_call", new { document = 1, tool = "execute_command", arguments = new { command = "edit.clearContents", @params = new { cells = "A1" } } }));
        Assert.Contains("kept", await live.Engine(1, "read_range"));

        await live.CallAsync("document_open", new { kind = "word" });
        await live.Engine(2, "type_text", new { text = "one two one" });
        Assert.Contains("takes no 'replace'", await live.Fails("document_call", new { document = 2, tool = "execute", arguments = new { command = "edit.replaceAll", @params = new { text = "one", replace = "1" } } }));
        Assert.Contains("one two one", await live.Engine(2, "get_text"));
    }

    [Fact]
    public async Task The_tools_of_a_kind_are_listed_once_while_a_document_of_it_is_open()
    {
        using var live = Engines();
        Assert.Contains("- read_range: ", await live.CallAsync("document_open", new { kind = "excel" }));
        var second = await live.CallAsync("document_open", new { kind = "excel" });
        Assert.DoesNotContain("- read_range: ", second);
        Assert.EndsWith("Its tools are those of document 1 (document_tools lists them).", second);
        Assert.Contains("- read_range: ", await live.CallAsync("document_tools", new { document = 2 }));
        // Another kind has others; and with none open any more, they are listed again.
        Assert.Contains("- get_text: ", await live.CallAsync("document_open", new { kind = "word" }));
        await live.CallAsync("document_close", new { document = 1 });
        await live.CallAsync("document_close", new { document = 2 });
        Assert.Contains("- read_range: ", await live.CallAsync("document_open", new { kind = "excel" }));
    }

    [Fact]
    public async Task What_Claude_types_in_Word_stays_as_typed()
    {
        using var live = Engines();
        await live.CallAsync("document_open", new { kind = "word" });
        await live.Engine(1, "type_text", new { text = "salom\n---\nМЕн\nend", paragraphs = true });
        Assert.Contains("""{"text":"salom\n---\nМЕн\nend"}""", await live.Engine(1, "get_text"));
        // A document opened from its file too.
        await live.CallAsync("document_save", new { document = 1, path = "Letter.docx" });
        await live.CallAsync("document_open", new { path = "Letter.docx" });
        await live.Engine(2, "execute", new { command = "caret.docEnd" });
        await live.Engine(2, "type_text", new { text = "\nxayr\nx", paragraphs = true });
        Assert.Contains("xayr", await live.Engine(2, "get_text"));
    }

    [Fact]
    public async Task An_engines_commands_are_found_by_any_name_of_the_filter_and_a_large_answer_is_cut()
    {
        using var live = Engines();
        var id = 0;
        foreach (var kind in new[] { "word", "excel", "powerpoint" })
        {
            await live.CallAsync("document_open", new { kind });
            id++;
            foreach (var filter in new[] { "query", "search", "filter" })
            {
                var found = await live.Engine(id, "list_commands", new Dictionary<string, string> { [filter] = "bold" });
                Assert.Contains("bold", found);
                Assert.True(found.Length < 5000, found);
            }
        }
        var rows = Enumerable.Range(0, 4000).Select(r => Enumerable.Range(0, 10).Select(c => (object)$"cell {r} {c}").ToArray()).ToArray();
        await live.Engine(2, "write_range", new { range = "A1", values = rows });
        var all = await live.Engine(2, "read_range");
        Assert.InRange(all.Length, 100_000, 100_300);
        Assert.Contains("more characters: read a smaller range", all);
        Assert.Contains("document_convert that file", await live.Fails("document_save", new { document = 2, path = "Report.pdf" }));
    }
}
