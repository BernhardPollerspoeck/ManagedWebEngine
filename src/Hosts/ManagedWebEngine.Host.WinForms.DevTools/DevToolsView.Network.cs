using System.Collections.Specialized;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using ManagedWebEngine.Host.DevTools;

namespace ManagedWebEngine.Host.WinForms.DevTools;

/// <summary>
/// The Network tab: every request of the page in the order it started (name, method, status, type, size, time), filtered by
/// type; the selected request's headers, timing and response (text or image, through <see cref="GetResponseBody"/>) in the
/// detail pane. A navigation clears the list unless "Preserve log" is on.
/// </summary>
public sealed partial class DevToolsView
{
    private static readonly string[] TypeFilters = ["All", .. Enum.GetNames<NetworkResourceType>()];

    private readonly ListView _requests = new()
    {
        View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false, BorderStyle = BorderStyle.None, Dock = DockStyle.Fill,
    };
    private readonly FlowLayoutPanel _requestDetail = Lines();
    private readonly ComboBox _typeFilter = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
    private readonly CheckBox _preserveLog = new() { Text = "Preserve log", AutoSize = true, Padding = new Padding(4, 4, 0, 0) };
    private readonly Dictionary<NetworkRequestRow, ListViewItem> _rowItems = [];
    private bool _showingRows;

    internal ListView Requests => _requests;

    internal FlowLayoutPanel RequestDetail => _requestDetail;

    internal ComboBox TypeFilter => _typeFilter;

    internal CheckBox PreserveLog => _preserveLog;

    private Control CreateNetwork()
    {
        var network = _inspector.Network;
        var clear = new Button { Text = "Clear", AutoSize = true };
        clear.Click += (_, _) => network.Clear();
        _typeFilter.Items.AddRange(TypeFilters);
        _typeFilter.SelectedIndex = 0;
        _typeFilter.SelectedIndexChanged += (_, _) =>
            network.TypeFilter = _typeFilter.SelectedIndex <= 0 ? null : (NetworkResourceType)(_typeFilter.SelectedIndex - 1);
        _preserveLog.CheckedChanged += (_, _) => network.PreserveLog = _preserveLog.Checked;
        _requests.Columns.Add("Name", 260);
        _requests.Columns.Add("Method", 60);
        _requests.Columns.Add("Status", 70);
        _requests.Columns.Add("Type", 80);
        _requests.Columns.Add("Size", 70);
        _requests.Columns.Add("Time", 70);
        _requests.ShowItemToolTips = true;
        _requests.SelectedIndexChanged += (_, _) =>
        {
            if (_showingRows)
            {
                return;
            }

            var row = _requests.SelectedItems.Count > 0 ? _requests.SelectedItems[0].Tag as NetworkRequestRow : null;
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
                    ShowRows();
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
                    _rowItems[row] = RowItem(row);
                }
            }
            else
            {
                foreach (var gone in _rowItems.Keys.Where(r => !network.Rows.Contains(r)).ToList())
                {
                    _rowItems.Remove(gone);
                }
            }

            ShowRows();
        };
        ShowRequestDetail();

        var split = new SplitContainer { SplitterWidth = 4 };
        split.Panel1.Controls.Add(_requests);
        split.Panel2.Controls.Add(_requestDetail);
        split.HandleCreated += (_, _) => split.SplitterDistance = split.Width * 3 / 5;
        split.Dock = DockStyle.Fill;
        var panel = new Panel();
        panel.Controls.AddRange([split, Toolbar(clear, _preserveLog, _typeFilter)]);
        return panel;
    }

    /// <summary>The list shows the rows the type filter lets through, in start order.</summary>
    private void ShowRows()
    {
        var network = _inspector.Network;
        _showingRows = true;
        _requests.BeginUpdate();
        _requests.Items.Clear();
        foreach (var row in network.Rows.Where(network.Shows))
        {
            var item = _rowItems[row];
            _requests.Items.Add(item);
            item.Selected = row == network.SelectedRow;
        }

        _requests.EndUpdate();
        _showingRows = false;
    }

    /// <summary>The list item of a request; it follows the request's messages.</summary>
    private ListViewItem RowItem(NetworkRequestRow row)
    {
        var item = new ListViewItem(["", "", "", "", "", ""]) { Tag = row, ToolTipText = row.Started.Url };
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

    private static void UpdateRow(ListViewItem item, NetworkRequestRow row)
    {
        item.SubItems[0].Text = row.Name;
        item.SubItems[1].Text = row.Started.Method;
        item.SubItems[2].Text = row.Status;
        item.SubItems[3].Text = row.TypeText;
        item.SubItems[4].Text = row.SizeText;
        item.SubItems[5].Text = row.TimeText;
        item.ForeColor = row.IsError ? ErrorColor : SystemColors.WindowText;
    }

    private void ShowRequestDetail()
    {
        _requestDetail.SuspendLayout();
        ClearLines(_requestDetail);
        if (_inspector.Network.SelectedRow is not { } row)
        {
            AddLine(_requestDetail, PlainLine("Select a request to see its headers and response.", MutedColor));
            _requestDetail.ResumeLayout();
            return;
        }

        foreach (var (section, lines) in row.Details())
        {
            AddLine(_requestDetail, Heading(section));
            foreach (var (name, value) in lines)
            {
                AddLine(_requestDetail, Code(name + ": " + value));
            }
        }

        if (row.Body is { } body)
        {
            AddLine(_requestDetail, Heading("Response"));
            AddLine(_requestDetail, ResponsePreview(body));
        }

        _requestDetail.ResumeLayout();
    }

    /// <summary>The response: an image as a picture (raster formats GDI+ decodes), anything else as text.</summary>
    private static Control ResponsePreview(ResponseBody body)
    {
        if (!body.Found)
        {
            return PlainLine("The response is not available.", MutedColor);
        }

        if (body.MimeType is { } mime && mime.StartsWith("image/", StringComparison.Ordinal) && mime != "image/svg+xml")
        {
            try
            {
                using var stream = new MemoryStream(body.Body);
                using var decoded = Image.FromStream(stream);
                var bitmap = new Bitmap(decoded);
                return new PictureBox
                {
                    Image = bitmap,
                    SizeMode = PictureBoxSizeMode.Zoom,
                    Width = Math.Min(bitmap.Width, 400),
                    Height = Math.Min(240, bitmap.Width == 0 ? 0 : Math.Min(bitmap.Width, 400) * bitmap.Height / bitmap.Width),
                };
            }
            catch (Exception exception) when (exception is ArgumentException or ExternalException)
            {
                return PlainLine($"The image cannot be shown ({body.Body.Length} bytes).", MutedColor);
            }
        }

        const int MaxPreview = 100_000;
        var text = Encoding.UTF8.GetString(body.Body.AsSpan(0, Math.Min(body.Body.Length, MaxPreview)));
        if (body.Body.Length > MaxPreview)
        {
            text += "\n…";
        }

        return Code(text.Length == 0 ? "(empty)" : text);
    }
}
