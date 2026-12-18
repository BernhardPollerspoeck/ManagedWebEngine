using System.Drawing;
using System.Windows.Forms;
using ManagedWebEngine.TestDoubles;
using static ManagedWebEngine.Host.WinForms.Tests.WinFormsHarness;

namespace ManagedWebEngine.Host.WinForms.Tests;

/// <summary>
/// The web view as the WinForms wrapper of its core, in a form on a WinForms UI thread against the scripted engine
/// connection: the page area in DIPs, the forwarded state and events, the frame drawn into the control, the input mapping
/// through real window messages (mouse, wheel, keys, characters, an IME result), zoom, the crash page and the accessible
/// objects of the page's accessibility tree. The core's own logic is tested in tests/ManagedWebEngine.Host.Core.Tests.
/// </summary>
public sealed class WebViewTests
{
    private const int WmGetObject = 0x003D;
    private const int WmKeyDown = 0x0100;
    private const int WmChar = 0x0102;
    private const int WmImeStartComposition = 0x010D;
    private const int WmImeEndComposition = 0x010E;
    private const int WmImeComposition = 0x010F;
    private const int WmLButtonDown = 0x0201;
    private const int WmMouseWheel = 0x020A;
    private const int GcsCompStr = 0x0008;
    private const int GcsCursorPos = 0x0080;
    private const int GcsResultStr = 0x0800;

    private static readonly PageId Page = new(1);

    [Fact]
    public void The_first_viewport_creates_the_page_in_device_pixels_and_the_waiting_navigation_follows() => Run((view, engine) =>
    {
        var (width, height) = view.PageSize;
        var scale = view.DeviceScale;
        Assert.Collection(engine.Sent.Take(3),
            m => Assert.Equal(new CreatePage(Page, (int)Math.Ceiling(width * scale), (int)Math.Ceiling(height * scale), (float)scale), m),
            m => Assert.Equal(new SetHistoryLength(Page, 1), m),
            m => Assert.Equal("https://start.test/", Assert.IsType<Navigate>(m).Url));
        Assert.True(width > 0);
        Assert.Equal("https://start.test/", view.Source);
        Assert.True(view.IsLoading);
    });

    [Fact]
    public void The_context_menu_request_is_forwarded_with_the_view_as_sender() => Run((view, engine) =>
    {
        WebViewContextMenuRequestedEventArgs? requested = null;
        object? sender = null;
        view.ContextMenuRequested += (s, e) => (sender, requested) = (s, e);

        Deliver(view, engine, new ContextMenuRequested(Page, 30, 40, null, null, null, ContextMenuMediaKind.None, "words", true,
            "https://start.test/", "https://start.test/", 7));

        Assert.Same(view, sender);
        Assert.Equal(("words", true, 7L), (requested!.SelectionText, requested.IsEditable, requested.SelectedNodeId));
    });

    [Fact]
    public void Back_forward_and_the_events_follow_the_core() => Run((view, engine) =>
    {
        var events = new List<string>();
        view.NavigationCommitted += (sender, e) => events.Add($"committed {e.Url} {sender == view}");
        view.TitleChanged += (_, e) => events.Add($"title {e.Title}");

        var navigation = LastNavigate(engine).Navigation;
        Deliver(view, engine, new NavigationCommitted(Page, navigation, "https://start.test/home", 200));
        Deliver(view, engine, new TitleChanged(Page, "Home"));
        Assert.Equal(["committed https://start.test/home True", "title Home"], events);
        Assert.Equal("Home", view.Title);

        view.Navigate("https://a.test/");
        Assert.True(view.CanGoBack);
        view.GoBack();
        Assert.Equal("https://start.test/home", LastNavigate(engine).Url);
        Assert.True(view.CanGoForward);
        view.GoForward();
        Assert.Equal("https://a.test/", LastNavigate(engine).Url);
        view.Source = "https://b.test/";
        Assert.Equal("https://b.test/", LastNavigate(engine).Url);
    });

    [Fact]
    public void A_frame_is_drawn_into_the_control_and_acknowledged() => Run((view, engine) =>
    {
        var created = engine.Sent.OfType<CreatePage>().Single();
        var pixels = new byte[created.Width * created.Height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            // BGRA: opaque red.
            pixels[i + 2] = 0xFF;
            pixels[i + 3] = 0xFF;
        }

        var frame = engine.DeliverFrame(Page, created.Width, created.Height, pixels, created.DeviceScale);
        Pump(() => engine.Sent.Contains(new FrameAck(Page, frame.FrameId)));
        using var bitmap = new Bitmap(view.Width, view.Height);
        view.DrawToBitmap(bitmap, new Rectangle(0, 0, view.Width, view.Height));
        Assert.Equal(Color.FromArgb(255, 255, 0, 0), bitmap.GetPixel(10, 10));
    });

    [Fact]
    public void Mouse_wheel_keys_characters_and_ime_text_reach_the_engine() => Run((view, engine) =>
    {
        // The message is in device pixels of the control; the view hands the core DIPs (divided by DeviceScale) and the core
        // sends device pixels again (DIPs times its scale), so the engine gets the same pixel at any DPI.
        SendMessage(view.Handle, WmLButtonDown, 1, MakeLParam(20, 30));
        var down = engine.Sent.OfType<PointerInput>().Last();
        Assert.Equal(PointerAction.Down, down.Action);
        Assert.Equal(MouseButton.Left, down.Button);
        Assert.Equal((float)(20 / view.DeviceScale * view.Core.Scale), down.X, 0.01f);
        Assert.Equal((float)(30 / view.DeviceScale * view.Core.Scale), down.Y, 0.01f);
        Assert.True(view.ContainsFocus);

        var screen = view.PointToScreen(new Point(20, 30));
        SendMessage(view.Handle, WmMouseWheel, unchecked((nint)((-120 & 0xFFFF) << 16)), MakeLParam(screen.X, screen.Y));
        var wheel = engine.Sent.OfType<WheelInput>().Last();
        Assert.Equal(1f, wheel.DeltaY);
        Assert.Equal(WheelDeltaMode.Line, wheel.Mode);

        SendMessage(view.Handle, WmKeyDown, (nint)Keys.Tab, 0);
        var key = engine.Sent.OfType<KeyInput>().Last();
        Assert.Equal((KeyAction.Down, "Tab"), (key.Action, key.Key));

        SendMessage(view.Handle, WmChar, 'é', 0);
        Assert.Equal("é", engine.Sent.OfType<TextInput>().Last().Text);

        // A simulated IME: the committed result string of the composition goes to the page once, as one text input.
        view.ImeResultReader = _ => "日本語";
        var before = engine.Sent.OfType<TextInput>().Count();
        SendMessage(view.Handle, WmImeComposition, 0, GcsResultStr);
        Application.DoEvents();
        Assert.Equal(["日本語"], engine.Sent.OfType<TextInput>().Skip(before).Select(m => m.Text));

        // A composition (#1384): its string and cursor go to the page, the result commits it, an end without one cancels it.
        var placed = new List<Rectangle>();
        view.ImeWindowPlacer = (_, rect) => placed.Add(rect);
        Deliver(view, engine, new TextInputCaret(Page, true, 40, 12, 1, 18));
        view.ImeCompositionReader = _ => ("にほ", 1);
        var sent = engine.Sent.Count;
        SendMessage(view.Handle, WmImeStartComposition, 0, 0);
        SendMessage(view.Handle, WmImeComposition, 0, GcsCompStr | GcsCursorPos);
        view.ImeResultReader = _ => "日本";
        SendMessage(view.Handle, WmImeComposition, 0, GcsResultStr);
        SendMessage(view.Handle, WmImeEndComposition, 0, 0);
        view.ImeCompositionReader = _ => ("x", 1);
        SendMessage(view.Handle, WmImeComposition, 0, GcsCompStr);
        SendMessage(view.Handle, WmImeEndComposition, 0, 0);
        Application.DoEvents();
        Assert.Equal<HostMessage>(
            [new CompositionUpdate(Page, "にほ", 1, 1), new CompositionCommit(Page, "日本"), new CompositionUpdate(Page, "x", 1, 1), new CompositionCancel(Page)],
            engine.Sent.Skip(sent).Where(m => m is CompositionUpdate or CompositionCommit or CompositionCancel or TextInput));
        var scale = view.DeviceScale;
        Assert.Equal(new Rectangle((int)Math.Round(40 / view.Core.Scale * scale), (int)Math.Round(12 / view.Core.Scale * scale),
            Math.Max(1, (int)Math.Round(1 / view.Core.Scale * scale)), Math.Max(1, (int)Math.Round(18 / view.Core.Scale * scale))), placed[^1]);
    });

    [Fact]
    public void Zoom_multiplies_the_device_scale_and_the_cursor_follows_the_page() => Run((view, engine) =>
    {
        view.ZoomFactor = 1.5;
        Assert.Equal((float)(view.DeviceScale * 1.5), engine.Sent.OfType<Resize>().Last().DeviceScale, 0.001f);
        view.ZoomFactor = 9;
        Assert.Equal(WebView.MaxZoomFactor, view.ZoomFactor);

        Deliver(view, engine, new CursorChanged(Page, CursorKind.Pointer));
        Assert.Equal(Cursors.Hand, view.Cursor);
        Assert.Equal(Cursors.IBeam, WebView.CursorOf(CursorKind.Text));
        Assert.Equal(Cursors.SizeWE, WebView.CursorOf(CursorKind.ColResize));
    });

    [Fact]
    public void The_crash_page_shows_with_reload_until_the_page_comes_back() => Run((view, engine) =>
    {
        var crashed = new List<PageCrashReason>();
        view.Crashed += (_, e) => crashed.Add(e.Reason);
        Deliver(view, engine, new PageCrashed(Page, PageCrashReason.Exited, "The renderer exited with code 1."));

        Assert.True(view.IsCrashed);
        Assert.True(view.CrashPage.Visible);
        Assert.Equal([PageCrashReason.Exited], crashed);
        Assert.Contains(view.CrashPage.Controls.Cast<Control>().SelectMany(c => c.Controls.Cast<Control>()), c => c.Text == "This page crashed");

        view.CrashReloadButton.PerformClick();
        Assert.Contains(engine.Sent, m => m is Reload);
        Assert.False(view.IsCrashed);
        Assert.False(view.CrashPage.Visible);
    });

    [Fact]
    public void Accessible_objects_show_headings_links_and_fields_with_names_states_and_actions() => Run((view, engine) =>
    {
        var accessible = view.AccessibilityObject;
        var request = engine.Sent.OfType<GetAccessibilityTree>().Single();
        Deliver(view, engine, new AccessibilityTree(Page, request.RequestId,
        [
            Node(1, 0, 0, "document", "Start"),
            Node(2, 1, 0, "heading", "Welcome", level: 1),
            Node(3, 1, 1, "link", "Docs", AccessibilityStates.Focusable | AccessibilityStates.Focused, y: 40),
            Node(4, 1, 2, "textbox", "Email", AccessibilityStates.Focusable | AccessibilityStates.Required, value: "a@b.test", y: 80),
            Node(5, 1, 3, "checkbox", "Remember me", AccessibilityStates.Focusable | AccessibilityStates.Checked, y: 120),
        ]));

        Assert.Equal(AccessibleRole.Pane, accessible.Role);
        Assert.Equal(1, accessible.GetChildCount());
        var document = accessible.GetChild(0)!;
        Assert.Equal((AccessibleRole.Document, "Start"), (document.Role, document.Name));
        Assert.Equal(4, document.GetChildCount());

        var heading = Assert.IsType<PageNodeAccessibleObject>(document.GetChild(0));
        Assert.Equal((AccessibleRole.StaticText, "Welcome", 1), (heading.Role, heading.Name, heading.Level));
        Assert.Same(document, heading.Parent);

        var link = document.GetChild(1)!;
        Assert.Equal((AccessibleRole.Link, "Docs", "Jump"), (link.Role, link.Name, link.DefaultAction));
        Assert.Equal(AccessibleStates.Linked | AccessibleStates.Focusable | AccessibleStates.Focused, link.State);
        var bounds = link.Bounds;
        var expected = view.RectangleToScreen(new Rectangle(0, (int)Math.Round(40 * view.DeviceScale),
            (int)Math.Round(100 * view.DeviceScale), (int)Math.Round(20 * view.DeviceScale)));
        Assert.Equal(expected, bounds);

        var field = document.GetChild(2)!;
        Assert.Equal((AccessibleRole.Text, "Email", "a@b.test"), (field.Role, field.Name, field.Value));
        Assert.Equal(AccessibleStates.Focusable, field.State);

        var checkbox = document.GetChild(3)!;
        Assert.Equal((AccessibleRole.CheckButton, "Uncheck"), (checkbox.Role, checkbox.DefaultAction));
        Assert.True(checkbox.State.HasFlag(AccessibleStates.Checked));

        link.DoDefaultAction();
        Assert.Equal(new PerformAccessibilityAction(Page, 3, AccessibilityAction.Click), engine.Sent.Last());
        field.Select(AccessibleSelection.TakeFocus);
        Assert.Equal(new PerformAccessibilityAction(Page, 4, AccessibilityAction.Focus), engine.Sent.Last());

        view.Focus();
        Assert.Same(link, accessible.GetFocused());

        // The WinEvents of the page name a node by its id as the object id: the window answers WM_GETOBJECT for it with
        // the node's accessible object, and not for an id the page does not have.
        Assert.NotEqual(0, SendMessage(view.Handle, WmGetObject, 0, 3));
        Assert.Equal(0, SendMessage(view.Handle, WmGetObject, 0, 999));

        // An update of the engine: the field's new name, the focus moved to it.
        Deliver(view, engine, new AccessibilityTreeChanged(Page,
        [
            Node(3, 1, 1, "link", "Docs", AccessibilityStates.Focusable, y: 40),
            Node(4, 1, 2, "textbox", "E-mail", AccessibilityStates.Focusable | AccessibilityStates.Focused, value: "a@b.test", y: 80),
        ], []));
        Assert.Equal("E-mail", field.Name);
        Assert.Same(field, accessible.GetFocused());
    });

    [Fact]
    public void An_editing_host_is_not_read_only_also_with_a_static_role()
    {
        // <div contenteditable> and <h2 role="heading" contenteditable> (#1385) against a heading that is not editable.
        var editable = AccessibilityStates.Focusable | AccessibilityStates.Editable | AccessibilityStates.Multiline;
        Assert.False(PageNodeAccessibleObject.StatesOf(Node(2, 1, 0, "textbox", "Story", editable)).HasFlag(AccessibleStates.ReadOnly));
        Assert.False(PageNodeAccessibleObject.StatesOf(Node(3, 1, 1, "heading", "Title", editable)).HasFlag(AccessibleStates.ReadOnly));
        Assert.True(PageNodeAccessibleObject.StatesOf(Node(4, 1, 2, "heading", "Plain")).HasFlag(AccessibleStates.ReadOnly));
    }

    private static AccessibilityNode Node(int id, int parent, int index, string role, string name,
        AccessibilityStates states = AccessibilityStates.None, int level = 0, string value = "", float y = 0) =>
        new(id, parent, index, role, name, "", value, states, level, 0, y, 100, 20);

    [Fact]
    public void A_file_dropped_from_the_operating_system_reaches_the_engine_with_name_and_content_and_the_answered_effect_comes_back() => Run((view, engine) =>
    {
        var path = Path.Combine(Path.GetTempPath(), $"drop-{Guid.NewGuid():N}.txt");
        File.WriteAllText(path, "dropped");
        try
        {
            var all = DragEffects.Copy | DragEffects.Move;
            Assert.Equal(DragEffects.None, view.DragFromSystem(ExternalDragAction.Enter, 10, 20, [path], all, null));
            var enter = Assert.IsType<ExternalDrag>(engine.Sent[^1]);
            Assert.Equal((Path.GetFileName(path), 0), (enter.Files![0].Name, enter.Files[0].Data.Length));

            Deliver(view, engine, new DropEffectChanged(Page, DragEffects.Copy));
            Assert.Equal(DragEffects.Copy, view.DragFromSystem(ExternalDragAction.Drop, 10, 20, [path], all, null));
            var drop = Assert.IsType<ExternalDrag>(engine.Sent[^1]);
            Assert.Equal((ExternalDragAction.Drop, all, Path.GetFileName(path), "dropped"),
                (drop.Action, drop.Allowed, drop.Files![0].Name, System.Text.Encoding.UTF8.GetString(drop.Files[0].Data)));
        }
        finally
        {
            File.Delete(path);
        }
    });

    private static Navigate LastNavigate(ScriptedEngineConnection engine) => engine.Sent.OfType<Navigate>().Last();

    private static nint MakeLParam(int low, int high) => (nint)((high << 16) | (low & 0xFFFF));

    /// <summary>Delivers an engine message and runs the message loop until the view handled it.</summary>
    private static void Deliver(WebView view, ScriptedEngineConnection engine, EngineMessage message)
    {
        var handled = false;
        void OnMessage(object? sender, EngineMessage received) => handled |= ReferenceEquals(received, message);
        view.EngineMessageReceived += OnMessage;
        engine.Deliver(message);
        Pump(() => handled);
        Application.DoEvents();
        view.EngineMessageReceived -= OnMessage;
    }

    /// <summary>A form with the web view, navigated to https://start.test/ before it is shown, against the scripted engine.</summary>
    private static void Run(Action<WebView, ScriptedEngineConnection> test) => RunOnUiThread(() =>
    {
        var engine = new ScriptedEngineConnection();
        using var form = new Form { StartPosition = FormStartPosition.Manual, Location = new Point(0, 0), ClientSize = new Size(414, 300) };
        var view = new WebView { Dock = DockStyle.Fill, Connection = engine };
        form.Controls.Add(view);
        view.Navigate("https://start.test/");
        form.Show();
        Pump(() => engine.Sent.OfType<Navigate>().Any());
        try
        {
            test(view, engine);
        }
        finally
        {
            form.Close();
            engine.Complete();
        }
    });
}
