using ManagedWebEngine.Compositor;
using System.Collections.Concurrent;
using System.Text;
using ManagedWebEngine.Css.AngleSharp;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Layout.Block;
using ManagedWebEngine.Layout.Inline;
using ManagedWebEngine.Layout.Paint;
using ManagedWebEngine.Net;
using ManagedWebEngine.Net.Cookies;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Paint.Skia;
using ManagedWebEngine.Script.Jint;
using ManagedWebEngine.Text.HarfBuzz;
using ManagedWebEngine.Text.Unicode;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// iframes as nested browsing contexts, end to end through the engine's messages with the real parser, style engine, layout
/// and paint: nested load states, navigation inside an iframe, input routing and scrolling per frame, sandboxed scripts.
/// </summary>
public sealed class FrameTests : IAsyncDisposable
{
    private const string Origin = "https://frames.test/";
    private static readonly PageId Page = new(1);

    // A green 300×150 iframe without border at the top left; its document is 100 px red, then green.
    private const string FramedIndex = "<body style=\"margin:0\"><iframe src=\"frame.html\" style=\"display:block;border:0;width:300px;height:150px\"></iframe>"
        + "<div style=\"height:3000px\"></div></body>";

    private readonly Site _site = new();
    private readonly RecordingCookies _cookies = new();
    private IEngineConnection? _connection;
    private IAsyncEnumerator<EngineMessage>? _messages;

    [Fact]
    public async Task The_top_level_Complete_waits_for_nested_iframes_and_only_the_top_level_navigation_is_reported()
    {
        _site["index.html"] = Html("<iframe src=\"outer.html\"></iframe>");
        _site["outer.html"] = Html("<iframe src=\"inner.html\"></iframe>");
        _site["inner.html"] = Html("<p>inner</p>", delayMs: 400);

        var messages = await OpenAsync(until: m => m is LoadStateChanged { State: LoadState.Complete });

        Assert.Contains("inner.html", _site.Served);
        Assert.Single(messages, m => m is NavigationStarted);
        Assert.Single(messages, m => m is NavigationCommitted);
        Assert.Equal([LoadState.Loading, LoadState.Interactive, LoadState.Complete],
            messages.OfType<LoadStateChanged>().Select(m => m.State));
    }

    [Fact]
    public async Task With_site_isolation_a_cross_site_iframe_is_a_remote_frame_and_a_same_site_one_loads_in_the_process()
    {
        // other.test is another site; www.frames.test is the same site as frames.test; a srcdoc document belongs to the
        // document around it, so its iframe of third.test is cross-site too.
        _site["index.html"] = Html("<body style=\"margin:0;padding:20px 0 0 10px\">"
            + "<iframe src=\"https://other.test/frame.html\" style=\"display:block;border:0;width:300px;height:150px\"></iframe>"
            + "<iframe src=\"frame.html\" style=\"display:block;border:0;width:300px;height:50px\"></iframe>"
            + "<iframe srcdoc=\"<iframe src='https://www.frames.test/www.html'></iframe><iframe src='https://third.test/y.html'></iframe>\"></iframe></body>");
        _site["frame.html"] = Html("<p>same site</p>");
        var remote = new Dictionary<int, RemoteFrameChanged>();

        var opened = await OpenAsync(until: m =>
        {
            if (m is RemoteFrameChanged changed)
            {
                remote[changed.Frame] = changed;
            }

            return remote.Count == 2;
        }, siteIsolation: true);

        Assert.Equal(["https://other.test/frame.html", "https://third.test/y.html"], remote.Values.Select(r => r.Url).Order());
        var other = remote.Values.Single(r => r.Url.Contains("other.test", StringComparison.Ordinal));
        Assert.Equal((10f, 20f, 300f, 150f), (other.X, other.Y, other.Width, other.Height));
        Assert.Equal((10f, 20f, 300f, 150f), (other.ClipX, other.ClipY, other.ClipWidth, other.ClipHeight));
        Assert.DoesNotContain(opened, m => m is LoadStateChanged { State: LoadState.Complete });

        // The same-site iframes load in the process; Complete waits until the process manager says the remote frames loaded.
        foreach (var frame in remote.Keys)
        {
            await _connection!.SendAsync(new RemoteFrameStateChanged(Page, frame, RemoteFrameState.Loaded), TestContext.Current.CancellationToken);
        }

        await ReadUntilAsync(m => m is LoadStateChanged { State: LoadState.Complete });
        Assert.Contains("frame.html", _site.Served);
        Assert.Contains(_site.Served, path => path.EndsWith("www.html", StringComparison.Ordinal));

        // A click inside the remote frame goes to it, moved into its viewport; the keys follow it.
        var click = await ClickAsync(50, 60, until: m => m is RemoteFramePointer { Action: PointerAction.Up });
        var down = Assert.Single(click.OfType<RemoteFramePointer>(), p => p.Action == PointerAction.Down);
        Assert.Equal((other.Frame, 40f, 40f), (down.Frame, down.X, down.Y));
        var key = await SendUntilAsync(new KeyInput(Page, KeyAction.Down, "a", "KeyA", Modifiers.None, false, 0), m => m is RemoteFrameKey);
        Assert.Equal(other.Frame, ((RemoteFrameKey)key[^1]).Frame);

        // Its process died: the page shows the crashed frame in its own process, and the remote frame is gone.
        var crashed = await SendUntilAsync(new RemoteFrameStateChanged(Page, other.Frame, RemoteFrameState.Crashed),
            m => m is RemoteFrameRemoved removed && removed.Frame == other.Frame);
        Assert.NotEmpty(crashed);
    }

    [Fact]
    public async Task With_site_isolation_an_http_iframe_of_an_https_page_is_blocked_as_mixed_content_and_not_a_remote_frame()
    {
        // An http iframe is of another site than the https page (the schemes differ); it must not escape the mixed content
        // check by going to a process of its own, which would load it like a top-level navigation.
        _site["index.html"] = Html("<iframe src=\"http://plain.test/insecure.html\"></iframe>"
            + "<iframe src=\"https://other.test/frame.html\"></iframe>");
        var remote = new List<RemoteFrameChanged>();
        ConsoleMessage? error = null;

        await OpenAsync(until: m =>
        {
            if (m is RemoteFrameChanged changed)
            {
                remote.Add(changed);
            }

            if (m is ConsoleMessage { Level: ConsoleLevel.Error } console && console.Text.Contains("Mixed Content", StringComparison.Ordinal))
            {
                error = console;
            }

            return remote.Count > 0 && error is not null;
        }, siteIsolation: true);

        Assert.Equal(["https://other.test/frame.html"], remote.Select(r => r.Url).Distinct());
        Assert.Contains("http://plain.test/insecure.html", error!.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(_site.Served, path => path.Contains("insecure", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_link_in_an_iframe_navigates_the_iframe_and_a_link_with_target_top_reaches_the_host()
    {
        _site["index.html"] = Html(FramedIndex);
        _site["frame.html"] = Html("<body style=\"margin:0\"><a href=\"second.html\" style=\"display:block;height:50px\">self</a>"
            + "<a href=\"other.html\" target=\"_top\" style=\"display:block;height:50px\">top</a></body>");
        _site["second.html"] = Html("<p>second</p>");
        await OpenAsync(until: m => m is LoadStateChanged { State: LoadState.Complete });

        var toTop = await ClickAsync(10, 70, until: m => m is LinkClicked);
        Assert.Equal(Origin + "other.html", Assert.IsType<LinkClicked>(toTop[^1]).Url);

        var inFrame = await ClickAsync(10, 10, until: m => m is FrameReady && _site.Served.Contains("second.html"));
        Assert.DoesNotContain(inFrame, m => m is LinkClicked or NavigationStarted);
        Assert.Contains("second.html", _site.Served);
    }

    [Fact]
    public async Task The_pointer_reaches_the_innermost_frame_through_hit_testing()
    {
        _site["index.html"] = Html(FramedIndex);
        _site["frame.html"] = Html("<body style=\"margin:0\"><div style=\"height:60px\"></div>"
            + "<a href=\"x.html\" style=\"display:block;height:40px\">link</a></body>");
        await OpenAsync(until: m => m is LoadStateChanged { State: LoadState.Complete });

        var over = await SendUntilAsync(new PointerInput(Page, PointerAction.Move, 20, 80, MouseButton.Left, MouseButtons.None, Modifiers.None, 0),
            m => m is CursorChanged);
        Assert.Equal(CursorKind.Pointer, Assert.IsType<CursorChanged>(over[^1]).Cursor);

        var outside = await SendUntilAsync(new PointerInput(Page, PointerAction.Move, 20, 300, MouseButton.Left, MouseButtons.None, Modifiers.None, 0),
            m => m is CursorChanged);
        Assert.Equal(CursorKind.Default, Assert.IsType<CursorChanged>(outside[^1]).Cursor);
    }

    [Fact]
    public async Task The_wheel_scrolls_the_frame_under_the_pointer_and_each_frame_keeps_its_own_scroll_position()
    {
        _site["index.html"] = Html(FramedIndex);
        _site["frame.html"] = Html("<body style=\"margin:0\"><div style=\"height:100px;background:#f00\"></div>"
            + "<div style=\"height:2000px;background:#0f0\"></div></body>");
        await OpenAsync(until: m => m is LoadStateChanged { State: LoadState.Complete });
        var before = await NextFrameAsync();
        Assert.Equal((255, 0, 0), before);

        // Over the iframe: the iframe scrolls, the top-level page does not.
        var scrolled = await SendUntilAsync(new WheelInput(Page, 10, 10, 0, 120, WheelDeltaMode.Pixel, Modifiers.None, 0), m => m is FrameReady);
        Assert.DoesNotContain(scrolled, m => m is ScrollPositionChanged);
        Assert.Equal((0, 255, 0), PixelOf((FrameReady)scrolled[^1], 10, 10));
        await AcknowledgeAsync(scrolled[^1]);

        // Outside the iframe: the top-level page scrolls.
        var top = await SendUntilAsync(new WheelInput(Page, 10, 250, 0, 40, WheelDeltaMode.Pixel, Modifiers.None, 0),
            m => m is ScrollPositionChanged);
        Assert.Equal(40, Assert.IsType<ScrollPositionChanged>(top[^1]).Y);
    }

    [Fact]
    public async Task Each_frame_has_its_own_selection_and_focus_and_copy_takes_the_focused_frame()
    {
        _site["index.html"] = Html("<body style=\"margin:0\"><iframe src=\"frame.html\" style=\"display:block;border:0;width:300px;height:150px\"></iframe>"
            + "<p>outside text</p></body>");
        _site["frame.html"] = Html("<body style=\"margin:0\"><p style=\"margin:0\">framed words</p></body>");
        await OpenAsync(until: m => m is LoadStateChanged { State: LoadState.Complete });

        await ClickAsync(5, 5, until: m => m is FrameReady);
        await _connection!.SendAsync(new KeyInput(Page, KeyAction.Down, "a", "KeyA", Modifiers.Control, false, 0), TestContext.Current.CancellationToken);
        var copied = await SendUntilAsync(new KeyInput(Page, KeyAction.Down, "c", "KeyC", Modifiers.Control, false, 0),
            m => m is CopyToClipboard);

        Assert.Equal("framed words", Assert.IsType<CopyToClipboard>(copied[^1]).Text.Trim());
    }

    [Theory]
    [InlineData("display:none")]
    [InlineData("width:0;height:0;border:0")]
    public async Task An_iframe_without_a_content_box_loads_but_asks_for_no_more_frames(string style)
    {
        _site["index.html"] = Html($"<p>page</p><iframe src=\"frame.html\" style=\"{style}\"></iframe>");
        _site["frame.html"] = Html("<p>hidden frame</p>");
        await OpenAsync(until: m => m is LoadStateChanged { State: LoadState.Complete });

        var later = await ReadForAsync(TimeSpan.FromSeconds(1));

        Assert.Contains("frame.html", _site.Served);
        // At most the frame that shows Complete, then the page rests.
        Assert.True(later.Count(m => m is FrameReady) <= 1, $"{later.Count(m => m is FrameReady)} frames after Complete");
    }

    [Fact]
    public async Task The_width_and_height_attributes_size_the_iframe()
    {
        _site["index.html"] = Html("<body style=\"margin:0\"><iframe src=\"frame.html\" width=\"120\" height=\"60\" style=\"display:block;border:0\"></iframe></body>");
        _site["frame.html"] = Html("<body style=\"margin:0;background:#0f0\"><div style=\"height:400px\"></div></body>");
        await OpenAsync(until: m => m is LoadStateChanged { State: LoadState.Complete });

        var frame = (FrameReady)(await ReadUntilAsync(m => m is FrameReady, acknowledgeLast: false))[^1];

        Assert.Equal((0, 255, 0), PixelOf(frame, 115, 55));
        // Outside the 120×60 box (a default 300×150 iframe would still be green there).
        Assert.NotEqual((0, 255, 0), PixelOf(frame, 125, 10));
        Assert.NotEqual((0, 255, 0), PixelOf(frame, 10, 65));
    }

    [Fact]
    public async Task Requests_of_an_iframe_use_the_top_level_document_as_the_site_for_cookies()
    {
        _site["index.html"] = Html("<iframe src=\"frame.html\"></iframe><iframe srcdoc=\"<link rel=stylesheet href=srcdoc.css>\"></iframe>");
        _site["frame.html"] = Html("<link rel=\"stylesheet\" href=\"frame.css\"><p>frame</p>");
        _site["frame.css"] = new Resource([], "text/css");
        _site["srcdoc.css"] = new Resource([], "text/css");
        await OpenAsync(until: m => m is LoadStateChanged { State: LoadState.Complete });

        var top = Origin + "index.html";
        Assert.Equal(CookieContext.Navigation, _cookies.ContextOf(top));
        Assert.Equal(new CookieContext(Url.TryParse(top, null, out var topUrl) ? topUrl : null, false), _cookies.ContextOf(Origin + "frame.html"));
        Assert.Equal(topUrl, _cookies.ContextOf(Origin + "frame.css").SiteForCookies);
        Assert.False(_cookies.ContextOf(Origin + "frame.css").IsTopLevelNavigation);
        Assert.Equal(topUrl, _cookies.ContextOf(Origin + "srcdoc.css").SiteForCookies);
    }

    [Fact]
    public async Task A_page_that_frames_itself_is_not_loaded_again_inside_itself()
    {
        _site["index.html"] = Html("<iframe src=\"index.html\"></iframe><iframe src=\"index.html#again\"></iframe>");

        await OpenAsync(until: m => m is LoadStateChanged { State: LoadState.Complete });

        Assert.Equal(1, _site.Served.Count(path => path.StartsWith("index.html", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Scripts_are_off_in_a_sandboxed_iframe_unless_it_allows_scripts()
    {
        _site["index.html"] = Html("<iframe sandbox srcdoc=\"<script>console.log('sandboxed')</script>\"></iframe>"
            + "<iframe sandbox=\"allow-scripts\" srcdoc=\"<script>console.log('allowed')</script>\"></iframe>"
            + "<iframe src=\"plain.html\"></iframe>");
        _site["plain.html"] = Html("<script>console.log('plain')</script>");

        var messages = await OpenAsync(until: m => m is LoadStateChanged { State: LoadState.Complete });

        var console = messages.OfType<ConsoleMessage>().Select(m => m.Text).Order().ToList();
        Assert.Equal(["allowed", "plain"], console);
    }

    [Fact]
    public async Task Noscript_is_raw_text_without_a_box_where_scripts_run_and_markup_with_parseHTMLUnsafe()
    {
        // #1400: the document runs scripts, so its noscript holds one text node and generates no box, and innerHTML keeps its
        // markup as text; a Document.parseHTMLUnsafe document parses it as elements, as before (the sandboxed frame: DeclarativeRefreshTests).
        _site["index.html"] = Html("<noscript><p>JS off</p></noscript>"
            + "<div id=\"host\"></div><script>"
            + "addEventListener('load', () => {"
            + "  const top = document.querySelector('noscript');"
            + "  console.log('top', top.childNodes.length, top.firstChild.nodeType, top.firstChild.data, top.getClientRects().length);"
            + "  const parsed = Document.parseHTMLUnsafe('<body><noscript><p>JS off</p></noscript>').querySelector('noscript');"
            + "  console.log('parseHTMLUnsafe', parsed.firstElementChild.localName);"
            + "  const host = document.getElementById('host');"
            + "  host.innerHTML = '<noscript><b>a &amp; b</b></noscript>';"
            + "  const inner = host.firstChild;"
            + "  console.log('inner', inner.childNodes.length, inner.firstChild.data, inner.innerHTML, host.innerHTML);"
            + "  inner.innerHTML = '<i>x</i>';"
            + "  console.log('set', inner.childNodes.length, inner.firstChild.nodeType, inner.innerHTML);"
            + "});</script>");

        var messages = await OpenAsync(until: m => m is LoadStateChanged { State: LoadState.Complete });

        var console = messages.OfType<ConsoleMessage>().Select(m => m.Text).ToList();
        Assert.Equal([
            "top 1 3 <p>JS off</p> 0",
            "parseHTMLUnsafe p",
            "inner 1 <b>a &amp; b</b> <b>a &amp; b</b> <noscript><b>a &amp; b</b></noscript>",
            "set 1 3 <i>x</i>",
        ], console);
    }

    [Fact]
    public async Task Iframes_a_script_inserts_load_and_fire_load_at_the_element_once_and_parsed_ones_before_the_window_load()
    {
        // #1380: appended with src, with srcdoc, through innerHTML and insertAdjacentHTML, and inside an appended subtree; the
        // parsed iframe fires load at the element after its document's load and before the page's window load.
        _site["index.html"] = Html("<iframe id=\"parsed\" src=\"child.html\" onload=\"console.log('parsed load', this.contentDocument.body.textContent)\"></iframe>"
            + "<div id=\"host\"></div><script>"
            + "addEventListener('load', () => console.log('window load'));"
            + "const report = (name, frame) => { let count = 0;"
            + "  frame.onload = () => console.log(name, 'onload', ++count, frame.contentDocument.body.textContent, frame.contentWindow !== null && frame.contentWindow.parent === window);"
            + "  frame.addEventListener('load', () => console.log(name, 'listener')); };"
            + "const appended = document.createElement('iframe'); appended.src = 'child.html'; report('appended', appended); document.body.appendChild(appended);"
            + "const srcdoc = document.createElement('iframe'); srcdoc.srcdoc = '<p>from srcdoc</p>'; report('srcdoc', srcdoc); document.body.insertBefore(srcdoc, document.body.firstChild);"
            + "document.getElementById('host').innerHTML = '<iframe src=\"child.html\"></iframe>'; report('inner', document.querySelector('#host iframe'));"
            + "document.body.insertAdjacentHTML('beforeend', '<iframe srcdoc=\"<p>adjacent</p>\"></iframe>'); report('adjacent', document.body.lastElementChild);"
            + "const wrap = document.createElement('div'); wrap.innerHTML = '<span><iframe src=\"child.html\"></iframe></span>'; report('subtree', wrap.querySelector('iframe')); document.body.appendChild(wrap);"
            + "</script>");
        _site["child.html"] = Html("<p>child</p>", delayMs: 200);

        var messages = await OpenAsync(until: m => m is LoadStateChanged { State: LoadState.Complete });

        var console = messages.OfType<ConsoleMessage>().Select(m => m.Text).ToList();
        Assert.Contains("parsed load child", console);
        foreach (var (name, text) in new[] { ("appended", "child"), ("srcdoc", "from srcdoc"), ("inner", "child"), ("adjacent", "adjacent"), ("subtree", "child") })
        {
            Assert.Equal([$"{name} onload 1 {text} true"], console.Where(line => line.StartsWith(name + " onload", StringComparison.Ordinal)));
            Assert.Single(console, $"{name} listener");
            Assert.True(console.IndexOf($"{name} onload 1 {text} true") < console.IndexOf("window load"), name);
        }

        Assert.True(console.IndexOf("parsed load child") < console.IndexOf("window load"));
    }

    [Fact]
    public async Task An_iframe_without_src_navigates_when_a_script_sets_src_again_and_again_and_srcdoc_wins()
    {
        // Speedometer's pattern (#1380): the frame is appended without src, gets onload and then src; every change navigates
        // again; a srcdoc wins over src.
        _site["index.html"] = Html("<script>"
            + "const frame = document.createElement('iframe'); document.body.appendChild(frame);"
            + "addEventListener('load', () => { let step = 0;"
            + "  frame.onload = () => { step++; console.log('load', step, frame.contentDocument.body.textContent);"
            + "    if (step === 1) frame.src = 'second.html';"
            + "    else if (step === 2) frame.srcdoc = '<p>srcdoc</p>';"
            + "    else if (step === 3) { frame.src = 'first.html'; frame.removeAttribute('srcdoc'); } };"
            + "  frame.src = 'first.html'; });"
            + "</script>");
        _site["first.html"] = Html("<p>first</p>");
        _site["second.html"] = Html("<p>second</p>");

        var messages = await OpenAsync(until: m => m is ConsoleMessage { Text: "load 4 first" });

        Assert.Equal(["load 1 first", "load 2 second", "load 3 srcdoc", "load 4 first"],
            messages.OfType<ConsoleMessage>().Select(m => m.Text));
    }

    [Fact]
    public async Task Removing_an_iframe_ends_its_scripts_and_timers_and_the_load_wait_and_inserting_it_again_loads_it_again()
    {
        // #1380: the frame's interval stops, its window reports closed, contentWindow is null; a removed slow frame does not
        // hold the page's Complete; the same element inserted again gets a new context that loads.
        _site["index.html"] = Html("<iframe id=\"ticking\" src=\"tick.html\"></iframe><iframe id=\"slow\" src=\"slow.html\"></iframe><script>"
            + "document.getElementById('slow').remove();"
            + "const frame = document.getElementById('ticking');"
            + "onmessage = (e) => { if (e.data !== 'ticked') return; onmessage = null;"
            + "  const old = frame.contentWindow; frame.remove(); console.log('removed', frame.contentWindow, old.closed, frames.length);"
            + "  setTimeout(() => { console.log('reinsert'); frame.onload = () => console.log('reloaded', frame.contentWindow !== old, old.closed);"
            + "    document.body.appendChild(frame); }, 200); };"
            + "</script>");
        _site["tick.html"] = Html("<script>let n = 0; setInterval(() => { console.log('tick'); if (++n === 2) parent.postMessage('ticked', '*'); }, 20);</script>");
        _site["slow.html"] = Html("<p>slow</p>", delayMs: 30_000);

        await OpenAsync(until: m => m is LoadStateChanged { State: LoadState.Complete });
        var messages = await ReadUntilAsync(m => m is ConsoleMessage { Text: "reloaded true true" });

        var console = messages.OfType<ConsoleMessage>().Select(m => m.Text).ToList();
        Assert.Contains("removed null true 0", console);
        var removed = console.IndexOf("removed null true 0");
        var reinserted = console.IndexOf("reinsert");
        Assert.DoesNotContain("tick", console[(removed + 1)..reinserted]);
        Assert.Equal(2, _site.Served.Count(path => path == "tick.html"));
    }

    [Fact]
    public async Task Sandbox_csp_frame_src_mixed_content_and_the_nesting_limit_apply_to_iframes_a_script_inserts()
    {
        _site["index.html"] = Html("<head><meta http-equiv=\"Content-Security-Policy\" content=\"frame-src 'self' http://plain.test\"></head><body><script>"
            + "const add = (html) => document.body.insertAdjacentHTML('beforeend', html);"
            + "add('<iframe sandbox srcdoc=\"<script>console.log(`sandboxed`)</scr' + 'ipt>\"></iframe>');"
            + "add('<iframe sandbox=\"allow-scripts\" srcdoc=\"<script>console.log(`allowed`)</scr' + 'ipt>\"></iframe>');"
            + "const refused = document.createElement('iframe'); refused.src = 'https://other.test/refused.html'; document.body.appendChild(refused);"
            + "add('<iframe src=\"http://plain.test/insecure.html\"></iframe>');"
            + "add('<iframe id=\"nest\" src=\"nest.html\"></iframe>');"
            + "</script></body>");
        // Every nested document inserts one more frame of itself (an about:srcdoc is never refused as a frame of its own URL).
        _site["nest.html"] = Html("<script>console.log('nested');"
            + "const f = document.createElement('iframe'); f.srcdoc = '<script src=\"https://frames.test/nest.js\"></scr' + 'ipt>'; document.body.appendChild(f);</script>");
        _site["nest.js"] = new(Encoding.UTF8.GetBytes("console.log('nested'); const f = document.createElement('iframe'); f.srcdoc = '<script src=\"https://frames.test/nest.js\"></scr' + 'ipt>'; document.body.appendChild(f);"),
            "text/javascript");

        var messages = await OpenAsync(until: m => m is LoadStateChanged { State: LoadState.Complete });

        var console = messages.OfType<ConsoleMessage>().Select(m => m.Text).ToList();
        Assert.Contains("allowed", console);
        Assert.DoesNotContain("sandboxed", console);
        Assert.DoesNotContain(_site.Served, path => path.Contains("refused", StringComparison.Ordinal) || path.Contains("insecure", StringComparison.Ordinal));
        Assert.Contains(console, line => line.Contains("http://plain.test/insecure.html", StringComparison.Ordinal) && line.Contains("Mixed Content", StringComparison.Ordinal));
        // The top-level document is depth 0, its frames depth 1; the nesting stops at the engine's limit of 8.
        Assert.Equal(BrowsingContext.MaxDepth, console.Count(line => line == "nested"));
    }

    [Fact]
    public async Task With_site_isolation_a_cross_site_iframe_a_script_inserts_is_a_remote_frame_fires_load_and_ends_when_removed()
    {
        _site["index.html"] = Html("<script>"
            + "const frame = document.createElement('iframe'); frame.style.cssText = 'display:block;border:0;width:300px;height:150px';"
            + "frame.onload = () => { console.log('remote load'); frame.src = 'same.html'; frame.onload = () => { console.log('same load', frame.contentDocument.body.textContent);"
            + "  frame.onload = () => { console.log('remote again'); frame.remove(); }; frame.src = 'https://other.test/b.html'; }; };"
            + "frame.src = 'https://other.test/a.html'; document.body.appendChild(frame);"
            + "</script>");
        _site["same.html"] = Html("<p>same site</p>");
        var remote = new List<RemoteFrameChanged>();
        var removed = new List<RemoteFrameRemoved>();

        bool Record(EngineMessage m)
        {
            if (m is RemoteFrameChanged changed)
            {
                remote.Add(changed);
            }

            if (m is RemoteFrameRemoved gone)
            {
                removed.Add(gone);
            }

            return false;
        }

        await OpenAsync(until: m => Record(m) || remote.Count > 0, siteIsolation: true);
        var first = remote[0];
        Assert.Equal("https://other.test/a.html", first.Url);
        await _connection!.SendAsync(new RemoteFrameStateChanged(Page, first.Frame, RemoteFrameState.Loaded), TestContext.Current.CancellationToken);

        // Loaded: load fires at the element; re-pointed to the same site, the remote frame goes and the document loads here.
        var messages = await ReadUntilAsync(m => Record(m) || m is ConsoleMessage { Text: "same load same site" });
        Assert.Contains(messages, m => m is ConsoleMessage { Text: "remote load" });
        Assert.Contains(removed, r => r.Frame == first.Frame);

        // Re-pointed cross-site again: a new remote frame, whose load removes the iframe and so the remote frame.
        await ReadUntilAsync(m => Record(m) || remote.Any(r => r.Frame != first.Frame));
        var second = remote.First(r => r.Frame != first.Frame);
        Assert.Equal("https://other.test/b.html", second.Url);
        await _connection!.SendAsync(new RemoteFrameStateChanged(Page, second.Frame, RemoteFrameState.Loaded), TestContext.Current.CancellationToken);
        await ReadUntilAsync(m => Record(m) || removed.Any(r => r.Frame == second.Frame));
    }

    [Fact]
    public async Task An_inserted_iframe_has_its_initial_about_blank_document_at_once_which_a_script_fills_and_its_src_replaces()
    {
        // #1381: a parsed iframe's document is there for the script after it; an appended iframe without src is written at once,
        // keeps what was written and fires load once; one with a src shows the initial document first, then the loaded one;
        // a sandboxed one without allow-same-origin has no document for the page.
        _site["index.html"] = Html("<body style=\"margin:0\"><iframe id=\"parsed\" style=\"display:block;border:0;width:300px;height:150px\"></iframe><script>"
            + "const parsed = document.getElementById('parsed');"
            + "console.log('parsed', parsed.contentDocument !== null, parsed.contentDocument.readyState);"
            + "parsed.contentDocument.body.innerHTML = '<div style=\"height:150px;background:rgb(0,128,0)\"></div>';"
            + "const f = document.createElement('iframe'); let loads = 0;"
            + "f.onload = () => console.log('load', ++loads, f.contentDocument.body.textContent);"
            + "document.body.append(f);"
            + "f.contentDocument.body.innerHTML = '<p>Hi</p>';"
            + "console.log('sync', f.contentWindow !== null, f.contentWindow.document === f.contentDocument, f.contentDocument.URL, f.contentDocument.body.textContent);"
            + "const loaded = document.createElement('iframe'); loaded.src = 'child.html'; let srcLoads = 0;"
            + "loaded.onload = () => console.log('src load', ++srcLoads, loaded.contentDocument.URL, loaded.contentDocument.body.textContent);"
            + "document.body.appendChild(loaded);"
            + "console.log('initial', loaded.contentDocument.URL, loaded.contentDocument.body.childNodes.length);"
            + "const sandboxed = document.createElement('iframe'); sandboxed.setAttribute('sandbox', 'allow-scripts'); document.body.appendChild(sandboxed);"
            + "console.log('sandboxed', sandboxed.contentDocument, sandboxed.contentWindow !== null);"
            + "addEventListener('load', () => console.log('window load', f.contentDocument.body.textContent));"
            + "</script></body>");
        _site["child.html"] = Html("<p>child</p>", delayMs: 100);

        var messages = await OpenAsync(until: m => m is LoadStateChanged { State: LoadState.Complete });

        var console = messages.OfType<ConsoleMessage>().Select(m => m.Text).ToList();
        Assert.Contains("parsed true complete", console);
        Assert.Contains("sync true true about:blank Hi", console);
        Assert.Contains("initial about:blank 0", console);
        Assert.Contains("sandboxed null true", console);
        Assert.Equal(["load 1 Hi"], console.Where(line => line.StartsWith("load ", StringComparison.Ordinal)));
        Assert.Equal(["src load 1 https://frames.test/child.html child"], console.Where(line => line.StartsWith("src load", StringComparison.Ordinal)));
        Assert.True(console.IndexOf("load 1 Hi") < console.IndexOf("window load Hi"));
        // What the page's script wrote into the parsed iframe's initial document is rendered inside the frame.
        Assert.Equal((0, 128, 0), await NextFrameAsync());
    }

    [Fact]
    public async Task With_site_isolation_a_cross_site_iframe_shows_its_initial_document_until_the_remote_document_loaded()
    {
        // #1381: until the remote frame's document is there, the page reaches the initial about:blank document; after that the
        // iframe's contentDocument is null and its contentWindow is the cross-origin window.
        _site["index.html"] = Html("<script>"
            + "const frame = document.createElement('iframe'); frame.src = 'https://other.test/a.html'; document.body.appendChild(frame);"
            + "console.log('before', frame.contentDocument.URL, frame.contentWindow.document === frame.contentDocument);"
            + "frame.onload = () => { let denied; try { frame.contentWindow.document; } catch (error) { denied = error.name; }"
            + "  console.log('after', frame.contentDocument, frame.contentWindow !== null, typeof frame.contentWindow.postMessage, denied); };"
            + "</script>");
        RemoteFrameChanged? remote = null;
        var before = false;

        bool Record(EngineMessage m)
        {
            remote ??= m as RemoteFrameChanged;
            before |= m is ConsoleMessage { Text: "before about:blank true" };
            return remote is not null && before;
        }

        await OpenAsync(until: Record, siteIsolation: true);
        Assert.Equal("https://other.test/a.html", remote!.Url);
        await _connection!.SendAsync(new RemoteFrameStateChanged(Page, remote.Frame, RemoteFrameState.Loaded), TestContext.Current.CancellationToken);

        await ReadUntilAsync(m => m is ConsoleMessage { Text: "after null true function SecurityError" });
    }

    [Fact]
    public async Task Iframes_in_open_closed_and_declarative_shadow_roots_load_fire_load_and_are_not_among_the_window_frames()
    {
        // #1401: an iframe connected inside a shadow root gets its context like one in the document; it is no document-tree
        // child navigable (HTML), so window.length counts only the plain iframe; removing the host ends the frame.
        _site["index.html"] = Html("<div id=\"declarative\"><template shadowrootmode=\"open\"><iframe src=\"child.html\"></iframe></template></div>"
            + "<div id=\"open\"></div><div id=\"closed\"></div><iframe src=\"child.html\"></iframe><script>"
            + "const attach = (mode) => { const root = document.getElementById(mode).attachShadow({ mode });"
            + "  const frame = document.createElement('iframe'); frame.src = 'child.html';"
            + "  frame.onload = () => console.log(mode, 'load', frame.contentDocument.body.textContent, frame.contentWindow.parent === window, frames.length);"
            + "  root.appendChild(frame); return frame; };"
            + "attach('open'); const closed = attach('closed');"
            + "const declarative = document.getElementById('declarative').shadowRoot.querySelector('iframe');"
            + "addEventListener('load', () => { console.log('declarative', declarative.contentDocument.body.textContent, frames.length, frames[1]);"
            + "  const old = closed.contentWindow; document.getElementById('closed').remove();"
            + "  console.log('removed', closed.contentWindow, old.closed, frames.length); });"
            + "</script>");
        _site["child.html"] = Html("<p>child</p>", delayMs: 100);

        var messages = await OpenAsync(until: m => m is ConsoleMessage { Text: var text } && text.StartsWith("removed", StringComparison.Ordinal));

        var console = messages.OfType<ConsoleMessage>().Select(m => m.Text).ToList();
        Assert.Single(console, "open load child true 1");
        Assert.Single(console, "closed load child true 1");
        Assert.Contains("declarative child 1 undefined", console);
        Assert.Equal("removed null true 1", console[^1]);
        Assert.Equal(4, _site.Served.Count(path => path == "child.html"));
    }

    [Fact]
    public async Task A_cross_site_iframe_in_a_closed_shadow_root_loads_talks_to_the_page_and_gets_clicks_and_keys()
    {
        // Turnstile's pattern (#1401): its api.js appends the challenge iframe of another site into a closed shadow root and
        // waits for the frame's postMessage to the page.
        _site["index.html"] = Html("<body style=\"margin:0\"><div id=\"widget\"></div><script>"
            + "const root = document.getElementById('widget').attachShadow({ mode: 'closed' });"
            + "const frame = document.createElement('iframe'); frame.src = 'https://challenges.other.test/challenge.html';"
            + "frame.style.cssText = 'display:block;border:0;width:300px;height:100px';"
            + "onmessage = (e) => console.log('message', e.data, e.origin);"
            + "frame.onload = () => console.log('loaded', frame.contentWindow !== null, frames.length);"
            + "root.appendChild(frame);"
            + "</script></body>");
        _site["https://challenges.other.test/challenge.html"] = Html("<body style=\"margin:0;height:100px\" onclick=\"parent.postMessage('clicked', '*')\">"
            + "<input style=\"display:block;margin:0;width:100px;height:20px\" onkeydown=\"parent.postMessage('key ' + event.key, '*')\">"
            + "<script>parent.postMessage('ready', '*');</script></body>");

        var messages = await OpenAsync(until: m => m is LoadStateChanged { State: LoadState.Complete });
        var console = messages.OfType<ConsoleMessage>().Select(m => m.Text).ToList();
        Assert.Contains("message ready https://challenges.other.test", console);
        Assert.Contains("loaded true 0", console);

        await ClickAsync(10, 10, m => m is ConsoleMessage { Text: "message clicked https://challenges.other.test" });
        await SendUntilAsync(new KeyInput(Page, KeyAction.Down, "a", "KeyA", Modifiers.None, false, 0),
            m => m is ConsoleMessage { Text: "message key a https://challenges.other.test" });
    }

    public async ValueTask DisposeAsync()
    {
        if (_messages is not null)
        {
            await _messages.DisposeAsync();
        }

        if (_connection is not null)
        {
            await _connection.DisposeAsync();
        }
    }

    private static Resource Html(string body, int delayMs = 0) =>
        new(Encoding.UTF8.GetBytes($"<!DOCTYPE html><html>{(body.StartsWith("<body", StringComparison.Ordinal) ? body : "<body>" + body + "</body>")}</html>"),
            "text/html; charset=utf-8", delayMs);

    private async Task<List<EngineMessage>> OpenAsync(Func<EngineMessage, bool> until, bool siteIsolation = false)
    {
        var services = Fakes.Services() with
        {
            Http = _site,
            Cookies = _cookies,
            Html = new AngleSharpHtmlParser(),
            CssParser = new AngleSharpCssParser(),
            StyleEngine = parser => new AngleSharpStyleEngine(parser),
            Fonts = new HarfBuzzFontSystem(useSystemFonts: false),
            Shaper = pageFonts => new HarfBuzzTextShaper(pageFonts),
            LineBreaker = new UnicodeLineBreaker(),
            Layout = layout => new LayoutEngine(layout),
            FormattingContexts = new FormattingContextSet(new BlockFormattingContext(), new InlineFormattingContext(),
                new BlockFormattingContext(), new BlockFormattingContext(), new BlockFormattingContext()),
            PaintPhase = new PaintPhase(),
            Paint = new SkiaPaintBackend(),
            Compositor = new LayerCompositor(new SkiaPaintBackend()),
            Script = new JintScriptEngine(),
            SiteIsolation = siteIsolation,
        };
        _connection = InProcessEngine.Start(services);
        _messages = _connection.ReadMessagesAsync(TestContext.Current.CancellationToken).GetAsyncEnumerator(TestContext.Current.CancellationToken);
        await _connection.SendAsync(new CreatePage(Page, 400, 300, 1), TestContext.Current.CancellationToken);
        await _connection.SendAsync(new Navigate(Page, new NavigationId(1), Origin + "index.html"), TestContext.Current.CancellationToken);
        return await ReadUntilAsync(until);
    }

    private async Task<List<EngineMessage>> ClickAsync(float x, float y, Func<EngineMessage, bool> until)
    {
        await _connection!.SendAsync(new PointerInput(Page, PointerAction.Down, x, y, MouseButton.Left, MouseButtons.Left, Modifiers.None, 0),
            TestContext.Current.CancellationToken);
        return await SendUntilAsync(new PointerInput(Page, PointerAction.Up, x, y, MouseButton.Left, MouseButtons.None, Modifiers.None, 50), until);
    }

    private async Task<List<EngineMessage>> SendUntilAsync(HostMessage command, Func<EngineMessage, bool> until)
    {
        await _connection!.SendAsync(command, TestContext.Current.CancellationToken);
        return await ReadUntilAsync(until, acknowledgeLast: false);
    }

    /// <summary>The colour at (10, 10) of the first frame after Complete: the frame that follows it, acknowledged.</summary>
    private async Task<(int R, int G, int B)> NextFrameAsync()
    {
        var frame = await ReadUntilAsync(m => m is FrameReady, acknowledgeLast: false);
        var pixel = PixelOf((FrameReady)frame[^1], 10, 10);
        await AcknowledgeAsync(frame[^1]);
        return pixel;
    }

    private (int R, int G, int B) PixelOf(FrameReady frame, int x, int y)
    {
        var pixels = _connection!.Frames.GetPixels(frame.Buffer);
        var i = (y * frame.Width + x) * 4;
        return (pixels[i + 2], pixels[i + 1], pixels[i]);
    }

    /// <summary>Reads messages, acknowledging frames, until one matches; the matching frame is left unacknowledged if asked.</summary>
    private async Task<List<EngineMessage>> ReadUntilAsync(Func<EngineMessage, bool> until, bool acknowledgeLast = true)
    {
        var messages = new List<EngineMessage>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (true)
        {
            var next = _messages!.MoveNextAsync().AsTask();
            if (await Task.WhenAny(next, Task.Delay(Timeout.Infinite, timeout.Token)) != next || !await next)
            {
                throw new TimeoutException("No matching message from the engine.");
            }

            var message = _messages.Current;
            Assert.IsNotType<EngineFault>(message);
            messages.Add(message);
            var matched = until(message);
            if (!matched || acknowledgeLast)
            {
                await AcknowledgeAsync(message);
            }

            if (matched)
            {
                return messages;
            }
        }
    }

    /// <summary>
    /// The page's messages over about <paramref name="duration"/>, frames acknowledged as they come: every 100 ms a marker page
    /// is created and everything up to its PageCreated is read (the engine handles its queue in order).
    /// </summary>
    private async Task<List<EngineMessage>> ReadForAsync(TimeSpan duration)
    {
        var messages = new List<EngineMessage>();
        for (var round = 0; round * 100 < duration.TotalMilliseconds; round++)
        {
            await Task.Delay(100, TestContext.Current.CancellationToken);
            var marker = new PageId(100 + round);
            await _connection!.SendAsync(new CreatePage(marker, 1, 1, 1), TestContext.Current.CancellationToken);
            messages.AddRange(await ReadUntilAsync(m => m is PageCreated created && created.Page == marker));
        }

        return messages.Where(m => m.Page == Page).ToList();
    }

    private async Task AcknowledgeAsync(EngineMessage message)
    {
        if (message is FrameReady frame)
        {
            await _connection!.SendAsync(new FrameAck(Page, frame.FrameId), TestContext.Current.CancellationToken);
        }
    }

    private sealed record Resource(byte[] Body, string ContentType, int DelayMs = 0);

    /// <summary>The cookie jar, recording the context of the first request of every URL.</summary>
    private sealed class RecordingCookies : ICookieStore
    {
        private readonly InMemoryCookieStore _store = new();
        private readonly ConcurrentDictionary<string, CookieContext> _contexts = new();

        public CookieContext ContextOf(string url) => _contexts[url];

        public IReadOnlyList<Cookie> GetCookies(Url url, CookieContext context)
        {
            _contexts.TryAdd(url.Href, context);
            return _store.GetCookies(url, context);
        }

        public void SetCookies(Url url, HeaderList responseHeaders, CookieContext context) => _store.SetCookies(url, responseHeaders, context);

        public void Clear() => _store.Clear();
    }

    /// <summary>Serves the resources below <see cref="Origin"/> by path and others by URL (anything else is a 404) and records what it served (by path).</summary>
    private sealed class Site : Dictionary<string, Resource>, IHttpTransport
    {
        private readonly ConcurrentQueue<string> _served = new();

        public IReadOnlyCollection<string> Served => _served;

        public async Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken)
        {
            var path = request.Url.Href[Origin.Length..];
            // Below the origin by path; another site's resource by its whole URL (#1401).
            var found = TryGetValue(path, out var resource) || TryGetValue(request.Url.Href, out resource);
            if (resource is { DelayMs: > 0 })
            {
                await Task.Delay(resource.DelayMs, cancellationToken);
            }

            _served.Enqueue(path);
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
