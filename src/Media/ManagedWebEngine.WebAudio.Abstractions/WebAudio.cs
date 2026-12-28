namespace ManagedWebEngine.WebAudio;

/// <summary>
/// The Web Audio renderer (#1510): makes audio graphs and decodes audio files for <c>decodeAudioData</c>. The engine keeps
/// one graph per <c>AudioContext</c> or <c>OfflineAudioContext</c> and pulls its quanta, on an audio thread of its own for a
/// real-time context, on a worker thread for an offline one.
/// </summary>
public interface IWebAudioEngine
{
    /// <summary>A new graph at <paramref name="sampleRate"/> whose destination has <paramref name="channels"/> channels.</summary>
    IAudioGraph CreateGraph(float sampleRate, int channels);

    /// <summary>
    /// Decodes a whole audio file into planar samples at <paramref name="sampleRate"/> (resampled where the file has another
    /// rate); null when the renderer does not know the format, so the engine may try the media backend.
    /// </summary>
    AudioBufferData? Decode(ReadOnlySpan<byte> file, float sampleRate);
}

/// <summary>The planar samples of an <c>AudioBuffer</c>: one array of <see cref="Length"/> frames per channel.</summary>
public sealed class AudioBufferData(float sampleRate, float[][] channels)
{
    public float SampleRate { get; } = sampleRate;

    public float[][] Channels { get; } = channels;

    public int Length => Channels.Length == 0 ? 0 : Channels[0].Length;

    /// <summary>
    /// The most samples (frames times channels) a decoded file or an offline rendering may have: 64 Mi floats (256 MiB, about
    /// 11 minutes of stereo at 48 kHz), so a page cannot make the engine allocate past its script memory limit.
    /// </summary>
    public const int MaxSamples = 64 * 1024 * 1024;
}

/// <summary>The node types of the graph.</summary>
public enum AudioNodeKind : byte
{
    Destination, Gain, Oscillator, AudioBufferSource, ConstantSource, BiquadFilter, IIRFilter, Delay, DynamicsCompressor,
    Convolver, WaveShaper, StereoPanner, Panner, Analyser, ChannelSplitter, ChannelMerger,

    /// <summary>An AudioWorkletNode (#1511): its <see cref="AudioNodeOptions.Processor"/> computes each quantum.</summary>
    AudioWorklet,

    /// <summary>A MediaStreamAudioSourceNode, MediaStreamTrackAudioSourceNode or MediaElementAudioSourceNode (#1511): plays <see cref="AudioNodeOptions.Input"/>.</summary>
    MediaInput,

    /// <summary>A MediaStreamAudioDestinationNode (#1511): hands its input to <see cref="AudioNodeOptions.Sink"/>; no output.</summary>
    MediaOutput,
}

/// <summary>How a node's input channel count is computed (Web Audio 1.5.4).</summary>
public enum ChannelCountMode : byte { Max, ClampedMax, Explicit }

/// <summary>How channels are up- and down-mixed: by speaker layout or channel by channel.</summary>
public enum ChannelInterpretation : byte { Speakers, Discrete }

/// <summary>What a node needs at creation that cannot change later.</summary>
public sealed record AudioNodeOptions
{
    /// <summary>The outputs of a ChannelSplitter, the inputs of a ChannelMerger.</summary>
    public int Channels { get; init; } = 6;

    /// <summary>The DelayNode's maximum delay in seconds.</summary>
    public double MaxDelayTime { get; init; } = 1;

    /// <summary>The IIRFilterNode's coefficients.</summary>
    public double[] Feedforward { get; init; } = [];

    public double[] Feedback { get; init; } = [];

    /// <summary>The AudioWorkletNode's inputs and outputs (#1511).</summary>
    public int NumberOfInputs { get; init; } = 1;

    public int NumberOfOutputs { get; init; } = 1;

    /// <summary>The AudioWorkletNode's channels per output; empty: each output follows its input's channels (one with no input).</summary>
    public int[] OutputChannelCount { get; init; } = [];

    /// <summary>The AudioWorkletNode's parameters, from the processor's <c>parameterDescriptors</c>.</summary>
    public IReadOnlyList<AudioParamDescriptor> Parameters { get; init; } = [];

    /// <summary>The AudioWorkletNode's processor.</summary>
    public IAudioWorkletProcessor? Processor { get; init; }

    /// <summary>The sound a MediaInput node plays.</summary>
    public IAudioInput? Input { get; init; }

    /// <summary>Where a MediaOutput node's sound goes, and its channels.</summary>
    public IAudioSink? Sink { get; init; }
}

/// <summary>An AudioWorkletProcessor's parameter (Web Audio 1.32.2): its name, default, range and automation rate.</summary>
public sealed record AudioParamDescriptor(string Name, float DefaultValue, float MinValue, float MaxValue, bool IsARate);

/// <summary>
/// The processor of an AudioWorkletNode (#1511), called on the rendering thread once per quantum while the node is active.
/// </summary>
public interface IAudioWorkletProcessor
{
    /// <summary>
    /// Computes one quantum: <paramref name="inputs"/>[input][channel] are 128 samples each (an input with nothing connected has
    /// no channels), <paramref name="outputs"/>[output][channel] are zeroed arrays to fill, <paramref name="parameters"/> hold
    /// 128 values per parameter, or one where the value is constant over the quantum. Returns whether the processor stays
    /// active without input (process()'s return value). Any exception stops the processor: the node is silent from then on.
    /// </summary>
    bool Process(float[][][] inputs, float[][][] outputs, IReadOnlyDictionary<string, float[]> parameters);
}

/// <summary>The sound of a MediaInput node (#1511): a microphone's track or a media element, at the graph's rate.</summary>
public interface IAudioInput
{
    /// <summary>
    /// Fills each array of <paramref name="channels"/> (<see cref="IAudioGraph.Quantum"/> frames) with the next samples and
    /// returns the channels it has (at most <paramref name="channels"/>.Length); 0 while it has nothing (silence). Called on the
    /// rendering thread.
    /// </summary>
    int Read(float[][] channels);
}

/// <summary>Where a MediaOutput node's sound goes (#1511): the track of a MediaStreamAudioDestinationNode.</summary>
public interface IAudioSink
{
    /// <summary>One quantum: <paramref name="channelCount"/> arrays of <see cref="IAudioGraph.Quantum"/> frames; called on the rendering thread.</summary>
    void Write(float[][] channels, int channelCount, float sampleRate);
}

/// <summary>
/// One graph: its nodes, connections and parameters, rendered quantum by quantum. All members are thread-safe: the script
/// thread changes the graph while the audio thread renders it.
/// </summary>
public interface IAudioGraph : IDisposable
{
    /// <summary>Web Audio's render quantum.</summary>
    public const int Quantum = 128;

    float SampleRate { get; }

    /// <summary>The destination's channels.</summary>
    int Channels { get; }

    /// <summary>The frames rendered so far: <c>currentTime</c> is this over <see cref="SampleRate"/>.</summary>
    long RenderedFrames { get; }

    /// <summary>The graph's <c>currentTime</c>: <see cref="RenderedFrames"/> over <see cref="SampleRate"/>, in seconds.</summary>
    double CurrentTime { get; }

    IAudioNode Destination { get; }

    /// <summary>The AudioListener's parameters: positionX/Y/Z, forwardX/Y/Z, upX/Y/Z.</summary>
    IAudioParam ListenerParam(string name);

    /// <summary>A new node; a <see cref="WebAudioException"/> for invalid options (IIR coefficients, channel counts, delay).</summary>
    IAudioNode CreateNode(AudioNodeKind kind, AudioNodeOptions options);

    /// <summary>Renders <paramref name="interleaved"/>.Length / <see cref="Channels"/> frames, a whole number of quanta.</summary>
    void Render(Span<float> interleaved);

    /// <summary>
    /// Renders <paramref name="length"/> frames into planar channels (an OfflineAudioContext); at most
    /// <see cref="AudioBufferData.MaxSamples"/> samples over all channels, else <see cref="WebAudioException"/>
    /// (NotSupportedError). <paramref name="cancellationToken"/> stops it between quanta (the document closed).
    /// </summary>
    float[][] RenderOffline(int length, CancellationToken cancellationToken = default);

    /// <summary>A source node ended (its stop time or its buffer's end passed); raised on the rendering thread.</summary>
    event Action<IAudioNode>? Ended;
}

/// <summary>
/// A node of the graph. Members that a node type does not have throw <see cref="NotSupportedException"/>; the script bindings
/// only call those of the node's type. Invalid arguments are a <see cref="WebAudioException"/>.
/// </summary>
public interface IAudioNode
{
    /// <summary>
    /// The page holds the node no more (its wrapper was collected): once nothing plays into it (no input, no parameter input)
    /// and it does not play itself, the graph disconnects its outputs and renders it no more, so short-lived nodes (a source
    /// per sound) do not add to the cost of every quantum.
    /// </summary>
    void Release();

    /// <summary>The node's number in its graph, unique while the graph lives.</summary>
    int Id { get; }

    AudioNodeKind Kind { get; }

    int NumberOfInputs { get; }

    int NumberOfOutputs { get; }

    int ChannelCount { get; set; }

    ChannelCountMode ChannelCountMode { get; set; }

    ChannelInterpretation ChannelInterpretation { get; set; }

    /// <summary>The parameter <paramref name="name"/> (e.g. "gain", "frequency"); null when the node has none of that name.</summary>
    IAudioParam? Param(string name);

    void Connect(IAudioNode destination, int output, int input);

    void Connect(IAudioParam destination, int output);

    /// <summary>
    /// Removes connections: all with a null <paramref name="destination"/>, else those to it (an <see cref="IAudioNode"/> or an
    /// <see cref="IAudioParam"/>), of <paramref name="output"/> and to <paramref name="input"/> unless -1. False when none matched.
    /// </summary>
    bool Disconnect(object? destination, int output, int input);

    /// <summary>A number attribute: "loop", "loopStart", "loopEnd", "normalize", "fftSize", "frequencyBinCount", "minDecibels", "maxDecibels", "smoothingTimeConstant", "reduction", "refDistance", "maxDistance", "rolloffFactor", "coneInnerAngle", "coneOuterAngle", "coneOuterGain".</summary>
    double GetNumber(string name);

    void SetNumber(string name, double value);

    /// <summary>A string attribute: "type", "oversample", "panningModel", "distanceModel".</summary>
    string GetText(string name);

    void SetText(string name, string value);

    /// <summary>The AudioBufferSourceNode's or ConvolverNode's buffer.</summary>
    void SetBuffer(AudioBufferData? buffer);

    /// <summary>The WaveShaperNode's curve.</summary>
    void SetCurve(float[]? curve);

    /// <summary>The OscillatorNode's custom wave (type "custom").</summary>
    void SetPeriodicWave(float[] real, float[] imag, bool disableNormalization);

    /// <summary>A source's start: at context time <paramref name="when"/>, from <paramref name="offset"/>, for <paramref name="duration"/> (or infinity).</summary>
    void Start(double when, double offset, double duration);

    void Stop(double when);

    /// <summary>A BiquadFilterNode's or IIRFilterNode's response at the given frequencies (Hz).</summary>
    void GetFrequencyResponse(ReadOnlySpan<float> frequencies, Span<float> magnitude, Span<float> phase);

    /// <summary>The AnalyserNode's data; the frequency data is computed anew with every call, as in Chrome.</summary>
    void GetFloatFrequencyData(Span<float> data);

    void GetByteFrequencyData(Span<byte> data);

    void GetFloatTimeDomainData(Span<float> data);

    void GetByteTimeDomainData(Span<byte> data);
}

/// <summary>An AudioParam with its automation timeline (Web Audio 1.6).</summary>
public interface IAudioParam
{
    /// <summary>The value: setting it with events scheduled is <c>setValueAtTime(value, currentTime)</c>; reading it is the last computed value.</summary>
    float Value { get; set; }

    float DefaultValue { get; }

    float MinValue { get; }

    float MaxValue { get; }

    /// <summary>a-rate (a value per frame) or k-rate (one per quantum).</summary>
    bool IsARate { get; set; }

    void SetValueAtTime(float value, double time);

    void LinearRampToValueAtTime(float value, double time);

    void ExponentialRampToValueAtTime(float value, double time);

    void SetTargetAtTime(float target, double time, double timeConstant);

    void SetValueCurveAtTime(float[] values, double time, double duration);

    void CancelScheduledValues(double time);

    void CancelAndHoldAtTime(double time);
}

/// <summary>
/// An error of a Web Audio call with the name of the error the page sees: a DOMException name ("NotSupportedError",
/// "InvalidStateError", "InvalidAccessError", "IndexSizeError"), or "RangeError" or "TypeError".
/// </summary>
public sealed class WebAudioException(string name, string message) : Exception(message)
{
    public string Name { get; } = name;
}
