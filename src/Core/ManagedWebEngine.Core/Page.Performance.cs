using System.Diagnostics;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;

namespace ManagedWebEngine.Core;

internal sealed partial class Page
{
    /// <summary>
    /// The answer to <see cref="GetPerformanceMetrics"/>: the page's cumulative counters (<see cref="Performance"/>), what its
    /// documents hold (counted now, by walking them), the memory of this process and the input latency (#1460).
    /// </summary>
    internal PerformanceMetricsReported PerformanceMetrics(long requestId)
    {
        var documents = 0;
        var nodes = 0;
        var listeners = 0;
        var workers = 0;
        foreach (var context in _top.Descendants())
        {
            if (context.Document is not { } document)
            {
                continue;
            }

            documents++;
            workers += context.Scripts?.WorkerCount ?? 0;
            listeners += document.DefaultView?.EventListenerCount ?? 0;
            var (documentNodes, documentListeners) = CountNodes(document);
            nodes += documentNodes;
            listeners += documentListeners;
        }

        var images = Images.DecodedImages();
        var canvases = Canvases.Surfaces();
        var content = new PageContentCounts(documents, nodes, listeners, workers, images.Count, images.Bytes, canvases.Count, canvases.Bytes);
        return new PerformanceMetricsReported(_id, requestId, Performance.Counters(), Performance.LastFrame, Performance.LongTasks(),
            content, ProcessMemory())
        {
            InputLatencies = Performance.InputLatencies(),
            LongestTasks = Performance.LongestTasks(),
            RestyledElements = Performance.RestyledElements,
            FullStyleRecalcs = Performance.FullStyleRecalcs(),
            Scripts = Performance.Scripts(),
        };
    }

    /// <summary>The nodes of a document (itself, shadow trees and template contents included) and their event listeners.</summary>
    private static (int Nodes, int Listeners) CountNodes(Document document)
    {
        var nodes = 0;
        var listeners = 0;
        var pending = new Stack<Node>();
        pending.Push(document);
        while (pending.TryPop(out var node))
        {
            nodes++;
            listeners += node.EventListenerCount;
            for (var child = node.FirstChild; child is not null; child = child.NextSibling)
            {
                pending.Push(child);
            }

            if (node is Element { ShadowRoot: { } shadow })
            {
                pending.Push(shadow);
            }

            if (node is TemplateElement template)
            {
                pending.Push(template.Content);
            }
        }

        return (nodes, listeners);
    }

    private static EngineProcessMemory ProcessMemory()
    {
        using var process = Process.GetCurrentProcess();
        var gc = GC.GetGCMemoryInfo();
        return new EngineProcessMemory(process.WorkingSet64, process.PrivateMemorySize64, GC.GetTotalMemory(false), GC.GetTotalAllocatedBytes(),
            GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2), (float)gc.PauseTimePercentage);
    }
}
