using System.Runtime.InteropServices;

namespace ManagedWebEngine.Media.GStreamer;

/// <summary>
/// One opened capture device (#1505): a pipeline of the device's source element and the converting bin to the appsink, pulled
/// on a thread of its own. The thread also watches the pipeline's bus: an error or the end of the stream (the device went or
/// failed) ends the stream with <see cref="Ended"/>; so does <see cref="Fail"/>, when the device monitor reports the device
/// gone. <see cref="Stop"/> ends it without. Either way the pipeline goes to NULL on that thread, which frees the device.
/// </summary>
internal sealed unsafe class GStreamerCaptureStream(string deviceId, GStreamerCaptureStream.Deliver deliver, Action<GStreamerCaptureStream> closed)
    : ICaptureStream
{
    /// <summary>Hands one sample of the appsink on (the sample stays owned by the caller).</summary>
    public delegate void Deliver(nint sample);

    private const ulong PullNanoseconds = 100_000_000;
    private const double NanosecondsPerSecond = 1e9;

    private nint _pipeline;
    private nint _sink;
    private nint _bus;
    private Thread? _thread;
    private volatile bool _stopping;
    private volatile string? _failure;
    private readonly Lock _lock = new();
    private EventHandler<CaptureEndedEventArgs>? _ended;
    private CaptureEndedEventArgs? _endedWith;

    public string DeviceId => deviceId;

    /// <summary>A handler added after the stream ended hears it at once, so an end right after the start is never missed.</summary>
    public event EventHandler<CaptureEndedEventArgs>? Ended
    {
        add
        {
            CaptureEndedEventArgs? already;
            lock (_lock)
            {
                already = _endedWith;
                if (already is null)
                {
                    _ended += value;
                }
            }

            if (already is not null)
            {
                value?.Invoke(this, already);
            }
        }
        remove
        {
            lock (_lock)
            {
                _ended -= value;
            }
        }
    }

    /// <summary>Builds the pipeline from <paramref name="source"/> (a floating element) and <paramref name="tail"/>, and starts it.</summary>
    public void Start(nint source, string tail)
    {
        var bin = Native.gst_parse_bin_from_description(tail, 1, out var error);
        if (bin == 0)
        {
            Native.gst_object_unref(source);
            closed(this);
            throw new IOException($"GStreamer could not build the capture pipeline: {Native.TakeError(error).Message}");
        }

        Native.TakeError(error);
        _pipeline = Native.gst_pipeline_new(null);
        Native.gst_bin_add(_pipeline, source);
        Native.gst_bin_add(_pipeline, bin);
        _sink = Native.gst_bin_get_by_name(_pipeline, "sink");
        _bus = Native.gst_element_get_bus(_pipeline);
        if (Native.gst_element_link(source, bin) == 0)
        {
            _failure = "The device delivers no format the capture pipeline takes.";
        }
        else
        {
            // A failure to start posts its error on the bus, where the thread finds it.
            Native.gst_element_set_state(_pipeline, Native.StatePlaying);
        }

        _thread = new Thread(Run) { IsBackground = true, Name = $"GStreamer capture {deviceId}" };
        _thread.Start();
    }

    public void Stop()
    {
        _stopping = true;
        if (_thread is { } thread && thread != Thread.CurrentThread)
        {
            thread.Join();
        }
    }

    public void Dispose() => Stop();

    /// <summary>Ends the stream with <paramref name="message"/> (the device is gone); does nothing after <see cref="Stop"/>.</summary>
    public void Fail(string message) => _failure ??= message;

    private void Run()
    {
        try
        {
            while (!_stopping && _failure is null)
            {
                var sample = Native.gst_app_sink_try_pull_sample(_sink, PullNanoseconds);
                if (sample != 0)
                {
                    try
                    {
                        deliver(sample);
                    }
                    finally
                    {
                        Native.gst_mini_object_unref(sample);
                    }
                }

                var message = Native.gst_bus_pop_filtered(_bus, Native.MessageError | Native.MessageEos);
                if (message != 0)
                {
                    var type = Marshal.ReadInt32(message, Native.MessageTypeOffset);
                    if (type == Native.MessageError)
                    {
                        Native.gst_message_parse_error(message, out var error, out var debug);
                        Native.g_free(debug);
                        _failure ??= $"The device failed: {Native.TakeError(error).Message}";
                    }
                    else
                    {
                        _failure ??= "The device stopped delivering.";
                    }

                    Native.gst_mini_object_unref(message);
                }
                else if (sample == 0 && Native.gst_app_sink_is_eos(_sink) != 0)
                {
                    _failure ??= "The device stopped delivering.";
                }
            }
        }
        catch (Exception exception)
        {
            // The sink threw: the stream ends with its message, as a failed device.
            _failure ??= exception.Message;
        }
        finally
        {
            Native.gst_element_set_state(_pipeline, Native.StateNull);
            Native.gst_object_unref(_bus);
            Native.gst_object_unref(_sink);
            Native.gst_object_unref(_pipeline);
            closed(this);
        }

        if (!_stopping && _failure is { } failure)
        {
            EventHandler<CaptureEndedEventArgs>? handlers;
            var ended = new CaptureEndedEventArgs(failure);
            lock (_lock)
            {
                _endedWith = ended;
                handlers = _ended;
                _ended = null;
            }

            handlers?.Invoke(this, ended);
        }
    }

    /// <summary>
    /// Limits the frames that leave <paramref name="source"/> (an element with a src pad) to <paramref name="maxFrameRate"/>
    /// by their presentation times (#1514): a probe on the pad drops the others before anything converts them. A buffer
    /// without a time passes, so a source without timestamps is not frozen at its first frame.
    /// </summary>
    public static void LimitFrameRate(nint source, double maxFrameRate)
    {
        var pad = Native.gst_element_get_static_pad(source, "src");
        if (pad == 0)
        {
            throw new IOException("The screen source has no src pad.");
        }

        var limit = GCHandle.ToIntPtr(GCHandle.Alloc(new ScreenFrameLimit(maxFrameRate)));
        Native.gst_pad_add_probe(pad, Native.PadProbeTypeBuffer, (nint)(delegate* unmanaged<nint, nint, nint, int>)&OnSourceBuffer, limit,
            (nint)(delegate* unmanaged<nint, void>)&FreeLimit);
        Native.gst_object_unref(pad);
    }

    // The streaming thread of the source, one buffer after the other: GstPadProbeInfo's data is the buffer.
    [UnmanagedCallersOnly]
    private static int OnSourceBuffer(nint pad, nint info, nint limit)
    {
        var buffer = Marshal.ReadIntPtr(info, Native.PadProbeInfoDataOffset);
        var pts = buffer == 0 ? -1 : Marshal.ReadInt64(buffer, Native.BufferPtsOffset);
        return pts < 0 || ((ScreenFrameLimit)GCHandle.FromIntPtr(limit).Target!).Pass(pts / NanosecondsPerSecond)
            ? Native.PadProbeOk : Native.PadProbeDrop;
    }

    [UnmanagedCallersOnly]
    private static void FreeLimit(nint limit) => GCHandle.FromIntPtr(limit).Free();

    /// <summary>A sample of the video pipeline (BGRA, the caps' size) to <paramref name="frames"/>.</summary>
    public static void PresentFrame(nint sample, IVideoFrameSink frames)
    {
        var structure = Native.gst_caps_get_structure(Native.gst_sample_get_caps(sample), 0);
        if (Native.gst_structure_get_int(structure, "width", out var width) == 0 || Native.gst_structure_get_int(structure, "height", out var height) == 0)
        {
            return;
        }

        var stride = width * 4;
        var pixels = Map(sample, data => data.ToArray(), stride * height);
        if (pixels is not null)
        {
            frames.Present(new VideoFrame(width, height, stride, pixels, Time(sample)));
        }
    }

    /// <summary>A sample of the audio pipeline (interleaved F32LE, the rate and channels of <paramref name="settings"/>) to <paramref name="samples"/>.</summary>
    public static void WriteSamples(nint sample, AudioCaptureSettings settings, IAudioSampleSink samples)
    {
        var block = Map(sample, data => MemoryMarshal.Cast<byte, float>(data).ToArray(), 0);
        if (block is { Length: > 0 })
        {
            samples.Write(new AudioSamples(settings.SampleRate, settings.Channels, block, Time(sample)));
        }
    }

    // The bytes of the sample's buffer, at least minimum of them, read by copy; null when the buffer does not map or is short.
    private static T? Map<T>(nint sample, Func<ReadOnlySpan<byte>, T> copy, int minimum) where T : class
    {
        var buffer = Native.gst_sample_get_buffer(sample);
        var info = stackalloc byte[Native.MapInfoSize + 16];
        if (buffer == 0 || Native.gst_buffer_map(buffer, info, Native.MapRead) == 0)
        {
            return null;
        }

        try
        {
            var data = *(byte**)(info + Native.MapInfoDataOffset);
            var size = (long)*(nuint*)(info + Native.MapInfoSizeOffset);
            return size < minimum || size > int.MaxValue ? null : copy(new ReadOnlySpan<byte>(data, minimum > 0 ? minimum : (int)size));
        }
        finally
        {
            Native.gst_buffer_unmap(buffer, info);
        }
    }

    private static double Time(nint sample)
    {
        var pts = Marshal.ReadInt64(Native.gst_sample_get_buffer(sample), Native.BufferPtsOffset);
        return pts < 0 ? 0 : pts / NanosecondsPerSecond;
    }
}

/// <summary>
/// The frame rate limit of a screen stream (#1514): a frame passes when its presentation time reaches the next slot of the
/// highest rate, else it is dropped (none is repeated). By the frames' own times, so a source of a variable rate (a PipeWire
/// stream sends a frame only when the screen changed) is limited the same; a frame up to a tenth of an interval early still
/// takes its slot, so a source at exactly the limit loses none to jitter. A dropped frame may be the screen's last state
/// before it rests: the source then sends it again (pipewiresrc's keepalive), and that repeat passes, whether it comes with
/// a new time (at its slot) or with the old one (as a repeat of the dropped frame), so the stream never stays behind the
/// screen.
/// </summary>
internal sealed class ScreenFrameLimit(double maxFrameRate)
{
    private readonly double _interval = 1 / maxFrameRate;
    private double? _next;
    private double? _dropped;
    private double? _passed;

    /// <summary>Whether the frame of <paramref name="time"/> (seconds) passes.</summary>
    public bool Pass(double time)
    {
        // A repeat of a frame that passed (its time or an older one) shows nothing new.
        if (time <= _passed)
        {
            return false;
        }

        // The repeat of the last frame dropped (its time or an older one): the latest state, which nobody has seen yet.
        if (_dropped is { } dropped && time <= dropped)
        {
            (_dropped, _passed) = (null, dropped);
            return true;
        }

        if (_next is { } next && time < next - _interval / 10)
        {
            _dropped = time;
            return false;
        }

        // After a pause of the source the slots start again at this frame, so the frames after it do not come in a burst.
        _next = _next is { } slot && time - slot < _interval ? slot + _interval : time + _interval;
        (_dropped, _passed) = (null, time);
        return true;
    }
}
