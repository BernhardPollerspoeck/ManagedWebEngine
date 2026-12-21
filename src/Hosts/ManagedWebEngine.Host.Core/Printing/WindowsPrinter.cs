using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace ManagedWebEngine.Host.Printing;

/// <summary>
/// The Windows print dialog (#1304): PrintDlgEx (P/Invoke, no UI framework) with page ranges and copies; the pages are printed
/// from the engine's paginated display lists at the printer's resolution and sent through GDI (StartDoc, StartPage,
/// StretchDIBits).
/// </summary>
[SupportedOSPlatform("windows")]
internal static partial class WindowsPrinter
{
    private const uint PD_PAGENUMS = 0x2;
    private const uint PD_NOSELECTION = 0x4;
    private const uint PD_COLLATE = 0x10;
    private const uint PD_RETURNDC = 0x100;
    private const uint PD_NOCURRENTPAGE = 0x00800000;
    private const uint START_PAGE_GENERAL = 0xFFFFFFFF;
    private const uint PD_RESULT_PRINT = 1;
    private const uint PDERR_NODEFAULTPRN = 0x1008;
    private const int MaxRanges = 32;

    public static async Task<SystemPrintResult> PrintAsync(WebViewCore core, SystemPrintOptions options)
    {
        var dialog = new PRINTDLGEX
        {
            lStructSize = (uint)Marshal.SizeOf<PRINTDLGEX>(),
            hwndOwner = options.OwnerWindow != 0 ? options.OwnerWindow : GetActiveWindow(),
            Flags = PD_RETURNDC | PD_NOSELECTION | PD_NOCURRENTPAGE,
            nMaxPageRanges = MaxRanges,
            lpPageRanges = Marshal.AllocHGlobal(MaxRanges * Marshal.SizeOf<PRINTPAGERANGE>()),
            // The page count is known only after the print layout: every page number is allowed, pages past the end are none.
            nMinPage = 1,
            nMaxPage = 9999,
            nCopies = 1,
            nStartPage = START_PAGE_GENERAL,
        };
        try
        {
            var result = PrintDlgExW(ref dialog);
            if (result != 0)
            {
                if (CommDlgExtendedError() == PDERR_NODEFAULTPRN)
                {
                    return SystemPrintResult.NotAvailable;
                }

                throw new InvalidOperationException($"The print dialog failed (HRESULT 0x{result:X8}).");
            }

            if (dialog.dwResultAction != PD_RESULT_PRINT || dialog.hDC == 0)
            {
                return SystemPrintResult.Cancelled;
            }

            var ranges = new List<(int From, int To)>();
            if ((dialog.Flags & PD_PAGENUMS) != 0)
            {
                for (var i = 0; i < dialog.nPageRanges; i++)
                {
                    var range = Marshal.PtrToStructure<PRINTPAGERANGE>(dialog.lpPageRanges + (i * Marshal.SizeOf<PRINTPAGERANGE>()));
                    ranges.Add(((int)range.nFromPage, (int)range.nToPage));
                }
            }

            var dc = dialog.hDC;
            var choice = new WindowsPrintChoice(GetDeviceCaps(dc, PHYSICALWIDTH), GetDeviceCaps(dc, PHYSICALHEIGHT), GetDeviceCaps(dc, LOGPIXELSX),
                GetDeviceCaps(dc, LOGPIXELSY), GetDeviceCaps(dc, PHYSICALOFFSETX), GetDeviceCaps(dc, PHYSICALOFFSETY), ranges,
                (int)dialog.nCopies, (dialog.Flags & PD_COLLATE) != 0);
            var job = WindowsPrintJob.From(choice, options.PrintBackground);
            job = job with { Layout = job.Layout with { HeadersAndFooters = options.HeadersAndFooters } };
            var device = new GdiPrintDevice(dc, choice);
            device.StartDoc(options.Title.Length > 0 ? options.Title : "Page");
            try
            {
                for (var run = 0; run < job.Runs; run++)
                {
                    await core.PrintToRasterAsync(job.Layout, job.RasterScale, new PrintPageWriter(device, job.PageRepeat).Write);
                }

                device.EndDoc();
            }
            catch
            {
                device.AbortDoc();
                throw;
            }

            return SystemPrintResult.Printed;
        }
        finally
        {
            if (dialog.hDC != 0)
            {
                DeleteDC(dialog.hDC);
            }

            if (dialog.hDevMode != 0)
            {
                GlobalFree(dialog.hDevMode);
            }

            if (dialog.hDevNames != 0)
            {
                GlobalFree(dialog.hDevNames);
            }

            Marshal.FreeHGlobal(dialog.lpPageRanges);
        }
    }

    /// <summary>A printer's DC: the page image covers the whole paper, so it is drawn from the printable area's offset back.</summary>
    private sealed class GdiPrintDevice(nint dc, WindowsPrintChoice choice) : IPrintDevice
    {
        public void StartDoc(string title)
        {
            var name = Marshal.StringToHGlobalUni(title);
            try
            {
                var info = new DOCINFOW { cbSize = Marshal.SizeOf<DOCINFOW>(), lpszDocName = name };
                Check(WindowsPrinter.StartDoc(dc, ref info) > 0, "StartDoc");
            }
            finally
            {
                Marshal.FreeHGlobal(name);
            }
        }

        public void StartPage() => Check(WindowsPrinter.StartPage(dc) > 0, "StartPage");

        public void DrawRows(int top, int width, int rows, byte[] pixels)
        {
            // The engine's pixels are square at DpiX; a printer with other DPI down stretches them to its rows.
            var ratioY = (double)choice.DpiY / choice.DpiX;
            var y = (int)Math.Round(top * ratioY) - choice.OffsetY;
            var height = (int)Math.Round((top + rows) * ratioY) - choice.OffsetY - y;
            var header = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = width,
                biHeight = -rows,
                biPlanes = 1,
                biBitCount = 32,
            };
            Check(StretchDIBits(dc, -choice.OffsetX, y, width, height, 0, 0, width, rows, pixels, ref header, DIB_RGB_COLORS, SRCCOPY) != 0,
                "StretchDIBits");
        }

        public void EndPage() => Check(WindowsPrinter.EndPage(dc) > 0, "EndPage");

        public void EndDoc() => Check(WindowsPrinter.EndDoc(dc) > 0, "EndDoc");

        public void AbortDoc() => WindowsPrinter.AbortDoc(dc);

        private static void Check(bool ok, string call)
        {
            if (!ok)
            {
                throw new InvalidOperationException($"Printing failed: {call} returned an error ({Marshal.GetLastPInvokeError()}).");
            }
        }
    }

    private const int LOGPIXELSX = 88;
    private const int LOGPIXELSY = 90;
    private const int PHYSICALWIDTH = 110;
    private const int PHYSICALHEIGHT = 111;
    private const int PHYSICALOFFSETX = 112;
    private const int PHYSICALOFFSETY = 113;
    private const uint DIB_RGB_COLORS = 0;
    private const uint SRCCOPY = 0x00CC0020;

    [StructLayout(LayoutKind.Sequential)]
    private struct PRINTDLGEX
    {
        public uint lStructSize;
        public nint hwndOwner;
        public nint hDevMode;
        public nint hDevNames;
        public nint hDC;
        public uint Flags;
        public uint Flags2;
        public uint ExclusionFlags;
        public uint nPageRanges;
        public uint nMaxPageRanges;
        public nint lpPageRanges;
        public uint nMinPage;
        public uint nMaxPage;
        public uint nCopies;
        public nint hInstance;
        public nint lpPrintTemplateName;
        public nint lpCallback;
        public uint nPropertyPages;
        public nint lphPropertyPages;
        public uint nStartPage;
        public uint dwResultAction;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PRINTPAGERANGE
    {
        public uint nFromPage;
        public uint nToPage;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DOCINFOW
    {
        public int cbSize;
        public nint lpszDocName;
        public nint lpszOutput;
        public nint lpszDatatype;
        public uint fwType;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [LibraryImport("comdlg32.dll")]
    private static partial int PrintDlgExW(ref PRINTDLGEX dialog);

    [LibraryImport("comdlg32.dll")]
    private static partial uint CommDlgExtendedError();

    [LibraryImport("user32.dll")]
    private static partial nint GetActiveWindow();

    [LibraryImport("gdi32.dll")]
    private static partial int GetDeviceCaps(nint dc, int index);

    [LibraryImport("gdi32.dll", SetLastError = true)]
    private static partial int StartDoc(nint dc, ref DOCINFOW info);

    [LibraryImport("gdi32.dll", SetLastError = true)]
    private static partial int StartPage(nint dc);

    [LibraryImport("gdi32.dll", SetLastError = true)]
    private static partial int EndPage(nint dc);

    [LibraryImport("gdi32.dll", SetLastError = true)]
    private static partial int EndDoc(nint dc);

    [LibraryImport("gdi32.dll")]
    private static partial int AbortDoc(nint dc);

    [LibraryImport("gdi32.dll", SetLastError = true)]
    private static partial int StretchDIBits(nint dc, int xDest, int yDest, int destWidth, int destHeight, int xSrc, int ySrc, int srcWidth,
        int srcHeight, byte[] bits, ref BITMAPINFOHEADER info, uint usage, uint rop);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteDC(nint dc);

    [LibraryImport("kernel32.dll")]
    private static partial nint GlobalFree(nint memory);
}
