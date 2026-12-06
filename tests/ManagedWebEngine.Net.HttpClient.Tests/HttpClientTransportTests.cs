using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Authentication;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Net.HttpClient.Tests;

/// <summary>What the transport puts on the wire and how it maps failures, with a test handler instead of the network.</summary>
public sealed class HttpClientTransportTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Fallback_user_agent_of_the_composition_root_is_sent_when_the_request_names_none()
    {
        var handler = new TestHandler();

        await Send(handler, new HeaderList(), userAgent: "ManagedWebEngine/0.1 (Linux; x86_64)");

        Assert.Equal("ManagedWebEngine/0.1 (Linux; x86_64)", string.Join(" ", handler.Request!.Headers.GetValues("User-Agent")));
    }

    [Fact]
    public async Task Without_a_fallback_and_without_a_request_user_agent_none_is_sent()
    {
        var handler = new TestHandler();

        await Send(handler, new HeaderList());

        Assert.False(handler.Request!.Headers.Contains("User-Agent"));
        Assert.DoesNotContain(handler.Request.Headers, header => header.Key.StartsWith("Sec-CH-UA", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task User_agent_of_the_request_wins()
    {
        var handler = new TestHandler();
        var headers = new HeaderList();
        headers.Add("User-Agent", "Custom/1.0");

        await Send(handler, headers);

        Assert.Equal("Custom/1.0", string.Join(" ", handler.Request!.Headers.GetValues("User-Agent")));
    }

    [Theory]
    [InlineData(RequestDestination.Document, "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8")]
    [InlineData(RequestDestination.Style, "text/css,*/*;q=0.1")]
    [InlineData(RequestDestination.Image, "image/avif,image/webp,image/png,image/svg+xml,image/*;q=0.8,*/*;q=0.5")]
    [InlineData(RequestDestination.Font, "*/*")]
    [InlineData(RequestDestination.Other, "*/*")]
    public async Task Accept_default_follows_the_destination(RequestDestination destination, string accept)
    {
        var handler = new TestHandler();

        await Send(handler, new HeaderList(), destination);

        Assert.Equal(accept, handler.Request!.Headers.NonValidated["Accept"].ToString());
    }

    [Fact]
    public async Task Http2_response_reports_http2()
    {
        var handler = new TestHandler { Respond = () => new HttpResponseMessage(HttpStatusCode.OK) { Version = HttpVersion.Version20 } };

        await using var response = await Send(handler, new HeaderList());

        Assert.Equal(HttpProtocol.Http2, response.Protocol);
    }

    [Theory]
    [InlineData(HttpRequestError.NameResolutionError, NetErrorKind.NameResolution)]
    [InlineData(HttpRequestError.SecureConnectionError, NetErrorKind.Tls)]
    [InlineData(HttpRequestError.ResponseEnded, NetErrorKind.ConnectionReset)]
    [InlineData(HttpRequestError.InvalidResponse, NetErrorKind.Protocol)]
    [InlineData(HttpRequestError.HttpProtocolError, NetErrorKind.Protocol)]
    [InlineData(HttpRequestError.ProxyTunnelError, NetErrorKind.ConnectionRefused)]
    public async Task Http_request_errors_map_to_their_kind(HttpRequestError error, NetErrorKind kind)
    {
        var handler = new TestHandler { Throw = () => new HttpRequestException(error, "failed") };

        var exception = await Assert.ThrowsAsync<NetException>(() => Send(handler, new HeaderList()));

        Assert.Equal(kind, exception.Kind);
        Assert.DoesNotContain("System.Net", exception.InnerException?.GetType().FullName, StringComparison.Ordinal);
        Assert.Null(exception.InnerException?.InnerException);
    }

    [Theory]
    [InlineData(SocketError.ConnectionRefused, NetErrorKind.ConnectionRefused)]
    [InlineData(SocketError.ConnectionReset, NetErrorKind.ConnectionReset)]
    [InlineData(SocketError.TimedOut, NetErrorKind.Timeout)]
    [InlineData(SocketError.NetworkUnreachable, NetErrorKind.Other)]
    public async Task Connection_errors_map_by_their_socket_error(SocketError socketError, NetErrorKind kind)
    {
        var handler = new TestHandler
        {
            Throw = () => new HttpRequestException(HttpRequestError.ConnectionError, "failed", new SocketException((int)socketError)),
        };

        var exception = await Assert.ThrowsAsync<NetException>(() => Send(handler, new HeaderList()));

        Assert.Equal(kind, exception.Kind);
    }

    [Fact]
    public async Task Unknown_error_with_an_authentication_failure_maps_to_tls()
    {
        var handler = new TestHandler { Throw = () => new HttpRequestException("failed", new AuthenticationException("bad certificate")) };

        var exception = await Assert.ThrowsAsync<NetException>(() => Send(handler, new HeaderList()));

        Assert.Equal(NetErrorKind.Tls, exception.Kind);
    }

    [Fact]
    public async Task Failure_while_reading_the_body_throws_net_exception()
    {
        var handler = new TestHandler
        {
            Respond = () => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new FailingStream(new HttpIOException(HttpRequestError.ResponseEnded, "ended"))),
            },
        };
        await using var response = await Send(handler, new HeaderList());

        var exception = await Assert.ThrowsAsync<NetException>(() => response.Body.ReadAsync(new byte[16], Token).AsTask());

        Assert.Equal(NetErrorKind.ConnectionReset, exception.Kind);
    }

    [Fact]
    public void No_system_net_type_in_a_public_signature()
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        var types = typeof(HttpClientTransport).Assembly.GetExportedTypes()
            .SelectMany(type => type.GetMembers(flags).SelectMany(member => member switch
            {
                FieldInfo field => [field.FieldType],
                PropertyInfo property => [property.PropertyType],
                MethodInfo method => method.GetParameters().Select(p => p.ParameterType).Append(method.ReturnType),
                ConstructorInfo constructor => constructor.GetParameters().Select(p => p.ParameterType),
                _ => [],
            }).Append(type.BaseType).Concat(type.GetInterfaces()))
            .OfType<Type>();

        Assert.DoesNotContain(types, type => type.Namespace?.StartsWith("System.Net", StringComparison.Ordinal) == true);
    }

    private static async Task<HttpResponse> Send(TestHandler handler, HeaderList headers, RequestDestination destination = RequestDestination.Other,
        string? userAgent = null)
    {
        Assert.True(Url.TryParse("https://example.test/", null, out var url));
        var transport = new HttpClientTransport(handler) { UserAgent = userAgent };
        return await transport.SendAsync(new HttpRequest(url!, "GET", headers) { Destination = destination }, Token);
    }

    private sealed class TestHandler : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }

        public Func<HttpResponseMessage> Respond { get; init; } = () => new HttpResponseMessage(HttpStatusCode.OK);

        public Func<Exception>? Throw { get; init; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            return Throw is null ? Task.FromResult(Respond()) : Task.FromException<HttpResponseMessage>(Throw());
        }
    }

    private sealed class FailingStream(Exception error) : MemoryStream
    {
        public override int Read(byte[] buffer, int offset, int count) => throw error;

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromException<int>(error);

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            Task.FromException<int>(error);
    }
}
