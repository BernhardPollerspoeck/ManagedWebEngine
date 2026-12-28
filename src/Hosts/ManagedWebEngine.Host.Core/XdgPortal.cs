using Tmds.DBus.Protocol;

namespace ManagedWebEngine.Host;

/// <summary>
/// What the xdg-desktop-portal interfaces share (the print dialog #1304, screen sharing #1513) over the session bus
/// (Tmds.DBus.Protocol, MIT): the connection, the parent window, the bus's answers that mean "no portal here" and a call
/// whose answer comes as the Response signal of its request object.
/// </summary>
internal static class XdgPortal
{
    public const string Destination = "org.freedesktop.portal.Desktop";
    public const string ObjectPath = "/org/freedesktop/portal/desktop";

    // The bus's answers that mean "there is no such portal here".
    private static readonly string[] Missing =
    [
        "org.freedesktop.DBus.Error.ServiceUnknown", "org.freedesktop.DBus.Error.UnknownMethod", "org.freedesktop.DBus.Error.UnknownInterface",
        "org.freedesktop.DBus.Error.UnknownObject", "org.freedesktop.DBus.Error.NameHasNoOwner",
    ];

    /// <summary>Writes a portal method call; the handle token is the request's, so its Response signal is known before the call.</summary>
    public delegate void WriteCall(ref MessageWriter writer, string handleToken);

    /// <summary>Whether the bus's error reply means the portal is missing.</summary>
    public static bool IsMissing(DBusErrorReplyException exception) => Missing.Contains(exception.ErrorName);

    /// <summary>Connects to the session bus at <paramref name="busAddress"/>; null without an address or a bus there.</summary>
    public static async Task<DBusConnection?> ConnectAsync(string? busAddress)
    {
        if (string.IsNullOrEmpty(busAddress))
        {
            return null;
        }

        var connection = new DBusConnection(busAddress);
        try
        {
            await connection.ConnectAsync();
            return connection;
        }
        catch (Exception exception) when (exception is DBusConnectionException or IOException or System.Net.Sockets.SocketException or NotSupportedException
                                              or ArgumentException)
        {
            connection.Dispose();
            return null;
        }
    }

    /// <summary>The portal's parent window: "x11:&lt;id in hex&gt;", or empty without one.</summary>
    public static string ParentWindow(nint window) => window != 0 ? $"x11:{window:x}" : string.Empty;

    /// <summary>The request object's path the portal answers on (Request interface): known before the call, so no answer is missed.</summary>
    public static string RequestPath(string uniqueName, string handleToken) =>
        $"/org/freedesktop/portal/desktop/request/{uniqueName.TrimStart(':').Replace('.', '_')}/{handleToken}";

    /// <summary>Calls a portal method and waits for the Response signal of its request: (0 success, 1 cancelled, 2 other; results).</summary>
    public static async Task<(uint Code, Dictionary<string, VariantValue> Results)> RequestAsync(DBusConnection connection, WriteCall write)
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
                    response.TrySetException(notification.Exception ?? new InvalidOperationException("The portal closed the request."));
                }
            }, ObserverFlags.EmitOnConnectionClosed, false, null);
        MessageBuffer call;
        var writer = connection.GetMessageWriter();
        try
        {
            write(ref writer, handleToken);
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
