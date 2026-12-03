using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ManagedWebEngine.Contracts.Tests.Net;

/// <summary>
/// A WebSocket echo server on Kestrel (loopback, a free port). Path "/echo": accepts the subprotocol "chat" when offered,
/// sends a Set-Cookie header with the handshake, echoes every message with its type, closes with code and reason when it
/// receives the text "close &lt;code&gt; &lt;reason&gt;", and answers a client's close frame. Path "/headers": sends the
/// handshake's Origin and Cookie headers as one text message ("origin|cookie"). Any other path is a 404. It logs the
/// handshake's request headers.
/// </summary>
internal sealed class LocalWebSocketServer : IAsyncDisposable
{
    private readonly WebApplication _app;

    private LocalWebSocketServer(WebApplication app) => _app = app;

    public int Port { get; private set; }

    public string Url(string path) => $"ws://127.0.0.1:{Port}{path}";

    public static async Task<LocalWebSocketServer> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<IHostLifetime, NoLifetime>();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
        var app = builder.Build();
        app.UseWebSockets();
        app.Run(HandleAsync);
        await app.StartAsync();
        var server = new LocalWebSocketServer(app);
        server.Port = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First()).Port;
        return server;
    }

    private static async Task HandleAsync(HttpContext context)
    {
        var path = context.Request.Path.Value;
        if (!context.WebSockets.IsWebSocketRequest || path is not ("/echo" or "/headers"))
        {
            context.Response.StatusCode = 404;
            return;
        }

        var token = context.RequestAborted;
        if (path == "/headers")
        {
            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            var text = $"{context.Request.Headers.Origin}|{context.Request.Headers.Cookie}";
            await socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, token);
            await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", token);
            return;
        }

        context.Response.Headers.Append("Set-Cookie", "session=ws; Path=/");
        var protocol = context.WebSockets.WebSocketRequestedProtocols.Contains("chat") ? "chat" : null;
        using var echo = await context.WebSockets.AcceptWebSocketAsync(protocol);
        var buffer = new byte[16 * 1024];
        try
        {
            while (true)
            {
                using var message = new MemoryStream();
                WebSocketReceiveResult result;
                do
                {
                    result = await echo.ReceiveAsync(buffer, token);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        var status = result.CloseStatus ?? WebSocketCloseStatus.Empty;
                        await echo.CloseAsync(status, status == WebSocketCloseStatus.Empty ? null : result.CloseStatusDescription, token);
                        return;
                    }

                    message.Write(buffer, 0, result.Count);
                }
                while (!result.EndOfMessage);

                var bytes = message.ToArray();
                if (result.MessageType == WebSocketMessageType.Text && Encoding.UTF8.GetString(bytes) is { } command
                    && command.StartsWith("close ", StringComparison.Ordinal))
                {
                    var parts = command.Split(' ', 3);
                    await echo.CloseAsync((WebSocketCloseStatus)int.Parse(parts[1]), parts.Length > 2 ? parts[2] : string.Empty, token);
                    return;
                }

                await echo.SendAsync(bytes, result.MessageType, true, token);
            }
        }
        catch (Exception exception) when (exception is WebSocketException or OperationCanceledException)
        {
            // The client went away.
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }

    private sealed class NoLifetime : IHostLifetime
    {
        public Task WaitForStartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}

/// <summary>
/// An HTTP proxy that tunnels every CONNECT to one target (whatever host the request names) and logs each CONNECT target
/// ("host:port"); any other request is answered with 405.
/// </summary>
internal sealed class TunnelProxy : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly IPEndPoint _target;
    private readonly CancellationTokenSource _stop = new();

    public TunnelProxy(int targetPort)
    {
        _target = new IPEndPoint(IPAddress.Loopback, targetPort);
        _listener.Start();
        _ = AcceptAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public ConcurrentQueue<string> Connects { get; } = new();

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                _ = ServeAsync(client);
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or SocketException or ObjectDisposedException)
        {
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using var _ = client;
        try
        {
            var stream = client.GetStream();
            var head = new StringBuilder();
            var one = new byte[1];
            while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal) && await stream.ReadAsync(one, _stop.Token) == 1)
            {
                head.Append((char)one[0]);
            }

            var line = head.ToString().Split("\r\n")[0].Split(' ');
            if (line[0] != "CONNECT")
            {
                await stream.WriteAsync("HTTP/1.1 405 Method Not Allowed\r\nContent-Length: 0\r\n\r\n"u8.ToArray(), _stop.Token);
                return;
            }

            Connects.Enqueue(line[1]);
            using var target = new TcpClient();
            await target.ConnectAsync(_target, _stop.Token);
            await stream.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(), _stop.Token);
            var upstream = target.GetStream();
            await Task.WhenAny(stream.CopyToAsync(upstream, _stop.Token), upstream.CopyToAsync(stream, _stop.Token));
        }
        catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException)
        {
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
        _stop.Dispose();
    }
}
