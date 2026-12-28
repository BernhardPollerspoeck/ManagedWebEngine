using ManagedWebEngine.Media;

namespace ManagedWebEngine.TestDoubles;

/// <summary>
/// A capture backend for getUserMedia tests (#1506): two test cameras (up to 1280×720 at 30 fps, and up to 640×480) and a test
/// microphone (48 kHz stereo). An opened camera presents one frame of its colour at once (green for the first, blue for the
/// second) at the opened size, and another with <see cref="PushFrames"/>; no thread of its own, so tests stay deterministic.
/// It keeps the streams that are open now.
/// </summary>
public sealed class TestCaptureBackend : ICaptureBackend
{
    public const string FirstCamera = "test-camera-1", SecondCamera = "test-camera-2", Microphone = "test-microphone";

    private readonly Lock _lock = new();
    private readonly List<TestCaptureStream> _open = [];

    public IReadOnlyList<CaptureDevice> Devices { get; } =
    [
        new(CaptureDeviceKind.VideoInput, FirstCamera, "Test camera 1", "group-1", [new(1280, 720, 30, 0, 0), new(640, 480, 30, 0, 0)]),
        new(CaptureDeviceKind.VideoInput, SecondCamera, "Test camera 2", "group-2", [new(640, 480, 30, 0, 0)]),
        new(CaptureDeviceKind.AudioInput, Microphone, "Test microphone", "group-1", [new(0, 0, 0, 48_000, 2)]),
    ];

    public string? UnavailableReason => null;

    /// <summary>The value of every sample the test microphone delivers (#1511): 0 is silence, 0.5 a constant level of 0.5.</summary>
    public float MicrophoneLevel { get; set; }

    public event EventHandler? DevicesChanged;

    /// <summary>The ids of the devices open now, with their settings, in the order they were opened.</summary>
    public IReadOnlyList<(string DeviceId, object Settings)> Open
    {
        get
        {
            lock (_lock)
            {
                return [.. _open.Select(s => (s.DeviceId, s.Settings))];
            }
        }
    }

    /// <summary>The BGRA colour of a camera's frames: green for the first, blue for the second.</summary>
    public static (byte B, byte G, byte R) ColorOf(string cameraId) => cameraId == FirstCamera ? ((byte)0, (byte)160, (byte)0) : ((byte)200, (byte)0, (byte)0);

    public ICaptureStream OpenVideo(string deviceId, VideoCaptureSettings settings, IVideoFrameSink frames)
    {
        if (Devices.FirstOrDefault(d => d.Id == deviceId) is not { Kind: CaptureDeviceKind.VideoInput })
        {
            throw new ArgumentException($"No camera {deviceId}.", nameof(deviceId));
        }

        var stream = new TestCaptureStream(this, deviceId, settings, frames, null);
        lock (_lock)
        {
            _open.Add(stream);
        }

        stream.Push();
        return stream;
    }

    public ICaptureStream OpenAudio(string deviceId, AudioCaptureSettings settings, IAudioSampleSink samples)
    {
        if (Devices.FirstOrDefault(d => d.Id == deviceId) is not { Kind: CaptureDeviceKind.AudioInput })
        {
            throw new ArgumentException($"No microphone {deviceId}.", nameof(deviceId));
        }

        var stream = new TestCaptureStream(this, deviceId, settings, null, samples);
        lock (_lock)
        {
            _open.Add(stream);
        }

        return stream;
    }

    /// <summary>No screens: the getUserMedia tests open cameras and microphones only.</summary>
    public ICaptureStream OpenScreen(ScreenSource source, ScreenCaptureSettings settings, IVideoFrameSink frames) =>
        throw new ArgumentException($"No screen {source.Id}.", nameof(source));

    /// <summary>Every open camera presents another frame.</summary>
    public void PushFrames()
    {
        TestCaptureStream[] open;
        lock (_lock)
        {
            open = [.. _open];
        }

        foreach (var stream in open)
        {
            stream.Push();
        }
    }

    /// <summary>Raises <see cref="DevicesChanged"/>, as a plugged in device would.</summary>
    public void RaiseDevicesChanged() => DevicesChanged?.Invoke(this, EventArgs.Empty);

    private sealed class TestCaptureStream(TestCaptureBackend owner, string deviceId, object settings, IVideoFrameSink? frames, IAudioSampleSink? samples)
        : ICaptureStream
    {
        public string DeviceId { get; } = deviceId;

        public object Settings { get; } = settings;

        public event EventHandler<CaptureEndedEventArgs>? Ended
        {
            add { }
            remove { }
        }

        public void Push()
        {
            if (frames is not null && Settings is VideoCaptureSettings video)
            {
                var (b, g, r) = ColorOf(DeviceId);
                var pixels = new byte[video.Width * video.Height * 4];
                for (var i = 0; i < pixels.Length; i += 4)
                {
                    (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (b, g, r, 255);
                }

                frames.Present(new VideoFrame(video.Width, video.Height, video.Width * 4, pixels, 0));
            }
            else if (samples is not null && Settings is AudioCaptureSettings audio)
            {
                var pcm = new float[480 * audio.Channels];
                Array.Fill(pcm, owner.MicrophoneLevel);
                samples.Write(new AudioSamples(audio.SampleRate, audio.Channels, pcm, 0));
            }
        }

        public void Stop()
        {
            lock (owner._lock)
            {
                owner._open.Remove(this);
            }
        }

        public void Dispose() => Stop();
    }
}
