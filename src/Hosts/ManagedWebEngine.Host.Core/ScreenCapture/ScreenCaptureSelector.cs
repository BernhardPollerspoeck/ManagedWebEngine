using Tmds.DBus.Protocol;

namespace ManagedWebEngine.Host.ScreenCapture;

/// <summary>
/// The choice of a screen share's source (#1513). In a Wayland session the host's window runs on XWayland and X11 would see
/// only XWayland's windows, so the choice goes to xdg-desktop-portal's ScreenCast dialog (a PipeWire remote and node); in an
/// X11 session the host's own dialog lists the monitors and windows with previews (a root window area or a window id).
/// </summary>
public static class ScreenCaptureSelector
{
    /// <summary>
    /// Lets the person choose a source. <paramref name="pick"/> is the host's own dialog of an X11 session: it gets the
    /// sources with titles and previews and returns the chosen one, or null for "Abbrechen"; it runs on the caller's
    /// context. Returns <see cref="ScreenCaptureStatus.Cancelled"/> when the person cancels and
    /// <see cref="ScreenCaptureStatus.NotAvailable"/> without a portal (Wayland), without a display or on another system.
    /// Throws <see cref="InvalidOperationException"/> when the portal fails during the choice (an error reply, the bus gone).
    /// </summary>
    public static async Task<ScreenCaptureSelection> SelectAsync(ScreenCaptureOptions options,
        Func<IReadOnlyList<ScreenCaptureCandidate>, Task<ScreenCaptureCandidate?>> pick)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(pick);
        if (!OperatingSystem.IsLinux())
        {
            return ScreenCaptureSelection.NotAvailable;
        }

        switch (SessionOf(Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"), Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"),
                    Environment.GetEnvironmentVariable("DISPLAY")))
        {
            case CaptureSession.Portal:
                try
                {
                    return await Task.Run(() => PortalScreenCast.SelectAsync(options, Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS")));
                }
                catch (Exception exception) when (exception is DBusErrorReplyException or DBusConnectionException)
                {
                    // The host need not know the D-Bus library.
                    throw new InvalidOperationException($"The screen cast portal failed: {exception.Message}", exception);
                }
            case CaptureSession.X11:
                var candidates = await Task.Run(() =>
                {
                    using var display = X11Display.Open();
                    return display is null ? null : X11CaptureSources.List(display, options);
                });
                return candidates is null ? ScreenCaptureSelection.NotAvailable : await PickAsync(candidates, pick);
            default:
                return ScreenCaptureSelection.NotAvailable;
        }
    }

    /// <summary>
    /// Whether the system's sound can be shared without the engine's own (#1516): on Linux under PipeWire, which handles the
    /// sound itself (an Audio/Sink in its graph), with its tools pw-dump and pw-link, which link every other program's playback
    /// to the share; the same check as the GStreamer backend's (PipeWireSystemAudio, shared as source). Elsewhere (PulseAudio,
    /// also beside a PipeWire for screen sharing only; other systems) the engine's own sound cannot be left out, so the option
    /// is not offered, not even with a warning (decided for #1516: an echo in a meeting is worse than no system sound). Runs
    /// pw-dump once, so call it off the UI thread.
    /// </summary>
    public static bool IsSystemAudioAvailable() => Media.GStreamer.PipeWireSystemAudio.IsAvailable();

    /// <summary>The own dialog's answer as a selection: the chosen candidate's source, or cancelled.</summary>
    internal static async Task<ScreenCaptureSelection> PickAsync(IReadOnlyList<ScreenCaptureCandidate> candidates,
        Func<IReadOnlyList<ScreenCaptureCandidate>, Task<ScreenCaptureCandidate?>> pick) =>
        await pick(candidates) is { } chosen
            ? new ScreenCaptureSelection(ScreenCaptureStatus.Selected, chosen.ToSource())
            : ScreenCaptureSelection.Cancelled;

    /// <summary>
    /// The way to choose in this session: the portal under Wayland (XDG_SESSION_TYPE wayland or WAYLAND_DISPLAY set), the own
    /// dialog under X11 (DISPLAY set), none otherwise.
    /// </summary>
    internal static CaptureSession SessionOf(string? sessionType, string? waylandDisplay, string? display) =>
        string.Equals(sessionType, "wayland", StringComparison.OrdinalIgnoreCase) || !string.IsNullOrEmpty(waylandDisplay) ? CaptureSession.Portal
        : !string.IsNullOrEmpty(display) ? CaptureSession.X11
        : CaptureSession.None;

    internal enum CaptureSession : byte
    {
        None,
        Portal,
        X11,
    }
}
