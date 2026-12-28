using System.Collections.Concurrent;
using ManagedWebEngine.Media;
using ManagedWebEngine.Script;

namespace ManagedWebEngine.Core;

/// <summary>
/// The WebCodecs part of the script host (#1512): the media backend's codecs (<see cref="IMediaBackend.Codecs"/>; through the
/// media process its proxies) for the document's VideoDecoder, VideoEncoder, AudioDecoder and AudioEncoder.
/// </summary>
internal sealed partial class ScriptRunner
{
    private IMediaCodecs? Codecs => _context is { } context && _worker is null ? context.Page.Media.Backend?.Codecs : null;

    bool IScriptHost.IsCodecSupported(MediaCodecConfig config) => Codecs is { } codecs && codecs.IsSupported(config);

    IScriptCodec? IScriptHost.CreateCodec(MediaCodecConfig config, ScriptCallback onOutput)
    {
        if (Codecs is not { } codecs || !codecs.IsSupported(config))
        {
            return null;
        }

        var codec = new ScriptCodec(this, onOutput);
        try
        {
            if (config.Kind is MediaCodecKind.VideoDecoder or MediaCodecKind.AudioDecoder)
            {
                codec.Decoder = codecs.CreateDecoder(config, codec);
            }
            else
            {
                codec.Encoder = codecs.CreateEncoder(config, codec);
            }
        }
        catch (NotSupportedException)
        {
            return null;
        }

        return codec;
    }

    /// <summary>
    /// A codec of the document's scripts: the backend's outputs (on its threads) are queued, and one task on the engine thread
    /// (its synchronization context) runs the realm's callback for every batch, followed by a microtask checkpoint. A reset
    /// starts a new generation: outputs of the old one are dropped.
    /// </summary>
    internal sealed class ScriptCodec(ScriptRunner runner, ScriptCallback onOutput) : IScriptCodec, IMediaDecoderOutput, IMediaEncoderOutput
    {
        private readonly SynchronizationContext? _engineThread = SynchronizationContext.Current;
        private readonly ConcurrentQueue<(int Generation, ScriptCodecOutput Output)> _outputs = new();
        // The ids of the flushes not ended yet, oldest first.
        private readonly ConcurrentQueue<int> _flushes = new();
        private int _generation;
        private int _scheduled;
        private bool _closed;

        public IMediaDecoder? Decoder { get; set; }

        public IMediaEncoder? Encoder { get; set; }

        public void Decode(EncodedMediaChunk chunk) => Decoder?.Decode(chunk);

        public void Encode(CodecVideoFrame frame, bool keyFrame) => Encoder?.Encode(frame, keyFrame);

        public void Encode(CodecAudioData data) => Encoder?.Encode(data);

        // The flush's end comes as the backend's Flushed output, in the order of the outputs (the flushes complete in order,
        // so the oldest id is the one that ended); only a failed flush is reported from its task.
        public void Flush(int id)
        {
            var generation = _generation;
            _flushes.Enqueue(id);
            var flushing = Decoder?.FlushAsync(CancellationToken.None) ?? Encoder?.FlushAsync(CancellationToken.None);
            flushing?.ContinueWith(task =>
            {
                if (task.IsFaulted)
                {
                    Add(generation, new ScriptCodecOutput { Error = task.Exception!.InnerException?.Message ?? "The codec failed." });
                }
            }, TaskScheduler.Default);
        }

        // The backend first: once its Reset returned no output of before comes, and those that came meanwhile carry the old
        // generation and are dropped.
        public void Reset()
        {
            Decoder?.Reset();
            Encoder?.Reset();
            Interlocked.Increment(ref _generation);
            _outputs.Clear();
            _flushes.Clear();
        }

        public void Close()
        {
            _closed = true;
            Reset();
            Decoder?.Dispose();
            Encoder?.Dispose();
        }

        public ScriptCodecOutput? TakeOutput()
        {
            while (_outputs.TryDequeue(out var next))
            {
                if (next.Generation == Volatile.Read(ref _generation) && !_closed)
                {
                    return next.Output;
                }
            }

            return null;
        }

        void IMediaDecoderOutput.Frame(CodecVideoFrame frame) => Add(Volatile.Read(ref _generation), new ScriptCodecOutput { Frame = frame });

        void IMediaDecoderOutput.Audio(CodecAudioData data) => Add(Volatile.Read(ref _generation), new ScriptCodecOutput { Audio = data });

        void IMediaDecoderOutput.Error(string message) => Add(Volatile.Read(ref _generation), new ScriptCodecOutput { Error = message });

        void IMediaEncoderOutput.Chunk(EncodedMediaChunk chunk, ReadOnlyMemory<byte> description) =>
            Add(Volatile.Read(ref _generation), new ScriptCodecOutput { Chunk = chunk, Description = description.ToArray() });

        void IMediaEncoderOutput.Error(string message) => Add(Volatile.Read(ref _generation), new ScriptCodecOutput { Error = message });

        void IMediaDecoderOutput.Flushed() => Flushed();

        void IMediaEncoderOutput.Flushed() => Flushed();

        private void Flushed()
        {
            if (_flushes.TryDequeue(out var id))
            {
                Add(Volatile.Read(ref _generation), new ScriptCodecOutput { Flushed = id });
            }
        }

        private void Add(int generation, ScriptCodecOutput output)
        {
            _outputs.Enqueue((generation, output));
            if (Interlocked.Exchange(ref _scheduled, 1) == 0)
            {
                if (_engineThread is { } sync)
                {
                    sync.Post(static state => ((ScriptCodec)state!).Run(), this);
                }
                else
                {
                    Run();
                }
            }
        }

        private void Run()
        {
            Volatile.Write(ref _scheduled, 0);
            if (runner._disposed || _closed || _outputs.IsEmpty)
            {
                return;
            }

            runner.Report(runner.Timed(() => runner._realm.Invoke(onOutput, [])));
            runner.PerformMicrotaskCheckpoint();
        }
    }
}
