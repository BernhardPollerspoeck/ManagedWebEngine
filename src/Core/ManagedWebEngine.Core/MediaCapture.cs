using System.Text.Json.Nodes;
using ManagedWebEngine.Media;

namespace ManagedWebEngine.Core;

/// <summary>
/// An opened camera or microphone of getUserMedia (#1506): the capture backend's stream with its settings, shared by the tracks
/// cloned from one another. Its frames and sound go to the media elements of its enabled tracks (a disabled track's elements
/// get black frames, its sound nothing); it keeps the last frame for an element that attaches later. Stopped when its last
/// track stops. The backend delivers on its own thread.
/// </summary>
internal sealed class CaptureSource : IVideoFrameSink, IAudioSampleSink
{
    private readonly Lock _lock = new();
    private readonly List<CaptureTrack> _tracks = [];
    private ICaptureStream? _stream;
    private bool _closed;
    private VideoFrame? _last;
    private VideoFrame? _black;
    private string? _endedReason;
    private Action<string>? _ended;
    // A screen's (#1515): runs once when the source stops, so the host lets go of what it kept open for it.
    private Action? _stopped;

    private CaptureSource(MediaConstraints.Selection selection) => Selection = selection;

    public MediaConstraints.Selection Selection { get; }

    /// <summary>The sound of a MediaStreamAudioDestinationNode (#1511), not a device: no capture indicator, no other device.</summary>
    public bool FromGraph { get; private init; }

    /// <summary>
    /// The source of a MediaStreamAudioDestinationNode's track (#1511): the graph writes its sound (<see cref="Write"/>), at
    /// <paramref name="sampleRate"/> in <paramref name="channels"/> channels; no device is opened.
    /// </summary>
    public static CaptureSource ForGraph(int sampleRate, int channels)
    {
        var device = new CaptureDevice(CaptureDeviceKind.AudioInput, string.Empty, "MediaStreamAudioDestinationNode", string.Empty,
            [new CaptureFormat(0, 0, 0, sampleRate, channels)]);
        return new CaptureSource(new MediaConstraints.Selection(device, null, new AudioCaptureSettings(sampleRate, channels), 0)) { FromGraph = true };
    }

    /// <summary>A screen or window of getDisplayMedia (#1515): what is shared and with which limits; null for a camera or microphone.</summary>
    public ScreenShare? Screen { get; private init; }

    public CaptureDevice Device => Selection.Device;

    /// <summary>
    /// <paramref name="ended"/> runs once when the device went away or failed (on the backend's thread), at once when that
    /// happened already, so an end while the device opened is not lost.
    /// </summary>
    public void WhenEnded(Action<string> ended)
    {
        string? reason;
        lock (_lock)
        {
            reason = _endedReason;
            if (reason is null)
            {
                _ended = ended;
            }
        }

        if (reason is not null)
        {
            ended(reason);
        }
    }

    /// <summary>Whether <paramref name="track"/> is the only track of the source (no clone shares the device).</summary>
    public bool IsOnly(CaptureTrack track)
    {
        lock (_lock)
        {
            return _tracks.Count == 1 && _tracks[0] == track;
        }
    }

    /// <summary>Opens <paramref name="selection"/>'s device; the backend's exception (a busy or missing device) passes through.</summary>
    public static CaptureSource Open(ICaptureBackend backend, MediaConstraints.Selection selection)
    {
        var source = new CaptureSource(selection);
        var stream = selection.Video is { } video
            ? backend.OpenVideo(selection.Device.Id, video, source)
            : backend.OpenAudio(selection.Device.Id, selection.Audio!, source);
        stream.Ended += (_, e) => source.End(e.Message);
        lock (source._lock)
        {
            source._stream = stream;
        }

        return source;
    }

    /// <summary>
    /// Opens <paramref name="screen"/> for getDisplayMedia (#1515) with the limits of <paramref name="share"/>; the backend's
    /// exception passes through. <paramref name="stopped"/> runs once when the source stops (its last track, or
    /// <see cref="Close"/>).
    /// </summary>
    public static CaptureSource OpenScreen(ICaptureBackend backend, ScreenSource screen, ScreenShare share, Action stopped)
    {
        var device = new CaptureDevice(CaptureDeviceKind.VideoInput, screen.Id, share.Label, string.Empty, []);
        var settings = share.Settings;
        var source = new CaptureSource(new MediaConstraints.Selection(device,
            new VideoCaptureSettings(settings.MaxWidth, settings.MaxHeight, settings.MaxFrameRate), null, 0))
        {
            Screen = share,
        };
        var stream = backend.OpenScreen(screen, settings, source);
        source._stopped = stopped;
        stream.Ended += (_, e) => source.End(e.Message);
        lock (source._lock)
        {
            source._stream = stream;
        }

        return source;
    }

    /// <summary>
    /// Opens the system's sound <paramref name="sound"/> of a getDisplayMedia share (#1516) at <paramref name="settings"/>; the
    /// backend's exception passes through. <paramref name="stopped"/> runs once when the source stops.
    /// </summary>
    public static CaptureSource OpenSystemAudio(ICaptureBackend backend, SystemAudioSource sound, ScreenShare share, AudioCaptureSettings settings, Action stopped)
    {
        var device = new CaptureDevice(CaptureDeviceKind.AudioInput, sound.Id, "System Audio", string.Empty,
            [new CaptureFormat(0, 0, 0, settings.SampleRate, settings.Channels)]);
        var source = new CaptureSource(new MediaConstraints.Selection(device, null, settings, 0)) { Screen = share };
        var stream = backend.OpenSystemAudio(sound, settings, source);
        source._stopped = stopped;
        stream.Ended += (_, e) => source.End(e.Message);
        lock (source._lock)
        {
            source._stream = stream;
        }

        return source;
    }

    /// <summary>The size of the last frame (a screen's settings show the size its frames have); null before the first.</summary>
    public (int Width, int Height)? LastSize()
    {
        lock (_lock)
        {
            return _last is { } frame ? (frame.Width, frame.Height) : null;
        }
    }

    private void End(string reason)
    {
        Action<string>? ended;
        lock (_lock)
        {
            if (_endedReason is not null)
            {
                return;
            }

            (_endedReason, ended, _ended) = (reason, _ended, null);
        }

        ended?.Invoke(reason);
    }

    public void Add(CaptureTrack track)
    {
        lock (_lock)
        {
            _tracks.Add(track);
        }
    }

    /// <summary>Removes a stopped track; the last one stops the device and frees it.</summary>
    public void Remove(CaptureTrack track)
    {
        ICaptureStream? stop = null;
        lock (_lock)
        {
            _tracks.Remove(track);
            if (_tracks.Count == 0)
            {
                (stop, _stream, _closed) = (_stream, null, true);
            }
        }

        Stopped(stop);
    }

    /// <summary>Stops a source that no track took (getUserMedia failed or its document went away meanwhile).</summary>
    public void Close()
    {
        ICaptureStream? stop;
        lock (_lock)
        {
            (stop, _stream, _closed) = (_stream, null, true);
        }

        Stopped(stop);
    }

    private void Stopped(ICaptureStream? stream)
    {
        if (stream is null)
        {
            return;
        }

        stream.Stop();
        stream.Dispose();
        Interlocked.Exchange(ref _stopped, null)?.Invoke();
    }

    /// <summary>The last frame of the camera, for an element that shows the track from now on; null before the first.</summary>
    public VideoFrame? LastFrame(bool enabled)
    {
        lock (_lock)
        {
            return enabled ? _last : _last is null ? null : _black;
        }
    }

    public void Present(VideoFrame frame)
    {
        CaptureTrack[] tracks;
        VideoFrame copy;
        VideoFrame black;
        lock (_lock)
        {
            // The first frame may come while the device opens, before a track took the source: it is kept.
            if (_closed)
            {
                return;
            }

            copy = frame with { Pixels = frame.Pixels.ToArray() };
            _last = copy;
            if (_black is null || _black.Width != frame.Width || _black.Height != frame.Height)
            {
                var pixels = new byte[frame.Width * frame.Height * 4];
                for (var i = 3; i < pixels.Length; i += 4)
                {
                    pixels[i] = 255;
                }

                _black = new VideoFrame(frame.Width, frame.Height, frame.Width * 4, pixels, frame.Time);
            }

            black = _black;
            tracks = [.. _tracks];
        }

        foreach (var track in tracks)
        {
            track.Deliver(track.Enabled ? copy : black);
        }
    }

    public void PresentSurface(MediaSurfaceHandle surface)
    {
        // A camera delivers frames, never an operating system surface.
    }

    public void Write(AudioSamples samples)
    {
        CaptureTrack[] tracks;
        lock (_lock)
        {
            tracks = [.. _tracks];
        }

        foreach (var track in tracks.Where(t => t.Enabled))
        {
            track.Deliver(samples);
        }
    }
}

/// <summary>
/// A MediaStreamTrack of getUserMedia (#1506): its id, kind, device (through its <see cref="Source"/>), constraints and
/// enabled flag, the document that holds it, and the media elements that show it (srcObject). Engine thread, except
/// <see cref="Deliver(VideoFrame)"/> and <see cref="Deliver(AudioSamples)"/>, which the source calls on the backend's thread.
/// </summary>
internal sealed class CaptureTrack(string id, ScriptRunner owner, string origin, string idScope, CaptureSource source, JsonObject? constraints)
{
    private readonly Lock _lock = new();
    private readonly List<MediaElement> _elements = [];
    private readonly List<Action<AudioSamples>> _audioListeners = [];

    public string Id { get; } = id;

    public ScriptRunner Owner { get; } = owner;

    public string Origin { get; } = origin;

    /// <summary>What the device ids of the track are hashed with: the engine's salt and the origin (<see cref="MediaConstraints.IdFor"/>).</summary>
    public string IdScope { get; } = idScope;

    public CaptureSource Source { get; private set; } = source;

    public JsonObject? Constraints { get; private set; } = constraints;

    public bool IsVideo => Source.Device.Kind == CaptureDeviceKind.VideoInput;

    /// <summary>Whether the track shares a screen or a window (getDisplayMedia, #1515).</summary>
    public bool IsScreen => Source.Screen is not null;

    public volatile bool Enabled = true;

    public bool Ended { get; private set; }

    /// <summary>The track's state for the realm: id, kind, label, settings, capabilities and constraints.</summary>
    public JsonObject Describe() => Source.Screen switch
    {
        // A screen's video track and its system sound (#1515, #1516).
        { } screen when IsVideo => DescribeScreen(screen),
        not null => DescribeSystemAudio(),
        _ => new JsonObject
        {
            ["id"] = Id,
            ["kind"] = IsVideo ? "video" : "audio",
            ["label"] = Source.Device.Name,
            ["settings"] = MediaConstraints.Settings(Source.Selection, IdScope),
            ["capabilities"] = MediaConstraints.Capabilities(Source.Device, IdScope),
            ["constraints"] = Constraints?.DeepClone() ?? new JsonObject(),
        },
    };

    // A screen's track (#1515): the size of its frames (the limits before the first), displaySurface, cursor and logicalSurface.
    private JsonObject DescribeScreen(ScreenShare screen)
    {
        var settings = screen.Settings;
        var (width, height) = Source.LastSize() ?? (settings.MaxWidth, settings.MaxHeight);
        return new JsonObject
        {
            ["id"] = Id,
            ["kind"] = "video",
            ["label"] = screen.Label,
            ["settings"] = new JsonObject
            {
                ["deviceId"] = MediaConstraints.IdFor(IdScope, Source.Device.Id),
                ["width"] = width,
                ["height"] = height,
                ["frameRate"] = settings.MaxFrameRate,
                ["aspectRatio"] = Math.Round((double)width / Math.Max(1, height), 10),
                ["resizeMode"] = "crop-and-scale",
                ["displaySurface"] = screen.Surface,
                ["cursor"] = screen.Cursor,
                ["logicalSurface"] = true,
            },
            ["capabilities"] = new JsonObject
            {
                ["deviceId"] = MediaConstraints.IdFor(IdScope, Source.Device.Id),
                ["width"] = new JsonObject { ["min"] = 1, ["max"] = settings.MaxWidth },
                ["height"] = new JsonObject { ["min"] = 1, ["max"] = settings.MaxHeight },
                ["frameRate"] = new JsonObject { ["min"] = 1.0, ["max"] = settings.MaxFrameRate },
                ["resizeMode"] = new JsonArray("none", "crop-and-scale"),
                ["displaySurface"] = screen.Surface,
                ["cursor"] = new JsonArray(screen.Cursor),
                ["logicalSurface"] = true,
            },
            ["constraints"] = Constraints?.DeepClone() ?? new JsonObject(),
        };
    }

    // The system's sound of a share (#1516), as Chrome describes a getDisplayMedia audio track: no processing of the sound, and
    // suppressLocalAudioPlayback false, since the system's playback is never muted (the engine's own sound is left out instead).
    private JsonObject DescribeSystemAudio()
    {
        var audio = Source.Selection.Audio!;
        return new JsonObject
        {
            ["id"] = Id,
            ["kind"] = "audio",
            ["label"] = Source.Device.Name,
            ["settings"] = new JsonObject
            {
                ["deviceId"] = MediaConstraints.IdFor(IdScope, Source.Device.Id),
                ["sampleRate"] = audio.SampleRate,
                ["channelCount"] = audio.Channels,
                ["sampleSize"] = 32,
                ["echoCancellation"] = false,
                ["autoGainControl"] = false,
                ["noiseSuppression"] = false,
                ["suppressLocalAudioPlayback"] = false,
            },
            ["capabilities"] = new JsonObject
            {
                ["deviceId"] = MediaConstraints.IdFor(IdScope, Source.Device.Id),
                ["sampleRate"] = new JsonObject { ["min"] = audio.SampleRate, ["max"] = audio.SampleRate },
                ["channelCount"] = new JsonObject { ["min"] = audio.Channels, ["max"] = audio.Channels },
                ["echoCancellation"] = new JsonArray(false),
                ["autoGainControl"] = new JsonArray(false),
                ["noiseSuppression"] = new JsonArray(false),
            },
            ["constraints"] = Constraints?.DeepClone() ?? new JsonObject(),
        };
    }

    /// <summary>The track shows from now on in <paramref name="element"/> (its srcObject holds it); the last frame at once.</summary>
    public void Attach(MediaElement element)
    {
        lock (_lock)
        {
            if (!_elements.Contains(element))
            {
                _elements.Add(element);
            }
        }

        if (IsVideo && Source.LastFrame(Enabled) is { } frame)
        {
            element.PresentCapture(frame);
        }
    }

    public void Detach(MediaElement element)
    {
        lock (_lock)
        {
            _elements.Remove(element);
        }
    }

    public void Deliver(VideoFrame frame)
    {
        foreach (var element in Elements())
        {
            element.PresentCapture(frame);
        }
    }

    public void Deliver(AudioSamples samples)
    {
        foreach (var element in Elements())
        {
            element.PlayCapture(samples);
        }

        Action<AudioSamples>[] listeners;
        lock (_lock)
        {
            listeners = [.. _audioListeners];
        }

        foreach (var listener in listeners)
        {
            listener(samples);
        }
    }

    /// <summary>The track's sound goes to <paramref name="listener"/> too (a Web Audio source of it, #1511), on the backend's thread.</summary>
    public void AddAudioListener(Action<AudioSamples> listener)
    {
        lock (_lock)
        {
            _audioListeners.Add(listener);
        }
    }

    /// <summary>A new source (applyConstraints that changed the device or its settings); the old one stops without this track.</summary>
    public void Replace(CaptureSource source, JsonObject? constraints)
    {
        var old = Source;
        Source = source;
        Constraints = constraints;
        source.Add(this);
        old.Remove(this);
        if (IsVideo && source.LastFrame(Enabled) is { } frame)
        {
            Deliver(frame);
        }
        else if (!IsVideo)
        {
            // Another microphone may have another rate or channels: the elements' sound starts again in its format.
            foreach (var element in Elements())
            {
                element.RestartCaptureSound();
            }
        }
    }

    /// <summary>Applies new constraints that the current source already meets.</summary>
    public void Constrain(JsonObject? constraints) => Constraints = constraints;

    /// <summary>Stops the track (stop(), the host, the document's end, the device gone); the device is freed with its last track.</summary>
    public bool Stop()
    {
        if (Ended)
        {
            return false;
        }

        Ended = true;
        MediaElement[] elements;
        lock (_lock)
        {
            elements = [.. _elements];
            _elements.Clear();
            _audioListeners.Clear();
        }

        Source.Remove(this);
        foreach (var element in elements)
        {
            element.CaptureTrackEnded(this);
        }

        return true;
    }

    private MediaElement[] Elements()
    {
        lock (_lock)
        {
            return [.. _elements];
        }
    }
}

/// <summary>
/// What a getDisplayMedia track shares (#1515): its label, displaySurface ("monitor" or "window"), cursor ("always", "motion" or
/// "never") and the limits the capture backend keeps (size and frame rate from the page's constraints).
/// </summary>
internal sealed record ScreenShare(string Label, string Surface, string Cursor, ScreenCaptureSettings Settings);
