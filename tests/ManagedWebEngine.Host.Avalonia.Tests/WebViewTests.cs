using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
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
            m => Assert.Equal(new SetHistoryLength(Page, 1), m),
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
    public Task Continue_anyway_on_the_warning_page_goes_on_unless_a_handler_takes_it() => Run((view, engine) =>
    {
        var requested = new List<string>();
        view.UnsafeUrlContinueRequested += (_, e) =>
        {
            requested.Add(e.Url);
            e.Handled = e.Threat == UrlThreat.Phishing;
        };

        engine.Deliver(new UnsafeUrlContinueRequested(Page, "https://bad.test/", UrlThreat.Malware));
        Pump(() => engine.Sent.OfType<ContinueToUnsafeUrl>().Any());
        Assert.Equal(new ContinueToUnsafeUrl(Page, "https://bad.test/"), engine.Sent.OfType<ContinueToUnsafeUrl>().Single());

        engine.Deliver(new UnsafeUrlContinueRequested(Page, "https://phish.test/", UrlThreat.Phishing));
        Pump(() => requested.Count == 2);
        Assert.Single(engine.Sent.OfType<ContinueToUnsafeUrl>());
        Assert.Equal(["https://bad.test/", "https://phish.test/"], requested);
    });

    [Fact]
    public Task Back_to_safety_goes_back_when_the_history_allows_it_and_otherwise_replaces_the_entry_with_about_blank() => Run((view, engine) =>
    {
        // The flagged page is the first entry: nothing to go back to, so about:blank takes its place.
        engine.Deliver(new UnsafeUrlBackRequested(Page, "https://start.test/"));
        Pump(() => LastNavigate(engine).Url == "about:blank");
        Assert.Equal(["about:blank"], view.History.Entries);
        Assert.False(view.CanGoBack);

        view.Navigate("https://bad.test/");
        Pump(() => view.CanGoBack);
        engine.Deliver(new UnsafeUrlBackRequested(Page, "https://bad.test/"));
        Pump(() => !view.CanGoBack);
        Assert.Equal("about:blank", LastNavigate(engine).Url);
        Assert.Equal(["about:blank", "https://bad.test/"], view.History.Entries);
    });

    [Fact]
    public Task Push_state_and_back_follow_in_the_history_and_address_and_go_back_with_popstate() => Run((view, engine) =>
    {
        // The page pushed an entry with state, then replaced it: no load, the address follows.
        var navigations = engine.Sent.OfType<Navigate>().Count();
        engine.Deliver(new HistoryEntryChanged(Page, "https://start.test/p1", "{\"n\":1}", false));
        engine.Deliver(new HistoryEntryChanged(Page, "https://start.test/p1?x", "{\"n\":2}", true));
        Pump(() => view.Source == "https://start.test/p1?x");
        Assert.Equal(["https://start.test/", "https://start.test/p1?x"], view.History.Entries);
        Assert.True(view.CanGoBack);
        Assert.Equal(new SetHistoryLength(Page, 2), engine.Sent.OfType<SetHistoryLength>().Last());

        // Back (the page's history.back()) goes to the first entry of the same document: popstate without state, no load.
        engine.Deliver(new HistoryTraversalRequested(Page, -1));
        Pump(() => view.Source == "https://start.test/");
        Assert.Equal(new PopState(Page, "https://start.test/", null), engine.Sent.OfType<PopState>().Last());
        view.GoForward();
        Assert.Equal(new PopState(Page, "https://start.test/p1?x", "{\"n\":2}"), engine.Sent.OfType<PopState>().Last());
        Assert.Equal(navigations, engine.Sent.OfType<Navigate>().Count());

        // location.assign loads a new document; back from it to a pushed entry of the old document loads that document.
        engine.Deliver(new NavigationRequested(Page, "https://other.test/", false));
        Pump(() => LastNavigate(engine).Url == "https://other.test/");
        view.GoBack();
        Assert.Equal("https://start.test/p1?x", LastNavigate(engine).Url);

        // location.replace replaces the current entry.
        engine.Deliver(new NavigationRequested(Page, "https://start.test/replaced", true));
        Pump(() => LastNavigate(engine).Url == "https://start.test/replaced");
        Assert.Equal(["https://start.test/", "https://start.test/replaced", "https://other.test/"], view.History.Entries);
    });

    [Fact]
    public Task After_going_back_a_pushed_entry_drops_the_forward_entries_and_the_engine_gets_the_length_again() => Run((view, engine) =>
    {
        // Entries A, B, C of one document (pushState), then back to B and pushState(D): C goes, the length stays 3, and the
        // engine (which counted D on top) is told 3 again.
        engine.Deliver(new HistoryEntryChanged(Page, "https://start.test/b", null, false));
        engine.Deliver(new HistoryEntryChanged(Page, "https://start.test/c", null, false));
        Pump(() => view.Source == "https://start.test/c");
        engine.Deliver(new HistoryTraversalRequested(Page, -1));
        Pump(() => view.Source == "https://start.test/b");
        var sent = engine.Sent.Count;

        engine.Deliver(new HistoryEntryChanged(Page, "https://start.test/d", "{\"d\":1}", false));
        Pump(() => view.Source == "https://start.test/d");

        Assert.Equal(["https://start.test/", "https://start.test/b", "https://start.test/d"], view.History.Entries);
        Assert.Equal(new SetHistoryLength(Page, 3), Assert.Single(engine.Sent.Skip(sent).OfType<SetHistoryLength>()));
        Assert.False(view.CanGoForward);
    });

    [Fact]
    public Task A_submitted_form_navigates_with_its_method_and_body_into_a_new_history_entry() => Run((view, engine) =>
    {
        engine.Deliver(new FormSubmitted(Page, "https://start.test/echo", "POST", [97, 61, 49], "application/x-www-form-urlencoded"));
        Pump(() => LastNavigate(engine).Url == "https://start.test/echo");

        var navigate = LastNavigate(engine);
        Assert.Equal(("POST", "a=1", "application/x-www-form-urlencoded"),
            (navigate.Method, System.Text.Encoding.ASCII.GetString(navigate.Body!), navigate.ContentType));
        Assert.Equal(["https://start.test/", "https://start.test/echo"], view.History.Entries);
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
        // The reload starts a new renderer: its page gets the history's length right after.
        Assert.IsType<Reload>(engine.Sent[^2]);
        Assert.Equal(new SetHistoryLength(Page, 1), engine.Sent[^1]);
        Assert.False(view.IsCrashed);
        Assert.False(reload.IsEffectivelyVisible);
    });

    [Fact]
    public Task Reload_of_a_crashed_page_without_url_restarts_it_without_loading() => Run((view, engine) =>
    {
        engine.Deliver(new PageCrashed(Page, PageCrashReason.Exited, "The renderer process ended unexpectedly (exit code 137)."));
        Pump(() => view.IsCrashed);

        view.Reload();

        Assert.IsType<Reload>(engine.Sent[^2]);
        Assert.Equal(new SetHistoryLength(Page, 1), engine.Sent[^1]);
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

    [Fact]
    public Task The_automation_peers_mirror_the_engine_tree_and_its_updates() => Run((view, engine) =>
    {
        var peer = Assert.IsType<WebViewAutomationPeer>(ControlAutomationPeer.CreatePeerForElement(view));
        var request = Assert.IsType<GetAccessibilityTree>(engine.Sent[^1]);
        engine.Deliver(new ScrollPositionChanged(Page, 0, 100));
        engine.Deliver(new AccessibilityTree(Page, request.RequestId, [
            Node(1, 0, 0, "document", "Start"),
            Node(2, 1, 0, "heading", "Welcome", level: 2, y: 110),
            Node(3, 1, 1, "link", "Next page", states: AccessibilityStates.Focusable, y: 150),
            Node(4, 1, 2, "checkbox", "Remember me", states: AccessibilityStates.Focusable | AccessibilityStates.Checked, y: 900),
            Node(5, 1, 3, "textbox", "Email", value: "a@b.test", y: 180),
        ]));
        Pump(() => peer.GetChildren().Count == 2);

        var document = peer.GetChildren()[0];
        Assert.Equal(AutomationControlType.Document, document.GetAutomationControlType());
        Assert.Equal("Start", document.GetName());
        Assert.IsType<ScrollBar>(((ControlAutomationPeer)peer.GetChildren()[1]).Owner);
        var children = document.GetChildren();
        Assert.Equal([AutomationControlType.Text, AutomationControlType.Hyperlink, AutomationControlType.CheckBox, AutomationControlType.Edit],
            children.Select(child => child.GetAutomationControlType()));
        Assert.Equal(["Welcome", "Next page", "Remember me", "Email"], children.Select(child => child.GetName()));
        Assert.All(children, child => Assert.Same(document, child.GetParent()));
        Assert.Equal(2, children[0].GetHeadingLevel());
        Assert.True(children[1].IsKeyboardFocusable());
        Assert.Equal(ToggleState.On, children[2].GetProvider<IToggleProvider>()!.ToggleState);
        Assert.Equal("a@b.test", children[3].GetProvider<IValueProvider>()!.Value);
        Assert.Null(children[0].GetProvider<IInvokeProvider>());

        // Bounds: document CSS px, scrolled by the page and zoomed, in the window's coordinates.
        Assert.Equal(new Rect(10, 50, 80, 20), children[1].GetBoundingRectangle());
        Assert.False(children[1].IsOffscreen());
        Assert.True(children[2].IsOffscreen());
        view.ZoomFactor = 2;
        Assert.Equal(new Rect(20, 100, 160, 40), children[1].GetBoundingRectangle());

        var childrenChanged = 0;
        var names = new List<object?>();
        document.ChildrenChanged += (_, _) => childrenChanged++;
        children[0].PropertyChanged += (_, e) =>
        {
            if (e.Property == AutomationElementIdentifiers.NameProperty)
            {
                names.Add(e.NewValue);
            }
        };
        engine.Deliver(new AccessibilityTreeChanged(Page, [
            Node(2, 1, 0, "heading", "Welcome back", level: 2, y: 110),
            Node(6, 1, 2, "button", "Sign in", states: AccessibilityStates.Focusable, y: 200),
            Node(4, 1, 3, "checkbox", "Remember me", states: AccessibilityStates.Focusable | AccessibilityStates.Mixed, y: 900),
            Node(5, 1, 4, "textbox", "Email", value: "a@b.test", y: 180),
        ], [3]));
        Pump(() => childrenChanged > 0);

        Assert.Equal(["Welcome back"], names);
        Assert.Equal(["Welcome back", "Sign in", "Remember me", "Email"], document.GetChildren().Select(child => child.GetName()));
        Assert.Same(children[2], document.GetChildren()[2]);
        Assert.Equal(ToggleState.Indeterminate, children[2].GetProvider<IToggleProvider>()!.ToggleState);
        Assert.Null(children[1].GetParent());

        // A new document replaces the whole tree.
        engine.Deliver(new AccessibilityTreeChanged(Page, [Node(7, 0, 0, "document", "Next")], [1, 2, 4, 5, 6]));
        Pump(() => peer.GetChildren()[0].GetName() == "Next");
        Assert.Empty(peer.GetChildren()[0].GetChildren());
    });

    [Fact]
    public Task Focus_follows_the_engine_and_the_patterns_send_the_node_actions() => Run((view, engine) =>
    {
        var peer = Assert.IsType<WebViewAutomationPeer>(ControlAutomationPeer.CreatePeerForElement(view));
        var request = Assert.IsType<GetAccessibilityTree>(engine.Sent[^1]);
        engine.Deliver(new AccessibilityTree(Page, request.RequestId, [
            Node(1, 0, 0, "document", "Start"),
            Node(3, 1, 0, "link", "Next page", states: AccessibilityStates.Focusable | AccessibilityStates.Focused),
            Node(4, 1, 1, "checkbox", "Remember me", states: AccessibilityStates.Focusable),
            Node(8, 1, 2, "button", "Off", states: AccessibilityStates.Disabled),
        ]));
        Pump(() => peer.FocusedPeer is not null);
        var nodes = peer.GetChildren()[0].GetChildren();
        Assert.Same(nodes[0], peer.FocusedPeer);
        Assert.True(nodes[0].HasKeyboardFocus());

        engine.Deliver(new AccessibilityTreeChanged(Page, [
            Node(3, 1, 0, "link", "Next page", states: AccessibilityStates.Focusable),
            Node(4, 1, 1, "checkbox", "Remember me", states: AccessibilityStates.Focusable | AccessibilityStates.Focused),
        ], []));
        Pump(() => peer.FocusedPeer == nodes[1]);
        Assert.False(nodes[0].HasKeyboardFocus());
        Assert.True(nodes[1].HasKeyboardFocus());

        nodes[0].GetProvider<IInvokeProvider>()!.Invoke();
        Assert.Equal(new PerformAccessibilityAction(Page, 3, AccessibilityAction.Click), engine.Sent[^1]);
        nodes[1].GetProvider<IToggleProvider>()!.Toggle();
        Assert.Equal(new PerformAccessibilityAction(Page, 4, AccessibilityAction.Click), engine.Sent[^1]);
        nodes[0].SetFocus();
        Assert.Equal(new PerformAccessibilityAction(Page, 3, AccessibilityAction.Focus), engine.Sent[^1]);
        nodes[1].BringIntoView();
        Assert.Equal(new PerformAccessibilityAction(Page, 4, AccessibilityAction.ScrollIntoView), engine.Sent[^1]);
        Assert.False(nodes[2].IsEnabled());
        Assert.Throws<ElementNotEnabledException>(() => nodes[2].GetProvider<IInvokeProvider>()!.Invoke());
    });

    [Fact]
    public Task A_focus_move_in_the_page_raises_the_window_focus_event_with_the_node_peer() => Run((view, engine) =>
    {
        var window = Assert.IsType<Window>(TopLevel.GetTopLevel(view));
        var root = Assert.IsAssignableFrom<IRootProvider>(ControlAutomationPeer.CreatePeerForElement(window));
        var peer = Assert.IsType<WebViewAutomationPeer>(ControlAutomationPeer.CreatePeerForElement(view));
        view.Surface.Focus();
        var focused = new List<AutomationPeer?>();
        // The event the platform backends raise the system focus event from, and the focus they announce; Avalonia's reference
        // assemblies hide both, the runtime assembly has them.
        var getFocus = typeof(IRootProvider).GetMethod("GetFocus")!;
        typeof(IRootProvider).GetEvent("FocusChanged")!.AddEventHandler(root,
            new EventHandler((_, _) => focused.Add((AutomationPeer?)getFocus.Invoke(root, null))));

        var request = Assert.IsType<GetAccessibilityTree>(engine.Sent[^1]);
        engine.Deliver(new AccessibilityTree(Page, request.RequestId, [
            Node(1, 0, 0, "document", "Start"),
            Node(3, 1, 0, "link", "Next page", states: AccessibilityStates.Focusable | AccessibilityStates.Focused),
            Node(4, 1, 1, "checkbox", "Remember me", states: AccessibilityStates.Focusable),
        ]));
        Pump(() => focused.Count > 0);
        var nodes = peer.GetChildren()[0].GetChildren();
        Assert.Same(nodes[0], focused[^1]);
        Assert.Equal("Next page", focused[^1]!.GetName());
        Assert.True(focused[^1]!.HasKeyboardFocus());

        // Tab in the page: the engine reports the new focused node.
        engine.Deliver(new AccessibilityTreeChanged(Page, [
            Node(3, 1, 0, "link", "Next page", states: AccessibilityStates.Focusable),
            Node(4, 1, 1, "checkbox", "Remember me", states: AccessibilityStates.Focusable | AccessibilityStates.Focused),
        ], []));
        Pump(() => focused[^1] == nodes[1]);
        Assert.Equal(AutomationControlType.CheckBox, focused[^1]!.GetAutomationControlType());
        Assert.True(view.Surface.IsKeyboardFocusWithin);

        // A change that keeps the focused node raises no new focus event.
        var count = focused.Count;
        engine.Deliver(new AccessibilityTreeChanged(Page, [
            Node(4, 1, 1, "checkbox", "Remember me", states: AccessibilityStates.Focusable | AccessibilityStates.Focused | AccessibilityStates.Checked),
        ], []));
        engine.Deliver(new TitleChanged(Page, "Same focus"));
        Pump(() => view.Title == "Same focus");
        Assert.Equal(count, focused.Count);

        // No focused node in the page: the focus goes back to the surface, whose peer is the view's.
        engine.Deliver(new AccessibilityTreeChanged(Page, [
            Node(4, 1, 1, "checkbox", "Remember me", states: AccessibilityStates.Focusable),
        ], []));
        Pump(() => focused[^1] == peer);
        Assert.True(view.Surface.IsFocused);
    });

    [Fact]
    public Task Keys_text_shortcuts_and_wheel_reach_the_engine_through_the_focus_proxy() => Run((view, engine) =>
    {
        var window = Assert.IsType<Window>(TopLevel.GetTopLevel(view));
        var peer = Assert.IsType<WebViewAutomationPeer>(ControlAutomationPeer.CreatePeerForElement(view));
        view.Surface.Focus();
        var request = Assert.IsType<GetAccessibilityTree>(engine.Sent[^1]);
        engine.Deliver(new AccessibilityTree(Page, request.RequestId, [
            Node(1, 0, 0, "document", "Start"),
            Node(5, 1, 0, "textbox", "Email", states: AccessibilityStates.Focusable | AccessibilityStates.Focused),
        ]));
        Pump(() => peer.FocusedPeer is not null && window.FocusManager?.GetFocusedElement() != view.Surface);
        var proxy = Assert.IsAssignableFrom<Control>(window.FocusManager!.GetFocusedElement());
        Assert.Same(view.Surface, proxy.GetVisualParent());
        Assert.Same(peer.FocusedPeer, ControlAutomationPeer.CreatePeerForElement(proxy));

        var clipboard = window.Clipboard!;
        var written = clipboard.SetTextAsync("pasted");
        Pump(() => written.IsCompleted);
        var sent = engine.Sent.Count;

        foreach (var modifiers in new[] { RawInputModifiers.None, RawInputModifiers.Shift })
        {
            window.KeyPressQwerty(PhysicalKey.Tab, modifiers);
            window.KeyReleaseQwerty(PhysicalKey.Tab, modifiers);
        }

        window.KeyTextInput("ab");
        window.KeyPressQwerty(PhysicalKey.Backspace, RawInputModifiers.None);
        foreach (var key in new[] { PhysicalKey.A, PhysicalKey.C, PhysicalKey.X, PhysicalKey.V })
        {
            window.KeyPressQwerty(key, RawInputModifiers.Control);
            window.KeyReleaseQwerty(key, RawInputModifiers.Control);
        }

        window.KeyPressQwerty(PhysicalKey.PageDown, RawInputModifiers.None);
        window.MouseWheel(new Point(50, 50), new Vector(0, -1));
        Pump(() => engine.Sent.OfType<PasteText>().Any());

        var input = engine.Sent.Skip(sent).ToList();
        Assert.Equal([("Tab", Modifiers.None), ("Tab", Modifiers.Shift), ("Backspace", Modifiers.None), ("a", Modifiers.Control),
                ("c", Modifiers.Control), ("x", Modifiers.Control), ("v", Modifiers.Control), ("PageDown", Modifiers.None)],
            input.OfType<KeyInput>().Where(k => k.Action == KeyAction.Down).Select(k => (k.Key, k.Modifiers)));
        Assert.Equal("ab", string.Concat(input.OfType<TextInput>().Select(t => t.Text)));
        Assert.Equal(new PasteText(Page, "pasted"), Assert.Single(input.OfType<PasteText>()));
        Assert.Equal(1, Assert.Single(input.OfType<WheelInput>()).DeltaY);
        // Tab stays in the page: the proxy keeps Avalonia's focus.
        Assert.Same(proxy, window.FocusManager.GetFocusedElement());
    });

    [Fact]
    public Task Without_a_screen_reader_the_surface_keeps_the_focus() => Run((view, engine) =>
    {
        view.Surface.Focus();
        engine.Deliver(new AccessibilityTreeChanged(Page, [
            Node(1, 0, 0, "document", "Start"),
            Node(3, 1, 0, "link", "Next page", states: AccessibilityStates.Focusable | AccessibilityStates.Focused),
        ], []));
        engine.Deliver(new TitleChanged(Page, "Applied"));
        Pump(() => view.Title == "Applied");

        Assert.True(view.Surface.IsFocused);
        Assert.Same(view.Surface, TopLevel.GetTopLevel(view)!.FocusManager!.GetFocusedElement());
    });

    private static AccessibilityNode Node(int id, int parent, int index, string role, string name, AccessibilityStates states = default,
        int level = 0, string value = "", float y = 0) =>
        new(id, parent, index, role, name, string.Empty, value, states, level, 10, y, 80, 20);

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
