using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Karvon.Http;
using Karvon.ViewModels;

namespace Karvon.Postman.ViewModels;

/// <summary>
/// A request's document: its method and URL, its parameters, sign-in, headers, body and scripts, sent with the environment
/// chosen; what came back (the body, the headers, the tests, what scripts printed, the request as it went out).
/// </summary>
public sealed partial class PostmanRequestDocument : PostmanDocument
{
    /// <summary>The sign-ins that can be chosen, by their place; one Karvon does not send is the last, as it is.</summary>
    static readonly (string? Type, string Name)[] AuthChoices =
        [(null, "Inherit from parent"), (PostmanAuth.NoAuth, "No Auth"), (PostmanAuth.Bearer, "Bearer Token"), (PostmanAuth.Basic, "Basic Auth"), (PostmanAuth.ApiKey, "API Key"), (PostmanAuth.OAuth2, "OAuth 2.0"),
         (PostmanAuth.Aws, "AWS Signature"), (PostmanAuth.Digest, "Digest Auth"), (PostmanAuth.Ntlm, "NTLM Authentication")];

    readonly List<PostmanResult> _history = [];
    PostmanCollection _collection;
    JsonObject _node;
    string _path;
    PostmanRequest _saved = new();
    PostmanAuth? _otherAuth;
    CancellationTokenSource? _sending;
    bool _loading, _syncing;

    public PostmanRequestDocument(IPostmanHost host, PostmanItem item) : base(host)
    {
        (_collection, _node, _path) = (item.Collection, item.Node, item.Collection.PathOf(item));
        Params.Edited += () =>
        {
            SyncUrl();
            Touched();
        };
        PathVariables.Edited += Touched;
        Headers.Edited += Touched;
        Form.Edited += Touched;
        FormData.Edited += Touched;
        AuthFields = new PostmanAuthFields(() =>
        {
            Touched();
            Tokened();
        });
        Host.Library.Changed += OnLibraryChanged;
        Host.OAuth.Changed += Tokened;
        Host.Cookies.Changed += OnCookiesChanged;
        Reload();
    }

    // ---- What it is of ----------------------------------------------------------------------------------------

    /// <summary>Its item as the collection has it now; null when it is gone.</summary>
    public PostmanItem? Item => _collection.Of(_node);

    public string File => _collection.File;

    public bool Is(PostmanItem item) => item.Node == _node || (item.Collection.File == File && item.Collection.PathOf(item) == _path);

    public override string Key => $"postman:{File}:{_path}";

    public string Name => Item?.Name ?? _path.Split('/')[^1];

    public override string Title => $"{Method} {Name}" + (IsDirty ? "*" : "");

    public override string ToolTip => $"{_collection.Name}/{_path}";

    /// <summary>Where it is in its collection, above the URL.</summary>
    public string Place => string.Join("  ›  ", _path.Split('/').Prepend(_collection.Name));

    protected override string SavedName => Name;

    /// <summary>The files were read again, or an item changed: this one is found again, and read when it has no changes of its own.</summary>
    void OnLibraryChanged()
    {
        if (Host.Library.Collections.FirstOrDefault(c => c.File == File) is { } collection)
        {
            _collection = collection;
            var item = collection.Of(_node) ?? collection.Find(_path);
            if (item is { IsFolder: false })
            {
                (_node, _path) = (item.Node, collection.PathOf(item));
                if (!IsDirty && !item.Read().Same(_saved))
                    Reload();
            }
        }
        Named();
        OnPropertyChanged(nameof(EnvironmentText));
        OnPropertyChanged(nameof(InheritedText));
        Tokened();
        WriteCode();
    }

    void Named()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Place));
        OnPropertyChanged(nameof(ToolTip));
    }

    // ---- What it has ------------------------------------------------------------------------------------------

    public static IReadOnlyList<string> Methods { get; } = ["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS"];

    [ObservableProperty]
    public partial string Method { get; set; } = "GET";

    [ObservableProperty]
    public partial string Url { get; set; } = "";

    public PostmanRows Params { get; } = new();

    public PostmanRows PathVariables { get; } = new(fixedKeys: true);

    public bool HasPathVariables => PathVariables.Rows.Count > 0;

    public PostmanRows Headers { get; } = new();

    public ObservableCollection<string> AuthNames { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInherit), nameof(IsBearer), nameof(IsBasic), nameof(IsApiKey), nameof(HasAuthFields), nameof(IsOtherAuth))]
    public partial int AuthIndex { get; set; }

    string? AuthType => AuthIndex >= 0 && AuthIndex < AuthChoices.Length ? AuthChoices[AuthIndex].Type : _otherAuth?.Type;

    public bool IsInherit => AuthIndex == 0;

    public bool IsBearer => AuthType == PostmanAuth.Bearer;

    public bool IsBasic => AuthType == PostmanAuth.Basic;

    public bool IsApiKey => AuthType == PostmanAuth.ApiKey;

    /// <summary>A sign-in that is rows of fields.</summary>
    public bool HasAuthFields => AuthFields.All.ContainsKey(AuthType ?? "");

    public PostmanAuthFields AuthFields { get; }

    partial void OnAuthIndexChanged(int value)
    {
        AuthFields.Show(AuthType);
        Tokened();
    }

    public bool IsOtherAuth => AuthIndex >= AuthChoices.Length;

    /// <summary>Whose sign-in it is, when it has none of its own.</summary>
    public string InheritedText => Item?.Parent?.EffectiveAuth() is { } folder ? L.F("Its folder's or collection's: {0}.", folder.Type)
        : PostmanAuth.Read(_collection.Root["auth"]) is { } own ? L.F("The collection's: {0}.", own.Type) : L.T("The collection has none: it is sent without.");

    [ObservableProperty]
    public partial string Token { get; set; } = "";

    [ObservableProperty]
    public partial string Username { get; set; } = "";

    [ObservableProperty]
    public partial string Password { get; set; } = "";

    [ObservableProperty]
    public partial string ApiKeyName { get; set; } = "";

    [ObservableProperty]
    public partial string ApiKeyValue { get; set; } = "";

    public static IReadOnlyList<string> ApiKeyPlaces { get; } = ["Header", "Query Params"];

    /// <summary><see cref="ApiKeyPlaces"/> as the choice shows them, in Karvon's language.</summary>
    public IReadOnlyList<string> ApiKeyPlaceNames => [.. ApiKeyPlaces.Select(L.T)];

    [ObservableProperty]
    public partial int ApiKeyPlace { get; set; }

    // ---- OAuth 2.0's token ------------------------------------------------------------------------------------

    /// <summary>The sign-in it is sent with, its own as it is typed here or the one it inherits.</summary>
    PostmanAuth? EffectiveAuth => CurrentAuth() ?? (Item is { } item ? PostmanSender.Inherited(item) : null);

    public bool IsOAuth => EffectiveAuth is { Type: PostmanAuth.OAuth2 } auth && auth["accessToken"].Length == 0;

    public bool CanGetToken => IsOAuth && PostmanOAuth.CanAsk(EffectiveAuth!) && !IsGettingToken;

    PostmanToken? KeptToken => IsOAuth && EffectiveAuth is { } auth ? Host.OAuth.Token(auth, Resolving()) : null;

    public bool HasToken => KeptToken is not null;

    public string TokenText => KeptToken switch
    {
        null => L.T("No access token yet."),
        { IsExpired: true, RefreshToken: not null } => L.T("The access token ended: it is refreshed when the request is sent."),
        { IsExpired: true } => L.T("The access token ended."),
        { Expires: { } at } => L.F("There is an access token, until {0:t}.", at.ToLocalTime()),
        _ => L.T("There is an access token."),
    };

    Func<string, string> Resolving()
    {
        var scope = new PostmanScope(_collection, Host.Library.Active, Host.Library.Globals);
        return text => scope.Put(text);
    }

    void Tokened()
    {
        if (_loading)
            return;
        foreach (var name in new[] { nameof(IsOAuth), nameof(CanGetToken), nameof(HasToken), nameof(TokenText) })
            OnPropertyChanged(name);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanGetToken))]
    public partial bool IsGettingToken { get; private set; }

    /// <summary>Why there is no token.</summary>
    [ObservableProperty]
    public partial string? TokenProblem { get; private set; }

    CancellationTokenSource? _gettingToken;

    [RelayCommand]
    public async Task GetTokenAsync()
    {
        if (IsGettingToken || EffectiveAuth is not { Type: PostmanAuth.OAuth2 } auth)
            return;
        (IsGettingToken, TokenProblem) = (true, null);
        _gettingToken = new CancellationTokenSource();
        try
        {
            await Host.Sender().GetTokenAsync(_collection, auth, _gettingToken.Token);
        }
        catch (PostmanException ex)
        {
            TokenProblem = ex.Message;
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            (IsGettingToken, _gettingToken) = (false, null);
            Tokened();
        }
    }

    [RelayCommand]
    void StopGettingToken() => _gettingToken?.Cancel();

    [RelayCommand]
    void ForgetToken()
    {
        if (EffectiveAuth is { } auth)
            Host.OAuth.Forget(auth, Resolving());
    }

    // ---- The rest ---------------------------------------------------------------------------------------------

    public static IReadOnlyList<string> BodyNames { get; } = ["none", "form-data", "x-www-form-urlencoded", "raw", "binary", "GraphQL"];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNoBody), nameof(IsFormData), nameof(IsUrlEncoded), nameof(IsRaw), nameof(IsBinary), nameof(IsGraphQl))]
    public partial int BodyIndex { get; set; }

    public string BodyMode => PostmanBody.Modes[Math.Clamp(BodyIndex, 0, PostmanBody.Modes.Count - 1)];

    public bool IsNoBody => BodyMode == PostmanBody.None;

    public bool IsFormData => BodyMode == PostmanBody.FormData;

    public bool IsUrlEncoded => BodyMode == PostmanBody.UrlEncoded;

    public bool IsRaw => BodyMode == PostmanBody.RawMode;

    public bool IsBinary => BodyMode == PostmanBody.FileMode;

    public bool IsGraphQl => BodyMode == PostmanBody.GraphQl;

    public PostmanRows Form { get; } = new();

    public PostmanRows FormData { get; } = new(canBeFiles: true);

    public static IReadOnlyList<string> Languages { get; } = ["json", "text", "xml", "html", "javascript"];

    [ObservableProperty]
    public partial string Language { get; set; } = "json";

    [ObservableProperty]
    public partial string Raw { get; set; } = "";

    [ObservableProperty]
    public partial string BodyFile { get; set; } = "";

    [ObservableProperty]
    public partial string GraphQuery { get; set; } = "";

    [ObservableProperty]
    public partial string GraphVariables { get; set; } = "";

    [ObservableProperty]
    public partial string PreRequest { get; set; } = "";

    [ObservableProperty]
    public partial string Tests { get; set; } = "";

    [ObservableProperty]
    public partial string Description { get; set; } = "";

    /// <summary>The editors' texts are to be read again (the request was).</summary>
    public event Action? Loaded;

    static readonly HashSet<string> Kept =
    [
        nameof(Method), nameof(Url), nameof(AuthIndex), nameof(Token), nameof(Username), nameof(Password), nameof(ApiKeyName), nameof(ApiKeyValue), nameof(ApiKeyPlace),
        nameof(BodyIndex), nameof(Language), nameof(Raw), nameof(BodyFile), nameof(GraphQuery), nameof(GraphVariables),
        nameof(PreRequest), nameof(Tests), nameof(Description),
    ];

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (_loading || e.PropertyName is not { } name || !Kept.Contains(name))
            return;
        if (name == nameof(Url) && !PostmanCurl.Is(Url))
            SyncParams();
        Touched();
    }

    void Touched()
    {
        if (_loading)
            return;
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(Title));
        WriteCode();
    }

    /// <summary>The URL typed: its query's rows follow (those that are off stay), and its path's names.</summary>
    void SyncParams()
    {
        if (_syncing)
            return;
        _syncing = true;
        var fresh = new Queue<PostmanPair>(PostmanRequest.QueryOf(Url));
        var rows = new List<PostmanPair>();
        foreach (var old in Params.Pairs)
            if (!old.Enabled)
                rows.Add(old);
            else if (fresh.TryDequeue(out var pair))
                rows.Add(pair with { Description = old.Key == pair.Key ? old.Description : "" });
        Params.Load([.. rows, .. fresh]);
        SyncPath();
        _syncing = false;
    }

    /// <summary>A row of the query changed: the URL follows.</summary>
    void SyncUrl()
    {
        if (_syncing || _loading)
            return;
        _syncing = true;
        Url = PostmanRequest.WithQuery(Url, Params.Pairs);
        _syncing = false;
    }

    void SyncPath()
    {
        var names = PostmanRequest.PathNames(Url);
        if (names.SequenceEqual(PathVariables.Rows.Select(r => r.Key)))
            return;
        var before = PathVariables.Pairs;
        PathVariables.Load(names.Select(n => before.FirstOrDefault(p => p.Key == n) ?? new PostmanPair(n, "")));
        OnPropertyChanged(nameof(HasPathVariables));
    }

    /// <summary>The request as its collection has it.</summary>
    public void Reload()
    {
        if (Item is not { } item)
            return;
        Fill(item.Read());
        // As these rows and texts say it: what is compared with from now on.
        _saved = Current();
        Loaded?.Invoke();
        OnPropertyChanged(nameof(IsDirty));
        Named();
        WriteCode();
    }

    /// <summary>
    /// A cURL command pasted in the URL (a browser's Copy as cURL, an API's docs): the request it sends, here, to be saved;
    /// its scripts and description stay, and its sign-in when the command has none.
    /// </summary>
    public void Paste(PostmanRequest pasted)
    {
        var current = Current();
        Fill(pasted with { Auth = pasted.Auth ?? current.Auth, PreRequest = current.PreRequest, Tests = current.Tests, Description = current.Description });
        Loaded?.Invoke();
        Touched();
        Host.Status(L.T("The cURL command was read into the request: Save keeps it."));
    }

    /// <summary>A cURL command put in the URL at once (pasted, not typed): read as the request.</summary>
    partial void OnUrlChanged(string? oldValue, string newValue)
    {
        if (_loading || PostmanCurl.Is(oldValue ?? "") || PostmanCurl.Parse(newValue) is not { } pasted)
            return;
        // After the URL box has put its text: then the request's, URL and all.
        Avalonia.Threading.Dispatcher.UIThread.Post(() => Paste(pasted));
    }

    void Fill(PostmanRequest request)
    {
        _loading = true;
        Method = request.Method;
        Url = request.Url;
        Params.Load(request.Query);
        var path = PostmanRequest.PathNames(request.Url);
        PathVariables.Load(path.Select(n => request.Path.FirstOrDefault(p => p.Key == n) ?? new PostmanPair(n, "")));
        OnPropertyChanged(nameof(HasPathVariables));
        Headers.Load(request.Headers);
        LoadAuth(request.Auth);
        BodyIndex = Math.Max(0, PostmanBody.Modes.ToList().IndexOf(request.Body.Mode));
        Raw = request.Body.Raw;
        Language = request.Body.Mode == PostmanBody.RawMode ? request.Body.Language : "json";
        Form.Load(request.Body.Mode == PostmanBody.UrlEncoded ? request.Body.Pairs : []);
        FormData.Load(request.Body.Mode == PostmanBody.FormData ? request.Body.Pairs : []);
        BodyFile = request.Body.File;
        GraphQuery = request.Body.Query;
        GraphVariables = request.Body.Variables;
        PreRequest = request.PreRequest;
        Tests = request.Tests;
        Description = request.Description;
        _loading = false;
    }

    void LoadAuth(PostmanAuth? auth)
    {
        var index = Array.FindIndex(AuthChoices, c => c.Type == auth?.Type);
        _otherAuth = index < 0 ? auth : null;
        AuthNames.Clear();
        foreach (var (_, name) in AuthChoices)
            AuthNames.Add(L.T(name));
        if (_otherAuth is not null)
            AuthNames.Add(L.F("{0} (not sent by Karvon)", _otherAuth.Type));
        AuthIndex = index < 0 ? AuthChoices.Length : index;
        Token = auth?.Type == PostmanAuth.Bearer ? auth["token"] : "";
        Username = auth?.Type == PostmanAuth.Basic ? auth["username"] : "";
        Password = auth?.Type == PostmanAuth.Basic ? auth["password"] : "";
        ApiKeyName = auth?.Type == PostmanAuth.ApiKey ? auth["key"] : "";
        ApiKeyValue = auth?.Type == PostmanAuth.ApiKey ? auth["value"] : "";
        ApiKeyPlace = auth?.Type == PostmanAuth.ApiKey && auth["in"] == "query" ? 1 : 0;
        AuthFields.Load(auth);
        AuthFields.Show(AuthType);
        _auth = auth;
    }

    /// <summary>The sign-in read: its values that are not shown stay.</summary>
    PostmanAuth? _auth;

    PostmanAuth? CurrentAuth()
    {
        if (IsOtherAuth)
            return _otherAuth;
        if (AuthType is not { } type)
            return null;
        var values = _auth?.Type == type ? new Dictionary<string, string>(_auth.Values) : [];
        switch (type)
        {
            case PostmanAuth.Bearer:
                values["token"] = Token;
                break;
            case PostmanAuth.Basic:
                (values["username"], values["password"]) = (Username, Password);
                break;
            case PostmanAuth.ApiKey:
                (values["key"], values["value"]) = (ApiKeyName, ApiKeyValue);
                if (ApiKeyPlace == 1 || values.ContainsKey("in"))
                    values["in"] = ApiKeyPlace == 1 ? "query" : "header";
                break;
            case PostmanAuth.OAuth2 or PostmanAuth.Aws or PostmanAuth.Digest or PostmanAuth.Ntlm:
                AuthFields.Put(type, values);
                break;
        }
        return new PostmanAuth(type, values) { Lists = _auth?.Type == type ? _auth.Lists : new Dictionary<string, IReadOnlyList<PostmanPair>>() };
    }

    /// <summary>The request as it is here.</summary>
    public PostmanRequest Current() => new()
    {
        Method = Method.Trim().ToUpperInvariant(),
        Url = Url,
        Query = Params.Pairs,
        Path = PathVariables.Pairs,
        Headers = Headers.Pairs,
        Auth = CurrentAuth(),
        Body = new PostmanBody(BodyMode)
        {
            Raw = Raw,
            Language = Language,
            Pairs = IsFormData ? FormData.Pairs : Form.Pairs,
            File = BodyFile,
            Query = GraphQuery,
            Variables = GraphVariables,
        },
        PreRequest = PreRequest,
        Tests = Tests,
        Description = Description,
    };

    public override bool IsDirty => !Current().Same(_saved);

    /// <summary>Put in its collection, which is written to its file; one changed on disk meanwhile is read again first.</summary>
    public override bool Save()
    {
        if (!IsDirty)
            return false;
        try
        {
            if (_collection.IsStale)
                _collection.Reload();
            var item = Item ?? _collection.Find(_path) ?? Restore();
            (_node, _path) = (item.Node, _collection.PathOf(item));
            var current = Current();
            current.Write(item.Node);
            _saved = current;
            Host.Library.Save(_collection);
            OnPropertyChanged(nameof(IsDirty));
            Named();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PostmanException)
        {
            Host.Status(L.F("{0} was not saved: {1}", Name, ex.Message));
            return false;
        }
    }

    /// <summary>It was removed from its collection (by another program): it is put back, at its end.</summary>
    PostmanItem Restore() => _collection.Add(null, _path.Split('/')[^1], isFolder: false);

    [RelayCommand]
    void SaveRequest() => Save();

    // ---- Sent -------------------------------------------------------------------------------------------------

    public string EnvironmentText => Host.Library.Active?.Name ?? L.T("No environment");

    [ObservableProperty]
    public partial bool IsSending { get; private set; }

    [RelayCommand]
    public async Task SendAsync()
    {
        if (IsSending || Item is not { } item)
            return;
        IsSending = true;
        _sending = new CancellationTokenSource();
        try
        {
            var sent = Current();
            var result = await Host.Sender().SendAsync(item, sent, _sending.Token);
            Show(result);
            var e = result.Exchange;
            Host.History.Add(new PostmanHistoryEntry(DateTimeOffset.Now, sent.Method, sent.Url, Name, File, _path, e.Status, e.Error, e.Elapsed.TotalMilliseconds) { Result = result });
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            IsSending = false;
            _sending = null;
        }
    }

    [RelayCommand]
    void Cancel() => _sending?.Cancel();

    /// <summary>What came back, here or from Claude's call.</summary>
    public void Show(PostmanResult result)
    {
        _history.Insert(0, result);
        if (_history.Count > 20)
            _history.RemoveAt(20);
        Result = result;
        if (result.Exchange.Error is null && result is { ScriptError: not null } or { Failed: > 0 })
            ResponseTab = "tests";
        else if (ResponseTab == "tests" && result.Tests.Count == 0)
            ResponseTab = "body";
        History.Clear();
        foreach (var earlier in _history)
            History.Add(earlier);
    }

    /// <summary>This session's results, the latest first.</summary>
    public ObservableCollection<PostmanResult> History { get; } = [];

    [RelayCommand]
    void ShowEarlier(PostmanResult? result)
    {
        if (result is not null)
            Result = result;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResult), nameof(CanSaveExample), nameof(StatusText), nameof(IsSuccess), nameof(IsFailure), nameof(Summary), nameof(BodyText), nameof(BodyPath), nameof(HeadersText),
        nameof(RequestText), nameof(CookiesText), nameof(ConsoleText), nameof(TestRows), nameof(TestsTitle), nameof(HasFailedTests), nameof(ScriptError), nameof(MissingText))]
    public partial PostmanResult? Result { get; set; }

    public bool HasResult => Result is not null;

    /// <summary>A body that is not text (a PDF, a picture) shows as its preview; text as it was shown (pretty or raw).</summary>
    partial void OnResultChanged(PostmanResult? value)
    {
        CloseView();
        BodyView = IsBytes ? "preview" : BodyView == "preview" ? "pretty" : BodyView;
        if (IsBodyPreview)
            ShowPreview();
        OnPropertyChanged(nameof(RawText));
        OnPropertyChanged(nameof(IsHtml));
        OnPropertyChanged(nameof(CanSaveResponse));
    }

    HttpExchange? Exchange => Result?.Exchange;

    public string StatusText => Exchange?.StatusText ?? "";

    public bool IsSuccess => Exchange?.Succeeded == true;

    public bool IsFailure => Exchange is { Succeeded: false };

    public string Summary => Result?.Example is { } example ? L.F("Example: {0}", example)
        : Exchange is { Error: null } e ? $"{e.Elapsed.TotalMilliseconds:0} ms · {Size(e.Size)}" + (e.ContentType is { } type ? $" · {type}" : "") : "";

    /// <summary>An example saved with the request, shown as what came back (its status, headers and body).</summary>
    public void ShowExample(JsonObject example)
    {
        var headers = example.Objects("header").Select(h => (Name: h.Text("key") ?? "", Value: h.Text("value") ?? "")).ToList();
        var body = example.Text("body") ?? "";
        var type = headers.FirstOrDefault(h => h.Name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)).Value?.Split(';')[0].Trim()
            ?? example.Text("_postman_previewlanguage") switch { "json" => "application/json", "html" => "text/html", "xml" => "application/xml", _ => null };
        var code = example["code"] is JsonValue value && value.TryGetValue<int>(out var number) ? number : 0;
        var exchange = new HttpExchange(Method, Url, [], null)
        {
            Status = code,
            Reason = example.Text("status") ?? "",
            Headers = headers,
            ContentType = type,
            RawBody = body,
            Body = HttpRunner.Pretty(body, type),
            Size = System.Text.Encoding.UTF8.GetByteCount(body),
        };
        Result = new PostmanResult(_path, exchange) { Example = example.Text("name") ?? L.T("Example") };
        ResponseTab = "body";
    }

    public bool CanSaveExample => Result is { Example: null, Exchange.Error: null };

    /// <summary>
    /// What came back saved with the request, as Postman's Save as Example: in the collection's file, with the request as it is
    /// written (its variables by their names), the status, the headers and the body.
    /// </summary>
    [RelayCommand]
    async Task SaveExampleAsync()
    {
        if (Exchange is not { Error: null } e || Result is { Example: not null })
            return;
        if (await Host.AskAsync(L.T("Save as Example"), L.T("Its name. It is written in the collection's file with what came back, a token in it too."), Name) is not { Length: > 0 } name)
            return;
        try
        {
            if (_collection.IsStale)
                _collection.Reload();
            var item = Item ?? _collection.Find(_path) ?? throw new PostmanException($"{Name} is no longer in {_collection.Name}.");
            var written = new JsonObject();
            Current().Write(written);
            var language = e.ContentType switch
            {
                { } t when t.Contains("json", StringComparison.OrdinalIgnoreCase) => "json",
                { } t when t.Contains("html", StringComparison.OrdinalIgnoreCase) => "html",
                { } t when t.Contains("xml", StringComparison.OrdinalIgnoreCase) => "xml",
                _ => "text",
            };
            var example = new JsonObject
            {
                ["name"] = name,
                ["originalRequest"] = written["request"]?.DeepClone(),
                ["status"] = e.Reason,
                ["code"] = e.Status,
                ["_postman_previewlanguage"] = language,
                ["header"] = new JsonArray([.. e.Headers.Select(h => (JsonNode)new JsonObject { ["key"] = h.Name, ["value"] = h.Value })]),
                ["cookie"] = new JsonArray(),
                ["body"] = e.RawBody.Length > 0 || e.Bytes is not null ? e.RawBody : e.Body,
            };
            if (item.Node["response"] is not JsonArray examples)
                item.Node["response"] = examples = [];
            examples.Add(example);
            Host.Library.Save(_collection);
            Host.Status(L.F("{0} was saved as an example of {1}.", name, Name));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PostmanException)
        {
            Host.Status(L.F("The example was not saved: {0}", ex.Message));
        }
    }

    static string Size(long bytes) => bytes < 1024 ? $"{bytes} B" : bytes < 1024 * 1024 ? $"{bytes / 1024.0:0.#} KB" : $"{bytes / 1024.0 / 1024.0:0.#} MB";

    public string BodyText => Exchange?.Error ?? Exchange?.Body ?? "";

    /// <summary>A name for the body's highlighting.</summary>
    public string BodyPath => Exchange?.ContentType switch
    {
        { } t when t.Contains("json", StringComparison.OrdinalIgnoreCase) => "response.json",
        { } t when t.Contains("html", StringComparison.OrdinalIgnoreCase) => "response.html",
        { } t when t.Contains("xml", StringComparison.OrdinalIgnoreCase) => "response.xml",
        _ => "response.txt",
    };

    public string HeadersText => Exchange is { } e ? string.Join('\n', e.Headers.Select(h => $"{h.Name}: {h.Value}")) : "";

    public string RequestText => Exchange is { } e
        ? $"{e.Method} {e.Url}\n" + string.Join('\n', e.RequestHeaders.Select(h => $"{h.Name}: {h.Value}")) + (e.RequestBody is { } b ? $"\n\n{b}" : "")
        : "";

    /// <summary>The cookies its server set, sent with the next request to it.</summary>
    public string CookiesText => Exchange is { } e && Uri.TryCreate(e.Url, UriKind.Absolute, out var uri) && Host.Cookies.For(uri) is { Count: > 0 } cookies
        ? string.Join('\n', cookies.Select(c => $"{c.Name}={c.Value}; domain={c.Domain}; path={c.Path}{(c.Expires is { } at ? $"; expires={at.ToLocalTime():g}" : "")}{(c.Secure ? "; secure" : "")}{(c.HttpOnly ? "; httpOnly" : "")}"))
        : L.T("No cookies.");

    void OnCookiesChanged() => Avalonia.Threading.Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(CookiesText)));

    [RelayCommand]
    void ShowCookies() => Host.ShowCookies();

    public string ConsoleText => Result is { Console.Count: > 0 } result ? string.Join('\n', result.Console) : L.T("Nothing was printed.");

    public IReadOnlyList<PostmanTest> TestRows => Result?.Tests ?? [];

    public string TestsTitle => Result is { Tests.Count: > 0 } r ? L.F("Tests ({0}/{1})", r.Passed, r.Tests.Count(t => !t.IsSkipped)) : L.T("Tests");

    public bool HasFailedTests => Result is { Failed: > 0 };

    public string? ScriptError => Result?.ScriptError is { } error ? L.F("A script stopped: {0}", error) : null;

    public string? MissingText => Result is { Missing.Count: > 0 } r && Exchange?.Error is null ? L.F("Without a value, sent as written: {0}", string.Join(", ", r.Missing.Select(m => $"{{{{{m}}}}}"))) : null;

    // ---- The body: Pretty, Raw, Preview, saved --------------------------------------------------------------------

    /// <summary>How the body shows: "pretty" (JSON indented, highlighted), "raw" (as it came) or "preview" (a PDF's pages, a picture).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBodyPretty), nameof(IsBodyRaw), nameof(IsBodyPreview))]
    public partial string BodyView { get; set; } = "pretty";

    public bool IsBodyPretty => BodyView == "pretty";

    public bool IsBodyRaw => BodyView == "raw";

    public bool IsBodyPreview => BodyView == "preview";

    [RelayCommand]
    void ShowBodyView(string? view)
    {
        BodyView = view ?? "pretty";
        if (IsBodyPreview)
            ShowPreview();
    }

    /// <summary>The body as it came: not indented, not highlighted.</summary>
    public string RawText => Exchange?.Error ?? (Exchange is { RawBody.Length: > 0 } e ? e.RawBody : Exchange?.Body) ?? "";

    /// <summary>A body of bytes, not text (a PDF, a picture, a zip).</summary>
    bool IsBytes => Exchange is { Error: null, RawBody.Length: 0, Size: > 0 };

    public bool IsHtml => Exchange is { Error: null, ContentType: { } type } && type.Contains("html", StringComparison.OrdinalIgnoreCase);

    readonly List<string> _responseFolders = [];
    string? _responseFile;
    PostmanResult? _previewed;

    /// <summary>The response's page in the preview: a PDF's pages, a picture, drawn by the module that shows such files.</summary>
    [ObservableProperty]
    public partial DocumentTab? Preview { get; private set; }

    /// <summary>Why the preview has no page (an HTML page opens in the browser, no module shows such a file); null when it has one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanOpenOutside))]
    public partial string? PreviewText { get; private set; }

    /// <summary>The response can be opened with the system's program (an HTML page in the browser).</summary>
    public bool CanOpenOutside => _responseFile is not null && Preview is null;

    void ShowPreview()
    {
        if (Result == _previewed && (Preview is not null || PreviewText is not null))
            return;
        CloseView();
        _previewed = Result;
        if (Exchange is not { Error: null } e || e.Size == 0)
        {
            PreviewText = L.T("Nothing came back to preview.");
            return;
        }
        if (e.Bytes is not { } bytes)
        {
            PreviewText = L.T("This response was kept as text only (Claude's, or a run's): send the request again to preview it.");
            return;
        }
        try
        {
            var folder = Directory.CreateTempSubdirectory("karvon-response-").FullName;
            _responseFolders.Add(folder);
            _responseFile = Path.Combine(folder, ResponseName(e));
            System.IO.File.WriteAllBytes(_responseFile, bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            PreviewText = L.F("The response could not be written for its preview: {0}", ex.Message);
            return;
        }
        if (IsHtml)
            PreviewText = L.T("An HTML page: Karvon draws no web page itself. Open it in the browser.");
        else if ((Preview = Host.ViewOf(_responseFile)) is null)
            PreviewText = L.F("Karvon shows no {0} itself: save it, or open it with the system's program.", e.ContentType ?? L.T("file of this kind"));
        else
            PreviewText = null;
        OnPropertyChanged(nameof(CanOpenOutside));
    }

    /// <summary>The preview's page let go of, and its file deleted.</summary>
    void CloseView()
    {
        var view = Preview;
        Preview = null;
        PreviewText = null;
        _previewed = null;
        _responseFile = null;
        view?.Dispose();
        foreach (var folder in _responseFolders.ToList())
            try
            {
                Directory.Delete(folder, recursive: true);
                _responseFolders.Remove(folder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Held by the page's engine a moment longer: deleted with the next one, or when the document closes.
            }
    }

    [RelayCommand]
    void OpenOutside()
    {
        if (_responseFile is { } file)
            Host.OpenOutside(file);
    }

    /// <summary>The response's file name: the one its Content-Disposition gives, else "response" with its type's extension.</summary>
    internal static string ResponseName(HttpExchange exchange)
    {
        var disposition = exchange.Headers.FirstOrDefault(h => h.Name.Equals("Content-Disposition", StringComparison.OrdinalIgnoreCase)).Value;
        if (disposition is not null && System.Net.Http.Headers.ContentDispositionHeaderValue.TryParse(disposition, out var parsed)
            && (parsed.FileNameStar ?? parsed.FileName)?.Trim('"') is { Length: > 0 } given
            && Path.GetFileName(given.Replace('\\', '/')) is { Length: > 0 } name && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && name is not ("." or ".."))
            return name;
        var type = exchange.ContentType?.ToLowerInvariant() ?? "";
        var extension = type switch
        {
            "application/pdf" => ".pdf",
            "image/png" => ".png",
            "image/jpeg" or "image/jpg" => ".jpg",
            "image/gif" => ".gif",
            "image/webp" => ".webp",
            "image/bmp" => ".bmp",
            "image/svg+xml" => ".svg",
            "image/x-icon" or "image/vnd.microsoft.icon" => ".ico",
            "video/mp4" => ".mp4",
            "video/webm" => ".webm",
            "audio/mpeg" => ".mp3",
            "audio/wav" or "audio/x-wav" => ".wav",
            "audio/ogg" => ".ogg",
            "application/vnd.openxmlformats-officedocument.wordprocessingml.document" => ".docx",
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" => ".xlsx",
            "application/vnd.openxmlformats-officedocument.presentationml.presentation" => ".pptx",
            "application/msword" => ".doc",
            "application/vnd.ms-excel" => ".xls",
            "application/rtf" or "text/rtf" => ".rtf",
            "application/vnd.oasis.opendocument.text" => ".odt",
            "application/vnd.oasis.opendocument.spreadsheet" => ".ods",
            "application/zip" => ".zip",
            "text/html" => ".html",
            "text/csv" => ".csv",
            "text/plain" => ".txt",
            "application/xml" or "text/xml" => ".xml",
            _ when type.Contains("json", StringComparison.Ordinal) => ".json",
            _ when type.Contains("xml", StringComparison.Ordinal) => ".xml",
            _ => ".bin",
        };
        return "response" + extension;
    }

    public bool CanSaveResponse => Exchange is { Error: null, Size: > 0 } || Exchange is { Error: null, Body.Length: > 0 };

    /// <summary>Where to save the response, asked in the window it is in (set by the view; the tests' own in theirs).</summary>
    public Func<string, Task<string?>>? AskSavePath { get; set; }

    [RelayCommand]
    async Task SaveResponseAsync()
    {
        if (Exchange is not { Error: null } e || AskSavePath is not { } ask || await ask(ResponseName(e)) is not { Length: > 0 } path)
            return;
        try
        {
            await System.IO.File.WriteAllBytesAsync(path, e.Bytes ?? System.Text.Encoding.UTF8.GetBytes(e.RawBody.Length > 0 ? e.RawBody : e.Body));
            Host.Status(L.F("The response was saved to {0}.", path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Host.Status(L.F("The response was not saved: {0}", ex.Message));
        }
    }

    // ---- Code: the request as cURL, C#, Python, JavaScript ------------------------------------------------------

    public static IReadOnlyList<string> CodeLanguages => PostmanCode.Languages;

    /// <summary>The Code panel beside the request, as Postman's (&lt;/&gt;).</summary>
    [ObservableProperty]
    public partial bool IsCodeOpen { get; set; }

    [ObservableProperty]
    public partial string CodeLanguage { get; set; } = PostmanCode.Curl;

    [ObservableProperty]
    public partial string CodeText { get; private set; } = "";

    /// <summary>What the code leaves out (a digest sign-in, a token not got yet); null when nothing.</summary>
    [ObservableProperty]
    public partial string? CodeNote { get; private set; }

    [RelayCommand]
    void ToggleCode() => IsCodeOpen = !IsCodeOpen;

    partial void OnIsCodeOpenChanged(bool value) => WriteCode();

    partial void OnCodeLanguageChanged(string value) => WriteCode();

    int _coding;

    /// <summary>The request as code, with the environment's values in it: written again as it is changed.</summary>
    async void WriteCode()
    {
        if (!IsCodeOpen || Item is not { } item)
            return;
        var at = ++_coding;
        try
        {
            var snippet = await Host.Sender().SnippetAsync(item, Current());
            if (at != _coding)
                return;
            CodeText = PostmanCode.Write(CodeLanguage, snippet);
            CodeNote = snippet.Note is { } note ? L.T(note) : null;
        }
        catch (PostmanException ex)
        {
            if (at == _coding)
                (CodeText, CodeNote) = ("", ex.Message);
        }
    }

    /// <summary>A text put on the clipboard (set by the view; the tests' own in theirs).</summary>
    public Func<string, Task>? Copy { get; set; }

    [RelayCommand]
    async Task CopyCodeAsync()
    {
        if (Copy is { } copy && CodeText.Length > 0)
        {
            await copy(CodeText);
            Host.Status(L.F("{0} was copied.", CodeLanguage));
        }
    }

    // ---- Tabs -------------------------------------------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsParams), nameof(IsAuth), nameof(IsHeaders), nameof(IsBody), nameof(IsPreRequest), nameof(IsTests), nameof(IsDocs))]
    public partial string Tab { get; set; } = "params";

    public bool IsParams => Tab == "params";

    public bool IsAuth => Tab == "auth";

    public bool IsHeaders => Tab == "headers";

    public bool IsBody => Tab == "body";

    public bool IsPreRequest => Tab == "prerequest";

    public bool IsTests => Tab == "tests";

    public bool IsDocs => Tab == "docs";

    [RelayCommand]
    void ShowTab(string? tab) => Tab = tab ?? "params";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsResponseBody), nameof(IsResponseHeaders), nameof(IsResponseCookies), nameof(IsResponseTests), nameof(IsResponseConsole), nameof(IsResponseRequest))]
    public partial string ResponseTab { get; set; } = "body";

    public bool IsResponseBody => ResponseTab == "body";

    public bool IsResponseHeaders => ResponseTab == "headers";

    public bool IsResponseCookies => ResponseTab == "cookies";

    public bool IsResponseTests => ResponseTab == "tests";

    public bool IsResponseConsole => ResponseTab == "console";

    public bool IsResponseRequest => ResponseTab == "request";

    [RelayCommand]
    void ShowResponseTab(string? tab) => ResponseTab = tab ?? "body";

    public override void Dispose()
    {
        CloseView();
        _sending?.Cancel();
        _gettingToken?.Cancel();
        Host.Library.Changed -= OnLibraryChanged;
        Host.OAuth.Changed -= Tokened;
        Host.Cookies.Changed -= OnCookiesChanged;
    }
}
