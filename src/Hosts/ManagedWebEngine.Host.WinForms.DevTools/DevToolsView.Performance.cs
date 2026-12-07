using System.Collections.Specialized;
using System.Globalization;
using System.Windows.Forms;
using ManagedWebEngine.Host.DevTools;

namespace ManagedWebEngine.Host.WinForms.DevTools;

/// <summary>
/// The Performance tab: a row of the live figures of <see cref="PerformanceModel"/> (frames per second; script, style, layout,
/// paint and raster in milliseconds per second; the latest frame's phase durations) and below it the page's long tasks, newest
/// first, with Clear. The model polls the engine (<see cref="GetPerformanceMetrics"/>) only while this tab is selected.
/// </summary>
public sealed partial class DevToolsView
{
    private readonly FlowLayoutPanel _performanceFigures = new() { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(4) };
    private readonly ListView _longTasks = new()
    {
        View = View.Details, FullRowSelect = true, MultiSelect = false, BorderStyle = BorderStyle.None, Dock = DockStyle.Fill, ShowItemToolTips = true,
    };
    private readonly Button _performanceClear = new() { Text = "Clear", AutoSize = true };
    private readonly Dictionary<string, Label> _performanceValues = [];
    private (long TimestampMs, DateTime At)? _latestSnapshot;

    internal FlowLayoutPanel PerformanceFigures => _performanceFigures;

    internal ListView LongTasks => _longTasks;

    internal Button PerformanceClear => _performanceClear;

    /// <summary>The shown value of a figure of the Performance tab by its caption.</summary>
    internal string PerformanceValue(string caption) => _performanceValues[caption].Text;

    private Control CreatePerformance()
    {
        var performance = _inspector.Performance;
        _performanceClear.Click += (_, _) => performance.Clear();
        foreach (var caption in new[] { "Frames per second", "Script", "Style", "Layout", "Paint", "Raster", "Last frame" })
        {
            var value = new Label { AutoSize = true, Font = BoldFont, UseMnemonic = false };
            var figure = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = new Padding(4, 2, 16, 2),
            };
            figure.Controls.AddRange([new Label { Text = caption, AutoSize = true, ForeColor = MutedColor }, value]);
            _performanceValues[caption] = value;
            _performanceFigures.Controls.Add(figure);
        }

        _longTasks.Columns.Add("Time", LogicalToDeviceUnits(100));
        _longTasks.Columns.Add("Duration", LogicalToDeviceUnits(80), HorizontalAlignment.Right);
        _longTasks.Columns.Add("Kind", LogicalToDeviceUnits(110));
        _longTasks.Columns.Add("Source", LogicalToDeviceUnits(360));
        performance.PropertyChanged += (_, _) => ShowPerformanceFigures();
        performance.LongTasks.CollectionChanged += (_, e) =>
        {
            switch (e.Action)
            {
                case NotifyCollectionChangedAction.Add when e.NewItems is { } added:
                    var index = e.NewStartingIndex;
                    foreach (LongTask task in added)
                    {
                        _longTasks.Items.Insert(index++, LongTaskItem(task));
                    }

                    break;
                case NotifyCollectionChangedAction.Remove when e.OldItems is { } removed:
                    for (var i = 0; i < removed.Count; i++)
                    {
                        _longTasks.Items.RemoveAt(e.OldStartingIndex);
                    }

                    break;
                default:
                    _longTasks.Items.Clear();
                    foreach (var task in performance.LongTasks)
                    {
                        _longTasks.Items.Add(LongTaskItem(task));
                    }

                    break;
            }
        };
        ShowPerformanceFigures();

        // Docked from the last control to the first: the figures on top, then the heading and Clear, the list fills the rest.
        var panel = new Panel();
        panel.Controls.AddRange([_longTasks, Toolbar(_performanceClear), SectionHeader("Long tasks"), _performanceFigures]);
        return panel;
    }

    /// <summary>Notes the engine's clock of a snapshot, so a long task's start shows as the time of day it happened.</summary>
    private void NoteSnapshot(EngineMessage message)
    {
        if (message is PerformanceMetricsReported metrics)
        {
            _latestSnapshot = (metrics.Counters.TimestampMs, DateTime.Now);
        }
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
        _performanceValues["Last frame"].Text = "style " + DevToolsText.Milliseconds(frame.StyleMs) + " · layout " + DevToolsText.Milliseconds(frame.LayoutMs)
            + " · paint " + DevToolsText.Milliseconds(frame.PaintMs) + " · raster " + DevToolsText.Milliseconds(frame.RasterMs);
    }

    private static string MsPerSecond(double ms) => Math.Max(0, ms).ToString("0.0", CultureInfo.InvariantCulture) + " ms/s";

    /// <summary>The list item of a long task: when it started (time of day), how long it took, what took most of it, its script.</summary>
    private ListViewItem LongTaskItem(LongTask task)
    {
        var time = _latestSnapshot is { } snapshot
            ? snapshot.At.AddMilliseconds(task.StartMs - snapshot.TimestampMs).ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)
            : "";
        var source = task.Source.Length == 0 ? "" : DevToolsText.SourceName(task.Source);
        return new ListViewItem([time, DevToolsText.Milliseconds(task.DurationMs), LongTaskKindText(task.Kind), source])
        {
            Tag = task, ToolTipText = task.Source,
        };
    }

    private static string LongTaskKindText(LongTaskKind kind) => kind switch
    {
        LongTaskKind.Script => "Script",
        LongTaskKind.StyleLayout => "Style and layout",
        LongTaskKind.Paint => "Paint",
        LongTaskKind.Parse => "Parse",
        _ => "Other",
    };
}
