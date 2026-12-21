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
    private readonly string _folder = Directory.CreateTempSubdirectory("mwe-media-").FullName;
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
        Directory.Delete(_folder, recursive: true);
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

    private MediaClient Serve(TestMediaBackend backend)
    {
        var endpoint = IpcTransport.NewEndpoint(_folder, $"media-{_backends.Count}.sock");
        var listening = new TaskCompletionSource();
        var serving = MediaServer.ServeAsync(backend, endpoint, () => listening.TrySetResult(), _stop.Token);
        listening.Task.Wait(TimeSpan.FromSeconds(10));
        var client = new MediaClient(() => IpcTransport.ConnectAsync(endpoint).GetAwaiter().GetResult(), _folder);
        _backends.Add((backend, client, serving));
        return client;
    }
}

/// <summary>
/// The media program (#1486) for a test class: started on the first connection, ended with the class; every backend the
/// tests ask for is a new renderer connection to it.
/// </summary>
public sealed class MediaProcessFixture : IAsyncDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("mwe-media-").FullName;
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
        Directory.Delete(_folder, recursive: true);
    }
}

/// <summary>
/// The contract against the system's GStreamer behind the media program (#1486): the same clips and checks as
/// <see cref="GStreamerMediaBackendContractTests"/>, through the renderer's proxies. Skipped where GStreamer is missing (as in
/// the agent container, where tests/run-autotest.sh leaves the in-process class out by name), and on Windows.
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

    private static void SkipWithoutGStreamer() =>
        Assert.SkipWhen(OperatingSystem.IsWindows() || GStreamerMediaBackend.TryCreate() is null,
            "GStreamer (libgstreamer-1.0, libgstapp-1.0, playbin) is not installed: the media program has no backend to test.");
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
