using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using ManagedWebEngine.TestDoubles;
using Key = System.Windows.Input.Key;

namespace ManagedWebEngine.Host.Wpf.Tests;

/// <summary>
/// The WPF web view as the wrapper of its core against the scripted engine connection, on an STA thread: the page surface's
/// size, the properties and forwarded events, the frames in the WriteableBitmap, the crash page, the input mapping with the IME
/// and the automation peers. The core's own logic (history, link and navigation decisions, zoom, frames, crash state) is tested
/// without a UI framework in tests/ManagedWebEngine.Host.Core.Tests; the scenarios here are those of the Avalonia control's tests.
/// </summary>
public sealed class WebViewTests
{
    private static readonly PageId Page = new(1);

    [Fact]
    public Task The_first_layout_creates_the_page_and_a_navigation_that_waited_for_it_follows() => Run((view, engine) =>
    {
        Assert.Collection(engine.Sent,
            m =>
            {
                var create = Assert.IsType<CreatePage>(m);
                Assert.Equal((int)Math.Ceiling(view.Surface.ActualWidth * view.Core.Scale), create.Width);
                Assert.Equal((int)Math.Ceiling(view.Surface.ActualHeight * view.Core.Scale), create.Height);
            },
            m => Assert.Equal(new SetHistoryLength(Page, 1), m),
            m => Assert.Equal("https://start.test/", Assert.IsType<Navigate>(m).Url));
        Assert.True(view.Surface.ActualWidth > 0);
        Assert.True(view.ScrollBar.ActualWidth > 0);
        Assert.Equal(400, view.Surface.ActualWidth + view.ScrollBar.ActualWidth, 3);
        Assert.Equal("https://start.test/", view.Source);
        Assert.True(view.IsLoading);
        Assert.False(view.CanGoBack);
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_certificate_state_is_a_bindable_property_and_the_continue_request_reaches_the_host() => Run(async (view, engine) =>
    {
        var requested = new List<string>();
        view.CertificateErrorContinueRequested += (_, e) =>
        {
            requested.Add(e.Host);
            e.Cancel = true;
        };
        view.Navigate("https://router.test/");
        engine.Deliver(new NavigationFailed(Page, LastNavigate(engine).Navigation, "https://router.test/", NavigationError.Certificate, "untrusted"));
        engine.Deliver(new CertificateErrorContinueRequested(Page, "https://router.test/", "router.test", CertificateErrorKind.Untrusted,
            "CN=router.test", "CN=router.test", 0, 1, "AB12"));
        await Sta.Until(() => requested.Count == 1);
        Assert.Empty(engine.Sent.OfType<ContinueWithCertificateError>());

        var changes = 0;
        System.ComponentModel.DependencyPropertyDescriptor.FromProperty(WebView.IsCertificateErrorAllowedProperty, typeof(WebView))
            .AddValueChanged(view, (_, _) => changes++);
        view.Navigate("https://router.test/");
        engine.Deliver(new NavigationCommitted(Page, LastNavigate(engine).Navigation, "https://router.test/", 200) { CertificateErrorAllowed = true });
        await Sta.Until(() => view.IsCertificateErrorAllowed);
        Assert.Equal(1, changes);
    });

    [Fact]
    public Task Back_and_forward_walk_the_history_and_a_clicked_link_navigates() => Run(async (view, engine) =>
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
        Assert.True(view.CanGoBack);
        Assert.False(view.CanGoForward);

        view.Source = "https://b.test/";
        Assert.Equal("https://b.test/", LastNavigate(engine).Url);

        var clicked = new List<string>();
        view.LinkClicked += (sender, e) =>
        {
            Assert.Same(view, sender);
            clicked.Add(e.Url);
        };
        engine.Deliver(new LinkClicked(Page, "https://c.test/"));
        await Sta.Until(() => LastNavigate(engine).Url == "https://c.test/");
        Assert.Equal(["https://c.test/"], clicked);
        Assert.Equal("https://c.test/", view.Source);
    });

    [Fact]
    public Task The_context_menu_request_is_forwarded_with_the_view_as_sender() => Run(async (view, engine) =>
    {
        WebViewContextMenuRequestedEventArgs? requested = null;
        object? sender = null;
        view.ContextMenuRequested += (s, e) => (sender, requested) = (s, e);

        engine.Deliver(new ContextMenuRequested(Page, 30, 40, null, null, "https://start.test/a.png", ContextMenuMediaKind.Image, null,
            false, "https://start.test/", "https://start.test/", 7));
        await Sta.Until(() => requested is not null);

        Assert.Same(view, sender);
        Assert.Equal(("https://start.test/a.png", ContextMenuMediaKind.Image, 7L), (requested!.MediaUrl, requested.MediaKind, requested.SelectedNodeId));
    });

    [Fact]
    public Task Events_and_title_are_forwarded_with_the_view_as_sender() => Run(async (view, engine) =>
    {
        var events = new List<string>();
        view.NavigationStarted += (s, e) => events.Add($"started {e.Url} {s == view}");
        view.NavigationCommitted += (s, e) => events.Add($"committed {e.Url} {s == view}");
        view.TitleChanged += (s, e) => events.Add($"title {e.Title} {s == view}");
        var navigation = LastNavigate(engine).Navigation;

        engine.Deliver(new NavigationStarted(Page, navigation, "https://start.test/"));
        engine.Deliver(new NavigationCommitted(Page, navigation, "https://start.test/home", 200));
        engine.Deliver(new TitleChanged(Page, "Home"));
        await Sta.Until(() => events.Count == 3);

        Assert.Equal(["started https://start.test/ True", "committed https://start.test/home True", "title Home True"], events);
        Assert.Equal("Home", view.Title);
        Assert.Equal("https://start.test/home", view.Source);
    });

    [Fact]
    public Task Frames_go_into_a_premultiplied_bgra_writeable_bitmap_in_device_pixels() => Run(async (view, engine) =>
    {
        var width = (int)Math.Ceiling(view.Surface.ActualWidth * view.Core.Scale);
        var height = (int)Math.Ceiling(view.Surface.ActualHeight * view.Core.Scale);
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            // Opaque blue (B, G, R, A).
            pixels[i] = 0xFF;
            pixels[i + 3] = 0xFF;
        }

        var frame = engine.DeliverFrame(Page, width, height, pixels, (float)view.Core.Scale);
        await Sta.Until(() => view.Surface.Bitmap is not null);

        var bitmap = view.Surface.Bitmap!;
        Assert.Equal(width, bitmap.PixelWidth);
        Assert.Equal(height, bitmap.PixelHeight);
        Assert.Equal(PixelFormats.Pbgra32, bitmap.Format);
        var pixel = new byte[4];
        bitmap.CopyPixels(new Int32Rect(width / 2, height / 2, 1, 1), pixel, 4, 0);
        Assert.Equal(new byte[] { 0xFF, 0, 0, 0xFF }, pixel);
        Assert.Contains(new FrameAck(Page, frame.FrameId), engine.Sent);
    });

    [Fact]
    public Task A_crashed_page_shows_the_crash_page_and_reload_hides_it() => Run(async (view, engine) =>
    {
        var crashes = 0;
        view.Crashed += (_, _) => crashes++;
        engine.Deliver(new PageCrashed(Page, PageCrashReason.Exited, "The renderer process exited."));
        await Sta.Until(() => view.IsCrashed);

        Assert.Equal(1, crashes);
        Assert.Equal(Visibility.Visible, view.CrashPage.Visibility);

        view.Reload();
        Assert.False(view.IsCrashed);
        Assert.Equal(Visibility.Collapsed, view.CrashPage.Visibility);
        Assert.IsType<Reload>(engine.Sent.Last(m => m is Reload));
    });

    [Fact]
    public Task Zoom_goes_to_the_core_clamped_and_scales_the_device_scale_of_the_viewport() => Run((view, engine) =>
    {
        view.ZoomFactor = 2;
        Assert.Equal(2, view.Core.ZoomFactor);
        Assert.Equal(2 * view.Core.Scale, Assert.IsType<Resize>(engine.Sent.Last(m => m is Resize)).DeviceScale, 3);

        view.ZoomFactor = 10;
        Assert.Equal(WebView.MaxZoomFactor, view.ZoomFactor);
        Assert.Equal(WebView.MaxZoomFactor, view.Core.ZoomFactor);
        return Task.CompletedTask;
    });

    [Fact]
    public Task An_ime_composition_goes_to_the_page_and_its_result_commits_it() => Run(async (view, engine) =>
    {
        var surface = view.Surface;
        Assert.True(InputMethod.GetIsInputMethodEnabled(surface));

        // The IME composes: WPF raises TextInputStart and TextInputUpdate while the text is not committed yet (#1384).
        var composing = new TextComposition(InputManager.Current, surface, "にほん");
        surface.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, composing) { RoutedEvent = TextCompositionManager.TextInputStartEvent });
        surface.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, composing) { RoutedEvent = TextCompositionManager.TextInputUpdateEvent });
        Assert.DoesNotContain(engine.Sent, m => m is TextInput);
        Assert.Equal(new CompositionUpdate(Page, "にほん", 3, 3), engine.Sent.Last(m => m is CompositionUpdate));

        // The composition is committed: its result commits the page's composition.
        var committed = new TextComposition(InputManager.Current, surface, "日本");
        var input = new TextCompositionEventArgs(Keyboard.PrimaryDevice, committed) { RoutedEvent = TextCompositionManager.TextInputEvent };
        surface.RaiseEvent(input);
        Assert.True(input.Handled);
        Assert.Equal(new CompositionCommit(Page, "日本"), engine.Sent[^1]);

        // Another one ends with an empty result: canceled. Text typed after it is text input again.
        surface.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, composing) { RoutedEvent = TextCompositionManager.TextInputStartEvent });
        surface.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, new TextComposition(InputManager.Current, surface, string.Empty))
            { RoutedEvent = TextCompositionManager.TextInputEvent });
        Assert.Equal(new CompositionCancel(Page), engine.Sent[^1]);
        surface.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, committed) { RoutedEvent = TextCompositionManager.TextInputEvent });
        // Numbered as every input (#1460).
        var text = Assert.IsType<TextInput>(engine.Sent[^1]);
        Assert.Equal(new TextInput(Page, "日本"), text with { Sequence = 0 });
        Assert.True(text.Sequence > 0);

        // The page's caret, in DIPs, is where the IME's windows go (placed through the window's HwndSource).
        engine.Deliver(new TextInputCaret(Page, true, 40, 12, 1, 18));
        await Sta.Until(() => view.Core.TextInputCaret is not null);
        Assert.Equal(new WebViewRect(40 / view.Core.Scale, 12 / view.Core.Scale, 1 / view.Core.Scale, 18 / view.Core.Scale), view.Core.TextInputCaret);
    });

    [Fact]
    public Task Typed_text_with_spaces_and_backspace_reach_the_engine_through_the_surface() => Run((view, engine) =>
    {
        var surface = view.Surface;
        var source = new TestPresentationSource();

        // "a b", then Backspace, as WPF raises them: the keys first, the characters as text input after them.
        Type(surface, "a");
        var space = KeyDown(surface, source, Key.Space);
        Type(surface, " ");
        Type(surface, "b");
        var backspace = KeyDown(surface, source, Key.Back);

        // Space goes to the engine as a key but stays unhandled: only then does WPF translate the key-down into the space
        // character, which the page's focused text field inserts. Backspace is the engine's alone.
        Assert.False(space.Handled);
        Assert.True(backspace.Handled);
        Assert.Equal(
            ["text a", "key  ", "text  ", "text b", "key Backspace"],
            engine.Sent.Where(m => m is TextInput or KeyInput)
                .Select(m => m is TextInput text ? $"text {text.Text}" : $"key {((KeyInput)m).Key}"));
        Assert.All(engine.Sent.OfType<KeyInput>(), key => Assert.Equal(KeyAction.Down, key.Action));
        return Task.CompletedTask;
    });

    [Fact]
    public void Wpf_input_maps_onto_the_core_input_as_in_the_avalonia_control()
    {
        Assert.Equal("Tab", PageSurface.DomKeyOf(Key.Tab, ModifierKeys.None));
        Assert.Equal("ArrowDown", PageSurface.DomKeyOf(Key.Down, ModifierKeys.None));
        Assert.Equal("Backspace", PageSurface.DomKeyOf(Key.Back, ModifierKeys.None));
        Assert.Equal(" ", PageSurface.DomKeyOf(Key.Space, ModifierKeys.None));
        Assert.Equal("c", PageSurface.DomKeyOf(Key.C, ModifierKeys.Control));
        Assert.Null(PageSurface.DomKeyOf(Key.C, ModifierKeys.None));
        Assert.Null(PageSurface.DomKeyOf(Key.Q, ModifierKeys.Control));

        Assert.Equal(Modifiers.Control | Modifiers.Shift, PageSurface.ModifiersOf(ModifierKeys.Control | ModifierKeys.Shift));
        Assert.Equal(MouseButton.Left, PageSurface.ButtonOf(System.Windows.Input.MouseButton.Left));
        Assert.Equal(MouseButton.Back, PageSurface.ButtonOf(System.Windows.Input.MouseButton.XButton1));

        // One notch down: WPF reports -120; the DOM scrolls down with a positive delta.
        var wheel = PageSurface.WheelOf(5, 6, -120, Modifiers.None, 42);
        Assert.Equal(new WebViewWheelInput(5, 6, 0, 1, WheelDeltaMode.Line, Modifiers.None, 42), wheel);

        Assert.Null(PageSurface.CursorOf(CursorKind.Default));
        Assert.Same(Cursors.Hand, PageSurface.CursorOf(CursorKind.Pointer));
        Assert.Same(Cursors.IBeam, PageSurface.CursorOf(CursorKind.Text));
        Assert.Same(Cursors.SizeWE, PageSurface.CursorOf(CursorKind.ColResize));
    }

    [Fact]
    public Task Editing_hosts_are_not_read_only_also_with_a_role_of_their_own() => Run(async (view, engine) =>
    {
        var peer = Assert.IsType<WebViewAutomationPeer>(UIElementAutomationPeer.CreatePeerForElement(view));
        var request = Assert.IsType<GetAccessibilityTree>(engine.Sent[^1]);
        var editable = AccessibilityStates.Focusable | AccessibilityStates.Editable | AccessibilityStates.Multiline;
        engine.Deliver(new AccessibilityTree(Page, request.RequestId, [
            Node(1, 0, 0, "document", "Start"),
            // <div contenteditable> and <div role="note" contenteditable> (#1385), and a note that is not editable.
            Node(2, 1, 0, "textbox", "Story", value: "Once upon a time", states: editable),
            Node(3, 1, 1, "note", "Remark", states: editable),
            Node(4, 1, 2, "note", "Plain"),
        ]));
        await Sta.Until(() => peer.GetChildren()?.Count == 2 && peer.GetChildren()[0].GetChildren()?.Count == 3);
        var children = peer.GetChildren()[0].GetChildren();

        Assert.Equal(AutomationControlType.Edit, children[0].GetAutomationControlType());
        Assert.True(((IValueProvider)children[0].GetPattern(PatternInterface.Value)!).IsReadOnly is false);
        Assert.True(((IValueProvider)children[1].GetPattern(PatternInterface.Value)!).IsReadOnly is false);
        Assert.Null(children[2].GetPattern(PatternInterface.Value));
    });

    [Fact]
    public Task The_automation_peers_expose_headings_links_and_form_fields_with_names() => Run(async (view, engine) =>
    {
        var peer = Assert.IsType<WebViewAutomationPeer>(UIElementAutomationPeer.CreatePeerForElement(view));
        var request = Assert.IsType<GetAccessibilityTree>(engine.Sent[^1]);
        engine.Deliver(new AccessibilityTree(Page, request.RequestId, [
            Node(1, 0, 0, "document", "Start"),
            Node(2, 1, 0, "heading", "Welcome", level: 2),
            Node(3, 1, 1, "link", "Next page", states: AccessibilityStates.Focusable),
            Node(4, 1, 2, "checkbox", "Remember me", states: AccessibilityStates.Focusable | AccessibilityStates.Checked),
            Node(5, 1, 3, "textbox", "Email", value: "a@b.test", states: AccessibilityStates.Focusable | AccessibilityStates.Required),
            Node(6, 1, 4, "button", "Menu", states: AccessibilityStates.Focusable | AccessibilityStates.Collapsed),
        ]));
        await Sta.Until(() => peer.GetChildren()?.Count == 2);

        var document = peer.GetChildren()[0];
        Assert.Equal(AutomationControlType.Document, document.GetAutomationControlType());
        Assert.Equal("Start", document.GetName());
        Assert.Equal(AutomationControlType.ScrollBar, peer.GetChildren()[1].GetAutomationControlType());
        var children = document.GetChildren();
        Assert.Equal(
            [AutomationControlType.Text, AutomationControlType.Hyperlink, AutomationControlType.CheckBox, AutomationControlType.Edit,
                AutomationControlType.Button],
            children.Select(child => child.GetAutomationControlType()));
        Assert.Equal(["Welcome", "Next page", "Remember me", "Email", "Menu"], children.Select(child => child.GetName()));
        Assert.Equal(AutomationHeadingLevel.Level2, children[0].GetHeadingLevel());
        Assert.True(children[1].IsKeyboardFocusable());
        Assert.True(children[3].IsRequiredForForm());
        Assert.Null(children[0].GetPattern(PatternInterface.Invoke));
        Assert.Equal(ToggleState.On, ((IToggleProvider)children[2].GetPattern(PatternInterface.Toggle)!).ToggleState);
        Assert.Equal("a@b.test", ((IValueProvider)children[3].GetPattern(PatternInterface.Value)!).Value);
        Assert.True(((IValueProvider)children[3].GetPattern(PatternInterface.Value)!).IsReadOnly is false);
        var menu = (IExpandCollapseProvider)children[4].GetPattern(PatternInterface.ExpandCollapse)!;
        Assert.Equal(ExpandCollapseState.Collapsed, menu.ExpandCollapseState);

        // The patterns act through the core's accessibility actions.
        ((IInvokeProvider)children[1].GetPattern(PatternInterface.Invoke)!).Invoke();
        Assert.Equal(new PerformAccessibilityAction(Page, 3, AccessibilityAction.Click), engine.Sent[^1]);
        ((IToggleProvider)children[2].GetPattern(PatternInterface.Toggle)!).Toggle();
        Assert.Equal(new PerformAccessibilityAction(Page, 4, AccessibilityAction.Click), engine.Sent[^1]);
        menu.Expand();
        Assert.Equal(new PerformAccessibilityAction(Page, 6, AccessibilityAction.Click), engine.Sent[^1]);
        children[3].SetFocus();
        Assert.Equal(new PerformAccessibilityAction(Page, 5, AccessibilityAction.Focus), engine.Sent[^1]);

        // Updates: a renamed heading and a new node reach the same peers.
        engine.Deliver(new AccessibilityTreeChanged(Page, [
            Node(2, 1, 0, "heading", "Hello", level: 2),
            Node(7, 1, 5, "link", "Help", states: AccessibilityStates.Focusable),
        ], []));
        await Sta.Until(() => document.GetChildren().Count == 6);
        Assert.Equal("Hello", children[0].GetName());
        Assert.Equal("Help", document.GetChildren()[5].GetName());
    });

    private static KeyEventArgs KeyDown(UIElement target, PresentationSource source, Key key)
    {
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.KeyDownEvent };
        target.RaiseEvent(args);
        return args;
    }

    private static void Type(UIElement target, string text) =>
        target.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, new TextComposition(InputManager.Current, target, text))
        {
            RoutedEvent = TextCompositionManager.TextInputEvent,
        });

    /// <summary>The presentation source a key event names; the surface is never in a window here.</summary>
    private sealed class TestPresentationSource : PresentationSource
    {
        public override Visual? RootVisual { get; set; }

        public override bool IsDisposed => false;

        protected override CompositionTarget? GetCompositionTargetCore() => null;
    }

    private static AccessibilityNode Node(int id, int parent, int index, string role, string name, AccessibilityStates states = default,
        int level = 0, string value = "") =>
        new(id, parent, index, role, name, string.Empty, value, states, level, 10, 20 + index * 30, 80, 20);

    [Fact]
    public Task A_file_dropped_from_the_operating_system_reaches_the_engine_by_its_path_and_the_answered_effect_comes_back() => Run(async (view, engine) =>
    {
        var path = Path.Combine(Path.GetTempPath(), $"drop-{Guid.NewGuid():N}.txt");
        File.WriteAllText(path, "dropped");
        try
        {
            var all = DragEffects.Copy | DragEffects.Move;
            Assert.Equal(DragEffects.None, view.DragFromSystem(ExternalDragAction.Enter, 10, 20, [path], all, null));
            var enter = Assert.IsType<ExternalDrag>(engine.Sent[^1]);
            Assert.Equal((ExternalDragAction.Enter, new ChosenFile(path)), (enter.Action, Assert.Single(enter.Paths!)));

            engine.Deliver(new DropEffectChanged(Page, DragEffects.Copy));
            await Sta.Until(() => view.Core.DropEffect == DragEffects.Copy);
            Assert.Equal(DragEffects.Copy, view.DragFromSystem(ExternalDragAction.Drop, 10, 20, [path], all, null));
            var drop = Assert.IsType<ExternalDrag>(engine.Sent[^1]);
            Assert.Equal((ExternalDragAction.Drop, all, new ChosenFile(path)), (drop.Action, drop.Allowed, Assert.Single(drop.Paths!)));
        }
        finally
        {
            File.Delete(path);
        }
    });

    private static Navigate LastNavigate(ScriptedEngineConnection engine) => engine.Sent.OfType<Navigate>().Last();

    /// <summary>
    /// A web view (navigated to https://start.test/ before its first layout) laid out at 400x300 and reading the scripted
    /// connection, on an STA thread; then the test.
    /// </summary>
    private static Task Run(Func<WebView, ScriptedEngineConnection, Task> test) => Sta.Run(async () =>
    {
        var engine = new ScriptedEngineConnection();
        var view = new WebView { Connection = engine };
        view.Navigate("https://start.test/");
        view.Core.StartReading();
        Sta.Layout(view, 400, 300);
        try
        {
            await Sta.Until(() => engine.Sent.Count >= 3);
            await test(view, engine);
        }
        finally
        {
            view.Core.StopReading();
            await engine.DisposeAsync();
        }
    });
}
