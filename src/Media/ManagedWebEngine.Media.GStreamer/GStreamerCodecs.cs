using System.Globalization;
using System.Runtime.InteropServices;

namespace ManagedWebEngine.Media.GStreamer;

/// <summary>
/// The WebCodecs codecs on the system's GStreamer (#1512): one pipeline per decoder or encoder, an appsrc with the codec's
/// caps, the parser and the decoder (or videoconvert and the encoder), and an appsink that hands back BGRA frames, f32 audio
/// or encoded chunks. Which codecs there are depends on the distribution's packages: VP8 and VP9 (vp8dec, vp9dec, vp8enc and
/// vp9enc of -good with libvpx), Opus (opusdec and opusenc of -base), H.264 (h264parse of -bad; avdec_h264 of libav or
/// openh264dec of -bad; x264enc of -ugly or openh264enc), AV1 (av1parse of -bad; dav1ddec, av1dec or avdec_av1; av1enc,
/// rav1enc or svtav1enc) and AAC (aacparse of -good; avdec_aac, fdkaacdec or faad; avenc_aac, fdkaacenc or voaacenc).
/// <see cref="IsSupported"/> asks GStreamer's registry for exactly these elements, so it reports what this system has.
/// Software elements only (hardware acceleration is not in #1512).
/// </summary>
internal sealed class GStreamerCodecs : IMediaCodecs
{
    public bool IsSupported(MediaCodecConfig config) => Describe(config) is not null;

    public IMediaDecoder CreateDecoder(MediaCodecConfig config, IMediaDecoderOutput output)
    {
        if (config.Kind is not (MediaCodecKind.VideoDecoder or MediaCodecKind.AudioDecoder))
        {
            throw new ArgumentException("Not a decoder configuration.", nameof(config));
        }

        var description = Describe(config) ?? throw new NotSupportedException($"No decoder for '{config.Codec}' on this system.");
        return new GStreamerCodec(config, description, output, null);
    }

    public IMediaEncoder CreateEncoder(MediaCodecConfig config, IMediaEncoderOutput output)
    {
        if (config.Kind is not (MediaCodecKind.VideoEncoder or MediaCodecKind.AudioEncoder))
        {
            throw new ArgumentException("Not an encoder configuration.", nameof(config));
        }

        var description = Describe(config) ?? throw new NotSupportedException($"No encoder for '{config.Codec}' on this system.");
        return new GStreamerCodec(config, description, null, output);
    }

    /// <summary>The codec family of a WebCodecs codec string, or null for a string this backend does not know.</summary>
    internal static string? Family(string codec) => codec switch
    {
        "vp8" => "vp8",
        _ when codec.StartsWith("vp09.", StringComparison.Ordinal) && codec.Length > 5 => "vp9",
        _ when codec.StartsWith("av01.", StringComparison.Ordinal) && codec.Length > 5 => "av1",
        _ when (codec.StartsWith("avc1.", StringComparison.Ordinal) || codec.StartsWith("avc3.", StringComparison.Ordinal)) && codec.Length == 11
            && int.TryParse(codec.AsSpan(5), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _) => "h264",
        "opus" => "opus",
        "mp4a.40.2" or "mp4a.40.02" or "mp4a.40.5" or "mp4a.40.05" or "mp4a.40.29" or "mp4a.67" => "aac",
        _ => null,
    };

    /// <summary>
    /// The pipeline of <paramref name="config"/> (gst_parse_launch syntax, appsrc "src", appsink "sink"), or null if the codec
    /// string is unknown, does not fit the kind, or an element it needs is missing on this system.
    /// </summary>
    internal static string? Describe(MediaCodecConfig config)
    {
        if (!GStreamerMediaBackend.IsAvailable())
        {
            return null;
        }

        var family = Family(config.Codec);
        var video = family is "vp8" or "vp9" or "av1" or "h264";
        if (family is null || video != config.Kind is MediaCodecKind.VideoDecoder or MediaCodecKind.VideoEncoder)
        {
            return null;
        }

        return config.Kind switch
        {
            MediaCodecKind.VideoDecoder => VideoDecoder(family, config),
            MediaCodecKind.AudioDecoder => AudioDecoder(family, config),
            MediaCodecKind.VideoEncoder => VideoEncoder(family, config),
            _ => AudioEncoder(family, config),
        };
    }

    private const string VideoOut = "videoconvert ! video/x-raw,format=BGRA ! appsink name=sink sync=false";
    private const string AudioOut = "audioconvert ! audio/x-raw,format=F32LE,layout=interleaved ! appsink name=sink sync=false";

    private static string? VideoDecoder(string family, MediaCodecConfig config)
    {
        var description = config.Description.Span;
        var (caps, parser, decoder) = family switch
        {
            "vp8" => ("video/x-vp8", null, First("vp8dec", "avdec_vp8")),
            "vp9" => ("video/x-vp9", First("vp9parse"), First("vp9dec", "avdec_vp9")),
            "av1" => ("video/x-av1,stream-format=obu-stream,alignment=tu", First("av1parse"), First("dav1ddec", "av1dec", "avdec_av1")),
            _ => (description.IsEmpty
                    ? "video/x-h264,stream-format=byte-stream,alignment=au"
                    : "video/x-h264,stream-format=avc,alignment=au,codec_data=(buffer)" + Convert.ToHexStringLower(description),
                First("h264parse"), First("avdec_h264", "openh264dec")),
        };
        if (decoder is null || (family == "h264" && parser is null))
        {
            return null;
        }

        if (config.Width > 0 && config.Height > 0)
        {
            caps += $",width={config.Width},height={config.Height}";
        }

        return $"appsrc name=src format=time caps=\"{caps}\" ! {(parser is null ? "" : parser + " ! ")}{decoder} ! {VideoOut}";
    }

    private static string? AudioDecoder(string family, MediaCodecConfig config)
    {
        if (config.SampleRate <= 0 || config.Channels <= 0)
        {
            return null;
        }

        var description = config.Description.Span;
        string caps;
        string? parser = null, decoder;
        if (family == "opus")
        {
            // Channel mapping family 0 covers mono and stereo; more channels need the OpusHead's mapping table.
            if (config.Channels > 2)
            {
                return null;
            }

            caps = $"audio/x-opus,channel-mapping-family=0,rate={config.SampleRate},channels={config.Channels}";
            decoder = First("opusdec");
        }
        else
        {
            caps = description.IsEmpty
                ? "audio/mpeg,mpegversion=4,stream-format=adts"
                : $"audio/mpeg,mpegversion=4,stream-format=raw,rate={config.SampleRate},channels={config.Channels},codec_data=(buffer){Convert.ToHexStringLower(description)}";
            parser = First("aacparse");
            decoder = First("avdec_aac", "fdkaacdec", "faad");
            if (parser is null)
            {
                return null;
            }
        }

        return decoder is null ? null : $"appsrc name=src format=time caps=\"{caps}\" ! {(parser is null ? "" : parser + " ! ")}{decoder} ! {AudioOut}";
    }

    private static string? VideoEncoder(string family, MediaCodecConfig config)
    {
        if (config.Width <= 0 || config.Height <= 0)
        {
            return null;
        }

        var kbps = config.Bitrate > 0 ? Math.Max(1, config.Bitrate / 1000) : 0;
        string? encoder = family switch
        {
            "vp8" => First("vp8enc") is { } vp8 ? $"{vp8} deadline=1{(config.Bitrate > 0 ? $" target-bitrate={config.Bitrate}" : "")}" : null,
            "vp9" => First("vp9enc") is { } vp9 ? $"{vp9} deadline=1{(config.Bitrate > 0 ? $" target-bitrate={config.Bitrate}" : "")}" : null,
            "av1" => First("av1enc", "rav1enc", "svtav1enc") switch
            {
                "av1enc" => "av1enc usage-profile=realtime cpu-used=8" + (kbps > 0 ? $" target-bitrate={kbps}" : ""),
                { } other => other,
                null => null,
            },
            _ => First("x264enc", "openh264enc") switch
            {
                "x264enc" => "x264enc tune=zerolatency speed-preset=ultrafast" + (kbps > 0 ? $" bitrate={kbps}" : ""),
                { } other => other + (config.Bitrate > 0 ? $" bitrate={config.Bitrate}" : ""),
                null => null,
            },
        };
        if (encoder is null)
        {
            return null;
        }

        var after = family switch
        {
            "h264" when First("h264parse") is null => null,
            "h264" => $"h264parse ! video/x-h264,stream-format={(config.AnnexB ? "byte-stream" : "avc")},alignment=au ! ",
            "av1" => First("av1parse") is { } parse ? $"{parse} ! video/x-av1,stream-format=obu-stream,alignment=tu ! " : "",
            _ => "",
        };
        if (after is null)
        {
            return null;
        }

        var rate = config.Framerate > 0 ? (int)Math.Round(config.Framerate * 1000) : 30000;
        return $"appsrc name=src format=time caps=\"video/x-raw,format=BGRA,width={config.Width},height={config.Height},framerate={rate}/1000\" ! "
            + $"videoconvert ! video/x-raw,format=I420 ! {encoder} ! {after}appsink name=sink sync=false";
    }

    private static string? AudioEncoder(string family, MediaCodecConfig config)
    {
        if (config.SampleRate <= 0 || config.Channels <= 0)
        {
            return null;
        }

        var encoder = family == "opus"
            ? First("opusenc") is { } opus ? opus + (config.Bitrate > 0 ? $" bitrate={config.Bitrate}" : "") : null
            : First("avenc_aac", "fdkaacenc", "voaacenc") is { } aac ? aac + (config.Bitrate > 0 ? $" bitrate={config.Bitrate}" : "") : null;
        return encoder is null
            ? null
            : $"appsrc name=src format=time caps=\"audio/x-raw,format=F32LE,layout=interleaved,rate={config.SampleRate},channels={config.Channels}\" ! "
              + $"audioconvert ! audioresample ! {encoder} ! appsink name=sink sync=false";
    }

    /// <summary>The first of <paramref name="factories"/> that GStreamer's registry has, or null.</summary>
    private static string? First(params string[] factories)
    {
        foreach (var name in factories)
        {
            var found = Native.gst_element_factory_find(name);
            if (found != 0)
            {
                Native.gst_object_unref(found);
                return name;
            }
        }

        return null;
    }
}

/// <summary>
/// One decoder or encoder of <see cref="GStreamerCodecs"/>. Every input goes into the current pipeline's appsrc; a puller
/// thread per pipeline takes the appsink's samples and the bus's errors. <see cref="FlushAsync"/> ends the current pipeline's
/// stream (end of stream) and completes when its last sample came out; the next input starts a new pipeline, so the codec
/// starts from a key frame again. A new pipeline delivers nothing before the one flushed before it has drained, so the
/// outputs keep the order of the inputs, and a flush without input since the last one completes with that one. The output
/// hears of each flush (Flushed) on the puller thread after its last sample and before the next pipeline delivers.
/// <see cref="Reset"/> discards every pipeline: their samples are dropped, pending flushes are cancelled. Timestamps go
/// through GStreamer shifted by <see cref="Offset"/>, so negative WebCodecs timestamps survive.
/// </summary>
internal sealed unsafe class GStreamerCodec : IMediaDecoder, IMediaEncoder
{
    /// <summary>The shift of the timestamps in microseconds (about 71 minutes), so GStreamer's unsigned times hold negative ones.</summary>
    internal const long Offset = 1L << 32;

    private readonly MediaCodecConfig _config;
    private readonly string _description;
    private readonly IMediaDecoderOutput? _decoded;
    private readonly IMediaEncoderOutput? _encoded;
    private readonly Lock _lock = new();
    private readonly List<Pipeline> _live = [];
    private Pipeline? _current;
    // The pipeline flushed last: the next one waits for it, and a flush without input since completes with it.
    private Pipeline? _flushed;
    private bool _disposed;

    public GStreamerCodec(MediaCodecConfig config, string description, IMediaDecoderOutput? decoded, IMediaEncoderOutput? encoded)
    {
        _config = config;
        _description = description;
        _decoded = decoded;
        _encoded = encoded;
    }

    public void Decode(EncodedMediaChunk chunk) => Push(chunk.Data.Span, chunk.Timestamp, chunk.Duration, !chunk.Key, false);

    public void Encode(CodecVideoFrame frame, bool keyFrame)
    {
        var bytes = frame.Width * 4 * frame.Height;
        if (frame.Stride == frame.Width * 4)
        {
            Push(frame.Pixels.Span[..bytes], frame.Timestamp, frame.Duration, false, keyFrame);
            return;
        }

        var packed = new byte[bytes];
        for (var row = 0; row < frame.Height; row++)
        {
            frame.Pixels.Span.Slice(row * frame.Stride, frame.Width * 4).CopyTo(packed.AsSpan(row * frame.Width * 4));
        }

        Push(packed, frame.Timestamp, frame.Duration, false, keyFrame);
    }

    public void Encode(CodecAudioData data)
    {
        var duration = data.SampleRate > 0 ? (long)data.Frames * 1_000_000 / data.SampleRate : (long?)null;
        Push(MemoryMarshal.AsBytes(data.Samples.Span), data.Timestamp, duration, false, false);
    }

    public Task FlushAsync(CancellationToken cancellationToken)
    {
        Pipeline? pipeline;
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            pipeline = _current ?? _flushed;
            if (_current is not null)
            {
                // Under the lock: the puller frees the pipeline only after it left the codec's lists, under the same lock.
                Native.gst_app_src_end_of_stream(_current.Source);
                _flushed = _current;
                _current = null;
            }

            // The puller tells the output of this flush after the pipeline's last sample, unless it already did.
            if (pipeline is not null && !pipeline.FlushesTold)
            {
                pipeline.Flushes++;
                return pipeline.Drained.Task.WaitAsync(cancellationToken);
            }
        }

        // Nothing queued and nothing on its way (the pipeline flushed last has delivered everything): done at once.
        TellFlushed(1);
        return pipeline is null ? Task.CompletedTask : pipeline.Drained.Task.WaitAsync(cancellationToken);
    }

    public void Reset()
    {
        lock (_lock)
        {
            _current = null;
            _flushed = null;
            foreach (var pipeline in _live)
            {
                pipeline.Discard();
            }

            _live.Clear();
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
        }

        Reset();
    }

    private void Push(ReadOnlySpan<byte> data, long timestamp, long? duration, bool delta, bool forceKey)
    {
        // Under the lock, so the puller cannot free the pipeline meanwhile (it leaves the codec's lists first, under the lock).
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_current is null)
            {
                var started = Pipeline.Start(this, _description, _flushed);
                if (started is null)
                {
                    Fail("The codec's GStreamer pipeline could not be started.");
                    return;
                }

                _current = started;
                _live.Add(started);
            }

            PushTo(_current, data, timestamp, duration, delta, forceKey);
        }
    }

    // appsrc does not block (block=false), so pushing under the codec's lock holds nobody up.
    private static void PushTo(Pipeline pipeline, ReadOnlySpan<byte> data, long timestamp, long? duration, bool delta, bool forceKey)
    {
        var pts = (timestamp + Offset) * 1000;
        if (forceKey)
        {
            try
            {
                // An upstream force-key-unit event from the appsink: the encoder makes the frame at this running time a key frame.
                var keyEvent = Native.gst_video_event_new_upstream_force_key_unit((ulong)pts, 1, 0);
                if (keyEvent != 0)
                {
                    Native.gst_element_send_event(pipeline.Sink, keyEvent);
                }
            }
            catch (DllNotFoundException)
            {
                // Without libgstvideo the encoder places key frames by its own interval.
            }
        }

        var buffer = Native.gst_buffer_new_allocate(0, (nuint)data.Length, 0);
        fixed (byte* bytes = data)
        {
            Native.gst_buffer_fill(buffer, 0, bytes, (nuint)data.Length);
        }

        Marshal.WriteInt64(buffer, Native.BufferPtsOffset, pts);
        Marshal.WriteInt64(buffer, Native.BufferDurationOffset, duration is { } d ? d * 1000 : Native.ClockTimeNone);
        if (delta)
        {
            var flags = (uint)Marshal.ReadInt32(buffer, Native.MiniObjectFlagsOffset);
            Marshal.WriteInt32(buffer, Native.MiniObjectFlagsOffset, (int)(flags | Native.BufferFlagDeltaUnit));
        }

        Native.gst_app_src_push_buffer(pipeline.Source, buffer);
    }

    private void TellFlushed(int count)
    {
        for (var i = 0; i < count; i++)
        {
            _decoded?.Flushed();
            _encoded?.Flushed();
        }
    }

    private void Fail(string message)
    {
        Reset();
        if (_decoded is not null)
        {
            _decoded.Error(message);
        }
        else
        {
            _encoded!.Error(message);
        }
    }

    private void Deliver(Pipeline pipeline, nint sample)
    {
        var buffer = Native.gst_sample_get_buffer(sample);
        var caps = Native.gst_sample_get_caps(sample);
        if (buffer == 0 || caps == 0)
        {
            return;
        }

        var structure = Native.gst_caps_get_structure(caps, 0);
        var pts = Marshal.ReadInt64(buffer, Native.BufferPtsOffset);
        var gstDuration = Marshal.ReadInt64(buffer, Native.BufferDurationOffset);
        var timestamp = pts == Native.ClockTimeNone ? 0 : pts / 1000 - Offset;
        long? duration = gstDuration == Native.ClockTimeNone ? null : gstDuration / 1000;
        var bytes = Map(buffer);
        if (bytes is null)
        {
            return;
        }

        // Under the pipeline's delivery lock, which Discard takes too: once Reset returned, no output of the old pipeline comes.
        lock (pipeline.Delivering)
        {
            if (!pipeline.Discarded)
            {
                Deliver(structure, buffer, bytes, timestamp, duration);
            }
        }
    }

    private void Deliver(nint structure, nint buffer, byte[] bytes, long timestamp, long? duration)
    {
        switch (_config.Kind)
        {
            case MediaCodecKind.VideoDecoder:
                Native.gst_structure_get_int(structure, "width", out var width);
                Native.gst_structure_get_int(structure, "height", out var height);
                if (width > 0 && height > 0 && bytes.Length >= width * 4 * height)
                {
                    _decoded!.Frame(new CodecVideoFrame(width, height, width * 4, bytes, timestamp, duration));
                }

                break;
            case MediaCodecKind.AudioDecoder:
                Native.gst_structure_get_int(structure, "rate", out var rate);
                Native.gst_structure_get_int(structure, "channels", out var channels);
                if (rate > 0 && channels > 0)
                {
                    var samples = MemoryMarshal.Cast<byte, float>(bytes).ToArray();
                    _decoded!.Audio(new CodecAudioData(rate, channels, samples.Length / channels, samples, timestamp));
                }

                break;
            default:
                var flags = (uint)Marshal.ReadInt32(buffer, Native.MiniObjectFlagsOffset);
                var key = (flags & Native.BufferFlagDeltaUnit) == 0;
                var codecData = Native.gst_structure_get_value(structure, "codec_data");
                var description = codecData == 0 ? null : Map(Native.g_value_get_boxed(codecData));
                _encoded!.Chunk(new EncodedMediaChunk(key, timestamp, duration, bytes), description ?? ReadOnlyMemory<byte>.Empty);
                break;
        }
    }

    private static byte[]? Map(nint buffer)
    {
        if (buffer == 0)
        {
            return null;
        }

        var info = stackalloc byte[Native.MapInfoSize + 16];
        if (Native.gst_buffer_map(buffer, info, Native.MapRead) == 0)
        {
            return null;
        }

        try
        {
            var data = *(byte**)(info + Native.MapInfoDataOffset);
            var size = (int)*(nuint*)(info + Native.MapInfoSizeOffset);
            return new ReadOnlySpan<byte>(data, size).ToArray();
        }
        finally
        {
            Native.gst_buffer_unmap(buffer, info);
        }
    }

    /// <summary>One pipeline with its puller thread, which owns it and frees it when it ends.</summary>
    private sealed class Pipeline
    {
        private readonly GStreamerCodec _codec;
        private readonly nint _element;
        private readonly nint _bus;
        private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Pipeline? _predecessor;
        private volatile bool _discarded;

        private Pipeline(GStreamerCodec codec, nint element, nint source, nint sink, Pipeline? predecessor)
        {
            _codec = codec;
            _predecessor = predecessor;
            _element = element;
            Source = source;
            Sink = sink;
            _bus = Native.gst_element_get_bus(element);
        }

        public nint Source { get; }

        public nint Sink { get; }

        public TaskCompletionSource Drained { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool Discarded => _discarded;

        // The flushes waiting for this pipeline's end, and whether the puller told the output of them (under the codec's lock).
        public int Flushes { get; set; }

        public bool FlushesTold { get; private set; }

        public Lock Delivering { get; } = new();

        public static Pipeline? Start(GStreamerCodec codec, string description, Pipeline? predecessor)
        {
            var element = Native.gst_parse_launch(description, out var error);
            if (error != 0)
            {
                Native.TakeError(error);
            }

            if (element == 0)
            {
                return null;
            }

            var source = Native.gst_bin_get_by_name(element, "src");
            var sink = Native.gst_bin_get_by_name(element, "sink");
            if (source == 0 || sink == 0 || Native.gst_element_set_state(element, Native.StatePlaying) == 0)
            {
                Native.gst_element_set_state(element, Native.StateNull);
                Native.gst_object_unref(element);
                return null;
            }

            var pipeline = new Pipeline(codec, element, source, sink, predecessor);
            new Thread(pipeline.Pull) { IsBackground = true, Name = "GStreamer codec " + codec._config.Codec }.Start();
            return pipeline;
        }

        public void Discard()
        {
            lock (Delivering)
            {
                _discarded = true;
            }

            Drained.TrySetCanceled();
        }

        private void Pull()
        {
            string? failure = null;
            try
            {
                // The pipeline flushed before this one delivers its last outputs first (its puller ends after them).
                while (_predecessor is { } predecessor && !_discarded && !predecessor._ended.Task.Wait(20))
                {
                }

                _predecessor = null;
                while (!_discarded)
                {
                    // A short timeout, so the bus's errors and a discard are seen while no sample comes.
                    var sample = Native.gst_app_sink_try_pull_sample(Sink, 20_000_000);
                    if (sample != 0)
                    {
                        try
                        {
                            _codec.Deliver(this, sample);
                        }
                        finally
                        {
                            Native.gst_mini_object_unref(sample);
                        }

                        continue;
                    }

                    if (Native.gst_app_sink_is_eos(Sink) != 0)
                    {
                        // The flushes' ends among the outputs: after the last sample, before the next pipeline delivers.
                        int flushes;
                        lock (_codec._lock)
                        {
                            flushes = Flushes;
                            FlushesTold = true;
                        }

                        lock (Delivering)
                        {
                            if (!_discarded)
                            {
                                _codec.TellFlushed(flushes);
                            }
                        }

                        Drained.TrySetResult();
                        return;
                    }

                    if (PopError() is { } message)
                    {
                        failure = message;
                        return;
                    }
                }
            }
            finally
            {
                // Out of the codec's lists first, under its lock: no Push or FlushAsync reaches the pipeline after it is freed.
                lock (_codec._lock)
                {
                    _codec._live.Remove(this);
                    if (_codec._current == this)
                    {
                        _codec._current = null;
                    }
                }

                Native.gst_element_set_state(_element, Native.StateNull);
                Native.gst_object_unref(Source);
                Native.gst_object_unref(Sink);
                Native.gst_object_unref(_bus);
                Native.gst_object_unref(_element);
                if (failure is not null && !_discarded)
                {
                    _codec.Fail(failure);
                }

                Drained.TrySetCanceled();
                _ended.TrySetResult();
            }
        }

        private string? PopError()
        {
            for (var message = Native.gst_bus_timed_pop(_bus, 0); message != 0; message = Native.gst_bus_timed_pop(_bus, 0))
            {
                try
                {
                    if (Marshal.ReadInt32(message, Native.MessageTypeOffset) == Native.MessageError)
                    {
                        Native.gst_message_parse_error(message, out var error, out var debug);
                        if (debug != 0)
                        {
                            Native.g_free(debug);
                        }

                        var (_, _, text) = Native.TakeError(error);
                        return string.IsNullOrEmpty(text) ? "The codec failed." : text;
                    }
                }
                finally
                {
                    Native.gst_mini_object_unref(message);
                }
            }

            return null;
        }
    }
}
