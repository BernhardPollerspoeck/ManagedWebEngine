using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace ManagedWebEngine.Host.Demo;

/// <summary>One window: back, forward, reload, the address bar and a loading indicator above the page and its scrollbar.</summary>
internal sealed class MainWindow : Window
{
    private readonly BrowserViewModel _model;
    private readonly string? _startUrl;
    private readonly CancellationTokenSource _closing = new();
    private readonly Button _back = new() { Content = "←", Width = 36 };
    private readonly Button _forward = new() { Content = "→", Width = 36 };
    private readonly Button _reload = new() { Content = "⟳", Width = 36 };
    private readonly TextBox _address = new() { VerticalContentAlignment = VerticalAlignment.Center };
    private readonly ProgressBar _loading = new() { IsIndeterminate = true, Height = 3, MinHeight = 3, IsVisible = false };
    private readonly TextBlock _error = new() { Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 4) };
    private readonly Border _errorBar;
    private readonly PageView _page = new();
    private readonly ScrollBar _scrollBar = new() { Orientation = Orientation.Vertical, Minimum = 0, Maximum = 0, AllowAutoHide = false };
    private float _documentHeight;

    public MainWindow(BrowserViewModel model, string? startUrl)
    {
        _model = model;
        _startUrl = startUrl;
        Title = model.WindowTitle;
        Width = 1100;
        Height = 800;

        foreach (var button in new[] { _back, _forward, _reload })
        {
            button.Margin = new Thickness(0, 0, 4, 0);
            button.HorizontalContentAlignment = HorizontalAlignment.Center;
        }

        ToolTip.SetTip(_back, "Back (Alt+Left)");
        ToolTip.SetTip(_forward, "Forward (Alt+Right)");
        ToolTip.SetTip(_reload, "Reload (F5)");
        _back.Click += (_, _) => Run(_model.GoBackAsync);
        _forward.Click += (_, _) => Run(_model.GoForwardAsync);
        _reload.Click += (_, _) => Run(_model.ReloadAsync);
        _address.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                Run(async () =>
                {
                    if (await _model.NavigateAsync(_address.Text ?? string.Empty))
                    {
                        _page.Focus();
                    }
                });
            }
        };

        var toolbar = new DockPanel { Margin = new Thickness(6), LastChildFill = true };
        DockPanel.SetDock(_back, Dock.Left);
        DockPanel.SetDock(_forward, Dock.Left);
        DockPanel.SetDock(_reload, Dock.Left);
        toolbar.Children.AddRange([_back, _forward, _reload, _address]);

        _errorBar = new Border { Background = new SolidColorBrush(Color.FromRgb(0xb9, 0x1c, 0x1c)), Child = _error, IsVisible = false };

        var content = new DockPanel();
        DockPanel.SetDock(toolbar, Dock.Top);
        DockPanel.SetDock(_loading, Dock.Top);
        DockPanel.SetDock(_errorBar, Dock.Top);
        DockPanel.SetDock(_scrollBar, Dock.Right);
        content.Children.AddRange([toolbar, _loading, _errorBar, _scrollBar, _page]);
        Content = content;

        _page.Connection = model.Connection;
        _page.Page = model.Page;
        _page.ViewportChanged += (width, height, scale) => Run(() => _model.SetViewportAsync(width, height, scale, _startUrl));
        _scrollBar.Scroll += (_, e) => _ = _model.Connection.SendAsync(new ScrollTo(_model.Page, 0, (float)e.NewValue)).AsTask();

        model.PropertyChanged += OnModelChanged;
        model.FrameArrived += _page.ShowFrame;
        model.CursorChanged += _page.SetCursor;
        model.ScrollChanged += (_, y) => _scrollBar.Value = y;
        model.DocumentSizeChanged += (_, height) =>
        {
            _documentHeight = height;
            UpdateScrollRange();
        };
        _page.SizeChanged += (_, _) => UpdateScrollRange();
        ScalingChanged += (_, _) => _page.ReportViewport();
        Opened += (_, _) => Run(() => _model.RunAsync(_closing.Token));
        UpdateButtons();
    }

    internal PageView PageView => _page;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled)
        {
            return;
        }

        if (e.Key == Key.F5 || (e.Key == Key.R && e.KeyModifiers == KeyModifiers.Control))
        {
            Run(_model.ReloadAsync);
        }
        else if (e.Key == Key.Left && e.KeyModifiers == KeyModifiers.Alt)
        {
            Run(_model.GoBackAsync);
        }
        else if (e.Key == Key.Right && e.KeyModifiers == KeyModifiers.Alt)
        {
            Run(_model.GoForwardAsync);
        }
        else if (e.Key == Key.L && e.KeyModifiers == KeyModifiers.Control)
        {
            _address.Focus();
            _address.SelectAll();
        }
        else
        {
            return;
        }

        e.Handled = true;
    }

    protected override void OnClosed(EventArgs e)
    {
        _closing.Cancel();
        base.OnClosed(e);
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(BrowserViewModel.Address):
                _address.Text = _model.Address;
                break;
            case nameof(BrowserViewModel.WindowTitle):
                Title = _model.WindowTitle;
                break;
            case nameof(BrowserViewModel.IsLoading):
                _loading.IsVisible = _model.IsLoading;
                break;
            case nameof(BrowserViewModel.Error):
                _error.Text = _model.Error;
                _errorBar.IsVisible = _model.Error is not null;
                break;
            case nameof(BrowserViewModel.CanGoBack) or nameof(BrowserViewModel.CanGoForward):
                UpdateButtons();
                break;
        }
    }

    private void UpdateButtons()
    {
        _back.IsEnabled = _model.CanGoBack;
        _forward.IsEnabled = _model.CanGoForward;
    }

    private void UpdateScrollRange()
    {
        var viewport = _page.Bounds.Height;
        _scrollBar.ViewportSize = viewport;
        _scrollBar.Maximum = Math.Max(0, _documentHeight - viewport);
        _scrollBar.LargeChange = viewport * 0.875;
        _scrollBar.SmallChange = 40;
    }

    /// <summary>Runs an action of the window; an unexpected exception is logged and shown, never crashes the app.</summary>
    private void Run(Func<Task> action) => _ = RunAsync(action);

    private async Task RunAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (OperationCanceledException) when (_closing.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            DemoLog.Error("Unexpected error in the window.", exception);
            _model.Error = $"Unexpected error: {exception.Message} (details in {DemoLog.FilePath})";
        }
    }
}
