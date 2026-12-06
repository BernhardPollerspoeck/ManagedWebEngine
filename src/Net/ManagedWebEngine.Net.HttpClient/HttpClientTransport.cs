using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Authentication;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Net.HttpClient;

/// <summary>
/// <see cref="IHttpTransport"/> on the runtime's HttpClient (design section 4.1): one shared client over a
/// <see cref="SocketsHttpHandler"/> that follows no redirects, stores no cookies and decodes gzip, deflate and br, plus one
/// pooled client per distinct <see cref="HttpRequest.Proxy"/>; requests without a proxy connect directly.
/// Only http and https; every transport failure is a <see cref="NetException"/>, no System.Net type leaves this class.
/// </summary>
public sealed class HttpClientTransport : IHttpTransport, IDisposable
{
    /// <summary>
    /// The User-Agent sent when a request names none: the composition root passes the engine's own identity (#1274; Core sets
    /// one on every request itself, so this is only a fallback). Null sends none.
    /// </summary>
    public string? UserAgent { get; init; }

    /// <summary>
    /// The engine's certificate exceptions (#1300): an invalid server certificate is accepted only when its host and SHA-256
    /// fingerprint are on this list. Null accepts no invalid certificate. Shared with the engine's WebSocket transport.
    /// </summary>
    public CertificateExceptionList? CertificateExceptions
    {
        get => _certificates.Exceptions;
        init => _certificates.Exceptions = value;
    }

    /// <summary>
    /// The Accept-Language sent when a request names none (#1295; Core sets one on every request itself, so this is only a
    /// fallback). Null sends none.
    /// </summary>
    public string? AcceptLanguage { get; init; }

    /// <summary>The time a request may take until its response headers arrive when it sets no <see cref="HttpRequest.Timeout"/>.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(100);

    private readonly System.Net.Http.HttpClient _client;
    private readonly ValidatorBox _certificates = new();
    private readonly Lock _lock = new();
    private readonly Dictionary<string, System.Net.Http.HttpClient> _proxied = [];
    private bool _disposed;

    public HttpClientTransport()
        : this(CreateHandler(null))
    {
    }

    // For unit tests that replace the network with a test handler (requests without a proxy).
    internal HttpClientTransport(HttpMessageHandler handler)
    {
        if (handler is SocketsHttpHandler sockets)
        {
            UseValidator(sockets);
        }

        _client = CreateClient(handler);
    }

    // The validator is set on every handler unless a test hook set its own callback (a test certificate it trusts).
    private void UseValidator(SocketsHttpHandler handler)
    {
        handler.SslOptions.RemoteCertificateValidationCallback ??= (sender, certificate, chain, errors) =>
            _certificates.Validator.Validate(sender, certificate, chain, errors);
    }

    /// <summary>The validator behind <see cref="CertificateExceptions"/>, made once the list is set (init runs after the constructor).</summary>
    private sealed class ValidatorBox
    {
        private CertificateValidator? _validator;

        public CertificateExceptionList? Exceptions { get; set; }

        public CertificateValidator Validator => LazyInitializer.EnsureInitialized(ref _validator, () => new CertificateValidator(Exceptions));
    }

    // The test hook of tests against local TLS servers: adjusts the direct connections' handler, e.g. to trust a self-signed
    // test certificate or to connect host names to a loopback server.
    internal HttpClientTransport(Action<SocketsHttpHandler> configure)
        : this(Configured(configure))
    {
    }

    private static SocketsHttpHandler Configured(Action<SocketsHttpHandler> configure)
    {
        var handler = CreateHandler(null);
        configure(handler);
        return handler;
    }

    private static System.Net.Http.HttpClient CreateClient(HttpMessageHandler handler) => new(handler)
    {
        // Timeouts are per request (HttpRequest.Timeout), see SendAsync.
        Timeout = System.Threading.Timeout.InfiniteTimeSpan,
        DefaultRequestVersion = HttpVersion.Version20,
        DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
    };

    // Without a proxy the handler connects directly: no system or environment proxy.
    private static SocketsHttpHandler CreateHandler(ProxyRoute? proxy) => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All,
        UseProxy = proxy is not null,
        Proxy = proxy is null ? null : new ProxyRouteWebProxy(proxy),
    };

    /// <summary>
    /// The shared client of the request's proxy: one pooled handler per distinct proxy setting, kept until the transport is
    /// disposed. Its idle connections close after the handler's idle timeout (one minute), so an unused setting holds no socket.
    /// </summary>
    private System.Net.Http.HttpClient ClientFor(ProxyRoute? proxy)
    {
        if (proxy is null)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _client;
        }

        var key = string.Join('\n', proxy.Scheme, proxy.Host, proxy.Port, proxy.User, proxy.Password, string.Join('\n', proxy.Bypass));
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_proxied.TryGetValue(key, out var client))
            {
                var handler = CreateHandler(proxy);
                UseValidator(handler);
                client = CreateClient(handler);
                _proxied.Add(key, client);
            }

            return client;
        }
    }

    /// <inheritdoc/>
    public async Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Url.Scheme is not ("http" or "https"))
        {
            throw new NetException(NetErrorKind.UnsupportedScheme, $"The HTTP transport does not fetch '{request.Url.Scheme}:' URLs.");
        }

        var client = ClientFor(request.Proxy);
        using var message = CreateMessage(request);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(request.Timeout ?? DefaultTimeout);

        HttpResponseMessage? response = null;
        try
        {
            response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            var body = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            return new HttpResponse
            {
                Url = request.Url,
                Status = (int)response.StatusCode,
                StatusText = response.ReasonPhrase ?? string.Empty,
                Headers = MapHeaders(response),
                Protocol = MapProtocol(response.Version),
                CertificateErrorAllowed = request.Url.Scheme == "https" && _certificates.Validator.AllowedByException(request.Url.Host),
                Body = new ResponseBodyStream(body, response),
            };
        }
        catch (Exception exception) when (exception is not NetException)
        {
            response?.Dispose();
            if (exception is OperationCanceledException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (timeout.IsCancellationRequested)
                {
                    throw new NetException(NetErrorKind.Timeout, $"No response from {request.Url.Href} within the timeout.");
                }
            }

            throw MapException(exception, request.Url.Href, _certificates.Validator);
        }
    }

    /// <summary>Disposes the shared clients and closes their connections.</summary>
    public void Dispose()
    {
        _client.Dispose();
        lock (_lock)
        {
            _disposed = true;
            foreach (var client in _proxied.Values)
            {
                client.Dispose();
            }

            _proxied.Clear();
        }
    }

    private HttpRequestMessage CreateMessage(HttpRequest request)
    {
        var message = new HttpRequestMessage(new HttpMethod(request.Method), request.Url.Href);
        if (!request.Body.IsEmpty)
        {
            message.Content = new ReadOnlyMemoryContent(request.Body);
        }

        foreach (var (name, value) in request.Headers.All)
        {
            if (!message.Headers.TryAddWithoutValidation(name, value))
            {
                // Content headers (Content-Type, ...) belong to the content, even when the body is empty.
                message.Content ??= new ReadOnlyMemoryContent(ReadOnlyMemory<byte>.Empty);
                if (!message.Content.Headers.TryAddWithoutValidation(name, value))
                {
                    throw new ArgumentException($"The header '{name}' cannot be sent.", nameof(request));
                }
            }
        }

        if (request.Origin is { } origin)
        {
            message.Headers.TryAddWithoutValidation("Origin", origin);
        }

        if (request.Referrer is { } referrer)
        {
            message.Headers.TryAddWithoutValidation("Referer", referrer);
        }

        if (request.Headers.Get("User-Agent") is null && UserAgent is { } userAgent)
        {
            message.Headers.TryAddWithoutValidation("User-Agent", userAgent);
        }

        if (request.Headers.Get("Accept-Language") is null && AcceptLanguage is { } acceptLanguage)
        {
            message.Headers.TryAddWithoutValidation("Accept-Language", acceptLanguage);
        }

        if (request.Headers.Get("Accept") is null)
        {
            message.Headers.TryAddWithoutValidation("Accept", DefaultAccept(request.Destination));
        }

        return message;
    }

    // The Accept defaults of the Fetch standard per destination.
    private static string DefaultAccept(RequestDestination destination) => destination switch
    {
        RequestDestination.Document => "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8",
        RequestDestination.Style => "text/css,*/*;q=0.1",
        RequestDestination.Image => "image/avif,image/png,image/svg+xml,image/*;q=0.8,*/*;q=0.5",
        _ => "*/*",
    };

    private static HeaderList MapHeaders(HttpResponseMessage response)
    {
        var headers = new HeaderList();
        Add(response.Headers.NonValidated);
        Add(response.Content.Headers.NonValidated);
        return headers;

        void Add(HttpHeadersNonValidated source)
        {
            foreach (var (name, values) in source)
            {
                foreach (var value in values)
                {
                    headers.Add(name, value);
                }
            }
        }
    }

    private static HttpProtocol MapProtocol(Version version) => (version.Major, version.Minor) switch
    {
        (1, 0) => HttpProtocol.Http10,
        (2, _) => HttpProtocol.Http2,
        (3, _) => HttpProtocol.Http3,
        _ => HttpProtocol.Http11,
    };

    internal static NetException MapException(Exception exception, string url, CertificateValidator? certificates = null)
    {
        var kind = exception switch
        {
            HttpRequestException http => FromError(http.HttpRequestError, exception),
            HttpIOException io => FromError(io.HttpRequestError, exception),
            InvalidDataException => NetErrorKind.Protocol,
            _ => FromSocket(exception) ?? NetErrorKind.Other,
        };

        // A refused certificate (#1300) names itself: the reason and the certificate, for the engine's warning page.
        var certificate = kind == NetErrorKind.Tls && certificates is not null && Url.TryParse(url, null, out var parsed)
            ? certificates.TakeRefused(parsed!.Host)
            : null;
        return new NetException(kind, $"{url}: {exception.Message}", new TransportFailure(exception)) { Certificate = certificate };
    }

    private static NetErrorKind FromError(HttpRequestError error, Exception exception) => error switch
    {
        HttpRequestError.NameResolutionError => NetErrorKind.NameResolution,
        HttpRequestError.ConnectionError => FromSocket(exception) ?? NetErrorKind.ConnectionRefused,
        HttpRequestError.SecureConnectionError => NetErrorKind.Tls,
        HttpRequestError.ProxyTunnelError => FromSocket(exception) ?? NetErrorKind.ConnectionRefused,
        HttpRequestError.ResponseEnded => NetErrorKind.ConnectionReset,
        HttpRequestError.HttpProtocolError or HttpRequestError.InvalidResponse
            or HttpRequestError.ConfigurationLimitExceeded or HttpRequestError.VersionNegotiationError
            or HttpRequestError.ExtendedConnectNotSupported => NetErrorKind.Protocol,
        _ => FromSocket(exception) ?? (Find<AuthenticationException>(exception) is not null ? NetErrorKind.Tls : NetErrorKind.Other),
    };

    private static NetErrorKind? FromSocket(Exception exception) => Find<SocketException>(exception)?.SocketErrorCode switch
    {
        SocketError.ConnectionRefused => NetErrorKind.ConnectionRefused,
        SocketError.ConnectionReset or SocketError.ConnectionAborted or SocketError.Shutdown => NetErrorKind.ConnectionReset,
        SocketError.TimedOut => NetErrorKind.Timeout,
        SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain => NetErrorKind.NameResolution,
        null => null,
        _ => NetErrorKind.Other,
    };

    private static T? Find<T>(Exception? exception)
        where T : Exception
    {
        for (; exception is not null; exception = exception.InnerException)
        {
            if (exception is T match)
            {
                return match;
            }
        }

        return null;
    }
}
