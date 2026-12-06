using System.ComponentModel;
using System.Drawing;
using System.Windows.Forms;
using ManagedWebEngine.Host.Demo;
using ManagedWebEngine.Host.WinForms.DevTools;

namespace ManagedWebEngine.Host.WinForms.Demo;

/// <summary>
/// One window: back, forward, reload, the address bar and a loading indicator above the web view (the page and its
/// scrollbar). Ctrl+Plus, Ctrl+Minus and Ctrl+0 zoom the page; F5 or Ctrl+R reload, Alt+Left and Alt+Right go back and
/// forward, Ctrl+L selects the address, Ctrl+P prints through the print dialog (#1304). F12 docks the inspector (<see cref="DevToolsView"/>) below the page and closes it again.
/// </summary>
[DesignerCategory("Code")]
internal sealed class MainForm : Form
{
    public const string WindowProductName = "ManagedWebEngine WinForms Demo";

    /// <summary>The zoom steps of Ctrl+Plus and Ctrl+Minus (1 is 100 %), as in the Avalonia demo.</summary>
    internal static readonly double[] ZoomSteps = [0.25, 0.33, 0.5, 0.67, 0.75, 0.8, 0.9, 1, 1.1, 1.25, 1.5, 1.75, 2, 2.5, 3, 4, 5];

    private readonly Button _back = new() { Text = "←", Width = 36, Dock = DockStyle.Left };
    private readonly Button _forward = new() { Text = "→", Width = 36, Dock = DockStyle.Left };
    private readonly Button _reload = new() { Text = "⟳", Width = 36, Dock = DockStyle.Left };
    private readonly TextBox _address = new() { Dock = DockStyle.Fill };
    private readonly ProgressBar _loading = new() { Style = ProgressBarStyle.Marquee, Height = 3, Dock = DockStyle.Top, Visible = false };
    private readonly Label _error = new()
    {
        Dock = DockStyle.Top, AutoSize = false, Height = 28, ForeColor = Color.White, BackColor = Color.FromArgb(0xb9, 0x1c, 0x1c),
        Padding = new Padding(8, 4, 8, 4), Visible = false,
    };
    private readonly WebView _view = new() { Dock = DockStyle.Fill };
    private readonly DevToolsView _devTools = new() { Dock = DockStyle.Fill };
    private readonly SplitContainer _pageArea = new()
    {
        Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterWidth = 4, Panel2Collapsed = true,
    };

    public MainForm(IEngineConnection connection, string? startUrl)
    {
        Text = WindowTitleFor(string.Empty);
        ClientSize = new Size(1100, 800);
        KeyPreview = true;

        var tips = new ToolTip();
        tips.SetToolTip(_back, "Back (Alt+Left)");
        tips.SetToolTip(_forward, "Forward (Alt+Right)");
        tips.SetToolTip(_reload, "Reload (F5)");
        _back.Click += (_, _) => _view.GoBack();
        _forward.Click += (_, _) => _view.GoForward();
        _reload.Click += (_, _) => _view.Reload();
        _address.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                if (AddressNormalizer.Normalize(_address.Text) is { } url)
                {
                    _view.Navigate(url);
                    _view.Focus();
                }
            }
        };

        var toolbar = new Panel { Dock = DockStyle.Top, Height = _address.PreferredHeight + 12, Padding = new Padding(6) };
        // Docked controls are laid out from the last added: the address fills what the buttons leave.
        toolbar.Controls.AddRange([_address, _reload, _forward, _back]);
        // The page above, the inspector below it (collapsed until F12).
        _pageArea.Panel1.Controls.Add(_view);
        _pageArea.Panel2.Controls.Add(_devTools);
        Controls.AddRange([_pageArea, _error, _loading, toolbar]);

        _view.Connection = connection;
        _devTools.Connection = connection;
        _devTools.Page = _view.Page;
        // The web view reads the connection; the inspector gets the page's messages from it.
        _view.EngineMessageReceived += (_, message) => _devTools.HandleMessage(message);
        _view.StateChanged += (_, _) => SyncState();
        _view.Error += (_, e) =>
        {
            DemoLog.Error(e.Message, e.Exception);
            ShowError(e.Exception is null ? e.Message : $"Unexpected error: {e.Exception.Message} (details in {DemoLog.FilePath})");
        };
        // The web view shows the crash page with Reload; the log keeps why.
        _view.Crashed += (_, e) => DemoLog.Error($"The page's renderer is gone ({e.Reason}): {e.Message}");
        _view.ConsoleMessageReceived += (_, e) => DemoLog.Console(new ConsoleMessage(_view.Page, e.Level, e.Text, e.Source, e.Line));
        // The page's window.print() opens the print dialog, as Ctrl+P does (#1304).
        Printer = _view.PrintAsync;
        _view.PrintRequested += (_, _) => _ = PrintAsync();
        if (startUrl is not null && AddressNormalizer.Normalize(startUrl) is { } start)
        {
            _view.Navigate(start);
        }

        SyncState();
    }

    internal WebView WebView => _view;

    internal DevToolsView DevTools => _devTools;

    internal SplitContainer PageArea => _pageArea;

    internal TextBox Address => _address;

    internal Button BackButton => _back;

    internal Button ForwardButton => _forward;

    /// <summary>The window title for a page title.</summary>
    internal static string WindowTitleFor(string pageTitle) =>
        string.IsNullOrWhiteSpace(pageTitle) ? WindowProductName : $"{pageTitle.Trim()} - {WindowProductName}";

    /// <summary>The next zoom step above <paramref name="zoom"/>, at most the last one.</summary>
    internal static double ZoomIn(double zoom) => ZoomSteps.FirstOrDefault(step => step > zoom + 0.001, ZoomSteps[^1]);

    /// <summary>The next zoom step below <paramref name="zoom"/>, at least the first one.</summary>
    internal static double ZoomOut(double zoom) => ZoomSteps.LastOrDefault(step => step < zoom - 0.001, ZoomSteps[0]);

    /// <summary>F12: docks the inspector below the page (a third of the window, resizable) or closes it.</summary>
    internal void ToggleDevTools()
    {
        var open = !_devTools.IsInspectorOpen;
        _pageArea.Panel2Collapsed = !open;
        if (open)
        {
            // The inspector takes a third of the area, at least 200 px where the window has room for it.
            var page = _pageArea.Height - _pageArea.SplitterWidth - Math.Max(200, _pageArea.Height / 3);
            _pageArea.SplitterDistance = Math.Clamp(page, _pageArea.Panel1MinSize,
                Math.Max(_pageArea.Panel1MinSize, _pageArea.Height - _pageArea.Panel2MinSize - _pageArea.SplitterWidth));
        }

        _devTools.IsInspectorOpen = open;
    }

    /// <summary>Shows an error (the renderer did not start, an unexpected error) until the next navigation.</summary>
    internal void ShowError(string? message)
    {
        _error.Text = message;
        _error.Visible = message is not null;
    }

    /// <summary>The window's shortcuts; returns whether the key was one of them.</summary>
    /// <summary>Prints the page through Windows' print dialog (#1304): the web view's PrintAsync; tests put a fake in.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Func<SystemPrintOptions?, Task<SystemPrintResult>> Printer { get; set; }

    /// <summary>Ctrl+P and window.print() (#1304): the print dialog with the page's title as the job's name; failures show in the red bar.</summary>
    internal async Task PrintAsync()
    {
        try
        {
            if (await Printer(new SystemPrintOptions { Title = _view.Title }) == SystemPrintResult.NotAvailable)
            {
                ShowError("Printing is not available: no printer is installed.");
            }
        }
        catch (InvalidOperationException exception)
        {
            DemoLog.Error($"Printing failed: {exception.Message}", exception);
            ShowError($"Printing failed: {exception.Message}");
        }
    }

    internal bool HandleShortcut(Keys keyData)
    {
        var key = keyData & Keys.KeyCode;
        var modifiers = keyData & Keys.Modifiers;
        var control = modifiers is Keys.Control or (Keys.Control | Keys.Shift);
        if (key == Keys.F5 && modifiers == Keys.None || key == Keys.R && modifiers == Keys.Control)
        {
            _view.Reload();
        }
        else if (key == Keys.Left && modifiers == Keys.Alt)
        {
            _view.GoBack();
        }
        else if (key == Keys.Right && modifiers == Keys.Alt)
        {
            _view.GoForward();
        }
        else if (key == Keys.F12 && modifiers == Keys.None)
        {
            ToggleDevTools();
        }
        else if (key == Keys.P && modifiers == Keys.Control)
        {
            _ = PrintAsync();
        }
        else if (key == Keys.L && modifiers == Keys.Control)
        {
            _address.Focus();
            _address.SelectAll();
        }
        else if (control && key is Keys.Oemplus or Keys.Add)
        {
            _view.ZoomFactor = ZoomIn(_view.ZoomFactor);
        }
        else if (control && key is Keys.OemMinus or Keys.Subtract)
        {
            _view.ZoomFactor = ZoomOut(_view.ZoomFactor);
        }
        else if (modifiers == Keys.Control && key is Keys.D0 or Keys.NumPad0)
        {
            _view.ZoomFactor = 1;
        }
        else
        {
            return false;
        }

        return true;
    }

    /// <summary>The shortcuts work wherever the focus is (the page, the address bar).</summary>
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData) => HandleShortcut(keyData) || base.ProcessCmdKey(ref msg, keyData);

    private string? _shownSource;

    private void SyncState()
    {
        if (_view.Source != _shownSource)
        {
            _shownSource = _view.Source;
            _address.Text = _view.Source;
            ShowError(null);
        }

        Text = WindowTitleFor(_view.Title);
        _loading.Visible = _view.IsLoading;
        _back.Enabled = _view.CanGoBack;
        _forward.Enabled = _view.CanGoForward;
    }
}
