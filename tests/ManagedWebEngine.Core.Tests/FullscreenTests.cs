using ManagedWebEngine.Host;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// The Fullscreen API through the real stack (#1507), on the media tests' session (in-process engine, AngleSharp, Jint, the
/// real layout in a 400×300 page): no fullscreen without user activation (fullscreenerror, a TypeError), none in an iframe
/// without allowfullscreen, the host's answer, the order of fullscreenchange and the promise, <c>:fullscreen</c>, the element
/// filling the viewport over its <c>::backdrop</c>, and <c>exitFullscreen()</c> and Esc giving the old layout back.
/// </summary>
public sealed class FullscreenTests
{
    private static readonly PageId Page = new(1);

    // The plain iframe is cross-origin (a data: URL, an opaque origin) and has no allowfullscreen: "fullscreen" ('self' by
    // default) is off in it, so its own request fails; it reports through postMessage.
    private const string Body = """
        <script>
          var fs = [], frameLog = [], target = null;
          addEventListener('message', (e) => frameLog.push(e.data));
          const name = (node) => node === null ? 'null' : node.id || node.nodeName;
          document.addEventListener('fullscreenchange', (e) => fs.push('change ' + name(e.target) + ' ' + name(document.fullscreenElement)));
          document.addEventListener('fullscreenerror', (e) => fs.push('error ' + name(e.target)));
          const request = (element) => element.requestFullscreen().then(
            () => fs.push('resolved ' + element.matches(':fullscreen')), (e) => fs.push('rejected ' + e.name));
          const rect = (element) => { const r = element.getBoundingClientRect(); return [r.left, r.top, r.width, r.height].join(' '); };
        </script>
        <div id="box" style="width:100px;height:50px;margin:10px;background:green"></div>
        <iframe id="plain" src="data:text/html,%3Cscript%3Edocument.addEventListener%28%27fullscreenerror%27%2C%20%28%29%20%3D%3E%20parent.postMessage%28%27error%20in%20plain%27%2C%20%27%2A%27%29%29%3Bdocument.documentElement.requestFullscreen%28%29.catch%28%28e%29%20%3D%3E%20parent.postMessage%28document.fullscreenEnabled%20%2B%20%27%20%27%20%2B%20e.message%2C%20%27%2A%27%29%29%3B%3C%2Fscript%3E"></iframe><iframe id="allowed" allowfullscreen srcdoc="<p>allowed</p>"></iframe>
        <script>
          const box = document.getElementById('box'), allowed = document.getElementById('allowed');
          box.addEventListener('click', () => request(target));
        </script>
        """;

    [Fact]
    public async Task Requests_without_activation_or_in_an_iframe_without_allowfullscreen_fail_with_fullscreenerror()
    {
        await using var session = await MediaTests.Session.OpenAsync(Body);

        await session.EvaluateAsync("request(box), 0");
        await session.WaitForAsync("fs.join()", "error box,rejected TypeError");
        await session.WaitForAsync("frameLog.sort().join()",
            "error in plain,false Failed to execute 'requestFullscreen' on 'Element': Disallowed by permissions policy");
        Assert.Equal("[true,true]", await session.EvaluateAsync("[document.fullscreenEnabled, allowed.contentDocument.fullscreenEnabled]"));
        Assert.Equal("null", await session.EvaluateAsync("document.fullscreenElement"));
        Assert.DoesNotContain(session.Seen, m => m is FullscreenRequested);
    }

    [Fact]
    public async Task A_granted_request_fills_the_viewport_and_exitFullscreen_and_Escape_restore_the_page()
    {
        await using var session = await MediaTests.Session.OpenAsync(Body);
        Assert.Equal("10 10 100 50", await session.WaitForAsync("rect(box)", "10 10 100 50"));

        await session.EvaluateAsync("target = box, 0");
        await session.ClickAsync(new Primitives.Point(20, 20));
        Assert.Equal(new FullscreenRequested(Page, true), await session.NextMessageAsync<FullscreenRequested>());
        Assert.Equal("false", await session.EvaluateAsync("document.fullscreenElement === box"));

        await session.SendAsync(new FullscreenAnswered(Page, true));
        // fullscreenchange fires in the rendering update, the promise settles after it.
        await session.WaitForAsync("fs.join()", "change box box,resolved true");
        Assert.Equal("[true,true,true,\"0 0 400 300\"]", await session.EvaluateAsync(
            "[box.matches(':fullscreen'), document.querySelector(':fullscreen') === box, document.fullscreen, rect(box)]"));
        // The fullscreen element changes with fullscreenchange in the rendering update, not at once (as in Chrome), so a
        // second exitFullscreen() before it is fulfilled too.
        await session.EvaluateAsync("""
            fs = []; document.exitFullscreen().then(() => fs.push('exited'));
            fs.push('still ' + name(document.fullscreenElement)); document.exitFullscreen().then(() => fs.push('exited twice')), 0
            """);
        await session.WaitForAsync("fs.join()", "still box,change box null,exited,exited twice");
        Assert.Equal(new FullscreenRequested(Page, false), await session.NextMessageAsync<FullscreenRequested>());
        Assert.Equal("[false,null,\"10 10 100 50\"]", await session.EvaluateAsync("[box.matches(':fullscreen'), document.fullscreenElement, rect(box)]"));

        // Again, then Esc: the engine leaves fullscreen, tells the host, and the page does not see the key.
        await session.EvaluateAsync("fs = []; document.addEventListener('keydown', (e) => fs.push('key ' + e.key)), 0");
        await session.ClickAsync(new Primitives.Point(20, 20));
        Assert.True((await session.NextMessageAsync<FullscreenRequested>()).Fullscreen);
        await session.SendAsync(new FullscreenAnswered(Page, true));
        await session.WaitForAsync("fs.join()", "change box box,resolved true");
        await session.SendAsync(new KeyInput(Page, KeyAction.Down, "Escape", "Escape", Modifiers.None, false, 90_000));
        await session.SendAsync(new KeyInput(Page, KeyAction.Up, "Escape", "Escape", Modifiers.None, false, 90_050));
        Assert.False((await session.NextMessageAsync<FullscreenRequested>()).Fullscreen);
        await session.WaitForAsync("fs.join()", "change box box,resolved true,change box null");
        Assert.Equal("[null,\"10 10 100 50\"]", await session.EvaluateAsync("[document.fullscreenElement, rect(box)]"));
    }

    [Fact]
    public async Task The_root_in_fullscreen_stays_the_page_that_fills_the_viewport_and_scrolls()
    {
        // document.documentElement.requestFullscreen(), common on real pages: the root only gets its flag (as in Chrome), it
        // is no top-layer box, so the page keeps its layout and its scrolling.
        await using var session = await MediaTests.Session.OpenAsync("""
            <script>
              var fs = [];
              document.addEventListener('click', () => document.documentElement.requestFullscreen().then(() => fs.push('resolved')));
              document.addEventListener('fullscreenchange', () => fs.push('change ' + (document.fullscreenElement === document.documentElement)));
            </script>
            <div id="tall" style="height:2000px;background:green"></div>
            """);
        Assert.Equal("[400,2000]", await session.WaitForAsync(
            "[document.documentElement.clientWidth, document.getElementById('tall').offsetHeight]", "[400,2000]"));

        await session.ClickAsync(new Primitives.Point(20, 20));
        Assert.True((await session.NextMessageAsync<FullscreenRequested>()).Fullscreen);
        await session.SendAsync(new FullscreenAnswered(Page, true));
        await session.WaitForAsync("fs.join()", "change true,resolved");
        Assert.Equal("[true,400,2000,500]", await session.EvaluateAsync("""
            scrollTo(0, 500);
            [document.documentElement.matches(':fullscreen'), document.documentElement.clientWidth,
              document.getElementById('tall').offsetHeight, scrollY]
            """));
    }

    [Fact]
    public async Task A_refused_request_and_the_hosts_exit_fire_the_events_in_order()
    {
        await using var session = await MediaTests.Session.OpenAsync(Body);
        await session.EvaluateAsync("target = box, 0");
        await session.ClickAsync(new Primitives.Point(20, 20));
        await session.NextMessageAsync<FullscreenRequested>();
        await session.SendAsync(new FullscreenAnswered(Page, false));
        await session.WaitForAsync("fs.join()", "error box,rejected TypeError");

        // An element of the allowed iframe: the iframe and the element both become fullscreen; the events fire document by
        // document in frame tree order, the iframe's in the outer document first (as the WPT page
        // fullscreen/api/element-request-fullscreen-and-exit-iframe.html checks).
        await session.EvaluateAsync("""
            fs = []; target = allowed.contentDocument.body;
            allowed.contentDocument.addEventListener('fullscreenchange', (e) => fs.push('inner ' + name(e.target))), 0
            """);
        await session.ClickAsync(new Primitives.Point(20, 20));
        await session.NextMessageAsync<FullscreenRequested>();
        await session.SendAsync(new FullscreenAnswered(Page, true));
        await session.WaitForAsync("fs.join()", "change allowed allowed,inner BODY,resolved true");
        Assert.Equal("[true,\"0 0 400 300\"]", await session.EvaluateAsync("[allowed.matches(':fullscreen'), rect(allowed)]"));

        await session.EvaluateAsync("fs = [], 0");
        await session.SendAsync(new ExitFullscreen(Page));
        await session.WaitForAsync("fs.join()", "change allowed null,inner BODY");
        Assert.Equal("[null,null]", await session.EvaluateAsync("[document.fullscreenElement, allowed.contentDocument.fullscreenElement]"));
        Assert.DoesNotContain(session.Seen, m => m is FullscreenRequested { Fullscreen: false });
    }
}
