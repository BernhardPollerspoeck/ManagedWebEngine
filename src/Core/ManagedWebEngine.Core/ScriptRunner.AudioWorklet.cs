using System.Collections.Concurrent;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Media;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Script;
using ManagedWebEngine.WebAudio;

namespace ManagedWebEngine.Core;

/// <summary>
/// AudioWorklet and the MediaStream sources of Web Audio (#1511): each context's AudioWorkletGlobalScope, a realm without
/// document with the limits of the page's workers, whose processors run on the context's rendering thread; and the sound of the
/// document's microphone tracks and media elements as the input of a graph.
/// </summary>
internal sealed partial class ScriptRunner
{
    private readonly Dictionary<IAudioGraph, AudioWorkletScope> _audioWorklets = [];

    Task<string?>? IScriptHost.AddAudioWorkletModule(IAudioGraph graph, string url, ScriptCallback completion)
    {
        if (_disposed || _worker is not null || _context is null)
        {
            return null;
        }

        var scope = AudioWorkletOf(graph);
        var task = LoadAsync();
        _ = CompleteFetchAsync(task, completion);
        return task;

        // The module is a script request of the document (CSP script-src, a cors request, as HTML fetches a worklet's module
        // script), fetched and run off the engine thread; its imports load the same way on the scope's thread.
        async Task<string?> LoadAsync()
        {
            var source = await Task.Run(() => _loadModule(url, null));
            if (source is null)
            {
                return $"Unable to load a worklet's module '{url}'.";
            }

            return await Task.Run(() => scope.Evaluate(source));
        }
    }

    IReadOnlyList<AudioParamDescriptor>? IScriptHost.AudioWorkletProcessor(IAudioGraph graph, string name) =>
        _audioWorklets.TryGetValue(graph, out var scope) ? scope.Processor(name) : null;

    IAudioNode? IScriptHost.CreateAudioWorkletNode(IAudioGraph graph, string name, AudioNodeOptions options, StructuredData data,
        ScriptCallback onProcessorError)
    {
        if (_disposed || !_audioWorklets.TryGetValue(graph, out var scope))
        {
            return null;
        }

        // Web Audio 1.32.4: the node's options are checked before the processor is constructed, so a node that cannot be made
        // runs no constructor; until the processor is there the node is silent.
        var engineThread = SynchronizationContext.Current;
        var processor = new ConstructedProcessor();
        var node = graph.CreateNode(AudioNodeKind.AudioWorklet, options with { Processor = processor });
        processor.Constructed = scope.CreateProcessor(name, data,
            message => engineThread?.Post(_ => RunAudioCallback(onProcessorError, message), null));
        return node;
    }

    /// <summary>An AudioWorkletNode's processor once its constructor ran; silent and active before (rendering thread).</summary>
    private sealed class ConstructedProcessor : IAudioWorkletProcessor
    {
        private volatile IAudioWorkletProcessor? _constructed;

        public IAudioWorkletProcessor? Constructed
        {
            get => _constructed;
            set => _constructed = value;
        }

        public bool Process(float[][][] inputs, float[][][] outputs, IReadOnlyDictionary<string, float[]> parameters) =>
            _constructed?.Process(inputs, outputs, parameters) ?? true;
    }

    IAudioNode? IScriptHost.CreateAudioTrackSource(IAudioGraph graph, string trackId)
    {
        if (_disposed || !_captureTracks.TryGetValue(trackId, out var track) || track.Ended || track.IsVideo)
        {
            return null;
        }

        var input = new LiveAudioInput(graph.SampleRate);
        track.AddAudioListener(input.Write);
        return graph.CreateNode(AudioNodeKind.MediaInput, new AudioNodeOptions { Input = input });
    }

    IAudioNode? IScriptHost.CreateMediaElementSource(IAudioGraph graph, Element element)
    {
        if (_disposed || _worker is not null || Media(element) is not { } media)
        {
            return null;
        }

        var input = new LiveAudioInput(graph.SampleRate);
        return media.RouteSound(input) ? graph.CreateNode(AudioNodeKind.MediaInput, new AudioNodeOptions { Input = input }) : null;
    }

    IAudioNode? IScriptHost.CreateAudioStreamDestination(IAudioGraph graph, int channels, out string? trackJson)
    {
        trackJson = null;
        if (_disposed || _worker is not null || _context is null)
        {
            return null;
        }

        var source = CaptureSource.ForGraph((int)graph.SampleRate, channels);
        var node = graph.CreateNode(AudioNodeKind.MediaOutput, new AudioNodeOptions { Sink = new GraphAudioSink(source) });
        node.ChannelCount = channels;
        var track = new CaptureTrack(Guid.NewGuid().ToString(), this, _document.Origin.Serialize(), CaptureIdScope, source, null);
        source.Add(track);
        Started(track);
        trackJson = track.Describe().ToJsonString();
        return node;
    }

    private AudioWorkletScope AudioWorkletOf(IAudioGraph graph)
    {
        if (!_audioWorklets.TryGetValue(graph, out var scope))
        {
            scope = new AudioWorkletScope(this, graph, SynchronizationContext.Current!);
            _audioWorklets[graph] = scope;
        }

        return scope;
    }

    /// <summary>A context closed (or an offline one rendered): its AudioWorkletGlobalScope goes, with its realm.</summary>
    private void CloseAudioWorklet(IAudioGraph graph)
    {
        if (_audioWorklets.Remove(graph, out var scope))
        {
            scope.Dispose();
        }
    }

    private void CloseAudioWorklets()
    {
        foreach (var scope in _audioWorklets.Values)
        {
            scope.Dispose();
        }

        _audioWorklets.Clear();
    }

    /// <summary>
    /// One context's AudioWorkletGlobalScope: its realm is used only under <see cref="_sync"/>, by whichever thread holds it
    /// (the rendering thread for process(), a pool thread for a module and for the port's messages, the engine thread for a
    /// processor's constructor), so the scripts of the scope never run at the same time. A process() that hits the limits
    /// stops its processor only; every context renders on its own thread, so the sound of other contexts and pages goes on.
    /// </summary>
    private sealed class AudioWorkletScope : IDisposable
    {
        private readonly Lock _sync = new();
        private readonly ScriptRunner _runner;
        private readonly ScriptAudioWorkletScope _scope;
        private readonly ConcurrentDictionary<string, IReadOnlyList<AudioParamDescriptor>> _processors = new(StringComparer.Ordinal);
        private readonly WorkletContext _context;
        private bool _closed;

        public AudioWorkletScope(ScriptRunner owner, IAudioGraph graph, SynchronizationContext page)
        {
            _context = new WorkletContext(this);
            _scope = new ScriptAudioWorkletScope(graph.SampleRate, () => graph.RenderedFrames, (name, parameters) => _processors[name] = parameters);
            var document = new Document(owner._document.Url);
            _runner = new ScriptRunner(owner._engine, document, owner._htmlParser, owner._cssParser, owner._styleEngine, owner._limits,
                (level, text, source, line) => page.Post(_ =>
                {
                    if (!owner._disposed && !_closed)
                    {
                        owner._console(level, text, source, line);
                    }
                }, null),
                ResolveWorkerModule,
                (href, timeLeft) => owner._loadModule(href, timeLeft),
                (_, _) => Task.FromException<ScriptResponse>(new NotSupportedException("A worklet has no network.")),
                href => owner.OnPageThread(page, () => owner._loadScript(href)),
                ownerIsSecure: owner.IsSecureContext, wasm: owner._wasm, audioWorklet: _scope);

            // A worklet keeps its document's policy container (HTML): the document's CSP decides eval and WebAssembly compilation.
            _runner._policyOwner = owner;
        }

        public IReadOnlyList<AudioParamDescriptor>? Processor(string name) => _processors.GetValueOrDefault(name);

        /// <summary>Evaluates a module in the scope; null once done, else the error's message.</summary>
        public string? Evaluate(ScriptSource source)
        {
            var result = Run(() => _runner.Timed(() => _runner._realm.EvaluateModule(source)));
            return result is null ? "The worklet is closed." : result.Succeeded ? null : result.Error!.Message;
        }

        /// <summary>A processor of <paramref name="name"/>; <paramref name="failed"/> once its constructor or process() fails.</summary>
        public IAudioWorkletProcessor CreateProcessor(string name, StructuredData data, Action<string> failed)
        {
            IScriptAudioProcessor? processor = null;
            var result = Run(() =>
            {
                var (made, outcome) = _scope.CreateProcessor!(name, data);
                processor = made;
                return outcome;
            });
            if (result is { Succeeded: false })
            {
                failed(result.Error!.Message);
            }

            return new WorkletProcessor(this, processor, failed);
        }

        // Runs a script of the scope under its lock, reports its error and the microtasks after it; null once closed.
        private ScriptResult? Run(Func<ScriptResult> call)
        {
            lock (_sync)
            {
                if (_closed)
                {
                    return null;
                }

                var previous = SynchronizationContext.Current;
                SynchronizationContext.SetSynchronizationContext(_context);
                try
                {
                    var result = call();
                    _runner.Report(result);
                    _runner.PerformMicrotaskCheckpoint();
                    return result;
                }
                finally
                {
                    SynchronizationContext.SetSynchronizationContext(previous);
                }
            }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_closed)
                {
                    return;
                }

                _closed = true;
                _runner.Dispose();
            }
        }

        /// <summary>The processor of an AudioWorkletNode: its process() on the rendering thread, under the scope's lock.</summary>
        private sealed class WorkletProcessor(AudioWorkletScope scope, IScriptAudioProcessor? processor, Action<string> failed) : IAudioWorkletProcessor
        {
            public bool Process(float[][][] inputs, float[][][] outputs, IReadOnlyDictionary<string, float[]> parameters)
            {
                if (processor is null)
                {
                    throw new InvalidOperationException("The processor was not constructed.");
                }

                var keepAlive = false;
                var result = scope.Run(() => processor.Process(inputs, outputs, parameters, out keepAlive));
                if (result is not { Succeeded: true })
                {
                    if (result is not null)
                    {
                        failed(result.Error!.Message);
                    }

                    throw new InvalidOperationException(result?.Error?.Message ?? "The worklet is closed.");
                }

                return keepAlive;
            }
        }

        /// <summary>
        /// The scope's tasks (its ports' messages), in order on one pool item at a time, each under the scope's lock: a slow
        /// process() holds back the scope's own messages, not the pool's threads.
        /// </summary>
        private sealed class WorkletContext(AudioWorkletScope scope) : SynchronizationContext
        {
            private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _tasks = new();
            private int _running;

            public override void Post(SendOrPostCallback d, object? state)
            {
                _tasks.Enqueue((d, state));
                if (Interlocked.Exchange(ref _running, 1) == 0)
                {
                    ThreadPool.QueueUserWorkItem(_ => RunTasks());
                }
            }

            private void RunTasks()
            {
                do
                {
                    while (_tasks.TryDequeue(out var task))
                    {
                        scope.Run(() =>
                        {
                            task.Callback(task.State);
                            return ScriptResult.Success;
                        });
                    }

                    Volatile.Write(ref _running, 0);
                }
                while (!_tasks.IsEmpty && Interlocked.Exchange(ref _running, 1) == 0);
            }

            public override SynchronizationContext CreateCopy() => this;
        }
    }

    /// <summary>
    /// What a MediaStreamAudioDestinationNode renders, as blocks of interleaved PCM to its track's source (#1511), so media
    /// elements and Web Audio sources of the track get it as they get a microphone's sound. Rendering thread.
    /// </summary>
    private sealed class GraphAudioSink(CaptureSource source) : IAudioSink
    {
        private long _frames;

        public void Write(float[][] channels, int channelCount, float sampleRate)
        {
            var frames = IAudioGraph.Quantum;
            var samples = new float[frames * channelCount];
            for (var c = 0; c < channelCount; c++)
            {
                var channel = channels[c];
                for (var i = 0; i < frames; i++)
                {
                    samples[i * channelCount + c] = channel[i];
                }
            }

            source.Write(new AudioSamples((int)sampleRate, channelCount, samples, _frames / (double)sampleRate));
            _frames += frames;
        }
    }

    /// <summary>
    /// Live sound as a graph's input (#1511), a microphone track's or a media element's: its blocks of PCM, resampled linearly
    /// to the graph's rate, read a quantum at a time; at most a fifth of a second waits, so the input stays live when the graph
    /// renders late.
    /// </summary>
    internal sealed class LiveAudioInput(float sampleRate) : IAudioInput, IAudioSampleSink
    {
        private readonly Lock _lock = new();
        private float[] _pending = [];
        private int _frames;
        private int _channels = 1;
        private int _rate;
        private double _position;

        public void Write(AudioSamples samples)
        {
            if (samples.Channels <= 0 || samples.SampleRate <= 0)
            {
                return;
            }

            lock (_lock)
            {
                if (samples.Channels != _channels || samples.SampleRate != _rate)
                {
                    (_channels, _rate, _frames, _position) = (samples.Channels, samples.SampleRate, 0, 0);
                }

                var frames = samples.Frames;
                if (_pending.Length < (_frames + frames) * _channels)
                {
                    Array.Resize(ref _pending, (_frames + frames) * _channels * 2);
                }

                samples.Samples.Span[..(frames * _channels)].CopyTo(_pending.AsSpan(_frames * _channels));
                _frames += frames;
                var limit = _rate / 5;
                if (_frames > limit)
                {
                    Drop(_frames - limit);
                }
            }
        }

        public int Read(float[][] channels)
        {
            lock (_lock)
            {
                var step = _rate / (double)sampleRate;
                if (_rate == 0 || _frames < (int)Math.Ceiling(_position + step * IAudioGraph.Quantum) + 1)
                {
                    return 0;
                }

                var count = Math.Min(_channels, channels.Length);
                for (var i = 0; i < IAudioGraph.Quantum; i++)
                {
                    var at = _position + i * step;
                    var first = (int)at;
                    var fraction = (float)(at - first);
                    for (var c = 0; c < count; c++)
                    {
                        var a = _pending[first * _channels + c];
                        var b = _pending[(first + 1) * _channels + c];
                        channels[c][i] = a + (b - a) * fraction;
                    }
                }

                _position += step * IAudioGraph.Quantum;
                var used = (int)_position;
                Drop(used);
                return count;
            }
        }

        private void Drop(int frames)
        {
            frames = Math.Min(frames, _frames);
            _pending.AsSpan(frames * _channels, (_frames - frames) * _channels).CopyTo(_pending);
            _frames -= frames;
            _position = Math.Max(0, _position - frames);
        }
    }
}
