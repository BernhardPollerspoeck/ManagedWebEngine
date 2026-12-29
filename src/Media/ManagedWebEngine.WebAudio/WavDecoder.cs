using System.Buffers.Binary;

namespace ManagedWebEngine.WebAudio;

/// <summary>
/// RIFF WAVE files for decodeAudioData: integer PCM of 8, 16, 24 and 32 bits and float of 32 and 64 bits (also as
/// WAVE_FORMAT_EXTENSIBLE), resampled linearly to the context's rate. Null for anything else.
/// </summary>
internal static class WavDecoder
{
    public static AudioBufferData? Decode(ReadOnlySpan<byte> file, float sampleRate)
    {
        if (file.Length < 12 || !file[..4].SequenceEqual("RIFF"u8) || !file[8..12].SequenceEqual("WAVE"u8))
        {
            return null;
        }

        int format = 0, channels = 0, rate = 0, bits = 0;
        ReadOnlySpan<byte> data = default;
        var found = false;
        for (var at = 12; at + 8 <= file.Length;)
        {
            var id = file.Slice(at, 4);
            var size = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(file[(at + 4)..]), (uint)(file.Length - at - 8));
            var body = file.Slice(at + 8, size);
            if (id.SequenceEqual("fmt "u8) && size >= 16)
            {
                format = BinaryPrimitives.ReadUInt16LittleEndian(body);
                channels = BinaryPrimitives.ReadUInt16LittleEndian(body[2..]);
                rate = BinaryPrimitives.ReadInt32LittleEndian(body[4..]);
                bits = BinaryPrimitives.ReadUInt16LittleEndian(body[14..]);
                if (format == 0xFFFE && size >= 26)
                {
                    format = BinaryPrimitives.ReadUInt16LittleEndian(body[24..]);
                }
            }
            else if (id.SequenceEqual("data"u8))
            {
                data = body;
                found = true;
            }

            at += 8 + size + (size & 1);
        }

        // The rates an AudioBuffer may have, and no more samples than AudioBufferData.MaxSamples before and after resampling,
        // so a small file with an absurd header cannot make the engine allocate gigabytes.
        if (!found || channels is < 1 or > 32 || rate is < 3000 or > 768000 || format is not (1 or 3) || bits % 8 != 0 || bits == 0)
        {
            return null;
        }

        var bytes = bits / 8;
        var frames = data.Length / (bytes * channels);
        if ((long)frames * channels > AudioBufferData.MaxSamples
            || (long)Math.Ceiling(frames * (double)sampleRate / rate) * channels > AudioBufferData.MaxSamples)
        {
            return null;
        }
        var planar = new float[channels][];
        for (var c = 0; c < channels; c++)
        {
            planar[c] = new float[frames];
        }

        for (var f = 0; f < frames; f++)
        {
            for (var c = 0; c < channels; c++)
            {
                var sample = data.Slice((f * channels + c) * bytes, bytes);
                planar[c][f] = (format, bits) switch
                {
                    (1, 8) => (sample[0] - 128) / 128f,
                    (1, 16) => BinaryPrimitives.ReadInt16LittleEndian(sample) / 32768f,
                    (1, 24) => ((sample[0] | sample[1] << 8 | (sbyte)sample[2] << 16)) / 8388608f,
                    (1, 32) => BinaryPrimitives.ReadInt32LittleEndian(sample) / 2147483648f,
                    (3, 32) => BinaryPrimitives.ReadSingleLittleEndian(sample),
                    (3, 64) => (float)BinaryPrimitives.ReadDoubleLittleEndian(sample),
                    _ => float.NaN,
                };
            }
        }

        if (planar.Length > 0 && planar[0].Length > 0 && float.IsNaN(planar[0][0]))
        {
            return null;
        }

        return new AudioBufferData(sampleRate, rate == (int)sampleRate ? planar : [.. planar.Select(c => Resample(c, rate, sampleRate))]);
    }

    internal static float[] Resample(float[] samples, double from, double to)
    {
        var length = (int)Math.Ceiling(samples.Length * to / from);
        var result = new float[length];
        for (var i = 0; i < length; i++)
        {
            var position = i * from / to;
            var index = (int)position;
            var fraction = (float)(position - index);
            var a = index < samples.Length ? samples[index] : 0;
            var b = index + 1 < samples.Length ? samples[index + 1] : a;
            result[i] = a + (b - a) * fraction;
        }

        return result;
    }
}
