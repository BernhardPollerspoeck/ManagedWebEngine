using Microsoft.Win32.SafeHandles;
using Tmds.DBus.Protocol;

namespace ManagedWebEngine.Host.Printing;

/// <summary>
/// The Linux print dialog (#1304): xdg-desktop-portal's Print interface over the session bus (Tmds.DBus.Protocol, MIT).
/// PreparePrint shows the dialog and returns the page setup and settings; the page setup's paper and orientation feed the
/// print layout of the PDF, which goes to Print as a file descriptor with the dialog's token. Pages and copies stay in the
/// token's settings: the print system applies them to the PDF, so the PDF holds every page.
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
        (uint Code, Dictionary<string, VariantValue> Results) prepared;
        try
        {
            prepared = await CallAsync(connection, handleToken => PreparePrintCall(parent, title, handleToken));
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
            options.PrintBackground, options.HeadersAndFooters);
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

    /// <summary>The portal's parent window: "x11:&lt;id in hex&gt;", or empty without one.</summary>
    internal static string ParentWindow(nint window) => window != 0 ? $"x11:{window:x}" : string.Empty;

    /// <summary>
    /// The print layout of the portal's page setup (GtkPageSetup as a{sv}): Width and Height of the paper in mm and its
    /// Orientation; margins and scale stay as for "print to PDF" (the page's @page rules, else 1 cm), so the printout is the PDF.
    /// </summary>
    internal static PdfPrintOptions LayoutOf(IReadOnlyDictionary<string, VariantValue> pageSetup, bool printBackground, bool headersAndFooters)
    {
        var layout = new PdfPrintOptions { PrintBackground = printBackground, HeadersAndFooters = headersAndFooters };
        if (pageSetup.TryGetValue("Width", out var width) && pageSetup.TryGetValue("Height", out var height)
            && width.GetDouble() is > 0 and var w && height.GetDouble() is > 0 and var h)
        {
            layout = layout with { PaperSize = new PdfPaperSize(Math.Min(w, h), Math.Max(w, h)) };
        }

        var orientation = pageSetup.TryGetValue("Orientation", out var text) ? text.GetString() : string.Empty;
        return layout with { Orientation = orientation.Contains("landscape", StringComparison.Ordinal) ? PdfOrientation.Landscape : PdfOrientation.Portrait };
    }

    /// <summary>PreparePrint(s parent_window, s title, a{sv} settings, a{sv} page_setup, a{sv} options): the dialog.</summary>
    internal static PortalCall PreparePrintCall(string parent, string title, string handleToken) =>
        new("PreparePrint", "ssa{sv}a{sv}a{sv}", parent, title, null, new Dictionary<string, VariantValue>
        {
            ["handle_token"] = VariantValue.String(handleToken),
            ["modal"] = VariantValue.Bool(true),
        });

    /// <summary>Print(s parent_window, s title, h fd, a{sv} options): the PDF with the token of PreparePrint.</summary>
    internal static PortalCall PrintCall(string parent, string title, SafeFileHandle pdf, uint token, string handleToken) =>
        new("Print", "ssha{sv}", parent, title, pdf, new Dictionary<string, VariantValue>
        {
            ["handle_token"] = VariantValue.String(handleToken),
            ["modal"] = VariantValue.Bool(true),
            ["token"] = VariantValue.UInt32(token),
        });

    /// <summary>A method call on the Print portal: PreparePrint (empty settings and page setup) or Print (the PDF's descriptor).</summary>
    internal sealed record PortalCall(string Member, string Signature, string Parent, string Title, SafeFileHandle? Pdf,
        Dictionary<string, VariantValue> Options)
    {
        public void Write(ref MessageWriter writer)
        {
            writer.WriteMethodCallHeader(Destination, ObjectPath, Interface, Member, Signature, MessageFlags.None);
            writer.WriteString(Parent);
            writer.WriteString(Title);
            if (Pdf is null)
            {
                writer.WriteDictionary(new Dictionary<string, VariantValue>());
                writer.WriteDictionary(new Dictionary<string, VariantValue>());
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
