namespace ManagedWebEngine.Media;

/// <summary>
/// The media backend (#1202): the operating system's player behind one contract (Media Foundation on Windows, GStreamer on
/// Linux). The backend never fetches on its own: it reads the bytes from the <see cref="IMediaByteSource"/> the engine gives
/// it, so the page's proxy, cookies and CORS apply. Own types only; no other contract crosses it.
/// </summary>
public interface IMediaBackend
{
    /// <summary>
    /// Whether the backend can play a resource of <paramref name="mimeType"/> (a MIME type, optionally with a codecs
    /// parameter): <see cref="MediaSupport.No"/>, <see cref="MediaSupport.Maybe"/> or <see cref="MediaSupport.Probably"/>.
    /// </summary>
    MediaSupport CanPlayType(string mimeType);

    /// <summary>
    /// A player for the resource behind <paramref name="source"/>, not opened yet: the caller subscribes to
    /// <see cref="IMediaPlayer.EventRaised"/>, then calls <see cref="IMediaPlayer.Load"/>. Decoded video frames go to
    /// <paramref name="frames"/>.
    /// </summary>
    IMediaPlayer CreatePlayer(IMediaByteSource source, IVideoFrameSink frames);
}

/// <summary>The answer of <see cref="IMediaBackend.CanPlayType"/>, as HTMLMediaElement.canPlayType reports it ("", "maybe", "probably").</summary>
public enum MediaSupport : byte { No, Maybe, Probably }

/// <summary>
/// The bytes of a media resource, fetched by the engine (Range requests through its loader). Thread-safe: a backend may read
/// from any thread, also several ranges at once.
/// </summary>
public interface IMediaByteSource
{
    /// <summary>The MIME type the server or the &lt;source type&gt; named; null if unknown.</summary>
    string? MimeType { get; }

    /// <summary>The length of the resource in bytes; null while unknown (before the first read, or a live stream).</summary>
    long? Length { get; }

    /// <summary>
    /// Reads up to <c>buffer.Length</c> bytes starting at <paramref name="offset"/>; returns the number of bytes read, 0 at
    /// the end of the resource. A network failure throws <see cref="IOException"/>.
    /// </summary>
    ValueTask<int> ReadAsync(long offset, Memory<byte> buffer, CancellationToken cancellationToken);
}

/// <summary>
/// A player of one resource. Its methods return at once; the work and its results come as events. Times are in seconds.
/// Properties may be read from any thread.
/// </summary>
public interface IMediaPlayer : IDisposable
{
    /// <summary>
    /// Opens the resource on the backend's own threads, reading only from the byte source, and reports through
    /// <see cref="EventRaised"/>: a failure is an <see cref="MediaPlayerEventKind.Error"/> event, never an exception.
    /// </summary>
    void Load();

    void Play();

    void Pause();

    /// <summary>Moves to <paramref name="seconds"/> (clamped to the duration); <see cref="MediaPlayerEventKind.SeekCompleted"/> follows.</summary>
    void Seek(double seconds);

    /// <summary>The playback rate; 1 is normal speed.</summary>
    double Rate { get; set; }

    /// <summary>From 0 to 1.</summary>
    double Volume { get; set; }

    bool Muted { get; set; }

    MediaPlayerState State { get; }

    /// <summary>NaN while unknown, positive infinity for an unbounded stream.</summary>
    double Duration { get; }

    double CurrentTime { get; }

    /// <summary>The time ranges the backend has buffered, sorted and not overlapping.</summary>
    IReadOnlyList<MediaTimeRange> Buffered { get; }

    /// <summary>The size of the decoded video in pixels; 0 by 0 for audio and before the metadata.</summary>
    MediaSize VideoSize { get; }

    /// <summary>Raised on any thread; the engine marshals the events onto its own thread.</summary>
    event EventHandler<MediaPlayerEvent>? EventRaised;
}

/// <summary>The states of a player.</summary>
public enum MediaPlayerState : byte { Opening, Paused, Playing, Ended, Failed }

/// <summary>What a player reports.</summary>
public enum MediaPlayerEventKind : byte
{
    /// <summary><see cref="IMediaPlayer.Duration"/> changed.</summary>
    DurationChanged,

    /// <summary>Duration and video size are known.</summary>
    MetadataLoaded,

    /// <summary>The frame at the current position is decoded.</summary>
    FirstFrameLoaded,

    /// <summary>Enough data to start playing.</summary>
    CanPlay,

    /// <summary>Enough data to play to the end without stalling.</summary>
    CanPlayThrough,

    /// <summary><see cref="IMediaPlayer.Buffered"/> grew.</summary>
    Progress,

    /// <summary>Playback stalls for data.</summary>
    Waiting,

    /// <summary>The position advanced while playing.</summary>
    TimeUpdate,

    /// <summary>A <see cref="IMediaPlayer.Seek"/> finished; the frame at the new position is presented.</summary>
    SeekCompleted,

    /// <summary>Playback reached the end.</summary>
    Ended,

    /// <summary>The resource could not be fetched or decoded (<see cref="MediaPlayerEvent.Error"/>).</summary>
    Error,
}

/// <summary>An event of a player.</summary>
public sealed record MediaPlayerEvent(MediaPlayerEventKind Kind)
{
    /// <summary>For <see cref="MediaPlayerEventKind.Error"/>: whether fetching or decoding failed, and a message.</summary>
    public MediaErrorKind ErrorKind { get; init; }

    public string? Message { get; init; }

    /// <summary>
    /// For <see cref="MediaPlayerEventKind.Error"/>: the operating system's player lacks a codec plugin for the resource
    /// (#1203); the engine shows a hint with a link to the installation page instead of a black box. Null otherwise.
    /// </summary>
    public MediaMissingPlugin? MissingPlugin { get; init; }
}

/// <summary>
/// A codec plugin the operating system's player lacks: what is missing as the player describes it (for example
/// "H.264 (Main Profile) decoder"), and the absolute URL of the page that explains how to install it on this system.
/// </summary>
public sealed record MediaMissingPlugin(string Description, string InstallPage);

/// <summary>The kinds of failure, as MediaError's codes (network 2, decode 3, source not supported 4).</summary>
public enum MediaErrorKind : byte { None, Network = 2, Decode = 3, SourceNotSupported = 4 }

/// <summary>A time range in seconds.</summary>
public readonly record struct MediaTimeRange(double Start, double End);

/// <summary>A size in pixels.</summary>
public readonly record struct MediaSize(int Width, int Height);

/// <summary>
/// Where a player's decoded frames go: BGRA buffers into the compositor's external surface of the element, or, for protected
/// content that must not reach the engine, an operating system surface the host shows in the frame's hole. Thread-safe.
/// </summary>
public interface IVideoFrameSink
{
    /// <summary>A decoded frame; the sink copies what it keeps, the buffer may be reused after the call.</summary>
    void Present(VideoFrame frame);

    /// <summary>The frames are shown on an operating system surface (a protected path); the engine leaves a hole for it.</summary>
    void PresentSurface(MediaSurfaceHandle surface);
}

/// <summary>
/// A decoded frame: <paramref name="Width"/> by <paramref name="Height"/> pixels, rows of <paramref name="Stride"/> bytes,
/// 32-bit BGRA with premultiplied alpha; <paramref name="Time"/> is its presentation time in seconds.
/// </summary>
public sealed record VideoFrame(int Width, int Height, int Stride, ReadOnlyMemory<byte> Pixels, double Time);

/// <summary>An operating system surface (a DXGI shared handle, a Wayland/X11 surface) with the video's size.</summary>
public readonly record struct MediaSurfaceHandle(nint Handle, MediaSize Size);
