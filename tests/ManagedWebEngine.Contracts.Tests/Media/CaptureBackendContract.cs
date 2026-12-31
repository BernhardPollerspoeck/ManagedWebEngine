using System.Collections.Concurrent;
using ManagedWebEngine.Media;

namespace ManagedWebEngine.Contracts.Tests.Media;

/// <summary>
/// The capture contract (#1505), run against every capture backend with a test camera and a test microphone: the device list,
/// frames of the wanted size and frame rate (±10 %, by their presentation times, so no clock of the test counts), PCM of the
/// wanted rate (by the blocks' times against their sample counts), a stop that frees the device, and an unplugged device that
/// ends its stream with an error instead of a hang.
/// </summary>
public abstract class CaptureBackendContract
{
    private static readonly TimeSpan Generous = TimeSpan.FromSeconds(20);

    /// <summary>A backend with a test camera and a test microphone, and how a test unplugs one of its devices.</summary>
    protected abstract (ICaptureBackend Backend, Action<string> Unplug) CreateBackend();

    protected abstract string CameraId { get; }

    protected abstract string MicrophoneId { get; }

    [Fact]
    public void The_list_names_the_camera_and_the_microphone_with_their_formats()
    {
        var (backend, _) = CreateBackend();

        Assert.Null(backend.UnavailableReason);
        var camera = Assert.Single(backend.Devices, device => device.Id == CameraId);
        var microphone = Assert.Single(backend.Devices, device => device.Id == MicrophoneId);
        Assert.Equal(CaptureDeviceKind.VideoInput, camera.Kind);
        Assert.Equal(CaptureDeviceKind.AudioInput, microphone.Kind);
        Assert.NotEmpty(camera.Name);
        Assert.NotEmpty(microphone.Name);
        Assert.All(camera.Formats, format => Assert.True(format.Width > 0 && format.Height > 0 && format.SampleRate == 0));
        Assert.All(microphone.Formats, format => Assert.True(format.SampleRate > 0 && format.Channels > 0 && format.Width == 0));
        Assert.NotEmpty(camera.Formats);
        Assert.NotEmpty(microphone.Formats);
    }

    [Fact]
    public async Task The_camera_delivers_bgra_frames_of_the_wanted_size_and_frame_rate()
    {
        var (backend, _) = CreateBackend();
        var frames = new Frames();

        using (backend.OpenVideo(CameraId, new VideoCaptureSettings(320, 240, 30), frames))
        {
            await frames.AtLeast(10).WaitAsync(Generous, TestContext.Current.CancellationToken);
        }

        var received = frames.Received.ToArray();
        Assert.All(received, frame => Assert.Equal((320, 240, 320 * 4), (frame.Width, frame.Height, frame.Stride)));
        Assert.All(received, frame => Assert.True(frame.Pixels.Length >= frame.Stride * frame.Height));
        // The median distance of the frames' times: a frame dropped on the way (the newest frame wins) does not count.
        var interval = Median(received.Zip(received.Skip(1), (first, second) => second.Time - first.Time));
        Assert.InRange(1 / interval, 27, 33);
    }

    [Fact]
    public async Task The_microphone_delivers_pcm_of_the_wanted_rate_and_channels()
    {
        var (backend, _) = CreateBackend();
        var samples = new Samples();

        using (backend.OpenAudio(MicrophoneId, new AudioCaptureSettings(48000, 2), samples))
        {
            await samples.AtLeast(5).WaitAsync(Generous, TestContext.Current.CancellationToken);
        }

        var blocks = samples.Received.ToArray();
        Assert.All(blocks, block => Assert.Equal((48000, 2), (block.SampleRate, block.Channels)));
        Assert.All(blocks, block => Assert.True(block.Frames > 0 && block.Samples.Length == block.Frames * 2));
        Assert.All(blocks, block => Assert.All(block.Samples.ToArray(), value => Assert.InRange(value, -1f, 1f)));
        // A block's sample frames over the time to the next block's: the rate the samples come in.
        var rate = Median(blocks.Zip(blocks.Skip(1), (first, second) => first.Frames / (second.Time - first.Time)));
        Assert.InRange(rate, 43200, 52800);
    }

    [Fact]
    public async Task Stop_frees_the_device_and_nothing_more_is_delivered()
    {
        var (backend, _) = CreateBackend();
        var first = new Frames();
        var stream = backend.OpenVideo(CameraId, new VideoCaptureSettings(160, 120, 30), first);
        await first.AtLeast(1).WaitAsync(Generous, TestContext.Current.CancellationToken);

        stream.Stop();
        var afterStop = first.Received.Count;

        // The device opens again (a camera that was not freed would refuse), and its new frames reach the new sink only.
        var second = new Frames();
        using (backend.OpenVideo(CameraId, new VideoCaptureSettings(160, 120, 30), second))
        {
            await second.AtLeast(3).WaitAsync(Generous, TestContext.Current.CancellationToken);
        }

        Assert.Equal(afterStop, first.Received.Count);
        var microphone = backend.OpenAudio(MicrophoneId, new AudioCaptureSettings(48000, 1), new Samples());
        microphone.Stop();
        microphone.Dispose();
    }

    [Fact]
    public async Task An_unplugged_device_ends_its_stream_with_an_error_and_leaves_the_list()
    {
        var (backend, unplug) = CreateBackend();
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        backend.DevicesChanged += (_, _) => changed.TrySetResult();
        var frames = new Frames();
        using var stream = backend.OpenVideo(CameraId, new VideoCaptureSettings(160, 120, 30), frames);
        var ended = new TaskCompletionSource<CaptureEndedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        stream.Ended += (_, e) => ended.TrySetResult(e);
        await frames.AtLeast(1).WaitAsync(Generous, TestContext.Current.CancellationToken);

        unplug(CameraId);

        var reason = await ended.Task.WaitAsync(Generous, TestContext.Current.CancellationToken);
        Assert.Contains("removed", reason.Message, StringComparison.OrdinalIgnoreCase);
        await changed.Task.WaitAsync(Generous, TestContext.Current.CancellationToken);
        Assert.DoesNotContain(backend.Devices, device => device.Id == CameraId);
        Assert.Contains(backend.Devices, device => device.Id == MicrophoneId);
    }

    [Fact]
    public void An_id_that_is_no_device_of_the_kind_is_an_argument_error()
    {
        var (backend, _) = CreateBackend();

        Assert.Throws<ArgumentException>(() => backend.OpenVideo("no-such-camera", new VideoCaptureSettings(320, 240, 30), new Frames()));
        Assert.Throws<ArgumentException>(() => backend.OpenAudio(CameraId, new AudioCaptureSettings(48000, 2), new Samples()));
    }

    [Fact]
    public async Task The_test_screen_source_delivers_frames_of_its_size_and_frame_rate()
    {
        var (backend, _) = CreateBackend();
        var frames = new Frames();

        using (var screen = backend.OpenScreen(new TestScreenSource(640, 480, 30), new ScreenCaptureSettings(1920, 1080, 60, ShowCursor: true), frames))
        {
            Assert.Equal("test-screen", screen.DeviceId);
            await frames.AtLeast(10).WaitAsync(Generous, TestContext.Current.CancellationToken);
        }

        var received = frames.Received.ToArray();
        Assert.All(received, frame => Assert.Equal((640, 480, 640 * 4), (frame.Width, frame.Height, frame.Stride)));
        var interval = Median(received.Zip(received.Skip(1), (first, second) => second.Time - first.Time));
        Assert.InRange(1 / interval, 27, 33);
    }

    // The constraints of getDisplayMedia: scaled down into the largest size with the aspect ratio kept, frames above the rate dropped.
    [Fact]
    public async Task A_screen_is_limited_to_the_largest_size_and_frame_rate()
    {
        var (backend, _) = CreateBackend();
        var frames = new Frames();

        using (backend.OpenScreen(new TestScreenSource(640, 480, 30), new ScreenCaptureSettings(320, 320, 15, ShowCursor: false), frames))
        {
            await frames.AtLeast(8).WaitAsync(Generous, TestContext.Current.CancellationToken);
        }

        var received = frames.Received.ToArray();
        Assert.All(received, frame => Assert.Equal((320, 240), (frame.Width, frame.Height)));
        var interval = Median(received.Zip(received.Skip(1), (first, second) => second.Time - first.Time));
        Assert.InRange(1 / interval, 13.5, 16.5);
    }

    [Fact]
    public async Task A_resized_screen_delivers_the_new_size_and_its_end_ends_the_stream_with_an_event()
    {
        var (backend, _) = CreateBackend();
        var frames = new Frames();
        var source = new TestScreenSource(320, 240, 30) { ResizeAfterFrames = 5, ResizedWidth = 160, ResizedHeight = 100, EndAfterFrames = 20 };
        using var screen = backend.OpenScreen(source, new ScreenCaptureSettings(1920, 1080, 30, ShowCursor: false), frames);
        var ended = new TaskCompletionSource<CaptureEndedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        screen.Ended += (_, e) => ended.TrySetResult(e);

        var reason = await ended.Task.WaitAsync(Generous, TestContext.Current.CancellationToken);

        Assert.NotEmpty(reason.Message);
        var sizes = frames.Received.Select(frame => (frame.Width, frame.Height)).ToArray();
        Assert.Contains((320, 240), sizes);
        Assert.Contains((160, 100), sizes);
        // In order: no frame of the old size after the first of the new one.
        Assert.DoesNotContain((320, 240), sizes.SkipWhile(size => size != (160, 100)));
    }

    [Fact]
    public void Screen_settings_out_of_range_are_an_argument_error()
    {
        var (backend, _) = CreateBackend();

        Assert.Throws<ArgumentException>(() => backend.OpenScreen(new TestScreenSource(320, 240, 30), new ScreenCaptureSettings(0, 1080, 30, false), new Frames()));
        Assert.Throws<ArgumentException>(() => backend.OpenScreen(new TestScreenSource(320, 240, 30), new ScreenCaptureSettings(1920, 1080, 1000, false), new Frames()));
    }

    // The system's sound of a screen share (#1516): the test tone in place of what the system plays, in the wanted format.
    [Fact]
    public async Task The_test_system_sound_delivers_its_tone_in_the_wanted_format_until_it_stops()
    {
        var (backend, _) = CreateBackend();
        var samples = new Samples();

        using (var sound = backend.OpenSystemAudio(new TestSystemAudioSource(880), new AudioCaptureSettings(48000, 2), samples))
        {
            Assert.Equal("test-system-audio", sound.DeviceId);
            await samples.AtLeast(3).WaitAsync(Generous, TestContext.Current.CancellationToken);
            sound.Stop();
        }

        var received = samples.Received.ToArray();
        Assert.All(received, block => Assert.Equal((48000, 2), (block.SampleRate, block.Channels)));
        Assert.Contains(received, block => block.Samples.ToArray().Any(value => Math.Abs(value) > 0.01f));
        Assert.Throws<ArgumentException>(() => backend.OpenSystemAudio(new TestSystemAudioSource(880), new AudioCaptureSettings(0, 2), new Samples()));
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        Assert.NotEmpty(sorted);
        return sorted[sorted.Length / 2];
    }

    /// <summary>The frames a camera delivered, copied, and a wait for a number of them.</summary>
    protected sealed class Frames : IVideoFrameSink
    {
        private readonly List<(int Count, TaskCompletionSource Reached)> _waits = [];

        public ConcurrentQueue<VideoFrame> Received { get; } = new();

        public Task AtLeast(int count)
        {
            lock (_waits)
            {
                if (Received.Count >= count)
                {
                    return Task.CompletedTask;
                }

                var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _waits.Add((count, reached));
                return reached.Task;
            }
        }

        public void Present(VideoFrame frame)
        {
            Received.Enqueue(frame with { Pixels = frame.Pixels.ToArray() });
            lock (_waits)
            {
                foreach (var wait in _waits.Where(wait => Received.Count >= wait.Count))
                {
                    wait.Reached.TrySetResult();
                }
            }
        }

        public void PresentSurface(MediaSurfaceHandle surface) => throw new InvalidOperationException("A camera delivers no surface.");
    }

    /// <summary>The blocks of PCM a microphone delivered, copied, and a wait for a number of them.</summary>
    protected sealed class Samples : IAudioSampleSink
    {
        private readonly List<(int Count, TaskCompletionSource Reached)> _waits = [];

        public ConcurrentQueue<AudioSamples> Received { get; } = new();

        public Task AtLeast(int count)
        {
            lock (_waits)
            {
                if (Received.Count >= count)
                {
                    return Task.CompletedTask;
                }

                var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _waits.Add((count, reached));
                return reached.Task;
            }
        }

        public void Write(AudioSamples samples)
        {
            Received.Enqueue(samples with { Samples = samples.Samples.ToArray() });
            lock (_waits)
            {
                foreach (var wait in _waits.Where(wait => Received.Count >= wait.Count))
                {
                    wait.Reached.TrySetResult();
                }
            }
        }
    }
}
