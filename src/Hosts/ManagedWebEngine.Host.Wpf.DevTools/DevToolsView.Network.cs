using System.Collections.Specialized;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ManagedWebEngine.Host.DevTools;

namespace ManagedWebEngine.Host.Wpf.DevTools;

/// <summary>
/// The Network tab: every request of the page in the order it started (name, method, status, type, size, time), filtered by
/// type; the selected request's headers, timing and response (text or image, through <see cref="GetResponseBody"/>) in the
/// detail pane. A navigation clears the list unless "Preserve log" is on.
/// </summary>
public sealed partial class DevToolsView
{
    private static readonly GridLength[] NetworkColumns =
    [
        new(3, GridUnitType.Star), new(60), new(60), new(80), new(70), new(70),
    ];

    private static readonly string[] TypeFilters = ["All", .. Enum.GetNames<NetworkResourceType>()];

    private readonly ListBox _requests = new() { FontSize = 12, BorderThickness = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly StackPanel _requestDetail = new() { Margin = new Thickness(6) };
    private readonly ComboBox _typeFilter = new() { Margin = new Thickness(4), MinWidth = 90, ItemsSource = TypeFilters, SelectedIndex = 0 };
    private readonly CheckBox _preserveLog = new() { Content = "Preserve log", Margin = new Thickness(4), VerticalAlignment = VerticalAlignment.Center };

    internal ListBox Requests => _requests;

    internal StackPanel RequestDetail => _requestDetail;

    internal ComboBox TypeFilter => _typeFilter;

    internal CheckBox PreserveLog => _preserveLog;

    private Grid CreateNetwork()
    {
        var network = _inspector.Network;
        var clear = new Button { Content = "Clear", Margin = new Thickness(4), Padding = new Thickness(6, 2, 6, 2) };
        clear.Click += (_, _) => network.Clear();
        _typeFilter.SelectionChanged += (_, _) =>
            network.TypeFilter = _typeFilter.SelectedIndex <= 0 ? null : (NetworkResourceType)(_typeFilter.SelectedIndex - 1);
        _preserveLog.Checked += (_, _) => network.PreserveLog = true;
        _preserveLog.Unchecked += (_, _) => network.PreserveLog = false;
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
                        var shows = network.Rows.FirstOrDefault(r => r.Started.NetworkRequestId == (long)item.Tag) is not { } row || network.Shows(row);
                        item.Visibility = shows ? Visibility.Visible : Visibility.Collapsed;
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
            cell.FontWeight = FontWeights.SemiBold;
        }

        var table = new DockPanel();
        var headerBorder = new Border { Child = header, BorderBrush = MutedBrush, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(8, 2, 4, 2) };
        DockPanel.SetDock(headerBorder, Dock.Top);
        table.Children.Add(headerBorder);
        table.Children.Add(_requests);

        var detail = new ScrollViewer { Content = _requestDetail, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        return SplitPane(toolbar, table, detail);
    }

    /// <summary>The list item of a request; it follows the request's messages.</summary>
    private ListBoxItem RowItem(NetworkRequestRow row)
    {
        var item = new ListBoxItem
        {
            Tag = row.Started.NetworkRequestId,
            Padding = new Thickness(4, 1, 4, 1),
            Content = Row("", "", "", "", "", ""),
            ToolTip = row.Started.Url,
            Visibility = _inspector.Network.Shows(row) ? Visibility.Visible : Visibility.Collapsed,
        };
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
        var cells = ((Grid)item.Content).Children.OfType<TextBlock>().ToArray();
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
            _requestDetail.Children.Add(new TextBlock { Text = "Select a request to see its headers and response.", Foreground = MutedBrush, TextWrapping = TextWrapping.Wrap });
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
        text.Inlines.Add(new Run(name + ": ") { FontWeight = FontWeights.SemiBold });
        text.Inlines.Add(new Run(value));
        _requestDetail.Children.Add(text);
    }

    /// <summary>The response: an image as a picture (raster formats WPF decodes), anything else as text.</summary>
    private static UIElement ResponsePreview(ResponseBody body)
    {
        if (!body.Found)
        {
            return new TextBlock { Text = "The response is not available.", Foreground = MutedBrush };
        }

        if (body.MimeType is { } mime && mime.StartsWith("image/", StringComparison.Ordinal) && mime != "image/svg+xml")
        {
            try
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.StreamSource = new MemoryStream(body.Body);
                bitmap.EndInit();
                bitmap.Freeze();
                return new Image { Source = bitmap, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, MaxHeight = 240, HorizontalAlignment = HorizontalAlignment.Left };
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
        var grid = new Grid();
        foreach (var width in NetworkColumns)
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
