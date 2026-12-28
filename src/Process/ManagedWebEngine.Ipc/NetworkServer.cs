using System.Collections.Concurrent;
using System.Threading.Channels;
using ManagedWebEngine.Net;
using ManagedWebEngine.WebApi;

namespace ManagedWebEngine.Ipc;

/// <summary>
/// The network process's side of the boundary: serves the engine's one <see cref="IHttpTransport"/>, <see cref="ICookieStore"/>
/// and <see cref="IHttpCache"/> to every renderer that connects, so all pages of all renderers share cookies, cache and
/// connections. Each renderer has its own stream; its requests run at once, response bodies go back in chunks.
/// </summary>
public static class NetworkServer
{
    /// <summary>
    /// Listens on <paramref name="endpoint"/> (a pipe name on Windows, a socket path on Linux) and serves every connection
    /// until <paramref name="cancellationToken"/> is cancelled. <paramref name="listening"/> is called once it accepts connections.
    /// On Windows the sandboxed renderers' identity <paramref name="allowedIdentity"/> (their AppContainer SID) may connect too.
    /// </summary>
    /// <param name="controlSecret">
    /// The secret of the host's control connection (it grants sandboxed renderers their folders for file: requests); without
    /// one no connection can grant, and no renderer reads files through this process.
    /// </param>
    /// <param name="webSockets">The WebSocket transport of the renderers' pages; without one every WebSocket connection fails.</param>
    /// <param name="certificateExceptions">
    /// The certificate exceptions of the transports (#1300), which only the host adds to, over its control connection; without one
    /// none is kept.
    /// </param>
    /// <param name="credentials">The known HTTP credentials of every renderer (#1299); null keeps them in this server's memory.</param>
    /// <param name="sockets">
    /// The network program's endpoint and connection to the host's file socket, made before its filter (#1464, Linux):
    /// this server serves on that endpoint, and file: requests are checked and opened by the host, with
    /// <paramref name="controlSecret"/>; without them it creates the endpoint and reads the files below the folders granted
    /// to it itself.
    /// </param>
    /// <param name="storage">
    /// The localStorage of every renderer (#1565), with <paramref name="indexedDb"/> their IndexedDB databases; without both
    /// every storage call fails.
    /// </param>
    /// <param name="indexedDb">The IndexedDB databases of every renderer (#1565).</param>
    public static async Task ServeAsync(IHttpTransport http, ICookieStore cookies, IHttpCache cache, string endpoint,
        Action? listening = null, CancellationToken cancellationToken = default, string? allowedIdentity = null,
        string? controlSecret = null, IWebSocketTransport? webSockets = null, IHttpCredentialStore? credentials = null,
        CertificateExceptionList? certificateExceptions = null, NetworkSockets? sockets = null, IStorageBackend? storage = null,
        IIndexedDbBackend? indexedDb = null)
    {
        var storageServer = storage is not null && indexedDb is not null ? new StorageServer(storage, indexedDb) : null;
        credentials ??= new MemoryHttpCredentialStore();
        using var owned = sockets;
        var grants = new FileGrants(sockets?.HostFiles, controlSecret);
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(cookies);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentException.ThrowIfNullOrEmpty(endpoint);

        var connections = new List<Task>();
        try
        {
            await IpcTransport.AcceptManyAsync(endpoint, listening ?? (() => { }), stream =>
            {
                lock (connections)
                {
                    connections.RemoveAll(c => c.IsCompleted);
                    connections.Add(Task.Run(() => ServeConnectionAsync(http, cookies, cache, credentials, stream, grants, controlSecret, webSockets,
                        certificateExceptions, storageServer, cancellationToken), CancellationToken.None));
                }
            }, cancellationToken, allowedIdentity, sockets?.Listener).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }

        Task[] running;
        lock (connections)
        {
            running = [.. connections];
        }

        await Task.WhenAll(running).ConfigureAwait(false);
    }

    private static async Task ServeConnectionAsync(IHttpTransport http, ICookieStore cookies, IHttpCache cache,
        IHttpCredentialStore credentials, Stream stream,
        FileGrants grants, string? controlSecret, IWebSocketTransport? webSockets, CertificateExceptionList? certificateExceptions,
        StorageServer? storageServer, CancellationToken cancellationToken)
    {
        // The connection's part of the renderers' storage (#1565), from its first storage call on: its open transactions and
        // its IndexedDB turn.
        StorageServer.Session? storage = null;
        // Set by the connection's first message only: the host's, before it hands the connection to a renderer or uses it itself.
        string? token = null;
        var control = false;
        var first = true;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var writeLock = new SemaphoreSlim(1, 1);
        var requests = new ConcurrentDictionary<int, CancellationTokenSource>();
        var sockets = new ConcurrentDictionary<int, Channel<(NetworkMessageKind Kind, ArraySegment<byte> Payload)>>();
        var running = new List<Task>();

        async Task Write(byte[] message)
        {
            await writeLock.WaitAsync(stop.Token).ConfigureAwait(false);
            try
            {
                await stream.WriteAsync(message, stop.Token).ConfigureAwait(false);
                await stream.FlushAsync(stop.Token).ConfigureAwait(false);
            }
            finally
            {
                writeLock.Release();
            }
        }

        await using (stream)
        {
            try
            {
                while (await NetworkWire.ReadAsync(stream, stop.Token).ConfigureAwait(false) is var (kind, id, payload))
                {
                    var isFirst = first;
                    first = false;
                    if (kind is NetworkMessageKind.Bind or NetworkMessageKind.Control)
                    {
                        using var reader = NetworkWire.Reader(payload);
                        var value = reader.ReadString();
                        if (isFirst && kind == NetworkMessageKind.Bind)
                        {
                            token = value;
                        }
                        else if (isFirst && controlSecret is not null && value == controlSecret)
                        {
                            control = true;
                        }

                        continue;
                    }

                    if (StorageServer.Handles(kind))
                    {
                        storage ??= storageServer?.Connect();
                        if (storage is null)
                        {
                            await Write(Failure(id, NetErrorKind.Other, "This network process keeps no storage.")).ConfigureAwait(false);
                        }
                        else if (kind == NetworkMessageKind.IndexedDbBegin)
                        {
                            // A begin may wait for the renderer's IndexedDB turn: off this loop, so the renderer's requests go on.
                            var session = storage;
                            running.Add(Task.Run(async () =>
                            {
                                try
                                {
                                    await Write(await session.AnswerAsync(kind, id, payload, stop.Token).ConfigureAwait(false)).ConfigureAwait(false);
                                }
                                catch (Exception exception) when (exception is IOException or OperationCanceledException or ObjectDisposedException)
                                {
                                    // The renderer is gone (or the server stops).
                                }
                            }, CancellationToken.None));
                            running.RemoveAll(t => t.IsCompleted);
                        }
                        else
                        {
                            await Write(await storage.AnswerAsync(kind, id, payload, stop.Token).ConfigureAwait(false)).ConfigureAwait(false);
                        }

                        continue;
                    }

                    if (kind == NetworkMessageKind.Grant)
                    {
                        if (control)
                        {
                            using var reader = NetworkWire.Reader(payload);
                            grants.Grant(reader.ReadString(), reader.ReadString());
                            await Write(NetworkWire.Message(NetworkMessageKind.Reply, id)).ConfigureAwait(false);
                        }
                        else
                        {
                            await Write(Failure(id, NetErrorKind.Other, "Only the host grants folders.")).ConfigureAwait(false);
                        }

                        continue;
                    }

                    if (kind == NetworkMessageKind.AllowCertificate)
                    {
                        // A certificate exception the person agreed to on the engine's warning page (#1300): it applies to every
                        // renderer, so only the host adds one, never a renderer, and only for a certificate this process's
                        // transports really refused for that host (a renderer's message names host and fingerprint itself).
                        using var reader = NetworkWire.Reader(payload);
                        var host = reader.ReadString();
                        var fingerprint = reader.ReadString();
                        if (!control)
                        {
                            await Write(Failure(id, NetErrorKind.Other, "Only the host adds certificate exceptions.")).ConfigureAwait(false);
                        }
                        else if (certificateExceptions is null || !certificateExceptions.WasRefused(host, fingerprint))
                        {
                            await Write(Failure(id, NetErrorKind.Other, $"No connection to {host} met that certificate.")).ConfigureAwait(false);
                        }
                        else
                        {
                            certificateExceptions.Allow(host, fingerprint);
                            await Write(NetworkWire.Message(NetworkMessageKind.Reply, id)).ConfigureAwait(false);
                        }

                        continue;
                    }

                    if (kind == NetworkMessageKind.Cancel)
                    {
                        if (requests.TryRemove(id, out var cancel))
                        {
                            await cancel.CancelAsync().ConfigureAwait(false);
                        }

                        continue;
                    }

                    if (kind == NetworkMessageKind.Send)
                    {
                        var requestStop = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                        requests[id] = requestStop;
                        var bound = token;
                        running.Add(Task.Run(() => SendAsync(http, grants, bound, id, payload, Write, requestStop, requests), CancellationToken.None));
                        running.RemoveAll(t => t.IsCompleted);
                        continue;
                    }

                    if (kind == NetworkMessageKind.WebSocketConnect)
                    {
                        var socketStop = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                        requests[id] = socketStop;
                        var commands = Channel.CreateUnbounded<(NetworkMessageKind, ArraySegment<byte>)>(
                            new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
                        sockets[id] = commands;
                        running.Add(Task.Run(() => WebSocketAsync(webSockets, id, payload, commands, Write, socketStop, requests, sockets),
                            CancellationToken.None));
                        running.RemoveAll(t => t.IsCompleted);
                        continue;
                    }

                    if (kind is NetworkMessageKind.WebSocketSend or NetworkMessageKind.WebSocketClose)
                    {
                        // In order, to the connection's own loop; a connection that is gone takes nothing.
                        if (sockets.TryGetValue(id, out var commands))
                        {
                            commands.Writer.TryWrite((kind, payload));
                        }

                        continue;
                    }

                    // Cookie and cache calls are short and in memory: answered in order, on this loop.
                    byte[] reply;
                    try
                    {
                        reply = Answer(cookies, cache, credentials, kind, id, payload);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        reply = Failure(id, NetErrorKind.Other, exception.Message);
                    }

                    await Write(reply).ConfigureAwait(false);
                }
            }
            catch (Exception exception) when (exception is IOException or OperationCanceledException or InvalidDataException
                or EndOfStreamException or ObjectDisposedException)
            {
                // The renderer is gone (or the server stops): its requests are cancelled below.
            }
            finally
            {
                storage?.Dispose();
                await stop.CancelAsync().ConfigureAwait(false);
                await Task.WhenAll(running).ConfigureAwait(false);
            }
        }
    }

    private static async Task SendAsync(IHttpTransport http, FileGrants grants, string? renderer, int id, ArraySegment<byte> payload, Func<byte[], Task> write,
        CancellationTokenSource requestStop, ConcurrentDictionary<int, CancellationTokenSource> requests)
    {
        var token = requestStop.Token;
        try
        {
            HttpRequest request;
            using (var reader = NetworkWire.Reader(payload))
            {
                request = reader.ReadRequest();
            }

            // file: only for a connection bound to a sandboxed renderer, and below its granted folders; everything else, file:
            // of an unbound connection too, goes to the transport (which supports only http and https).
            await using var response = request.Url.Scheme == "file" && renderer is not null
                ? grants.Open(renderer, request.Url)
                : await http.SendAsync(request, token).ConfigureAwait(false);
            await write(NetworkWire.Message(NetworkMessageKind.ResponseHead, id, w => w.WriteResponseHead(response))).ConfigureAwait(false);
            var buffer = new byte[NetworkWire.ChunkSize];
            int read;
            while ((read = await response.Body.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
            {
                await write(NetworkWire.Chunk(id, buffer.AsSpan(0, read))).ConfigureAwait(false);
            }

            await write(NetworkWire.Message(NetworkMessageKind.BodyEnd, id)).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // The renderer cancelled the request or disposed the response, or it is gone: nobody waits for an answer.
        }
        catch (NetException exception)
        {
            await TryWrite(write, Failure(id, exception.Kind, exception.Message, exception.Certificate)).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or ArgumentException
            or InvalidOperationException or OperationCanceledException)
        {
            await TryWrite(write, Failure(id, NetErrorKind.Other, exception.Message)).ConfigureAwait(false);
        }
        finally
        {
            requests.TryRemove(id, out _);
            requestStop.Dispose();
        }
    }

    /// <summary>
    /// One WebSocket connection of a renderer: opened, reported (opened, then every message up to the close message, or a
    /// failure), with its sends and closing handshake taken from <paramref name="commands"/> in order. Cancel aborts it.
    /// </summary>
    private static async Task WebSocketAsync(IWebSocketTransport? webSockets, int id, ArraySegment<byte> payload,
        Channel<(NetworkMessageKind Kind, ArraySegment<byte> Payload)> commands, Func<byte[], Task> write, CancellationTokenSource socketStop,
        ConcurrentDictionary<int, CancellationTokenSource> requests,
        ConcurrentDictionary<int, Channel<(NetworkMessageKind Kind, ArraySegment<byte> Payload)>> sockets)
    {
        var token = socketStop.Token;
        Task? sending = null;
        try
        {
            if (webSockets is null)
            {
                throw new NetException(NetErrorKind.Other, "The network process has no WebSocket transport.");
            }

            WebSocketRequest request;
            using (var reader = NetworkWire.Reader(payload))
            {
                request = reader.ReadWebSocketRequest();
            }

            await using var connection = await webSockets.ConnectAsync(request, token).ConfigureAwait(false);
            await write(NetworkWire.Message(NetworkMessageKind.WebSocketOpened, id, w =>
            {
                w.Write(connection.Subprotocol);
                w.Write(connection.Extensions);
                w.WriteHeaders(connection.ResponseHeaders);
            })).ConfigureAwait(false);
            sending = SendCommandsAsync(connection, commands.Reader, token);
            while (true)
            {
                var message = await connection.ReceiveAsync(token).ConfigureAwait(false);
                await write(NetworkWire.Message(NetworkMessageKind.WebSocketMessage, id, w => w.WriteWebSocketMessage(message))).ConfigureAwait(false);
                if (message.Type == WebSocketMessageType.Close)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // The renderer aborted the connection, or it is gone: nobody waits for an answer.
        }
        catch (NetException exception)
        {
            await TryWrite(write, Failure(id, exception.Kind, exception.Message, exception.Certificate)).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or ArgumentException
            or InvalidOperationException or OperationCanceledException)
        {
            await TryWrite(write, Failure(id, NetErrorKind.Other, exception.Message)).ConfigureAwait(false);
        }
        finally
        {
            requests.TryRemove(id, out _);
            sockets.TryRemove(id, out _);
            commands.Writer.TryComplete();
            await socketStop.CancelAsync().ConfigureAwait(false);
            if (sending is not null)
            {
                await sending.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }

            socketStop.Dispose();
        }
    }

    private static async Task SendCommandsAsync(IWebSocketConnection connection,
        ChannelReader<(NetworkMessageKind Kind, ArraySegment<byte> Payload)> commands, CancellationToken token)
    {
        await foreach (var (kind, payload) in commands.ReadAllAsync(token).ConfigureAwait(false))
        {
            using var reader = NetworkWire.Reader(payload);
            if (kind == NetworkMessageKind.WebSocketSend)
            {
                var type = (WebSocketMessageType)reader.ReadByte();
                await connection.SendAsync(type, reader.ReadBytes(), token).ConfigureAwait(false);
            }
            else
            {
                int? code = reader.ReadBoolean() ? reader.ReadInt32() : null;
                await connection.CloseAsync(code, reader.ReadString(), token).ConfigureAwait(false);
            }
        }
    }

    private static async Task TryWrite(Func<byte[], Task> write, byte[] message)
    {
        try
        {
            await write(message).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    private static byte[] Failure(int id, NetErrorKind kind, string message, CertificateError? certificate = null) =>
        NetworkWire.Message(NetworkMessageKind.Failed, id, w =>
        {
            w.Write((byte)kind);
            w.Write(message);
            w.WriteCertificateError(certificate);
        });

    private static byte[] Answer(ICookieStore cookies, IHttpCache cache, IHttpCredentialStore credentials, NetworkMessageKind kind, int id,
        ArraySegment<byte> payload)
    {
        using var reader = NetworkWire.Reader(payload);
        switch (kind)
        {
            case NetworkMessageKind.CredentialsFind:
            {
                var known = credentials.Find(reader.ReadUrl(), reader.ReadString());
                return NetworkWire.Message(NetworkMessageKind.Reply, id, w => w.WriteCredential(known));
            }

            case NetworkMessageKind.CredentialsRemember:
                credentials.Remember(reader.ReadUrl(), reader.ReadString(), reader.ReadBoolean(), reader.ReadCredential()!);
                return NetworkWire.Message(NetworkMessageKind.Reply, id);
            case NetworkMessageKind.CredentialsPreemptive:
            {
                var preemptive = credentials.Preemptive(reader.ReadUrl());
                return NetworkWire.Message(NetworkMessageKind.Reply, id, w =>
                {
                    w.Write(preemptive?.Realm ?? string.Empty);
                    w.WriteCredential(preemptive?.Credential);
                });
            }

            case NetworkMessageKind.CredentialsNonceCount:
            {
                var count = credentials.NextNonceCount(reader.ReadString());
                return NetworkWire.Message(NetworkMessageKind.Reply, id, w => w.Write(count));
            }

            case NetworkMessageKind.GetCookies:
            {
                var found = cookies.GetCookies(reader.ReadUrl(), reader.ReadCookieContext());
                return NetworkWire.Message(NetworkMessageKind.Reply, id, w =>
                {
                    w.Write(found.Count);
                    foreach (var cookie in found)
                    {
                        w.WriteCookie(cookie);
                    }
                });
            }

            case NetworkMessageKind.SetCookies:
                cookies.SetCookies(reader.ReadUrl(), reader.ReadHeaders(), reader.ReadCookieContext());
                return NetworkWire.Message(NetworkMessageKind.Reply, id);
            case NetworkMessageKind.ClearCookies:
                cookies.Clear();
                return NetworkWire.Message(NetworkMessageKind.Reply, id);
            case NetworkMessageKind.CacheClear:
                cache.Clear(reader.ReadNullableString());
                return NetworkWire.Message(NetworkMessageKind.Reply, id);
            case NetworkMessageKind.CacheLookup:
            {
                var cached = cache.Lookup(reader.ReadRequest());
                return NetworkWire.Message(NetworkMessageKind.Reply, id, w =>
                {
                    w.Write(cached is not null);
                    if (cached is not null)
                    {
                        w.WriteCachedResponse(cached);
                    }
                });
            }

            case NetworkMessageKind.CacheStore:
            {
                var request = reader.ReadRequest();
                var response = reader.ReadResponseHead(Stream.Null);
                var stored = cache.Store(request, response, reader.ReadBytes());
                return NetworkWire.Message(NetworkMessageKind.Reply, id, w => w.Write(stored));
            }

            case NetworkMessageKind.CacheConditionalHeaders:
            {
                var stored = reader.ReadCachedResponse();
                var headers = reader.ReadHeaders();
                var before = headers.All.Count;
                cache.AddConditionalHeaders(stored, headers);
                return NetworkWire.Message(NetworkMessageKind.Reply, id, w =>
                {
                    // Only the headers the cache added.
                    var added = new HeaderList();
                    foreach (var (name, value) in headers.All.Skip(before))
                    {
                        added.Add(name, value);
                    }

                    w.WriteHeaders(added);
                });
            }

            case NetworkMessageKind.CacheFreshen:
            {
                var request = reader.ReadRequest();
                var stored = reader.ReadCachedResponse();
                var notModified = reader.ReadResponseHead(Stream.Null);
                var freshened = cache.Freshen(request, stored, notModified);
                return NetworkWire.Message(NetworkMessageKind.Reply, id, w => w.WriteCachedResponse(freshened));
            }

            default:
                throw new InvalidDataException($"Unknown network message {kind}.");
        }
    }
}
