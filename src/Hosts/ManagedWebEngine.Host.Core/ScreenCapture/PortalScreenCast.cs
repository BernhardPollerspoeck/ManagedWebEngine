using Microsoft.Win32.SafeHandles;
using Tmds.DBus.Protocol;

namespace ManagedWebEngine.Host.ScreenCapture;

/// <summary>
/// Screen sharing in a Wayland session (#1513): xdg-desktop-portal's ScreenCast interface over the session bus
/// (Tmds.DBus.Protocol, as the print portal). CreateSession, SelectSources (monitor and/or window, the cursor mode, one
/// source), Start, which shows the portal's own dialog, and OpenPipeWireRemote. The source keeps the bus connection and the
/// session until it is disposed (Session.Close). The last choice is not restored (no persist_mode): the portal asks every
/// time, as Chrome does.
/// </summary>
internal static class PortalScreenCast
{
    private const string Destination = XdgPortal.Destination;
    private const string ObjectPath = XdgPortal.ObjectPath;
    private const string Interface = "org.freedesktop.portal.ScreenCast";

    /// <summary>The source types of SelectSources: 1 monitor, 2 window.</summary>
    internal static uint SourceTypes(ScreenCaptureOptions options) => (options.Monitors ? 1u : 0) | (options.Windows ? 2u : 0);

    /// <summary>The cursor mode of SelectSources: 2 embedded in the frames, 1 hidden.</summary>
    internal static uint CursorMode(ScreenCaptureOptions options) => options.ShowCursor ? 2u : 1u;

    public static async Task<ScreenCaptureSelection> SelectAsync(ScreenCaptureOptions options, string? busAddress)
    {
        if (SourceTypes(options) == 0 || await XdgPortal.ConnectAsync(busAddress) is not { } connection)
        {
            return ScreenCaptureSelection.NotAvailable;
        }

        var keep = false;
        string? session = null;
        try
        {
            (uint Code, Dictionary<string, VariantValue> Results) created;
            try
            {
                created = await XdgPortal.RequestAsync(connection, (ref MessageWriter writer, string token) =>
                {
                    writer.WriteMethodCallHeader(Destination, ObjectPath, Interface, "CreateSession", "a{sv}", MessageFlags.None);
                    writer.WriteDictionary(new Dictionary<string, VariantValue>
                    {
                        ["handle_token"] = VariantValue.String(token),
                        ["session_handle_token"] = VariantValue.String(token),
                    });
                });
            }
            catch (DBusErrorReplyException exception) when (XdgPortal.IsMissing(exception))
            {
                return ScreenCaptureSelection.NotAvailable;
            }

            if (created.Code != 0 || !created.Results.TryGetValue("session_handle", out var handle))
            {
                return created.Code == 1 ? ScreenCaptureSelection.Cancelled : ScreenCaptureSelection.NotAvailable;
            }

            session = handle.Type == VariantValueType.ObjectPath ? handle.GetObjectPathAsString() : handle.GetString();
            var path = session;
            var selected = await XdgPortal.RequestAsync(connection, (ref MessageWriter writer, string token) =>
            {
                writer.WriteMethodCallHeader(Destination, ObjectPath, Interface, "SelectSources", "oa{sv}", MessageFlags.None);
                writer.WriteObjectPath(path);
                writer.WriteDictionary(new Dictionary<string, VariantValue>
                {
                    ["handle_token"] = VariantValue.String(token),
                    ["types"] = VariantValue.UInt32(SourceTypes(options)),
                    ["multiple"] = VariantValue.Bool(false),
                    ["cursor_mode"] = VariantValue.UInt32(CursorMode(options)),
                });
            });
            if (selected.Code != 0)
            {
                return selected.Code == 1 ? ScreenCaptureSelection.Cancelled : ScreenCaptureSelection.NotAvailable;
            }

            var parent = XdgPortal.ParentWindow(options.OwnerWindow);
            var started = await XdgPortal.RequestAsync(connection, (ref MessageWriter writer, string token) =>
            {
                writer.WriteMethodCallHeader(Destination, ObjectPath, Interface, "Start", "osa{sv}", MessageFlags.None);
                writer.WriteObjectPath(path);
                writer.WriteString(parent);
                writer.WriteDictionary(new Dictionary<string, VariantValue> { ["handle_token"] = VariantValue.String(token) });
            });
            if (started.Code != 0)
            {
                return started.Code == 1 ? ScreenCaptureSelection.Cancelled : ScreenCaptureSelection.NotAvailable;
            }

            if (!started.Results.TryGetValue("streams", out var streams) || streams.Count == 0)
            {
                return ScreenCaptureSelection.Cancelled;
            }

            var (nodeId, kind, width, height) = StreamOf(streams.GetItem(0));
            var remote = await OpenPipeWireRemoteAsync(connection, path);
            keep = true;
            return new ScreenCaptureSelection(ScreenCaptureStatus.Selected,
                new PipeWireCaptureSource(kind, width, height, remote, nodeId, path, () => CloseAsync(connection, path)));
        }
        finally
        {
            if (!keep)
            {
                if (session is not null)
                {
                    await CloseSessionAsync(connection, session);
                }

                connection.Dispose();
            }
        }
    }

    /// <summary>
    /// A stream of Start's answer, (u node_id, a{sv} properties): the node, source_type (1 monitor, 2 window; monitor when
    /// left out) and size (ii; 0 × 0 when left out).
    /// </summary>
    internal static (uint NodeId, ScreenCaptureKind Kind, int Width, int Height) StreamOf(VariantValue stream)
    {
        var nodeId = stream.GetItem(0).GetUInt32();
        var properties = stream.GetItem(1).GetDictionary<string, VariantValue>();
        var kind = properties.TryGetValue("source_type", out var type) && type.GetUInt32() == 2 ? ScreenCaptureKind.Window : ScreenCaptureKind.Monitor;
        var (width, height) = properties.TryGetValue("size", out var size) ? (size.GetItem(0).GetInt32(), size.GetItem(1).GetInt32()) : (0, 0);
        return (nodeId, kind, width, height);
    }

    private static async Task<SafeFileHandle> OpenPipeWireRemoteAsync(DBusConnection connection, string session)
    {
        MessageBuffer call;
        var writer = connection.GetMessageWriter();
        try
        {
            writer.WriteMethodCallHeader(Destination, ObjectPath, Interface, "OpenPipeWireRemote", "oa{sv}", MessageFlags.None);
            writer.WriteObjectPath(session);
            writer.WriteDictionary(new Dictionary<string, VariantValue>());
            call = writer.CreateMessage();
        }
        finally
        {
            writer.Dispose();
        }

        return await connection.CallMethodAsync(call, static (message, _) => message.GetBodyReader().ReadHandle<SafeFileHandle>()
            ?? throw new InvalidOperationException("The screen cast portal sent no PipeWire remote."), null);
    }

    // Ends the share: the session, then the connection (the portal also ends a session whose connection closes).
    private static async ValueTask CloseAsync(DBusConnection connection, string session)
    {
        try
        {
            await CloseSessionAsync(connection, session);
        }
        finally
        {
            connection.Dispose();
        }
    }

    /// <summary>Session.Close() on the session's object path; a session the portal ended already is no error.</summary>
    private static async Task CloseSessionAsync(DBusConnection connection, string session)
    {
        MessageBuffer call;
        var writer = connection.GetMessageWriter();
        try
        {
            writer.WriteMethodCallHeader(Destination, session, "org.freedesktop.portal.Session", "Close", null, MessageFlags.None);
            call = writer.CreateMessage();
        }
        finally
        {
            writer.Dispose();
        }

        try
        {
            await connection.CallMethodAsync(call);
        }
        catch (Exception exception) when (exception is DBusErrorReplyException or DBusConnectionException or ObjectDisposedException)
        {
            // The portal closed the session or the connection before.
        }
    }
}
