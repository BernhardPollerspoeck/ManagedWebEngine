using System.Text;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Net;
using ManagedWebEngine.Script;
using ManagedWebEngine.Script.Jint;

namespace ManagedWebEngine.Core.Tests;

/// <summary>Script loading and execution order, errors, timers and limits, with local pages served by a fake transport.</summary>
public sealed class ScriptExecutionTests : IAsyncDisposable
{
    private const string Origin = "https://scripts.test/";

    [Fact]
    public async Task Inline_external_defer_and_async_scripts_run_in_order_and_load_states_follow_the_phases()
    {
        var site = new Site
        {
            ["index.html"] = Html("""
                <script>console.log('inline 1')</script>
                <script async src="async.js"></script>
                <script defer src="defer.js"></script>
                <script src="slow.js"></script>
                <script>console.log('inline 2')</script>
                """),
            ["slow.js"] = Js("console.log('blocking external')", delayMs: 200),
            ["defer.js"] = Js("console.log('defer')"),
            ["async.js"] = Js("console.log('async')", delayMs: 600),
        };

        var messages = await LoadAsync(site, until: m => m is LoadStateChanged { State: LoadState.Complete });

        Assert.Equal(["inline 1", "blocking external", "inline 2", "defer", "async"], Texts(messages));
        var order = messages.Select(m => m switch
        {
            ConsoleMessage c => c.Text,
            LoadStateChanged s => s.State.ToString(),
            _ => null,
        }).OfType<string>().ToList();
        Assert.True(order.IndexOf("Interactive") > order.IndexOf("defer"));
        Assert.True(order.IndexOf("Complete") > order.IndexOf("async"));
    }

    [Fact]
    public async Task Syntax_and_runtime_errors_are_console_errors_and_later_scripts_still_run()
    {
        var site = new Site
        {
            ["index.html"] = Html("<script>var = ;</script><script>\nnull.x;</script><script src=\"missing.js\"></script><script>console.log('still running')</script>"),
        };

        var messages = await LoadAsync(site, until: m => m is LoadStateChanged { State: LoadState.Complete });

        // A failed load is reported when the fetch fails, which may be before the inline scripts run.
        var all = messages.OfType<ConsoleMessage>().ToList();
        var loadError = Assert.Single(all, m => m.Text.Contains("missing.js", StringComparison.Ordinal));
        Assert.Equal(ConsoleLevel.Error, loadError.Level);
        var console = all.Where(m => m != loadError).ToList();
        Assert.Equal(3, console.Count);
        Assert.Equal(ConsoleLevel.Error, console[0].Level);
        Assert.StartsWith("Uncaught SyntaxError", console[0].Text, StringComparison.Ordinal);
        Assert.Equal((ConsoleLevel.Error, Origin + "index.html", 2), (console[1].Level, console[1].Source, console[1].Line));
        Assert.StartsWith("Uncaught TypeError", console[1].Text, StringComparison.Ordinal);
        Assert.Equal((ConsoleLevel.Log, "still running"), (console[2].Level, console[2].Text));
    }

    [Fact]
    public async Task Timers_and_microtasks_run_on_the_event_loop_in_order()
    {
        var site = new Site
        {
            ["index.html"] = Html("""
                <script>
                setTimeout(function () { console.log('timeout 300'); }, 300);
                setTimeout(function () {
                  console.log('timeout 0');
                  queueMicrotask(function () { console.log('microtask in timeout'); });
                }, 0);
                var cleared = setTimeout(function () { console.log('cleared'); }, 1);
                clearTimeout(cleared);
                var n = 0;
                var interval = setInterval(function () {
                  n++;
                  console.log('interval ' + n);
                  if (n === 2) { clearInterval(interval); }
                }, 5);
                queueMicrotask(function () { console.log('microtask'); });
                console.log('sync');
                </script>
                """),
        };

        var messages = await LoadAsync(site, until: m => m is ConsoleMessage { Text: "timeout 300" });
        var later = await LoadMoreAsync(TimeSpan.FromMilliseconds(100));

        Assert.Equal(["sync", "microtask", "timeout 0", "microtask in timeout", "interval 1", "interval 2", "timeout 300"],
            Texts(messages));
        Assert.Empty(Texts(later));
    }

    [Fact]
    public async Task An_infinite_loop_is_stopped_by_the_limit_and_the_page_still_renders()
    {
        var site = new Site
        {
            ["index.html"] = Html("<p>text</p><script>while (true) {}</script><script>console.log('after')</script>"),
        };

        var messages = await LoadAsync(site, until: m => m is LoadStateChanged { State: LoadState.Complete },
            new ScriptLimits { Timeout = TimeSpan.FromMilliseconds(300) });
        var frame = await LoadMoreAsync(TimeSpan.FromSeconds(5), stopAt: m => m is FrameReady);

        var console = messages.OfType<ConsoleMessage>().ToList();
        Assert.Equal(2, console.Count);
        Assert.Equal(ConsoleLevel.Error, console[0].Level);
        Assert.Contains("time limit", console[0].Text, StringComparison.Ordinal);
        Assert.Equal("after", console[1].Text);
        Assert.Contains(messages.Concat(frame), m => m is FrameReady);
    }

    [Fact]
    public async Task Modules_are_skipped_with_a_warning_and_nomodule_and_data_blocks_do_not_run()
    {
        var site = new Site
        {
            ["index.html"] = Html("""
                <script type="module">console.log('module')</script>
                <script nomodule>console.log('nomodule')</script>
                <script type="text/plain">console.log('data block')</script>
                <script type="text/javascript">console.log('classic')</script>
                <script language="javascript">console.log('language')</script>
                """),
        };

        var messages = await LoadAsync(site, until: m => m is LoadStateChanged { State: LoadState.Complete });

        var console = messages.OfType<ConsoleMessage>().ToList();
        Assert.Equal(ConsoleLevel.Warn, console[0].Level);
        Assert.Contains("Module scripts are not supported", console[0].Text, StringComparison.Ordinal);
        Assert.Equal(["classic", "language"], console.Skip(1).Select(c => c.Text));
    }

    [Fact]
    public async Task External_scripts_are_decoded_with_the_response_charset_else_the_charset_attribute()
    {
        var latin1 = Encoding.Latin1.GetBytes("console.log('café')");
        var site = new Site
        {
            ["index.html"] = Html("<script src=\"header.js\"></script><script src=\"attribute.js\" charset=\"iso-8859-1\"></script>"),
            ["header.js"] = new Resource(latin1, "text/javascript; charset=iso-8859-1"),
            ["attribute.js"] = new Resource(latin1, "text/javascript"),
        };

        var messages = await LoadAsync(site, until: m => m is LoadStateChanged { State: LoadState.Complete });

        var console = messages.OfType<ConsoleMessage>().ToList();
        Assert.Equal(["café", "café"], console.Select(c => c.Text));
        Assert.Equal(Origin + "header.js", console[0].Source);
        Assert.Equal(1, console[0].Line);
    }

    private IEngineConnection? _connection;

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null)
        {
            await _connection.DisposeAsync();
        }
    }

    private static Resource Html(string body) => new(Encoding.UTF8.GetBytes($"<!DOCTYPE html><html><body>{body}</body></html>"), "text/html; charset=utf-8");

    private static Resource Js(string body, int delayMs = 0) => new(Encoding.UTF8.GetBytes(body), "text/javascript", delayMs);

    private static List<string> Texts(IEnumerable<EngineMessage> messages) =>
        messages.OfType<ConsoleMessage>().Select(m => m.Text).ToList();

    /// <summary>Navigates to index.html of the site and collects the messages (acknowledging frames) until one matches.</summary>
    private async Task<List<EngineMessage>> LoadAsync(Site site, Func<EngineMessage, bool> until, ScriptLimits? limits = null)
    {
        var services = Fakes.Services() with
        {
            Http = site,
            Html = new AngleSharpHtmlParser(),
            Script = new JintScriptEngine(),
            ScriptLimits = limits ?? ScriptLimits.Default,
        };
        _connection = InProcessEngine.Start(services);
        await _connection.SendAsync(new CreatePage(Page, 400, 300, 1), TestContext.Current.CancellationToken);
        await _connection.SendAsync(new Navigate(Page, new NavigationId(1), Origin + "index.html"), TestContext.Current.CancellationToken);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var messages = new List<EngineMessage>();
        await foreach (var message in _connection.ReadMessagesAsync(timeout.Token))
        {
            Assert.IsNotType<EngineFault>(message);
            messages.Add(message);
            await AcknowledgeAsync(message);
            if (until(message))
            {
                return messages;
            }
        }

        return messages;
    }

    /// <summary>The messages of the same page within the time span, or until one matches <paramref name="stopAt"/>.</summary>
    private async Task<List<EngineMessage>> LoadMoreAsync(TimeSpan duration, Func<EngineMessage, bool>? stopAt = null)
    {
        var messages = new List<EngineMessage>();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(duration);
        try
        {
            await foreach (var message in _connection!.ReadMessagesAsync(timeout.Token))
            {
                messages.Add(message);
                await AcknowledgeAsync(message);
                if (stopAt?.Invoke(message) == true)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (!TestContext.Current.CancellationToken.IsCancellationRequested)
        {
        }

        return messages;
    }

    private async Task AcknowledgeAsync(EngineMessage message)
    {
        if (message is FrameReady frame)
        {
            await _connection!.SendAsync(new FrameAck(Page, frame.FrameId), TestContext.Current.CancellationToken);
        }
    }

    private static readonly PageId Page = new(1);

    private sealed record Resource(byte[] Body, string ContentType, int DelayMs = 0);

    /// <summary>Serves the resources below <see cref="Origin"/>; anything else is a 404.</summary>
    private sealed class Site : Dictionary<string, Resource>, IHttpTransport
    {
        public async Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken)
        {
            var path = request.Url.Href[Origin.Length..];
            var found = TryGetValue(path, out var resource);
            if (resource is { DelayMs: > 0 })
            {
                await Task.Delay(resource.DelayMs, cancellationToken);
            }

            var headers = new HeaderList();
            headers.Add("Content-Type", resource?.ContentType ?? "text/plain");
            return new HttpResponse
            {
                Url = request.Url,
                Status = found ? 200 : 404,
                StatusText = found ? "OK" : "Not Found",
                Headers = headers,
                Protocol = HttpProtocol.Http11,
                Body = new MemoryStream(resource?.Body ?? []),
            };
        }
    }
}
