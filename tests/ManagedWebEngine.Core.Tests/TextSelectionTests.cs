using ManagedWebEngine.Compositor;
using ManagedWebEngine.Css.AngleSharp;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Layout.Block;
using ManagedWebEngine.Layout.Inline;
using ManagedWebEngine.Layout.Paint;
using ManagedWebEngine.Net;
using ManagedWebEngine.Paint.Skia;
using ManagedWebEngine.Text.HarfBuzz;
using ManagedWebEngine.Text.Unicode;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// Selection end to end through the engine's messages, with the real parser, style engine, layout and paint (embedded fonts):
/// drag, double-click, Ctrl+A, user-select: none, the copied text and the highlighted pixels.
/// </summary>
public sealed class TextSelectionTests
{
    internal const int Width = 400;
    internal const int Height = 200;

    // Lines of 30 px: the first paragraph from y 0 to 30, the second from 30 to 60.
    private const string Style = "<style>body{margin:0;font:20px/30px sans-serif;color:#000;background:#fff}p{margin:0}</style>";

    internal static readonly PageId Page = new(1);

    [Fact]
    public async Task Drag_over_two_paragraphs_selects_both_and_copies_them_with_a_line_feed_between()
    {
        await using var session = await Session.OpenAsync(Style + "<p>Hello world</p><p>Second paragraph</p><p>Third</p>");

        await session.SendAsync(Pointer(PointerAction.Down, 1, 15, 1000, MouseButton.Left, MouseButtons.Left));
        await session.SendAsync(Pointer(PointerAction.Move, 390, 45, 1100, MouseButton.None, MouseButtons.Left));
        await session.SendAsync(Pointer(PointerAction.Up, 390, 45, 1200, MouseButton.Left, MouseButtons.None));

        Assert.Equal("Hello world\nSecond paragraph", await session.CopyAsync());
    }

    [Fact]
    public async Task Selected_text_is_painted_on_the_highlight_background()
    {
        await using var session = await Session.OpenAsync(Style + "<p>Hello world</p><p>Second paragraph</p>");
        var before = await session.FramePixelsAsync();
        Assert.Equal((255, 255, 255), Probe(before, 3, 4));

        await session.SendAsync(Pointer(PointerAction.Down, 1, 15, 1000, MouseButton.Left, MouseButtons.Left));
        await session.SendAsync(Pointer(PointerAction.Move, 390, 15, 1100, MouseButton.None, MouseButtons.Left));
        await session.SendAsync(Pointer(PointerAction.Up, 390, 15, 1200, MouseButton.Left, MouseButtons.None));
        var after = await session.FramePixelsAsync();

        var highlight = PaintPhase.Highlight;
        Assert.Equal((highlight.R, highlight.G, highlight.B), Probe(after, 3, 4));
        // Beyond the end of the line and on the unselected second paragraph the page stays white.
        Assert.Equal((255, 255, 255), Probe(after, 390, 4));
        Assert.Equal((255, 255, 255), Probe(after, 3, 34));
        // No black glyph pixel is left on the selected line: selected text takes the highlight text colour.
        Assert.DoesNotContain(Row(after, 20), pixel => pixel == (0, 0, 0));
    }

    [Fact]
    public async Task Double_click_selects_the_word_and_a_click_clears_the_selection()
    {
        await using var session = await Session.OpenAsync(Style + "<p>Hello world again</p>");

        // "Hello " is about 60 px wide in Noto Sans at 20 px, so x 85 lies inside "world".
        await session.ClickAsync(85, 15, 2000);
        await session.ClickAsync(85, 15, 2100);
        Assert.Equal("world", await session.CopyAsync());

        await session.ClickAsync(85, 15, 4000);
        Assert.Null(await session.CopyAsync());
    }

    [Fact]
    public async Task Ctrl_a_selects_everything_except_user_select_none()
    {
        await using var session = await Session.OpenAsync(
            Style + "<h1 style=\"user-select:none\">Menu</h1><p>Visible <span style=\"user-select:none\">hidden</span>text</p>"
            + "<div>Last <b>line</b></div>");

        await session.SendAsync(new KeyInput(Page, KeyAction.Down, "a", "KeyA", Modifiers.Control, false, 0));

        Assert.Equal("Visible text\nLast line", await session.CopyAsync());
    }

    [Fact]
    public async Task A_press_on_user_select_none_text_starts_no_selection()
    {
        await using var session = await Session.OpenAsync(Style + "<p style=\"user-select:none\">Fixed label</p><p>Free text</p>");

        await session.SendAsync(Pointer(PointerAction.Down, 1, 15, 1000, MouseButton.Left, MouseButtons.Left));
        await session.SendAsync(Pointer(PointerAction.Move, 390, 45, 1100, MouseButton.None, MouseButtons.Left));
        await session.SendAsync(Pointer(PointerAction.Up, 390, 45, 1200, MouseButton.Left, MouseButtons.None));

        Assert.Null(await session.CopyAsync());
    }

    [Fact]
    public async Task User_select_all_selects_the_whole_element_on_a_click()
    {
        await using var session = await Session.OpenAsync(Style + "<p>Code: <span style=\"user-select:all\">abc def</span></p>");

        // "Code: " is about 58 px wide, so x 70 lies inside "abc".
        await session.ClickAsync(70, 15, 1000);

        Assert.Equal("abc def", await session.CopyAsync());
    }

    [Fact]
    public async Task Line_breaks_and_wrapped_lines_copy_as_rendered()
    {
        await using var session = await Session.OpenAsync(
            Style + "<p>one<br>two</p><p style=\"width:120px\">alpha   beta gamma delta</p>");

        await session.SendAsync(new KeyInput(Page, KeyAction.Down, "a", "KeyA", Modifiers.Control, false, 0));

        Assert.Equal("one\ntwo\nalpha beta gamma delta", await session.CopyAsync());
    }

    [Fact]
    public async Task Dragging_below_the_viewport_scrolls_the_page()
    {
        var paragraphs = string.Concat(Enumerable.Range(1, 20).Select(i => $"<p>Line {i}</p>"));
        await using var session = await Session.OpenAsync(Style + paragraphs);

        await session.SendAsync(Pointer(PointerAction.Down, 1, 15, 1000, MouseButton.Left, MouseButtons.Left));
        await session.SendAsync(Pointer(PointerAction.Move, 390, Height + 60, 1100, MouseButton.None, MouseButtons.Left));

        var scroll = await session.ReadUntilAsync<ScrollPositionChanged>();
        Assert.Equal(60, scroll.Y);
    }

    [Fact]
    public async Task Shift_click_extends_the_selection_from_the_anchor_in_both_directions()
    {
        await using var session = await Session.OpenAsync(Style + "<p>Hello world</p><p>Second paragraph</p><p>Third</p>");

        await session.ClickAsync(1, 15, 1000);
        await session.ClickAsync(390, 45, 3000, Modifiers.Shift);
        Assert.Equal("Hello world\nSecond paragraph", await session.CopyAsync());

        // A later Shift+click above the anchor turns the selection round: the anchor stays where the first click put it.
        await session.ClickAsync(390, 75, 5000);
        await session.ClickAsync(1, 45, 7000, Modifiers.Shift);
        Assert.Equal("Second paragraph\nThird", await session.CopyAsync());
    }

    [Fact]
    public async Task Shift_right_extends_by_a_character_and_shift_left_takes_it_back()
    {
        await using var session = await Session.OpenAsync(Style + "<p>Hello world again</p>");
        await session.ClickAsync(1, 15, 1000);

        for (var i = 0; i < 3; i++)
        {
            await session.KeyAsync("ArrowRight", Modifiers.Shift);
        }

        Assert.Equal("Hel", await session.CopyAsync());

        await session.KeyAsync("ArrowLeft", Modifiers.Shift);
        Assert.Equal("He", await session.CopyAsync());
    }

    [Fact]
    public async Task Ctrl_shift_right_and_left_extend_by_a_word()
    {
        await using var session = await Session.OpenAsync(Style + "<p>Hello   world again</p><p>Next block</p>");
        await session.ClickAsync(1, 15, 1000);

        await session.KeyAsync("ArrowRight", Modifiers.Shift | Modifiers.Control);
        Assert.Equal("Hello ", await session.CopyAsync());

        await session.KeyAsync("ArrowRight", Modifiers.Shift | Modifiers.Control);
        Assert.Equal("Hello world ", await session.CopyAsync());

        await session.KeyAsync("ArrowLeft", Modifiers.Shift | Modifiers.Control);
        Assert.Equal("Hello ", await session.CopyAsync());

        // From the end of the first paragraph the next word is in the next block.
        await session.KeyAsync("ArrowRight", Modifiers.Shift | Modifiers.Control);
        await session.KeyAsync("ArrowRight", Modifiers.Shift | Modifiers.Control);
        await session.KeyAsync("ArrowRight", Modifiers.Shift | Modifiers.Control);
        Assert.Equal("Hello world again\nNext ", await session.CopyAsync());
    }

    [Fact]
    public async Task Shift_arrows_do_nothing_without_a_selection_and_the_page_scrolls_instead()
    {
        // A line wider than the viewport, so the page can scroll sideways.
        await using var session = await Session.OpenAsync(Style + "<p style=\"width:2000px\">A very wide line</p>");

        await session.KeyAsync("ArrowRight", Modifiers.Shift);

        var scroll = await session.ReadUntilAsync<ScrollPositionChanged>();
        Assert.Equal(40, scroll.X);
        Assert.Null(await session.CopyAsync());
    }

    [Fact]
    public async Task Shift_right_goes_on_logically_through_a_right_to_left_word_in_a_left_to_right_paragraph()
    {
        await using var session = await Session.OpenAsync(Style + "<meta charset=\"utf-8\"><p>ab \u05D0\u05D1\u05D2 cd</p>");
        await session.ClickAsync(1, 15, 1000);

        // The paragraph's direction decides: Right always moves forward in the text, also inside the Hebrew run.
        for (var i = 0; i < 5; i++)
        {
            await session.KeyAsync("ArrowRight", Modifiers.Shift);
        }

        Assert.Equal("ab \u05D0\u05D1", await session.CopyAsync());
    }

    [Fact]
    public async Task Triple_click_selects_the_paragraph_around_the_click()
    {
        await using var session = await Session.OpenAsync(Style + "<p>Hello world</p><p>Second <b>bold</b> paragraph</p><p>Third</p>");

        // The second paragraph, clicked in the bold word: the text of the nearest block, not of the inline element.
        await session.ClickAsync(95, 45, 2000);
        await session.ClickAsync(95, 45, 2100);
        await session.ClickAsync(95, 45, 2200);
        Assert.Equal("Second bold paragraph", await session.CopyAsync());

        // A press far apart in time starts again with a single click, which clears.
        await session.ClickAsync(40, 15, 9000);
        Assert.Null(await session.CopyAsync());
    }

    [Fact]
    public async Task Copying_a_line_with_right_to_left_text_gives_the_logical_order()
    {
        await using var session = await Session.OpenAsync(Style + "<meta charset=\"utf-8\"><p>abc \u05D0\u05D1\u05D2 def</p><p dir=\"rtl\">\u05D0\u05D1\u05D2 xyz \u05D3\u05D4</p>");

        await session.SendAsync(new KeyInput(Page, KeyAction.Down, "a", "KeyA", Modifiers.Control, false, 0));

        Assert.Equal("abc \u05D0\u05D1\u05D2 def\n\u05D0\u05D1\u05D2 xyz \u05D3\u05D4", await session.CopyAsync());
    }

    [Fact]
    public async Task Selecting_right_to_left_text_highlights_the_glyphs_of_the_characters_and_arrows_move_visually()
    {
        // Five Hebrew letters, right aligned: the first letter is the right-most one.
        await using var session = await Session.OpenAsync(Style + "<meta charset=\"utf-8\"><p dir=\"rtl\">\u05D0\u05D1\u05D2\u05D3\u05D4</p>");

        // A press right of the line puts the anchor at the logical start; Shift+Left (visually left) takes in the next letters.
        await session.ClickAsync(398, 15, 1000);
        await session.KeyAsync("ArrowLeft", Modifiers.Shift);
        await session.KeyAsync("ArrowLeft", Modifiers.Shift);
        var pixels = await session.FramePixelsAsync();

        Assert.Equal("\u05D0\u05D1", await session.CopyAsync());
        var highlight = PaintPhase.Highlight;
        Assert.Equal((highlight.R, highlight.G, highlight.B), Probe(pixels, 395, 4));
        Assert.Equal((255, 255, 255), Probe(pixels, 340, 4));
        Assert.Equal((255, 255, 255), Probe(pixels, 3, 4));
    }

    [Fact]
    public async Task Selection_pseudo_element_sets_the_colours_of_selected_text_and_inherits_into_children()
    {
        await using var session = await Session.OpenAsync(
            Style + "<style>.a::selection{background:#ff0000;color:#00ff00}.b::selection{background:#0000ff}</style>"
            + "<p class=\"a\"><span>Red background</span></p><p class=\"b\">Blue only</p><p>Plain</p>");

        await session.SendAsync(new KeyInput(Page, KeyAction.Down, "a", "KeyA", Modifiers.Control, false, 0));
        var pixels = await session.FramePixelsAsync();

        // The span inherits the ::selection of its paragraph; the background fills the line.
        Assert.Equal((255, 0, 0), Probe(pixels, 3, 4));
        Assert.Contains(Row(pixels, 20), pixel => pixel == (0, 255, 0));
        Assert.Equal((0, 0, 255), Probe(pixels, 3, 34));
        // Only the background is set there: the glyphs keep the text colour (black), not the system's white.
        Assert.Contains(Row(pixels, 50), pixel => pixel == (0, 0, 0));
        // Without a ::selection rule the system colours stay.
        var highlight = PaintPhase.Highlight;
        Assert.Equal((highlight.R, highlight.G, highlight.B), Probe(pixels, 3, 64));
    }

    internal static PointerInput Pointer(PointerAction action, float x, float y, long time, MouseButton button, MouseButtons buttons) =>
        new(Page, action, x, y, button, buttons, Modifiers.None, time);

    internal static (byte R, byte G, byte B) Probe(byte[] pixels, int x, int y)
    {
        var i = (y * Width + x) * 4;
        return (pixels[i + 2], pixels[i + 1], pixels[i]);
    }

    private static IEnumerable<(byte R, byte G, byte B)> Row(byte[] pixels, int y) => Enumerable.Range(0, Width).Select(x => Probe(pixels, x, y));

    /// <summary>One page of an in-process engine with the real implementations, loaded and complete.</summary>
    internal sealed class Session : IAsyncDisposable
    {
        private readonly IEngineConnection _connection;
        private readonly IAsyncEnumerator<EngineMessage> _messages;
        private int _nextMarker = 100;

        private Session(IEngineConnection connection)
        {
            _connection = connection;
            _messages = connection.ReadMessagesAsync(TestContext.Current.CancellationToken).GetAsyncEnumerator(TestContext.Current.CancellationToken);
        }

        /// <param name="http">The transport of the page's http requests (default: none); <paramref name="url"/> opens a URL instead of the HTML.</param>
        /// <param name="script">The script engine of the page (default: none).</param>
        /// <param name="scripts">Runs the page's scripts with Jint (instead of <paramref name="script"/>).</param>
        /// <param name="content">The page's content policy (mail mode, #1457).</param>
        public static async Task<Session> OpenAsync(string html, IHttpTransport? http = null, string? url = null,
            ManagedWebEngine.Script.IScriptEngine? script = null, bool scripts = false, ContentPolicy content = ContentPolicy.Default)
        {
            var fonts = new HarfBuzzFontSystem(useSystemFonts: false);
            var services = Fakes.Services() with
            {
                Http = http ?? Fakes.Services().Http,
                Script = script ?? Fakes.Services().Script,
                Html = new AngleSharpHtmlParser(),
                CssParser = new AngleSharpCssParser(),
                StyleEngine = parser => new AngleSharpStyleEngine(parser),
                Fonts = fonts,
                Shaper = pageFonts => new HarfBuzzTextShaper(pageFonts),
                LineBreaker = new UnicodeLineBreaker(),
                BidiResolver = new UnicodeBidiResolver(),
                Layout = layout => new LayoutEngine(layout),
                FormattingContexts = new FormattingContextSet(new BlockFormattingContext(), new InlineFormattingContext(),
                    new BlockFormattingContext(), new BlockFormattingContext(), new BlockFormattingContext()),
                PaintPhase = new PaintPhase(),
                Paint = new SkiaPaintBackend(),
                Compositor = new LayerCompositor(new SkiaPaintBackend()),
            };
            if (scripts)
            {
                services = services with { Script = new ManagedWebEngine.Script.Jint.JintScriptEngine() };
            }

            var session = new Session(InProcessEngine.Start(services));
            await session.SendAsync(new CreatePage(Page, Width, Height, 1, Content: content));
            await session.SendAsync(new Navigate(Page, new NavigationId(1), url ?? "data:text/html," + Uri.EscapeDataString(html)));
            await session.ReadUntilAsync<LoadStateChanged>(m => m.State == LoadState.Complete);
            return session;
        }

        public ValueTask SendAsync(HostMessage message) => _connection.SendAsync(message, TestContext.Current.CancellationToken);

        /// <summary>Every message read so far, also the ones before the page was complete.</summary>
        public List<EngineMessage> Received { get; } = [];

        /// <summary>How many document layouts the page's frames skipped so far (read after <see cref="SyncAsync"/>).</summary>
        public int LayoutsSkipped => ((InProcessConnection)_connection).Engine!.LayoutsSkipped(Page);

        /// <summary>The engine behind the session, for the tests that call it directly (#1504).</summary>
        internal Engine Engine => ((InProcessConnection)_connection).Engine!;

        public async Task ClickAsync(float x, float y, long time, Modifiers modifiers = Modifiers.None)
        {
            await SendAsync(new PointerInput(Page, PointerAction.Down, x, y, MouseButton.Left, MouseButtons.Left, modifiers, time));
            await SendAsync(new PointerInput(Page, PointerAction.Up, x, y, MouseButton.Left, MouseButtons.None, modifiers, time + 50));
        }

        public ValueTask KeyAsync(string key, Modifiers modifiers) =>
            SendAsync(new KeyInput(Page, KeyAction.Down, key, key, modifiers, false, 0));

        /// <summary>Presses Ctrl+C and returns the copied text, or null if nothing was copied.</summary>
        public async Task<string?> CopyAsync()
        {
            await SendAsync(new KeyInput(Page, KeyAction.Down, "c", "KeyC", Modifiers.Control, false, 0));
            return (await SyncAsync()).OfType<CopyToClipboard>().LastOrDefault()?.Text;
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

        public async Task<T> ReadUntilAsync<T>(Func<T, bool>? filter = null)
            where T : EngineMessage
        {
            while (true)
            {
                if (await NextAsync() is T match && (filter is null || filter(match)))
                {
                    return match;
                }
            }
        }

        /// <summary>
        /// Waits until the engine handled every message sent so far, and returns the page's messages until then: the engine
        /// answers in order, so the reply to a marker page created now comes after them.
        /// </summary>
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
            Received.Add(message);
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
