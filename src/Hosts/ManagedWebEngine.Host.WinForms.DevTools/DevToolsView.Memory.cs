using System.Windows.Forms;
using ManagedWebEngine.Host.DevTools;

namespace ManagedWebEngine.Host.WinForms.DevTools;

/// <summary>
/// The Memory tab: the engine process's memory ("Process") and what the page holds ("Page") of the latest snapshot of
/// <see cref="MemoryModel"/>, as rows of name and value; a value not known (yet) shows "–". The model polls the engine
/// (<see cref="GetPerformanceMetrics"/>) only while this tab is selected.
/// </summary>
public sealed partial class DevToolsView
{
    private const string Unknown = "–";

    private static readonly string[] ProcessFigureNames =
        ["Working set", "Private bytes", "Managed heap", "Allocated in total", "Garbage collections (gen 0 / 1 / 2)", "GC pause time"];

    private static readonly string[] PageFigureNames =
        ["Documents", "DOM nodes", "Event listeners", "Workers", "Decoded images", "Canvas surfaces"];

    private readonly FlowLayoutPanel _memory = Lines();
    private readonly Label[] _processValues = new Label[ProcessFigureNames.Length];
    private readonly Label[] _pageValues = new Label[PageFigureNames.Length];

    internal FlowLayoutPanel MemoryPanel => _memory;

    /// <summary>The rows of the Memory tab's "Process" group as name and shown value.</summary>
    internal IEnumerable<(string Name, string Value)> ProcessRows => ProcessFigureNames.Zip(_processValues.Select(v => v.Text));

    /// <summary>The rows of the Memory tab's "Page" group as name and shown value.</summary>
    internal IEnumerable<(string Name, string Value)> PageRows => PageFigureNames.Zip(_pageValues.Select(v => v.Text));

    private Control CreateMemory()
    {
        var memory = _inspector.Memory;
        AddLine(_memory, Heading("Process"));
        AddLine(_memory, FigureRows(ProcessFigureNames, _processValues));
        AddLine(_memory, Heading("Page"));
        AddLine(_memory, FigureRows(PageFigureNames, _pageValues));
        memory.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MemoryModel.Process) or nameof(MemoryModel.Content))
            {
                ShowMemoryFigures();
            }
        };
        ShowMemoryFigures();
        return _memory;
    }

    private void ShowMemoryFigures()
    {
        var memory = _inspector.Memory;
        string[] process = memory.Process is { } p
            ?
            [
                DevToolsText.Bytes(p.WorkingSetBytes),
                DevToolsText.Bytes(p.PrivateBytes),
                DevToolsText.Bytes(p.ManagedHeapBytes),
                DevToolsText.Bytes(p.TotalAllocatedBytes),
                DevToolsText.Count(p.Gen0Collections) + " / " + DevToolsText.Count(p.Gen1Collections) + " / " + DevToolsText.Count(p.Gen2Collections),
                DevToolsText.Percent(p.GcPauseTimePercent),
            ]
            : [.. ProcessFigureNames.Select(_ => Unknown)];
        string[] page = memory.Content is { } c
            ?
            [
                DevToolsText.Count(c.Documents),
                DevToolsText.Count(c.DomNodes),
                DevToolsText.Count(c.EventListeners),
                DevToolsText.Count(c.Workers),
                DevToolsText.Count(c.DecodedImages) + " (" + BytesOrUnknown(c.DecodedImageBytes) + ")",
                DevToolsText.Count(c.Canvases) + " (" + BytesOrUnknown(c.CanvasBytes) + ")",
            ]
            : [.. PageFigureNames.Select(_ => Unknown)];
        for (var i = 0; i < process.Length; i++)
        {
            _processValues[i].Text = process[i];
        }

        for (var i = 0; i < page.Length; i++)
        {
            _pageValues[i].Text = page[i];
        }
    }

    private static string BytesOrUnknown(long? bytes) => bytes is { } known ? DevToolsText.Bytes(known) : Unknown;

    /// <summary>A group's rows: the names in a column, the values next to them; the value labels go into <paramref name="values"/>.</summary>
    private static TableLayoutPanel FigureRows(string[] names, Label[] values)
    {
        var table = new TableLayoutPanel { ColumnCount = 2, RowCount = names.Length, AutoSize = true, Margin = new Padding(0) };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        for (var i = 0; i < names.Length; i++)
        {
            values[i] = new Label { AutoSize = true, Font = Monospace, Margin = new Padding(16, 1, 0, 1), UseMnemonic = false };
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            table.Controls.Add(PlainLine(names[i], MutedColor), 0, i);
            table.Controls.Add(values[i], 1, i);
        }

        return table;
    }
}
