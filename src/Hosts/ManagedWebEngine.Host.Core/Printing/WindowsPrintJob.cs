using System.Globalization;

namespace ManagedWebEngine.Host.Printing;

/// <summary>
/// What the Windows print dialog returned (#1304): the printer's page in device units, the chosen pages and copies, and what
/// its DEVMODE says about copies, duplex and colour (#1484).
/// </summary>
/// <param name="PhysicalWidth">PHYSICALWIDTH of the printer's DC: the paper's width in device pixels, as oriented.</param>
/// <param name="PhysicalHeight">PHYSICALHEIGHT: the paper's height in device pixels, as oriented.</param>
/// <param name="DpiX">LOGPIXELSX: device pixels per inch across.</param>
/// <param name="DpiY">LOGPIXELSY: device pixels per inch down.</param>
/// <param name="OffsetX">PHYSICALOFFSETX: the left edge of the printable area on the paper.</param>
/// <param name="OffsetY">PHYSICALOFFSETY: the top edge of the printable area on the paper.</param>
/// <param name="PageRanges">The chosen page ranges, 1-based and inclusive; empty for all pages.</param>
/// <param name="Copies">The number of copies the app prints (the dialog's nCopies, at least 1).</param>
/// <param name="Collate">Whole sets one after the other (1 2 3, 1 2 3) instead of each page n times (1 1 2 2 3 3).</param>
/// <param name="DeviceCopies">The DEVMODE's dmCopies (0 when it has none): above 1, the driver makes the copies itself.</param>
/// <param name="Duplex">The DEVMODE asks for both sides of the paper (dmDuplex vertical or horizontal).</param>
/// <param name="Monochrome">The DEVMODE asks for black and white (dmColor DMCOLOR_MONOCHROME).</param>
internal sealed record WindowsPrintChoice(int PhysicalWidth, int PhysicalHeight, int DpiX, int DpiY, int OffsetX, int OffsetY,
    IReadOnlyList<(int From, int To)> PageRanges, int Copies, bool Collate, int DeviceCopies = 0, bool Duplex = false, bool Monochrome = false);

/// <summary>
/// The paper the Windows dialog opens with (#1484), as DEVMODE fields: dmFields, dmOrientation (DMORIENT_*), dmPaperSize
/// (DMPAPER_A4, DMPAPER_LETTER, or 0 for another size) and for another size dmPaperLength and dmPaperWidth in 0.1 mm.
/// </summary>
internal readonly record struct WindowsPaperPreset(uint Fields, short Orientation, short PaperSize, short PaperLength, short PaperWidth)
{
    public const uint DM_ORIENTATION = 0x1;
    public const uint DM_PAPERSIZE = 0x2;
    public const uint DM_PAPERLENGTH = 0x4;
    public const uint DM_PAPERWIDTH = 0x8;

    public static WindowsPaperPreset Of(PdfPaperSize paper, PdfOrientation orientation)
    {
        var dmOrientation = (short)(orientation == PdfOrientation.Landscape ? 2 : 1);
        if (paper == PdfPaperSize.A4 || paper == PdfPaperSize.Letter)
        {
            return new WindowsPaperPreset(DM_ORIENTATION | DM_PAPERSIZE, dmOrientation, (short)(paper == PdfPaperSize.A4 ? 9 : 1), 0, 0);
        }

        // PdfPaperSize is portrait; the DEVMODE's length and width are the portrait paper's too, the orientation turns it.
        return new WindowsPaperPreset(DM_ORIENTATION | DM_PAPERSIZE | DM_PAPERLENGTH | DM_PAPERWIDTH, dmOrientation, 0,
            (short)Math.Round(paper.HeightMm * 10), (short)Math.Round(paper.WidthMm * 10));
    }
}

/// <summary>
/// The print job of a dialog result (#1304): the print layout (the dialog's paper, orientation and pages with the preview's
/// margins, scale, backgrounds and headers and footers, #1484), the raster scale of the printer's resolution, how often the
/// engine prints the document (Runs: once per collated copy) and how often each page is put on paper in a row (PageRepeat:
/// uncollated copies). Copies the driver makes are not printed again; with duplex the app's copies go to the driver
/// (DeviceCopies, DeviceCollate: written into the DEVMODE before the document starts), so no copy starts on the back of
/// another. Grayscale: the dialog asked for black and white.
/// </summary>
internal sealed record WindowsPrintJob(PdfPrintOptions Layout, float RasterScale, int Runs, int PageRepeat, int DeviceCopies = 0,
    bool DeviceCollate = false, bool Grayscale = false)
{
    public static WindowsPrintJob From(WindowsPrintChoice choice, SystemPrintOptions options)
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
            Margins = options.Margins,
            Scale = options.Scale,
            PrintBackground = options.PrintBackground,
            HeadersAndFooters = options.HeadersAndFooters,
            PageRanges = ranges,
        };
        var rasterScale = choice.DpiX / 96f;
        var copies = Math.Max(1, choice.Copies);
        if (choice.DeviceCopies > 1 || copies == 1)
        {
            return new WindowsPrintJob(layout, rasterScale, 1, 1, Grayscale: choice.Monochrome);
        }

        return choice.Duplex
            ? new WindowsPrintJob(layout, rasterScale, 1, 1, copies, choice.Collate, choice.Monochrome)
            : new WindowsPrintJob(layout, rasterScale, choice.Collate ? copies : 1, choice.Collate ? 1 : copies, Grayscale: choice.Monochrome);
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
/// PDF, since GDI ignores alpha; in grey when the dialog asked for black and white (#1484).
/// </summary>
internal sealed class PrintPageWriter(IPrintDevice device, int repeat, bool grayscale = false)
{
    private readonly List<(int Top, int Rows, byte[] Pixels)> _kept = [];

    public void Write(PrintBand band)
    {
        var rows = band.Pixels.Length / (band.Width * 4);
        var pixels = OnWhite(band.Pixels, grayscale);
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

    /// <summary>
    /// BGRA premultiplied over white: each colour channel gets the white that shines through (255 - alpha); in grey, each
    /// channel is the luma (BT.601: 0.299 R, 0.587 G, 0.114 B).
    /// </summary>
    internal static byte[] OnWhite(byte[] premultiplied, bool grayscale = false)
    {
        var result = new byte[premultiplied.Length];
        for (var i = 0; i + 3 < premultiplied.Length; i += 4)
        {
            var white = 255 - premultiplied[i + 3];
            result[i] = (byte)Math.Min(255, premultiplied[i] + white);
            result[i + 1] = (byte)Math.Min(255, premultiplied[i + 1] + white);
            result[i + 2] = (byte)Math.Min(255, premultiplied[i + 2] + white);
            result[i + 3] = 255;
            if (grayscale)
            {
                var luma = (byte)(((result[i + 2] * 299) + (result[i + 1] * 587) + (result[i] * 114) + 500) / 1000);
                result[i] = result[i + 1] = result[i + 2] = luma;
            }
        }

        return result;
    }
}
