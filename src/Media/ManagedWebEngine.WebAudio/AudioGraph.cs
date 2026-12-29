namespace ManagedWebEngine.WebAudio;

/// <summary>The managed Web Audio renderer (#1510): graphs of the standard nodes, and WAV files for decodeAudioData.</summary>
public sealed class ManagedWebAudioEngine : IWebAudioEngine
{
    public IAudioGraph CreateGraph(float sampleRate, int channels) => new AudioGraph(sampleRate, channels);

    public AudioBufferData? Decode(ReadOnlySpan<byte> file, float sampleRate) => WavDecoder.Decode(file, sampleRate);
}

/// <summary>
/// One graph: every member locks <see cref="Sync"/>, so the script thread may change it while the audio thread renders. Each
/// quantum pulls the destination and then every node not reached from it (sources whose end must be seen, analysers), so
/// each node is processed exactly once per quantum.
/// </summary>
internal sealed class AudioGraph : IAudioGraph
{
    private readonly List<AudioNode> _nodes = [];
    private readonly DestinationNode _destination;
    private readonly Dictionary<string, AudioParam> _listener = [];
    private readonly List<AudioNode> _ended = [];
    private readonly HashSet<AudioNode> _released = [];
    private readonly List<AudioNode> _cycleDelays = [];

    /// <summary>A connection was made or removed: the cycles are found again before the next quantum.</summary>
    internal bool TopologyChanged { get; set; }
    private int _nextId;

    public AudioGraph(float sampleRate, int channels)
    {
        if (!(sampleRate >= 3000 && sampleRate <= 768000))
        {
            throw new WebAudioException("NotSupportedError", $"The sample rate provided ({sampleRate}) is outside the range [3000, 768000].");
        }

        if (channels < 1 || channels > AudioBus.MaxChannels)
        {
            throw new WebAudioException("NotSupportedError", $"The number of channels provided ({channels}) is outside the range [1, {AudioBus.MaxChannels}].");
        }

        (SampleRate, Channels) = (sampleRate, channels);
        _destination = new DestinationNode(this, channels);
        foreach (var (name, value) in new[] { ("positionX", 0f), ("positionY", 0f), ("positionZ", 0f), ("forwardX", 0f), ("forwardY", 0f),
                     ("forwardZ", -1f), ("upX", 0f), ("upY", 1f), ("upZ", 0f) })
        {
            _listener[name] = new AudioParam(this, value, float.MinValue, float.MaxValue, true);
        }
    }

    public Lock Sync { get; } = new();

    public float SampleRate { get; }

    public int Channels { get; }

    /// <summary>The first frame of the quantum being rendered.</summary>
    internal long Frame
    {
        get => _frame;
        private set => Volatile.Write(ref _frame, value);
    }

    private long _frame;

    /// <summary>The number of the quantum being rendered: a node is processed once per epoch.</summary>
    internal long Epoch { get; private set; }

    // Read without the lock: a worklet's currentFrame is read on its message threads while the rendering thread holds it (#1511).
    public long RenderedFrames => Volatile.Read(ref _frame);

    public double CurrentTime => RenderedFrames / (double)SampleRate;

    public IAudioNode Destination => _destination;

    public event Action<IAudioNode>? Ended;

    internal int NextId() => _nextId++;

    internal bool Owns(AudioParam param) => _listener.ContainsValue(param) || _nodes.Any(n => n.OwnsParam(param));

    internal AudioParam Listener(string name) => _listener[name];

    public IAudioParam ListenerParam(string name) => _listener[name];

    public IAudioNode CreateNode(AudioNodeKind kind, AudioNodeOptions options)
    {
        AudioNode node = kind switch
        {
            AudioNodeKind.Gain => new GainNode(this),
            AudioNodeKind.Oscillator => new OscillatorNode(this),
            AudioNodeKind.AudioBufferSource => new BufferSourceNode(this),
            AudioNodeKind.ConstantSource => new ConstantSourceNode(this),
            AudioNodeKind.BiquadFilter => new BiquadFilterNode(this),
            AudioNodeKind.IIRFilter => new IirFilterNode(this, options.Feedforward, options.Feedback),
            AudioNodeKind.Delay => new DelayNode(this, options.MaxDelayTime),
            AudioNodeKind.DynamicsCompressor => new CompressorNode(this),
            AudioNodeKind.Convolver => new ConvolverNode(this),
            AudioNodeKind.WaveShaper => new WaveShaperNode(this),
            AudioNodeKind.StereoPanner => new StereoPannerNode(this),
            AudioNodeKind.Panner => new PannerNode(this),
            AudioNodeKind.Analyser => new AnalyserNode(this),
            AudioNodeKind.ChannelSplitter => new ChannelSplitterNode(this, options.Channels),
            AudioNodeKind.ChannelMerger => new ChannelMergerNode(this, options.Channels),
            AudioNodeKind.AudioWorklet => new WorkletNode(this, options),
            AudioNodeKind.MediaInput => new MediaInputNode(this, options.Input ?? throw new WebAudioException("TypeError", "A media input node needs its input.")),
            AudioNodeKind.MediaOutput => new MediaOutputNode(this, options.Sink ?? throw new WebAudioException("TypeError", "A media output node needs its sink.")),
            _ => throw new WebAudioException("NotSupportedError", $"No node of kind {kind}."),
        };
        lock (Sync)
        {
            _nodes.Add(node);
        }

        return node;
    }

    internal void NoteEnded(AudioNode node) => _ended.Add(node);

    public void Render(Span<float> interleaved)
    {
        var frames = interleaved.Length / Channels;
        for (var start = 0; start < frames; start += IAudioGraph.Quantum)
        {
            List<AudioNode> ended;
            lock (Sync)
            {
                var bus = RenderQuantum();
                var count = Math.Min(IAudioGraph.Quantum, frames - start);
                for (var c = 0; c < Channels; c++)
                {
                    var data = bus[c];
                    for (var i = 0; i < count; i++)
                    {
                        interleaved[(start + i) * Channels + c] = bus.Silent ? 0 : data[i];
                    }
                }

                ended = [.. _ended];
                _ended.Clear();
            }

            foreach (var node in ended)
            {
                Ended?.Invoke(node);
            }
        }
    }

    public float[][] RenderOffline(int length, CancellationToken cancellationToken = default)
    {
        if (length < 0 || (long)length * Channels > AudioBufferData.MaxSamples)
        {
            throw new WebAudioException("NotSupportedError", $"An offline rendering of {length} frames is too large.");
        }

        var channels = new float[Channels][];
        for (var c = 0; c < Channels; c++)
        {
            channels[c] = new float[length];
        }

        for (var start = 0; start < length; start += IAudioGraph.Quantum)
        {
            cancellationToken.ThrowIfCancellationRequested();
            List<AudioNode> ended;
            lock (Sync)
            {
                var bus = RenderQuantum();
                var count = Math.Min(IAudioGraph.Quantum, length - start);
                if (!bus.Silent)
                {
                    for (var c = 0; c < Channels; c++)
                    {
                        bus[c].AsSpan(0, count).CopyTo(channels[c].AsSpan(start));
                    }
                }

                ended = [.. _ended];
                _ended.Clear();
            }

            foreach (var node in ended)
            {
                Ended?.Invoke(node);
            }
        }

        return channels;
    }

    internal void Release(AudioNode node)
    {
        lock (Sync)
        {
            if (node is not DestinationNode && _nodes.Contains(node))
            {
                _released.Add(node);
            }
        }
    }

    // The released nodes that are silent for good: nothing plays into them and they do not play themselves. Their outputs are
    // disconnected, which may leave the nodes after them without input for the next quantum's look.
    private void DropReleased()
    {
        if (_released.Count == 0)
        {
            return;
        }

        foreach (var node in _released.Where(n => !n.HasAnyInput && !n.KeepsProcessing).ToList())
        {
            node.Disconnect(null, -1, -1);
            _nodes.Remove(node);
            _released.Remove(node);
        }
    }

    /// <summary>The nodes the graph still renders (the destination's not counted).</summary>
    internal int NodeCount
    {
        get
        {
            lock (Sync)
            {
                return _nodes.Count;
            }
        }
    }

    // Web Audio 2.4: the nodes of a cycle without a DelayNode are muted; a DelayNode in a cycle splits into a reader (its output
    // from the delay line, at least one quantum late) and a writer (its input, taken after the quantum rendered). Tarjan's
    // strongly connected components over the node connections and the connections into parameters (to their node).
    private void FindCycles()
    {
        TopologyChanged = false;
        _cycleDelays.Clear();
        var all = _nodes.Append<AudioNode>(_destination).ToList();
        var owner = new Dictionary<AudioParam, AudioNode>();
        foreach (var node in all)
        {
            node.Cycle = NodeCycle.None;
            foreach (var param in node.AllParams)
            {
                owner[param] = node;
            }
        }

        var index = new Dictionary<AudioNode, int>();
        var low = new Dictionary<AudioNode, int>();
        var stack = new Stack<AudioNode>();
        var onStack = new HashSet<AudioNode>();
        IEnumerable<AudioNode> Next(AudioNode node) =>
            node.NodeTargets.Select(t => t.Node).Concat(node.ParamTargets.Select(t => owner.GetValueOrDefault(t.Param)).OfType<AudioNode>());

        void Visit(AudioNode node)
        {
            index[node] = low[node] = index.Count;
            stack.Push(node);
            onStack.Add(node);
            foreach (var next in Next(node))
            {
                if (!index.ContainsKey(next))
                {
                    Visit(next);
                    low[node] = Math.Min(low[node], low[next]);
                }
                else if (onStack.Contains(next))
                {
                    low[node] = Math.Min(low[node], index[next]);
                }
            }

            if (low[node] != index[node])
            {
                return;
            }

            var component = new List<AudioNode>();
            AudioNode member;
            do
            {
                member = stack.Pop();
                onStack.Remove(member);
                component.Add(member);
            }
            while (member != node);

            if (component.Count == 1 && !Next(node).Contains(node))
            {
                return;
            }

            var delays = component.Where(n => n.Kind == AudioNodeKind.Delay).ToList();
            foreach (var n in delays.Count == 0 ? component : delays)
            {
                n.Cycle = delays.Count == 0 ? NodeCycle.Muted : NodeCycle.Delay;
            }

            _cycleDelays.AddRange(delays);
        }

        foreach (var node in all.Where(n => !index.ContainsKey(n)))
        {
            Visit(node);
        }
    }

    private AudioBus RenderQuantum()
    {
        DropReleased();
        if (TopologyChanged)
        {
            FindCycles();
        }

        Epoch++;
        var bus = _destination.Pull(0);
        foreach (var node in _nodes)
        {
            if (node.Renders)
            {
                node.Pull(0);
            }
        }

        foreach (var param in _listener.Values)
        {
            param.Compute(Frame, Epoch);
        }

        foreach (var delay in _cycleDelays)
        {
            delay.FinishCycleQuantum();
        }

        Frame += IAudioGraph.Quantum;
        return bus;
    }

    public void Dispose()
    {
        lock (Sync)
        {
            _nodes.Clear();
            _released.Clear();
        }
    }
}
