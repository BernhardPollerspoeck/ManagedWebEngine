namespace ManagedWebEngine.Primitives;

/// <summary>
/// An absolute URL. The M1 implementation wraps <see cref="System.Uri"/> internally (design Q6, option a);
/// the type is the engine's own, so the parser can be replaced without touching any contract.
/// </summary>
public sealed class Url : IEquatable<Url>
{
    private readonly Uri _uri;

    private Url(Uri uri)
    {
        _uri = uri;
        Href = uri.AbsoluteUri;
        Scheme = uri.Scheme.ToLowerInvariant();
        Host = uri.Host;
        Port = uri.IsDefaultPort || uri.Port < 0 ? null : uri.Port;
        Path = uri.AbsolutePath;
        Query = uri.Query.StartsWith('?') ? uri.Query[1..] : uri.Query;
        Fragment = uri.Fragment.StartsWith('#') ? uri.Fragment[1..] : uri.Fragment;
    }

    /// <summary>Parses <paramref name="input"/>, relative to <paramref name="baseUrl"/> if given.</summary>
    public static bool TryParse(string input, Url? baseUrl, out Url? url)
    {
        ArgumentNullException.ThrowIfNull(input);
        url = null;
        var trimmed = input.Trim(TrimChars);
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var absolute) && !IsImplicitFilePath(trimmed, absolute))
        {
            url = new Url(absolute);
            return true;
        }

        if (baseUrl is not null && Uri.TryCreate(baseUrl._uri, trimmed, out var relative) && relative.IsAbsoluteUri)
        {
            url = new Url(relative);
            return true;
        }

        return false;
    }

    /// <summary>The serialized absolute URL.</summary>
    public string Href { get; }

    /// <summary>The scheme in lower case, e.g. "https", "http", "file", "data", "about".</summary>
    public string Scheme { get; }

    /// <summary>The host, empty if the URL has none.</summary>
    public string Host { get; }

    /// <summary>The port, null if none is given or it is the scheme's default port.</summary>
    public int? Port { get; }

    /// <summary>The path.</summary>
    public string Path { get; }

    /// <summary>The query without the leading "?", empty if none.</summary>
    public string Query { get; }

    /// <summary>The fragment without the leading "#", empty if none.</summary>
    public string Fragment { get; }

    /// <summary>
    /// The origin of the URL (URL standard, "origin"): a tuple of scheme, host and port for http, https, ws and wss, else a
    /// new opaque origin on every call (data:, file: as in Chrome, about:, javascript:, ...), which is same origin only with
    /// itself. A document keeps the origin it was given; about:blank and about:srcdoc documents inherit theirs.
    /// </summary>
    public Origin Origin => Scheme is "http" or "https" or "ws" or "wss" && Host.Length > 0
        ? Origin.Tuple(Scheme, Host, Port)
        : Origin.CreateOpaque();

    /// <inheritdoc/>
    public bool Equals(Url? other) => other is not null && string.Equals(Href, other.Href, StringComparison.Ordinal);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is Url other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Href);

    /// <summary>Returns <see cref="Href"/>.</summary>
    public override string ToString() => Href;

    /// <summary>The user name and password before the host ("user:pass"), still percent-encoded; empty if none.</summary>
    public string UserInfo => _uri.UserInfo;

    /// <summary>The URL without its user name and password (#1299: browsers never send them in the request line).</summary>
    public Url WithoutUserInfo() => UserInfo.Length == 0 ? this : new Url(new UriBuilder(_uri) { UserName = string.Empty, Password = string.Empty }.Uri);

    // C0 controls and space, which the URL standard strips from both ends.
    private static readonly char[] TrimChars = Enumerable.Range(0, 0x21).Select(i => (char)i).ToArray();

    // System.Uri accepts "/path" or "C:\path" as absolute file paths; a URL parser does not.
    private static bool IsImplicitFilePath(string input, Uri uri) =>
        uri.IsFile && !input.StartsWith("file:", StringComparison.OrdinalIgnoreCase);
}
