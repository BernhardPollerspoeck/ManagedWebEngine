using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ManagedWebEngine.TestDoubles;

namespace ManagedWebEngine.Host.Avalonia.Tests;

/// <summary>
/// The web view in a headless window against the scripted engine connection: the messages it sends, its history state,
/// its events and zoom. The engine's messages go through the connection, so the view's own read loop handles them.
/// </summary>
public sealed class WebViewTests
{
    // One headless Avalonia session for the test run; it is not disposed, because disposing waits for its dispatcher thread
    // and never returns.
    private static readonly HeadlessUnitTestSession Session = HeadlessUnitTestSession.StartNew(typeof(TestApp));

    private static readonly PageId Page = new(1);

    [Fact]
    public Task The_first_viewport_creates_the_page_and_a_navigation_that_waited_for_it_follows() => Run((view, engine) =>
    {
        // Run navigated to https://start.test/ before the view was shown.
        var surface = view.Surface.Bounds;
        Assert.Collection(engine.Sent,
            m => Assert.Equal(new CreatePage(Page, (int)Math.Ceiling(surface.Width), (int)Math.Ceiling(surface.Height), 1), m),
            m => Assert.Equal("https://start.test/", Assert.IsType<Navigate>(m).Url));
        Assert.True(surface.Width > 0);
        Assert.Equal("https://start.test/", view.Source);
        Assert.True(view.IsLoading);
        Assert.False(view.CanGoBack);
    });

    [Fact]
    public Task Back_and_forward_walk_the_history_and_update_the_state() => Run((view, engine) =>
    {
        view.Navigate("https://a.test/");
        Assert.True(view.CanGoBack);

        view.GoBack();
        Assert.Equal("https://start.test/", LastNavigate(engine).Url);
        Assert.Equal("https://start.test/", view.Source);
        Assert.False(view.CanGoBack);
        Assert.True(view.CanGoForward);

        view.GoForward();
        Assert.Equal("https://a.test/", LastNavigate(engine).Url);
        Assert.Equal("https://a.test/", view.Source);
        Assert.True(view.CanGoBack);
        Assert.False(view.CanGoForward);

        view.Source = "https://b.test/";
        Assert.Equal("https://b.test/", LastNavigate(engine).Url);
        Assert.Equal(["https://start.test/", "https://a.test/", "https://b.test/"], view.History.Entries);
    });

    [Fact]
    public Task Navigation_events_title_and_load_state_follow_the_current_navigation() => Run((view, engine) =>
    {
        var events = new List<string>();
        view.NavigationStarted += (_, e) => events.Add($"started {e.Url}");
        view.NavigationCommitted += (_, e) => events.Add($"committed {e.Url}");
        view.NavigationFailed += (_, e) => events.Add($"failed {e.Url} {e.Error} {e.Message}");
        view.TitleChanged += (_, e) => events.Add($"title {e.Title}");
        var navigation = LastNavigate(engine).Navigation;

        engine.Deliver(new NavigationStarted(Page, new NavigationId(99), "https://other.test/"));
        engine.Deliver(new NavigationStarted(Page, navigation, "https://start.test/"));
        engine.Deliver(new NavigationCommitted(Page, navigation, "https://start.test/home", 200));
        engine.Deliver(new TitleChanged(Page, "Home"));
        engine.Deliver(new LoadStateChanged(Page, navigation, LoadState.Complete));
        Pump(() => !view.IsLoading);

        Assert.Equal(["started https://start.test/", "committed https://start.test/home", "title Home"], events);
        Assert.Equal("https://start.test/home", view.Source);
        Assert.Equal(["https://start.test/home"], view.History.Entries);
        Assert.Equal("Home", view.Title);

        view.Navigate("https://down.test/");
        engine.Deliver(new NavigationFailed(Page, LastNavigate(engine).Navigation, "https://down.test/", NavigationError.ConnectionFailed,
            "refused"));
        Pump(() => events.Count == 4);
        Assert.Equal("failed https://down.test/ ConnectionFailed refused", events[^1]);
    });

    [Fact]
    public Task Every_message_of_the_page_is_passed_on_and_other_pages_are_not() => Run((view, engine) =>
    {
        var received = new List<EngineMessage>();
        view.EngineMessageReceived += (_, message) => received.Add(message);

        engine.Deliver(new DomDocumentReplaced(new PageId(2)));
        engine.Deliver(new DomChildren(Page, 7, 0, [], []));
        engine.Deliver(new TitleChanged(Page, "Passed on"));
        Pump(() => view.Title == "Passed on");

        Assert.Equal([typeof(DomChildren), typeof(TitleChanged)], received.Select(m => m.GetType()));
    });

    [Fact]
    public Task A_clicked_link_navigates_unless_a_handler_takes_it() => Run((view, engine) =>
    {
        var clicked = new List<string>();
        view.LinkClicked += (_, e) =>
        {
            clicked.Add(e.Url);
            e.Handled = e.Url.StartsWith("mailto:", StringComparison.Ordinal);
        };

        engine.Deliver(new LinkClicked(Page, "https://start.test/next.html"));
        Pump(() => clicked.Count == 1);
        Assert.Equal("https://start.test/next.html", LastNavigate(engine).Url);
        Assert.Equal(["https://start.test/", "https://start.test/next.html"], view.History.Entries);
        Assert.True(view.CanGoBack);

        var sent = engine.Sent.Count;
        engine.Deliver(new LinkClicked(Page, "mailto:someone@a.test"));
        Pump(() => clicked.Count == 2);
        Assert.Equal(sent, engine.Sent.Count);
        Assert.Equal("https://start.test/next.html", view.Source);
        Assert.Equal(2, view.History.Entries.Count);
    });

    [Fact]
    public Task Zoom_scales_the_device_scale_sent_and_keeps_the_viewport_in_device_pixels() => Run((view, engine) =>
    {
        var created = Assert.IsType<CreatePage>(engine.Sent[0]);

        view.ZoomFactor = 1.5;
        Assert.Equal(new Resize(Page, created.Width, created.Height, 1.5f), engine.Sent[^1]);

        view.ZoomFactor = 10;
        Assert.Equal(WebView.MaxZoomFactor, view.ZoomFactor);
        Assert.Equal(new Resize(Page, created.Width, created.Height, 5f), engine.Sent[^1]);

        view.ZoomFactor = 0.1;
        Assert.Equal(WebView.MinZoomFactor, view.ZoomFactor);
        Assert.Equal(new Resize(Page, created.Width, created.Height, 0.25f), engine.Sent[^1]);

        var sent = engine.Sent.Count;
        view.ZoomFactor = 0.2;
        Assert.Equal(sent, engine.Sent.Count);
    });

    [Fact]
    public Task Zoom_keeps_the_scroll_position_proportionally() => Run((view, engine) =>
    {
        engine.Deliver(new DocumentSizeChanged(Page, 400, 2000));
        engine.Deliver(new ScrollPositionChanged(Page, 0, 500));
        var before = engine.DeliverFrame(Page, 1, 1, new byte[4]);
        Pump(() => engine.Sent.Contains(new FrameAck(Page, before.FrameId)));

        view.ZoomFactor = 2;
        // A frame still at the old scale changes nothing; the first one at the new scale brings the new document height.
        var old = engine.DeliverFrame(Page, 1, 1, new byte[4]);
        Pump(() => engine.Sent.Contains(new FrameAck(Page, old.FrameId)));
        Assert.Empty(engine.Sent.OfType<ScrollTo>());

        engine.Deliver(new DocumentSizeChanged(Page, 200, 3000));
        var zoomed = engine.DeliverFrame(Page, 1, 1, new byte[4], deviceScale: 2);
        Pump(() => engine.Sent.OfType<ScrollTo>().Any());

        Assert.Equal(new ScrollTo(Page, 0, 750), Assert.Single(engine.Sent.OfType<ScrollTo>()));
        Assert.Contains(new FrameAck(Page, zoomed.FrameId), engine.Sent);
        Assert.Equal(zoomed, view.LastFrame);
    });

    [Fact]
    public Task Reload_stop_and_engine_faults() => Run((view, engine) =>
    {
        string? error = null;
        view.Error += (_, e) => error = e.Message;

        view.Reload();
        Assert.IsType<Reload>(engine.Sent[^1]);
        view.Stop();
        Assert.Equal(new Stop(Page), engine.Sent[^1]);
        Assert.False(view.IsLoading);

        view.Reload();
        engine.Deliver(new EngineFault(Page, "boom"));
        Pump(() => error is not null);
        Assert.Contains("boom", error);
        Assert.False(view.IsLoading);
    });

    [Fact]
    public Task A_crashed_page_shows_the_crash_page_until_reload() => Run((view, engine) =>
    {
        WebViewCrashedEventArgs? crashed = null;
        view.Crashed += (_, e) => crashed = e;

        engine.Deliver(new PageCrashed(Page, PageCrashReason.Unresponsive, "The renderer process did not respond for 10 s and was ended."));
        Pump(() => crashed is not null);
        Assert.Equal(PageCrashReason.Unresponsive, crashed!.Reason);
        Assert.True(view.IsCrashed);
        Assert.False(view.IsLoading);
        var reload = view.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Reload"));
        Assert.True(reload.IsEffectivelyVisible);
        Assert.Contains(view.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "This page is not responding");

        reload.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.IsType<Reload>(engine.Sent[^1]);
        Assert.False(view.IsCrashed);
        Assert.False(reload.IsEffectivelyVisible);
    });

    [Fact]
    public Task Reload_of_a_crashed_page_without_url_restarts_it_without_loading() => Run((view, engine) =>
    {
        engine.Deliver(new PageCrashed(Page, PageCrashReason.Exited, "The renderer process ended unexpectedly (exit code 137)."));
        Pump(() => view.IsCrashed);

        view.Reload();

        Assert.IsType<Reload>(engine.Sent[^1]);
        Assert.False(view.IsCrashed);
        Assert.False(view.IsLoading);
    }, startUrl: null);

    [Fact]
    public Task Copied_text_from_the_engine_goes_to_the_window_clipboard() => Run((view, engine) =>
    {
        var clipboard = TopLevel.GetTopLevel(view)!.Clipboard!;
        engine.Deliver(new CopyToClipboard(Page, "First paragraph\nSecond"));
        string? copied = null;
        Pump(() =>
        {
            var read = clipboard.TryGetTextAsync();
            Dispatcher.UIThread.RunJobs();
            copied = read.IsCompletedSuccessfully ? read.Result : null;
            return copied is not null;
        });

        Assert.Equal("First paragraph\nSecond", copied);
    });

    private static Navigate LastNavigate(ScriptedEngineConnection engine) => engine.Sent.OfType<Navigate>().Last();

    /// <summary>Shows a web view (navigated to https://start.test/ before it is shown) in a 400x300 window and runs the test.</summary>
    private static async Task Run(Action<WebView, ScriptedEngineConnection> test, string? startUrl = "https://start.test/")
    {
        var engine = new ScriptedEngineConnection();
        await Session.Dispatch(() =>
        {
            var view = new WebView { Connection = engine };
            if (startUrl is not null)
            {
                view.Navigate(startUrl);
            }

            var window = new Window { Width = 400, Height = 300, Content = view };
            window.Show();
            Pump(() => engine.Sent.Count >= (startUrl is null ? 1 : 2));
            try
            {
                test(view, engine);
            }
            finally
            {
                window.Close();
            }

            return true;
        }, TestContext.Current.CancellationToken);
        await engine.DisposeAsync();
    }

    /// <summary>Runs the UI thread's jobs until <paramref name="done"/> holds (at most 10 s).</summary>
    private static void Pump(Func<bool> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            if (done())
            {
                return;
            }

            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for the web view.");
            Thread.Sleep(5);
        }
    }
}

/// <summary>An app on Avalonia's headless platform with the Fluent theme (the scrollbar needs a template).</summary>
public sealed class TestApp : Application
{
    public override void Initialize() => Styles.Add(new global::Avalonia.Themes.Fluent.FluentTheme());

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<TestApp>()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = true });
}
