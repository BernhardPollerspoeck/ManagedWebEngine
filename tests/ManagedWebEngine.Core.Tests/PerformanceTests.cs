using ManagedWebEngine.Contracts.Tests.Net;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Net.HttpClient;
using ManagedWebEngine.Script.Jint;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// User Timing and the Performance Timeline (#1288) on a real page of a local server: the same checks run in the window and
/// in a dedicated worker (mark, measure in every argument form, getEntries*, clear*, PerformanceObserver buffered and not,
/// disconnect, takeRecords, its callback as a task, and the errors); each realm logs what it saw.
/// </summary>
public sealed class PerformanceTests
{
    private const string Checks = """
        async function checks(log, window) {
          const names = (list) => list.map((e) => e.entryType + ':' + e.name).join(',');
          const err = (f) => { try { f(); return 'none'; } catch (e) { return e.name; } };
          const span = (e) => e.startTime + '+' + e.duration;

          log('origin', typeof performance.timeOrigin, performance.toJSON().timeOrigin === performance.timeOrigin,
            performance instanceof Performance, Object.prototype.toString.call(performance));
          const a = performance.mark('a', { startTime: 10, detail: { x: [1] } });
          log('mark', a instanceof PerformanceMark, a instanceof PerformanceEntry, a.entryType, a.name, a.startTime, a.duration,
            JSON.stringify(a.detail), a.detail === a.detail, JSON.stringify(a.toJSON()));
          const detail = { y: 1 };
          const b = performance.mark('b', { startTime: 30, detail });
          log('clone', b.detail !== detail, b.detail.y);
          const c = performance.mark('c');
          log('now', c.startTime > 0 && c.startTime <= performance.now(), String(c.detail));
          const free = new PerformanceMark('free', { startTime: 5 });
          log('constructed', free.startTime, free.entryType, performance.getEntriesByName('free').length);
          log('illegal', err(() => new PerformanceEntry()), err(() => new PerformanceMeasure()), err(() => new Performance()));

          log('measure', span(performance.measure('m1', 'a', 'b')), span(performance.measure('m2', { start: 'a', end: 40 })),
            span(performance.measure('m3', { start: 12, duration: 3 })), span(performance.measure('m4', { duration: 5, end: 'b' })),
            span(performance.measure('m5', undefined, 'b')));
          // An open end is the current time: between performance.now() before and after the call. Not duration > 0: a
          // worker's clock starts with the worker, so its now() may still be below mark a's 10 and the duration negative.
          const before = performance.now();
          const m6 = performance.measure('m6', 'a');
          const m7 = performance.measure('m7');
          const after = performance.now();
          const endsNow = (m, start) => before - start <= m.duration && m.duration <= after - start;
          const m8 = performance.measure('m8', { start: 'a', end: 'b', detail: [1, 2] });
          log('open', m6.startTime, endsNow(m6, 10), m7.startTime, endsNow(m7, 0), JSON.stringify(m8.detail),
            m8 instanceof PerformanceMeasure, m8.entryType);
          log('errors', err(() => performance.measure('x', 'nope')), err(() => performance.measure('x', 'a', 'nope')),
            err(() => performance.mark('x', { startTime: -1 })), err(() => new PerformanceMark('x', { startTime: -1 })),
            err(() => performance.measure('x', { start: -1, end: 'a' })), err(() => performance.measure('x', { start: 'a' }, 'b')),
            err(() => performance.measure('x', { detail: 1 })), err(() => performance.measure('x', { start: 1, end: 2, duration: 1 })),
            err(() => performance.mark('x', { detail: () => 1 })));
          log('timing name', err(() => performance.mark('navigationStart')));
          performance.clearMarks('navigationStart');
          performance.clearMarks('c');

          log('entries', names(performance.getEntries()));
          log('by type', names(performance.getEntriesByType('mark')), performance.getEntriesByType('paint').length);
          log('by name', names(performance.getEntriesByName('m1')), performance.getEntriesByName('a', 'measure').length);
          performance.clearMarks('a');
          performance.clearMeasures('m1');
          log('cleared one', names(performance.getEntriesByType('mark')), performance.getEntriesByType('measure').length);
          performance.clearMarks();
          performance.clearMeasures();
          log('cleared all', performance.getEntries().length);

          log('supported', PerformanceObserver.supportedEntryTypes.join(), Object.isFrozen(PerformanceObserver.supportedEntryTypes));
          performance.mark('early');
          const seen = [];
          let plainDone;
          const plainSeen = new Promise((ok) => { plainDone = ok; });
          const buffered = new PerformanceObserver((list, observer) => {
            seen.push('buffered ' + names(list.getEntries()) + ' ' + (observer === buffered) + ' ' + (list instanceof PerformanceObserverEntryList));
          });
          buffered.observe({ type: 'mark', buffered: true });
          buffered.observe({ type: 'mark', buffered: true });
          const plain = new PerformanceObserver((list) => {
            seen.push('plain ' + names(list.getEntries()) + ' ' + names(list.getEntriesByType('measure')) + ' ' + names(list.getEntriesByName('late')));
            plainDone();
          });
          plain.observe({ entryTypes: ['mark', 'measure', 'paint'] });
          performance.mark('late');
          performance.measure('span', 'early', 'late');
          log('sync', seen.length);
          await Promise.resolve();
          log('microtask', seen.length);
          await plainSeen;
          log('task', seen.join(' | '));

          buffered.disconnect();
          plain.observe({ entryTypes: ['mark'] });
          performance.mark('taken');
          log('take', names(plain.takeRecords()), plain.takeRecords().length);
          plain.disconnect();
          let lastDone;
          const lastSeen = new Promise((ok) => { lastDone = ok; });
          const last = new PerformanceObserver((list) => lastDone(names(list.getEntries())));
          last.observe({ type: 'mark' });
          performance.mark('after');
          log('disconnected', await lastSeen, seen.length);
          log('observer errors', err(() => new PerformanceObserver()), err(() => last.observe({})),
            err(() => last.observe({ entryTypes: ['mark'] })), err(() => last.observe({ type: 'mark', entryTypes: ['mark'] })));
          last.disconnect();
        }
        """;

    [Fact]
    public async Task User_timing_and_the_observer_work_in_a_window_and_in_a_worker()
    {
        var log = await Run();

        string[] Expected(string realm, bool window) =>
        [
            "origin number true true [object Performance]",
            "mark true true mark a 10 0 {\"x\":[1]} true {\"name\":\"a\",\"entryType\":\"mark\",\"startTime\":10,\"duration\":0}",
            "clone true 1",
            "now true null",
            "constructed 5 mark 0",
            "illegal TypeError TypeError TypeError",
            "measure 10+20 10+30 12+3 25+5 0+30",
            "open 10 true 0 true [1,2] true measure",
            "errors SyntaxError SyntaxError TypeError TypeError TypeError TypeError TypeError TypeError DataCloneError",
            "timing name " + (window ? "SyntaxError" : "none"),
            "entries measure:m5,measure:m7,mark:a,measure:m1,measure:m2,measure:m6,measure:m8,measure:m3,measure:m4,mark:b",
            "by type mark:a,mark:b 0",
            "by name measure:m1 0",
            "cleared one mark:b 7",
            "cleared all 0",
            "supported mark,measure true",
            "sync 0",
            "microtask 0",
            "task buffered mark:early,mark:late true true | plain measure:span,mark:late measure:span mark:late",
            "take mark:taken 0",
            "disconnected mark:after 2",
            "observer errors TypeError TypeError InvalidModificationError TypeError",
        ];

        Assert.Equal([
            .. Expected("window", window: true).Select(line => "window " + line),
            .. Expected("worker", window: false).Select(line => "worker " + line),
            "worker origin true true",
        ], log);
    }

    private static async Task<List<string>> Run()
    {
        var page = "<!DOCTYPE html><script>" + Checks + """
            (async () => {
              try {
                const own = [];
                await checks((...a) => own.push(a.join(' ')), true);
                for (const line of own) console.log('window ' + line);
                const worker = new Worker('/worker.js');
                const got = await new Promise((ok) => { worker.onmessage = (e) => ok(e.data); });
                for (const line of got.lines) console.log('worker ' + line);
                console.log('worker origin ' + (got.origin > performance.timeOrigin) + ' ' + (got.now < performance.now()));
              } catch (e) { console.log('failed ' + (e && e.name) + ' ' + (e && e.message)); }
              console.log('end');
            })();
            </script>
            """;
        var worker = Checks + """
            (async () => {
              const own = [];
              try { await checks((...a) => own.push(a.join(' ')), false); } catch (e) { own.push('failed ' + e.name + ' ' + e.message); }
              postMessage({ lines: own, origin: performance.timeOrigin, now: performance.now() });
            })();
            """;
        await using var server = LocalHttpServer.Respond(request => request.Target == "/worker.js"
            ? LocalHttpServer.Response("HTTP/1.1 200 OK", worker, ("Content-Type", "text/javascript"))
            : LocalHttpServer.Response("HTTP/1.1 200 OK", page, ("Content-Type", "text/html; charset=utf-8")));
        await using var connection = InProcessEngine.Start(Fakes.Services() with
        {
            Http = new HttpClientTransport(),
            Html = new AngleSharpHtmlParser(),
            Script = new JintScriptEngine(),
        });
        return await Collect(connection, server.Url("/"));
    }

    /// <summary>Opens <paramref name="url"/> and collects the page's console lines until it logs "end".</summary>
    private static async Task<List<string>> Collect(IEngineConnection connection, string url)
    {
        var token = TestContext.Current.CancellationToken;
        await connection.SendAsync(new CreatePage(new PageId(1), 400, 300, 1), token);
        await connection.SendAsync(new Navigate(new PageId(1), new NavigationId(1), url), token);
        var log = new List<string>();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        try
        {
            await foreach (var message in connection.ReadMessagesAsync(timeout.Token))
            {
                Assert.IsNotType<EngineFault>(message);
                switch (message)
                {
                    case FrameReady frame:
                        await connection.SendAsync(new FrameAck(frame.Page, frame.FrameId), token);
                        break;
                    case ConsoleMessage console when console.Text == "end":
                        return log;
                    case ConsoleMessage console:
                        log.Add(console.Text);
                        break;
                }
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
        }

        throw new TimeoutException("The page did not finish: " + string.Join(" | ", log));
    }
}
