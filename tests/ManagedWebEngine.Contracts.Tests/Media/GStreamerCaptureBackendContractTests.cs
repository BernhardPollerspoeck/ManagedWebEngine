using ManagedWebEngine.Media;
using ManagedWebEngine.Media.GStreamer;

namespace ManagedWebEngine.Contracts.Tests.Media;

/// <summary>
/// The capture contract against the system's GStreamer with the test device (#1505): a test camera (videotestsrc) and a test
/// microphone (audiotestsrc), live, through the backend's own pipelines (videoconvert, videoscale, videorate, audioconvert,
/// audioresample, appsink). Needs GStreamer with its base plugins; tests/run-autotest.sh leaves this class out by name where an
/// element is missing, and ci.yml leaves it out on Windows (no GStreamer there). The unit tests of the device list over a faked
/// monitor run anyway (ManagedWebEngine.Media.GStreamer.Tests).
/// </summary>
public sealed class GStreamerCaptureBackendContractTests : CaptureBackendContract, IDisposable
{
    private readonly List<GStreamerCaptureBackend> _backends = [];

    protected override string CameraId => GStreamerCaptureBackend.TestCameraId;

    protected override string MicrophoneId => GStreamerCaptureBackend.TestMicrophoneId;

    // The backend of Create(true), on a test device monitor the test can unplug a device of.
    protected override (ICaptureBackend Backend, Action<string> Unplug) CreateBackend()
    {
        using (var created = GStreamerCaptureBackend.Create(testDevice: true))
        {
            if (created.UnavailableReason is { } reason)
            {
                throw new InvalidOperationException(reason);
            }
        }

        var monitor = new TestDeviceMonitor();
        var backend = new GStreamerCaptureBackend(monitor, null);
        _backends.Add(backend);
        return (backend, monitor.Unplug);
    }

    [Fact]
    public void The_test_device_option_lists_the_test_camera_and_microphone_of_one_group()
    {
        using var backend = GStreamerCaptureBackend.Create(testDevice: true);

        Assert.Equal([GStreamerCaptureBackend.TestCameraId, GStreamerCaptureBackend.TestMicrophoneId], backend.Devices.Select(device => device.Id));
        Assert.All(backend.Devices, device => Assert.Equal(GStreamerCaptureBackend.TestGroupId, device.GroupId));
    }

    // A renderer of the media process gets the test device only: no real screen, whatever it asks for (#1514).
    [Fact]
    public void The_test_device_opens_no_real_screen()
    {
        var (backend, _) = CreateBackend();
        var settings = new ScreenCaptureSettings(1920, 1080, 30, ShowCursor: true);

        Assert.Throws<ArgumentException>(() => backend.OpenScreen(new X11ScreenSource(null, 0), settings, new Frames()));
        Assert.Throws<ArgumentException>(() => backend.OpenScreen(new PipeWireScreenSource(0, 42), settings, new Frames()));
    }

    public void Dispose()
    {
        foreach (var backend in _backends)
        {
            backend.Dispose();
        }
    }
}
