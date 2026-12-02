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
            new Fakes.PaintBackend(log), new Fakes.Resources());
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

        Assert.Equal(0, await session.CountFramesAsync(TimeSpan.FromMilliseconds(300)));
    }

    [Fact]
    public async Task A_running_animation_produces_frames_and_none_after_it_ended()
    {
        await using var session = await FrameSession.OpenAsync(
            "<style>@keyframes k { to { opacity: 0 } } p { animation: k 1s linear }</style><p>Fading</p>");

        Assert.True(await session.CountFramesAsync(TimeSpan.FromMilliseconds(300)) > 1);

        // Let the animation end, then nothing more comes.
        await session.CountFramesAsync(TimeSpan.FromMilliseconds(1200));
        Assert.Equal(0, await session.CountFramesAsync(TimeSpan.FromMilliseconds(200)));
    }

    private sealed class FrameSession : IAsyncDisposable
    {
        private readonly IEngineConnection _connection;
        private readonly IAsyncEnumerator<EngineMessage> _messages;
        private Task<bool>? _pending;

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
            };
            var session = new FrameSession(InProcessEngine.Start(services));
            await session.SendAsync(new CreatePage(Page, 200, 100, 1));
            await session.SendAsync(new Navigate(Page, new NavigationId(1), "data:text/html," + Uri.EscapeDataString(html)));

            // Load state Complete goes out right before its frame: read up to that frame.
            var complete = false;
            while (await session.NextAsync(TimeSpan.FromSeconds(30)) is { } message)
            {
                if (message is LoadStateChanged { State: LoadState.Complete })
                {
                    complete = true;
                }
                else if (message is FrameReady && complete)
                {
                    return session;
                }
            }

            throw new InvalidOperationException("The page did not complete.");
        }

        /// <summary>The frames that arrive within <paramref name="window"/>, each acknowledged at once.</summary>
        public async Task<int> CountFramesAsync(TimeSpan window)
        {
            var frames = 0;
            var end = DateTime.UtcNow + window;
            while (end - DateTime.UtcNow is { Ticks: > 0 } remaining && await NextAsync(remaining) is { } message)
            {
                frames += message is FrameReady ? 1 : 0;
            }

            return frames;
        }

        private ValueTask SendAsync(HostMessage message) => _connection.SendAsync(message, TestContext.Current.CancellationToken);

        // The next message within the time, frames acknowledged; null when none came.
        private async Task<EngineMessage?> NextAsync(TimeSpan timeout)
        {
            _pending ??= _messages.MoveNextAsync().AsTask();
            if (await Task.WhenAny(_pending, Task.Delay(timeout, TestContext.Current.CancellationToken)) != _pending)
            {
                return null;
            }

            var hasMessage = await _pending;
            _pending = null;
            if (!hasMessage)
            {
                return null;
            }

            if (_messages.Current is FrameReady frame)
            {
                await SendAsync(new FrameAck(Page, frame.FrameId));
            }

            return _messages.Current;
        }

        public async ValueTask DisposeAsync()
        {
            await _connection.DisposeAsync();
            if (_pending is not null)
            {
                try
                {
                    await _pending;
                }
                catch (OperationCanceledException)
                {
                }
            }

            await _messages.DisposeAsync();
        }
    }
}
