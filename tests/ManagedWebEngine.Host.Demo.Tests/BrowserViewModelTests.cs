using ManagedWebEngine.TestDoubles;

namespace ManagedWebEngine.Host.Demo.Tests;

public sealed class BrowserViewModelTests
{
    private readonly ScriptedEngineConnection _engine = new();
    private readonly BrowserViewModel _model;

    public BrowserViewModelTests() => _model = new BrowserViewModel(_engine);

    [Fact]
    public async Task First_viewport_creates_the_page_and_opens_the_start_url_then_resizes()
    {
        await _model.SetViewportAsync(800, 600, 2, "example.com");
        await _model.SetViewportAsync(1000, 700, 2, "example.com");

        Assert.Collection(_engine.Sent,
            m => Assert.Equal(new CreatePage(_model.Page, 800, 600, 2), m),
            m => Assert.Equal("https://example.com", Assert.IsType<Navigate>(m).Url),
            m => Assert.Equal(new Resize(_model.Page, 1000, 700, 2), m));
        Assert.Equal("https://example.com", _model.Address);
        Assert.True(_model.IsLoading);
    }

    [Fact]
    public async Task Typed_addresses_go_into_history_and_back_and_forward_navigate_to_them()
    {
        await _model.SetViewportAsync(800, 600, 1, null);
        await _model.NavigateAsync("a.test");
        await _model.NavigateAsync("b.test");

        await _model.GoBackAsync();
        Assert.Equal("https://a.test", LastNavigate().Url);
        Assert.False(_model.CanGoBack);
        Assert.True(_model.CanGoForward);

        await _model.GoForwardAsync();
        Assert.Equal("https://b.test", LastNavigate().Url);
        Assert.Equal("https://b.test", _model.Address);
        Assert.False(_model.CanGoForward);
    }

    [Fact]
    public async Task A_clicked_link_navigates_and_becomes_a_history_entry()
    {
        await _model.SetViewportAsync(800, 600, 1, "https://a.test/");

        await _model.HandleAsync(new LinkClicked(_model.Page, "https://a.test/next.html"));

        Assert.Equal("https://a.test/next.html", LastNavigate().Url);
        Assert.Equal(["https://a.test/", "https://a.test/next.html"], _model.History.Entries);
        Assert.True(_model.CanGoBack);
    }

    [Fact]
    public async Task A_clicked_link_url_is_sent_as_it_is()
    {
        await _model.SetViewportAsync(800, 600, 1, "https://a.test/");

        await _model.HandleAsync(new LinkClicked(_model.Page, "mailto:someone@a.test"));

        Assert.Equal("mailto:someone@a.test", LastNavigate().Url);
    }

    [Fact]
    public async Task Committed_url_title_and_load_state_reach_the_window()
    {
        await _model.SetViewportAsync(800, 600, 1, "http://a.test/");
        var navigation = LastNavigate().Navigation;

        await _model.HandleAsync(new NavigationCommitted(_model.Page, navigation, "https://a.test/", 200));
        await _model.HandleAsync(new TitleChanged(_model.Page, "  Hello  "));
        await _model.HandleAsync(new LoadStateChanged(_model.Page, navigation, LoadState.Complete));

        Assert.Equal("https://a.test/", _model.Address);
        Assert.Equal(["https://a.test/"], _model.History.Entries);
        Assert.Equal("Hello - ManagedWebEngine Demo", _model.WindowTitle);
        Assert.False(_model.IsLoading);
    }

    [Fact]
    public async Task Reload_sends_reload_and_engine_faults_show_a_message()
    {
        await _model.SetViewportAsync(800, 600, 1, "https://a.test/");

        await _model.ReloadAsync();
        await _model.HandleAsync(new EngineFault(_model.Page, "boom"));

        Assert.IsType<Reload>(_engine.Sent[^1]);
        Assert.Contains("boom", _model.Error);
        Assert.False(_model.IsLoading);
    }

    [Fact]
    public async Task Frames_are_handed_to_the_view_and_acknowledged()
    {
        await _model.SetViewportAsync(2, 1, 1, null);
        byte[]? seen = null;
        _model.FrameArrived += (_, pixels) => seen = pixels.ToArray();
        var frame = _engine.DeliverFrame(_model.Page, 2, 1, [1, 2, 3, 4, 5, 6, 7, 8]);

        await _model.HandleAsync(frame);

        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8], seen);
        Assert.Equal(new FrameAck(_model.Page, frame.FrameId), _engine.Sent[^1]);
    }

    [Fact]
    public async Task Navigation_before_the_page_exists_waits_for_it()
    {
        await _model.NavigateAsync("example.com");
        Assert.Empty(_engine.Sent);

        await _model.SetViewportAsync(800, 600, 1, "ignored.test");

        Assert.IsType<CreatePage>(_engine.Sent[0]);
        Assert.Equal("https://example.com", Assert.IsType<Navigate>(Assert.Single(_engine.Sent.Skip(1))).Url);
    }

    [Fact]
    public async Task Copied_text_from_the_engine_goes_to_the_clipboard()
    {
        var clipboard = new List<string>();
        var model = new BrowserViewModel(_engine, text =>
        {
            clipboard.Add(text);
            return Task.CompletedTask;
        });

        await model.HandleAsync(new CopyToClipboard(model.Page, "First paragraph\nSecond"));

        Assert.Equal(["First paragraph\nSecond"], clipboard);
    }

    private Navigate LastNavigate() => _engine.Sent.OfType<Navigate>().Last();
}
