using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Karvon.Claude.Network;

/// <summary>An agent on the network: its name (by its folder: arche-agent_1) and the folder it works in.</summary>
public sealed record AgentInfo(string Name, string Folder);

/// <summary>A message one agent sends another.</summary>
public sealed record AgentMessage(string From, string FromFolder, string To, string Text);

/// <summary>This Karvon window's agent on the network: its name once the host has given it.</summary>
public sealed class AgentSeat
{
    readonly AgentNetwork _network;

    internal AgentSeat(AgentNetwork network, string folder, Func<AgentMessage, Task<bool>> deliver)
    {
        _network = network;
        Folder = folder;
        Deliver = deliver;
    }

    public string Key { get; } = Guid.NewGuid().ToString("N");

    public string Folder { get; private set; }

    /// <summary>"arche-agent_1": given by the host, null until then.</summary>
    public string? Name { get; internal set; }

    /// <summary>A message for it: whether it was taken.</summary>
    internal Func<AgentMessage, Task<bool>> Deliver { get; }

    /// <summary>Another folder opened in its window: another name.</summary>
    public void MoveTo(string folder)
    {
        if (folder == Folder)
            return;
        Folder = folder;
        _network.Announce();
    }

    public void Leave() => _network.Leave(this);

    /// <summary>A message to another agent, by its name: why it did not reach it, or null.</summary>
    public Task<string?> SendAsync(string to, string text, CancellationToken ct = default) => _network.SendAsync(this, to, text, ct);
}

/// <summary>
/// The agents of the Karvon windows on this computer, talking to each other. The first window to start hosts it: a
/// WebSocket on 127.0.0.1 whose address and key it writes where only the user reads (agents.json in Karvon's folder,
/// which no agent reaches); the others connect to it. Each says what its agents are; the host names them by their folder
/// (arche-agent_1, arche-agent_2...) and tells everyone who is there, and it passes a message to the agent it is for.
/// When the host closes, another window hosts it.
/// </summary>
public sealed class AgentNetwork : IAsyncDisposable
{
    static AgentNetwork? _shared;

    /// <summary>The one of this Karvon Studio.</summary>
    public static AgentNetwork Shared => _shared ??= new AgentNetwork(Path.Combine(Karvon.Services.Settings.ConfigDirectory, "agents"));

    const int MaxText = 64 * 1024;
    static readonly TimeSpan Answer = TimeSpan.FromSeconds(15);

    readonly string _folder;
    readonly Lock _lock = new();
    readonly List<AgentSeat> _seats = [];
    readonly CancellationTokenSource _stop = new();
    Task? _running;

    // Hosting it.
    FileStream? _owner;
    HttpListener? _listener;
    string? _key;
    readonly List<Peer> _peers = [];
    readonly Dictionary<string, string> _names = [];
    readonly Dictionary<string, TaskCompletionSource<bool>> _delivering = [];

    // Connected to the host.
    Peer? _host;
    readonly Dictionary<string, TaskCompletionSource<string?>> _sending = [];

    List<Entry> _directory = [];

    public AgentNetwork(string folder) => _folder = folder;

    /// <summary>How long a window waits before it tries again to host or to reach the host.</summary>
    public TimeSpan Retry { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Who is there now changed.</summary>
    public event Action? Changed;

    /// <summary>The agents there are now, this window's among them.</summary>
    public IReadOnlyList<AgentInfo> Agents
    {
        get
        {
            lock (_lock)
                return [.. _directory.Select(e => new AgentInfo(e.Name, e.Folder))];
        }
    }

    public bool IsHost => _listener is not null;

    /// <summary>An agent of this window joins: it is named, and its messages come to <paramref name="deliver"/>.</summary>
    public AgentSeat Join(string folder, Func<AgentMessage, Task<bool>> deliver)
    {
        var seat = new AgentSeat(this, folder, deliver);
        lock (_lock)
        {
            _seats.Add(seat);
            _running ??= Task.Run(() => RunAsync(_stop.Token));
        }
        Announce();
        return seat;
    }

    internal void Leave(AgentSeat seat)
    {
        lock (_lock)
            _seats.Remove(seat);
        Announce();
    }

    /// <summary>What this window's agents are, told: to everyone by the host, to the host by the others.</summary>
    internal void Announce()
    {
        if (IsHost)
            _ = PublishAsync();
        else if (_host is { } host)
            _ = host.SendAsync(Hello());
    }

    JsonObject Hello()
    {
        lock (_lock)
            return new JsonObject { ["t"] = "hello", ["agents"] = new JsonArray([.. _seats.Select(s => (JsonNode)new JsonObject { ["key"] = s.Key, ["folder"] = s.Folder })]) };
    }

    // ---- Who hosts it ---------------------------------------------------------------------------------------

    async Task RunAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                if (TryHost())
                    return;
                await ConnectAsync(stop);
            }
            catch (Exception ex) when (ex is IOException or WebSocketException or HttpListenerException or JsonException or UnauthorizedAccessException or InvalidOperationException)
            {
            }
            catch (OperationCanceledException)
            {
                return;
            }
            try
            {
                await Task.Delay(Retry, stop);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    string LockFile => Path.Combine(_folder, "agents.lock");

    string AddressFile => Path.Combine(_folder, "agents.json");

    /// <summary>The network hosted here, if no window does: its address and key written for the others.</summary>
    bool TryHost()
    {
        System.IO.Directory.CreateDirectory(_folder);
        try
        {
            _owner = new FileStream(LockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            return false;
        }
        var listener = new HttpListener();
        var port = FreePort();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/karvon-agents/");
        listener.Start();
        _key = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var file = new StreamWriter(new FileStream(AddressFile, options)))
            file.Write(new JsonObject { ["url"] = $"ws://127.0.0.1:{port}/karvon-agents/", ["key"] = _key }.ToJsonString());
        lock (_lock)
        {
            _listener = listener;
            // Those it knew while connected to the one that hosted it before keep their names.
            foreach (var entry in _directory)
                _names[entry.Key] = entry.Name;
        }
        _ = PublishAsync();
        _ = Task.Run(() => AcceptAsync(listener, _stop.Token));
        return true;
    }

    static int FreePort()
    {
        var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    async Task AcceptAsync(HttpListener listener, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync();
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                return;
            }
            _ = Task.Run(() => ServeAsync(context, stop));
        }
    }

    async Task ServeAsync(HttpListenerContext context, CancellationToken stop)
    {
        var given = Encoding.UTF8.GetBytes(context.Request.QueryString["key"] ?? "");
        if (!context.Request.IsWebSocketRequest || _key is not { } key || !CryptographicOperations.FixedTimeEquals(given, Encoding.UTF8.GetBytes(key)))
        {
            context.Response.StatusCode = 403;
            context.Response.Close();
            return;
        }
        WebSocket socket;
        try
        {
            socket = (await context.AcceptWebSocketAsync(null)).WebSocket;
        }
        catch (Exception ex) when (ex is WebSocketException or HttpListenerException)
        {
            return;
        }
        var peer = new Peer(socket);
        lock (_lock)
            _peers.Add(peer);
        try
        {
            await foreach (var message in peer.ReadAsync(stop))
                await OnPeerAsync(peer, message);
        }
        finally
        {
            lock (_lock)
                _peers.Remove(peer);
            peer.Dispose();
            await PublishAsync();
        }
    }

    // ---- The host's part -------------------------------------------------------------------------------------

    async Task OnPeerAsync(Peer peer, JsonObject message)
    {
        switch (Str(message, "t"))
        {
            case "hello":
                lock (_lock)
                    peer.Agents = [.. (message["agents"] as JsonArray ?? []).OfType<JsonObject>()
                        .Select(a => (Key: Str(a, "key") ?? "", Folder: Str(a, "folder") ?? "")).Where(a => a.Key.Length > 0)];
                await PublishAsync();
                break;
            case "send":
                var problem = await RouteAsync(Str(message, "from") ?? "", Str(message, "to") ?? "", Str(message, "text") ?? "");
                await peer.SendAsync(new JsonObject { ["t"] = "result", ["id"] = Str(message, "id"), ["problem"] = problem });
                break;
            case "delivered":
                TaskCompletionSource<bool>? waiting;
                lock (_lock)
                    _delivering.Remove(Str(message, "id") ?? "", out waiting);
                waiting?.TrySetResult(message["ok"]?.GetValue<bool>() == true);
                break;
        }
    }

    /// <summary>Everyone named (by its folder, a number for each of the same), and the list told to all.</summary>
    async Task PublishAsync()
    {
        List<Peer> peers;
        lock (_lock)
        {
            if (_listener is null)
                return;
            var all = _seats.Select(s => (s.Key, s.Folder, Peer: (Peer?)null))
                .Concat(_peers.SelectMany(p => p.Agents.Select(a => (a.Key, a.Folder, Peer: (Peer?)p)))).ToList();
            foreach (var gone in _names.Keys.Where(k => all.All(a => a.Key != k)).ToList())
                _names.Remove(gone);
            var directory = new List<Entry>();
            foreach (var (key, folder, owner) in all)
            {
                var stem = Stem(folder);
                // A folder that changed gives another name.
                if (!_names.TryGetValue(key, out var name) || !name.StartsWith(stem + "-agent_", StringComparison.Ordinal))
                {
                    var taken = _names.Where(n => n.Key != key).Select(n => n.Value).ToHashSet();
                    var number = 1;
                    while (taken.Contains($"{stem}-agent_{number}"))
                        number++;
                    _names[key] = name = $"{stem}-agent_{number}";
                }
                directory.Add(new Entry(key, name, folder, owner));
            }
            _directory = directory;
            foreach (var seat in _seats)
                seat.Name = _names.GetValueOrDefault(seat.Key);
            peers = [.. _peers];
        }
        Changed?.Invoke();
        var list = DirectoryMessage();
        foreach (var peer in peers)
            await peer.SendAsync(list);
    }

    JsonObject DirectoryMessage()
    {
        lock (_lock)
            return new JsonObject
            {
                ["t"] = "directory",
                ["agents"] = new JsonArray([.. _directory.Select(e => (JsonNode)new JsonObject { ["key"] = e.Key, ["name"] = e.Name, ["folder"] = e.Folder })]),
            };
    }

    static string Stem(string folder)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
        var stem = new string([.. (name.Length > 0 ? name : "karvon").Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '-')]);
        return stem.Length > 40 ? stem[..40] : stem;
    }

    /// <summary>A message passed to the agent it is for (here, or in the window it is in): why not, or null.</summary>
    async Task<string?> RouteAsync(string fromKey, string to, string text)
    {
        Entry? from, target;
        lock (_lock)
        {
            from = _directory.FirstOrDefault(e => e.Key == fromKey);
            target = _directory.FirstOrDefault(e => string.Equals(e.Name, to, StringComparison.OrdinalIgnoreCase));
        }
        if (from is null)
            return "You are not on the network yet: try again in a moment.";
        if (target is null)
            return $"No agent named {to} is on the network now. These are: {string.Join(", ", Agents.Select(a => a.Name))}.";
        if (target.Key == from.Key)
            return "That is you.";
        var message = new AgentMessage(from.Name, from.Folder, target.Name, text);
        if (target.Peer is null)
        {
            AgentSeat? seat;
            lock (_lock)
                seat = _seats.FirstOrDefault(s => s.Key == target.Key);
            return seat is not null && await seat.Deliver(message) ? null : $"{target.Name} did not take it.";
        }
        var id = Guid.NewGuid().ToString("N");
        var delivered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock)
            _delivering[id] = delivered;
        await target.Peer.SendAsync(new JsonObject
        {
            ["t"] = "deliver", ["id"] = id, ["key"] = target.Key, ["from"] = message.From, ["fromFolder"] = message.FromFolder, ["to"] = message.To, ["text"] = text,
        });
        try
        {
            return await delivered.Task.WaitAsync(Answer) ? null : $"{target.Name} did not take it.";
        }
        catch (TimeoutException)
        {
            return $"{target.Name} did not answer.";
        }
        finally
        {
            lock (_lock)
                _delivering.Remove(id);
        }
    }

    // ---- A window connected to the host ---------------------------------------------------------------------

    async Task ConnectAsync(CancellationToken stop)
    {
        if (!File.Exists(AddressFile))
            return;
        var address = JsonNode.Parse(await File.ReadAllTextAsync(AddressFile, stop))?.AsObject();
        if (Str(address, "url") is not { } url || Str(address, "key") is not { } key)
            return;
        var socket = new ClientWebSocket();
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            await socket.ConnectAsync(new Uri(url + "?key=" + Uri.EscapeDataString(key)), timeout.Token);
        }
        var host = new Peer(socket);
        _host = host;
        try
        {
            await host.SendAsync(Hello());
            await foreach (var message in host.ReadAsync(stop))
                await OnHostAsync(host, message);
        }
        finally
        {
            _host = null;
            host.Dispose();
            lock (_lock)
            {
                foreach (var waiting in _sending.Values)
                    waiting.TrySetResult("The network's host closed: try again in a moment.");
                _sending.Clear();
            }
        }
    }

    async Task OnHostAsync(Peer host, JsonObject message)
    {
        switch (Str(message, "t"))
        {
            case "directory":
                lock (_lock)
                {
                    _directory = [.. (message["agents"] as JsonArray ?? []).OfType<JsonObject>()
                        .Select(a => new Entry(Str(a, "key") ?? "", Str(a, "name") ?? "", Str(a, "folder") ?? "", null))];
                    foreach (var seat in _seats)
                        seat.Name = _directory.FirstOrDefault(e => e.Key == seat.Key)?.Name;
                }
                Changed?.Invoke();
                break;
            case "deliver":
                AgentSeat? seat2;
                lock (_lock)
                    seat2 = _seats.FirstOrDefault(s => s.Key == Str(message, "key"));
                var ok = seat2 is not null && await seat2.Deliver(new AgentMessage(Str(message, "from") ?? "", Str(message, "fromFolder") ?? "", Str(message, "to") ?? "", Str(message, "text") ?? ""));
                await host.SendAsync(new JsonObject { ["t"] = "delivered", ["id"] = Str(message, "id"), ["ok"] = ok });
                break;
            case "result":
                TaskCompletionSource<string?>? waiting;
                lock (_lock)
                    _sending.Remove(Str(message, "id") ?? "", out waiting);
                waiting?.TrySetResult(Str(message, "problem"));
                break;
        }
    }

    // ---- Sending -----------------------------------------------------------------------------------------------

    internal async Task<string?> SendAsync(AgentSeat from, string to, string text, CancellationToken ct)
    {
        if (text.Length == 0)
            return "The message is empty.";
        if (text.Length > MaxText)
            return $"The message is longer than {MaxText / 1024} KB.";
        if (IsHost)
            return await RouteAsync(from.Key, to, text);
        if (_host is not { } host)
            return "The network is not reached now: try again in a moment.";
        var id = Guid.NewGuid().ToString("N");
        var result = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock)
            _sending[id] = result;
        await host.SendAsync(new JsonObject { ["t"] = "send", ["id"] = id, ["from"] = from.Key, ["to"] = to, ["text"] = text });
        try
        {
            return await result.Task.WaitAsync(Answer + TimeSpan.FromSeconds(5), ct);
        }
        catch (TimeoutException)
        {
            return "The network did not answer.";
        }
        finally
        {
            lock (_lock)
                _sending.Remove(id);
        }
    }

    static string? Str(JsonObject? o, string name) => o?[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _listener?.Close();
        _listener = null;
        _host?.Dispose();
        List<Peer> peers;
        lock (_lock)
            peers = [.. _peers];
        foreach (var peer in peers)
            peer.Dispose();
        if (_running is { } running)
            await running.ContinueWith(_ => { }, TaskScheduler.Default);
        _owner?.Dispose();
        _owner = null;
    }

    sealed record Entry(string Key, string Name, string Folder, Peer? Peer);

    /// <summary>The other end of a WebSocket: JSON messages, one at a time each way.</summary>
    sealed class Peer(WebSocket socket) : IDisposable
    {
        readonly SemaphoreSlim _writing = new(1, 1);

        public List<(string Key, string Folder)> Agents { get; set; } = [];

        public async Task SendAsync(JsonObject message)
        {
            var bytes = Encoding.UTF8.GetBytes(message.ToJsonString());
            await _writing.WaitAsync();
            try
            {
                if (socket.State == WebSocketState.Open)
                    await socket.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None);
            }
            catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException or IOException)
            {
            }
            finally
            {
                _writing.Release();
            }
        }

        public async IAsyncEnumerable<JsonObject> ReadAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken stop)
        {
            var buffer = new byte[16 * 1024];
            using var message = new MemoryStream();
            while (socket.State == WebSocketState.Open && !stop.IsCancellationRequested)
            {
                WebSocketReceiveResult received;
                try
                {
                    received = await socket.ReceiveAsync(buffer, stop);
                }
                catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException or IOException)
                {
                    yield break;
                }
                if (received.MessageType == WebSocketMessageType.Close)
                    yield break;
                message.Write(buffer, 0, received.Count);
                if (message.Length > 2 * MaxText + 64 * 1024)
                    yield break;
                if (!received.EndOfMessage)
                    continue;
                JsonObject? parsed = null;
                try
                {
                    parsed = JsonNode.Parse(message.ToArray()) as JsonObject;
                }
                catch (JsonException)
                {
                }
                message.SetLength(0);
                if (parsed is not null)
                    yield return parsed;
            }
        }

        public void Dispose()
        {
            try
            {
                socket.Abort();
            }
            catch (ObjectDisposedException)
            {
            }
            socket.Dispose();
        }
    }
}
