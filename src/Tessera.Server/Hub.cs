using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text.Json;
using Tessera.Sync;

namespace Tessera.Server;

/// <summary>Live connections: tells programs about new revisions and who is looking at which page.</summary>
public sealed class Hub
{
    sealed class Client(string workspace, string user, WebSocket socket)
    {
        public string Workspace => workspace;
        public string User => user;
        public WebSocket Socket => socket;
        public string? Page;
        public readonly SemaphoreSlim Sending = new(1);
    }

    readonly ConcurrentDictionary<Client, byte> _clients = [];

    public async Task Run(string workspace, string user, WebSocket socket, CancellationToken stop)
    {
        var me = new Client(workspace, user, socket);
        _clients[me] = 0;
        try
        {
            await Announce(workspace);
            var buffer = new byte[4096];
            while (socket.State == WebSocketState.Open)
            {
                var r = await socket.ReceiveAsync(buffer, stop);
                if (r.MessageType == WebSocketMessageType.Close || !r.EndOfMessage) break;
                me.Page = JsonSerializer.Deserialize<Live>(buffer.AsSpan(0, r.Count), JsonSerializerOptions.Web)?.Page;
                await Announce(workspace);
            }
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or JsonException) { }
        finally
        {
            _clients.TryRemove(me, out _);
            await Announce(workspace);
        }
    }

    Task Announce(string workspace) =>
        Send(workspace, new Live(Here: [.. _clients.Keys.Where(c => c.Workspace == workspace).Select(c => new Presence(c.User, c.Page))]));

    public Task Changed(string workspace, long rev) => Send(workspace, new Live(Rev: rev));

    async Task Send(string workspace, Live message)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(message, JsonSerializerOptions.Web);
        await Task.WhenAll(_clients.Keys.Where(c => c.Workspace == workspace).Select(async c =>
        {
            // A connection that does not take a message within five seconds is dropped; the program reconnects.
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                await c.Sending.WaitAsync(limit.Token);
                try { await c.Socket.SendAsync(bytes, WebSocketMessageType.Text, true, limit.Token); }
                finally { c.Sending.Release(); }
            }
            catch (Exception e) when (e is WebSocketException or OperationCanceledException or ObjectDisposedException) { c.Socket.Abort(); }
        }));
    }

    /// <summary>Ends the live connections of somebody who was removed from a workspace.</summary>
    public void Drop(string workspace, string user)
    {
        foreach (var c in _clients.Keys.Where(c => c.Workspace == workspace && c.User == user)) c.Socket.Abort();
    }
}
