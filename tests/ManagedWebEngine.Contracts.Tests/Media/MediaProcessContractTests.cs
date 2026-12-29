using System.Runtime.Versioning;
using ManagedWebEngine.Ipc;
using ManagedWebEngine.Media;
using ManagedWebEngine.Media.GStreamer;
using ManagedWebEngine.TestDoubles;

namespace ManagedWebEngine.Contracts.Tests.Media;

/// <summary>
/// The media contract through the media process's wire (#1486), against the test backend: the media server runs in this test
/// process on its own endpoint, the renderer's proxies (MediaClient) talk to it as a renderer does, so every byte read, event,
/// frame (shared memory) and segment call crosses the same messages as with the media program. Each backend serves one test.
/// </summary>
public sealed class TestMediaBackendThroughProcessContractTests : MediaBackendContract, IDisposable
{
    // A session folder as the engine makes it: on Windows the media server takes frame segments only from such a folder.
    private readonly string _folder = IpcEngineConnection.CreateSessionDirectory();
    private readonly CancellationTokenSource _stop = new();
    private readonly List<(TestMediaBackend Inner, MediaClient Client, Task Serving)> _backends = [];

    public void Dispose()
    {
        foreach (var (_, client, _) in _backends)
        {
            client.Dispose();
        }

        _stop.Cancel();
        foreach (var (_, _, serving) in _backends)
        {
            serving.Wait(TimeSpan.FromSeconds(10));
        }

        _stop.Dispose();
        IpcEngineConnection.TryDelete(_folder);
    }

    protected override IMediaBackend CreateBackend() => Serve(new TestMediaBackend());

    protected override (byte[] Bytes, string MimeType, MediaSize Size, double Duration) Resource() =>
        (TestMediaBackend.CreateResource(64, 36, 2), TestMediaBackend.VideoType, new MediaSize(64, 36), 2);

    protected override (string MimeType, byte[] Init, byte[] First, byte[] Second, MediaSize Size, double Duration) Segments() =>
        (TestMediaBackend.VideoType, TestMediaBackend.InitSegment(64, 36), TestMediaBackend.MediaSegment(0, 1),
            TestMediaBackend.MediaSegment(1, 2), new MediaSize(64, 36), 2);

    protected override (IMediaBackend Backend, byte[] Bytes, string MimeType) LackingPlugin() =>
        (Serve(new TestMediaBackend { MissingPlugin = new MediaMissingPlugin("Test codec decoder", "https://example.test/install") }),
            TestMediaBackend.CreateResource(64, 36, 2), TestMediaBackend.VideoType);

    // The test backend's player behind the proxy moves on; first every call sent before has reached it (a round trip on the
    // same connection), afterwards the proxy waits until the media process's reports of the new position arrived.
    protected override async Task AdvanceAsync(IMediaPlayer player, double seconds)
    {
        // Every test asks for one backend (the missing-plugin test for a second one, which never advances).
        var (inner, client, _) = _backends[^1];
        client.CanPlayType(TestMediaBackend.VideoType);
        IMediaPlayer served = inner.SegmentPlayers.Count > 0 ? inner.SegmentPlayers[^1] : inner.Players[^1];
        if (served is TestSegmentPlayer segments)
        {
            segments.Advance(seconds);
        }
        else
        {
            ((TestMediaPlayer)served).Advance(seconds);
        }

        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (player.CurrentTime != served.CurrentTime || player.State != served.State)
        {
            Assert.True(DateTime.UtcNow < deadline, "The media process's report of the new position did not arrive.");
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
    }

    // GStreamer's Load reads the first bytes in the call when the length is unknown, as it is for the engine's byte source
    // before its first read: the media server must answer that read while Load waits for it (#1486, found in review).
    [Fact]
    public async Task A_load_that_reads_the_resource_in_the_call_gets_its_bytes()
    {
        var (bytes, type, _, _) = Resource();
        var inner = new TestMediaBackend();
        var client = Serve(inner, new Quirky(inner, readInLoad: true));
        using var player = client.CreatePlayer(new LengthUnknownUntilRead(new MemoryMediaByteSource(bytes, type)), new RecordingFrameSink());
        var canPlay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        player.EventRaised += (_, e) =>
        {
            if (e.Kind == MediaPlayerEventKind.CanPlay)
            {
                canPlay.TrySetResult();
            }
        };

        player.Load();

        await canPlay.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    // A backend's call that throws what the connection does not expect (Media Foundation's COM errors, #1486 review): the
    // connection ends, so the player reports the media process's error instead of the renderer waiting for answers forever,
    // and the next call connects again.
    [Fact]
    public async Task A_call_the_backend_fails_unexpectedly_ends_the_connection_and_the_next_call_connects_again()
    {
        var (bytes, type, _, _) = Resource();
        var inner = new TestMediaBackend();
        var client = Serve(inner, new Quirky(inner, rateFails: true));
        using var player = client.CreatePlayer(new MemoryMediaByteSource(bytes, type), new RecordingFrameSink());
        var error = new TaskCompletionSource<MediaPlayerEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        var canPlay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        player.EventRaised += (_, e) =>
        {
            if (e.Kind == MediaPlayerEventKind.Error)
            {
                error.TrySetResult(e);
            }
            else if (e.Kind == MediaPlayerEventKind.CanPlay)
            {
                canPlay.TrySetResult();
            }
        };
        player.Load();
        await canPlay.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        player.Rate = -1;

        var failed = await error.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(MediaErrorKind.Decode, failed.ErrorKind);
        Assert.Equal(MediaPlayerState.Failed, player.State);
        Assert.NotEqual(MediaSupport.No, client.CanPlayType(type));
    }

    // A MediaElementAudioSourceNode out of process (#1511): the served player's sound comes to the renderer as blocks of PCM
    // while a sink takes it, and goes back to the device when the sink is gone.
    [Fact]
    public async Task A_players_sound_comes_to_the_renderer_while_an_audio_sink_takes_it()
    {
        var (bytes, type, _, _) = Resource();
        var inner = new TestMediaBackend();
        var client = Serve(inner);
        using var player = client.CreatePlayer(new MemoryMediaByteSource(bytes, type), new RecordingFrameSink());
        var received = new TaskCompletionSource<AudioSamples>(TaskCreationOptions.RunContinuationsAsynchronously);
        player.SetAudioSink(new FirstBlock(received));
        Assert.True(SpinWait.SpinUntil(() => inner.Players is [{ AudioSink: not null }], TimeSpan.FromSeconds(10)), "The served player got no sink.");

        inner.Players[0].AudioSink!.Write(new AudioSamples(48000, 2, new[] { 0.25f, -0.25f, 0.5f, -0.5f }, 1.5));
        var block = await received.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal((48000, 2, 1.5), (block.SampleRate, block.Channels, block.Time));
        Assert.Equal([0.25f, -0.25f, 0.5f, -0.5f], block.Samples.ToArray());

        player.SetAudioSink(null);
        Assert.True(SpinWait.SpinUntil(() => inner.Players[0].AudioSink is null, TimeSpan.FromSeconds(10)), "The served player kept its sink.");
    }

    private sealed class FirstBlock(TaskCompletionSource<AudioSamples> received) : IAudioSampleSink
    {
        public void Write(AudioSamples samples) => received.TrySetResult(samples with { Samples = samples.Samples.ToArray() });
    }

    private MediaClient Serve(TestMediaBackend backend) => Serve(backend, backend);

    private MediaClient Serve(TestMediaBackend inner, IMediaBackend backend)
    {
        var endpoint = IpcTransport.NewEndpoint(_folder, $"media-{_backends.Count}.sock");
        var listening = new TaskCompletionSource();
        var serving = MediaServer.ServeAsync(backend, endpoint, () => listening.TrySetResult(), _stop.Token);
        listening.Task.Wait(TimeSpan.FromSeconds(10));
        var client = new MediaClient(() => IpcTransport.ConnectAsync(endpoint).GetAwaiter().GetResult(), _folder);
        _backends.Add((inner, client, serving));
        return client;
    }

    /// <summary>
    /// The test backend whose players read their resource's first bytes inside Load, blocking, as GStreamer does
    /// (<paramref name="readInLoad"/>), or throw when the rate is set, as Media Foundation's COM wrappers may
    /// (<paramref name="rateFails"/>).
    /// </summary>
    private sealed class Quirky(TestMediaBackend inner, bool readInLoad = false, bool rateFails = false) : IMediaBackend
    {
        public MediaSupport CanPlayType(string mimeType) => inner.CanPlayType(mimeType);

        public MediaSupport CanPlaySegments(string mimeType) => inner.CanPlaySegments(mimeType);

        public IMediaPlayer CreatePlayer(IMediaByteSource source, IVideoFrameSink frames) =>
            new Player(inner.CreatePlayer(source, frames), source, readInLoad, rateFails);

        public IMediaSegmentPlayer CreateSegmentPlayer(IVideoFrameSink frames) => inner.CreateSegmentPlayer(frames);

        public IAudioOutput? CreateAudioOutput() => inner.CreateAudioOutput();

        public DecodedAudio? DecodeAudio(byte[] file, int sampleRate) => inner.DecodeAudio(file, sampleRate);

        private sealed class Player(IMediaPlayer player, IMediaByteSource source, bool readInLoad, bool rateFails) : IMediaPlayer
        {
            public void Load()
            {
                if (readInLoad)
                {
                    source.ReadAsync(0, new byte[16], CancellationToken.None).AsTask().GetAwaiter().GetResult();
                }

                player.Load();
            }

            public void Play() => player.Play();

            public void Pause() => player.Pause();

            public void Seek(double seconds) => player.Seek(seconds);

            public double Rate
            {
                get => player.Rate;
                set => player.Rate = rateFails ? throw new System.Runtime.InteropServices.COMException("The rate is not supported.", -1072875852) : value;
            }

            public double Volume { get => player.Volume; set => player.Volume = value; }

            public bool Muted { get => player.Muted; set => player.Muted = value; }

            public MediaPlayerState State => player.State;

            public double Duration => player.Duration;

            public double CurrentTime => player.CurrentTime;

            public IReadOnlyList<MediaTimeRange> Buffered => player.Buffered;

            public MediaSize VideoSize => player.VideoSize;

            public event EventHandler<MediaPlayerEvent>? EventRaised
            {
                add => player.EventRaised += value;
                remove => player.EventRaised -= value;
            }

            public void Dispose() => player.Dispose();
        }
    }

    /// <summary>A byte source that knows its length only after its first read, as the engine's does.</summary>
    private sealed class LengthUnknownUntilRead(IMediaByteSource inner) : IMediaByteSource
    {
        private volatile bool _read;

        public string? MimeType => inner.MimeType;

        public long? Length => _read ? inner.Length : null;

        public async ValueTask<int> ReadAsync(long offset, Memory<byte> buffer, CancellationToken cancellationToken)
        {
            var count = await inner.ReadAsync(offset, buffer, cancellationToken);
            _read = true;
            return count;
        }
    }
}

/// <summary>
/// The media program (#1486) for a test class: started on the first connection, ended with the class; every backend the
/// tests ask for is a new renderer connection to it.
/// </summary>
public sealed class MediaProcessFixture : IAsyncDisposable
{
    // A session folder as the engine makes it: on Windows the media program takes frame segments only from such a folder.
    private readonly string _folder = IpcEngineConnection.CreateSessionDirectory();
    private readonly List<MediaClient> _clients = [];

    public MediaProcess Process { get; } = new(Path.Combine(AppContext.BaseDirectory, "ManagedWebEngine.MediaProcess.dll"));

    public MediaClient Connect()
    {
        var client = new MediaClient(() => IpcTransport.ConnectAsync(Process.EnsureStartedAsync(CancellationToken.None).GetAwaiter().GetResult())
            .GetAwaiter().GetResult(), _folder);
        lock (_clients)
        {
            _clients.Add(client);
        }

        return client;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var client in _clients)
        {
            client.Dispose();
        }

        await Process.DisposeAsync();
        IpcEngineConnection.TryDelete(_folder);
    }
}

/// <summary>
/// The contract against the system's GStreamer behind the media program (#1486): the same clips and checks as
/// <see cref="GStreamerMediaBackendContractTests"/>, through the renderer's proxies. Skipped where GStreamer or one of the
/// elements the in-process class needs is missing (where tests/run-autotest.sh leaves that class out by name, as in the agent
/// container), and on Windows.
/// </summary>
public sealed class GStreamerMediaBackendThroughProcessContractTests(MediaProcessFixture media) : GStreamerMediaBackendContractTests,
    IClassFixture<MediaProcessFixture>
{
    protected override IMediaBackend CreateBackend()
    {
        SkipWithoutGStreamer();
        return media.Connect();
    }

    protected override (byte[] Bytes, string MimeType, MediaSize Size, double Duration) Resource()
    {
        SkipWithoutGStreamer();
        return base.Resource();
    }

    protected override (string MimeType, byte[] Init, byte[] First, byte[] Second, MediaSize Size, double Duration) Segments()
    {
        SkipWithoutGStreamer();
        return base.Segments();
    }

    protected override (IMediaBackend Backend, byte[] Bytes, string MimeType) LackingPlugin()
    {
        SkipWithoutGStreamer();
        return base.LackingPlugin();
    }

    // The elements tests/run-autotest.sh asks gst-inspect-1.0 for before it runs the in-process class.
    private static readonly string[] Elements =
        ["playbin", "appsrc", "appsink", "videotestsrc", "jpegenc", "avimux", "avidemux", "jpegdec", "qtmux", "qtdemux"];

    private static void SkipWithoutGStreamer()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() || GStreamerMediaBackend.TryCreate() is null,
            "GStreamer (libgstreamer-1.0, libgstapp-1.0, playbin) is not installed: the media program has no backend to test.");
        foreach (var element in Elements)
        {
            var factory = Native.gst_element_factory_find(element);
            Assert.SkipWhen(factory == 0, $"The GStreamer element {element} is missing.");
            Native.gst_object_unref(factory);
        }
    }
}

/// <summary>
/// The contract against Media Foundation behind the media program (#1486), with the test video of
/// <see cref="MediaFoundationBackendContractTests"/>, through the renderer's proxies. Runs in the Windows CI job; skipped on
/// Linux.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class MediaFoundationBackendThroughProcessContractTests(MediaProcessFixture media) : MediaFoundationBackendContractTests,
    IClassFixture<MediaProcessFixture>
{
    protected override IMediaBackend CreateBackend()
    {
        SkipUnlessWindows();
        return media.Connect();
    }

    protected override (byte[] Bytes, string MimeType, MediaSize Size, double Duration) Resource()
    {
        SkipUnlessWindows();
        return base.Resource();
    }

    protected override (string MimeType, byte[] Init, byte[] First, byte[] Second, MediaSize Size, double Duration) Segments()
    {
        SkipUnlessWindows();
        return base.Segments();
    }

    private static void SkipUnlessWindows() =>
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Media Foundation needs Windows; the Windows CI job runs this class.");
}
