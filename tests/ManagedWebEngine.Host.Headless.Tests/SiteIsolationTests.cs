using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using ManagedWebEngine.Ipc;
using ManagedWebEngine.TestDoubles;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>
/// Site isolation (#1218) with the process manager: one local HTTP server answers as two sites, 127.0.0.1 and localhost
/// (different hosts without a registrable domain, so different sites). A cross-site iframe runs in its own renderer
/// process and looks the same as a same-site iframe, which stays in the page's process (also at device scale 2); clicks
/// reach it; killing its process shows a crashed frame inside the page, which keeps running
/// (<c>screenshots/site-isolation/crashed-frame.png</c>); a frame in its own process asks for fullscreen as the top-level page (#1507).
/// </summary>
public sealed class SiteIsolationTests
{
    private static readonly PageId CrossSite = new(1);
    private static readonly PageId SameSite = new(2);
    private static readonly PageId CrossSiteZoomed = new(3);
    private static readonly PageId SameSiteZoomed = new(4);

    private const string Green = "00FF00FF";
    private const string Red = "0000FFFF";
    private const string Blue = "FF0000FF";
    private const string CrashedFrame = "F5F4F4FF";

    // The URL check's warning page: its red background (185, 28, 28) as BGRA.
    private const string WarningRed = "1C1CB9FF";

    [Fact]
    public async Task A_cross_site_iframe_runs_in_its_own_process_renders_like_in_process_gets_clicks_and_crashes_alone()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        await using var server = new TwoSiteServer();
        await using var manager = new RendererProcessManager(HeadlessEngine.RendererPath, ["--no-caret-blink"]);
        await using var reader = new Reader(manager, timeout.Token);

        // The same two pages at scale 1 and at scale 2 (a HiDPI screen, the demo's zoom).
        foreach (var (page, frameSite, width, height, scale) in ((PageId, string, int, int, float)[])
            [(CrossSite, "localhost", 400, 340, 1), (SameSite, "127.0.0.1", 400, 340, 1),
             (CrossSiteZoomed, "localhost", 800, 680, 2), (SameSiteZoomed, "127.0.0.1", 800, 680, 2)])
        {
            await manager.SendAsync(new CreatePage(page, width, height, scale), timeout.Token);
            await manager.SendAsync(new Navigate(page, new NavigationId(1), server.Url("127.0.0.1", $"/page.html?frame={frameSite}")), timeout.Token);
        }

        PageId[] all = [CrossSite, SameSite, CrossSiteZoomed, SameSiteZoomed];
        await reader.UntilAsync(_ => all.All(page => reader.Completed.Contains(page) && reader.Color(page, 5, 5) == Green
            && reader.Color(page, 2 * 355, 2 * 195) is Green or null));

        // The cross-site iframe has a renderer of its own; the same-site one stays in the page's process.
        var frameProcesses = manager.GetFrameProcessIds(CrossSite);
        var frameProcess = Assert.Single(frameProcesses);
        Assert.NotEqual(manager.GetProcessId(CrossSite), frameProcess);
        Assert.Empty(manager.GetFrameProcessIds(SameSite));

        // Composited from two processes, the page looks the same as with the iframe in its own process, at both scales;
        // at scale 2 the frame fills the whole iframe box (360×200 CSS px, 720×400 device px).
        Assert.Single(manager.GetFrameProcessIds(CrossSiteZoomed));
        Assert.Equal(reader.Pixels(SameSite), reader.Pixels(CrossSite));
        Assert.Equal(reader.Pixels(SameSiteZoomed), reader.Pixels(CrossSiteZoomed));
        Assert.Equal(Green, reader.Color(CrossSiteZoomed, 715, 395));
        Assert.Equal(Blue, reader.Color(CrossSiteZoomed, 715, 405));
        Assert.Equal(Blue, reader.Color(CrossSite, 100, 300));

        // A click inside the iframe reaches its document in the other process (its handler turns it red).
        await manager.SendAsync(new PointerInput(CrossSite, PointerAction.Down, 5, 5, MouseButton.Left, MouseButtons.Left, Modifiers.None, 1), timeout.Token);
        await manager.SendAsync(new PointerInput(CrossSite, PointerAction.Up, 5, 5, MouseButton.Left, MouseButtons.None, Modifiers.None, 2), timeout.Token);
        await reader.UntilAsync(_ => reader.Color(CrossSite, 5, 5) == Red);
        Assert.Equal(Blue, reader.Color(CrossSite, 100, 300));

        // A right click inside it asks the host for its context menu (#1296) as the top-level page, at the point in the page,
        // with the frame's URL and the page's.
        await manager.SendAsync(new PointerInput(CrossSite, PointerAction.Down, 6, 7, MouseButton.Right, MouseButtons.Right, Modifiers.None, 3), timeout.Token);
        await manager.SendAsync(new PointerInput(CrossSite, PointerAction.Up, 6, 7, MouseButton.Right, MouseButtons.None, Modifiers.None, 4), timeout.Token);
        var menu = (ContextMenuRequested)await reader.UntilAsync(m => m is ContextMenuRequested);
        Assert.Equal((CrossSite, 6f, 7f), (menu.Page, menu.X, menu.Y));
        Assert.StartsWith(server.Url("localhost", "/"), menu.FrameUrl, StringComparison.Ordinal);
        Assert.StartsWith(server.Url("127.0.0.1", "/page.html"), menu.PageUrl, StringComparison.Ordinal);
        Assert.Null(menu.NodeId);

        // Killing the iframe's process shows the crashed frame inside the page; the page itself does not crash.
        using (var process = Process.GetProcessById(frameProcess))
        {
            process.Kill();
        }

        await reader.UntilAsync(_ => reader.Color(CrossSite, 5, 5) == CrashedFrame);
        Assert.Equal(Blue, reader.Color(CrossSite, 100, 300));
        Assert.DoesNotContain(reader.Seen, m => m is PageCrashed);
        Assert.Empty(manager.GetFrameProcessIds(CrossSite));

        // ... and keeps running: it answers and renders.
        await manager.SendAsync(new GetPageText(CrossSite, 7), timeout.Token);
        var text = (PageText)await reader.UntilAsync(m => m is PageText { RequestId: 7 });
        Assert.Contains("Below the frame", text.Text, StringComparison.Ordinal);
        await manager.SendAsync(new Resize(CrossSite, 420, 340, 1), timeout.Token);
        await reader.UntilAsync(m => m is FrameReady { Width: 420 } frame && frame.Page == CrossSite);
        Assert.Equal(CrashedFrame, reader.Color(CrossSite, 5, 5));

        // The crashed frame's URL (with the server's free port) lies below the iframe's box, so the screenshot is the same in
        // every run.
        var folder = Path.Combine(ScreenshotFolder(), "site-isolation");
        Directory.CreateDirectory(folder);
        await File.WriteAllBytesAsync(Path.Combine(folder, "crashed-frame.png"), reader.Png(CrossSite), timeout.Token);
    }

    [Fact]
    public async Task A_cross_site_iframe_a_script_inserts_after_the_first_layout_gets_its_own_process_fires_load_and_ends_with_its_removal()
    {
        // #1380: the page inserts the iframe after its load; its load fires at the element; a click removes it, which ends the
        // frame's renderer.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        await using var server = new TwoSiteServer();
        await using var manager = new RendererProcessManager(HeadlessEngine.RendererPath, ["--no-caret-blink"]);
        await using var reader = new Reader(manager, timeout.Token);
        await manager.SendAsync(new CreatePage(CrossSite, 400, 340, 1), timeout.Token);
        await manager.SendAsync(new Navigate(CrossSite, new NavigationId(1), server.Url("127.0.0.1", "/inserting.html?frame=localhost")), timeout.Token);

        await reader.UntilAsync(m => m is ConsoleMessage { Text: "frame load" });
        var frameProcess = Assert.Single(manager.GetFrameProcessIds(CrossSite));
        Assert.NotEqual(manager.GetProcessId(CrossSite), frameProcess);
        await reader.UntilAsync(_ => reader.Color(CrossSite, 5, 5) == Green);

        await manager.SendAsync(new PointerInput(CrossSite, PointerAction.Down, 100, 300, MouseButton.Left, MouseButtons.Left, Modifiers.None, 1), timeout.Token);
        await manager.SendAsync(new PointerInput(CrossSite, PointerAction.Up, 100, 300, MouseButton.Left, MouseButtons.None, Modifiers.None, 2), timeout.Token);
        await reader.UntilAsync(m => m is ConsoleMessage { Text: "removed" });
        await reader.UntilAsync(_ => manager.GetFrameProcessIds(CrossSite).Length == 0 && reader.Color(CrossSite, 5, 5) == Blue);
        using var process = TryGetProcess(frameProcess);
        if (process is not null)
        {
            await process.WaitForExitAsync(timeout.Token);
        }

        Assert.DoesNotContain(reader.Seen, m => m is PageCrashed);
    }

    [Fact]
    public async Task A_cross_site_iframe_in_a_closed_shadow_root_gets_its_own_process_is_painted_at_its_place_and_gets_clicks()
    {
        // #1401, Turnstile's pattern: the iframe is appended into a closed shadow root; it loads in its own renderer, fires load
        // at the element, is composited at its box (green over the blue page) and a click reaches its document.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        await using var server = new TwoSiteServer();
        await using var manager = new RendererProcessManager(HeadlessEngine.RendererPath, ["--no-caret-blink"]);
        await using var reader = new Reader(manager, timeout.Token);
        await manager.SendAsync(new CreatePage(CrossSite, 400, 340, 1), timeout.Token);
        await manager.SendAsync(new Navigate(CrossSite, new NavigationId(1), server.Url("127.0.0.1", "/shadow.html?frame=localhost")), timeout.Token);

        await reader.UntilAsync(m => m is ConsoleMessage { Text: "frame load 0" });
        var frameProcess = Assert.Single(manager.GetFrameProcessIds(CrossSite));
        Assert.NotEqual(manager.GetProcessId(CrossSite), frameProcess);
        // The frame's box starts at (20, 20) and is 300×100: green inside, the page's blue around it.
        await reader.UntilAsync(_ => reader.Color(CrossSite, 25, 25) == Green && reader.Color(CrossSite, 315, 115) == Green
            && reader.Color(CrossSite, 10, 10) == Blue && reader.Color(CrossSite, 325, 125) == Blue);
        var folder = Path.Combine(ScreenshotFolder(), "site-isolation");
        Directory.CreateDirectory(folder);
        await File.WriteAllBytesAsync(Path.Combine(folder, "shadow-root-frame.png"), reader.Png(CrossSite), timeout.Token);

        await manager.SendAsync(new PointerInput(CrossSite, PointerAction.Down, 30, 30, MouseButton.Left, MouseButtons.Left, Modifiers.None, 1), timeout.Token);
        await manager.SendAsync(new PointerInput(CrossSite, PointerAction.Up, 30, 30, MouseButton.Left, MouseButtons.None, Modifiers.None, 2), timeout.Token);
        await reader.UntilAsync(_ => reader.Color(CrossSite, 25, 25) == Red);
        Assert.Equal(Blue, reader.Color(CrossSite, 10, 10));
        Assert.DoesNotContain(reader.Seen, m => m is PageCrashed);
    }

    [Fact]
    public async Task A_cross_site_iframes_cached_responses_stay_in_the_partition_of_the_page_that_embeds_it()
    {
        // #1431: the frame on localhost runs in a renderer of its own, which alone would take itself for the top-level page.
        // Its style sheet (fresh for ten minutes) is cached in the network process under the embedding page's site, so the
        // same frame embedded again in a 127.0.0.1 page loads it from the cache, but localhost as a top-level page does not.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        await using var server = new TwoSiteServer();
        await using var manager = new RendererProcessManager(HeadlessEngine.RendererPath, ["--no-caret-blink"]);
        await using var reader = new Reader(manager, timeout.Token);

        await manager.SendAsync(new CreatePage(CrossSite, 400, 340, 1), timeout.Token);
        await manager.SendAsync(new Navigate(CrossSite, new NavigationId(1), server.Url("127.0.0.1", "/page.html?frame=localhost&path=/styled.html")), timeout.Token);
        await reader.UntilAsync(_ => manager.GetFrameProcessIds(CrossSite).Length == 1 && reader.Color(CrossSite, 5, 5) == Green);
        Assert.Equal(1, server.Count("localhost", "/style.css"));

        // localhost as the top-level page: its own partition, so the style sheet comes from the server again.
        await manager.SendAsync(new CreatePage(SameSite, 400, 340, 1), timeout.Token);
        await manager.SendAsync(new Navigate(SameSite, new NavigationId(1), server.Url("localhost", "/styled.html")), timeout.Token);
        await reader.UntilAsync(_ => reader.Completed.Contains(SameSite) && reader.Color(SameSite, 5, 5) == Green);
        Assert.Equal(2, server.Count("localhost", "/style.css"));

        // The frame embedded once more by a 127.0.0.1 page: the cached style sheet of the first embedding.
        await manager.SendAsync(new CreatePage(CrossSiteZoomed, 400, 340, 1), timeout.Token);
        await manager.SendAsync(new Navigate(CrossSiteZoomed, new NavigationId(1), server.Url("127.0.0.1", "/page.html?frame=localhost&path=/styled.html")), timeout.Token);
        await reader.UntilAsync(_ => manager.GetFrameProcessIds(CrossSiteZoomed).Length == 1 && reader.Color(CrossSiteZoomed, 5, 5) == Green);
        Assert.Equal(2, server.Count("localhost", "/style.css"));
        // The frame document itself has no freshness: three loads, three requests.
        Assert.Equal(3, server.Count("localhost", "/styled.html"));
    }

    private static Process? TryGetProcess(int id)
    {
        try
        {
            return Process.GetProcessById(id);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static string RepositoryRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "ManagedWebEngine.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new InvalidOperationException("The repository root was not found.");
    }

    private static string ScreenshotFolder() =>
        Environment.GetEnvironmentVariable("MANAGEDWEBENGINE_SCREENSHOTS") is { Length: > 0 } folder
            ? folder
            : Path.Combine(AppContext.BaseDirectory, "screenshots");

    /// <summary>One HTTP server on 127.0.0.1 and localhost: the page with an iframe of the site named in its query, and the frame.</summary>
    [Fact]
    public async Task The_permissions_policy_reaches_a_cross_site_frame_and_its_own_cross_site_frames_in_their_processes()
    {
        // #1425: the page (127.0.0.1) delegates fullscreen to its localhost frame with allow; that frame, in its own process,
        // delegates it on to one of its two 127.0.0.1 frames (in processes of their own), the other one does not get it.
        // publickey-credentials-get ('self') reaches none of them.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        await using var server = new TwoSiteServer();
        await using var manager = new RendererProcessManager(HeadlessEngine.RendererPath, ["--no-caret-blink"]);
        await using var reader = new Reader(manager, timeout.Token);
        await manager.SendAsync(new CreatePage(CrossSite, 400, 340, 1), timeout.Token);
        await manager.SendAsync(new Navigate(CrossSite, new NavigationId(1), server.Url("127.0.0.1", "/policy.html")), timeout.Token);

        await reader.UntilAsync(_ => reader.Seen.OfType<ConsoleMessage>().Count(m => m.Text.StartsWith("policy ", StringComparison.Ordinal)) == 3);
        Assert.Equal(["policy 127.0.0.1?allowed true false", "policy 127.0.0.1?plain false false", "policy localhost frame true false"],
            reader.Seen.OfType<ConsoleMessage>().Select(m => m.Text).Where(t => t.StartsWith("policy ", StringComparison.Ordinal)).Order());
        Assert.Single(manager.GetFrameProcessIds(CrossSite));
    }

    [Fact]
    public async Task A_cross_site_frame_with_the_allow_attribute_registers_and_signs_in_through_the_top_level_page_and_without_it_is_refused()
    {
        // #1426: the localhost frame of a 127.0.0.1 page, in its own process, registers after a click and signs in with the
        // software authenticator; the host is asked as the top-level page's, for the frame's origin and RP ID, and the client
        // data names the top origin. Without allow the frame gets NotAllowedError and the host is never asked.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        await using var server = new TwoSiteServer();
        await using var manager = new RendererProcessManager(HeadlessEngine.RendererPath, ["--no-caret-blink"]);
        await using var reader = new Reader(manager, timeout.Token);
        var authenticator = new SoftwareAuthenticator();
        var requests = new List<WebAuthnRequested>();
        var results = new Dictionary<PageId, string>();
        foreach (var (page, query) in ((PageId, string)[])[(CrossSite, "?allow"), (SameSite, "")])
        {
            await manager.SendAsync(new CreatePage(page, 400, 340, 1), timeout.Token);
            await manager.SendAsync(new Navigate(page, new NavigationId(1), server.Url("127.0.0.1", "/webauthn.html" + query)), timeout.Token);
            await reader.UntilAsync(_ => reader.Completed.Contains(page)
                && reader.Seen.Any(m => m is ConsoleMessage { Text: "webauthn click" } click && click.Page == page));
            Assert.Single(manager.GetFrameProcessIds(page));
            await manager.SendAsync(new PointerInput(page, PointerAction.Down, 5, 5, MouseButton.Left, MouseButtons.Left, Modifiers.None, 1), timeout.Token);
            await manager.SendAsync(new PointerInput(page, PointerAction.Up, 5, 5, MouseButton.Left, MouseButtons.None, Modifiers.None, 2), timeout.Token);
            while (!results.ContainsKey(page))
            {
                switch (await reader.UntilAsync(m => m is WebAuthnRequested
                    || (m is ConsoleMessage { Text: var text } line && line.Page == page && text.StartsWith("webauthn ", StringComparison.Ordinal))))
                {
                    case WebAuthnRequested request:
                        requests.Add(request);
                        await manager.SendAsync(await WebViewCore.WebAuthnAnswer(authenticator, request, timeout.Token), timeout.Token);
                        break;
                    case ConsoleMessage line:
                        results[page] = line.Text;
                        break;
                }
            }
        }

        var origin = server.Url("localhost", "");
        var topOrigin = server.Url("127.0.0.1", "");
        Assert.Equal([WebAuthnOperation.Create, WebAuthnOperation.Get], requests.Select(r => r.Operation));
        Assert.All(requests, r => Assert.Equal((CrossSite, origin, "localhost"), (r.Page, r.Origin, r.RpId)));
        var parts = results[CrossSite].Split(' ');
        Assert.Equal("done", parts[1]);
        Assert.Equal($$"""{"type":"webauthn.create","challenge":"CQkJ","origin":"{{origin}}","crossOrigin":true,"topOrigin":"{{topOrigin}}"}""", parts[2]);
        Assert.Equal($$"""{"type":"webauthn.get","challenge":"Bw","origin":"{{origin}}","crossOrigin":true,"topOrigin":"{{topOrigin}}"}""", parts[3]);
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(parts[4]), out _);
        var authenticatorData = Convert.FromBase64String(parts[5]);
        Assert.Equal(SHA256.HashData("localhost"u8), authenticatorData[..32]);
        Assert.True(key.VerifyData((byte[])[.. authenticatorData, .. SHA256.HashData(Encoding.UTF8.GetBytes(parts[3]))],
            Convert.FromBase64String(parts[6]), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
        Assert.Equal(1u, authenticator.Credentials[0].SignCount);

        Assert.Equal("webauthn failed NotAllowedError", results[SameSite]);
    }

    [Fact]
    public async Task A_cross_site_frame_in_fullscreen_asks_as_the_top_level_page_and_leaves_it_with_the_window_and_with_its_iframe()
    {
        // #1507: the localhost frame of a 127.0.0.1 page (allow="fullscreen"), in its own process, asks for fullscreen after a
        // click; the host hears it as the top-level page's and its answer reaches the frame. With the top-level page in
        // fullscreen too, the host's exit reaches both. Removing the iframe ends the frame page: the host hears that the page
        // left fullscreen, and the top-level page's own request afterwards gets the answer.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        await using var server = new TwoSiteServer();
        await using var manager = new RendererProcessManager(HeadlessEngine.RendererPath, ["--no-caret-blink"]);
        await using var reader = new Reader(manager, timeout.Token);
        await manager.SendAsync(new CreatePage(CrossSite, 400, 340, 1), timeout.Token);
        await manager.SendAsync(new Navigate(CrossSite, new NavigationId(1), server.Url("127.0.0.1", "/fullscreen.html")), timeout.Token);
        await reader.UntilAsync(_ => reader.Completed.Contains(CrossSite) && reader.Seen.Any(m => m is ConsoleMessage { Text: "fullscreen frame ready" }));
        Assert.Single(manager.GetFrameProcessIds(CrossSite));

        // The top-level page, then the frame in it.
        await Click(100, 300);
        await Grant("top fullscreen true");
        await Click(5, 5);
        await Grant("frame fullscreen true");

        // The host leaves fullscreen (its Esc, the window restored): both pages leave it.
        await manager.SendAsync(new ExitFullscreen(CrossSite), timeout.Token);
        await reader.UntilAsync(_ => reader.Seen.Any(m => m is ConsoleMessage { Text: "top fullscreen false" })
            && reader.Seen.Any(m => m is ConsoleMessage { Text: "frame fullscreen false" }));

        // The frame again, then its iframe goes away: the host hears that the page left fullscreen.
        await Click(5, 5);
        await Grant("frame fullscreen true", 2);
        await Click(100, 300);
        Assert.Equal(new FullscreenRequested(CrossSite, false), await reader.UntilAsync(m => m is FullscreenRequested));
        await reader.UntilAsync(_ => manager.GetFrameProcessIds(CrossSite).Length == 0);

        // The top-level page's own request gets the host's answer, not the ended frame.
        await Click(100, 300);
        await Grant("top fullscreen true", 2);
        Assert.DoesNotContain(reader.Seen, m => m is PageCrashed);

        async Task Click(float x, float y)
        {
            await manager.SendAsync(new PointerInput(CrossSite, PointerAction.Down, x, y, MouseButton.Left, MouseButtons.Left, Modifiers.None, 1), timeout.Token);
            await manager.SendAsync(new PointerInput(CrossSite, PointerAction.Up, x, y, MouseButton.Left, MouseButtons.None, Modifiers.None, 2), timeout.Token);
        }

        async Task Grant(string entered, int times = 1)
        {
            Assert.Equal(new FullscreenRequested(CrossSite, true), await reader.UntilAsync(m => m is FullscreenRequested));
            await manager.SendAsync(new FullscreenAnswered(CrossSite, true), timeout.Token);
            await reader.UntilAsync(_ => reader.Seen.Count(m => m is ConsoleMessage { Text: var text } && text == entered) == times);
        }
    }

    [Fact]
    public async Task A_masked_page_masks_its_cross_site_frame_in_the_other_process_and_an_unlisted_page_stays_own()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        await using var server = new TwoSiteServer();
        await using var manager = new RendererProcessManager(HeadlessEngine.RendererPath, ["--no-caret-blink"]);
        await using var reader = new Reader(manager, timeout.Token);
        var own = UserAgents.Own(new UserAgentOptions()).UserAgent;
        var masked = UserAgents.Masked(new UserAgentOptions()).UserAgent;

        // The site 127.0.0.1 is on the list: its page and the localhost iframe (a frame page of its own) are masked (#1274).
        await manager.SendAsync(new CreatePage(CrossSite, 400, 340, 1), timeout.Token);
        await manager.SendAsync(new SetUserAgentMasks(CrossSite, [new("127.0.0.1")]), timeout.Token);
        await manager.SendAsync(new Navigate(CrossSite, new NavigationId(1), server.Url("127.0.0.1", "/page.html?frame=localhost")), timeout.Token);
        await reader.UntilAsync(_ => reader.Completed.Contains(CrossSite) && server.UserAgentsOf("localhost", "/frame.html").Count > 0);
        Assert.Single(manager.GetFrameProcessIds(CrossSite));
        Assert.Equal([masked], server.UserAgentsOf("127.0.0.1", "/page.html"));
        Assert.Equal([masked], server.UserAgentsOf("localhost", "/frame.html"));
        Assert.Contains(reader.Seen, m => m == new UserAgentMaskActive(CrossSite, "127.0.0.1", masked));

        // Without the list: the page and its cross-site frame carry the own identity.
        server.Clear();
        await manager.SendAsync(new CreatePage(SameSite, 400, 340, 1), timeout.Token);
        await manager.SendAsync(new Navigate(SameSite, new NavigationId(1), server.Url("127.0.0.1", "/page.html?frame=localhost")), timeout.Token);
        await reader.UntilAsync(_ => reader.Completed.Contains(SameSite) && server.UserAgentsOf("localhost", "/frame.html").Count > 0);
        Assert.Equal([own], server.UserAgentsOf("127.0.0.1", "/page.html"));
        Assert.Equal([own], server.UserAgentsOf("localhost", "/frame.html"));
    }

    [Fact]
    public async Task A_login_form_in_a_cross_site_iframe_is_found_filled_and_its_submission_reported()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        await using var server = new TwoSiteServer();
        await using var manager = new RendererProcessManager(HeadlessEngine.RendererPath, ["--no-caret-blink"]);
        await using var reader = new Reader(manager, timeout.Token);
        var page = new PageId(5);
        await manager.SendAsync(new CreatePage(page, 400, 340, 1), timeout.Token);
        await manager.SendAsync(new Navigate(page, new NavigationId(1), server.Url("127.0.0.1", "/page.html?frame=localhost&path=/login.html")), timeout.Token);

        // The frame's renderer finds the form (#1392); the host gets it as the top-level page's, under the frame's names.
        var found = (LoginFormsFound)await reader.UntilAsync(m => m is LoginFormsFound { Forms.Length: > 0 });
        Assert.Single(manager.GetFrameProcessIds(page));
        Assert.Equal(page, found.Page);
        var origin = server.Url("localhost", "/").TrimEnd('/');
        Assert.Equal(origin, found.FrameOrigin);
        var form = Assert.Single(found.Forms);
        Assert.StartsWith("p", form.FormId, StringComparison.Ordinal);
        Assert.Equal(new BoxRect(0, 30, 150, 20), Assert.Single(form.Passwords).Bounds);

        // The fill reaches the frame's renderer; a click on its button submits the filled login, reported to the host.
        await manager.SendAsync(new FillLogin(page, form.FormId, origin, "frank", "pw-frank"), timeout.Token);
        await manager.SendAsync(new PointerInput(page, PointerAction.Down, 10, 70, MouseButton.Left, MouseButtons.Left, Modifiers.None, 1), timeout.Token);
        await manager.SendAsync(new PointerInput(page, PointerAction.Up, 10, 70, MouseButton.Left, MouseButtons.None, Modifiers.None, 2), timeout.Token);
        var login = (LoginSubmitted)await reader.UntilAsync(m => m is LoginSubmitted);
        Assert.Equal((page, origin, "frank", "pw-frank"), (login.Page, login.FrameOrigin, login.Username, login.Password));
        Assert.DoesNotContain(reader.Seen.OfType<ConsoleMessage>(), m => m.Text.Contains("pw-frank", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("https://login.example.com/frame", "https://www.example.com", true)]
    [InlineData("http://example.com/frame", "https://example.com", true)]
    [InlineData("http://localhost:5000/login.html", "http://localhost:5000", true)]
    [InlineData("https://example.com/frame", "https://bank.test", false)]
    [InlineData("http://127.0.0.1:5000/frame", "http://localhost:5000", false)]
    [InlineData("https://example.com/frame", "null", false)]
    [InlineData(null, "https://example.com", false)]
    public void A_frame_renderer_s_login_origin_must_be_of_the_site_the_manager_sent_it_to(string? frameUrl, string origin, bool accepted) =>
        // #1392: login messages naming another site are dropped, so a compromised renderer gets no other site's login.
        Assert.Equal(accepted, RendererProcessManager.SameSite(frameUrl, origin));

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

    [Fact]
    public async Task The_performance_figures_of_a_page_include_its_cross_site_frame_as_in_one_process()
    {
        // #1487: the same page with its iframe in its own process (cross-site) and in the page's process (same-site).
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        await using var server = new TwoSiteServer();
        await using var manager = new RendererProcessManager(HeadlessEngine.RendererPath, ["--no-caret-blink"]);
        await using var reader = new Reader(manager, timeout.Token);
        foreach (var (page, frameSite) in ((PageId, string)[])[(CrossSite, "localhost"), (SameSite, "127.0.0.1")])
        {
            await manager.SendAsync(new CreatePage(page, 400, 340, 1), timeout.Token);
            await manager.SendAsync(new Navigate(page, new NavigationId(1), server.Url("127.0.0.1", $"/page.html?frame={frameSite}")), timeout.Token);
        }

        await reader.UntilAsync(_ => new[] { CrossSite, SameSite }.All(page => reader.Completed.Contains(page) && reader.Color(page, 5, 5) == Green));
        Assert.Single(manager.GetFrameProcessIds(CrossSite));

        await manager.SendAsync(new GetPerformanceMetrics(CrossSite, 7), timeout.Token);
        var crossSite = (PerformanceMetricsReported)await reader.UntilAsync(m => m is PerformanceMetricsReported { RequestId: 7 });
        await manager.SendAsync(new GetPerformanceMetrics(SameSite, 8), timeout.Token);
        var sameSite = (PerformanceMetricsReported)await reader.UntilAsync(m => m is PerformanceMetricsReported { RequestId: 8 });

        Assert.Equal(CrossSite, crossSite.Page);
        // Both documents and their nodes, as in one process.
        Assert.Equal(sameSite.Content, crossSite.Content);
        Assert.Equal(2, crossSite.Content.Documents);
        Assert.All([crossSite, sameSite], metrics =>
        {
            Assert.True(metrics.Counters.StyleRecalcs >= 2 && metrics.Counters.Layouts >= 2 && metrics.Counters.StyleMs > 0
                && metrics.Counters.LayoutMs > 0 && metrics.Counters.PaintMs > 0 && metrics.Counters.RasterMs > 0, metrics.Counters.ToString());
            Assert.True(metrics.LastFrame.PaintMs > 0 && metrics.LastFrame.RasterMs > 0, metrics.LastFrame.ToString());
        });
    }

    [Fact]
    public async Task A_cross_site_frame_asks_for_a_permission_with_its_own_origin_only_with_the_allow_attribute()
    {
        // #1504: the localhost frame of a 127.0.0.1 page, in its own process, queries the camera permission; with
        // allow="camera" the host is asked as the top-level page's for the frame's origin and its answer reaches the frame,
        // without it the frame's Permissions Policy refuses it ("denied") and the host is never asked.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        await using var server = new TwoSiteServer();
        await using var manager = new RendererProcessManager(HeadlessEngine.RendererPath, ["--no-caret-blink"]);
        await using var reader = new Reader(manager, timeout.Token);
        var requests = new List<PermissionRequested>();
        var results = new Dictionary<PageId, string>();
        foreach (var (page, query) in ((PageId, string)[])[(CrossSite, "?allow"), (SameSite, "")])
        {
            await manager.SendAsync(new CreatePage(page, 400, 240, 1), timeout.Token);
            await manager.SendAsync(new Navigate(page, new NavigationId(1), server.Url("127.0.0.1", "/permissions.html" + query)), timeout.Token);
            while (!results.ContainsKey(page))
            {
                switch (await reader.UntilAsync(m => m is PermissionRequested
                    || (m is ConsoleMessage { Text: var text } line && line.Page == page && text.StartsWith("permission ", StringComparison.Ordinal))))
                {
                    case PermissionRequested request:
                        requests.Add(request);
                        await manager.SendAsync(new PermissionAnswered(request.Page, request.RequestId, true, [PermissionState.Granted]), timeout.Token);
                        break;
                    case ConsoleMessage line:
                        results[page] = line.Text;
                        break;
                }
            }
        }

        var asked = Assert.Single(requests);
        Assert.Equal((CrossSite, server.Url("localhost", ""), true, PermissionKind.Camera),
            (asked.Page, asked.Origin, asked.Query, asked.Kinds.Single()));
        Assert.Equal("permission granted", results[CrossSite]);
        Assert.Equal("permission denied", results[SameSite]);
    }

    [Fact]
    public async Task A_cross_site_frame_s_camera_shows_as_the_page_s_and_the_host_s_stop_ends_it()
    {
        // #1506: the localhost frame of a 127.0.0.1 page, in its own process, opens the test camera; the host hears the
        // camera as the top-level page's with the frame's origin, and its StopMediaCapture of the page ends the frame's track.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        await using var server = new TwoSiteServer();
        await using var manager = new RendererProcessManager(HeadlessEngine.RendererPath, ["--no-caret-blink"],
            new RendererProcessOptions { FakeCaptureDevices = true });
        await using var reader = new Reader(manager, timeout.Token);
        await manager.SendAsync(new CreatePage(CrossSite, 400, 240, 1), timeout.Token);
        await manager.SendAsync(new Navigate(CrossSite, new NavigationId(1), server.Url("127.0.0.1", "/capture.html")), timeout.Token);

        string? result = null;
        while (result is null)
        {
            switch (await reader.UntilAsync(m => m is PermissionRequested
                || (m is ConsoleMessage { Text: var text } && text.StartsWith("capture ", StringComparison.Ordinal))))
            {
                case PermissionRequested request:
                    Assert.Equal((CrossSite, server.Url("localhost", "")), (request.Page, request.Origin));
                    await manager.SendAsync(new PermissionAnswered(request.Page, request.RequestId, true, [PermissionState.Prompt]), timeout.Token);
                    break;
                case ConsoleMessage line:
                    result = line.Text;
                    break;
            }
        }

        Assert.SkipWhen(result == "capture NotFoundError", "The media process has no test device on this machine (GStreamer is not installed).");
        Assert.Equal("capture live", result);
        var on = (MediaCaptureStateChanged)await reader.UntilAsync(m => m is MediaCaptureStateChanged);
        Assert.Equal(new MediaCaptureStateChanged(CrossSite, server.Url("localhost", ""), true, false), on);

        await manager.SendAsync(new StopMediaCapture(CrossSite), timeout.Token);
        Assert.Equal(new MediaCaptureStateChanged(CrossSite, string.Empty, false, false), await reader.UntilAsync(m => m is MediaCaptureStateChanged));
        Assert.IsType<ConsoleMessage>(await reader.UntilAsync(m => m is ConsoleMessage { Text: "capture ended" }));
    }

    [Fact]
    public async Task Screen_sharing_crosses_the_renderer_and_the_media_process_and_a_cross_site_frame_gets_no_choice()
    {
        // #1515: the 127.0.0.1 page asks the host through the manager (cancelled: NotAllowedError); its localhost frame in its
        // own process gets NotAllowedError without the host hearing of it; then the test screen opens in the media process, the
        // host hears the page share the screen, and its screen-only stop ends the track and lets go of the choice.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        await using var server = new TwoSiteServer();
        await using var manager = new RendererProcessManager(HeadlessEngine.RendererPath, ["--no-caret-blink"],
            new RendererProcessOptions { FakeCaptureDevices = true });
        await using var reader = new Reader(manager, timeout.Token);
        await manager.SendAsync(new CreatePage(CrossSite, 400, 340, 1), timeout.Token);
        await manager.SendAsync(new Navigate(CrossSite, new NavigationId(1), server.Url("127.0.0.1", "/display.html")), timeout.Token);
        await reader.UntilAsync(m => m is ConsoleMessage { Text: "frame ready" });
        var time = 0L;
        async Task Click(float y)
        {
            await manager.SendAsync(new PointerInput(CrossSite, PointerAction.Down, 5, y, MouseButton.Left, MouseButtons.Left, Modifiers.None, ++time), timeout.Token);
            await manager.SendAsync(new PointerInput(CrossSite, PointerAction.Up, 5, y, MouseButton.Left, MouseButtons.None, Modifiers.None, ++time), timeout.Token);
        }

        await Click(300);
        var cancelled = (DisplayCaptureRequested)await reader.UntilAsync(m => m is DisplayCaptureRequested);
        Assert.Equal((CrossSite, server.Url("127.0.0.1", "")), (cancelled.Page, cancelled.Origin));
        await manager.SendAsync(new DisplayCaptureAnswered(CrossSite, cancelled.RequestId, null), timeout.Token);
        await reader.UntilAsync(m => m is ConsoleMessage { Text: "display NotAllowedError" });

        await Click(5);
        await reader.UntilAsync(m => m is ConsoleMessage { Text: "frame display NotAllowedError" });
        Assert.Single(reader.Seen.OfType<DisplayCaptureRequested>());

        await Click(300);
        var asked = (DisplayCaptureRequested)await reader.UntilAsync(m => m is DisplayCaptureRequested);
        await manager.SendAsync(new DisplayCaptureAnswered(CrossSite, asked.RequestId,
            new DisplayCaptureSource(DisplayCaptureSourceKind.Test, DisplaySurface.Window, "Editor", Width: 320, Height: 240)), timeout.Token);
        var result = (ConsoleMessage)await reader.UntilAsync(m => m is ConsoleMessage { Text: var text } && text.StartsWith("display ", StringComparison.Ordinal));
        Assert.SkipWhen(result.Text == "display NotReadableError", "The media process has no test source on this machine (GStreamer is not installed).");
        Assert.Equal("display live window", result.Text);
        Assert.Equal(new MediaCaptureStateChanged(CrossSite, server.Url("127.0.0.1", ""), false, false, Screen: true),
            await reader.UntilAsync(m => m is MediaCaptureStateChanged));

        await manager.SendAsync(new StopMediaCapture(CrossSite, ScreenOnly: true), timeout.Token);
        await reader.UntilAsync(m => m is ConsoleMessage { Text: "display ended" });
        Assert.Equal(new MediaCaptureStateChanged(CrossSite, string.Empty, false, false), await reader.UntilAsync(m => m is MediaCaptureStateChanged));
        Assert.Equal(new DisplayCaptureEnded(CrossSite, asked.RequestId), await reader.UntilAsync(m => m is DisplayCaptureEnded));
    }

    [Theory]
    [InlineData("https://login.example.com", "login.example.com", true)]
    [InlineData("https://login.example.com", "example.com", true)]
    [InlineData("http://localhost:5000", "localhost", true)]
    [InlineData("https://login.example.com", "com", false)]
    [InlineData("https://shop.example.co.uk", "co.uk", false)]
    [InlineData("https://anna.github.io", "github.io", false)]
    [InlineData("https://login.example.com", "bank.test", false)]
    [InlineData("https://login.example.com", "ample.com", false)]
    [InlineData("https://login.example.com", "", false)]
    public void A_frame_renderer_s_webauthn_rp_id_must_be_its_origin_s_host_or_a_registrable_suffix(string origin, string rpId, bool accepted) =>
        // #1426: a WebAuthn request of a frame renderer naming a public suffix or another site's RP ID is refused.
        Assert.Equal(accepted, RendererProcessManager.RpIdOf(origin, rpId));

    private sealed class TwoSiteServer : IAsyncDisposable
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<(string Host, string Path, string UserAgent)> _requests = [];

        /// <summary>The User-Agent headers of the requests for a path at a host, in order.</summary>
        public List<string> UserAgentsOf(string host, string path) =>
            [.. _requests.Where(r => r.Host == host && r.Path == path).Select(r => r.UserAgent)];

        public void Clear() => _requests.Clear();

        /// <summary>The number of requests for a path at a host.</summary>
        public int Count(string host, string path) => _requests.Count(r => r.Host == host && r.Path == path);

        private readonly HttpListener _listener = new();
        private readonly Task _loop;
        private readonly int _port;

        public TwoSiteServer()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            _port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            _listener.Prefixes.Add($"http://127.0.0.1:{_port}/");
            _listener.Prefixes.Add($"http://localhost:{_port}/");
            _listener.Start();
            _loop = Task.Run(ServeAsync);
        }

        public string Url(string host, string path) => $"http://{host}:{_port}{path}";

        public async ValueTask DisposeAsync()
        {
            // Close alone: after Stop, Close removes the prefixes again and so binds the port anew, which fails with "Address
            // already in use" once another test has taken the port.
            _listener.Close();
            await _loop;
        }

        private async Task ServeAsync()
        {
            while (true)
            {
                HttpListenerContext context;
                try
                {
                    context = await _listener.GetContextAsync();
                }
                catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException or InvalidOperationException)
                {
                    return;
                }

                _requests.Enqueue((context.Request.Url!.Host, context.Request.Url.AbsolutePath, context.Request.UserAgent ?? string.Empty));
                var html = context.Request.Url!.AbsolutePath == "/page.html"
                    ? $"""
                      <!DOCTYPE html><html><body style="margin:0;background:#ffffff">
                      <iframe src="{Url(context.Request.QueryString["frame"]!, context.Request.QueryString["path"] ?? "/frame.html")}" style="display:block;border:0;width:360px;height:{context.Request.QueryString["height"] ?? "200"}px"></iframe>
                      <div style="height:140px;background:#0000ff;color:#0000ff">Below the frame</div>
                      </body></html>
                      """
                    : context.Request.Url.AbsolutePath == "/inserting.html"
                    ? $$"""
                      <!DOCTYPE html><html><body style="margin:0;background:#0000ff">
                      <div style="height:340px" onclick="document.querySelector('iframe').remove(); console.log('removed')"></div>
                      <script>
                        onload = () => setTimeout(() => {
                          const frame = document.createElement('iframe');
                          frame.style.cssText = 'display:block;border:0;width:360px;height:200px';
                          frame.onload = () => console.log('frame load');
                          frame.src = '{{Url(context.Request.QueryString["frame"]!, "/frame.html")}}';
                          document.body.prepend(frame);
                        }, 0);
                      </script>
                      </body></html>
                      """
                    : context.Request.Url.AbsolutePath == "/shadow.html"
                    ? $$"""
                      <!DOCTYPE html><html><body style="margin:0;background:#0000ff">
                      <div id="widget" style="padding:20px"></div>
                      <script>
                        const root = document.getElementById('widget').attachShadow({ mode: 'closed' });
                        const frame = document.createElement('iframe');
                        frame.style.cssText = 'display:block;border:0;width:300px;height:100px';
                        frame.onload = () => console.log('frame load', frames.length);
                        frame.src = '{{Url(context.Request.QueryString["frame"]!, "/frame.html")}}';
                        root.appendChild(frame);
                      </script>
                      </body></html>
                      """
                    : context.Request.Url.AbsolutePath == "/policy.html"
                    ? $"""
                      <!DOCTYPE html><html><body style="margin:0">
                      <iframe src="{Url("localhost", "/policy-frame.html")}" allow="fullscreen" style="display:block;border:0;width:360px;height:200px"></iframe>
                      </body></html>
                      """
                    : context.Request.Url.AbsolutePath == "/policy-frame.html"
                    ? $"""
                      <!DOCTYPE html><html><body style="margin:0">{PolicyReport}
                      <iframe src="{Url("127.0.0.1", "/policy-inner.html?allowed")}" allow="fullscreen" style="width:100px;height:50px"></iframe>
                      <iframe src="{Url("127.0.0.1", "/policy-inner.html?plain")}" style="width:100px;height:50px"></iframe>
                      </body></html>
                      """
                    : context.Request.Url.AbsolutePath == "/webauthn.html"
                    ? $"""
                      <!DOCTYPE html><html><body style="margin:0">
                      <iframe src="{Url("localhost", "/webauthn-frame.html")}" {(context.Request.Url.Query == "?allow" ? "allow=\"publickey-credentials-create; publickey-credentials-get\"" : "")} style="display:block;border:0;width:360px;height:200px"></iframe>
                      </body></html>
                      """
                    : context.Request.Url.AbsolutePath == "/webauthn-frame.html"
                    ? "<!DOCTYPE html><html><body style=\"margin:0;height:200px\">" + WebAuthnFrame + "</body></html>"
                    : context.Request.Url.AbsolutePath == "/permissions.html"
                    ? $"""
                      <!DOCTYPE html><html><body style="margin:0">
                      <iframe src="{Url("localhost", "/permissions-frame.html")}" {(context.Request.Url.Query == "?allow" ? "allow=\"camera\"" : "")} style="display:block;border:0;width:360px;height:200px"></iframe>
                      </body></html>
                      """
                    : context.Request.Url.AbsolutePath == "/permissions-frame.html"
                    ? "<!DOCTYPE html><html><body><script>navigator.permissions.query({ name: 'camera' })"
                      + ".then((s) => console.log('permission ' + s.state));</script></body></html>"
                    : context.Request.Url.AbsolutePath == "/capture.html"
                    ? $"""
                      <!DOCTYPE html><html><body style="margin:0">
                      <iframe src="{Url("localhost", "/capture-frame.html")}" allow="camera" style="display:block;border:0;width:360px;height:200px"></iframe>
                      </body></html>
                      """
                    : context.Request.Url.AbsolutePath == "/capture-frame.html"
                    ? "<!DOCTYPE html><html><body><script>navigator.mediaDevices.getUserMedia({ video: true }).then((s) => {"
                      + " s.getVideoTracks()[0].onended = () => console.log('capture ended'); console.log('capture live'); },"
                      + " (e) => console.log('capture ' + e.name));</script></body></html>"
                    : context.Request.Url.AbsolutePath == "/display.html"
                    ? $$"""
                      <!DOCTYPE html><html><body style="margin:0;height:340px">
                      <iframe src="{{Url("localhost", "/display-frame.html")}}" allow="display-capture" style="display:block;border:0;width:360px;height:200px"></iframe>
                      <script>
                        // The clicks below the iframe share the screen.
                        document.body.addEventListener('click', () => navigator.mediaDevices.getDisplayMedia().then((s) => {
                          const t = s.getVideoTracks()[0];
                          t.onended = () => console.log('display ended');
                          console.log('display live ' + t.getSettings().displaySurface);
                        }, (e) => console.log('display ' + e.name)));
                      </script>
                      </body></html>
                      """
                    : context.Request.Url.AbsolutePath == "/display-frame.html"
                    ? """
                      <!DOCTYPE html><html><body style="margin:0;height:200px"><script>
                        document.body.onclick = () => navigator.mediaDevices.getDisplayMedia().then(
                          () => console.log('frame display live'), (e) => console.log('frame display ' + e.name));
                        console.log('frame ready');
                      </script></body></html>
                      """
                    : context.Request.Url.AbsolutePath == "/fullscreen.html"
                    ? $$"""
                      <!DOCTYPE html><html><body style="margin:0;height:340px;background:#0000ff">
                      <iframe id="f" src="{{Url("localhost", "/fullscreen-frame.html")}}" allow="fullscreen" style="display:block;border:0;width:360px;height:200px"></iframe>
                      <script>
                        // The clicks below the iframe: fullscreen, then the iframe goes away, then fullscreen again.
                        let clicks = 0;
                        document.onfullscreenchange = () => console.log('top fullscreen ' + (document.fullscreenElement !== null));
                        document.body.addEventListener('click', () => {
                          if (++clicks === 2) document.getElementById('f').remove();
                          else document.body.requestFullscreen().catch(() => console.log('top fullscreen failed'));
                        });
                      </script>
                      </body></html>
                      """
                    : context.Request.Url.AbsolutePath == "/fullscreen-frame.html"
                    ? """
                      <!DOCTYPE html><html><body style="margin:0;height:200px;background:#00ff00"><script>
                        document.onfullscreenchange = () => console.log('frame fullscreen ' + (document.fullscreenElement !== null));
                        document.body.onclick = () => document.body.requestFullscreen().catch((e) => console.log('frame fullscreen failed ' + e.message));
                        console.log('fullscreen frame ready');
                      </script></body></html>
                      """
                    : context.Request.Url.AbsolutePath == "/broadcast.html"
                    ? """
                      <!DOCTYPE html><html><body><script>
                        const channel = new BroadcastChannel('news');
                        channel.onmessage = (e) => console.log('news ' + e.data.text + ' ' + e.data.list + ' at ' + location.host.split(':')[0]);
                      </script></body></html>
                      """
                    : context.Request.Url.AbsolutePath == "/storage.html"
                    ? """
                      <!DOCTYPE html><html><body><script>
                        addEventListener('storage', (e) => console.log('storage ' + e.key + ' ' + e.oldValue + ' ' + e.newValue + ' ' + new URL(e.url).pathname));
                        function db(then) {
                          const open = indexedDB.open('counter', 1);
                          open.onupgradeneeded = () => open.result.createObjectStore('values');
                          open.onsuccess = () => then(open.result);
                        }
                        function put(value) {
                          db((d) => { const t = d.transaction('values', 'readwrite'); t.objectStore('values').put(value, 'n'); t.oncomplete = () => console.log('idb stored'); });
                        }
                        function get() {
                          db((d) => {
                            const t = d.transaction('values');
                            const q = t.objectStore('values').get('n');
                            q.onsuccess = () => console.log('idb ' + q.result);
                            t.onabort = () => console.log('idb failed');
                          });
                        }
                      </script></body></html>
                      """
                    : context.Request.Url.AbsolutePath == "/idb-busy.html"
                    ? """
                      <!DOCTYPE html><html><body><script>
                        const open = indexedDB.open('counter', 1);
                        open.onupgradeneeded = () => open.result.createObjectStore('values');
                        open.onsuccess = () => {
                          const store = open.result.transaction('values', 'readwrite').objectStore('values');
                          let first = true;
                          const spin = () => {
                            const q = store.get('n');
                            q.onsuccess = () => { if (first) { first = false; console.log('idb busy'); } spin(); };
                          };
                          spin();
                        };
                      </script></body></html>
                      """
                    : context.Request.Url.AbsolutePath == "/policy-inner.html"
                    ? "<!DOCTYPE html><html><body>" + PolicyReport + "</body></html>"
                    : context.Request.Url.AbsolutePath == "/styled.html"
                    ? """
                      <!DOCTYPE html><html><head><link rel="stylesheet" href="/style.css"></head><body style="margin:0;height:200px"></body></html>
                      """
                    : context.Request.Url.AbsolutePath == "/login.html"
                    ? """
                      <!DOCTYPE html><html><body style="margin:0"><style>input,button{position:absolute;left:0;margin:0;box-sizing:border-box;width:150px;height:20px}</style>
                      <form action="/frame.html" method="post"><input name="user" style="top:0"><input name="pass" type="password" style="top:30px">
                      <button style="top:60px">Sign in</button></form></body></html>
                      """
                    : """
                      <!DOCTYPE html><html><body style="margin:0;height:200px;background:#00ff00" onclick="document.body.style.background = '#ff0000'"></body></html>
                      """;
                var css = context.Request.Url.AbsolutePath == "/style.css";
                if (css)
                {
                    // Fresh for ten minutes: a second load takes it from the HTTP cache of its partition (#1431).
                    html = "body { background: #00ff00 }";
                    context.Response.Headers["Cache-Control"] = "max-age=600";
                }

                var body = Encoding.UTF8.GetBytes(html);
                context.Response.ContentType = css ? "text/css" : "text/html; charset=utf-8";
                context.Response.ContentLength64 = body.Length;
                try
                {
                    await context.Response.OutputStream.WriteAsync(body);
                    context.Response.Close();
                }
                catch (Exception exception) when (exception is HttpListenerException or IOException or ObjectDisposedException)
                {
                }
            }
        }
    }

    // The Permissions Policy test's frames log where they are and whether fullscreen and publickey-credentials-get are enabled.
    private const string PolicyReport = """
        <script>console.log('policy ' + location.host.split(':')[0] + (location.search || ' frame') + ' '
          + document.featurePolicy.allowsFeature('fullscreen') + ' ' + document.featurePolicy.allowsFeature('publickey-credentials-get'));</script>
        """;

    // The WebAuthn test's frame (#1426): after a click it registers and signs in, and logs both clientDataJSONs, the public key,
    // the authenticator data and the signature (base64), or the error's name.
    private const string WebAuthnFrame = """
        <script>
        const text = (b) => String.fromCharCode(...new Uint8Array(b));
        const base64 = (b) => btoa(text(b));
        (async () => {
          const clicked = new Promise((resolve) => { document.body.onclick = () => resolve(); });
          console.log('webauthn click');
          await clicked;
          const cred = await navigator.credentials.create({ publicKey: { rp: { name: 'Local' }, user: { id: new Uint8Array([1]), name: 'anna', displayName: 'Anna' },
            challenge: new Uint8Array([9, 9, 9]), pubKeyCredParams: [{ type: 'public-key', alg: -7 }] } });
          const a = await navigator.credentials.get({ publicKey: { challenge: new Uint8Array([7]), allowCredentials: [{ type: 'public-key', id: cred.rawId }] } });
          console.log(['webauthn done', text(cred.response.clientDataJSON), text(a.response.clientDataJSON), base64(cred.response.getPublicKey()),
            base64(a.response.authenticatorData), base64(a.response.signature)].join(' '));
        })().catch((e) => console.log('webauthn failed ' + e.name));
        </script>
        """;

    /// <summary>Reads the manager's messages, keeps every page's last frame and acknowledges it.</summary>
    private sealed class Reader(RendererProcessManager manager, CancellationToken cancellationToken) : IAsyncDisposable
    {
        private readonly IAsyncEnumerator<EngineMessage> _messages = manager.ReadMessagesAsync(cancellationToken).GetAsyncEnumerator(cancellationToken);
        private readonly Dictionary<PageId, (byte[] Pixels, FrameReady Frame)> _frames = [];

        public List<EngineMessage> Seen { get; } = [];

        public HashSet<PageId> Completed { get; } = [];

        public byte[]? Pixels(PageId page) => _frames.TryGetValue(page, out var frame) ? frame.Pixels : null;

        public string? Color(PageId page, int x, int y) =>
            _frames.TryGetValue(page, out var frame) && x < frame.Frame.Width && y < frame.Frame.Height
                ? Convert.ToHexString(frame.Pixels, (y * frame.Frame.Buffer.Stride) + (x * 4), 4)
                : null;

        public byte[] Png(PageId page)
        {
            var (pixels, frame) = _frames[page];
            return PngEncoder.Encode(pixels, frame.Width, frame.Height, frame.Buffer.Stride);
        }

        public async Task<EngineMessage> UntilAsync(Func<EngineMessage, bool> done)
        {
            while (true)
            {
                try
                {
                    if (!await _messages.MoveNextAsync())
                    {
                        throw new InvalidOperationException("The manager's messages ended.");
                    }
                }
                catch (OperationCanceledException exception)
                {
                    throw new TimeoutException($"Timed out after: {string.Join(", ", Seen.TakeLast(15))}", exception);
                }

                var message = _messages.Current;
                Seen.Add(message);
                switch (message)
                {
                    case FrameReady frame:
                        _frames[frame.Page] = (manager.Frames.GetPixels(frame.Buffer).ToArray(), frame);
                        await manager.SendAsync(new FrameAck(frame.Page, frame.FrameId), cancellationToken);
                        break;
                    case LoadStateChanged { State: LoadState.Complete } complete:
                        Completed.Add(complete.Page);
                        break;
                }

                if (done(message))
                {
                    return message;
                }
            }
        }

        public ValueTask DisposeAsync() => _messages.DisposeAsync();
    }
}
