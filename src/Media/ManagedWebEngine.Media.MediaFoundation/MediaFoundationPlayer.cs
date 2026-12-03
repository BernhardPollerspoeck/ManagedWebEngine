using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace ManagedWebEngine.Media.MediaFoundation;

/// <summary>
/// A player of <see cref="MediaFoundationBackend"/>: one media engine fed from the byte source, and one thread of its own that
/// turns the engine's events into <see cref="MediaPlayerEvent"/>s and, while playing, asks the engine for a new frame every
/// few milliseconds (OnVideoStreamTick) and reads it back (TransferVideoFrame into the BGRA texture). The first frame and the
/// frame after a seek are presented before FirstFrameLoaded and SeekCompleted. Control calls go straight to the media engine,
/// which is free-threaded.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class MediaFoundationPlayer : IMediaPlayer
{
    private static readonly TimeSpan FramePollInterval = TimeSpan.FromMilliseconds(8);

    private readonly IMediaByteSource _source;
    private readonly IVideoFrameSink _frames;
    private readonly Lock _lock = new();
    private readonly CancellationTokenSource _reads = new();
    private readonly BlockingCollection<(uint Event, nuint Param1, uint Param2)> _events = [];
    private IMFMediaEngineEx? _engine;
    private VideoFrameReader? _reader;
    private Thread? _thread;
    private volatile MediaPlayerState _state = MediaPlayerState.Opening;
    private MediaSize _size;
    private double _rate = 1;
    private double _volume = 1;
    private bool _muted;
    private bool _playRequested;
    // The position while not playing (paused, ended, failed): stable between calls, as HTML's official playback position.
    private double? _stablePosition;
    private bool _disposed;

    public MediaFoundationPlayer(IMediaByteSource source, IVideoFrameSink frames)
    {
        _source = source;
        _frames = frames;
    }

    public event EventHandler<MediaPlayerEvent>? EventRaised;

    public MediaPlayerState State => _state;

    public double Rate
    {
        get { lock (_lock) { return _rate; } }
        set
        {
            lock (_lock)
            {
                _rate = value;
                _engine?.SetPlaybackRate(value);
            }
        }
    }

    public double Volume
    {
        get { lock (_lock) { return _volume; } }
        set
        {
            lock (_lock)
            {
                _volume = Math.Clamp(value, 0, 1);
                _engine?.SetVolume(_volume);
            }
        }
    }

    public bool Muted
    {
        get { lock (_lock) { return _muted; } }
        set
        {
            lock (_lock)
            {
                _muted = value;
                _engine?.SetMuted(value ? 1 : 0);
            }
        }
    }

    public double Duration
    {
        get { lock (_lock) { return _engine?.GetDuration() ?? double.NaN; } }
    }

    public double CurrentTime
    {
        get { lock (_lock) { return _stablePosition ?? _engine?.GetCurrentTime() ?? 0; } }
    }

    public IReadOnlyList<MediaTimeRange> Buffered
    {
        get
        {
            lock (_lock)
            {
                if (_engine is null)
                {
                    return [];
                }

                var ranges = _engine.GetBuffered();
                var list = new List<MediaTimeRange>();
                for (var i = 0u; i < ranges.GetLength(); i++)
                {
                    list.Add(new MediaTimeRange(ranges.GetStart(i), ranges.GetEnd(i)));
                }

                return list;
            }
        }
    }

    public MediaSize VideoSize
    {
        get { lock (_lock) { return _size; } }
    }

    public void Load()
    {
        try
        {
            lock (_lock)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                _reader = VideoFrameReader.Create();
                var engine = MediaFoundationBackend.CreateEngine(new MediaEngineNotify(OnEngineEvent), _reader.DeviceManager);
                _engine = engine;
                engine.SetPreload(MF.PreloadAutomatic);
                engine.SetPlaybackRate(_rate);
                engine.SetDefaultPlaybackRate(1);
                engine.SetVolume(_volume);
                engine.SetMuted(_muted ? 1 : 0);
                _thread = new Thread(Run) { IsBackground = true, Name = "Media Foundation player" };
                _thread.SetApartmentState(ApartmentState.MTA);
                _thread.Start();
                // The URL only tells the media engine the container (by its extension); the bytes come from the byte stream.
                engine.SetSourceFromByteStream(new MediaByteStream(_source, _reads.Token), "media" + ExtensionOf(_source.MimeType));
            }
        }
        catch (Exception exception) when (exception is COMException or DllNotFoundException or EntryPointNotFoundException)
        {
            Fail(MediaErrorKind.SourceNotSupported, exception.Message);
        }
    }

    public void Play()
    {
        lock (_lock)
        {
            if (_engine is null || _state == MediaPlayerState.Failed)
            {
                return;
            }

            _engine.Play();
            _stablePosition = null;
            if (_state == MediaPlayerState.Opening)
            {
                _playRequested = true;
            }
            else
            {
                _state = MediaPlayerState.Playing;
            }
        }
    }

    public void Pause()
    {
        lock (_lock)
        {
            if (_engine is null || _state == MediaPlayerState.Failed)
            {
                return;
            }

            _engine.Pause();
            _playRequested = false;
            if (_state == MediaPlayerState.Playing)
            {
                _state = MediaPlayerState.Paused;
                _stablePosition = _engine.GetCurrentTime();
            }
        }
    }

    public void Seek(double seconds)
    {
        lock (_lock)
        {
            if (_engine is null || _state == MediaPlayerState.Failed)
            {
                return;
            }

            var duration = _engine.GetDuration();
            var target = Math.Max(0, double.IsNaN(duration) ? seconds : Math.Min(seconds, duration));
            _engine.SetCurrentTime(target);
            if (_state == MediaPlayerState.Ended)
            {
                _state = MediaPlayerState.Paused;
            }

            if (_state != MediaPlayerState.Playing)
            {
                _stablePosition = target;
            }
        }
    }

    public void Dispose()
    {
        IMFMediaEngineEx? engine;
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            engine = _engine;
            _engine = null;
        }

        _reads.Cancel();
        _events.CompleteAdding();
        if (_thread is not null && _thread != Thread.CurrentThread)
        {
            _thread.Join();
        }

        engine?.Shutdown();
        _reader?.Dispose();
        _events.Dispose();
        _reads.Dispose();
    }

    /// <summary>On Media Foundation's threads: queue the event for the player's thread.</summary>
    private void OnEngineEvent(uint mediaEvent, nuint param1, uint param2)
    {
        try
        {
            _events.Add((mediaEvent, param1, param2));
        }
        catch (InvalidOperationException)
        {
            // Disposed (also ObjectDisposedException): the engine reports its shutdown after the player stopped listening.
        }
    }

    /// <summary>The player's thread: engine events in order, and the frames while playing.</summary>
    private void Run()
    {
        try
        {
            while (!_events.IsCompleted)
            {
                if (_events.TryTake(out var item, FramePollInterval))
                {
                    Handle(item.Event, item.Param1, item.Param2);
                }

                if (_state == MediaPlayerState.Playing)
                {
                    PresentNewFrame();
                }
            }
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void Handle(uint mediaEvent, nuint param1, uint param2)
    {
        switch (mediaEvent)
        {
            case MF.EventDurationChange:
                Raise(MediaPlayerEventKind.DurationChanged);
                break;
            case MF.EventLoadedMetadata:
            case MF.EventFormatChange:
                lock (_lock)
                {
                    _size = ReadVideoSize();
                    if (mediaEvent == MF.EventLoadedMetadata && _state == MediaPlayerState.Opening)
                    {
                        _state = _playRequested ? MediaPlayerState.Playing : MediaPlayerState.Paused;
                        // A seek while opening keeps its target; otherwise the position starts at 0.
                        _stablePosition = _playRequested ? null : _stablePosition ?? 0;
                    }
                }

                if (mediaEvent == MF.EventLoadedMetadata)
                {
                    Raise(MediaPlayerEventKind.MetadataLoaded);
                }

                break;
            case MF.EventLoadedData:
                PresentCurrentFrame();
                Raise(MediaPlayerEventKind.FirstFrameLoaded);
                break;
            case MF.EventCanPlay:
                Raise(MediaPlayerEventKind.CanPlay);
                break;
            case MF.EventCanPlayThrough:
                Raise(MediaPlayerEventKind.CanPlayThrough);
                break;
            case MF.EventProgress:
                Raise(MediaPlayerEventKind.Progress);
                break;
            case MF.EventWaiting:
                Raise(MediaPlayerEventKind.Waiting);
                break;
            case MF.EventTimeUpdate:
                Raise(MediaPlayerEventKind.TimeUpdate);
                break;
            case MF.EventSeeked:
                PresentCurrentFrame();
                Raise(MediaPlayerEventKind.SeekCompleted);
                break;
            case MF.EventEnded:
                lock (_lock)
                {
                    if (_engine is null)
                    {
                        return;
                    }

                    _state = MediaPlayerState.Ended;
                    _stablePosition = _engine.GetCurrentTime();
                }

                PresentNewFrame();
                Raise(MediaPlayerEventKind.Ended);
                break;
            case MF.EventError:
                // param1 is the MF_MEDIA_ENGINE_ERR code (HTMLMediaElement's MediaError codes), param2 the HRESULT.
                var kind = (int)param1 switch
                {
                    2 => MediaErrorKind.Network,
                    4 => MediaErrorKind.SourceNotSupported,
                    _ => MediaErrorKind.Decode,
                };
                Fail(kind, $"Media Foundation error {param1} (HRESULT 0x{param2:X8}).");
                break;
        }
    }

    private MediaSize ReadVideoSize()
    {
        if (_engine is null || _engine.HasVideo() == 0)
        {
            return default;
        }

        _engine.GetNativeVideoSize(out var width, out var height);
        return new MediaSize((int)width, (int)height);
    }

    /// <summary>The frame the engine has for now, if it has a new one (while playing).</summary>
    private void PresentNewFrame()
    {
        VideoFrame? frame = null;
        lock (_lock)
        {
            if (_engine is null || _reader is null || _size.Width <= 0 || _size.Height <= 0)
            {
                return;
            }

            if (_engine.OnVideoStreamTick(out var time) == 0)
            {
                frame = ReadFrame(time / 10_000_000.0);
            }
        }

        if (frame is not null)
        {
            _frames.Present(frame);
        }
    }

    /// <summary>The frame at the current position, new or not (the first frame, the frame after a seek).</summary>
    private void PresentCurrentFrame()
    {
        VideoFrame? frame;
        lock (_lock)
        {
            if (_engine is null || _reader is null || _size.Width <= 0 || _size.Height <= 0)
            {
                return;
            }

            var time = _engine.OnVideoStreamTick(out var ticks) == 0 ? ticks / 10_000_000.0 : _engine.GetCurrentTime();
            frame = ReadFrame(time);
        }

        _frames.Present(frame);
    }

    private VideoFrame ReadFrame(double time)
    {
        var pixels = _reader!.Read(_engine!, _size.Width, _size.Height);
        return new VideoFrame(_size.Width, _size.Height, _size.Width * 4, pixels, time);
    }

    private void Fail(MediaErrorKind kind, string message)
    {
        lock (_lock)
        {
            _state = MediaPlayerState.Failed;
            _stablePosition ??= 0;
        }

        Raise(new MediaPlayerEvent(MediaPlayerEventKind.Error) { ErrorKind = kind, Message = message });
    }

    private void Raise(MediaPlayerEventKind kind) => Raise(new MediaPlayerEvent(kind));

    private void Raise(MediaPlayerEvent @event) => EventRaised?.Invoke(this, @event);

    /// <summary>The file extension Media Foundation picks its container parser by, for a MIME type (MP4 when unknown).</summary>
    internal static string ExtensionOf(string? mimeType) =>
        (mimeType?.Split(';')[0].Trim().ToLowerInvariant()) switch
        {
            "audio/mp4" or "audio/x-m4a" => ".m4a",
            "audio/mpeg" or "audio/mp3" => ".mp3",
            "audio/aac" or "audio/aacp" => ".aac",
            "audio/wav" or "audio/wave" or "audio/x-wav" => ".wav",
            "audio/flac" => ".flac",
            "video/quicktime" => ".mov",
            "video/3gpp" or "audio/3gpp" => ".3gp",
            "video/mp2t" => ".ts",
            "video/x-ms-wmv" => ".wmv",
            "audio/x-ms-wma" => ".wma",
            "video/x-msvideo" => ".avi",
            _ => ".mp4",
        };
}
