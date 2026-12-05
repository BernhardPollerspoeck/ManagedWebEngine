using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Net;

/// <summary>A user name and password of HTTP authentication (#1299).</summary>
public sealed record HttpCredential(string UserName, string Password);

/// <summary>
/// The HTTP credentials the engine knows (#1299), per protection space (the origin of a URL and the server's realm), in
/// memory for the engine's lifetime and never on disk. Shared by every page of the engine; out of process the network
/// process keeps them for all its renderers. Safe to use from several threads.
/// </summary>
public interface IHttpCredentialStore
{
    /// <summary>The credentials the server accepted for the protection space of <paramref name="url"/>'s origin and <paramref name="realm"/>; null if none.</summary>
    HttpCredential? Find(Url url, string realm);

    /// <summary>
    /// The server accepted <paramref name="credential"/> for <paramref name="url"/>: they are kept for its protection space;
    /// for Basic (<paramref name="basic"/>) they go pre-emptively with later requests at or below the URL's directory (RFC 7617, 2.2).
    /// </summary>
    void Remember(Url url, string realm, bool basic, HttpCredential credential);

    /// <summary>The realm and Basic credentials to send pre-emptively with a request to <paramref name="url"/>; null if none.</summary>
    (string Realm, HttpCredential Credential)? Preemptive(Url url);

    /// <summary>The next nonce count of a Digest server nonce: 1 for its first request (RFC 7616, nc).</summary>
    int NextNonceCount(string nonce);
}

/// <summary>The engine's known HTTP credentials in memory (<see cref="IHttpCredentialStore"/>).</summary>
public sealed class MemoryHttpCredentialStore : IHttpCredentialStore
{
    private const int MaxNonces = 1000;

    private readonly object _lock = new();
    private readonly Dictionary<(string Origin, string Realm), HttpCredential> _credentials = [];
    private readonly List<(string Origin, string Directory, string Realm)> _basicSpaces = [];
    private readonly Dictionary<string, int> _nonceCounts = new(StringComparer.Ordinal);

    public HttpCredential? Find(Url url, string realm)
    {
        lock (_lock)
        {
            return _credentials.GetValueOrDefault((url.Origin.Serialize(), realm));
        }
    }

    public void Remember(Url url, string realm, bool basic, HttpCredential credential)
    {
        var origin = url.Origin.Serialize();
        lock (_lock)
        {
            _credentials[(origin, realm)] = credential;
            if (basic)
            {
                var directory = url.Path[..(url.Path.LastIndexOf('/') + 1)];
                _basicSpaces.RemoveAll(space => space.Origin == origin && space.Directory == directory);
                _basicSpaces.Add((origin, directory, realm));
            }
        }
    }

    public (string Realm, HttpCredential Credential)? Preemptive(Url url)
    {
        var origin = url.Origin.Serialize();
        lock (_lock)
        {
            for (var i = _basicSpaces.Count - 1; i >= 0; i--)
            {
                var (spaceOrigin, directory, realm) = _basicSpaces[i];
                if (spaceOrigin == origin && url.Path.StartsWith(directory, StringComparison.Ordinal)
                    && _credentials.TryGetValue((origin, realm), out var credential))
                {
                    return (realm, credential);
                }
            }

            return null;
        }
    }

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
