namespace ManagedWebEngine.Host.Core.Tests;

/// <summary>The web view core against the scripted engine connection, without any UI framework.</summary>
public sealed class WebViewCoreTests
{
    private static readonly PageId Page = CoreHarness.Page;

    [Fact]
    public async Task The_first_viewport_creates_the_page_in_device_pixels_and_the_waiting_navigation_follows()
    {
        await using var harness = CoreHarness.Start(scale: 2);
        var core = harness.Core;

        Assert.Collection(harness.Engine.Sent,
            m => Assert.Equal(new CreatePage(Page, 800, 600, 2), m),
            m => Assert.Equal(new SetHistoryLength(Page, 1), m),
            m => Assert.Equal("https://start.test/", Assert.IsType<Navigate>(m).Url));
        Assert.True(core.IsPageCreated);
        Assert.True(core.IsLoading);
        Assert.Equal("https://start.test/", core.Source);

        core.SetViewport(500, 300, 2);
        Assert.Equal(new Resize(Page, 1000, 600, 2), harness.Engine.Sent[^1]);
    }

    [Fact]
    public async Task Input_maps_to_host_messages_in_device_pixels_and_ctrl_v_asks_the_wrapper_for_the_clipboard()
    {
        await using var harness = CoreHarness.Start(scale: 2);
        var core = harness.Core;
        var pasteRequests = 0;
        core.PasteRequested += (_, _) => pasteRequests++;
        var sent = harness.Engine.Sent.Count;

        core.SendPointer(new WebViewPointerInput(PointerAction.Down, 10, 20.5, MouseButton.Left, MouseButtons.Left, Modifiers.Shift, 7));
        core.SendWheel(new WebViewWheelInput(5, 6, 0, 3, WheelDeltaMode.Line, Modifiers.None, 8));
        core.SendKey(new WebViewKeyInput(KeyAction.Down, "Tab", "Tab", Modifiers.Shift));
        core.SendText("ab");
        core.SendText(string.Empty);
        core.SendKey(new WebViewKeyInput(KeyAction.Down, "v", "v", Modifiers.Control));
        core.Paste("pasted");

        Assert.Equal<HostMessage>([
            new PointerInput(Page, PointerAction.Down, 20, 41, MouseButton.Left, MouseButtons.Left, Modifiers.Shift, 7),
            new WheelInput(Page, 10, 12, 0, 3, WheelDeltaMode.Line, Modifiers.None, 8),
            new KeyInput(Page, KeyAction.Down, "Tab", "Tab", Modifiers.Shift, false, 0),
            new TextInput(Page, "ab"),
            new KeyInput(Page, KeyAction.Down, "v", "v", Modifiers.Control, false, 0),
            new PasteText(Page, "pasted"),
        ], harness.Engine.Sent.Skip(sent));
        Assert.Equal(1, pasteRequests);
    }

    [Fact]
    public async Task History_walks_back_and_forward_and_pushed_entries_go_back_with_popstate()
    {
        await using var harness = CoreHarness.Start();
        var core = harness.Core;
        var states = 0;
        core.StateChanged += (_, _) => states++;

        core.Navigate("https://a.test/");
        Assert.True(core.CanGoBack);
        core.GoBack();
        Assert.Equal("https://start.test/", harness.LastNavigate.Url);
        Assert.Equal(("https://start.test/", false, true), (core.Source, core.CanGoBack, core.CanGoForward));
        core.GoForward();
        Assert.Equal("https://a.test/", harness.LastNavigate.Url);
        Assert.True(states > 0);

        var navigations = harness.Engine.Sent.OfType<Navigate>().Count();
        harness.Deliver(new HistoryEntryChanged(Page, "https://a.test/p1", "{\"n\":1}", false));
        Assert.Equal("https://a.test/p1", core.Source);
        Assert.Equal(new SetHistoryLength(Page, 3), harness.Engine.Sent.OfType<SetHistoryLength>().Last());
        harness.Deliver(new HistoryTraversalRequested(Page, -1));
        Assert.Equal(new PopState(Page, "https://a.test/", null), harness.Engine.Sent.OfType<PopState>().Last());
        Assert.Equal(navigations, harness.Engine.Sent.OfType<Navigate>().Count());
        Assert.Equal(["https://start.test/", "https://a.test/", "https://a.test/p1"], core.History.Entries);
    }

    [Fact]
    public async Task Navigation_events_and_load_state_follow_only_the_current_navigation()
    {
        await using var harness = CoreHarness.Start();
        var core = harness.Core;
        var events = new List<string>();
        core.NavigationStarted += (_, e) => events.Add($"started {e.Url}");
        core.NavigationCommitted += (_, e) => events.Add($"committed {e.Url} {core.Source}");
        core.TitleChanged += (_, e) => events.Add($"title {e.Title}");
        var navigation = harness.LastNavigate.Navigation;

        harness.Deliver(new NavigationStarted(Page, new NavigationId(99), "https://other.test/"));
        harness.Deliver(new NavigationStarted(Page, navigation, "https://start.test/"));
        harness.Deliver(new NavigationCommitted(Page, navigation, "https://start.test/home", 200));
        harness.Deliver(new TitleChanged(Page, "Home"));
        harness.Deliver(new LoadStateChanged(Page, navigation, LoadState.Complete));

        Assert.Equal(["started https://start.test/", "committed https://start.test/home https://start.test/home", "title Home"], events);
        Assert.Equal(("Home", false), (core.Title, core.IsLoading));
        Assert.Equal(["https://start.test/home"], core.History.Entries);
    }

    [Fact]
    public async Task A_clicked_link_navigates_unless_a_handler_takes_it_and_unsafe_urls_continue_unless_handled()
    {
        await using var harness = CoreHarness.Start();
        var core = harness.Core;
        core.LinkClicked += (_, e) => e.Handled = e.Url.StartsWith("mailto:", StringComparison.Ordinal);
        core.UnsafeUrlContinueRequested += (_, e) => e.Handled = e.Threat == UrlThreat.Phishing;

        harness.Deliver(new LinkClicked(Page, "https://start.test/next.html"));
        Assert.Equal("https://start.test/next.html", harness.LastNavigate.Url);
        var sent = harness.Engine.Sent.Count;
        harness.Deliver(new LinkClicked(Page, "mailto:someone@a.test"));
        Assert.Equal(sent, harness.Engine.Sent.Count);

        harness.Deliver(new UnsafeUrlContinueRequested(Page, "https://bad.test/", UrlThreat.Malware));
        harness.Deliver(new UnsafeUrlContinueRequested(Page, "https://phish.test/", UrlThreat.Phishing));
        Assert.Equal(new ContinueToUnsafeUrl(Page, "https://bad.test/"), Assert.Single(harness.Engine.Sent.OfType<ContinueToUnsafeUrl>()));
    }

    [Fact]
    public async Task Zoom_scales_the_device_scale_is_clamped_and_keeps_the_scroll_position_proportionally()
    {
        await using var harness = CoreHarness.Start();
        var core = harness.Core;
        var created = Assert.IsType<CreatePage>(harness.Engine.Sent[0]);
        harness.Deliver(new DocumentSizeChanged(Page, 400, 2000));
        harness.Deliver(new ScrollPositionChanged(Page, 0, 500));
        Assert.Equal((2000 - 300, 300), (core.Scrollbar.Maximum, core.Scrollbar.ViewportSize));

        core.ZoomFactor = 2;
        Assert.Equal(new Resize(Page, created.Width, created.Height, 2), harness.Engine.Sent[^1]);
        Assert.Equal((2000 - 150, 150), (core.Scrollbar.Maximum, core.Scrollbar.ViewportSize));
        harness.Deliver(new DocumentSizeChanged(Page, 200, 3000));
        harness.Engine.DeliverFrame(Page, 1, 1, new byte[4], deviceScale: 2);
        harness.Pump(() => harness.Engine.Sent.OfType<ScrollTo>().Any());
        Assert.Equal(new ScrollTo(Page, 0, 750), Assert.Single(harness.Engine.Sent.OfType<ScrollTo>()));

        core.ZoomFactor = 10;
        Assert.Equal(WebViewCore.MaxZoomFactor, core.ZoomFactor);
        core.ZoomFactor = 0.1;
        Assert.Equal(WebViewCore.MinZoomFactor, core.ZoomFactor);
        Assert.Equal(new Resize(Page, created.Width, created.Height, 0.25f), harness.Engine.Sent[^1]);
    }

    [Fact]
    public async Task A_frame_is_copied_without_the_row_padding_raised_on_the_context_and_acked()
    {
        await using var harness = CoreHarness.Start();
        var core = harness.Core;
        var raisedOnContext = false;
        core.FrameReceived += (_, _) => raisedOnContext = SynchronizationContext.Current == harness.Context;

        // Two pixels wide, rows of 12 bytes (one pixel of padding) through the stride the frame names.
        var pixels = new byte[] { 1, 2, 3, 255, 4, 5, 6, 255, 9, 9, 9, 9, 7, 8, 9, 255, 10, 11, 12, 255, 9, 9, 9, 9 };
        var ready = new FrameReady(Page, 41, 2, 2, 1, new FrameBufferHandle(0, 12, pixels.Length));
        var padded = harness.Engine.DeliverFrame(Page, 3, 2, pixels);
        harness.Pump(() => harness.Engine.Sent.Contains(new FrameAck(Page, padded.FrameId)));
        Assert.True(raisedOnContext);
        Assert.Equal(padded, core.LastFrame);
        Assert.Equal((3, 2, 1f, 12), (core.Frame!.Width, core.Frame.Height, core.Frame.Scale, core.Frame.Stride));
        Assert.Equal(pixels, core.Frame.Pixels);

        harness.Deliver(ready with { Buffer = padded.Buffer });
        Assert.Equal([1, 2, 3, 255, 4, 5, 6, 255, 7, 8, 9, 255, 10, 11, 12, 255], core.Frame.Pixels);
        Assert.Contains(new FrameAck(Page, 41), harness.Engine.Sent);
    }

    [Fact]
    public async Task A_crashed_page_holds_the_crash_state_until_reload_restarts_it()
    {
        await using var harness = CoreHarness.Start();
        var core = harness.Core;
        WebViewCrashedEventArgs? crashed = null;
        core.Crashed += (_, e) => crashed = e;

        harness.Deliver(new PageCrashed(Page, PageCrashReason.Unresponsive, "The renderer process did not respond for 10 s and was ended."));
        Assert.Equal(PageCrashReason.Unresponsive, crashed!.Reason);
        Assert.Equal((true, false, PageCrashReason.Unresponsive), (core.IsCrashed, core.IsLoading, core.CrashReason));
        Assert.Equal("This page is not responding", core.CrashHeading);
        Assert.StartsWith("The renderer process did not respond", core.CrashDetails);

        core.Reload();
        Assert.IsType<Reload>(harness.Engine.Sent[^2]);
        Assert.Equal(new SetHistoryLength(Page, 1), harness.Engine.Sent[^1]);
        Assert.False(core.IsCrashed);
        Assert.True(core.IsLoading);
    }

    [Fact]
    public async Task Clipboard_cursor_scroll_console_and_faults_are_raised_as_events()
    {
        await using var harness = CoreHarness.Start();
        var core = harness.Core;
        var events = new List<string>();
        core.CopyRequested += (_, e) => events.Add($"copy {e.Text}");
        core.CursorChanged += (_, _) => events.Add($"cursor {core.Cursor}");
        core.ScrollChanged += (_, _) => events.Add($"scroll {core.ScrollY} {core.Scrollbar.Value}");
        core.ConsoleMessageReceived += (_, e) => events.Add($"console {e.Level} {e.Text}");
        core.Error += (_, e) => events.Add($"error {e.Message}");
        // Another page's message is not the view's: no event.
        harness.Engine.Deliver(new DomDocumentReplaced(new PageId(2)));

        harness.Deliver(new CopyToClipboard(Page, "copied"));
        harness.Deliver(new CursorChanged(Page, CursorKind.Pointer));
        harness.Deliver(new ScrollPositionChanged(Page, 0, 40));
        harness.Deliver(new ConsoleMessage(Page, ConsoleLevel.Warn, "careful", "https://start.test/a.js", 3));
        harness.Deliver(new EngineFault(Page, "boom"));

        Assert.Equal(["copy copied", "cursor Pointer", "scroll 40 40", "console Warn careful", "error The engine reported an error: boom"],
            events);
    }

    [Fact]
    public async Task The_accessibility_mirror_fills_only_after_it_is_enabled_and_follows_changes_and_focus()
    {
        await using var harness = CoreHarness.Start();
        var core = harness.Core;
        var mirror = core.Accessibility;
        var changes = new List<AccessibilityMirrorChangedEventArgs>();
        mirror.Changed += (_, e) => changes.Add(e);

        harness.Deliver(new AccessibilityTreeChanged(Page, [Node(1, 0, 0, "document", "Ignored")], []));
        Assert.Equal(0, mirror.Count);

        core.EnableAccessibility();
        var request = Assert.IsType<GetAccessibilityTree>(harness.Engine.Sent[^1]);
        harness.Deliver(new AccessibilityTree(Page, request.RequestId, [
            Node(1, 0, 0, "document", "Start"),
            Node(3, 1, 1, "link", "Next page", AccessibilityStates.Focusable | AccessibilityStates.Focused, y: 150),
            Node(2, 1, 0, "heading", "Welcome", y: 110),
        ]));
        Assert.True(Assert.Single(changes).DocumentReplaced);
        Assert.Equal((1, 3), (mirror.RootId, mirror.FocusedId));
        Assert.Equal([2, 3], mirror.ChildIdsOf(1));

        harness.Deliver(new ScrollPositionChanged(Page, 0, 100));
        core.ZoomFactor = 2;
        Assert.Equal(new WebViewRect(20, 100, 160, 40), core.NodeBounds(mirror.NodeOf(3)!.Value));

        harness.Deliver(new AccessibilityTreeChanged(Page, [
            Node(2, 1, 0, "heading", "Welcome back", AccessibilityStates.Focusable | AccessibilityStates.Focused, y: 110),
            Node(4, 1, 1, "button", "Sign in", y: 200),
        ], [3]));
        var change = changes[^1];
        Assert.False(change.DocumentReplaced);
        Assert.Equal([1], change.ChildrenChanged);
        Assert.Equal(("Welcome", "Welcome back"), (Assert.Single(change.Updated).Old.Name, change.Updated[0].New.Name));
        Assert.True(change.FocusChanged);
        Assert.Equal((2, false), (mirror.FocusedId, mirror.Contains(3)));

        core.PerformAccessibilityAction(4, AccessibilityAction.Click);
        Assert.Equal(new PerformAccessibilityAction(Page, 4, AccessibilityAction.Click), harness.Engine.Sent[^1]);
    }

    [Fact]
    public async Task The_scrollbar_geometry_hit_tests_pages_and_drags()
    {
        await using var harness = CoreHarness.Start();
        var core = harness.Core;
        harness.Deliver(new DocumentSizeChanged(Page, 400, 1200));
        harness.Deliver(new ScrollPositionChanged(Page, 0, 450));
        var scrollbar = core.Scrollbar;
        var track = new WebViewRect(400, 0, 12, 300);

        // The thumb is a quarter of the track (300 of 1200 CSS px), halfway down (450 of 900).
        Assert.Equal(new WebViewRect(400, 112.5, 12, 75), scrollbar.ThumbBounds(track));
        Assert.Equal(ScrollbarPart.TrackAbove, scrollbar.HitTest(track, 405, 10));
        Assert.Equal(ScrollbarPart.Thumb, scrollbar.HitTest(track, 405, 150));
        Assert.Equal(ScrollbarPart.TrackBelow, scrollbar.HitTest(track, 405, 290));
        Assert.Equal(ScrollbarPart.None, scrollbar.HitTest(track, 10, 150));

        scrollbar.Press(track, 405, 290);
        Assert.Equal(new ScrollTo(Page, 0, 450 + 262.5f), harness.Engine.Sent[^1]);

        Assert.Equal(ScrollbarPart.Thumb, scrollbar.Press(track, 405, 150));
        scrollbar.Drag(track, 150 + 22.5);
        Assert.Equal(new ScrollTo(Page, 0, 450 + 90), harness.Engine.Sent[^1]);
        scrollbar.Drag(track, 1000);
        Assert.Equal(new ScrollTo(Page, 0, 900), harness.Engine.Sent[^1]);
        scrollbar.Release();
        Assert.False(scrollbar.IsDragging);
    }

    private static AccessibilityNode Node(int id, int parent, int index, string role, string name, AccessibilityStates states = default,
        float y = 0) =>
        new(id, parent, index, role, name, string.Empty, string.Empty, states, 0, 10, y, 80, 20);
}
