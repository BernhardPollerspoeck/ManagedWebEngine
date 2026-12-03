using System.Collections.Concurrent;
using ManagedWebEngine.Net;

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
    public static async Task ServeAsync(IHttpTransport http, ICookieStore cookies, IHttpCache cache, string endpoint,
        Action? listening = null, CancellationToken cancellationToken = default, string? allowedIdentity = null)
    {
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
                    connections.Add(Task.Run(() => ServeConnectionAsync(http, cookies, cache, stream, cancellationToken), CancellationToken.None));
                }
            }, cancellationToken, allowedIdentity).ConfigureAwait(false);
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

    private static async Task ServeConnectionAsync(IHttpTransport http, ICookieStore cookies, IHttpCache cache, Stream stream,
        CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var writeLock = new SemaphoreSlim(1, 1);
        var requests = new ConcurrentDictionary<int, CancellationTokenSource>();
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
                        running.Add(Task.Run(() => SendAsync(http, id, payload, Write, requestStop, requests), CancellationToken.None));
                        running.RemoveAll(t => t.IsCompleted);
                        continue;
                    }

                    // Cookie and cache calls are short and in memory: answered in order, on this loop.
                    byte[] reply;
                    try
                    {
                        reply = Answer(cookies, cache, kind, id, payload);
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
                await stop.CancelAsync().ConfigureAwait(false);
                await Task.WhenAll(running).ConfigureAwait(false);
            }
        }
    }

    private static async Task SendAsync(IHttpTransport http, int id, ArraySegment<byte> payload, Func<byte[], Task> write,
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

            await using var response = await http.SendAsync(request, token).ConfigureAwait(false);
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
            await TryWrite(write, Failure(id, exception.Kind, exception.Message)).ConfigureAwait(false);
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

    private static byte[] Failure(int id, NetErrorKind kind, string message) =>
        NetworkWire.Message(NetworkMessageKind.Failed, id, w =>
        {
            w.Write((byte)kind);
            w.Write(message);
        });

    private static byte[] Answer(ICookieStore cookies, IHttpCache cache, NetworkMessageKind kind, int id, ArraySegment<byte> payload)
    {
        using var reader = NetworkWire.Reader(payload);
        switch (kind)
        {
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
