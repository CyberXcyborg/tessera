using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text.Json;
using Tessera.Storage;

namespace Tessera.Sync;

public sealed class ServerException(HttpStatusCode status, string message) : Exception(message) { public HttpStatusCode Status => status; }

/// <summary>The server's interface, one method per call.</summary>
public sealed class Server(string address, string? token = null) : IDisposable
{
    readonly HttpClient _http = Client(address, token);
    public string Address { get; } = address;
    public string? Token { get; } = token;

    static HttpClient Client(string address, string? token)
    {
        // Not the default: Android's own handler reports a lost connection as a WebException, which nothing here expects.
        var http = new HttpClient(new SocketsHttpHandler()) { BaseAddress = new Uri(address.TrimEnd('/') + "/api/"), Timeout = TimeSpan.FromMinutes(5) };
        if (token is not null) http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return http;
    }

    /// <summary>Adds https:// when no scheme was typed, except for addresses in the own network.</summary>
    public static string Normalize(string typed)
    {
        typed = typed.Trim().TrimEnd('/');
        if (typed.Contains("://")) return typed;
        var host = typed.Split(':')[0];
        return (IsLocal(host) ? "http://" : "https://") + typed;
    }

    public static bool IsLocal(string host) => host == "localhost" || host.EndsWith(".local") || !host.Contains('.')
        || IPAddress.TryParse(host, out var ip) && (IPAddress.IsLoopback(ip) || ip.GetAddressBytes() is [10, ..] or [192, 168, ..] or [172, >= 16 and < 32, ..]
            or [100, >= 64 and < 128, ..]); // Tailscale, which encrypts by itself

    async Task<HttpResponseMessage> Send(HttpMethod method, string path, HttpContent? body = null, bool allowConflict = false, HttpCompletionOption option = HttpCompletionOption.ResponseContentRead)
    {
        var response = await _http.SendAsync(new HttpRequestMessage(method, path) { Content = body }, option);
        if (response.IsSuccessStatusCode || allowConflict && response.StatusCode == HttpStatusCode.Conflict) return response;
        string? message = null;
        try { message = (await response.Content.ReadFromJsonAsync<Problem>())?.Error; } catch (Exception e) when (e is JsonException or NotSupportedException) { }
        using (response)
            throw new ServerException(response.StatusCode, message ?? (response.StatusCode == HttpStatusCode.TooManyRequests
                ? "Too many attempts. Wait a minute and try again." : $"The server answered with error {(int)response.StatusCode}."));
    }

    async Task<T> Call<T>(HttpMethod method, string path, object? body = null)
    {
        using var r = await Send(method, path, body is null ? null : JsonContent.Create(body, body.GetType()));
        return await r.Content.ReadFromJsonAsync<T>() ?? throw new InvalidDataException("The server sent an empty answer.");
    }

    async Task Do(HttpMethod method, string path, object? body = null) => (await Send(method, path, body is null ? null : JsonContent.Create(body, body.GetType()))).Dispose();

    public Task<Session> Register(Register r) => Call<Session>(HttpMethod.Post, "register", r);
    public Task<Session> Login(Login l) => Call<Session>(HttpMethod.Post, "login", l);
    public Task Logout() => Do(HttpMethod.Post, "logout");
    public Task<WorkspaceInfo> Join(string code) => Call<WorkspaceInfo>(HttpMethod.Post, "join", new Join(code));
    public Task<Me> Me() => Call<Me>(HttpMethod.Get, "me");
    public Task<WorkspaceInfo> Create(NewWorkspace w) => Call<WorkspaceInfo>(HttpMethod.Post, "workspaces", w);
    public Task Rename(string ws, string name) => Do(HttpMethod.Put, $"w/{ws}/name", new Rename(name));
    public Task<Invite> Invite(string ws, string role) => Call<Invite>(HttpMethod.Post, $"w/{ws}/invites", new NewInvite(role));
    public Task SetRole(string ws, string user, string role) => Do(HttpMethod.Put, $"w/{ws}/members/{user}", new SetRole(role));
    public Task Remove(string ws, string user) => Do(HttpMethod.Delete, $"w/{ws}/members/{user}");
    public Task<Changes> Changes(string ws, long since) => Call<Changes>(HttpMethod.Get, $"w/{ws}/changes?since={since}");

    public async Task<(long Rev, Record? Conflict)> Put(string ws, string kind, string id, Push push)
    {
        using var r = await Send(HttpMethod.Put, $"w/{ws}/records/{kind}/{Uri.EscapeDataString(id)}", JsonContent.Create(push), allowConflict: true);
        return r.StatusCode == HttpStatusCode.Conflict ? (0, await r.Content.ReadFromJsonAsync<Record>()) : ((await r.Content.ReadFromJsonAsync<Pushed>())!.Rev, null);
    }

    public async Task<long> SendFile(string ws, string path)
    {
        await using var f = File.OpenRead(path);
        using var r = await Send(HttpMethod.Put, $"w/{ws}/files/{Uri.EscapeDataString(Path.GetFileName(path))}", new StreamContent(f));
        return (await r.Content.ReadFromJsonAsync<Pushed>())!.Rev;
    }

    public async Task FetchFile(string ws, string path)
    {
        using var r = await Send(HttpMethod.Get, $"w/{ws}/files/{Uri.EscapeDataString(Path.GetFileName(path))}", option: HttpCompletionOption.ResponseHeadersRead);
        var temp = path + ".part";
        await using (var f = File.Create(temp)) await r.Content.CopyToAsync(f);
        File.Move(temp, path, true);
    }

    public async Task<ClientWebSocket> Listen(string ws, CancellationToken stop)
    {
        var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Authorization", "Bearer " + Token);
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(30);
        var uri = new UriBuilder(new Uri(_http.BaseAddress!, $"w/{ws}/live"));
        uri.Scheme = uri.Scheme == "https" ? "wss" : "ws";
        await socket.ConnectAsync(uri.Uri, stop);
        return socket;
    }

    public void Dispose() => _http.Dispose();
}

/// <summary>
/// Keeps a workspace in step with its server. Runs on the thread that started it (the window's thread),
/// so storage is never used from two threads.
/// </summary>
public sealed class SyncClient : IDisposable
{
    readonly Workspace _ws;
    readonly string _id;
    readonly CancellationTokenSource _stop = new();
    ClientWebSocket? _socket;
    Task? _running;
    bool _again;
    string? _page;

    public Server Server { get; }
    public string WorkspaceId => _id;
    public string Status { get; private set; } = "Connecting…";
    public bool Online { get; private set; }
    public WorkspaceInfo? Info { get; private set; }
    /// <summary>Who has which page open, from other connections.</summary>
    public List<Presence> Here { get; private set; } = [];
    public event Action? StatusChanged;

    public SyncClient(Workspace ws, Server server, string workspaceId, string userId)
    {
        (_ws, Server, _id) = (ws, server, workspaceId);
        ws.Me = userId;
        ws.Dirty += Soon;
    }

    public void Start()
    {
        Listen();
        Regular();
    }

    async void Regular()
    {
        // The live connection normally reports changes at once; this catches up where a proxy blocks it.
        while (!_stop.IsCancellationRequested)
        {
            await Sync();
            try { await Task.Delay(TimeSpan.FromSeconds(30), _stop.Token); } catch (OperationCanceledException) { return; }
        }
    }

    bool _soon;
    async void Soon()
    {
        if (_soon) return;
        _soon = true;
        await Task.Delay(150);
        _soon = false;
        if (!_stop.IsCancellationRequested) await Sync();
    }

    void Set(bool online, string status)
    {
        if (_stop.IsCancellationRequested || (Online, Status) == (online, status)) return;
        (Online, Status) = (online, status);
        StatusChanged?.Invoke();
    }

    /// <summary>One full round. Problems end up in <see cref="Status"/>; unsent changes stay pending.</summary>
    public Task Sync()
    {
        if (_running is { IsCompleted: false }) { _again = true; return _running; }
        return _running = Rounds();
    }

    async Task Rounds()
    {
        try
        {
            do { _again = false; await Round(); } while (_again && !_stop.IsCancellationRequested);
            Set(true, "Up to date");
        }
        catch (ServerException e) { Set(false, e.Message); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException) { Set(false, "Offline. Changes are kept and sent later."); }
        catch (ObjectDisposedException) when (_stop.IsCancellationRequested) { }
    }

    async Task Round()
    {
        var me = await Server.Me();
        Info = me.Workspaces.FirstOrDefault(w => w.Id == _id) ?? throw new ServerException(HttpStatusCode.Forbidden, "You are no longer a member of this workspace.");
        if (_ws["epoch"] is { Length: > 0 } known && known != Info.Epoch) _ws.ServerWasRestored();
        _ws["epoch"] = Info.Epoch;
        _ws.SetMembers(Info);
        await Pull();
        if (_ws.ReadOnly) return;
        foreach (var name in _ws.FilesToSend()) { _ws.FileSent(name, await Server.SendFile(_id, _ws.FilePath(name))); _stop.Token.ThrowIfCancellationRequested(); }
        // Every merge needs another push; somebody typing in the same page at the same time can cause a few rounds.
        for (int i = 0; i < 10 && _ws.PendingChanges() is { Count: > 0 } pending; i++)
            foreach (var p in pending)
            {
                var (rev, conflict) = await Server.Put(_id, p.Kind, p.Id, new Push(p.Rev, p.Deleted, p.Data));
                _stop.Token.ThrowIfCancellationRequested();
                if (conflict is null) _ws.Accepted(p, rev); else _ws.Apply([conflict]);
            }
    }

    async Task Pull()
    {
        while (true)
        {
            var changes = await Server.Changes(_id, long.Parse(_ws["cursor"] ?? "0"));
            _stop.Token.ThrowIfCancellationRequested();
            if (changes.Records.Count > 0) { _ws.Apply(changes.Records); _ws["cursor"] = changes.Cursor.ToString(); }
            if (!changes.More) break;
        }
        var missing = _ws.FilesToFetch();
        foreach (var name in missing)
            try { await Server.FetchFile(_id, _ws.FilePath(name)); } catch (ServerException e) when (e.Status == HttpStatusCode.NotFound) { }
        if (missing.Count > 0 && !_stop.IsCancellationRequested) _ws.FileFetched();
    }

    async void Listen()
    {
        int wait = 1;
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                using var socket = _socket = await Server.Listen(_id, _stop.Token);
                wait = 1;
                await Report();
                await Sync();
                var buffer = new byte[64 * 1024];
                while (true)
                {
                    int n = 0;
                    WebSocketReceiveResult r;
                    do { r = await socket.ReceiveAsync(new ArraySegment<byte>(buffer, n, buffer.Length - n), _stop.Token); n += r.Count; } while (!r.EndOfMessage && n < buffer.Length);
                    if (r.MessageType == WebSocketMessageType.Close) break;
                    var m = JsonSerializer.Deserialize<Live>(buffer.AsSpan(0, n), JsonSerializerOptions.Web);
                    if (m?.Rev is { } rev && rev > long.Parse(_ws["cursor"] ?? "0")) _ = Sync();
                    if (m?.Here is { } here) { Here = here; StatusChanged?.Invoke(); }
                }
            }
            catch (Exception e) when (e is WebSocketException or OperationCanceledException or HttpRequestException or IOException or JsonException) { }
            _socket = null;
            if (_stop.IsCancellationRequested) return;
            if (Here.Count > 0) { Here = []; StatusChanged?.Invoke(); }
            try { await Task.Delay(TimeSpan.FromSeconds(wait = Math.Min(wait * 2, 60)), _stop.Token); } catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Tells the others which page is open here.</summary>
    public async void Viewing(string? page)
    {
        _page = page;
        try { await Report(); } catch (Exception e) when (e is WebSocketException or OperationCanceledException or InvalidOperationException) { }
    }

    Task Report() => _socket is { State: WebSocketState.Open } s
        ? s.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new Live(Page: _page), JsonSerializerOptions.Web), WebSocketMessageType.Text, true, _stop.Token) : Task.CompletedTask;

    public void Dispose()
    {
        _ws.Dirty -= Soon;
        _stop.Cancel();
        Server.Dispose();
    }
}
