namespace ManagedWebEngine.WebAudio;

/// <summary>
/// The AudioWorkletNode (#1511): its processor computes every quantum on the rendering thread, from the node's inputs and
/// parameters into its outputs. A processor that throws (or is stopped by the script limits) leaves the node silent for good.
/// </summary>
internal sealed class WorkletNode : AudioNode
{
    private readonly IAudioWorkletProcessor _processor;
    private readonly int _outputs;
    private readonly int[] _outputChannels;
    private readonly (string Name, AudioParam Param)[] _parameters;
    private bool _active = true;
    private bool _failed;

    public WorkletNode(AudioGraph graph, AudioNodeOptions options)
        : base(graph, AudioNodeKind.AudioWorklet, Checked(options).NumberOfInputs, Math.Max(1, options.NumberOfOutputs), 2, ChannelCountMode.Max)
    {
        _processor = options.Processor ?? throw new WebAudioException("TypeError", "An AudioWorkletNode needs its processor.");
        _outputs = options.NumberOfOutputs;
        _outputChannels = options.OutputChannelCount;
        _parameters = [.. options.Parameters.Select(p => (p.Name, AddParam(p.Name, p.DefaultValue, p.MinValue, p.MaxValue, p.IsARate)))];
    }

    protected override bool IsSink => _outputs == 0;

    // An active processor keeps the node rendering: a meter or a generator runs on without input until process() returns false.
    internal override bool KeepsProcessing => _active && !_failed;

    private static AudioNodeOptions Checked(AudioNodeOptions options)
    {
        if (options.NumberOfInputs is < 0 or > 32 || options.NumberOfOutputs is < 0 or > 32)
        {
            throw new WebAudioException("NotSupportedError", "The number of inputs and outputs must be between 0 and 32.");
        }

        if (options.NumberOfInputs == 0 && options.NumberOfOutputs == 0)
        {
            throw new WebAudioException("NotSupportedError", "Number of inputs and outputs cannot be both zero.");
        }

        if (options.OutputChannelCount.Length > 0 && options.OutputChannelCount.Length != options.NumberOfOutputs)
        {
            throw new WebAudioException("IndexSizeError", "Length of specified 'outputChannelCount' does not match the given number of outputs.");
        }

        if (options.OutputChannelCount.Any(c => c is < 1 or > AudioBus.MaxChannels))
        {
            throw new WebAudioException("NotSupportedError", $"Invalid 'outputChannelCount': it must be in the range [1, {AudioBus.MaxChannels}].");
        }

        return options;
    }

    protected override void Process(AudioBus[] inputs, AudioBus[] outputs)
    {
        var connected = Enumerable.Range(0, inputs.Length).Any(HasInput);
        if (_failed || (!_active && !connected))
        {
            Silence(outputs);
            return;
        }

        var ins = new float[inputs.Length][][];
        for (var i = 0; i < inputs.Length; i++)
        {
            ins[i] = HasInput(i) ? [.. Enumerable.Range(0, inputs[i].Channels).Select(c => inputs[i][c])] : [];
        }

        var outs = new float[_outputs][][];
        for (var o = 0; o < _outputs; o++)
        {
            // Web Audio 1.32.4.3: the given counts; else one input and one output follow the input's channels; else mono.
            var channels = _outputChannels.Length > 0 ? _outputChannels[o]
                : inputs.Length == 1 && _outputs == 1 && HasInput(0) ? inputs[0].Channels : 1;
            outputs[o].SetChannels(channels);
            outs[o] = new float[channels][];
            for (var c = 0; c < channels; c++)
            {
                Array.Clear(outs[o][c] = outputs[o][c]);
            }
        }

        var parameters = new Dictionary<string, float[]>(_parameters.Length, StringComparer.Ordinal);
        foreach (var (name, param) in _parameters)
        {
            var values = param.Values;
            parameters[name] = values.AsSpan().IndexOfAnyExcept(values[0]) < 0 ? [values[0]] : (float[])values.Clone();
        }

        try
        {
            _active = _processor.Process(ins, outs, parameters);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _failed = true;
            Silence(outputs);
            return;
        }

        foreach (var output in outputs.Take(_outputs))
        {
            output.Silent = false;
        }
    }

    private static void Silence(AudioBus[] outputs)
    {
        foreach (var output in outputs)
        {
            output.Zero();
            output.Silent = true;
        }
    }
}

/// <summary>
/// A MediaStreamAudioSourceNode, MediaStreamTrackAudioSourceNode or MediaElementAudioSourceNode (#1511): no input, one
/// output with the channels of the sound its <see cref="IAudioInput"/> reads.
/// </summary>
internal sealed class MediaInputNode(AudioGraph graph, IAudioInput input)
    : AudioNode(graph, AudioNodeKind.MediaInput, 0, 1, 2, ChannelCountMode.Max)
{
    private const int MaxChannels = 8;
    private float[][]? _channels;

    // A live source: it plays as long as its track or element does, also when the page dropped the node.
    internal override bool KeepsProcessing => true;

    protected override void Process(AudioBus[] inputs, AudioBus[] outputs)
    {
        var output = outputs[0];
        _channels ??= [.. Enumerable.Range(0, MaxChannels).Select(c => output[c])];
        foreach (var channel in _channels)
        {
            Array.Clear(channel);
        }

        var count = input.Read(_channels);
        if (count <= 0)
        {
            output.SetChannels(1);
            output.Zero();
            output.Silent = true;
            return;
        }

        output.SetChannels(Math.Min(count, MaxChannels));
        output.Silent = false;
    }
}

/// <summary>The MediaStreamAudioDestinationNode (#1511): its input, stereo by default, goes to its track's <see cref="IAudioSink"/>.</summary>
internal sealed class MediaOutputNode(AudioGraph graph, IAudioSink sink)
    : AudioNode(graph, AudioNodeKind.MediaOutput, 1, 1, 2, ChannelCountMode.Explicit)
{
    protected override bool IsSink => true;

    internal override bool KeepsProcessing => true;

    protected override void Process(AudioBus[] inputs, AudioBus[] outputs)
    {
        var input = inputs[0];
        var channels = new float[input.Channels][];
        for (var c = 0; c < channels.Length; c++)
        {
            channels[c] = input[c];
        }

        sink.Write(channels, channels.Length, Graph.SampleRate);
    }
}
