using System.Buffers;
using System.Net.WebSockets;
using System.Text;

namespace Nosedive.Core.Session;

/// <summary>The brain's WebSocket. Sends are serialized; receives reassemble fragmented messages.</summary>
public sealed class WebSocketTransport : IBrainTransport
{
    private const int MaxMessageBytes = 8 << 20; // the brain's own limit
    private readonly ClientWebSocket _socket;
    private readonly SemaphoreSlim _sendLock = new(1, 1);

    private WebSocketTransport(ClientWebSocket socket) => _socket = socket;

    /// <summary>Connect to <paramref name="url"/>. Only loopback <c>ws://</c> or any <c>wss://</c> is allowed.</summary>
    public static async Task<WebSocketTransport> ConnectAsync(Uri url, CancellationToken ct)
    {
        if (!IsAllowed(url))
        {
            throw new BrainConnectionException("Nosedive connects to a brain on this computer (ws://127.0.0.1) or over wss:// only.");
        }

        var socket = new ClientWebSocket();
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
        socket.Options.Proxy = null; // loopback never goes through a proxy
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            await socket.ConnectAsync(url, timeout.Token).ConfigureAwait(false);
        }
        catch
        {
            socket.Dispose();
            throw;
        }

        return new WebSocketTransport(socket);
    }

    public static bool IsAllowed(Uri url) =>
        url.Scheme == "wss" || (url.Scheme == "ws" && (url.IsLoopback || url.Host is "127.0.0.1" or "::1" or "localhost"));

    public Task SendTextAsync(string text, CancellationToken ct) =>
        SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, ct);

    public Task SendBinaryAsync(ReadOnlyMemory<byte> data, CancellationToken ct) =>
        SendAsync(data, WebSocketMessageType.Binary, ct);

    public async Task<IncomingMessage> ReceiveAsync(CancellationToken ct)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            using var message = new MemoryStream();
            while (true)
            {
                var r = await _socket.ReceiveAsync(buffer.AsMemory(), ct).ConfigureAwait(false);
                if (r.MessageType == WebSocketMessageType.Close)
                {
                    return new IncomingClosed(_socket.CloseStatusDescription);
                }

                message.Write(buffer, 0, r.Count);
                if (message.Length > MaxMessageBytes)
                {
                    throw new WebSocketException("message from the brain is too large");
                }

                if (r.EndOfMessage)
                {
                    return r.MessageType == WebSocketMessageType.Text
                        ? new IncomingText(Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length))
                        : new IncomingBinary(message.ToArray());
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public void Abort()
    {
        try
        {
            _socket.Abort();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_socket.State == WebSocketState.Open)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", cts.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is WebSocketException or OperationCanceledException or ObjectDisposedException)
            {
            }
        }

        _socket.Dispose();
        _sendLock.Dispose();
    }

    private async Task SendAsync(ReadOnlyMemory<byte> data, WebSocketMessageType type, CancellationToken ct)
    {
        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _socket.SendAsync(data, type, endOfMessage: true, ct).ConfigureAwait(false);
        }
        finally
        {
            _sendLock.Release();
        }
    }
}
