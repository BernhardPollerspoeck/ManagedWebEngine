using System.Collections.Concurrent;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace ManagedWebEngine.Net.HttpClient;

/// <summary>
/// The server certificate check of the transports (#1300): the system's chain validation, and for an invalid certificate the
/// engine's exception list (host and SHA-256 fingerprint). It remembers per host the last refused certificate, so the failure
/// that follows can name it, and whether the last accepted one came through the exception list.
/// </summary>
internal sealed class CertificateValidator(CertificateExceptionList? exceptions)
{
    private readonly ConcurrentDictionary<string, CertificateError> _refused = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, bool> _allowedByException = new(StringComparer.OrdinalIgnoreCase);

    public bool Validate(object sender, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
    {
        var host = (sender as SslStream)?.TargetHostName ?? string.Empty;
        if (errors == SslPolicyErrors.None)
        {
            _allowedByException[host] = false;
            return true;
        }

        if (certificate is null)
        {
            return false;
        }

        using var owned = certificate as X509Certificate2 is null ? new X509Certificate2(certificate) : null;
        var full = owned ?? (X509Certificate2)certificate;
        var fingerprint = full.GetCertHashString(HashAlgorithmName.SHA256);
        if (exceptions?.IsAllowed(host, fingerprint) == true)
        {
            _allowedByException[host] = true;
            return true;
        }

        exceptions?.NoteRefused(host, fingerprint);
        _refused[host] = new CertificateError(host, ReasonOf(full, chain, errors), full.Issuer, full.Subject,
            new DateTimeOffset(full.NotBefore.ToUniversalTime(), TimeSpan.Zero), new DateTimeOffset(full.NotAfter.ToUniversalTime(), TimeSpan.Zero),
            fingerprint);
        return false;
    }

    /// <summary>The certificate refused last for <paramref name="host"/>, taken (the next failure looks again).</summary>
    public CertificateError? TakeRefused(string host) => _refused.TryRemove(host, out var error) ? error : null;

    /// <summary>Whether the last certificate accepted for <paramref name="host"/> was invalid and let through by the exception list.</summary>
    public bool AllowedByException(string host) => _allowedByException.TryGetValue(host, out var allowed) && allowed;

    // The order of the reasons: the validity first, then the name, then the chain (an expired self-signed certificate is expired).
    private static CertificateErrorReason ReasonOf(X509Certificate2 certificate, X509Chain? chain, SslPolicyErrors errors)
    {
        var now = DateTime.UtcNow;
        if (certificate.NotAfter.ToUniversalTime() < now)
        {
            return CertificateErrorReason.Expired;
        }

        if (certificate.NotBefore.ToUniversalTime() > now)
        {
            return CertificateErrorReason.NotYetValid;
        }

        if (errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch))
        {
            return CertificateErrorReason.NameMismatch;
        }

        var status = chain?.ChainStatus.Aggregate(X509ChainStatusFlags.NoError, (all, s) => all | s.Status) ?? X509ChainStatusFlags.NoError;
        if (status.HasFlag(X509ChainStatusFlags.UntrustedRoot))
        {
            return CertificateErrorReason.Untrusted;
        }

        if (status.HasFlag(X509ChainStatusFlags.PartialChain))
        {
            return CertificateErrorReason.IncompleteChain;
        }

        return status.HasFlag(X509ChainStatusFlags.NotTimeValid) ? CertificateErrorReason.Expired : CertificateErrorReason.Other;
    }
}
