using System.Text;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Net;
using ManagedWebEngine.Script.Jint;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// The Content Security Policy at Core's checkpoints (#1192): local pages with a Content-Security-Policy header, a report-only
/// header or a meta element, served by a fake transport on two origins, run with the real parser and Jint.
/// </summary>
public sealed class CspTests : IAsyncDisposable
{
    private const string Origin = "https://csp.test/";
    private const string Other = "https://other.test/";

    [Fact]
    public async Task A_blocked_inline_script_does_not_run_and_is_a_console_error_while_a_same_origin_script_runs()
    {
        var site = new Site
        {
            [Origin + "index.html"] = Page("<script>console.log('inline ran')</script><script src=\"app.js\"></script>",
                ("Content-Security-Policy", "script-src 'self'")),
            [Origin + "app.js"] = Js("console.log('external ran')"),
        };

        var console = await LoadAsync(site);

        Assert.Equal(
        [
            (ConsoleLevel.Error, "Refused to execute inline script because it violates the following Content Security Policy directive: "
                + "\"script-src 'self'\". Either the 'unsafe-inline' keyword, a hash ('sha256-...'), or a nonce ('nonce-...') is required "
                + "to enable inline execution. Note also that 'script-src-elem' was not explicitly set, so 'script-src' is used as a fallback."),
            (ConsoleLevel.Log, "external ran"),
        ], console.Select(m => (m.Level, m.Text)));
        Assert.Equal(Origin + "index.html", console[0].Source);
    }

    [Fact]
    public async Task A_nonce_allows_its_scripts_and_blocks_the_others_inline_handlers_included()
    {
        var site = new Site
        {
            [Origin + "index.html"] = Page("""
                <script nonce="r4nd0m">console.log('nonce ran'); document.body.dispatchEvent(new Event('click'));</script>
                <script nonce="wrong">console.log('wrong nonce ran')</script>
                <script nonce="r4nd0m" src="https://other.test/lib.js"></script>
                <script src="https://other.test/lib.js"></script>
                """, ("Content-Security-Policy", "script-src 'nonce-r4nd0m'"), bodyAttributes: " onclick=\"console.log('handler ran')\""),
            [Other + "lib.js"] = Js("console.log('lib ran')"),
        };

        var console = await LoadAsync(site);

        var texts = console.Select(m => m.Text).ToList();
        Assert.Contains("nonce ran", texts);
        Assert.Single(texts, "lib ran");
        Assert.DoesNotContain("wrong nonce ran", texts);
        Assert.DoesNotContain("handler ran", texts);
        Assert.Contains(console, m => m.Level == ConsoleLevel.Error && m.Text.StartsWith("Refused to execute inline event handler because", StringComparison.Ordinal));
        Assert.Contains(console, m => m.Level == ConsoleLevel.Error
            && m.Text.StartsWith("Refused to load the script 'https://other.test/lib.js' because", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Eval_and_the_Function_constructor_are_blocked_without_unsafe_eval()
    {
        var site = new Site
        {
            [Origin + "index.html"] = Page("<script src=\"app.js\"></script>", ("Content-Security-Policy", "script-src 'self'")),
            [Origin + "app.js"] = Js("""
                try { eval('1 + 1'); console.log('eval ran'); } catch (e) { console.log(e.name); }
                try { new Function('return 1')(); console.log('Function ran'); } catch (e) { console.log(e.name); }
                """),
        };

        var console = await LoadAsync(site);

        const string refusal = "Refused to evaluate a string as JavaScript because 'unsafe-eval' is not an allowed source of script in the "
            + "following Content Security Policy directive: \"script-src 'self'\".";
        Assert.Equal([refusal, "EvalError", refusal, "EvalError"], console.Select(m => m.Text));
        Assert.Equal(ConsoleLevel.Error, console[0].Level);
    }

    [Fact]
    public async Task An_image_from_another_origin_is_blocked_and_never_requested()
    {
        var site = new Site
        {
            [Origin + "index.html"] = Page("<img src=\"https://other.test/photo.png\"><img src=\"local.png\">",
                ("Content-Security-Policy", "default-src 'self'")),
            // No image is served (404): the test's image decoder decodes nothing, the requests are what counts.
        };

        var console = await LoadAsync(site);

        Assert.Equal(
        [
            "Refused to load the image 'https://other.test/photo.png' because it violates the following Content Security Policy directive: "
            + "\"default-src 'self'\". Note that 'img-src' was not explicitly set, so 'default-src' is used as a fallback.",
        ], console.Select(m => m.Text));
        Assert.Contains(Origin + "local.png", site.Requests);
        Assert.DoesNotContain(Other + "photo.png", site.Requests);
    }

    [Fact]
    public async Task A_report_only_policy_only_logs()
    {
        var site = new Site
        {
            [Origin + "index.html"] = Page("<script>console.log('inline ran')</script><img src=\"https://other.test/photo.png\">",
                ("Content-Security-Policy-Report-Only", "default-src 'self'")),
        };

        var console = await LoadAsync(site);

        Assert.Contains(console, m => m is { Level: ConsoleLevel.Log, Text: "inline ran" });
        Assert.Contains(console, m => m.Level == ConsoleLevel.Error && m.Text.StartsWith("[Report Only] Refused to execute inline script", StringComparison.Ordinal));
        Assert.Contains(console, m => m.Level == ConsoleLevel.Error && m.Text.StartsWith("[Report Only] Refused to load the image 'https://other.test/photo.png'", StringComparison.Ordinal));
        Assert.Contains(Other + "photo.png", site.Requests);
    }

    [Fact]
    public async Task A_meta_policy_in_the_head_applies_and_cannot_set_frame_ancestors()
    {
        var site = new Site
        {
            [Origin + "index.html"] = new(Encoding.UTF8.GetBytes("""
                <!DOCTYPE html><html><head>
                <meta http-equiv="Content-Security-Policy" content="script-src 'none'; frame-ancestors 'none'">
                </head><body><script>console.log('inline ran')</script></body></html>
                """), "text/html; charset=utf-8"),
        };

        var console = await LoadAsync(site);

        Assert.Equal(
        [
            "The Content Security Policy directive 'frame-ancestors' is ignored when delivered via a <meta> element.",
            "Refused to execute inline script because it violates the following Content Security Policy directive: \"script-src 'none'\". "
            + "Either the 'unsafe-inline' keyword, a hash ('sha256-...'), or a nonce ('nonce-...') is required to enable inline execution. "
            + "Note also that 'script-src-elem' was not explicitly set, so 'script-src' is used as a fallback.",
        ], console.Select(m => m.Text));
    }

    [Fact]
    public async Task Connect_src_turns_a_refused_fetch_into_a_network_error_and_a_refused_base_element_is_ignored()
    {
        var site = new Site
        {
            [Origin + "index.html"] = Page("""
                <base href="https://other.test/">
                <img src="pic.png">
                <script nonce="n">
                fetch('https://other.test/data').then(() => console.log('fetched'), () => console.log('fetch failed'));
                </script>
                """, ("Content-Security-Policy", "script-src 'nonce-n'; connect-src 'self'; base-uri 'self'")),
            [Other + "data"] = new([1], "text/plain"),
        };

        var console = await LoadAsync(site, extra: "fetch failed");

        var texts = console.Select(m => m.Text).ToList();
        Assert.Contains("Refused to set the document's base URI to 'https://other.test/' because it violates the following Content Security "
            + "Policy directive: \"base-uri 'self'\".", texts);
        Assert.Contains("Refused to connect to 'https://other.test/data' because it violates the following Content Security Policy "
            + "directive: \"connect-src 'self'\".", texts);
        Assert.Contains("fetch failed", texts);
        Assert.DoesNotContain(Other + "data", site.Requests);
        // The refused base element is ignored: the relative image URL resolves against the document's URL.
        Assert.Contains(Origin + "pic.png", site.Requests);
        Assert.DoesNotContain(Other + "pic.png", site.Requests);
    }

    [Fact]
    public async Task A_srcdoc_frame_inherits_the_parents_policies_and_adds_its_own_meta_policy()
    {
        var site = new Site
        {
            [Origin + "index.html"] = Page("""
                <iframe srcdoc="<head><meta http-equiv='Content-Security-Policy' content=&quot;img-src 'none'&quot;></head><body><img src='in-frame.png'><script>console.log('frame script ran')</script></body>"></iframe>
                <img src="in-page.png">
                """, ("Content-Security-Policy", "script-src 'self'")),
        };

        var console = await LoadAsync(site);

        var texts = console.Select(m => m.Text).ToList();
        Assert.DoesNotContain("frame script ran", texts);
        Assert.Contains(texts, t => t.StartsWith("Refused to execute inline script because", StringComparison.Ordinal));
        Assert.Contains("Refused to load the image 'https://csp.test/in-frame.png' because it violates the following Content Security Policy "
            + "directive: \"img-src 'none'\".", texts);
        Assert.DoesNotContain(Origin + "in-frame.png", site.Requests);
        Assert.Contains(Origin + "in-page.png", site.Requests);
    }

    private IEngineConnection? _connection;

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null)
        {
            await _connection.DisposeAsync();
        }
    }

    private static Resource Page(string body, (string Name, string Value) header, string bodyAttributes = "") =>
        new(Encoding.UTF8.GetBytes($"<!DOCTYPE html><html><body{bodyAttributes}>{body}</body></html>"), "text/html; charset=utf-8", [header]);

    private static Resource Js(string body) => new(Encoding.UTF8.GetBytes(body), "text/javascript");

    /// <summary>
    /// Navigates to index.html and returns the console messages until the page is complete (and, with <paramref name="extra"/>,
    /// until a console message with that text arrived).
    /// </summary>
    private async Task<List<ConsoleMessage>> LoadAsync(Site site, string? extra = null)
    {
        var services = Fakes.Services() with
        {
            Http = site,
            Html = new AngleSharpHtmlParser(),
            Script = new JintScriptEngine(),
        };
        _connection = InProcessEngine.Start(services);
        var page = new PageId(1);
        await _connection.SendAsync(new CreatePage(page, 400, 300, 1), TestContext.Current.CancellationToken);
        await _connection.SendAsync(new Navigate(page, new NavigationId(1), Origin + "index.html"), TestContext.Current.CancellationToken);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var console = new List<ConsoleMessage>();
        var complete = false;
        await foreach (var message in _connection.ReadMessagesAsync(timeout.Token))
        {
            Assert.False(message is EngineFault, (message as EngineFault)?.Message);
            if (message is FrameReady frame)
            {
                await _connection.SendAsync(new FrameAck(page, frame.FrameId), TestContext.Current.CancellationToken);
            }

            if (message is ConsoleMessage line)
            {
                console.Add(line);
            }

            complete |= message is LoadStateChanged { State: LoadState.Complete };
            if (complete && (extra is null || console.Exists(m => m.Text == extra)))
            {
                break;
            }
        }

        return console;
    }

    private sealed record Resource(byte[] Body, string ContentType, IReadOnlyList<(string Name, string Value)>? Headers = null);

    /// <summary>Serves resources by their full URL; anything else is a 404.</summary>
    private sealed class Site : Dictionary<string, Resource>, IHttpTransport
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Requests { get; } = new();

        public Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken)
        {
            Requests.Enqueue(request.Url.Href);
            TryGetValue(request.Url.Href, out var resource);
            var headers = new HeaderList();
            headers.Add("Content-Type", resource?.ContentType ?? "text/plain");
            headers.Add("Access-Control-Allow-Origin", "*");
            foreach (var (name, value) in resource?.Headers ?? [])
            {
                headers.Add(name, value);
            }

            return Task.FromResult(new HttpResponse
            {
                Url = request.Url,
                Status = resource is null ? 404 : 200,
                StatusText = resource is null ? "Not Found" : "OK",
                Headers = headers,
                Protocol = HttpProtocol.Http11,
                Body = new MemoryStream(resource?.Body ?? []),
            });
        }
    }
}
