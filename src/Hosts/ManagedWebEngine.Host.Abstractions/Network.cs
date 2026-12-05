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

/// <summary>
/// Starts (true) or stops (false) the interception of the page's http and https requests (CDP Fetch domain): while on, every
/// such request of the page (navigations, subresources, fetch and XMLHttpRequest, workers) waits before it goes out, the engine
/// sends <see cref="RequestPaused"/> and the request goes on with the host's <see cref="ResolvePausedRequest"/>. Stopping lets
/// the waiting requests continue unchanged. While off a request pays nothing for it.
/// </summary>
public sealed record SetRequestInterception(PageId Page, bool Enabled) : HostMessage(Page);

/// <summary>
/// Headers the engine adds to every http and https request of the page (CDP Network.setExtraHTTPHeaders); an empty list removes
/// them. A User-Agent among them is ignored: the identity stays the engine's (#1274).
/// </summary>
public sealed record SetExtraRequestHeaders(PageId Page, NetworkHeader[] Headers) : HostMessage(Page)
{
    public bool Equals(SetExtraRequestHeaders? other) =>
        other is not null && base.Equals(other) && Headers.AsSpan().SequenceEqual(other.Headers);

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), Headers.Length);
}

/// <summary>While Disabled the page's requests bypass the HTTP cache: nothing is read from it or stored in it (CDP Network.setCacheDisabled).</summary>
public sealed record SetCacheDisabled(PageId Page, bool Disabled) : HostMessage(Page);

/// <summary>
/// The host's answer to <see cref="RequestPaused"/> with the same InterceptId. <see cref="PausedRequestAction.Continue"/> sends
/// the request, with the URL, method, headers (all of the page's own, replacing them) and body that are not null changed;
/// <see cref="PausedRequestAction.Fulfill"/> answers it without the network with Status, ResponseHeaders and Body;
/// <see cref="PausedRequestAction.Fail"/> fails it with Error as the network error. An unknown InterceptId is ignored.
/// </summary>
public sealed record ResolvePausedRequest(PageId Page, long InterceptId, PausedRequestAction Action, string? Url = null,
    string? Method = null, NetworkHeader[]? Headers = null, byte[]? PostData = null, int Status = 0, string? StatusText = null,
    NetworkHeader[]? ResponseHeaders = null, byte[]? Body = null, string? Error = null) : HostMessage(Page)
{
    public bool Equals(ResolvePausedRequest? other) =>
        other is not null && base.Equals(other) && InterceptId == other.InterceptId && Action == other.Action && Url == other.Url
        && Method == other.Method && Same(Headers, other.Headers) && Same(PostData, other.PostData) && Status == other.Status
        && StatusText == other.StatusText && Same(ResponseHeaders, other.ResponseHeaders) && Same(Body, other.Body) && Error == other.Error;

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), InterceptId, Action, Url, Method, Status, Error);

    private static bool Same<T>(T[]? one, T[]? other) => one is null ? other is null : other is not null && one.AsSpan().SequenceEqual(other);
}

/// <summary>What the host does with a paused request.</summary>
public enum PausedRequestAction : byte { Continue, Fulfill, Fail }

// Engine to host

/// <summary>
/// The page starts a request: its id, method, URL, the kind of resource and the initiator (the URL of the document that asked
/// for it, empty for a navigation). TimestampMs: milliseconds since the Unix epoch. Headers are the request's own headers (a
/// script's or form's, without those the engine adds per hop) and PostData its body (empty without one).
/// </summary>
public sealed record NetworkRequestStarted(PageId Page, long NetworkRequestId, string Method, string Url, NetworkResourceType Type,
    string Initiator, long TimestampMs, NetworkHeader[]? Headers = null, byte[]? PostData = null) : EngineMessage(Page)
{
    public bool Equals(NetworkRequestStarted? other) =>
        other is not null && base.Equals(other) && NetworkRequestId == other.NetworkRequestId && Method == other.Method && Url == other.Url
        && Type == other.Type && Initiator == other.Initiator && TimestampMs == other.TimestampMs
        && (Headers ?? []).AsSpan().SequenceEqual(other.Headers ?? []) && (PostData ?? []).AsSpan().SequenceEqual(other.PostData ?? []);

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), NetworkRequestId, Method, Url, Type, TimestampMs);
}

/// <summary>
/// A request waits for the host while the interception is on (<see cref="SetRequestInterception"/>): its InterceptId (the
/// answer <see cref="ResolvePausedRequest"/> carries it), the id of its network events (0 while they are off), method, URL,
/// kind of resource, its own headers and body. Sent once per request, before it goes out (a redirect's hops are not paused).
/// </summary>
public sealed record RequestPaused(PageId Page, long InterceptId, long NetworkRequestId, string Method, string Url,
    NetworkResourceType Type, NetworkHeader[] Headers, byte[] PostData) : EngineMessage(Page)
{
    public bool Equals(RequestPaused? other) =>
        other is not null && base.Equals(other) && InterceptId == other.InterceptId && NetworkRequestId == other.NetworkRequestId
        && Method == other.Method && Url == other.Url && Type == other.Type && Headers.AsSpan().SequenceEqual(other.Headers)
        && PostData.AsSpan().SequenceEqual(other.PostData);

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), InterceptId, NetworkRequestId, Url);
}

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
