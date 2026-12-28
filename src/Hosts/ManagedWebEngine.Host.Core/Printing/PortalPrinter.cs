using System.Globalization;
using Microsoft.Win32.SafeHandles;
using Tmds.DBus.Protocol;

namespace ManagedWebEngine.Host.Printing;

/// <summary>
/// The Linux print dialog (#1304): xdg-desktop-portal's Print interface over the session bus (Tmds.DBus.Protocol, MIT).
/// PreparePrint shows the dialog, preset with the preview's paper, orientation, margins and pages (#1484), and returns the
/// page setup and settings; their paper and orientation (the person's choice) feed the print layout of the PDF, with the
/// preview's margins, scale, backgrounds and headers and footers. The PDF goes to Print as a file descriptor with the
/// dialog's token. Pages, copies, duplex and colour stay in the token's settings: the print system applies them to the PDF,
/// so the PDF holds every page.
/// </summary>
internal static class PortalPrinter
{
    private const string Destination = "org.freedesktop.portal.Desktop";
    private const string ObjectPath = "/org/freedesktop/portal/desktop";
    private const string Interface = "org.freedesktop.portal.Print";

    // The bus's answers that mean "there is no Print portal here".
    private static readonly string[] Missing =
    [
        "org.freedesktop.DBus.Error.ServiceUnknown", "org.freedesktop.DBus.Error.UnknownMethod", "org.freedesktop.DBus.Error.UnknownInterface",
        "org.freedesktop.DBus.Error.UnknownObject", "org.freedesktop.DBus.Error.NameHasNoOwner",
    ];

    public static async Task<SystemPrintResult> PrintAsync(WebViewCore core, SystemPrintOptions options, string? busAddress)
    {
        if (string.IsNullOrEmpty(busAddress))
        {
            return SystemPrintResult.NotAvailable;
        }

        using var connection = new DBusConnection(busAddress);
        try
        {
            await connection.ConnectAsync();
        }
        catch (Exception exception) when (exception is DBusConnectionException or IOException or System.Net.Sockets.SocketException or NotSupportedException
                                              or ArgumentException)
        {
            return SystemPrintResult.NotAvailable;
        }

        var parent = ParentWindow(options.OwnerWindow);
        var title = options.Title.Length > 0 ? options.Title : "Page";
        var settings = SettingsOf(options);
        var pageSetup = PageSetupOf(options);
        (uint Code, Dictionary<string, VariantValue> Results) prepared;
        try
        {
            prepared = await CallAsync(connection, handleToken => PreparePrintCall(parent, title, settings, pageSetup, handleToken));
        }
        catch (DBusErrorReplyException exception) when (Missing.Contains(exception.ErrorName))
        {
            return SystemPrintResult.NotAvailable;
        }

        if (prepared.Code != 0)
        {
            return SystemPrintResult.Cancelled;
        }

        var layout = LayoutOf(prepared.Results.TryGetValue("page-setup", out var setup) ? setup.GetDictionary<string, VariantValue>() : [],
            prepared.Results.TryGetValue("settings", out var chosen) ? chosen.GetDictionary<string, VariantValue>() : [], options);
        var token = prepared.Results.TryGetValue("token", out var value) ? value.GetUInt32() : 0;
        var path = Path.Combine(Path.GetTempPath(), $"mwe-print-{Guid.NewGuid():N}.pdf");
        try
        {
            await using (var file = File.Create(path))
            {
                await core.PrintToPdfAsync(file, layout);
            }

            using var pdf = File.OpenHandle(path);
            var printed = await CallAsync(connection, handleToken => PrintCall(parent, title, pdf, token, handleToken));
            return printed.Code == 0 ? SystemPrintResult.Printed : SystemPrintResult.Cancelled;
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// Whether the session bus has the Print portal (#1485): its "version" property answers. Opens no dialog, so the print
    /// preview can grey out "Drucker" before the person picks it.
    /// </summary>
    public static async Task<bool> IsAvailableAsync(string? busAddress)
    {
        if (string.IsNullOrEmpty(busAddress))
        {
            return false;
        }

        using var connection = new DBusConnection(busAddress);
        try
        {
            await connection.ConnectAsync();
            MessageBuffer call;
            var writer = connection.GetMessageWriter();
            try
            {
                writer.WriteMethodCallHeader(Destination, ObjectPath, "org.freedesktop.DBus.Properties", "Get", "ss", MessageFlags.None);
                writer.WriteString(Interface);
                writer.WriteString("version");
                call = writer.CreateMessage();
            }
            finally
            {
                writer.Dispose();
            }

            return await connection.CallMethodAsync(call, static (_, _) => true, null);
        }
        catch (Exception exception) when (exception is DBusConnectionException or DBusErrorReplyException or IOException
                                              or System.Net.Sockets.SocketException or NotSupportedException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>The portal's parent window: "x11:&lt;id in hex&gt;", or empty without one.</summary>
    internal static string ParentWindow(nint window) => window != 0 ? $"x11:{window:x}" : string.Empty;

    /// <summary>
    /// The print layout of the portal's answer: the paper (Width and Height in mm) and Orientation of the page setup
    /// (GtkPageSetup as a{sv}), else paper-width, paper-height and orientation of the settings (GtkPrintSettings), else the
    /// preview's; margins, scale, backgrounds and headers and footers are the preview's. The page ranges stay empty: the
    /// print system applies the settings' pages to the PDF.
    /// </summary>
    internal static PdfPrintOptions LayoutOf(IReadOnlyDictionary<string, VariantValue> pageSetup, IReadOnlyDictionary<string, VariantValue> settings,
        SystemPrintOptions options)
    {
        var layout = new PdfPrintOptions
        {
            PaperSize = options.PaperSize,
            Orientation = options.Orientation,
            Margins = options.Margins,
            Scale = options.Scale,
            PrintBackground = options.PrintBackground,
            HeadersAndFooters = options.HeadersAndFooters,
        };
        var paper = pageSetup.TryGetValue("Width", out var width) && pageSetup.TryGetValue("Height", out var height)
            ? (width.GetDouble(), height.GetDouble())
            : (Millimetres(settings, "paper-width"), Millimetres(settings, "paper-height"));
        if (paper is ( > 0 and var w, > 0 and var h))
        {
            layout = layout with { PaperSize = new PdfPaperSize(Math.Min(w, h), Math.Max(w, h)) };
        }

        var orientation = pageSetup.TryGetValue("Orientation", out var text) ? text.GetString()
            : settings.TryGetValue("orientation", out var setting) ? setting.GetString() : null;
        return orientation is null
            ? layout
            : layout with { Orientation = orientation.Contains("landscape", StringComparison.Ordinal) ? PdfOrientation.Landscape : PdfOrientation.Portrait };
    }

    /// <summary>
    /// The settings PreparePrint opens with (GtkPrintSettings, all strings): orientation, paper-format (its PWG name) with
    /// paper-width and paper-height in mm, and print-pages with page-ranges, which the portal counts from 0 ("0-2,4").
    /// The scale stays out: it is in the PDF already.
    /// </summary>
    internal static Dictionary<string, VariantValue> SettingsOf(SystemPrintOptions options)
    {
        var ranges = PrintRanges.Parse(options.PageRanges);
        var settings = new Dictionary<string, VariantValue>
        {
            ["orientation"] = VariantValue.String(OrientationName(options.Orientation)),
            ["paper-format"] = VariantValue.String(PaperName(options.PaperSize)),
            ["paper-width"] = VariantValue.String(Number(options.PaperSize.WidthMm)),
            ["paper-height"] = VariantValue.String(Number(options.PaperSize.HeightMm)),
            ["print-pages"] = VariantValue.String(ranges.Count == 0 ? "all" : "ranges"),
        };
        if (ranges.Count > 0)
        {
            settings["page-ranges"] = VariantValue.String(string.Join(",", ranges.Select(range => range.From == range.To
                ? Number(range.From - 1)
                : $"{Number(range.From - 1)}-{Number(range.To - 1)}")));
        }

        return settings;
    }

    /// <summary>
    /// The page setup PreparePrint opens with (GtkPageSetup): the paper's PWG Name, DisplayName, Width and Height in mm, the
    /// Orientation and, when the preview sets them, its margins in mm.
    /// </summary>
    internal static Dictionary<string, VariantValue> PageSetupOf(SystemPrintOptions options)
    {
        var name = PaperName(options.PaperSize);
        var setup = new Dictionary<string, VariantValue>
        {
            ["Name"] = VariantValue.String(name),
            ["DisplayName"] = VariantValue.String(options.PaperSize == PdfPaperSize.A4 ? "A4" : options.PaperSize == PdfPaperSize.Letter ? "US Letter" : name),
            ["Width"] = VariantValue.Double(options.PaperSize.WidthMm),
            ["Height"] = VariantValue.Double(options.PaperSize.HeightMm),
            ["Orientation"] = VariantValue.String(OrientationName(options.Orientation)),
        };
        if (options.Margins is { } margins)
        {
            setup["MarginTop"] = VariantValue.Double(margins.TopMm);
            setup["MarginRight"] = VariantValue.Double(margins.RightMm);
            setup["MarginBottom"] = VariantValue.Double(margins.BottomMm);
            setup["MarginLeft"] = VariantValue.Double(margins.LeftMm);
        }

        return setup;
    }

    private static string OrientationName(PdfOrientation orientation) => orientation == PdfOrientation.Landscape ? "landscape" : "portrait";

    // The PWG 5101.1 name of the paper: iso_a4, na_letter, else a self-describing custom size (class_name_dimensions).
    private static string PaperName(PdfPaperSize paper) =>
        paper == PdfPaperSize.A4 ? "iso_a4" : paper == PdfPaperSize.Letter ? "na_letter" : $"custom_mwe_{Number(paper.WidthMm)}x{Number(paper.HeightMm)}mm";

    private static string Number(double value) => value.ToString(CultureInfo.InvariantCulture);

    private static double Millimetres(IReadOnlyDictionary<string, VariantValue> settings, string key) =>
        settings.TryGetValue(key, out var value) && double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var mm) ? mm : 0;

    /// <summary>PreparePrint(s parent_window, s title, a{sv} settings, a{sv} page_setup, a{sv} options): the dialog.</summary>
    internal static PortalCall PreparePrintCall(string parent, string title, Dictionary<string, VariantValue> settings,
        Dictionary<string, VariantValue> pageSetup, string handleToken) =>
        new("PreparePrint", "ssa{sv}a{sv}a{sv}", parent, title, null, new Dictionary<string, VariantValue>
        {
            ["handle_token"] = VariantValue.String(handleToken),
            ["modal"] = VariantValue.Bool(true),
        }, settings, pageSetup);

    /// <summary>Print(s parent_window, s title, h fd, a{sv} options): the PDF with the token of PreparePrint.</summary>
    internal static PortalCall PrintCall(string parent, string title, SafeFileHandle pdf, uint token, string handleToken) =>
        new("Print", "ssha{sv}", parent, title, pdf, new Dictionary<string, VariantValue>
        {
            ["handle_token"] = VariantValue.String(handleToken),
            ["modal"] = VariantValue.Bool(true),
            ["token"] = VariantValue.UInt32(token),
        }, null, null);

    /// <summary>A method call on the Print portal: PreparePrint (the preset settings and page setup) or Print (the PDF's descriptor).</summary>
    internal sealed record PortalCall(string Member, string Signature, string Parent, string Title, SafeFileHandle? Pdf,
        Dictionary<string, VariantValue> Options, Dictionary<string, VariantValue>? Settings, Dictionary<string, VariantValue>? PageSetup)
    {
        public void Write(ref MessageWriter writer)
        {
            writer.WriteMethodCallHeader(Destination, ObjectPath, Interface, Member, Signature, MessageFlags.None);
            writer.WriteString(Parent);
            writer.WriteString(Title);
            if (Pdf is null)
            {
                writer.WriteDictionary(Settings ?? []);
                writer.WriteDictionary(PageSetup ?? []);
            }
            else
            {
                writer.WriteHandle(Pdf);
            }

            writer.WriteDictionary(Options);
        }
    }

    /// <summary>The request object's path the portal answers on (Request interface): known before the call, so no answer is missed.</summary>
    internal static string RequestPath(string uniqueName, string handleToken) =>
        $"/org/freedesktop/portal/desktop/request/{uniqueName.TrimStart(':').Replace('.', '_')}/{handleToken}";

    // Calls a portal method and waits for the Response signal of its request: (0 success, 1 cancelled, 2 other; results).
    private static async Task<(uint Code, Dictionary<string, VariantValue> Results)> CallAsync(DBusConnection connection,
        Func<string, PortalCall> callOf)
    {
        var handleToken = $"mwe{Guid.NewGuid():N}";
        var response = new TaskCompletionSource<(uint, Dictionary<string, VariantValue>)>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var watch = await connection.WatchSignalAsync(Destination, RequestPath(connection.UniqueName!, handleToken),
            "org.freedesktop.portal.Request", "Response",
            static (message, _) =>
            {
                var reader = message.GetBodyReader();
                return (reader.ReadUInt32(), reader.ReadDictionaryOfStringToVariantValue());
            },
            notification =>
            {
                if (notification.HasValue)
                {
                    response.TrySetResult(notification.Value);
                }
                else
                {
                    response.TrySetException(notification.Exception ?? new InvalidOperationException("The print portal closed the request."));
                }
            }, ObserverFlags.EmitOnConnectionClosed, false, null);
        MessageBuffer call;
        var writer = connection.GetMessageWriter();
        try
        {
            callOf(handleToken).Write(ref writer);
            call = writer.CreateMessage();
        }
        finally
        {
            writer.Dispose();
        }

        await connection.CallMethodAsync(call, static (message, _) => message.GetBodyReader().ReadObjectPathAsString(), null);
        return await response.Task;
    }
}
