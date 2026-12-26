using System.Runtime.InteropServices;

namespace ManagedWebEngine.Media.GStreamer;

/// <summary>
/// The engine's own sound on GStreamer (#1509): <c>appsrc ! audioconvert ! audioresample ! autoaudiosink</c> (PipeWire,
/// PulseAudio or ALSA, whichever the system ranks first). Every write is one timestamped buffer of F32LE frames; at most
/// <see cref="BufferSeconds"/> of frames wait in the pipeline, the rest is refused, so <see cref="Write"/> never blocks.
/// The clock is the pipeline's position (what the sink has played), kept from going back; the latency is the frames still
/// queued plus the pipeline's own latency (the sink's device buffer). A bus thread turns an error into the Error event and a
/// changed latency (the sound server moved the stream to another device) into DeviceChanged.
/// </summary>
internal sealed unsafe class GStreamerAudioOutput(string sink) : IAudioOutput
{
    /// <summary>The most sound that waits in the pipeline, in seconds.</summary>
    public const double BufferSeconds = 0.1;

    private readonly Lock _lock = new();
    private AudioOutputFormat _format;
    private AudioOutputState _state;
    private nint _pipeline;
    private nint _source;
    private Thread? _bus;
    private CancellationTokenSource? _busStop;
    private long _written;
    private long _played;
    private double _deviceLatency;

    public event EventHandler<AudioOutputEvent>? EventRaised;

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
                return UpdatePlayed();
            }
        }
    }

    public int WritableFrames
    {
        get
        {
            lock (_lock)
            {
                return Writable();
            }
        }
    }

    public double Latency
    {
        get
        {
            lock (_lock)
            {
                return _format.SampleRate == 0 ? 0 : (double)(_written - UpdatePlayed()) / _format.SampleRate + _deviceLatency;
            }
        }
    }

    public void Open(AudioOutputFormat format)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(format.SampleRate, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(format.Channels, 1);
        Stop();
        string? failure = null;
        lock (_lock)
        {
            _format = format;
            (_written, _played, _deviceLatency) = (0, 0, 0);
            var description = $"appsrc name=src format=time caps=\"audio/x-raw,format=F32LE,layout=interleaved,rate={format.SampleRate}," +
                $"channels={format.Channels}\" ! audioconvert ! audioresample ! {sink}";
            _pipeline = Native.gst_parse_launch(description, out var error);
            if (error != 0)
            {
                failure = Native.TakeError(error).Message;
            }

            _source = _pipeline == 0 ? 0 : Native.gst_bin_get_by_name(_pipeline, "src");
            if (failure is not null || _pipeline == 0 || _source == 0 || Native.gst_element_set_state(_pipeline, Native.StatePlaying) == 0)
            {
                failure ??= "The audio pipeline could not start.";
                Release();
                _state = AudioOutputState.Failed;
            }
            else
            {
                _state = AudioOutputState.Playing;
                // Each pipeline has its own bus thread and stop: a handler on the old bus thread may open the output again.
                var stop = new CancellationTokenSource();
                (_busStop, _bus) = (stop, new Thread(() => WatchBus(_pipeline, stop.Token)) { IsBackground = true, Name = "GStreamer audio output bus" });
                _bus.Start();
            }
        }

        if (failure is not null)
        {
            EventRaised?.Invoke(this, new AudioOutputEvent(AudioOutputEventKind.Error) { Message = failure });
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

            var frames = Math.Min(samples.Length / _format.Channels, Writable());
            if (frames <= 0)
            {
                return 0;
            }

            var bytes = frames * _format.Channels * sizeof(float);
            var buffer = Native.gst_buffer_new_allocate(0, (nuint)bytes, 0);
            fixed (float* data = samples)
            {
                Native.gst_buffer_fill(buffer, 0, (byte*)data, (nuint)bytes);
            }

            Marshal.WriteInt64(buffer, Native.BufferPtsOffset, Nanoseconds(_written));
            Marshal.WriteInt64(buffer, Native.BufferDurationOffset, Nanoseconds(_written + frames) - Nanoseconds(_written));
            _written += frames;
            Native.gst_app_src_push_buffer(_source, buffer);
            return frames;
        }
    }

    public void Stop()
    {
        Thread? bus;
        lock (_lock)
        {
            _busStop?.Cancel();
            bus = _bus;
            (_bus, _busStop) = (null, null);
        }

        // A handler of an event on the bus thread itself may stop the output: that thread ends after the handler returns.
        if (bus is not null && bus != Thread.CurrentThread)
        {
            bus.Join();
        }

        lock (_lock)
        {
            Release();
            if (_state == AudioOutputState.Playing)
            {
                _state = AudioOutputState.Closed;
            }
        }
    }

    public void Dispose() => Stop();

    private int Writable() =>
        _state != AudioOutputState.Playing ? 0 : (int)Math.Max(0, (long)(_format.SampleRate * BufferSeconds) - (_written - UpdatePlayed()));

    // The pipeline's position as frames, never back and never past what was written.
    private long UpdatePlayed()
    {
        if (_pipeline != 0 && Native.gst_element_query_position(_pipeline, Native.FormatTime, out var position) != 0 && position > 0)
        {
            _played = Math.Clamp((long)((Int128)position * _format.SampleRate / 1_000_000_000), _played, _written);
        }

        return _played;
    }

    private long Nanoseconds(long frames) => (long)((Int128)frames * 1_000_000_000 / _format.SampleRate);

    private void Release()
    {
        if (_source != 0)
        {
            Native.gst_object_unref(_source);
            _source = 0;
        }

        if (_pipeline != 0)
        {
            Native.gst_element_set_state(_pipeline, Native.StateNull);
            Native.gst_object_unref(_pipeline);
            _pipeline = 0;
        }
    }

    // The pipeline's bus until Stop: an error fails the output, a new latency is measured and reported as DeviceChanged.
    private void WatchBus(nint pipeline, CancellationToken stop)
    {
        var bus = Native.gst_element_get_bus(pipeline);
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var message = Native.gst_bus_timed_pop(bus, 50_000_000);
                if (message == 0)
                {
                    continue;
                }

                var type = Marshal.ReadInt32(message, Native.MessageTypeOffset);
                AudioOutputEvent? raised = null;
                if (type == BusMessage.Error)
                {
                    Native.gst_message_parse_error(message, out var error, out var debug);
                    var text = Native.TakeError(error).Message;
                    Native.g_free(debug);
                    lock (_lock)
                    {
                        _state = AudioOutputState.Failed;
                    }

                    raised = new AudioOutputEvent(AudioOutputEventKind.Error) { Message = text };
                }
                else if (type == BusMessage.Latency)
                {
                    Native.gst_bin_recalculate_latency(pipeline);
                    raised = MeasureLatency(pipeline);
                }

                Native.gst_mini_object_unref(message);
                if (raised is not null)
                {
                    EventRaised?.Invoke(this, raised);
                }
            }
        }
        finally
        {
            Native.gst_object_unref(bus);
        }
    }

    // The pipeline's minimum latency (the sink's device buffer); DeviceChanged when it changed after the first measurement.
    private AudioOutputEvent? MeasureLatency(nint pipeline)
    {
        var query = Native.gst_query_new_latency();
        try
        {
            if (Native.gst_element_query(pipeline, query) == 0)
            {
                return null;
            }

            Native.gst_query_parse_latency(query, out _, out var minimum, out _);
            var seconds = minimum / 1e9;
            lock (_lock)
            {
                var changed = _deviceLatency != 0 && Math.Abs(_deviceLatency - seconds) > 1e-6;
                _deviceLatency = seconds;
                return changed ? new AudioOutputEvent(AudioOutputEventKind.DeviceChanged) : null;
            }
        }
        finally
        {
            Native.gst_mini_object_unref(query);
        }
    }
}
