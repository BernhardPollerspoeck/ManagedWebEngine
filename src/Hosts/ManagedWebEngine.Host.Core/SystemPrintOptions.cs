namespace ManagedWebEngine.Host;

/// <summary>
/// How <see cref="WebViewCore.PrintAsync"/> prints a page through the operating system's print dialog (#1304): the options
/// of the print preview, as in <see cref="PdfPrintOptions"/> (#1484). The dialog opens with the paper, orientation and pages
/// set here; what the person changes there (paper, orientation, pages) wins, and printer, copies, duplex and colour are chosen
/// there. Margins, scale, backgrounds and headers and footers print as set here, so the printout is the preview.
/// </summary>
public sealed record SystemPrintOptions
{
    /// <summary>
    /// The window that owns the dialog: its HWND on Windows, its X11 window id on Linux; 0 for none. The wrappers' PrintAsync
    /// fills in their window.
    /// </summary>
    public nint OwnerWindow { get; init; }

    /// <summary>The name of the print job in the printer's queue, e.g. the page's title; empty: "Page".</summary>
    public string Title { get; init; } = string.Empty;

    /// <summary>The paper the dialog opens with: A4 by default, as in <see cref="PdfPrintOptions.PaperSize"/>.</summary>
    public PdfPaperSize PaperSize { get; init; } = PdfPaperSize.A4;

    /// <summary>The orientation the dialog opens with.</summary>
    public PdfOrientation Orientation { get; init; } = PdfOrientation.Portrait;

    /// <summary>The margins; null takes the page's @page margins, else 1 cm, as in <see cref="PdfPrintOptions.Margins"/>.</summary>
    public PdfMargins? Margins { get; init; }

    /// <summary>The scale of the content, 0.1 to 2 (1: 100 %), as in <see cref="PdfPrintOptions.Scale"/>.</summary>
    public double Scale { get; init; } = 1;

    /// <summary>Background colours and images; off by default, as in Chrome and in <see cref="PdfPrintOptions"/>.</summary>
    public bool PrintBackground { get; init; }

    /// <summary>The pages the dialog opens with, 1-based, e.g. "1-3, 5, 8-"; empty: all, as in <see cref="PdfPrintOptions.PageRanges"/>.</summary>
    public string PageRanges { get; init; } = string.Empty;

    /// <summary>Headers and footers (date, title, URL, page numbers) as <see cref="PdfPrintOptions.HeadersAndFooters"/>; off by default.</summary>
    public bool HeadersAndFooters { get; init; }
}

/// <summary>How a <see cref="WebViewCore.PrintAsync"/> ended.</summary>
public enum SystemPrintResult : byte
{
    /// <summary>The page went to the printer (or the print system took it).</summary>
    Printed,

    /// <summary>The person closed the dialog without printing.</summary>
    Cancelled,

    /// <summary>
    /// The system has no print dialog for the app: no xdg-desktop-portal with the Print interface on Linux, no printer on
    /// Windows, or another system. The host may print to PDF instead.
    /// </summary>
    NotAvailable,
}
