using System.Net.WebSockets;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Net.HttpClient;

/// <summary>
/// <see cref="IWebSocketTransport"/> on the runtime's <see cref="ClientWebSocket"/>: ws: and wss: only, the request's proxy
/// as <see cref="ClientWebSocketOptions.Proxy"/> (an HTTP CONNECT tunnel or SOCKS5; without one the connection goes direct,
/// no system proxy), the handshake headers as given (the caller adds Origin and Cookie), per-message deflate only as far as
/// ClientWebSocket offers it (off); a close without a code sends 1000. Every failure is a <see cref="NetException"/>, no System.Net type leaves this class.
/// </summary>
public sealed class ClientWebSocketTransport : IWebSocketTransport
{
    /// <summary>The time the opening handshake may take.</summary>
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The User-Agent of a handshake that names none: the composition root passes the engine's own identity (#1274; Core sets
    /// one on every handshake itself, so this is only a fallback). Null sends none.
    /// </summary>
    public string? UserAgent { get; init; }

    private CertificateValidator? _validator;

    /// <summary>
    /// The engine's certificate exceptions (#1300), the same list as the HTTP transport's: a wss: server's invalid certificate
    /// is accepted only when its host and SHA-256 fingerprint are on it. Null accepts no invalid certificate.
    /// </summary>
    public CertificateExceptionList? CertificateExceptions { get; init; }

    private CertificateValidator Validator => LazyInitializer.EnsureInitialized(ref _validator, () => new CertificateValidator(CertificateExceptions));

    /// <summary>The Accept-Language of a handshake that names none (#1295; Core sets one itself, so this is only a fallback). Null sends none.</summary>
    public string? AcceptLanguage { get; init; }

    /// <inheritdoc/>
    public async Task<IWebSocketConnection> ConnectAsync(WebSocketRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Url.Scheme is not ("ws" or "wss"))
        {
            throw new NetException(NetErrorKind.UnsupportedScheme, $"The WebSocket transport does not open '{request.Url.Scheme}:' URLs.");
        }

        var socket = new ClientWebSocket();
        var options = socket.Options;
        options.Proxy = request.Proxy is null ? null : new ProxyRouteWebProxy(request.Proxy);
        options.CollectHttpResponseDetails = true;
        options.RemoteCertificateValidationCallback = Validator.Validate;
        foreach (var protocol in request.Subprotocols)
        {
            options.AddSubProtocol(protocol);
        }

        foreach (var (name, value) in request.Headers.All)
        {
            options.SetRequestHeader(name, value);
        }

        if (request.Headers.Get("User-Agent") is null && UserAgent is { } userAgent)
        {
            options.SetRequestHeader("User-Agent", userAgent);
        }

        if (request.Headers.Get("Accept-Language") is null && AcceptLanguage is { } acceptLanguage)
        {
            options.SetRequestHeader("Accept-Language", acceptLanguage);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ConnectTimeout);
        try
        {
            await socket.ConnectAsync(new Uri(request.Url.Href), timeout.Token).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            var status = (int)socket.HttpStatusCode;
            socket.Dispose();
            if (exception is OperationCanceledException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw new NetException(NetErrorKind.Timeout, $"No WebSocket handshake with {request.Url.Href} within the timeout.");
            }

            if (exception is WebSocketException { InnerException: { } inner } && inner is not WebSocketException)
            {
                throw HttpClientTransport.MapException(inner, request.Url.Href, Validator);
            }

            var detail = status != 0 ? $" (HTTP {status})" : string.Empty;
            throw new NetException(NetErrorKind.Protocol, $"{request.Url.Href}: the WebSocket handshake failed{detail}: {exception.Message}",
                new TransportFailure(exception));
        }

        var headers = new HeaderList();
        foreach (var (name, values) in socket.HttpResponseHeaders ?? new Dictionary<string, IEnumerable<string>>())
        {
            foreach (var value in values)
            {
                headers.Add(name, value);
            }
        }

        socket.HttpResponseHeaders = null;
        return new Connection(socket, request.Url, headers);
    }

    private sealed class Connection(ClientWebSocket socket, Url url, HeaderList headers) : IWebSocketConnection
    {
        // Set before this side's close frame goes out. ClientWebSocket marks its close frame as sent only once the write is
        // done, so a receive running at the same time (the network process receives while it closes) can take the server's
        // answer while the socket still says CloseReceived; answering that would send a second close frame.
        private volatile bool _closeStarted;

        public string Subprotocol => socket.SubProtocol ?? string.Empty;

        public string Extensions { get; } = headers.Get("Sec-WebSocket-Extensions") ?? string.Empty;

        public HeaderList ResponseHeaders => headers;

        public async Task SendAsync(WebSocketMessageType type, ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
        {
            if (type == WebSocketMessageType.Close)
            {
                throw new ArgumentException("A close frame is sent with CloseAsync.", nameof(type));
            }

            try
            {
                await socket.SendAsync(data, type == WebSocketMessageType.Text
                    ? System.Net.WebSockets.WebSocketMessageType.Text
                    : System.Net.WebSockets.WebSocketMessageType.Binary, endOfMessage: true, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                throw Lost(exception);
            }
        }

        public async Task<WebSocketMessage> ReceiveAsync(CancellationToken cancellationToken)
        {
            var buffer = new byte[16 * 1024];
            using var message = new MemoryStream();
            try
            {
                while (true)
                {
                    var result = await socket.ReceiveAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
                    if (result.MessageType == System.Net.WebSockets.WebSocketMessageType.Close)
                    {
                        return await ClosedAsync(cancellationToken).ConfigureAwait(false);
                    }

                    message.Write(buffer, 0, result.Count);
                    if (result.EndOfMessage)
                    {
                        var type = result.MessageType == System.Net.WebSockets.WebSocketMessageType.Text
                            ? WebSocketMessageType.Text
                            : WebSocketMessageType.Binary;
                        return new WebSocketMessage(type, message.ToArray());
                    }
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException and not NetException)
            {
                throw Lost(exception);
            }
        }

        // The server's close frame: answered with the same code when the server started the closing handshake.
        private async Task<WebSocketMessage> ClosedAsync(CancellationToken cancellationToken)
        {
            var status = socket.CloseStatus;
            var reason = socket.CloseStatusDescription ?? string.Empty;
            if (socket.State == WebSocketState.CloseReceived && !_closeStarted)
            {
                await socket.CloseOutputAsync(status ?? WebSocketCloseStatus.Empty, status is null or WebSocketCloseStatus.Empty ? null : reason,
                    cancellationToken).ConfigureAwait(false);
            }

            int? code = status is null or WebSocketCloseStatus.Empty ? null : (int)status;
            return new WebSocketMessage(WebSocketMessageType.Close, ReadOnlyMemory<byte>.Empty) { CloseCode = code, CloseReason = reason };
        }

        public async Task CloseAsync(int? code, string reason, CancellationToken cancellationToken)
        {
            _closeStarted = true;
            try
            {
                // ClientWebSocket cannot send a close frame without a code (it would put 1005 on the wire, which servers
                // reject as a protocol error): without one it sends 1000.
                await socket.CloseOutputAsync(code is { } value ? (WebSocketCloseStatus)value : WebSocketCloseStatus.NormalClosure,
                    reason, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                throw Lost(exception);
            }
        }

        public ValueTask DisposeAsync()
        {
            socket.Abort();
            socket.Dispose();
            return ValueTask.CompletedTask;
        }

        private NetException Lost(Exception exception) => exception is NetException net
            ? net
            : new NetException(NetErrorKind.ConnectionReset, $"{url.Href}: the WebSocket connection was lost: {exception.Message}",
                new TransportFailure(exception));
    }
}
