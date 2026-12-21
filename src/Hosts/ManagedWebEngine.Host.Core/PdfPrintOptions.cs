namespace ManagedWebEngine.Host;

/// <summary>
/// How <see cref="WebViewCore.PrintToPdfAsync"/> prints a page to PDF (#1301). The page's own @page size wins over
/// <see cref="PaperSize"/> (as in Chrome's print dialog); <see cref="Margins"/> win over the page's @page margins.
/// </summary>
public sealed record PdfPrintOptions
{
    /// <summary>The paper: A4 by default, Letter, or any size in millimetres.</summary>
    public PdfPaperSize PaperSize { get; init; } = PdfPaperSize.A4;

    public PdfOrientation Orientation { get; init; } = PdfOrientation.Portrait;

    /// <summary>The margins; null takes the page's @page margins, else 1 cm.</summary>
    public PdfMargins? Margins { get; init; }

    /// <summary>The scale of the content, 0.1 to 2 (1: 100 %).</summary>
    public double Scale { get; init; } = 1;

    /// <summary>Background colours and images; off by default, as in Chrome.</summary>
    public bool PrintBackground { get; init; }

    /// <summary>The pages to print, 1-based, e.g. "1-3, 5, 8-"; empty prints all.</summary>
    public string PageRanges { get; init; } = string.Empty;

    /// <summary>
    /// Headers and footers as in Chrome (#1455): today's date in the host's culture (short date) and the page's title at the
    /// top, its URL and "page/pages" at the bottom; off by default. Left out where a margin is too small for them, and on an
    /// edge where the page has its own @page margin boxes.
    /// </summary>
    public bool HeadersAndFooters { get; init; }
}

/// <summary>A paper size in millimetres (portrait: the width is the shorter side).</summary>
public readonly record struct PdfPaperSize(double WidthMm, double HeightMm)
{
    public static PdfPaperSize A4 { get; } = new(210, 297);

    public static PdfPaperSize Letter { get; } = new(215.9, 279.4);
}

public enum PdfOrientation : byte { Portrait, Landscape }

/// <summary>Page margins in millimetres.</summary>
public readonly record struct PdfMargins(double TopMm, double RightMm, double BottomMm, double LeftMm)
{
    public static PdfMargins None { get; } = new(0, 0, 0, 0);
}
