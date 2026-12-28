using System.Globalization;
using System.Runtime.InteropServices;

namespace ManagedWebEngine.Media.GStreamer;

/// <summary>
/// One playbin (#1203): its source is an appsrc ("appsrc://") that reads the engine's <see cref="IMediaByteSource"/> on
/// GStreamer's streaming thread, its video sink an appsink that hands BGRA frames to the <see cref="IVideoFrameSink"/>, audio
/// goes to playbin's default sink, or as PCM to the engine (an audio filter's probe, <see cref="SetAudioSink"/>). A thread of
/// its own reads the bus and maps the messages (<see cref="BusMessages"/>) to events; a timer reports the position while
/// playing.
/// </summary>
internal sealed unsafe class GStreamerPlayer : IMediaPlayer
{
    private const long NanosecondsPerSecond = 1_000_000_000;
    private const int ChunkSize = 64 * 1024;

    private readonly IMediaByteSource _source;
    private readonly IVideoFrameSink _frames;
    private readonly BusMessages _messages;
    private readonly Lock _lock = new();
    private readonly CancellationTokenSource _reads = new();
    private readonly GCHandle _self;
    private readonly nint _pipeline;
    private readonly nint _appsink;

    // The volume element of the audio filter (#1511): muted while the sound goes to an IAudioSampleSink instead of the device.
    private readonly nint _deviceVolume;
    private IAudioSampleSink? _audioSink;
    private Thread? _busThread;
    private Timer? _ticker;
    private volatile bool _disposed;
    private bool _failed;
    private MediaPlayerState _state = MediaPlayerState.Opening;
    private double _duration = double.NaN;
    private MediaSize _size;
    private double _rate = 1;
    private double _volume = 1;
    private bool _muted;
    private bool _seeking;
    private double _seekTarget;
    private double _lastTime;
    private long _readOffset;
    private byte[] _framePixels = [];

    public GStreamerPlayer(IMediaByteSource source, IVideoFrameSink frames, string installPage)
    {
        _source = source;
        _frames = frames;
        _messages = new BusMessages(installPage);
        _self = GCHandle.Alloc(this);
        _pipeline = Native.gst_element_factory_make("playbin", null);
        _appsink = Native.gst_element_factory_make("appsink", null);
        if (_pipeline == 0 || _appsink == 0)
        {
            return;
        }

        var caps = Native.gst_caps_from_string("video/x-raw,format=BGRA");
        Native.gst_app_sink_set_caps(_appsink, caps);
        Native.gst_mini_object_unref(caps);
        var sinkCallbacks = stackalloc nint[8];
        new Span<nint>(sinkCallbacks, 8).Clear();
        sinkCallbacks[1] = (nint)(delegate* unmanaged<nint, nint, int>)&OnNewPreroll;
        sinkCallbacks[2] = (nint)(delegate* unmanaged<nint, nint, int>)&OnNewSample;
        Native.gst_app_sink_set_callbacks(_appsink, sinkCallbacks, GCHandle.ToIntPtr(_self), 0);

        Native.gst_util_set_object_arg(_pipeline, "uri", "appsrc://");
        // playbin takes the floating reference of the appsink.
        Native.SetElementProperty(_pipeline, "video-sink", _appsink);

        // A MediaElementAudioSourceNode (#1511): the decoded sound as interleaved 32-bit float, seen by a probe before the
        // volume element that mutes the device while the engine takes the sound; playbin takes the filter's floating reference.
        var filter = Native.gst_parse_bin_from_description("audioconvert ! audio/x-raw,format=F32LE,layout=interleaved ! volume name=device", 1, out var error);
        if (error != 0)
        {
            Native.g_error_free(error);
        }

        if (filter != 0)
        {
            _deviceVolume = Native.gst_bin_get_by_name(filter, "device");
            var pad = _deviceVolume == 0 ? 0 : Native.gst_element_get_static_pad(_deviceVolume, "sink");
            if (pad != 0)
            {
                Native.gst_pad_add_probe(pad, Native.PadProbeTypeBuffer, (nint)(delegate* unmanaged<nint, nint, nint, int>)&OnAudioBuffer,
                    GCHandle.ToIntPtr(_self), 0);
                Native.gst_object_unref(pad);
            }

            Native.SetElementProperty(_pipeline, "audio-filter", filter);
        }
        Native.g_signal_connect_data(_pipeline, "source-setup", (nint)(delegate* unmanaged<nint, nint, nint, void>)&OnSourceSetup,
            GCHandle.ToIntPtr(_self), 0, 0);
    }

    public event EventHandler<MediaPlayerEvent>? EventRaised;

    public MediaPlayerState State
    {
        get
        {
            lock (_lock)
            {
                return _state;
            }
        }
    }

    public double Duration
    {
        get
        {
            lock (_lock)
            {
                return _duration;
            }
        }
    }

    public double CurrentTime
    {
        get
        {
            lock (_lock)
            {
                if (_seeking)
                {
                    return _seekTarget;
                }

                if (_state == MediaPlayerState.Ended && !double.IsNaN(_duration))
                {
                    return _duration;
                }

                // Paused, the position stays where Pause or the last seek left it (the pipeline pauses asynchronously).
                if (_state != MediaPlayerState.Playing)
                {
                    return _lastTime;
                }
            }

            if (_pipeline != 0 && !_disposed && _messages.Prerolled
                && Native.gst_element_query_position(_pipeline, Native.FormatTime, out var position) != 0 && position >= 0)
            {
                lock (_lock)
                {
                    _lastTime = (double)position / NanosecondsPerSecond;
                }
            }

            lock (_lock)
            {
                return _lastTime;
            }
        }
    }

    public IReadOnlyList<MediaTimeRange> Buffered
    {
        get
        {
            // The bytes come from the engine on demand: a resource of known length is seekable as a whole.
            var duration = Duration;
            return _source.Length is not null && duration > 0 && !double.IsInfinity(duration) ? [new MediaTimeRange(0, duration)] : [];
        }
    }

    public MediaSize VideoSize
    {
        get
        {
            lock (_lock)
            {
                return _size;
            }
        }
    }

    public double Rate
    {
        get
        {
            lock (_lock)
            {
                return _rate;
            }
        }
        set
        {
            if (value <= 0 || double.IsNaN(value))
            {
                return;
            }

            bool changed;
            lock (_lock)
            {
                changed = value != _rate;
                _rate = value;
            }

            if (changed && _messages.Prerolled && !_disposed)
            {
                SeekTo(CurrentTime, value);
            }
        }
    }

    public double Volume
    {
        get
        {
            lock (_lock)
            {
                return _volume;
            }
        }
        set
        {
            lock (_lock)
            {
                _volume = Math.Clamp(value, 0, 1);
            }

            if (_pipeline != 0 && !_disposed)
            {
                Native.gst_util_set_object_arg(_pipeline, "volume", Math.Clamp(value, 0, 1).ToString("R", CultureInfo.InvariantCulture));
            }
        }
    }

    public bool Muted
    {
        get
        {
            lock (_lock)
            {
                return _muted;
            }
        }
        set
        {
            lock (_lock)
            {
                _muted = value;
            }

            if (_pipeline != 0 && !_disposed)
            {
                Native.gst_util_set_object_arg(_pipeline, "mute", value ? "true" : "false");
            }
        }
    }

    public void SetAudioSink(IAudioSampleSink? samples)
    {
        lock (_lock)
        {
            _audioSink = samples;
        }

        if (_deviceVolume != 0 && !_disposed)
        {
            Native.gst_util_set_object_arg(_deviceVolume, "mute", samples is null ? "false" : "true");
        }
    }

    public void Load()
    {
        if (_pipeline == 0 || _appsink == 0)
        {
            Fail(new MediaPlayerEvent(MediaPlayerEventKind.Error) { ErrorKind = MediaErrorKind.Decode, Message = "GStreamer has no playbin or appsink." });
            return;
        }

        _busThread = new Thread(ReadBus) { IsBackground = true, Name = "GStreamer bus" };
        _busThread.Start();
        Native.gst_element_set_state(_pipeline, Native.StatePaused);
    }

    public void Play()
    {
        if (_pipeline == 0 || _disposed)
        {
            return;
        }

        lock (_lock)
        {
            if (_failed)
            {
                return;
            }

            _state = MediaPlayerState.Playing;
        }

        Native.gst_element_set_state(_pipeline, Native.StatePlaying);
        _ticker ??= new Timer(_ => Tick(), null, 250, 250);
    }

    public void Pause()
    {
        if (_pipeline == 0 || _disposed)
        {
            return;
        }

        // The position while still playing is the one a paused player reports.
        _ = CurrentTime;
        lock (_lock)
        {
            if (_failed)
            {
                return;
            }

            if (_state == MediaPlayerState.Playing)
            {
                _state = MediaPlayerState.Paused;
            }
        }

        Native.gst_element_set_state(_pipeline, Native.StatePaused);
    }

    public void Seek(double seconds)
    {
        if (_pipeline == 0 || _disposed)
        {
            return;
        }

        var duration = Duration;
        var target = Math.Max(0, double.IsNaN(duration) || double.IsInfinity(duration) ? seconds : Math.Min(seconds, duration));
        SeekTo(target, Rate);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _ticker?.Dispose();
        _reads.Cancel();
        if (_pipeline != 0)
        {
            Native.gst_element_set_state(_pipeline, Native.StateNull);
        }

        _busThread?.Join();
        if (_deviceVolume != 0)
        {
            Native.gst_object_unref(_deviceVolume);
        }

        if (_pipeline != 0)
        {
            Native.gst_object_unref(_pipeline);
        }
        else if (_appsink != 0)
        {
            Native.gst_object_unref(_appsink);
        }

        _self.Free();
        _reads.Dispose();
    }

    private void SeekTo(double seconds, double rate)
    {
        lock (_lock)
        {
            _seeking = true;
            _seekTarget = seconds;
            if (_state == MediaPlayerState.Ended)
            {
                _state = MediaPlayerState.Paused;
            }
        }

        _messages.SeekStarted();
        Native.gst_element_seek(_pipeline, rate, Native.FormatTime, Native.SeekFlushAccurate, Native.SeekTypeSet,
            (long)(seconds * NanosecondsPerSecond), Native.SeekTypeNone, -1);
    }

    private void Tick()
    {
        if (!_disposed && State == MediaPlayerState.Playing)
        {
            Raise(new MediaPlayerEvent(MediaPlayerEventKind.TimeUpdate));
        }
    }

    // The bus thread: every message of the pipeline, mapped to events, until the player is disposed.
    private void ReadBus()
    {
        var bus = Native.gst_element_get_bus(_pipeline);
        try
        {
            while (!_disposed)
            {
                var message = Native.gst_bus_timed_pop(bus, 100_000_000);
                if (message == 0)
                {
                    continue;
                }

                try
                {
                    Handle(Read(message));
                }
                finally
                {
                    Native.gst_mini_object_unref(message);
                }
            }
        }
        finally
        {
            Native.gst_object_unref(bus);
        }
    }

    private static BusMessage Read(nint message)
    {
        var type = Marshal.ReadInt32(message, Native.MessageTypeOffset);
        switch (type)
        {
            case BusMessage.Error:
                Native.gst_message_parse_error(message, out var error, out var debug);
                var (domain, code, text) = Native.TakeError(error);
                Native.g_free(debug);
                return new BusMessage(type) { ErrorDomain = domain, ErrorCode = code, Text = text };
            case BusMessage.Buffering:
                Native.gst_message_parse_buffering(message, out var percent);
                return new BusMessage(type) { Percent = percent };
            case BusMessage.Element:
                var structure = Native.gst_message_get_structure(message);
                if (structure != 0 && Marshal.PtrToStringUTF8(Native.gst_structure_get_name(structure)) == "missing-plugin")
                {
                    var name = Marshal.PtrToStringUTF8(Native.gst_structure_get_string(structure, "name"))
                        ?? Marshal.PtrToStringUTF8(Native.gst_structure_get_string(structure, "detail"))
                        ?? "unknown plugin";
                    return new BusMessage(type) { MissingPlugin = name };
                }

                return new BusMessage(type);
            default:
                return new BusMessage(type);
        }
    }

    private void Handle(BusMessage message)
    {
        var events = _messages.Map(message);
        foreach (var @event in events)
        {
            switch (@event.Kind)
            {
                case MediaPlayerEventKind.MetadataLoaded or MediaPlayerEventKind.DurationChanged:
                    QueryDuration();
                    lock (_lock)
                    {
                        if (_state == MediaPlayerState.Opening)
                        {
                            _state = MediaPlayerState.Paused;
                        }
                    }

                    break;
                case MediaPlayerEventKind.SeekCompleted:
                    lock (_lock)
                    {
                        _seeking = false;
                        _lastTime = _seekTarget;
                    }

                    break;
                case MediaPlayerEventKind.Ended:
                    lock (_lock)
                    {
                        _state = MediaPlayerState.Ended;
                    }

                    Native.gst_element_set_state(_pipeline, Native.StatePaused);
                    break;
                case MediaPlayerEventKind.Error:
                    Fail(@event);
                    continue;
            }

            Raise(@event);
        }
    }

    private void QueryDuration()
    {
        if (Native.gst_element_query_duration(_pipeline, Native.FormatTime, out var duration) != 0 && duration >= 0)
        {
            lock (_lock)
            {
                _duration = (double)duration / NanosecondsPerSecond;
            }
        }
        else if (_source.Length is null)
        {
            lock (_lock)
            {
                _duration = double.PositiveInfinity;
            }
        }
    }

    // A failure is reported once; later errors of the same load (a stream error after a network error) are dropped.
    private void Fail(MediaPlayerEvent @event)
    {
        lock (_lock)
        {
            if (_failed)
            {
                return;
            }

            _failed = true;
            _state = MediaPlayerState.Failed;
        }

        Raise(@event);
    }

    private void Raise(MediaPlayerEvent @event)
    {
        if (!_disposed)
        {
            EventRaised?.Invoke(this, @event);
        }
    }

    // playbin made its appsrc: random access over the engine's bytes when the length is known (the first read tells), else a
    // stream.
    private void SetupSource(nint appsrc)
    {
        _readOffset = 0;
        if (_source.Length is null)
        {
            try
            {
                var probe = new byte[1];
                _source.ReadAsync(0, probe, _reads.Token).AsTask().GetAwaiter().GetResult();
            }
            catch (Exception exception) when (exception is IOException or OperationCanceledException)
            {
                // The first need-data reports it.
            }
        }

        if (_source.Length is { } length)
        {
            Native.gst_app_src_set_size(appsrc, length);
            Native.gst_app_src_set_stream_type(appsrc, Native.StreamTypeRandomAccess);
        }
        else
        {
            Native.gst_app_src_set_size(appsrc, -1);
            Native.gst_app_src_set_stream_type(appsrc, Native.StreamTypeStream);
        }

        var callbacks = stackalloc nint[8];
        new Span<nint>(callbacks, 8).Clear();
        callbacks[0] = (nint)(delegate* unmanaged<nint, uint, nint, void>)&OnNeedData;
        callbacks[2] = (nint)(delegate* unmanaged<nint, ulong, nint, int>)&OnSeekData;
        Native.gst_app_src_set_callbacks(appsrc, callbacks, GCHandle.ToIntPtr(_self), 0);
    }

    // need-data on the appsrc's streaming thread: one chunk at the current offset, pushed before returning (random access
    // needs the buffer inside the callback); the end of the resource, a failed read or the player's end end the stream.
    private void NeedData(nint appsrc, uint length)
    {
        var size = length is 0 or uint.MaxValue ? ChunkSize : (int)Math.Min(length, 4u * ChunkSize);
        var chunk = new byte[size];
        int read;
        try
        {
            read = _source.ReadAsync(_readOffset, chunk, _reads.Token).AsTask().GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            Native.gst_app_src_end_of_stream(appsrc);
            return;
        }
        catch (IOException exception)
        {
            Fail(new MediaPlayerEvent(MediaPlayerEventKind.Error) { ErrorKind = MediaErrorKind.Network, Message = exception.Message });
            Native.gst_app_src_end_of_stream(appsrc);
            return;
        }

        if (read <= 0)
        {
            Native.gst_app_src_end_of_stream(appsrc);
            return;
        }

        var buffer = Native.gst_buffer_new_allocate(0, (nuint)read, 0);
        fixed (byte* bytes = chunk)
        {
            Native.gst_buffer_fill(buffer, 0, bytes, (nuint)read);
        }

        _readOffset += read;
        Native.gst_app_src_push_buffer(appsrc, buffer);
    }

    // A decoded sample of the appsink: its size from the caps, its BGRA rows copied out of the mapped buffer.
    private void PresentSample(nint sample)
    {
        var caps = Native.gst_sample_get_caps(sample);
        var buffer = Native.gst_sample_get_buffer(sample);
        if (caps == 0 || buffer == 0)
        {
            return;
        }

        var structure = Native.gst_caps_get_structure(caps, 0);
        if (Native.gst_structure_get_int(structure, "width", out var width) == 0 || Native.gst_structure_get_int(structure, "height", out var height) == 0
            || width <= 0 || height <= 0)
        {
            return;
        }

        lock (_lock)
        {
            _size = new MediaSize(width, height);
        }

        var stride = width * 4;
        var info = stackalloc byte[Native.MapInfoSize + 16];
        if (Native.gst_buffer_map(buffer, info, Native.MapRead) == 0)
        {
            return;
        }

        try
        {
            var data = *(byte**)(info + Native.MapInfoDataOffset);
            var mapped = (long)*(nuint*)(info + Native.MapInfoSizeOffset);
            var bytes = stride * height;
            if (mapped < bytes)
            {
                return;
            }

            if (_framePixels.Length != bytes)
            {
                _framePixels = new byte[bytes];
            }

            new ReadOnlySpan<byte>(data, bytes).CopyTo(_framePixels);
        }
        finally
        {
            Native.gst_buffer_unmap(buffer, info);
        }

        var pts = Marshal.ReadInt64(buffer, Native.BufferPtsOffset);
        var time = pts < 0 ? 0 : (double)pts / NanosecondsPerSecond;
        _frames.Present(new VideoFrame(width, height, stride, _framePixels, time));
    }

    private static GStreamerPlayer? Of(nint userData) =>
        userData == 0 ? null : GCHandle.FromIntPtr(userData).Target as GStreamerPlayer;

    [UnmanagedCallersOnly]
    private static void OnSourceSetup(nint playbin, nint source, nint userData)
    {
        try
        {
            if (Of(userData) is { _disposed: false } player)
            {
                player.SetupSource(source);
            }
        }
        catch (Exception)
        {
            // Nothing may cross into native code; playbin reports a source without data as an error.
        }
    }

    [UnmanagedCallersOnly]
    private static void OnNeedData(nint appsrc, uint length, nint userData)
    {
        try
        {
            if (Of(userData) is { _disposed: false } player)
            {
                player.NeedData(appsrc, length);
            }
            else
            {
                Native.gst_app_src_end_of_stream(appsrc);
            }
        }
        catch (Exception)
        {
            Native.gst_app_src_end_of_stream(appsrc);
        }
    }

    [UnmanagedCallersOnly]
    private static int OnSeekData(nint appsrc, ulong offset, nint userData)
    {
        if (Of(userData) is { } player)
        {
            player._readOffset = (long)offset;
            return 1;
        }

        return 0;
    }

    [UnmanagedCallersOnly]
    private static int OnNewPreroll(nint appsink, nint userData) => Pull(appsink, userData, preroll: true);

    // The audio filter's streaming thread, a buffer of the decoded sound at a time (GstPadProbeInfo's data is the buffer).
    [UnmanagedCallersOnly]
    private static int OnAudioBuffer(nint pad, nint info, nint userData)
    {
        try
        {
            if (GCHandle.FromIntPtr(userData).Target is GStreamerPlayer player)
            {
                player.HandOver(pad, Marshal.ReadIntPtr(info, Native.PadProbeInfoDataOffset));
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Nothing may cross into native code; the block is lost, playback goes on.
        }

        return Native.PadProbeOk;
    }

    // A block of the sound to the sink, with the volume and mute applied (they act after the filter on the device's way).
    private void HandOver(nint pad, nint buffer)
    {
        IAudioSampleSink? sink;
        float gain;
        lock (_lock)
        {
            (sink, gain) = (_audioSink, _muted ? 0 : (float)_volume);
        }

        if (sink is null || buffer == 0 || _disposed)
        {
            return;
        }

        var caps = Native.gst_pad_get_current_caps(pad);
        if (caps == 0)
        {
            return;
        }

        int rate, channels;
        try
        {
            var structure = Native.gst_caps_get_structure(caps, 0);
            if (Native.gst_structure_get_int(structure, "rate", out rate) == 0 || Native.gst_structure_get_int(structure, "channels", out channels) == 0
                || rate <= 0 || channels <= 0)
            {
                return;
            }
        }
        finally
        {
            Native.gst_mini_object_unref(caps);
        }

        var map = stackalloc byte[Native.MapInfoSize + 16];
        if (Native.gst_buffer_map(buffer, map, Native.MapRead) == 0)
        {
            return;
        }

        float[] samples;
        try
        {
            var data = *(byte**)(map + Native.MapInfoDataOffset);
            var size = (long)*(nuint*)(map + Native.MapInfoSizeOffset);
            samples = MemoryMarshal.Cast<byte, float>(new ReadOnlySpan<byte>(data, (int)Math.Min(size, int.MaxValue))).ToArray();
        }
        finally
        {
            Native.gst_buffer_unmap(buffer, map);
        }

        if (gain != 1)
        {
            foreach (ref var sample in samples.AsSpan())
            {
                sample *= gain;
            }
        }

        var pts = Marshal.ReadInt64(buffer, Native.BufferPtsOffset);
        sink.Write(new AudioSamples(rate, channels, samples, pts < 0 ? 0 : pts / (double)NanosecondsPerSecond));
    }

    [UnmanagedCallersOnly]
    private static int OnNewSample(nint appsink, nint userData) => Pull(appsink, userData, preroll: false);

    private static int Pull(nint appsink, nint userData, bool preroll)
    {
        var sample = preroll ? Native.gst_app_sink_pull_preroll(appsink) : Native.gst_app_sink_pull_sample(appsink);
        if (sample == 0)
        {
            return 0;
        }

        try
        {
            if (Of(userData) is { _disposed: false } player)
            {
                player.PresentSample(sample);
            }
        }
        catch (Exception)
        {
            // A frame the sink refused is dropped; the next one comes.
        }
        finally
        {
            Native.gst_mini_object_unref(sample);
        }

        return 0;
    }
}
