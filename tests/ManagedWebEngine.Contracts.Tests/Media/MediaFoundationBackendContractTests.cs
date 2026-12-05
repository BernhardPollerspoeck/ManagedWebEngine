using System.Collections.Concurrent;
using System.Runtime.Versioning;
using ManagedWebEngine.Media;
using ManagedWebEngine.Media.MediaFoundation;
using ManagedWebEngine.TestDoubles;

namespace ManagedWebEngine.Contracts.Tests.Media;

/// <summary>
/// The contract against the Media Foundation backend (#1204) with the H.264 test video the sink writer writes at test time:
/// it opens through the byte source, plays, seeks and ends in real time, and its decoded frames reach the frame sink (the
/// element's external surface) with the colours of the video. Windows only: tests/run-autotest.sh leaves this class out by
/// name on Linux, the Windows CI job runs it.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class MediaFoundationBackendContractTests : MediaBackendContract
{
    protected override IMediaBackend CreateBackend() => new MediaFoundationBackend();

    protected override (byte[] Bytes, string MimeType, MediaSize Size, double Duration) Resource() =>
        (TestVideo.Bytes, "video/mp4", new MediaSize(TestVideo.Width, TestVideo.Height), TestVideo.Seconds);

    // The segment mode (#1205): the test video as fragmented MP4 of the sink writer, split into the initialization segment
    // and two media segments (the first and the second half of its fragments).
    private static readonly Lazy<(byte[] Init, byte[] First, byte[] Second)> Fragmented = new(() => FragmentedMp4.Split(TestVideo.FragmentedBytes));

    // EME (#1206): the fragmented clip, encrypted at test time with own code, decrypted with Clear Key, plays through MSE.
    [Fact]
    public Task Encrypted_segments_play_after_clear_key_decryption() => EncryptedSegmentsPlayAfterClearKeyDecryptionAsync();

    protected override (string MimeType, byte[] Init, byte[] First, byte[] Second, MediaSize Size, double Duration) Segments() =>
        ("video/mp4; codecs=\"avc1.42E01E\"", Fragmented.Value.Init, Fragmented.Value.First, Fragmented.Value.Second,
            new MediaSize(TestVideo.Width, TestVideo.Height), TestVideo.Seconds);

    protected override Task AdvanceAsync(IMediaPlayer player, double seconds) =>
        Task.Delay(TimeSpan.FromSeconds(seconds), TestContext.Current.CancellationToken);

    // The missing-plugin hint came with the GStreamer backend (#1203, Linux); the Media Foundation backend (#1204) does not
    // report a missing codec as MissingPlugin, so that case of the contract is skipped here.
    protected override (IMediaBackend Backend, byte[] Bytes, string MimeType) LackingPlugin()
    {
        Assert.Skip("The Media Foundation backend reports no missing codec plugin with an installation page (#1203 is Linux only).");
        return default;
    }

    [Fact]
    public async Task Decoded_frames_reach_the_sink_with_the_colours_of_the_video_at_the_start_and_after_a_seek()
    {
        var frames = new RecordingFrameSink();
        using var player = CreateBackend().CreatePlayer(new MemoryMediaByteSource(TestVideo.Bytes, "video/mp4"), frames);
        var events = new ConcurrentQueue<MediaPlayerEvent>();
        player.EventRaised += (_, e) => events.Enqueue(e);
        player.Load();

        await WaitFor(events, MediaPlayerEventKind.CanPlay);
        AssertColor(frames.Last!, TestVideo.ColorAt(0));

        player.Seek(TestVideo.Seconds * 0.75);
        await WaitFor(events, MediaPlayerEventKind.SeekCompleted);
        AssertColor(frames.Last!, TestVideo.ColorAt(TestVideo.Seconds * 0.75));
    }

    /// <summary>The centre pixel has the colour, within what H.264's 4:2:0 YUV round trip leaves of it.</summary>
    private static void AssertColor(VideoFrame frame, (byte B, byte G, byte R) expected)
    {
        Assert.Equal(TestVideo.Width, frame.Width);
        Assert.Equal(TestVideo.Height, frame.Height);
        var offset = frame.Height / 2 * frame.Stride + frame.Width / 2 * 4;
        var pixel = frame.Pixels.Span.Slice(offset, 4).ToArray();
        var message = $"Expected about B{expected.B} G{expected.G} R{expected.R}, got B{pixel[0]} G{pixel[1]} R{pixel[2]} at {frame.Time:0.###} s.";
        Assert.True(Math.Abs(pixel[0] - expected.B) <= 48, message);
        Assert.True(Math.Abs(pixel[1] - expected.G) <= 48, message);
        Assert.True(Math.Abs(pixel[2] - expected.R) <= 48, message);
    }

    private static async Task WaitFor(ConcurrentQueue<MediaPlayerEvent> events, MediaPlayerEventKind kind)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!events.Any(e => e.Kind == kind))
        {
            Assert.True(DateTime.UtcNow < deadline, $"No {kind} event; got {string.Join(", ", events.Select(e => e.Kind))}.");
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
    }
}
