using System.Text.Json;
using System.Text.Json.Nodes;

namespace Karvon.Postman;

/// <summary>
/// A request sent, as Postman's History lists it: what it was (as written, its variables by their names), when, and what came
/// back. <see cref="Error"/> is why it failed while Karvon runs, and empty when it was read from the file.
/// </summary>
public sealed record PostmanHistoryEntry(DateTimeOffset At, string Method, string Url, string Name, string? File, string? Path, int Status, string? Error, double Milliseconds)
{
    /// <summary>What came back, while Karvon runs (never written: a response may hold what is the user's).</summary>
    public PostmanResult? Result { get; init; }
}

/// <summary>
/// The requests the user sent, the latest first, kept in Karvon's own folder: their method, their URL as it is written
/// (<c>{{baseUrl}}/orders</c>, no value of an environment's), their status and time. Agents' requests are not in it.
/// </summary>
public sealed class PostmanHistory
{
    /// <summary>Entries kept at most.</summary>
    public const int Max = 500;

    readonly string _file;
    readonly List<PostmanHistoryEntry> _entries;

    public PostmanHistory(string file)
    {
        _file = file;
        _entries = Load(file);
    }

    public IReadOnlyList<PostmanHistoryEntry> Entries => _entries;

    public event Action? Changed;

    public void Add(PostmanHistoryEntry entry)
    {
        _entries.Insert(0, entry);
        if (_entries.Count > Max)
            _entries.RemoveRange(Max, _entries.Count - Max);
        Save();
    }

    public void Remove(PostmanHistoryEntry entry)
    {
        if (_entries.Remove(entry))
            Save();
    }

    public void Clear()
    {
        _entries.Clear();
        Save();
    }

    static List<PostmanHistoryEntry> Load(string file)
    {
        try
        {
            if (!System.IO.File.Exists(file) || JsonNode.Parse(System.IO.File.ReadAllText(file)) is not JsonArray entries)
                return [];
            return
            [
                .. entries.OfType<JsonObject>().Select(e => new PostmanHistoryEntry(
                    DateTimeOffset.TryParse(e.Text("at"), out var at) ? at : DateTimeOffset.MinValue,
                    e.Text("method") ?? "GET", e.Text("url") ?? "", e.Text("name") ?? "", e.Text("file"), e.Text("path"),
                    e["status"] is JsonValue s && s.TryGetValue<int>(out var status) ? status : 0, e["failed"] is JsonValue f && f.TryGetValue<bool>(out var failed) && failed ? "" : null,
                    e["ms"] is JsonValue m && m.TryGetValue<double>(out var ms) ? ms : 0)),
            ];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    void Save()
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_file)!);
            var entries = new JsonArray([.. _entries.Select(e => (JsonNode)new JsonObject
            {
                ["at"] = e.At.ToString("O"),
                ["method"] = e.Method,
                ["url"] = e.Url,
                ["name"] = e.Name,
                ["file"] = e.File,
                ["path"] = e.Path,
                ["status"] = e.Status,
                // Not why: an error may name a host or a value of the environment's.
                ["failed"] = e.Error is not null,
                ["ms"] = Math.Round(e.Milliseconds),
            })]);
            System.IO.File.WriteAllText(_file, entries.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Kept for this session.
        }
        Changed?.Invoke();
    }
}
