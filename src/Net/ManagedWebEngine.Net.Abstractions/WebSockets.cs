using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Net;

/// <summary>
/// Opens WebSocket connections (RFC 6455). Stores no cookies: the caller sends the Cookie header in
/// <see cref="WebSocketRequest.Headers"/> and stores the Set-Cookie headers of <see cref="IWebSocketConnection.ResponseHeaders"/>.
/// </summary>
public interface IWebSocketTransport
{
    /// <summary>
    /// Opens one connection (the opening handshake). Transport failures and a refused handshake (no 101, an unknown subprotocol)
    /// throw <see cref="NetException"/>; cancellation throws <see cref="OperationCanceledException"/>.
    /// </summary>
    Task<IWebSocketConnection> ConnectAsync(WebSocketRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// A connection request: a ws: or wss: URL, the subprotocols offered (in order of preference), extra handshake headers
/// (Origin, Cookie, ...) and the proxy the connection goes through (null connects directly).
/// </summary>
public sealed record WebSocketRequest(Url Url)
{
    public IReadOnlyList<string> Subprotocols { get; init; } = [];

    public HeaderList Headers { get; init; } = new();

    /// <summary>The proxy the connection goes through (an HTTP CONNECT tunnel or SOCKS5); null connects directly.</summary>
    public ProxyRoute? Proxy { get; init; }
}

/// <summary>
/// One open WebSocket connection. One caller sends (sends complete in order) and one receives at a time; both may run at
/// the same time. Disposing aborts the connection without a closing handshake.
/// </summary>
public interface IWebSocketConnection : IAsyncDisposable
{
    /// <summary>The subprotocol the server chose; empty for none.</summary>
    string Subprotocol { get; }

    /// <summary>The extensions the server accepted (its Sec-WebSocket-Extensions header); empty for none.</summary>
    string Extensions { get; }

    /// <summary>The headers of the server's handshake response (101).</summary>
    HeaderList ResponseHeaders { get; }

    /// <summary>Sends one message: UTF-8 text or binary. Throws <see cref="NetException"/> when the connection is lost or closing.</summary>
    Task SendAsync(WebSocketMessageType type, ReadOnlyMemory<byte> data, CancellationToken cancellationToken);

    /// <summary>
    /// The next whole message. A <see cref="WebSocketMessageType.Close"/> message carries the server's close code and reason
    /// and ends the connection (the closing handshake is complete, whoever started it); no message follows it. A lost
    /// connection throws <see cref="NetException"/>.
    /// </summary>
    Task<WebSocketMessage> ReceiveAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Starts the closing handshake: sends a close frame with <paramref name="code"/> (null: no code; an implementation that
    /// cannot send a close frame without a code sends 1000) and
    /// <paramref name="reason"/> (at most 123 UTF-8 bytes). The server's close frame arrives through <see cref="ReceiveAsync"/>.
    /// </summary>
    Task CloseAsync(int? code, string reason, CancellationToken cancellationToken);
}

public enum WebSocketMessageType : byte { Text, Binary, Close }

/// <summary>
/// A received message: its type and data (UTF-8 for text). For <see cref="WebSocketMessageType.Close"/> the close code
/// (null when the close frame had none) and the reason; Data is then empty.
/// </summary>
public sealed record WebSocketMessage(WebSocketMessageType Type, ReadOnlyMemory<byte> Data)
{
    public int? CloseCode { get; init; }

    public string CloseReason { get; init; } = string.Empty;
}
