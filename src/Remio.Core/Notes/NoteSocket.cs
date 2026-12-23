using System.Net;
using System.Net.WebSockets;
using System.Threading.Channels;
using Remio.Core.Net;

namespace Remio.Core.Notes;

/// Keeps one note connected to /notes/ws and reconnects with a growing pause, as on the other clients. A 401 refreshes
/// the token once; 403 and 404 end it, retrying cannot help. Everything that touches the session goes through `post`,
/// the thread the editor changes the document on.
public sealed class NoteSocket(ApiClient api, Func<Action, Task> post)
{
    private const int MaxMessage = 64 << 20;
    private static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(15);

    private readonly CancellationTokenSource _stop = new();
    private Channel<byte[]>? _outgoing;
    private Task _run = Task.CompletedTask;

    /// Queues a message for the current connection; without one it is dropped, the handshake brings it over.
    public void Send(byte[] message) => _outgoing?.Writer.TryWrite(message);

    public void Start(HocuspocusSession session) => _run = Run(session);

    /// Ends the connection after what is queued has gone out.
    public async Task StopAsync()
    {
        _outgoing?.Writer.TryComplete();
        _stop.CancelAfter(TimeSpan.FromSeconds(2));
        try { await _run; }
        catch (OperationCanceledException) { }
    }

    private async Task Run(HocuspocusSession session)
    {
        var pause = TimeSpan.FromSeconds(1);
        string? rejected = null;
        var stopped = false;
        while (!_stop.IsCancellationRequested && !stopped && session.State.Denied is null)
        {
            using var socket = new ClientWebSocket();
            socket.Options.CollectHttpResponseDetails = true;
            var synced = false;
            try
            {
                if (await api.SocketTokenAsync(rejected, _stop.Token) is not { } token) return; // signed out
                rejected = null;
                var url = new UriBuilder(api.Server.ToString().TrimEnd('/') + "/api/v1/notes/ws");
                url.Scheme = url.Scheme == "http" ? "ws" : "wss";
                socket.Options.SetRequestHeader("Authorization", "Bearer " + token);
                try { await socket.ConnectAsync(url.Uri, _stop.Token); }
                catch (WebSocketException)
                {
                    if (socket.HttpStatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound) return;
                    if (socket.HttpStatusCode == HttpStatusCode.Unauthorized) rejected = token;
                    throw;
                }
                var outgoing = Channel.CreateUnbounded<byte[]>();
                _outgoing = outgoing;
                await post(session.OnOpen);
                var sending = SendAll(socket, outgoing.Reader);
                var receiving = ReceiveAll(socket, session);
                using var alive = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                var beating = Beat(session, alive.Token);
                var first = await Task.WhenAny(sending, receiving);
                alive.Cancel();
                // the queue was completed: the note is being closed
                stopped = first == sending && sending.IsCompletedSuccessfully;
                if (stopped) await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, _stop.Token);
                synced = session.State.Synced;
                await first;
            }
            catch (Exception e) when (e is WebSocketException or ApiException or OperationCanceledException or IOException) { }
            _outgoing = null;
            await post(session.OnClosed);
            if (stopped || _stop.IsCancellationRequested) return;
            if (synced) pause = TimeSpan.FromSeconds(1);
            try { await Task.Delay(pause, _stop.Token); }
            catch (OperationCanceledException) { return; }
            pause = TimeSpan.FromSeconds(Math.Min(pause.TotalSeconds * 2, 30));
        }
    }

    private async Task SendAll(ClientWebSocket socket, ChannelReader<byte[]> outgoing)
    {
        await foreach (var message in outgoing.ReadAllAsync(_stop.Token))
            await socket.SendAsync(message, WebSocketMessageType.Binary, true, _stop.Token);
    }

    private async Task ReceiveAll(ClientWebSocket socket, HocuspocusSession session)
    {
        var buffer = new byte[64 * 1024];
        using var message = new MemoryStream();
        while (true)
        {
            var part = await socket.ReceiveAsync(buffer, _stop.Token);
            if (part.MessageType == WebSocketMessageType.Close) return;
            message.Write(buffer, 0, part.Count);
            if (message.Length > MaxMessage) return;
            if (!part.EndOfMessage) continue;
            var bytes = message.ToArray();
            message.SetLength(0);
            await post(() => session.Receive(bytes));
        }
    }

    private async Task Beat(HocuspocusSession session, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(Heartbeat);
        try
        {
            while (await timer.WaitForNextTickAsync(ct)) await post(session.Heartbeat);
        }
        catch (OperationCanceledException) { }
    }
}
