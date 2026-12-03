using ManagedWebEngine.Compositor;
using ManagedWebEngine.Css;
using ManagedWebEngine.Css.AngleSharp;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Layout.Block;
using ManagedWebEngine.Layout.Inline;
using ManagedWebEngine.Layout.Paint;
using ManagedWebEngine.Paint.Skia;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Text.HarfBuzz;
using ManagedWebEngine.Text.Unicode;

namespace ManagedWebEngine.Core.Tests.Animations;

/// <summary>Animations in the rendering update and on the page: layout only when needed, frames only while something animates.</summary>
public sealed class AnimationFrameTests
{
    private static readonly PageId Page = new(1);

    [Theory]
    [InlineData("opacity: 0.2", false)]
    [InlineData("transform: rotate(45deg)", false)]
    [InlineData("width: 300px", true)]
    public void An_opacity_or_transform_animation_runs_no_layout(string target, bool laysOut)
    {
        var page = new TimelinePage($"@keyframes k {{ to {{ {target} }} }} #box {{ width: 100px; animation: k 1s linear }}");
        var log = new List<string>();
        var pipeline = new RenderingPipeline(page.StyleEngine, new Fakes.LayoutEngine(log), new Fakes.PaintPhase(log),
            new LayerCompositor(new Fakes.PaintBackend(log)), new Fakes.Resources());
        var surface = new Fakes.Surface(new PixelSize(100, 50), log);
        var pixels = new byte[100 * 4 * 50];

        Assert.True(pipeline.Update(page.Document, surface, 1, pixels, 400, animations: page.Timeline).LaidOut);
        var before = ElementStyle.Of(page.Box)!.Style;
        log.Clear();
        page.Now = 500;
        var frame = pipeline.Update(page.Document, surface, 1, pixels, 400, animations: page.Timeline);

        Assert.NotEqual(before, ElementStyle.Of(page.Box)!.Style);
        Assert.Equal(laysOut, frame.LaidOut);
        Assert.Equal(laysOut, log.Exists(entry => entry.StartsWith("layout", StringComparison.Ordinal)));
        Assert.Contains(log, entry => entry.StartsWith("display list", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_idle_page_produces_no_frames()
    {
        await using var session = await FrameSession.OpenAsync("<p style=\"color: green\">Nothing moves here.</p>");

        // The frame after Complete scheduled no animation frame, so no frame follows without a change.
        Assert.False(session.AnimatesAfterLastFrame);
    }

    [Fact]
    public async Task A_running_animation_produces_frames_by_itself_until_it_ends()
    {
        await using var session = await FrameSession.OpenAsync(
            "<style>@keyframes k { to { opacity: 0 } } p { animation: k 600ms linear }</style><p>Fading</p>");
        Assert.True(session.AnimatesAfterLastFrame);

        // Frames keep coming without any host message but the acknowledgement, until the frame after the end asks for none.
        var frames = 0;
        while (session.AnimatesAfterLastFrame)
        {
            await session.NextFrameAsync();
            frames++;
        }

        Assert.True(frames >= 1);
    }

    private sealed class FrameSession : IAsyncDisposable
    {
        private readonly IEngineConnection _connection;
        private readonly IAsyncEnumerator<EngineMessage> _messages;
        private long _lastFrame;

        private FrameSession(IEngineConnection connection)
        {
            _connection = connection;
            _messages = connection.ReadMessagesAsync(TestContext.Current.CancellationToken).GetAsyncEnumerator(TestContext.Current.CancellationToken);
        }

        public static async Task<FrameSession> OpenAsync(string html)
        {
            var services = Fakes.Services() with
            {
                Html = new AngleSharpHtmlParser(),
                CssParser = new AngleSharpCssParser(),
                StyleEngine = parser => new AngleSharpStyleEngine(parser),
                Fonts = new HarfBuzzFontSystem(useSystemFonts: false),
                Shaper = pageFonts => new HarfBuzzTextShaper(pageFonts),
                LineBreaker = new UnicodeLineBreaker(),
                Layout = layout => new LayoutEngine(layout),
                FormattingContexts = new FormattingContextSet(new BlockFormattingContext(), new InlineFormattingContext(),
                    new BlockFormattingContext(), new BlockFormattingContext(), new BlockFormattingContext()),
                PaintPhase = new PaintPhase(),
                Paint = new SkiaPaintBackend(),
                Compositor = new LayerCompositor(new SkiaPaintBackend()),
            };
            var session = new FrameSession(InProcessEngine.Start(services));
            await session.SendAsync(new CreatePage(Page, 200, 100, 1));
            await session.SendAsync(new Navigate(Page, new NavigationId(1), "data:text/html," + Uri.EscapeDataString(html)));

            // Load state Complete goes out right before its frame: read up to that frame, leaving it unacknowledged.
            var complete = false;
            while (await session._messages.MoveNextAsync())
            {
                switch (session._messages.Current)
                {
                    case LoadStateChanged { State: LoadState.Complete }:
                        complete = true;
                        break;
                    case FrameReady frame when complete:
                        session._lastFrame = frame.FrameId;
                        return session;
                    case FrameReady frame:
                        await session.SendAsync(new FrameAck(Page, frame.FrameId));
                        break;
                }
            }

            throw new InvalidOperationException("The page did not complete.");
        }

        /// <summary>Whether the page's last frame asked for another animation frame (read before that frame is acknowledged).</summary>
        public bool AnimatesAfterLastFrame => ((InProcessConnection)_connection).Engine!.AnimatesAfterLastFrame(Page);

        /// <summary>Acknowledges the last frame and waits for the next one.</summary>
        public async Task NextFrameAsync()
        {
            await SendAsync(new FrameAck(Page, _lastFrame));
            while (await _messages.MoveNextAsync())
            {
                if (_messages.Current is FrameReady frame)
                {
                    _lastFrame = frame.FrameId;
                    return;
                }
            }

            throw new InvalidOperationException("The engine closed the connection.");
        }

        private ValueTask SendAsync(HostMessage message) => _connection.SendAsync(message, TestContext.Current.CancellationToken);

        public async ValueTask DisposeAsync()
        {
            await _connection.DisposeAsync();
            await _messages.DisposeAsync();
        }
    }
}
