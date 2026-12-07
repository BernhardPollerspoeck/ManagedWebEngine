using System.Windows;
using System.Windows.Controls;
using ManagedWebEngine.Host.DevTools;

namespace ManagedWebEngine.Host.Wpf.DevTools;

/// <summary>
/// The Memory tab: two groups of label and value rows of the latest snapshot, "Process" (the engine process's memory and
/// garbage collections) and "Page" (what the page holds); an unknown value shows "–". The <see cref="MemoryModel"/> asks the
/// engine once per second only while this tab is selected and the inspector is open.
/// </summary>
public sealed partial class DevToolsView
{
    private readonly StackPanel _memory = new() { Margin = new Thickness(6) };

    internal StackPanel MemoryPanel => _memory;

    private ScrollViewer CreateMemory()
    {
        var memory = _inspector.Memory;
        memory.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MemoryModel.ProcessFigures) or nameof(MemoryModel.PageFigures))
            {
                ShowMemory();
            }
        };
        ShowMemory();
        return new ScrollViewer { Content = _memory, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private void ShowMemory()
    {
        _memory.Children.Clear();
        _memory.Children.Add(Heading("Process"));
        _memory.Children.Add(FigureRows(_inspector.Memory.ProcessFigures));
        _memory.Children.Add(Heading("Page"));
        _memory.Children.Add(FigureRows(_inspector.Memory.PageFigures));
    }

    /// <summary>The rows of a group: the name on the left, the value beside it; before the first snapshot a single "–".</summary>
    private static Grid FigureRows(IReadOnlyList<MemoryFigure> figures)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (figures.Count == 0)
        {
            grid.Children.Add(new TextBlock { Text = "–", Foreground = MutedBrush });
            return grid;
        }

        for (var i = 0; i < figures.Count; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var name = new TextBlock { Text = figures[i].Name, Foreground = MutedBrush, Margin = new Thickness(0, 1, 16, 1) };
            var value = new TextBlock { Text = figures[i].Value, FontFamily = Monospace, Margin = new Thickness(0, 1, 0, 1) };
            Grid.SetRow(name, i);
            Grid.SetRow(value, i);
            Grid.SetColumn(value, 1);
            grid.Children.Add(name);
            grid.Children.Add(value);
        }

        return grid;
    }
}
