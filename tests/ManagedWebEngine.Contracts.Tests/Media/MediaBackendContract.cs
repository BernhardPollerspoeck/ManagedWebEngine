using System.Collections.Concurrent;
using ManagedWebEngine.Media;
using ManagedWebEngine.TestDoubles;

namespace ManagedWebEngine.Contracts.Tests.Media;

/// <summary>
/// The contract of a media backend (#1202): CanPlayType, opening a resource only through the engine's byte source, the
/// events up to CanPlay with duration, size and buffered ranges, decoded frames as BGRA to the sink, play, pause, seek, rate,
/// volume and mute, and the end. Every backend (Media Foundation, GStreamer) derives a class from it with a resource it plays.
/// </summary>
public abstract class MediaBackendContract
{
    protected abstract IMediaBackend CreateBackend();

    /// <summary>A resource the backend plays, its MIME type, and its video size and duration.</summary>
    protected abstract (byte[] Bytes, string MimeType, MediaSize Size, double Duration) Resource();

    /// <summary>Moves a playing player on by <paramref name="seconds"/> (a real backend waits that long).</summary>
    protected abstract Task AdvanceAsync(IMediaPlayer player, double seconds);

    /// <summary>
    /// A backend and a resource of a codec that backend has no plugin for (#1203): a real backend gets one whose codec no
    /// plugin decodes, the test backend is told to lack it.
    /// </summary>
    protected abstract (IMediaBackend Backend, byte[] Bytes, string MimeType) LackingPlugin();

    [Fact]
    public void CanPlayType_answers_probably_for_its_resource_and_no_for_an_unknown_type()
    {
        var backend = CreateBackend();

        Assert.NotEqual(MediaSupport.No, backend.CanPlayType(Resource().MimeType));
        Assert.Equal(MediaSupport.No, backend.CanPlayType("application/x-no-such-media"));
    }

    [Fact]
    public async Task Opening_reads_only_through_the_byte_source_and_reports_metadata_a_frame_and_canplay_in_order()
    {
        var (bytes, type, size, duration) = Resource();
        var source = new CountingSource(new MemoryMediaByteSource(bytes, type));
        var frames = new RecordingFrameSink();
        using var player = CreateBackend().CreatePlayer(source, frames);
        var events = Collect(player);

        await WaitFor(events, MediaPlayerEventKind.CanPlay);

        var kinds = events.Select(e => e.Kind).ToList();
        Assert.True(source.Reads > 0);
        Assert.True(kinds.IndexOf(MediaPlayerEventKind.MetadataLoaded) < kinds.IndexOf(MediaPlayerEventKind.FirstFrameLoaded));
        Assert.True(kinds.IndexOf(MediaPlayerEventKind.FirstFrameLoaded) < kinds.IndexOf(MediaPlayerEventKind.CanPlay));
        Assert.Equal(duration, player.Duration, 2);
        Assert.Equal(size, player.VideoSize);
        Assert.NotEmpty(player.Buffered);
        Assert.Equal(MediaPlayerState.Paused, player.State);
        Assert.NotNull(frames.Last);
        Assert.Equal(size.Width, frames.Last.Width);
        Assert.Equal(size.Height, frames.Last.Height);
        Assert.True(frames.Last.Pixels.Length >= frames.Last.Stride * frames.Last.Height);
    }

    [Fact]
    public async Task Play_advances_the_position_with_frames_and_pause_stops_it()
    {
        var (bytes, type, _, _) = Resource();
        var frames = new RecordingFrameSink();
        using var player = CreateBackend().CreatePlayer(new MemoryMediaByteSource(bytes, type), frames);
        var events = Collect(player);
        await WaitFor(events, MediaPlayerEventKind.CanPlay);
        var framesBefore = frames.Count;

        player.Play();
        await AdvanceAsync(player, 0.5);
        player.Pause();
        var paused = player.CurrentTime;
        await AdvanceAsync(player, 0.5);

        Assert.True(paused > 0);
        Assert.Equal(paused, player.CurrentTime);
        Assert.True(frames.Count > framesBefore);
        Assert.Contains(events, e => e.Kind == MediaPlayerEventKind.TimeUpdate);
        Assert.Equal(MediaPlayerState.Paused, player.State);
    }

    [Fact]
    public async Task Seek_moves_the_position_and_reports_SeekCompleted_with_a_frame_of_the_new_position()
    {
        var (bytes, type, _, duration) = Resource();
        var frames = new RecordingFrameSink();
        using var player = CreateBackend().CreatePlayer(new MemoryMediaByteSource(bytes, type), frames);
        var events = Collect(player);
        await WaitFor(events, MediaPlayerEventKind.CanPlay);

        player.Seek(duration / 2);
        await WaitFor(events, MediaPlayerEventKind.SeekCompleted);

        Assert.Equal(duration / 2, player.CurrentTime, 1);
        Assert.Equal(duration / 2, frames.Last!.Time, 1);
    }

    [Fact]
    public async Task Playing_to_the_end_reports_Ended_at_the_duration()
    {
        var (bytes, type, _, duration) = Resource();
        using var player = CreateBackend().CreatePlayer(new MemoryMediaByteSource(bytes, type), new RecordingFrameSink());
        var events = Collect(player);
        await WaitFor(events, MediaPlayerEventKind.CanPlay);

        player.Rate = 2;
        player.Play();
        await AdvanceAsync(player, duration);

        await WaitFor(events, MediaPlayerEventKind.Ended);
        Assert.Equal(duration, player.CurrentTime, 1);
        Assert.Equal(MediaPlayerState.Ended, player.State);
    }

    [Fact]
    public async Task Volume_mute_and_rate_are_kept()
    {
        var (bytes, type, _, _) = Resource();
        using var player = CreateBackend().CreatePlayer(new MemoryMediaByteSource(bytes, type), new RecordingFrameSink());
        await WaitFor(Collect(player), MediaPlayerEventKind.CanPlay);

        player.Volume = 0.25;
        player.Muted = true;
        player.Rate = 1.5;

        Assert.Equal(0.25, player.Volume);
        Assert.True(player.Muted);
        Assert.Equal(1.5, player.Rate);
    }

    [Fact]
    public async Task A_resource_it_cannot_play_reports_an_error_event_instead_of_throwing()
    {
        using var player = CreateBackend().CreatePlayer(new MemoryMediaByteSource("not media at all"u8.ToArray()), new RecordingFrameSink());
        var events = Collect(player);

        await WaitFor(events, MediaPlayerEventKind.Error);

        Assert.Equal(MediaPlayerState.Failed, player.State);
        Assert.NotEqual(MediaErrorKind.None, events.First(e => e.Kind == MediaPlayerEventKind.Error).ErrorKind);
    }

    [Fact]
    public async Task A_resource_without_its_codec_plugin_reports_source_not_supported_with_the_missing_plugin_and_its_installation_page()
    {
        var (backend, bytes, type) = LackingPlugin();
        using var player = backend.CreatePlayer(new MemoryMediaByteSource(bytes, type), new RecordingFrameSink());
        var events = Collect(player);

        await WaitFor(events, MediaPlayerEventKind.Error);

        var error = events.First(e => e.Kind == MediaPlayerEventKind.Error);
        Assert.Equal(MediaErrorKind.SourceNotSupported, error.ErrorKind);
        Assert.NotNull(error.MissingPlugin);
        Assert.False(string.IsNullOrWhiteSpace(error.MissingPlugin.Description));
        Assert.True(Uri.TryCreate(error.MissingPlugin.InstallPage, UriKind.Absolute, out var page) && page.Scheme == Uri.UriSchemeHttps,
            $"The installation page '{error.MissingPlugin.InstallPage}' is no absolute https URL.");
        Assert.Equal(MediaPlayerState.Failed, player.State);
    }

    /// <summary>
    /// The segment mode (#1205): a MIME type the backend takes segments of, the initialization segment, a first media segment
    /// from 0 to about half of <c>Duration</c> and a second one from there to <c>Duration</c>, and the video size.
    /// </summary>
    protected abstract (string MimeType, byte[] Init, byte[] First, byte[] Second, MediaSize Size, double Duration) Segments();

    [Fact]
    public void Segment_types_are_answered_and_a_track_of_an_unknown_type_is_refused()
    {
        var backend = CreateBackend();
        using var player = backend.CreateSegmentPlayer(new RecordingFrameSink());

        Assert.NotEqual(MediaSupport.No, backend.CanPlaySegments(Segments().MimeType));
        Assert.Equal(MediaSupport.No, backend.CanPlaySegments("application/x-no-such-media"));
        Assert.Throws<NotSupportedException>(() => player.AddTrack("application/x-no-such-media"));
    }

    [Fact]
    public async Task Appended_segments_report_metadata_a_frame_canplay_and_their_buffered_range()
    {
        var (type, init, first, second, size, duration) = Segments();
        var frames = new RecordingFrameSink();
        using var player = CreateBackend().CreateSegmentPlayer(frames);
        var events = Collect(player);
        var track = player.AddTrack(type);

        await track.AppendAsync(init, TestContext.Current.CancellationToken);
        await track.AppendAsync(first, TestContext.Current.CancellationToken);
        await track.AppendAsync(second, TestContext.Current.CancellationToken);
        await WaitFor(events, MediaPlayerEventKind.CanPlay);

        var kinds = events.Select(e => e.Kind).ToList();
        Assert.True(kinds.IndexOf(MediaPlayerEventKind.MetadataLoaded) < kinds.IndexOf(MediaPlayerEventKind.CanPlay));
        Assert.Equal(size, player.VideoSize);
        Assert.NotNull(frames.Last);
        var buffered = Assert.Single(player.Buffered);
        Assert.Equal(0, buffered.Start, 1);
        Assert.Equal(duration, buffered.End, 1);
        Assert.Equal(buffered, Assert.Single(track.Buffered));
    }

    /// <summary>
    /// EME (#1206): the segments, encrypted at test time with CENC (cenc, AES-CTR), decrypted with Clear Key by the engine's
    /// own CENC parsing of the SourceBuffer path, play like the clear ones. Only the real backends call it: their segments are MP4.
    /// </summary>
    protected async Task EncryptedSegmentsPlayAfterClearKeyDecryptionAsync()
    {
        var (type, init, first, second, size, duration) = Segments();
        var keyId = Convert.FromHexString("2f05477fc24bb4faefd86517156daffc");
        var key = Convert.FromHexString("b50d1b25559be9bd0a3cbe8ab59232fc");
        var (encryptedInit, encrypted) = CencEncryptor.Encrypt(init, [first, second], keyId, key);
        Assert.NotEqual(first.Length, encrypted[0].Length);

        var session = new ManagedWebEngine.Drm.ClearKey.ClearKeySystem().CreateSession(ManagedWebEngine.Drm.KeySessionType.Temporary);
        var decryption = new ManagedWebEngine.Core.Mp4Decryption();
        var initStep = decryption.Process(encryptedInit, session.TryDecrypt);
        Assert.NotNull(initStep.InitData);
        var request = System.Text.Encoding.UTF8.GetString(session.GenerateRequest("cenc", initStep.InitData).Message);
        Assert.Contains(ManagedWebEngine.Drm.ClearKey.ClearKeyLicense.Base64Url(keyId), request, StringComparison.Ordinal);
        Assert.True(decryption.Process(encrypted[0], session.TryDecrypt).WaitingForKey);
        session.Update(System.Text.Encoding.UTF8.GetBytes(
            $$"""{"keys":[{"kty":"oct","k":"{{ManagedWebEngine.Drm.ClearKey.ClearKeyLicense.Base64Url(key)}}","kid":"{{ManagedWebEngine.Drm.ClearKey.ClearKeyLicense.Base64Url(keyId)}}"}]}"""));
        var firstClear = decryption.Process([], session.TryDecrypt);
        var secondClear = decryption.Process(encrypted[1], session.TryDecrypt);
        Assert.False(firstClear.WaitingForKey || secondClear.WaitingForKey);

        var frames = new RecordingFrameSink();
        using var player = CreateBackend().CreateSegmentPlayer(frames);
        var events = Collect(player);
        var track = player.AddTrack(type);
        await track.AppendAsync(initStep.Output, TestContext.Current.CancellationToken);
        await track.AppendAsync(firstClear.Output, TestContext.Current.CancellationToken);
        await track.AppendAsync(secondClear.Output, TestContext.Current.CancellationToken);
        await WaitFor(events, MediaPlayerEventKind.CanPlay);
        player.EndOfStream();
        player.Play();
        await AdvanceAsync(player, duration);
        await WaitFor(events, MediaPlayerEventKind.Ended);

        Assert.Equal(size, player.VideoSize);
        Assert.DoesNotContain(events, e => e.Kind == MediaPlayerEventKind.Error);
        Assert.True(frames.Last!.Time > duration / 2, $"The last frame ({frames.Last.Time:0.###} s) is not from the second segment.");
    }

    [Fact]
    public async Task Segments_play_across_both_segments_with_a_seek_and_end_after_EndOfStream()
    {
        var (type, init, first, second, _, duration) = Segments();
        var frames = new RecordingFrameSink();
        using var player = CreateBackend().CreateSegmentPlayer(frames);
        var events = Collect(player);
        var track = player.AddTrack(type);
        await track.AppendAsync(init, TestContext.Current.CancellationToken);
        await track.AppendAsync(first, TestContext.Current.CancellationToken);
        await WaitFor(events, MediaPlayerEventKind.CanPlay);
        await track.AppendAsync(second, TestContext.Current.CancellationToken);
        player.EndOfStream();
        Assert.Equal(duration, player.Duration, 1);

        // Into the second segment, then back into the first, and play across the boundary to the end.
        player.Seek(duration * 0.75);
        await WaitFor(events, MediaPlayerEventKind.SeekCompleted);
        Assert.Equal(duration * 0.75, player.CurrentTime, 1);
        Assert.Equal(duration * 0.75, frames.Last!.Time, 1);
        var seeks = events.Count(e => e.Kind == MediaPlayerEventKind.SeekCompleted);
        player.Seek(duration * 0.25);
        await WaitFor(events, MediaPlayerEventKind.SeekCompleted, seeks + 1);
        Assert.Equal(duration * 0.25, player.CurrentTime, 1);

        player.Play();
        await AdvanceAsync(player, duration);

        await WaitFor(events, MediaPlayerEventKind.Ended);
        Assert.Equal(duration, player.CurrentTime, 1);
        Assert.Equal(MediaPlayerState.Ended, player.State);
        Assert.True(frames.Last!.Time > duration / 2, $"The last frame ({frames.Last.Time:0.###} s) is not from the second segment.");
    }

    [Fact]
    public async Task Playing_past_the_appended_segments_waits_without_EndOfStream()
    {
        var (type, init, first, _, _, duration) = Segments();
        using var player = CreateBackend().CreateSegmentPlayer(new RecordingFrameSink());
        var events = Collect(player);
        var track = player.AddTrack(type);
        await track.AppendAsync(init, TestContext.Current.CancellationToken);
        await track.AppendAsync(first, TestContext.Current.CancellationToken);
        await WaitFor(events, MediaPlayerEventKind.CanPlay);

        player.Play();
        await AdvanceAsync(player, duration);

        await WaitFor(events, MediaPlayerEventKind.Waiting);
        Assert.DoesNotContain(events, e => e.Kind == MediaPlayerEventKind.Ended);
        Assert.NotEqual(MediaPlayerState.Ended, player.State);
    }

    [Fact]
    public async Task The_timestamp_offset_moves_appended_segments_and_remove_drops_them()
    {
        var (type, init, first, _, _, duration) = Segments();
        using var player = CreateBackend().CreateSegmentPlayer(new RecordingFrameSink());
        Collect(player);
        var track = player.AddTrack(type);
        await track.AppendAsync(init, TestContext.Current.CancellationToken);

        track.TimestampOffset = 10;
        await track.AppendAsync(first, TestContext.Current.CancellationToken);

        var range = Assert.Single(track.Buffered);
        Assert.Equal(10, range.Start, 1);
        Assert.Equal(10 + duration / 2, range.End, 0);
        await track.RemoveAsync(0, 100, TestContext.Current.CancellationToken);
        Assert.Empty(track.Buffered);
    }

    [Fact]
    public async Task Resetting_the_parser_drops_a_segment_appended_in_part_and_the_next_append_starts_over()
    {
        var (type, init, first, _, _, duration) = Segments();
        using var player = CreateBackend().CreateSegmentPlayer(new RecordingFrameSink());
        Collect(player);
        var track = player.AddTrack(type);
        await track.AppendAsync(init, TestContext.Current.CancellationToken);
        await track.AppendAsync(first.AsMemory(0, first.Length / 2), TestContext.Current.CancellationToken);

        track.ResetParser();
        await track.AppendAsync(init, TestContext.Current.CancellationToken);
        await track.AppendAsync(first, TestContext.Current.CancellationToken);

        var range = Assert.Single(track.Buffered);
        Assert.Equal(0, range.Start, 1);
        Assert.Equal(duration / 2, range.End, 0);
    }

    [Fact]
    public async Task Bytes_that_are_no_segment_fail_the_append()
    {
        var (type, init, _, _, _, _) = Segments();
        using var player = CreateBackend().CreateSegmentPlayer(new RecordingFrameSink());
        Collect(player);
        var track = player.AddTrack(type);
        await track.AppendAsync(init, TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<InvalidDataException>(() => track.AppendAsync("not media at all, no segment\n"u8.ToArray(), TestContext.Current.CancellationToken));
    }

    private static ConcurrentQueue<MediaPlayerEvent> Collect(IMediaPlayer player)
    {
        var events = new ConcurrentQueue<MediaPlayerEvent>();
        player.EventRaised += (_, e) => events.Enqueue(e);
        player.Load();
        return events;
    }

    private static async Task WaitFor(ConcurrentQueue<MediaPlayerEvent> events, MediaPlayerEventKind kind, int count = 1)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (events.Count(e => e.Kind == kind) < count)
        {
            Assert.True(DateTime.UtcNow < deadline, $"No {kind} event.");
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
    }

    private sealed class CountingSource(IMediaByteSource inner) : IMediaByteSource
    {
        private int _reads;

        public int Reads => _reads;

        public string? MimeType => inner.MimeType;

        public long? Length => inner.Length;

        public ValueTask<int> ReadAsync(long offset, Memory<byte> buffer, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _reads);
            return inner.ReadAsync(offset, buffer, cancellationToken);
        }
    }
}

/// <summary>The contract against the test backend that generates its frames.</summary>
public sealed class TestMediaBackendContractTests : MediaBackendContract
{
    protected override IMediaBackend CreateBackend() => new TestMediaBackend();

    protected override (byte[] Bytes, string MimeType, MediaSize Size, double Duration) Resource() =>
        (TestMediaBackend.CreateResource(64, 36, 2), TestMediaBackend.VideoType, new MediaSize(64, 36), 2);

    protected override (string MimeType, byte[] Init, byte[] First, byte[] Second, MediaSize Size, double Duration) Segments() =>
        (TestMediaBackend.VideoType, TestMediaBackend.InitSegment(64, 36), TestMediaBackend.MediaSegment(0, 1),
            TestMediaBackend.MediaSegment(1, 2), new MediaSize(64, 36), 2);

    protected override Task AdvanceAsync(IMediaPlayer player, double seconds)
    {
        if (player is TestSegmentPlayer segments)
        {
            segments.Advance(seconds);
        }
        else
        {
            ((TestMediaPlayer)player).Advance(seconds);
        }

        return Task.CompletedTask;
    }

    protected override (IMediaBackend Backend, byte[] Bytes, string MimeType) LackingPlugin() =>
        (new TestMediaBackend { MissingPlugin = new MediaMissingPlugin("Test codec decoder", "https://example.test/install") },
            TestMediaBackend.CreateResource(64, 36, 2), TestMediaBackend.VideoType);
}
