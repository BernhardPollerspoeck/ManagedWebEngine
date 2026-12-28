using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using ManagedWebEngine.Ipc;
using ManagedWebEngine.TestDoubles;

using static ManagedWebEngine.Host.Headless.Tests.SiteIsolationTests;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>
/// Site isolation (#1218) across the renderers of one process manager, with the helpers of <see cref="SiteIsolationTests"/>:
/// the host's URL check (#1487), broadcast channels (#1487), and localStorage and IndexedDB with their storage events
/// (#1565). A class of its own so that its tests run beside the other site isolation tests (#1574).
/// </summary>
public sealed class SiteIsolationAcrossRenderersTests
{
    [Theory]
    [InlineData("http://127.0.0.1:5000/storage.html", "http://127.0.0.1:5000", true)]
    [InlineData("http://localhost:5000/storage.html", "http://127.0.0.1:5000", false)]
    [InlineData("file:///home/anna/local-storage.html", "file://", true)]
    [InlineData("http://127.0.0.1:5000/storage.html", "file://", false)]
    [InlineData("file:///home/anna/local-storage.html", "http://127.0.0.1:5000", false)]
    [InlineData(null, "file://", false)]
    public void Storage_events_and_broadcasts_go_between_renderers_of_the_site_or_of_file_pages(string? url, string origin, bool passed) =>
        // #1565: every file: document keys its storage as "file://", so file: pages get each other's storage events.
        Assert.Equal(passed, RendererProcessManager.ShowsOrigin(url, origin));

    [Fact]
    public async Task The_hosts_url_check_shows_its_warning_page_in_a_renderer_and_in_a_cross_site_frame()
    {
        // #1487: the host's check reaches every renderer of the manager over its connection.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        await using var server = new TwoSiteServer();
        var flagged = server.Url("localhost", "/frame.html");
        var check = new ScriptedUrlCheck().Flag(flagged, ManagedWebEngine.UrlCheck.UrlVerdict.Phishing);
        await using var manager = new RendererProcessManager(HeadlessEngine.RendererPath, ["--no-caret-blink"],
            new RendererProcessOptions { HeartbeatInterval = TimeSpan.FromSeconds(1), UrlCheck = check });
        await using var reader = new Reader(manager, timeout.Token);

        // A top-level page of the flagged URL, as large as the iframe (tall enough for the whole warning page): its renderer
        // shows the warning page.
        var alone = new PageId(5);
        await manager.SendAsync(new CreatePage(alone, 360, 480, 1), timeout.Token);
        await manager.SendAsync(new Navigate(alone, new NavigationId(1), flagged), timeout.Token);
        var failed = (NavigationFailed)await reader.UntilAsync(m => m is NavigationFailed { Page: var p } && p == alone);
        Assert.Equal(NavigationError.UnsafeUrl, failed.Error);
        await reader.UntilAsync(_ => reader.Color(alone, 5, 5) == WarningRed);
        await manager.SendAsync(new GetPageText(alone, 1), timeout.Token);
        var text = (PageText)await reader.UntilAsync(m => m is PageText);
        var link = Assert.Single(text.Links, l => l.Text == "Continue anyway");
        var back = Assert.Single(text.Links, l => l.Text == "Back to safety");

        // The same URL in a cross-site iframe: its renderer shows the warning page inside the page, and the flagged site is
        // never contacted.
        await manager.SendAsync(new CreatePage(CrossSite, 400, 620, 1), timeout.Token);
        await manager.SendAsync(new Navigate(CrossSite, new NavigationId(1), server.Url("127.0.0.1", "/page.html?frame=localhost&height=480")), timeout.Token);
        await reader.UntilAsync(_ => reader.Completed.Contains(CrossSite) && reader.Color(CrossSite, 5, 5) == WarningRed);
        Assert.Single(manager.GetFrameProcessIds(CrossSite));
        Assert.Equal(Blue, reader.Color(CrossSite, 100, 560));
        Assert.Equal(0, server.Count("localhost", "/frame.html"));

        // "Back to safety" in a frame shows about:blank in the frame, as in process; the page stays and the host is not asked.
        var backPage = new PageId(6);
        await manager.SendAsync(new CreatePage(backPage, 400, 620, 1), timeout.Token);
        await manager.SendAsync(new Navigate(backPage, new NavigationId(1), server.Url("127.0.0.1", "/page.html?frame=localhost&height=480")), timeout.Token);
        await reader.UntilAsync(_ => reader.Completed.Contains(backPage) && reader.Color(backPage, 5, 5) == WarningRed);
        float backX = back.X + back.Width / 2, backY = back.Y + back.Height / 2;
        await manager.SendAsync(new PointerInput(backPage, PointerAction.Down, backX, backY, MouseButton.Left, MouseButtons.Left, Modifiers.None, 1), timeout.Token);
        await manager.SendAsync(new PointerInput(backPage, PointerAction.Up, backX, backY, MouseButton.Left, MouseButtons.None, Modifiers.None, 2), timeout.Token);
        // The frame's empty document: the composite takes a remote frame's pixels as they are, so it is transparent there.
        await reader.UntilAsync(_ => reader.Color(backPage, 5, 5) is "00000000" or "FFFFFFFF");
        Assert.DoesNotContain(reader.Seen, m => m is UnsafeUrlBackRequested);
        Assert.Equal(Blue, reader.Color(backPage, 100, 560));

        // "Continue anyway" in the frame asks the host as the page's would; the host's answer loads the frame's document.
        float x = link.X + link.Width / 2, y = link.Y + link.Height / 2;
        await manager.SendAsync(new PointerInput(CrossSite, PointerAction.Down, x, y, MouseButton.Left, MouseButtons.Left, Modifiers.None, 1), timeout.Token);
        await manager.SendAsync(new PointerInput(CrossSite, PointerAction.Up, x, y, MouseButton.Left, MouseButtons.None, Modifiers.None, 2), timeout.Token);
        var proceed = await reader.UntilAsync(m => m is UnsafeUrlContinueRequested);
        Assert.Equal(new UnsafeUrlContinueRequested(CrossSite, flagged, UrlThreat.Phishing), proceed);
        await manager.SendAsync(new ContinueToUnsafeUrl(CrossSite, flagged), timeout.Token);
        await reader.UntilAsync(_ => reader.Color(CrossSite, 5, 5) == Green);
        Assert.Equal(1, server.Count("localhost", "/frame.html"));
    }

    [Fact]
    public async Task A_broadcast_channel_reaches_a_page_of_the_same_origin_in_another_renderer_and_not_another_origin()
    {
        // #1487: each page has its own renderer; the manager passes the message on to the others.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        await using var server = new TwoSiteServer();
        await using var manager = new RendererProcessManager(HeadlessEngine.RendererPath, ["--no-caret-blink"]);
        await using var reader = new Reader(manager, timeout.Token);
        PageId sender = new(1), sameOrigin = new(2), otherOrigin = new(3);
        foreach (var (page, host) in ((PageId, string)[])[(sender, "127.0.0.1"), (sameOrigin, "127.0.0.1"), (otherOrigin, "localhost")])
        {
            await manager.SendAsync(new CreatePage(page, 200, 100, 1), timeout.Token);
            await manager.SendAsync(new Navigate(page, new NavigationId(1), server.Url(host, "/broadcast.html")), timeout.Token);
        }

        await reader.UntilAsync(_ => reader.Completed.SetEquals([sender, sameOrigin, otherOrigin]));
        Assert.Equal(3, new[] { sender, sameOrigin, otherOrigin }.Select(manager.GetProcessId).Distinct().Count());

        await manager.SendAsync(new EvaluateScript(sender, 1, "channel.postMessage({ text: 'hello', list: [1, 2] })", true, false, null),
            timeout.Token);
        var received = (ConsoleMessage)await reader.UntilAsync(m => m is ConsoleMessage { Text: var t } && t.StartsWith("news", StringComparison.Ordinal));
        Assert.Equal((sameOrigin, "news hello 1,2 at 127.0.0.1"), (received.Page, received.Text));

        // The other origin's page answers a script queued after the message: had the message reached it, it would have logged
        // it first.
        await manager.SendAsync(new EvaluateScript(otherOrigin, 2, "1", true, false, null), timeout.Token);
        await reader.UntilAsync(m => m is ScriptEvaluated { RequestId: 2 });
        Assert.Single(reader.Seen, m => m is ConsoleMessage { Text: var t } && t.StartsWith("news", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Local_storage_and_indexeddb_are_shared_by_two_renderers_fire_storage_events_and_survive_a_restart_of_the_manager()
    {
        // #1565: the network process keeps both in the host's folders; the renderers write no file themselves. The storage
        // event goes through the manager like a BroadcastChannel message: not to a renderer of another site. A page that leaves
        // with an open transaction gives up its renderer's turn on the database. The reference page local-storage.html gets the
        // storage event of a file: page in another renderer: screenshots/web-apis/local-storage-event.png. The reference page indexeddb.html counts on after the restart
        // (two visits before it, the third after it): screenshots/web-apis/indexeddb-after-restart.png.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(120));
        var folder = Directory.CreateTempSubdirectory("mwe-storage-").FullName;
        try
        {
            var options = new RendererProcessOptions
            {
                HeartbeatInterval = TimeSpan.FromSeconds(1),
                StorageFolder = Path.Combine(folder, "storage"),
                IndexedDbFolder = Path.Combine(folder, "indexeddb"),
            };
            await using var server = new TwoSiteServer();
            PageId writer = new(1), other = new(2), otherSite = new(3), visits = new(4), fileA = new(5), fileB = new(6);
            var visitsUrl = new Uri(Path.Combine(RepositoryRoot(), "tests", "reference-pages", "web-apis", "indexeddb.html")).AbsoluteUri + "#run";
            var counterUrl = new Uri(Path.Combine(RepositoryRoot(), "tests", "reference-pages", "web-apis", "local-storage.html")).AbsoluteUri;
            await using (var manager = new RendererProcessManager(HeadlessEngine.RendererPath, ["--no-caret-blink"], options))
            {
                await using var reader = new Reader(manager, timeout.Token);
                foreach (var (page, host) in ((PageId, string)[])[(writer, "127.0.0.1"), (other, "127.0.0.1"), (otherSite, "localhost")])
                {
                    await manager.SendAsync(new CreatePage(page, 200, 100, 1), timeout.Token);
                    await manager.SendAsync(new Navigate(page, new NavigationId(1), server.Url(host, "/storage.html")), timeout.Token);
                }

                await reader.UntilAsync(_ => reader.Completed.SetEquals([writer, other, otherSite]));
                Assert.NotEqual(manager.GetProcessId(writer), manager.GetProcessId(other));

                await manager.SendAsync(new EvaluateScript(writer, 1, "localStorage.setItem('count', '1'); put(42)", true, false, null), timeout.Token);
                var changed = (ConsoleMessage)await reader.UntilAsync(m => m is ConsoleMessage { Text: var t } && t.StartsWith("storage", StringComparison.Ordinal));
                Assert.Equal((other, "storage count null 1 /storage.html"), (changed.Page, changed.Text));
                await reader.UntilAsync(m => m is ConsoleMessage { Text: "idb stored" });

                // The other tab reads what the first one wrote, from the same network process.
                await manager.SendAsync(new EvaluateScript(other, 2, "console.log('read ' + localStorage.getItem('count')); get()", true, false, null),
                    timeout.Token);
                Assert.Equal(other, (await reader.UntilAsync(m => m is ConsoleMessage { Text: "read 1" })).Page);
                Assert.Equal(other, (await reader.UntilAsync(m => m is ConsoleMessage { Text: "idb 42" })).Page);

                // The other site's page answers a script queued after the change: had the event reached it, it would have logged it.
                await manager.SendAsync(new EvaluateScript(otherSite, 3, "1", true, false, null), timeout.Token);
                await reader.UntilAsync(m => m is ScriptEvaluated { Page: var p, RequestId: 3 } && p == otherSite);
                Assert.Single(reader.Seen, m => m is ConsoleMessage { Text: var t } && t.StartsWith("storage", StringComparison.Ordinal));

                // The writer's page keeps a transaction open with one request after another, then leaves: its realm aborts the
                // transaction, so the other renderer gets the database at once (it would fail after the turn's limit otherwise).
                await manager.SendAsync(new Navigate(writer, new NavigationId(2), server.Url("127.0.0.1", "/idb-busy.html")), timeout.Token);
                await reader.UntilAsync(m => m is ConsoleMessage { Text: "idb busy" });
                await manager.SendAsync(new Navigate(writer, new NavigationId(3), server.Url("127.0.0.1", "/storage.html")), timeout.Token);
                await reader.UntilAsync(m => m is LoadStateChanged { State: LoadState.Complete, Navigation: var n } c && c.Page == writer && n == new NavigationId(3));
                await manager.SendAsync(new EvaluateScript(other, 4, "get()", true, false, null), timeout.Token);
                Assert.Equal(other, (await reader.UntilAsync(m => m is ConsoleMessage { Text: "idb 42" or "idb failed" })).Page);
                Assert.DoesNotContain(reader.Seen, m => m is ConsoleMessage { Text: "idb failed" });

                // Two visits before the restart, so the screenshot after it shows a third (unlike the reload's screenshot).
                await manager.SendAsync(new CreatePage(visits, 640, 300, 1), timeout.Token);
                await manager.SendAsync(new Navigate(visits, new NavigationId(1), visitsUrl), timeout.Token);
                await reader.UntilAsync(m => m is ConsoleMessage { Text: "indexeddb visits 1" });
                await manager.SendAsync(new Reload(visits, new NavigationId(2)), timeout.Token);
                await reader.UntilAsync(m => m is ConsoleMessage { Text: "indexeddb visits 2" });

                // The reference page of the storage events, as file: pages in two renderers: every file: document keys its
                // storage as "file://", so the other one gets the event.
                foreach (var page in (PageId[])[fileA, fileB])
                {
                    await manager.SendAsync(new CreatePage(page, 640, 400, 1), timeout.Token);
                    await manager.SendAsync(new Navigate(page, new NavigationId(1), counterUrl), timeout.Token);
                }

                await reader.UntilAsync(_ => reader.Completed.IsSupersetOf([fileA, fileB]));
                await manager.SendAsync(new EvaluateScript(fileA, 5, "localStorage.setItem('reference-count', '1')", true, false, null), timeout.Token);
                var counted = await reader.UntilAsync(m => m is ConsoleMessage { Text: var t } && t.StartsWith("storage event", StringComparison.Ordinal));
                Assert.Equal((fileB, "storage event reference-count: - → 1"), (counted.Page, ((ConsoleMessage)counted).Text));
                // The frame after the event's task shows the new count and the event in the list.
                await reader.UntilAsync(m => m is FrameReady f && f.Page == fileB);
                var eventShots = Path.Combine(ScreenshotFolder(), "web-apis");
                Directory.CreateDirectory(eventShots);
                await File.WriteAllBytesAsync(Path.Combine(eventShots, "local-storage-event.png"), reader.Png(fileB), timeout.Token);
            }

            // A new manager, a new network process: both come back from the folders.
            await using (var manager = new RendererProcessManager(HeadlessEngine.RendererPath, ["--no-caret-blink"], options))
            {
                await using var reader = new Reader(manager, timeout.Token);
                await manager.SendAsync(new CreatePage(writer, 200, 100, 1), timeout.Token);
                await manager.SendAsync(new Navigate(writer, new NavigationId(1), server.Url("127.0.0.1", "/storage.html")), timeout.Token);
                await reader.UntilAsync(_ => reader.Completed.Contains(writer));
                await manager.SendAsync(new EvaluateScript(writer, 1, "console.log('read ' + localStorage.getItem('count')); get()", true, false, null),
                    timeout.Token);
                await reader.UntilAsync(m => m is ConsoleMessage { Text: "read 1" });
                await reader.UntilAsync(m => m is ConsoleMessage { Text: "idb 42" });

                // The reference page of the ticket's steps counts its third visit; its box is green once counted.
                await manager.SendAsync(new CreatePage(visits, 640, 300, 1), timeout.Token);
                await manager.SendAsync(new Navigate(visits, new NavigationId(1), visitsUrl), timeout.Token);
                await reader.UntilAsync(m => m is ConsoleMessage { Text: "indexeddb visits 3" });
                await reader.UntilAsync(m => m is FrameReady f && f.Page == visits && reader.Color(visits, 30, 30) == "008000FF");
                var screenshots = Path.Combine(ScreenshotFolder(), "web-apis");
                Directory.CreateDirectory(screenshots);
                await File.WriteAllBytesAsync(Path.Combine(screenshots, "indexeddb-after-restart.png"), reader.Png(visits), timeout.Token);
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
