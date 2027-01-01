using System.Diagnostics.Tracing;
using System.Globalization;
using System.Text;
using ManagedWebEngine.Css;
using ManagedWebEngine.Css.AngleSharp;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Html;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Layout.Block;
using ManagedWebEngine.Layout.Flex;
using ManagedWebEngine.Layout.Grid;
using ManagedWebEngine.Layout.Inline;
using ManagedWebEngine.Layout.Table;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Text.HarfBuzz;
using ManagedWebEngine.Text.Unicode;

namespace ManagedWebEngine.Benchmarks;

/// <summary>
/// A trace of the garbage collections during the style phase (#1613, the "about 50 ms more with the layout cache" of
/// docs/investigations/layout-baseline.md), not a BenchmarkDotNet benchmark: <c>--style-gc-trace</c> of the program. The page
/// of <see cref="DomChangeBenchmarks"/> (2000 list items, 200 paragraphs), the class of its middle item switched 60 times; once
/// styled only (no layout, never laid out), once styled and laid out after each switch (the box tree and the layout caches of
/// #1478 and #1479 on the nodes, as in the engine). The runtime's GC events (an EventListener on the GC keyword of
/// Microsoft-Windows-DotNETRuntime: GCStart with generation and reason, the suspension and restart of the threads) are
/// assigned to the phase they fall in; the program prints per run the style and layout ms per switch and the collections and
/// their pause ms in each phase, as Markdown.
/// </summary>
internal static class StyleGcTrace
{
    private const int ListItems = 2000;
    private const int Switches = 60;
    private const int Warmup = 10;

    private static readonly Size Viewport = new(1024, 768);

    public static void Run()
    {
        using var listener = new GcListener();
        var text = new StringBuilder("## Style and garbage collection: GC events per phase (#1613)\n\n")
            .Append(CultureInfo.InvariantCulture, $"{Switches} switched classes after {Warmup} warm-up ones, server GC {System.Runtime.GCSettings.IsServerGC}.\n\n")
            .Append("| Run | Style ms per switch | Layout ms per switch | GCs in style (gen0/1/2) | GC pause in style, ms per switch | GCs in layout (gen0/1/2) | GC pause in layout, ms per switch | Heap after, MB |\n")
            .Append("|---|---:|---:|---|---:|---|---:|---:|\n");
        foreach (var laidOut in new[] { false, true })
        {
            text.Append(Measure(listener, laidOut)).Append('\n');
        }

        Console.WriteLine(text);
    }

    private static string Measure(GcListener listener, bool laidOut)
    {
        var css = new AngleSharpCssParser();
        var fonts = new HarfBuzzFontSystem(useSystemFonts: false);
        var html = new StringBuilder("<!DOCTYPE html><html><head><title>Style GC trace</title></head><body><ul id=list>");
        for (var i = 0; i < ListItems; i++)
        {
            html.Append(i == ListItems / 2 ? "<li id=middle>" : "<li>").Append("Item ").Append(i).Append(" with a <b>few</b> words</li>");
        }

        html.Append("</ul>");
        for (var i = 0; i < 200; i++)
        {
            html.Append("<p>Paragraph ").Append(i).Append(" with some <b>bold</b> and <i>italic</i> words that wrap.</p>");
        }

        Url.TryParse("about:blank", null, out var url);
        var document = new AngleSharpHtmlParser().ParseDocument(Encoding.UTF8.GetBytes(html.Append("</body></html>").ToString()), new HtmlParseOptions(url!)).Document;
        var styleEngine = new AngleSharpStyleEngine(css);
        styleEngine.SetStyleSheets(document, [css.ParseStyleSheet("body { font-family: sans-serif; } li { padding: 2px 4px; border-bottom: 1px solid #ddd; } .active { color: #c00; font-weight: bold; }",
            new CssParseOptions(url!, CssOrigin.Author) { Mode = document.Mode })]);
        var environment = new StyleEnvironment(Viewport, 1);
        styleEngine.UpdateStyles(document, environment);
        var resources = new PipelineBenchmarks.NoImages(fonts);
        var layoutEngine = new LayoutEngine(new LayoutServices(fonts, new HarfBuzzTextShaper(fonts), new UnicodeLineBreaker(), resources,
            new FormattingContextSet(new BlockFormattingContext(), new InlineFormattingContext(), new FlexFormattingContext(),
                new TableFormattingContext(), new GridFormattingContext())));
        FragmentTree? fragments = laidOut ? layoutEngine.Layout(document, new LayoutEnvironment(Viewport, 1)) : null;
        var middle = document.GetElementById("middle")!;
        var styleWindows = new List<(DateTime Start, DateTime End)>();
        var layoutWindows = new List<(DateTime Start, DateTime End)>();
        double styleMs = 0, layoutMs = 0;
        for (var i = 0; i < Warmup + Switches; i++)
        {
            middle.SetAttribute("class", middle.GetAttribute("class") == "active" ? "" : "active");
            var start = DateTime.UtcNow;
            styleEngine.UpdateStyles(document, environment);
            var styled = DateTime.UtcNow;
            if (laidOut)
            {
                fragments = layoutEngine.Layout(document, new LayoutEnvironment(Viewport, 1));
            }

            var end = DateTime.UtcNow;
            if (i < Warmup)
            {
                continue;
            }

            styleWindows.Add((start, styled));
            layoutWindows.Add((styled, end));
            styleMs += (styled - start).TotalMilliseconds;
            layoutMs += (end - styled).TotalMilliseconds;
        }

        var events = listener.Flush();
        var (styleGcs, stylePause) = InWindows(events, styleWindows);
        var (layoutGcs, layoutPause) = InWindows(events, layoutWindows);
        GC.KeepAlive(fragments);
        return string.Create(CultureInfo.InvariantCulture,
            $"| {(laidOut ? "styled and laid out" : "styled only")} | {styleMs / Switches:0.0} | {layoutMs / Switches:0.0} | {styleGcs} | {stylePause / Switches:0.00} | {layoutGcs} | {layoutPause / Switches:0.00} | {GC.GetGCMemoryInfo().HeapSizeBytes / 1_048_576.0:0} |");
    }

    // The collections that started in the windows, by generation, and the pause time (suspension to restart) inside them.
    private static (string Counts, double PauseMs) InWindows(IReadOnlyList<GcListener.Gc> gcs, List<(DateTime Start, DateTime End)> windows)
    {
        var counts = new int[3];
        var pause = 0.0;
        foreach (var gc in gcs)
        {
            foreach (var (start, end) in windows)
            {
                if (gc.Start >= start && gc.Start < end)
                {
                    counts[Math.Min(2, gc.Generation)]++;
                }

                var overlap = (Min(gc.PauseEnd, end) - Max(gc.PauseStart, start)).TotalMilliseconds;
                pause += Math.Max(0, overlap);
            }
        }

        return (string.Join("/", counts), pause);
    }

    private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;

    private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;

    /// <summary>The GC events of this process: per collection its start, generation and the pause around it.</summary>
    private sealed class GcListener : EventListener
    {
        private readonly Lock _lock = new();
        private readonly List<Gc> _gcs = [];
        private DateTime _suspended;
        private (DateTime Start, int Generation)? _current;
        private int _ended;

        public readonly record struct Gc(DateTime Start, int Generation, DateTime PauseStart, DateTime PauseEnd);

        protected override void OnEventSourceCreated(EventSource source)
        {
            if (source.Name == "Microsoft-Windows-DotNETRuntime")
            {
                EnableEvents(source, EventLevel.Informational, (EventKeywords)0x1);
            }
        }

        protected override void OnEventWritten(EventWrittenEventArgs e)
        {
            lock (_lock)
            {
                switch (e.EventName)
                {
                    case "GCSuspendEEBegin_V1":
                        _suspended = e.TimeStamp.ToUniversalTime();
                        break;
                    case "GCStart_V2" or "GCStart_V1":
                        _current = (e.TimeStamp.ToUniversalTime(), Convert.ToInt32(e.Payload![e.PayloadNames!.IndexOf("Depth")], CultureInfo.InvariantCulture));
                        break;
                    case "GCRestartEEEnd_V1" when _current is { } gc:
                        _gcs.Add(new Gc(gc.Start, gc.Generation, _suspended == default ? gc.Start : _suspended, e.TimeStamp.ToUniversalTime()));
                        _current = null;
                        _suspended = default;
                        _ended++;
                        break;
                }
            }
        }

        /// <summary>
        /// The collections so far: a forced one marks the end, and the events come on the listener's thread a little later, so
        /// this waits (at most 10 s) until its restart arrived, then forgets them for the next run.
        /// </summary>
        public IReadOnlyList<Gc> Flush()
        {
            int before;
            lock (_lock)
            {
                before = _ended;
            }

            GC.Collect();
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline)
            {
                lock (_lock)
                {
                    if (_ended > before)
                    {
                        var gcs = _gcs.ToList();
                        _gcs.Clear();
                        return gcs;
                    }
                }

                Thread.Sleep(20);
            }

            lock (_lock)
            {
                var gcs = _gcs.ToList();
                _gcs.Clear();
                return gcs;
            }
        }
    }
}
