using System.Collections.Concurrent;

namespace ManagedWebEngine.Net;

/// <summary>
/// Why the server certificate of a TLS connection was refused (#1300): expired, not yet valid, issued for another host name,
/// issued by a root the system does not trust (or self-signed), a chain without its intermediate certificates, or another
/// error of the system's chain validation.
/// </summary>
public enum CertificateErrorReason : byte { Expired, NotYetValid, NameMismatch, Untrusted, IncompleteChain, Other }

/// <summary>
/// A refused server certificate (#1300): the host name the connection was made to, the reason, and the certificate's issuer,
/// subject, validity and SHA-256 fingerprint (upper-case hex, no separators). <see cref="NetException.Certificate"/> carries it.
/// </summary>
public sealed record CertificateError(string Host, CertificateErrorReason Reason, string Issuer, string Subject,
    DateTimeOffset NotBefore, DateTimeOffset NotAfter, string Sha256Fingerprint);

/// <summary>
/// Adds a certificate exception (#1300): the transports then accept exactly the certificate with this SHA-256 fingerprint for
/// this host, although it is invalid, until the engine ends. Out of process the call travels to the network process.
/// </summary>
public interface ICertificateExceptions
{
    Task AllowAsync(string host, string sha256Fingerprint, CancellationToken cancellationToken);
}

/// <summary>
/// The engine's certificate exceptions in memory (#1300): pairs of host name (case-insensitive) and SHA-256 fingerprint. The
/// HTTP and WebSocket transports of one engine share one list; a host may fill it before the engine starts.
/// </summary>
public sealed class CertificateExceptionList : ICertificateExceptions
{
    private readonly ConcurrentDictionary<(string Host, string Fingerprint), byte> _allowed = new();
    private readonly ConcurrentDictionary<(string Host, string Fingerprint), byte> _refused = new();

    public void Allow(string host, string sha256Fingerprint)
    {
        ArgumentException.ThrowIfNullOrEmpty(host);
        ArgumentException.ThrowIfNullOrEmpty(sha256Fingerprint);
        _allowed[Key(host, sha256Fingerprint)] = 0;
    }

    public bool IsAllowed(string host, string sha256Fingerprint) => _allowed.ContainsKey(Key(host, sha256Fingerprint));

    /// <summary>The transports note every certificate they refused for a host, so an exception can be limited to those.</summary>
    public void NoteRefused(string host, string sha256Fingerprint) => _refused[Key(host, sha256Fingerprint)] = 0;

    /// <summary>
    /// True when a transport of this list refused exactly this certificate for this host: the network process takes an exception
    /// only for such a pair, so nobody can get a certificate accepted that no connection of the engine ever met.
    /// </summary>
    public bool WasRefused(string host, string sha256Fingerprint) => _refused.ContainsKey(Key(host, sha256Fingerprint));

    public Task AllowAsync(string host, string sha256Fingerprint, CancellationToken cancellationToken)
    {
        Allow(host, sha256Fingerprint);
        return Task.CompletedTask;
    }

    private static (string, string) Key(string host, string fingerprint) =>
        (host.TrimEnd('.').ToLowerInvariant(), fingerprint.Replace(":", string.Empty, StringComparison.Ordinal).ToUpperInvariant());
}
