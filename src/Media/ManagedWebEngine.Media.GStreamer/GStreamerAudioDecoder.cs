using System.Runtime.InteropServices;

namespace ManagedWebEngine.Media.GStreamer;

/// <summary>
/// The decoding of a whole audio file for Web Audio's <c>decodeAudioData</c> (#1510): the file pushed at once into
/// <c>appsrc ! decodebin ! audioconvert ! audioresample ! appsink</c>, the appsink's caps interleaved F32LE at the wanted rate,
/// pulled as fast as the decoder goes (sync=false) until the end of the stream. Null on an error of the pipeline (no
/// decoder, broken data) or without any sample.
/// </summary>
internal static unsafe class GStreamerAudioDecoder
{
    private const ulong PullNanoseconds = 100_000_000;

    public static DecodedAudio? Decode(byte[] file, int sampleRate)
    {
        if (file.Length == 0 || sampleRate <= 0)
        {
            return null;
        }

        var description = "appsrc name=src ! decodebin ! audioconvert ! audioresample ! " +
            $"appsink name=sink sync=false caps=\"audio/x-raw,format=F32LE,layout=interleaved,rate={sampleRate}\"";
        var pipeline = Native.gst_parse_launch(description, out var error);
        if (pipeline == 0)
        {
            Native.TakeError(error);
            return null;
        }

        Native.TakeError(error);
        var source = Native.gst_bin_get_by_name(pipeline, "src");
        var sink = Native.gst_bin_get_by_name(pipeline, "sink");
        var bus = Native.gst_element_get_bus(pipeline);
        try
        {
            Native.gst_app_src_set_size(source, file.Length);
            Native.gst_element_set_state(pipeline, Native.StatePlaying);
            var buffer = Native.gst_buffer_new_allocate(0, (nuint)file.Length, 0);
            fixed (byte* data = file)
            {
                Native.gst_buffer_fill(buffer, 0, data, (nuint)file.Length);
            }

            Native.gst_app_src_push_buffer(source, buffer);
            Native.gst_app_src_end_of_stream(source);
            return Pull(sink, bus);
        }
        finally
        {
            Native.gst_element_set_state(pipeline, Native.StateNull);
            Native.gst_object_unref(bus);
            Native.gst_object_unref(sink);
            Native.gst_object_unref(source);
            Native.gst_object_unref(pipeline);
        }
    }

    // The samples until the end of the stream; null on an error message of the bus.
    private static DecodedAudio? Pull(nint sink, nint bus)
    {
        var blocks = new List<float[]>();
        int rate = 0, channels = 0;
        var total = 0L;
        while (true)
        {
            var sample = Native.gst_app_sink_try_pull_sample(sink, PullNanoseconds);
            if (sample != 0)
            {
                try
                {
                    var structure = Native.gst_caps_get_structure(Native.gst_sample_get_caps(sample), 0);
                    if (Native.gst_structure_get_int(structure, "rate", out var sampleRate) != 0
                        && Native.gst_structure_get_int(structure, "channels", out var sampleChannels) != 0
                        && Samples(sample) is { Length: > 0 } block)
                    {
                        (rate, channels) = (sampleRate, sampleChannels);
                        blocks.Add(block);
                        total += block.Length;
                    }
                }
                finally
                {
                    Native.gst_mini_object_unref(sample);
                }

                // A file that decodes to more than a buffer may hold is given up while decoding, not after.
                if (total > DecodedAudio.MaxSamples)
                {
                    return null;
                }

                continue;
            }

            var message = Native.gst_bus_pop_filtered(bus, Native.MessageError);
            if (message != 0)
            {
                Native.gst_message_parse_error(message, out var error, out var debug);
                Native.g_free(debug);
                Native.TakeError(error);
                Native.gst_mini_object_unref(message);
                return null;
            }

            if (Native.gst_app_sink_is_eos(sink) != 0)
            {
                break;
            }
        }

        if (channels <= 0 || blocks.Count == 0)
        {
            return null;
        }

        var samples = new float[blocks.Sum(b => b.Length) / channels * channels];
        var at = 0;
        foreach (var block in blocks)
        {
            var take = Math.Min(block.Length, samples.Length - at);
            block.AsSpan(0, take).CopyTo(samples.AsSpan(at));
            at += take;
        }

        return new DecodedAudio(rate, channels, samples);
    }

    private static float[]? Samples(nint sample)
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
            return size > int.MaxValue ? null : MemoryMarshal.Cast<byte, float>(new ReadOnlySpan<byte>(data, (int)size)).ToArray();
        }
        finally
        {
            Native.gst_buffer_unmap(buffer, info);
        }
    }
}
