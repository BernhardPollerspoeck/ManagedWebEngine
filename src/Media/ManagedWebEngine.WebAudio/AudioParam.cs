namespace ManagedWebEngine.WebAudio;

/// <summary>
/// An AudioParam (Web Audio 1.6): the intrinsic value, the automation timeline and the connected inputs, computed once per
/// quantum into <see cref="Values"/> (a value per frame for a-rate, the first one repeated for k-rate), clamped to the nominal
/// range.
/// </summary>
internal sealed class AudioParam : IAudioParam
{
    private enum EventKind : byte { SetValue, LinearRamp, ExponentialRamp, SetTarget, SetValueCurve }

    private sealed record Event(EventKind Kind, double Time, float Value)
    {
        public double TimeConstant { get; init; }

        public float[] Curve { get; init; } = [];

        public double Duration { get; init; }

        // The duration the curve's values are spread over: the scheduled one, also after cancelAndHoldAtTime cut it short.
        public double CurveDuration { get; init; }

        // When a ramp is the first event: the time and value it starts from (the call's).
        public double StartTime { get; init; }

        public float StartValue { get; init; }

        public double End => Kind == EventKind.SetValueCurve ? Time + Duration : Time;
    }

    private readonly AudioGraph _graph;
    private readonly List<Event> _events = [];
    // The value at each event's time (what a following ramp starts from, what a SetTarget decays from), computed when needed.
    private double[] _at = [];
    private bool _dirty = true;
    private float _intrinsic;
    private float _last;
    private long _computedEpoch = -1;

    public AudioParam(AudioGraph graph, float defaultValue, float min, float max, bool aRate, bool fixedRate = false)
    {
        _graph = graph;
        (DefaultValue, MinValue, MaxValue, _aRate, FixedRate) = (defaultValue, min, max, aRate, fixedRate);
        _intrinsic = _last = defaultValue;
    }

    private bool _aRate;

    /// <summary>The rate is fixed by its node (an AudioBufferSourceNode's playbackRate, a panner's): changing it is InvalidStateError.</summary>
    public bool FixedRate { get; }

    /// <summary>The nodes whose outputs are summed into the parameter (mixed down to mono).</summary>
    public List<(AudioNode Node, int Output)> Inputs { get; } = [];

    /// <summary>The parameter's values of the current quantum.</summary>
    public float[] Values { get; } = new float[IAudioGraph.Quantum];

    /// <summary>Whether the values of the current quantum all are the same (no automation, no input).</summary>
    public bool Constant { get; private set; } = true;

    public float DefaultValue { get; }

    public float MinValue { get; }

    public float MaxValue { get; }

    public bool IsARate
    {
        get => _aRate;
        set
        {
            lock (_graph.Sync)
            {
                if (FixedRate && value != _aRate)
                {
                    throw new WebAudioException("InvalidStateError", "The automation rate of this AudioParam cannot be changed.");
                }

                _aRate = value;
            }
        }
    }

    public float Value
    {
        get
        {
            lock (_graph.Sync)
            {
                return _last;
            }
        }
        set
        {
            lock (_graph.Sync)
            {
                if (_events.Count == 0)
                {
                    _intrinsic = value;
                    _last = Math.Clamp(value, MinValue, MaxValue);
                }
                else
                {
                    Insert(new Event(EventKind.SetValue, _graph.CurrentTime, value));
                }
            }
        }
    }

    public void SetValueAtTime(float value, double time)
    {
        CheckTime(time);
        lock (_graph.Sync)
        {
            Insert(new Event(EventKind.SetValue, time, value));
        }
    }

    public void LinearRampToValueAtTime(float value, double time)
    {
        CheckTime(time);
        lock (_graph.Sync)
        {
            Insert(new Event(EventKind.LinearRamp, time, value) { StartTime = _graph.CurrentTime, StartValue = _last });
        }
    }

    public void ExponentialRampToValueAtTime(float value, double time)
    {
        CheckTime(time);
        if (value == 0)
        {
            throw new WebAudioException("RangeError", "The float target value provided (0) should not be in the range (-1.40130e-45, 1.40130e-45).");
        }

        lock (_graph.Sync)
        {
            Insert(new Event(EventKind.ExponentialRamp, time, value) { StartTime = _graph.CurrentTime, StartValue = _last });
        }
    }

    public void SetTargetAtTime(float target, double time, double timeConstant)
    {
        CheckTime(time);
        if (!(timeConstant >= 0) || double.IsInfinity(timeConstant))
        {
            throw new WebAudioException("RangeError", $"Time constant must be non-negative: {timeConstant}");
        }

        lock (_graph.Sync)
        {
            Insert(timeConstant == 0 ? new Event(EventKind.SetValue, time, target) : new Event(EventKind.SetTarget, time, target) { TimeConstant = timeConstant });
        }
    }

    public void SetValueCurveAtTime(float[] values, double time, double duration)
    {
        CheckTime(time);
        if (!(duration > 0) || double.IsInfinity(duration))
        {
            throw new WebAudioException("RangeError", $"The duration provided ({duration}) is less than or equal to the minimum bound (0).");
        }

        if (values.Length < 2)
        {
            throw new WebAudioException("InvalidStateError", $"The curve length provided ({values.Length}) is less than the minimum bound (2).");
        }

        lock (_graph.Sync)
        {
            Insert(new Event(EventKind.SetValueCurve, time, values[^1]) { Curve = (float[])values.Clone(), Duration = duration, CurveDuration = duration });
        }
    }

    public void CancelScheduledValues(double time)
    {
        CheckTime(time);
        lock (_graph.Sync)
        {
            // Web Audio 1.6.2: also a value curve still running at the cancel time goes, with everything after it, as in Chrome's
            // AudioParamTimeline::CancelScheduledValues.
            var first = _events.FindIndex(e => e.Time >= time || e.Kind == EventKind.SetValueCurve && e.End > time);
            if (first >= 0)
            {
                _events.RemoveRange(first, _events.Count - first);
            }

            _dirty = true;
        }
    }

    public void CancelAndHoldAtTime(double time)
    {
        CheckTime(time);
        lock (_graph.Sync)
        {
            // A value curve that starts at the cancel time goes with everything after it and the value before it is held, as in
            // Chrome's AudioParamTimeline::CancelAndHoldAtTime.
            var curveNow = _events.FindIndex(e => e.Kind == EventKind.SetValueCurve && e.Time == time);
            if (curveNow >= 0)
            {
                _events.RemoveRange(curveNow, _events.Count - curveNow);
                _dirty = true;
            }

            Prepare();
            var held = (float)ValueAt(time, Segment(time));
            var next = _events.FindIndex(e => e.Time > time);
            var nextEvent = next >= 0 ? _events[next] : null;
            var previous = Segment(time) is var index and >= 0 ? _events[index] : null;
            _events.RemoveAll(e => e.Time > time);
            if (nextEvent is { Kind: EventKind.LinearRamp or EventKind.ExponentialRamp })
            {
                _events.Add(nextEvent with { Time = time, Value = held });
            }
            else if (previous is { Kind: EventKind.SetValueCurve } curve && curve.End > time)
            {
                // The curve ends at the time: its remaining part is cut off, the held value stays.
                _events[_events.IndexOf(curve)] = curve with { Duration = time - curve.Time, Value = held };
                _events.Add(new Event(EventKind.SetValue, time, held));
            }
            else if (previous is { Kind: EventKind.SetTarget })
            {
                _events.Add(new Event(EventKind.SetValue, time, held));
            }

            _dirty = true;
        }
    }

    private static void CheckTime(double time)
    {
        if (!(time >= 0) || double.IsInfinity(time))
        {
            throw new WebAudioException(double.IsFinite(time) ? "RangeError" : "TypeError", $"The time provided ({time}) is less than the minimum bound (0).");
        }
    }

    // Inserts after the events of the same time (Web Audio 1.6.3), refusing overlaps with a value curve (NotSupportedError).
    private void Insert(Event added)
    {
        // An event in the past starts now (Web Audio 1.6.3: a start or end time before currentTime is clamped to it).
        if (added.Time < _graph.CurrentTime)
        {
            added = added with { Time = _graph.CurrentTime };
        }

        foreach (var e in _events)
        {
            // Web Audio 1.6.2: no event in [T, T + D) of a curve, and no event after a new curve's T and before its end; an event at
            // a new curve's own start time is fine (a ramp or a set value that ends where the curve begins).
            var overlaps = e.Kind == EventKind.SetValueCurve && added.Time >= e.Time && added.Time < e.End
                || added.Kind == EventKind.SetValueCurve && e.Time > added.Time && e.Time < added.End;
            if (overlaps)
            {
                throw new WebAudioException("NotSupportedError", $"setValueCurveAtTime overlaps an event at {e.Time} (curve from {(e.Kind == EventKind.SetValueCurve ? e.Time : added.Time)}).");
            }
        }

        var index = _events.FindLastIndex(e => e.Time <= added.Time) + 1;
        _events.Insert(index, added);
        _dirty = true;
    }

    private void Prepare()
    {
        if (!_dirty)
        {
            return;
        }

        _dirty = false;
        _at = new double[_events.Count];
        for (var k = 0; k < _events.Count; k++)
        {
            var e = _events[k];
            _at[k] = e.Kind switch
            {
                EventKind.SetValue or EventKind.LinearRamp or EventKind.ExponentialRamp => e.Value,
                EventKind.SetValueCurve => e.Curve[0],
                _ => k == 0 ? _intrinsic : Hold(k - 1, e.Time),
            };
        }
    }

    // The index of the last event at or before the time; -1 before the first.
    private int Segment(double time)
    {
        var low = 0;
        var high = _events.Count - 1;
        var found = -1;
        while (low <= high)
        {
            var mid = (low + high) / 2;
            if (_events[mid].Time <= time)
            {
                found = mid;
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        return found;
    }

    // The value at the time, which lies in the segment after event k (k = -1: before the first event).
    private double ValueAt(double time, int k)
    {
        if (k + 1 < _events.Count && _events[k + 1] is { Kind: EventKind.LinearRamp or EventKind.ExponentialRamp } ramp)
        {
            double t0;
            double v0;
            if (k < 0)
            {
                (t0, v0) = (ramp.StartTime, ramp.StartValue);
            }
            else if (_events[k].Kind == EventKind.SetValueCurve)
            {
                (t0, v0) = (_events[k].End, _events[k].Curve[^1]);
            }
            else if (_events[k].Kind == EventKind.SetTarget && _events[k].Time < ramp.StartTime)
            {
                // Web Audio 1.6.3: a ramp after a SetTarget that had started when the ramp was scheduled starts from the time
                // it was scheduled and the SetTarget's value then.
                (t0, v0) = (ramp.StartTime, Hold(k, ramp.StartTime));
            }
            else
            {
                (t0, v0) = (_events[k].Time, _at[k]);
            }

            if (time < t0)
            {
                return v0;
            }

            var span = ramp.Time - t0;
            var fraction = span <= 0 ? 1 : (time - t0) / span;
            if (ramp.Kind == EventKind.LinearRamp)
            {
                // In float, as Chrome's AudioParamTimeline::ProcessLinearRamp: value1 + x * (value2 - value1). So a ramp on a
                // parameter and the same ramp on the input that adds to its value give the same float (k-rate-audiobuffersource-connections).
                if (span <= 0)
                {
                    return ramp.Value;
                }

                // A span at or below FLT_MIN would overflow 1 / span in float (and 0 * infinity is NaN): Chrome takes 0 there.
                var x = (float)((time - t0) * (span <= 1.17549435E-38 ? 0f : (float)(1 / span)));
                return (float)v0 + x * ((float)ramp.Value - (float)v0);
            }

            return v0 == 0 || v0 * ramp.Value < 0 ? v0 : v0 * Math.Pow(ramp.Value / v0, fraction);
        }

        return k < 0 ? _intrinsic : Hold(k, time);
    }

    // The value in the segment after event k when no ramp follows it.
    private double Hold(int k, double time)
    {
        var e = _events[k];
        switch (e.Kind)
        {
            case EventKind.SetTarget:
                return e.Value + (_at[k] - e.Value) * Math.Exp(-(time - e.Time) / e.TimeConstant);
            case EventKind.SetValueCurve when time < e.End:
                var n = e.Curve.Length;
                var position = (n - 1) * (time - e.Time) / e.CurveDuration;
                var index = (int)Math.Floor(position);
                if (index >= n - 1)
                {
                    return e.Curve[n - 1];
                }

                return e.Curve[index] + (e.Curve[index + 1] - e.Curve[index]) * (position - index);
            default:
                return e.Value;
        }
    }

    /// <summary>Computes the values of the quantum that starts at <paramref name="frame"/>; once per quantum.</summary>
    public void Compute(long frame, long epoch)
    {
        if (_computedEpoch == epoch)
        {
            return;
        }

        _computedEpoch = epoch;
        var rate = _graph.SampleRate;
        var count = _aRate ? Values.Length : 1;
        if (_events.Count == 0)
        {
            Array.Fill(Values, _intrinsic);
            Constant = true;
        }
        else
        {
            Prepare();
            var start = frame / (double)rate;
            var k = Segment(start);
            for (var i = 0; i < count; i++)
            {
                var time = (frame + i) / (double)rate;
                while (k + 1 < _events.Count && _events[k + 1].Time <= time)
                {
                    k++;
                }

                Values[i] = (float)ValueAt(time, k);
            }

            if (!_aRate)
            {
                Array.Fill(Values, Values[0]);
            }

            Constant = !_aRate;
            // Past events that no longer matter keep the timeline short: what they left becomes the intrinsic value.
            if (k >= 1 && _events[k].Kind is EventKind.SetValue or EventKind.LinearRamp or EventKind.ExponentialRamp && k + 1 >= _events.Count)
            {
                _intrinsic = _events[k].Value;
                _events.Clear();
                _dirty = true;
            }
        }

        // The value attribute is the intrinsic value (Web Audio 1.6.3, [[current value]]): what the inputs add is not part of it.
        var intrinsic = Values[0];
        if (Inputs.Count > 0)
        {
            Constant = false;
            foreach (var (node, output) in Inputs)
            {
                var bus = node.Pull(output);
                if (bus.Silent)
                {
                    continue;
                }

                var mono = bus.Mono();
                for (var i = 0; i < Values.Length; i++)
                {
                    Values[i] += _aRate ? mono[i] : mono[0];
                }
            }
        }

        for (var i = 0; i < Values.Length; i++)
        {
            var v = Values[i];
            Values[i] = float.IsNaN(v) ? DefaultValue : Math.Clamp(v, MinValue, MaxValue);
        }

        _last = Inputs.Count == 0 ? Values[0] : float.IsNaN(intrinsic) ? DefaultValue : Math.Clamp(intrinsic, MinValue, MaxValue);
    }
}
