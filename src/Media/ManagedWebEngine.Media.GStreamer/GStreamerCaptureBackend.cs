using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace ManagedWebEngine.Media.GStreamer;

/// <summary>
/// The capture backend on the system's GStreamer (#1505, Linux): the cameras and microphones of GStreamer's device monitor
/// (PipeWire's device provider where it runs, else V4L2 and PulseAudio), each opened through the source element its device
/// creates (pipewiresrc, v4l2src, pulsesrc), then videoconvert, videoscale and videorate to BGRA frames or audioconvert and
/// audioresample to 32-bit float PCM into an appsink. With the test device on, a test camera (videotestsrc) and a test
/// microphone (audiotestsrc) instead of the system's devices. Where an element is missing the backend lists no devices and
/// <see cref="UnavailableReason"/> names it.
/// </summary>
public sealed class GStreamerCaptureBackend : ICaptureBackend, IDisposable
{
    /// <summary>The ids of the test device's camera and microphone, and the group of both.</summary>
    public const string TestCameraId = "test-camera", TestMicrophoneId = "test-microphone", TestGroupId = "test-device";

    /// <summary>
    /// The largest settings a device opens with: the settings come from a renderer, and a huge size or rate would make the
    /// converters allocate buffers that take down the media process every renderer shares.
    /// </summary>
    public const int MaxFrameSize = 4096, MaxSampleRate = 384_000, MaxChannels = 8;

    /// <summary>
    /// How long a PipeWire screen goes without a frame before pipewiresrc sends the last one again (#1514): the longest a
    /// frame the rate limit dropped waits when the screen rests after it.
    /// </summary>
    internal const int KeepaliveMilliseconds = 250;

    /// <summary>The highest frame rate a camera opens with.</summary>
    public const double MaxFrameRate = 240;

    private static readonly Lock InitLock = new();
    private static bool? _initialized;

    private readonly Lock _lock = new();
    private readonly ICaptureDeviceMonitor? _monitor;
    private readonly List<MonitoredDevice> _devices = [];
    private readonly List<GStreamerCaptureStream> _streams = [];

    // Why no screen opens: null when GStreamer and the base elements are there (the screens need no device provider).
    private readonly string? _screensUnavailable;

    internal GStreamerCaptureBackend(ICaptureDeviceMonitor? monitor, string? unavailableReason, bool screens = false)
    {
        UnavailableReason = unavailableReason;
        _monitor = monitor;
        _screensUnavailable = monitor is not null || screens ? null : unavailableReason;
        if (monitor is null)
        {
            return;
        }

        // Under the lock: the monitor's thread runs once Start returns, and its additions and removals wait for the devices
        // of now, so a device removed right after the start does not stay listed.
        lock (_lock)
        {
            var current = monitor.Start(Added, Removed);
            foreach (var device in current)
            {
                _devices.RemoveAll(known => known.Info.Id == device.Info.Id);
                Insert(device);
            }
        }
    }

    /// <summary>
    /// The backend: on the test device when <paramref name="testDevice"/> is set, else on the system's device monitor. Never
    /// null: without GStreamer or an element it needs it lists no devices and says why (<see cref="UnavailableReason"/>).
    /// </summary>
    public static GStreamerCaptureBackend Create(bool testDevice)
    {
        if (!OperatingSystem.IsLinux())
        {
            return new GStreamerCaptureBackend(null, "The GStreamer capture backend runs on Linux only.");
        }

        if (!Initialize())
        {
            return new GStreamerCaptureBackend(null, "GStreamer (libgstreamer-1.0, libgstapp-1.0) is not installed.");
        }

        string[] elements = ["appsink", "capsfilter", "videoconvert", "videoscale", "videorate", "audioconvert", "audioresample",
            .. testDevice ? new[] { "videotestsrc", "audiotestsrc" } : []];
        var missing = elements.Where(element => !HasElement(element)).ToList();
        if (missing.Count > 0)
        {
            return new GStreamerCaptureBackend(null,
                $"GStreamer lacks the element{(missing.Count == 1 ? "" : "s")} {string.Join(", ", missing)} (the base plugins, gstreamer1.0-plugins-base).");
        }

        if (testDevice)
        {
            return new GStreamerCaptureBackend(new TestDeviceMonitor(), null);
        }

        var monitor = GstDeviceMonitor.TryStart();
        return monitor is null
            ? new GStreamerCaptureBackend(null, "GStreamer has no device provider for cameras or microphones (PipeWire's gstreamer1.0-pipewire, or V4L2 and PulseAudio of the good plugins).", screens: true)
            : new GStreamerCaptureBackend(monitor, null);
    }

    public string? UnavailableReason { get; }

    public IReadOnlyList<CaptureDevice> Devices
    {
        get
        {
            lock (_lock)
            {
                return [.. _devices.Select(device => device.Info)];
            }
        }
    }

    public event EventHandler? DevicesChanged;

    public ICaptureStream OpenVideo(string deviceId, VideoCaptureSettings settings, IVideoFrameSink frames)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.Width is <= 0 or > MaxFrameSize || settings.Height is <= 0 or > MaxFrameSize || !(settings.FrameRate is > 0 and <= MaxFrameRate))
        {
            throw new ArgumentException(
                $"A camera opens with a size of 1 to {MaxFrameSize} pixels each way and a frame rate above 0 and at most {MaxFrameRate}.", nameof(settings));
        }

        var (numerator, denominator) = Fraction(settings.FrameRate);
        var tail = "videorate ! videoconvert ! videoscale ! video/x-raw,format=BGRA,pixel-aspect-ratio=1/1,"
            + $"width={settings.Width},height={settings.Height},framerate={numerator}/{denominator} ! appsink name=sink sync=false max-buffers=2 drop=true";
        return Open(deviceId, CaptureDeviceKind.VideoInput, tail, sample => GStreamerCaptureStream.PresentFrame(sample, frames));
    }

    public ICaptureStream OpenAudio(string deviceId, AudioCaptureSettings settings, IAudioSampleSink samples)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.SampleRate is <= 0 or > MaxSampleRate || settings.Channels is <= 0 or > MaxChannels)
        {
            throw new ArgumentException(
                $"A microphone opens with a sample rate of 1 to {MaxSampleRate} and 1 to {MaxChannels} channels.", nameof(settings));
        }

        var tail = "audioconvert ! audioresample ! audio/x-raw,format=F32LE,layout=interleaved,"
            + $"rate={settings.SampleRate},channels={settings.Channels} ! appsink name=sink sync=false";
        return Open(deviceId, CaptureDeviceKind.AudioInput, tail, sample => GStreamerCaptureStream.WriteSamples(sample, settings, samples));
    }

    /// <summary>
    /// A screen (#1514): with the test device on only the test source (videotestsrc), else only a real one, a PipeWire stream
    /// of the portal (pipewiresrc) or an X11 screen or window (ximagesrc); its frames limited to the frame rate right at the
    /// source by their times (a probe on its pad, so a dropped frame is never converted), then videoconvert and videoscale to
    /// BGRA within the largest size.
    /// </summary>
    public ICaptureStream OpenScreen(ScreenSource source, ScreenCaptureSettings settings, IVideoFrameSink frames)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(frames);
        if (!FitsFrame(settings.MaxWidth, settings.MaxHeight, settings.MaxFrameRate))
        {
            throw new ArgumentException(
                $"A screen opens with a largest size of 1 to {MaxFrameSize} pixels each way and a frame rate above 0 and at most {MaxFrameRate}.", nameof(settings));
        }

        if (source is TestScreenSource test
            && (!FitsFrame(test.Width, test.Height, test.FrameRate) || test.ResizeAfterFrames > 0 && !FitsFrame(test.ResizedWidth, test.ResizedHeight, test.FrameRate)))
        {
            throw new ArgumentException("The test screen source's sizes and frame rate are out of range.", nameof(source));
        }

        if (_screensUnavailable is { } reason)
        {
            throw new IOException(reason);
        }

        var testDevice = _monitor is TestDeviceMonitor;
        if ((source is TestScreenSource) != testDevice)
        {
            throw new ArgumentException(testDevice
                ? "With the test device on only the test screen source opens."
                : "The test screen source opens only with the test device on.", nameof(source));
        }

        // Only numbers go into the description; the display's name is set as a property, so nothing of a source is parsed.
        var rate = (int)Math.Ceiling(settings.MaxFrameRate);
        var (description, element) = source switch
        {
            // keepalive-time: the last frame again after a quarter second without one, so a frame the limit dropped right
            // before the screen rested still comes (ScreenFrameLimit lets such a repeat pass).
            PipeWireScreenSource pipeWire => ($"pipewiresrc name=source fd={pipeWire.Descriptor} path={pipeWire.NodeId} always-copy=true keepalive-time={KeepaliveMilliseconds}", "pipewiresrc"),
            // An area (one monitor of the screen, #1515): ximagesrc's start and end coordinates, inclusive.
            X11ScreenSource x11 => ($"ximagesrc name=source xid={x11.WindowId}{(x11.Width > 0 && x11.Height > 0
                ? $" startx={x11.X} starty={x11.Y} endx={x11.X + x11.Width - 1} endy={x11.Y + x11.Height - 1}" : "")} show-pointer={(settings.ShowCursor ? "true" : "false")} ! video/x-raw,framerate={rate}/1", "ximagesrc"),
            TestScreenSource testSource => (TestSourceDescription(testSource), "videotestsrc"),
            _ => throw new ArgumentException($"{source.GetType().Name} is no screen source of this backend.", nameof(source)),
        };
        if (!HasElement(element))
        {
            throw new IOException(element == "pipewiresrc"
                ? "GStreamer lacks the element pipewiresrc (gstreamer1.0-pipewire)."
                : $"GStreamer lacks the element {element} (gstreamer1.0-plugins-good for ximagesrc, gstreamer1.0-plugins-base for videotestsrc).");
        }

        var bin = Native.gst_parse_bin_from_description(description, 1, out var error);
        if (bin == 0)
        {
            throw new IOException($"GStreamer could not build the screen source: {Native.TakeError(error).Message}");
        }

        Native.TakeError(error);
        if (source is X11ScreenSource { Display: { } display })
        {
            var x11 = Native.gst_bin_get_by_name(bin, "source");
            Native.gst_util_set_object_arg(x11, "display-name", display);
            Native.gst_object_unref(x11);
        }

        try
        {
            GStreamerCaptureStream.LimitFrameRate(bin, settings.MaxFrameRate);
        }
        catch (IOException)
        {
            Native.gst_object_unref(bin);
            throw;
        }

        // The test source's size filter: the bin keeps it as long as the stream's thread delivers, which resizes it.
        nint size = 0;
        if (source is TestScreenSource { ResizeAfterFrames: > 0 })
        {
            size = Native.gst_bin_get_by_name(bin, "size");
            Native.gst_object_unref(size);
        }

        var pulled = 0;
        var tail = "videoconvert ! videoscale ! video/x-raw,format=BGRA,pixel-aspect-ratio=1/1,"
            + $"width=[1,{settings.MaxWidth}],height=[1,{settings.MaxHeight}] ! appsink name=sink sync=false max-buffers=2 drop=true";
        var stream = NewStream(source.Id, sample =>
        {
            if (source is TestScreenSource resized && ++pulled == resized.ResizeAfterFrames)
            {
                Native.gst_util_set_object_arg(size, "caps", TestCaps(resized.ResizedWidth, resized.ResizedHeight, resized.FrameRate));
            }

            GStreamerCaptureStream.PresentFrame(sample, frames);
        });
        lock (_lock)
        {
            _streams.Add(stream);
        }

        stream.Start(bin, tail);
        return stream;
    }

    /// <summary>
    /// The system's sound for a screen share (#1516): with the test device on only the test source (audiotestsrc, the tone in
    /// place of the system's sound), else only what the system plays, under PipeWire: a pipewiresrc stream that connects to
    /// nothing by itself, to whose input ports <see cref="PipeWireAudioRouter"/> links the output ports of every other
    /// program's playback stream, never those of this process (the engine's media elements, Web Audio and PCM outputs play
    /// here). Without PipeWire handling the sound (<see cref="PipeWireSystemAudio.IsAvailable"/>) the engine's own sound cannot
    /// be left out (a monitor of the output device mixes it in), so it does not open.
    /// </summary>
    public ICaptureStream OpenSystemAudio(SystemAudioSource source, AudioCaptureSettings settings, IAudioSampleSink samples)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(samples);
        if (settings.SampleRate is <= 0 or > MaxSampleRate || settings.Channels is <= 0 or > MaxChannels)
        {
            throw new ArgumentException(
                $"The system sound opens with a sample rate of 1 to {MaxSampleRate} and 1 to {MaxChannels} channels.", nameof(settings));
        }

        if (source is TestSystemAudioSource { Frequency: not (> 0 and <= 20_000) })
        {
            throw new ArgumentException("The test system sound's frequency is out of range.", nameof(source));
        }

        if (_screensUnavailable is { } reason)
        {
            throw new IOException(reason);
        }

        var testDevice = _monitor is TestDeviceMonitor;
        if ((source is TestSystemAudioSource) != testDevice)
        {
            throw new ArgumentException(testDevice
                ? "With the test device on only the test system sound opens."
                : "The test system sound opens only with the test device on.", nameof(source));
        }

        PipeWireAudioRouter? router = null;
        string description;
        switch (source)
        {
            case TestSystemAudioSource test:
                description = FormattableString.Invariant($"audiotestsrc is-live=true wave=sine freq={test.Frequency} volume=0.2");
                break;
            case OutputSystemAudioSource:
                if (!PipeWireSystemAudio.IsAvailable())
                {
                    throw new IOException("The system sound without the engine's own needs PipeWire handling the sound, with pw-dump and pw-link.");
                }

                if (!HasElement("pipewiresrc"))
                {
                    throw new IOException("GStreamer lacks the element pipewiresrc (gstreamer1.0-pipewire).");
                }

                // Only a generated name goes into the description; the node is found by it to link the other programs to.
                var node = $"managedwebengine-system-audio-{Environment.ProcessId}-{Guid.NewGuid():N}";
                description = $"pipewiresrc name=source autoconnect=false always-copy=true stream-properties=\"props,node.name={node},"
                    + "media.class=Stream/Input/Audio,node.dont-reconnect=true\"";
                router = new PipeWireAudioRouter(node, Environment.ProcessId);
                break;
            default:
                throw new ArgumentException($"{source.GetType().Name} is no system sound source of this backend.", nameof(source));
        }

        var bin = Native.gst_parse_bin_from_description(description, 1, out var error);
        if (bin == 0)
        {
            router?.Dispose();
            throw new IOException($"GStreamer could not build the system sound source: {Native.TakeError(error).Message}");
        }

        Native.TakeError(error);
        var tail = "audioconvert ! audioresample ! audio/x-raw,format=F32LE,layout=interleaved,"
            + $"rate={settings.SampleRate},channels={settings.Channels} ! appsink name=sink sync=false";
        var stream = new GStreamerCaptureStream(source.Id, sample => GStreamerCaptureStream.WriteSamples(sample, settings, samples), closed =>
        {
            router?.Dispose();
            lock (_lock)
            {
                _streams.Remove(closed);
            }
        });
        lock (_lock)
        {
            _streams.Add(stream);
        }

        stream.Start(bin, tail);
        router?.Start();
        return stream;
    }

    private static bool FitsFrame(int width, int height, double frameRate) =>
        width is > 0 and <= MaxFrameSize && height is > 0 and <= MaxFrameSize && frameRate is > 0 and <= MaxFrameRate;

    private static string TestSourceDescription(TestScreenSource test) =>
        $"videotestsrc is-live=true pattern=ball{(test.EndAfterFrames > 0 ? $" num-buffers={test.EndAfterFrames}" : "")} ! capsfilter name=size caps=\"{TestCaps(test.Width, test.Height, test.FrameRate)}\"";

    private static string TestCaps(int width, int height, double frameRate)
    {
        var (numerator, denominator) = Fraction(frameRate);
        return $"video/x-raw,width={width},height={height},framerate={numerator}/{denominator}";
    }

    public void Dispose()
    {
        _monitor?.Dispose();
        GStreamerCaptureStream[] open;
        lock (_lock)
        {
            open = [.. _streams];
        }

        foreach (var stream in open)
        {
            stream.Stop();
        }
    }

    private GStreamerCaptureStream Open(string deviceId, CaptureDeviceKind kind, string tail, GStreamerCaptureStream.Deliver deliver)
    {
        var stream = NewStream(deviceId, deliver);
        nint source;
        // Under the lock: the monitor frees a removed device only after Removed, which waits here, so the source is never made
        // from a freed device; and a stream registered here gets the Fail of a removal that comes after.
        lock (_lock)
        {
            var device = _devices.FirstOrDefault(candidate => candidate.Info.Id == deviceId && candidate.Info.Kind == kind)
                ?? throw new ArgumentException($"\"{deviceId}\" is no {(kind == CaptureDeviceKind.VideoInput ? "camera" : "microphone")} of this backend.", nameof(deviceId));
            source = device.CreateSource();
            _streams.Add(stream);
        }

        stream.Start(source, tail);
        return stream;
    }

    // A stream that leaves the open streams when it closed; the caller adds it.
    private GStreamerCaptureStream NewStream(string id, GStreamerCaptureStream.Deliver deliver) =>
        new(id, deliver, closed =>
        {
            lock (_lock)
            {
                _streams.Remove(closed);
            }
        });

    // The device monitor's thread: a device came.
    private void Added(MonitoredDevice device)
    {
        lock (_lock)
        {
            _devices.RemoveAll(known => known.Info.Id == device.Info.Id);
            Insert(device);
        }

        DevicesChanged?.Invoke(this, EventArgs.Empty);
    }

    // A device went: its open streams end with an error instead of waiting for frames that never come.
    private void Removed(string deviceId)
    {
        GStreamerCaptureStream[] orphans;
        lock (_lock)
        {
            if (_devices.RemoveAll(known => known.Info.Id == deviceId) == 0)
            {
                return;
            }

            orphans = [.. _streams.Where(stream => stream.DeviceId == deviceId)];
        }

        foreach (var stream in orphans)
        {
            stream.Fail("The device was removed.");
        }

        DevicesChanged?.Invoke(this, EventArgs.Empty);
    }

    // Under the lock: cameras first, each kind in the order the monitor named them.
    private void Insert(MonitoredDevice device)
    {
        var index = device.Info.Kind == CaptureDeviceKind.VideoInput
            ? _devices.FindLastIndex(known => known.Info.Kind == CaptureDeviceKind.VideoInput) + 1
            : _devices.Count;
        _devices.Insert(index, device);
    }

    /// <summary>The frame rate as a fraction for the caps: whole rates over 1, others in thousandths.</summary>
    internal static (int Numerator, int Denominator) Fraction(double rate)
    {
        if (Math.Abs(rate - Math.Round(rate)) < 1e-9)
        {
            return ((int)Math.Round(rate), 1);
        }

        var numerator = (int)Math.Round(rate * 1000);
        var divisor = Gcd(numerator, 1000);
        return (numerator / divisor, 1000 / divisor);

        static int Gcd(int a, int b) => b == 0 ? a : Gcd(b, a % b);
    }

    private static bool Initialize()
    {
        lock (InitLock)
        {
            if (_initialized is null)
            {
                _initialized = false;
                if (Native.TryLoad())
                {
                    _initialized = Native.gst_init_check(0, 0, out var error) != 0;
                    Native.TakeError(error);
                }
            }

            return _initialized.Value;
        }
    }

    private static bool HasElement(string factory)
    {
        var found = Native.gst_element_factory_find(factory);
        if (found == 0)
        {
            return false;
        }

        Native.gst_object_unref(found);
        return true;
    }
}

/// <summary>
/// The test device (#1505): a camera with a test picture (videotestsrc) and a microphone with a test tone (audiotestsrc). Only
/// a test unplugs them (<see cref="Unplug"/>).
/// </summary>
internal sealed class TestDeviceMonitor : ICaptureDeviceMonitor
{
    private Action<string>? _removed;

    /// <summary>Reports the device <paramref name="id"/> gone, as the device monitor does for an unplugged one.</summary>
    public void Unplug(string id) => _removed?.Invoke(id);

    public IReadOnlyList<MonitoredDevice> Start(Action<MonitoredDevice> added, Action<string> removed)
    {
        _removed = removed;
        return
        [
            new(new CaptureDevice(CaptureDeviceKind.VideoInput, GStreamerCaptureBackend.TestCameraId, "Test camera", GStreamerCaptureBackend.TestGroupId,
                [new(320, 240, 30, 0, 0), new(640, 480, 30, 0, 0), new(1280, 720, 30, 0, 0)]),
                () => Source("videotestsrc", ("is-live", "true"), ("pattern", "smpte"))),
            new(new CaptureDevice(CaptureDeviceKind.AudioInput, GStreamerCaptureBackend.TestMicrophoneId, "Test microphone", GStreamerCaptureBackend.TestGroupId,
                [new(0, 0, 0, 48000, 1), new(0, 0, 0, 48000, 2), new(0, 0, 0, 44100, 2)]),
                () => Source("audiotestsrc", ("is-live", "true"), ("wave", "sine"), ("freq", "440"), ("volume", "0.2"))),
        ];
    }

    public void Dispose()
    {
    }

    private static nint Source(string factory, params (string Name, string Value)[] properties)
    {
        var element = Native.gst_element_factory_make(factory, null);
        if (element == 0)
        {
            throw new IOException($"GStreamer could not make {factory}.");
        }

        foreach (var (name, value) in properties)
        {
            Native.gst_util_set_object_arg(element, name, value);
        }

        return element;
    }
}

/// <summary>
/// Where the capture backend's devices come from (#1505): GStreamer's device monitor, the test device, or a test's fake. Its
/// callbacks come on any thread.
/// </summary>
internal interface ICaptureDeviceMonitor : IDisposable
{
    /// <summary>Starts watching; returns the devices now, and reports every device that comes or goes later.</summary>
    IReadOnlyList<MonitoredDevice> Start(Action<MonitoredDevice> added, Action<string> removed);
}

/// <summary>A device of the monitor and how its source element is made (a new floating GstElement per call).</summary>
internal sealed record MonitoredDevice(CaptureDevice Info, Func<nint> CreateSource);

/// <summary>GStreamer's device monitor on video and audio sources, watched on a thread of its own.</summary>
internal sealed partial class GstDeviceMonitor : ICaptureDeviceMonitor
{
    private const ulong PollNanoseconds = 100_000_000;

    private readonly nint _monitor;
    private readonly nint _bus;
    private readonly Lock _lock = new();
    // The devices by their pointer (one ref each), so a removal names the same id as the addition.
    private readonly Dictionary<nint, string> _ids = [];
    private Thread? _thread;
    private volatile bool _disposed;

    private GstDeviceMonitor(nint monitor)
    {
        _monitor = monitor;
        _bus = Native.gst_device_monitor_get_bus(monitor);
    }

    /// <summary>The monitor, started; null when no device provider runs.</summary>
    public static GstDeviceMonitor? TryStart()
    {
        var monitor = Native.gst_device_monitor_new();
        Native.gst_device_monitor_add_filter(monitor, "Video/Source", 0);
        Native.gst_device_monitor_add_filter(monitor, "Audio/Source", 0);
        if (Native.gst_device_monitor_start(monitor) == 0)
        {
            Native.gst_object_unref(monitor);
            return null;
        }

        return new GstDeviceMonitor(monitor);
    }

    public IReadOnlyList<MonitoredDevice> Start(Action<MonitoredDevice> added, Action<string> removed)
    {
        List<MonitoredDevice> current = [];
        var list = Native.gst_device_monitor_get_devices(_monitor);
        for (var node = list; node != 0; node = Marshal.ReadIntPtr(node, nint.Size))
        {
            var device = Marshal.ReadIntPtr(node, 0);
            if (Describe(device) is { } described)
            {
                current.Add(described);
            }
            else
            {
                Native.gst_object_unref(device);
            }
        }

        Native.g_list_free(list);
        _thread = new Thread(() => Watch(added, removed)) { IsBackground = true, Name = "GStreamer device monitor" };
        _thread.Start();
        return current;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _thread?.Join();
        Native.gst_device_monitor_stop(_monitor);
        lock (_lock)
        {
            foreach (var device in _ids.Keys)
            {
                Native.gst_object_unref(device);
            }

            _ids.Clear();
        }

        Native.gst_object_unref(_bus);
        Native.gst_object_unref(_monitor);
    }

    private void Watch(Action<MonitoredDevice> added, Action<string> removed)
    {
        while (!_disposed)
        {
            var message = Native.gst_bus_timed_pop_filtered(_bus, PollNanoseconds, Native.MessageDeviceAdded | Native.MessageDeviceRemoved);
            if (message == 0)
            {
                continue;
            }

            var type = Marshal.ReadInt32(message, Native.MessageTypeOffset);
            if (type == Native.MessageDeviceAdded)
            {
                Native.gst_message_parse_device_added(message, out var device);
                if (Describe(device) is { } described)
                {
                    added(described);
                }
                else
                {
                    Native.gst_object_unref(device);
                }
            }
            else if (type == Native.MessageDeviceRemoved)
            {
                Native.gst_message_parse_device_removed(message, out var device);
                string? id;
                lock (_lock)
                {
                    _ids.Remove(device, out id);
                }

                // The backend forgets the device first (it makes sources only under its lock), then the removal's ref and the
                // one kept since the addition go.
                if (id is not null)
                {
                    removed(id);
                    Native.gst_object_unref(device);
                }

                Native.gst_object_unref(device);
            }

            Native.gst_mini_object_unref(message);
        }
    }

    // A camera or microphone (not an audio monitor of an output), keeping the ref of the device; null for others.
    private MonitoredDevice? Describe(nint device)
    {
        lock (_lock)
        {
            // Listed already (a provider reports a device of the start in get_devices and as DEVICE_ADDED): one ref is kept.
            if (_ids.ContainsKey(device))
            {
                return null;
            }
        }

        var deviceClass = Native.TakeString(Native.gst_device_get_device_class(device)) ?? "";
        CaptureDeviceKind? kind = deviceClass.Contains("Video/Source", StringComparison.Ordinal) ? CaptureDeviceKind.VideoInput
            : deviceClass.Contains("Audio/Source", StringComparison.Ordinal) ? CaptureDeviceKind.AudioInput : null;
        if (kind is null)
        {
            return null;
        }

        var name = Native.TakeString(Native.gst_device_get_display_name(device)) ?? "";
        var properties = Native.gst_device_get_properties(device);
        string? Property(params string[] names)
        {
            foreach (var property in names)
            {
                if (properties != 0 && Native.gst_structure_get_string(properties, property) is var value and not 0)
                {
                    return Marshal.PtrToStringUTF8(value);
                }
            }

            return null;
        }

        var monitorOfOutput = Property("device.class") == "monitor" || Property("media.class") == "Audio/Sink";
        var key = Property("object.serial", "node.name", "api.v4l2.path", "device.path", "device.name") ?? name;
        var group = Group(Property("device.bus-path", "device.bus_path")) ?? Property("device.serial", "device.id");
        if (properties != 0)
        {
            Native.gst_structure_free(properties);
        }

        if (monitorOfOutput)
        {
            return null;
        }

        var id = (kind == CaptureDeviceKind.VideoInput ? "video:" : "audio:") + key;
        lock (_lock)
        {
            _ids[device] = id;
        }

        var info = new CaptureDevice(kind.Value, id, name, group ?? id, Formats(device, kind.Value));
        return new MonitoredDevice(info, () => Native.gst_device_create_element(device, null) is var element and not 0
            ? element : throw new IOException($"GStreamer could not make the source of \"{name}\"."));
    }

    /// <summary>
    /// The group of a device by its bus path: the path of the physical device, without the USB interface (a webcam's camera
    /// and microphone are interfaces 1.0 and 1.2 of one USB device, <c>pci-0000:00:14.0-usb-0:1:1.0</c>).
    /// </summary>
    internal static string? Group(string? busPath) => busPath is null ? null : UsbInterface().Replace(busPath, "");

    [GeneratedRegex(@"(?<=-usb-[0-9]+:[0-9.]+):[0-9]+\.[0-9]+$")]
    private static partial Regex UsbInterface();

    // A format per structure of the device's caps; a field that is a range or a list is fixated to its largest value (the
    // largest size and the highest frame rate) or, for audio, to the value nearest to 48 kHz and stereo.
    private static IReadOnlyList<CaptureFormat> Formats(nint device, CaptureDeviceKind kind)
    {
        var caps = Native.gst_device_get_caps(device);
        if (caps == 0)
        {
            return [];
        }

        HashSet<CaptureFormat> formats = [];
        for (var i = 0u; i < Native.gst_caps_get_size(caps); i++)
        {
            var structure = Native.gst_structure_copy(Native.gst_caps_get_structure(caps, i));
            if (kind == CaptureDeviceKind.VideoInput)
            {
                Native.gst_structure_fixate_field_nearest_int(structure, "width", int.MaxValue);
                Native.gst_structure_fixate_field_nearest_int(structure, "height", int.MaxValue);
                Native.gst_structure_fixate_field_nearest_fraction(structure, "framerate", 1000, 1);
                if (Native.gst_structure_get_int(structure, "width", out var width) != 0 && Native.gst_structure_get_int(structure, "height", out var height) != 0)
                {
                    var rate = Native.gst_structure_get_fraction(structure, "framerate", out var numerator, out var denominator) != 0 && denominator != 0
                        ? Math.Round((double)numerator / denominator, 3) : 0;
                    formats.Add(new CaptureFormat(width, height, rate, 0, 0));
                }
            }
            else
            {
                Native.gst_structure_fixate_field_nearest_int(structure, "rate", 48000);
                Native.gst_structure_fixate_field_nearest_int(structure, "channels", 2);
                if (Native.gst_structure_get_int(structure, "rate", out var sampleRate) != 0)
                {
                    var channels = Native.gst_structure_get_int(structure, "channels", out var count) != 0 ? count : 0;
                    formats.Add(new CaptureFormat(0, 0, 0, sampleRate, channels));
                }
            }

            Native.gst_structure_free(structure);
        }

        Native.gst_mini_object_unref(caps);
        return [.. formats];
    }
}
