using System.Text.Json.Nodes;
using ManagedWebEngine.Host;

namespace ManagedWebEngine.Cdp;

/// <summary>
/// The Performance and Memory domains of one page target (#1330), on the engine's snapshot of the page's figures
/// (<see cref="GetPerformanceMetrics"/>, contracts.md 9.91): <c>Performance.getMetrics</c> with Chrome's metric names where the
/// engine has the figure, and <c>Memory.getDOMCounters</c>. Each command asks the engine for a snapshot and awaits the answer
/// by its RequestId. State is guarded by the browser's lock.
/// </summary>
internal sealed class CdpPerformance(CdpBrowser browser, CdpTarget target)
{
    private readonly Dictionary<long, TaskCompletionSource<PerformanceMetricsReported>> _snapshots = [];

    /// <summary>
    /// Performance.getMetrics: Timestamp and the durations in seconds; Documents and Frames are the page's documents (frames
    /// included); JSHeapUsedSize and JSHeapTotalSize are the managed heap of the engine's process (the script engine has no
    /// heap of its own). Not Chrome's, appended after its names: PaintDuration and RasterDuration (cumulative, in seconds, like
    /// LayoutDuration), FrameCount (frames delivered to the host; Chrome's "Frames" are documents) and CompositedFrameCount
    /// (those composited from the last display list without the paint phase).
    /// </summary>
    public async Task<JsonObject> GetMetricsAsync()
    {
        var snapshot = await SnapshotAsync().ConfigureAwait(false);
        var counters = snapshot.Counters;
        var content = snapshot.Content;
        var metrics = new JsonArray
        {
            Metric("Timestamp", counters.TimestampMs / 1000.0),
            Metric("Documents", content.Documents),
            Metric("Frames", content.Documents),
            Metric("JSEventListeners", content.EventListeners),
            Metric("Nodes", content.DomNodes),
            Metric("LayoutCount", counters.Layouts),
            Metric("RecalcStyleCount", counters.StyleRecalcs),
            Metric("LayoutDuration", counters.LayoutMs / 1000.0),
            Metric("RecalcStyleDuration", counters.StyleMs / 1000.0),
            Metric("ScriptDuration", counters.ScriptMs / 1000.0),
            Metric("TaskDuration", counters.TaskMs / 1000.0),
            Metric("JSHeapUsedSize", snapshot.Process.ManagedHeapBytes),
            Metric("JSHeapTotalSize", snapshot.Process.ManagedHeapBytes),
            Metric("PaintDuration", counters.PaintMs / 1000.0),
            Metric("RasterDuration", counters.RasterMs / 1000.0),
            Metric("FrameCount", counters.Frames),
            Metric("CompositedFrameCount", counters.CompositedFrames),
        };
        return new JsonObject { ["metrics"] = metrics };
    }

    /// <summary>Memory.getDOMCounters: the page's documents (frames included), DOM nodes and event listeners.</summary>
    public async Task<JsonObject> GetDomCountersAsync()
    {
        var content = (await SnapshotAsync().ConfigureAwait(false)).Content;
        return new JsonObject
        {
            ["documents"] = content.Documents,
            ["nodes"] = content.DomNodes,
            ["jsEventListeners"] = content.EventListeners,
        };
    }

    public void Handle(PerformanceMetricsReported snapshot)
    {
        TaskCompletionSource<PerformanceMetricsReported>? waiter;
        lock (browser.Gate)
        {
            _snapshots.Remove(snapshot.RequestId, out waiter);
        }

        waiter?.TrySetResult(snapshot);
    }

    /// <summary>The target closed: the waiting snapshot requests fail.</summary>
    public void Close()
    {
        List<TaskCompletionSource<PerformanceMetricsReported>> waiting;
        lock (browser.Gate)
        {
            waiting = [.. _snapshots.Values];
            _snapshots.Clear();
        }

        waiting.ForEach(waiter => waiter.TrySetException(new CdpException(-32000, "Target closed.")));
    }

    private async Task<PerformanceMetricsReported> SnapshotAsync()
    {
        var request = browser.NextId();
        var answer = new TaskCompletionSource<PerformanceMetricsReported>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (browser.Gate)
        {
            _snapshots[request] = answer;
        }

        try
        {
            await browser.Engine.SendAsync(new GetPerformanceMetrics(target.Page, request)).ConfigureAwait(false);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            return await answer.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
        }
        finally
        {
            lock (browser.Gate)
            {
                _snapshots.Remove(request);
            }
        }
    }

    private static JsonObject Metric(string name, double value) => new() { ["name"] = name, ["value"] = value };
}
