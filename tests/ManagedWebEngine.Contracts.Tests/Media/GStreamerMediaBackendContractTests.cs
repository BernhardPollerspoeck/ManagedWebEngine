using System.Runtime.InteropServices;
using System.Text;
using ManagedWebEngine.Media;
using ManagedWebEngine.Media.GStreamer;
using ManagedWebEngine.TestDoubles;

namespace ManagedWebEngine.Contracts.Tests.Media;

/// <summary>
/// The contract against the system's GStreamer (#1203). The resource is generated at test time with videotestsrc, no binary
/// fixture: 2 s of red 64×48 frames at 30 fps, Motion JPEG in AVI. The resource it lacks a plugin for is the same clip with
/// its codec renamed to a FourCC no plugin decodes. Needs GStreamer with its base and good plugins (playbin, appsrc, appsink,
/// videotestsrc, jpegenc, avimux, avidemux, jpegdec); tests/run-autotest.sh leaves this class out by name where they are
/// missing, and ci.yml leaves it out on Windows (no GStreamer backend there). The segment mode (#1205) plays a fragmented
/// QuickTime file of qtmux, so the class also needs qtmux and qtdemux (the good plugins' isomp4).
/// </summary>
public sealed class GStreamerMediaBackendContractTests : MediaBackendContract
{
    private static readonly Lazy<byte[]> Clip = new(() => Generate(
        "videotestsrc num-buffers=60 pattern=red ! video/x-raw,width=64,height=48,framerate=30/1 ! jpegenc ! avimux", "avi"));

    protected override IMediaBackend CreateBackend() =>
        GStreamerMediaBackend.TryCreate() ?? throw new InvalidOperationException("GStreamer (libgstreamer-1.0, libgstapp-1.0, playbin) is not installed.");

    protected override (byte[] Bytes, string MimeType, MediaSize Size, double Duration) Resource() =>
        (Clip.Value, "video/x-msvideo", new MediaSize(64, 48), 2);

    // The segment mode (#1205): 2 s of red 64×48 frames at 10 fps, Motion JPEG in a fragmented QuickTime file (qtmux with
    // one-second fragments), split into the initialization segment and two media segments.
    private static readonly Lazy<(byte[] Init, byte[] First, byte[] Second)> Fragmented = new(() => FragmentedMp4.Split(Generate(
        "videotestsrc num-buffers=20 pattern=red ! video/x-raw,width=64,height=48,framerate=10/1 ! jpegenc ! qtmux fragment-duration=1000",
        "mov")));

    // EME (#1206): the fragmented clip, encrypted at test time with own code, decrypted with Clear Key, plays through MSE.
    [Fact]
    public Task Encrypted_segments_play_after_clear_key_decryption() => EncryptedSegmentsPlayAfterClearKeyDecryptionAsync();

    protected override (string MimeType, byte[] Init, byte[] First, byte[] Second, MediaSize Size, double Duration) Segments() =>
        ("video/mp4", Fragmented.Value.Init, Fragmented.Value.First, Fragmented.Value.Second, new MediaSize(64, 48), 2);

    protected override Task AdvanceAsync(IMediaPlayer player, double seconds) =>
        Task.Delay(TimeSpan.FromSeconds(seconds), TestContext.Current.CancellationToken);

    protected override (IMediaBackend Backend, byte[] Bytes, string MimeType) LackingPlugin()
    {
        // The FourCC in the stream header and the bitmap header: "MJPG" becomes "ZZZZ", which no decoder takes.
        var bytes = (byte[])Clip.Value.Clone();
        var from = Encoding.ASCII.GetBytes("MJPG");
        for (var i = bytes.AsSpan().IndexOf(from); i >= 0; i = bytes.AsSpan().IndexOf(from))
        {
            Encoding.ASCII.GetBytes("ZZZZ").CopyTo(bytes, i);
        }

        return (CreateBackend(), bytes, "video/x-msvideo");
    }

    [Fact]
    public async Task The_frames_of_the_red_clip_are_red_after_loading_and_after_a_seek()
    {
        var frames = new RecordingFrameSink();
        using var player = CreateBackend().CreatePlayer(new MemoryMediaByteSource(Clip.Value, "video/x-msvideo"), frames);
        var seeked = new TaskCompletionSource();
        var ready = new TaskCompletionSource();
        player.EventRaised += (_, e) =>
        {
            if (e.Kind == MediaPlayerEventKind.CanPlay)
            {
                ready.TrySetResult();
            }
            else if (e.Kind == MediaPlayerEventKind.SeekCompleted)
            {
                seeked.TrySetResult();
            }
        };

        player.Load();
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        AssertRed(frames.Last);

        player.Seek(1.5);
        await seeked.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        AssertRed(frames.Last);
        Assert.Equal(1.5, frames.Last!.Time, 1);
    }

    // The probed pixel in the middle of the frame is red (JPEG keeps it within a few steps).
    private static void AssertRed(VideoFrame? frame)
    {
        Assert.NotNull(frame);
        var span = frame.Pixels.Span;
        var i = frame.Height / 2 * frame.Stride + frame.Width / 2 * 4;
        var (b, g, r) = (span[i], span[i + 1], span[i + 2]);
        Assert.True(r > 200 && g < 60 && b < 60, $"The middle pixel is ({r}, {g}, {b}), not red.");
    }

    // The clip of a GStreamer pipeline (without its sink), written to a temporary file.
    private static byte[] Generate(string pipelineText, string extension)
    {
        Assert.True(GStreamerMediaBackend.TryCreate() is not null, "GStreamer (libgstreamer-1.0, libgstapp-1.0, playbin) is not installed.");
        var path = Path.Combine(Path.GetTempPath(), $"mwe-gst-{Guid.NewGuid():N}.{extension}");
        var pipeline = Native.gst_parse_launch($"{pipelineText} ! filesink location=\"{path}\"", out var error);
        var (_, _, message) = Native.TakeError(error);
        Assert.True(pipeline != 0, $"The clip pipeline could not be built: {message}");
        try
        {
            Native.gst_element_set_state(pipeline, Native.StatePlaying);
            var bus = Native.gst_element_get_bus(pipeline);
            try
            {
                var deadline = DateTime.UtcNow.AddSeconds(20);
                var done = false;
                while (!done)
                {
                    Assert.True(DateTime.UtcNow < deadline, "The clip pipeline did not finish.");
                    var msg = Native.gst_bus_timed_pop(bus, 100_000_000);
                    if (msg == 0)
                    {
                        continue;
                    }

                    var type = Marshal.ReadInt32(msg, Native.MessageTypeOffset);
                    Native.gst_mini_object_unref(msg);
                    Assert.NotEqual(BusMessage.Error, type);
                    done = type == BusMessage.Eos;
                }
            }
            finally
            {
                Native.gst_object_unref(bus);
            }

            Native.gst_element_set_state(pipeline, Native.StateNull);
        }
        finally
        {
            Native.gst_object_unref(pipeline);
        }

        var bytes = File.ReadAllBytes(path);
        File.Delete(path);
        return bytes;
    }
}
