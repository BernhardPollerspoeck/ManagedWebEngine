using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Threading.Channels;
using ManagedWebEngine.Net;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Ipc;

/// <summary>
/// The renderer's end of the connection to the network process (see <see cref="NetworkServer"/>): <see cref="Http"/>,
/// <see cref="Cookies"/> and <see cref="Cache"/> are the engine's contracts, forwarded over one stream. It connects on first
/// use; when the network process ends, every pending request fails with a <see cref="NetException"/> of kind
/// <see cref="NetErrorKind.ConnectionReset"/> (a failed connection to the page), and the next call connects again, to the
/// network process the host started anew.
/// </summary>
public sealed partial class NetworkClient : IAsyncDisposable
{
    private readonly Func<CancellationToken, Task<Stream>> _connect;
    private readonly TimeSpan _connectTimeout;
    private readonly SemaphoreSlim _connectLock = new(1, 1);
    private Connection? _connection;
    private int _nextId;
    private bool _disposed;

    /// <summary>
    /// A client of the network process listening on <paramref name="endpoint"/>. A call waits up to
    /// <paramref name="connectTimeout"/> (default 10 s) for the network process to accept, e.g. while the host restarts it.
    /// </summary>
    public NetworkClient(string endpoint, TimeSpan? connectTimeout = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(endpoint);
        _connect = cancellationToken => IpcTransport.ConnectAsync(endpoint, cancellationToken);
        _connectTimeout = connectTimeout ?? TimeSpan.FromSeconds(10);
        Http = new Transport(this);
        Cookies = new CookieStore(this);
        Credentials = new CredentialStore(this);
        WebSockets = new WebSocketTransport(this);
        Cache = new HttpCache(this);
        CertificateExceptions = new AddedByHost();
    }

    /// <summary>
    /// A client that gets each connection from <paramref name="connect"/> instead of connecting itself: a sandboxed renderer,
    /// which may not create sockets, gets them from its host (Linux, passed as file descriptors).
    /// </summary>
    public NetworkClient(Func<CancellationToken, Task<Stream>> connect, TimeSpan? connectTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(connect);
        _connect = connect;
        _connectTimeout = connectTimeout ?? TimeSpan.FromSeconds(10);
        Http = new Transport(this);
        Cookies = new CookieStore(this);
        Credentials = new CredentialStore(this);
        WebSockets = new WebSocketTransport(this);
        Cache = new HttpCache(this);
        CertificateExceptions = new AddedByHost();
    }

    public IHttpTransport Http { get; }

    public ICookieStore Cookies { get; }

    /// <summary>The engine's known HTTP credentials, kept by the network process for all its renderers (#1299).</summary>
    public IHttpCredentialStore Credentials { get; }

    /// <summary>The WebSocket connections of the renderer's pages, opened by the network process.</summary>
    public IWebSocketTransport WebSockets { get; }

    public IHttpCache Cache { get; }

    /// <summary>
    /// The certificate exceptions as the renderer sees them (#1300): the network process keeps them, and only the host adds one,
    /// over its control connection, before it passes ContinueWithCertificateError on to the renderer (IpcEngineConnection).
    /// Adding one here therefore sends nothing.
    /// </summary>
    public ICertificateExceptions CertificateExceptions { get; }

    public async ValueTask DisposeAsync()
    {
        Connection? connection;
        await _connectLock.WaitAsync().ConfigureAwait(false);
        try
        {
            _disposed = true;
            connection = _connection;
            _connection = null;
        }
        finally
        {
            _connectLock.Release();
        }

        if (connection is not null)
        {
            await connection.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task<Connection> ConnectionAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _connection) is { IsLost: false } current)
        {
            return current;
        }

        await _connectLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_connection is { IsLost: false } connected)
            {
                return connected;
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(_connectTimeout);
            while (true)
            {
                try
                {
                    var stream = await _connect(timeout.Token).ConfigureAwait(false);
                    _connection = new Connection(stream, ReceiveStorageChange);
                    return _connection;
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new NetException(NetErrorKind.ConnectionRefused, "The network process does not accept connections.");
                }
                catch (Exception exception) when (exception is IOException or SocketException or TimeoutException)
                {
                    // Not listening yet (it is being restarted): try again until the timeout.
                    try
                    {
                        await Task.Delay(50, timeout.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        throw new NetException(NetErrorKind.ConnectionRefused,
                            $"The network process does not accept connections: {exception.Message}", exception);
                    }
                }
            }
        }
        finally
        {
            _connectLock.Release();
        }
    }

    /// <summary>A cookie or cache call: one message, one reply (blocking, as the contracts are synchronous).</summary>
    private BinaryReader Call(NetworkMessageKind kind, Action<BinaryWriter> payload) => CallAsync(kind, payload).GetAwaiter().GetResult();

    private async Task<BinaryReader> CallAsync(NetworkMessageKind kind, Action<BinaryWriter> payload)
    {
        var connection = await ConnectionAsync(CancellationToken.None).ConfigureAwait(false);
        var id = Interlocked.Increment(ref _nextId);
        var reply = new PendingReply();
        connection.Add(id, reply);
        await connection.WriteAsync(NetworkWire.Message(kind, id, payload), CancellationToken.None).ConfigureAwait(false);
        return NetworkWire.Reader(await reply.Result.Task.ConfigureAwait(false));
    }

    private async Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        var connection = await ConnectionAsync(cancellationToken).ConfigureAwait(false);
        var id = Interlocked.Increment(ref _nextId);
        var pending = new PendingResponse(connection, id);
        connection.Add(id, pending);
        await using var registration = cancellationToken.Register(() =>
        {
            if (pending.Head.TrySetCanceled(cancellationToken))
            {
                pending.Abandon();
            }
        }).ConfigureAwait(false);
        await connection.WriteAsync(NetworkWire.Message(NetworkMessageKind.Send, id, w => w.WriteRequest(request)), cancellationToken)
            .ConfigureAwait(false);
        return await pending.Head.Task.ConfigureAwait(false);
    }

    private async Task<IWebSocketConnection> ConnectWebSocketAsync(WebSocketRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        var connection = await ConnectionAsync(cancellationToken).ConfigureAwait(false);
        var id = Interlocked.Increment(ref _nextId);
        var socket = new PendingWebSocket(connection, id);
        connection.Add(id, socket);
        await using var registration = cancellationToken.Register(() =>
        {
            if (socket.Opened.TrySetCanceled(cancellationToken))
            {
                connection.Cancel(id);
            }
        }).ConfigureAwait(false);
        await connection.WriteAsync(NetworkWire.Message(NetworkMessageKind.WebSocketConnect, id, w => w.WriteWebSocketRequest(request)),
            cancellationToken).ConfigureAwait(false);
        return await socket.Opened.Task.ConfigureAwait(false);
    }

    private static NetException Lost() => new(NetErrorKind.ConnectionReset, "The connection to the network process broke.");

    /// <summary>One stream to the network process and the requests waiting on it.</summary>
    private sealed class Connection : IAsyncDisposable
    {
        private readonly Stream _stream;
        private readonly SemaphoreSlim _writeLock = new(1, 1);
        private readonly ConcurrentDictionary<int, Pending> _pending = new();
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _reader;
        private volatile bool _lost;

        private readonly Action<ArraySegment<byte>> _storageChanged;

        public Connection(Stream stream, Action<ArraySegment<byte>> storageChanged)
        {
            _stream = stream;
            _storageChanged = storageChanged;
            _reader = Task.Run(ReadLoopAsync);
        }

        public bool IsLost => _lost;

        public void Add(int id, Pending pending)
        {
            _pending[id] = pending;
            // Lost between the check and the add: the read loop may have failed the others already.
            if (_lost && _pending.TryRemove(id, out _))
            {
                pending.Fail(Lost());
            }
        }

        public void Remove(int id) => _pending.TryRemove(id, out _);

        public async Task WriteAsync(byte[] message, CancellationToken cancellationToken)
        {
            await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await _stream.WriteAsync(message, cancellationToken).ConfigureAwait(false);
                await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException or SocketException)
            {
                Lose();
                throw new NetException(NetErrorKind.ConnectionReset, $"The connection to the network process broke: {exception.Message}");
            }
            finally
            {
                _writeLock.Release();
            }
        }

        /// <summary>Tells the network process to stop a request nobody waits for any more; a lost connection needs nothing.</summary>
        public void Cancel(int id)
        {
            if (!_pending.TryRemove(id, out _) || _lost)
            {
                return;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    await WriteAsync(NetworkWire.Message(NetworkMessageKind.Cancel, id), _stop.Token).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is NetException or OperationCanceledException or ObjectDisposedException)
                {
                }
            });
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync().ConfigureAwait(false);
            await _stream.DisposeAsync().ConfigureAwait(false);
            await _reader.ConfigureAwait(false);
            _stop.Dispose();
        }

        private async Task ReadLoopAsync()
        {
            try
            {
                while (await NetworkWire.ReadAsync(_stream, _stop.Token).ConfigureAwait(false) is var (kind, id, payload))
                {
                    // Another renderer's change of localStorage (#1565), for this renderer's storage events.
                    if (kind == NetworkMessageKind.StorageChanged)
                    {
                        _storageChanged(payload);
                        continue;
                    }

                    if (!_pending.TryGetValue(id, out var pending))
                    {
                        continue;
                    }

                    if (pending.Receive(kind, payload))
                    {
                        _pending.TryRemove(id, out _);
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or OperationCanceledException or InvalidDataException
                or EndOfStreamException or ObjectDisposedException or SocketException)
            {
            }

            Lose();
        }

        private void Lose()
        {
            _lost = true;
            foreach (var id in _pending.Keys)
            {
                if (_pending.TryRemove(id, out var pending))
                {
                    pending.Fail(Lost());
                }
            }
        }
    }

    private abstract class Pending
    {
        /// <summary>Takes a message for this request; true when it was the last one.</summary>
        public abstract bool Receive(NetworkMessageKind kind, ArraySegment<byte> payload);

        public abstract void Fail(Exception exception);

        protected static NetException Failure(ArraySegment<byte> payload)
        {
            using var reader = NetworkWire.Reader(payload);
            return new NetException((NetErrorKind)reader.ReadByte(), reader.ReadString()) { Certificate = reader.ReadCertificateError() };
        }
    }

    private sealed class PendingReply : Pending
    {
        public TaskCompletionSource<ArraySegment<byte>> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override bool Receive(NetworkMessageKind kind, ArraySegment<byte> payload)
        {
            if (kind == NetworkMessageKind.Failed)
            {
                Result.TrySetException(Failure(payload));
            }
            else
            {
                Result.TrySetResult(payload);
            }

            return true;
        }

        public override void Fail(Exception exception) => Result.TrySetException(exception);
    }

    private sealed class WebSocketTransport(NetworkClient client) : IWebSocketTransport
    {
        public Task<IWebSocketConnection> ConnectAsync(WebSocketRequest request, CancellationToken cancellationToken) =>
            client.ConnectWebSocketAsync(request, cancellationToken);
    }

    /// <summary>
    /// A WebSocket connection in the network process: opened, then its messages (up to the close message) in a channel;
    /// sends and the closing handshake go out as messages in order; disposing aborts it there.
    /// </summary>
    private sealed class PendingWebSocket(Connection connection, int id) : Pending, IWebSocketConnection
    {
        private readonly Channel<WebSocketMessage> _messages = Channel.CreateUnbounded<WebSocketMessage>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });

        public TaskCompletionSource<IWebSocketConnection> Opened { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Subprotocol { get; private set; } = string.Empty;

        public string Extensions { get; private set; } = string.Empty;

        public HeaderList ResponseHeaders { get; private set; } = new();

        public override bool Receive(NetworkMessageKind kind, ArraySegment<byte> payload)
        {
            switch (kind)
            {
                case NetworkMessageKind.WebSocketOpened:
                    using (var reader = NetworkWire.Reader(payload))
                    {
                        Subprotocol = reader.ReadString();
                        Extensions = reader.ReadString();
                        ResponseHeaders = reader.ReadHeaders();
                    }

                    Opened.TrySetResult(this);
                    return false;
                case NetworkMessageKind.WebSocketMessage:
                    WebSocketMessage message;
                    using (var reader = NetworkWire.Reader(payload))
                    {
                        message = reader.ReadWebSocketMessage();
                    }

                    _messages.Writer.TryWrite(message);
                    if (message.Type != WebSocketMessageType.Close)
                    {
                        return false;
                    }

                    _messages.Writer.TryComplete();
                    return true;
                case NetworkMessageKind.Failed:
                    Fail(Failure(payload));
                    return true;
                default:
                    return false;
            }
        }

        public override void Fail(Exception exception)
        {
            if (!Opened.TrySetException(exception))
            {
                _messages.Writer.TryComplete(exception);
            }
        }

        public Task SendAsync(WebSocketMessageType type, ReadOnlyMemory<byte> data, CancellationToken cancellationToken) =>
            connection.WriteAsync(NetworkWire.Message(NetworkMessageKind.WebSocketSend, id, w =>
            {
                w.Write((byte)type);
                w.WriteBytes(data.Span);
            }), cancellationToken);

        public async Task<WebSocketMessage> ReceiveAsync(CancellationToken cancellationToken)
        {
            try
            {
                return await _messages.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (ChannelClosedException closed)
            {
                throw closed.InnerException as NetException ?? new NetException(NetErrorKind.ConnectionReset, "The WebSocket connection is closed.");
            }
        }

        public Task CloseAsync(int? code, string reason, CancellationToken cancellationToken) =>
            connection.WriteAsync(NetworkWire.Message(NetworkMessageKind.WebSocketClose, id, w =>
            {
                w.Write(code is not null);
                if (code is { } value)
                {
                    w.Write(value);
                }

                w.Write(reason);
            }), cancellationToken);

        public ValueTask DisposeAsync()
        {
            connection.Cancel(id);
            _messages.Writer.TryComplete();
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>A request: its head, then its body as chunks in <see cref="BodyStream"/>.</summary>
    private sealed class PendingResponse(Connection connection, int id) : Pending
    {
        private BodyStream? _body;

        public TaskCompletionSource<HttpResponse> Head { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Abandon() => connection.Cancel(id);

        public override bool Receive(NetworkMessageKind kind, ArraySegment<byte> payload)
        {
            switch (kind)
            {
                case NetworkMessageKind.ResponseHead:
                    _body = new BodyStream(this);
                    using (var reader = NetworkWire.Reader(payload))
                    {
                        var response = reader.ReadResponseHead(_body);
                        if (!Head.TrySetResult(response))
                        {
                            // Cancelled meanwhile.
                            return true;
                        }
                    }

                    return false;
                case NetworkMessageKind.BodyChunk:
                    _body?.Chunks.Writer.TryWrite(payload);
                    return false;
                case NetworkMessageKind.BodyEnd:
                    _body?.Chunks.Writer.TryComplete();
                    return true;
                case NetworkMessageKind.Failed:
                    Fail(Failure(payload));
                    return true;
                default:
                    Fail(new NetException(NetErrorKind.Protocol, $"Unexpected network message {kind}."));
                    return true;
            }
        }

        public override void Fail(Exception exception)
        {
            if (!Head.TrySetException(exception))
            {
                _body?.Chunks.Writer.TryComplete(exception);
            }
        }

        /// <summary>The response body: the chunks as they arrive; disposing it early stops the request in the network process.</summary>
        private sealed class BodyStream(PendingResponse owner) : Stream
        {
            private ArraySegment<byte> _current = ArraySegment<byte>.Empty;
            private int _offset;
            private bool _ended;

            public Channel<ArraySegment<byte>> Chunks { get; } = Channel.CreateUnbounded<ArraySegment<byte>>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });

            public override bool CanRead => true;

            public override bool CanSeek => false;

            public override bool CanWrite => false;

            public override long Length => throw new NotSupportedException();

            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

            public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                if (buffer.IsEmpty)
                {
                    return 0;
                }

                while (_offset == _current.Count)
                {
                    if (_ended)
                    {
                        return 0;
                    }

                    try
                    {
                        _current = await Chunks.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
                        _offset = 0;
                    }
                    catch (ChannelClosedException closed) when (closed.InnerException is null)
                    {
                        _ended = true;
                        return 0;
                    }
                    catch (ChannelClosedException closed)
                    {
                        throw closed.InnerException!;
                    }
                }

                var count = Math.Min(buffer.Length, _current.Count - _offset);
                _current.AsMemory().Slice(_offset, count).CopyTo(buffer);
                _offset += count;
                return count;
            }

            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
                ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

            public override void Flush()
            {
            }

            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

            public override void SetLength(long value) => throw new NotSupportedException();

            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            protected override void Dispose(bool disposing)
            {
                if (disposing && Chunks.Writer.TryComplete())
                {
                    // Not read to the end: the network process stops sending.
                    owner.Abandon();
                }

                base.Dispose(disposing);
            }
        }
    }

    // The renderer's end: the host already added the exception over its control connection (a renderer may not), before the
    // renderer heard of ContinueWithCertificateError; there is nothing left to send.
    private sealed class AddedByHost : ICertificateExceptions
    {
        public Task AllowAsync(string host, string sha256Fingerprint, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class Transport(NetworkClient client) : IHttpTransport
    {
        public Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken) => client.SendAsync(request, cancellationToken);
    }

    private sealed class CookieStore(NetworkClient client) : ICookieStore
    {
        public IReadOnlyList<Cookie> GetCookies(Url url, CookieContext context)
        {
            ArgumentNullException.ThrowIfNull(url);
            ArgumentNullException.ThrowIfNull(context);
            using var reader = client.Call(NetworkMessageKind.GetCookies, w =>
            {
                w.WriteUrl(url);
                w.WriteCookieContext(context);
            });
            var cookies = new Cookie[reader.ReadInt32()];
            for (var i = 0; i < cookies.Length; i++)
            {
                cookies[i] = reader.ReadCookie();
            }

            return cookies;
        }

        public void SetCookies(Url url, HeaderList responseHeaders, CookieContext context)
        {
            ArgumentNullException.ThrowIfNull(url);
            ArgumentNullException.ThrowIfNull(responseHeaders);
            ArgumentNullException.ThrowIfNull(context);
            client.Call(NetworkMessageKind.SetCookies, w =>
            {
                w.WriteUrl(url);
                w.WriteHeaders(responseHeaders);
                w.WriteCookieContext(context);
            }).Dispose();
        }

        public void Clear() => client.Call(NetworkMessageKind.ClearCookies, _ => { }).Dispose();
    }

    private sealed class CredentialStore(NetworkClient client) : IHttpCredentialStore
    {
        public HttpCredential? Find(Url url, string realm)
        {
            using var reader = client.Call(NetworkMessageKind.CredentialsFind, w =>
            {
                w.WriteUrl(url);
                w.Write(realm);
            });
            return reader.ReadCredential();
        }

        public void Remember(Url url, string realm, bool basic, HttpCredential credential) =>
            client.Call(NetworkMessageKind.CredentialsRemember, w =>
            {
                w.WriteUrl(url);
                w.Write(realm);
                w.Write(basic);
                w.WriteCredential(credential);
            }).Dispose();

        public (string Realm, HttpCredential Credential)? Preemptive(Url url)
        {
            using var reader = client.Call(NetworkMessageKind.CredentialsPreemptive, w => w.WriteUrl(url));
            var realm = reader.ReadString();
            return reader.ReadCredential() is { } credential ? (realm, credential) : null;
        }

        public int NextNonceCount(string nonce)
        {
            using var reader = client.Call(NetworkMessageKind.CredentialsNonceCount, w => w.Write(nonce));
            return reader.ReadInt32();
        }
    }

    private sealed class HttpCache(NetworkClient client) : IHttpCache
    {
        public void Clear(string? site = null) => client.Call(NetworkMessageKind.CacheClear, w => w.WriteNullableString(site)).Dispose();

        public CachedResponse? Lookup(HttpRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            using var reader = client.Call(NetworkMessageKind.CacheLookup, w => w.WriteRequest(request));
            return reader.ReadBoolean() ? reader.ReadCachedResponse() : null;
        }

        public bool Store(HttpRequest request, HttpResponse response, byte[] body)
        {
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(response);
            ArgumentNullException.ThrowIfNull(body);
            using var reader = client.Call(NetworkMessageKind.CacheStore, w =>
            {
                w.WriteRequest(request);
                w.WriteResponseHead(response);
                w.WriteBytes(body);
            });
            return reader.ReadBoolean();
        }

        public void AddConditionalHeaders(CachedResponse stored, HeaderList requestHeaders)
        {
            ArgumentNullException.ThrowIfNull(stored);
            ArgumentNullException.ThrowIfNull(requestHeaders);
            using var reader = client.Call(NetworkMessageKind.CacheConditionalHeaders, w =>
            {
                w.WriteCachedResponse(stored);
                w.WriteHeaders(requestHeaders);
            });
            foreach (var (name, value) in reader.ReadHeaders().All)
            {
                requestHeaders.Add(name, value);
            }
        }

        public CachedResponse Freshen(HttpRequest request, CachedResponse stored, HttpResponse notModified)
        {
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(stored);
            ArgumentNullException.ThrowIfNull(notModified);
            using var reader = client.Call(NetworkMessageKind.CacheFreshen, w =>
            {
                w.WriteRequest(request);
                w.WriteCachedResponse(stored);
                w.WriteResponseHead(notModified);
            });
            return reader.ReadCachedResponse();
        }
    }
}
