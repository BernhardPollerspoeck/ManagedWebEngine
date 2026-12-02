using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace ManagedWebEngine.Net.HttpClient.Tests;

/// <summary>A loopback TCP server; every accepted connection is served by <see cref="ServeAsync"/>.</summary>
internal abstract class LoopbackServer : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();

    protected LoopbackServer()
    {
        _listener.Start();
        _ = AcceptAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public IPEndPoint EndPoint => new(IPAddress.Loopback, Port);

    /// <summary>What reached the server, in arrival order (request lines, CONNECT targets, ...).</summary>
    public ConcurrentQueue<string> Log { get; } = new();

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
    }

    protected abstract Task ServeAsync(NetworkStream stream, CancellationToken cancellationToken);

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_stop.Token);
            }
            catch (Exception exception) when (exception is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                return;
            }

            _ = Task.Run(async () =>
            {
                using (client)
                {
                    try
                    {
                        await ServeAsync(client.GetStream(), _stop.Token);
                    }
                    catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException
                        or ObjectDisposedException)
                    {
                    }
                }
            });
        }
    }

    /// <summary>Reads the head of an HTTP message up to the empty line; its lines without the line ends.</summary>
    protected static async Task<List<string>> ReadHeadAsync(Stream stream, CancellationToken cancellationToken)
    {
        var bytes = new List<byte>();
        var one = new byte[1];
        while (bytes.Count < 4 || !(bytes[^4] == '\r' && bytes[^3] == '\n' && bytes[^2] == '\r' && bytes[^1] == '\n'))
        {
            if (await stream.ReadAsync(one, cancellationToken) == 0)
            {
                throw new IOException("The connection closed inside the head.");
            }

            bytes.Add(one[0]);
        }

        return [.. Encoding.ASCII.GetString([.. bytes]).Split("\r\n", StringSplitOptions.RemoveEmptyEntries)];
    }

    protected static async Task RelayAsync(Stream a, Stream b, CancellationToken cancellationToken)
    {
        await Task.WhenAny(a.CopyToAsync(b, cancellationToken), b.CopyToAsync(a, cancellationToken));
    }

    protected static async Task WriteAsync(Stream stream, string text, CancellationToken cancellationToken) =>
        await stream.WriteAsync(Encoding.ASCII.GetBytes(text), cancellationToken);
}

/// <summary>
/// The origin server behind the proxies: answers every HTTP request with its name as the body and logs the request line and
/// Host header; a TLS handshake (first byte 0x16) is logged as "tls" and the connection closed.
/// </summary>
internal sealed class TargetServer(string name) : LoopbackServer
{
    protected override async Task ServeAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var first = new byte[1];
        if (await stream.ReadAsync(first, cancellationToken) == 0)
        {
            return;
        }

        if (first[0] == 0x16)
        {
            Log.Enqueue("tls");
            return;
        }

        var head = await ReadHeadAsync(stream, cancellationToken);
        head[0] = (char)first[0] + head[0];
        var host = head.FirstOrDefault(line => line.StartsWith("Host:", StringComparison.OrdinalIgnoreCase))?[5..].Trim();
        Log.Enqueue($"{head[0]} host={host}");
        await WriteAsync(stream, $"HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nContent-Length: {name.Length}\r\nConnection: close\r\n\r\n{name}",
            cancellationToken);
    }
}

/// <summary>
/// An HTTP proxy that sends every host to one target: CONNECT opens a tunnel, absolute-form requests are forwarded. Logs the
/// request lines; with credentials it answers 407 until Proxy-Authorization carries them (Basic). With rejectConnect it
/// answers CONNECT with 502.
/// </summary>
internal sealed class HttpProxyServer(IPEndPoint target, string? user = null, string? password = null, bool rejectConnect = false)
    : LoopbackServer
{
    protected override async Task ServeAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var head = await ReadHeadAsync(stream, cancellationToken);
        Log.Enqueue(head[0]);
        if (user is not null)
        {
            var expected = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{password}"));
            var sent = head.FirstOrDefault(line => line.StartsWith("Proxy-Authorization:", StringComparison.OrdinalIgnoreCase))?[20..].Trim();
            if (sent != expected)
            {
                Log.Enqueue("407");
                await WriteAsync(stream, "HTTP/1.1 407 Proxy Authentication Required\r\nProxy-Authenticate: Basic realm=\"test\"\r\n"
                    + "Content-Length: 0\r\nConnection: close\r\n\r\n", cancellationToken);
                return;
            }
        }

        var parts = head[0].Split(' ');
        if (parts[0] == "CONNECT" && rejectConnect)
        {
            await WriteAsync(stream, "HTTP/1.1 502 Bad Gateway\r\nContent-Length: 0\r\nConnection: close\r\n\r\n", cancellationToken);
            return;
        }

        using var upstream = new TcpClient();
        await upstream.ConnectAsync(target, cancellationToken);
        var upstreamStream = upstream.GetStream();
        if (parts[0] == "CONNECT")
        {
            await WriteAsync(stream, "HTTP/1.1 200 Connection Established\r\n\r\n", cancellationToken);
        }
        else
        {
            var uri = new Uri(parts[1]);
            var forwarded = new StringBuilder($"{parts[0]} {uri.PathAndQuery} {parts[2]}\r\n");
            foreach (var line in head.Skip(1).Where(line => !line.StartsWith("Proxy-", StringComparison.OrdinalIgnoreCase)))
            {
                forwarded.Append(line).Append("\r\n");
            }

            await WriteAsync(upstreamStream, forwarded.Append("\r\n").ToString(), cancellationToken);
        }

        await RelayAsync(stream, upstreamStream, cancellationToken);
    }
}

/// <summary>
/// A SOCKS5 server (RFC 1928, CONNECT only) that sends every host to one target and logs "host:port" of each CONNECT; with
/// credentials it asks for the user/password method (RFC 1929).
/// </summary>
internal sealed class Socks5Server(IPEndPoint target, string? user = null, string? password = null) : LoopbackServer
{
    protected override async Task ServeAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var greeting = await ReadAsync(stream, 2, cancellationToken);
        var methods = await ReadAsync(stream, greeting[1], cancellationToken);
        var method = user is null ? (byte)0x00 : (byte)0x02;
        if (greeting[0] != 5 || !methods.Contains(method))
        {
            await stream.WriteAsync(new byte[] { 5, 0xFF }, cancellationToken);
            return;
        }

        await stream.WriteAsync(new byte[] { 5, method }, cancellationToken);
        if (user is not null)
        {
            var version = await ReadAsync(stream, 2, cancellationToken);
            var name = Encoding.UTF8.GetString(await ReadAsync(stream, version[1], cancellationToken));
            var length = await ReadAsync(stream, 1, cancellationToken);
            var secret = Encoding.UTF8.GetString(await ReadAsync(stream, length[0], cancellationToken));
            var ok = name == user && secret == password;
            await stream.WriteAsync(new byte[] { 1, ok ? (byte)0 : (byte)1 }, cancellationToken);
            if (!ok)
            {
                return;
            }
        }

        var request = await ReadAsync(stream, 4, cancellationToken);
        var host = request[3] switch
        {
            1 => new IPAddress(await ReadAsync(stream, 4, cancellationToken)).ToString(),
            4 => new IPAddress(await ReadAsync(stream, 16, cancellationToken)).ToString(),
            _ => Encoding.ASCII.GetString(await ReadAsync(stream, (await ReadAsync(stream, 1, cancellationToken))[0], cancellationToken)),
        };
        var port = await ReadAsync(stream, 2, cancellationToken);
        Log.Enqueue($"{host}:{port[0] << 8 | port[1]}");

        using var upstream = new TcpClient();
        await upstream.ConnectAsync(target, cancellationToken);
        await stream.WriteAsync(new byte[] { 5, 0, 0, 1, 0, 0, 0, 0, 0, 0 }, cancellationToken);
        await RelayAsync(stream, upstream.GetStream(), cancellationToken);
    }

    private static async Task<byte[]> ReadAsync(Stream stream, int count, CancellationToken cancellationToken)
    {
        var buffer = new byte[count];
        await stream.ReadExactlyAsync(buffer, cancellationToken);
        return buffer;
    }
}
