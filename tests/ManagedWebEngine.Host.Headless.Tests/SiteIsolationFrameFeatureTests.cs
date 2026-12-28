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
/// Site isolation (#1218): what a cross-site frame in its own renderer process gets through the top-level page, with the
/// helpers of <see cref="SiteIsolationTests"/>: the permissions policy (#1425), WebAuthn (#1426), fullscreen (#1507), the
/// user agent mask and login forms. A class of its own so that its tests run beside the other site isolation tests (#1574).
/// </summary>
public sealed class SiteIsolationFrameFeatureTests
{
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
}
