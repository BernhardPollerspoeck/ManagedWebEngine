namespace ManagedWebEngine.WebAudio;

/// <summary>
/// An AudioScheduledSourceNode: silent until its start frame, playing until its stop frame (or its own end), then ended once.
/// </summary>
internal abstract class ScheduledSourceNode(AudioGraph graph, AudioNodeKind kind)
    : AudioNode(graph, kind, 0, 1, 2, ChannelCountMode.Max)
{
    private double _startTime = -1;
    private double _stopTime = double.PositiveInfinity;
    private bool _ended;

    protected bool Started => _startTime >= 0;

    /// <summary>The start time in seconds (fractional frames give a sub-sample offset).</summary>
    protected double StartTime => _startTime;

    public override void Start(double when, double offset, double duration)
    {
        if (!(when >= 0) || double.IsInfinity(when))
        {
            throw new WebAudioException("RangeError", $"The start time provided ({when}) is less than the minimum bound (0).");
        }

        lock (Graph.Sync)
        {
            if (Started)
            {
                throw new WebAudioException("InvalidStateError", "cannot call start more than once.");
            }

            _startTime = when;
            OnStart(offset, duration);
        }
    }

    /// <summary>What a node does at start with its offset and duration (a buffer source).</summary>
    protected virtual void OnStart(double offset, double duration)
    {
    }

    public override void Stop(double when)
    {
        if (!(when >= 0) || double.IsInfinity(when))
        {
            throw new WebAudioException("RangeError", $"The stop time provided ({when}) is less than the minimum bound (0).");
        }

        lock (Graph.Sync)
        {
            if (!Started)
            {
                throw new WebAudioException("InvalidStateError", "cannot call stop without calling start first.");
            }

            _stopTime = when;
        }
    }

    internal override bool KeepsProcessing => Started && !_ended;

    /// <summary>Ends the source now (a buffer played to its end).</summary>
    protected void Finish()
    {
        if (!_ended)
        {
            _ended = true;
            Graph.NoteEnded(this);
        }
    }

    protected sealed override void Process(AudioBus[] inputs, AudioBus[] outputs)
    {
        var output = outputs[0];
        if (Started && EndsAtOnce)
        {
            Finish();
        }

        // A source that is not playing (not started, or ended) outputs one silent channel, whatever its buffer (Chrome).
        if (_ended || !Started)
        {
            output.SetChannels(1);
            output.Zero();
            return;
        }

        var rate = Graph.SampleRate;
        var frame = Graph.Frame;
        var startFrame = (long)Math.Ceiling(_startTime * rate - 1e-9);
        var stopFrame = double.IsPositiveInfinity(_stopTime) ? long.MaxValue : (long)Math.Ceiling(_stopTime * rate - 1e-9);
        var from = (int)Math.Clamp(startFrame - frame, 0, IAudioGraph.Quantum);
        var to = (int)Math.Clamp(stopFrame - frame, 0, IAudioGraph.Quantum);
        output.SetChannels(OutputChannels);
        output.Zero();
        if (from < to)
        {
            Generate(output, from, to);
            output.Silent = false;
        }

        if (stopFrame <= frame + IAudioGraph.Quantum && stopFrame >= startFrame || stopFrame < startFrame && startFrame < frame + IAudioGraph.Quantum)
        {
            Finish();
        }
    }

    protected virtual int OutputChannels => 1;

    /// <summary>Whether the started source ends in its next quantum, before its start time (a buffer source without a buffer).</summary>
    protected virtual bool EndsAtOnce => false;

    /// <summary>Writes the frames [from, to) of the quantum into the zeroed bus.</summary>
    protected abstract void Generate(AudioBus output, int from, int to);
}

internal sealed class ConstantSourceNode : ScheduledSourceNode
{
    private readonly AudioParam _offset;

    public ConstantSourceNode(AudioGraph graph) : base(graph, AudioNodeKind.ConstantSource) =>
        _offset = AddParam("offset", 1, float.MinValue, float.MaxValue);

    protected override void Generate(AudioBus output, int from, int to) => _offset.Values.AsSpan(from, to - from).CopyTo(output[0].AsSpan(from));
}

/// <summary>The OscillatorNode: band-limited wavetables for the built-in waves and custom PeriodicWaves, an exact sine.</summary>
internal sealed class OscillatorNode : ScheduledSourceNode
{
    private const int TableSize = 4096;

    private readonly AudioParam _frequency;
    private readonly AudioParam _detune;
    private readonly Dictionary<int, float[]> _tables = [];
    private string _type = "sine";
    private float[] _real = [];
    private float[] _imag = [];
    private bool _normalize = true;
    private double _scale = 1;
    private double _phase;

    public OscillatorNode(AudioGraph graph) : base(graph, AudioNodeKind.Oscillator)
    {
        var nyquist = graph.SampleRate / 2;
        _frequency = AddParam("frequency", 440, -nyquist, nyquist);
        _detune = AddParam("detune", 0, -153600, 153600);
    }

    public override string GetText(string name) => name == "type" ? _type : base.GetText(name);

    public override void SetText(string name, string value)
    {
        if (name != "type")
        {
            base.SetText(name, value);
            return;
        }

        if (value == "custom")
        {
            throw new WebAudioException("InvalidStateError", "'type' cannot be set directly to 'custom'.  Use setPeriodicWave() to create a custom Oscillator type.");
        }

        lock (Graph.Sync)
        {
            _type = value;
            var count = TableSize / 2;
            (_real, _imag) = (new float[count], new float[count]);
            for (var n = 1; n < count; n++)
            {
                _imag[n] = value switch
                {
                    "square" => (float)(2 / (n * Math.PI) * (1 - Math.Pow(-1, n))),
                    "sawtooth" => (float)(Math.Pow(-1, n + 1) * 2 / (n * Math.PI)),
                    "triangle" => (float)(8 * Math.Sin(n * Math.PI / 2) / Math.Pow(Math.PI * n, 2)),
                    _ => 0,
                };
            }

            _normalize = false;
            Reset();
        }
    }

    public override void SetPeriodicWave(float[] real, float[] imag, bool disableNormalization)
    {
        lock (Graph.Sync)
        {
            (_type, _real, _imag, _normalize) = ("custom", real, imag, !disableNormalization);
            Reset();
        }
    }

    private void Reset()
    {
        _tables.Clear();
        _scale = 1;
        if (_normalize)
        {
            var full = Table(int.MaxValue, normalized: false);
            var max = full.Max(MathF.Abs);
            _scale = max > 0 ? 1 / max : 1;
            _tables.Clear();
        }
    }

    // The wave with at most `partials` partials (a power of two bucket), so no partial lies above Nyquist.
    private float[] Table(int partials, bool normalized = true)
    {
        var count = Math.Min(Math.Max(_real.Length, _imag.Length), TableSize / 2);
        var limit = Math.Min(partials, count - 1);
        var bucket = limit <= 0 ? 0 : 1 << (int)Math.Log2(limit);
        if (limit == count - 1)
        {
            bucket = limit;
        }

        if (_tables.TryGetValue(bucket, out var table))
        {
            return table;
        }

        table = new float[TableSize + 1];
        for (var n = 1; n <= bucket; n++)
        {
            var a = n < _real.Length ? _real[n] : 0;
            var b = n < _imag.Length ? _imag[n] : 0;
            if (a == 0 && b == 0)
            {
                continue;
            }

            for (var i = 0; i < TableSize; i++)
            {
                var x = 2 * Math.PI * n * i / TableSize;
                table[i] += (float)(a * Math.Cos(x) + b * Math.Sin(x));
            }
        }

        if (normalized && _scale != 1)
        {
            for (var i = 0; i < TableSize; i++)
            {
                table[i] *= (float)_scale;
            }
        }

        table[TableSize] = table[0];
        _tables[bucket] = table;
        return table;
    }

    protected override void Generate(AudioBus output, int from, int to)
    {
        var data = output[0];
        var rate = Graph.SampleRate;
        var nyquist = rate / 2;
        var frequency = _frequency.Values;
        var detune = _detune.Values;
        for (var i = from; i < to; i++)
        {
            var f = frequency[i] * Math.Pow(2, detune[i] / 1200.0);
            // At or above Nyquist no partial is left: the oscillator is silent and its phase stands (Chrome).
            if (!double.IsFinite(f) || Math.Abs(f) >= nyquist)
            {
                data[i] = 0;
                continue;
            }

            if (_type == "sine")
            {
                data[i] = (float)Math.Sin(2 * Math.PI * _phase);
            }
            else
            {
                var table = Table(f == 0 ? int.MaxValue : (int)(nyquist / Math.Abs(f)));
                var position = _phase * TableSize;
                var index = (int)position;
                var fraction = (float)(position - index);
                data[i] = table[index] + (table[index + 1] - table[index]) * fraction;
            }

            _phase += f / rate;
            _phase -= Math.Floor(_phase);
        }
    }
}

/// <summary>The AudioBufferSourceNode: plays its buffer with linear interpolation, looping, offset, duration and playback rate.</summary>
internal sealed class BufferSourceNode : ScheduledSourceNode
{
    private readonly AudioParam _playbackRate;
    private readonly AudioParam _detune;
    private AudioBufferData? _buffer;
    private bool _bufferSet;
    private bool _startedWithoutBuffer;
    private bool _loop;
    private double _loopStart;
    private double _loopEnd;
    private double _offset;
    private double _duration = double.PositiveInfinity;
    private double _position = double.NaN;
    private double _played;

    public BufferSourceNode(AudioGraph graph) : base(graph, AudioNodeKind.AudioBufferSource)
    {
        _playbackRate = AddParam("playbackRate", 1, float.MinValue, float.MaxValue, aRate: false, fixedRate: true);
        _detune = AddParam("detune", 0, float.MinValue, float.MaxValue, aRate: false, fixedRate: true);
    }

    protected override int OutputChannels => _buffer?.Channels.Length ?? 1;

    // Started with a null buffer, the source plays nothing and ends at once; a buffer set later is ignored (Chrome).
    protected override bool EndsAtOnce => _startedWithoutBuffer;

    public override void SetBuffer(AudioBufferData? buffer)
    {
        lock (Graph.Sync)
        {
            if (buffer is not null && _bufferSet)
            {
                throw new WebAudioException("InvalidStateError", "Cannot set buffer to non-null after it has been already been set to a non-null buffer");
            }

            _bufferSet |= buffer is not null;
            _buffer = buffer;
        }
    }

    public override double GetNumber(string name) => name switch
    {
        "loop" => _loop ? 1 : 0,
        "loopStart" => _loopStart,
        "loopEnd" => _loopEnd,
        _ => base.GetNumber(name),
    };

    public override void SetNumber(string name, double value)
    {
        lock (Graph.Sync)
        {
            switch (name)
            {
                case "loop":
                    _loop = value != 0;
                    break;
                case "loopStart":
                    _loopStart = value;
                    break;
                case "loopEnd":
                    _loopEnd = value;
                    break;
                default:
                    base.SetNumber(name, value);
                    break;
            }
        }
    }

    protected override void OnStart(double offset, double duration)
    {
        if (!(offset >= 0) || !(duration >= 0))
        {
            throw new WebAudioException("RangeError", $"The offset or duration provided ({offset}, {duration}) is less than the minimum bound (0).");
        }

        (_offset, _duration) = (offset, duration);
        _startedWithoutBuffer = _buffer is null;
    }

    protected override void Generate(AudioBus output, int from, int to)
    {
        if (_buffer is not { Length: > 0 } buffer)
        {
            return;
        }

        var bufferRate = buffer.SampleRate;
        var length = buffer.Length;
        var bufferDuration = length / (double)bufferRate;
        var rate = _playbackRate.Values[0] * Math.Pow(2, _detune.Values[0] / 1200.0);
        var step = rate * bufferRate / Graph.SampleRate;
        var loopStart = _loopStart;
        var loopEnd = _loopEnd;
        // A negative loopStart counts as 0; loopEnd at or below 0, or not after loopStart, loops the whole buffer (Chrome).
        var loops = _loop && loopEnd > 0 && Math.Max(loopStart, 0) < loopEnd;
        var startFrame = loops ? Math.Clamp(loopStart, 0, bufferDuration) * bufferRate : 0;
        var endFrame = loops ? Math.Min(loopEnd, bufferDuration) * bufferRate : length;
        if (_loop && !loops)
        {
            (startFrame, endFrame) = (0, length);
        }

        if (double.IsNaN(_position))
        {
            var offset = Math.Clamp(_offset, 0, bufferDuration);
            if (_loop && step >= 0 && offset >= endFrame / bufferRate)
            {
                offset = startFrame / bufferRate;
            }
            else if (_loop && step < 0 && offset < startFrame / bufferRate)
            {
                // Played backwards, an offset before the loop starts at loopStart; one after the loop plays down into it.
                offset = startFrame / bufferRate;
            }

            // The sub-sample start: the first played frame lies a fraction after the start time.
            // A start in an earlier quantum (a context that was already running) has no fraction; a start time a hair after
            // its frame (rounding of k / sampleRate) none either, or the position would begin before the buffer.
            var exactStart = StartTime * Graph.SampleRate;
            var firstFrame = Math.Ceiling(exactStart - 1e-9);
            var late = firstFrame < Graph.Frame ? 0 : Math.Max(firstFrame - exactStart, 0);
            _position = offset * bufferRate + late * step;

            // The duration counts from the start time, so the fraction before the first frame is already played.
            _played = late * Math.Abs(step);
        }

        var maxPlayed = _duration * bufferRate;
        for (var i = from; i < to; i++)
        {
            if (_loop)
            {
                var span = endFrame - startFrame;
                if (span > 0)
                {
                    if (_position >= endFrame && step >= 0)
                    {
                        _position = startFrame + (_position - endFrame) % span;
                    }
                    else if (_position < startFrame && step < 0)
                    {
                        _position = endFrame - (startFrame - _position) % span;
                    }
                }
            }
            else if (_position >= length && step >= 0 || _position < 0)
            {
                Finish();
                return;
            }

            if (_played >= maxPlayed)
            {
                Finish();
                return;
            }

            if (_position >= length)
            {
                // Played backwards from the end of the buffer (or past it): silence until the position is inside the buffer.
                _position += step;
                _played += Math.Abs(step);
                continue;
            }

            var index = (int)Math.Floor(_position);
            var fraction = (float)(_position - index);
            for (var c = 0; c < buffer.Channels.Length; c++)
            {
                var samples = buffer.Channels[c];
                var a = samples[Math.Clamp(index, 0, length - 1)];
                var next = index + 1;
                if (next >= endFrame && _loop)
                {
                    next = (int)startFrame;
                }

                // Past the last frame (no loop) the line through the last two frames goes on, as Chrome extrapolates.
                var b = next < length ? samples[next] : length > 1 ? 2 * a - samples[length - 2] : a;
                output[c][i] = fraction == 0 ? a : a + (b - a) * fraction;
            }

            _position += step;
            _played += Math.Abs(step);
        }
    }
}
