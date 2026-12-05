using System.Net;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Net.HttpClient;
using ManagedWebEngine.Script.Jint;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// EventSource (#1247) against a local Kestrel server that streams its events over time: the fields of the stream (comments,
/// event, data on several lines, id, retry, an event split across chunks, CRLF), the reconnect with Last-Event-ID after the
/// server closed the stream, a stream that stays open while its events arrive, in a worker too, and CORS from another origin
/// (127.0.0.1 and localhost are two origins on the same server).
/// </summary>
public sealed class EventSourceTests : IAsyncDisposable
{
    private WebApplication? _app;

    [Fact]
    public async Task Event_source_parses_the_stream_as_it_arrives_reconnects_with_the_last_event_id_and_follows_cors()
    {
        var port = await StartAsync();
        await using var connection = InProcessEngine.Start(Fakes.Services() with
        {
            Http = new HttpClientTransport(),
            Html = new AngleSharpHtmlParser(),
            Script = new JintScriptEngine(),
        });
        var token = TestContext.Current.CancellationToken;
        var log = new List<string>();

        await connection.SendAsync(new CreatePage(new PageId(1), 400, 300, 1), token);
        await connection.SendAsync(new Navigate(new PageId(1), new NavigationId(1), $"http://127.0.0.1:{port}/page"), token);
        await BroadcastChannelTests.ReadUntil(connection, log, m => m.Text == "done", token);

        Assert.Equal([
            "1: state 0 true false",
            "1: open 1",
            "1: message \"one\"  true",
            "1: ping \"two\\nlines\" 7",
            "1: message \"three\" 7 true",
            "1: error 0",
            "1: open 1",
            "1: message \"last-event-id=7 accept=text/event-stream\" 7 true",
            "1: closed 2",
            "1: worker from the worker 1",
            "1: cors error 0",
            "1: cors allowed true",
        ], log);
    }

    private async Task<int> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
        _app = builder.Build();
        _app.Run(async context =>
        {
            var request = context.Request;
            var response = context.Response;
            async Task Send(string text)
            {
                await response.WriteAsync(text);
                await response.Body.FlushAsync();
            }

            switch (request.Path.Value)
            {
                case "/page":
                    response.ContentType = "text/html; charset=utf-8";
                    await response.WriteAsync("<!DOCTYPE html><script>" + Page.Replace("PORT", request.Host.Port.ToString()) + "</script>");
                    return;
                case "/worker.js":
                    response.ContentType = "text/javascript";
                    await response.WriteAsync("""
                        const es = new EventSource('/events-open');
                        es.onmessage = (e) => { postMessage(e.data + ' ' + es.readyState); es.close(); };
                        """);
                    return;
                case "/events":
                    response.ContentType = "text/event-stream";
                    if (request.Headers.TryGetValue("Last-Event-ID", out var lastEventId))
                    {
                        // The reconnect: stays open until the page closes it.
                        await Send($"data: last-event-id={lastEventId} accept={request.Headers.Accept}\n\n");
                        await WaitForClose(context);
                        return;
                    }

                    await Send(": a comment\ndata: one\n\n");
                    await Task.Delay(100);
                    await Send("event: ping\ndata: two\ndata: lines\nid: 7\n\n");
                    await Task.Delay(100);
                    await Send("data: thr");
                    await Task.Delay(100);
                    await Send("ee\r\n\r\nretry: 50\n\ndata: never dispatched\n");
                    return;
                case "/events-open":
                    response.ContentType = "text/event-stream";
                    await Send("data: from the worker\n\n");
                    await WaitForClose(context);
                    return;
                case "/events-cors":
                    response.ContentType = "text/event-stream";
                    if (request.Query.ContainsKey("allow"))
                    {
                        response.Headers.AccessControlAllowOrigin = request.Headers.Origin.ToString();
                        response.Headers.AccessControlAllowCredentials = "true";
                        await Send("data: allowed\n\n");
                        await WaitForClose(context);
                        return;
                    }

                    await Send("data: not for other origins\n\n");
                    return;
                default:
                    response.StatusCode = 404;
                    return;
            }
        });
        await _app.StartAsync(TestContext.Current.CancellationToken);
        return new Uri(_app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First()).Port;
    }

    private static async Task WaitForClose(HttpContext context)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(30), context.RequestAborted);
        }
        catch (OperationCanceledException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.DisposeAsync();
        }
    }

    private const string Page = """
        const log = (text) => console.log(text);
        const es = new EventSource('/events');
        log('state ' + es.readyState + ' ' + es.url.endsWith('/events') + ' ' + es.withCredentials);
        es.onopen = () => log('open ' + es.readyState);
        es.addEventListener('ping', (e) => log('ping ' + JSON.stringify(e.data) + ' ' + e.lastEventId));
        es.onerror = () => log('error ' + es.readyState);
        es.onmessage = (e) => {
          log('message ' + JSON.stringify(e.data) + ' ' + e.lastEventId + ' ' + (e.origin === location.origin));
          if (e.data.startsWith('last-event-id')) {
            es.close();
            log('closed ' + es.readyState);
            const worker = new Worker('/worker.js');
            worker.onmessage = (m) => { log('worker ' + m.data); cors(); };
          }
        };
        function cors() {
          const blocked = new EventSource('http://localhost:PORT/events-cors');
          blocked.onmessage = (e) => log('cors leaked ' + e.data);
          blocked.onerror = () => {
            log('cors error ' + blocked.readyState);
            blocked.close();
            const allowed = new EventSource('http://localhost:PORT/events-cors?allow', { withCredentials: true });
            allowed.onmessage = (e) => { log('cors ' + e.data + ' ' + allowed.withCredentials); allowed.close(); log('done'); };
          };
        }
        """;
}
