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
using ManagedWebEngine.Script.Jint;
using ManagedWebEngine.Text.HarfBuzz;
using ManagedWebEngine.Text.Unicode;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// Core's part of #1234 through the real stack: the target element for :target (on load, on a fragment navigation and on
/// going back), the document's language from the Content-Language header for :lang(), and the user interaction behind
/// :user-valid and :user-invalid (typing, clicking, a radio button's group, a refused submission). The page reads the
/// states with <c>matches()</c>, which uses the style engine's matcher.
/// </summary>
public sealed class SelectorStateWiringTests
{
    private const int Width = 400;
    private const int Height = 300;
    private const string PageUrl = "https://selectors.test/page.html#a";
    private static readonly PageId Page = new(1);

    private const string TargetPage = """
        <p id="a">A</p><p id="b">B</p>
        <script>
          function report(tag) {
            const a = document.getElementById('a'), b = document.getElementById('b');
            console.log(tag, a.matches(':target'), b.matches(':target'));
          }
        </script>
        """;

    [Fact]
    public async Task Target_follows_the_fragment_on_load_on_fragment_navigation_and_on_going_back()
    {
        await using var session = await Session.OpenAsync(TargetPage);

        await session.EvaluateAsync("report('load')");
        await session.EvaluateAsync("location.hash = 'b'; report('hash')");
        await session.SendAsync(new PopState(Page, PageUrl, null));
        await session.EvaluateAsync("report('back')");
        await session.SendAsync(new PopState(Page, "https://selectors.test/page.html", null));
        await session.EvaluateAsync("report('none')");

        var console = session.Console();
        Assert.Contains("load true false", console);
        Assert.Contains("hash false true", console);
        Assert.Contains("back true false", console);
        Assert.Contains("none false false", console);
    }

    [Theory]
    [InlineData("de-AT", true)]
    [InlineData("de, en", false)]
    [InlineData(null, false)]
    public async Task Content_language_with_one_language_is_the_document_language(string? header, bool german)
    {
        await using var session = await Session.OpenAsync("<p id=\"p\">Text</p><p id=\"q\" lang=\"fr\">Texte</p>", header);

        await session.EvaluateAsync(
            "const p = document.getElementById('p'), q = document.getElementById('q'); "
            + "console.log('lang', p.matches(':lang(de)'), q.matches(':lang(fr)'), q.matches(':lang(de)'))");

        Assert.Contains($"lang {(german ? "true" : "false")} true false", session.Console());
    }

    private const string FormPage = """
        <style>
          body { margin: 0 }
          input, button { position: absolute; left: 0; margin: 0; width: 100px; height: 20px }
        </style>
        <input id="mail" type="email" style="top: 0">
        <input id="box" type="checkbox" required style="top: 40px">
        <input id="r1" type="radio" name="g" required style="top: 80px">
        <input id="r2" type="radio" name="g" style="top: 120px">
        <form action="/send">
          <input id="other" required style="top: 160px">
          <button id="go" style="top: 200px">Send</button>
        </form>
        <script>
          function report(tag) {
            const states = ['mail', 'box', 'r1', 'r2', 'other'].map(id => {
              const e = document.getElementById(id);
              return id + '=' + (e.matches(':user-invalid') ? 'invalid' : e.matches(':user-valid') ? 'valid' : '-');
            });
            console.log(tag, states.join(' '));
          }
        </script>
        """;

    [Fact]
    public async Task User_states_start_with_typing_clicking_and_a_refused_submission()
    {
        await using var session = await Session.OpenAsync(FormPage);

        await session.EvaluateAsync("report('start')");
        await session.ClickAsync(50, 10);
        await session.SendAsync(new TextInput(Page, "no-address"));
        await session.EvaluateAsync("report('typed')");
        await session.ClickAsync(50, 50);
        await session.EvaluateAsync("report('checked')");
        await session.ClickAsync(50, 130);
        await session.EvaluateAsync("report('radio')");
        await session.ClickAsync(50, 210);
        await session.EvaluateAsync("report('submitted')");

        var console = session.Console();
        Assert.Contains("start mail=- box=- r1=- r2=- other=-", console);
        Assert.Contains("typed mail=invalid box=- r1=- r2=- other=-", console);
        Assert.Contains("checked mail=invalid box=valid r1=- r2=- other=-", console);
        // Checking r2 satisfies the group's required r1, and the whole group counts as changed by the user.
        Assert.Contains("radio mail=invalid box=valid r1=valid r2=valid other=-", console);
        // The refused submission marks every control of the form.
        Assert.Contains("submitted mail=invalid box=valid r1=valid r2=valid other=invalid", console);
        Assert.DoesNotContain(session.All, m => m is NavigationRequested);
    }

    /// <summary>A page at <see cref="PageUrl"/> on the real stack; the test acts as the host.</summary>
    private sealed class Session : IAsyncDisposable
    {
        private readonly IEngineConnection _connection;
        private readonly IAsyncEnumerator<EngineMessage> _messages;
        private int _nextMarker = 100;
        private long _nextRequest = 1;

        private Session(IEngineConnection connection)
        {
            _connection = connection;
            _messages = connection.ReadMessagesAsync(TestContext.Current.CancellationToken).GetAsyncEnumerator(TestContext.Current.CancellationToken);
        }

        public List<EngineMessage> All { get; } = [];

        public List<string> Console() => All.OfType<ConsoleMessage>().Select(m => m.Text).ToList();

        public static async Task<Session> OpenAsync(string html, string? contentLanguage = null)
        {
            var services = Fakes.Services() with
            {
                Http = new OnePage("<!DOCTYPE html>" + html, contentLanguage),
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
            await session.SendAsync(new Navigate(Page, new NavigationId(1), PageUrl));
            while (await session.NextAsync() is not LoadStateChanged { State: LoadState.Complete })
            {
            }

            // A frame, so the layout the clicks hit exists.
            await session.SendAsync(new Resize(Page, Width, Height, 1));
            while (await session.NextAsync() is not FrameReady)
            {
            }

            return session;
        }

        public ValueTask SendAsync(HostMessage message) => _connection.SendAsync(message, TestContext.Current.CancellationToken);

        public async Task ClickAsync(float x, float y)
        {
            await SendAsync(new PointerInput(Page, PointerAction.Down, x, y, MouseButton.Left, MouseButtons.Left, Modifiers.None, 0));
            await SendAsync(new PointerInput(Page, PointerAction.Up, x, y, MouseButton.Left, MouseButtons.None, Modifiers.None, 0));
            await SyncAsync();
        }

        /// <summary>Runs the expression in the page and waits for its answer (and the console lines before it).</summary>
        public async Task EvaluateAsync(string expression)
        {
            var id = _nextRequest++;
            await SendAsync(new EvaluateScript(Page, id, expression, false, false, null));
            while (await NextAsync() is not ScriptEvaluated { RequestId: var answered } || answered != id)
            {
            }
        }

        private async Task SyncAsync()
        {
            var marker = new PageId(_nextMarker++);
            await SendAsync(new CreatePage(marker, 1, 1, 1));
            while (await NextAsync() is not PageCreated created || created.Page != marker)
            {
            }
        }

        private async Task<EngineMessage> NextAsync()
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
            if (message.Page == Page)
            {
                All.Add(message);
            }

            if (message is FrameReady frame)
            {
                await SendAsync(new FrameAck(frame.Page, frame.FrameId));
            }

            return message;
        }

        public async ValueTask DisposeAsync()
        {
            await _messages.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }

    /// <summary>Serves the one page for every URL, with a Content-Language header when one is given.</summary>
    private sealed class OnePage(string html, string? contentLanguage) : IHttpTransport
    {
        public Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken)
        {
            var headers = new HeaderList();
            headers.Add("Content-Type", "text/html; charset=utf-8");
            if (contentLanguage is not null)
            {
                headers.Add("Content-Language", contentLanguage);
            }

            return Task.FromResult(new HttpResponse
            {
                Url = request.Url,
                Status = 200,
                StatusText = "OK",
                Headers = headers,
                Protocol = HttpProtocol.Http11,
                Body = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(html)),
            });
        }
    }
}
