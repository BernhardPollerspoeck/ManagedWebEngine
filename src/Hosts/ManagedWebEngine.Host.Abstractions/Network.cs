namespace ManagedWebEngine.Host;

// The network messages (F12 Network tab, CDP Network domain): every request the page's resource loader makes, sent only while
// the host has asked for them with SetNetworkEnabled. A request id is unique in the page; a load that follows redirects is one
// request (its response is that of the last hop).

// Host to engine

/// <summary>
/// Starts (true) or stops (false) the network events of the page: <see cref="NetworkRequestStarted"/>,
/// <see cref="NetworkResponseReceived"/>, <see cref="NetworkRequestFinished"/> and <see cref="NetworkRequestFailed"/>. While they
/// are on the engine keeps the response bodies for <see cref="GetResponseBody"/>; stopping drops them.
/// </summary>
public sealed record SetNetworkEnabled(PageId Page, bool Enabled) : HostMessage(Page);

/// <summary>Asks for the body of a finished request; the answer is <see cref="ResponseBody"/> with the same RequestId.</summary>
public sealed record GetResponseBody(PageId Page, long RequestId, long NetworkRequestId) : HostMessage(Page);

// Engine to host

/// <summary>
/// The page starts a request: its id, method, URL, the kind of resource and the initiator (the URL of the document that asked
/// for it, empty for a navigation). TimestampMs: milliseconds since the Unix epoch.
/// </summary>
public sealed record NetworkRequestStarted(PageId Page, long NetworkRequestId, string Method, string Url, NetworkResourceType Type,
    string Initiator, long TimestampMs) : EngineMessage(Page);

/// <summary>
/// The response of a request: the URL after redirects, the status (200 for file: and data:), its status text, the MIME type
/// (null if unknown) and the response headers in the order they came (empty for the schemes other than http and https).
/// </summary>
public sealed record NetworkResponseReceived(PageId Page, long NetworkRequestId, string Url, int Status, string StatusText,
    string? MimeType, NetworkHeader[] Headers) : EngineMessage(Page)
{
    public bool Equals(NetworkResponseReceived? other) =>
        other is not null && base.Equals(other) && NetworkRequestId == other.NetworkRequestId && Url == other.Url
        && Status == other.Status && StatusText == other.StatusText && MimeType == other.MimeType
        && Headers.AsSpan().SequenceEqual(other.Headers);

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), NetworkRequestId, Url, Status, Headers.Length);
}

/// <summary>A header of a request or response.</summary>
public readonly record struct NetworkHeader(string Name, string Value);

/// <summary>
/// The request is done: Size is the length of the response body in bytes; WaitMs the time from the start to the response
/// headers (of the last hop), DurationMs the time from the start until the body was read.
/// </summary>
public sealed record NetworkRequestFinished(PageId Page, long NetworkRequestId, long Size, float WaitMs, float DurationMs)
    : EngineMessage(Page);

/// <summary>The request failed (no response, or cancelled): the error as text and the time from the start.</summary>
public sealed record NetworkRequestFailed(PageId Page, long NetworkRequestId, string Error, bool Cancelled, float DurationMs)
    : EngineMessage(Page);

/// <summary>
/// The answer to <see cref="GetResponseBody"/>: the body and its MIME type. Found is false (and Body empty) if the request is
/// unknown, not finished, or the events were off when it ran.
/// </summary>
public sealed record ResponseBody(PageId Page, long RequestId, long NetworkRequestId, bool Found, string? MimeType, byte[] Body)
    : EngineMessage(Page)
{
    public bool Equals(ResponseBody? other) =>
        other is not null && base.Equals(other) && RequestId == other.RequestId && NetworkRequestId == other.NetworkRequestId
        && Found == other.Found && MimeType == other.MimeType && Body.AsSpan().SequenceEqual(other.Body);

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), RequestId, NetworkRequestId, Found, Body.Length);
}

/// <summary>The kind of resource of a request, as the Network tab filters them.</summary>
public enum NetworkResourceType : byte { Document, Stylesheet, Script, Image, Font, Fetch, Other }
