using System.Diagnostics;
using ManagedWebEngine.Media;
using ManagedWebEngine.Media.GStreamer;

/// <summary>
/// The manual check of the capture backend (#1505): <c>--capture-check</c> lists the devices, opens the first camera at
/// 640×480, 30 fps and the first microphone at 48 kHz stereo, and prints every second the frames and blocks that came, the
/// frame rate and sample rate their times give, the devices plugged in or out, and a stream that ended by itself.
/// </summary>
internal static class CaptureCheck
{
    public static int Run(bool fakeDevices, int seconds)
    {
        if (!OperatingSystem.IsLinux())
        {
            Console.Error.WriteLine("The capture backend runs on Linux only.");
            return 1;
        }

        using var backend = GStreamerCaptureBackend.Create(fakeDevices);
        if (backend.UnavailableReason is { } reason)
        {
            Console.Error.WriteLine($"No capture backend: {reason}");
            return 1;
        }

        Print(backend.Devices);
        backend.DevicesChanged += (_, _) =>
        {
            Console.WriteLine("Devices changed:");
            Print(backend.Devices);
        };
        var frames = new Counter();
        var samples = new Counter();
        var camera = backend.Devices.FirstOrDefault(device => device.Kind == CaptureDeviceKind.VideoInput);
        var microphone = backend.Devices.FirstOrDefault(device => device.Kind == CaptureDeviceKind.AudioInput);
        using var video = camera is null ? null : backend.OpenVideo(camera.Id, new VideoCaptureSettings(640, 480, 30), frames);
        using var audio = microphone is null ? null : backend.OpenAudio(microphone.Id, new AudioCaptureSettings(48000, 2), samples);
        foreach (var stream in new[] { video, audio })
        {
            if (stream is not null)
            {
                stream.Ended += (_, e) => Console.WriteLine($"{stream.DeviceId} ended: {e.Message}");
            }
        }

        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(seconds))
        {
            Thread.Sleep(1000);
            Console.WriteLine($"{clock.Elapsed.TotalSeconds:0}s  camera: {frames.Report("fps")}  microphone: {samples.Report("Hz")}");
        }

        return 0;
    }

    /// <summary>
    /// The manual check of screen capture (#1514): opens <paramref name="source"/> with at most 1920×1080, 30 fps and the
    /// pointer, and prints every second the frames that came (their size and the rate their times give) and the processor
    /// time the process used, until the seconds are over or the source ended (the window closed, the portal's session ended).
    /// </summary>
    public static int RunScreen(ScreenSource source, bool fakeDevices, int seconds)
    {
        if (!OperatingSystem.IsLinux())
        {
            Console.Error.WriteLine("The capture backend runs on Linux only.");
            return 1;
        }

        using var backend = GStreamerCaptureBackend.Create(fakeDevices);
        var frames = new Counter();
        ICaptureStream opened;
        try
        {
            opened = backend.OpenScreen(source, new ScreenCaptureSettings(1920, 1080, 30, ShowCursor: true), frames);
        }
        catch (Exception exception) when (exception is ArgumentException or IOException)
        {
            Console.Error.WriteLine($"The screen does not open: {exception.Message}");
            return 1;
        }

        using var screen = opened;
        using var ended = new ManualResetEventSlim();
        screen.Ended += (_, e) =>
        {
            Console.WriteLine($"{screen.DeviceId} ended: {e.Message}");
            ended.Set();
        };

        var clock = Stopwatch.StartNew();
        var process = Process.GetCurrentProcess();
        var busy = process.TotalProcessorTime;
        while (clock.Elapsed < TimeSpan.FromSeconds(seconds) && !ended.Wait(1000))
        {
            process.Refresh();
            var used = process.TotalProcessorTime;
            Console.WriteLine($"{clock.Elapsed.TotalSeconds:0}s  screen: {frames.Report("fps")}  processor: {(used - busy).TotalMilliseconds / 10:0} % of one core");
            busy = used;
        }

        return 0;
    }

    private static void Print(IReadOnlyList<CaptureDevice> devices)
    {
        foreach (var device in devices)
        {
            var formats = string.Join(", ", device.Formats.Take(6).Select(format => device.Kind == CaptureDeviceKind.VideoInput
                ? $"{format.Width}x{format.Height}@{format.FrameRate}" : $"{format.SampleRate} Hz/{format.Channels} ch"));
            Console.WriteLine($"  {device.Kind,-10} {device.Name}  id {device.Id}  group {device.GroupId}  {formats}");
        }
    }

    /// <summary>What came in the last second: the count, the size, and the rate the times give.</summary>
    private sealed class Counter : IVideoFrameSink, IAudioSampleSink
    {
        private readonly Lock _lock = new();
        private int _count;
        private long _units, _lastUnits;
        private double _first = double.NaN, _last;
        private string _shape = "";

        public void Present(VideoFrame frame) => Add(1, frame.Time, $"{frame.Width}x{frame.Height}");

        public void PresentSurface(MediaSurfaceHandle surface)
        {
        }

        public void Write(AudioSamples samples) => Add(samples.Frames, samples.Time, $"{samples.Channels} ch");

        public string Report(string unit)
        {
            lock (_lock)
            {
                // The units before the last block over the time to it.
                var rate = _last > _first ? (_units - _lastUnits) / (_last - _first) : 0;
                var report = $"{_count} in {_shape}, {rate:0.#} {unit}";
                (_count, _units, _first) = (0, 0, double.NaN);
                return report;
            }
        }

        private void Add(int units, double time, string shape)
        {
            lock (_lock)
            {
                _count++;
                _units += units;
                _lastUnits = units;
                _first = double.IsNaN(_first) ? time : _first;
                _last = time;
                _shape = shape;
            }
        }
    }
}
