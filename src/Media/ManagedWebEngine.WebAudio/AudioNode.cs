namespace ManagedWebEngine.WebAudio;

/// <summary>
/// The common part of every node: its inputs (the connected outputs, mixed to the computed channel count), its outputs (one
/// bus each, computed once per quantum when pulled), its parameters and the channel attributes. A node type implements
/// <see cref="Process"/>; the members it does not have throw <see cref="NotSupportedException"/>.
/// </summary>
internal abstract class AudioNode : IAudioNode
{
    private readonly List<(AudioNode Node, int Output)>[] _inputs;
    private readonly AudioBus[] _inputBuses;
    private readonly Dictionary<string, AudioParam> _params = [];
    private long _epoch = -1;
    private int _channelCount;
    private ChannelCountMode _mode;
    private ChannelInterpretation _interpretation;

    protected AudioNode(AudioGraph graph, AudioNodeKind kind, int inputs, int outputs, int channelCount, ChannelCountMode mode,
        ChannelInterpretation interpretation = ChannelInterpretation.Speakers)
    {
        Graph = graph;
        Kind = kind;
        Id = graph.NextId();
        _inputs = [.. Enumerable.Range(0, inputs).Select(_ => new List<(AudioNode, int)>())];
        _inputBuses = [.. Enumerable.Range(0, inputs).Select(_ => new AudioBus(1))];
        Outputs = [.. Enumerable.Range(0, outputs).Select(_ => new AudioBus(1))];
        (_channelCount, _mode, _interpretation) = (channelCount, mode, interpretation);
    }

    protected AudioGraph Graph { get; }

    protected AudioBus[] Outputs { get; }

    /// <summary>The connections from this node's outputs: to nodes (output, node, input) and to parameters.</summary>
    internal List<(int Output, AudioNode Node, int Input)> NodeTargets { get; } = [];

    internal List<(int Output, AudioParam Param)> ParamTargets { get; } = [];

    public int Id { get; }

    public AudioNodeKind Kind { get; }

    public int NumberOfInputs => _inputs.Length;

    public int NumberOfOutputs => IsSink ? 0 : Outputs.Length;

    /// <summary>
    /// A node without outputs for the page that still renders every quantum (a MediaStreamAudioDestinationNode, an
    /// AudioWorkletNode with no output): it keeps one bus of its own, which nothing can connect to.
    /// </summary>
    protected virtual bool IsSink => false;

    /// <summary>Whether the graph pulls this node every quantum, also when the destination does not reach it.</summary>
    internal bool Renders => Outputs.Length > 0;

    public int ChannelCount
    {
        get => _channelCount;
        set
        {
            lock (Graph.Sync)
            {
                if (value < 1 || value > AudioBus.MaxChannels)
                {
                    throw new WebAudioException("NotSupportedError", $"The channel count provided ({value}) is outside the range [1, {AudioBus.MaxChannels}].");
                }

                CheckChannelCount(value);
                _channelCount = value;
            }
        }
    }

    public ChannelCountMode ChannelCountMode
    {
        get => _mode;
        set
        {
            lock (Graph.Sync)
            {
                CheckChannelCountMode(value);
                _mode = value;
            }
        }
    }

    public ChannelInterpretation ChannelInterpretation
    {
        get => _interpretation;
        set
        {
            lock (Graph.Sync)
            {
                CheckChannelInterpretation(value);
                _interpretation = value;
            }
        }
    }

    /// <summary>
    /// Whether the node still produces sound without input: a playing source (sources say so themselves), or a node within its
    /// tail time after its last sound (<see cref="TailFrames"/>: a delay's echo, a convolver's reverb, a filter's ringing).
    /// </summary>
    internal virtual bool KeepsProcessing => TailFrames > 0 && Graph.Frame - _lastSound < TailFrames;

    /// <summary>The frames the node may still sound after its input fell silent (Web Audio's tail time); none by default.</summary>
    protected virtual long TailFrames => 0;

    // The frame of the last quantum with a sound at an input.
    private long _lastSound = long.MinValue / 2;

    private void NoteSound()
    {
        if (_inputBuses.Any(b => !b.Silent))
        {
            _lastSound = Graph.Frame;
        }
    }

    protected virtual void CheckChannelCount(int value)
    {
    }

    protected virtual void CheckChannelCountMode(ChannelCountMode value)
    {
    }

    protected virtual void CheckChannelInterpretation(ChannelInterpretation value)
    {
    }

    protected AudioParam AddParam(string name, float defaultValue, float min, float max, bool aRate = true, bool fixedRate = false)
    {
        var param = new AudioParam(Graph, defaultValue, min, max, aRate, fixedRate);
        _params[name] = param;
        return param;
    }

    public IAudioParam? Param(string name) => _params.GetValueOrDefault(name);

    public void Connect(IAudioNode destination, int output, int input)
    {
        if (destination is not AudioNode node || node.Graph != Graph)
        {
            throw new WebAudioException("InvalidAccessError", "cannot connect to an AudioNode belonging to a different audio context.");
        }

        CheckOutput(output);
        if (input < 0 || input >= node.NumberOfInputs)
        {
            throw new WebAudioException("IndexSizeError", $"input index ({input}) exceeds number of inputs ({node.NumberOfInputs}).");
        }

        lock (Graph.Sync)
        {
            if (!NodeTargets.Contains((output, node, input)))
            {
                NodeTargets.Add((output, node, input));
                node._inputs[input].Add((this, output));
                Graph.TopologyChanged = true;
            }
        }
    }

    public void Connect(IAudioParam destination, int output)
    {
        if (destination is not AudioParam param || !Graph.Owns(param))
        {
            throw new WebAudioException("InvalidAccessError", "cannot connect to an AudioParam belonging to a different audio context.");
        }

        CheckOutput(output);
        lock (Graph.Sync)
        {
            if (!ParamTargets.Contains((output, param)))
            {
                ParamTargets.Add((output, param));
                param.Inputs.Add((this, output));
                Graph.TopologyChanged = true;
            }
        }
    }

    internal bool OwnsParam(AudioParam param) => _params.ContainsValue(param);

    internal IEnumerable<AudioParam> AllParams => _params.Values;

    /// <summary>The node's part in a cycle of the graph (Web Audio 2.4): none, muted (a cycle without a DelayNode), or a
    /// DelayNode that breaks a cycle.</summary>
    internal NodeCycle Cycle { get; set; }

    public void Release() => Graph.Release(this);

    /// <summary>Whether anything plays into the node: a connection to an input or to one of its parameters.</summary>
    internal bool HasAnyInput => _inputs.Any(i => i.Count > 0) || _params.Values.Any(p => p.Inputs.Count > 0);

    private void CheckOutput(int output)
    {
        if (output < 0 || output >= NumberOfOutputs)
        {
            throw new WebAudioException("IndexSizeError", $"output index ({output}) exceeds number of outputs ({NumberOfOutputs}).");
        }
    }

    public bool Disconnect(object? destination, int output, int input)
    {
        if (output >= NumberOfOutputs)
        {
            throw new WebAudioException("IndexSizeError", $"output index ({output}) exceeds number of outputs ({NumberOfOutputs}).");
        }

        lock (Graph.Sync)
        {
            var removed = false;
            foreach (var target in NodeTargets.ToList())
            {
                if ((destination is null || ReferenceEquals(destination, target.Node)) && (output < 0 || output == target.Output)
                    && (input < 0 || input == target.Input))
                {
                    if (input >= target.Node.NumberOfInputs)
                    {
                        throw new WebAudioException("IndexSizeError", $"input index ({input}) exceeds number of inputs.");
                    }

                    NodeTargets.Remove(target);
                    target.Node._inputs[target.Input].Remove((this, target.Output));
                    removed = true;
                }
            }

            foreach (var target in ParamTargets.ToList())
            {
                if ((destination is null || ReferenceEquals(destination, target.Param)) && (output < 0 || output == target.Output) && input < 0)
                {
                    ParamTargets.Remove(target);
                    target.Param.Inputs.Remove((this, target.Output));
                    removed = true;
                }
            }

            Graph.TopologyChanged |= removed;
            return removed || destination is null && output < 0;
        }
    }

    /// <summary>Whether something is connected to input <paramref name="input"/>.</summary>
    protected bool HasInput(int input) => _inputs[input].Count > 0;

    /// <summary>The output's bus of the current quantum, processing the node first if it has not been this quantum.</summary>
    internal AudioBus Pull(int output)
    {
        if (_epoch != Graph.Epoch)
        {
            _epoch = Graph.Epoch;
            switch (Cycle)
            {
                case NodeCycle.Muted:
                    foreach (var bus in Outputs)
                    {
                        bus.Zero();
                        bus.Silent = true;
                    }

                    break;
                case NodeCycle.Delay:
                    // The output comes from the delay line alone; the input is taken at the end of the quantum
                    // (FinishCycleQuantum), once the rest of the cycle has rendered.
                    foreach (var param in _params.Values)
                    {
                        param.Compute(Graph.Frame, Graph.Epoch);
                    }

                    ProcessCycleOutput(Outputs);
                    break;
                default:
                    ProcessQuantum();
                    break;
            }
        }

        return Outputs[output];
    }

    /// <summary>The second half of a cycle's DelayNode: mixes its input of this quantum into its delay line.</summary>
    internal void FinishCycleQuantum()
    {
        for (var i = 0; i < _inputs.Length; i++)
        {
            MixInput(i);
        }

        NoteSound();
        ConsumeCycleInput(_inputBuses);
    }

    /// <summary>A cycle's DelayNode: its output of this quantum from what it took before.</summary>
    protected virtual void ProcessCycleOutput(AudioBus[] outputs) => throw new NotSupportedException();

    /// <summary>A cycle's DelayNode: takes this quantum's input.</summary>
    protected virtual void ConsumeCycleInput(AudioBus[] inputs) => throw new NotSupportedException();

    private void ProcessQuantum()
    {
        for (var i = 0; i < _inputs.Length; i++)
        {
            MixInput(i);
        }

        NoteSound();
        foreach (var param in _params.Values)
        {
            param.Compute(Graph.Frame, Graph.Epoch);
        }

        Process(_inputBuses, Outputs);
    }

    private void MixInput(int index)
    {
        var bus = _inputBuses[index];
        var connections = _inputs[index];
        var max = 0;
        var pulled = new AudioBus?[connections.Count];
        for (var c = 0; c < connections.Count; c++)
        {
            var source = connections[c].Node.Pull(connections[c].Output);
            pulled[c] = source;
            max = Math.Max(max, source.Channels);
        }

        var channels = _mode switch
        {
            ChannelCountMode.Max => Math.Max(1, max),
            ChannelCountMode.ClampedMax => Math.Max(1, Math.Min(max == 0 ? 1 : max, _channelCount)),
            _ => _channelCount,
        };
        bus.SetChannels(channels);
        bus.Zero();
        foreach (var source in pulled)
        {
            if (source is { Silent: false })
            {
                Mixing.Mix(source, source.Channels, _interpretation, bus, channels);
                bus.Silent = false;
            }
        }
    }

    /// <summary>Computes the outputs from the mixed inputs; the parameters' <see cref="AudioParam.Values"/> are computed.</summary>
    protected abstract void Process(AudioBus[] inputs, AudioBus[] outputs);

    /// <summary>Copies an input to an output unchanged (the analyser, the destination).</summary>
    protected static void Copy(AudioBus input, AudioBus output)
    {
        output.SetChannels(input.Channels);
        for (var c = 0; c < input.Channels; c++)
        {
            input[c].AsSpan().CopyTo(output[c]);
        }

        output.Silent = input.Silent;
    }

    public virtual double GetNumber(string name) => throw new NotSupportedException(name);

    public virtual void SetNumber(string name, double value) => throw new NotSupportedException(name);

    public virtual string GetText(string name) => throw new NotSupportedException(name);

    public virtual void SetText(string name, string value) => throw new NotSupportedException(name);

    public virtual void SetBuffer(AudioBufferData? buffer) => throw new NotSupportedException();

    public virtual void SetCurve(float[]? curve) => throw new NotSupportedException();

    public virtual void SetPeriodicWave(float[] real, float[] imag, bool disableNormalization) => throw new NotSupportedException();

    public virtual void Start(double when, double offset, double duration) => throw new NotSupportedException();

    public virtual void Stop(double when) => throw new NotSupportedException();

    public virtual void GetFrequencyResponse(ReadOnlySpan<float> frequencies, Span<float> magnitude, Span<float> phase) => throw new NotSupportedException();

    public virtual void GetFloatFrequencyData(Span<float> data) => throw new NotSupportedException();

    public virtual void GetByteFrequencyData(Span<byte> data) => throw new NotSupportedException();

    public virtual void GetFloatTimeDomainData(Span<float> data) => throw new NotSupportedException();

    public virtual void GetByteTimeDomainData(Span<byte> data) => throw new NotSupportedException();
}

/// <summary>A node's part in a cycle of the graph.</summary>
internal enum NodeCycle : byte { None, Muted, Delay }
