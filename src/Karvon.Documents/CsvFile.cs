using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Karvon.Editor;

namespace Karvon.Documents;

/// <summary>
/// A .csv or .tsv file opened so that saving it writes what it held. GridCraft reads its fields as if typed: 00123 becomes
/// 123, 05.04.2026 a date of May, 1-2 the second of January, and a save writes them so. Karvon has it keep the fields as
/// text, and makes numbers of the columns that hold numbers alone and are written the same again.
/// </summary>
static partial class CsvFile
{
    public static bool Is(string path) => Path.GetExtension(path).ToLowerInvariant() is ".csv" or ".tsv";

    /// <summary>A number a cell shows as the file wrote it: no zero before it, no plus, no more digits than General shows.</summary>
    [GeneratedRegex(@"^-?(?:0|[1-9][0-9]*)(?:\.([0-9]+))?$", RegexOptions.CultureInvariant)]
    private static partial Regex Number();

    const int MaxDigits = 11;

    /// <summary>A column of numbers alone: where it is, its values from its first number down, the format that writes them as they were.</summary>
    internal sealed record NumberColumn(int Index, int FirstRow, IReadOnlyList<double?> Values, string Format);

    /// <summary>The columns of <paramref name="rows"/> (each a row of texts, null when empty) that become numbers; a heading above the numbers stays text.</summary>
    internal static List<NumberColumn> NumberColumns(IReadOnlyList<IReadOnlyList<string?>> rows)
    {
        var columns = new List<NumberColumn>();
        for (var c = 0; c < rows.Select(r => r.Count).DefaultIfEmpty(0).Max(); c++)
        {
            string? At(int r) => c < rows[r].Count && rows[r][c] is { Length: > 0 } text ? text : null;
            var first = rows.Count > 0 && At(0) is { } heading && Number().IsMatch(heading) ? 0 : 1;
            var values = new List<double?>();
            var decimals = new HashSet<int>();
            var trailingZero = false;
            var plain = true;
            for (var r = first; r < rows.Count && plain; r++)
            {
                if (At(r) is not { } text)
                {
                    values.Add(null);
                    continue;
                }
                var match = Number().Match(text);
                var fraction = match.Groups[1].Value;
                plain = match.Success && text != "-0" && text.Count(char.IsAsciiDigit) <= MaxDigits;
                if (!plain)
                    break;
                decimals.Add(fraction.Length);
                trailingZero |= fraction.EndsWith('0');
                values.Add(double.Parse(text, CultureInfo.InvariantCulture));
            }
            // 1.9 and 1.10 in one column: versions or sections, not numbers.
            if (plain && decimals.Count > 0 && (decimals.Count == 1 || !trailingZero))
                columns.Add(new NumberColumn(c, first, values, decimals.Count == 1 && decimals.Single() is > 0 and var n ? "0." + new string('0', n) : "General"));
        }
        return columns;
    }

    /// <summary>"C" for 2, "AA" for 26.</summary>
    internal static string ColumnName(int index)
    {
        var name = "";
        for (var n = index + 1; n > 0; n = (n - 1) / 26)
            name = (char)('A' + (n - 1) % 26) + name;
        return name;
    }

    /// <summary>The file opened in <paramref name="document"/>'s engine: what the engine said, and how its fields were read.</summary>
    public static async Task<EngineResult> OpenAsync(OpenDocument document, string path, FileEncodingPreferences? preferences,
        Func<string, JsonObject, Task<EngineResult>> call, CancellationToken ct)
    {
        var bytes = await File.ReadAllBytesAsync(path, ct);
        var decoded = FileEncodings.Decode(path, bytes, preferences);
        // GridCraft reads UTF-8 itself; another encoding's text it is given.
        var parameters = decoded.Encoding.IsUtf8 ? new JsonObject { ["path"] = path }
            : new JsonObject { ["name"] = Path.GetFileName(path), ["base64"] = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(decoded.Text)) };
        parameters["csvAsText"] = true;
        var opened = await call(document.Kind.Commands!.Value.Tool, new JsonObject { ["command"] = "file.open", ["params"] = parameters });
        if (opened.IsError)
            return opened;
        document.Encoding = decoded.Encoding;
        var numbers = new List<string>();
        var read = await call("read_range", new JsonObject());
        if (!read.IsError && JsonNode.Parse(read.Text) is JsonObject { } json && json["values"] is JsonArray { Count: > 0 } values
            && json["range"]?.GetValue<string>() is { } range && Regex.Match(range, "^([A-Z]+)([0-9]+)") is { Success: true } start)
        {
            var rows = values.Select(r => (IReadOnlyList<string?>)[.. (r as JsonArray ?? []).Select(v => v?.ToString())]).ToList();
            var left = start.Groups[1].Value.Aggregate(0, (n, letter) => n * 26 + letter - 'A' + 1) - 1;
            var top = int.Parse(start.Groups[2].Value, CultureInfo.InvariantCulture);
            foreach (var column in NumberColumns(rows))
            {
                var name = ColumnName(left + column.Index);
                var from = top + column.FirstRow;
                var place = $"{name}{from}:{name}{from + column.Values.Count - 1}";
                var written = await call("write_range", new JsonObject { ["range"] = $"{name}{from}", ["values"] = new JsonArray([.. column.Values.Select(v => (JsonNode)new JsonArray(v is { } n ? JsonValue.Create(n) : null))]) });
                if (written.IsError)
                    continue;
                if (column.Format != "General")
                    await call("format_range", new JsonObject { ["range"] = place, ["numberFormat"] = column.Format });
                numbers.Add(name);
            }
        }
        var note = "Its fields are text, as the file has them (codes like 00123, dates), so that a save writes them the same"
            + (numbers.Count == 0 ? "." : $"; {(numbers.Count == 1 ? $"column {numbers[0]} holds numbers alone and is" : $"columns {string.Join(", ", numbers)} hold numbers alone and are")} numbers.")
            + (decoded.Encoding.IsUtf8 ? "" : $" It is in {decoded.Encoding.DisplayName}{(decoded.UsedFallback ? " (as it seems)" : "")}, and is saved so.");
        return opened with { Text = opened.Text + "\n" + note };
    }

    /// <summary>
    /// The file GridCraft wrote (in UTF-8) in the encoding it was opened in; null when it is, else why it stays in UTF-8.
    /// </summary>
    public static async Task<string?> EncodeAsync(string path, FileEncoding encoding, CancellationToken ct)
    {
        if (encoding == FileEncodings.Utf8)
            return null;
        var text = FileEncodings.Decode(path, await File.ReadAllBytesAsync(path, ct), new FileEncodingPreferences(FileEncodings.Utf8, false, FileEncodings.Utf8, false)).Text;
        if (FileEncodings.Unrepresentable(text, encoding) is { Count: > 0 } lost)
            return $"It is in UTF-8 now: {encoding.DisplayName} has no {string.Join(" ", lost)}.";
        await File.WriteAllBytesAsync(path, FileEncodings.EncodeToBytes(text, encoding), ct);
        return null;
    }
}
