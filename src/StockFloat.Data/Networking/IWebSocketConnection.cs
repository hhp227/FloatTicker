using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Text;

namespace StockFloat.Data.Networking;

/// <summary>Minimal text WebSocket abstraction so streaming clients can be tested with fakes.</summary>
public interface IWebSocketConnection : IAsyncDisposable
{
    /// <exception cref="WebSocketException">Handshake failure, including HTTP 401 for bad credentials.</exception>
    Task ConnectAsync(Uri uri, CancellationToken ct);

    Task SendAsync(string text, CancellationToken ct);

    /// <summary>Yields text messages until the server closes the connection.</summary>
    IAsyncEnumerable<string> ReceiveAsync(CancellationToken ct);
}

/// <summary><see cref="ClientWebSocket"/> implementation. The URI (which may carry a token) is never logged.</summary>
public sealed class ClientWebSocketConnection : IWebSocketConnection
{
    private readonly ClientWebSocket _socket = new();

    public Task ConnectAsync(Uri uri, CancellationToken ct)
    {
        _socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
        return _socket.ConnectAsync(uri, ct);
    }

    public Task SendAsync(string text, CancellationToken ct) =>
        _socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, endOfMessage: true, ct);

    public async IAsyncEnumerable<string> ReceiveAsync([EnumeratorCancellation] CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        using var message = new MemoryStream();
        while (_socket.State == WebSocketState.Open)
        {
            var result = await _socket.ReceiveAsync(buffer, ct).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                yield break;
            }

            message.Write(buffer, 0, result.Count);
            if (result.EndOfMessage)
            {
                yield return Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
                message.SetLength(0);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_socket.State == WebSocketState.Open)
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, cts.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
        }

        _socket.Dispose();
    }
}
