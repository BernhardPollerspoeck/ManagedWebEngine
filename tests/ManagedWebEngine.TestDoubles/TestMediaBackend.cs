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

    public event EventHandler<MediaPlayerEvent>? EventRaised;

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
