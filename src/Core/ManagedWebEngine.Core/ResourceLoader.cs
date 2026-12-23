using System.Text;
using ManagedWebEngine.Host;
using ManagedWebEngine.Net;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Security;

namespace ManagedWebEngine.Core;

/// <summary>A loaded resource: the URL after redirects, the HTTP status (200 for file: and data:), its MIME type and charset, the bytes.</summary>
internal sealed record LoadedResource(Url Url, int Status, string? MimeType, string? Charset, byte[] Body)
{
    /// <summary>The method of the last request: "GET" unless a POST (or a 307/308 after it) brought the response.</summary>
    public string Method { get; init; } = "GET";

    /// <summary>The headers of the final http response (empty for the other schemes).</summary>
    public HeaderList Headers { get; init; } = new();

    /// <summary>The status text of the final http response ("" for the other schemes).</summary>
    public string StatusText { get; init; } = string.Empty;

    /// <summary>
    /// The response tainting of a request with a <see cref="RequestPolicy"/> (Fetch): basic while it stayed at its origin,
    /// cors once a cors request left it (the CORS check passed), opaque once a no-cors request left it. An element may still
    /// render an opaque response; a script must not read it.
    /// </summary>
    public ResponseTainting Tainting { get; init; }

    /// <summary>The final response came over a connection whose invalid certificate the certificate exceptions let through (#1300).</summary>
    public bool CertificateErrorAllowed { get; init; }
}

/// <summary>The response tainting of Fetch.</summary>
internal enum ResponseTainting : byte { Basic, Cors, Opaque }

/// <summary>
/// The security side of a request (Fetch): the origin of the document that makes it, its mode and credentials mode, and the
/// document URL and referrer policy its Referer header comes from. A request without one (a document navigation) carries no
/// Origin or Referer and no CORS check.
/// </summary>
internal sealed record RequestPolicy(Origin Origin, RequestMode Mode, RequestCredentials Credentials)
{
    /// <summary>The URL of the document that makes the request; null sends no Referer.</summary>
    public Url? Referrer { get; init; }

    public ReferrerPolicy ReferrerPolicy { get; init; }

    /// <summary>The Cross-Origin-Embedder-Policy of the document: under one, a no-cors response must pass the CORP check.</summary>
    public CrossOriginEmbedderPolicy EmbedderPolicy { get; init; }
}

/// <summary>
/// The method and body of a document navigation (a submitted form): Method "POST" with the encoded form data in Body and its
/// ContentType. Null stands for a plain GET.
/// </summary>
internal sealed record DocumentRequest(string Method, byte[] Body, string? ContentType)
{
    public bool IsPost => string.Equals(Method, "POST", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Further request headers (a script's fetch or XMLHttpRequest), sent on every hop; a redirect that turns the request into
    /// a GET drops their Content-Type with the body.
    /// </summary>
    public IReadOnlyList<KeyValuePair<string, string>> Headers { get; init; } = [];

    /// <summary>
    /// Set: the http response body is not collected (an EventSource, #1247). The request skips the HTTP cache, and once the
    /// final response's headers arrived (after redirects, cookies and the CORS check) the loader calls this with its URL,
    /// status, headers and the open body stream, read while the server sends it; the load completes when it returns, with an
    /// empty body. Other schemes, and a response of a service worker, collect the body as usual.
    /// </summary>
    public Func<Url, int, HeaderList, Stream, CancellationToken, Task>? Streamed { get; init; }
}

/// <summary>
/// The resource loader (design section 4.8): http and https through <see cref="IHttpTransport"/> with up to 20 redirects,
/// asking the HTTP cache first if there is one (section 9.17), file: from the file system, data: decoded here,
/// about:blank. Failures throw <see cref="NetException"/>. Every http hop sends the cookies of <see cref="ICookieStore"/>
/// and stores the Set-Cookie headers of the responses that come from the network. A document navigation can carry a method and
/// a body (<see cref="DocumentRequest"/>, a submitted form): 301, 302 and 303 continue as GET without the body (Fetch, HTTP-redirect
/// fetch, for POST; 303 for every method but HEAD), 307 and 308 keep the method and the body. Requests other than GET skip the
/// HTTP cache. A request with a <see cref="RequestPolicy"/> follows the CORS protocol on every hop (Fetch, main fetch): Referer
/// by its referrer policy, Origin for cors requests and for methods other than GET and HEAD, a preflight (kept in a preflight
/// cache) for a cors request that is not simple, the CORS check on every response of a cors request, cookies by its credentials
/// mode, and the tainted origin rule on redirects (a redirect from a cross-origin URL to another origin sends Origin "null").
/// </summary>
/// <remarks>With <c>filesThroughHttp</c> file: URLs go to the transport too (a sandboxed renderer's network process reads them).</remarks>
/// <remarks>Every load is reported to the page's <see cref="NetworkLog"/> (if there is one) as one request, redirects included.</remarks>
/// <remarks>
/// Before every http hop (redirects included, Fetch, main fetch): the mixed content check of the requesting document (an
/// https page's insecure image is upgraded to https, its other insecure requests fail with a console error, #1193), then HSTS
/// (an http URL of a known HSTS host of <paramref name="hsts"/> becomes https, top-level navigations too). Every https
/// response's <c>Strict-Transport-Security</c> header goes into the store.
/// </remarks>
/// <param name="console">Receives the mixed content messages (level, text, URL); null drops them.</param>
internal sealed class ResourceLoader(IHttpTransport http, ICookieStore cookies, IHttpCache? cache = null, bool filesThroughHttp = false,
    NetworkLog? network = null, HstsStore? hsts = null, Action<ConsoleLevel, string, string>? console = null)
{
    private const int MaxRedirects = 20;

    // How often the host is asked for the credentials of one load before the 401 page is shown (#1299).
    private const int MaxAuthenticationAttempts = 3;

    private readonly CorsPreflightCache _preflights = new();

    /// <summary>The proxy every http and https request (redirects included) goes through; null connects directly.</summary>
    public ProxyRoute? Proxy { get; set; }

    /// <summary>
    /// The service worker that controls the document (#1199): asked first for every http and https request but the document's
    /// own; a null result (no respondWith) sends the request to the network.
    /// </summary>
    public Func<Url, RequestDestination, DocumentRequest?, RequestPolicy?, CancellationToken, Task<LoadedResource?>>? Intercept { get; set; }

    /// <summary>
    /// The engine's known HTTP credentials (#1299): a 401 with a Basic or Digest challenge is answered with them, and Basic
    /// ones go pre-emptively to the same protection space. Null: 401 responses are returned as they are.
    /// </summary>
    public IHttpCredentialStore? Auth { get; set; }

    /// <summary>
    /// Asked first for every load with its URL and destination (#1457): true blocks it, before the network log and any request,
    /// with a <see cref="NetException"/> (mail mode's remote content).
    /// </summary>
    public Func<Url, RequestDestination, bool>? Blocks { get; set; }

    /// <summary>The error of a load that <see cref="Blocks"/> refused (also of a WebSocket the page's mail mode refuses).</summary>
    internal static NetException BlockedError(Url url) =>
        new(NetErrorKind.Other, $"The remote content {url.Href} is blocked until the host allows it.");

    /// <summary>The page's blob URL store (#1272): blob: URLs load from it; a revoked or unknown one fails.</summary>
    public BlobUrls? Blobs { get; set; }

    /// <summary>
    /// The host's inline resources (#1458): a cid: URL (an embedded part of a mail) of an image, a style sheet or a font is asked
    /// from the host, never from the network. A null result (the host had none or the document may not ask) or no host fails
    /// the load, so an image stays empty; any other destination fails at once.
    /// </summary>
    public Func<Url, CancellationToken, Task<LoadedResource?>>? InlineResources { get; set; }

    /// <summary>
    /// The site of the top-level page that embeds this loader's page when that page is a frame page in a renderer of its own
    /// (#1431): it replaces the top-level site of the HTTP cache's partition, which this page alone would take for its own.
    /// </summary>
    public string? EmbedderTopLevelSite { get; set; }

    /// <summary>True during a reload: requests carry <c>Cache-Control: max-age=0</c>, so cached responses are revalidated.</summary>
    public bool Revalidate { get; set; }

    /// <summary>
    /// The User-Agent of each http hop (#1274), asked with the hop's URL and destination (redirects included), so the
    /// identity is always Core's decision and never a transport default. Without one every request carries the own
    /// identity of the default <see cref="UserAgentOptions"/>.
    /// </summary>
    public Func<Url, RequestDestination, string>? UserAgent { get; set; }

    private static readonly string DefaultUserAgent = UserAgents.Own(new UserAgentOptions()).UserAgent;

    private string UserAgentFor(Url url, RequestDestination destination) => UserAgent?.Invoke(url, destination) ?? DefaultUserAgent;

    /// <summary>
    /// The Accept-Language of each http hop (#1295), asked like <see cref="UserAgent"/> (the hop's URL and destination), so the
    /// languages and the format (Chrome's, Firefox's while masked) are always Core's decision. Without one every request carries
    /// the default languages of the system's UI culture.
    /// </summary>
    public Func<Url, RequestDestination, string>? AcceptLanguage { get; set; }

    private string AcceptLanguageFor(Url url, RequestDestination destination) =>
        AcceptLanguage?.Invoke(url, destination) ?? UserAgents.AcceptLanguage(UserAgents.Languages(new UserAgentOptions()), false);

    /// <param name="cookieContext">The SameSite context: a top-level navigation or a subresource of a document.</param>
    /// <param name="request">The method and body of a document navigation; null (and for every scheme but http and https) is GET.</param>
    /// <param name="beforeRedirect">
    /// Called with the target of every redirect before it is requested; an exception it throws ends the load (the URL check
    /// of a document navigation, #1194).
    /// </param>
    /// <param name="type">The kind of resource the network log reports; null derives it from the destination (Other with a
    /// request body or headers is a script's fetch).</param>
    /// <param name="initiator">The URL of the document that asked for the resource, for the network log; empty for a navigation.</param>
    /// <param name="client">
    /// The origin of the document that makes the request, for the mixed content check; null takes the origin of
    /// <paramref name="policy"/>, and without either (a top-level navigation) there is no mixed content check.
    /// </param>
    /// <param name="authenticate">
    /// Asks the host for the credentials of a 401's challenge (#1299, only for document navigations): null cancels, and the
    /// 401 response is returned. Without it only known credentials and those in the URL are tried.
    /// </param>
    public async Task<LoadedResource> LoadAsync(Url url, RequestDestination destination, CookieContext cookieContext,
        CancellationToken cancellationToken, DocumentRequest? request = null, RequestPolicy? policy = null,
        Func<Url, CancellationToken, Task>? beforeRedirect = null, NetworkResourceType? type = null, string initiator = "",
        Origin? client = null, Func<Url, AuthChallenge, CancellationToken, Task<HttpCredential?>>? authenticate = null)
    {
        if (Blocks?.Invoke(url, destination) == true)
        {
            throw BlockedError(url);
        }

        var resourceType = type ?? TypeOf(destination, request);
        var mixed = new MixedContentClient(client ?? policy?.Origin, resourceType);
        var entry = network is { Enabled: true }
            ? network.Start(request?.Method.ToUpperInvariant() ?? "GET", url, resourceType, initiator, OwnHeaders(request), request?.Body ?? [])
            : null;
        try
        {
            LoadedResource? fulfilled = null;
            if (network is { Intercepting: true } && url.Scheme is "http" or "https")
            {
                (url, request, fulfilled) = await PauseAsync(network, entry, url, request, resourceType, cancellationToken);
            }

            var resource = fulfilled
                ?? await LoadCoreAsync(url, destination, cookieContext, request, policy, beforeRedirect, mixed, entry, authenticate,
                    cancellationToken);
            entry?.Finish(resource);
            return resource;
        }
        catch (Exception exception) when (entry is not null)
        {
            entry.Fail(exception);
            throw;
        }
    }

    /// <summary>The request's own headers for the network log and the host's interception: a script's or form's, and its Content-Type.</summary>
    private static NetworkHeader[] OwnHeaders(DocumentRequest? request) => request is null
        ? []
        : [
            .. request.Headers.Select(header => new NetworkHeader(header.Key, header.Value)),
            .. request.ContentType is { } contentType && !request.Headers.Any(header => IsContentType(header.Key))
                ? [new NetworkHeader("Content-Type", contentType)]
                : Array.Empty<NetworkHeader>(),
        ];

    private static bool IsContentType(string name) => string.Equals(name, "Content-Type", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The host's interception (<see cref="SetRequestInterception"/>): the request waits for the host's answer, which fails it,
    /// answers it without the network (a fulfilled resource) or sends it on with the URL, method, headers and body it changed.
    /// </summary>
    private static async Task<(Url Url, DocumentRequest? Request, LoadedResource? Fulfilled)> PauseAsync(NetworkLog network,
        NetworkLog.Entry? entry, Url url, DocumentRequest? request, NetworkResourceType type, CancellationToken cancellationToken)
    {
        var method = request?.Method.ToUpperInvariant() ?? "GET";
        var answer = await network.PauseAsync(entry?.Id ?? 0, method, url, type, OwnHeaders(request), request?.Body ?? [], cancellationToken);
        switch (answer.Action)
        {
            case PausedRequestAction.Fail:
                throw new NetException(NetErrorKind.Other, $"The request to {url.Href} was failed by the host ({answer.Error ?? "failed"}).");

            case PausedRequestAction.Fulfill:
                entry?.ResponseArrived();
                var headers = new HeaderList();
                foreach (var header in answer.ResponseHeaders ?? [])
                {
                    headers.Add(header.Name, header.Value);
                }

                var (mimeType, charset) = ParseContentType(headers.Get("Content-Type"));
                var status = answer.Status == 0 ? 200 : answer.Status;
                return (url, request, new LoadedResource(url, status, mimeType, charset, answer.Body ?? [])
                {
                    Method = method, Headers = headers, StatusText = answer.StatusText ?? string.Empty,
                });

            default:
                if (answer.Url is { } changed)
                {
                    if (!Url.TryParse(changed, null, out var next))
                    {
                        throw new NetException(NetErrorKind.Other, $"The host continued the request with an invalid URL \"{changed}\".");
                    }

                    url = next!;
                }

                if (answer.Method is null && answer.Headers is null && answer.PostData is null)
                {
                    return (url, request, null);
                }

                var newHeaders = answer.Headers?.Where(header => !IsContentType(header.Name)).Select(header => KeyValuePair.Create(header.Name, header.Value))
                    .ToArray();
                var contentType = answer.Headers is null ? request?.ContentType : answer.Headers.FirstOrDefault(header => IsContentType(header.Name)).Value;
                var continued = (request ?? new DocumentRequest("GET", [], null)) with
                {
                    Method = answer.Method ?? request?.Method ?? "GET",
                    Body = answer.PostData ?? request?.Body ?? [],
                    ContentType = contentType,
                    Headers = newHeaders ?? request?.Headers.Where(header => !IsContentType(header.Key)).ToArray() ?? [],
                };
                return (url, continued, null);
        }
    }

    private static NetworkResourceType TypeOf(RequestDestination destination, DocumentRequest? request) => destination switch
    {
        RequestDestination.Document => NetworkResourceType.Document,
        RequestDestination.Style => NetworkResourceType.Stylesheet,
        RequestDestination.Image => NetworkResourceType.Image,
        RequestDestination.Font => NetworkResourceType.Font,
        _ => request is null ? NetworkResourceType.Other : NetworkResourceType.Fetch,
    };

    /// <summary>The requesting document's origin for the mixed content check, and the kind of resource its messages name.</summary>
    private sealed record MixedContentClient(Origin? Origin, NetworkResourceType Type);

    private async Task<LoadedResource> LoadCoreAsync(Url url, RequestDestination destination, CookieContext cookieContext,
        DocumentRequest? request, RequestPolicy? policy, Func<Url, CancellationToken, Task>? beforeRedirect, MixedContentClient mixed,
        NetworkLog.Entry? entry, Func<Url, AuthChallenge, CancellationToken, Task<HttpCredential?>>? authenticate,
        CancellationToken cancellationToken)
    {
        switch (url.Scheme)
        {
            case "http":
            case "https":
                // A controlling service worker answers first; a URL that is no secure context (mixed content) is never
                // handed to it, so the mixed content check below still applies.
                if (destination != RequestDestination.Document && Intercept is { } intercept && ServiceWorkers.IsSecure(url)
                    && await intercept(url, destination, request, policy, cancellationToken) is { } handled)
                {
                    return handled;
                }

                return await LoadHttpAsync(url, destination, cookieContext, request, policy, beforeRedirect, mixed, entry, authenticate,
                    cancellationToken);
            case "file" when filesThroughHttp:
                return await LoadFileThroughHttpAsync(url, destination, cancellationToken);
            case "file":
                return await LoadFileAsync(url, cancellationToken);
            case "data":
                return LoadData(url);
            case "about" when url.Path == "blank":
                return new LoadedResource(url, 200, "text/html", "utf-8", []);
            case "blob":
                return LoadBlob(url);
            case "cid":
                // Only what the host's HTML shows (images, style sheets, fonts): never a document, a script's fetch or XHR,
                // which could read the part's bytes.
                if (destination is not (RequestDestination.Image or RequestDestination.Style or RequestDestination.Font))
                {
                    throw new NetException(NetErrorKind.UnsupportedScheme, $"{url.Href}: cid: URLs load only as images, style sheets and fonts.");
                }

                return (InlineResources is { } inline ? await inline(url, cancellationToken) : null)
                    ?? throw new NetException(NetErrorKind.Other, $"The host has no inline resource {url.Href}.");
            default:
                throw new NetException(NetErrorKind.UnsupportedScheme, $"The scheme \"{url.Scheme}\" is not supported.");
        }
    }

    private async Task<LoadedResource> LoadHttpAsync(Url url, RequestDestination destination, CookieContext cookieContext,
        DocumentRequest? document, RequestPolicy? policy, Func<Url, CancellationToken, Task>? beforeRedirect, MixedContentClient mixed,
        NetworkLog.Entry? entry, Func<Url, AuthChallenge, CancellationToken, Task<HttpCredential?>>? authenticate,
        CancellationToken cancellationToken)
    {
        var method = document?.Method.ToUpperInvariant() ?? "GET";
        // HTTP authentication (#1299): credentials in the URL are tried first and never sent in the request line; the
        // Authorization of the next hop, the credentials and challenge it carries, and the host's attempts of this load.
        var urlCredential = HttpAuthentication.FromUrl(url);
        url = url.WithoutUserInfo();
        string? authorization = null;
        (AuthChallenge Challenge, HttpCredential Credential)? sent = null;
        var asked = 0;
        var staleRetries = 0;
        var triedKnown = false;
        var body = document?.Body ?? [];
        var contentType = document?.ContentType;
        var extraHeaders = document?.Headers ?? [];
        var tainting = ResponseTainting.Basic;
        var taintedOrigin = false;
        for (var redirects = 0; ; redirects++)
        {
            // Fetch, main fetch: the mixed content check first, then HSTS (so an https page's http script stays blocked even
            // when its host is a known HSTS host, as in browsers).
            url = SecureUrl(url, destination, mixed);
            var credentials = true;
            string? origin = null;
            string? referrer = null;
            var cors = false;
            if (policy is not null)
            {
                // Fetch, main fetch: the tainting only ever moves away from basic, so leaving the origin once is enough.
                var crossOrigin = !policy.Origin.IsSameOrigin(url.Origin);
                if (crossOrigin && policy.Mode == RequestMode.SameOrigin)
                {
                    throw new NetException(NetErrorKind.Other, $"The same-origin request to {url.Href} left the origin {policy.Origin}.");
                }

                if (crossOrigin && tainting == ResponseTainting.Basic)
                {
                    tainting = policy.Mode == RequestMode.Cors ? ResponseTainting.Cors : ResponseTainting.Opaque;
                }

                cors = tainting == ResponseTainting.Cors;
                credentials = policy.Credentials switch
                {
                    RequestCredentials.Include => true,
                    RequestCredentials.Omit => false,
                    _ => tainting == ResponseTainting.Basic,
                };
                var serialized = taintedOrigin ? "null" : policy.Origin.Serialize();
                origin = cors || method is not ("GET" or "HEAD") ? serialized : null;
                referrer = Referrers.Compute(policy.Referrer, url, policy.ReferrerPolicy);
            }

            var headers = new HeaderList();
            foreach (var (name, value) in extraHeaders)
            {
                // The identity is Core's (#1274): a script cannot set its own User-Agent.
                if (!string.Equals(name, "User-Agent", StringComparison.OrdinalIgnoreCase))
                {
                    headers.Add(name, value);
                }
            }

            if (cors)
            {
                await PreflightIfNeededAsync(url, method, headers, contentType, origin!, referrer, policy!, cancellationToken);
            }

            // After the preflight check: the browser's own User-Agent is no author header (Fetch, CORS-unsafe request-header names).
            headers.Add("User-Agent", UserAgentFor(url, destination));
            // A script's own Accept-Language of fetch and XHR wins (Fetch, "append a request Accept-Language header").
            if (headers.Get("Accept-Language") is null)
            {
                headers.Add("Accept-Language", AcceptLanguageFor(url, destination));
            }

            // The host's extra headers (CDP Network.setExtraHTTPHeaders); never a User-Agent of its own (#1274).
            foreach (var (name, value) in network?.ExtraHeaders ?? [])
            {
                if (!string.Equals(name, "User-Agent", StringComparison.OrdinalIgnoreCase) && headers.Get(name) is null)
                {
                    headers.Add(name, value);
                }
            }

            var requestCookies = credentials ? cookies.GetCookies(url, cookieContext) : [];
            if (requestCookies.Count > 0)
            {
                headers.Add("Cookie", string.Join("; ", requestCookies.Select(c => c.Name.Length == 0 ? c.Value : c.Name + "=" + c.Value)));
            }

            if (Revalidate)
            {
                headers.Add("Cache-Control", "max-age=0");
            }

            if (Auth is not null && credentials && headers.Get("Authorization") is null)
            {
                if (authorization is null && Auth.Preemptive(url) is { } preemptive)
                {
                    sent = (new AuthChallenge("Basic", new Dictionary<string, string> { ["realm"] = preemptive.Realm }), preemptive.Credential);
                    authorization = HttpAuthentication.Basic(preemptive.Credential);
                }

                if (authorization is not null)
                {
                    headers.Add("Authorization", authorization);
                }
            }

            authorization = null;

            if (method != "GET" && contentType is not null)
            {
                headers.Add("Content-Type", contentType);
            }

            var request = new HttpRequest(url, method, headers)
            {
                Destination = destination,
                Proxy = Proxy,
                Body = method == "GET" ? ReadOnlyMemory<byte>.Empty : body,
                Mode = policy?.Mode ?? RequestMode.Navigate,
                Credentials = policy?.Credentials ?? RequestCredentials.Include,
                Origin = origin,
                Referrer = referrer,
                // The HTTP cache's partition (#1431): the top-level document's site (this URL's for a top-level navigation, the
                // embedding page's for a frame page in a renderer of its own) and the site of the document that makes the
                // request (this URL's for a navigation).
                TopLevelSite = EmbedderTopLevelSite ??
                    PublicSuffixes.Site(cookieContext.IsTopLevelNavigation ? url : cookieContext.SiteForCookies ?? url),
                FrameSite = policy is null ? PublicSuffixes.Site(url) : OriginSite(policy.Origin),
            };
            int status;
            string statusText;
            HeaderList responseHeaders;
            byte[] responseBody;
            HttpResponse? open;
            bool certificateErrorAllowed;
            try
            {
                (status, statusText, responseHeaders, responseBody, open, certificateErrorAllowed) = await FetchAsync(request, cookieContext,
                    credentials, entry, document?.Streamed is not null, cancellationToken);
            }
            catch (NetException exception) when (exception.Certificate is { } certificate && destination != RequestDestination.Document)
            {
                // A subresource behind an invalid certificate (#1300) fails; only documents get the warning page.
                console?.Invoke(ConsoleLevel.Error, $"Failed to load {url.Href}: {CertificateWarningPage.ConsoleText(certificate)}", url.Href);
                throw;
            }

            await using var streamed = open;
            // RFC 6797 8.1: a Strict-Transport-Security header over a connection with certificate errors is ignored (#1300).
            if (!certificateErrorAllowed)
            {
                hsts?.Note(url, responseHeaders);
            }
            if (cors && !Cors.Check(responseHeaders, origin!, policy!.Credentials == RequestCredentials.Include))
            {
                throw new NetException(NetErrorKind.Other,
                    $"The CORS request from origin {origin} to {url.Href} was blocked: the response does not allow it (Access-Control-Allow-Origin).");
            }

            if (policy is { Mode: RequestMode.NoCors, EmbedderPolicy: not CrossOriginEmbedderPolicy.UnsafeNone }
                && !CrossOriginIsolation.AllowsResponse(policy.Origin, url, responseHeaders.Get("Cross-Origin-Resource-Policy"), policy.EmbedderPolicy, credentials))
            {
                throw new NetException(NetErrorKind.Other,
                    $"The response of {url.Href} was blocked: the document's Cross-Origin-Embedder-Policy needs a Cross-Origin-Resource-Policy header or CORS.");
            }

            if (Auth is not null && credentials && status == 401 && responseHeaders.Get("WWW-Authenticate") is { } challengeHeader
                && HttpAuthentication.Choose(HttpAuthentication.ParseChallenges(challengeHeader)) is { } challenge)
            {
                HttpCredential? next = null;
                if (challenge.IsDigest && challenge.Stale && sent is { Challenge.IsDigest: true } && staleRetries++ < 3)
                {
                    // RFC 7616, 3.3: the credentials were right, only the nonce expired; retried without asking.
                    next = sent.Value.Credential;
                }
                else if (urlCredential is not null)
                {
                    next = urlCredential;
                    urlCredential = null;
                }
                else if (!triedKnown && Auth.Find(url, challenge.Realm) is { } known && known != sent?.Credential)
                {
                    next = known;
                    triedKnown = true;
                }
                else if (authenticate is not null && asked++ < MaxAuthenticationAttempts)
                {
                    next = await authenticate(url, challenge, cancellationToken);
                }

                if (next is not null)
                {
                    sent = (challenge, next);
                    authorization = challenge.IsDigest
                        ? HttpAuthentication.Digest(next, challenge, method, HttpAuthentication.RequestTarget(url),
                            Auth.NextNonceCount(challenge.Parameters.GetValueOrDefault("nonce") ?? string.Empty), HttpAuthentication.ClientNonce())
                        : HttpAuthentication.Basic(next);
                    // The same URL once more; an authentication round is no redirect.
                    redirects--;
                    continue;
                }
            }
            else if (Auth is not null && status != 401 && sent is { } worked)
            {
                Auth.Remember(url, worked.Challenge.Realm, worked.Challenge.IsBasic, worked.Credential);
            }

            sent = null;
            var location = responseHeaders.Get("Location");
            if (status is 301 or 302 or 303 or 307 or 308 && location is not null)
            {
                if (redirects == MaxRedirects)
                {
                    throw new NetException(NetErrorKind.Protocol, $"More than {MaxRedirects} redirects.");
                }

                if (!Url.TryParse(location, url, out var next))
                {
                    throw new NetException(NetErrorKind.Protocol, $"Invalid redirect location \"{location}\".");
                }

                // Fetch, HTTP-redirect fetch: a redirect to another origin from a URL that is not the request's origin taints
                // the request's origin, so every later hop sends Origin "null".
                if (policy is not null && !url.Origin.IsSameOrigin(next!.Origin) && !policy.Origin.IsSameOrigin(url.Origin))
                {
                    taintedOrigin = true;
                }

                if (beforeRedirect is not null)
                {
                    await beforeRedirect(next!, cancellationToken);
                }

                url = next!;
                // Credentials of the URL belong to its first request only.
                urlCredential = null;
                if (status is 303 && method != "HEAD" || status is 301 or 302 && method == "POST")
                {
                    method = "GET";
                    body = [];
                    contentType = null;
                    extraHeaders = [.. extraHeaders.Where(header => !string.Equals(header.Key, "Content-Type", StringComparison.OrdinalIgnoreCase))];
                }

                continue;
            }

            if (streamed is not null)
            {
                await document!.Streamed!(url, status, responseHeaders, streamed.Body, cancellationToken);
            }

            var (mimeType, charset) = ParseContentType(responseHeaders.Get("Content-Type"));
            return new LoadedResource(url, status, mimeType, charset, responseBody)
            {
                Method = method, Headers = responseHeaders, StatusText = statusText, Tainting = tainting,
                CertificateErrorAllowed = certificateErrorAllowed,
            };
        }
    }

    /// <summary>
    /// The URL a hop really requests: an insecure image of an https page upgraded to https (a console warning), an insecure
    /// request of another kind of an https page a network error (a console error), and an http URL of a known HSTS host
    /// rewritten to https.
    /// </summary>
    private Url SecureUrl(Url url, RequestDestination destination, MixedContentClient mixed)
    {
        switch (MixedContent.Check(mixed.Origin, url, destination))
        {
            case MixedContent.Verdict.Upgraded:
                var upgraded = MixedContent.UpgradeToHttps(url);
                console?.Invoke(ConsoleLevel.Warn, $"Mixed Content: the page of origin {mixed.Origin} requested an insecure {What(mixed.Type)} "
                    + $"{url.Href}. The request was automatically upgraded to {upgraded.Href}.", url.Href);
                url = upgraded;
                break;
            case MixedContent.Verdict.Blocked:
                var message = $"Mixed Content: the page of origin {mixed.Origin} requested an insecure {What(mixed.Type)} {url.Href}. "
                    + "The request has been blocked; the content must be served over HTTPS.";
                console?.Invoke(ConsoleLevel.Error, message, url.Href);
                throw new NetException(NetErrorKind.Other, message);
        }

        return hsts?.Applies(url) == true ? MixedContent.UpgradeToHttps(url) : url;
    }

    private static string What(NetworkResourceType type) => type switch
    {
        NetworkResourceType.Document => "frame",
        NetworkResourceType.Stylesheet => "style sheet",
        NetworkResourceType.Script => "script",
        NetworkResourceType.Image => "image",
        NetworkResourceType.Font => "font",
        NetworkResourceType.Fetch => "resource (fetch)",
        _ => "resource",
    };

    /// <summary>
    /// Fetch, CORS-preflight fetch: a cors request whose method or headers are not safelisted asks first with OPTIONS (no
    /// cookies, no cache, no redirects), unless the preflight cache already allows it. A failed preflight is a network error.
    /// </summary>
    private async Task PreflightIfNeededAsync(Url url, string method, HeaderList headers, string? contentType, string origin,
        string? referrer, RequestPolicy policy, CancellationToken cancellationToken)
    {
        IEnumerable<KeyValuePair<string, string>> all = headers.All;
        if (method != "GET" && contentType is not null)
        {
            all = all.Append(new("Content-Type", contentType));
        }

        if (!Cors.NeedsPreflight(method, all))
        {
            return;
        }

        var credentials = policy.Credentials == RequestCredentials.Include;
        var names = Cors.UnsafeRequestHeaderNames(all);
        if (_preflights.Allows(origin, url, credentials, method, names))
        {
            return;
        }

        var preflightHeaders = new HeaderList();
        preflightHeaders.Add("User-Agent", UserAgentFor(url, RequestDestination.Other));
        preflightHeaders.Add("Accept-Language", AcceptLanguageFor(url, RequestDestination.Other));
        preflightHeaders.Add("Accept", "*/*");
        preflightHeaders.Add("Access-Control-Request-Method", method);
        if (names.Count > 0)
        {
            preflightHeaders.Add("Access-Control-Request-Headers", string.Join(',', names));
        }

        var preflight = new HttpRequest(url, "OPTIONS", preflightHeaders)
        {
            Destination = RequestDestination.Other, Proxy = Proxy, Mode = RequestMode.Cors, Credentials = RequestCredentials.Omit,
            Origin = origin, Referrer = referrer,
        };
        PreflightResult result;
        await using (var response = await http.SendAsync(preflight, cancellationToken))
        {
            result = Cors.CheckPreflight(response.Status, response.Headers, origin, credentials, method, names);
        }

        if (!result.Passed)
        {
            throw new NetException(NetErrorKind.Other,
                $"The CORS preflight from origin {origin} for {method} {url.Href} was refused.");
        }

        _preflights.Store(origin, url, credentials, result);
    }

    // The site of an origin; "null" for an opaque one.
    private static string OriginSite(Origin origin) =>
        !origin.IsOpaque && Url.TryParse(origin.Serialize(), null, out var url) && url is not null ? PublicSuffixes.Site(url) : "null";

    /// <summary>
    /// One hop: a fresh cached response, or the network with a conditional request for a stale one (304 = the cached body).
    /// With <paramref name="stream"/> the network only, and the response stays open (Open, the caller disposes it) with an
    /// empty Body.
    /// </summary>
    private async Task<(int Status, string StatusText, HeaderList Headers, byte[] Body, HttpResponse? Open, bool CertificateErrorAllowed)> FetchAsync(HttpRequest request,
        CookieContext cookieContext, bool credentials, NetworkLog.Entry? entry, bool stream, CancellationToken cancellationToken)
    {
        if (stream)
        {
            var open = await http.SendAsync(request, cancellationToken);
            entry?.ResponseArrived();
            if (credentials)
            {
                cookies.SetCookies(request.Url, open.Headers, cookieContext);
            }

            return (open.Status, open.StatusText, open.Headers, [], open, open.CertificateErrorAllowed);
        }

        // Only GET responses come from (and go into) the cache.
        var cacheable = request.Method == "GET" && network?.CacheDisabled != true;
        var cached = cacheable ? cache?.Lookup(request) : null;
        if (cached is { IsFresh: true })
        {
            entry?.ResponseArrived();
            return (cached.Status, cached.StatusText, cached.Headers, cached.Body, null, false);
        }

        if (cached is not null)
        {
            cache!.AddConditionalHeaders(cached, request.Headers);
        }

        await using var response = await http.SendAsync(request, cancellationToken);
        entry?.ResponseArrived();
        if (credentials)
        {
            cookies.SetCookies(request.Url, response.Headers, cookieContext);
        }

        if (cached is not null && response.Status == 304)
        {
            var freshened = cache!.Freshen(request, cached, response);
            return (freshened.Status, response.StatusText, freshened.Headers, freshened.Body, null, response.CertificateErrorAllowed);
        }

        using var buffer = new MemoryStream();
        await response.Body.CopyToAsync(buffer, cancellationToken);
        var body = buffer.ToArray();
        if (cacheable)
        {
            cache?.Store(request, response, body);
        }

        return (response.Status, response.StatusText, response.Headers, body, null, response.CertificateErrorAllowed);
    }

    // A plain GET without cookies, cache or redirects: the transport (the network process) reads the file or refuses it.
    private async Task<LoadedResource> LoadFileThroughHttpAsync(Url url, RequestDestination destination, CancellationToken cancellationToken)
    {
        var headers = new HeaderList();
        headers.Add("User-Agent", UserAgentFor(url, destination));
        headers.Add("Accept-Language", AcceptLanguageFor(url, destination));
        var request = new HttpRequest(url, "GET", headers) { Destination = destination };
        await using var response = await http.SendAsync(request, cancellationToken);
        using var body = new MemoryStream();
        await response.Body.CopyToAsync(body, cancellationToken);
        if (response.Status != 200)
        {
            throw new NetException(NetErrorKind.Other, $"The file \"{new Uri(url.Href).LocalPath}\" cannot be read: {response.StatusText}");
        }

        var fileHeaders = new HeaderList();
        if (response.Headers.Get("Last-Modified") is { } modified)
        {
            fileHeaders.Add("Last-Modified", modified);
        }

        return new LoadedResource(url, 200, MimeTypeOfFile(new Uri(url.Href).LocalPath), null, body.ToArray()) { Headers = fileHeaders };
    }

    private static async Task<LoadedResource> LoadFileAsync(Url url, CancellationToken cancellationToken)
    {
        var path = new Uri(url.Href).LocalPath;
        byte[] bytes;
        try
        {
            bytes = await File.ReadAllBytesAsync(path, cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new NetException(NetErrorKind.Other, $"The file \"{path}\" cannot be read: {exception.Message}", exception);
        }

        // The file's time as Last-Modified, as the network process sends it, so a chosen file's lastModified is known (#1273).
        var headers = new HeaderList();
        headers.Add("Last-Modified", File.GetLastWriteTimeUtc(path).ToString("R", System.Globalization.CultureInfo.InvariantCulture));
        return new LoadedResource(url, 200, MimeTypeOfFile(path), null, bytes) { Headers = headers };
    }

    private LoadedResource LoadBlob(Url url)
    {
        if (Blobs?.Find(url.Href) is not { } blob)
        {
            throw new NetException(NetErrorKind.Other, $"The blob URL {url.Href} is unknown or was revoked.");
        }

        var (mimeType, charset) = ParseContentType(blob.Type.Length == 0 ? null : blob.Type);
        var headers = new HeaderList();
        headers.Add("Content-Type", blob.Type);
        headers.Add("Content-Length", blob.Bytes.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return new LoadedResource(url, 200, mimeType, charset, blob.Bytes) { Headers = headers };
    }

    private static LoadedResource LoadData(Url url)
    {
        // data:[<mediatype>][;base64],<data>
        var href = url.Href;
        var comma = href.IndexOf(',');
        if (comma < 0)
        {
            throw new NetException(NetErrorKind.Other, "A data: URL without a comma.");
        }

        var header = href[5..comma];
        var isBase64 = header.EndsWith(";base64", StringComparison.OrdinalIgnoreCase);
        if (isBase64)
        {
            header = header[..^7];
        }

        var payload = Uri.UnescapeDataString(href[(comma + 1)..]);
        byte[] bytes;
        try
        {
            bytes = isBase64 ? Convert.FromBase64String(payload) : Encoding.UTF8.GetBytes(payload);
        }
        catch (FormatException exception)
        {
            throw new NetException(NetErrorKind.Other, "A data: URL with invalid base64.", exception);
        }

        var (mimeType, charset) = ParseContentType(header.Length == 0 ? "text/plain;charset=US-ASCII" : header);
        return new LoadedResource(url, 200, mimeType, charset, bytes);
    }

    /// <summary>"text/html; charset=utf-8" → ("text/html", "utf-8"); null parts if absent.</summary>
    internal static (string? MimeType, string? Charset) ParseContentType(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return (null, null);
        }

        var parts = value.Split(';');
        var mimeType = parts[0].Trim().ToLowerInvariant();
        string? charset = null;
        foreach (var part in parts.Skip(1))
        {
            var pair = part.Split('=', 2);
            if (pair.Length == 2 && pair[0].Trim().Equals("charset", StringComparison.OrdinalIgnoreCase))
            {
                charset = pair[1].Trim().Trim('"');
            }
        }

        return (mimeType.Length == 0 ? null : mimeType, charset);
    }

    private static string? MimeTypeOfFile(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".html" or ".htm" => "text/html",
        ".xhtml" => "application/xhtml+xml",
        ".css" => "text/css",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".avif" => "image/avif",
        ".bmp" => "image/bmp",
        ".ico" => "image/x-icon",
        ".svg" => "image/svg+xml",
        ".txt" => "text/plain",
        // Downloads by their type (#1272).
        ".zip" => "application/zip",
        ".pdf" => "application/pdf",
        _ => null,
    };
}
