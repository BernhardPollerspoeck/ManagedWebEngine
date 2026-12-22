using ManagedWebEngine.TestDoubles;

namespace ManagedWebEngine.Host.Core.Tests;

/// <summary>The proxy of a web view core (#1481): sent with the page's creation, changed at run time, inherited by popups.</summary>
public sealed class WebViewProxyTests
{
    private static readonly ProxySettings ProxyA = new(ProxyScheme.Http, "proxy-a.test", 3128, "user", "secret", "intranet.test");
    private static readonly ProxySettings ProxyB = new(ProxyScheme.Socks5, "proxy-b.test", 1080);

    [Fact]
    public async Task A_proxy_set_before_the_page_exists_goes_with_its_creation_and_a_change_later_is_sent_as_SetProxy()
    {
        var context = new QueueContext();
        await using var engine = new ScriptedEngineConnection();
        var core = new WebViewCore(context) { Connection = engine, Proxy = ProxyA };
        core.StartReading();

        Assert.Equal(ProxyA, core.Proxy);
        Assert.Empty(engine.Sent.OfType<SetProxy>());

        core.SetViewport(400, 300, 1);
        Assert.Equal(ProxyA, engine.Sent.OfType<CreatePage>().Single().Proxy);
        Assert.Empty(engine.Sent.OfType<SetProxy>());

        core.Proxy = ProxyA;
        core.Proxy = ProxyB;
        core.Proxy = null;
        Assert.Equal<ProxySettings?>([ProxyB, null], engine.Sent.OfType<SetProxy>().Select(p => p.Proxy));
        Assert.All(engine.Sent.OfType<SetProxy>(), p => Assert.Equal(CoreHarness.Page, p.Page));
        Assert.Null(core.Proxy);
        core.StopReading();
    }

    [Fact]
    public async Task Two_views_keep_their_own_proxies()
    {
        var context = new QueueContext();
        await using var firstEngine = new ScriptedEngineConnection();
        await using var secondEngine = new ScriptedEngineConnection();
        var first = new WebViewCore(context) { Connection = firstEngine, Proxy = ProxyA };
        var second = new WebViewCore(context) { Connection = secondEngine, Proxy = ProxyB };
        first.StartReading();
        second.StartReading();
        first.SetViewport(400, 300, 1);
        second.SetViewport(400, 300, 1);

        Assert.Equal(ProxyA, firstEngine.Sent.OfType<CreatePage>().Single().Proxy);
        Assert.Equal(ProxyB, secondEngine.Sent.OfType<CreatePage>().Single().Proxy);
        first.StopReading();
        second.StopReading();
    }

    [Fact]
    public async Task A_popup_starts_with_the_proxy_of_its_opener_and_keeps_its_own_afterwards()
    {
        await using var harness = CoreHarness.Start();
        harness.Core.Proxy = ProxyA;
        var popup = new WebViewCore(harness.Context);
        harness.Core.NewWindowRequested += (_, e) => e.NewWindow = popup;

        harness.Deliver(new NewWindowRequested(CoreHarness.Page, 3, "https://start.test/popup", "", default, false, true));
        popup.StartReading();
        popup.SetViewport(200, 100, 1);
        harness.Pump(() => harness.Engine.Sent.OfType<CreatePage>().Any(c => c.Page == popup.Page));

        Assert.Equal(ProxyA, popup.Proxy);
        Assert.Equal(ProxyA, harness.Engine.Sent.OfType<CreatePage>().Single(c => c.Page == popup.Page).Proxy);

        popup.Proxy = ProxyB;
        harness.Core.Proxy = null;
        Assert.Equal(ProxyB, popup.Proxy);
        Assert.Equal(popup.Page, harness.Engine.Sent.OfType<SetProxy>().Single(p => p.Proxy == ProxyB).Page);
        popup.ClosePage();
    }

    [Fact]
    public async Task A_popup_whose_host_set_a_proxy_before_handing_it_over_keeps_that_proxy()
    {
        await using var harness = CoreHarness.Start();
        harness.Core.Proxy = ProxyA;
        var popup = new WebViewCore(harness.Context);
        harness.Core.NewWindowRequested += (_, e) =>
        {
            popup.Proxy = null;
            e.NewWindow = popup;
        };

        harness.Deliver(new NewWindowRequested(CoreHarness.Page, 4, "https://start.test/popup", "", default, false, true));
        popup.StartReading();
        popup.SetViewport(200, 100, 1);
        harness.Pump(() => harness.Engine.Sent.OfType<CreatePage>().Any(c => c.Page == popup.Page));

        Assert.Null(popup.Proxy);
        Assert.Null(harness.Engine.Sent.OfType<CreatePage>().Single(c => c.Page == popup.Page).Proxy);
        popup.ClosePage();
    }
}
