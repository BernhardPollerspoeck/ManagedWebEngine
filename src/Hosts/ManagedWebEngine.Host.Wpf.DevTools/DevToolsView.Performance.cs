using System.Collections.Specialized;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using ManagedWebEngine.Host.DevTools;

namespace ManagedWebEngine.Host.Wpf.DevTools;

/// <summary>
/// The Performance tab: a row of live figures (frames per second; script, style, layout, paint and raster in milliseconds per
/// second; the phase durations of the latest frame) and below it the page's long tasks, newest first, with Clear. The
/// <see cref="PerformanceModel"/> asks the engine once per second only while this tab is selected and the inspector is open.
/// </summary>
public sealed partial class DevToolsView
{
    private static readonly GridLength[] LongTaskColumns = [new(90), new(80), new(110), new(1, GridUnitType.Star)];

    private readonly WrapPanel _performanceFigures = new() { Margin = new Thickness(4) };
    private readonly ListBox _longTasks = new() { FontSize = 12, BorderThickness = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Stretch };

    internal WrapPanel PerformanceFigures => _performanceFigures;

    internal ListBox LongTasks => _longTasks;

    private DockPanel CreatePerformance()
    {
        var performance = _inspector.Performance;
        var clear = new Button { Content = "Clear", Margin = new Thickness(4), Padding = new Thickness(6, 2, 6, 2) };
        clear.Click += (_, _) => performance.Clear();
        performance.PropertyChanged += (_, _) => ShowPerformanceFigures();
        performance.LongTasks.CollectionChanged += (_, e) =>
        {
            switch (e.Action)
            {
                case NotifyCollectionChangedAction.Add when e.NewItems is { } added:
                    for (var i = 0; i < added.Count; i++)
                    {
                        _longTasks.Items.Insert(e.NewStartingIndex + i, LongTaskItem((LongTask)added[i]!));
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

        var header = LongTaskRow("Time", "Duration", "Kind", "Source");
        foreach (var cell in header.Children.OfType<TextBlock>())
        {
            cell.FontWeight = FontWeights.SemiBold;
        }

        var toolbar = new DockPanel();
        var title = new TextBlock { Text = "Long tasks", FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
        DockPanel.SetDock(clear, Dock.Right);
        toolbar.Children.Add(clear);
        toolbar.Children.Add(title);

        var figuresBorder = new Border { Child = _performanceFigures, BorderBrush = MutedBrush, BorderThickness = new Thickness(0, 0, 0, 1) };
        var headerBorder = new Border { Child = header, BorderBrush = MutedBrush, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(8, 2, 4, 2) };
        var panel = new DockPanel();
        DockPanel.SetDock(figuresBorder, Dock.Top);
        DockPanel.SetDock(toolbar, Dock.Top);
        DockPanel.SetDock(headerBorder, Dock.Top);
        panel.Children.Add(figuresBorder);
        panel.Children.Add(toolbar);
        panel.Children.Add(headerBorder);
        panel.Children.Add(_longTasks);
        return panel;
    }

    private void ShowPerformanceFigures()
    {
        var performance = _inspector.Performance;
        var frame = performance.LastFrame;
        _performanceFigures.Children.Clear();
        AddFigure(performance.FramesPerSecond.ToString("0", CultureInfo.InvariantCulture), "Frames per second");
        AddFigure(PerSecond(performance.ScriptMsPerSecond), "Script");
        AddFigure(PerSecond(performance.StyleMsPerSecond), "Style");
        AddFigure(PerSecond(performance.LayoutMsPerSecond), "Layout");
        AddFigure(PerSecond(performance.PaintMsPerSecond), "Paint");
        AddFigure(PerSecond(performance.RasterMsPerSecond), "Raster");
        AddFigure(PhaseMs(frame.StyleMs), "Last frame: style");
        AddFigure(PhaseMs(frame.LayoutMs), "Last frame: layout");
        AddFigure(PhaseMs(frame.PaintMs), "Last frame: paint");
        AddFigure(PhaseMs(frame.RasterMs), "Last frame: raster");
    }

    /// <summary>A figure of the top row: its value, large, above its name.</summary>
    private void AddFigure(string value, string name)
    {
        _performanceFigures.Children.Add(new StackPanel
        {
            Margin = new Thickness(6, 2, 14, 4),
            Children =
            {
                new TextBlock { Text = value, FontSize = 16, FontWeight = FontWeights.SemiBold },
                new TextBlock { Text = name, FontSize = 11, Foreground = MutedBrush },
            },
        });
    }

    private static string PerSecond(double ms) => Math.Max(0, ms).ToString("0.0", CultureInfo.InvariantCulture) + " ms/s";

    private static string PhaseMs(float ms) => Math.Max(0, ms).ToString("0.0", CultureInfo.InvariantCulture) + " ms";

    private static ListBoxItem LongTaskItem(LongTask task) => new()
    {
        Padding = new Thickness(4, 1, 4, 1),
        Content = LongTaskRow(
            (task.StartMs / 1000d).ToString("0.000", CultureInfo.InvariantCulture) + " s",
            DevToolsText.Milliseconds(task.DurationMs),
            task.Kind switch
            {
                LongTaskKind.Script => "Script",
                LongTaskKind.StyleLayout => "Style and layout",
                LongTaskKind.Paint => "Paint",
                LongTaskKind.Parse => "Parse",
                _ => "Other",
            },
            task.Source.Length == 0 ? "" : DevToolsText.SourceName(task.Source)),
        ToolTip = task.Source.Length == 0 ? null : task.Source,
    };

    private static Grid LongTaskRow(params string[] cells)
    {
        var grid = new Grid();
        foreach (var width in LongTaskColumns)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        }

        for (var i = 0; i < cells.Length; i++)
        {
            var cell = new TextBlock { Text = cells[i], TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 6, 0) };
            Grid.SetColumn(cell, i);
            grid.Children.Add(cell);
        }

        return grid;
    }
}
