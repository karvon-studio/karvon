using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Karvon.Ui;

namespace Karvon.Postman.ViewModels;

public enum PostmanNodeKind
{
    Collection,
    Folder,
    Request,
    /// <summary>The environments' heading.</summary>
    Environments,
    Environment,
    /// <summary>A file that could not be read.</summary>
    Problem,
    /// <summary>A response saved with its request (Save as Example).</summary>
    Example,
}

/// <summary>A row of the Postman explorer.</summary>
public sealed partial class PostmanNode(PostmanNodeKind kind, string title, string key) : ObservableObject
{
    public PostmanNodeKind Kind => kind;

    public string Title => title;

    /// <summary>What it is, whatever was read again: an open row stays open.</summary>
    public string Key => key;

    public string? Detail { get; init; }

    public PostmanCollection? Collection { get; init; }

    public PostmanItem? Item { get; init; }

    public PostmanEnvironment? Environment { get; init; }

    public string? File { get; init; }

    public ObservableCollection<PostmanNode> Children { get; } = [];

    [ObservableProperty]
    public partial bool IsExpanded { get; set; }

    public string Method => Item?.Method ?? "";

    /// <summary>The method as its badge has it (DELETE is DEL, as Postman's).</summary>
    public string MethodText => Method switch { "DELETE" => "DEL", "OPTIONS" => "OPT", "PATCH" => "PATCH", var m => m };

    public bool IsRequest => kind == PostmanNodeKind.Request;

    public bool IsFolder => kind == PostmanNodeKind.Folder;

    public bool IsCollection => kind == PostmanNodeKind.Collection;

    public bool IsEnvironment => kind == PostmanNodeKind.Environment;

    public bool IsProblem => kind == PostmanNodeKind.Problem;

    public bool IsHeading => kind == PostmanNodeKind.Environments;

    /// <summary>It can hold requests and folders, and be run.</summary>
    public bool IsContainer => IsFolder || IsCollection;

    public bool IsItem => IsFolder || IsRequest;

    public bool IsExample => kind == PostmanNodeKind.Example;

    /// <summary>The example's own JSON, in its request's "response".</summary>
    public System.Text.Json.Nodes.JsonObject? Example { get; init; }

    /// <summary>A copied request or folder can be pasted here: in it (a collection, a folder), or beside it (a request).</summary>
    public bool CanPasteIn => IsCollection || IsItem;

    public bool HasFile => IsCollection || IsEnvironment || IsProblem;

    public bool CanOpen => IsRequest || IsEnvironment || IsExample;

    public bool CanRename => !IsHeading && !IsProblem;

    public bool CanDelete => !IsHeading && !IsOpened;

    /// <summary>The environment requests are sent with.</summary>
    public bool IsActive { get; init; }

    public bool CanUse => IsEnvironment && !IsActive && Environment is { IsGlobals: false };

    /// <summary>It is listed because it was opened from elsewhere.</summary>
    public bool IsOpened { get; init; }

    public string Icon => kind switch
    {
        PostmanNodeKind.Collection => "ToolPostman",
        PostmanNodeKind.Folder or PostmanNodeKind.Environments => "Folder",
        PostmanNodeKind.Environment => IsActive ? "Check" : "Globe",
        PostmanNodeKind.Problem => "Warning",
        PostmanNodeKind.Example => "PlanDoc",
        _ => "",
    };

    public bool HasIcon => Icon.Length > 0;
}

/// <summary>A row of the History: a request sent, when, and its status.</summary>
public sealed class PostmanHistoryRow(PostmanHistoryEntry entry)
{
    public PostmanHistoryEntry Entry => entry;

    public string Method => entry.Method;

    public string MethodText => entry.Method switch { "DELETE" => "DEL", "OPTIONS" => "OPT", var m => m };

    public string Name => entry.Name;

    public string Url => entry.Url;

    public string When
    {
        get
        {
            var at = entry.At.LocalDateTime;
            var time = at.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
            return at.Date == DateTime.Today ? time
                : at.Date == DateTime.Today.AddDays(-1) ? L.F("Yesterday, {0}", time)
                : at.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    public string StatusText => entry.Error is not null ? L.T("Error") : entry.Status.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public bool IsSuccess => entry.Error is null && entry.Status is >= 200 and < 400;

    public bool IsFailure => !IsSuccess;

    public string Detail => $"{entry.Method} {entry.Url}\n{When} · {StatusText} · {entry.Milliseconds:0} ms" + (entry.Result is null ? "" : "\n" + L.T("Its response is kept while Karvon runs."));
}

/// <summary>An environment of the choice above the tree, or none.</summary>
public sealed record PostmanEnvironmentChoice(string? Id, string Name)
{
    public override string ToString() => Name;
}

/// <summary>
/// The Postman tool window: the collections (their folders and requests) and the environments, the one requests are sent
/// with, a search of the requests; what is made, renamed, copied and removed here is written to its file.
/// </summary>
public sealed partial class PostmanExplorerViewModel : ObservableObject, IDisposable
{
    readonly IPostmanHost _host;

    /// <summary>The rows that are open, as they were before a search opened them all.</summary>
    HashSet<string> _open = new(StringComparer.Ordinal);
    bool _choosing, _filtered;

    public PostmanExplorerViewModel(IPostmanHost host)
    {
        _host = host;
        _host.Library.Changed += Show;
        _host.History.Changed += ShowHistory;
        Show();
        ShowHistory();
    }

    PostmanLibrary Library => _host.Library;

    public ObservableCollection<PostmanNode> Roots { get; } = [];

    [ObservableProperty]
    public partial PostmanNode? Selected { get; set; }

    [ObservableProperty]
    public partial string Filter { get; set; } = "";

    partial void OnFilterChanged(string value)
    {
        Show();
        ShowHistory();
    }

    // ---- History: the requests sent, the latest first ---------------------------------------------------------------

    /// <summary>The History shows instead of the collections.</summary>
    [ObservableProperty]
    public partial bool IsHistory { get; set; }

    [RelayCommand]
    void ShowPane(string? pane) => IsHistory = pane == "history";

    public ObservableCollection<PostmanHistoryRow> HistoryRows { get; } = [];

    public bool HasHistory => _host.History.Entries.Count > 0;

    void ShowHistory()
    {
        HistoryRows.Clear();
        foreach (var entry in _host.History.Entries.Where(e => Matches(Filter, $"{e.Method} {e.Name} {e.Url}")))
            HistoryRows.Add(new PostmanHistoryRow(entry));
        OnPropertyChanged(nameof(HasHistory));
    }

    /// <summary>A request of the History opened, with its response when Karvon still has it.</summary>
    [RelayCommand]
    public void OpenHistory(PostmanHistoryRow? row)
    {
        if (row?.Entry is not { } entry)
            return;
        if (entry.File is null || Library.Collections.FirstOrDefault(c => c.File == entry.File)?.Find(entry.Path ?? "") is not { IsFolder: false } item)
        {
            _host.Status(L.F("{0} is no longer in its collection.", entry.Name));
            return;
        }
        if (_host.Open(item) is { } document && entry.Result is { } result)
            document.ShowEarlierCommand.Execute(result);
    }

    [RelayCommand]
    void RemoveHistory(PostmanHistoryRow? row)
    {
        if (row is not null)
            _host.History.Remove(row.Entry);
    }

    [RelayCommand]
    async Task ClearHistoryAsync()
    {
        if (await ShowAsync(new ConfirmDialog(L.T("Clear History"), L.F("Forget the {0} requests sent?", _host.History.Entries.Count), L.T("Clear"), isDanger: true)) is not null)
            _host.History.Clear();
    }

    static bool Matches(string filter, string text) => filter.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));

    public bool IsEmpty => Library.Collections.Count == 0 && Library.Environments.Count == 0 && Library.Problems.Count == 0;

    public ObservableCollection<PostmanEnvironmentChoice> Environments { get; } = [];

    [ObservableProperty]
    public partial PostmanEnvironmentChoice? Environment { get; set; }

    partial void OnEnvironmentChanged(PostmanEnvironmentChoice? value)
    {
        if (!_choosing && value is not null)
            Library.ActiveId = value.Id;
    }

    /// <summary>The tree as the files are now, what was open kept open.</summary>
    void Show()
    {
        if (!_filtered)
            _open = [.. All(Roots).Where(n => n.IsExpanded).Select(n => n.Key)];
        var open = _open;
        _filtered = Filter.Trim().Length > 0;
        var selected = Selected?.Key;
        var first = Roots.Count == 0;
        Roots.Clear();
        foreach (var collection in Library.Collections)
        {
            var node = new PostmanNode(PostmanNodeKind.Collection, collection.Name, "collection:" + collection.File)
            {
                Collection = collection,
                File = collection.File,
                Detail = collection.File,
                IsOpened = Library.IsOpened(collection.File),
            };
            foreach (var item in collection.Items)
                if (Node(item) is { } child)
                    node.Children.Add(child);
            if (Filter.Trim().Length == 0 || node.Children.Count > 0 || Matches(collection.Name))
                Roots.Add(node);
            node.IsExpanded = Filter.Trim().Length > 0 || open.Contains(node.Key) || (first && Library.Collections.Count == 1);
        }
        if (Library.Environments.Count > 0 || Library.Globals is not null)
        {
            var heading = new PostmanNode(PostmanNodeKind.Environments, L.T("Environments"), "environments");
            foreach (var environment in Library.Environments.Concat(Library.Globals is { } globals ? [globals] : []))
                heading.Children.Add(new PostmanNode(PostmanNodeKind.Environment, environment.Name, "environment:" + environment.File)
                {
                    Environment = environment,
                    File = environment.File,
                    Detail = environment.File,
                    IsActive = !environment.IsGlobals && environment.Id == Library.ActiveId,
                    IsOpened = Library.IsOpened(environment.File),
                });
            heading.IsExpanded = first || open.Contains(heading.Key);
            if (Filter.Trim().Length == 0)
                Roots.Add(heading);
        }
        foreach (var (file, message) in Library.Problems)
            Roots.Add(new PostmanNode(PostmanNodeKind.Problem, Path.GetFileName(file), "problem:" + file) { File = file, Detail = message, IsOpened = Library.IsOpened(file) });
        Selected = All(Roots).FirstOrDefault(n => n.Key == selected);
        OnPropertyChanged(nameof(IsEmpty));

        _choosing = true;
        Environments.Clear();
        Environments.Add(new PostmanEnvironmentChoice(null, L.T("No environment")));
        foreach (var environment in Library.Environments)
            Environments.Add(new PostmanEnvironmentChoice(environment.Id, environment.Name));
        Environment = Environments.FirstOrDefault(e => e.Id == Library.ActiveId) ?? Environments[0];
        _choosing = false;

        PostmanNode? Node(PostmanItem item)
        {
            var path = item.Collection.PathOf(item);
            var node = new PostmanNode(item.IsFolder ? PostmanNodeKind.Folder : PostmanNodeKind.Request, item.Name, $"item:{item.Collection.File}:{path}")
            {
                Item = item,
                Collection = item.Collection,
                Detail = item.IsFolder ? null : item.Read().Url,
            };
            if (item.IsFolder)
            {
                foreach (var child in item.Items)
                    if (Node(child) is { } shown)
                        node.Children.Add(shown);
                node.IsExpanded = Filter.Trim().Length > 0 || open.Contains(node.Key);
                return Filter.Trim().Length == 0 || node.Children.Count > 0 || Matches(item.Name) ? node : null;
            }
            var index = 0;
            foreach (var example in item.Node.Objects("response"))
                node.Children.Add(new PostmanNode(PostmanNodeKind.Example, example.Text("name") ?? L.T("Example"), $"{node.Key}:example:{index++}")
                {
                    Item = item,
                    Collection = item.Collection,
                    Example = example,
                    Detail = example["code"] is { } code ? $"{code} {example.Text("status")}".Trim() : null,
                });
            node.IsExpanded = open.Contains(node.Key);
            return Matches($"{item.Method} {item.Name} {node.Detail}") ? node : null;
        }

        bool Matches(string text) => Filter.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));
    }

    static IEnumerable<PostmanNode> All(IEnumerable<PostmanNode> nodes) => nodes.SelectMany(n => All(n.Children).Prepend(n));

    // ---- Dialogs ----------------------------------------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDialog))]
    public partial OverlayDialog? Dialog { get; set; }

    public bool HasDialog => Dialog is not null;

    async Task<T?> ShowAsync<T>(T dialog) where T : OverlayDialog
    {
        while (Dialog is { } open)
            await open.Result;
        Dialog = dialog;
        try
        {
            return await dialog.Result ? dialog : null;
        }
        finally
        {
            Dialog = null;
        }
    }

    async Task<string?> AskNameAsync(string title, string confirm, string initial = "") =>
        await ShowAsync(new InputDialog(title, "Name", "", confirm) { Text = initial }) is { } named ? named.Text.Trim() : null;

    /// <summary>A text asked of the user, over the window; null when they cancel.</summary>
    public async Task<string?> AskAsync(string title, string label, string initial = "") =>
        await ShowAsync(new InputDialog(title, label, "", "OK") { Text = initial }) is { } given ? given.Text.Trim() : null;

    // ---- What can be done -------------------------------------------------------------------------------------

    [RelayCommand]
    void Cookies() => _host.ShowCookies();

    [RelayCommand]
    Task RefreshAsync() => Library.RefreshAsync();

    [RelayCommand]
    async Task NewCollectionAsync()
    {
        if (await AskNameAsync("New Collection", "Create") is { } name)
            await DoAsync(() => Library.CreateCollectionAsync(name));
    }

    [RelayCommand]
    async Task NewEnvironmentAsync()
    {
        if (await AskNameAsync("New Environment", "Create") is { } name)
            await DoAsync(async () => _host.Open(await Library.CreateEnvironmentAsync(name)));
    }

    [RelayCommand]
    async Task OpenFilesAsync()
    {
        if (await _host.PickFilesAsync("Open Postman collections and environments") is { Count: > 0 } files)
            await DoAsync(async () =>
            {
                if (await Library.OpenAsync(files) is { } problem)
                    _host.Status(problem);
            });
    }

    /// <summary>Collections and environments imported: copies in Karvon's own folder, kept whatever becomes of the files.</summary>
    [RelayCommand]
    async Task ImportAsync()
    {
        if (await _host.PickFilesAsync("Import Postman collections and environments") is { Count: > 0 } files)
            await DoAsync(() => ImportedAsync(files));
    }

    /// <summary>A file listed from elsewhere made Karvon's own: a copy imported, the file it was listed from let go.</summary>
    [RelayCommand]
    async Task ImportOpenedAsync(PostmanNode? node)
    {
        if (node is { IsOpened: true, File: { } file })
            await DoAsync(async () =>
            {
                if (await ImportedAsync([file]))
                    await Library.ForgetAsync(file);
            });
    }

    async Task<bool> ImportedAsync(IReadOnlyList<string> files)
    {
        var (imported, problem) = await Library.ImportAsync(files);
        _host.Status(problem is not null ? L.F("Not imported: {0}", problem) : L.F("{0} imported into Karvon: it stays when its file is gone.", imported == 1 ? Path.GetFileName(files[0]) : L.F("{0} files", imported)));
        return problem is null && imported > 0;
    }

    /// <summary>A row opened: a request, an environment; a collection or a folder opens in the tree.</summary>
    [RelayCommand]
    public void Open(PostmanNode? node)
    {
        if (node is { IsExample: true, Item: { } of, Example: { } example })
        {
            _host.Open(of)?.ShowExample(example);
            return;
        }
        switch (node)
        {
            case { IsRequest: true, Item: { } item }:
                _host.Open(item);
                break;
            case { IsEnvironment: true, Environment: { } environment }:
                _host.Open(environment);
                break;
            case { IsProblem: true, File: { } file }:
                _host.OpenFile(file);
                break;
            case not null:
                node.IsExpanded = !node.IsExpanded;
                break;
        }
    }

    [RelayCommand]
    void OpenFile(PostmanNode? node)
    {
        if (node?.File is { } file)
            _host.OpenFile(file);
    }

    [RelayCommand]
    void Run(PostmanNode? node)
    {
        if (node is { IsContainer: true, Collection: { } collection })
            _ = _host.ShowRun(collection, node.Item).RunAsync();
    }

    [RelayCommand]
    async Task NewRequestAsync(PostmanNode? node)
    {
        node ??= Selected;
        if (Place(node) is not var (collection, folder))
            return;
        if (await AskNameAsync("New Request", "Create") is { } name)
            Change(collection, () =>
            {
                var item = collection.Add(folder, name, isFolder: false);
                return () => _host.Open(item);
            }, folder);
    }

    [RelayCommand]
    async Task NewFolderAsync(PostmanNode? node)
    {
        node ??= Selected;
        if (Place(node) is not var (collection, folder))
            return;
        if (await AskNameAsync("New Folder", "Create") is { } name)
            Change(collection, () =>
            {
                collection.Add(folder, name, isFolder: true);
                return null;
            }, folder);
    }

    /// <summary>Where a new item of a row goes: in a collection or a folder, beside a request; the only collection without a row.</summary>
    (PostmanCollection Collection, PostmanItem? Folder)? Place(PostmanNode? node) => node switch
    {
        { IsCollection: true, Collection: { } collection } => (collection, null),
        { IsFolder: true, Item: { } folder } => (folder.Collection, folder),
        { IsRequest: true, Item: { } request } => (request.Collection, request.Parent),
        _ => Library.Collections is [var only] ? (only, null) : null,
    };

    [RelayCommand]
    async Task RenameAsync(PostmanNode? node)
    {
        switch (node)
        {
            case { IsExample: true, Item: { } of, Example: { } example } when await AskNameAsync("Rename Example", "Rename", example.Text("name") ?? "") is { } name:
                Change(of.Collection, () =>
                {
                    example["name"] = name;
                    return null;
                }, of);
                break;
            case { IsItem: true, Item: { } item } when await AskNameAsync("Rename", "Rename", item.Name) is { } name:
                Change(item.Collection, () =>
                {
                    item.Name = name;
                    return null;
                }, item);
                break;
            case { IsCollection: true, Collection: { } collection } when await AskNameAsync("Rename Collection", "Rename", collection.Name) is { } name:
                Change(collection, () =>
                {
                    collection.Name = name;
                    return null;
                });
                break;
            case { IsEnvironment: true, Environment: { } environment } when await AskNameAsync("Rename Environment", "Rename", environment.Name) is { } name:
                await DoAsync(() =>
                {
                    environment.Put(name, environment.Variables);
                    Library.RaiseChanged();
                    return Task.CompletedTask;
                });
                break;
        }
    }

    /// <summary>The request or folder copied (Ctrl+C), pasted in a collection or a folder (Ctrl+V), of this window or another.</summary>
    static System.Text.Json.Nodes.JsonObject? s_copied;

    /// <summary>A text put on the clipboard (set by the view; the tests' own in theirs).</summary>
    public Func<string, Task>? CopyText { get; set; }

    [RelayCommand]
    void Copy(PostmanNode? node)
    {
        if (node is not { IsItem: true, Item: { } item })
            return;
        s_copied = (System.Text.Json.Nodes.JsonObject)item.Node.DeepClone();
        _host.Status(L.F("{0} was copied: paste it in a collection or a folder (Ctrl+V).", item.Name));
    }

    [RelayCommand]
    void Paste(PostmanNode? node)
    {
        if (s_copied is not { } copied)
        {
            _host.Status(L.T("Copy a request or a folder first (Ctrl+C)."));
            return;
        }
        // In a collection or a folder; beside a request, in its folder.
        var (collection, folder) = node switch
        {
            { IsCollection: true, Collection: { } c } => (c, null),
            { Item: { IsFolder: true } f } => (f.Collection, f),
            { Item: { } r } => (r.Collection, r.Parent),
            _ => ((PostmanCollection?)null, (PostmanItem?)null),
        };
        if (collection is null)
            return;
        Change(collection, () =>
        {
            var pasted = collection.Paste(folder, copied);
            return pasted.IsFolder ? null : () => _host.Open(pasted);
        }, folder);
    }

    /// <summary>The request as a cURL command, with the environment's values in it (as Postman's Code has it).</summary>
    [RelayCommand]
    async Task CopyAsCurlAsync(PostmanNode? node)
    {
        if (node is not { IsRequest: true, Item: { } item } || CopyText is not { } copy)
            return;
        await DoAsync(async () =>
        {
            var snippet = await _host.Sender().SnippetAsync(item, item.Read());
            await copy(PostmanCode.Write(PostmanCode.Curl, snippet));
            _host.Status(snippet.Note is { } note ? L.F("{0} was copied as cURL. {1}", item.Name, L.T(note)) : L.F("{0} was copied as cURL.", item.Name));
        });
    }

    [RelayCommand]
    void Duplicate(PostmanNode? node)
    {
        if (node is { IsItem: true, Item: { } item })
            Change(item.Collection, () =>
            {
                var copy = item.Collection.Duplicate(item);
                return copy.IsFolder ? null : () => _host.Open(copy);
            }, item);
    }

    [RelayCommand]
    async Task DeleteAsync(PostmanNode? node)
    {
        switch (node)
        {
            case { IsExample: true, Item: { } of, Example: { } example }:
                if (await ShowAsync(new ConfirmDialog(L.T("Delete Example"), L.F("Delete the example {0} of {1}?", example.Text("name") ?? "", of.Name), L.T("Delete"), isDanger: true)) is null)
                    return;
                Change(of.Collection, () =>
                {
                    (of.Node["response"] as System.Text.Json.Nodes.JsonArray)?.Remove(example);
                    return null;
                }, of);
                break;
            case { IsItem: true, Item: { } item }:
                var requests = item.Requests.Count();
                var question = !item.IsFolder || requests == 0 ? L.F("Delete {0} from {1}?", item.Name, item.Collection.Name)
                    : requests == 1 ? L.F("Delete {0} and its request from {1}?", item.Name, item.Collection.Name)
                    : L.F("Delete {0} and its {1} requests from {2}?", item.Name, requests, item.Collection.Name);
                if (await ShowAsync(new ConfirmDialog(item.IsFolder ? L.T("Delete Folder") : L.T("Delete Request"), question, L.T("Delete"), isDanger: true)) is null)
                    return;
                Change(item.Collection, () =>
                {
                    item.Collection.Remove(item);
                    foreach (var document in _host.Documents.OfType<PostmanRequestDocument>().Where(d => item.Requests.Any(d.Is)).ToList())
                        _host.CloseDocument(document);
                    return null;
                }, item);
                break;
            case { HasFile: true, IsOpened: true, File: { } opened }:
                await DoAsync(() => Library.ForgetAsync(opened));
                break;
            case { HasFile: true, File: { } file }:
                if (await ShowAsync(new ConfirmDialog("Delete File", L.F("Delete {0}?\n\n{1}", Path.GetFileName(file), file), "Delete", isDanger: true)) is null)
                    return;
                await DoAsync(() =>
                {
                    File.Delete(file);
                    return Library.RefreshAsync();
                });
                break;
        }
    }

    [RelayCommand]
    void Use(PostmanNode? node)
    {
        if (node is { IsEnvironment: true, Environment: { IsGlobals: false } environment })
            Library.ActiveId = environment.Id;
    }

    /// <summary>
    /// A change of a collection, written to its file. One changed on disk meanwhile is read again instead, and the change is to
    /// be made on what it has now.
    /// </summary>
    void Change(PostmanCollection collection, Func<Action?> change, PostmanItem? on = null)
    {
        try
        {
            if (collection.IsStale || (on is not null && collection.Of(on.Node) is null))
            {
                _host.Status(L.F("{0} was changed meanwhile: it was read again, do it again.", collection.Name));
                _ = Library.RefreshAsync();
                return;
            }
            var after = change();
            Library.Save(collection);
            after?.Invoke();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PostmanException)
        {
            _host.Status(L.F("{0} was not saved: {1}", collection.Name, ex.Message));
        }
    }

    async Task DoAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PostmanException)
        {
            _host.Status(ex.Message);
        }
    }

    public void Dispose()
    {
        _host.Library.Changed -= Show;
        _host.History.Changed -= ShowHistory;
    }
}
