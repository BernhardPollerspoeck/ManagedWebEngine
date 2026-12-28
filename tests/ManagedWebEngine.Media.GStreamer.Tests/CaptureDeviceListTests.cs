using ManagedWebEngine.Media;
using ManagedWebEngine.Media.GStreamer;

namespace ManagedWebEngine.Media.GStreamer.Tests;

/// <summary>
/// The capture backend's device list and its change event (#1505) over a faked device monitor: no GStreamer, no device. A
/// device plugged in or out changes the list and raises DevicesChanged once; a device the list does not know changes nothing.
/// </summary>
public class CaptureDeviceListTests
{
    private static readonly CaptureDevice Microphone = new(CaptureDeviceKind.AudioInput, "audio:mic", "USB microphone", "usb-1",
        [new CaptureFormat(0, 0, 0, 48000, 2)]);

    private static readonly CaptureDevice Webcam = new(CaptureDeviceKind.VideoInput, "video:cam", "Webcam", "usb-2",
        [new CaptureFormat(640, 480, 30, 0, 0), new CaptureFormat(1280, 720, 30, 0, 0)]);

    private static readonly CaptureDevice WebcamMicrophone = new(CaptureDeviceKind.AudioInput, "audio:cam-mic", "Webcam microphone",
        "usb-2", [new CaptureFormat(0, 0, 0, 16000, 1)]);

    [Fact]
    public void The_list_names_the_monitors_devices_cameras_first()
    {
        using var backend = new GStreamerCaptureBackend(new FakeMonitor(Microphone, Webcam, WebcamMicrophone), null);

        Assert.Equal([Webcam, Microphone, WebcamMicrophone], backend.Devices);
        Assert.Null(backend.UnavailableReason);
        Assert.Equal(backend.Devices[0].GroupId, backend.Devices[2].GroupId);
    }

    [Fact]
    public void Plugging_a_device_in_and_out_changes_the_list_and_raises_the_event()
    {
        var monitor = new FakeMonitor(Microphone);
        using var backend = new GStreamerCaptureBackend(monitor, null);
        var changes = 0;
        backend.DevicesChanged += (_, _) => changes++;

        monitor.PlugIn(Webcam);

        Assert.Equal(1, changes);
        Assert.Equal([Webcam, Microphone], backend.Devices);

        monitor.Unplug(Webcam.Id);

        Assert.Equal(2, changes);
        Assert.Equal([Microphone], backend.Devices);

        // A removal of a device the list does not know (filtered out, or already gone) is no change.
        monitor.Unplug("video:unknown");

        Assert.Equal(2, changes);
    }

    [Fact]
    public void A_device_that_comes_again_with_the_same_id_is_listed_once()
    {
        var monitor = new FakeMonitor(Webcam);
        using var backend = new GStreamerCaptureBackend(monitor, null);

        monitor.PlugIn(Webcam with { Name = "Webcam (renamed)" });

        Assert.Equal("Webcam (renamed)", Assert.Single(backend.Devices).Name);
    }

    [Fact]
    public void Opening_an_id_that_is_no_device_of_the_kind_is_an_argument_error()
    {
        using var backend = new GStreamerCaptureBackend(new FakeMonitor(Microphone, Webcam), null);

        Assert.Throws<ArgumentException>(() => backend.OpenVideo(Microphone.Id, new VideoCaptureSettings(640, 480, 30), new NoFrames()));
        Assert.Throws<ArgumentException>(() => backend.OpenAudio("audio:gone", new AudioCaptureSettings(48000, 2), new NoSamples()));
    }

    // The settings come from a renderer: a huge size, rate or channel count would take down the shared media process.
    [Theory]
    [InlineData(4097, 480, 30.0)]
    [InlineData(640, 100_000, 30.0)]
    [InlineData(640, 480, 241.0)]
    [InlineData(640, 480, double.PositiveInfinity)]
    [InlineData(640, 480, double.NaN)]
    [InlineData(0, 480, 30.0)]
    public void A_camera_does_not_open_beyond_the_limits(int width, int height, double frameRate)
    {
        using var backend = new GStreamerCaptureBackend(new FakeMonitor(Webcam), null);

        Assert.Throws<ArgumentException>(() => backend.OpenVideo(Webcam.Id, new VideoCaptureSettings(width, height, frameRate), new NoFrames()));
    }

    [Theory]
    [InlineData(384_001, 2)]
    [InlineData(48000, 9)]
    [InlineData(48000, 0)]
    public void A_microphone_does_not_open_beyond_the_limits(int sampleRate, int channels)
    {
        using var backend = new GStreamerCaptureBackend(new FakeMonitor(Microphone), null);

        Assert.Throws<ArgumentException>(() => backend.OpenAudio(Microphone.Id, new AudioCaptureSettings(sampleRate, channels), new NoSamples()));
    }

    // A webcam's camera and microphone are interfaces of one USB device: one group.
    [Theory]
    [InlineData("pci-0000:00:14.0-usb-0:1:1.0", "pci-0000:00:14.0-usb-0:1")]
    [InlineData("pci-0000:00:14.0-usb-0:1:1.2", "pci-0000:00:14.0-usb-0:1")]
    [InlineData("pci-0000:00:14.0-usb-0:2.3:1.0", "pci-0000:00:14.0-usb-0:2.3")]
    [InlineData("platform-sound", "platform-sound")]
    public void The_group_is_the_bus_path_without_the_usb_interface(string busPath, string group) =>
        Assert.Equal(group, GstDeviceMonitor.Group(busPath));

    [Fact]
    public void A_backend_without_its_elements_lists_nothing_and_says_why()
    {
        using var backend = new GStreamerCaptureBackend(null, "GStreamer lacks the element videoconvert.");

        Assert.Empty(backend.Devices);
        Assert.Equal("GStreamer lacks the element videoconvert.", backend.UnavailableReason);
    }

    [Theory]
    [InlineData(30.0, 30, 1)]
    [InlineData(29.97, 2997, 100)]
    [InlineData(7.5, 15, 2)]
    public void The_frame_rate_goes_into_the_caps_as_a_fraction(double rate, int numerator, int denominator) =>
        Assert.Equal((numerator, denominator), GStreamerCaptureBackend.Fraction(rate));

    /// <summary>A device monitor whose devices the test plugs in and out, on the test's thread.</summary>
    private sealed class FakeMonitor(params CaptureDevice[] initial) : ICaptureDeviceMonitor
    {
        private Action<MonitoredDevice>? _added;
        private Action<string>? _removed;

        public IReadOnlyList<MonitoredDevice> Start(Action<MonitoredDevice> added, Action<string> removed)
        {
            (_added, _removed) = (added, removed);
            return [.. initial.Select(Monitored)];
        }

        public void PlugIn(CaptureDevice device) => _added!(Monitored(device));

        public void Unplug(string id) => _removed!(id);

        public void Dispose()
        {
        }

        private static MonitoredDevice Monitored(CaptureDevice device) =>
            new(device, () => throw new InvalidOperationException("The faked monitor makes no source elements."));
    }

    private sealed class NoFrames : IVideoFrameSink
    {
        public void Present(VideoFrame frame)
        {
        }

        public void PresentSurface(MediaSurfaceHandle surface)
        {
        }
    }

    private sealed class NoSamples : IAudioSampleSink
    {
        public void Write(AudioSamples samples)
        {
        }
    }
}
