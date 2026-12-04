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

    private GStreamerMediaBackend(string installPage) => _installPage = installPage;

    /// <summary>The backend, or null if this is not Linux or GStreamer with playbin, appsrc and appsink is not installed.</summary>
    public static GStreamerMediaBackend? TryCreate() => IsAvailable() ? new GStreamerMediaBackend(InstallPages.ForThisSystem()) : null;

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
