using System.Security.Cryptography;
using System.Text;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core;

/// <summary>One challenge of a <c>WWW-Authenticate</c> header (RFC 9110, 11.6.1): its scheme and its parameters.</summary>
internal sealed record AuthChallenge(string Scheme, IReadOnlyDictionary<string, string> Parameters)
{
    public string Realm => Parameters.GetValueOrDefault("realm") ?? string.Empty;

    public bool IsBasic => Scheme.Equals("Basic", StringComparison.OrdinalIgnoreCase);

    public bool IsDigest => Scheme.Equals("Digest", StringComparison.OrdinalIgnoreCase);

    /// <summary>The Digest algorithm in upper case: MD5 (also when absent) or SHA-256.</summary>
    public string Algorithm => (Parameters.GetValueOrDefault("algorithm") ?? "MD5").ToUpperInvariant();

    /// <summary>A Digest challenge with <c>stale=true</c>: the nonce expired, the credentials were right.</summary>
    public bool Stale => string.Equals(Parameters.GetValueOrDefault("stale"), "true", StringComparison.OrdinalIgnoreCase);
}

/// <summary>A user name and password for a protection space.</summary>
internal sealed record HttpCredential(string UserName, string Password);

/// <summary>
/// HTTP authentication of the engine (#1299): Basic (RFC 7617, UTF-8) and Digest (RFC 7616, MD5 and SHA-256, qop auth). The
/// engine answers the challenges itself; the transport's own credential handling is never used.
/// </summary>
internal static class HttpAuthentication
{
    /// <summary>The challenges of a <c>WWW-Authenticate</c> value (several headers are joined with commas).</summary>
    public static IReadOnlyList<AuthChallenge> ParseChallenges(string header)
    {
        var challenges = new List<AuthChallenge>();
        Dictionary<string, string>? current = null;
        var i = 0;
        while (true)
        {
            while (i < header.Length && (header[i] is ',' || char.IsWhiteSpace(header[i])))
            {
                i++;
            }

            if (i >= header.Length)
            {
                return challenges;
            }

            var start = i;
            while (i < header.Length && header[i] is not (',' or '=') && !char.IsWhiteSpace(header[i]))
            {
                i++;
            }

            var token = header[start..i];
            var afterToken = i;
            while (i < header.Length && char.IsWhiteSpace(header[i]))
            {
                i++;
            }

            if (token.Length == 0)
            {
                // A stray '=' (the padding of a token68): skip it.
                i++;
                continue;
            }

            if (current is not null && i < header.Length && header[i] == '=')
            {
                i++;
                while (i < header.Length && char.IsWhiteSpace(header[i]))
                {
                    i++;
                }

                current[token] = ReadValue(header, ref i);
                continue;
            }

            current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            challenges.Add(new AuthChallenge(token, current));
            i = afterToken;
        }
    }

    private static string ReadValue(string header, ref int i)
    {
        if (i < header.Length && header[i] == '"')
        {
            var value = new StringBuilder();
            for (i++; i < header.Length && header[i] != '"'; i++)
            {
                if (header[i] == '\\' && i + 1 < header.Length)
                {
                    i++;
                }

                value.Append(header[i]);
            }

            i++;
            return value.ToString();
        }

        var start = i;
        while (i < header.Length && header[i] != ',' && !char.IsWhiteSpace(header[i]))
        {
            i++;
        }

        return header[start..i];
    }

    /// <summary>The strongest challenge the engine answers: Digest SHA-256, Digest MD5, then Basic; null if none.</summary>
    public static AuthChallenge? Choose(IReadOnlyList<AuthChallenge> challenges) =>
        challenges.FirstOrDefault(c => c.IsDigest && c.Algorithm == "SHA-256" && SupportsQop(c))
        ?? challenges.FirstOrDefault(c => c.IsDigest && c.Algorithm == "MD5" && SupportsQop(c))
        ?? challenges.FirstOrDefault(c => c.IsBasic);

    // RFC 7616: qop auth (auth-int needs the body, which the engine does not hash), or no qop at all (RFC 2069 servers).
    private static bool SupportsQop(AuthChallenge challenge) =>
        challenge.Parameters.GetValueOrDefault("qop") is not { } qop
        || qop.Split(',').Any(option => option.Trim().Equals("auth", StringComparison.OrdinalIgnoreCase));

    /// <summary>The Authorization value for Basic: base64 of "user:password" in UTF-8 (RFC 7617, charset UTF-8).</summary>
    public static string Basic(HttpCredential credential) =>
        "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(credential.UserName + ":" + credential.Password));

    /// <summary>
    /// The Authorization value for a Digest challenge (RFC 7616, 3.4): <paramref name="uri"/> is the request target (path and
    /// query), <paramref name="nonceCount"/> counts the requests with this nonce, <paramref name="clientNonce"/> is fresh.
    /// </summary>
    public static string Digest(HttpCredential credential, AuthChallenge challenge, string method, string uri, int nonceCount,
        string clientNonce)
    {
        var realm = challenge.Realm;
        var nonce = challenge.Parameters.GetValueOrDefault("nonce") ?? string.Empty;
        var algorithm = challenge.Algorithm;
        var withQop = challenge.Parameters.ContainsKey("qop");
        var nc = nonceCount.ToString("x8", System.Globalization.CultureInfo.InvariantCulture);
        var ha1 = Hash(algorithm, $"{credential.UserName}:{realm}:{credential.Password}");
        var ha2 = Hash(algorithm, $"{method}:{uri}");
        var response = withQop
            ? Hash(algorithm, $"{ha1}:{nonce}:{nc}:{clientNonce}:auth:{ha2}")
            : Hash(algorithm, $"{ha1}:{nonce}:{ha2}");
        var header = new StringBuilder("Digest ");
        header.Append($"username=\"{Quote(credential.UserName)}\", realm=\"{Quote(realm)}\", uri=\"{Quote(uri)}\", ");
        header.Append($"algorithm={algorithm}, nonce=\"{Quote(nonce)}\", ");
        if (withQop)
        {
            header.Append($"nc={nc}, cnonce=\"{clientNonce}\", qop=auth, ");
        }

        header.Append($"response=\"{response}\"");
        if (challenge.Parameters.GetValueOrDefault("opaque") is { } opaque)
        {
            header.Append($", opaque=\"{Quote(opaque)}\"");
        }

        return header.ToString();
    }

    /// <summary>The hash of RFC 7616 (3.4.1): lower-case hex of MD5 or SHA-256 over the UTF-8 bytes.</summary>
    public static string Hash(string algorithm, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        return Convert.ToHexStringLower(algorithm == "SHA-256" ? SHA256.HashData(bytes) : MD5.HashData(bytes));
    }

    private static string Quote(string value) => value.Replace("\\", "\\\\").Replace("\"", "\\\"");

    /// <summary>The request target of a URL for Digest's uri parameter: its path and query.</summary>
    public static string RequestTarget(Url url) => url.Query.Length == 0 ? url.Path : url.Path + "?" + url.Query;

    /// <summary>The user name and password of a URL (<c>https://user:pass@host/</c>), percent-decoded; null if it has none.</summary>
    public static HttpCredential? FromUrl(Url url)
    {
        if (url.UserInfo.Length == 0)
        {
            return null;
        }

        var colon = url.UserInfo.IndexOf(':');
        var user = colon < 0 ? url.UserInfo : url.UserInfo[..colon];
        var password = colon < 0 ? string.Empty : url.UserInfo[(colon + 1)..];
        return new HttpCredential(Uri.UnescapeDataString(user), Uri.UnescapeDataString(password));
    }

    /// <summary>A fresh client nonce for Digest.</summary>
    public static string ClientNonce() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
}

/// <summary>
/// The credentials the engine knows (#1299), per protection space (origin and realm), in memory for the engine's lifetime and
/// never on disk. Basic credentials go pre-emptively with later requests at or below the path they worked for (RFC 7617,
/// 2.2); Digest counts the requests per nonce. Shared by every page of the engine.
/// </summary>
internal sealed class HttpAuthStore
{
    private const int MaxNonces = 1000;

    private readonly object _lock = new();
    private readonly Dictionary<(string Origin, string Realm), HttpCredential> _credentials = [];
    private readonly List<(string Origin, string Directory, AuthChallenge Challenge)> _basicSpaces = [];
    private readonly Dictionary<string, int> _nonceCounts = new(StringComparer.Ordinal);

    /// <summary>The known credentials of the protection space; null if none.</summary>
    public HttpCredential? Find(Origin origin, string realm)
    {
        lock (_lock)
        {
            return _credentials.GetValueOrDefault((origin.Serialize(), realm));
        }
    }

    /// <summary>The credentials worked for <paramref name="url"/> (a response other than 401): they are kept.</summary>
    public void Remember(Url url, AuthChallenge challenge, HttpCredential credential)
    {
        var origin = url.Origin.Serialize();
        lock (_lock)
        {
            _credentials[(origin, challenge.Realm)] = credential;
            if (challenge.IsBasic)
            {
                var directory = url.Path[..(url.Path.LastIndexOf('/') + 1)];
                _basicSpaces.RemoveAll(space => space.Origin == origin && space.Directory == directory);
                _basicSpaces.Add((origin, directory, challenge));
            }
        }
    }

    /// <summary>The Basic credentials to send pre-emptively with a request to <paramref name="url"/>; null if none.</summary>
    public (AuthChallenge Challenge, HttpCredential Credential)? Preemptive(Url url)
    {
        var origin = url.Origin.Serialize();
        lock (_lock)
        {
            for (var i = _basicSpaces.Count - 1; i >= 0; i--)
            {
                var (spaceOrigin, directory, challenge) = _basicSpaces[i];
                if (spaceOrigin == origin && url.Path.StartsWith(directory, StringComparison.Ordinal)
                    && _credentials.TryGetValue((origin, challenge.Realm), out var credential))
                {
                    return (challenge, credential);
                }
            }

            return null;
        }
    }

    /// <summary>The next nonce count of a Digest nonce: 1 for its first request.</summary>
    public int NextNonceCount(string nonce)
    {
        lock (_lock)
        {
            if (_nonceCounts.Count >= MaxNonces && !_nonceCounts.ContainsKey(nonce))
            {
                _nonceCounts.Clear();
            }

            return _nonceCounts[nonce] = _nonceCounts.GetValueOrDefault(nonce) + 1;
        }
    }
}
