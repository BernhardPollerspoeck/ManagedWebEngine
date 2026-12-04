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

            if (_inner is not null && !_reopening && target < _innerEnd - 0.001)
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
            if (ready && !_reopening && (_inner is null || ((_starved || _seekPending) && end > _innerEnd + 0.001)))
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

            var bytes = Mp4TrackBuffer.Combine(_tracks, double.IsInfinity(_duration) ? 0 : _duration);
            var buffered = BufferedLocked();
            _innerEnd = buffered.Count > 0 ? buffered[^1].End : 0;
            old = _inner;
            generation = ++_generation;
            _reopening = old is not null;
            _starved = false;
            inner = _createPlayer(new SnapshotSource(bytes, _tracks[0].MimeType), _frames);
            _inner = inner;
            inner.Rate = _rate;
            inner.Volume = _volume;
            inner.Muted = _muted;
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
                    var buffered = BufferedLocked();
                    var end = buffered.Count > 0 ? buffered[^1].End : 0;
                    if (end > _innerEnd + 0.001 && Covers(buffered, _innerEnd))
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
    private List<MediaTimeRange> BufferedLocked()
    {
        if (_tracks.Count == 0)
        {
            return [];
        }

        var result = _tracks[0].BufferedList();
        foreach (var track in _tracks.Skip(1))
        {
            var other = track.BufferedList();
            var next = new List<MediaTimeRange>();
            foreach (var a in result)
            {
                foreach (var b in other)
                {
                    var start = Math.Max(a.Start, b.Start);
                    var end = Math.Min(a.End, b.End);
                    if (end > start)
                    {
                        next.Add(new MediaTimeRange(start, end));
                    }
                }
            }

            result = next;
        }

        return result;
    }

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
/// and the sample durations of trun (or tfhd's and trex's defaults). The timestamp offset is written into tfdt.
/// </summary>
internal sealed class Mp4TrackBuffer(SegmentedPlayer owner, string mimeType) : IMediaTrackBuffer
{
    private const double Tolerance = 0.1;

    private readonly List<Segment> _segments = [];
    private readonly Dictionary<uint, (uint Timescale, uint DefaultDuration)> _tracks = [];
    private byte[] _pending = [];
    private byte[]? _moof;

    public string MimeType => mimeType;

    public double TimestampOffset { get; set; }

    public byte[]? Init { get; private set; }

    public bool HasInit => Init is not null;

    /// <summary>The duration in the initialization segment (mehd, else mvhd); 0 if none.</summary>
    public double InitDuration { get; private set; }

    public IReadOnlyList<MediaTimeRange> Buffered => BufferedList();

    public Task AppendAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            _pending = [];
            _moof = null;
            return Task.FromCanceled(cancellationToken);
        }

        try
        {
            _pending = [.. _pending, .. bytes.Span];
            Parse();
        }
        catch (InvalidDataException exception)
        {
            _pending = [];
            _moof = null;
            return Task.FromException(exception);
        }

        owner.Changed(appended: true);
        return Task.CompletedTask;
    }

    public Task RemoveAsync(double start, double end, CancellationToken cancellationToken)
    {
        // At segment granularity: a segment that starts inside the range goes.
        _segments.RemoveAll(s => s.Start >= start - 0.001 && s.Start < end);
        owner.Changed();
        return Task.CompletedTask;
    }

    public List<MediaTimeRange> BufferedList()
    {
        var ranges = new List<MediaTimeRange>();
        foreach (var segment in _segments.OrderBy(s => s.Start))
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
    /// One fragmented MP4 of every track: the first track's initialization segment with the other tracks' trak and trex boxes
    /// merged into its moov (and the duration in mvhd and mehd), then every media segment in time order.
    /// </summary>
    public static byte[] Combine(IReadOnlyList<Mp4TrackBuffer> tracks, double duration)
    {
        using var output = new MemoryStream();
        var first = tracks.First(t => t.Init is not null);
        var others = tracks.Where(t => t != first && t.Init is not null).ToList();
        foreach (var (type, start, size) in Boxes(first.Init!, 0, first.Init!.Length))
        {
            var box = first.Init.AsSpan(start, size);
            output.Write(type == "moov" ? MergeMoov(box, others.Select(t => t.Init!).ToList(), duration) : box);
        }

        foreach (var segment in tracks.SelectMany(t => t._segments).OrderBy(s => s.Start))
        {
            output.Write(segment.Bytes);
        }

        return output.ToArray();
    }

    private static byte[] MergeMoov(ReadOnlySpan<byte> moov, List<byte[]> others, double duration)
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
                    Init = [.. box];
                    break;
                case "moov":
                    ReadMoov(box);
                    Init = Init is { } ftyp && BoxType(ftyp) == "ftyp" ? [.. ftyp, .. box] : [.. box];
                    break;
                case "moof":
                    if (Init is null || _tracks.Count == 0)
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

    private void ReadMoov(ReadOnlySpan<byte> moov)
    {
        var bytes = moov.ToArray();
        _tracks.Clear();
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

                _tracks[id] = (timescale, _tracks.TryGetValue(id, out var known) ? known.DefaultDuration : 0);
            }
            else if (type == "mvex")
            {
                foreach (var (childType, childStart, _) in Boxes(bytes, start + 8, start + size))
                {
                    if (childType == "trex")
                    {
                        var id = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(childStart + 12));
                        var duration = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(childStart + 20));
                        _tracks[id] = (_tracks.TryGetValue(id, out var known) ? known.Timescale : 0, duration);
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

        if (_tracks.Count == 0 || _tracks.Values.Any(t => t.Timescale == 0))
        {
            throw new InvalidDataException("The initialization segment has no track with a timescale.");
        }

        var units = fragmentDuration > 0 ? fragmentDuration : movieDuration;
        InitDuration = movieTimescale > 0 ? (double)units / movieTimescale : 0;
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

            if (!_tracks.TryGetValue(id, out var track) || tfdt is not { } tfdtOffset)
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

        _segments.RemoveAll(s => s.Start < end - 0.001 && s.End > start + 0.001);
        _segments.Add(new Segment(start, end, [.. moof, .. mdat]));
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

    private sealed record Segment(double Start, double End, byte[] Bytes);
}
