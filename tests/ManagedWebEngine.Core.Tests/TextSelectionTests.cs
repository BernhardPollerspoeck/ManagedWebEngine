using ManagedWebEngine.Css.AngleSharp;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Layout.Block;
using ManagedWebEngine.Layout.Inline;
using ManagedWebEngine.Layout.Paint;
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
    private const int Width = 400;
    private const int Height = 200;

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

        public static async Task<Session> OpenAsync(string html)
        {
            var fonts = new HarfBuzzFontSystem(useSystemFonts: false);
            var services = Fakes.Services() with
            {
                Html = new AngleSharpHtmlParser(),
                CssParser = new AngleSharpCssParser(),
                StyleEngine = parser => new AngleSharpStyleEngine(parser),
                Fonts = fonts,
                Shaper = pageFonts => new HarfBuzzTextShaper(pageFonts),
                LineBreaker = new UnicodeLineBreaker(),
                Layout = layout => new LayoutEngine(layout),
                FormattingContexts = new FormattingContextSet(new BlockFormattingContext(), new InlineFormattingContext(),
                    new BlockFormattingContext(), new BlockFormattingContext(), new BlockFormattingContext()),
                PaintPhase = new PaintPhase(),
                Paint = new SkiaPaintBackend(),
            };
            var session = new Session(InProcessEngine.Start(services));
            await session.SendAsync(new CreatePage(Page, Width, Height, 1));
            await session.SendAsync(new Navigate(Page, new NavigationId(1), "data:text/html," + Uri.EscapeDataString(html)));
            await session.ReadUntilAsync<LoadStateChanged>(m => m.State == LoadState.Complete);
            return session;
        }

        public ValueTask SendAsync(HostMessage message) => _connection.SendAsync(message, TestContext.Current.CancellationToken);

        public async Task ClickAsync(float x, float y, long time)
        {
            await SendAsync(Pointer(PointerAction.Down, x, y, time, MouseButton.Left, MouseButtons.Left));
            await SendAsync(Pointer(PointerAction.Up, x, y, time + 50, MouseButton.Left, MouseButtons.None));
        }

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
