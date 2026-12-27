using System.Diagnostics;
using ManagedWebEngine.Media;
using ManagedWebEngine.Script;
using ManagedWebEngine.WebAudio;

namespace ManagedWebEngine.Core;

/// <summary>
/// The engine's half of Web Audio (#1510): the AudioContexts of the realm's document, their autoplay rule and their audio
/// thread, the offline rendering and decodeAudioData off the engine thread, and the graph's events as tasks of their own.
/// </summary>
internal sealed partial class ScriptRunner
{
    private readonly List<AudioContextHost> _audioContexts = [];

    // Cancelled when the document closes: its offline renderings stop between quanta.
    private readonly CancellationTokenSource _audioWork = new();

    /// <summary>The rate of a context created without one: the usual rate of audio devices.</summary>
    internal const float DefaultAudioSampleRate = 48000;

    IScriptAudioContext? IScriptHost.CreateAudioContext(float? sampleRate, ScriptCallback onStateChange, ScriptCallback onEnded)
    {
        if (_worker is not null || _disposed || _context is null || _context.Page.Services.WebAudio is not { } webAudio)
        {
            return null;
        }

        var graph = webAudio.CreateGraph(sampleRate ?? DefaultAudioSampleRate, 2);
        ObserveEnded(graph, onEnded);
        var host = new AudioContextHost(this, graph, onStateChange);
        _audioContexts.Add(host);
        if (AutoplayAllowed)
        {
            host.Start();
        }

        return host;
    }

    IAudioGraph? IScriptHost.CreateOfflineAudioGraph(int channels, float sampleRate, ScriptCallback onEnded)
    {
        if (_disposed || _context?.Page.Services.WebAudio is not { } webAudio)
        {
            return null;
        }

        var graph = webAudio.CreateGraph(sampleRate, channels);
        ObserveEnded(graph, onEnded);
        return graph;
    }

    Task<float[][]>? IScriptHost.RenderOfflineAudio(IAudioGraph graph, int length, ScriptCallback completion)
    {
        if (_disposed)
        {
            return null;
        }

        var cancellation = _audioWork.Token;
        var task = Task.Run(() => graph.RenderOffline(length, cancellation), cancellation);
        _ = CompleteFetchAsync(task, completion);
        return task;
    }

    Task<AudioBufferData?>? IScriptHost.DecodeAudioData(byte[] data, float sampleRate, ScriptCallback completion)
    {
        if (_disposed || _context?.Page.Services.WebAudio is not { } webAudio)
        {
            return null;
        }

        // The renderer's own WAV decoder first, then the media backend (in this process or in the media process), which knows
        // the codecs of the system: MP3, Ogg, AAC, FLAC.
        var media = _context.Page.Services.Media;
        var task = Task.Run(() => webAudio.Decode(data, sampleRate)
            ?? (media?.DecodeAudio(data, (int)MathF.Round(sampleRate)) is { Frames: > 0 } decoded ? Planar(decoded) : null));
        _ = CompleteFetchAsync(task, completion);
        return task;
    }

    // The media backend's interleaved samples as an AudioBuffer's channels.
    private static AudioBufferData Planar(DecodedAudio decoded)
    {
        var channels = new float[decoded.Channels][];
        for (var c = 0; c < channels.Length; c++)
        {
            var channel = channels[c] = new float[decoded.Frames];
            for (var f = 0; f < channel.Length; f++)
            {
                channel[f] = decoded.Samples[f * decoded.Channels + c];
            }
        }

        return new AudioBufferData(decoded.SampleRate, channels);
    }

    // Chrome's autoplay rule: the document may use "autoplay" (Permissions Policy) and the person has activated it.
    private bool AutoplayAllowed => _document.HasStickyUserActivation && AutoplayFeatureEnabled;

    private bool AutoplayFeatureEnabled => BrowsingContext.FeatureEnabled(_document, "autoplay");

    // A source's end comes on the rendering thread; the ended event is a task of the engine thread.
    private void ObserveEnded(IAudioGraph graph, ScriptCallback onEnded)
    {
        var engineThread = SynchronizationContext.Current;
        graph.Ended += node => engineThread?.Post(_ => RunAudioCallback(onEnded, (double)node.Id), null);
    }

    private void RunAudioCallback(ScriptCallback callback, object argument)
    {
        if (_disposed)
        {
            return;
        }

        Report(Timed(() => _realm.Invoke(callback, [argument])));
        PerformMicrotaskCheckpoint();
    }

    private void CloseAudioContexts()
    {
        foreach (var context in _audioContexts)
        {
            context.Shut();
        }

        _audioContexts.Clear();
        _audioWork.Cancel();
        _audioWork.Dispose();
    }

    /// <summary>
    /// One real-time context: its graph rendered by an <see cref="AudioRenderLoop"/> on the media backend's audio output (in
    /// this process or in the media process), or, without an output, by a thread of its own at the same pace, so the clock and
    /// the ended events go on.
    /// </summary>
    private sealed class AudioContextHost(ScriptRunner runner, IAudioGraph graph, ScriptCallback onStateChange) : IScriptAudioContext
    {
        private readonly List<ScriptCallback> _waitingResumes = [];
        private AudioRenderLoop? _loop;
        private Thread? _clockThread;
        private CancellationTokenSource? _stopClock;
        private string _state = "suspended";

        public IAudioGraph Graph => graph;

        public string State => _state;

        public double CurrentTime => graph.RenderedFrames / (double)graph.SampleRate;

        public double BaseLatency => IAudioGraph.Quantum / (double)graph.SampleRate;

        public double OutputLatency => _loop?.OutputLatency ?? 0;

        public Task Resume(ScriptCallback completion)
        {
            if (_state == "closed")
            {
                return Done(completion);
            }

            if (!runner.AutoplayAllowed)
            {
                // Chrome keeps the promise pending until the person activates the document. Where the Permissions Policy
                // blocks "autoplay" (a frame without allow="autoplay"), no activation lets it start: it stays pending.
                if (_waitingResumes.Count == 0 && runner.AutoplayFeatureEnabled && runner._context is { } context)
                {
                    context.Page.UserActivated += OnUserActivated;
                }

                _waitingResumes.Add(completion);
                return Task.CompletedTask;
            }

            Start();
            return Done(completion);
        }

        private void OnUserActivated()
        {
            // An activation of another document of the page does not count: this one must have it, and may use "autoplay".
            if (!runner.AutoplayAllowed && !runner._disposed && _state != "closed")
            {
                return;
            }

            runner._context?.Page.UserActivated -= OnUserActivated;
            if (_state == "closed" || runner._disposed)
            {
                return;
            }

            Start();
            foreach (var waiting in _waitingResumes)
            {
                _ = Done(waiting);
            }

            _waitingResumes.Clear();
        }

        public Task Suspend(ScriptCallback completion)
        {
            // A suspend after a resume still waiting for activation wins, as the two calls would run in order: the waiting
            // resumes are done, the context stays suspended.
            if (_waitingResumes.Count > 0)
            {
                runner._context?.Page.UserActivated -= OnUserActivated;
                foreach (var waiting in _waitingResumes)
                {
                    _ = Done(waiting);
                }

                _waitingResumes.Clear();
            }

            if (_state == "running")
            {
                StopRendering();
                SetState("suspended");
            }

            return Done(completion);
        }

        public Task Close(ScriptCallback completion)
        {
            var wasClosed = _state == "closed";
            Shut();
            if (!wasClosed)
            {
                _ = QueueStateChange("closed");
            }

            return Done(completion);
        }

        public void Start()
        {
            if (_state != "suspended")
            {
                return;
            }

            var loop = runner._context?.Page.Services.Media is { } backend
                ? AudioRenderLoop.Open(backend, new AudioOutputFormat((int)graph.SampleRate, graph.Channels), graph.Render)
                : null;
            if (loop?.State == AudioOutputState.Playing)
            {
                // An output that fails later (the device is gone, the media process ended) hands over to the clock thread,
                // so currentTime and the ended events go on.
                var engineThread = SynchronizationContext.Current;
                loop.Failed += () => engineThread?.Post(_ => FallBackToClock(loop), null);
                _loop = loop;
                loop.Start();
            }
            else
            {
                loop?.Dispose();
                StartClock();
            }

            SetState("running");
        }

        private void FallBackToClock(AudioRenderLoop failed)
        {
            if (_loop != failed || _state != "running")
            {
                return;
            }

            _loop = null;
            failed.Dispose();
            StartClock();
        }

        // No audio output: render at the device's pace and drop the samples.
        private void StartClock()
        {
            var stop = _stopClock = new CancellationTokenSource();
            var buffer = new float[IAudioGraph.Quantum * graph.Channels];
            var started = Stopwatch.GetTimestamp();
            var first = graph.RenderedFrames;
            _clockThread = new Thread(() =>
            {
                while (!stop.IsCancellationRequested)
                {
                    var due = first + (long)(Stopwatch.GetElapsedTime(started).TotalSeconds * graph.SampleRate);
                    while (graph.RenderedFrames + IAudioGraph.Quantum <= due && !stop.IsCancellationRequested)
                    {
                        graph.Render(buffer);
                    }

                    stop.Token.WaitHandle.WaitOne(TimeSpan.FromMilliseconds(5));
                }
            }) { IsBackground = true, Name = "Audio clock" };
            _clockThread.Start();
        }

        private void StopRendering()
        {
            _loop?.Dispose();
            _loop = null;
            _stopClock?.Cancel();
            _clockThread?.Join();
            _stopClock?.Dispose();
            _stopClock = null;
            _clockThread = null;
        }

        public void Shut()
        {
            StopRendering();
            runner._context?.Page.UserActivated -= OnUserActivated;

            // Web Audio 1.2.3: closing rejects the resumes still waiting.
            foreach (var waiting in _waitingResumes)
            {
                _ = Reject(waiting);
            }

            _waitingResumes.Clear();
            if (_state != "closed")
            {
                _state = "closed";
                graph.Dispose();
            }
        }

        private void SetState(string state)
        {
            if (_state == state)
            {
                return;
            }

            _state = state;
            _ = QueueStateChange(state);
        }

        private async Task QueueStateChange(string state)
        {
            await Task.Yield();
            runner.RunAudioCallback(onStateChange, state);
        }

        private async Task Reject(ScriptCallback completion)
        {
            await Task.Yield();
            runner.RunAudioCallback(completion, "Cannot resume a closed AudioContext.");
        }

        private Task Done(ScriptCallback completion)
        {
            var task = Task.CompletedTask;
            _ = runner.CompleteFetchAsync(task, completion);
            return task;
        }
    }
}
