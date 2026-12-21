using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace ManagedWebEngine.Host.Printing;

/// <summary>
/// The Windows print dialog (#1304): PrintDlgEx (P/Invoke, no UI framework) with page ranges and copies, opened with the
/// preview's paper, orientation (a DEVMODE) and pages (#1484); the pages are printed from the engine's paginated display lists
/// at the printer's resolution and sent through GDI (StartDoc, StartPage, StretchDIBits). The returned DEVMODE tells the
/// copies the driver makes, duplex and colour (<see cref="WindowsPrintJob"/>).
/// </summary>
[SupportedOSPlatform("windows")]
internal static partial class WindowsPrinter
{
    private const uint PD_PAGENUMS = 0x2;
    private const uint PD_NOSELECTION = 0x4;
    private const uint PD_COLLATE = 0x10;
    private const uint PD_RETURNDC = 0x100;
    private const uint PD_RETURNDEFAULT = 0x400;
    private const uint PD_NOCURRENTPAGE = 0x00800000;
    private const uint START_PAGE_GENERAL = 0xFFFFFFFF;
    private const uint PD_RESULT_PRINT = 1;
    private const uint PDERR_NODEFAULTPRN = 0x1008;
    private const int ERROR_INSUFFICIENT_BUFFER = 122;
    // The dialog's page ranges; more ranges of the preview than this are left out.
    private const int MaxRanges = 32;

    public static async Task<SystemPrintResult> PrintAsync(WebViewCore core, SystemPrintOptions options)
    {
        var preset = PrintRanges.Parse(options.PageRanges).Take(MaxRanges).ToList();
        // First the default printer's DEVMODE and DEVNAMES (PD_RETURNDEFAULT, no dialog): the dialog takes a DEVMODE only with
        // its printer's name, so the preview's paper and orientation go into that one.
        var dialog = new PRINTDLGEX
        {
            lStructSize = (uint)Marshal.SizeOf<PRINTDLGEX>(),
            hwndOwner = options.OwnerWindow != 0 ? options.OwnerWindow : GetActiveWindow(),
            Flags = PD_RETURNDEFAULT,
            nMaxPageRanges = MaxRanges,
            lpPageRanges = Marshal.AllocHGlobal(MaxRanges * Marshal.SizeOf<PRINTPAGERANGE>()),
            // The page count is known only after the print layout: every page number is allowed, pages past the end are none.
            nMinPage = 1,
            nMaxPage = (uint)PrintRanges.LastPage,
            nCopies = 1,
            nStartPage = START_PAGE_GENERAL,
        };
        try
        {
            var result = PrintDlgExW(ref dialog);
            if (result != 0 || dialog.hDevMode == 0)
            {
                return NotAvailableOrThrow(result);
            }

            PresetDevMode(dialog.hDevMode, options);
            dialog.Flags = PD_RETURNDC | PD_NOSELECTION | PD_NOCURRENTPAGE | (preset.Count > 0 ? PD_PAGENUMS : 0);
            dialog.nPageRanges = (uint)preset.Count;
            for (var i = 0; i < preset.Count; i++)
            {
                Marshal.StructureToPtr(new PRINTPAGERANGE { nFromPage = (uint)preset[i].From, nToPage = (uint)preset[i].To },
                    dialog.lpPageRanges + (i * Marshal.SizeOf<PRINTPAGERANGE>()), false);
            }

            result = PrintDlgExW(ref dialog);
            if (result != 0)
            {
                return NotAvailableOrThrow(result);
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

            var (deviceCopies, duplex, monochrome) = ReadDevMode(dialog.hDevMode);
            var choice = new WindowsPrintChoice(GetDeviceCaps(dialog.hDC, PHYSICALWIDTH), GetDeviceCaps(dialog.hDC, PHYSICALHEIGHT),
                GetDeviceCaps(dialog.hDC, LOGPIXELSX), GetDeviceCaps(dialog.hDC, LOGPIXELSY), GetDeviceCaps(dialog.hDC, PHYSICALOFFSETX),
                GetDeviceCaps(dialog.hDC, PHYSICALOFFSETY), ranges, (int)dialog.nCopies, (dialog.Flags & PD_COLLATE) != 0, deviceCopies, duplex,
                monochrome);
            var job = WindowsPrintJob.From(choice, options);
            if (job.DeviceCopies > 0 && dialog.hDevMode != 0)
            {
                // Duplex with copies: the driver makes them, so each copy starts on a new sheet.
                var devMode = GlobalLock(dialog.hDevMode);
                try
                {
                    WriteCopies(devMode, job.DeviceCopies, job.DeviceCollate);
                    if (ResetDCW(dialog.hDC, devMode) == 0)
                    {
                        throw new InvalidOperationException($"Printing failed: ResetDC returned an error ({Marshal.GetLastPInvokeError()}).");
                    }
                }
                finally
                {
                    GlobalUnlock(dialog.hDevMode);
                }
            }

            var device = new GdiPrintDevice(dialog.hDC, choice);
            device.StartDoc(options.Title.Length > 0 ? options.Title : "Page");
            try
            {
                for (var run = 0; run < job.Runs; run++)
                {
                    await core.PrintToRasterAsync(job.Layout, job.RasterScale, new PrintPageWriter(device, job.PageRepeat, job.Grayscale).Write);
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

    /// <summary>
    /// Whether Windows has a default printer (#1485), which the print dialog needs (without one it fails with
    /// PDERR_NODEFAULTPRN, <see cref="SystemPrintResult.NotAvailable"/>).
    /// </summary>
    public static bool HasDefaultPrinter()
    {
        uint size = 0;
        return GetDefaultPrinterW(0, ref size) || Marshal.GetLastPInvokeError() == ERROR_INSUFFICIENT_BUFFER;
    }

    private static SystemPrintResult NotAvailableOrThrow(int result) =>
        CommDlgExtendedError() == PDERR_NODEFAULTPRN
            ? SystemPrintResult.NotAvailable
            : throw new InvalidOperationException($"The print dialog failed (HRESULT 0x{result:X8}, error 0x{CommDlgExtendedError():X}).");

    private static unsafe void PresetDevMode(nint handle, SystemPrintOptions options)
    {
        var devMode = (DEVMODEW*)GlobalLock(handle);
        if (devMode is null)
        {
            return;
        }

        WindowsDevMode.Preset(ref *devMode, options.PaperSize, options.Orientation);
        GlobalUnlock(handle);
    }

    private static unsafe (int Copies, bool Duplex, bool Monochrome) ReadDevMode(nint handle)
    {
        var devMode = handle != 0 ? (DEVMODEW*)GlobalLock(handle) : null;
        if (devMode is null)
        {
            return (0, false, false);
        }

        var read = WindowsDevMode.Read(in *devMode);
        GlobalUnlock(handle);
        return read;
    }

    private static unsafe void WriteCopies(nint locked, int copies, bool collate) => WindowsDevMode.WriteCopies(ref *(DEVMODEW*)locked, copies, collate);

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

    [LibraryImport("winspool.drv", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetDefaultPrinterW(nint buffer, ref uint size);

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

    [LibraryImport("kernel32.dll")]
    private static partial nint GlobalLock(nint memory);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalUnlock(nint memory);

    [LibraryImport("gdi32.dll", SetLastError = true)]
    private static partial nint ResetDCW(nint dc, nint devMode);
}
