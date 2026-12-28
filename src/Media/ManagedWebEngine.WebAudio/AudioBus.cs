using System.Numerics;

namespace ManagedWebEngine.WebAudio;

/// <summary>A quantum of planar audio: up to 32 channels of 128 frames; a silent bus has no meaningful samples.</summary>
internal sealed class AudioBus
{
    public const int MaxChannels = 32;

    private readonly float[][] _data = new float[MaxChannels][];
    private float[]? _mono;

    public AudioBus(int channels) => SetChannels(channels);

    public int Channels { get; private set; }

    public bool Silent { get; set; } = true;

    public float[] this[int channel] => _data[channel] ??= new float[IAudioGraph.Quantum];

    public void SetChannels(int channels) => Channels = Math.Clamp(channels, 1, MaxChannels);

    public void Zero()
    {
        for (var c = 0; c < Channels; c++)
        {
            Array.Clear(this[c]);
        }

        Silent = true;
    }

    /// <summary>The bus mixed down to one channel by the speaker rules (for an AudioParam input).</summary>
    public float[] Mono()
    {
        if (Channels == 1)
        {
            return this[0];
        }

        _mono ??= new float[IAudioGraph.Quantum];
        Array.Clear(_mono);
        Mixing.MixToMono(this, Channels, ChannelInterpretation.Speakers, _mono);
        return _mono;
    }
}

/// <summary>The up- and down-mixing of Web Audio 1.5.5: speaker layouts for 1, 2, 4 and 6 channels, else discrete.</summary>
internal static class Mixing
{
    private const float Half = 0.5f;
    private static readonly float Root = MathF.Sqrt(0.5f);

    /// <summary>Adds <paramref name="source"/> mixed to <paramref name="count"/> channels into <paramref name="target"/>'s channels.</summary>
    public static void Mix(AudioBus source, int sourceChannels, ChannelInterpretation interpretation, AudioBus target, int count)
    {
        if (interpretation == ChannelInterpretation.Speakers && IsLayout(sourceChannels) && IsLayout(count) && sourceChannels != count)
        {
            Speakers(source, sourceChannels, count, c => target[c]);
            return;
        }

        for (var c = 0; c < Math.Min(sourceChannels, count); c++)
        {
            Add(source[c], target[c], 1);
        }
    }

    /// <summary>Adds <paramref name="source"/> mixed to one channel into <paramref name="mono"/>.</summary>
    public static void MixToMono(AudioBus source, int sourceChannels, ChannelInterpretation interpretation, float[] mono)
    {
        if (interpretation == ChannelInterpretation.Speakers && IsLayout(sourceChannels) && sourceChannels != 1)
        {
            Speakers(source, sourceChannels, 1, _ => mono);
            return;
        }

        Add(source[0], mono, 1);
    }

    private static bool IsLayout(int channels) => channels is 1 or 2 or 4 or 6;

    private static void Speakers(AudioBus s, int from, int to, Func<int, float[]> t)
    {
        switch (from, to)
        {
            case (1, 2):
                Add(s[0], t(0), 1);
                Add(s[0], t(1), 1);
                break;
            case (1, 4):
                Add(s[0], t(0), 1);
                Add(s[0], t(1), 1);
                break;
            case (1, 6):
                Add(s[0], t(2), 1);
                break;
            case (2, 1):
                Add(s[0], t(0), Half);
                Add(s[1], t(0), Half);
                break;
            case (2, 4):
            case (2, 6):
                Add(s[0], t(0), 1);
                Add(s[1], t(1), 1);
                break;
            case (4, 1):
                for (var c = 0; c < 4; c++)
                {
                    Add(s[c], t(0), 0.25f);
                }

                break;
            case (4, 2):
                Add(s[0], t(0), Half);
                Add(s[2], t(0), Half);
                Add(s[1], t(1), Half);
                Add(s[3], t(1), Half);
                break;
            case (4, 6):
                Add(s[0], t(0), 1);
                Add(s[1], t(1), 1);
                Add(s[2], t(4), 1);
                Add(s[3], t(5), 1);
                break;
            case (6, 1):
                Add(s[0], t(0), Root);
                Add(s[1], t(0), Root);
                Add(s[2], t(0), 1);
                Add(s[4], t(0), Half);
                Add(s[5], t(0), Half);
                break;
            case (6, 2):
                Add(s[0], t(0), 1);
                Add(s[2], t(0), Root);
                Add(s[4], t(0), Root);
                Add(s[1], t(1), 1);
                Add(s[2], t(1), Root);
                Add(s[5], t(1), Root);
                break;
            case (6, 4):
                Add(s[0], t(0), 1);
                Add(s[2], t(0), Root);
                Add(s[1], t(1), 1);
                Add(s[2], t(1), Root);
                Add(s[4], t(2), 1);
                Add(s[5], t(3), 1);
                break;
        }
    }

    /// <summary>target += source × gain, with SIMD.</summary>
    public static void Add(ReadOnlySpan<float> source, Span<float> target, float gain)
    {
        var i = 0;
        if (Vector.IsHardwareAccelerated)
        {
            var g = new Vector<float>(gain);
            for (; i <= source.Length - Vector<float>.Count; i += Vector<float>.Count)
            {
                (new Vector<float>(target[i..]) + new Vector<float>(source[i..]) * g).CopyTo(target[i..]);
            }
        }

        for (; i < source.Length; i++)
        {
            target[i] += source[i] * gain;
        }
    }

    /// <summary>target = source × gains (per frame), with SIMD.</summary>
    public static void Multiply(ReadOnlySpan<float> source, ReadOnlySpan<float> gains, Span<float> target)
    {
        var i = 0;
        if (Vector.IsHardwareAccelerated)
        {
            for (; i <= source.Length - Vector<float>.Count; i += Vector<float>.Count)
            {
                (new Vector<float>(source[i..]) * new Vector<float>(gains[i..])).CopyTo(target[i..]);
            }
        }

        for (; i < source.Length; i++)
        {
            target[i] = source[i] * gains[i];
        }
    }
}
