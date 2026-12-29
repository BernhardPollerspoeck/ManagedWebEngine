using System.Buffers.Binary;
using System.Text;

// Shared as source by the GStreamer and the Media Foundation backend (#1205): both play the appended segments through their
// own byte-source player. Internal in each assembly.
namespace ManagedWebEngine.Media.Segments;

/// <summary>
/// The segment mode of a backend (#1205, Media Source Extensions) over its byte-source player: every track buffer parses its
/// fragmented MP4 (ISO BMFF: an initialization segment ftyp+moov, media segments moof+mdat) and keeps its segments by time; the
/// player hands the backend's player a snapshot of one fragmented MP4 (the tracks' moov merged, the media segments in time
/// order) and opens a new snapshot at the position reached when playback runs out of the old one while more is appended, or
/// a seek leaves it.
/// </summary>
internal sealed class SegmentedPlayer : IMediaSegmentPlayer
{
    private const double Tolerance = 0.1;

    private readonly Func<IMediaByteSource, IVideoFrameSink, IMediaPlayer> _createPlayer;
    private readonly Func<string, MediaSupport> _canPlay;
    private readonly IVideoFrameSink _frames;
    private readonly Lock _lock = new();
    private readonly List<Mp4TrackBuffer> _tracks = [];
    private readonly HashSet<MediaPlayerEventKind> _reported = [];
    private IMediaPlayer? _inner;
    private int _generation;
    private List<MediaTimeRange> _innerRanges = [];
    private double _innerEnd;
    private bool _loaded;
    private bool _metadata;
    private bool _ended;
    private bool _playing;
    private bool _starved;
    private bool _reopening;
    private bool _seekPending;
    private bool _disposed;
    private double _position;
    private double _setDuration = double.NaN;
    private double _duration = double.NaN;
    private double _rate = 1;
    private double _volume = 1;
    private bool _muted;
    private IAudioSampleSink? _audioSink;
    private MediaSize _size;
    private MediaPlayerState _state = MediaPlayerState.Opening;

    public SegmentedPlayer(Func<IMediaByteSource, IVideoFrameSink, IMediaPlayer> createPlayer, Func<string, MediaSupport> canPlay,
        IVideoFrameSink frames)
    {
        _createPlayer = createPlayer;
        _canPlay = canPlay;
        _frames = frames;
    }

    public event EventHandler<MediaPlayerEvent>? EventRaised;

    /// <summary>
    /// The lock of the player's state and of its track buffers' segments: the engine thread appends and removes under it,
    /// the backend's event thread (GStreamer's bus, Media Foundation's notify thread) reads them under it on Ended and when
    /// it opens a new snapshot. Reentrant.
    /// </summary>
    internal Lock SyncRoot => _lock;

    public double Rate
    {
        get { lock (_lock) { return _rate; } }
        set
        {
            IMediaPlayer? inner;
            lock (_lock)
            {
                _rate = value;
                inner = _inner;
            }

            inner?.Rate = value;
        }
    }

    public double Volume
    {
        get { lock (_lock) { return _volume; } }
        set
        {
            IMediaPlayer? inner;
            lock (_lock)
            {
                _volume = value;
                inner = _inner;
            }

            inner?.Volume = value;
        }
    }

    public void SetAudioSink(IAudioSampleSink? samples)
    {
        IMediaPlayer? inner;
        lock (_lock)
        {
            _audioSink = samples;
            inner = _inner;
        }

        inner?.SetAudioSink(samples);
    }

    public bool Muted
    {
        get { lock (_lock) { return _muted; } }
        set
        {
            IMediaPlayer? inner;
            lock (_lock)
            {
                _muted = value;
                inner = _inner;
            }

            inner?.Muted = value;
        }
    }

    public MediaPlayerState State { get { lock (_lock) { return _state; } } }

    public double Duration { get { lock (_lock) { return _duration; } } }

    public double CurrentTime
    {
        get
        {
            IMediaPlayer? inner;
            lock (_lock)
            {
                if (_state == MediaPlayerState.Ended)
                {
                    return _duration;
                }

                if (_inner is null || _reopening || _seekPending || _starved)
                {
                    return _position;
                }

                inner = _inner;
            }

            var time = inner.CurrentTime;
            lock (_lock)
            {
                _position = time;
            }

            return time;
        }
    }

    public IReadOnlyList<MediaTimeRange> Buffered
    {
        get
        {
            lock (_lock)
            {
                return BufferedLocked();
            }
        }
    }

    public MediaSize VideoSize { get { lock (_lock) { return _size; } } }

    public IMediaTrackBuffer AddTrack(string mimeType)
    {
        if (_canPlay(mimeType) == MediaSupport.No)
        {
            throw new NotSupportedException($"Segments of type '{mimeType}' are not supported.");
        }

        var track = new Mp4TrackBuffer(this, mimeType);
        lock (_lock)
        {
            _tracks.Add(track);
        }

        return track;
    }

    public void RemoveTrack(IMediaTrackBuffer track)
    {
        lock (_lock)
        {
            _tracks.Remove((Mp4TrackBuffer)track);
        }

        Changed();
    }

    public void SetDuration(double seconds)
    {
        lock (_lock)
        {
            _setDuration = seconds;
        }

        Changed();
    }

    public void EndOfStream()
    {
        lock (_lock)
        {
            _ended = true;
        }

        Changed();
    }

    public void Load()
    {
        lock (_lock)
        {
            _loaded = true;
        }

        Changed();
    }

    public void Play()
    {
        IMediaPlayer? inner;
        lock (_lock)
        {
            if (_state == MediaPlayerState.Failed)
            {
                return;
            }

            _playing = true;
            if (_state is MediaPlayerState.Paused or MediaPlayerState.Ended)
            {
                _state = MediaPlayerState.Playing;
            }

            inner = _reopening || _starved ? null : _inner;
        }

        inner?.Play();
    }

    public void Pause()
    {
        _ = CurrentTime;
        IMediaPlayer? inner;
        lock (_lock)
        {
            _playing = false;
            if (_state == MediaPlayerState.Playing)
            {
                _state = MediaPlayerState.Paused;
            }

            inner = _inner;
        }

        inner?.Pause();
    }

    public void Seek(double seconds)
    {
        IMediaPlayer? inner = null;
        var reopen = false;
        lock (_lock)
        {
            var target = Math.Max(0, double.IsNaN(_duration) ? seconds : Math.Min(seconds, _duration));
            _position = target;
            _seekPending = true;
            _starved = false;
            if (_state == MediaPlayerState.Ended)
            {
                _state = _playing ? MediaPlayerState.Playing : MediaPlayerState.Paused;
            }

            if (_inner is not null && !_reopening && Covers(_innerRanges, target))
            {
                inner = _inner;
            }
            else if (_inner is not null && Covers(BufferedLocked(), target))
            {
                reopen = true;
            }
        }

        if (inner is not null)
        {
            inner.Seek(_position);
        }
        else if (reopen)
        {
            Open();
        }
        else
        {
            // Not appended yet: the seek completes once a segment covers the position (or the first snapshot opens there).
            Raise(MediaPlayerEventKind.Waiting);
        }
    }

    public void Dispose()
    {
        IMediaPlayer? inner;
        lock (_lock)
        {
            _disposed = true;
            _generation++;
            inner = _inner;
            _inner = null;
        }

        inner?.Dispose();
    }

    // A track appended, removed or the duration changed: the duration follows, and a snapshot opens when one is needed.
    internal void Changed(bool appended = false)
    {
        var open = false;
        var durationChanged = false;
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            // An append after the end of the stream opens it again.
            _ended &= !appended;

            var buffered = BufferedLocked();
            var end = buffered.Count > 0 ? buffered[^1].End : 0;
            var duration = !double.IsNaN(_setDuration) ? _setDuration
                : _tracks.Select(t => t.InitDuration).Where(d => d > 0).DefaultIfEmpty(double.PositiveInfinity).Max();
            if (_ended && end > 0)
            {
                duration = end;
            }
            else if (end > duration || double.IsNaN(duration))
            {
                duration = end;
            }

            if (_tracks.Count > 0 && _tracks.All(t => t.HasInit) && !duration.Equals(_duration))
            {
                _duration = duration;
                durationChanged = true;
            }

            var ready = _loaded && _tracks.Count > 0 && _tracks.All(t => t.HasInit) && Covers(buffered, _position);
            if (ready && !_reopening && (_inner is null || ((_starved || _seekPending) && !Covers(_innerRanges, _position))))
            {
                open = true;
            }
        }

        if (durationChanged)
        {
            Raise(MediaPlayerEventKind.DurationChanged);
        }

        if (open)
        {
            Open();
        }
    }

    // A new snapshot of every appended segment, opened by the backend's player at the position.
    private void Open()
    {
        IMediaPlayer? old;
        IMediaPlayer inner;
        int generation;
        lock (_lock)
        {
            if (_disposed || _tracks.Count == 0)
            {
                return;
            }

            var (bytes, ranges) = Mp4TrackBuffer.Combine(_tracks, double.IsInfinity(_duration) ? 0 : _duration, _position);
            _innerRanges = ranges;
            _innerEnd = ranges.Count > 0 ? ranges[^1].End : _position;
            old = _inner;
            generation = ++_generation;
            _reopening = old is not null;
            _starved = false;
            inner = _createPlayer(new SnapshotSource(bytes, _tracks[0].MimeType), _frames);
            _inner = inner;
            inner.Rate = _rate;
            inner.Volume = _volume;
            inner.Muted = _muted;
            if (_audioSink is not null)
            {
                inner.SetAudioSink(_audioSink);
            }
        }

        // Off the calling thread: a reopen runs on the old player's event thread, which its Dispose joins.
        if (old is not null)
        {
            ThreadPool.QueueUserWorkItem(static player => player.Dispose(), old, preferLocal: false);
        }

        inner.EventRaised += (_, @event) => OnInner(generation, inner, @event);
        inner.Load();
    }

    private void OnInner(int generation, IMediaPlayer inner, MediaPlayerEvent @event)
    {
        var forward = false;
        var seek = double.NaN;
        var play = false;
        var reopen = false;
        var kind = @event.Kind;
        lock (_lock)
        {
            if (generation != _generation || _disposed)
            {
                return;
            }

            switch (kind)
            {
                case MediaPlayerEventKind.MetadataLoaded:
                    if (inner.VideoSize is { Width: > 0 } size)
                    {
                        _size = size;
                    }

                    if (_position > 0.001)
                    {
                        seek = _position;
                    }
                    else
                    {
                        play = _playing;
                        _reopening = false;
                    }

                    if (!_metadata)
                    {
                        _metadata = true;
                        if (_state == MediaPlayerState.Opening)
                        {
                            _state = _playing ? MediaPlayerState.Playing : MediaPlayerState.Paused;
                        }

                        forward = true;
                    }

                    break;
                case MediaPlayerEventKind.FirstFrameLoaded or MediaPlayerEventKind.CanPlay or MediaPlayerEventKind.CanPlayThrough:
                    if (inner.VideoSize is { Width: > 0 } loaded)
                    {
                        _size = loaded;
                    }

                    // Once per player: a later snapshot opens where the first one already reported them.
                    forward = _reported.Add(kind);
                    break;
                case MediaPlayerEventKind.SeekCompleted:
                    var wasReopening = _reopening;
                    _reopening = false;
                    forward = _seekPending || !wasReopening;
                    _seekPending = false;
                    play = wasReopening && _playing;
                    break;
                case MediaPlayerEventKind.Ended:
                    _position = _innerEnd;
                    // More was appended after the snapshot, or a new initialization segment (a quality switch) begins there.
                    if (Covers(BufferedLocked(), _innerEnd))
                    {
                        reopen = true;
                    }
                    else if (_ended)
                    {
                        _state = MediaPlayerState.Ended;
                        _playing = false;
                        forward = true;
                    }
                    else
                    {
                        _starved = true;
                        kind = MediaPlayerEventKind.Waiting;
                        forward = true;
                    }

                    break;
                case MediaPlayerEventKind.Error:
                    _state = MediaPlayerState.Failed;
                    forward = true;
                    break;
                case MediaPlayerEventKind.DurationChanged:
                    // The duration is the media source's.
                    break;
                default:
                    forward = !_reopening;
                    break;
            }
        }

        if (!double.IsNaN(seek))
        {
            inner.Seek(seek);
        }
        else if (play)
        {
            inner.Play();
        }

        if (reopen)
        {
            Open();
        }

        if (forward)
        {
            Raise(kind == @event.Kind ? @event : new MediaPlayerEvent(kind));
        }
    }

    // The intersection of the tracks' buffered ranges.
    private List<MediaTimeRange> BufferedLocked() =>
        _tracks.Count == 0 ? [] : _tracks.Skip(1).Aggregate(_tracks[0].BufferedList(), (ranges, track) => Mp4TrackBuffer.Intersect(ranges, track.BufferedList()));

    private static bool Covers(List<MediaTimeRange> ranges, double time) =>
        ranges.Any(r => time >= r.Start - Tolerance && time < r.End);

    private void Raise(MediaPlayerEventKind kind) => Raise(new MediaPlayerEvent(kind));

    private void Raise(MediaPlayerEvent @event)
    {
        if (!_disposed)
        {
            EventRaised?.Invoke(this, @event);
        }
    }

    /// <summary>The bytes of a snapshot: a fragmented MP4 of known length (random access for the backend's demuxer).</summary>
    private sealed class SnapshotSource(byte[] bytes, string mimeType) : IMediaByteSource
    {
        public string? MimeType => mimeType;

        public long? Length => bytes.Length;

        public ValueTask<int> ReadAsync(long offset, Memory<byte> buffer, CancellationToken cancellationToken)
        {
            if (offset >= bytes.Length)
            {
                return ValueTask.FromResult(0);
            }

            var count = (int)Math.Min(buffer.Length, bytes.Length - offset);
            bytes.AsMemory((int)offset, count).CopyTo(buffer);
            return ValueTask.FromResult(count);
        }
    }
}

/// <summary>
/// The segments of one track in fragmented MP4 (ISO/IEC 14496-12): the initialization segment (ftyp, moov with each track's
/// timescale), and the media segments (moof+mdat, with styp, sidx, emsg and prft dropped) with their time ranges from tfdt
/// and the sample durations of trun (or tfhd's and trex's defaults). The timestamp offset is written into tfdt. Every media
/// segment keeps the initialization segment it was appended after: a new one (an adaptive player's quality switch) starts a
/// new group, and a snapshot takes the group at its position only. Removal works on whole segments; nothing is evicted on
/// its own (no QuotaExceededError).
/// </summary>
internal sealed class Mp4TrackBuffer(SegmentedPlayer owner, string mimeType) : IMediaTrackBuffer
{
    private const double Tolerance = 0.1;

    private readonly List<Segment> _segments = [];
    private InitSegment? _init;
    private byte[]? _ftyp;
    private byte[] _pending = [];
    private byte[]? _moof;

    public string MimeType => mimeType;

    public double TimestampOffset { get; set; }

    public bool HasInit => _init is not null;

    /// <summary>The duration in the latest initialization segment (mehd, else mvhd); 0 if none.</summary>
    public double InitDuration => _init?.Duration ?? 0;

    public IReadOnlyList<MediaTimeRange> Buffered
    {
        get
        {
            lock (owner.SyncRoot)
            {
                return BufferedList();
            }
        }
    }

    public Task AppendAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            ResetParser();
            return Task.FromCanceled(cancellationToken);
        }

        try
        {
            // The segments and the init segment change only under the player's lock: its backend reads them on its own thread.
            lock (owner.SyncRoot)
            {
                _pending = [.. _pending, .. bytes.Span];
                Parse();
            }
        }
        catch (InvalidDataException exception)
        {
            ResetParser();
            return Task.FromException(exception);
        }

        owner.Changed(appended: true);
        return Task.CompletedTask;
    }

    public Task RemoveAsync(double start, double end, CancellationToken cancellationToken)
    {
        // At segment granularity: a segment that starts inside the range goes.
        lock (owner.SyncRoot)
        {
            _segments.RemoveAll(s => s.Start >= start - 0.001 && s.Start < end);
        }

        owner.Changed();
        return Task.CompletedTask;
    }

    public void ResetParser()
    {
        _pending = [];
        _moof = null;
    }

    /// <summary>The buffered ranges; the caller holds the player's lock.</summary>
    public List<MediaTimeRange> BufferedList() => Merge(_segments);

    /// <summary>The overlap of two sorted lists of ranges.</summary>
    public static List<MediaTimeRange> Intersect(List<MediaTimeRange> first, List<MediaTimeRange> second)
    {
        var result = new List<MediaTimeRange>();
        foreach (var a in first)
        {
            foreach (var b in second)
            {
                var start = Math.Max(a.Start, b.Start);
                var end = Math.Min(a.End, b.End);
                if (end > start)
                {
                    result.Add(new MediaTimeRange(start, end));
                }
            }
        }

        return result;
    }

    private static List<MediaTimeRange> Merge(IEnumerable<Segment> segments)
    {
        var ranges = new List<MediaTimeRange>();
        foreach (var segment in segments.OrderBy(s => s.Start))
        {
            if (ranges.Count > 0 && segment.Start <= ranges[^1].End + Tolerance)
            {
                ranges[^1] = new MediaTimeRange(ranges[^1].Start, Math.Max(ranges[^1].End, segment.End));
            }
            else
            {
                ranges.Add(new MediaTimeRange(segment.Start, segment.End));
            }
        }

        return ranges;
    }

    /// <summary>
    /// One fragmented MP4 of every track buffer for a snapshot at <paramref name="position"/>: per buffer the initialization
    /// segment of the segment at the position (else of the next one, else the latest) and only the media segments appended
    /// after that one; the track IDs renumbered per buffer (in tkhd, trex and tfhd), since every buffer's init segment
    /// usually calls its track 1; the first buffer's moov with the other buffers' trak and trex boxes merged into it (and the
    /// duration in mvhd and mehd), then the media segments in time order. Also the time ranges the snapshot covers.
    /// </summary>
    public static (byte[] Bytes, List<MediaTimeRange> Ranges) Combine(IReadOnlyList<Mp4TrackBuffer> buffers, double duration, double position)
    {
        var nextId = 1u;
        var inits = new List<byte[]>();
        var segments = new List<(double Start, byte[] Bytes)>();
        List<MediaTimeRange>? ranges = null;
        foreach (var buffer in buffers.Where(b => b._init is not null))
        {
            var init = buffer._segments.FirstOrDefault(s => position >= s.Start - Tolerance && position < s.End)?.Init
                ?? buffer._segments.Where(s => s.Start >= position).OrderBy(s => s.Start).FirstOrDefault()?.Init
                ?? buffer._init!;
            var map = init.Tracks.Keys.Order().ToDictionary(id => id, _ => nextId++);
            inits.Add(Renumber(init.Bytes, map));
            var own = buffer._segments.Where(s => s.Init == init).ToList();
            segments.AddRange(own.Select(s => (s.Start, Renumber(s.Bytes, map))));
            ranges = ranges is null ? Merge(own) : Intersect(ranges, Merge(own));
        }

        using var output = new MemoryStream();
        var first = inits[0];
        foreach (var (type, start, size) in Boxes(first, 0, first.Length))
        {
            var box = first.AsSpan(start, size);
            output.Write(type == "moov" ? MergeMoov(box, inits.Skip(1).ToList(), duration, nextId) : box);
        }

        foreach (var (_, bytes) in segments.OrderBy(s => s.Start))
        {
            output.Write(bytes);
        }

        return (output.ToArray(), ranges ?? []);
    }

    // A copy with the track IDs of tkhd, trex and tfhd mapped.
    private static byte[] Renumber(byte[] source, Dictionary<uint, uint> map)
    {
        var bytes = (byte[])source.Clone();
        Walk(0, bytes.Length);
        return bytes;

        void Walk(int start, int end)
        {
            foreach (var (type, boxStart, size) in Boxes(bytes, start, end))
            {
                switch (type)
                {
                    case "moov" or "trak" or "mvex" or "moof" or "traf":
                        Walk(boxStart + 8, boxStart + size);
                        break;
                    case "tkhd":
                        Patch(boxStart + (bytes[boxStart + 8] == 1 ? 28 : 20));
                        break;
                    case "trex" or "tfhd":
                        Patch(boxStart + 12);
                        break;
                }
            }
        }

        void Patch(int at)
        {
            if (map.TryGetValue(BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(at)), out var id))
            {
                BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(at), id);
            }
        }
    }

    private static byte[] MergeMoov(ReadOnlySpan<byte> moov, List<byte[]> others, double duration, uint nextTrackId)
    {
        var bytes = moov.ToArray();
        var extraTraks = new List<byte[]>();
        var extraTrex = new List<byte[]>();
        foreach (var init in others)
        {
            foreach (var (type, start, size) in Boxes(init, 0, init.Length).Where(b => b.Type == "moov"))
            {
                foreach (var (childType, childStart, childSize) in Boxes(init, start + 8, start + size))
                {
                    if (childType == "trak")
                    {
                        extraTraks.Add(init.AsSpan(childStart, childSize).ToArray());
                    }
                    else if (childType == "mvex")
                    {
                        extraTrex.AddRange(Boxes(init, childStart + 8, childStart + childSize).Where(b => b.Type == "trex")
                            .Select(b => init.AsSpan(b.Start, b.Size).ToArray()));
                    }
                }
            }
        }

        using var output = new MemoryStream();
        output.Write(bytes.AsSpan(0, 8));
        uint timescale = 0;
        foreach (var (type, start, size) in Boxes(bytes, 8, bytes.Length))
        {
            var box = bytes.AsSpan(start, size).ToArray();
            if (type == "mvhd")
            {
                timescale = SetMvhdDuration(box, duration);
                BinaryPrimitives.WriteUInt32BigEndian(box.AsSpan(box.Length - 4), nextTrackId);
                output.Write(box);
                continue;
            }

            if (type == "mvex")
            {
                foreach (var trak in extraTraks)
                {
                    output.Write(trak);
                }

                extraTraks.Clear();
                using var mvex = new MemoryStream();
                mvex.Write(box.AsSpan(0, 8));
                foreach (var (childType, childStart, childSize) in Boxes(box, 8, box.Length))
                {
                    var child = box.AsSpan(childStart, childSize).ToArray();
                    if (childType == "mehd" && timescale > 0 && duration > 0)
                    {
                        var units = (ulong)(duration * timescale);
                        if (child[8] == 1)
                        {
                            BinaryPrimitives.WriteUInt64BigEndian(child.AsSpan(12), units);
                        }
                        else
                        {
                            BinaryPrimitives.WriteUInt32BigEndian(child.AsSpan(12), (uint)Math.Min(units, uint.MaxValue));
                        }
                    }

                    mvex.Write(child);
                }

                foreach (var trex in extraTrex)
                {
                    mvex.Write(trex);
                }

                var merged = mvex.ToArray();
                BinaryPrimitives.WriteUInt32BigEndian(merged, (uint)merged.Length);
                output.Write(merged);
                continue;
            }

            output.Write(box);
        }

        foreach (var trak in extraTraks)
        {
            output.Write(trak);
        }

        var result = output.ToArray();
        BinaryPrimitives.WriteUInt32BigEndian(result, (uint)result.Length);
        return result;
    }

    // mvhd: version, flags, creation and modification time, timescale, duration (32 or 64 bits).
    private static uint SetMvhdDuration(byte[] box, double duration)
    {
        var v1 = box[8] == 1;
        var timescale = BinaryPrimitives.ReadUInt32BigEndian(box.AsSpan(v1 ? 28 : 20));
        if (duration > 0 && timescale > 0)
        {
            var units = (ulong)(duration * timescale);
            if (v1)
            {
                BinaryPrimitives.WriteUInt64BigEndian(box.AsSpan(32), units);
            }
            else
            {
                BinaryPrimitives.WriteUInt32BigEndian(box.AsSpan(24), (uint)Math.Min(units, uint.MaxValue));
            }
        }

        return timescale;
    }

    // Every complete top-level box of the pending bytes: moov sets the initialization segment, moof and the mdat after it
    // make a media segment; the rest waits for the next append.
    private void Parse()
    {
        var offset = 0;
        while (true)
        {
            if (_pending.Length - offset >= 8 && Encoding.ASCII.GetString(_pending, offset + 4, 4) is not
                ("ftyp" or "moov" or "moof" or "mdat" or "styp" or "sidx" or "emsg" or "prft" or "free" or "skip" or "uuid"))
            {
                throw new InvalidDataException("Not a segment of fragmented MP4.");
            }

            if (!TryBox(_pending, offset, _pending.Length, out var type, out var size))
            {
                break;
            }

            var box = _pending.AsSpan(offset, size);
            switch (type)
            {
                case "ftyp":
                    _ftyp = [.. box];
                    break;
                case "moov":
                    // The same init segment again (players re-append it) keeps the group; another one starts a new group.
                    var init = ReadMoov([.. _ftyp ?? [], .. box]);
                    if (_init is null || !_init.Bytes.AsSpan().SequenceEqual(init.Bytes))
                    {
                        _init = init;
                    }

                    _ftyp = null;
                    break;
                case "moof":
                    if (_init is null)
                    {
                        throw new InvalidDataException("A media segment came before the initialization segment.");
                    }

                    _moof = [.. box];
                    break;
                case "mdat":
                    if (_moof is null)
                    {
                        throw new InvalidDataException("An mdat box without its moof.");
                    }

                    AddSegment(_moof, box);
                    _moof = null;
                    break;
                case "styp" or "sidx" or "emsg" or "prft" or "free" or "skip" or "uuid":
                    break;
                default:
                    throw new InvalidDataException($"Unexpected box '{type}' in a segment.");
            }

            offset += size;
        }

        _pending = _pending[offset..];
    }

    // The tracks of an init segment (ftyp, if any, and moov): their timescales and default sample durations, and its duration.
    private static InitSegment ReadMoov(byte[] init)
    {
        var moovStart = init.Length >= 8 && BoxType(init) == "ftyp" ? (int)BinaryPrimitives.ReadUInt32BigEndian(init) : 0;
        var bytes = init[moovStart..];
        var tracks = new Dictionary<uint, (uint Timescale, uint DefaultDuration)>();
        uint movieTimescale = 0;
        ulong movieDuration = 0;
        ulong fragmentDuration = 0;
        foreach (var (type, start, size) in Boxes(bytes, 8, bytes.Length))
        {
            if (type == "mvhd")
            {
                var v1 = bytes[start + 8] == 1;
                movieTimescale = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(start + (v1 ? 28 : 20)));
                movieDuration = v1 ? BinaryPrimitives.ReadUInt64BigEndian(bytes.AsSpan(start + 32)) : BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(start + 24));
            }
            else if (type == "trak")
            {
                uint id = 0, timescale = 0;
                foreach (var (childType, childStart, childSize) in Boxes(bytes, start + 8, start + size))
                {
                    if (childType == "tkhd")
                    {
                        id = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(childStart + (bytes[childStart + 8] == 1 ? 28 : 20)));
                    }
                    else if (childType == "mdia")
                    {
                        foreach (var (mdiaType, mdiaStart, _) in Boxes(bytes, childStart + 8, childStart + childSize))
                        {
                            if (mdiaType == "mdhd")
                            {
                                timescale = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(mdiaStart + (bytes[mdiaStart + 8] == 1 ? 28 : 20)));
                            }
                        }
                    }
                }

                if (timescale == 0)
                {
                    throw new InvalidDataException("A track without a timescale.");
                }

                tracks[id] = (timescale, tracks.TryGetValue(id, out var known) ? known.DefaultDuration : 0);
            }
            else if (type == "mvex")
            {
                foreach (var (childType, childStart, _) in Boxes(bytes, start + 8, start + size))
                {
                    if (childType == "trex")
                    {
                        var id = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(childStart + 12));
                        var duration = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(childStart + 20));
                        tracks[id] = (tracks.TryGetValue(id, out var known) ? known.Timescale : 0, duration);
                    }
                    else if (childType == "mehd")
                    {
                        fragmentDuration = bytes[childStart + 8] == 1
                            ? BinaryPrimitives.ReadUInt64BigEndian(bytes.AsSpan(childStart + 12))
                            : BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(childStart + 12));
                    }
                }
            }
        }

        if (tracks.Count == 0 || tracks.Values.Any(t => t.Timescale == 0))
        {
            throw new InvalidDataException("The initialization segment has no track with a timescale.");
        }

        var units = fragmentDuration > 0 ? fragmentDuration : movieDuration;
        return new InitSegment(init, tracks, movieTimescale > 0 ? (double)units / movieTimescale : 0);
    }

    // A moof+mdat: its time range from every traf, the timestamp offset written into tfdt; overlapped segments go.
    private void AddSegment(byte[] moof, ReadOnlySpan<byte> mdat)
    {
        var start = double.MaxValue;
        var end = double.MinValue;
        foreach (var (type, trafStart, trafSize) in Boxes(moof, 8, moof.Length))
        {
            if (type != "traf")
            {
                continue;
            }

            uint id = 0, defaultDuration = 0;
            ulong units = 0, defaultSamples = 0;
            int? tfdt = null;
            foreach (var (childType, childStart, _) in Boxes(moof, trafStart + 8, trafStart + trafSize))
            {
                var flags = BinaryPrimitives.ReadUInt32BigEndian(moof.AsSpan(childStart + 8)) & 0xFFFFFF;
                if (childType == "tfhd")
                {
                    id = BinaryPrimitives.ReadUInt32BigEndian(moof.AsSpan(childStart + 12));
                    var field = childStart + 16 + ((flags & 0x1) != 0 ? 8 : 0) + ((flags & 0x2) != 0 ? 4 : 0);
                    if ((flags & 0x8) != 0)
                    {
                        defaultDuration = BinaryPrimitives.ReadUInt32BigEndian(moof.AsSpan(field));
                    }
                }
                else if (childType == "tfdt")
                {
                    tfdt = childStart;
                }
                else if (childType == "trun")
                {
                    var count = (int)BinaryPrimitives.ReadUInt32BigEndian(moof.AsSpan(childStart + 12));
                    var field = childStart + 16 + ((flags & 0x1) != 0 ? 4 : 0) + ((flags & 0x4) != 0 ? 4 : 0);
                    var sampleSize = 4 * (((flags & 0x100) != 0 ? 1 : 0) + ((flags & 0x200) != 0 ? 1 : 0) + ((flags & 0x400) != 0 ? 1 : 0) + ((flags & 0x800) != 0 ? 1 : 0));
                    if ((flags & 0x100) == 0)
                    {
                        defaultSamples += (ulong)count;
                    }
                    else
                    {
                        for (var i = 0; i < count; i++)
                        {
                            units += BinaryPrimitives.ReadUInt32BigEndian(moof.AsSpan(field + i * sampleSize));
                        }
                    }
                }
            }

            if (!_init!.Tracks.TryGetValue(id, out var track) || tfdt is not { } tfdtOffset)
            {
                throw new InvalidDataException($"A track fragment without a known track ({id}) or a tfdt box.");
            }

            var v1 = moof[tfdtOffset + 8] == 1;
            var decodeTime = v1 ? BinaryPrimitives.ReadUInt64BigEndian(moof.AsSpan(tfdtOffset + 12)) : BinaryPrimitives.ReadUInt32BigEndian(moof.AsSpan(tfdtOffset + 12));
            if (TimestampOffset != 0)
            {
                var shifted = (long)decodeTime + (long)Math.Round(TimestampOffset * track.Timescale);
                decodeTime = (ulong)Math.Max(0, shifted);
                if (v1)
                {
                    BinaryPrimitives.WriteUInt64BigEndian(moof.AsSpan(tfdtOffset + 12), decodeTime);
                }
                else
                {
                    BinaryPrimitives.WriteUInt32BigEndian(moof.AsSpan(tfdtOffset + 12), (uint)Math.Min(decodeTime, uint.MaxValue));
                }
            }

            var withDefaults = units + defaultSamples * (defaultDuration != 0 ? defaultDuration : track.DefaultDuration);
            start = Math.Min(start, (double)decodeTime / track.Timescale);
            end = Math.Max(end, (double)(decodeTime + withDefaults) / track.Timescale);
        }

        if (start == double.MaxValue || end <= start)
        {
            throw new InvalidDataException("A media segment without samples.");
        }

        // A segment whose start the new one covers is replaced (the same time appended again, or another rendition of it);
        // neighbours that overlap by a few milliseconds (audio and video of a muxed segment end apart) stay.
        _segments.RemoveAll(s => s.Start >= start - 0.001 && s.Start < end - 0.001);
        _segments.Add(new Segment(start, end, [.. moof, .. mdat], _init!));
    }

    private static string BoxType(ReadOnlySpan<byte> box) => Encoding.ASCII.GetString(box.Slice(4, 4));

    private static IEnumerable<(string Type, int Start, int Size)> Boxes(byte[] bytes, int start, int end)
    {
        var offset = start;
        while (TryBox(bytes, offset, end, out var type, out var size))
        {
            yield return (type, offset, size);
            offset += size;
        }
    }

    // A complete box at offset: its type and size (64-bit sizes taken when they fit); false if it is not complete yet.
    private static bool TryBox(byte[] bytes, int offset, int end, out string type, out int size)
    {
        type = string.Empty;
        size = 0;
        if (end - offset < 8)
        {
            return false;
        }

        long length = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(offset));
        if (length == 1)
        {
            if (end - offset < 16)
            {
                return false;
            }

            length = (long)BinaryPrimitives.ReadUInt64BigEndian(bytes.AsSpan(offset + 8));
        }

        if (length < 8 || length > int.MaxValue)
        {
            throw new InvalidDataException("Not an ISO BMFF box.");
        }

        if (end - offset < length)
        {
            return false;
        }

        type = Encoding.ASCII.GetString(bytes, offset + 4, 4);
        size = (int)length;
        return true;
    }

    private sealed record Segment(double Start, double End, byte[] Bytes, InitSegment Init);

    // An initialization segment (ftyp and moov) with its tracks by ID and its duration in seconds (0 if none).
    private sealed record InitSegment(byte[] Bytes, Dictionary<uint, (uint Timescale, uint DefaultDuration)> Tracks, double Duration);
}
