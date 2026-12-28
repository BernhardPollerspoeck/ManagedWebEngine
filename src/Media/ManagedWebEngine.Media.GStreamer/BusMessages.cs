namespace ManagedWebEngine.Media.GStreamer;

/// <summary>
/// A message of the pipeline's bus as the mapping needs it: its GstMessageType, for an error the GError's domain, code and
/// text, for buffering the percentage, for an element message "missing-plugin" the description of what is missing.
/// </summary>
internal readonly record struct BusMessage(int Type)
{
    // GstMessageType
    public const int Eos = 1 << 0, Error = 1 << 1, Buffering = 1 << 5, Element = 1 << 15, DurationChanged = 1 << 18, Latency = 1 << 19,
        AsyncDone = 1 << 21;

    public string? ErrorDomain { get; init; }

    public int ErrorCode { get; init; }

    public string? Text { get; init; }

    public int Percent { get; init; } = 100;

    public string? MissingPlugin { get; init; }
}

/// <summary>
/// Maps the bus messages of one player to the contract's events (#1203). Pure: the player reads the messages and applies the
/// events. The first ASYNC_DONE is the preroll (metadata, first frame, can play); a later one after a seek completes it.
/// </summary>
internal sealed class BusMessages(string installPage)
{
    // GstStreamError, GstCoreError
    private const int StreamTypeNotFound = 4, StreamWrongType = 5, StreamCodecNotFound = 6;
    private const int CoreMissingPlugin = 12;

    private readonly List<string> _missing = [];
    private bool _prerolled;
    private bool _seeking;
    private bool _buffering;

    /// <summary>True once the first ASYNC_DONE arrived.</summary>
    public bool Prerolled => _prerolled;

    /// <summary>The player started a seek: the next ASYNC_DONE completes it.</summary>
    public void SeekStarted() => _seeking = true;

    public IReadOnlyList<MediaPlayerEvent> Map(BusMessage message)
    {
        switch (message.Type)
        {
            case BusMessage.AsyncDone when !_prerolled:
                _prerolled = true;
                _seeking = false;
                return Events(MediaPlayerEventKind.MetadataLoaded, MediaPlayerEventKind.FirstFrameLoaded, MediaPlayerEventKind.Progress,
                    MediaPlayerEventKind.CanPlay, MediaPlayerEventKind.CanPlayThrough);
            case BusMessage.AsyncDone when _seeking:
                _seeking = false;
                return Events(MediaPlayerEventKind.SeekCompleted);
            case BusMessage.DurationChanged:
                return Events(MediaPlayerEventKind.DurationChanged);
            case BusMessage.Eos:
                return Events(MediaPlayerEventKind.Ended);
            case BusMessage.Buffering when message.Percent < 100 && !_buffering:
                _buffering = true;
                return Events(MediaPlayerEventKind.Waiting);
            case BusMessage.Buffering when message.Percent >= 100 && _buffering:
                _buffering = false;
                return Events(MediaPlayerEventKind.Progress);
            case BusMessage.Element when message.MissingPlugin is { Length: > 0 } missing:
                if (!_missing.Contains(missing))
                {
                    _missing.Add(missing);
                }

                return [];
            case BusMessage.Error:
                return [ErrorOf(message)];
            default:
                return [];
        }
    }

    // An error whose code says a plugin is missing (codec not found, missing plugin) is "source not supported" with the hint,
    // described by the missing-plugin messages before it. Such a message alone does not make a later error a plugin error:
    // playbin also posts one for an optional stream it then plays without (a video whose audio decoder is missing). A resource error is a network error (the engine's byte source failed); a stream that no plugin recognises is not
    // supported; every other failure is a decode error.
    private MediaPlayerEvent ErrorOf(BusMessage message)
    {
        var stream = message.ErrorDomain == "gst-stream-error-quark";
        var core = message.ErrorDomain == "gst-core-error-quark";
        if ((stream && message.ErrorCode == StreamCodecNotFound) || (core && message.ErrorCode == CoreMissingPlugin))
        {
            var description = _missing.Count > 0 ? string.Join(", ", _missing) : message.Text ?? "unknown codec";
            return new MediaPlayerEvent(MediaPlayerEventKind.Error)
            {
                ErrorKind = MediaErrorKind.SourceNotSupported,
                Message = message.Text,
                MissingPlugin = new MediaMissingPlugin(description, installPage),
            };
        }

        var kind = message.ErrorDomain == "gst-resource-error-quark" ? MediaErrorKind.Network
            : stream && message.ErrorCode is StreamTypeNotFound or StreamWrongType ? MediaErrorKind.SourceNotSupported
            : MediaErrorKind.Decode;
        return new MediaPlayerEvent(MediaPlayerEventKind.Error) { ErrorKind = kind, Message = message.Text };
    }

    private static MediaPlayerEvent[] Events(params MediaPlayerEventKind[] kinds) => [.. kinds.Select(kind => new MediaPlayerEvent(kind))];
}
