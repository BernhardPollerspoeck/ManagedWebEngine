namespace ManagedWebEngine.WebAudio;

/// <summary>An in-place radix-2 complex FFT.</summary>
internal static class Fft
{
    public static void Transform(double[] re, double[] im, bool inverse)
    {
        var n = re.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            var bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1)
            {
                j ^= bit;
            }

            j ^= bit;
            if (i < j)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }

        for (var length = 2; length <= n; length <<= 1)
        {
            var angle = 2 * Math.PI / length * (inverse ? 1 : -1);
            var (wr, wi) = (Math.Cos(angle), Math.Sin(angle));
            for (var i = 0; i < n; i += length)
            {
                double cr = 1, ci = 0;
                for (var k = 0; k < length / 2; k++)
                {
                    var (ur, ui) = (re[i + k], im[i + k]);
                    var vr = re[i + k + length / 2] * cr - im[i + k + length / 2] * ci;
                    var vi = re[i + k + length / 2] * ci + im[i + k + length / 2] * cr;
                    (re[i + k], im[i + k]) = (ur + vr, ui + vi);
                    (re[i + k + length / 2], im[i + k + length / 2]) = (ur - vr, ui - vi);
                    (cr, ci) = (cr * wr - ci * wi, cr * wi + ci * wr);
                }
            }
        }

        if (inverse)
        {
            for (var i = 0; i < n; i++)
            {
                re[i] /= n;
                im[i] /= n;
            }
        }
    }
}

/// <summary>
/// The AnalyserNode (Web Audio 1.8): passes its input through and keeps the last 32768 frames mixed to mono; the frequency
/// data is the Blackman-windowed FFT, smoothed over time, computed once per quantum.
/// </summary>
internal sealed class AnalyserNode(AudioGraph graph) : AudioNode(graph, AudioNodeKind.Analyser, 1, 1, 2, ChannelCountMode.Max)
{
    private const int History = 32768;

    private readonly float[] _history = new float[History];
    private readonly float[] _mono = new float[IAudioGraph.Quantum];
    private int _write;
    private int _fftSize = 2048;
    private double _minDecibels = -100;
    private double _maxDecibels = -30;
    private double _smoothing = 0.8;
    private double[] _smoothed = new double[1024];
    private long _analysedFrame = -1;

    public override double GetNumber(string name) => name switch
    {
        "fftSize" => _fftSize,
        "frequencyBinCount" => _fftSize / 2,
        "minDecibels" => _minDecibels,
        "maxDecibels" => _maxDecibels,
        "smoothingTimeConstant" => _smoothing,
        _ => base.GetNumber(name),
    };

    public override void SetNumber(string name, double value)
    {
        lock (Graph.Sync)
        {
            switch (name)
            {
                case "fftSize":
                    var size = (int)value;
                    if (size < 32 || size > 32768 || (size & (size - 1)) != 0)
                    {
                        throw new WebAudioException("IndexSizeError", $"The value provided ({value}) is not a power of two in [32, 32768].");
                    }

                    _fftSize = size;
                    _smoothed = new double[size / 2];
                    break;
                case "minDecibels":
                    if (value >= _maxDecibels)
                    {
                        throw new WebAudioException("IndexSizeError", $"The minDecibels provided ({value}) is greater than or equal to the maximum bound ({_maxDecibels}).");
                    }

                    _minDecibels = value;
                    break;
                case "maxDecibels":
                    if (value <= _minDecibels)
                    {
                        throw new WebAudioException("IndexSizeError", $"The maxDecibels provided ({value}) is less than or equal to the minimum bound ({_minDecibels}).");
                    }

                    _maxDecibels = value;
                    break;
                case "smoothingTimeConstant":
                    if (value is < 0 or > 1 || double.IsNaN(value))
                    {
                        throw new WebAudioException("IndexSizeError", $"The smoothing value provided ({value}) is outside the range [0, 1].");
                    }

                    _smoothing = value;
                    break;
                default:
                    base.SetNumber(name, value);
                    break;
            }
        }
    }

    protected override void Process(AudioBus[] inputs, AudioBus[] outputs)
    {
        var input = inputs[0];
        Copy(input, outputs[0]);
        Array.Clear(_mono);
        if (!input.Silent)
        {
            Mixing.MixToMono(input, input.Channels, ChannelInterpretation.Speakers, _mono);
        }

        _mono.CopyTo(_history, _write);
        _write = (_write + IAudioGraph.Quantum) % History;
    }

    private float Sample(int back) => _history[(_write - back + History) % History];

    public override void GetFloatTimeDomainData(Span<float> data)
    {
        lock (Graph.Sync)
        {
            for (var i = 0; i < Math.Min(data.Length, _fftSize); i++)
            {
                data[i] = Sample(_fftSize - i);
            }
        }
    }

    public override void GetByteTimeDomainData(Span<byte> data)
    {
        lock (Graph.Sync)
        {
            for (var i = 0; i < Math.Min(data.Length, _fftSize); i++)
            {
                data[i] = (byte)Math.Clamp(Math.Floor(128 * (1 + Sample(_fftSize - i))), 0, 255);
            }
        }
    }

    private void Analyse()
    {
        if (_analysedFrame == Graph.Frame)
        {
            return;
        }

        _analysedFrame = Graph.Frame;
        var n = _fftSize;
        var re = new double[n];
        var im = new double[n];
        for (var i = 0; i < n; i++)
        {
            var window = 0.42 - 0.5 * Math.Cos(2 * Math.PI * i / n) + 0.08 * Math.Cos(4 * Math.PI * i / n);
            re[i] = Sample(n - i) * window;
        }

        Fft.Transform(re, im, inverse: false);
        for (var k = 0; k < n / 2; k++)
        {
            var magnitude = Math.Sqrt(re[k] * re[k] + im[k] * im[k]) / n;
            var smoothed = _smoothing * _smoothed[k] + (1 - _smoothing) * magnitude;
            _smoothed[k] = double.IsFinite(smoothed) ? smoothed : 0;
        }
    }

    public override void GetFloatFrequencyData(Span<float> data)
    {
        lock (Graph.Sync)
        {
            Analyse();
            for (var k = 0; k < Math.Min(data.Length, _fftSize / 2); k++)
            {
                data[k] = (float)(20 * Math.Log10(_smoothed[k]));
            }
        }
    }

    public override void GetByteFrequencyData(Span<byte> data)
    {
        lock (Graph.Sync)
        {
            Analyse();
            var range = _maxDecibels - _minDecibels;
            for (var k = 0; k < Math.Min(data.Length, _fftSize / 2); k++)
            {
                var db = 20 * Math.Log10(_smoothed[k]);
                data[k] = (byte)Math.Clamp(Math.Floor(255 / range * (db - _minDecibels)), 0, 255);
            }
        }
    }
}

/// <summary>
/// The ConvolverNode (Web Audio 1.14): a uniformly partitioned overlap-save convolution in quanta (FFT size 256, no
/// latency), mono or stereo impulse responses and the true-stereo four-channel one, with Chrome's normalisation.
/// </summary>
internal sealed class ConvolverNode(AudioGraph graph) : AudioNode(graph, AudioNodeKind.Convolver, 1, 1, 2, ChannelCountMode.ClampedMax)
{
    private const int Block = IAudioGraph.Quantum;
    private const int Size = 2 * Block;

    // Per impulse channel, per partition: the spectrum of the partition.
    private (double[] Re, double[] Im)[][] _partitions = [];
    // Per input channel: the spectra of the last inputs (a ring of the partition count) and the previous block.
    private (double[] Re, double[] Im)[][] _history = [];
    private double[][] _previous = [];
    private int _ring;
    private int _irChannels;
    private bool _normalize = true;

    // The reverb lasts as long as the impulse response.
    protected override long TailFrames => (long)_partitions.Length * Block;

    protected override void CheckChannelCount(int value) => StereoLimits.Count(value);

    protected override void CheckChannelCountMode(ChannelCountMode value) => StereoLimits.Mode(value);

    public override double GetNumber(string name) => name == "normalize" ? (_normalize ? 1 : 0) : base.GetNumber(name);

    public override void SetNumber(string name, double value) => _normalize = value != 0;

    public override void SetBuffer(AudioBufferData? buffer)
    {
        if (buffer is not null)
        {
            if (buffer.Channels.Length is not (1 or 2 or 4))
            {
                throw new WebAudioException("NotSupportedError", $"The buffer must have 1, 2, or 4 channels, not {buffer.Channels.Length}");
            }

            if (buffer.SampleRate != Graph.SampleRate)
            {
                throw new WebAudioException("NotSupportedError", $"The buffer sample rate ({buffer.SampleRate}) does not match the context rate ({Graph.SampleRate}).");
            }
        }

        var scale = buffer is not null && _normalize ? Normalization(buffer, Graph.SampleRate) : 1;
        var partitions = buffer is null ? [] : buffer.Channels.Select(channel =>
        {
            var count = Math.Max(1, (channel.Length + Block - 1) / Block);
            var result = new (double[], double[])[count];
            for (var p = 0; p < count; p++)
            {
                var re = new double[Size];
                var im = new double[Size];
                for (var i = 0; i < Block && p * Block + i < channel.Length; i++)
                {
                    re[i] = channel[p * Block + i] * scale;
                }

                Fft.Transform(re, im, inverse: false);
                result[p] = (re, im);
            }

            return result;
        }).ToArray();
        lock (Graph.Sync)
        {
            _partitions = partitions;
            _irChannels = buffer?.Channels.Length ?? 0;
            var length = partitions.Length == 0 ? 0 : partitions[0].Length;
            _history = [.. Enumerable.Range(0, 2).Select(_ => Enumerable.Range(0, length).Select(_ => (new double[Size], new double[Size])).ToArray())];
            _previous = [new double[Block], new double[Block]];
            _ring = 0;
        }
    }

    // Chrome's Reverb::CalculateNormalizationScale: the inverse RMS power, calibrated to -58 dB at 44.1 kHz.
    private static float Normalization(AudioBufferData buffer, float rate)
    {
        var power = 0.0;
        foreach (var channel in buffer.Channels)
        {
            foreach (var v in channel)
            {
                power += v * v;
            }
        }

        power = Math.Sqrt(power / (buffer.Channels.Length * (double)buffer.Length));
        if (!double.IsFinite(power) || power < 0.000125)
        {
            power = 0.000125;
        }

        var scale = 1 / power * Math.Pow(10, -58 / 20.0) * 44100 / rate;
        return (float)(buffer.Channels.Length == 4 ? scale * 0.5 : scale);
    }

    protected override void Process(AudioBus[] inputs, AudioBus[] outputs)
    {
        var input = inputs[0];
        var output = outputs[0];
        if (_irChannels == 0)
        {
            output.SetChannels(1);
            output.Zero();
            return;
        }

        var stereo = input.Channels == 2 || _irChannels >= 2;
        output.SetChannels(stereo ? 2 : 1);
        output.Zero();
        var count = _partitions[0].Length;
        _ring = (_ring + count - 1) % count;
        for (var c = 0; c < 2; c++)
        {
            var source = input.Channels == 1 ? 0 : c;
            var re = _history[c][_ring].Re;
            var im = _history[c][_ring].Im;
            Array.Clear(im);
            for (var i = 0; i < Block; i++)
            {
                re[i] = _previous[c][i];
                var x = input.Silent ? 0 : input[source][i];
                re[Block + i] = x;
                _previous[c][i] = x;
            }

            Fft.Transform(re, im, inverse: false);
        }

        // (input channel, impulse channel) pairs per output channel.
        (int Input, int Impulse)[][] routes = _irChannels switch
        {
            1 => [[(0, 0)], [(1, 0)]],
            2 => [[(0, 0)], [(1, 1)]],
            _ => [[(0, 0), (1, 2)], [(0, 1), (1, 3)]],
        };
        for (var o = 0; o < output.Channels; o++)
        {
            var yr = new double[Size];
            var yi = new double[Size];
            foreach (var (inputChannel, impulse) in routes[o])
            {
                for (var p = 0; p < count; p++)
                {
                    var (xr, xi) = _history[inputChannel][(_ring + p) % count];
                    var (hr, hi) = _partitions[impulse][p];
                    for (var k = 0; k < Size; k++)
                    {
                        yr[k] += xr[k] * hr[k] - xi[k] * hi[k];
                        yi[k] += xr[k] * hi[k] + xi[k] * hr[k];
                    }
                }
            }

            Fft.Transform(yr, yi, inverse: true);
            for (var i = 0; i < Block; i++)
            {
                output[o][i] = (float)yr[Block + i];
            }
        }

        output.Silent = false;
    }
}

/// <summary>
/// The DynamicsCompressorNode: a peak detector over the channels, a soft-knee static curve, attack and release smoothing of
/// the gain and Chrome's make-up gain; <c>reduction</c> is the last gain change in dB.
/// </summary>
internal sealed class CompressorNode : AudioNode
{
    private readonly AudioParam _threshold;
    private readonly AudioParam _knee;
    private readonly AudioParam _ratio;
    private readonly AudioParam _attack;
    private readonly AudioParam _release;
    private double _gain = 1;
    private double _reduction;

    public CompressorNode(AudioGraph graph) : base(graph, AudioNodeKind.DynamicsCompressor, 1, 1, 2, ChannelCountMode.ClampedMax)
    {
        _threshold = AddParam("threshold", -24, -100, 0, aRate: false, fixedRate: true);
        _knee = AddParam("knee", 30, 0, 40, aRate: false, fixedRate: true);
        _ratio = AddParam("ratio", 12, 1, 20, aRate: false, fixedRate: true);
        _attack = AddParam("attack", 0.003f, 0, 1, aRate: false, fixedRate: true);
        _release = AddParam("release", 0.25f, 0, 1, aRate: false, fixedRate: true);
    }

    protected override void CheckChannelCount(int value) => StereoLimits.Count(value);

    protected override void CheckChannelCountMode(ChannelCountMode value) => StereoLimits.Mode(value);

    public override double GetNumber(string name) => name == "reduction" ? _reduction : base.GetNumber(name);

    // The static curve: the output level in dB for an input level in dB.
    private static double Curve(double db, double threshold, double knee, double ratio)
    {
        if (db < threshold - knee / 2)
        {
            return db;
        }

        if (knee > 0 && db < threshold + knee / 2)
        {
            var over = db - threshold + knee / 2;
            return db + (1 / ratio - 1) * over * over / (2 * knee);
        }

        return threshold + (db - threshold) / ratio;
    }

    protected override void Process(AudioBus[] inputs, AudioBus[] outputs)
    {
        var input = inputs[0];
        var output = outputs[0];
        output.SetChannels(input.Channels);
        var threshold = _threshold.Values[0];
        var knee = _knee.Values[0];
        var ratio = _ratio.Values[0];
        var rate = Graph.SampleRate;
        var attack = Math.Exp(-1 / (Math.Max(_attack.Values[0], 1e-4) * rate));
        var release = Math.Exp(-1 / (Math.Max(_release.Values[0], 1e-4) * rate));
        var makeup = Math.Pow(1 / Math.Pow(10, Curve(0, threshold, knee, ratio) / 20), 0.6);
        for (var i = 0; i < IAudioGraph.Quantum; i++)
        {
            var peak = 0.0;
            for (var c = 0; c < input.Channels && !input.Silent; c++)
            {
                peak = Math.Max(peak, Math.Abs(input[c][i]));
            }

            var target = 1.0;
            if (peak > 1e-9)
            {
                var db = 20 * Math.Log10(peak);
                target = Math.Pow(10, (Curve(db, threshold, knee, ratio) - db) / 20);
            }

            var coefficient = target < _gain ? attack : release;
            _gain = target + (_gain - target) * coefficient;
            for (var c = 0; c < input.Channels; c++)
            {
                output[c][i] = input.Silent ? 0 : (float)(input[c][i] * _gain * makeup);
            }
        }

        _reduction = 20 * Math.Log10(_gain);
        output.Silent = input.Silent && _gain >= 0.9999;
        if (output.Silent)
        {
            output.Zero();
        }
    }
}
