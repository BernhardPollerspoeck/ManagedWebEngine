using ManagedWebEngine.Contracts.Tests.Net;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Net.HttpClient;
using ManagedWebEngine.Script.Jint;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// Permissions Policy (#1425) in one process with the real HTTP transport against two local servers (two origins): the
/// page's Permissions-Policy header, the iframes' allow and allowfullscreen attributes and the inheritance down a frame
/// in a frame, as each document's <c>document.featurePolicy</c> reports them.
/// </summary>
public sealed class PermissionsPolicyTests
{
    private static readonly PageId Page = new(1);

    private const string Report = """
        <script>console.log((location.search || 'top') + ' ' + ['fullscreen', 'publickey-credentials-get', 'camera', 'sync-xhr']
          .map(feature => document.featurePolicy.allowsFeature(feature)).join(' '));</script>
        """;

    [Fact]
    public async Task The_header_disables_features_and_allow_and_allowfullscreen_delegate_them_to_cross_origin_frames_and_their_frames()
    {
        LocalHttpServer? self = null;
        await using var other = LocalHttpServer.Respond(request => request.Target == "/nest"
            ? Html($"<iframe src=\"{self!.Url("/frame?nested-allowed")}\" allow=\"fullscreen\"></iframe>"
                + $"<iframe src=\"{self.Url("/frame?nested-plain")}\"></iframe>")
            : Html(Report));
        await using var server = self = LocalHttpServer.Respond(request => request.Target == "/page"
            ? Html(Report + $"<iframe src=\"{other.Url("/frame?plain")}\"></iframe>"
                + $"<iframe src=\"{other.Url("/frame?allowed")}\" allow=\"fullscreen; publickey-credentials-get; camera\"></iframe>"
                + $"<iframe src=\"{other.Url("/frame?legacy")}\" allowfullscreen></iframe>"
                + "<iframe src=\"/frame?same\"></iframe>"
                + $"<iframe src=\"{other.Url("/nest")}\" allow=\"fullscreen\"></iframe>"
                // allow set through the IDL attribute before the frame navigates (#1448).
                + "<script>const scripted = document.createElement('iframe'); scripted.allow = 'fullscreen';"
                + $"scripted.src = '{other.Url("/frame?scripted")}'; document.body.appendChild(scripted);</script>",
                ("Permissions-Policy", "camera=()"))
            : Html(Report));
        await using var connection = InProcessEngine.Start(Fakes.Services() with
        {
            Http = new HttpClientTransport(),
            Html = new AngleSharpHtmlParser(),
            Script = new JintScriptEngine(),
        });
        var token = TestContext.Current.CancellationToken;
        await connection.SendAsync(new CreatePage(Page, 400, 300, 1), token);
        await connection.SendAsync(new Navigate(Page, new NavigationId(1), server.Url("/page")), token);

        // The top-level load completes after its frames (and theirs), whose scripts run while they load.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var lines = new List<string>();
        await foreach (var message in connection.ReadMessagesAsync(timeout.Token))
        {
            Assert.IsNotType<EngineFault>(message);
            if (message is FrameReady frame)
            {
                await connection.SendAsync(new FrameAck(Page, frame.FrameId), token);
            }
            else if (message is ConsoleMessage console)
            {
                lines.Add(console.Text);
            }
            else if (message is LoadStateChanged { State: LoadState.Complete })
            {
                break;
            }
        }

        // fullscreen, publickey-credentials-get, camera, sync-xhr: 'self' features stay with the page's origin unless allow
        // names them; camera=() in the page's header disables camera for every frame, allow or not; sync-xhr's default is *.
        Assert.Equal([
            "?allowed true true false true",
            "?legacy true false false true",
            "?nested-allowed true false false true",
            "?nested-plain false false false true",
            "?plain false false false true",
            "?same true true false true",
            "?scripted true false false true",
            "top true true false true",
        ], lines.Order());
    }

    private static byte[] Html(string body, params (string Name, string Value)[] headers) =>
        LocalHttpServer.Response("HTTP/1.1 200 OK", "<!DOCTYPE html><body>" + body, [("Content-Type", "text/html; charset=utf-8"), .. headers]);
}
