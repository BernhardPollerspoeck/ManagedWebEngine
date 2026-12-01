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
}

public enum RequestDestination : byte { Document, Style, Image, Font, Other }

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
}

public enum NetErrorKind : byte { NameResolution, ConnectionRefused, ConnectionReset, Timeout, Tls, Protocol, UnsupportedScheme, Other }
