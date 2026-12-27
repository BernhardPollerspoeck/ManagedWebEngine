using System.Diagnostics;
using ManagedWebEngine.Ipc;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>
/// The engine's media process (#1486) end to end: a page's &lt;video&gt; in its renderer plays through the media process; killing
/// the media process makes the playing element report an error (MEDIA_ERR_DECODE, as Chrome's elements do when their media
/// process is gone), the page keeps running, and a new playback starts the media process again. The clip is a WAV file
/// written by the test (no codec beyond PCM); skipped where the media process has no media backend (no GStreamer, as in the
/// agent container).
/// </summary>
public sealed class MediaProcessTests : IDisposable
{
    private static readonly PageId Page = new(1);
    private readonly string _folder = Directory.CreateTempSubdirectory("mwe-media-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    // The page names its state in console lines ("media: ..."): "no-backend" when the media process plays no WAV,
    // "playing" once the video's time advanced, "error:<code>" when it failed, and "again" once a second video played.
    private const string Html = """
        <!DOCTYPE html>
        <title>Media process</title>
        <script>
          const state = (text) => console.log('media: ' + text);
          function start(name) {
            const video = document.createElement('video');
            video.muted = true;
            video.autoplay = true;
            video.addEventListener('timeupdate', function advanced() {
              if (video.currentTime > 0) {
                video.removeEventListener('timeupdate', advanced);
                state(name);
              }
            });
            video.addEventListener('error', () => state('error:' + (video.error ? video.error.code : 0)));
            video.src = 'clip.wav';
            document.body.appendChild(video);
            return video;
          }
          window.addEventListener('load', () => {
            if (document.createElement('video').canPlayType('audio/wav') === '') { state('no-backend'); return; }
            start('playing');
          });
          window.again = () => start('again');
        </script>
        <body></body>
        """;

    // The test devices with the option (#1505), otherwise the system's (#1506), which a renderer's connection opens only by the
    // host's grant; without GStreamer (the agent container) either backend names the missing GStreamer instead.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_media_process_serves_the_test_devices_of_the_option_and_the_systems_only_by_grant(bool fakeCaptureDevices)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        await using var media = new MediaProcess(Path.Combine(AppContext.BaseDirectory, "ManagedWebEngine.MediaProcess.dll"),
            fakeCaptureDevices: fakeCaptureDevices);
        var endpoint = await media.EnsureStartedAsync(timeout.Token);
        using var client = new MediaClient(() => IpcTransport.ConnectAsync(endpoint, timeout.Token).GetAwaiter().GetResult(), _folder);

        var devices = client.Devices;
        var reason = client.UnavailableReason;

        Assert.NotEqual(MediaServer.NoCapture, reason);
        if (!fakeCaptureDevices)
        {
            // No token, no grant: no camera of the system opens for this connection.
            if (devices.FirstOrDefault(d => d.Kind == Media.CaptureDeviceKind.VideoInput) is { } camera)
            {
                Assert.Equal(MediaServer.NotGranted, Assert.Throws<IOException>(
                    () => client.OpenVideo(camera.Id, new Media.VideoCaptureSettings(640, 480, 30), new NoFrames())).Message);
            }

            Assert.True(reason is null || reason.Contains("GStreamer", StringComparison.Ordinal), reason);
            return;
        }

        if (reason is null)
        {
            Assert.Equal(["test-camera", "test-microphone"], devices.Select(device => device.Id));
        }
        else
        {
            Assert.Empty(devices);
            Assert.Contains("GStreamer", reason);
        }
    }

    [Fact]
    public async Task Killing_the_media_process_fails_the_playing_video_and_a_new_playback_starts_it_again()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        await File.WriteAllBytesAsync(Path.Combine(_folder, "clip.wav"), Wav(seconds: 20), timeout.Token);
        var path = Path.Combine(_folder, "media.html");
        await File.WriteAllTextAsync(path, Html, timeout.Token);
        await using var manager = new RendererProcessManager(HeadlessEngine.RendererPath, ["--no-caret-blink"],
            new RendererProcessOptions { HeartbeatInterval = TimeSpan.FromSeconds(1) });
        Assert.NotNull(manager.Media);
        await using var states = new States(manager, timeout.Token);
        await manager.SendAsync(new CreatePage(Page, 64, 64, 1), timeout.Token);
        await manager.SendAsync(new Navigate(Page, new NavigationId(1), new Uri(path).AbsoluteUri), timeout.Token);

        var first = await states.UntilAsync(s => s is "playing" or "no-backend" || s.StartsWith("error:", StringComparison.Ordinal));
        // canPlayType went to the media process: the renderer reached it through the host's broker, which started it.
        Assert.Equal(1, manager.Media.Starts);
        Assert.SkipWhen(first == "no-backend", "The media process has no media backend on this machine (GStreamer is not installed).");
        Assert.Equal("playing", first);
        var media = manager.Media.ProcessId;
        Assert.NotNull(media);
        var renderer = manager.GetProcessId(Page);

        using (var process = Process.GetProcessById(media.Value))
        {
            process.Kill();
        }

        // MEDIA_ERR_DECODE, in the same renderer: the page keeps running.
        Assert.Equal("error:3", await states.UntilAsync(s => s.StartsWith("error:", StringComparison.Ordinal)));
        Assert.Equal(renderer, manager.GetProcessId(Page));

        // A new playback starts the media process again and plays.
        await manager.SendAsync(new EvaluateScript(Page, 1, "again()", ReturnByValue: true, AwaitPromise: false, ObjectGroup: null), timeout.Token);
        Assert.Equal("again", await states.UntilAsync(s => s is "again" || s.StartsWith("error:", StringComparison.Ordinal)));
        Assert.Equal(2, manager.Media.Starts);
        Assert.NotEqual(media, manager.Media.ProcessId);
    }

    // A WAV file: 8 kHz, 16-bit mono silence of the given length.
    private static byte[] Wav(int seconds)
    {
        const int rate = 8000;
        var data = rate * 2 * seconds;
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        writer.Write("RIFF"u8);
        writer.Write(36 + data);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(rate);
        writer.Write(rate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(data);
        writer.Write(new byte[data]);
        writer.Flush();
        return buffer.ToArray();
    }

    /// <summary>The manager's one reader: keeps every message, acknowledges frames and hands out the page's states.</summary>
    private sealed class States(RendererProcessManager manager, CancellationToken cancellationToken) : IAsyncDisposable
    {
        private const string Prefix = "media: ";

        private readonly IAsyncEnumerator<EngineMessage> _messages =
            manager.ReadMessagesAsync(cancellationToken).GetAsyncEnumerator(cancellationToken);

        private readonly List<EngineMessage> _seen = [];

        /// <summary>Reads until a state matches and returns it; a crash or fault of the page fails the test.</summary>
        public async Task<string> UntilAsync(Func<string, bool> done)
        {
            while (true)
            {
                try
                {
                    if (!await _messages.MoveNextAsync())
                    {
                        throw new InvalidOperationException("The manager's messages ended.");
                    }
                }
                catch (OperationCanceledException exception)
                {
                    throw new TimeoutException($"Timed out after: {string.Join(", ", _seen.TakeLast(15))}", exception);
                }

                var message = _messages.Current;
                _seen.Add(message);
                switch (message)
                {
                    case FrameReady frame:
                        await manager.SendAsync(new FrameAck(frame.Page, frame.FrameId), cancellationToken);
                        break;
                    case PageCrashed crashed:
                        Assert.Fail($"The page crashed: {crashed.Message}");
                        break;
                    case EngineFault fault:
                        Assert.Fail(fault.Message);
                        break;
                    case ConsoleMessage console when console.Text.StartsWith(Prefix, StringComparison.Ordinal)
                        && done(console.Text[Prefix.Length..]):
                        return console.Text[Prefix.Length..];
                }
            }
        }

        public ValueTask DisposeAsync() => _messages.DisposeAsync();
    }

    private sealed class NoFrames : Media.IVideoFrameSink
    {
        public void Present(Media.VideoFrame frame)
        {
        }

        public void PresentSurface(Media.MediaSurfaceHandle surface)
        {
        }
    }
}
