using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;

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
    private readonly Dictionary<long, NetworkRow> _rows = [];
    private long _bodyRequest;

    internal ListBox Requests => _requests;

    internal StackPanel RequestDetail => _requestDetail;

    internal ComboBox TypeFilter => _typeFilter;

    internal CheckBox PreserveLog => _preserveLog;

    private Control CreateNetwork()
    {
        var clear = new Button { Content = "Clear", Margin = new Thickness(4) };
        clear.Click += (_, _) => ClearNetwork();
        _typeFilter.SelectionChanged += (_, _) =>
        {
            foreach (var row in _rows.Values)
            {
                row.Item.IsVisible = ShowsType(row.Type);
            }
        };
        _requests.SelectionChanged += (_, _) =>
        {
            _bodyRequest = 0;
            ShowRequestDetail();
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

    private void HandleNetworkMessage(EngineMessage message)
    {
        switch (message)
        {
            case NavigationStarted when _preserveLog.IsChecked != true:
                ClearNetwork();
                break;

            case NetworkRequestStarted started:
                var added = new NetworkRow(started);
                _rows[started.NetworkRequestId] = added;
                added.Item.IsVisible = ShowsType(started.Type);
                _requests.Items.Add(added.Item);
                break;

            case NetworkResponseReceived response when _rows.TryGetValue(response.NetworkRequestId, out var row):
                row.Response = response;
                row.Update();
                RefreshDetail(row);
                break;

            case NetworkRequestFinished finished when _rows.TryGetValue(finished.NetworkRequestId, out var row):
                row.Finished = finished;
                row.Update();
                RefreshDetail(row);
                break;

            case NetworkRequestFailed failed when _rows.TryGetValue(failed.NetworkRequestId, out var row):
                row.Failed = failed;
                row.Update();
                RefreshDetail(row);
                break;

            case ResponseBody body when body.RequestId == _bodyRequest && SelectedRow() is { } selected
                && selected.Started.NetworkRequestId == body.NetworkRequestId:
                selected.Body = body;
                ShowRequestDetail();
                break;
        }
    }

    private bool ShowsType(NetworkResourceType type) => _typeFilter.SelectedIndex <= 0 || (int)type == _typeFilter.SelectedIndex - 1;

    private NetworkRow? SelectedRow() =>
        _requests.SelectedItem is ListBoxItem { Tag: long id } ? _rows.GetValueOrDefault(id) : null;

    private void RefreshDetail(NetworkRow row)
    {
        if (SelectedRow() == row)
        {
            ShowRequestDetail();
        }
    }

    private void ClearNetwork()
    {
        _requests.Items.Clear();
        _rows.Clear();
        _bodyRequest = 0;
        ShowRequestDetail();
    }

    private void ShowRequestDetail()
    {
        _requestDetail.Children.Clear();
        if (SelectedRow() is not { } row)
        {
            _requestDetail.Children.Add(new TextBlock { Text = "Select a request to see its headers and response.", Foreground = MutedBrush });
            return;
        }

        if (row.Finished is not null && row.Body is null && _bodyRequest == 0)
        {
            _bodyRequest = ++_nextRequest;
            Send(new GetResponseBody(Page, _bodyRequest, row.Started.NetworkRequestId));
        }

        _requestDetail.Children.Add(Heading("General"));
        AddDetail("Request URL", row.Started.Url);
        AddDetail("Request method", row.Started.Method);
        if (row.Response is { } response)
        {
            AddDetail("Status", $"{response.Status} {response.StatusText}".TrimEnd());
            if (response.Url != row.Started.Url)
            {
                AddDetail("Final URL", response.Url);
            }
        }

        if (row.Failed is { } failed)
        {
            AddDetail("Error", failed.Error);
        }

        AddDetail("Type", row.Started.Type.ToString());
        if (row.Started.Initiator.Length > 0)
        {
            AddDetail("Initiator", row.Started.Initiator);
        }

        if (row.Finished is { } finished)
        {
            _requestDetail.Children.Add(Heading("Timing"));
            AddDetail("Waiting (TTFB)", Milliseconds(finished.WaitMs));
            AddDetail("Content download", Milliseconds(finished.DurationMs - finished.WaitMs));
            AddDetail("Total", Milliseconds(finished.DurationMs));
        }

        if (row.Response is { Headers.Length: > 0 } withHeaders)
        {
            _requestDetail.Children.Add(Heading("Response headers"));
            foreach (var header in withHeaders.Headers)
            {
                AddDetail(header.Name, header.Value);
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

    /// <summary>"512 B", "1.5 kB", "2.3 MB".</summary>
    internal static string Size(long bytes) => bytes switch
    {
        < 1000 => bytes.ToString(CultureInfo.InvariantCulture) + " B",
        < 1000 * 1000 => (bytes / 1000d).ToString("0.#", CultureInfo.InvariantCulture) + " kB",
        _ => (bytes / 1000d / 1000d).ToString("0.#", CultureInfo.InvariantCulture) + " MB",
    };

    private static string Milliseconds(float ms) => Math.Max(0, ms).ToString("0", CultureInfo.InvariantCulture) + " ms";

    /// <summary>A request of the table: its messages so far and its row.</summary>
    private sealed class NetworkRow
    {
        public NetworkRow(NetworkRequestStarted started)
        {
            Started = started;
            Item = new ListBoxItem { Tag = started.NetworkRequestId, Padding = new Thickness(8, 1, 4, 1), Content = Row("", "", "", "", "", "") };
            ToolTip.SetTip(Item, started.Url);
            Update();
        }

        public NetworkRequestStarted Started { get; }

        public NetworkResponseReceived? Response { get; set; }

        public NetworkRequestFinished? Finished { get; set; }

        public NetworkRequestFailed? Failed { get; set; }

        public ResponseBody? Body { get; set; }

        public NetworkResourceType Type => Started.Type;

        public ListBoxItem Item { get; }

        public void Update()
        {
            var cells = ((Grid)Item.Content!).Children.OfType<TextBlock>().ToArray();
            cells[0].Text = Name(Started.Url);
            cells[1].Text = Started.Method;
            cells[2].Text = Failed is { } failed ? (failed.Cancelled ? "(canceled)" : "(failed)")
                : Response is { } response ? response.Status.ToString(CultureInfo.InvariantCulture) : "(pending)";
            cells[3].Text = Type.ToString().ToLowerInvariant();
            cells[4].Text = Finished is { } finished ? Size(finished.Size) : "";
            cells[5].Text = Finished is { } done ? Milliseconds(done.DurationMs) : Failed is { } f ? Milliseconds(f.DurationMs) : "";
            var bad = Failed is not null || Response is { Status: >= 400 };
            foreach (var cell in cells)
            {
                if (bad)
                {
                    cell.Foreground = ErrorBrush;
                }
                else
                {
                    cell.ClearValue(TextBlock.ForegroundProperty);
                }
            }
        }

        /// <summary>The URL's last path segment with its query ("app.js?v=2"), the host for "/" ("site.test").</summary>
        private static string Name(string url)
        {
            if (url.StartsWith("data:", StringComparison.Ordinal))
            {
                return url.Length > 40 ? url[..40] + "…" : url;
            }

            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                return url;
            }

            var path = uri.AbsolutePath.TrimEnd('/');
            var slash = path.LastIndexOf('/');
            var name = slash >= 0 && slash < path.Length - 1 ? path[(slash + 1)..] : uri.IsFile ? uri.LocalPath : uri.Host;
            return name + uri.Query;
        }
    }
}
