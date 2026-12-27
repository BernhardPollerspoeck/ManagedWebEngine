using ManagedWebEngine.Media;

namespace ManagedWebEngine.Core;

/// <summary>
/// The engine's own sound (#1509), internal until Web Audio uses it: renders quanta of <see cref="Quantum"/> frames with
/// <paramref name="render"/> (interleaved float samples, a pull callback as Web Audio's rendering thread has it) and writes them
/// to the media backend's audio output as far as it takes them, so nothing is lost and nothing waits. <see cref="CurrentTime"/>
/// is the output's clock in seconds, what <c>AudioContext.currentTime</c> derives from.
/// </summary>
internal sealed class AudioRenderLoop : IDisposable
{
    /// <summary>Web Audio's render quantum.</summary>
    public const int Quantum = 128;

    private readonly IAudioOutput _output;
    private readonly AudioOutputFormat _format;
    private readonly Action<Span<float>> _render;
    private readonly float[] _quantum;
    private readonly CancellationTokenSource _stop = new();
    private int _pending;
    private Thread? _thread;
    private bool _disposed;

    private AudioRenderLoop(IAudioOutput output, AudioOutputFormat format, Action<Span<float>> render)
    {
        (_output, _format, _render) = (output, format, render);
        _quantum = new float[Quantum * format.Channels];
    }

    /// <summary>The frames rendered so far.</summary>
    public long RenderedFrames { get; private set; }

    /// <summary>The output's clock: the seconds the device has played.</summary>
    public double CurrentTime => (double)_output.PlayedFrames / _format.SampleRate;

    /// <summary>The delay from a frame rendered now to the speaker, in seconds.</summary>
    public double OutputLatency => _output.Latency;

    public AudioOutputState State => _output.State;

    /// <summary>The loop on <paramref name="backend"/>'s audio output, opened for <paramref name="format"/>; null without one.</summary>
    public static AudioRenderLoop? Open(IMediaBackend backend, AudioOutputFormat format, Action<Span<float>> render)
    {
        if (backend.CreateAudioOutput() is not { } output)
        {
            return null;
        }

        output.Open(format);
        return new AudioRenderLoop(output, format, render);
    }

    /// <summary>
    /// Renders and writes quanta while the output takes them; a quantum it takes only in part waits for the next call, so the
    /// samples stay in order without a gap. Returns the frames written.
    /// </summary>
    public int Pump()
    {
        var written = 0;
        while (_output.State == AudioOutputState.Playing)
        {
            if (_pending == 0)
            {
                if (_output.WritableFrames < Quantum)
                {
                    break;
                }

                _render(_quantum);
                RenderedFrames += Quantum;
                _pending = Quantum;
            }

            var took = _output.Write(_quantum.AsSpan((Quantum - _pending) * _format.Channels, _pending * _format.Channels));
            if (took == 0)
            {
                break;
            }

            _pending -= took;
            written += took;
        }

        return written;
    }

    /// <summary>
    /// Raised on the loop's thread when it ends because the output stopped playing (the device failed, the media process
    /// ended), not when it is disposed.
    /// </summary>
    public event Action? Failed;

    /// <summary>Pumps on a thread of its own until disposed, looking a few times per quantum.</summary>
    public void Start()
    {
        var interval = TimeSpan.FromSeconds((double)Quantum / _format.SampleRate / 2);
        _thread = new Thread(() =>
        {
            try
            {
                while (!_stop.IsCancellationRequested && _output.State == AudioOutputState.Playing)
                {
                    Pump();
                    _stop.Token.WaitHandle.WaitOne(interval);
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // A failing node ends the sound of this loop, never the process.
                System.Diagnostics.Trace.TraceError($"Web Audio rendering stopped: {exception.Message}");
                return;
            }

            if (!_stop.IsCancellationRequested)
            {
                Failed?.Invoke();
            }
        }) { IsBackground = true, Name = "Audio render loop" };
        _thread.Start();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _stop.Cancel();
        _thread?.Join();
        _output.Dispose();
        _stop.Dispose();
    }
}
