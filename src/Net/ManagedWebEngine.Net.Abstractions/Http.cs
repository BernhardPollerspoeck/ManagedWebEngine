using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Net;

/// <summary>Sends HTTP requests. Does not follow redirects, does not store cookies, does decode Content-Encoding.</summary>
public interface IHttpTransport
{
    /// <summary>Sends one request. Any HTTP status is a normal response; transport failures throw <see cref="NetException"/>.</summary>
    Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken);
}

public sealed record HttpRequest(Url Url, string Method, HeaderList Headers)
{
    /// <summary>Empty for GET.</summary>
    public ReadOnlyMemory<byte> Body { get; init; }

    public TimeSpan? Timeout { get; init; }

    /// <summary>Document, style, image, font (for Accept defaults, priorities later).</summary>
    public RequestDestination Destination { get; init; }

    /// <summary>The proxy the request goes through; null connects directly.</summary>
    public ProxyRoute? Proxy { get; init; }

    /// <summary>The request's mode (Fetch): the CORS policy for it lives in the engine; the transport only carries it.</summary>
    public RequestMode Mode { get; init; }

    /// <summary>The request's credentials mode (Fetch): the engine decides by it which cookies go along; the transport only carries it.</summary>
    public RequestCredentials Credentials { get; init; }

    /// <summary>The serialized origin of the request ("null" for an opaque one); the transport sends it as the Origin header, null sends none.</summary>
    public string? Origin { get; init; }

    /// <summary>The referrer as the referrer policy left it; the transport sends it as the Referer header, null sends none.</summary>
    public string? Referrer { get; init; }

    /// <summary>
    /// The site of the top-level document the request is made for (<see cref="PublicSuffixes.Site"/>): with
    /// <see cref="FrameSite"/> the HTTP cache's partition (#1431), so a response cached for one site is never served to another.
    /// Null: no partition (the transport ignores both).
    /// </summary>
    public string? TopLevelSite { get; init; }

    /// <summary>The site of the frame (document) that makes the request; the second half of the HTTP cache's partition.</summary>
    public string? FrameSite { get; init; }
}

public enum RequestDestination : byte { Document, Style, Image, Font, Other }

/// <summary>The modes of a request (Fetch): no-cors (the default of elements without crossorigin), cors, same-origin, navigate.</summary>
public enum RequestMode : byte { NoCors, Cors, SameOrigin, Navigate }

/// <summary>The credentials modes of a request (Fetch): include (the default of elements), same-origin, omit.</summary>
public enum RequestCredentials : byte { Include, SameOrigin, Omit }

/// <summary>
/// A proxy for requests. User and Password (both or neither) authenticate at the proxy. Bypass holds host patterns that
/// connect directly: "example.com" matches the host and its subdomains, "*" is a wildcard ("*.internal", "10.*").
/// Loopback hosts (localhost, 127.0.0.0/8, ::1) always connect directly.
/// </summary>
public sealed record ProxyRoute(ProxyProtocol Scheme, string Host, int Port)
{
    public string? User { get; init; }

    public string? Password { get; init; }

    public IReadOnlyList<string> Bypass { get; init; } = [];

    // ToString masks the password, so a logged request never shows it.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append($"Scheme = {Scheme}, Host = {Host}, Port = {Port}, User = {User}, Password = {(Password is null ? "" : "***")}, ")
            .Append($"Bypass = [{string.Join(", ", Bypass)}]");
        return true;
    }
}

/// <summary>Http and Https: an HTTP proxy reached over plain TCP or over TLS; Socks5: a SOCKS5 proxy.</summary>
public enum ProxyProtocol : byte { Http, Https, Socks5 }

public sealed class HttpResponse : IAsyncDisposable
{
    /// <summary>The URL that was requested.</summary>
    public required Url Url { get; init; }

    public required int Status { get; init; }

    public required string StatusText { get; init; }

    public required HeaderList Headers { get; init; }

    public required HttpProtocol Protocol { get; init; }

    /// <summary>Decoded body, read once; disposing the response releases the connection.</summary>
    public required Stream Body { get; init; }

    /// <summary>
    /// True when the response came over a TLS connection whose invalid certificate the engine's certificate exceptions let
    /// through (#1300): the page is not secure.
    /// </summary>
    public bool CertificateErrorAllowed { get; init; }

    public ValueTask DisposeAsync() => Body.DisposeAsync();
}

public enum HttpProtocol : byte { Http10, Http11, Http2, Http3 }

/// <summary>HTTP headers: ordered, case-insensitive names, duplicates kept.</summary>
public sealed class HeaderList
{
    private readonly List<KeyValuePair<string, string>> _all = [];

    public void Add(string name, string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(value);
        _all.Add(new KeyValuePair<string, string>(name, value));
    }

    /// <summary>All values of the header combined with ", " as in Fetch; null if absent.</summary>
    public string? Get(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        string? combined = null;
        foreach (var (key, value) in _all)
        {
            if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
            {
                combined = combined is null ? value : combined + ", " + value;
            }
        }

        return combined;
    }

    public IReadOnlyList<KeyValuePair<string, string>> All => _all;
}

/// <summary>A transport failure, never a third-party exception leaking through.</summary>
public sealed class NetException : Exception
{
    public NetException(NetErrorKind kind, string message, Exception? inner = null) : base(message, inner) => Kind = kind;

    public NetErrorKind Kind { get; }

    /// <summary>The refused server certificate of a <see cref="NetErrorKind.Tls"/> failure, when the transport knows it (#1300).</summary>
    public CertificateError? Certificate { get; init; }
}

public enum NetErrorKind : byte { NameResolution, ConnectionRefused, ConnectionReset, Timeout, Tls, Protocol, UnsupportedScheme, Other }
