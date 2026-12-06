using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ManagedWebEngine.Host;

namespace ManagedWebEngine.Cdp;

/// <summary>
/// The Network and Fetch domains of one page target, on the engine's network messages (contracts.md 9.47) and its request
/// interception: the engine's network events become <c>Network.requestWillBeSent</c>, <c>responseReceived</c>,
/// <c>dataReceived</c>, <c>loadingFinished</c> and <c>loadingFailed</c> (request ids are the engine's network request ids, the
/// frame is the target's main frame); a paused request becomes <c>Fetch.requestPaused</c> when it matches the patterns of
/// <c>Fetch.enable</c> (else it continues at once) and is answered by <c>continueRequest</c>, <c>fulfillRequest</c> or
/// <c>failRequest</c>. State is guarded by the browser's lock.
/// </summary>
internal sealed class CdpNetwork(CdpBrowser browser, CdpTarget target)
{
    private readonly Dictionary<long, TaskCompletionSource<ResponseBody>> _bodies = [];

    // What requestWillBeSent said of each request, for the later events and Network.getRequestPostData.
    private readonly Dictionary<long, (string Type, byte[] PostData)> _requests = [];
    private bool _enabled;
    private Regex[]? _patterns;

    private IEngineConnection Engine => browser.Engine;

    /// <summary>Network.enable and Network.disable: the engine's network events of the page.</summary>
    public async Task SetEnabledAsync(bool enabled)
    {
        lock (browser.Gate)
        {
            if (_enabled == enabled)
            {
                return;
            }

            _enabled = enabled;
            if (!enabled)
            {
                _requests.Clear();
            }
        }

        await Engine.SendAsync(new SetNetworkEnabled(target.Page, enabled)).ConfigureAwait(false);
    }

    /// <summary>
    /// Fetch.enable with its patterns (none: every request), or Fetch.disable (null). Only patterns of the request stage pause
    /// a request; the response stage is not supported.
    /// </summary>
    public async Task SetInterceptionAsync(JsonArray? patterns, bool enabled)
    {
        Regex[]? matchers = null;
        if (enabled)
        {
            matchers = patterns is null
                ? [Pattern("*", null)]
                : [.. patterns.OfType<JsonObject>()
                    .Where(pattern => (pattern["requestStage"]?.GetValue<string>() ?? "Request") == "Request")
                    .Select(pattern => Pattern(pattern["urlPattern"]?.GetValue<string>() ?? "*", pattern["resourceType"]?.GetValue<string>()))];
        }

        lock (browser.Gate)
        {
            _patterns = matchers;
        }

        await Engine.SendAsync(new SetRequestInterception(target.Page, enabled)).ConfigureAwait(false);
    }

    public Task SetExtraHeadersAsync(JsonObject? headers) =>
        Engine.SendAsync(new SetExtraRequestHeaders(target.Page,
            [.. (headers ?? []).Select(header => new NetworkHeader(header.Key, header.Value?.ToString() ?? string.Empty))])).AsTask();

    public Task SetCacheDisabledAsync(bool disabled) => Engine.SendAsync(new SetCacheDisabled(target.Page, disabled)).AsTask();

    /// <summary>Network.getResponseBody: the body as base64.</summary>
    public async Task<JsonObject> GetResponseBodyAsync(string requestId)
    {
        var id = NetworkId(requestId);
        var request = browser.NextId();
        var answer = new TaskCompletionSource<ResponseBody>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (browser.Gate)
        {
            _bodies[request] = answer;
        }

        await Engine.SendAsync(new GetResponseBody(target.Page, request, id)).ConfigureAwait(false);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var body = await answer.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
        if (!body.Found)
        {
            throw new CdpException(-32000, "No resource with given identifier found");
        }

        return new JsonObject { ["body"] = Convert.ToBase64String(body.Body), ["base64Encoded"] = true };
    }

    /// <summary>Network.getRequestPostData: the body the request was sent with.</summary>
    public JsonObject GetRequestPostData(string requestId)
    {
        var id = NetworkId(requestId);
        lock (browser.Gate)
        {
            if (_requests.TryGetValue(id, out var request) && request.PostData.Length > 0)
            {
                return new JsonObject { ["postData"] = Encoding.UTF8.GetString(request.PostData) };
            }
        }

        throw new CdpException(-32000, "No post data available for the request");
    }

    /// <summary>Fetch.continueRequest, Fetch.fulfillRequest and Fetch.failRequest.</summary>
    public Task ResolveAsync(string method, JsonObject parameters)
    {
        var requestId = CdpClient.RequiredString(parameters, "requestId");
        if (!requestId.StartsWith("interception-", StringComparison.Ordinal)
            || !long.TryParse(requestId.AsSpan("interception-".Length), out var intercept))
        {
            throw new CdpException(-32602, "Invalid InterceptionId.");
        }

        ResolvePausedRequest answer = method switch
        {
            "Fetch.continueRequest" => new ResolvePausedRequest(target.Page, intercept, PausedRequestAction.Continue,
                CdpClient.String(parameters, "url"), CdpClient.String(parameters, "method"), Headers(parameters["headers"] as JsonArray),
                CdpClient.String(parameters, "postData") is { } postData ? Convert.FromBase64String(postData) : null),
            "Fetch.fulfillRequest" => new ResolvePausedRequest(target.Page, intercept, PausedRequestAction.Fulfill,
                Status: (int)(CdpClient.Number(parameters, "responseCode") ?? 200), StatusText: CdpClient.String(parameters, "responsePhrase"),
                ResponseHeaders: Headers(parameters["responseHeaders"] as JsonArray) ?? [],
                Body: CdpClient.String(parameters, "body") is { } body ? Convert.FromBase64String(body) : []),
            _ => new ResolvePausedRequest(target.Page, intercept, PausedRequestAction.Fail,
                Error: CdpClient.String(parameters, "errorReason") ?? "Failed"),
        };
        return Engine.SendAsync(answer).AsTask();
    }

    public async Task HandleAsync(EngineMessage message)
    {
        switch (message)
        {
            case NetworkRequestStarted started:
                var type = started.Type.ToString();
                lock (browser.Gate)
                {
                    _requests[started.NetworkRequestId] = (type, started.PostData ?? []);
                }

                var (documentUrl, _) = target.Info();
                browser.EmitPageEvent(target, "Network.requestWillBeSent", new JsonObject
                {
                    ["requestId"] = RequestId(started.NetworkRequestId),
                    ["loaderId"] = target.LoaderId,
                    ["documentURL"] = documentUrl,
                    ["request"] = RequestJson(started.Url, started.Method, started.Headers ?? [], started.PostData ?? []),
                    ["timestamp"] = Timestamp(),
                    ["wallTime"] = started.TimestampMs / 1000.0,
                    ["initiator"] = new JsonObject { ["type"] = started.Initiator.Length == 0 ? "other" : "parser", ["url"] = started.Initiator },
                    ["redirectHasExtraInfo"] = false,
                    ["type"] = type,
                    ["frameId"] = target.Id,
                    ["hasUserGesture"] = false,
                });
                break;

            case NetworkResponseReceived response:
                browser.EmitPageEvent(target, "Network.responseReceived", new JsonObject
                {
                    ["requestId"] = RequestId(response.NetworkRequestId),
                    ["loaderId"] = target.LoaderId,
                    ["timestamp"] = Timestamp(),
                    ["type"] = TypeOf(response.NetworkRequestId),
                    ["response"] = new JsonObject
                    {
                        ["url"] = response.Url,
                        ["status"] = response.Status,
                        ["statusText"] = response.StatusText,
                        ["headers"] = HeadersJson(response.Headers),
                        ["mimeType"] = response.MimeType ?? string.Empty,
                        ["connectionReused"] = false,
                        ["connectionId"] = 0,
                        ["fromDiskCache"] = false,
                        ["fromServiceWorker"] = false,
                        ["fromPrefetchCache"] = false,
                        ["encodedDataLength"] = 0,
                        ["securityState"] = response.Url.StartsWith("https:", StringComparison.Ordinal) ? "secure" : "neutral",
                    },
                    ["hasExtraInfo"] = false,
                    ["frameId"] = target.Id,
                });
                break;

            case NetworkRequestFinished finished:
                var finishedId = RequestId(finished.NetworkRequestId);
                browser.EmitPageEvent(target, "Network.dataReceived", new JsonObject
                {
                    ["requestId"] = finishedId, ["timestamp"] = Timestamp(), ["dataLength"] = finished.Size, ["encodedDataLength"] = finished.Size,
                });
                browser.EmitPageEvent(target, "Network.loadingFinished", new JsonObject
                {
                    ["requestId"] = finishedId, ["timestamp"] = Timestamp(), ["encodedDataLength"] = finished.Size,
                });
                break;

            case NetworkRequestFailed failed:
                browser.EmitPageEvent(target, "Network.loadingFailed", new JsonObject
                {
                    ["requestId"] = RequestId(failed.NetworkRequestId),
                    ["timestamp"] = Timestamp(),
                    ["type"] = TypeOf(failed.NetworkRequestId),
                    ["errorText"] = failed.Cancelled ? "net::ERR_ABORTED" : failed.Error,
                    ["canceled"] = failed.Cancelled,
                });
                break;

            case ResponseBody body:
                TaskCompletionSource<ResponseBody>? waiter;
                lock (browser.Gate)
                {
                    _bodies.Remove(body.RequestId, out waiter);
                }

                waiter?.TrySetResult(body);
                break;

            case RequestPaused paused:
                bool matches;
                lock (browser.Gate)
                {
                    var key = paused.Type + " " + paused.Url;
                    matches = _patterns?.Any(pattern => pattern.IsMatch(key)) == true;
                }

                if (!matches)
                {
                    await Engine.SendAsync(new ResolvePausedRequest(target.Page, paused.InterceptId, PausedRequestAction.Continue))
                        .ConfigureAwait(false);
                    break;
                }

                var parameters = new JsonObject
                {
                    ["requestId"] = "interception-" + paused.InterceptId,
                    ["request"] = RequestJson(paused.Url, paused.Method, paused.Headers, paused.PostData),
                    ["frameId"] = target.Id,
                    ["resourceType"] = paused.Type.ToString(),
                };
                if (paused.NetworkRequestId != 0)
                {
                    parameters["networkId"] = RequestId(paused.NetworkRequestId);
                }

                browser.EmitPageEvent(target, "Fetch.requestPaused", parameters);
                break;
        }
    }

    /// <summary>The target closed: the waiting body requests fail.</summary>
    public void Close()
    {
        List<TaskCompletionSource<ResponseBody>> waiting;
        lock (browser.Gate)
        {
            waiting = [.. _bodies.Values];
            _bodies.Clear();
        }

        waiting.ForEach(waiter => waiter.TrySetException(new CdpException(-32000, "Target closed.")));
    }

    private string TypeOf(long networkRequestId)
    {
        lock (browser.Gate)
        {
            return _requests.TryGetValue(networkRequestId, out var request) ? request.Type : nameof(NetworkResourceType.Other);
        }
    }

    private static string RequestId(long networkRequestId) => networkRequestId.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static long NetworkId(string requestId) =>
        long.TryParse(requestId, out var id) ? id : throw new CdpException(-32000, "No resource with given identifier found");

    private static JsonObject RequestJson(string url, string method, NetworkHeader[] headers, byte[] postData)
    {
        var request = new JsonObject
        {
            ["url"] = url,
            ["method"] = method,
            ["headers"] = HeadersJson(headers),
            ["initialPriority"] = "High",
            ["referrerPolicy"] = "strict-origin-when-cross-origin",
            ["mixedContentType"] = "none",
        };
        if (postData.Length > 0)
        {
            request["hasPostData"] = true;
            request["postData"] = Encoding.UTF8.GetString(postData);
            request["postDataEntries"] = new JsonArray(new JsonObject { ["bytes"] = Convert.ToBase64String(postData) });
        }

        return request;
    }

    private static JsonObject HeadersJson(NetworkHeader[] headers)
    {
        var json = new JsonObject();
        foreach (var header in headers)
        {
            // CDP's headers are an object: repeated headers are joined by a line break, as in Chrome.
            json[header.Name] = json[header.Name] is { } earlier ? earlier.GetValue<string>() + "\n" + header.Value : header.Value;
        }

        return json;
    }

    private static NetworkHeader[]? Headers(JsonArray? headers) =>
        headers is null
            ? null
            : [.. headers.OfType<JsonObject>().Select(header =>
                new NetworkHeader(header["name"]?.GetValue<string>() ?? string.Empty, header["value"]?.GetValue<string>() ?? string.Empty))];

    /// <summary>
    /// A Fetch pattern as a regular expression over "&lt;resource type&gt; &lt;URL&gt;": the URL pattern's * matches any run of
    /// characters and ? one character, a backslash escapes the next; no resource type matches every type.
    /// </summary>
    private static Regex Pattern(string urlPattern, string? resourceType)
    {
        var builder = new StringBuilder("^");
        builder.Append(resourceType is null ? @"\S+" : Regex.Escape(resourceType)).Append(' ');
        for (var i = 0; i < urlPattern.Length; i++)
        {
            var c = urlPattern[i];
            builder.Append(c switch
            {
                '*' => ".*",
                '?' => ".",
                '\\' when i + 1 < urlPattern.Length => Regex.Escape(urlPattern[++i].ToString()),
                _ => Regex.Escape(c.ToString()),
            });
        }

        return new Regex(builder.Append('$').ToString(), RegexOptions.Singleline | RegexOptions.CultureInvariant);
    }

    private static double Timestamp() => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
}
