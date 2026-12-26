using ManagedWebEngine.Media;

namespace ManagedWebEngine.TestDoubles;

/// <summary>
/// The test sink of the audio output contract (#1509): keeps every sample it takes, in order, and buffers at most
/// <paramref name="capacity"/> frames that are not played yet. The test plays them (<see cref="Play"/>), or with
/// <see cref="PlaysAtOnce"/> the sink plays what it takes at once, like a device that always keeps up. Its latency is the
/// buffered frames plus <see cref="DeviceLatency"/>. Thread-safe.
/// </summary>
public sealed class TestAudioOutput(int capacity = 4096) : IAudioOutput
{
    private readonly Lock _lock = new();
    private readonly List<float> _received = [];
    private AudioOutputFormat _format;
    private AudioOutputState _state;
    private long _played;
    private long _queued;
    private int _disposed;

    /// <summary>The device's own latency in seconds.</summary>
    public const double DeviceLatency = 0.01;

    public bool PlaysAtOnce { get; init; }

    public event EventHandler<AudioOutputEvent>? EventRaised;

    /// <summary>The format of the last <see cref="Open"/>.</summary>
    public AudioOutputFormat Format
    {
        get
        {
            lock (_lock)
            {
                return _format;
            }
        }
    }

    /// <summary>Every sample taken since the last <see cref="Open"/>, in order.</summary>
    public float[] Received
    {
        get
        {
            lock (_lock)
            {
                return [.. _received];
            }
        }
    }

    /// <summary>The number of frames taken since the last <see cref="Open"/>.</summary>
    public long ReceivedFrames
    {
        get
        {
            lock (_lock)
            {
                return _format.Channels == 0 ? 0 : _received.Count / _format.Channels;
            }
        }
    }

    public AudioOutputState State
    {
        get
        {
            lock (_lock)
            {
                return _state;
            }
        }
    }

    public long PlayedFrames
    {
        get
        {
            lock (_lock)
            {
                return _played;
            }
        }
    }

    public int WritableFrames
    {
        get
        {
            lock (_lock)
            {
                return _state == AudioOutputState.Playing ? (int)(capacity - _queued) : 0;
            }
        }
    }

    public double Latency
    {
        get
        {
            lock (_lock)
            {
                return _format.SampleRate == 0 ? DeviceLatency : (double)_queued / _format.SampleRate + DeviceLatency;
            }
        }
    }

    public void Open(AudioOutputFormat format)
    {
        lock (_lock)
        {
            _format = format;
            _received.Clear();
            (_played, _queued) = (0, 0);
            _state = AudioOutputState.Playing;
        }
    }

    public int Write(ReadOnlySpan<float> samples)
    {
        lock (_lock)
        {
            if (_state != AudioOutputState.Playing)
            {
                return 0;
            }

            var frames = (int)Math.Min(samples.Length / _format.Channels, capacity - _queued);
            foreach (var sample in samples[..(frames * _format.Channels)])
            {
                _received.Add(sample);
            }

            _queued += frames;
            if (PlaysAtOnce)
            {
                (_played, _queued) = (_played + _queued, 0);
            }

            return frames;
        }
    }

    /// <summary>The device plays up to <paramref name="frames"/> of the buffered frames.</summary>
    public void Play(long frames)
    {
        lock (_lock)
        {
            var played = Math.Min(frames, _queued);
            (_played, _queued) = (_played + played, _queued - played);
        }
    }

    /// <summary>The device fails: the state becomes Failed and an Error event follows.</summary>
    public void Fail(string message)
    {
        lock (_lock)
        {
            _state = AudioOutputState.Failed;
        }

        EventRaised?.Invoke(this, new AudioOutputEvent(AudioOutputEventKind.Error) { Message = message });
    }

    /// <summary>The system's default device changed.</summary>
    public void ChangeDevice() => EventRaised?.Invoke(this, new AudioOutputEvent(AudioOutputEventKind.DeviceChanged));

    public void Stop()
    {
        lock (_lock)
        {
            if (_state == AudioOutputState.Playing)
            {
                _state = AudioOutputState.Closed;
            }

            _queued = 0;
        }
    }

    /// <summary>Whether the output was disposed.</summary>
    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    public void Dispose()
    {
        Stop();
        Volatile.Write(ref _disposed, 1);
    }
}
