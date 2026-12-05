using System.Collections.Specialized;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using ManagedWebEngine.Host.DevTools;

namespace ManagedWebEngine.Host.Avalonia.DevTools;

/// <summary>
/// The Network tab: every request of the page in the order it started (name, method, status, type, size, time), filtered by
/// type; the selected request's headers, timing and response (text or image, through <see cref="GetResponseBody"/>) in the
/// detail pane. A navigation clears the list unless "Preserve log" is on.
/// </summary>
public sealed partial class DevToolsView
{
    private const string NetworkColumns = "3*,60,60,80,70,70";

    private static readonly string[] TypeFilters = ["All", .. Enum.GetNames<NetworkResourceType>()];

    private readonly ListBox _requests = new() { FontSize = 12 };
    private readonly StackPanel _requestDetail = new() { Margin = new Thickness(6) };
    private readonly ComboBox _typeFilter = new() { Margin = new Thickness(4), ItemsSource = TypeFilters, SelectedIndex = 0 };
    private readonly CheckBox _preserveLog = new() { Content = "Preserve log", Margin = new Thickness(4) };

    internal ListBox Requests => _requests;

    internal StackPanel RequestDetail => _requestDetail;

    internal ComboBox TypeFilter => _typeFilter;

    internal CheckBox PreserveLog => _preserveLog;

    private Control CreateNetwork()
    {
        var network = _inspector.Network;
        var clear = new Button { Content = "Clear", Margin = new Thickness(4) };
        clear.Click += (_, _) => network.Clear();
        _typeFilter.SelectionChanged += (_, _) =>
            network.TypeFilter = _typeFilter.SelectedIndex <= 0 ? null : (NetworkResourceType)(_typeFilter.SelectedIndex - 1);
        _preserveLog.IsCheckedChanged += (_, _) => network.PreserveLog = _preserveLog.IsChecked == true;
        _requests.SelectionChanged += (_, _) =>
        {
            var row = _requests.SelectedItem is ListBoxItem { Tag: long id } ? network.Rows.FirstOrDefault(r => r.Started.NetworkRequestId == id) : null;
            if (row != network.SelectedRow)
            {
                network.SelectedRow = row;
            }
        };
        network.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(NetworkModel.TypeFilter):
                    foreach (var item in _requests.Items.OfType<ListBoxItem>())
                    {
                        item.IsVisible = network.Rows.FirstOrDefault(r => r.Started.NetworkRequestId == (long)item.Tag!) is not { } row || network.Shows(row);
                    }

                    break;
                case nameof(NetworkModel.SelectedRow):
                    ShowRequestDetail();
                    break;
            }
        };
        network.Rows.CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Add && e.NewItems is { } added)
            {
                foreach (NetworkRequestRow row in added)
                {
                    _requests.Items.Add(RowItem(row));
                }
            }
            else
            {
                _requests.Items.Clear();
                foreach (var row in network.Rows)
                {
                    _requests.Items.Add(RowItem(row));
                }
            }
        };
        ShowRequestDetail();

        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Children = { clear, _preserveLog, _typeFilter } };
        var header = Row("Name", "Method", "Status", "Type", "Size", "Time");
        foreach (var cell in header.Children.OfType<TextBlock>())
        {
            cell.FontWeight = FontWeight.SemiBold;
        }

        var table = new DockPanel();
        var headerBorder = new Border { Child = header, BorderBrush = MutedBrush, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(12, 2, 4, 2) };
        DockPanel.SetDock(headerBorder, Dock.Top);
        table.Children.AddRange([headerBorder, _requests]);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("3*,4,2*"), RowDefinitions = new RowDefinitions("Auto,*") };
        var splitter = new GridSplitter { ResizeDirection = GridResizeDirection.Columns, Background = MutedBrush };
        var detail = new ScrollViewer { Content = _requestDetail, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetColumnSpan(toolbar, 3);
        Grid.SetRow(table, 1);
        Grid.SetRow(splitter, 1);
        Grid.SetColumn(splitter, 1);
        Grid.SetRow(detail, 1);
        Grid.SetColumn(detail, 2);
        grid.Children.AddRange([toolbar, table, splitter, detail]);
        return grid;
    }

    /// <summary>The list item of a request; it follows the request's messages.</summary>
    private ListBoxItem RowItem(NetworkRequestRow row)
    {
        var item = new ListBoxItem
        {
            Tag = row.Started.NetworkRequestId,
            Padding = new Thickness(8, 1, 4, 1),
            Content = Row("", "", "", "", "", ""),
            IsVisible = _inspector.Network.Shows(row),
        };
        ToolTip.SetTip(item, row.Started.Url);
        UpdateRow(item, row);
        row.PropertyChanged += (_, _) =>
        {
            UpdateRow(item, row);
            if (_inspector.Network.SelectedRow == row)
            {
                ShowRequestDetail();
            }
        };
        return item;
    }

    private static void UpdateRow(ListBoxItem item, NetworkRequestRow row)
    {
        var cells = ((Grid)item.Content!).Children.OfType<TextBlock>().ToArray();
        cells[0].Text = row.Name;
        cells[1].Text = row.Started.Method;
        cells[2].Text = row.Status;
        cells[3].Text = row.TypeText;
        cells[4].Text = row.SizeText;
        cells[5].Text = row.TimeText;
        foreach (var cell in cells)
        {
            if (row.IsError)
            {
                cell.Foreground = ErrorBrush;
            }
            else
            {
                cell.ClearValue(TextBlock.ForegroundProperty);
            }
        }
    }

    private void ShowRequestDetail()
    {
        _requestDetail.Children.Clear();
        if (_inspector.Network.SelectedRow is not { } row)
        {
            _requestDetail.Children.Add(new TextBlock { Text = "Select a request to see its headers and response.", Foreground = MutedBrush });
            return;
        }

        foreach (var (section, lines) in row.Details())
        {
            _requestDetail.Children.Add(Heading(section));
            foreach (var (name, value) in lines)
            {
                AddDetail(name, value);
            }
        }

        if (row.Body is { } body)
        {
            _requestDetail.Children.Add(Heading("Response"));
            _requestDetail.Children.Add(ResponsePreview(body));
        }
    }

    private void AddDetail(string name, string value)
    {
        var text = new TextBlock { FontFamily = Monospace, TextWrapping = TextWrapping.Wrap };
        text.Inlines!.Add(new global::Avalonia.Controls.Documents.Run(name + ": ") { FontWeight = FontWeight.SemiBold });
        text.Inlines.Add(new global::Avalonia.Controls.Documents.Run(value));
        _requestDetail.Children.Add(text);
    }

    /// <summary>The response: an image as a picture (raster formats Avalonia decodes), anything else as text.</summary>
    private static Control ResponsePreview(ResponseBody body)
    {
        if (!body.Found)
        {
            return new TextBlock { Text = "The response is not available.", Foreground = MutedBrush };
        }

        if (body.MimeType is { } mime && mime.StartsWith("image/", StringComparison.Ordinal) && mime != "image/svg+xml")
        {
            try
            {
                using var stream = new MemoryStream(body.Body);
                var bitmap = new Bitmap(stream);
                return new Image { Source = bitmap, Stretch = Stretch.Uniform, MaxHeight = 240, HorizontalAlignment = HorizontalAlignment.Left };
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                return new TextBlock { Text = $"The image cannot be shown ({body.Body.Length} bytes).", Foreground = MutedBrush };
            }
        }

        const int MaxPreview = 100_000;
        var text = Encoding.UTF8.GetString(body.Body.AsSpan(0, Math.Min(body.Body.Length, MaxPreview)));
        if (body.Body.Length > MaxPreview)
        {
            text += "\n…";
        }

        return new TextBlock { Text = text.Length == 0 ? "(empty)" : text, FontFamily = Monospace, FontSize = 11, TextWrapping = TextWrapping.Wrap };
    }

    private static Grid Row(params string[] cells)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(NetworkColumns) };
        for (var i = 0; i < cells.Length; i++)
        {
            var cell = new TextBlock { Text = cells[i], TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 6, 0) };
            Grid.SetColumn(cell, i);
            grid.Children.Add(cell);
        }

        return grid;
    }
}
