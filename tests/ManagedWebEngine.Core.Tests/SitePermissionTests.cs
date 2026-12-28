using System.Text;
using ManagedWebEngine.Host;
using static ManagedWebEngine.Core.Tests.TextSelectionTests;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// Permissions per site (#1504) through the engine's messages, with the real parser and Jint: a request asks the host with
/// the document's origin and waits for its answer, a frame asks with its own origin only when its iframe's allow attribute
/// delegates the feature (else it is refused without asking), and navigator.permissions.query says the host's state and
/// fires change after a new decision.
/// </summary>
public sealed class SitePermissionTests
{
    private static readonly PageId Id = TextSelectionTests.Page;

    [Fact]
    public async Task Requests_ask_the_host_with_the_origin_frames_need_allow_and_query_follows_the_decision()
    {
        var pages = new Pages(new Dictionary<string, string>
        {
            ["https://site.test/"] = "<iframe src='https://other.test/frame'></iframe><iframe allow='camera' src='https://third.test/frame'></iframe>"
                + "<iframe allow='camera' src='data:text/html,<p>data</p>'></iframe>"
                + "<script>for(const n of ['camera','microphone'])navigator.permissions.query({name:n}).then(s=>{console.log('query|'+s.name+'|'+s.state+'|'+(s instanceof PermissionStatus));"
                + "s.onchange=()=>console.log('change|'+s.name+'|'+s.state);});"
                + "navigator.permissions.query({name:'geolocation'}).catch(e=>console.log('unknown|'+e.name));</script>",
            ["https://other.test/frame"] = "<p>other</p>",
            ["https://third.test/frame"] = "<p>third</p>",
        });
        await using var session = await Session.OpenAsync(string.Empty, http: pages, url: "https://site.test/", scripts: true);

        // The queries ask the host without a question; nothing stored: prompt. (The page's script ran while it loaded.)
        var queries = session.Received.OfType<PermissionRequested>().ToList();
        while (queries.Count < 2)
        {
            queries.AddRange((await session.SyncAsync()).OfType<PermissionRequested>());
        }

        Assert.All(queries, q => Assert.Equal(("https://site.test", true), (q.Origin, q.Query)));
        Assert.Equal([PermissionKind.Camera, PermissionKind.Microphone], queries.Select(q => q.Kinds.Single()).Order());
        foreach (var query in queries)
        {
            await session.SendAsync(new PermissionAnswered(Id, query.RequestId, false, [PermissionState.Prompt]));
        }

        await ReadUntilAsync(session, m => m is ConsoleMessage { Text: var t } && t.StartsWith("query|microphone", StringComparison.Ordinal));

        // The top-level document asks and waits for the host's answer; the camera's new state fires change, the microphone's
        // unchanged one (allowed only this time) does not.
        var request = session.Engine.RequestPermissionAsync(Id, "https://site.test", [PermissionKind.Camera, PermissionKind.Microphone]);
        var asked = (await ReadUntilAsync(session, m => m is PermissionRequested)).OfType<PermissionRequested>().Single();
        Assert.Equal(new PermissionRequested(Id, asked.RequestId, "https://site.test", [PermissionKind.Camera, PermissionKind.Microphone]), asked);
        Assert.False(request.IsCompleted);
        await session.SendAsync(new PermissionAnswered(Id, asked.RequestId, true, [PermissionState.Granted, PermissionState.Prompt]));
        Assert.True(await request);
        await ReadUntilAsync(session, m => m is ConsoleMessage { Text: var t } && t.StartsWith("change", StringComparison.Ordinal));

        // A data: frame has an opaque origin ("null", one key for every such document): refused without asking.
        Assert.False(await session.Engine.RequestPermissionAsync(Id, "null", [PermissionKind.Camera]));
        // A frame without allow="camera": refused by the Permissions Policy, the host is not asked.
        Assert.False(await session.Engine.RequestPermissionAsync(Id, "https://other.test", [PermissionKind.Camera]));
        // A frame with allow="camera" asks with its own origin; the microphone it was not given is refused without asking.
        Assert.False(await session.Engine.RequestPermissionAsync(Id, "https://third.test", [PermissionKind.Microphone]));
        var framed = session.Engine.RequestPermissionAsync(Id, "https://third.test", [PermissionKind.Camera]);
        var frameAsked = (await ReadUntilAsync(session, m => m is PermissionRequested)).OfType<PermissionRequested>().ToList();
        Assert.Equal("https://third.test", Assert.Single(frameAsked).Origin);
        await session.SendAsync(new PermissionAnswered(Id, frameAsked[0].RequestId, false, [PermissionState.Prompt]));
        Assert.False(await framed);

        var log = Lines([.. session.Received]);
        Assert.Contains("query|camera|prompt|true", log);
        Assert.Contains("query|microphone|prompt|true", log);
        Assert.Contains("unknown|TypeError", log);
        Assert.Equal(["change|camera|granted"], log.Where(l => l.StartsWith("change", StringComparison.Ordinal)));
        Assert.Equal(4, session.Received.OfType<PermissionRequested>().Count());
    }

    private static async Task<List<EngineMessage>> ReadUntilAsync(Session session, Func<EngineMessage, bool> until)
    {
        var all = new List<EngineMessage>();
        for (var i = 0; i < 200 && !all.Any(until); i++)
        {
            all.AddRange(await session.SyncAsync());
        }

        return all;
    }

    private static string[] Lines(List<EngineMessage> messages) => [.. messages.OfType<ConsoleMessage>().Select(m => m.Text)];

    /// <summary>The pages of the test by URL, as text/html.</summary>
    private sealed class Pages(Dictionary<string, string> pages) : Net.IHttpTransport
    {
        public Task<Net.HttpResponse> SendAsync(Net.HttpRequest request, CancellationToken cancellationToken)
        {
            var headers = new Net.HeaderList();
            headers.Add("Content-Type", "text/html; charset=utf-8");
            var found = pages.TryGetValue(request.Url.Href, out var html);
            return Task.FromResult(new Net.HttpResponse
            {
                Url = request.Url,
                Status = found ? 200 : 404,
                StatusText = found ? "OK" : "Not Found",
                Headers = headers,
                Protocol = Net.HttpProtocol.Http11,
                Body = new MemoryStream(Encoding.UTF8.GetBytes(html ?? string.Empty)),
            });
        }
    }
}
