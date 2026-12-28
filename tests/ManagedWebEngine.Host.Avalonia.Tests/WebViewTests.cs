using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.TextInput;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ManagedWebEngine.TestDoubles;

namespace ManagedWebEngine.Host.Avalonia.Tests;

/// <summary>
/// The web view as the Avalonia wrapper of its core, in a headless window against the scripted engine connection: the page
/// surface's size, its Avalonia properties and forwarded events, the crash page, the clipboard, the automation peers, the
/// focus proxy and the input mapping. The core's own logic (history, link and navigation decisions, zoom, frames, crash
/// state) is tested without a UI framework in tests/ManagedWebEngine.Host.Core.Tests.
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
            m => Assert.IsType<SetUserAgentMasks>(m),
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
    public Task The_mask_events_and_state_of_the_core_reach_the_view() => Run((view, engine) =>
    {
        var masks = new UserAgentMaskList();
        view.UserAgentMasks = masks;
        var events = new List<string>();
        view.UserAgentMaskRequested += (_, e) => events.Add($"requested {e.Site}");
        view.UserAgentMaskActive += (_, e) => events.Add($"active {e.Site} {e.MaskUserAgent}");
        view.UserAgentMaskEnded += (_, e) => events.Add($"ended {e.Site}");

        view.ShowUserAgentMaskWarning();
        Assert.Equal(new ShowUserAgentMaskWarning(Page), engine.Sent[^1]);
        engine.Deliver(new UserAgentMaskRequested(Page, "start.test", "own", "firefox"));
        engine.Deliver(new UserAgentMaskActive(Page, "start.test", "firefox"));
        Pump(() => view.IsUserAgentMasked);
        Assert.Equal("start.test", view.MaskedSite);
        Assert.Equal(["start.test"], masks.Sites);

        view.EndUserAgentMask("start.test");
        Assert.IsType<Reload>(engine.Sent[^1]);
        Assert.Empty(masks.Sites);
        engine.Deliver(new UserAgentMaskEnded(Page, "start.test"));
        Pump(() => !view.IsUserAgentMasked);
        Assert.Null(view.MaskedSite);
        Assert.Equal(["requested start.test", "active start.test firefox", "ended start.test"], events);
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
    public Task The_context_menu_request_of_the_engine_is_forwarded_by_the_view() => Run((view, engine) =>
    {
        WebViewContextMenuRequestedEventArgs? requested = null;
        view.ContextMenuRequested += (_, e) => requested = e;

        engine.Deliver(new ContextMenuRequested(Page, 30, 40, "https://start.test/next", "Next", null, ContextMenuMediaKind.None, null,
            false, "https://start.test/", "https://start.test/", 7));
        Pump(() => requested is not null);

        Assert.Equal((30d, 40d, "https://start.test/next", 7L), (requested!.X, requested.Y, requested.LinkUrl, requested.SelectedNodeId));
    });

    [Fact]
    public Task A_file_dropped_from_the_operating_system_reaches_the_engine_by_its_path_and_the_answered_effect_comes_back() =>
        Run((view, engine) =>
        {
            var path = Path.Combine(Path.GetTempPath(), $"drop-{Guid.NewGuid():N}.txt");
            File.WriteAllText(path, "dropped");
            try
            {
                var all = DragEffects.Copy | DragEffects.Move;
                Assert.Equal(DragEffects.None, view.DragFromSystem(ExternalDragAction.Enter, new Point(10, 20), [path], all, null));
                var enter = Assert.IsType<ExternalDrag>(engine.Sent[^1]);
                Assert.Equal((ExternalDragAction.Enter, new ChosenFile(path)), (enter.Action, Assert.Single(enter.Paths!)));

                engine.Deliver(new DropEffectChanged(Page, DragEffects.Copy));
                Pump(() => view.Core.DropEffect == DragEffects.Copy);
                Assert.Equal(DragEffects.Copy, view.DragFromSystem(ExternalDragAction.Drop, new Point(10, 20), [path], all, null));
                var drop = Assert.IsType<ExternalDrag>(engine.Sent[^1]);
                Assert.Equal((ExternalDragAction.Drop, all, new ChosenFile(path)), (drop.Action, drop.Allowed, Assert.Single(drop.Paths!)));
            }
            finally
            {
                File.Delete(path);
            }
        });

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
    public Task Editing_hosts_are_not_read_only_also_with_a_role_of_their_own() => Run((view, engine) =>
    {
        var peer = Assert.IsType<WebViewAutomationPeer>(ControlAutomationPeer.CreatePeerForElement(view));
        var request = Assert.IsType<GetAccessibilityTree>(engine.Sent[^1]);
        var editable = AccessibilityStates.Focusable | AccessibilityStates.Editable | AccessibilityStates.Multiline;
        engine.Deliver(new AccessibilityTree(Page, request.RequestId, [
            Node(1, 0, 0, "document", "Start"),
            // <div contenteditable> and <div role="note" contenteditable> (#1385), a read-only text field and a note.
            Node(2, 1, 0, "textbox", "Story", states: editable, value: "Once upon a time"),
            Node(3, 1, 1, "note", "Remark", states: editable),
            Node(4, 1, 2, "textbox", "Fixed", states: AccessibilityStates.Focusable, value: "x"),
            Node(5, 1, 3, "note", "Plain"),
        ]));
        Pump(() => peer.GetChildren().Count == 2 && peer.GetChildren()[0].GetChildren().Count == 4);
        var nodes = peer.GetChildren()[0].GetChildren();

        Assert.Equal(AutomationControlType.Edit, nodes[0].GetAutomationControlType());
        Assert.False(nodes[0].GetProvider<IValueProvider>()!.IsReadOnly);
        Assert.Equal("Once upon a time", nodes[0].GetProvider<IValueProvider>()!.Value);
        Assert.False(nodes[1].GetProvider<IValueProvider>()!.IsReadOnly);
        // A text field keeps its role-based value pattern; a note that is not editable offers none.
        Assert.False(nodes[2].GetProvider<IValueProvider>()!.IsReadOnly);
        Assert.Null(nodes[3].GetProvider<IValueProvider>());
    });

    [Fact]
    public Task The_text_input_method_client_sends_the_composition_and_places_the_candidate_window_at_the_caret() => Run((view, engine) =>
    {
        view.Surface.Focus();
        // The client Avalonia's IME backends (Windows IMM, IBus, Fcitx) ask the focused element for.
        var request = new TextInputMethodClientRequestedEventArgs { RoutedEvent = InputElement.TextInputMethodClientRequestedEvent };
        view.Surface.RaiseEvent(request);
        var client = Assert.IsType<PageTextInputClient>(request.Client);
        Assert.True(client.SupportsPreedit);
        Assert.Same(view.Surface, client.TextViewVisual);
        var moved = 0;
        client.CursorRectangleChanged += (_, _) => moved++;
        var sent = engine.Sent.Count;

        client.SetPreeditText("ka", 1);
        client.SetPreeditText("kan");
        client.SetPreeditText(null);
        view.Surface.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = "KAN" });
        client.SetPreeditText("x");
        client.SetPreeditText(null);
        Pump(() => engine.Sent.OfType<CompositionCancel>().Any());
        view.Surface.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = "y" });

        Assert.Equal<HostMessage>(
        [
            new CompositionUpdate(Page, "ka", 1, 1), new CompositionUpdate(Page, "kan", 3, 3), new CompositionCommit(Page, "KAN"),
            new CompositionUpdate(Page, "x", 1, 1), new CompositionCancel(Page), new TextInput(Page, "y") { Sequence = 1 },
        ], engine.Sent.Skip(sent).Where(m => m is CompositionUpdate or CompositionCommit or CompositionCancel or TextInput));

        // The engine's caret of the focused field is the IME's cursor rectangle.
        engine.Deliver(new TextInputCaret(Page, true, 40, 12, 1, 18));
        Pump(() => moved > 0);
        Assert.Equal(new Rect(40 / view.Core.Scale, 12 / view.Core.Scale, 1, 18 / view.Core.Scale), client.CursorRectangle);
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
        Assert.Equal(PageSurface.WheelClickPixels, Assert.Single(input.OfType<WheelInput>()).DeltaY);
        // Tab stays in the page: the proxy keeps Avalonia's focus.
        Assert.Same(proxy, window.FocusManager.GetFocusedElement());
    });

    [Fact]
    public Task Wheel_clicks_go_as_smooth_pixels_and_fractional_deltas_as_precise_pixels() => Run((view, engine) =>
    {
        var window = Assert.IsType<Window>(TopLevel.GetTopLevel(view));
        Assert.True(view.IsSmoothWheelScrollingEnabled);
        var sent = engine.Sent.Count;

        // Two wheel clicks down, a touchpad's fraction of one (as XInput2's smooth scroll gives), and a click with the
        // animation turned off (#1459).
        window.MouseWheel(new Point(50, 50), new Vector(0, -1));
        window.MouseWheel(new Point(50, 50), new Vector(0, -2));
        window.MouseWheel(new Point(50, 50), new Vector(0.5, 0.25));
        view.IsSmoothWheelScrollingEnabled = false;
        window.MouseWheel(new Point(50, 50), new Vector(0, -1));
        Pump(() => engine.Sent.Skip(sent).OfType<WheelInput>().Count() == 4);

        var wheels = engine.Sent.Skip(sent).OfType<WheelInput>().ToList();
        Assert.All(wheels, w => Assert.Equal(WheelDeltaMode.Pixel, w.Mode));
        Assert.Equal([(0f, 40f, true), (0f, 80f, true), (-20f, -10f, false), (0f, 40f, false)],
            wheels.Select(w => (w.DeltaX, w.DeltaY, w.Smooth)));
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

    [Fact]
    public Task The_print_preview_asks_only_for_the_pages_in_view_and_greys_out_the_printer_without_a_dialog() => Run((view, engine) =>
    {
        PrintPreviewDialog? opened = null;
        view.PrintPreviewOpening = dialog =>
        {
            opened = dialog;
            dialog.SystemPrintAvailable = () => Task.FromResult(false);
        };
        var closed = view.ShowPrintPreviewAsync();

        // The layout asks for the first page only: it tells the page count (100) and the page size.
        var layout = NextPreview(engine, 0);
        Assert.Equal(("1", string.Empty, 0.6f), (layout.PreviewPages, layout.PageRanges, layout.RasterScale));
        AnswerPreview(engine, layout, 100, 1);
        var preview = opened!;
        Pump(() => !preview.IsBusy && preview.PrinterHint is not null);
        Assert.Equal(100, preview.PageNumbers.Count);
        Assert.Equal([1], preview.RenderedPages);
        Assert.Equal("Seite 1 von 100", preview.PageLabel);
        // Without a system print dialog "Drucker" is greyed out with a hint; the PDF is chosen.
        Assert.False(preview.IsPrinterAvailable);
        Assert.True(preview.IsPdf);
        Assert.Single(engine.Sent.OfType<PrintToPdf>());

        // Going to page 50 asks for the pages in view there, not for the others.
        preview.GoToPage(49);
        var visible = NextPreview(engine, 1);
        Assert.StartsWith("50", visible.PreviewPages, StringComparison.Ordinal);
        AnswerPreview(engine, visible, 100, 50);
        Pump(() => !preview.IsBusy);
        Assert.Equal([1, 50], preview.RenderedPages);
        Assert.Equal("Seite 50 von 100", preview.PageLabel);

        // An option lays the preview out anew with it; closing ends the preview session.
        preview.PagesBox.Text = "3-4";
        var ranged = NextPreview(engine, 2);
        Assert.Equal(("3", "3-4"), (ranged.PreviewPages, ranged.PageRanges));
        AnswerPreview(engine, ranged, 100, 3);
        Pump(() => !preview.IsBusy && preview.PageNumbers.Count == 2);
        Assert.Equal([3, 4], preview.PageNumbers);
        preview.Close();
        Pump(() => closed.IsCompleted);
        Assert.IsType<EndPrintPreview>(engine.Sent[^1]);
    });

    [Fact]
    public Task The_print_preview_navigation_reaches_the_last_page_also_when_it_cannot_scroll_to_the_top_of_the_view() => Run((view, engine) =>
    {
        PrintPreviewDialog? opened = null;
        view.PrintPreviewOpening = dialog =>
        {
            opened = dialog;
            dialog.SystemPrintAvailable = () => Task.FromResult(false);
        };
        var closed = view.ShowPrintPreviewAsync();

        // Two A5 landscape pages: both fit into the view almost, so the second never reaches its top.
        AnswerPreview(engine, NextPreview(engine, 0), 2, 1, 793.7f, 559.4f);
        var preview = opened!;
        Pump(() => engine.Sent.OfType<PrintToPdf>().Count() > 1);
        Assert.Equal(("2", 2), (engine.Sent.OfType<PrintToPdf>().Last().PreviewPages, preview.PageNumbers.Count));
        AnswerPreview(engine, engine.Sent.OfType<PrintToPdf>().Last(), 2, 2, 793.7f, 559.4f);
        Pump(() => !preview.IsBusy);
        Assert.Equal("Seite 1 von 2", preview.PageLabel);

        preview.GoToPage(preview.CurrentPageIndex + 1);
        Pump(() => !preview.IsBusy);
        Assert.Equal(("Seite 2 von 2", 1), (preview.PageLabel, preview.CurrentPageIndex));
        // Back to the first page, and again to the last.
        preview.GoToPage(preview.CurrentPageIndex - 1);
        Pump(() => !preview.IsBusy);
        Assert.Equal("Seite 1 von 2", preview.PageLabel);
        preview.GoToPage(1);
        Pump(() => !preview.IsBusy);
        Assert.Equal("Seite 2 von 2", preview.PageLabel);
        preview.Close();
        Pump(() => closed.IsCompleted);
    });

    [Fact]
    public Task A_page_of_another_size_gets_a_sheet_of_its_size_and_the_pages_below_it_move() => Run((view, engine) =>
    {
        PrintPreviewDialog? opened = null;
        view.PrintPreviewOpening = dialog =>
        {
            opened = dialog;
            dialog.SystemPrintAvailable = () => Task.FromResult(false);
        };
        var closed = view.ShowPrintPreviewAsync();

        // Three pages: A4 portrait, then a landscape one (its own @page), then portrait again.
        AnswerPreview(engine, NextPreview(engine, 0), 3, 1);
        var preview = opened!;
        Pump(() => !preview.IsBusy && preview.PageNumbers.Count == 3);
        preview.GoToPage(1);
        var request = NextPreview(engine, 1);
        Assert.StartsWith("2", request.PreviewPages, StringComparison.Ordinal);
        AnswerPreview(engine, request, 3, 2, 1122.5f, 793.7f);
        Pump(() => preview.PageImage(2) is not null);
        var (first, second, third) = (preview.Sheet(1)!.Value, preview.Sheet(2)!.Value, preview.Sheet(3)!.Value);
        Assert.Equal((673.5, 476.2), (Math.Round(second.Width, 1), Math.Round(second.Height, 1)));
        Assert.Equal((476.2, 673.5), (Math.Round(first.Width, 1), Math.Round(first.Height, 1)));
        // The landscape sheet is lower than the others: the third page starts right below it.
        Assert.Equal(second.Top + second.Height + 36, third.Top, 3);
        preview.Close();
        Pump(() => closed.IsCompleted);
    });

    [Fact]
    public Task Every_option_of_the_print_preview_reaches_the_preview_the_system_print_dialog_and_the_pdf() => Run((view, engine) =>
    {
        var folder = Directory.CreateTempSubdirectory("mwe-preview-options-").FullName;
        try
        {
            PrintPreviewDialog? opened = null;
            SystemPrintOptions? printed = null;
            view.PrintPreviewOpening = dialog =>
            {
                opened = dialog;
                dialog.SystemPrintAvailable = () => Task.FromResult(true);
                dialog.Printer = options =>
                {
                    printed = options;
                    return Task.FromResult(SystemPrintResult.Cancelled);
                };
                dialog.ChoosePdfPath = name => Task.FromResult<string?>(Path.Combine(folder, name));
            };
            var closed = view.ShowPrintPreviewAsync();
            AnswerPreview(engine, NextPreview(engine, 0), 5, 1);
            var preview = opened!;
            Pump(() => !preview.IsBusy && preview.IsPrinterAvailable);
            Assert.False(preview.IsPdf);

            // An invalid page range shows no pages and asks the engine for nothing until it is valid again.
            preview.PagesBox.Text = "4-2";
            Pump(() => !preview.IsBusy);
            Assert.Empty(preview.PageNumbers);
            Assert.False(preview.PrintButton.IsEnabled);
            Assert.Single(engine.Sent.OfType<PrintToPdf>());

            // Letter, landscape, minimal margins (5 mm), 50 %, backgrounds, headers and footers and pages 2-3.
            preview.PaperBox.SelectedIndex = 3;
            preview.OrientationBox.SelectedIndex = 1;
            preview.MarginsBox.SelectedIndex = 2;
            preview.ScaleBox.Value = 50;
            preview.BackgroundsBox.IsChecked = true;
            preview.HeadersBox.IsChecked = true;
            var answered = engine.Sent.OfType<PrintToPdf>().Count();
            preview.PagesBox.Text = "2-3";
            AnswerUntilIdle(engine, preview, 5, answered);
            Assert.Equal([2, 3], preview.PageNumbers);
            var shown = engine.Sent.OfType<PrintToPdf>().Last();
            Assert.Equal((816f, 1056f, true), (MathF.Round(shown.PaperWidth), MathF.Round(shown.PaperHeight), shown.Landscape));
            Assert.Equal([18.9f, 18.9f, 18.9f, 18.9f], new[] { shown.MarginTop, shown.MarginRight, shown.MarginBottom, shown.MarginLeft }
                .Select(margin => MathF.Round(margin!.Value, 1)));
            Assert.Equal((0.5f, true, true, "2-3"), (shown.Scale, shown.Backgrounds, shown.HeadersAndFooters, shown.PageRanges));

            // "Drucken": the system print dialog gets the same options.
            preview.PrintButton.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump(() => printed is not null && !preview.IsBusy);
            Assert.Equal(new SystemPrintOptions
            {
                OwnerWindow = printed!.OwnerWindow, Title = view.Title, PaperSize = PdfPaperSize.Letter, Orientation = PdfOrientation.Landscape,
                Margins = new PdfMargins(5, 5, 5, 5), Scale = 0.5, PrintBackground = true, PageRanges = "2-3", HeadersAndFooters = true,
            }, printed);
            // Cancelled there: the preview stays open.
            Assert.True(preview.IsVisible);

            // "Speichern": the PDF is printed with the same options (no preview pages) into the chosen file.
            preview.IsPdf = true;
            var before = engine.Sent.OfType<PrintToPdf>().Count();
            preview.PrintButton.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump(() => engine.Sent.OfType<PrintToPdf>().Count() > before);
            var saved = engine.Sent.OfType<PrintToPdf>().Last();
            Assert.Equal(shown with { RequestId = saved.RequestId, RasterScale = 0, PreviewPages = null }, saved);
            engine.Deliver(new PrintData(Page, saved.RequestId, "%PDF-"u8.ToArray()));
            engine.Deliver(new PrintFinished(Page, saved.RequestId, 2, null) { TotalPages = 5 });
            Pump(() => closed.IsCompleted);
            Assert.Equal((Path.Combine(folder, preview.SavedPath is { } path ? Path.GetFileName(path) : "-"), 2), (preview.SavedPath, preview.SavedPageCount));
            Assert.Equal("%PDF-"u8.ToArray(), File.ReadAllBytes(preview.SavedPath!));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    });

    // Answers every preview request (its first page) until the preview is idle.
    private static void AnswerUntilIdle(ScriptedEngineConnection engine, PrintPreviewDialog preview, int total, int answered)
    {
        while (true)
        {
            Pump(() => engine.Sent.OfType<PrintToPdf>().Count() > answered || !preview.IsBusy);
            var requests = engine.Sent.OfType<PrintToPdf>().ToList();
            if (requests.Count == answered)
            {
                return;
            }

            var request = requests[answered++];
            AnswerPreview(engine, request, total, int.Parse(request.PreviewPages!.Split('-')[0], System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    private static PrintToPdf NextPreview(ScriptedEngineConnection engine, int index)
    {
        Pump(() => engine.Sent.OfType<PrintToPdf>().Count() > index);
        return engine.Sent.OfType<PrintToPdf>().ElementAt(index);
    }

    // A page (A4 portrait unless given, in CSS px) at the request's scale, one band, and the document's page count.
    private static void AnswerPreview(ScriptedEngineConnection engine, PrintToPdf request, int total, int number, float pageWidth = 793.7f,
        float pageHeight = 1122.5f)
    {
        var (width, height) = ((int)Math.Ceiling(pageWidth * request.RasterScale), (int)Math.Ceiling(pageHeight * request.RasterScale));
        engine.Deliver(new PrintBand(Page, request.RequestId, 0, width, height, 0, new byte[width * height * 4])
        {
            PageNumber = number, PageWidth = pageWidth, PageHeight = pageHeight,
        });
        engine.Deliver(new PrintFinished(Page, request.RequestId, 1, null) { TotalPages = total });
    }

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
