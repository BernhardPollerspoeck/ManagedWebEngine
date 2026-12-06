using System.Net;
using System.Net.Sockets;
using System.Text;
using ManagedWebEngine.Net;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Contracts.Tests.Net;

/// <summary>
/// The contract of <see cref="IWebSocketTransport"/> (contracts.md 9.44), against a local Kestrel WebSocket echo server:
/// text and binary messages arrive whole with their type, close codes and reasons travel both ways, the subprotocol is
/// negotiated, handshake headers go out and the response's come back, a refused handshake or an unreachable server is a
/// <see cref="NetException"/>, and a connection with a <see cref="WebSocketRequest.Proxy"/> goes through the HTTP proxy.
/// </summary>
public abstract class WebSocketTransportContract
{
    protected abstract IWebSocketTransport CreateTransport();

    /// <summary>The certificate exceptions the transports under test check (#1300), added as the engine adds them.</summary>
    protected abstract ICertificateExceptions CertificateExceptions { get; }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Text_and_binary_messages_come_back_whole_with_their_type()
    {
        await using var server = await LocalWebSocketServer.StartAsync();
        await using var connection = await Connect(server.Url("/echo"));
        var large = new byte[200_000];
        new Random(7).NextBytes(large);

        await connection.SendAsync(WebSocketMessageType.Text, Encoding.UTF8.GetBytes("héllo ✓"), Token);
        await connection.SendAsync(WebSocketMessageType.Binary, new byte[] { 0, 1, 255 }, Token);
        await connection.SendAsync(WebSocketMessageType.Binary, large, Token);

        var text = await connection.ReceiveAsync(Token);
        Assert.Equal(WebSocketMessageType.Text, text.Type);
        Assert.Equal("héllo ✓", Encoding.UTF8.GetString(text.Data.Span));
        var binary = await connection.ReceiveAsync(Token);
        Assert.Equal(WebSocketMessageType.Binary, binary.Type);
        Assert.Equal([0, 1, 255], binary.Data.ToArray());
        Assert.Equal(large, (await connection.ReceiveAsync(Token)).Data.ToArray());
    }

    [Fact]
    public async Task Close_started_by_the_client_ends_with_the_servers_close_frame()
    {
        await using var server = await LocalWebSocketServer.StartAsync();
        await using var connection = await Connect(server.Url("/echo"));

        await connection.CloseAsync(3001, "bye", Token);
        var close = await connection.ReceiveAsync(Token);

        Assert.Equal((WebSocketMessageType.Close, 3001, "bye"), (close.Type, close.CloseCode, close.CloseReason));
    }

    [Fact]
    public async Task Close_without_a_code_ends_without_a_code_or_with_1000()
    {
        await using var server = await LocalWebSocketServer.StartAsync();
        await using var connection = await Connect(server.Url("/echo"));

        await connection.CloseAsync(null, string.Empty, Token);
        var close = await connection.ReceiveAsync(Token);

        Assert.Equal(WebSocketMessageType.Close, close.Type);
        Assert.Contains(close.CloseCode, new int?[] { null, 1000 });
    }

    [Fact]
    public async Task Close_while_a_receive_waits_ends_with_the_servers_close_frame()
    {
        await using var server = await LocalWebSocketServer.StartAsync();
        await using var connection = await Connect(server.Url("/echo"));

        // As the network process does: the receive runs while the close goes out.
        var receiving = connection.ReceiveAsync(Token);
        await connection.CloseAsync(3002, "while receiving", Token);
        var close = await receiving;

        Assert.Equal((WebSocketMessageType.Close, 3002, "while receiving"), (close.Type, close.CloseCode, close.CloseReason));
    }

    [Theory]
    [InlineData(1000, "normal")]
    [InlineData(1011, "server error")]
    [InlineData(4000, "custom")]
    public async Task Close_started_by_the_server_carries_its_code_and_reason(int code, string reason)
    {
        await using var server = await LocalWebSocketServer.StartAsync();
        await using var connection = await Connect(server.Url("/echo"));

        await connection.SendAsync(WebSocketMessageType.Text, Encoding.UTF8.GetBytes($"close {code} {reason}"), Token);
        var close = await connection.ReceiveAsync(Token);

        Assert.Equal((WebSocketMessageType.Close, code, reason), (close.Type, close.CloseCode, close.CloseReason));
    }

    [Fact]
    public async Task The_server_picks_one_of_the_offered_subprotocols()
    {
        await using var server = await LocalWebSocketServer.StartAsync();

        await using var chat = await Connect(server.Url("/echo"), ["superchat", "chat"]);
        await using var other = await Connect(server.Url("/echo"), ["superchat"]);
        await using var none = await Connect(server.Url("/echo"));

        Assert.Equal(("chat", "", ""), (chat.Subprotocol, other.Subprotocol, none.Subprotocol));
    }

    [Fact]
    public async Task Handshake_headers_go_out_and_the_response_headers_come_back()
    {
        await using var server = await LocalWebSocketServer.StartAsync();
        var headers = new HeaderList();
        headers.Add("Origin", "http://page.test");
        headers.Add("Cookie", "a=1; b=2");

        await using (var connection = await CreateTransport().ConnectAsync(
            new WebSocketRequest(Parse(server.Url("/headers"))) { Headers = headers }, Token))
        {
            var message = await connection.ReceiveAsync(Token);
            Assert.Equal("http://page.test|a=1; b=2", Encoding.UTF8.GetString(message.Data.Span));
        }

        await using var echo = await Connect(server.Url("/echo"));
        Assert.Equal("session=ws; Path=/", echo.ResponseHeaders.Get("Set-Cookie"));
    }

    [Fact]
    public async Task A_refused_handshake_throws_net_exception()
    {
        await using var server = await LocalWebSocketServer.StartAsync();

        var error = await Assert.ThrowsAsync<NetException>(() => Connect(server.Url("/missing")));

        Assert.Equal(NetErrorKind.Protocol, error.Kind);
    }

    [Fact]
    public async Task An_unreachable_server_throws_net_exception_of_kind_connection_refused()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        var error = await Assert.ThrowsAsync<NetException>(() => Connect($"ws://127.0.0.1:{port}/"));

        Assert.Equal(NetErrorKind.ConnectionRefused, error.Kind);
    }

    [Fact]
    public async Task Other_schemes_throw_net_exception_of_kind_unsupported_scheme()
    {
        var error = await Assert.ThrowsAsync<NetException>(() => Connect("http://127.0.0.1/"));

        Assert.Equal(NetErrorKind.UnsupportedScheme, error.Kind);
    }

    [Fact]
    public async Task A_connection_with_a_proxy_route_goes_through_the_http_proxy()
    {
        await using var server = await LocalWebSocketServer.StartAsync();
        using var proxy = new TunnelProxy(server.Port);
        var route = new ProxyRoute(ProxyProtocol.Http, "127.0.0.1", proxy.Port);

        await using var connection = await CreateTransport().ConnectAsync(
            new WebSocketRequest(Parse($"ws://chat.test:{server.Port}/echo")) { Proxy = route, Subprotocols = ["chat"] }, Token);
        await connection.SendAsync(WebSocketMessageType.Text, "through the proxy"u8.ToArray(), Token);
        var echo = await connection.ReceiveAsync(Token);

        Assert.Equal("through the proxy", Encoding.UTF8.GetString(echo.Data.Span));
        Assert.Equal("chat", connection.Subprotocol);
        Assert.Equal([$"chat.test:{server.Port}"], proxy.Connects);
    }

    [Fact]
    public async Task A_connection_without_a_proxy_route_connects_directly()
    {
        await using var server = await LocalWebSocketServer.StartAsync();
        using var proxy = new TunnelProxy(server.Port);

        await using var connection = await Connect(server.Url("/echo"));
        await connection.SendAsync(WebSocketMessageType.Text, "direct"u8.ToArray(), Token);
        await connection.ReceiveAsync(Token);

        Assert.Empty(proxy.Connects);
    }

    [Theory]
    [InlineData("expired", CertificateErrorReason.Expired)]
    [InlineData("other name", CertificateErrorReason.NameMismatch)]
    [InlineData("self-signed", CertificateErrorReason.Untrusted)]
    public async Task A_wss_server_with_an_invalid_certificate_is_refused_with_its_reason_and_connects_once_exactly_it_is_allowed(
        string kind, CertificateErrorReason reason)
    {
        await using var server = await LocalTlsServer.StartAsync(HttpTransportContract.TestCertificate(kind));

        var refused = await Assert.ThrowsAsync<NetException>(() => Connect(server.WebSocketUrl("/echo")));
        Assert.Equal(NetErrorKind.Tls, refused.Kind);
        Assert.Equal(("localhost", reason, server.Fingerprint, server.Certificate.Subject),
            (refused.Certificate?.Host, refused.Certificate?.Reason, refused.Certificate?.Sha256Fingerprint, refused.Certificate?.Subject));

        await HttpTransportContract.TryAllow(CertificateExceptions, "localhost", new string('A', 64));
        await Assert.ThrowsAsync<NetException>(() => Connect(server.WebSocketUrl("/echo")));
        await CertificateExceptions.AllowAsync("localhost", server.Fingerprint, Token);
        await using var connection = await Connect(server.WebSocketUrl("/echo"));
        await connection.SendAsync(WebSocketMessageType.Text, "hi"u8.ToArray(), Token);
        Assert.Equal("hi", Encoding.UTF8.GetString((await connection.ReceiveAsync(Token)).Data.Span));
    }

    private Task<IWebSocketConnection> Connect(string url, IReadOnlyList<string>? subprotocols = null) =>
        CreateTransport().ConnectAsync(new WebSocketRequest(Parse(url)) { Subprotocols = subprotocols ?? [] }, Token);

    private static Url Parse(string url) => Url.TryParse(url, null, out var parsed) ? parsed! : throw new ArgumentException(url);
}

public sealed class ClientWebSocketTransportContract : WebSocketTransportContract
{
    private readonly CertificateExceptionList _exceptions = new();

    protected override IWebSocketTransport CreateTransport() =>
        new ManagedWebEngine.Net.HttpClient.ClientWebSocketTransport { CertificateExceptions = _exceptions };

    protected override ICertificateExceptions CertificateExceptions => _exceptions;
}
