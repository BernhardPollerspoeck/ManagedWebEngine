using Microsoft.Win32.SafeHandles;

namespace ManagedWebEngine.Host.ScreenCapture;

/// <summary>What a screen share shows: a whole monitor or one window.</summary>
public enum ScreenCaptureKind : byte
{
    Monitor,
    Window,
}

/// <summary>How the person's choice of a source ended.</summary>
public enum ScreenCaptureStatus : byte
{
    /// <summary>The person chose a source: <see cref="ScreenCaptureSelection.Source"/>.</summary>
    Selected,

    /// <summary>The person closed the dialog without sharing.</summary>
    Cancelled,

    /// <summary>No way to share here: a Wayland session without xdg-desktop-portal's ScreenCast, no display, another system.</summary>
    NotAvailable,
}

/// <summary>The options of <see cref="ScreenCaptureSelector.SelectAsync"/>.</summary>
public sealed record ScreenCaptureOptions
{
    /// <summary>The X11 window (XID, under Wayland XWayland's) that owns the dialog; 0 for none.</summary>
    public nint OwnerWindow { get; init; }

    /// <summary>Whether whole monitors are offered.</summary>
    public bool Monitors { get; init; } = true;

    /// <summary>Whether single windows are offered.</summary>
    public bool Windows { get; init; } = true;

    /// <summary>Whether the pointer is drawn into the frames (the portal's cursor mode "embedded", else "hidden").</summary>
    public bool ShowCursor { get; init; } = true;

    /// <summary>
    /// The site that asks (#1515, getDisplayMedia: its origin), named in the host's own dialog; null when the person asked
    /// (the demo's menu). The portal's dialog names the app, not the site.
    /// </summary>
    public string? Requester { get; init; }

    /// <summary>
    /// Whether the system's sound is offered with the source (#1516: the page asked for sound and
    /// <see cref="ScreenCaptureSelector.IsSystemAudioAvailable"/>): under X11 the option "Systemton teilen" of the host's own
    /// dialog, under Wayland a question of the host after the portal's dialog, which offers no sound. The person's answer is
    /// <see cref="ScreenCaptureSelection.SystemAudio"/>.
    /// </summary>
    public bool SystemAudio { get; init; }
}

/// <summary>The result of <see cref="ScreenCaptureSelector.SelectAsync"/>: its status and, when selected, the source.</summary>
public sealed record ScreenCaptureSelection(ScreenCaptureStatus Status, ScreenCaptureSource? Source)
{
    /// <summary>Whether the person allowed the system's sound with the source (#1516); only when it was offered.</summary>
    public bool SystemAudio { get; init; }

    public static ScreenCaptureSelection Cancelled { get; } = new(ScreenCaptureStatus.Cancelled, null);

    public static ScreenCaptureSelection NotAvailable { get; } = new(ScreenCaptureStatus.NotAvailable, null);
}

/// <summary>
/// A chosen source of a screen share, as the media process takes it to record the frames. Dispose it when the share ends:
/// for the portal that closes its session.
/// </summary>
public abstract class ScreenCaptureSource : IAsyncDisposable
{
    private protected ScreenCaptureSource(ScreenCaptureKind kind, int width, int height)
    {
        Kind = kind;
        Width = width;
        Height = height;
    }

    public ScreenCaptureKind Kind { get; }

    /// <summary>The size in pixels when known (the portal may leave it out: 0).</summary>
    public int Width { get; }

    public int Height { get; }

    public virtual ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// A source chosen in xdg-desktop-portal's ScreenCast dialog (Wayland): the PipeWire remote as a file descriptor and the
/// stream's node on it. The portal's session stays open until <see cref="DisposeAsync"/> closes it.
/// </summary>
public sealed class PipeWireCaptureSource : ScreenCaptureSource
{
    private readonly Func<ValueTask> _close;
    private int _closed;

    internal PipeWireCaptureSource(ScreenCaptureKind kind, int width, int height, SafeFileHandle remote, uint nodeId, string sessionHandle,
        Func<ValueTask> close)
        : base(kind, width, height)
    {
        Remote = remote;
        NodeId = nodeId;
        SessionHandle = sessionHandle;
        _close = close;
    }

    /// <summary>
    /// The file descriptor of the PipeWire remote of OpenPipeWireRemote (connect with pw_context_connect_fd, or pass it to the
    /// media process); the source owns it and closes it when disposed.
    /// </summary>
    public int RemoteDescriptor => (int)Remote.DangerousGetHandle();

    /// <summary>The PipeWire remote as received.</summary>
    internal SafeFileHandle Remote { get; }

    /// <summary>The PipeWire node id of the stream.</summary>
    public uint NodeId { get; }

    /// <summary>The portal session's object path.</summary>
    public string SessionHandle { get; }

    /// <summary>Whether the session was closed.</summary>
    public bool IsClosed => Volatile.Read(ref _closed) != 0;

    /// <summary>Closes the portal's session (Session.Close), the bus connection and the PipeWire remote; once.</summary>
    public override async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
        {
            return;
        }

        try
        {
            await _close();
        }
        finally
        {
            Remote.Dispose();
            await base.DisposeAsync();
        }
    }
}

/// <summary>
/// A source chosen in the own dialog of an X11 session: for a monitor the root window and the monitor's area in it, for a
/// window its XID (then <see cref="X"/> and <see cref="Y"/> are 0).
/// </summary>
public sealed class X11CaptureSource : ScreenCaptureSource
{
    internal X11CaptureSource(ScreenCaptureKind kind, ulong window, int x, int y, int width, int height, string title)
        : base(kind, width, height)
    {
        Window = window;
        X = x;
        Y = y;
        Title = title;
    }

    /// <summary>The window to record: the root window for a monitor, else the client window.</summary>
    public ulong Window { get; }

    public int X { get; }

    public int Y { get; }

    /// <summary>The monitor's name (RandR, e.g. "DP-1") or the window's title.</summary>
    public string Title { get; }
}

/// <summary>A preview picture of a source: BGRA, 4 bytes a pixel, rows without padding, opaque.</summary>
public sealed record ScreenCaptureThumbnail(int Width, int Height, byte[] Bgra);

/// <summary>A source an X11 session offers in the own dialog: a monitor or a window, with its title and preview.</summary>
public sealed record ScreenCaptureCandidate(ScreenCaptureKind Kind, ulong Window, string Title, int X, int Y, int Width, int Height,
    ScreenCaptureThumbnail? Thumbnail)
{
    /// <summary>The source to record when the person shares this candidate.</summary>
    public X11CaptureSource ToSource() => new(Kind, Window, X, Y, Width, Height, Title);
}
