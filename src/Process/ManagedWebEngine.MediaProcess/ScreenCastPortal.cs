using Microsoft.Win32.SafeHandles;
using Tmds.DBus.Protocol;

/// <summary>
/// The screen cast portal of the manual check (#1514): asks xdg-desktop-portal's ScreenCast interface over the session bus
/// (Tmds.DBus.Protocol, as the print dialog of Host.Core) for one monitor or window with the pointer drawn in (CreateSession,
/// SelectSources, Start; the desktop shows its own dialog), and opens its PipeWire remote (OpenPipeWireRemote). Only for
/// people at a Wayland desktop: the host's choice of a source for a page is its own ticket.
/// </summary>
internal sealed class ScreenCastPortal : IDisposable
{
    private const string Destination = "org.freedesktop.portal.Desktop";
    private const string ObjectPath = "/org/freedesktop/portal/desktop";
    private const string Interface = "org.freedesktop.portal.ScreenCast";

    private readonly DBusConnection _connection;

    private ScreenCastPortal(DBusConnection connection, SafeFileHandle remote, uint nodeId)
    {
        _connection = connection;
        Remote = remote;
        NodeId = nodeId;
    }

    /// <summary>The PipeWire remote's descriptor; open as long as the portal's session is.</summary>
    public SafeFileHandle Remote { get; }

    /// <summary>The node of the chosen stream.</summary>
    public uint NodeId { get; }

    /// <summary>The chosen source, or the reason there is none (no session bus, no portal, the dialog cancelled).</summary>
    public static async Task<(ScreenCastPortal? Portal, string? Error)> StartAsync()
    {
        var address = Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS");
        if (string.IsNullOrEmpty(address))
        {
            return (null, "There is no session bus (DBUS_SESSION_BUS_ADDRESS).");
        }

        var connection = new DBusConnection(address);
        try
        {
            await connection.ConnectAsync();
            var created = await CallAsync(connection, "CreateSession", "a{sv}", (ref MessageWriter writer, string token) =>
                writer.WriteDictionary(new Dictionary<string, VariantValue>
                {
                    ["handle_token"] = VariantValue.String(token),
                    ["session_handle_token"] = VariantValue.String($"{token}session"),
                }));
            if (created.Code != 0 || !created.Results.TryGetValue("session_handle", out var handle))
            {
                connection.Dispose();
                return (null, "The portal made no screen cast session.");
            }

            var session = handle.Type == VariantValueType.ObjectPath ? handle.GetObjectPathAsString() : handle.GetString();
            // Types 1 | 2 (a monitor or a window), one of them, cursor mode 2 (drawn into the frames).
            var selected = await CallAsync(connection, "SelectSources", "oa{sv}", (ref MessageWriter writer, string token) =>
            {
                writer.WriteObjectPath(session);
                writer.WriteDictionary(new Dictionary<string, VariantValue>
                {
                    ["handle_token"] = VariantValue.String(token),
                    ["types"] = VariantValue.UInt32(3),
                    ["multiple"] = VariantValue.Bool(false),
                    ["cursor_mode"] = VariantValue.UInt32(2),
                });
            });
            var started = selected.Code != 0 ? selected : await CallAsync(connection, "Start", "osa{sv}", (ref MessageWriter writer, string token) =>
            {
                writer.WriteObjectPath(session);
                writer.WriteString("");
                writer.WriteDictionary(new Dictionary<string, VariantValue> { ["handle_token"] = VariantValue.String(token) });
            });
            if (started.Code != 0 || !started.Results.TryGetValue("streams", out var streams))
            {
                connection.Dispose();
                return (null, "The screen cast was cancelled.");
            }

            // streams: a(ua{sv}), the node id first.
            var nodeId = streams.GetItem(0).GetItem(0).GetUInt32();
            var remote = await OpenRemoteAsync(connection, session);
            return (new ScreenCastPortal(connection, remote, nodeId), null);
        }
        catch (Exception exception) when (exception is DBusConnectionException or DBusErrorReplyException or IOException
                                              or System.Net.Sockets.SocketException or InvalidOperationException)
        {
            connection.Dispose();
            return (null, $"The screen cast portal failed: {exception.Message}");
        }
    }

    /// <summary>Closes the remote and the bus connection, which ends the portal's session.</summary>
    public void Dispose()
    {
        Remote.Dispose();
        _connection.Dispose();
    }

    private delegate void Arguments(ref MessageWriter writer, string handleToken);

    // OpenPipeWireRemote(o session_handle, a{sv} options) -> h fd, answered directly.
    private static async Task<SafeFileHandle> OpenRemoteAsync(DBusConnection connection, string session)
    {
        var call = Message(connection, "OpenPipeWireRemote", "oa{sv}", (ref MessageWriter writer, string _) =>
        {
            writer.WriteObjectPath(session);
            writer.WriteDictionary(new Dictionary<string, VariantValue>());
        }, "");
        return await connection.CallMethodAsync(call, static (message, _) => message.GetBodyReader().ReadHandle<SafeFileHandle>()
            ?? throw new InvalidOperationException("The portal sent no PipeWire remote."), null);
    }

    // Calls a portal method and waits for the Response signal of its request: (0 success, 1 cancelled, 2 other; results).
    private static async Task<(uint Code, Dictionary<string, VariantValue> Results)> CallAsync(DBusConnection connection, string member,
        string signature, Arguments arguments)
    {
        var handleToken = $"mwe{Guid.NewGuid():N}";
        var path = $"/org/freedesktop/portal/desktop/request/{connection.UniqueName!.TrimStart(':').Replace('.', '_')}/{handleToken}";
        var response = new TaskCompletionSource<(uint, Dictionary<string, VariantValue>)>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var watch = await connection.WatchSignalAsync(Destination, path, "org.freedesktop.portal.Request", "Response",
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
                    response.TrySetException(notification.Exception ?? new InvalidOperationException("The screen cast portal closed the request."));
                }
            }, ObserverFlags.EmitOnConnectionClosed, false, null);
        var call = Message(connection, member, signature, arguments, handleToken);
        await connection.CallMethodAsync(call, static (message, _) => message.GetBodyReader().ReadObjectPathAsString(), null);
        return await response.Task;
    }

    // A method call on the ScreenCast interface with its arguments.
    private static MessageBuffer Message(DBusConnection connection, string member, string signature, Arguments arguments, string handleToken)
    {
        var writer = connection.GetMessageWriter();
        try
        {
            writer.WriteMethodCallHeader(Destination, ObjectPath, Interface, member, signature, MessageFlags.None);
            arguments(ref writer, handleToken);
            return writer.CreateMessage();
        }
        finally
        {
            writer.Dispose();
        }
    }
}
