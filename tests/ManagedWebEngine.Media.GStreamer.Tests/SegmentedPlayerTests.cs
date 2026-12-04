using System.Buffers.Binary;
using System.Text;
using ManagedWebEngine.Media.Segments;

namespace ManagedWebEngine.Media.GStreamer.Tests;

/// <summary>
/// The segment mode shared by the GStreamer and Media Foundation backends (#1205), over a fake byte-source player: the
/// fragmented MP4 parsing (times from tfdt and trun, the timestamp offset written into tfdt), the merged moov of several
/// tracks, and the snapshots it hands the backend's player (a new one where playback runs out of the old one). Hand-built
/// boxes, no GStreamer needed.
/// </summary>
public sealed class SegmentedPlayerTests
{
    private const string Type = "video/mp4";

    [Fact]
    public async Task Media_segments_get_their_time_ranges_and_the_timestamp_offset_is_written_into_tfdt()
    {
        var players = new List<FakePlayer>();
        using var player = Create(players);
        var track = player.AddTrack(Type);

        await track.AppendAsync(Init(1), TestContext.Current.CancellationToken);
        await track.AppendAsync(Fragment(1, 0, 10), TestContext.Current.CancellationToken);
        await track.AppendAsync(Fragment(1, 1000, 10), TestContext.Current.CancellationToken);
        Assert.Equal([new MediaTimeRange(0, 2)], track.Buffered);

        track.TimestampOffset = 10;
        var split = Fragment(1, 0, 10);
        await track.AppendAsync(split[..40], TestContext.Current.CancellationToken);
        await track.AppendAsync(split[40..], TestContext.Current.CancellationToken);
        Assert.Equal([new MediaTimeRange(0, 2), new MediaTimeRange(10, 11)], track.Buffered);

        player.Load();
        var snapshot = Assert.Single(players).Bytes;
        Assert.Equal([0UL, 1000UL, 10_000UL], DecodeTimes(snapshot));

        await track.RemoveAsync(10, 11, TestContext.Current.CancellationToken);
        Assert.Equal([new MediaTimeRange(0, 2)], track.Buffered);
        await Assert.ThrowsAsync<InvalidDataException>(() => track.AppendAsync("not media at all"u8.ToArray(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task The_tracks_of_two_buffers_are_merged_into_one_moov_and_buffered_is_their_intersection()
    {
        var players = new List<FakePlayer>();
        using var player = Create(players);
        var video = player.AddTrack(Type);
        var audio = player.AddTrack("audio/mp4");
        await video.AppendAsync(Concat(Init(1), Fragment(1, 0, 20)), TestContext.Current.CancellationToken);
        // Both buffers' init segments call their track 1, as DASH/CMAF and HLS fMP4 do.
        await audio.AppendAsync(Concat(Init(1), Fragment(1, 0, 10)), TestContext.Current.CancellationToken);
        player.Load();

        Assert.Equal([new MediaTimeRange(0, 1)], player.Buffered);
        var snapshot = Assert.Single(players).Bytes;
        Assert.Equal(2, Count(snapshot, "trak"));
        Assert.Equal(2, Count(snapshot, "trex"));
        Assert.Equal(1, Count(snapshot, "moov"));
        Assert.Equal(2, Count(snapshot, "moof"));
        Assert.Equal([1u, 2u], TrackIds(snapshot, "tkhd", 20));
        Assert.Equal([1u, 2u], TrackIds(snapshot, "trex", 12));
        Assert.Equal([1u, 2u], TrackIds(snapshot, "tfhd", 12).Order());
        Assert.Equal(3u, BinaryPrimitives.ReadUInt32BigEndian(snapshot.AsSpan(Offsets(snapshot, "mvhd")[0] + 104)));
    }

    [Fact]
    public async Task A_new_initialization_segment_starts_a_new_snapshot_where_its_segments_begin()
    {
        var players = new List<FakePlayer>();
        using var player = Create(players);
        var events = new List<MediaPlayerEventKind>();
        player.EventRaised += (_, e) => events.Add(e.Kind);
        player.Load();
        var track = player.AddTrack(Type);
        await track.AppendAsync(Concat(Init(1), Fragment(1, 0, 10)), TestContext.Current.CancellationToken);
        player.Play();

        // A quality switch: another rendition's init segment, then its segment; the same init again keeps its group.
        await track.AppendAsync(Concat(Init(1, width: 128), Fragment(1, 1000, 10)), TestContext.Current.CancellationToken);
        await track.AppendAsync(Concat(Init(1, width: 128), Fragment(1, 2000, 10)), TestContext.Current.CancellationToken);
        Assert.Equal([new MediaTimeRange(0, 3)], track.Buffered);
        Assert.Single(players);
        Assert.Equal([64u << 16], Widths(players[0].Bytes));
        Assert.Equal(1, players[0].Fragments);

        players[0].End();

        Assert.Equal(2, players.Count);
        Assert.Equal([128u << 16], Widths(players[1].Bytes));
        Assert.Equal(2, players[1].Fragments);
        Assert.Equal(["Seek 1", "Play"], players[1].Calls);
        Assert.DoesNotContain(MediaPlayerEventKind.Waiting, events);

        // A seek back into the first rendition opens a snapshot of it again.
        player.Seek(0.5);
        Assert.Equal(3, players.Count);
        Assert.Equal([64u << 16], Widths(players[2].Bytes));
    }

    [Fact]
    public async Task The_fragmented_MP4_of_the_web_platform_tests_parses_into_its_buffered_range()
    {
        // tests/data/wpt/media-source/mp4/test.mp4: H.264 and AAC muxed in one file, with styp and sidx before every moof.
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "tests", "data", "wpt", "media-source", "mp4", "test.mp4")))
        {
            folder = folder.Parent;
        }

        Assert.NotNull(folder);
        var file = File.ReadAllBytes(Path.Combine(folder.FullName, "tests", "data", "wpt", "media-source", "mp4", "test.mp4"));
        var players = new List<FakePlayer>();
        using var player = Create(players);
        var track = player.AddTrack("video/mp4; codecs=\"mp4a.40.2,avc1.4d400d\"");

        // In pieces of 1000 bytes, as a network delivers them.
        for (var offset = 0; offset < file.Length; offset += 1000)
        {
            await track.AppendAsync(file.AsMemory(offset, Math.Min(1000, file.Length - offset)), TestContext.Current.CancellationToken);
        }

        var range = Assert.Single(track.Buffered);
        Assert.Equal(0, range.Start, 2);
        Assert.Equal(6.5, range.End, 1);
        player.Load();
        Assert.Equal(9, Assert.Single(players).Fragments);
        Assert.Equal(2, Count(players[0].Bytes, "trak"));
    }

    [Fact]
    public async Task Appends_and_removes_on_the_engine_thread_while_the_backend_reports_the_end_on_its_own_thread_do_not_race()
    {
        // The real backends raise their events on a thread of their own (GStreamer's bus, Media Foundation's notify thread):
        // an Ended there reads the segments and copies them into a new snapshot while the page appends the next ones.
        var players = new List<FakePlayer>();
        using var player = Create(players);
        var errors = new System.Collections.Concurrent.ConcurrentQueue<Exception>();
        player.Load();
        player.Play();
        var track = player.AddTrack(Type);
        await track.AppendAsync(Concat(Init(1), Fragment(1, 0, 10)), TestContext.Current.CancellationToken);
        using var stop = new CancellationTokenSource();
        var backend = new Thread(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                FakePlayer last;
                lock (players)
                {
                    last = players[^1];
                }

                try
                {
                    last.End();
                    _ = player.Buffered;
                }
                catch (Exception exception)
                {
                    errors.Enqueue(exception);
                }
            }
        }) { IsBackground = true, Name = "Fake backend events" };
        backend.Start();

        for (var i = 1; i <= 400; i++)
        {
            await track.AppendAsync(Fragment(1, (ulong)i * 1000, 10), TestContext.Current.CancellationToken);
            if (i % 20 == 0)
            {
                await track.RemoveAsync(0, i - 10, TestContext.Current.CancellationToken);
            }

            _ = track.Buffered;
        }

        await stop.CancelAsync();
        backend.Join();

        Assert.Empty(errors);
        Assert.True(players.Count > 1, "The backend's Ended never opened a new snapshot.");
    }

    [Fact]
    public async Task Resetting_the_parser_drops_a_segment_appended_in_part()
    {
        using var player = Create([]);
        var track = player.AddTrack(Type);
        await track.AppendAsync(Init(1), TestContext.Current.CancellationToken);
        await track.AppendAsync(Fragment(1, 0, 10)[..30], TestContext.Current.CancellationToken);

        track.ResetParser();
        await track.AppendAsync(Concat(Init(1), Fragment(1, 0, 10)), TestContext.Current.CancellationToken);

        Assert.Equal([new MediaTimeRange(0, 1)], track.Buffered);
    }

    [Fact]
    public async Task Playback_continues_in_a_new_snapshot_at_the_end_of_the_old_one_and_ends_only_after_EndOfStream()
    {
        var players = new List<FakePlayer>();
        using var player = Create(players);
        var events = new List<MediaPlayerEventKind>();
        player.EventRaised += (_, e) => events.Add(e.Kind);
        player.Load();
        var track = player.AddTrack(Type);
        await track.AppendAsync(Concat(Init(1), Fragment(1, 0, 10)), TestContext.Current.CancellationToken);
        Assert.Contains(MediaPlayerEventKind.CanPlay, events);
        Assert.Equal(1, players[0].Fragments);

        player.Play();
        await track.AppendAsync(Fragment(1, 1000, 10), TestContext.Current.CancellationToken);
        players[0].End();

        // A new snapshot with both segments, opened at the end of the first one and playing on.
        Assert.Equal(2, players.Count);
        Assert.True(SpinWait.SpinUntil(() => players[0].Disposed, TimeSpan.FromSeconds(5)), "The first snapshot's player was not disposed.");
        Assert.Equal(2, players[1].Fragments);
        Assert.Equal(["Seek 1", "Play"], players[1].Calls);
        Assert.DoesNotContain(MediaPlayerEventKind.Ended, events);

        // Out of data without the end of the stream: waiting; after EndOfStream the end is the end.
        players[1].End();
        Assert.Equal(MediaPlayerEventKind.Waiting, events[^1]);
        player.EndOfStream();
        Assert.Equal(2, player.Duration);
        await track.AppendAsync(Fragment(1, 2000, 10), TestContext.Current.CancellationToken);
        Assert.Equal(3, players.Count);
        Assert.Equal(["Seek 2", "Play"], players[2].Calls);
        player.EndOfStream();
        Assert.Equal(3, player.Duration);
        players[2].End();
        Assert.Equal(MediaPlayerEventKind.Ended, events[^1]);
        Assert.Equal(MediaPlayerState.Ended, player.State);
        Assert.Equal(3, player.CurrentTime);
    }

    [Fact]
    public async Task A_seek_beyond_the_snapshot_opens_a_new_one_there_and_completes_with_its_seek()
    {
        var players = new List<FakePlayer>();
        using var player = Create(players);
        var events = new List<MediaPlayerEventKind>();
        player.EventRaised += (_, e) => events.Add(e.Kind);
        player.Load();
        var track = player.AddTrack(Type);
        await track.AppendAsync(Concat(Init(1), Fragment(1, 0, 10)), TestContext.Current.CancellationToken);
        await track.AppendAsync(Fragment(1, 1000, 10), TestContext.Current.CancellationToken);

        player.Seek(1.5);

        Assert.Equal(2, players.Count);
        Assert.Equal(["Seek 1.5"], players[1].Calls);
        Assert.Equal(MediaPlayerEventKind.SeekCompleted, events[^1]);
        Assert.Equal(1.5, player.CurrentTime);

        player.Seek(0.5);
        Assert.Equal(["Seek 1.5", "Seek 0.5"], players[1].Calls);
    }

    private static SegmentedPlayer Create(List<FakePlayer> players) => new((source, frames) =>
    {
        var bytes = new byte[source.Length!.Value];
        _ = source.ReadAsync(0, bytes, CancellationToken.None).AsTask().Result;
        var fake = new FakePlayer(bytes);
        lock (players)
        {
            players.Add(fake);
        }

        return fake;
    }, type => type.StartsWith("video/mp4", StringComparison.Ordinal) || type.StartsWith("audio/mp4", StringComparison.Ordinal) ? MediaSupport.Maybe : MediaSupport.No,
        new NullSink());

    // ftyp + moov(mvhd, trak(tkhd, mdia(mdhd)), mvex(trex)) of one track at a timescale of 1000.
    // The width in tkhd tells renditions apart (a quality switch brings an init segment with other bytes).
    private static byte[] Init(uint track, uint width = 64) => [.. Box("ftyp", "isom"u8.ToArray(), new byte[8]), .. Box("moov",
        Full("mvhd", U32(0), U32(0), U32(1000), U32(0), new byte[80]),
        Box("trak", Full("tkhd", U32(0), U32(0), U32(track), new byte[60], U32(width << 16), U32(48 << 16)), Box("mdia", Full("mdhd", U32(0), U32(0), U32(1000), U32(0), new byte[4]))),
        Box("mvex", Full("trex", U32(track), U32(1), U32(0), U32(0), U32(0))))];

    // moof(mfhd, traf(tfhd, tfdt v1, trun with per-sample durations)) + mdat: samples of 100 units each.
    private static byte[] Fragment(uint track, ulong decodeTime, int samples)
    {
        var durations = Enumerable.Range(0, samples).SelectMany(_ => U32(100)).ToArray();
        return [.. Box("moof", Full("mfhd", U32(1)), Box("traf",
                Full("tfhd", U32(track)),
                Full("tfdt", 1, U64(decodeTime)),
                Full("trun", 0, 0x100, U32((uint)samples), durations))),
            .. Box("mdat", new byte[samples])];
    }

    private static byte[] Concat(params byte[][] parts) => [.. parts.SelectMany(p => p)];

    private static List<ulong> DecodeTimes(byte[] file)
    {
        var times = new List<ulong>();
        for (var i = 0; i + 8 <= file.Length; i++)
        {
            if (Encoding.ASCII.GetString(file, i + 4, 4) == "tfdt")
            {
                times.Add(BinaryPrimitives.ReadUInt64BigEndian(file.AsSpan(i + 12)));
            }
        }

        return times;
    }

    private static List<int> Offsets(byte[] file, string type) =>
        [.. Enumerable.Range(0, file.Length - 7).Where(i => Encoding.ASCII.GetString(file, i + 4, 4) == type)];

    private static List<uint> TrackIds(byte[] file, string type, int offset) =>
        [.. Offsets(file, type).Select(i => BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(i + offset)))];

    // The width field of every tkhd (16.16 fixed point, 8 bytes before its end).
    private static List<uint> Widths(byte[] file) =>
        [.. Offsets(file, "tkhd").Select(i => BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(i + (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(i)) - 8)))];

    private static int Count(byte[] file, string type) =>
        Enumerable.Range(0, file.Length - 3).Count(i => Encoding.ASCII.GetString(file, i, 4) == type);

    private static byte[] Box(string type, params byte[][] content)
    {
        var body = content.SelectMany(c => c).ToArray();
        return [.. U32((uint)(body.Length + 8)), .. Encoding.ASCII.GetBytes(type), .. body];
    }

    private static byte[] Full(string type, params byte[][] content) => Full(type, 0, 0, content);

    private static byte[] Full(string type, byte version, params byte[][] content) => Full(type, version, 0, content);

    private static byte[] Full(string type, byte version, uint flags, params byte[][] content) =>
        Box(type, [.. new[] { new byte[] { version, (byte)(flags >> 16), (byte)(flags >> 8), (byte)flags } }, .. content]);

    private static byte[] U32(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] U64(ulong value)
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(bytes, value);
        return bytes;
    }

    private sealed class NullSink : IVideoFrameSink
    {
        public void Present(VideoFrame frame)
        {
        }

        public void PresentSurface(MediaSurfaceHandle surface)
        {
        }
    }

    /// <summary>A byte-source player that opens at once and seeks at once; <see cref="End"/> plays to its end.</summary>
    private sealed class FakePlayer(byte[] bytes) : IMediaPlayer
    {
        public byte[] Bytes => bytes;

        public int Fragments => Count(bytes, "moof");

        public List<string> Calls { get; } = [];

        private volatile bool _disposed;

        public bool Disposed => _disposed;

        public double Rate { get; set; } = 1;

        public double Volume { get; set; } = 1;

        public bool Muted { get; set; }

        public MediaPlayerState State => MediaPlayerState.Paused;

        public double Duration => double.NaN;

        public double CurrentTime { get; private set; }

        public IReadOnlyList<MediaTimeRange> Buffered => [];

        public MediaSize VideoSize => new(64, 48);

        public event EventHandler<MediaPlayerEvent>? EventRaised;

        public void Load()
        {
            foreach (var kind in new[] { MediaPlayerEventKind.MetadataLoaded, MediaPlayerEventKind.FirstFrameLoaded, MediaPlayerEventKind.CanPlay })
            {
                EventRaised?.Invoke(this, new MediaPlayerEvent(kind));
            }
        }

        public void Play() => Calls.Add("Play");

        public void Pause() => Calls.Add("Pause");

        public void Seek(double seconds)
        {
            Calls.Add(FormattableString.Invariant($"Seek {seconds}"));
            CurrentTime = seconds;
            EventRaised?.Invoke(this, new MediaPlayerEvent(MediaPlayerEventKind.SeekCompleted));
        }

        public void End() => EventRaised?.Invoke(this, new MediaPlayerEvent(MediaPlayerEventKind.Ended));

        public void Dispose() => _disposed = true;
    }
}
