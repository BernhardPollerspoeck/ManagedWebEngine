using System.Numerics;

namespace ManagedWebEngine.WebAudio;

/// <summary>The AudioDestinationNode: its input, mixed to the context's channels, is what the graph renders.</summary>
internal sealed class DestinationNode(AudioGraph graph, int channels)
    : AudioNode(graph, AudioNodeKind.Destination, 1, 1, channels, ChannelCountMode.Explicit)
{
    protected override void CheckChannelCount(int value)
    {
        if (value > Graph.Channels)
        {
            throw new WebAudioException("IndexSizeError", $"The channel count provided ({value}) is outside the range [1, {Graph.Channels}].");
        }
    }

    // A realtime destination with fewer channels than the device (channelCount below maxChannelCount) is mixed up to the
    // device's channels by the speaker rules.
    protected override void Process(AudioBus[] inputs, AudioBus[] outputs)
    {
        var input = inputs[0];
        if (input.Silent || input.Channels == Graph.Channels)
        {
            Copy(input, outputs[0]);
            return;
        }

        var output = outputs[0];
        output.SetChannels(Graph.Channels);
        output.Zero();
        Mixing.Mix(input, input.Channels, ChannelInterpretation, output, Graph.Channels);
        output.Silent = false;
    }
}

internal sealed class GainNode : AudioNode
{
    private readonly AudioParam _gain;

    public GainNode(AudioGraph graph) : base(graph, AudioNodeKind.Gain, 1, 1, 2, ChannelCountMode.Max) =>
        _gain = AddParam("gain", 1, float.MinValue, float.MaxValue);

    protected override void Process(AudioBus[] inputs, AudioBus[] outputs)
    {
        var input = inputs[0];
        var output = outputs[0];
        output.SetChannels(input.Channels);
        if (input.Silent)
        {
            output.Zero();
            return;
        }

        for (var c = 0; c < input.Channels; c++)
        {
            Mixing.Multiply(input[c], _gain.Values, output[c]);
        }

        output.Silent = false;
    }
}

/// <summary>The DelayNode: a ring buffer per channel read with linear interpolation.</summary>
internal sealed class DelayNode : AudioNode
{
    private readonly AudioParam _delay;
    private readonly float[][] _lines = new float[AudioBus.MaxChannels][];
    private readonly int _size;
    private int _write;
    private int _tail;
    private int _lineChannels = 1;
    private readonly byte[] _frameChannels;
    private readonly double[] _reads = new double[IAudioGraph.Quantum];
    private int _written;

    public DelayNode(AudioGraph graph, double maxDelayTime) : base(graph, AudioNodeKind.Delay, 1, 1, 2, ChannelCountMode.Max)
    {
        if (!(maxDelayTime > 0 && maxDelayTime < 180))
        {
            throw new WebAudioException("NotSupportedError", $"The max delay time provided ({maxDelayTime}) is outside the range (0, 180).");
        }

        _delay = AddParam("delayTime", 0, 0, (float)maxDelayTime);
        _size = (int)Math.Ceiling(maxDelayTime * graph.SampleRate) + IAudioGraph.Quantum + 1;
        _frameChannels = new byte[_size];
    }

    protected override long TailFrames => _size;

    protected override void Process(AudioBus[] inputs, AudioBus[] outputs)
    {
        var input = inputs[0];
        var output = outputs[0];
        if (input.Silent)
        {
            if (_tail <= 0)
            {
                output.SetChannels(1);
                output.Zero();
                return;
            }

            _tail -= IAudioGraph.Quantum;
        }
        else
        {
            _tail = _size;
            _written = Math.Max(_written, input.Channels);
        }

        // Every frame keeps the channel count of the input that wrote it (0: silent or never written), so the output has
        // the channel count of the delayed input it reads (Chrome, delaynode-channel-count-1).
        var inputChannels = input.Silent ? 0 : input.Channels;
        var rate = Graph.SampleRate;
        var channels = 0;
        for (var i = 0; i < IAudioGraph.Quantum; i++)
        {
            var w = (_write + i) % _size;
            _frameChannels[w] = (byte)inputChannels;
            var read = w - _delay.Values[i] * rate;
            if (read < 0)
            {
                read += _size;
            }

            var index = (int)read;
            _reads[i] = read;
            var fraction = read - index;
            channels = Math.Max(channels, _frameChannels[index % _size]);
            if (fraction > 0)
            {
                channels = Math.Max(channels, _frameChannels[(index + 1) % _size]);
            }
        }

        channels = Math.Max(channels, 1);
        output.SetChannels(channels);
        for (var c = 0; c < Math.Max(channels, _written); c++)
        {
            var line = _lines[c] ??= new float[_size];
            var source = input.Silent || c >= input.Channels ? null : input[c];
            var target = c < channels ? output[c] : null;
            for (var i = 0; i < IAudioGraph.Quantum; i++)
            {
                line[(_write + i) % _size] = source?[i] ?? 0;
                if (target is not null)
                {
                    var read = _reads[i];
                    var index = (int)read;
                    var fraction = (float)(read - index);
                    var a = line[index % _size];
                    var b = line[(index + 1) % _size];
                    target[i] = a + (b - a) * fraction;
                }
            }
        }

        _write = (_write + IAudioGraph.Quantum) % _size;
        output.Silent = false;
    }

    // In a cycle (Web Audio 1.21): the delay is at least one quantum, so the output reads only what earlier quanta wrote.
    protected override void ProcessCycleOutput(AudioBus[] outputs)
    {
        var output = outputs[0];
        output.SetChannels(_lineChannels);
        if (_tail <= 0)
        {
            output.Zero();
            output.Silent = true;
            return;
        }

        var rate = Graph.SampleRate;
        for (var c = 0; c < _lineChannels; c++)
        {
            var line = _lines[c] ??= new float[_size];
            var target = output[c];
            for (var i = 0; i < IAudioGraph.Quantum; i++)
            {
                var read = (_write + i) % _size - Math.Max(_delay.Values[i] * rate, IAudioGraph.Quantum);
                if (read < 0)
                {
                    read += _size;
                }

                var index = (int)read;
                var fraction = (float)(read - index);
                var a = line[index % _size];
                var b = line[(index + 1) % _size];
                target[i] = a + (b - a) * fraction;
            }
        }

        output.Silent = false;
    }

    protected override void ConsumeCycleInput(AudioBus[] inputs)
    {
        var input = inputs[0];
        if (input.Silent)
        {
            _tail -= IAudioGraph.Quantum;
        }
        else
        {
            _tail = _size;
            _lineChannels = input.Channels;
        }

        for (var c = 0; c < _lineChannels; c++)
        {
            var line = _lines[c] ??= new float[_size];
            var source = input.Silent || c >= input.Channels ? null : input[c];
            for (var i = 0; i < IAudioGraph.Quantum; i++)
            {
                line[(_write + i) % _size] = source?[i] ?? 0;
            }
        }

        _write = (_write + IAudioGraph.Quantum) % _size;
    }
}

/// <summary>The BiquadFilterNode with the coefficients of Web Audio 1.13.5 (the Audio EQ Cookbook).</summary>
internal sealed class BiquadFilterNode : AudioNode
{
    private readonly AudioParam _frequency;
    private readonly AudioParam _detune;
    private readonly AudioParam _q;
    private readonly AudioParam _gain;
    private readonly double[][] _state = new double[AudioBus.MaxChannels][];
    private string _type = "lowpass";

    public BiquadFilterNode(AudioGraph graph) : base(graph, AudioNodeKind.BiquadFilter, 1, 1, 2, ChannelCountMode.Max)
    {
        _frequency = AddParam("frequency", 350, 0, graph.SampleRate / 2);
        _detune = AddParam("detune", 0, -153600, 153600);
        _q = AddParam("Q", 1, float.MinValue, float.MaxValue);
        _gain = AddParam("gain", 0, float.MinValue, 1541);
    }

    // A filter rings on after its input fell silent: one second covers the decay of any stable filter of the page's audio range.
    protected override long TailFrames => (long)Graph.SampleRate;

    public override string GetText(string name) => name == "type" ? _type : base.GetText(name);

    public override void SetText(string name, string value)
    {
        lock (Graph.Sync)
        {
            _type = value;
        }
    }

    // b0, b1, b2, a1, a2, normalised by a0.
    private (double B0, double B1, double B2, double A1, double A2) Coefficients(double frequency, double detune, double q, double gain)
    {
        var f0 = frequency * Math.Pow(2, detune / 1200);
        var w0 = 2 * Math.PI * f0 / Graph.SampleRate;
        var cos = Math.Cos(w0);
        var sin = Math.Sin(w0);
        var a = Math.Pow(10, gain / 40);
        var alphaQ = sin / (2 * q);
        var alphaQdB = sin / (2 * Math.Pow(10, q / 20));
        var alphaS = sin / 2 * Math.Sqrt(2);
        var sqrtA2 = 2 * Math.Sqrt(a) * alphaS;
        // The limits Chrome takes where the cookbook's formulas divide by zero (Web Audio 1.13.5 leaves them open): a frequency
        // at 0 or at or past Nyquist, and Q at or below 0, for the filters whose alpha comes from Q.
        var normalized = 2 * f0 / Graph.SampleRate;
        if (_type is "bandpass" or "notch" or "allpass" or "peaking" && (!(normalized > 0 && normalized < 1) || !(q > 0)))
        {
            var edge = !(normalized > 0 && normalized < 1);
            var b = _type switch
            {
                "bandpass" => edge ? 0 : 1,
                "notch" => edge ? 1 : 0,
                "allpass" => edge ? 1 : -1,
                _ => edge ? 1 : a * a,
            };
            return (b, 0, 0, 0, 0);
        }

        double b0, b1, b2, a0, a1, a2;
        switch (_type)
        {
            case "highpass":
                (b0, b1, b2, a0, a1, a2) = ((1 + cos) / 2, -(1 + cos), (1 + cos) / 2, 1 + alphaQdB, -2 * cos, 1 - alphaQdB);
                break;
            case "bandpass":
                (b0, b1, b2, a0, a1, a2) = (alphaQ, 0, -alphaQ, 1 + alphaQ, -2 * cos, 1 - alphaQ);
                break;
            case "notch":
                (b0, b1, b2, a0, a1, a2) = (1, -2 * cos, 1, 1 + alphaQ, -2 * cos, 1 - alphaQ);
                break;
            case "allpass":
                (b0, b1, b2, a0, a1, a2) = (1 - alphaQ, -2 * cos, 1 + alphaQ, 1 + alphaQ, -2 * cos, 1 - alphaQ);
                break;
            case "peaking":
                (b0, b1, b2, a0, a1, a2) = (1 + alphaQ * a, -2 * cos, 1 - alphaQ * a, 1 + alphaQ / a, -2 * cos, 1 - alphaQ / a);
                break;
            case "lowshelf":
                b0 = a * (a + 1 - (a - 1) * cos + sqrtA2);
                b1 = 2 * a * (a - 1 - (a + 1) * cos);
                b2 = a * (a + 1 - (a - 1) * cos - sqrtA2);
                a0 = a + 1 + (a - 1) * cos + sqrtA2;
                a1 = -2 * (a - 1 + (a + 1) * cos);
                a2 = a + 1 + (a - 1) * cos - sqrtA2;
                break;
            case "highshelf":
                b0 = a * (a + 1 + (a - 1) * cos + sqrtA2);
                b1 = -2 * a * (a - 1 + (a + 1) * cos);
                b2 = a * (a + 1 + (a - 1) * cos - sqrtA2);
                a0 = a + 1 - (a - 1) * cos + sqrtA2;
                a1 = 2 * (a - 1 - (a + 1) * cos);
                a2 = a + 1 - (a - 1) * cos - sqrtA2;
                break;
            default:
                (b0, b1, b2, a0, a1, a2) = ((1 - cos) / 2, 1 - cos, (1 - cos) / 2, 1 + alphaQdB, -2 * cos, 1 - alphaQdB);
                break;
        }

        if (a0 == 0 || !double.IsFinite(a0))
        {
            return (1, 0, 0, 0, 0);
        }

        return (b0 / a0, b1 / a0, b2 / a0, a1 / a0, a2 / a0);
    }

    protected override void Process(AudioBus[] inputs, AudioBus[] outputs)
    {
        var input = inputs[0];
        var output = outputs[0];
        output.SetChannels(input.Channels);
        var varying = !(_frequency.Constant && _detune.Constant && _q.Constant && _gain.Constant);
        var k = Coefficients(_frequency.Values[0], _detune.Values[0], _q.Values[0], _gain.Values[0]);
        for (var c = 0; c < input.Channels; c++)
        {
            var s = _state[c] ??= new double[4];
            var x = input[c];
            var y = output[c];
            for (var i = 0; i < IAudioGraph.Quantum; i++)
            {
                if (varying && i > 0)
                {
                    k = Coefficients(_frequency.Values[i], _detune.Values[i], _q.Values[i], _gain.Values[i]);
                }

                var xi = input.Silent ? 0 : x[i];
                var yi = k.B0 * xi + k.B1 * s[0] + k.B2 * s[1] - k.A1 * s[2] - k.A2 * s[3];
                (s[1], s[0], s[3], s[2]) = (s[0], xi, s[2], yi);
                y[i] = (float)yi;
            }

            if (varying)
            {
                k = Coefficients(_frequency.Values[0], _detune.Values[0], _q.Values[0], _gain.Values[0]);
            }
        }

        output.Silent = false;
    }

    public override void GetFrequencyResponse(ReadOnlySpan<float> frequencies, Span<float> magnitude, Span<float> phase)
    {
        lock (Graph.Sync)
        {
            var k = Coefficients(_frequency.Value, _detune.Value, _q.Value, _gain.Value);
            Response(Graph.SampleRate, [k.B0, k.B1, k.B2], [1, k.A1, k.A2], frequencies, magnitude, phase);
        }
    }

    /// <summary>H(e^jω) = Σ b z^-k / Σ a z^-k at each frequency; NaN outside [0, Nyquist].</summary>
    internal static void Response(float rate, double[] b, double[] a, ReadOnlySpan<float> frequencies, Span<float> magnitude, Span<float> phase)
    {
        var nyquist = rate / 2;
        for (var i = 0; i < frequencies.Length; i++)
        {
            var f = frequencies[i];
            if (!(f >= 0 && f <= nyquist))
            {
                magnitude[i] = phase[i] = float.NaN;
                continue;
            }

            var omega = -Math.PI * f / nyquist;
            var z = new Complex(Math.Cos(omega), Math.Sin(omega));
            Complex numerator = 0, denominator = 0, power = 1;
            for (var n = 0; n < Math.Max(a.Length, b.Length); n++)
            {
                if (n < b.Length)
                {
                    numerator += b[n] * power;
                }

                if (n < a.Length)
                {
                    denominator += a[n] * power;
                }

                power *= z;
            }

            var h = numerator / denominator;
            magnitude[i] = (float)h.Magnitude;
            phase[i] = (float)h.Phase;
        }
    }
}

/// <summary>The IIRFilterNode: a direct form I filter of its normalised coefficients.</summary>
internal sealed class IirFilterNode : AudioNode
{
    private readonly double[] _b;
    private readonly double[] _a;
    private readonly double[][] _x = new double[AudioBus.MaxChannels][];
    private readonly double[][] _y = new double[AudioBus.MaxChannels][];
    private int _index;

    public IirFilterNode(AudioGraph graph, double[] feedforward, double[] feedback) : base(graph, AudioNodeKind.IIRFilter, 1, 1, 2, ChannelCountMode.Max)
    {
        if (feedforward.Length is 0 or > 20 || feedback.Length is 0 or > 20)
        {
            throw new WebAudioException("NotSupportedError", "The coefficient arrays must have between 1 and 20 elements.");
        }

        if (feedforward.All(v => v == 0))
        {
            throw new WebAudioException("InvalidStateError", "At least one feedforward coefficient must be non-zero.");
        }

        if (feedback[0] == 0)
        {
            throw new WebAudioException("InvalidStateError", "First feedback coefficient cannot be zero.");
        }

        _b = [.. feedforward.Select(v => v / feedback[0])];
        _a = [.. feedback.Select(v => v / feedback[0])];
    }

    // A filter rings on after its input fell silent: one second covers the decay of any stable filter of the page's audio range.
    protected override long TailFrames => (long)Graph.SampleRate;

    protected override void Process(AudioBus[] inputs, AudioBus[] outputs)
    {
        var input = inputs[0];
        var output = outputs[0];
        output.SetChannels(input.Channels);
        const int history = 32;
        var start = _index;
        for (var c = 0; c < input.Channels; c++)
        {
            var xs = _x[c] ??= new double[history];
            var ys = _y[c] ??= new double[history];
            var index = start;
            for (var i = 0; i < IAudioGraph.Quantum; i++)
            {
                xs[index] = input.Silent ? 0 : input[c][i];
                var y = 0.0;
                for (var k = 0; k < _b.Length; k++)
                {
                    y += _b[k] * xs[(index - k + history) % history];
                }

                for (var k = 1; k < _a.Length; k++)
                {
                    y -= _a[k] * ys[(index - k + history) % history];
                }

                ys[index] = y;
                output[c][i] = (float)y;
                index = (index + 1) % history;
            }

            _index = index;
        }

        output.Silent = false;
    }

    public override void GetFrequencyResponse(ReadOnlySpan<float> frequencies, Span<float> magnitude, Span<float> phase) =>
        BiquadFilterNode.Response(Graph.SampleRate, _b, _a, frequencies, magnitude, phase);
}

/// <summary>The WaveShaperNode: the curve of Web Audio 1.32 (no oversampling; the attribute is kept).</summary>
internal sealed class WaveShaperNode(AudioGraph graph) : AudioNode(graph, AudioNodeKind.WaveShaper, 1, 1, 2, ChannelCountMode.Max)
{
    private float[]? _curve;
    private string _oversample = "none";

    public override void SetCurve(float[]? curve)
    {
        if (curve is { Length: < 2 })
        {
            throw new WebAudioException("InvalidStateError", $"The curve length provided ({curve.Length}) is less than the minimum bound (2).");
        }

        lock (Graph.Sync)
        {
            _curve = curve is null ? null : (float[])curve.Clone();
        }
    }

    public override string GetText(string name) => name == "oversample" ? _oversample : base.GetText(name);

    public override void SetText(string name, string value) => _oversample = value;

    protected override void Process(AudioBus[] inputs, AudioBus[] outputs)
    {
        var input = inputs[0];
        if (_curve is not { } curve)
        {
            Copy(input, outputs[0]);
            return;
        }

        var output = outputs[0];
        output.SetChannels(input.Channels);
        var n = curve.Length;
        for (var c = 0; c < input.Channels; c++)
        {
            for (var i = 0; i < IAudioGraph.Quantum; i++)
            {
                var x = input.Silent ? 0 : input[c][i];
                var v = (n - 1) / 2.0 * (x + 1);
                float y;
                if (v <= 0)
                {
                    y = curve[0];
                }
                else if (v >= n - 1)
                {
                    y = curve[n - 1];
                }
                else
                {
                    var k = (int)v;
                    var f = (float)(v - k);
                    y = (1 - f) * curve[k] + f * curve[k + 1];
                }

                output[c][i] = y;
            }
        }

        output.Silent = false;
    }
}

/// <summary>The StereoPannerNode: equal-power panning of Web Audio 1.31.</summary>
internal sealed class StereoPannerNode : AudioNode
{
    private readonly AudioParam _pan;

    public StereoPannerNode(AudioGraph graph) : base(graph, AudioNodeKind.StereoPanner, 1, 1, 2, ChannelCountMode.ClampedMax) =>
        _pan = AddParam("pan", 0, -1, 1);

    protected override void CheckChannelCount(int value) => StereoLimits.Count(value);

    protected override void CheckChannelCountMode(ChannelCountMode value) => StereoLimits.Mode(value);

    protected override void Process(AudioBus[] inputs, AudioBus[] outputs)
    {
        var input = inputs[0];
        var output = outputs[0];
        output.SetChannels(2);
        if (input.Silent)
        {
            output.Zero();
            return;
        }

        for (var i = 0; i < IAudioGraph.Quantum; i++)
        {
            StereoLimits.Pan(input, i, _pan.Values[i], output);
        }

        output.Silent = false;
    }
}

/// <summary>The checks the stereo nodes share, and the stereo panner's equal-power law.</summary>
internal static class StereoLimits
{
    public static void Count(int value)
    {
        if (value > 2)
        {
            throw new WebAudioException("NotSupportedError", $"The channelCount provided ({value}) is outside the range [1, 2].");
        }
    }

    public static void Mode(ChannelCountMode value)
    {
        if (value == ChannelCountMode.Max)
        {
            throw new WebAudioException("NotSupportedError", "Panner and convolver nodes cannot be configured with a channelCountMode of 'max'.");
        }
    }

    /// <summary>
    /// Pans frame <paramref name="i"/> of the stereo panner; <paramref name="position"/> is the pan in [-1, 1]. The gains are
    /// computed in double precision, as Chrome does, so a hard pan leaves cos(pi/2) = 6.1e-17 and not the float's -4.4e-8.
    /// </summary>
    public static void Pan(AudioBus input, int i, float position, AudioBus output)
    {
        if (input.Channels == 1)
        {
            var x = (position + 1) / 2.0;
            output[0][i] = (float)(input[0][i] * Math.Cos(x * Math.PI / 2));
            output[1][i] = (float)(input[0][i] * Math.Sin(x * Math.PI / 2));
            return;
        }

        var l = input[0][i];
        var r = input[1][i];
        if (position <= 0)
        {
            var x = position + 1.0;
            output[0][i] = (float)(l + r * Math.Cos(x * Math.PI / 2));
            output[1][i] = (float)(r * Math.Sin(x * Math.PI / 2));
        }
        else
        {
            var x = (double)position;
            output[0][i] = (float)(l * Math.Cos(x * Math.PI / 2));
            output[1][i] = (float)(r + l * Math.Sin(x * Math.PI / 2));
        }
    }
}

/// <summary>
/// The PannerNode with the equal-power and HRTF panning models (<see cref="HrtfConvolver"/>), the three distance models and
/// the sound cone of Web Audio 1.27; a position, orientation or listener that changes within a quantum is followed sample by sample
/// (HRTF takes the quantum's first position, as Chrome).
/// </summary>
internal sealed class PannerNode : AudioNode
{
    private readonly AudioParam[] _position;
    private readonly AudioParam[] _orientation;
    private string _panningModel = "equalpower";
    private string _distanceModel = "inverse";
    private double _refDistance = 1;
    private double _maxDistance = 10000;
    private double _rolloff = 1;
    private double _coneInner = 360;
    private double _coneOuter = 360;
    private double _coneOuterGain;
    private readonly HrtfConvolver _hrtf = new();

    public PannerNode(AudioGraph graph) : base(graph, AudioNodeKind.Panner, 1, 1, 2, ChannelCountMode.ClampedMax)
    {
        _position = [AddParam("positionX", 0, float.MinValue, float.MaxValue), AddParam("positionY", 0, float.MinValue, float.MaxValue),
            AddParam("positionZ", 0, float.MinValue, float.MaxValue)];
        _orientation = [AddParam("orientationX", 1, float.MinValue, float.MaxValue), AddParam("orientationY", 0, float.MinValue, float.MaxValue),
            AddParam("orientationZ", 0, float.MinValue, float.MaxValue)];
    }

    protected override void CheckChannelCount(int value) => StereoLimits.Count(value);

    protected override void CheckChannelCountMode(ChannelCountMode value) => StereoLimits.Mode(value);

    // The HRTF responses ring on after the input fell silent.
    protected override long TailFrames => _panningModel == "HRTF" ? HrtfDatabase.Length(Graph.SampleRate) : 0;

    public override string GetText(string name) => name switch
    {
        "panningModel" => _panningModel,
        "distanceModel" => _distanceModel,
        _ => base.GetText(name),
    };

    public override void SetText(string name, string value)
    {
        lock (Graph.Sync)
        {
            if (name == "panningModel")
            {
                _panningModel = value;
            }
            else
            {
                _distanceModel = value;
            }
        }
    }

    public override double GetNumber(string name) => name switch
    {
        "refDistance" => _refDistance,
        "maxDistance" => _maxDistance,
        "rolloffFactor" => _rolloff,
        "coneInnerAngle" => _coneInner,
        "coneOuterAngle" => _coneOuter,
        "coneOuterGain" => _coneOuterGain,
        _ => base.GetNumber(name),
    };

    public override void SetNumber(string name, double value)
    {
        switch (name)
        {
            case "refDistance" when value < 0:
            case "rolloffFactor" when value < 0:
            case "maxDistance" when value <= 0:
                throw new WebAudioException("RangeError", $"The {name} provided ({value}) is outside the allowed range.");
            case "coneOuterGain" when value is < 0 or > 1:
                throw new WebAudioException("InvalidStateError", $"The coneOuterGain provided ({value}) is outside the range [0, 1].");
        }

        lock (Graph.Sync)
        {
            switch (name)
            {
                case "refDistance": _refDistance = value; break;
                case "maxDistance": _maxDistance = value; break;
                case "rolloffFactor": _rolloff = value; break;
                case "coneInnerAngle": _coneInner = value; break;
                case "coneOuterAngle": _coneOuter = value; break;
                case "coneOuterGain": _coneOuterGain = value; break;
                default: base.SetNumber(name, value); break;
            }
        }
    }

    protected override void Process(AudioBus[] inputs, AudioBus[] outputs)
    {
        var input = inputs[0];
        var output = outputs[0];
        output.SetChannels(2);
        var listener = new AudioParam[ListenerNames.Length];
        var varying = !(_position[0].Constant && _position[1].Constant && _position[2].Constant
            && _orientation[0].Constant && _orientation[1].Constant && _orientation[2].Constant);
        for (var n = 0; n < listener.Length; n++)
        {
            listener[n] = Graph.Listener(ListenerNames[n]);
            listener[n].Compute(Graph.Frame, Graph.Epoch);
            varying |= !listener[n].Constant;
        }

        var hrtf = _panningModel == "HRTF";
        if (input.Silent && !hrtf)
        {
            output.Zero();
            return;
        }

        // A position, orientation or listener that changes within the quantum (an automation or an input) is followed sample by
        // sample, as Chrome does for a-rate values; otherwise the quantum's first values hold for all of it.
        double azimuth = 0;
        double elevation = 0;
        float gain = 1;
        for (var i = 0; i < IAudioGraph.Quantum; i++)
        {
            if (i == 0 || varying)
            {
                var source = Point.At(_position, i);
                var position = Point.At(listener, i);
                (azimuth, elevation) = Angles(source, position, Point.At(listener, i, 3), Point.At(listener, i, 6));
                gain = (float)(DistanceGain((source - position).Length) * ConeGain(source, Point.At(_orientation, i), position));
            }

            if (!hrtf)
            {
                Pan(input, i, azimuth, output);
            }
            else if (i == 0)
            {
                _hrtf.Process(input, output, Graph.SampleRate, azimuth, elevation);
            }

            output[0][i] *= gain;
            output[1][i] *= gain;
        }

        output.Silent = false;
    }

    private static readonly string[] ListenerNames = ["positionX", "positionY", "positionZ", "forwardX", "forwardY", "forwardZ", "upX", "upY", "upZ"];

    /// <summary>
    /// Equal-power panning of Web Audio 1.27.4.1 from the azimuth in degrees. The gains are computed in double precision, as Chrome's
    /// equal-power panner does.
    /// </summary>
    private static void Pan(AudioBus input, int i, double azimuth, AudioBus output)
    {
        azimuth = Math.Clamp(azimuth, -180, 180);
        if (azimuth < -90)
        {
            azimuth = -180 - azimuth;
        }
        else if (azimuth > 90)
        {
            azimuth = 180 - azimuth;
        }

        if (input.Channels == 1)
        {
            var x = (azimuth + 90) / 180;
            output[0][i] = (float)(input[0][i] * Math.Cos(x * Math.PI / 2));
            output[1][i] = (float)(input[0][i] * Math.Sin(x * Math.PI / 2));
            return;
        }

        var l = input[0][i];
        var r = input[1][i];
        if (azimuth <= 0)
        {
            var x = (azimuth + 90) / 90;
            output[0][i] = (float)(l + r * Math.Cos(x * Math.PI / 2));
            output[1][i] = (float)(r * Math.Sin(x * Math.PI / 2));
        }
        else
        {
            var x = azimuth / 90;
            output[0][i] = (float)(l * Math.Cos(x * Math.PI / 2));
            output[1][i] = (float)(r + l * Math.Sin(x * Math.PI / 2));
        }
    }

    /// <summary>
    /// The azimuth and elevation of Web Audio 1.27.4 in degrees, in double precision: in float the dot product near ±1 loses
    /// enough that a hard pan is off by more than the pages allow.
    /// </summary>
    private static (double Azimuth, double Elevation) Angles(Point source, Point listener, Point forward, Point up)
    {
        var toSource = (source - listener).Normalized;
        var right = Point.Cross(forward, up).Normalized;
        if (toSource == default || right == default)
        {
            return (0, 0);
        }

        var front = forward.Normalized;
        var listenerUp = Point.Cross(right, front);
        var upness = Point.Dot(toSource, listenerUp);
        var elevation = 90 - 180 / Math.PI * Math.Acos(Math.Clamp(upness, -1, 1));
        var projected = (toSource - listenerUp * upness).Normalized;
        if (projected == default)
        {
            return (0, elevation);
        }

        var azimuth = 180 / Math.PI * Math.Acos(Math.Clamp(Point.Dot(projected, right), -1, 1));
        if (Point.Dot(projected, front) < 0)
        {
            azimuth = 360 - azimuth;
        }

        return (azimuth is >= 0 and <= 270 ? 90 - azimuth : 450 - azimuth, elevation);
    }

    private double DistanceGain(double distance)
    {
        var reference = _refDistance;
        return _distanceModel switch
        {
            "linear" => reference >= _maxDistance ? 1
                : 1 - Math.Clamp(_rolloff, 0, 1) * (Math.Max(Math.Min(distance, _maxDistance), reference) - reference) / (_maxDistance - reference),
            "exponential" => reference == 0 ? 0 : Math.Pow(Math.Max(distance, reference) / reference, -_rolloff),
            _ => reference == 0 && distance == 0 ? 1 : reference / (reference + _rolloff * (Math.Max(distance, reference) - reference)),
        };
    }

    private double ConeGain(Point source, Point orientation, Point listener)
    {
        if (orientation == default || _coneInner == 360 && _coneOuter == 360)
        {
            return 1;
        }

        var toListener = (listener - source).Normalized;
        if (toListener == default)
        {
            return 1;
        }

        var angle = 180 / Math.PI * Math.Acos(Math.Clamp(Point.Dot(toListener, orientation.Normalized), -1, 1));
        var inner = Math.Abs(_coneInner) / 2;
        var outer = Math.Abs(_coneOuter) / 2;
        if (angle <= inner)
        {
            return 1;
        }

        if (angle >= outer)
        {
            return _coneOuterGain;
        }

        var x = (angle - inner) / (outer - inner);
        return 1 - x + _coneOuterGain * x;
    }

    /// <summary>A point or vector of the panner's geometry in double precision.</summary>
    private readonly record struct Point(double X, double Y, double Z)
    {
        /// <summary>The point of three parameters (from <paramref name="first"/> on) at frame <paramref name="i"/>.</summary>
        public static Point At(AudioParam[] parameters, int i, int first = 0) =>
            new(parameters[first].Values[i], parameters[first + 1].Values[i], parameters[first + 2].Values[i]);

        public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);

        /// <summary>The unit vector, or zero for the zero vector (and one too short to have a direction).</summary>
        public Point Normalized => Length is var length && length > 0 && double.IsFinite(length) ? this * (1 / length) : default;

        public static Point operator -(Point a, Point b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

        public static Point operator *(Point a, double s) => new(a.X * s, a.Y * s, a.Z * s);

        public static double Dot(Point a, Point b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

        public static Point Cross(Point a, Point b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
    }
}

/// <summary>The ChannelSplitterNode: input channel n goes to output n.</summary>
internal sealed class ChannelSplitterNode : AudioNode
{
    public ChannelSplitterNode(AudioGraph graph, int outputs)
        : base(graph, AudioNodeKind.ChannelSplitter, 1, CheckCount(outputs), outputs, ChannelCountMode.Explicit, ChannelInterpretation.Discrete)
    {
    }

    internal static int CheckCount(int count) => count is >= 1 and <= AudioBus.MaxChannels ? count
        : throw new WebAudioException("IndexSizeError", $"The number of channels provided ({count}) is outside the range [1, {AudioBus.MaxChannels}].");

    protected override void CheckChannelCount(int value)
    {
        if (value != NumberOfOutputs)
        {
            throw new WebAudioException("InvalidStateError", "channelCount cannot be changed from the number of outputs.");
        }
    }

    protected override void CheckChannelCountMode(ChannelCountMode value)
    {
        if (value != ChannelCountMode.Explicit)
        {
            throw new WebAudioException("InvalidStateError", "channelCountMode cannot be changed from 'explicit'.");
        }
    }

    protected override void CheckChannelInterpretation(ChannelInterpretation value)
    {
        if (value != ChannelInterpretation.Discrete)
        {
            throw new WebAudioException("InvalidStateError", "channelInterpretation cannot be changed from 'discrete'.");
        }
    }

    protected override void Process(AudioBus[] inputs, AudioBus[] outputs)
    {
        var input = inputs[0];
        for (var n = 0; n < outputs.Length; n++)
        {
            var output = outputs[n];
            output.SetChannels(1);
            if (input.Silent || n >= input.Channels)
            {
                output.Zero();
                continue;
            }

            input[n].AsSpan().CopyTo(output[0]);
            output.Silent = false;
        }
    }
}

/// <summary>The ChannelMergerNode: input n (mixed to mono) becomes output channel n.</summary>
internal sealed class ChannelMergerNode : AudioNode
{
    public ChannelMergerNode(AudioGraph graph, int inputs)
        : base(graph, AudioNodeKind.ChannelMerger, ChannelSplitterNode.CheckCount(inputs), 1, 1, ChannelCountMode.Explicit)
    {
    }

    protected override void CheckChannelCount(int value)
    {
        if (value != 1)
        {
            throw new WebAudioException("InvalidStateError", "channelCount cannot be changed from 1.");
        }
    }

    protected override void CheckChannelCountMode(ChannelCountMode value)
    {
        if (value != ChannelCountMode.Explicit)
        {
            throw new WebAudioException("InvalidStateError", "channelCountMode cannot be changed from 'explicit'.");
        }
    }

    protected override void Process(AudioBus[] inputs, AudioBus[] outputs)
    {
        var output = outputs[0];
        output.SetChannels(inputs.Length);
        output.Zero();
        for (var n = 0; n < inputs.Length; n++)
        {
            if (!inputs[n].Silent)
            {
                inputs[n][0].AsSpan().CopyTo(output[n]);
                output.Silent = false;
            }
        }
    }
}
