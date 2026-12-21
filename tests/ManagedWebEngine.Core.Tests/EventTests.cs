using ManagedWebEngine.Compositor;
using ManagedWebEngine.Css.AngleSharp;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Layout.Block;
using ManagedWebEngine.Layout.Inline;
using ManagedWebEngine.Layout.Paint;
using ManagedWebEngine.Paint.Skia;
using ManagedWebEngine.Script.Jint;
using ManagedWebEngine.Text.HarfBuzz;
using ManagedWebEngine.Text.Unicode;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// DOM events from the input messages and from loading, through the real stack: the page's scripts run in Jint, the
/// pointer hits the laid-out boxes, and the listeners' console lines and the frames show what they did.
/// </summary>
public sealed class EventTests
{
    private const int Width = 300;
    private const int Height = 200;
    private static readonly PageId Page = new(1);

    // The box covers the top-left 100×100 px; the link the 50 px below it.
    private const string Style = """
        <style>body{margin:0;font:20px/30px sans-serif;background:#fff}
        #box{width:100px;height:100px;background:rgb(255,0,0)}
        a{display:block;width:100px;height:50px}</style>
        """;

    [Fact]
    public async Task A_click_handler_changes_the_dom_and_the_frame_and_events_come_in_the_standard_order()
    {
        await using var session = await Session.OpenAsync(Style + """
            <div id="box" tabindex="0"></div>
            <script>
              const box = document.getElementById('box');
              for (const type of ['pointerdown', 'mousedown', 'focus', 'pointerup', 'mouseup', 'click', 'dblclick', 'contextmenu']) {
                box.addEventListener(type, e => console.log(type, e.isTrusted, e.detail, e.button, e.clientX, e.clientY));
              }
              box.addEventListener('click', () => { box.setAttribute('style', 'background:rgb(0,128,0)'); box.textContent = 'clicked'; });
            </script>
            """);

        await session.ClickAsync(20, 30, 1000);
        await session.ClickAsync(20, 30, 1200);
        await session.SendAsync(new PointerInput(Page, PointerAction.Down, 20, 30, MouseButton.Right, MouseButtons.Right, Modifiers.None, 5000));
        await session.SendAsync(new PointerInput(Page, PointerAction.Up, 20, 30, MouseButton.Right, MouseButtons.None, Modifiers.None, 5050));
        var console = (await session.SyncAsync()).OfType<ConsoleMessage>().Select(m => m.Text).ToList();
        var pixels = await session.FramePixelsAsync();

        Assert.Equal(
        [
            "pointerdown true 0 0 20 30", "mousedown true 1 0 20 30", "focus true 0 undefined undefined undefined",
            "pointerup true 0 0 20 30", "mouseup true 0 0 20 30", "click true 1 0 20 30",
            "pointerdown true 0 0 20 30", "mousedown true 2 0 20 30", "pointerup true 0 0 20 30", "mouseup true 0 0 20 30",
            "click true 2 0 20 30", "dblclick true 2 0 20 30",
            "pointerdown true 0 2 20 30", "mousedown true 1 2 20 30", "pointerup true 0 2 20 30", "mouseup true 0 2 20 30",
            "contextmenu true 0 2 20 30",
        ], console);
        var offset = (60 * Width + 60) * 4;
        Assert.Equal((0, 128, 0), (pixels[offset + 2], pixels[offset + 1], pixels[offset]));
        var html = (await session.SerializeAsync());
        Assert.Contains(">clicked</div>", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PreventDefault_on_a_link_click_sends_no_LinkClicked_and_inline_onclick_works()
    {
        await using var session = await Session.OpenAsync(Style + """
            <div id="box"></div>
            <a id="stay" href="https://elsewhere.test/" onclick="console.log('inline', this.id, event.type); return false">stay</a>
            <a id="go" href="https://elsewhere.test/go" style="position:absolute;left:150px;top:0">go</a>
            <a id="listened" href="https://elsewhere.test/listened" style="position:absolute;left:150px;top:100px">listened</a>
            <script>
              document.getElementById('listened').addEventListener('click', e => { e.preventDefault(); console.log('canceled'); });
            </script>
            """);

        await session.ClickAsync(20, 120, 1000);
        var stay = await session.SyncAsync();
        await session.ClickAsync(170, 120, 3000);
        var listened = await session.SyncAsync();
        await session.ClickAsync(170, 20, 5000);
        var go = await session.SyncAsync();

        Assert.Equal(["inline stay click"], stay.OfType<ConsoleMessage>().Select(m => m.Text));
        Assert.Empty(stay.OfType<LinkClicked>());
        Assert.Equal(["canceled"], listened.OfType<ConsoleMessage>().Select(m => m.Text));
        Assert.Empty(listened.OfType<LinkClicked>());
        Assert.Equal("https://elsewhere.test/go", Assert.Single(go.OfType<LinkClicked>()).Url);
    }

    [Fact]
    public async Task Key_events_carry_key_code_and_modifiers_and_a_canceled_keydown_types_nothing()
    {
        await using var session = await Session.OpenAsync(Style + """
            <input id="field" autofocus>
            <script>
              const field = document.getElementById('field');
              for (const type of ['keydown', 'keyup', 'beforeinput']) {
                document.addEventListener(type, e => console.log(type, e.key, e.code, e.shiftKey, e.ctrlKey, e.altKey, e.metaKey,
                  e.repeat, e.target === field, e.data, e.inputType));
              }
              field.addEventListener('keydown', e => { if (e.key === 'x') e.preventDefault(); });
            </script>
            """);

        await session.SendAsync(new KeyInput(Page, KeyAction.Down, "A", "KeyA", Modifiers.Shift, false, 0));
        await session.SendAsync(new TextInput(Page, "A"));
        await session.SendAsync(new KeyInput(Page, KeyAction.Up, "A", "KeyA", Modifiers.Shift, false, 0));
        await session.SendAsync(new KeyInput(Page, KeyAction.Down, "x", "KeyX", Modifiers.Control | Modifiers.Alt, true, 0));
        await session.SendAsync(new TextInput(Page, "x"));
        var console = (await session.SyncAsync()).OfType<ConsoleMessage>().Select(m => m.Text).ToList();

        Assert.Equal(
        [
            "keydown A KeyA true false false false false true undefined undefined",
            "beforeinput undefined undefined undefined undefined undefined undefined undefined true A insertText",
            "keyup A KeyA true false false false false true undefined undefined",
            "keydown x KeyX false true true false true true undefined undefined",
        ], console);
    }

    [Fact]
    public async Task Typing_replaces_the_selection_and_fires_input_Enter_fires_submit_and_leaving_the_field_fires_change()
    {
        await using var session = await Session.OpenAsync(Style + """
            <form id="form" action="https://elsewhere.test/send">
              <input id="field" value="old" autofocus><input id="agree" type="checkbox">
            </form>
            <script>
              const field = document.getElementById('field');
              for (const type of ['input', 'change', 'submit', 'blur']) {
                document.addEventListener(type, e => {
                  console.log(type, e.target.id, e.inputType, e.data, field.value);
                  if (type === 'submit') e.preventDefault();
                }, true);
              }
              field.setSelectionRange(1, 2, 'backward');
              console.log('range', field.selectionStart, field.selectionEnd, field.selectionDirection);
              field.select();
              console.log('select', field.selectionStart, field.selectionEnd);
            </script>
            """);
        var loaded = session.Seen.OfType<ConsoleMessage>().Select(m => m.Text).ToList();

        await session.SendAsync(new TextInput(Page, "new"));
        await session.SendAsync(new KeyInput(Page, KeyAction.Down, "Enter", "Enter", Modifiers.None, false, 0));
        await session.SendAsync(new KeyInput(Page, KeyAction.Down, "Tab", "Tab", Modifiers.None, false, 0));
        await session.SendAsync(new KeyInput(Page, KeyAction.Down, " ", "Space", Modifiers.None, false, 0));
        var seen = await session.SyncAsync();

        Assert.Equal(["range 1 2 backward", "select 0 3"], loaded);
        Assert.Equal(
        [
            "input field insertText new new",
            "submit form undefined undefined new",
            "change field undefined undefined new",
            "blur field undefined undefined new",
            "input agree undefined undefined new",
            "change agree undefined undefined new",
        ], seen.OfType<ConsoleMessage>().Select(m => m.Text));
        // The canceled submit event stops the submission.
        Assert.Empty(seen.OfType<FormSubmitted>());
    }

    [Fact]
    public async Task DOMContentLoaded_fires_before_load_and_window_listeners_and_body_onload_work()
    {
        await using var session = await Session.OpenAsync(Style + """
            <body onload="console.log('body onload', event.type)">
            <script>
              window.addEventListener('load', e => console.log('window load', e.isTrusted));
              document.addEventListener('DOMContentLoaded', e => console.log('DOMContentLoaded', e.bubbles, e.target === document));
              window.addEventListener('DOMContentLoaded', () => console.log('DOMContentLoaded at window'));
              document.addEventListener('load', () => console.log('load at document'));
              Promise.resolve().then(() => console.log('microtask'));
            </script>
            </body>
            """);

        var console = session.Seen.OfType<ConsoleMessage>().Select(m => m.Text).ToList();

        Assert.Equal(
        [
            "microtask", "DOMContentLoaded true true", "DOMContentLoaded at window", "body onload load", "window load true",
        ], console);
    }

    [Fact]
    public async Task A_canceled_wheel_event_does_not_scroll_and_a_canceled_mousedown_keeps_the_focus()
    {
        await using var session = await Session.OpenAsync(Style + """
            <div id="box"></div><div style="height:2000px"></div><input id="field" autofocus>
            <script>
              document.addEventListener('wheel', e => { console.log('wheel', e.deltaY, e.deltaMode); e.preventDefault(); });
              document.getElementById('box').addEventListener('mousedown', e => e.preventDefault());
              document.getElementById('field').addEventListener('blur', () => console.log('blur'));
            </script>
            """);

        await session.SendAsync(new WheelInput(Page, 20, 20, 0, 120, WheelDeltaMode.Pixel, Modifiers.None, 0));
        // A smooth wheel click (#1459) is canceled the same way: nothing animates.
        await session.SendAsync(new WheelInput(Page, 20, 20, 0, 40, WheelDeltaMode.Pixel, Modifiers.None, 0, Smooth: true));
        await session.ClickAsync(20, 20, 1000);
        var messages = await session.SyncAsync();

        Assert.Equal(["wheel 120 0", "wheel 40 0"], messages.OfType<ConsoleMessage>().Select(m => m.Text));
        Assert.DoesNotContain(messages.OfType<ScrollPositionChanged>(), m => m.Y != 0);
    }

    [Fact]
    public async Task Smooth_wheel_clicks_add_up_without_going_back_and_precise_deltas_apply_at_once()
    {
        await using var session = await Session.OpenAsync(Style + """
            <div style="height:2000px"></div>
            <script>document.addEventListener('wheel', e => console.log('wheel', e.deltaY, e.deltaMode));</script>
            """);

        // Two quick wheel clicks (#1459): the second extends the running animation to 80 instead of jumping.
        await session.SendAsync(new WheelInput(Page, 20, 20, 0, 40, WheelDeltaMode.Pixel, Modifiers.None, 0, Smooth: true));
        await session.SendAsync(new WheelInput(Page, 20, 20, 0, 40, WheelDeltaMode.Pixel, Modifiers.None, 0, Smooth: true));
        var animated = await session.UntilAsync(m => m is ScrollPositionChanged { Y: 80 });
        var positions = animated.OfType<ScrollPositionChanged>().Select(m => m.Y).ToList();
        Assert.Equal(positions.Order(), positions);
        Assert.All(positions, y => Assert.InRange(y, 0, 80));
        // The DOM sees Chrome's values: pixels (deltaMode 0) in CSS px.
        Assert.Equal(["wheel 40 0", "wheel 40 0"], animated.OfType<ConsoleMessage>().Select(m => m.Text));

        // A touchpad's precise delta moves at once: the first position reported is the whole step.
        await session.SendAsync(new WheelInput(Page, 20, 20, 0, 12.5f, WheelDeltaMode.Pixel, Modifiers.None, 0));
        var precise = await session.UntilAsync(m => m is ScrollPositionChanged);
        Assert.Equal(92.5f, Assert.IsType<ScrollPositionChanged>(precise[^1]).Y);
    }

    [Fact]
    public async Task A_click_on_a_summary_opens_its_details_and_fires_toggle_after_the_click_and_enter_closes_it_again()
    {
        await using var session = await Session.OpenAsync(Style + """
            <details id="d" name="faq"><summary style="height:30px">Question</summary><p>Answer</p></details>
            <details id="e" name="faq" open><summary>Other</summary><p>Other answer</p></details>
            <script>
              for (const d of document.querySelectorAll('details')) {
                d.addEventListener('toggle', e => console.log('toggle', d.id, e.oldState, e.newState, e instanceof ToggleEvent, d.open));
              }
              document.querySelector('summary').addEventListener('click', () => console.log('click', document.getElementById('d').open));
            </script>
            """);
        await session.SyncAsync();

        // toggle is a task of its own: it can come after the engine answered the first sync, so two syncs collect it.
        await session.ClickAsync(20, 15, 1000);
        var afterClick = (await session.SyncAsync()).Concat(await session.SyncAsync()).OfType<ConsoleMessage>().Select(m => m.Text).ToList();
        await session.SendAsync(new KeyInput(Page, KeyAction.Down, "Enter", "Enter", Modifiers.None, false, 2000));
        var afterEnter = (await session.SyncAsync()).Concat(await session.SyncAsync()).OfType<ConsoleMessage>().Select(m => m.Text).ToList();
        var html = await session.SerializeAsync();

        // The click opens #d, which closes #e of the same name.
        Assert.Equal(["click false", "toggle d closed open true true", "toggle e open closed true false"], afterClick);
        Assert.Equal(["click true", "toggle d open closed true false"], afterEnter);
        Assert.Contains("<details id=\"d\" name=\"faq\">", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_link_inside_a_summary_is_followed_without_toggling_and_parsed_open_details_of_one_name_keep_only_the_first_open()
    {
        await using var session = await Session.OpenAsync(Style + """
            <details id="d"><summary style="height:30px"><a id="l" href="#x" style="display:inline;width:auto;height:auto">Link</a> text</summary><p>Answer</p></details>
            <details id="g1" name="group" open><summary>First</summary></details>
            <details id="g2" name="group" open><summary>Second</summary></details>
            <script>
              document.getElementById('l').addEventListener('click', e => { e.preventDefault(); console.log('link'); });
              console.log('parsed', document.getElementById('g1').open, document.getElementById('g2').open);
            </script>
            """);
        await session.SyncAsync();

        await session.ClickAsync(32, 15, 1000);
        await session.ClickAsync(200, 15, 3000);
        var console = (await session.SyncAsync()).OfType<ConsoleMessage>().Select(m => m.Text).ToList();
        var html = await session.SerializeAsync();

        Assert.Contains(session.Seen.OfType<ConsoleMessage>(), m => m.Text == "parsed true false");
        // The click on the link only fires its click; the click on the summary's text opens the details element.
        Assert.Equal(["link"], console.Where(text => text == "link"));
        Assert.Contains("<details id=\"d\" open=\"\">", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_click_goes_through_an_overlay_with_pointer_events_none_to_the_element_below()
    {
        await using var session = await Session.OpenAsync(Style + """
            <div id="box" onclick="console.log('box clicked')"></div>
            <div id="overlay" style="position:absolute;left:0;top:0;width:200px;height:200px;pointer-events:none"
                 onclick="console.log('overlay clicked')"><span id="icon" style="pointer-events:auto;display:block;margin-top:150px;height:20px"
                 onclick="console.log('icon clicked')">i</span></div>
            <script>
              console.log(document.elementFromPoint(20, 30).id, document.elementFromPoint(20, 160).id);
            </script>
            """);
        await session.SyncAsync();

        await session.ClickAsync(20, 30, 1000);
        await session.ClickAsync(20, 160, 3000);
        var console = (await session.SyncAsync()).OfType<ConsoleMessage>().Select(m => m.Text).ToList();

        Assert.Contains(session.Seen.OfType<ConsoleMessage>(), m => m.Text == "box icon");
        Assert.Equal(["box clicked", "icon clicked", "overlay clicked"], console);
    }

    [Fact]
    public async Task Microtasks_run_after_each_listener_of_an_input_event_and_after_the_script_of_a_dispatchEvent()
    {
        // #1426: the engine calls the listeners of an input event with an empty stack, so the microtask checkpoint follows each
        // of them (HTML "clean up after running script"), and an await on a promise a listener resolved continues at once; a
        // dispatchEvent from a script calls them inside that script, whose rest runs before the microtasks.
        await using var session = await Session.OpenAsync(Style + """
            <div id="box"></div>
            <div id="other" style="position:absolute;left:150px;top:0;width:100px;height:100px"></div>
            <script>
              const box = document.getElementById('box');
              const other = document.getElementById('other');
              box.addEventListener('click', () => { console.log('listener 1'); Promise.resolve().then(() => console.log('microtask 1')); });
              box.addEventListener('click', () => console.log('listener 2'));
              (async () => {
                await new Promise((resolve) => box.addEventListener('click', resolve, { once: true }));
                console.log('awaited the click');
              })();
              other.addEventListener('ping', () => { console.log('ping'); Promise.resolve().then(() => console.log('ping microtask')); });
              other.addEventListener('click', () => { other.dispatchEvent(new Event('ping')); console.log('after dispatchEvent'); });
            </script>
            """);
        await session.SyncAsync();

        await session.ClickAsync(20, 30, 1000);
        var click = (await session.SyncAsync()).OfType<ConsoleMessage>().Select(m => m.Text).ToList();
        await session.ClickAsync(170, 30, 3000);
        var dispatched = (await session.SyncAsync()).OfType<ConsoleMessage>().Select(m => m.Text).ToList();

        Assert.Equal(["listener 1", "microtask 1", "listener 2", "awaited the click"], click);
        Assert.Equal(["ping", "after dispatchEvent", "ping microtask"], dispatched);
    }

    private sealed class Session : IAsyncDisposable
    {
        private readonly IEngineConnection _connection;
        private readonly IAsyncEnumerator<EngineMessage> _messages;
        private int _nextMarker = 100;

        private Session(IEngineConnection connection)
        {
            _connection = connection;
            _messages = connection.ReadMessagesAsync(TestContext.Current.CancellationToken).GetAsyncEnumerator(TestContext.Current.CancellationToken);
        }

        /// <summary>The messages until the page was complete.</summary>
        public List<EngineMessage> Seen { get; } = [];

        public static async Task<Session> OpenAsync(string html)
        {
            var services = Fakes.Services() with
            {
                Html = new AngleSharpHtmlParser(),
                CssParser = new AngleSharpCssParser(),
                StyleEngine = parser => new AngleSharpStyleEngine(parser),
                Fonts = new HarfBuzzFontSystem(useSystemFonts: false),
                Shaper = pageFonts => new HarfBuzzTextShaper(pageFonts),
                LineBreaker = new UnicodeLineBreaker(),
                BidiResolver = new UnicodeBidiResolver(),
                Layout = layout => new LayoutEngine(layout),
                FormattingContexts = new FormattingContextSet(new BlockFormattingContext(), new InlineFormattingContext(),
                    new BlockFormattingContext(), new BlockFormattingContext(), new BlockFormattingContext()),
                PaintPhase = new PaintPhase(),
                Paint = new SkiaPaintBackend(),
                Compositor = new LayerCompositor(new SkiaPaintBackend()),
                Script = new JintScriptEngine(),
            };
            var session = new Session(InProcessEngine.Start(services));
            await session.SendAsync(new CreatePage(Page, Width, Height, 1));
            await session.SendAsync(new Navigate(Page, new NavigationId(1), "data:text/html," + Uri.EscapeDataString("<!DOCTYPE html>" + html)));
            while (await session.NextAsync() is var message && message is not LoadStateChanged { State: LoadState.Complete })
            {
                session.Seen.Add(message);
            }

            // A frame after Complete: the boxes are laid out for hit testing.
            await session.FramePixelsAsync();
            return session;
        }

        public ValueTask SendAsync(HostMessage message) => _connection.SendAsync(message, TestContext.Current.CancellationToken);

        public async Task ClickAsync(float x, float y, long time)
        {
            await SendAsync(new PointerInput(Page, PointerAction.Down, x, y, MouseButton.Left, MouseButtons.Left, Modifiers.None, time));
            await SendAsync(new PointerInput(Page, PointerAction.Up, x, y, MouseButton.Left, MouseButtons.None, Modifiers.None, time + 50));
        }

        public async Task<string> SerializeAsync()
        {
            await SendAsync(new SerializeDocument(Page, 7));
            while (true)
            {
                if (await NextAsync() is DocumentSerialized serialized)
                {
                    return serialized.Html;
                }
            }
        }

        /// <summary>The pixels (BGRA8) of a frame rendered after every message sent so far.</summary>
        public async Task<byte[]> FramePixelsAsync()
        {
            await SyncAsync();
            await SendAsync(new Resize(Page, Width, Height, 1));
            while (true)
            {
                if (await NextAsync(acknowledgeFrames: false) is FrameReady frame)
                {
                    var pixels = _connection.Frames.GetPixels(frame.Buffer).ToArray();
                    await SendAsync(new FrameAck(Page, frame.FrameId));
                    return pixels;
                }
            }
        }

        /// <summary>The page's messages until the engine handled every message sent so far (it answers in order).</summary>
        public async Task<List<EngineMessage>> SyncAsync()
        {
            var marker = new PageId(_nextMarker++);
            await SendAsync(new CreatePage(marker, 1, 1, 1));
            var seen = new List<EngineMessage>();
            while (true)
            {
                var message = await NextAsync();
                if (message is PageCreated created && created.Page == marker)
                {
                    return seen;
                }

                seen.Add(message);
            }
        }

        /// <summary>The page's messages up to and with the first that <paramref name="matches"/>.</summary>
        public async Task<List<EngineMessage>> UntilAsync(Func<EngineMessage, bool> matches)
        {
            var seen = new List<EngineMessage>();
            while (true)
            {
                var message = await NextAsync();
                seen.Add(message);
                if (matches(message))
                {
                    return seen;
                }
            }
        }

        private async Task<EngineMessage> NextAsync(bool acknowledgeFrames = true)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            var next = _messages.MoveNextAsync().AsTask();
            await Task.WhenAny(next, Task.Delay(Timeout.Infinite, timeout.Token).ContinueWith(_ => { }, TaskScheduler.Default));
            if (!next.IsCompleted || !await next)
            {
                throw new TimeoutException("No message from the engine.");
            }

            var message = _messages.Current;
            Assert.IsNotType<EngineFault>(message);
            if (acknowledgeFrames && message is FrameReady frame)
            {
                await SendAsync(new FrameAck(Page, frame.FrameId));
            }

            return message;
        }

        public async ValueTask DisposeAsync()
        {
            await _messages.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }
}
