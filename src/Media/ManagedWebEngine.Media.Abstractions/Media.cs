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

    /// <summary>
    /// Whether a track buffer of the segment mode (#1205) takes segments of <paramref name="mimeType"/> (a MIME type, optionally
    /// with a codecs parameter): what <c>MediaSource.isTypeSupported</c> and <c>addSourceBuffer</c> ask.
    /// </summary>
    MediaSupport CanPlaySegments(string mimeType);

    /// <summary>
    /// A player in the segment mode (#1205, Media Source Extensions): no byte source, the engine appends an initialization
    /// segment and media segments per track (<see cref="IMediaSegmentPlayer.AddTrack"/>). The caller subscribes to
    /// <see cref="IMediaPlayer.EventRaised"/>, then calls <see cref="IMediaPlayer.Load"/>. Decoded video frames go to
    /// <paramref name="frames"/>.
    /// </summary>
    IMediaSegmentPlayer CreateSegmentPlayer(IVideoFrameSink frames);

    /// <summary>The decoders and encoders of WebCodecs (#1512); null where the backend has none.</summary>
    IMediaCodecs? Codecs => null;

    /// <summary>
    /// An output of the engine's own sound (#1509, the base of Web Audio) to the system's default audio device, not opened
    /// yet; null where the backend has none (Media Foundation for now). In the media process (#1486) it plays there.
    /// </summary>
    IAudioOutput? CreateAudioOutput();

    /// <summary>
    /// Decodes a whole audio file (any container and codec the backend plays: MP3, Ogg Vorbis and Opus, AAC, FLAC, WAV) into
    /// interleaved 32-bit float samples at <paramref name="sampleRate"/>, for Web Audio's <c>decodeAudioData</c> (#1510); the
    /// first audio track only. Null when the backend cannot decode it (an unknown format, broken data, a missing codec, or a
    /// backend without decoding: Media Foundation for now). Blocks until done; call it off the engine thread.
    /// </summary>
    DecodedAudio? DecodeAudio(byte[] file, int sampleRate);
}

/// <summary>A decoded audio file (#1510): interleaved 32-bit float samples, <see cref="Channels"/> per frame.</summary>
public sealed record DecodedAudio(int SampleRate, int Channels, float[] Samples)
{
    public int Frames => Channels == 0 ? 0 : Samples.Length / Channels;

    /// <summary>The most samples (frames times channels) a backend decodes: 64 Mi floats (256 MiB); a larger file is null.</summary>
    public const int MaxSamples = 64 * 1024 * 1024;
}

/// <summary>
/// The engine's own PCM sound to an audio device (#1509): interleaved 32-bit float samples of <see cref="AudioOutputFormat"/>,
/// pushed with <see cref="Write"/>, which never blocks. <see cref="PlayedFrames"/> is the clock (the frames the device has
/// played, so <c>PlayedFrames / SampleRate</c> is the time Web Audio's <c>currentTime</c> derives from), <see cref="Latency"/>
/// the delay between a written frame and the speaker. Failures (the device is gone, the media process ended) come as an
/// <see cref="AudioOutputEventKind.Error"/> event, never as an exception of <see cref="Write"/>. Thread-safe.
/// </summary>
public interface IAudioOutput : IDisposable
{
    /// <summary>
    /// Opens the device for <paramref name="format"/> and starts playing what is written; the clock starts at 0. After
    /// <see cref="Stop"/> it may open again, also with another format. A failure is an Error event and the state Failed.
    /// </summary>
    void Open(AudioOutputFormat format);

    /// <summary>
    /// Takes as many whole frames of <paramref name="samples"/> (interleaved, <see cref="AudioOutputFormat.Channels"/> per frame)
    /// as fit into the output's buffer now and returns their number; 0 when it is full, closed or failed. Never blocks.
    /// </summary>
    int Write(ReadOnlySpan<float> samples);

    /// <summary>The frames <see cref="Write"/> would take now.</summary>
    int WritableFrames { get; }

    /// <summary>The frames played since <see cref="Open"/>: never goes back while open.</summary>
    long PlayedFrames { get; }

    /// <summary>The delay from a frame written now to the speaker, in seconds (the buffered frames and the device's latency).</summary>
    double Latency { get; }

    AudioOutputState State { get; }

    /// <summary>Stops playing and closes the device; frames not played yet are dropped.</summary>
    void Stop();

    /// <summary>Raised on any thread.</summary>
    event EventHandler<AudioOutputEvent>? EventRaised;
}

/// <summary>The format of an audio output: frames per second and samples per frame (interleaved 32-bit float).</summary>
public readonly record struct AudioOutputFormat(int SampleRate, int Channels);

/// <summary>The states of an audio output.</summary>
public enum AudioOutputState : byte { Closed, Playing, Failed }

/// <summary>What an audio output reports.</summary>
public enum AudioOutputEventKind : byte
{
    /// <summary>The sound moved to another device (the system's default changed); <see cref="IAudioOutput.Latency"/> may differ.</summary>
    DeviceChanged,

    /// <summary>The output failed (<see cref="AudioOutputEvent.Message"/>); the state is Failed, nothing more is played.</summary>
    Error,
}

/// <summary>An event of an audio output.</summary>
public sealed record AudioOutputEvent(AudioOutputEventKind Kind)
{
    public string? Message { get; init; }
}

/// <summary>
/// A player fed with appended segments (#1205): one <see cref="IMediaTrackBuffer"/> per SourceBuffer. Its events are those of
/// <see cref="IMediaPlayer"/>: <see cref="MediaPlayerEventKind.MetadataLoaded"/> once every track has its initialization
/// segment, <see cref="MediaPlayerEventKind.FirstFrameLoaded"/> and <see cref="MediaPlayerEventKind.CanPlay"/> once the current
/// position is buffered, <see cref="MediaPlayerEventKind.Waiting"/> when playback runs out of appended data, and
/// <see cref="MediaPlayerEventKind.Ended"/> only after <see cref="EndOfStream"/>. <see cref="IMediaPlayer.Buffered"/> is the
/// intersection of the tracks' buffered ranges.
/// </summary>
public interface IMediaSegmentPlayer : IMediaPlayer
{
    /// <summary>
    /// A new track buffer for segments of <paramref name="mimeType"/>; <see cref="NotSupportedException"/> if
    /// <see cref="IMediaBackend.CanPlaySegments"/> says no.
    /// </summary>
    IMediaTrackBuffer AddTrack(string mimeType);

    /// <summary>Removes a track buffer and its segments.</summary>
    void RemoveTrack(IMediaTrackBuffer track);

    /// <summary>
    /// The duration the page set (<c>MediaSource.duration</c>); <see cref="MediaPlayerEventKind.DurationChanged"/> follows.
    /// Without it the duration comes from the initialization segment, else positive infinity, and grows with the appended
    /// segments.
    /// </summary>
    void SetDuration(double seconds);

    /// <summary>
    /// Every segment is appended (<c>endOfStream()</c>): the duration becomes the end of the buffered ranges and playback ends
    /// there. A later append opens the stream again.
    /// </summary>
    void EndOfStream();
}

/// <summary>
/// The segments of one track (a SourceBuffer): an initialization segment, then media segments in any order; a segment that
/// overlaps buffered ones replaces them. Times in seconds. Used on one thread at a time.
/// </summary>
public interface IMediaTrackBuffer
{
    /// <summary>The MIME type the track was added with.</summary>
    string MimeType { get; }

    /// <summary>Added to the times of every media segment appended after it was set.</summary>
    double TimestampOffset { get; set; }

    /// <summary>The time ranges of the track's media segments, sorted and not overlapping.</summary>
    IReadOnlyList<MediaTimeRange> Buffered { get; }

    /// <summary>
    /// Appends bytes: an initialization segment, media segments or a part of one (the rest follows in the next append).
    /// Completes when the complete segments are buffered; <see cref="InvalidDataException"/> if the bytes do not parse,
    /// <see cref="OperationCanceledException"/> when cancelled (<c>abort()</c>), which also drops a partial segment.
    /// </summary>
    Task AppendAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken);

    /// <summary>Removes the media of [<paramref name="start"/>, <paramref name="end"/>) from the track.</summary>
    Task RemoveAsync(double start, double end, CancellationToken cancellationToken);

    /// <summary>
    /// <c>abort()</c>: resets the parser, dropping the bytes of a segment appended only in part, so the next append starts at a
    /// box (an initialization segment after a seek or a quality switch). The buffered segments stay.
    /// </summary>
    void ResetParser();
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

    /// <summary>
    /// The decoded sound goes to <paramref name="samples"/> as blocks of PCM at the pace of playback, with the volume and mute
    /// applied, instead of to the system's device (a MediaElementAudioSourceNode of Web Audio, #1511); null gives it to the
    /// device again. Blocks come on the backend's threads. A backend that cannot hand its sound over (Media Foundation for now)
    /// keeps it on the device: the default does nothing.
    /// </summary>
    void SetAudioSink(IAudioSampleSink? samples)
    {
    }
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
