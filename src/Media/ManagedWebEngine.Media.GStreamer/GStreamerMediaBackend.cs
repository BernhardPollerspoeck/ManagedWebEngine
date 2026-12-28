namespace ManagedWebEngine.Media.GStreamer;

/// <summary>
/// The media backend on the system's GStreamer (#1203, Linux): everything unencrypted, hardware decoders where the system
/// ranks them first, no DRM. <see cref="TryCreate"/> returns null where GStreamer (core, app library, playbin) is missing;
/// the host's composition root then leaves <c>EngineServices.Media</c> empty and the media elements say "Media not available".
/// </summary>
public sealed class GStreamerMediaBackend : IMediaBackend
{
    private static readonly Lock InitLock = new();
    private static bool? _available;

    private readonly string _installPage;
    private readonly string _audioSink;

    private GStreamerMediaBackend(string installPage, string audioSink) => (_installPage, _audioSink) = (installPage, audioSink);

    /// <summary>The backend, or null if this is not Linux or GStreamer with playbin, appsrc and appsink is not installed.</summary>
    public static GStreamerMediaBackend? TryCreate() => TryCreate("autoaudiosink");

    /// <summary>The backend with another sink of the audio output (#1509), a gst-launch description such as "fakesink sync=true".</summary>
    internal static GStreamerMediaBackend? TryCreate(string audioSink) =>
        IsAvailable() ? new GStreamerMediaBackend(InstallPages.ForThisSystem(), audioSink) : null;

    /// <summary>True if GStreamer is installed and initialised (once per process).</summary>
    internal static bool IsAvailable()
    {
        lock (InitLock)
        {
            _available ??= OperatingSystem.IsLinux() && Native.TryLoad() && Initialize();
            return _available.Value;
        }
    }

    public MediaSupport CanPlayType(string mimeType)
    {
        // Without probing the registry per codec, the containers GStreamer's base and good plugins demux are "maybe".
        var type = mimeType.Split(';')[0].Trim().ToLowerInvariant();
        return type switch
        {
            "video/mp4" or "video/webm" or "video/ogg" or "video/quicktime" or "video/x-matroska" or "video/x-msvideo"
                or "audio/mp4" or "audio/mpeg" or "audio/ogg" or "audio/webm" or "audio/wav" or "audio/x-wav" or "audio/wave"
                or "audio/flac" or "audio/x-flac" or "audio/aac" => MediaSupport.Maybe,
            _ => MediaSupport.No,
        };
    }

    public IMediaPlayer CreatePlayer(IMediaByteSource source, IVideoFrameSink frames) => new GStreamerPlayer(source, frames, _installPage);

    /// <summary>
    /// The segment mode (#1205) takes fragmented MP4 (video/mp4, audio/mp4; qtdemux of the good plugins): the appended segments
    /// are played as one fragmented MP4 through the playbin's appsrc (SegmentedPlayer). By the container only, as CanPlayType:
    /// the codecs parameter is not checked against the installed decoders (contracts.md 9.50).
    /// </summary>
    public MediaSupport CanPlaySegments(string mimeType) =>
        mimeType.Split(';')[0].Trim().ToLowerInvariant() is "video/mp4" or "audio/mp4" ? CanPlayType(mimeType) : MediaSupport.No;

    public IMediaSegmentPlayer CreateSegmentPlayer(IVideoFrameSink frames) => new Segments.SegmentedPlayer(CreatePlayer, CanPlaySegments, frames);

    /// <summary>The WebCodecs decoders and encoders (#1512) on the elements of this system (GStreamerCodecs).</summary>
    public IMediaCodecs? Codecs { get; } = new GStreamerCodecs();

    /// <summary>
    /// The engine's own sound (#1509): <c>appsrc ! audioconvert ! audioresample ! autoaudiosink</c>, so PipeWire, PulseAudio or
    /// ALSA, as the system ranks them.
    /// </summary>
    public IAudioOutput? CreateAudioOutput() => new GStreamerAudioOutput(_audioSink);

    /// <summary>decodeAudioData's files (#1510): through decodebin, so whatever codec plugins the system has (GStreamerAudioDecoder).</summary>
    public DecodedAudio? DecodeAudio(byte[] file, int sampleRate) => GStreamerAudioDecoder.Decode(file, sampleRate);

    private static bool Initialize()
    {
        if (Native.gst_init_check(0, 0, out var error) == 0)
        {
            Native.TakeError(error);
            return false;
        }

        foreach (var factory in new[] { "playbin", "appsrc", "appsink" })
        {
            var found = Native.gst_element_factory_find(factory);
            if (found == 0)
            {
                return false;
            }

            Native.gst_object_unref(found);
        }

        return true;
    }
}
