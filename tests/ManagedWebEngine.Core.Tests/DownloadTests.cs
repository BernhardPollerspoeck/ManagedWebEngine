using System.Text;
using ManagedWebEngine.Contracts.Tests.Net;
using ManagedWebEngine.Host;
using ManagedWebEngine.Net.HttpClient;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Script.Jint;
using static ManagedWebEngine.Core.Tests.TextSelectionTests;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// Downloads (#1272) through the engine's messages, with the real parser, layout, scripts and HTTP transport against a local
/// server: a navigation to an attachment or a zip, <c>&lt;a download&gt;</c> of a same-origin, a data: and a script-made blob:
/// URL. The test acts as the host: it accepts or cancels and collects the chunks.
/// </summary>
public sealed class DownloadTests
{
    private static readonly PageId Id = TextSelectionTests.Page;

    private static readonly byte[] Big = [.. Enumerable.Range(0, 200_000).Select(i => (byte)(i * 7))];

    private const string PageHtml = """
        <!DOCTYPE html><title>Shop</title>
        <style>body{margin:0;font:16px sans-serif}a{position:absolute;left:0;width:200px;height:20px;display:block}</style>
        <a id="csv" download="export.csv" href="/data" style="top:0">CSV</a>
        <a id="data" download href="data:text/plain;charset=utf-8,hello%20data" style="top:40px">data</a>
        <a id="blob" download="made.txt" style="top:80px">blob</a>
        <script>
          const url = URL.createObjectURL(new Blob(['made ', 'by script'], { type: 'text/plain' }));
          document.getElementById('blob').href = url;
          fetch(url).then(r => r.text()).then(t => console.log('fetched ' + t));
        </script>
        """;

    private static LocalHttpServer Server() => LocalHttpServer.Respond(request => request.Target switch
    {
        "/page" => LocalHttpServer.Response("HTTP/1.1 200 OK", PageHtml, ("Content-Type", "text/html; charset=utf-8")),
        "/report" => LocalHttpServer.Response("HTTP/1.1 200 OK", Big, ("Content-Type", "text/html"),
            ("Content-Disposition", "attachment; filename=\"plain.pdf\"; filename*=UTF-8''r%C3%A9sum%C3%A9.pdf")),
        "/files/archive.zip" => LocalHttpServer.Response("HTTP/1.1 200 OK", "PK zip bytes", ("Content-Type", "application/zip")),
        "/data" => LocalHttpServer.Response("HTTP/1.1 200 OK", "a;b\n1;2\n", ("Content-Type", "text/csv")),
        _ => LocalHttpServer.Response("HTTP/1.1 404 Not Found", "", ("Content-Type", "text/plain")),
    });

    private static async Task<(Session Session, LocalHttpServer Server)> OpenAsync()
    {
        var server = Server();
        var session = await Session.OpenAsync(string.Empty, new HttpClientTransport(), server.Url("/page"), new JintScriptEngine());
        return (session, server);
    }

    /// <summary>Accepts the download and returns its bytes, checking every chunk's size, until it finished.</summary>
    private static async Task<byte[]> AcceptAsync(Session session, DownloadStarted started)
    {
        await session.SendAsync(new AcceptDownload(Id, started.Download));
        var bytes = new MemoryStream();
        while (true)
        {
            var message = await session.ReadUntilAsync<EngineMessage>(m => m is DownloadData or DownloadFinished);
            if (message is DownloadData data)
            {
                Assert.Equal(started.Download, data.Download);
                Assert.InRange(data.Chunk.Length, 1, 64 * 1024);
                bytes.Write(data.Chunk);
                continue;
            }

            var finished = (DownloadFinished)message;
            Assert.False(finished.Failed, finished.Reason);
            return bytes.ToArray();
        }
    }

    private static async Task AssertPageStaysAsync(Session session)
    {
        await session.SendAsync(new EvaluateScript(Id, 77, "document.title + ' ' + location.pathname", true, false, null));
        var result = await session.ReadUntilAsync<ScriptEvaluated>(m => m.RequestId == 77);
        Assert.Equal("\"Shop /page\"", result.Result?.Json);
    }

    [Fact]
    public async Task A_navigation_to_an_attachment_arrives_complete_in_chunks_named_by_filename_star_and_the_page_stays()
    {
        var (session, server) = await OpenAsync();
        await using var _ = server;
        await using var __ = session;

        await session.SendAsync(new Navigate(Id, new NavigationId(2), server.Url("/report")));
        var started = await session.ReadUntilAsync<DownloadStarted>();
        var failed = await session.ReadUntilAsync<NavigationFailed>();

        Assert.Equal((server.Url("/report"), "résumé.pdf", "text/html", (long?)Big.Length),
            (started.Url, started.SuggestedFileName, started.MimeType, started.TotalBytes));
        Assert.Equal(NavigationError.Download, failed.Error);
        Assert.Equal(Big, await AcceptAsync(session, started));
        await AssertPageStaysAsync(session);
    }

    [Fact]
    public async Task A_zip_by_its_content_type_is_a_download_named_by_the_url_and_cancel_ends_it_without_data()
    {
        var (session, server) = await OpenAsync();
        await using var _ = server;
        await using var __ = session;

        await session.SendAsync(new Navigate(Id, new NavigationId(2), server.Url("/files/archive.zip")));
        var started = await session.ReadUntilAsync<DownloadStarted>();
        Assert.Equal(("archive.zip", "application/zip"), (started.SuggestedFileName, started.MimeType));

        await session.SendAsync(new CancelDownload(Id, started.Download));
        var messages = await session.SyncAsync();

        Assert.DoesNotContain(messages, m => m is DownloadData or NavigationCommitted);
        Assert.Equal(new DownloadFinished(Id, started.Download, true, "Cancelled."), messages.OfType<DownloadFinished>().Single());
        await AssertPageStaysAsync(session);
    }

    [Theory]
    [InlineData(10, "export.csv", "text/csv", "a;b\n1;2\n")]
    [InlineData(50, "download", "text/plain", "hello data")]
    [InlineData(90, "made.txt", "text/plain", "made by script")]
    public async Task A_link_with_download_saves_its_same_origin_data_or_blob_url(float y, string name, string type, string content)
    {
        var (session, server) = await OpenAsync();
        await using var _ = server;
        await using var __ = session;

        await session.ClickAsync(20, y, 1000);
        var started = await session.ReadUntilAsync<DownloadStarted>();

        Assert.Equal((name, type), (started.SuggestedFileName, started.MimeType));
        Assert.Equal(content, Encoding.UTF8.GetString(await AcceptAsync(session, started)));
        Assert.DoesNotContain(await session.SyncAsync(), m => m is NavigationStarted or LinkClicked);
        await AssertPageStaysAsync(session);
    }

    [Fact]
    public async Task A_blob_url_is_fetchable_until_revoked()
    {
        var (session, server) = await OpenAsync();
        await using var _ = server;
        await using var __ = session;

        await session.SendAsync(new EvaluateScript(Id, 5, """
            (() => {
              const url = URL.createObjectURL(new Blob([new Uint8Array([104, 105])], { type: 'text/plain' }));
              return fetch(url).then(r => r.text()).then(before => {
                URL.revokeObjectURL(url);
                return fetch(url).then(() => 'loaded', e => e.name)
                  .then(after => [url.startsWith('blob:' + location.origin + '/'), before, after].join(' '));
              });
            })()
            """, true, true, null));
        var result = await session.ReadUntilAsync<ScriptEvaluated>(m => m.RequestId == 5);

        Assert.Equal("\"true hi TypeError\"", result.Result?.Json);
    }

    [Fact]
    public void Cancel_between_two_chunks_stops_the_transfer()
    {
        var sent = new List<EngineMessage>();
        var loop = new ManualContext();
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(loop);
        try
        {
            var downloads = new PageDownloads(Id, sent.Add);
            var id = downloads.Start("https://example.test/big", "big", "application/octet-stream", Big);
            downloads.Accept(id);
            loop.RunOne();
            downloads.Cancel(id);
            loop.RunAll();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        Assert.Collection(sent,
            message => Assert.IsType<DownloadStarted>(message),
            message => Assert.Equal(64 * 1024, Assert.IsType<DownloadData>(message).Chunk.Length),
            message => Assert.Equal((true, "Cancelled."), (((DownloadFinished)message).Failed, ((DownloadFinished)message).Reason)));
    }

    [Theory]
    [InlineData("attachment; filename=\"a b.txt\"", null, "https://x.test/f", "a b.txt")]
    [InlineData("attachment; filename*=UTF-8''%E2%82%AC%20rates.csv; filename=\"rates.csv\"", null, "https://x.test/f", "€ rates.csv")]
    [InlineData("attachment; filename=\"..\\\\..\\\\evil:name?.exe\"", null, "https://x.test/f", "evil_name_.exe")]
    [InlineData("attachment", "given.txt", "https://x.test/path/file%20name.pdf", "given.txt")]
    [InlineData(null, null, "https://x.test/path/file%20name.pdf", "file name.pdf")]
    [InlineData(null, "CON.txt", "https://x.test/", "_CON.txt")]
    [InlineData(null, " ..", "data:text/plain,x", "download")]
    public void The_file_name_comes_from_content_disposition_the_attribute_or_the_url_and_is_sanitised(string? header, string? requested,
        string url, string expected)
    {
        Url.TryParse(url, null, out var parsed);

        Assert.Equal(expected, DownloadFileName.Choose(header, requested, parsed!));
    }

    [Theory]
    [InlineData("application/zip", true)]
    [InlineData("application/pdf", true)]
    [InlineData("application/octet-stream", true)]
    [InlineData("text/html", false)]
    [InlineData("text/plain", false)]
    [InlineData("image/png", false)]
    [InlineData(null, false)]
    public void Content_types_a_browser_neither_renders_nor_shows_are_downloads(string? type, bool download) =>
        Assert.Equal(download, BrowsingContext.IsDownloadType(type));

    private sealed class ManualContext : SynchronizationContext
    {
        private readonly Queue<(SendOrPostCallback Callback, object? State)> _work = new();

        public override void Post(SendOrPostCallback d, object? state) => _work.Enqueue((d, state));

        public void RunOne()
        {
            var (callback, state) = _work.Dequeue();
            callback(state);
        }

        public void RunAll()
        {
            while (_work.Count > 0)
            {
                RunOne();
            }
        }
    }
}
