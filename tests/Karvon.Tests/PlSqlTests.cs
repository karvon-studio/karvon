using Avalonia.Headless.XUnit;
using Karvon.Database;
using Karvon.Editor;
using static Karvon.Tests.UiTests;

namespace Karvon.Tests;

/// <summary>PL/SQL: Oracle's packages, procedures, triggers and SQL*Plus scripts colored, commented, and opened in a Query Tool to run.</summary>
public class PlSqlTests
{
    [Fact]
    public void Pl_sql_files_are_colored_by_the_database_modules_grammar()
    {
        foreach (var grammar in new DatabaseModule().Grammars)
            TextMateSupport.Add(grammar);
        Assert.Equal("source.plsql", TextMateSupport.ScopeFor("/db/billing.pkb"));
        Assert.Equal("source.plsql", TextMateSupport.ScopeFor("/db/BILLING.PKS"));
        Assert.Equal("source.plsql", TextMateSupport.ScopeFor("/db/audit.trg"));
        // A .sql file stays SQL's.
        Assert.NotEqual("source.plsql", TextMateSupport.ScopeFor("/db/report.sql"));

        // Each word's innermost scope, as the theme colors it.
        var plsql = TextMateSupport.LoadGrammar("source.plsql")!;
        string ScopeOf(string line, string word)
        {
            var at = line.IndexOf(word, StringComparison.Ordinal);
            return plsql.TokenizeLine(line, null, TimeSpan.FromSeconds(5)).Tokens.First(t => t.StartIndex <= at && at < t.EndIndex).Scopes[^1];
        }
        const string package = "CREATE OR REPLACE PACKAGE BODY billing.invoices AS";
        Assert.StartsWith("keyword.other.create", ScopeOf(package, "CREATE"));
        Assert.StartsWith("entity.name.type", ScopeOf(package, "invoices"));
        const string procedure = "  PROCEDURE close_month(p_month IN DATE) IS";
        Assert.StartsWith("entity.name.function", ScopeOf(procedure, "close_month"));
        Assert.StartsWith("storage.type", ScopeOf(procedure, "DATE"));
        const string declaration = "    v_total invoices.amount%TYPE := 0;";
        Assert.StartsWith("storage.modifier", ScopeOf(declaration, "%TYPE"));
        Assert.StartsWith("keyword.operator", ScopeOf(declaration, ":="));
        Assert.StartsWith("constant.numeric", ScopeOf(declaration, "0"));
        const string loop = "    FOR r IN (SELECT * FROM invoices) LOOP";
        Assert.StartsWith("keyword.control", ScopeOf(loop, "LOOP"));
        Assert.StartsWith("keyword.other", ScopeOf(loop, "SELECT"));
        const string output = "      DBMS_OUTPUT.PUT_LINE(q'[It's ]' || r.id);";
        Assert.StartsWith("support.class", ScopeOf(output, "DBMS_OUTPUT"));
        Assert.StartsWith("string", ScopeOf(output, "It"));
        Assert.StartsWith("string", ScopeOf("    v_name := 'O''Brien';", "Brien"));
        Assert.StartsWith("support.function", ScopeOf("    v_day := TO_CHAR(SYSDATE, 'DD');", "TO_CHAR"));
        Assert.StartsWith("support.function", ScopeOf("    v_day := TO_CHAR(SYSDATE, 'DD');", "SYSDATE"));
        Assert.StartsWith("constant.language", ScopeOf("  WHEN NO_DATA_FOUND THEN NULL;", "NO_DATA_FOUND"));
        Assert.StartsWith("entity.name.label", ScopeOf("  <<outer>>", "outer"));
        Assert.StartsWith("variable.parameter", ScopeOf("    WHERE id = :invoice_id;", "invoice_id"));
        Assert.StartsWith("entity.name.function", ScopeOf("  END close_month;", "close_month"));
        Assert.StartsWith("keyword.control", ScopeOf("    END LOOP;", "LOOP"));
        Assert.StartsWith("comment.line", ScopeOf("-- Hisob-fakturalar, oyma-oy", "Hisob"));
        // SQL*Plus: a "/" alone ends the unit.
        Assert.StartsWith("keyword.other.terminator", ScopeOf("/", "/"));
    }

    [AvaloniaFact]
    public async Task A_pl_sql_file_is_commented_with_two_dashes_and_opens_in_a_query_tool_to_run()
    {
        var dir = Path.Combine(Path.GetTempPath(), "karvon-plsql-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, "billing.pkb");
            File.WriteAllText(file, "BEGIN NULL; END;\n");
            var vm = NewViewModel(s => s.InMemory = true);
            await vm.OpenSolutionAsync(dir);
            var doc = vm.OpenDocument(file)!;
            Assert.Equal("PL/SQL", vm.LanguageText);
            doc.Host.ToggleLineComment(true);
            Assert.StartsWith("--", doc.Host.Document.Text);

            // SQL's and PL/SQL's files run in a Query Tool, opened from Solution Explorer.
            Assert.True(DatabaseModule.IsSqlFile(file));
            Assert.True(DatabaseModule.IsSqlFile("report.SQL"));
            Assert.False(DatabaseModule.IsSqlFile("Program.cs"));
            var node = vm.ExplorerRoots[0].FindByPath(file)!;
            var open = Assert.Single(new DatabaseModule().ExplorerMenu(node));
            Assert.Equal(("Open in Query Tool", "Open"), (open.Header, open.After));
            Assert.True(await vm.CloseSolutionCoreAsync());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
