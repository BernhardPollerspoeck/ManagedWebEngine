namespace ManagedWebEngine.WebAudio;

/// <summary>
/// The head-related impulse responses of the HRTF panner (#1573): the 240 responses Chrome, WebKit and Firefox ship
/// (Composite.wav, averaged by Chris Rogers from the IRCAM Listen HRTF database and granted to the public domain), 24 azimuths
/// 15° apart times 10 elevations from -45° to 90°, 256 frames per ear at 44.1 kHz, resampled once per context rate.
/// </summary>
internal static class HrtfDatabase
{
    private const int Azimuths = 24;
    private const int Elevations = 10;
    private const int Frames = 256;
    private const float FileRate = 44100;

    // The elevations of one azimuth in the order of the file (Chrome's kElevationIndexTable); 315 is -45.
    private static readonly int[] FileOrder = [0, 15, 30, 45, 60, 75, 90, 315, 330, 345];
    // A page picks the rate (any float from 3000 to 768000), so only the last few rates stay: at most about 34 MB at 768 kHz.
    private const int CachedRates = 4;

    private static readonly Lazy<float[][]> File = new(Load);
    private static readonly Dictionary<float, float[][][]> ByRate = [];
    private static readonly Queue<float> Cached = [];

    /// <summary>The length of a response at <paramref name="rate"/>.</summary>
    public static int Length(float rate) => (int)Math.Ceiling(Frames * rate / FileRate);

    /// <summary>
    /// The responses of the left and right ear for a panner's azimuth and elevation in degrees, blended linearly from the four
    /// nearest measured ones.
    /// </summary>
    public static (float[] Left, float[] Right) Response(float rate, double azimuth, double elevation)
    {
        var set = ForRate(rate);
        // The IRCAM azimuths turn the other way than the panner's (Chrome's HRTFPanner takes -azimuth).
        var turned = -azimuth % 360;
        if (turned < 0)
        {
            turned += 360;
        }

        var a = turned / 15;
        var a0 = (int)a % Azimuths;
        var a1 = (a0 + 1) % Azimuths;
        var fa = a - Math.Floor(a);
        var e = (Math.Clamp(elevation, -45, 90) + 45) / 15;
        var e0 = Math.Min((int)e, Elevations - 1);
        var e1 = Math.Min(e0 + 1, Elevations - 1);
        var fe = e - e0;
        var length = set[0][0].Length;
        var left = new float[length];
        var right = new float[length];
        foreach (var (index, weight) in new[]
                 {
                     (a0 * Elevations + e0, (1 - fa) * (1 - fe)), (a1 * Elevations + e0, fa * (1 - fe)),
                     (a0 * Elevations + e1, (1 - fa) * fe), (a1 * Elevations + e1, fa * fe),
                 })
        {
            if (weight == 0)
            {
                continue;
            }

            for (var k = 0; k < length; k++)
            {
                left[k] += (float)(weight * set[0][index][k]);
                right[k] += (float)(weight * set[1][index][k]);
            }
        }

        return (left, right);
    }

    // Per ear, per azimuth and elevation (ascending from -45°): the response at the rate.
    private static float[][][] ForRate(float rate)
    {
        lock (ByRate)
        {
            if (ByRate.TryGetValue(rate, out var set))
            {
                return set;
            }

            var file = File.Value;
            set = new float[2][][];
            for (var ear = 0; ear < 2; ear++)
            {
                set[ear] = new float[Azimuths * Elevations][];
                for (var azimuth = 0; azimuth < Azimuths; azimuth++)
                {
                    for (var elevation = 0; elevation < Elevations; elevation++)
                    {
                        var degrees = -45 + 15 * elevation;
                        var start = (azimuth * Elevations + Array.IndexOf(FileOrder, degrees < 0 ? degrees + 360 : degrees)) * Frames;
                        var response = file[ear][start..(start + Frames)];
                        set[ear][azimuth * Elevations + elevation] = rate == FileRate ? response : WavDecoder.Resample(response, FileRate, rate);
                    }
                }
            }

            if (ByRate.Count == CachedRates)
            {
                ByRate.Remove(Cached.Dequeue());
            }

            ByRate[rate] = set;
            Cached.Enqueue(rate);
            return set;
        }
    }

    private static float[][] Load()
    {
        using var stream = typeof(HrtfDatabase).Assembly.GetManifestResourceStream("ManagedWebEngine.WebAudio.Resources.Composite.wav")
            ?? throw new InvalidOperationException("The HRTF responses are not embedded.");
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return WavDecoder.Decode(bytes.ToArray(), FileRate)?.Channels
            ?? throw new InvalidOperationException("The HRTF responses cannot be decoded.");
    }
}

/// <summary>
/// The HRTF rendering of one panner: the input convolved directly with each ear's response (the left input with the left ear,
/// the right with the right for a stereo input, as Chrome), crossfaded over a quantum when the response changes.
/// </summary>
internal sealed class HrtfConvolver
{
    private float[] _left = [];
    private float[] _right = [];
    private double _azimuth = double.NaN;
    private double _elevation = double.NaN;
    private long _silentFrames;
    // Per ear: the last frames of the input before the quantum, then the quantum.
    private readonly float[][] _signal = [[], []];

    /// <summary>Whether the input has been silent for longer than a response: the output is silent too, nothing to convolve.</summary>
    public bool Settled => _silentFrames >= _left.Length;

    public void Process(AudioBus input, AudioBus output, float rate, double azimuth, double elevation)
    {
        _silentFrames = input.Silent ? _silentFrames + IAudioGraph.Quantum : 0;
        var (previousLeft, previousRight) = (_left, _right);
        var changed = azimuth != _azimuth || elevation != _elevation;
        if (changed)
        {
            (_left, _right) = HrtfDatabase.Response(rate, azimuth, elevation);
            (_azimuth, _elevation) = (azimuth, elevation);
        }

        var length = _left.Length;
        for (var ear = 0; ear < 2; ear++)
        {
            var x = _signal[ear];
            if (x.Length != length - 1 + IAudioGraph.Quantum)
            {
                x = _signal[ear] = new float[length - 1 + IAudioGraph.Quantum];
            }

            var channel = ear == 1 && input.Channels == 2 ? 1 : 0;
            for (var i = 0; i < IAudioGraph.Quantum; i++)
            {
                x[length - 1 + i] = input.Silent ? 0 : input[channel][i];
            }

            var h = ear == 0 ? _left : _right;
            var old = ear == 0 ? previousLeft : previousRight;
            var crossfade = changed && old.Length == length;
            var y = output[ear];
            for (var i = 0; i < IAudioGraph.Quantum; i++)
            {
                var v = Convolve(h, x, length - 1 + i);
                if (crossfade)
                {
                    var w = (i + 1) / (float)IAudioGraph.Quantum;
                    v = w * v + (1 - w) * Convolve(old, x, length - 1 + i);
                }

                y[i] = v;
            }

            Array.Copy(x, IAudioGraph.Quantum, x, 0, length - 1);
        }
    }

    private static float Convolve(float[] h, float[] x, int n)
    {
        var sum = 0f;
        for (var k = 0; k < h.Length; k++)
        {
            sum += h[k] * x[n - k];
        }

        return sum;
    }
}
