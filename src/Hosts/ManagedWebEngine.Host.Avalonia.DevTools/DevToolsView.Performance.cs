using System.Collections.Specialized;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ManagedWebEngine.Host.DevTools;

namespace ManagedWebEngine.Host.Avalonia.DevTools;

/// <summary>
/// The Performance tab: the live figures of <see cref="PerformanceModel"/> (frames per second, the milliseconds per second of
/// script, style, layout, paint and raster, the latest frame's phases, the input latency per kind as p50 / p95 / max of the
/// engine and the host part) and the page's long tasks, newest first, with Clear.
/// The model polls only while this tab is selected and the inspector is open.
/// </summary>
public sealed partial class DevToolsView
{
    private const string LongTaskColumns = "100,80,110,*";

    private readonly WrapPanel _performanceFigures = new() { Margin = new Thickness(6, 4) };
    private readonly ListBox _longTasks = new() { FontSize = 12 };
    private readonly Dictionary<string, TextBlock> _performanceValues = [];

    // The input latency figures (#1460), one per kind of input.
    private static readonly InputKind[] LatencyKinds = Enum.GetValues<InputKind>();

    /// <summary>The figures at the top: one block per figure, its name above its value.</summary>
    internal WrapPanel PerformanceFigures => _performanceFigures;

    internal ListBox LongTasks => _longTasks;

    /// <summary>The value of a figure of the Performance tab by its name ("Frames per second", "Script", "Last frame", …).</summary>
    internal string PerformanceValue(string name) => _performanceValues[name].Text ?? "";

    private Control CreatePerformance()
    {
        var performance = _inspector.Performance;
        foreach (var name in new[] { "Frames per second", "Script", "Style", "Layout", "Paint", "Raster", "Last frame" }.Concat(LatencyKinds.Select(LatencyName)))
        {
            var value = new TextBlock { FontFamily = Monospace, FontSize = 16 };
            _performanceValues[name] = value;
            _performanceFigures.Children.Add(new StackPanel
            {
                Margin = new Thickness(0, 0, 24, 4),
                Children = { new TextBlock { Text = name, Foreground = MutedBrush, FontSize = 11 }, value },
            });
        }

        performance.PropertyChanged += (_, _) => ShowPerformanceFigures();
        performance.LongTasks.CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Add && e.NewItems is { } added)
            {
                var index = e.NewStartingIndex;
                foreach (LongTask task in added)
                {
                    _longTasks.Items.Insert(index++, LongTaskItem(task));
                }
            }
            else if (e.Action == NotifyCollectionChangedAction.Remove)
            {
                _longTasks.Items.RemoveAt(e.OldStartingIndex);
            }
            else
            {
                _longTasks.Items.Clear();
                foreach (var task in performance.LongTasks)
                {
                    _longTasks.Items.Add(LongTaskItem(task));
                }
            }
        };
        ShowPerformanceFigures();

        var clear = new Button { Content = "Clear", Margin = new Thickness(4) };
        clear.Click += (_, _) => performance.Clear();
        var toolbar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { new TextBlock { Text = "Long tasks", FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 8, 0) }, clear },
        };
        var header = LongTaskRow("Time", "Duration", "Kind", "Source");
        foreach (var cell in header.Children.OfType<TextBlock>())
        {
            cell.FontWeight = FontWeight.SemiBold;
        }

        var headerBorder = new Border { Child = header, BorderBrush = MutedBrush, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(12, 2, 4, 2) };
        var figuresBorder = new Border { Child = _performanceFigures, BorderBrush = MutedBrush, BorderThickness = new Thickness(0, 0, 0, 1) };
        var panel = new DockPanel();
        DockPanel.SetDock(figuresBorder, Dock.Top);
        DockPanel.SetDock(toolbar, Dock.Top);
        DockPanel.SetDock(headerBorder, Dock.Top);
        panel.Children.AddRange([figuresBorder, toolbar, headerBorder, _longTasks]);
        return panel;
    }

    private void ShowPerformanceFigures()
    {
        var performance = _inspector.Performance;
        _performanceValues["Frames per second"].Text = performance.FramesPerSecond.ToString("0", CultureInfo.InvariantCulture);
        _performanceValues["Script"].Text = MsPerSecond(performance.ScriptMsPerSecond);
        _performanceValues["Style"].Text = MsPerSecond(performance.StyleMsPerSecond);
        _performanceValues["Layout"].Text = MsPerSecond(performance.LayoutMsPerSecond);
        _performanceValues["Paint"].Text = MsPerSecond(performance.PaintMsPerSecond);
        _performanceValues["Raster"].Text = MsPerSecond(performance.RasterMsPerSecond);
        var frame = performance.LastFrame;
        _performanceValues["Last frame"].Text = "style " + DevToolsText.Milliseconds(frame.StyleMs) + ", layout " + DevToolsText.Milliseconds(frame.LayoutMs)
            + ", paint " + DevToolsText.Milliseconds(frame.PaintMs) + ", raster " + DevToolsText.Milliseconds(frame.RasterMs);
        foreach (var kind in LatencyKinds)
        {
            var latency = performance.InputLatencies.Where(l => l.Kind == kind).Select(l => (InputLatency?)l).FirstOrDefault();
            _performanceValues[LatencyName(kind)].Text = LatencyText(latency);
        }
    }

    private static string LatencyName(InputKind kind) => kind switch
    {
        InputKind.Key => "Input latency: keys",
        InputKind.Wheel => "Input latency: wheel",
        _ => "Input latency: pointer",
    };

    /// <summary>A kind's latency: p50 / p95 / max of the engine part (input to frame) and of the host part (frame to drawn).</summary>
    private static string LatencyText(InputLatency? latency) => latency is not { } shown
        ? "–"
        : "engine " + Percentiles(shown.Engine) + " · host " + Percentiles(shown.Host);

    private static string Percentiles(LatencyStats stats) => stats.Count == 0
        ? "–"
        : string.Join(" / ", new[] { stats.P50Ms, stats.P95Ms, stats.MaxMs }.Select(ms => ms.ToString("0.0", CultureInfo.InvariantCulture))) + " ms";

    private static string MsPerSecond(double ms) => Math.Max(0, ms).ToString("0.0", CultureInfo.InvariantCulture) + " ms/s";

    /// <summary>
    /// A long task's line: its start as the host's clock time (the engine's clock is monotonic, so the time is reckoned back
    /// from the snapshot that brought it), its duration, what took most of it and its script.
    /// </summary>
    private ListBoxItem LongTaskItem(LongTask task)
    {
        var start = DateTime.Now - TimeSpan.FromMilliseconds(Math.Max(0, _inspector.Performance.TimestampMs - task.StartMs));
        var item = new ListBoxItem
        {
            Tag = task.Id,
            Padding = new Thickness(8, 1, 4, 1),
            Content = LongTaskRow(start.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture), DevToolsText.Milliseconds(task.DurationMs),
                KindText(task.Kind), task.Source.Length == 0 ? "–" : task.Source),
        };
        if (task.Source.Length != 0)
        {
            ToolTip.SetTip(item, task.Source);
        }

        return item;
    }

    private static string KindText(LongTaskKind kind) => kind switch
    {
        LongTaskKind.Script => "Script",
        LongTaskKind.StyleLayout => "Style & layout",
        LongTaskKind.Paint => "Paint",
        LongTaskKind.Parse => "Parse",
        _ => "Other",
    };

    private static Grid LongTaskRow(params string[] cells)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(LongTaskColumns) };
        for (var i = 0; i < cells.Length; i++)
        {
            var cell = new TextBlock { Text = cells[i], TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 6, 0) };
            Grid.SetColumn(cell, i);
            grid.Children.Add(cell);
        }

        return grid;
    }
}
