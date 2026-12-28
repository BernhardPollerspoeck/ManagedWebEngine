using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using ManagedWebEngine.Host.Printing;

namespace ManagedWebEngine.Host.Avalonia;

/// <summary>
/// The print preview of a <see cref="WebView"/> (#1485), as in Chrome: the page images on the left, the options on the right
/// (destination "Drucker" or "Als PDF speichern", pages, paper, orientation, margins, scale, backgrounds, headers and
/// footers). Every change lays the preview out anew (<see cref="WebViewCore.RenderPrintPreviewAsync"/>); page images are
/// rendered only for the pages in view, one request at a time, so large documents stay responsive. "Drucken" opens the
/// system print dialog with these options (<see cref="WebView.PrintAsync"/>), "Speichern" asks for a file name and writes
/// the PDF of these options (<see cref="WebView.PrintToPdfAsync"/>). Without a system print dialog "Drucker" is greyed out
/// with a hint. Closing the dialog ends the preview session (afterprint). Opened by <see cref="WebView.ShowPrintPreviewAsync"/>.
/// </summary>
public sealed class PrintPreviewDialog : Window
{
    // The preview's pages at 60 % of their CSS size: an A4 page is 476 x 674 DIPs.
    private const double PreviewZoom = 0.6;
    private const double PageGap = 16;

    private static readonly (string Name, PdfPaperSize Size)[] Papers =
    [
        ("A4", PdfPaperSize.A4), ("A3", new(297, 420)), ("A5", new(148, 210)), ("Letter", PdfPaperSize.Letter), ("Legal", new(215.9, 355.6)),
    ];

    // Standard: the page's @page margins, else 1 cm; Minimal: 5 mm.
    private static readonly (string Name, PdfMargins? Margins)[] MarginChoices =
    [
        ("Standard", null), ("Keine", PdfMargins.None), ("Minimal", new PdfMargins(5, 5, 5, 5)),
    ];

    private readonly WebView _view;
    private readonly ComboBox _destination = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBoxItem _printerItem = new() { Content = "Drucker" };
    private readonly ComboBoxItem _pdfItem = new() { Content = "Als PDF speichern" };
    private readonly TextBlock _printerHint = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, IsVisible = false, Opacity = 0.75 };
    private readonly TextBox _pages = new() { PlaceholderText = "Alle, oder z. B. 1-5, 8, 11-13" };
    private readonly TextBlock _pagesError = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Brushes.Firebrick, IsVisible = false };
    private readonly ComboBox _paper = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _orientation = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _margins = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly NumericUpDown _scale = new() { Minimum = 10, Maximum = 200, Increment = 10, Value = 100, FormatString = "0", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly CheckBox _backgrounds = new() { Content = "Hintergrundgrafiken" };
    private readonly CheckBox _headers = new() { Content = "Kopf- und Fußzeilen" };
    private readonly TextBlock _summary = new() { FontWeight = FontWeight.SemiBold };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Brushes.Firebrick, IsVisible = false };
    private readonly TextBlock _previewError = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Brushes.Firebrick, IsVisible = false };
    private readonly Button _print = new() { Content = "Drucken", MinWidth = 96, HorizontalContentAlignment = HorizontalAlignment.Center };
    private readonly Button _cancel = new() { Content = "Abbrechen", MinWidth = 96, HorizontalContentAlignment = HorizontalAlignment.Center };
    private readonly Button _previous = new() { Content = "‹", Padding = new Thickness(10, 2) };
    private readonly Button _next = new() { Content = "›", Padding = new Thickness(10, 2) };
    private readonly TextBlock _pageLabel = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0) };
    private readonly StackPanel _pagePanel = new() { Spacing = PageGap, Margin = new Thickness(24), HorizontalAlignment = HorizontalAlignment.Center };
    private readonly ScrollViewer _scroller = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly List<PageSlot> _slots = [];
    private bool _dirty = true;
    private bool _busy;
    private bool _closed;
    private bool _working;
    private int? _chosenPage;

    /// <summary>A preview of <paramref name="view"/>'s page; show it with <see cref="Window.ShowDialog(Window)"/> or <see cref="WebView.ShowPrintPreviewAsync"/>.</summary>
    public PrintPreviewDialog(WebView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        _view = view;
        Title = "Drucken";
        Width = 960;
        Height = 720;
        MinWidth = 640;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SystemPrintAvailable = view.Core.IsSystemPrintAvailableAsync;
        Printer = view.PrintAsync;
        ChoosePdfPath = AskForPdfPathAsync;

        _destination.ItemsSource = new[] { _printerItem, _pdfItem };
        _destination.SelectedItem = _pdfItem;
        // Until the check answers, "Drucker" waits greyed out.
        _printerItem.IsEnabled = false;
        _paper.ItemsSource = Papers.Select(paper => paper.Name).ToArray();
        _paper.SelectedIndex = 0;
        _orientation.ItemsSource = new[] { "Hochformat", "Querformat" };
        _orientation.SelectedIndex = 0;
        _margins.ItemsSource = MarginChoices.Select(choice => choice.Name).ToArray();
        _margins.SelectedIndex = 0;
        _destination.SelectionChanged += (_, _) => _print.Content = IsPdf ? "Speichern" : "Drucken";
        _pages.TextChanged += (_, _) => Refresh();
        _paper.SelectionChanged += (_, _) => Refresh();
        _orientation.SelectionChanged += (_, _) => Refresh();
        _margins.SelectionChanged += (_, _) => Refresh();
        _scale.ValueChanged += (_, _) => Refresh();
        _backgrounds.IsCheckedChanged += (_, _) => Refresh();
        _headers.IsCheckedChanged += (_, _) => Refresh();
        _print.Classes.Add("accent");
        _print.Click += (_, _) => _ = PrintOrSaveAsync();
        _cancel.Click += (_, _) => Close();
        _previous.Click += (_, _) => GoToPage(CurrentPageIndex - 1);
        _next.Click += (_, _) => GoToPage(CurrentPageIndex + 1);
        ToolTip.SetTip(_previous, "Vorherige Seite");
        ToolTip.SetTip(_next, "Nächste Seite");
        _scroller.Content = _pagePanel;
        _scroller.ScrollChanged += (_, _) =>
        {
            UpdatePageLabel();
            Pump();
        };

        var options = new StackPanel { Spacing = 6, Margin = new Thickness(16) };
        options.Children.Add(new TextBlock { Text = "Drucken", FontSize = 20, FontWeight = FontWeight.SemiBold });
        options.Children.Add(_summary);
        Add(options, "Ziel", _destination);
        options.Children.Add(_printerHint);
        Add(options, "Seiten", _pages);
        options.Children.Add(_pagesError);
        Add(options, "Papierformat", _paper);
        Add(options, "Ausrichtung", _orientation);
        Add(options, "Ränder", _margins);
        Add(options, "Skalierung (%)", _scale);
        options.Children.Add(new TextBlock { Text = "Optionen", Margin = new Thickness(0, 8, 0, 0), Opacity = 0.75 });
        options.Children.Add(_backgrounds);
        options.Children.Add(_headers);
        options.Children.Add(_previewError);
        options.Children.Add(_status);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(16) };
        buttons.Children.Add(_print);
        buttons.Children.Add(_cancel);
        var side = new DockPanel { Width = 300 };
        DockPanel.SetDock(buttons, Dock.Bottom);
        side.Children.Add(buttons);
        side.Children.Add(new ScrollViewer { Content = options });

        var navigation = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(8) };
        navigation.Children.Add(_previous);
        navigation.Children.Add(_pageLabel);
        navigation.Children.Add(_next);
        var preview = new DockPanel { Background = new SolidColorBrush(Color.FromRgb(0x52, 0x56, 0x59)) };
        var navigationBar = new Border { Child = navigation, Background = new SolidColorBrush(Color.FromRgb(0x3c, 0x3f, 0x41)) };
        DockPanel.SetDock(navigationBar, Dock.Bottom);
        preview.Children.Add(navigationBar);
        preview.Children.Add(_scroller);
        _pageLabel.Foreground = Brushes.White;

        var root = new DockPanel();
        DockPanel.SetDock(side, Dock.Right);
        root.Children.Add(side);
        root.Children.Add(preview);
        Content = root;

        Opened += (_, _) =>
        {
            _ = CheckPrinterAsync();
            Pump();
        };
        Closed += (_, _) =>
        {
            _closed = true;
            _view.Core.EndPrintPreview();
        };
    }

    /// <summary>Whether the system has a print dialog; the web view core's check. Tests replace it before the dialog opens.</summary>
    internal Func<Task<bool>> SystemPrintAvailable { get; set; }

    /// <summary>"Drucken": the web view's system print dialog. Tests replace it.</summary>
    internal Func<SystemPrintOptions?, Task<SystemPrintResult>> Printer { get; set; }

    /// <summary>"Speichern": where to save the PDF (the storage provider's save dialog); null cancels. Tests replace it.</summary>
    internal Func<string, Task<string?>> ChoosePdfPath { get; set; }

    /// <summary>The document's page count in the preview's layout, of the last preview.</summary>
    internal int TotalPages { get; private set; }

    /// <summary>The pages the preview shows (the selected ones of the document), 1-based numbers of the document.</summary>
    internal IReadOnlyList<int> PageNumbers => _slots.Select(slot => slot.Number).ToList();

    /// <summary>The page numbers whose image has been rendered for the current options.</summary>
    internal IReadOnlyList<int> RenderedPages => _slots.Where(slot => slot.Image.Source is not null).Select(slot => slot.Number).ToList();

    /// <summary>The number and size of a page's image (its pixels are in the bitmap only), or null while it is not rendered.</summary>
    internal PrintPreviewPage? PageImage(int number) => _slots.FirstOrDefault(slot => slot.Number == number)?.Page;

    /// <summary>The size of a page's sheet in the preview (DIPs) and its top in the scrolled panel, or null for a page not shown.</summary>
    internal (double Width, double Height, double Top)? Sheet(int number) =>
        _slots.FirstOrDefault(slot => slot.Number == number) is { } slot ? (slot.Image.Width, slot.Height, slot.Top) : null;

    /// <summary>The pixels of a page's image as shown (BGRA8 premultiplied, tightly packed), or null while it is not rendered.</summary>
    internal unsafe byte[]? PagePixels(int number)
    {
        if (_slots.FirstOrDefault(slot => slot.Number == number) is not { Image.Source: WriteableBitmap bitmap })
        {
            return null;
        }

        using var source = bitmap.Lock();
        var rowBytes = bitmap.PixelSize.Width * 4;
        var pixels = new byte[rowBytes * bitmap.PixelSize.Height];
        for (var y = 0; y < bitmap.PixelSize.Height; y++)
        {
            new ReadOnlySpan<byte>((byte*)source.Address + (y * source.RowBytes), rowBytes).CopyTo(pixels.AsSpan(y * rowBytes));
        }

        return pixels;
    }

    /// <summary>True while the preview lays out or renders, or prints or saves.</summary>
    internal bool IsBusy => _busy || _dirty || _working;

    /// <summary>Whether "Drucker" can be chosen; false until the check answers and without a system print dialog.</summary>
    internal bool IsPrinterAvailable => _printerItem.IsEnabled;

    /// <summary>The hint below the destination, or null when it is hidden.</summary>
    internal string? PrinterHint => _printerHint.IsVisible ? _printerHint.Text : null;

    /// <summary>The error of the last preview request, or null.</summary>
    internal string? PreviewError => _previewError.IsVisible ? _previewError.Text : null;

    /// <summary>The error of the last "Drucken" or "Speichern", or null; it stays until the next one.</summary>
    internal string? Status => _status.IsVisible ? _status.Text : null;

    /// <summary>The text of the page navigation, e.g. "Seite 2 von 5".</summary>
    internal string PageLabel => _pageLabel.Text ?? string.Empty;

    /// <summary>The PDF "Speichern" wrote, or null.</summary>
    internal string? SavedPath { get; private set; }

    /// <summary>The number of pages of the PDF "Speichern" wrote.</summary>
    internal int SavedPageCount { get; private set; }

    /// <summary>The 0-based index of the page at the top of the preview.</summary>
    internal int CurrentPageIndex { get; private set; }

    /// <summary>"Als PDF speichern" (true) or "Drucker" (false).</summary>
    internal bool IsPdf
    {
        get => _destination.SelectedItem == _pdfItem;
        set => _destination.SelectedItem = value ? _pdfItem : _printerItem;
    }

    internal TextBox PagesBox => _pages;

    internal ComboBox PaperBox => _paper;

    internal ComboBox OrientationBox => _orientation;

    internal ComboBox MarginsBox => _margins;

    internal NumericUpDown ScaleBox => _scale;

    internal CheckBox BackgroundsBox => _backgrounds;

    internal CheckBox HeadersBox => _headers;

    internal Button PrintButton => _print;

    /// <summary>The options as the preview, the printout and the PDF use them.</summary>
    internal PdfPrintOptions Options => new()
    {
        PaperSize = Papers[Math.Max(0, _paper.SelectedIndex)].Size,
        Orientation = _orientation.SelectedIndex == 1 ? PdfOrientation.Landscape : PdfOrientation.Portrait,
        Margins = MarginChoices[Math.Max(0, _margins.SelectedIndex)].Margins,
        Scale = (double)(_scale.Value ?? 100) / 100,
        PrintBackground = _backgrounds.IsChecked == true,
        PageRanges = _pages.Text?.Trim() ?? string.Empty,
        HeadersAndFooters = _headers.IsChecked == true,
    };

    /// <summary>Scrolls the preview so the page at <paramref name="index"/> (0-based among the shown pages) is at its top.</summary>
    internal void GoToPage(int index)
    {
        if (_slots.Count == 0)
        {
            return;
        }

        index = Math.Clamp(index, 0, _slots.Count - 1);
        _scroller.Offset = new Vector(_scroller.Offset.X, _slots[index].Top);
        // The last pages may not reach the top of the view (the scroller stops at its end): the chosen page stays current there.
        _chosenPage = index;
        UpdatePageLabel();
        Pump();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }

    private static void Add(StackPanel panel, string label, Control control)
    {
        panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 8, 0, 0), Opacity = 0.75 });
        panel.Children.Add(control);
    }

    private async Task CheckPrinterAsync()
    {
        bool available;
        try
        {
            available = await SystemPrintAvailable();
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            available = false;
        }

        SetPrinterAvailable(available);
    }

    private void SetPrinterAvailable(bool available)
    {
        _printerItem.IsEnabled = available;
        _printerHint.Text = available ? null : "Kein Druckdialog des Systems verfügbar (kein Druckportal oder kein Drucker). Als PDF speichern geht immer.";
        _printerHint.IsVisible = !available;
        IsPdf = !available;
        _print.Content = IsPdf ? "Speichern" : "Drucken";
    }

    // An option changed: lay the preview out anew once the running request is done.
    private void Refresh()
    {
        _dirty = true;
        Pump();
    }

    // One request at a time: first the layout of changed options (the page count and the first page's size), then the
    // images of the pages in view that have none.
    private async void Pump()
    {
        if (_busy || _closed || !IsVisible)
        {
            return;
        }

        _busy = true;
        try
        {
            while (!_closed)
            {
                if (_dirty)
                {
                    _dirty = false;
                    await LayOutAsync();
                    continue;
                }

                var missing = VisibleSlots().Where(slot => !slot.Requested).ToList();
                if (missing.Count == 0)
                {
                    break;
                }

                foreach (var slot in missing)
                {
                    slot.Requested = true;
                }

                var pages = missing.Count == 1 ? $"{missing[0].Number}" : $"{missing[0].Number}-{missing[^1].Number}";
                var rendered = await RenderAsync(Options, pages);
                if (rendered is null)
                {
                    // A failed request is asked again the next time these pages are in view.
                    foreach (var slot in missing)
                    {
                        slot.Requested = false;
                    }

                    break;
                }

                if (!_dirty)
                {
                    var resized = false;
                    foreach (var page in rendered.Pages)
                    {
                        resized |= _slots.FirstOrDefault(slot => slot.Number == page.Number)?.Show(page) ?? false;
                    }

                    if (resized)
                    {
                        Restack();
                    }
                }
            }
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task LayOutAsync()
    {
        var options = Options;
        List<(int From, int To)> ranges;
        try
        {
            ranges = PrintRanges.Parse(options.PageRanges);
            _pagesError.IsVisible = false;
        }
        catch (InvalidOperationException)
        {
            _pagesError.Text = "Ungültiger Seitenbereich, z. B. 1-5, 8, 11-13";
            _pagesError.IsVisible = true;
            // No pages for options that cannot be printed: nothing is shown or asked for until the range is valid again.
            ClearPages();
            return;
        }

        // The first selected page tells the page count and the page size.
        var first = ranges.Count == 0 ? 1 : ranges.Min(range => range.From);
        if (await RenderAsync(options, $"{first}") is not { } preview)
        {
            // The pages of the old options do not fit the new ones: none are shown until the next change lays out again.
            ClearPages();
            return;
        }

        if (_dirty)
        {
            return;
        }

        TotalPages = preview.TotalPages;
        var numbers = Enumerable.Range(1, preview.TotalPages)
            .Where(number => ranges.Count == 0 || ranges.Any(range => number >= range.From && number <= range.To)).ToList();
        var size = preview.Pages.Count > 0
            ? (preview.Pages[0].WidthMm, preview.Pages[0].HeightMm)
            : options.Orientation == PdfOrientation.Landscape
                ? (options.PaperSize.HeightMm, options.PaperSize.WidthMm)
                : (options.PaperSize.WidthMm, options.PaperSize.HeightMm);
        _slots.Clear();
        _pagePanel.Children.Clear();
        _chosenPage = null;
        var top = _pagePanel.Margin.Top;
        foreach (var number in numbers)
        {
            var slot = new PageSlot(number, size.Item1 * 96 / 25.4 * PreviewZoom, size.Item2 * 96 / 25.4 * PreviewZoom, top);
            top += slot.Height + PageGap + 20;
            _slots.Add(slot);
            _pagePanel.Children.Add(slot.Root);
        }

        if (preview.Pages.Count > 0 && _slots.Count > 0)
        {
            _slots[0].Show(preview.Pages[0]);
            _slots[0].Requested = true;
        }

        _summary.Text = numbers.Count == 1 ? "1 Seite" : $"{numbers.Count} Seiten";
        _print.IsEnabled = numbers.Count > 0;
        _scroller.Offset = new Vector(_scroller.Offset.X, 0);
        CurrentPageIndex = 0;
        UpdatePageLabel();
        // The new slots are measured before the visible ones are known.
        UpdateLayout();
    }

    // A page of another size than the first (a named @page, a landscape page between portrait ones) moves the pages below it.
    private void Restack()
    {
        var top = _pagePanel.Margin.Top;
        foreach (var slot in _slots)
        {
            slot.Top = top;
            top += slot.Height + PageGap + 20;
        }

        UpdateLayout();
        UpdatePageLabel();
    }

    private void ClearPages()
    {
        _slots.Clear();
        _pagePanel.Children.Clear();
        _chosenPage = null;
        _summary.Text = "Keine Seiten";
        _print.IsEnabled = false;
        UpdatePageLabel();
    }

    private async Task<PrintPreview?> RenderAsync(PdfPrintOptions options, string pages)
    {
        try
        {
            var preview = await _view.Core.RenderPrintPreviewAsync(options, PreviewZoom * RenderScaling, pages);
            _previewError.IsVisible = false;
            return preview;
        }
        catch (InvalidOperationException exception)
        {
            _previewError.Text = $"Vorschau nicht möglich: {exception.Message}";
            _previewError.IsVisible = true;
            return null;
        }
    }

    // The slots that overlap the scroller's viewport (and the next page below it).
    private IEnumerable<PageSlot> VisibleSlots()
    {
        var from = _scroller.Offset.Y;
        var to = from + Math.Max(_scroller.Viewport.Height, 1);
        return _slots.Where(slot => slot.Top + slot.Height >= from && slot.Top <= to);
    }

    private void UpdatePageLabel()
    {
        if (_slots.Count == 0)
        {
            _pageLabel.Text = "Keine Seiten";
            _previous.IsEnabled = _next.IsEnabled = false;
            return;
        }

        var offset = _scroller.Offset.Y;
        var end = Math.Max(0, _scroller.Extent.Height - _scroller.Viewport.Height);
        if (_chosenPage is { } chosen && chosen < _slots.Count
            && (Math.Abs(offset - _slots[chosen].Top) < 1 || (_slots[chosen].Top >= end && Math.Abs(offset - end) < 1)))
        {
            CurrentPageIndex = chosen;
        }
        else
        {
            // Scrolled by the person: the page at the upper third of the view.
            _chosenPage = null;
            var middle = offset + (_scroller.Viewport.Height / 3);
            CurrentPageIndex = Math.Max(0, _slots.FindLastIndex(slot => slot.Top <= middle));
        }

        _pageLabel.Text = $"Seite {CurrentPageIndex + 1} von {_slots.Count}";
        _previous.IsEnabled = CurrentPageIndex > 0;
        _next.IsEnabled = CurrentPageIndex < _slots.Count - 1;
    }

    private async Task PrintOrSaveAsync()
    {
        if (_working)
        {
            return;
        }

        _working = true;
        _status.IsVisible = false;
        var options = Options;
        try
        {
            if (!IsPdf)
            {
                // The preview owns the system dialog: it stays blocked while the dialog is open (the web view's window is
                // blocked by the preview already).
                var owner = TryGetPlatformHandle() is { HandleDescriptor: "HWND" or "XID" } handle ? handle.Handle : 0;
                var result = await Printer(new SystemPrintOptions
                {
                    OwnerWindow = owner, Title = _view.Title, PaperSize = options.PaperSize, Orientation = options.Orientation, Margins = options.Margins,
                    Scale = options.Scale, PrintBackground = options.PrintBackground, PageRanges = options.PageRanges,
                    HeadersAndFooters = options.HeadersAndFooters,
                });
                if (result == SystemPrintResult.Printed)
                {
                    Close();
                }
                else if (result == SystemPrintResult.NotAvailable)
                {
                    SetPrinterAvailable(false);
                }

                return;
            }

            var title = string.Concat(_view.Title.Split(Path.GetInvalidFileNameChars())).Trim();
            if (await ChoosePdfPath((title.Length > 0 ? title : "Seite") + ".pdf") is not { } path)
            {
                return;
            }

            await using (var file = File.Create(path))
            {
                SavedPageCount = await _view.PrintToPdfAsync(file, options);
            }

            SavedPath = path;
            Close();
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            _status.Text = (IsPdf ? "Speichern fehlgeschlagen: " : "Drucken fehlgeschlagen: ") + exception.Message;
            _status.IsVisible = true;
        }
        finally
        {
            _working = false;
        }
    }

    private async Task<string?> AskForPdfPathAsync(string suggestedName)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Als PDF speichern",
            SuggestedFileName = suggestedName,
            DefaultExtension = "pdf",
            FileTypeChoices = [new FilePickerFileType("PDF") { Patterns = ["*.pdf"] }],
            SuggestedStartLocation = await StorageProvider.TryGetWellKnownFolderAsync(WellKnownFolder.Documents),
        });
        return file?.TryGetLocalPath();
    }

    // A page of the preview: a white sheet of the page's size, its image once rendered, and its number below.
    private sealed class PageSlot
    {
        public PageSlot(int number, double width, double height, double top)
        {
            Number = number;
            Height = height;
            Top = top;
            Image = new Image { Width = width, Height = height, Stretch = Stretch.Fill };
            Root = new StackPanel { Spacing = 4 };
            _sheet = new Border
            {
                Width = width, Height = height, Background = Brushes.White, Child = Image,
                BoxShadow = BoxShadows.Parse("0 1 4 0 #60000000"),
            };
            Root.Children.Add(_sheet);
            Root.Children.Add(new TextBlock
            {
                Text = number.ToString(CultureInfo.CurrentCulture), Foreground = Brushes.White, FontSize = 12, Height = 16,
                HorizontalAlignment = HorizontalAlignment.Center,
            });
        }

        public int Number { get; }

        private readonly Border _sheet;

        public double Height { get; private set; }

        public double Top { get; set; }

        public Image Image { get; }

        public StackPanel Root { get; }

        public bool Requested { get; set; }

        public PrintPreviewPage? Page { get; private set; }

        /// <summary>Shows the page's image at its own size; true when that size differs from the sheet's so far.</summary>
        public unsafe bool Show(PrintPreviewPage page)
        {
            // The pixels live on in the bitmap only, so a page in view costs one image.
            Page = page with { Pixels = [] };
            var (width, height) = (page.WidthMm * 96 / 25.4 * PreviewZoom, page.HeightMm * 96 / 25.4 * PreviewZoom);
            var resized = Math.Abs(width - _sheet.Width) > 0.5 || Math.Abs(height - Height) > 0.5;
            if (resized)
            {
                _sheet.Width = Image.Width = width;
                _sheet.Height = Image.Height = Height = height;
            }

            if (page.PixelWidth <= 0 || page.PixelHeight <= 0)
            {
                return resized;
            }

            var bitmap = new WriteableBitmap(new PixelSize(page.PixelWidth, page.PixelHeight), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
            using (var target = bitmap.Lock())
            {
                var rowBytes = page.PixelWidth * 4;
                for (var y = 0; y < page.PixelHeight; y++)
                {
                    page.Pixels.AsSpan(y * rowBytes, rowBytes).CopyTo(new Span<byte>((byte*)target.Address + (y * target.RowBytes), rowBytes));
                }
            }

            Image.Source = bitmap;
            return resized;
        }
    }
}
