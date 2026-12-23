using ManagedWebEngine.Contracts.Tests.Net;
using ManagedWebEngine.Host;
using ManagedWebEngine.Net.HttpClient;
using Session = ManagedWebEngine.Core.Tests.TextSelectionTests.Session;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// A page in mail mode (#1457), in the process with the real engine and Jint: no realm and noscript shows, no remote request
/// until the host's release (a local server counts them), the report of what was blocked, and links, forms and refreshes that
/// only reach the host.
/// </summary>
public sealed class MailModeTests
{
    private static readonly PageId Page = TextSelectionTests.Page;

    private static string Mail(string server) => $"""
        <link rel="stylesheet" href="{server}/style.css">
        <link rel="icon" href="{server}/favicon.png">
        <link rel="preload" as="image" href="{server}/preload.png">
        <style>@font-face {"{"} font-family: F; src: url({server}/font.woff2) {"}"} body {"{"} font-family: F, sans-serif; background: url({server}/bg.png) {"}"}</style>
        <script>document.title = 'scripts ran';</script>
        <noscript><p>Scripts are off</p></noscript>
        <img src="{server}/logo.png" srcset="{server}/logo2x.png 2x" alt="logo">
        <video poster="{server}/poster.png" width="40" height="30"></video>
        <iframe src="{server}/frame.html"></iframe>
        """;

    // The style sheet and the frame's page answer; everything else is 404 (the test's fake services decode no images or fonts):
    // what counts is that it was requested.
    private static LocalHttpServer Server() => LocalHttpServer.Respond(request => request.Target switch
    {
        "/style.css" => LocalHttpServer.Response("HTTP/1.1 200 OK", "p { color: green }", ("Content-Type", "text/css")),
        "/frame.html" => LocalHttpServer.Response("HTTP/1.1 200 OK", "<p>remote</p>", ("Content-Type", "text/html")),
        _ => LocalHttpServer.Response("HTTP/1.1 404 Not Found", string.Empty),
    });

    [Fact]
    public async Task No_script_runs_noscript_shows_and_the_page_has_no_realm()
    {
        await using var session = await Session.OpenAsync("<script>document.title = 'ran';</script><noscript><p>Scripts are off</p></noscript>",
            scripts: true, content: ContentPolicy.Mail);

        await session.SendAsync(new GetPageText(Page, 1));
        await session.SendAsync(new EvaluateScript(Page, 2, "1 + 1", true, false, null));
        var messages = await session.SyncAsync();

        Assert.Contains("Scripts are off", messages.OfType<PageText>().Single().Text, StringComparison.Ordinal);
        Assert.DoesNotContain(session.Received.OfType<TitleChanged>(), title => title.Title == "ran");
        // Even a tool's evaluation finds no realm: the page cannot make one.
        var evaluated = messages.OfType<ScriptEvaluated>().Single();
        Assert.Null(evaluated.Result);
        Assert.NotNull(evaluated.Exception);
    }

    [Fact]
    public async Task Remote_content_is_not_requested_but_reported_and_loads_after_the_release()
    {
        await using var server = Server();
        var origin = server.Url(string.Empty);
        await using var session = await Session.OpenAsync(Mail(origin), new HttpClientTransport(), scripts: true,
            content: ContentPolicy.Mail);
        await session.SyncAsync();

        Assert.Empty(server.Received);
        var reports = session.Received.OfType<RemoteContentBlocked>().ToList();
        Assert.NotEmpty(reports);
        // One report per task while the number grows, each with the up-to-date count and origins.
        Assert.Equal(reports.Select(r => r.Count).Order(), reports.Select(r => r.Count));
        Assert.Equal(reports.Count, reports.Select(r => r.Count).Distinct().Count());
        Assert.True(reports[^1].Count >= 6, $"{reports[^1].Count} blocked loads");
        Assert.Equal([new BlockedOrigin(origin)], reports[^1].Origins);
        Assert.DoesNotContain(session.Received.OfType<TitleChanged>(), title => title.Title == "scripts ran");

        var before = session.Received.Count;
        await session.SendAsync(new AllowRemoteContent(Page));
        await session.ReadUntilAsync<LoadStateChanged>(m => m.State == LoadState.Complete);
        await session.SyncAsync();

        string[] requested;
        lock (server.Received)
        {
            requested = [.. server.Received.Select(r => r.Target)];
        }

        Assert.Contains("/style.css", requested);
        Assert.Contains("/logo.png", requested);
        Assert.Contains("/bg.png", requested);
        Assert.Contains("/frame.html", requested);
        Assert.Contains("/poster.png", requested);
        Assert.Empty(session.Received.Skip(before).OfType<RemoteContentBlocked>());
    }

    [Fact]
    public async Task A_file_url_of_another_machine_is_remote_content_and_a_local_one_is_not()
    {
        // On Windows file://host/... is a UNC path: loading it would open an SMB connection to the sender.
        await using var session = await Session.OpenAsync(
            "<img src=\"file://tracker.test/share/pixel.png\" alt=a><img src=\"file://localhost/no/such/local.png\" alt=b><img src=\"file:///no/such/local.png\" alt=c>",
            content: ContentPolicy.Mail);
        await session.SyncAsync();

        var report = session.Received.OfType<RemoteContentBlocked>().Last();
        Assert.Equal(1, report.Count);
        Assert.Equal([new BlockedOrigin("file://tracker.test")], report.Origins);
    }

    [Fact]
    public async Task The_hosts_html_ends_the_release_and_blocks_its_remote_images_until_the_next_one()
    {
        await using var server = Server();
        await using var session = await Session.OpenAsync("<p>first</p>", new HttpClientTransport(), scripts: true,
            content: ContentPolicy.Mail);
        await session.SendAsync(new AllowRemoteContent(Page));
        await session.SyncAsync();

        // The host's HTML (#1458), as a mail client shows a mail: the release of the page before does not hold for it.
        await session.SendAsync(new LoadHtml(Page, new NavigationId(2), $"<img src=\"{server.Url("/logo.png")}\" alt=logo>"));
        await session.ReadUntilAsync<LoadStateChanged>(m => m.State == LoadState.Complete && m.Navigation == new NavigationId(2));
        await session.SyncAsync();

        Assert.Empty(server.Received);
        Assert.Equal(1, Assert.Single(session.Received.OfType<RemoteContentBlocked>()).Count);

        await session.SendAsync(new AllowRemoteContent(Page));
        await session.ReadUntilAsync<LoadStateChanged>(m => m.State == LoadState.Complete);
        await session.SyncAsync();
        lock (server.Received)
        {
            Assert.Contains(server.Received, request => request.Target == "/logo.png");
        }
    }

    [Fact]
    public async Task Links_targets_frames_forms_and_refreshes_only_reach_the_host()
    {
        const string html = """
            <style>body{margin:0}*{box-sizing:border-box}.at{position:absolute;display:block;margin:0;width:100px;height:40px}</style>
            <a class="at" style="left:0;top:0" href="https://shop.test/offer">Offer</a>
            <a class="at" style="left:0;top:50px" href="https://shop.test/blank" target="_blank">New window</a>
            <form class="at" style="left:0;top:100px" action="https://shop.test/subscribe" method="post"><input type="hidden" name="q" value="1"><button style="width:100px;height:40px">Go</button></form>
            <iframe class="at" style="left:200px;top:0;width:150px;height:100px;border:0" srcdoc="<body style='margin:0'><a href='https://shop.test/inner' style='display:block;height:40px'>inner</a>"></iframe>
            <iframe class="at" style="left:200px;top:120px;width:50px;height:50px;border:0" srcdoc="<meta http-equiv='refresh' content='0; url=https://shop.test/refresh'>"></iframe>
            """;
        await using var session = await Session.OpenAsync(html, scripts: true, content: ContentPolicy.Mail);

        await session.ClickAsync(20, 20, 1000);
        await session.ClickAsync(20, 70, 2000);
        await session.ClickAsync(20, 120, 3000);
        await session.ClickAsync(220, 20, 4000);
        await session.SyncAsync();

        Assert.Equal(["https://shop.test/offer", "https://shop.test/blank", "https://shop.test/inner"],
            session.Received.OfType<LinkClicked>().Select(link => link.Url));
        var form = Assert.Single(session.Received.OfType<FormSubmitted>());
        Assert.Equal(("https://shop.test/subscribe", "POST"), (form.Url, form.Method));
        Assert.Equal(new NavigationRequested(Page, "https://shop.test/refresh", true), Assert.Single(session.Received.OfType<NavigationRequested>()));
        Assert.Empty(session.Received.OfType<NewWindowRequested>());
        // The engine navigated nothing itself: no frame and no page left its first document.
        Assert.DoesNotContain(session.Received.OfType<NavigationStarted>(), started => started.Url.StartsWith("https://shop.test", StringComparison.Ordinal));
    }
}
