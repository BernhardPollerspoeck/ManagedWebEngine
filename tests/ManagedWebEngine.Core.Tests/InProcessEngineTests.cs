using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html;
using ManagedWebEngine.Net;

namespace ManagedWebEngine.Core.Tests;

public sealed class InProcessEngineTests
{
    [Fact]
    public async Task CreatePage_is_answered_with_PageCreated()
    {
        await using var connection = InProcessEngine.Start(Fakes.Services());
        var page = new PageId(1);

        await connection.SendAsync(new CreatePage(page, 800, 600, 1), TestContext.Current.CancellationToken);

        Assert.Equal(new PageCreated(page), await ReadOneAsync(connection));
    }

    [Fact]
    public async Task Running_out_of_memory_on_the_engine_thread_reaches_the_out_of_memory_hook_before_the_fault()
    {
        // The renderer program ends its process in the hook (#1466); here the page's layout runs out of memory as it is made.
        var reached = new TaskCompletionSource<OutOfMemoryException>(TaskCreationOptions.RunContinuationsAsynchronously);
        var services = Fakes.Services() with
        {
            Layout = _ => throw new OutOfMemoryException("No memory for the layout."),
            OutOfMemory = exception => reached.TrySetResult(exception),
        };
        await using var connection = InProcessEngine.Start(services);

        await connection.SendAsync(new CreatePage(new PageId(1), 800, 600, 1), TestContext.Current.CancellationToken);

        var fault = Assert.IsType<EngineFault>(await ReadOneAsync(connection));
        Assert.Equal("No memory for the layout.", fault.Message);
        Assert.True(reached.Task.IsCompleted);
        Assert.Equal("No memory for the layout.", (await reached.Task).Message);
    }

    [Fact]
    public async Task Navigate_to_an_unsupported_scheme_fails_and_shows_the_error_page()
    {
        await using var connection = InProcessEngine.Start(Fakes.Services());
        var page = new PageId(1);
        var navigation = new NavigationId(7);

        await connection.SendAsync(new CreatePage(page, 800, 600, 1), TestContext.Current.CancellationToken);
        await connection.SendAsync(new Navigate(page, navigation, "gopher://example.test/"), TestContext.Current.CancellationToken);

        Assert.IsType<PageCreated>(await ReadOneAsync(connection));
        Assert.Equal(new NavigationStarted(page, navigation, "gopher://example.test/"), await ReadOneAsync(connection));
        Assert.Equal(new LoadStateChanged(page, navigation, LoadState.Loading), await ReadOneAsync(connection));
        var failed = Assert.IsType<NavigationFailed>(await ReadOneAsync(connection));
        Assert.Equal(NavigationError.UnsupportedScheme, failed.Error);
        Assert.Equal("gopher://example.test/", failed.Url);
        Assert.IsType<TitleChanged>(await ReadOneAsync(connection));
        Assert.IsType<DocumentSizeChanged>(await ReadOneAsync(connection));
        var frame = Assert.IsType<FrameReady>(await ReadOneAsync(connection));
        Assert.Equal((800, 600), (frame.Width, frame.Height));
        Assert.Equal(new LoadStateChanged(page, navigation, LoadState.Interactive), await ReadOneAsync(connection));
    }

    [Fact]
    public async Task Complete_is_followed_by_a_frame_and_resize_renders_a_frame_of_the_new_size()
    {
        await using var connection = InProcessEngine.Start(Fakes.Services());
        var page = new PageId(1);
        var navigation = new NavigationId(1);
        await connection.SendAsync(new CreatePage(page, 800, 600, 1), TestContext.Current.CancellationToken);
        await connection.SendAsync(new Navigate(page, navigation, "data:text/html,<p>hi"), TestContext.Current.CancellationToken);

        var committed = await ReadUntilAsync<NavigationCommitted>(connection, page);
        Assert.Equal(200, committed.HttpStatus);
        await ReadUntilAsync<LoadStateChanged>(connection, page, m => m.State == LoadState.Complete);
        var afterComplete = await ReadUntilAsync<FrameReady>(connection, page);
        await connection.SendAsync(new Resize(page, 400, 300, 2), TestContext.Current.CancellationToken);
        await connection.SendAsync(new FrameAck(page, afterComplete.FrameId), TestContext.Current.CancellationToken);
        var resized = await ReadUntilAsync<FrameReady>(connection, page);

        Assert.Equal((400, 300, 2f), (resized.Width, resized.Height, resized.DeviceScale));
        Assert.True(resized.FrameId > afterComplete.FrameId);
    }

    [Fact]
    public async Task No_frame_and_no_interactive_before_the_linked_style_sheet_is_applied()
    {
        var log = new List<string>();
        var sheet = new SlowStyleSheet();
        var services = Fakes.Services() with
        {
            Http = sheet,
            Html = new LinkingParser(),
            CssParser = new EmptyCssParser(),
            StyleEngine = _ => new Fakes.StyleEngine(log),
        };
        await using var connection = InProcessEngine.Start(services);
        var page = new PageId(1);
        var navigation = new NavigationId(1);
        await connection.SendAsync(new CreatePage(page, 800, 600, 1), TestContext.Current.CancellationToken);
        await connection.SendAsync(new Navigate(page, navigation, "data:text/html,linked"), TestContext.Current.CancellationToken);

        await ReadUntilAsync<NavigationCommitted>(connection, page);
        await sheet.Requested.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        var early = await ReadForAsync(connection, TimeSpan.FromMilliseconds(500));

        Assert.DoesNotContain(early, m => m is FrameReady or LoadStateChanged { State: LoadState.Interactive });

        sheet.Release();
        await ReadUntilAsync<FrameReady>(connection, page);
        Assert.Equal("sheets", log[0]);
    }

    [Fact]
    public async Task Cookies_set_by_the_page_and_its_redirect_are_sent_with_its_style_sheet()
    {
        var site = new CookieSite();
        var services = Fakes.Services() with
        {
            Http = site,
            Html = new LinkingParser(),
            CssParser = new EmptyCssParser(),
        };
        await using var connection = InProcessEngine.Start(services);
        var page = new PageId(1);
        var navigation = new NavigationId(1);
        await connection.SendAsync(new CreatePage(page, 800, 600, 1), TestContext.Current.CancellationToken);
        await connection.SendAsync(new Navigate(page, navigation, "https://example.test/start"), TestContext.Current.CancellationToken);

        var committed = await ReadUntilAsync<NavigationCommitted>(connection, page);
        await ReadUntilAsync<LoadStateChanged>(connection, page, m => m.State == LoadState.Complete);

        Assert.Equal("https://example.test/page", committed.Url);
        Assert.Equal(
            [
                ("https://example.test/start", null),
                ("https://example.test/page", "hop=1"),
                ("https://example.test/site.css", "hop=1; session=abc"),
            ],
            site.Requests.Where(r => r.Url != "https://example.test/favicon.ico"));
    }

    /// <summary>Every message that arrives within the time span.</summary>
    private static async Task<List<EngineMessage>> ReadForAsync(IEngineConnection connection, TimeSpan duration)
    {
        var messages = new List<EngineMessage>();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(duration);
        try
        {
            await foreach (var message in connection.ReadMessagesAsync(timeout.Token))
            {
                messages.Add(message);
            }
        }
        catch (OperationCanceledException) when (!TestContext.Current.CancellationToken.IsCancellationRequested)
        {
        }

        return messages;
    }

    /// <summary>Parses anything into a document whose head links https://example.test/site.css.</summary>
    private sealed class LinkingParser : IHtmlParser
    {
        public HtmlParseResult ParseDocument(ReadOnlySpan<byte> bytes, in HtmlParseOptions options)
        {
            var document = new Document(options.DocumentUrl);
            var html = document.AppendChild(document.CreateElement("html"));
            var head = html.AppendChild(document.CreateElement("head"));
            var link = document.CreateElement("link");
            link.SetAttribute("rel", "stylesheet");
            link.SetAttribute("href", "https://example.test/site.css");
            head.AppendChild(link);
            html.AppendChild(document.CreateElement("body"));
            return new HtmlParseResult(document, "UTF-8", EncodingConfidence.Irrelevant);
        }

        public IReadOnlyList<Node> ParseFragment(string markup, Element context, in HtmlParseOptions options) => throw new NotSupportedException();
    }

    private sealed class EmptyCssParser : ICssParser
    {
        public StyleSheet ParseStyleSheet(string text, in CssParseOptions options) => new([], options.BaseUrl, options.Origin);

        public DeclarationBlock ParseDeclarations(string text, in CssParseOptions options) => new([]);

        public SelectorList? ParseSelector(string text) => null;
    }

    /// <summary>/start redirects to /page and sets "hop", /page sets "session", everything else is a style sheet.</summary>
    private sealed class CookieSite : IHttpTransport
    {
        private readonly Lock _lock = new();

        public List<(string Url, string? Cookie)> Requests { get; } = [];

        public Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken)
        {
            lock (_lock)
            {
                Requests.Add((request.Url.Href, request.Headers.Get("Cookie")));
            }

            var headers = new HeaderList();
            var status = 200;
            switch (request.Url.Path)
            {
                case "/start":
                    status = 302;
                    headers.Add("Location", "/page");
                    headers.Add("Set-Cookie", "hop=1; Path=/; Secure");
                    break;
                case "/page":
                    headers.Add("Content-Type", "text/html");
                    headers.Add("Set-Cookie", "session=abc; Path=/; HttpOnly");
                    break;
                default:
                    headers.Add("Content-Type", "text/css");
                    break;
            }

            return Task.FromResult(new HttpResponse
            {
                Url = request.Url,
                Status = status,
                StatusText = status == 200 ? "OK" : "Found",
                Headers = headers,
                Protocol = HttpProtocol.Http11,
                Body = new MemoryStream("p { }"u8.ToArray()),
            });
        }
    }

    /// <summary>Answers the style sheet request only after <see cref="Release"/>.</summary>
    private sealed class SlowStyleSheet : IHttpTransport
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Requested { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release() => _release.SetResult();

        public async Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken)
        {
            Requested.TrySetResult();
            await _release.Task.WaitAsync(cancellationToken);
            var headers = new HeaderList();
            headers.Add("Content-Type", "text/css");
            return new HttpResponse
            {
                Url = request.Url,
                Status = 200,
                StatusText = "OK",
                Headers = headers,
                Protocol = HttpProtocol.Http11,
                Body = new MemoryStream("p { }"u8.ToArray()),
            };
        }
    }

    /// <summary>Reads messages, acknowledging every frame that is skipped, until one of type T (matching the filter) arrives.</summary>
    private static async Task<T> ReadUntilAsync<T>(IEngineConnection connection, PageId page, Func<T, bool>? filter = null)
        where T : EngineMessage
    {
        while (true)
        {
            var message = await ReadOneAsync(connection);
            if (message is T match && (filter is null || filter(match)))
            {
                return match;
            }

            Assert.IsNotType<EngineFault>(message);
            if (message is FrameReady frame)
            {
                await connection.SendAsync(new FrameAck(page, frame.FrameId), TestContext.Current.CancellationToken);
            }
        }
    }

    [Fact]
    public async Task SerializeDocument_is_answered_with_the_same_id_and_empty_html_before_the_first_document()
    {
        await using var connection = InProcessEngine.Start(Fakes.Services());
        var page = new PageId(1);
        await connection.SendAsync(new CreatePage(page, 800, 600, 1), TestContext.Current.CancellationToken);
        await connection.SendAsync(new SerializeDocument(page, 7), TestContext.Current.CancellationToken);

        Assert.Equal(new DocumentSerialized(page, 7, string.Empty), await ReadUntilAsync<DocumentSerialized>(connection, page));
    }

    [Fact]
    public async Task A_message_for_an_unknown_page_is_an_engine_fault()
    {
        await using var connection = InProcessEngine.Start(Fakes.Services());

        await connection.SendAsync(new Resize(new PageId(9), 10, 10, 1), TestContext.Current.CancellationToken);

        var fault = Assert.IsType<EngineFault>(await ReadOneAsync(connection));
        Assert.Equal(new PageId(9), fault.Page);
    }

    [Fact]
    public void Frame_buffers_hand_out_and_release_pixel_buffers()
    {
        var pool = new FrameBufferPool();
        var first = pool.Allocate(stride: 8, height: 2);
        pool.GetBuffer(first)[3] = 42;

        Assert.Equal(16, pool.GetPixels(first).Length);
        Assert.Equal(42, pool.GetPixels(first)[3]);

        pool.Release(first);
        var reused = pool.Allocate(stride: 4, height: 1);

        Assert.Equal(first.BufferIndex, reused.BufferIndex);
        Assert.Equal(4, reused.ByteLength);
    }

    private static async Task<EngineMessage> ReadOneAsync(IEngineConnection connection)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        await foreach (var message in connection.ReadMessagesAsync(timeout.Token))
        {
            return message;
        }

        throw new InvalidOperationException("The connection ended.");
    }
}
