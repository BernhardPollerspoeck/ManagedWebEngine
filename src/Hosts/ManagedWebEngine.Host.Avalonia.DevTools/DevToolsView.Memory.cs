using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using ManagedWebEngine.Host.DevTools;

namespace ManagedWebEngine.Host.Avalonia.DevTools;

/// <summary>
/// The Memory tab: the figures of <see cref="MemoryModel"/> as label and value rows in two groups, "Process" (the engine
/// process's memory and garbage collections) and "Page" (what the page holds); a figure the engine does not know shows "–".
/// The model polls only while this tab is selected and the inspector is open.
/// </summary>
public sealed partial class DevToolsView
{
    private readonly StackPanel _memory = new() { Margin = new Thickness(6) };

    internal StackPanel MemoryPanel => _memory;

    private Control CreateMemory()
    {
        _inspector.Memory.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MemoryModel.ProcessFigures) or nameof(MemoryModel.PageFigures))
            {
                ShowMemory();
            }
        };
        ShowMemory();
        return new ScrollViewer { Content = _memory, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    private void ShowMemory()
    {
        _memory.Children.Clear();
        var memory = _inspector.Memory;
        if (memory.ProcessFigures.Count == 0 && memory.PageFigures.Count == 0)
        {
            _memory.Children.Add(new TextBlock { Text = "Waiting for the first figures of the page…", Foreground = MutedBrush });
            return;
        }

        // The two groups side by side, so both fit into the docked inspector's height.
        var groups = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
        foreach (var (column, group, figures) in new[] { (0, "Process", memory.ProcessFigures), (1, "Page", memory.PageFigures) })
        {
            var panel = new StackPanel { Margin = new Thickness(0, 0, 12, 0), Children = { Heading(group) } };
            foreach (var figure in figures)
            {
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("240,*") };
                var value = new TextBlock { Text = figure.Value, FontFamily = Monospace };
                Grid.SetColumn(value, 1);
                row.Children.Add(new TextBlock { Text = figure.Name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
                row.Children.Add(value);
                panel.Children.Add(row);
            }

            Grid.SetColumn(panel, column);
            groups.Children.Add(panel);
        }

        _memory.Children.Add(groups);
    }
}
