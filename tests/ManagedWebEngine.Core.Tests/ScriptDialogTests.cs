using ManagedWebEngine.Host;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Net;
using ManagedWebEngine.Script.Jint;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// The script dialogs (#1271) end to end through the engine with Jint: alert, confirm and prompt block the script until the
/// host (the test) answers, and beforeunload keeps a page only when it asks and the person chooses to stay.
/// </summary>
public sealed class ScriptDialogTests
{
    private static readonly PageId Page = new(1);

    [Fact]
    public async Task Confirm_returns_the_hosts_answer_and_the_script_goes_on_only_after_it()
    {
        await using var session = await Session.StartAsync("""
            <script>
              console.log('before');
              const sure = confirm('Delete it?');
              console.log('confirm ' + sure);
              alert('Done');
              console.log('after alert');
            </script>
            """);

        var (dialog, before) = await session.NextDialogAsync();
        Assert.Equal(JavaScriptDialogKind.Confirm, dialog.Kind);
        Assert.Equal("Delete it?", dialog.Message);
        Assert.Null(dialog.DefaultText);
        Assert.Equal("https://dialog.test", dialog.Origin);
        Assert.Contains("before", Console(before));
        Assert.DoesNotContain(Console(before), line => line.StartsWith("confirm", StringComparison.Ordinal));

        // The page waits: other tasks stay queued and nothing is logged until the answer.
        await Task.Delay(100, TestContext.Current.CancellationToken);
        await session.SendAsync(new JavaScriptDialogClosed(Page, dialog.RequestId, Accepted: true));

        var (alert, between) = await session.NextDialogAsync();
        Assert.Equal(JavaScriptDialogKind.Alert, alert.Kind);
        Assert.Equal("Done", alert.Message);
        Assert.Contains("confirm true", Console(between));
        Assert.DoesNotContain("after alert", Console(between));

        await session.SendAsync(new JavaScriptDialogClosed(Page, alert.RequestId, Accepted: true));
        Assert.Contains("after alert", Console(await session.UntilAsync(m => m is LoadStateChanged { State: LoadState.Complete })));
    }

    [Fact]
    public async Task Prompt_returns_the_text_the_host_answers_and_null_when_cancelled()
    {
        await using var session = await Session.StartAsync("""
            <script>
              console.log('name ' + prompt('Your name?', 'Ann'));
              console.log('second ' + prompt('Again?'));
              console.log('third ' + prompt('Keep default?', 'Ann'));
              console.log('types ' + typeof print + ' ' + typeof BeforeUnloadEvent + ' ' + ('onbeforeunload' in window));
            </script>
            """);

        var (first, _) = await session.NextDialogAsync();
        Assert.Equal(JavaScriptDialogKind.Prompt, first.Kind);
        Assert.Equal("Ann", first.DefaultText);
        await session.SendAsync(new JavaScriptDialogClosed(Page, first.RequestId, Accepted: true, Text: "Bob"));

        var (second, log) = await session.NextDialogAsync();
        Assert.Contains("name Bob", Console(log));
        Assert.Equal(string.Empty, second.DefaultText);
        await session.SendAsync(new JavaScriptDialogClosed(Page, second.RequestId, Accepted: false));

        var (third, log2) = await session.NextDialogAsync();
        Assert.Contains("second null", Console(log2));
        await session.SendAsync(new JavaScriptDialogClosed(Page, third.RequestId, Accepted: true));

        var rest = Console(await session.UntilAsync(m => m is LoadStateChanged { State: LoadState.Complete }));
        Assert.Contains("third Ann", rest);
        Assert.Contains("types function function true", rest);
    }

    [Fact]
    public async Task Beforeunload_cancels_a_navigation_when_the_person_stays_and_lets_it_go_when_they_leave()
    {
        await using var session = await Session.StartAsync("""
            <script>addEventListener('beforeunload', e => { e.preventDefault(); console.log('asked'); });</script>
            """);
        await session.UntilAsync(m => m is LoadStateChanged { State: LoadState.Complete });
        await session.ClickAsync();

        await session.SendAsync(new Navigate(Page, new NavigationId(2), "https://dialog.test/next"));
        var (dialog, log) = await session.NextDialogAsync();
        Assert.Equal(JavaScriptDialogKind.BeforeUnload, dialog.Kind);
        Assert.Contains("asked", Console(log));
        await session.SendAsync(new JavaScriptDialogClosed(Page, dialog.RequestId, Accepted: false));

        var stayed = await session.UntilAsync(m => m is NavigationFailed);
        var failed = Assert.IsType<NavigationFailed>(stayed[^1]);
        Assert.Equal(NavigationError.Cancelled, failed.Error);
        Assert.Equal(new NavigationId(2), failed.Navigation);
        Assert.DoesNotContain(stayed, m => m is NavigationStarted);

        await session.SendAsync(new Navigate(Page, new NavigationId(3), "https://dialog.test/next"));
        var (again, _) = await session.NextDialogAsync();
        await session.SendAsync(new JavaScriptDialogClosed(Page, again.RequestId, Accepted: true));
        var left = await session.UntilAsync(m => m is NavigationCommitted);
        Assert.Equal(new NavigationId(3), Assert.IsType<NavigationCommitted>(left[^1]).Navigation);
    }

    [Fact]
    public async Task A_page_without_handlers_or_without_user_activation_leaves_at_once()
    {
        await using var session = await Session.StartAsync("""
            <script>onbeforeunload = () => 'Unsaved changes';</script>
            """);
        await session.UntilAsync(m => m is LoadStateChanged { State: LoadState.Complete });

        // The handler asks, but the person never used the page: no dialog (as Chrome).
        await session.SendAsync(new Navigate(Page, new NavigationId(2), "https://dialog.test/next"));
        var first = await session.UntilAsync(m => m is NavigationCommitted);
        Assert.DoesNotContain(first, m => m is JavaScriptDialogRequested);
        await session.UntilAsync(m => m is LoadStateChanged { State: LoadState.Complete });

        // The next page has no handler: the close is allowed at once, even after a click.
        await session.ClickAsync();
        await session.SendAsync(new RequestClose(Page));
        var closed = await session.UntilAsync(m => m is CloseAllowed or CloseCancelled);
        Assert.IsType<CloseAllowed>(closed[^1]);
        Assert.DoesNotContain(closed, m => m is JavaScriptDialogRequested);
    }

    [Fact]
    public async Task Request_close_asks_the_page_and_answers_close_cancelled_when_the_person_stays()
    {
        await using var session = await Session.StartAsync("""
            <body onbeforeunload="event.returnValue = 'unsaved'"><p>Form</p></body>
            """);
        await session.UntilAsync(m => m is LoadStateChanged { State: LoadState.Complete });
        await session.ClickAsync();

        await session.SendAsync(new RequestClose(Page));
        var (dialog, _) = await session.NextDialogAsync();
        Assert.Equal(JavaScriptDialogKind.BeforeUnload, dialog.Kind);
        await session.SendAsync(new JavaScriptDialogClosed(Page, dialog.RequestId, Accepted: false));
        Assert.IsType<CloseCancelled>((await session.UntilAsync(m => m is CloseAllowed or CloseCancelled))[^1]);

        // Closing the page while a dialog is open ends the wait.
        await session.SendAsync(new RequestClose(Page));
        await session.NextDialogAsync();
        await session.SendAsync(new ClosePage(Page));
        Assert.IsType<CloseAllowed>((await session.UntilAsync(m => m is CloseAllowed or CloseCancelled))[^1]);
    }

    private static List<string> Console(IEnumerable<EngineMessage> messages) =>
        messages.OfType<ConsoleMessage>().Select(m => m.Text).ToList();

    private sealed class Session : IAsyncDisposable
    {
        private readonly IEngineConnection _connection;
        private readonly IAsyncEnumerator<EngineMessage> _messages;

        private Session(IEngineConnection connection)
        {
            _connection = connection;
            _messages = connection.ReadMessagesAsync(TestContext.Current.CancellationToken).GetAsyncEnumerator(TestContext.Current.CancellationToken);
        }

        public static async Task<Session> StartAsync(string html)
        {
            var services = Fakes.Services() with
            {
                Http = new Pages("<!DOCTYPE html>" + html),
                Html = new AngleSharpHtmlParser(),
                Script = new JintScriptEngine(),
            };
            var session = new Session(InProcessEngine.Start(services));
            await session.SendAsync(new CreatePage(Page, 200, 100, 1));
            await session.SendAsync(new Navigate(Page, new NavigationId(1), "https://dialog.test/"));
            return session;
        }

        public ValueTask SendAsync(HostMessage message) => _connection.SendAsync(message, TestContext.Current.CancellationToken);

        /// <summary>A click into the page: the document gets user activation.</summary>
        public async Task ClickAsync()
        {
            await SendAsync(new PointerInput(Page, PointerAction.Down, 10, 10, MouseButton.Left, MouseButtons.Left, Modifiers.None, 0));
            await SendAsync(new PointerInput(Page, PointerAction.Up, 10, 10, MouseButton.Left, MouseButtons.None, Modifiers.None, 0));
        }

        /// <summary>The next dialog request, and the page's messages before it.</summary>
        public async Task<(JavaScriptDialogRequested Dialog, List<EngineMessage> Before)> NextDialogAsync()
        {
            var seen = await UntilAsync(m => m is JavaScriptDialogRequested);
            return ((JavaScriptDialogRequested)seen[^1], seen[..^1]);
        }

        /// <summary>The page's messages up to and with the first that matches.</summary>
        public async Task<List<EngineMessage>> UntilAsync(Func<EngineMessage, bool> match)
        {
            var seen = new List<EngineMessage>();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            while (true)
            {
                if (!await _messages.MoveNextAsync().AsTask().WaitAsync(timeout.Token))
                {
                    throw new InvalidOperationException("The engine ended.");
                }

                var message = _messages.Current;
                Assert.IsNotType<EngineFault>(message);
                if (message is FrameReady frame)
                {
                    await SendAsync(new FrameAck(Page, frame.FrameId));
                }

                if (message.Page != Page)
                {
                    continue;
                }

                seen.Add(message);
                if (match(message))
                {
                    return seen;
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _messages.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }

    /// <summary>The page at https://dialog.test/ and a plain page at every other URL.</summary>
    private sealed class Pages(string html) : IHttpTransport
    {
        public Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken)
        {
            var headers = new HeaderList();
            headers.Add("Content-Type", "text/html; charset=utf-8");
            var body = request.Url.Path == "/" ? html : "<!DOCTYPE html><p>next</p>";
            return Task.FromResult(new HttpResponse
            {
                Url = request.Url,
                Status = 200,
                StatusText = "OK",
                Headers = headers,
                Protocol = HttpProtocol.Http11,
                Body = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(body)),
            });
        }
    }
}
