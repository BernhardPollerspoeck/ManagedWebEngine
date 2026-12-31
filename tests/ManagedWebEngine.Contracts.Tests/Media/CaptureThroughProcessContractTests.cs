using ManagedWebEngine.Ipc;
using ManagedWebEngine.Media;
using ManagedWebEngine.Media.GStreamer;
using ManagedWebEngine.Sandbox.Linux;
using Microsoft.Win32.SafeHandles;

namespace ManagedWebEngine.Contracts.Tests.Media;

/// <summary>
/// The capture contract through the media process's wire (#1505), against a fake capture backend: the media server runs in
/// this test process on its own endpoint, the renderer's proxy (MediaClient) talks to it as a renderer does, so the device
/// list, its change, a camera's frames (shared memory), a microphone's PCM, the stop and the end of an unplugged device cross
/// the same messages as with the media program, and so do the screens (#1514), a PipeWire stream's descriptor over the socket.
/// Needs no GStreamer.
/// </summary>
public sealed class FakeCaptureBackendThroughProcessContractTests : CaptureBackendContract, IDisposable
{
    private readonly string _folder = IpcEngineConnection.CreateSessionDirectory();
    private readonly CancellationTokenSource _stop = new();
    private readonly List<(MediaClient Client, Task Serving)> _served = [];

    protected override string CameraId => FakeCaptureBackend.CameraId;

    protected override string MicrophoneId => FakeCaptureBackend.MicrophoneId;

    protected override (ICaptureBackend Backend, Action<string> Unplug) CreateBackend()
    {
        var fake = new FakeCaptureBackend();
        return (Serve(fake), fake.Unplug);
    }

    [Fact]
    public void Without_a_capture_backend_the_media_process_lists_nothing_and_says_why()
    {
        var client = Serve(null);

        Assert.Empty(client.Devices);
        Assert.Equal(MediaServer.NoCapture, client.UnavailableReason);
        Assert.Throws<IOException>(() => client.OpenVideo(CameraId, new VideoCaptureSettings(320, 240, 30), new Frames()));
    }

    // The proxy raises its events off its read loop: a handler that asks the media process again gets its answer.
    [Fact]
    public async Task A_handler_may_read_the_devices_on_a_change_and_open_another_device_on_an_end()
    {
        var fake = new FakeCaptureBackend();
        var client = Serve(fake);
        var listed = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.DevicesChanged += (_, _) => listed.TrySetResult(client.Devices.Count);
        var reopened = new TaskCompletionSource<ICaptureStream>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var camera = client.OpenVideo(CameraId, new VideoCaptureSettings(320, 240, 30), new Frames());
        camera.Ended += (_, _) => reopened.TrySetResult(client.OpenAudio(MicrophoneId, new AudioCaptureSettings(48000, 2), new Samples()));

        fake.Unplug(CameraId);

        // Generous limits: they only matter when the proxy hangs.
        Assert.Equal(1, await listed.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
        using var microphone = await reopened.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.Equal(MicrophoneId, microphone.DeviceId);
    }

    // The system's devices out of process (#1506): a renderer's connection opens a device only when the host granted its kind
    // to the connection's token, which only the host's first message names, until the host takes it back.
    [Fact]
    public void With_grants_a_connection_opens_only_the_kinds_the_host_granted_to_its_token()
    {
        var grants = new CaptureGrants();
        var unnamed = Serve(new FakeCaptureBackend(), grants);
        var named = Serve(new FakeCaptureBackend(), grants, token: "renderer-1");
        var video = new VideoCaptureSettings(320, 240, 30);

        Assert.Equal(MediaServer.NotGranted, Assert.Throws<IOException>(() => named.OpenVideo(CameraId, video, new Frames())).Message);
        Assert.True(grants.Apply("grant renderer-1 video"));
        Assert.False(grants.Apply("grant renderer-1 screen"));
        using var camera = named.OpenVideo(CameraId, video, new Frames());
        Assert.Equal(CameraId, camera.DeviceId);
        Assert.Equal(MediaServer.NotGranted,
            Assert.Throws<IOException>(() => named.OpenAudio(MicrophoneId, new AudioCaptureSettings(48000, 2), new Samples())).Message);
        // The host takes the grant back (a navigation, its stop): the open camera stays, a new one does not open.
        Assert.True(grants.Apply("revoke renderer-1"));
        Assert.Equal(MediaServer.NotGranted, Assert.Throws<IOException>(() => named.OpenVideo(CameraId, video, new Frames())).Message);
        // A connection without the host's token gets nothing, and still sees the list (the engine picks before it asks).
        Assert.Equal(2, unnamed.Devices.Count);
        Assert.Equal(MediaServer.NotGranted, Assert.Throws<IOException>(() => unnamed.OpenVideo(CameraId, video, new Frames())).Message);
    }

    // getDisplayMedia out of process (#1515): the host grants a chosen X11 monitor over a connection of its own and waits for
    // it; it opens once, as its area of the screen (not the whole screen), for the renderer it was granted to, as the person is
    // asked every time; a screen-only revoke takes unused screens back and leaves the camera's grant.
    [Fact]
    public async Task A_granted_screen_opens_once_as_its_area_and_a_screen_only_revoke_keeps_the_camera()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The host's grant connection is a Unix domain socket on Linux only.");
        var grants = new CaptureGrants();
        var fake = new FakeCaptureBackend();
        var endpoint = IpcTransport.NewEndpoint(_folder, $"media-{_served.Count}.sock");
        var renderer = Serve(fake, grants, token: "renderer-1");
        var other = Serve(fake, grants, token: "renderer-2");
        var settings = new ScreenCaptureSettings(1920, 1080, 30, ShowCursor: true);
        var monitor = new X11ScreenSource(":0", 0) { X = 1920, Y = 0, Width = 1280, Height = 1024 };
        var cancellation = TestContext.Current.CancellationToken;

        Assert.Equal(MediaServer.NotGranted, Assert.Throws<IOException>(() => renderer.OpenScreen(monitor, settings, new Frames())).Message);
        await MediaProcess.GrantScreenAsync(endpoint, "renderer-1", monitor.Id, cancellation);
        Assert.Equal(MediaServer.NotGranted, Assert.Throws<IOException>(() => other.OpenScreen(monitor, settings, new Frames())).Message);
        // The whole screen is another source than the chosen monitor.
        Assert.Equal(MediaServer.NotGranted,
            Assert.Throws<IOException>(() => renderer.OpenScreen(new X11ScreenSource(":0", 0), settings, new Frames())).Message);
        // The grant is used up by the open, whether the backend opens it or not (the fake only notes the X11 screen it got).
        Assert.Throws<ArgumentException>(() => renderer.OpenScreen(monitor, settings, new Frames()));
        Assert.Equal(monitor, fake.X11);
        Assert.Equal(MediaServer.NotGranted, Assert.Throws<IOException>(() => renderer.OpenScreen(monitor, settings, new Frames())).Message);

        Assert.True(grants.Apply("grant renderer-1 video"));
        await MediaProcess.GrantScreenAsync(endpoint, "renderer-1", monitor.Id, cancellation);
        Assert.True(grants.Apply("revoke-screens renderer-1"));
        Assert.Equal(MediaServer.NotGranted, Assert.Throws<IOException>(() => renderer.OpenScreen(monitor, settings, new Frames())).Message);
        using var camera = renderer.OpenVideo(CameraId, new VideoCaptureSettings(320, 240, 30), new Frames());
        Assert.Equal(CameraId, camera.DeviceId);
    }

    // The portal's descriptor reaches the media process (SCM_RIGHTS): there it reads the file the test opened.
    [Fact]
    public async Task A_pipewire_screen_hands_its_descriptor_to_the_media_process()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Descriptors pass over Unix domain sockets on Linux only.");
        var path = Path.Combine(_folder, "pipewire-remote");
        await File.WriteAllTextAsync(path, "the portal's remote", TestContext.Current.CancellationToken);
        var descriptor = DescriptorPassing.OpenForReading(path);
        Assert.True(descriptor >= 0);
        try
        {
            var fake = new FakeCaptureBackend();
            var client = Serve(fake);
            var frames = new Frames();

            using (var screen = client.OpenScreen(new PipeWireScreenSource(descriptor, 42), new ScreenCaptureSettings(1920, 1080, 30, ShowCursor: true), frames))
            {
                Assert.Equal("pipewire:42", screen.DeviceId);
                await frames.AtLeast(1).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            }

            Assert.Equal((42u, "the portal's remote"), fake.PipeWire);
        }
        finally
        {
            DescriptorPassing.Close(descriptor);
        }
    }

    // getDisplayMedia out of process (#1515): the host hands the portal's remote to the media process for one renderer's token;
    // that renderer opens it without a descriptor of its own, once; another renderer cannot.
    [Fact]
    public async Task The_host_hands_a_pipewire_remote_to_one_renderer_which_opens_it_once()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Descriptors pass over Unix domain sockets on Linux only.");
        var path = Path.Combine(_folder, "pipewire-remote-granted");
        await File.WriteAllTextAsync(path, "the chosen screen", TestContext.Current.CancellationToken);
        var descriptor = DescriptorPassing.OpenForReading(path);
        Assert.True(descriptor >= 0);
        var grants = new CaptureGrants();
        var fake = new FakeCaptureBackend();
        var endpoint = IpcTransport.NewEndpoint(_folder, $"media-{_served.Count}.sock");
        var renderer = Serve(fake, grants, token: "renderer-1");
        var other = Serve(fake, grants, token: "renderer-2");
        var settings = new ScreenCaptureSettings(1920, 1080, 30, ShowCursor: true);
        try
        {
            await MediaProcess.GrantScreenRemoteAsync(endpoint, "renderer-1", 7, descriptor, TestContext.Current.CancellationToken);
        }
        finally
        {
            // The host's own descriptor stays the host's.
            DescriptorPassing.Close(descriptor);
        }

        Assert.Equal(MediaServer.NotGranted,
            Assert.Throws<IOException>(() => other.OpenScreen(new PipeWireScreenSource(-1, 7), settings, new Frames())).Message);
        var frames = new Frames();
        using (var screen = renderer.OpenScreen(new PipeWireScreenSource(-1, 7), settings, frames))
        {
            await frames.AtLeast(1).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        }

        Assert.Equal((7u, "the chosen screen"), fake.PipeWire);
        // Once: the next open needs the host's next hand-over.
        Assert.Equal(MediaServer.NotGranted,
            Assert.Throws<IOException>(() => renderer.OpenScreen(new PipeWireScreenSource(-1, 7), settings, new Frames())).Message);
    }

    // getDisplayMedia with the system's sound out of process (#1516): the host grants it to one renderer's token, which opens it
    // once; another renderer cannot, and the test tone needs no grant.
    [Fact]
    public async Task The_host_grants_the_system_sound_to_one_renderer_which_opens_it_once()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The host's grants go over Unix domain sockets on Linux only.");
        var grants = new CaptureGrants();
        var fake = new FakeCaptureBackend();
        var endpoint = IpcTransport.NewEndpoint(_folder, $"media-{_served.Count}.sock");
        var renderer = Serve(fake, grants, token: "renderer-1");
        var other = Serve(fake, grants, token: "renderer-2");
        var settings = new AudioCaptureSettings(48000, 2);
        Assert.Equal(MediaServer.NotGranted,
            Assert.Throws<IOException>(() => renderer.OpenSystemAudio(new OutputSystemAudioSource(), settings, new Samples())).Message);

        await MediaProcess.GrantSystemAudioAsync(endpoint, "renderer-1", TestContext.Current.CancellationToken);

        Assert.Equal(MediaServer.NotGranted,
            Assert.Throws<IOException>(() => other.OpenSystemAudio(new OutputSystemAudioSource(), settings, new Samples())).Message);
        var samples = new Samples();
        using (var sound = renderer.OpenSystemAudio(new OutputSystemAudioSource(), settings, samples))
        {
            Assert.Equal("system-audio", sound.DeviceId);
            await samples.AtLeast(2).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        }

        Assert.Equal(MediaServer.NotGranted,
            Assert.Throws<IOException>(() => renderer.OpenSystemAudio(new OutputSystemAudioSource(), settings, new Samples())).Message);
        using var tone = other.OpenSystemAudio(new TestSystemAudioSource(880), settings, new Samples());
        Assert.Equal("test-system-audio", tone.DeviceId);
    }

    // A media server with only a capture backend, and the renderer's proxy connected to it; with a token the connection starts
    // with the host's Identify, as the process broker writes it.
    private MediaClient Serve(ICaptureBackend? capture, CaptureGrants? grants = null, string? token = null)
    {
        var endpoint = IpcTransport.NewEndpoint(_folder, $"media-{_served.Count}.sock");
        var listening = new TaskCompletionSource();
        var serving = MediaServer.ServeAsync(null, endpoint, () => listening.TrySetResult(), _stop.Token, capture: capture, grants: grants);
        listening.Task.Wait(TimeSpan.FromSeconds(10));
        var client = new MediaClient(() =>
        {
            var stream = IpcTransport.ConnectAsync(endpoint).GetAwaiter().GetResult();
            if (token is not null)
            {
                stream.Write(MediaWire.Message(MediaMessageKind.Identify, 0, w => w.Write(token)));
            }

            return stream;
        }, _folder);
        _served.Add((client, serving));
        return client;
    }

    public void Dispose()
    {
        foreach (var (client, _) in _served)
        {
            client.Dispose();
        }

        _stop.Cancel();
        foreach (var (_, serving) in _served)
        {
            serving.Wait(TimeSpan.FromSeconds(10));
        }

        _stop.Dispose();
        IpcEngineConnection.TryDelete(_folder);
    }

    /// <summary>
    /// A capture backend of a fake camera and microphone. A stream delivers on a task of its own, paced a little so the proxy's
    /// newest-frame-wins rarely drops one, with times of the wanted rate; each device opens once at a time, as a real camera.
    /// </summary>
    private sealed class FakeCaptureBackend : ICaptureBackend
    {
        public const string CameraId = "fake-camera", MicrophoneId = "fake-microphone";

        private readonly Lock _lock = new();
        private readonly List<CaptureDevice> _devices =
        [
            new(CaptureDeviceKind.VideoInput, CameraId, "Fake camera", "fake", [new CaptureFormat(320, 240, 30, 0, 0)]),
            new(CaptureDeviceKind.AudioInput, MicrophoneId, "Fake microphone", "fake", [new CaptureFormat(0, 0, 0, 48000, 2)]),
        ];

        private readonly Dictionary<string, Stream> _open = [];

        public IReadOnlyList<CaptureDevice> Devices
        {
            get
            {
                lock (_lock)
                {
                    return [.. _devices];
                }
            }
        }

        public string? UnavailableReason => null;

        public event EventHandler? DevicesChanged;

        public ICaptureStream OpenVideo(string deviceId, VideoCaptureSettings settings, IVideoFrameSink frames) =>
            Open(deviceId, CaptureDeviceKind.VideoInput, index =>
            {
                var stride = settings.Width * 4;
                frames.Present(new VideoFrame(settings.Width, settings.Height, stride, new byte[stride * settings.Height], index / settings.FrameRate));
                return null;
            });

        public ICaptureStream OpenAudio(string deviceId, AudioCaptureSettings settings, IAudioSampleSink samples) =>
            Open(deviceId, CaptureDeviceKind.AudioInput, index =>
            {
                // 10 ms blocks of a 440 Hz tone.
                var frames = settings.SampleRate / 100;
                var block = new float[frames * settings.Channels];
                for (var i = 0; i < block.Length; i++)
                {
                    block[i] = 0.2f * MathF.Sin(2 * MathF.PI * 440 * (index * frames + i / settings.Channels) / settings.SampleRate);
                }

                samples.Write(new AudioSamples(settings.SampleRate, settings.Channels, block, index * 0.01));
                return null;
            });

        // The system's sound (#1516): 10 ms blocks of a tone of the test source's frequency, 440 Hz for what the system plays.
        public ICaptureStream OpenSystemAudio(SystemAudioSource source, AudioCaptureSettings settings, IAudioSampleSink samples)
        {
            if (settings.SampleRate is <= 0 or > 384_000 || settings.Channels is <= 0 or > 8)
            {
                throw new ArgumentException("Sound settings out of range.", nameof(settings));
            }

            var frequency = source is TestSystemAudioSource test ? (float)test.Frequency : 440f;
            return new Stream(source.Id, index =>
            {
                var frames = settings.SampleRate / 100;
                var block = new float[frames * settings.Channels];
                for (var i = 0; i < block.Length; i++)
                {
                    block[i] = 0.2f * MathF.Sin(2 * MathF.PI * frequency * (index * frames + i / settings.Channels) / settings.SampleRate);
                }

                samples.Write(new AudioSamples(settings.SampleRate, settings.Channels, block, index * 0.01));
                return null;
            }, _ => { });
        }

        /// <summary>The last X11 screen asked for, as it reached this (the media) process.</summary>
        public X11ScreenSource? X11 { get; private set; }

        /// <summary>The node and what the descriptor of the last PipeWire screen read, in this (the media) process.</summary>
        public (uint NodeId, string Content)? PipeWire { get; private set; }

        // The test source as the contract describes it, and a PipeWire screen of 64×64 frames.
        public ICaptureStream OpenScreen(ScreenSource source, ScreenCaptureSettings settings, IVideoFrameSink frames)
        {
            if (settings.MaxWidth is <= 0 or > 4096 || settings.MaxHeight is <= 0 or > 4096 || !(settings.MaxFrameRate is > 0 and <= 240))
            {
                throw new ArgumentException("Screen settings out of range.", nameof(settings));
            }

            if (source is PipeWireScreenSource pipeWire)
            {
                var content = new byte[64];
                using var handle = new SafeFileHandle(pipeWire.Descriptor, ownsHandle: false);
                var length = RandomAccess.Read(handle, content, 0);
                PipeWire = (pipeWire.NodeId, System.Text.Encoding.UTF8.GetString(content, 0, length));
                return new Stream(source.Id, index =>
                {
                    frames.Present(new VideoFrame(64, 64, 256, new byte[256 * 64], index / 30.0));
                    return null;
                }, _ => { });
            }

            if (source is X11ScreenSource x11)
            {
                X11 = x11;
                throw new ArgumentException("No X11 screen here.", nameof(source));
            }

            var test = source as TestScreenSource ?? throw new ArgumentException("No such screen source.", nameof(source));
            var limit = new ScreenFrameLimit(settings.MaxFrameRate);
            return new Stream(source.Id, index =>
            {
                if (test.EndAfterFrames > 0 && index >= test.EndAfterFrames)
                {
                    return "The source ended.";
                }

                var (width, height) = test.ResizeAfterFrames > 0 && index >= test.ResizeAfterFrames
                    ? (test.ResizedWidth, test.ResizedHeight) : (test.Width, test.Height);
                var scale = Math.Min(1, Math.Min((double)settings.MaxWidth / width, (double)settings.MaxHeight / height));
                (width, height) = ((int)Math.Round(width * scale), (int)Math.Round(height * scale));
                var time = index / test.FrameRate;
                if (limit.Pass(time))
                {
                    frames.Present(new VideoFrame(width, height, width * 4, new byte[width * 4 * height], time));
                }

                return null;
            }, _ => { });
        }

        public void Unplug(string deviceId)
        {
            Stream? open;
            lock (_lock)
            {
                _devices.RemoveAll(device => device.Id == deviceId);
                _open.Remove(deviceId, out open);
            }

            open?.End("The device was removed.");
            DevicesChanged?.Invoke(this, EventArgs.Empty);
        }

        private Stream Open(string deviceId, CaptureDeviceKind kind, Func<int, string?> deliver)
        {
            lock (_lock)
            {
                if (!_devices.Any(device => device.Id == deviceId && device.Kind == kind))
                {
                    throw new ArgumentException($"\"{deviceId}\" is no such device.", nameof(deviceId));
                }

                if (_open.ContainsKey(deviceId))
                {
                    throw new IOException($"\"{deviceId}\" is in use.");
                }

                var stream = new Stream(deviceId, deliver, closed =>
                {
                    lock (_lock)
                    {
                        if (_open.GetValueOrDefault(deviceId) == closed)
                        {
                            _open.Remove(deviceId);
                        }
                    }
                });
                _open[deviceId] = stream;
                return stream;
            }
        }

        private sealed class Stream : ICaptureStream
        {
            private readonly CancellationTokenSource _stop = new();
            private readonly Task _delivering;
            private readonly Action<Stream> _closed;
            private EventHandler<CaptureEndedEventArgs>? _ended;
            private CaptureEndedEventArgs? _endedWith;

            // A delivery that returns a message ends the stream by itself with it, as a source that went away.
            public Stream(string deviceId, Func<int, string?> deliver, Action<Stream> closed)
            {
                DeviceId = deviceId;
                _closed = closed;
                _delivering = Task.Run(async () =>
                {
                    for (var index = 0; !_stop.IsCancellationRequested; index++)
                    {
                        if (deliver(index) is { } end)
                        {
                            _ = Task.Run(() => End(end));
                            return;
                        }

                        try
                        {
                            await Task.Delay(10, _stop.Token);
                        }
                        catch (OperationCanceledException)
                        {
                        }
                    }
                });
            }

            public string DeviceId { get; }

            public event EventHandler<CaptureEndedEventArgs>? Ended
            {
                add
                {
                    if (_endedWith is { } already)
                    {
                        value?.Invoke(this, already);
                        return;
                    }

                    _ended += value;
                }
                remove => _ended -= value;
            }

            public void Stop()
            {
                _stop.Cancel();
                _delivering.Wait();
                _closed(this);
            }

            public void Dispose() => Stop();

            public void End(string message)
            {
                Stop();
                _endedWith = new CaptureEndedEventArgs(message);
                _ended?.Invoke(this, _endedWith);
            }
        }
    }
}
