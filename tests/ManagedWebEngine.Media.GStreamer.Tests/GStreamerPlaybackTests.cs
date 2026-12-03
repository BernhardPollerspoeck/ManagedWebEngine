using System.Runtime.InteropServices;
using ManagedWebEngine.TestDoubles;

namespace ManagedWebEngine.Media.GStreamer.Tests;

/// <summary>
/// The backend against the system's GStreamer (#1203): a clip generated at test time with videotestsrc (2 s of red 64×48
/// frames, Motion JPEG in AVI; no binary fixture) plays, seeks and ends, and its frames reach the sink (pixels probed).
/// Needs GStreamer with its base and good plugins; tests/run-autotest.sh leaves this class out by name where it is missing.
/// </summary>
public sealed class GStreamerPlaybackTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    [Fact]
    public async Task A_generated_clip_plays_seeks_and_ends_and_its_frames_reach_the_sink()
    {
        var backend = GStreamerMediaBackend.TryCreate();
        Assert.True(backend is not null, "GStreamer (libgstreamer-1.0, libgstapp-1.0, playbin) is not installed.");
        var clip = GenerateClip();
        var sink = new RecordingFrameSink();
        using var player = backend.CreatePlayer(new MemoryMediaByteSource(clip, "video/x-msvideo"), sink);
        var events = new EventLog(player);

        player.Load();
        await events.WaitForAsync(MediaPlayerEventKind.CanPlayThrough);
        Assert.Equal(
            [MediaPlayerEventKind.MetadataLoaded, MediaPlayerEventKind.FirstFrameLoaded, MediaPlayerEventKind.Progress,
                MediaPlayerEventKind.CanPlay, MediaPlayerEventKind.CanPlayThrough],
            events.Kinds);
        Assert.Equal(MediaPlayerState.Paused, player.State);
        Assert.Equal(2, player.Duration, 1);
        Assert.Equal(new MediaSize(64, 48), player.VideoSize);
        AssertRed(sink.Last);

        player.Play();
        await events.WaitForAsync(MediaPlayerEventKind.TimeUpdate);
        Assert.Equal(MediaPlayerState.Playing, player.State);
        player.Pause();

        player.Seek(1.5);
        await events.WaitForAsync(MediaPlayerEventKind.SeekCompleted);
        Assert.Equal(1.5, player.CurrentTime, 1);
        var afterSeek = sink.Count;
        AssertRed(sink.Last);

        player.Play();
        await events.WaitForAsync(MediaPlayerEventKind.Ended);
        Assert.Equal(MediaPlayerState.Ended, player.State);
        Assert.True(sink.Count > afterSeek, "No frame was presented while playing after the seek.");
        Assert.DoesNotContain(MediaPlayerEventKind.Error, events.Kinds);
    }

    [Fact]
    public async Task Bytes_that_are_no_media_fail_with_an_error_event_not_an_exception()
    {
        var backend = GStreamerMediaBackend.TryCreate();
        Assert.True(backend is not null, "GStreamer (libgstreamer-1.0, libgstapp-1.0, playbin) is not installed.");
        var garbage = new byte[8192];
        new Random(1203).NextBytes(garbage);
        using var player = backend.CreatePlayer(new MemoryMediaByteSource(garbage), new RecordingFrameSink());
        var events = new EventLog(player);

        player.Load();
        var error = await events.WaitForAsync(MediaPlayerEventKind.Error);

        Assert.NotEqual(MediaErrorKind.None, error.ErrorKind);
        Assert.Equal(MediaPlayerState.Failed, player.State);
    }

    // The probed pixel in the middle of the frame is red (JPEG keeps it within a few steps).
    private static void AssertRed(VideoFrame? frame)
    {
        Assert.NotNull(frame);
        Assert.Equal(64, frame.Width);
        var span = frame.Pixels.Span;
        var i = frame.Height / 2 * frame.Stride + frame.Width / 2 * 4;
        var (b, g, r) = (span[i], span[i + 1], span[i + 2]);
        Assert.True(r > 200 && g < 60 && b < 60, $"The middle pixel is ({r}, {g}, {b}), not red.");
    }

    // 60 red frames at 30 fps, 64×48, Motion JPEG in AVI, written by a GStreamer pipeline to a temporary file.
    private static byte[] GenerateClip()
    {
        var path = Path.Combine(Path.GetTempPath(), $"mwe-gst-{Guid.NewGuid():N}.avi");
        var pipeline = Native.gst_parse_launch(
            $"videotestsrc num-buffers=60 pattern=red ! video/x-raw,width=64,height=48,framerate=30/1 ! jpegenc ! avimux ! filesink location=\"{path}\"",
            out var error);
        var (_, _, message) = Native.TakeError(error);
        Assert.True(pipeline != 0, $"The clip pipeline could not be built: {message}");
        try
        {
            Native.gst_element_set_state(pipeline, Native.StatePlaying);
            var bus = Native.gst_element_get_bus(pipeline);
            try
            {
                var deadline = DateTime.UtcNow + Timeout;
                while (DateTime.UtcNow < deadline)
                {
                    var msg = Native.gst_bus_timed_pop(bus, 100_000_000);
                    if (msg == 0)
                    {
                        continue;
                    }

                    var type = Marshal.ReadInt32(msg, Native.MessageTypeOffset);
                    Native.gst_mini_object_unref(msg);
                    if (type == BusMessage.Eos)
                    {
                        break;
                    }

                    Assert.NotEqual(BusMessage.Error, type);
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

    private sealed class EventLog
    {
        private readonly List<MediaPlayerEvent> _events = [];
        private readonly SemaphoreSlim _signal = new(0);
        private int _cursor;

        public EventLog(IMediaPlayer player) => player.EventRaised += (_, @event) =>
        {
            lock (_events)
            {
                _events.Add(@event);
            }

            _signal.Release();
        };

        public MediaPlayerEventKind[] Kinds
        {
            get
            {
                lock (_events)
                {
                    return [.. _events.Select(e => e.Kind).Where(k => k != MediaPlayerEventKind.TimeUpdate)];
                }
            }
        }

        public async Task<MediaPlayerEvent> WaitForAsync(MediaPlayerEventKind kind)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(Timeout);
            while (true)
            {
                lock (_events)
                {
                    // The first such event after the one the previous wait returned.
                    var index = _events.FindIndex(_cursor, e => e.Kind == kind);
                    if (index >= 0)
                    {
                        _cursor = index + 1;
                        return _events[index];
                    }
                }

                await _signal.WaitAsync(timeout.Token);
            }
        }
    }
}
