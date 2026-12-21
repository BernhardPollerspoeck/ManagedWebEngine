namespace ManagedWebEngine.Host;

/// <summary>
/// How <see cref="WebViewCore.PrintAsync"/> prints a page through the operating system's print dialog (#1304). Paper,
/// orientation, pages and copies come from the dialog; the rest is as in <see cref="PdfPrintOptions"/>'s defaults (the
/// page's @page size and margins win, else 1 cm margins; scale 100 %).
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

    /// <summary>Background colours and images; off by default, as in Chrome and in <see cref="PdfPrintOptions"/>.</summary>
    public bool PrintBackground { get; init; }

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
