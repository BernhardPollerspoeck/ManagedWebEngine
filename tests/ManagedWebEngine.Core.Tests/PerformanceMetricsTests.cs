using System.Diagnostics;
using ManagedWebEngine.Contracts.Tests.Net;
using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;
using ManagedWebEngine.Net.HttpClient;
using ManagedWebEngine.Script.IL;
using ManagedWebEngine.Script.Jint;
using static ManagedWebEngine.Core.Tests.TextSelectionTests;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// The page's performance and memory figures on request (#1326, <see cref="GetPerformanceMetrics"/>) with the real
/// implementations: long tasks with their kind and script, the frame rate of an animation, the page's content and the process.
/// </summary>
public sealed class PerformanceMetricsTests
{
    private static readonly PageId Id = TextSelectionTests.Page;

    [Theory]
    [InlineData("jint")]
    [InlineData("il")]
    public async Task A_busy_click_handler_is_one_long_script_task_with_its_script_url(string engine)
    {
        await using var server = LocalHttpServer.Respond(request => request.Target switch
        {
            "/app.js" => LocalHttpServer.Response("HTTP/1.1 200 OK",
                "document.getElementById('box').addEventListener('click', () => { const end = performance.now() + 200; while (performance.now() < end) {} });",
                ("Content-Type", "text/javascript")),
            _ => LocalHttpServer.Response("HTTP/1.1 200 OK",
                "<!DOCTYPE html><body style=margin:0><div id=box style=width:100px;height:100px>box</div><script src=/app.js></script>",
                ("Content-Type", "text/html")),
        });
        await using var session = await Session.OpenAsync(string.Empty, new HttpClientTransport(), server.Url("/page"),
            engine == "il" ? new ILScriptEngine() : new JintScriptEngine());
        var before = await MetricsAsync(session, 1);

        await session.ClickAsync(20, 20, 1000);
        var after = await MetricsAsync(session, 2);

        // The handler's work is one long task, the only new one that ran script. On a loaded machine another task of the page
        // without script (the metrics request, the press) can take more than 50 ms of wall time too, and then counts as long.
        var added = after.LongTasks.Where(t => t.Id > before.LongTasks.Select(b => b.Id).DefaultIfEmpty().Max()).ToList();
        var task = Assert.Single(added, t => t.Kind == LongTaskKind.Script);
        Assert.All(added.Where(t => t != task), t => Assert.Equal("", t.Source));
        Assert.Equal(server.Url("/app.js"), task.Source);
        Assert.InRange(task.DurationMs, 195, 5000);
        Assert.InRange(task.ScriptMs, 195, task.DurationMs);
        Assert.Contains(after.LongestTasks, t => t.Id == task.Id);
        Assert.True(after.RestyledElements > 0);
        Assert.Contains(after.FullStyleRecalcs, r => r.Reason == StyleRecalcReasons.Initial);
        Assert.InRange(task.StartMs, before.Counters.TimestampMs, after.Counters.TimestampMs);
        Assert.True(after.Counters.ScriptMs - before.Counters.ScriptMs >= 195);
        Assert.True(after.Counters.TaskMs - before.Counters.TaskMs >= 195);
        Assert.True(after.Counters.TaskMs >= after.Counters.ScriptMs);
    }

    [Theory]
    [InlineData("jint")]
    [InlineData("il")]
    public async Task The_first_layout_of_a_document_is_a_task_of_its_own_not_the_one_of_its_scripts(string engine)
    {
        // #1649: the task that styles the new document and runs its parser-blocking scripts ends before the first layout, so
        // style and layout of a large page are no one long task. The busy inline script makes that task long, so it is kept.
        await using var server = LocalHttpServer.Respond(_ => LocalHttpServer.Response("HTTP/1.1 200 OK",
            "<!DOCTYPE html><body style=margin:0><div style=width:100px;height:100px>box</div>"
            + "<script>const end = performance.now() + 200; while (performance.now() < end) {}</script>",
            ("Content-Type", "text/html")));
        await using var session = await Session.OpenAsync(string.Empty, new HttpClientTransport(), server.Url("/page"),
            engine == "il" ? new ILScriptEngine() : new JintScriptEngine());

        var metrics = await MetricsAsync(session, 1);

        // Its kind is Script, or Other where the first realm of the own engine compiles longer than the script runs.
        var scripts = Assert.Single(metrics.LongTasks, t => t.ScriptMs >= 195);
        Assert.Equal(server.Url("/page"), scripts.Source);
        Assert.True(scripts.ScriptMs <= scripts.DurationMs);
        Assert.Equal(0, scripts.LayoutMs);
        Assert.True(metrics.Counters.Layouts >= 1);
    }

    [Fact]
    public async Task The_first_style_of_a_document_is_a_task_of_its_own_not_the_one_that_parsed_its_sheets()
    {
        // #1649: the task that parses the document's inline sheets ends before its first style (the Initial recalculation).
        // The sheet of 10000 rules makes that parse a long task far over 50 ms (about 1.1 s in a Debug build on the agent container); its few elements keep the style short.
        var sheet = string.Concat(Enumerable.Range(0, 10000).Select(i => $".r{i} > p + span:hover {{ color: rgb({i % 256}, 0, 0); margin: {i % 7}px 2px }}\n"));
        await using var server = LocalHttpServer.Respond(_ => LocalHttpServer.Response("HTTP/1.1 200 OK",
            $"<!DOCTYPE html><style>{sheet}</style><body style=margin:0><div style=width:100px;height:100px>box</div>",
            ("Content-Type", "text/html")));
        await using var session = await Session.OpenAsync(string.Empty, new HttpClientTransport(), server.Url("/page"));

        var metrics = await MetricsAsync(session, 1);

        var parse = Assert.Single(metrics.LongTasks, t => t.Kind == LongTaskKind.Parse);
        Assert.Equal(0, parse.StyleMs);
        Assert.Equal(StyleRecalcReasons.None, parse.FullStyleRecalcReasons);
        Assert.Contains(metrics.FullStyleRecalcs, r => r.Reason == StyleRecalcReasons.Initial);
    }

    [Fact]
    public async Task A_running_animation_frame_loop_gives_about_the_engine_frame_rate()
    {
        await using var session = await Session.OpenAsync("""
            <!DOCTYPE html><div id=box style="width:50px;height:50px;background:red"></div>
            <script>
              let n = 0;
              function step() { document.getElementById('box').style.width = (50 + (++n % 50)) + 'px'; requestAnimationFrame(step); }
              requestAnimationFrame(step);
            </script>
            """, scripts: true);
        var first = await MetricsAsync(session, 1);
        var clock = Stopwatch.StartNew();
        var received = 0;
        await session.ReadUntilAsync<FrameReady>(_ => ++received > 0 && clock.Elapsed > TimeSpan.FromSeconds(1));
        var second = await MetricsAsync(session, 2);

        // The engine renders an animation as fast as the host takes the frames: the frames it counts are those the host got.
        var seconds = (second.Counters.TimestampMs - first.Counters.TimestampMs) / 1000d;
        var fps = (second.Counters.Frames - first.Counters.Frames) / seconds;
        Assert.InRange(fps, received / seconds * 0.9, received / seconds * 1.1 + 2);
        Assert.True(fps > 10);
        Assert.True(second.Counters.Layouts > first.Counters.Layouts);
        Assert.True(second.Counters.StyleRecalcs > first.Counters.StyleRecalcs);
        Assert.True(second.Counters.ScriptMs > first.Counters.ScriptMs);
        Assert.True(second.LastFrame.LayoutMs > 0);
    }

    [Fact]
    public async Task Documents_nodes_and_listeners_match_the_page()
    {
        // Top document: the document, its doctype, html, head, body, div, iframe, script and the script's text: 9 nodes. The
        // iframe's document: the document, html, head, body, p and its text: 6 nodes.
        await using var session = await Session.OpenAsync(
            "<!DOCTYPE html><html><head></head><body><div id=a></div><iframe srcdoc=\"<p>x</p>\"></iframe><script>"
            + "var f = () => {};</script></body></html>", scripts: true);
        await session.SyncAsync();
        var before = await MetricsAsync(session, 1);

        // Three listeners more: on the div, the window and the document; the same function twice on the div counts once.
        await session.SendAsync(new EvaluateScript(Id, 2, "document.getElementById('a').addEventListener('click', f);"
            + "document.getElementById('a').addEventListener('click', f); window.addEventListener('resize', f);"
            + "document.addEventListener('x', f); document.body.appendChild(document.createElement('span')); 1", true, false, null));
        await session.ReadUntilAsync<ScriptEvaluated>(m => m.RequestId == 2);
        var metrics = await MetricsAsync(session, 3);

        // One listener is the engine's own: the script bindings' resize listener of matchMedia on the window of a document whose
        // scripts ran (the iframe's document runs none, so its window has none).
        Assert.Equal(new PageContentCounts(2, 15, 1, 0, 0, 0, 0, 0), before.Content);
        Assert.Equal(new PageContentCounts(2, 16, 4, 0, 0, 0, 0, 0), metrics.Content);
        Assert.True(metrics.Process.WorkingSetBytes > 0);
        Assert.True(metrics.Process.ManagedHeapBytes > 0);
        Assert.True(metrics.Process.TotalAllocatedBytes >= metrics.Process.ManagedHeapBytes / 2);
        Assert.True(metrics.Counters.Frames > 0);
    }

    [Fact]
    public async Task Typing_into_a_textarea_gives_the_key_latency_of_the_engine_and_of_the_host()
    {
        await using var session = await Session.OpenAsync(
            "<!DOCTYPE html><body style=margin:0><textarea style=width:300px;height:100px></textarea>", scripts: true);
        // Unnumbered input (Sequence 0, as headless hosts send it) is not measured.
        await session.ClickAsync(50, 50, 1000);

        await session.SendAsync(new TextInput(Id, "a") { Sequence = 5 });
        var frame = await session.ReadUntilAsync<FrameReady>(f => f.InputSequence == 5 && f.InputReceivedUs > 0);
        Assert.True(frame.ReadyUs >= frame.InputReceivedUs);
        await session.SendAsync(new FramePresented(Id, frame.FrameId, 5, 3.5f));
        var metrics = await MetricsAsync(session, 1);

        var latency = Assert.Single(metrics.InputLatencies);
        Assert.Equal(InputKind.Key, latency.Kind);
        Assert.Equal(1, latency.Engine.Count);
        Assert.Equal((frame.ReadyUs - frame.InputReceivedUs) / 1000f, latency.Engine.MaxMs, 0.01f);
        Assert.Equal(latency.Engine.MaxMs, latency.Engine.P50Ms);
        Assert.Equal(new LatencyStats(1, 3.5f, 3.5f, 3.5f), latency.Host);
    }

    [Fact]
    public void The_latency_window_gives_p50_p95_and_max_per_kind_and_the_host_part_of_the_frames_a_drawing_showed()
    {
        var performance = new PagePerformance();
        var ticksPerMs = Stopwatch.Frequency / 1000;
        for (var i = 1; i <= 20; i++)
        {
            performance.Input(InputKind.Wheel, i, 1000 * ticksPerMs);
            Assert.Equal(1000 * ticksPerMs, performance.FrameInputs((1000 + i) * ticksPerMs));
        }

        // A key that changed nothing on screen has no frame and no sample; a later frame without input counts nothing.
        performance.Input(InputKind.Key, 21, 5000 * ticksPerMs);
        performance.DropInputs();
        Assert.Equal(0, performance.FrameInputs(6000 * ticksPerMs));
        Assert.Equal(21, performance.InputSequence);

        // One drawing showed all twenty frames (the host skipped the others): one host sample.
        performance.Presented(20, 2.5f);
        var latency = Assert.Single(performance.InputLatencies());
        Assert.Equal(InputKind.Wheel, latency.Kind);
        Assert.Equal(20, latency.Engine.Count);
        Assert.Equal(10, latency.Engine.P50Ms, 0.001f);
        Assert.Equal(19, latency.Engine.P95Ms, 0.001f);
        Assert.Equal(20, latency.Engine.MaxMs, 0.001f);
        Assert.Equal(new LatencyStats(1, 2.5f, 2.5f, 2.5f), latency.Host);

        // The window keeps the last samples only.
        for (var i = 0; i < PagePerformance.LatencySamples; i++)
        {
            performance.Input(InputKind.Wheel, 100 + i, 0 + ticksPerMs);
            performance.FrameInputs(2 * ticksPerMs);
        }

        Assert.Equal(new LatencyStats(PagePerformance.LatencySamples, 1, 1, 1), Assert.Single(performance.InputLatencies()).Engine);
    }

    [Fact]
    public void A_long_task_splits_script_style_and_layout_and_names_its_full_style_recalculations()
    {
        var performance = new PagePerformance();
        var ticksPerMs = Stopwatch.Frequency / 1000;
        performance.AddScript(40 * ticksPerMs, "http://example.test/app.js");
        performance.AddStyleUpdate(new StyleUpdateStats(300, FullStyleCause.Insertion));
        performance.AddStyle(TimeSpan.FromMilliseconds(15));
        performance.AddStyleUpdate(new StyleUpdateStats(12, FullStyleCause.None));
        performance.AddStyleUpdate(new StyleUpdateStats(300, FullStyleCause.StyleSheets | FullStyleCause.Viewport));
        performance.AddLayout(TimeSpan.FromMilliseconds(5), TimeSpan.FromMilliseconds(30), laidOut: true);
        performance.EndTask(1000 * ticksPerMs, 1100 * ticksPerMs, 0, touchedInCallback: true);

        var task = Assert.Single(performance.LongTasks());
        Assert.Equal(LongTaskKind.StyleLayout, task.Kind);
        Assert.Equal(100, task.DurationMs, 0.01f);
        Assert.Equal(40, task.ScriptMs, 0.01f);
        Assert.Equal(20, task.StyleMs, 0.01f);
        Assert.Equal(30, task.LayoutMs, 0.01f);
        Assert.Equal(612, task.RestyledElements);
        Assert.Equal(2, task.FullStyleRecalcs);
        Assert.Equal(StyleRecalcReasons.Insertion | StyleRecalcReasons.StyleSheets | StyleRecalcReasons.Viewport, task.FullStyleRecalcReasons);
        Assert.Equal(612, performance.RestyledElements);
        Assert.Equal([new(StyleRecalcReasons.StyleSheets, 1), new(StyleRecalcReasons.Viewport, 1), new FullStyleRecalcCount(StyleRecalcReasons.Insertion, 1)],
            performance.FullStyleRecalcs());

        // The next task starts with nothing of this one.
        performance.AddScript(60 * ticksPerMs, null);
        performance.EndTask(2000 * ticksPerMs, 2060 * ticksPerMs, 0, touchedInCallback: true);
        var next = performance.LongTasks()[^1];
        Assert.Equal((LongTaskKind.Script, 0f, 0f, 0L, 0, StyleRecalcReasons.None),
            (next.Kind, next.StyleMs, next.LayoutMs, next.RestyledElements, next.FullStyleRecalcs, next.FullStyleRecalcReasons));
    }

    [Fact]
    public void The_dom_s_causes_and_the_contract_s_reasons_of_a_full_style_recalculation_have_the_same_bits()
    {
        // PagePerformance casts one into the other (#1613).
        Assert.Equal(Enum.GetNames<FullStyleCause>(), Enum.GetNames<StyleRecalcReasons>());
        Assert.Equal(Enum.GetValues<FullStyleCause>().Select(c => (int)c), Enum.GetValues<StyleRecalcReasons>().Select(r => (int)r));
        Assert.All(Enum.GetValues<StyleRecalcReasons>().Skip(1), (reason, i) => Assert.Equal(1 << i, (int)reason));
    }

    [Fact]
    public void The_page_keeps_its_longest_tasks_beside_the_latest_ones()
    {
        var performance = new PagePerformance();
        var ticksPerMs = Stopwatch.Frequency / 1000;
        // Long tasks of 51 to 150 ms in a mixed order (37 and 100 have no common divisor), then one more of 131 ms, as long as
        // the shortest kept one: the older of the two stays.
        int[] durations = [.. Enumerable.Range(0, 100).Select(d => (d * 37) % 100 + 51), 131];
        var start = 0L;
        foreach (var duration in durations)
        {
            performance.Touch();
            performance.EndTask(start, start, duration * ticksPerMs, touchedInCallback: false);
            start += 1000 * ticksPerMs;
        }

        Assert.Equal(PagePerformance.MaxLongTasks, performance.LongTasks().Length);
        Assert.Equal(durations.Length, performance.LongTasks()[^1].Id);
        var longest = performance.LongestTasks();
        Assert.Equal([.. Enumerable.Range(0, PagePerformance.MaxLongestTasks).Select(i => 150 - i)], longest.Select(t => (int)Math.Round(t.DurationMs)));
        Assert.DoesNotContain(longest, t => t.Id == durations.Length);
    }

    private static async Task<PerformanceMetricsReported> MetricsAsync(Session session, long request)
    {
        await session.SendAsync(new GetPerformanceMetrics(Id, request));
        return await session.ReadUntilAsync<PerformanceMetricsReported>(m => m.RequestId == request);
    }
}
