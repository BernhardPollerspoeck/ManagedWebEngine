namespace ManagedWebEngine.UrlCheck;

/// <summary>
/// Checks a URL before the engine loads a document from it (a top-level navigation or an iframe's), for example against
/// Google Safe Browsing. The engine ships only this contract: the host fills it in (keys and terms of use are its business)
/// or leaves it empty. Implementations must be thread-safe: the engine may check several URLs at once.
/// </summary>
public interface IUrlCheck
{
    /// <summary>
    /// The verdict on <paramref name="url"/>, an absolute http or https URL as the engine is about to request it. An
    /// implementation that cannot tell (no network, an unknown URL, a quota hit) answers <see cref="UrlVerdict.Unknown"/>;
    /// when <paramref name="cancellationToken"/> is cancelled it stops and throws <see cref="OperationCanceledException"/>.
    /// The engine waits at most two seconds and then loads the document anyway (fail open), as it does for Unknown and for
    /// an exception.
    /// </summary>
    ValueTask<UrlVerdict> CheckAsync(string url, CancellationToken cancellationToken);
}

/// <summary>The verdict of an <see cref="IUrlCheck"/> on one URL.</summary>
public enum UrlVerdict : byte
{
    /// <summary>The URL is known to be harmless (or on no list): the engine loads it.</summary>
    Safe,

    /// <summary>The URL serves malware: the engine shows its warning page instead of the document.</summary>
    Malware,

    /// <summary>The URL is a phishing (social engineering) page: the engine shows its warning page instead of the document.</summary>
    Phishing,

    /// <summary>The URL serves unwanted software: the engine shows its warning page instead of the document.</summary>
    UnwantedSoftware,

    /// <summary>The check cannot tell: the engine loads the URL (fail open).</summary>
    Unknown,
}
