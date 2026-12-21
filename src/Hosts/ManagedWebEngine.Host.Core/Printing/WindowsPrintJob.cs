using System.Globalization;

namespace ManagedWebEngine.Host.Printing;

/// <summary>What the Windows print dialog returned (#1304): the printer's page in device units, the chosen pages and copies.</summary>
/// <param name="PhysicalWidth">PHYSICALWIDTH of the printer's DC: the paper's width in device pixels, as oriented.</param>
/// <param name="PhysicalHeight">PHYSICALHEIGHT: the paper's height in device pixels, as oriented.</param>
/// <param name="DpiX">LOGPIXELSX: device pixels per inch across.</param>
/// <param name="DpiY">LOGPIXELSY: device pixels per inch down.</param>
/// <param name="OffsetX">PHYSICALOFFSETX: the left edge of the printable area on the paper.</param>
/// <param name="OffsetY">PHYSICALOFFSETY: the top edge of the printable area on the paper.</param>
/// <param name="PageRanges">The chosen page ranges, 1-based and inclusive; empty for all pages.</param>
/// <param name="Copies">The number of copies (at least 1).</param>
/// <param name="Collate">Whole sets one after the other (1 2 3, 1 2 3) instead of each page n times (1 1 2 2 3 3).</param>
internal sealed record WindowsPrintChoice(int PhysicalWidth, int PhysicalHeight, int DpiX, int DpiY, int OffsetX, int OffsetY,
    IReadOnlyList<(int From, int To)> PageRanges, int Copies, bool Collate);

/// <summary>
/// The print job of a dialog result (#1304): the print layout (paper, orientation, pages; margins and scale stay as for
/// "print to PDF"), the raster scale of the printer's resolution, how often the engine prints the document (Runs: once per
/// collated copy) and how often each page is put on paper in a row (PageRepeat: uncollated copies).
/// </summary>
internal sealed record WindowsPrintJob(PdfPrintOptions Layout, float RasterScale, int Runs, int PageRepeat)
{
    public static WindowsPrintJob From(WindowsPrintChoice choice, bool printBackground, bool headersAndFooters)
    {
        var widthMm = choice.PhysicalWidth * 25.4 / choice.DpiX;
        var heightMm = choice.PhysicalHeight * 25.4 / choice.DpiY;
        var ranges = string.Join(", ", choice.PageRanges.Select(range => range.From == range.To
            ? range.From.ToString(CultureInfo.InvariantCulture)
            : string.Create(CultureInfo.InvariantCulture, $"{range.From}-{range.To}")));
        var layout = new PdfPrintOptions
        {
            // PdfPaperSize is portrait (the shorter side first); the orientation says how it lies.
            PaperSize = new PdfPaperSize(Math.Min(widthMm, heightMm), Math.Max(widthMm, heightMm)),
            Orientation = widthMm > heightMm ? PdfOrientation.Landscape : PdfOrientation.Portrait,
            PrintBackground = printBackground,
            HeadersAndFooters = headersAndFooters,
            PageRanges = ranges,
        };
        var copies = Math.Max(1, choice.Copies);
        return new WindowsPrintJob(layout, choice.DpiX / 96f, choice.Collate ? copies : 1, choice.Collate ? 1 : copies);
    }
}

/// <summary>A printer's device context as <see cref="PrintPageWriter"/> uses it: GDI's document and page calls (#1304).</summary>
internal interface IPrintDevice
{
    void StartDoc(string title);

    void StartPage();

    /// <summary>Draws <paramref name="rows"/> rows of a page <paramref name="width"/> pixels wide from row <paramref name="top"/> on (BGRX, opaque).</summary>
    void DrawRows(int top, int width, int rows, byte[] pixels);

    void EndPage();

    void EndDoc();

    void AbortDoc();
}

/// <summary>
/// Puts the bands of a raster print on a device (#1304): a page starts with its first band and ends with its last; each page
/// goes on paper <c>repeat</c> times in a row (uncollated copies). The page's pixels are laid on white paper first, as in the
/// PDF, since GDI ignores alpha.
/// </summary>
internal sealed class PrintPageWriter(IPrintDevice device, int repeat)
{
    private readonly List<(int Top, int Rows, byte[] Pixels)> _kept = [];

    public void Write(PrintBand band)
    {
        var rows = band.Pixels.Length / (band.Width * 4);
        var pixels = OnWhite(band.Pixels);
        if (band.Top == 0)
        {
            device.StartPage();
        }

        device.DrawRows(band.Top, band.Width, rows, pixels);
        if (repeat > 1)
        {
            _kept.Add((band.Top, rows, pixels));
        }

        if (band.Top + rows < band.Height)
        {
            return;
        }

        device.EndPage();
        for (var copy = 1; copy < repeat; copy++)
        {
            device.StartPage();
            foreach (var (top, count, kept) in _kept)
            {
                device.DrawRows(top, band.Width, count, kept);
            }

            device.EndPage();
        }

        _kept.Clear();
    }

    /// <summary>BGRA premultiplied over white: each colour channel gets the white that shines through (255 - alpha).</summary>
    internal static byte[] OnWhite(byte[] premultiplied)
    {
        var result = new byte[premultiplied.Length];
        for (var i = 0; i + 3 < premultiplied.Length; i += 4)
        {
            var white = 255 - premultiplied[i + 3];
            result[i] = (byte)Math.Min(255, premultiplied[i] + white);
            result[i + 1] = (byte)Math.Min(255, premultiplied[i + 1] + white);
            result[i + 2] = (byte)Math.Min(255, premultiplied[i + 2] + white);
            result[i + 3] = 255;
        }

        return result;
    }
}
