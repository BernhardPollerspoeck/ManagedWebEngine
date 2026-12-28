using System.Globalization;
using System.Text;
using ManagedWebEngine.Media;

namespace ManagedWebEngine.TestDoubles;

/// <summary>
/// A media backend for tests (#1202): plays the test format "MWETEST &lt;width&gt; &lt;height&gt; &lt;seconds&gt;\n" followed by
/// any bytes, as "video/x-mwe-test" or "audio/x-mwe-test" (probably) and "video/mp4" (maybe). It reads the header from the
/// start of the byte source and the last bytes from its end (two separate reads, as a demuxer reads an index), then reports the
/// metadata and presents a generated frame. Time does not run on its own: <see cref="TestMediaPlayer.Advance"/> moves a
/// playing player on, presenting a frame whose colour depends on the time.
/// </summary>
public sealed class TestMediaBackend : IMediaBackend
{
    public const string VideoType = "video/x-mwe-test";
    public const string AudioType = "audio/x-mwe-test";

    private readonly List<TestMediaPlayer> _players = [];
    private readonly List<TestSegmentPlayer> _segmentPlayers = [];
    private readonly List<TestAudioOutput> _audioOutputs = [];

    /// <summary>
    /// If set, every player fails on load as if the operating system's player lacked this codec plugin (#1203: the simulated
    /// error of the missing-plugin hint).
    /// </summary>
    public MediaMissingPlugin? MissingPlugin { get; set; }

    /// <summary>Every player created so far, oldest first.</summary>
    public IReadOnlyList<TestMediaPlayer> Players
    {
        get
        {
            lock (_players)
            {
                return [.. _players];
            }
        }
    }

    public MediaSupport CanPlayType(string mimeType)
    {
        var type = mimeType.Split(';')[0].Trim().ToLowerInvariant();
        return type switch
        {
            VideoType or AudioType => MediaSupport.Probably,
            "video/mp4" => MediaSupport.Maybe,
            _ => MediaSupport.No,
        };
    }

    public IMediaPlayer CreatePlayer(IMediaByteSource source, IVideoFrameSink frames)
    {
        var player = new TestMediaPlayer(source, frames, MissingPlugin);
        lock (_players)
        {
            _players.Add(player);
        }

        return player;
    }

    /// <summary>The segment mode (#1205): <see cref="VideoType"/> and <see cref="AudioType"/> segments, and "video/mp4" (maybe).</summary>
    public MediaSupport CanPlaySegments(string mimeType) => CanPlayType(mimeType);

    public IMediaSegmentPlayer CreateSegmentPlayer(IVideoFrameSink frames)
    {
        var player = new TestSegmentPlayer(this, frames);
        lock (_players)
        {
            _segmentPlayers.Add(player);
        }

        return player;
    }

    /// <summary>
    /// The audio output of #1509: a test sink that keeps every sample it takes, in order (<see cref="TestAudioOutput"/>).
    /// <see cref="AudioOutputPlaysAtOnce"/> sets whether it plays what it takes at once (a device that keeps up) or only when
    /// the test says so.
    /// </summary>
    public IAudioOutput? CreateAudioOutput()
    {
        var output = new TestAudioOutput(AudioOutputCapacity) { PlaysAtOnce = AudioOutputPlaysAtOnce };
        lock (_players)
        {
            _audioOutputs.Add(output);
        }

        return output;
    }

    /// <summary>decodeAudioData's files (#1510): what <see cref="Decoder"/> makes of them; null (not decoded) without one.</summary>
    public DecodedAudio? DecodeAudio(byte[] file, int sampleRate) => Decoder?.Invoke(file, sampleRate);

    /// <summary>The decoding of <see cref="DecodeAudio"/>: the file and the wanted rate to the decoded samples, or null.</summary>
    public Func<byte[], int, DecodedAudio?>? Decoder { get; set; }

    /// <summary>The frames the audio outputs created from now on buffer.</summary>
    public int AudioOutputCapacity { get; set; } = 4096;

    /// <summary>Whether the audio outputs created from now on play what they take at once.</summary>
    public bool AudioOutputPlaysAtOnce { get; set; }

    /// <summary>Every audio output created so far, oldest first.</summary>
    public IReadOnlyList<TestAudioOutput> AudioOutputs
    {
        get
        {
            lock (_players)
            {
                return [.. _audioOutputs];
            }
        }
    }

    /// <summary>Every segment player created so far, oldest first.</summary>
    public IReadOnlyList<TestSegmentPlayer> SegmentPlayers
    {
        get
        {
            lock (_players)
            {
                return [.. _segmentPlayers];
            }
        }
    }

    /// <summary>The initialization segment of the segment mode: the video size.</summary>
    public static byte[] InitSegment(int width, int height) =>
        Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"MWEINIT {width} {height}\n"));

    /// <summary>A media segment of the segment mode: from <paramref name="start"/> to <paramref name="end"/> seconds.</summary>
    public static byte[] MediaSegment(double start, double end) =>
        Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"MWESEG {start} {end}\n"));

    /// <summary>The bytes of a test resource.</summary>
    public static byte[] CreateResource(int width, int height, double seconds, int padding = 4096)
    {
        var header = Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"MWETEST {width} {height} {seconds}\n"));
        var bytes = new byte[header.Length + padding];
        header.CopyTo(bytes, 0);
        return bytes;
    }

    /// <summary>The colour (B, G, R) of the frame at <paramref name="time"/>.</summary>
    public static (byte B, byte G, byte R) ColorAt(double time) => ((byte)(time * 40 % 256), 128, 200);
}

/// <summary>A player of <see cref="TestMediaBackend"/>.</summary>
public sealed class TestMediaPlayer : IMediaPlayer
{
    private readonly IMediaByteSource _source;
    private readonly IVideoFrameSink _frames;
    private readonly MediaMissingPlugin? _missingPlugin;
    private readonly Lock _lock = new();
    private volatile MediaPlayerState _state = MediaPlayerState.Opening;
    private double _duration = double.NaN;
    private double _time;
    private MediaSize _size;
    private double _bufferedEnd;

    internal TestMediaPlayer(IMediaByteSource source, IVideoFrameSink frames, MediaMissingPlugin? missingPlugin = null)
    {
        _source = source;
        _frames = frames;
        _missingPlugin = missingPlugin;
    }

    /// <summary>Completes when the resource was opened (or failed).</summary>
    public Task Opened { get; private set; } = Task.CompletedTask;

    public double Rate { get; set; } = 1;

    public double Volume { get; set; } = 1;

    public bool Muted { get; set; }

    public MediaPlayerState State => _state;

    public double Duration { get { lock (_lock) { return _duration; } } }

    public double CurrentTime { get { lock (_lock) { return _time; } } }

    public IReadOnlyList<MediaTimeRange> Buffered
    {
        get
        {
            lock (_lock)
            {
                return _bufferedEnd > 0 ? [new MediaTimeRange(0, _bufferedEnd)] : [];
            }
        }
    }

    public MediaSize VideoSize { get { lock (_lock) { return _size; } } }

    /// <summary>The (offset, length) of every read of the byte source, in order.</summary>
    public List<(long Offset, int Length)> Reads { get; } = [];

    /// <summary>The calls the engine made (Play, Pause, Seek 1.5, ...), in order.</summary>
    public List<string> Calls { get; } = [];

    public bool Disposed { get; private set; }

    /// <summary>Where the engine wants the player's sound instead of the device (<see cref="SetAudioSink"/>, #1511); the test writes it.</summary>
    public IAudioSampleSink? AudioSink { get; private set; }

    public event EventHandler<MediaPlayerEvent>? EventRaised;

    public void SetAudioSink(IAudioSampleSink? samples) => AudioSink = samples;

    public void Load() => Opened = Task.Run(OpenAsync);

    public void Play()
    {
        Calls.Add("Play");
        if (_state is MediaPlayerState.Paused or MediaPlayerState.Ended)
        {
            _state = MediaPlayerState.Playing;
        }
    }

    public void Pause()
    {
        Calls.Add("Pause");
        if (_state == MediaPlayerState.Playing)
        {
            _state = MediaPlayerState.Paused;
        }
    }

    public void Seek(double seconds)
    {
        Calls.Add(string.Create(CultureInfo.InvariantCulture, $"Seek {seconds}"));
        lock (_lock)
        {
            _time = Math.Clamp(seconds, 0, double.IsNaN(_duration) ? 0 : _duration);
        }

        if (_state == MediaPlayerState.Ended)
        {
            _state = MediaPlayerState.Paused;
        }

        PresentFrame();
        Raise(MediaPlayerEventKind.SeekCompleted);
    }

    /// <summary>A playing player moves on by <paramref name="seconds"/> times the rate: a frame, a time update, and at the end Ended.</summary>
    public void Advance(double seconds)
    {
        if (_state != MediaPlayerState.Playing)
        {
            return;
        }

        bool ended;
        lock (_lock)
        {
            _time = Math.Min(_duration, _time + seconds * Rate);
            ended = _time >= _duration;
        }

        PresentFrame();
        Raise(MediaPlayerEventKind.TimeUpdate);
        if (ended)
        {
            _state = MediaPlayerState.Ended;
            Raise(MediaPlayerEventKind.Ended);
        }
    }

    public void Dispose() => Disposed = true;

    private async Task OpenAsync()
    {
        try
        {
            var header = new byte[64];
            var read = await ReadAsync(0, header);
            if (_missingPlugin is { } missing)
            {
                _state = MediaPlayerState.Failed;
                Raise(new MediaPlayerEvent(MediaPlayerEventKind.Error)
                {
                    ErrorKind = MediaErrorKind.SourceNotSupported,
                    Message = "Your GStreamer installation is missing a plug-in.",
                    MissingPlugin = missing,
                });
                return;
            }

            var text = Encoding.ASCII.GetString(header, 0, read);
            var end = text.IndexOf('\n');
            var parts = (end < 0 ? string.Empty : text[..end]).Split(' ');
            if (parts.Length != 4 || parts[0] != "MWETEST")
            {
                _state = MediaPlayerState.Failed;
                Raise(new MediaPlayerEvent(MediaPlayerEventKind.Error) { ErrorKind = MediaErrorKind.SourceNotSupported, Message = "Not a test resource." });
                return;
            }

            // The "index" at the end of the resource: a second, ranged read.
            if (_source.Length is { } length && length > read)
            {
                await ReadAsync(Math.Max(read, length - 16), new byte[16]);
            }

            lock (_lock)
            {
                _size = new MediaSize(int.Parse(parts[1], CultureInfo.InvariantCulture), int.Parse(parts[2], CultureInfo.InvariantCulture));
                _duration = double.Parse(parts[3], CultureInfo.InvariantCulture);
                _bufferedEnd = _duration;
            }

            _state = MediaPlayerState.Paused;
            Raise(MediaPlayerEventKind.DurationChanged);
            Raise(MediaPlayerEventKind.MetadataLoaded);
            PresentFrame();
            Raise(MediaPlayerEventKind.FirstFrameLoaded);
            Raise(MediaPlayerEventKind.Progress);
            Raise(MediaPlayerEventKind.CanPlay);
            Raise(MediaPlayerEventKind.CanPlayThrough);
        }
        catch (IOException exception)
        {
            _state = MediaPlayerState.Failed;
            Raise(new MediaPlayerEvent(MediaPlayerEventKind.Error) { ErrorKind = MediaErrorKind.Network, Message = exception.Message });
        }
    }

    private async Task<int> ReadAsync(long offset, byte[] buffer)
    {
        lock (Reads)
        {
            Reads.Add((offset, buffer.Length));
        }

        var total = 0;
        while (total < buffer.Length)
        {
            var read = await _source.ReadAsync(offset + total, buffer.AsMemory(total), CancellationToken.None);
            if (read == 0)
            {
                break;
            }

            total += read;
        }

        return total;
    }

    private void PresentFrame()
    {
        var size = VideoSize;
        if (size.Width <= 0 || size.Height <= 0)
        {
            return;
        }

        var time = CurrentTime;
        var (b, g, r) = TestMediaBackend.ColorAt(time);
        var pixels = new byte[size.Width * size.Height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = b;
            pixels[i + 1] = g;
            pixels[i + 2] = r;
            pixels[i + 3] = 255;
        }

        _frames.Present(new VideoFrame(size.Width, size.Height, size.Width * 4, pixels, time));
    }

    private void Raise(MediaPlayerEventKind kind) => Raise(new MediaPlayerEvent(kind));

    private void Raise(MediaPlayerEvent @event) => EventRaised?.Invoke(this, @event);
}

/// <summary>A byte source over an array, recording every read (the contract tests' source).</summary>
public sealed class MemoryMediaByteSource(byte[] bytes, string? mimeType = null) : IMediaByteSource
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

/// <summary>A frame sink that keeps the last frame (the contract tests' sink).</summary>
public sealed class RecordingFrameSink : IVideoFrameSink
{
    private int _count;

    public VideoFrame? Last { get; private set; }

    public int Count => _count;

    public MediaSurfaceHandle? Surface { get; private set; }

    public void Present(VideoFrame frame)
    {
        Last = frame with { Pixels = frame.Pixels.ToArray() };
        Interlocked.Increment(ref _count);
    }

    public void PresentSurface(MediaSurfaceHandle surface) => Surface = surface;
}

/// <summary>
/// The segment mode of <see cref="TestMediaBackend"/> (#1205): segments of <see cref="TestMediaBackend.VideoType"/> are text
/// lines, "MWEINIT &lt;width&gt; &lt;height&gt;" (the initialization segment) and "MWESEG &lt;start&gt; &lt;end&gt;" (a media
/// segment), each ended by '\n' (<see cref="TestMediaBackend.InitSegment"/>, <see cref="TestMediaBackend.MediaSegment"/>). As
/// the byte-source player, time does not run on its own: <see cref="Advance"/> moves a playing player on within the buffered
/// ranges; at their end it waits, or ends after <see cref="EndOfStream"/>.
/// </summary>
public sealed class TestSegmentPlayer : IMediaSegmentPlayer
{
    private readonly TestMediaBackend _backend;
    private readonly IVideoFrameSink _frames;
    private readonly Lock _lock = new();
    private readonly List<TestTrackBuffer> _tracks = [];
    private MediaPlayerState _state = MediaPlayerState.Opening;
    private bool _loaded;
    private bool _metadata;
    private bool _canPlay;
    private bool _ended;
    private bool _seekPending;
    private double _setDuration = double.NaN;
    private double _duration = double.NaN;
    private double _time;
    private MediaSize _size;

    internal TestSegmentPlayer(TestMediaBackend backend, IVideoFrameSink frames)
    {
        _backend = backend;
        _frames = frames;
    }

    public double Rate { get; set; } = 1;

    public double Volume { get; set; } = 1;

    public bool Muted { get; set; }

    public MediaPlayerState State { get { lock (_lock) { return _state; } } }

    public double Duration { get { lock (_lock) { return _duration; } } }

    public double CurrentTime { get { lock (_lock) { return _time; } } }

    public MediaSize VideoSize { get { lock (_lock) { return _size; } } }

    public IReadOnlyList<MediaTimeRange> Buffered { get { lock (_lock) { return BufferedLocked(); } } }

    /// <summary>The calls the engine made (Play, Pause, Seek 1.5, EndOfStream, Duration 4, ...), in order.</summary>
    public List<string> Calls { get; } = [];

    public IReadOnlyList<TestTrackBuffer> Tracks { get { lock (_lock) { return [.. _tracks]; } } }

    public bool Disposed { get; private set; }

    public event EventHandler<MediaPlayerEvent>? EventRaised;

    public IMediaTrackBuffer AddTrack(string mimeType)
    {
        if (_backend.CanPlaySegments(mimeType) == MediaSupport.No)
        {
            throw new NotSupportedException($"Segments of type '{mimeType}' are not supported.");
        }

        var track = new TestTrackBuffer(this, mimeType);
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
            _tracks.Remove((TestTrackBuffer)track);
        }

        Changed();
    }

    public void SetDuration(double seconds)
    {
        Calls.Add(string.Create(CultureInfo.InvariantCulture, $"Duration {seconds}"));
        lock (_lock)
        {
            _setDuration = seconds;
        }

        Changed();
    }

    public void EndOfStream()
    {
        Calls.Add("EndOfStream");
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
        Calls.Add("Play");
        lock (_lock)
        {
            if (_state is MediaPlayerState.Paused or MediaPlayerState.Ended)
            {
                if (_state == MediaPlayerState.Ended)
                {
                    _time = 0;
                }

                _state = MediaPlayerState.Playing;
            }
        }
    }

    public void Pause()
    {
        Calls.Add("Pause");
        lock (_lock)
        {
            if (_state == MediaPlayerState.Playing)
            {
                _state = MediaPlayerState.Paused;
            }
        }
    }

    public void Seek(double seconds)
    {
        Calls.Add(string.Create(CultureInfo.InvariantCulture, $"Seek {seconds}"));
        bool buffered;
        lock (_lock)
        {
            _time = Math.Clamp(seconds, 0, double.IsNaN(_duration) ? Math.Max(0, seconds) : _duration);
            if (_state == MediaPlayerState.Ended)
            {
                _state = MediaPlayerState.Paused;
            }

            buffered = Covers(_time);
            _seekPending = !buffered;
        }

        if (buffered)
        {
            PresentFrame();
            Raise(MediaPlayerEventKind.SeekCompleted);
        }
        else
        {
            Raise(MediaPlayerEventKind.Waiting);
        }
    }

    /// <summary>
    /// A playing player moves on by <paramref name="seconds"/> times the rate, up to the end of the buffered range it is in: a
    /// frame and a time update; there Ended after <see cref="EndOfStream"/>, else Waiting.
    /// </summary>
    public void Advance(double seconds)
    {
        var ended = false;
        var waiting = false;
        lock (_lock)
        {
            if (_state != MediaPlayerState.Playing || !Covers(_time))
            {
                return;
            }

            var range = BufferedLocked().First(r => _time >= r.Start && _time < r.End);
            _time = Math.Min(range.End, _time + seconds * Rate);
            if (_time >= range.End)
            {
                ended = _ended && range.End >= _duration;
                waiting = !ended;
                if (ended)
                {
                    _state = MediaPlayerState.Ended;
                }
            }
        }

        PresentFrame();
        Raise(MediaPlayerEventKind.TimeUpdate);
        if (ended)
        {
            Raise(MediaPlayerEventKind.Ended);
        }
        else if (waiting)
        {
            Raise(MediaPlayerEventKind.Waiting);
        }
    }

    public void Dispose() => Disposed = true;

    internal void Changed(bool appended = false)
    {
        var events = new List<MediaPlayerEventKind>();
        var frame = false;
        lock (_lock)
        {
            // An append after the end of the stream opens it again.
            _ended &= !appended;
            if (_tracks.Count == 0 || !_tracks.All(t => t.Size is not null))
            {
                return;
            }

            var buffered = BufferedLocked();
            var end = buffered.Count > 0 ? buffered[^1].End : 0;
            var duration = !double.IsNaN(_setDuration) ? _setDuration : double.PositiveInfinity;
            if (_ended && end > 0 || end > duration)
            {
                duration = end;
            }

            if (!duration.Equals(_duration))
            {
                _duration = duration;
                events.Add(MediaPlayerEventKind.DurationChanged);
            }

            if (!_loaded)
            {
                return;
            }

            if (!_metadata)
            {
                _metadata = true;
                _size = _tracks[0].Size!.Value;
                _state = MediaPlayerState.Paused;
                events.Add(MediaPlayerEventKind.MetadataLoaded);
            }

            if (buffered.Count > 0)
            {
                events.Add(MediaPlayerEventKind.Progress);
            }

            if (!_canPlay && Covers(_time))
            {
                _canPlay = true;
                frame = true;
                events.AddRange([MediaPlayerEventKind.FirstFrameLoaded, MediaPlayerEventKind.CanPlay]);
            }

            if (_seekPending && Covers(_time))
            {
                _seekPending = false;
                frame = true;
                events.Add(MediaPlayerEventKind.SeekCompleted);
            }
        }

        foreach (var kind in events)
        {
            if (kind is MediaPlayerEventKind.FirstFrameLoaded or MediaPlayerEventKind.SeekCompleted && frame)
            {
                PresentFrame();
                frame = false;
            }

            Raise(kind);
        }
    }

    private bool Covers(double time) => BufferedLocked().Any(r => time >= r.Start && time < r.End);

    private List<MediaTimeRange> BufferedLocked()
    {
        if (_tracks.Count == 0)
        {
            return [];
        }

        var result = _tracks[0].Ranges();
        foreach (var track in _tracks.Skip(1))
        {
            var other = track.Ranges();
            result = [.. result.SelectMany(a => other.Select(b => new MediaTimeRange(Math.Max(a.Start, b.Start), Math.Min(a.End, b.End))))
                .Where(r => r.End > r.Start)];
        }

        return result;
    }

    private void PresentFrame()
    {
        var size = VideoSize;
        if (size.Width <= 0 || size.Height <= 0)
        {
            return;
        }

        var time = CurrentTime;
        var (b, g, r) = TestMediaBackend.ColorAt(time);
        var pixels = new byte[size.Width * size.Height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = b;
            pixels[i + 1] = g;
            pixels[i + 2] = r;
            pixels[i + 3] = 255;
        }

        _frames.Present(new VideoFrame(size.Width, size.Height, size.Width * 4, pixels, time));
    }

    private void Raise(MediaPlayerEventKind kind) => EventRaised?.Invoke(this, new MediaPlayerEvent(kind));
}

/// <summary>A track buffer of <see cref="TestSegmentPlayer"/>: its lines parsed as they complete.</summary>
public sealed class TestTrackBuffer : IMediaTrackBuffer
{
    private readonly TestSegmentPlayer _owner;
    private readonly List<MediaTimeRange> _segments = [];
    private string _pending = string.Empty;

    internal TestTrackBuffer(TestSegmentPlayer owner, string mimeType)
    {
        _owner = owner;
        MimeType = mimeType;
    }

    public string MimeType { get; }

    public double TimestampOffset { get; set; }

    /// <summary>The video size of the initialization segment; null before it.</summary>
    public MediaSize? Size { get; private set; }

    public IReadOnlyList<MediaTimeRange> Buffered => Ranges();

    public Task AppendAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            _pending = string.Empty;
            return Task.FromCanceled(cancellationToken);
        }

        _pending += Encoding.ASCII.GetString(bytes.Span);
        int end;
        while ((end = _pending.IndexOf('\n')) >= 0)
        {
            var parts = _pending[..end].Split(' ');
            _pending = _pending[(end + 1)..];
            if (parts is ["MWEINIT", var width, var height])
            {
                Size = new MediaSize(int.Parse(width, CultureInfo.InvariantCulture), int.Parse(height, CultureInfo.InvariantCulture));
            }
            else if (parts is ["MWESEG", var from, var to] && Size is not null)
            {
                var start = double.Parse(from, CultureInfo.InvariantCulture) + TimestampOffset;
                var stop = double.Parse(to, CultureInfo.InvariantCulture) + TimestampOffset;
                _segments.RemoveAll(s => s.Start < stop && s.End > start);
                _segments.Add(new MediaTimeRange(start, stop));
            }
            else
            {
                _pending = string.Empty;
                return Task.FromException(new InvalidDataException("Not a test segment."));
            }
        }

        _owner.Changed(appended: true);
        return Task.CompletedTask;
    }

    public void ResetParser() => _pending = string.Empty;

    public Task RemoveAsync(double start, double end, CancellationToken cancellationToken)
    {
        var kept = new List<MediaTimeRange>();
        foreach (var segment in _segments)
        {
            if (segment.Start < start)
            {
                kept.Add(new MediaTimeRange(segment.Start, Math.Min(segment.End, start)));
            }

            if (segment.End > end)
            {
                kept.Add(new MediaTimeRange(Math.Max(segment.Start, end), segment.End));
            }
        }

        _segments.Clear();
        _segments.AddRange(kept);
        _owner.Changed();
        return Task.CompletedTask;
    }

    internal List<MediaTimeRange> Ranges()
    {
        var ranges = new List<MediaTimeRange>();
        foreach (var segment in _segments.OrderBy(s => s.Start))
        {
            if (ranges.Count > 0 && segment.Start <= ranges[^1].End + 1e-9)
            {
                ranges[^1] = new MediaTimeRange(ranges[^1].Start, Math.Max(ranges[^1].End, segment.End));
            }
            else
            {
                ranges.Add(segment);
            }
        }

        return ranges;
    }
}
