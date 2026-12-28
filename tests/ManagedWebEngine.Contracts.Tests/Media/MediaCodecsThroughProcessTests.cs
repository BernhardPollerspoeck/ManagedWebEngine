using System.Collections.Concurrent;
using ManagedWebEngine.Ipc;
using ManagedWebEngine.Media;
using ManagedWebEngine.TestDoubles;

namespace ManagedWebEngine.Contracts.Tests.Media;

/// <summary>
/// The WebCodecs codecs (#1512) through the media process's wire: the media server runs in this test process on its own
/// endpoint with fake codecs, the renderer's proxies (MediaClient.Codecs) talk to it as a renderer does. A decoder's frames
/// cross the shared memory segment (a larger frame asks for a larger one), chunks and audio go inline.
/// </summary>
public sealed class MediaCodecsThroughProcessTests : IDisposable
{
    private readonly string _folder = IpcEngineConnection.CreateSessionDirectory();
    private readonly CancellationTokenSource _stop = new();
    private readonly MediaClient _client;
    private readonly Task _serving;

    public MediaCodecsThroughProcessTests()
    {
        var endpoint = IpcTransport.NewEndpoint(_folder, "media-codecs.sock");
        var listening = new TaskCompletionSource();
        _serving = MediaServer.ServeAsync(new CodecBackend(new TestMediaBackend(), new FakeCodecs()), endpoint, () => listening.TrySetResult(), _stop.Token);
        listening.Task.Wait(TimeSpan.FromSeconds(10));
        _client = new MediaClient(() => IpcTransport.ConnectAsync(endpoint).GetAwaiter().GetResult(), _folder);
    }

    public void Dispose()
    {
        _client.Dispose();
        _stop.Cancel();
        _serving.Wait(TimeSpan.FromSeconds(10));
        _stop.Dispose();
        IpcEngineConnection.TryDelete(_folder);
    }

    [Fact]
    public void IsSupported_answers_what_the_media_process_s_codecs_say()
    {
        var codecs = _client.Codecs!;

        Assert.True(codecs.IsSupported(new MediaCodecConfig(MediaCodecKind.VideoDecoder, "vp8")));
        Assert.True(codecs.IsSupported(new MediaCodecConfig(MediaCodecKind.AudioEncoder, "opus") { SampleRate = 48000, Channels = 2 }));
        Assert.False(codecs.IsSupported(new MediaCodecConfig(MediaCodecKind.VideoDecoder, "hev1.1.6.L93.B0")));
    }

    [Fact]
    public async Task Video_encodes_and_decodes_both_ways_with_timestamps_and_frames_through_shared_memory()
    {
        var codecs = _client.Codecs!;
        var chunks = new Output();
        using var encoder = codecs.CreateEncoder(new MediaCodecConfig(MediaCodecKind.VideoEncoder, "vp8") { Width = 64, Height = 48 }, chunks);
        // A small frame, then a larger one: the decoder's segment must grow between them.
        (int Width, int Height, long Timestamp)[] inputs = [(64, 48, -33_333), (64, 48, 0), (320, 240, 33_333)];
        foreach (var (width, height, timestamp) in inputs)
        {
            encoder.Encode(Frame(width, height, (byte)(timestamp / 1000 + 100), timestamp), keyFrame: timestamp == 0);
        }

        await encoder.FlushAsync(TestContext.Current.CancellationToken);

        Assert.Equal(inputs.Select(i => i.Timestamp), chunks.Chunks.Select(c => c.Chunk.Timestamp));
        Assert.Equal([true, true, false], chunks.Chunks.Select(c => c.Chunk.Key));
        Assert.Equal([3, 0, 0], chunks.Chunks.Select(c => c.Description.Length));
        Assert.Equal(33_333, chunks.Chunks[0].Chunk.Duration);

        var frames = new Output();
        using var decoder = codecs.CreateDecoder(new MediaCodecConfig(MediaCodecKind.VideoDecoder, "vp8") { Description = new byte[] { 1, 2, 3 } }, frames);
        foreach (var (chunk, _) in chunks.Chunks)
        {
            decoder.Decode(chunk);
        }

        await decoder.FlushAsync(TestContext.Current.CancellationToken);

        Assert.Empty(frames.Errors);
        Assert.Equal(inputs.Select(i => i.Timestamp), frames.Frames.Select(f => f.Timestamp));
        Assert.Equal(inputs.Select(i => (i.Width, i.Height)), frames.Frames.Select(f => (f.Width, f.Height)));
        for (var i = 0; i < inputs.Length; i++)
        {
            var frame = frames.Frames[i];
            Assert.Equal(frame.Stride * frame.Height, frame.Pixels.Length);
            Assert.All(new[] { 0, frame.Pixels.Length - 1 }, at => Assert.Equal((byte)(inputs[i].Timestamp / 1000 + 100), frame.Pixels.Span[at]));
        }
    }

    [Fact]
    public async Task Audio_encodes_and_decodes_with_its_samples_and_timestamps()
    {
        var codecs = _client.Codecs!;
        var chunks = new Output();
        using var encoder = codecs.CreateEncoder(new MediaCodecConfig(MediaCodecKind.AudioEncoder, "opus") { SampleRate = 48000, Channels = 2 }, chunks);
        encoder.Encode(new CodecAudioData(48000, 2, 2, new[] { 0.25f, -0.5f, 1f, 0f }, 20_000));

        await encoder.FlushAsync(TestContext.Current.CancellationToken);

        var frames = new Output();
        using var decoder = codecs.CreateDecoder(new MediaCodecConfig(MediaCodecKind.AudioDecoder, "opus") { SampleRate = 48000, Channels = 2 }, frames);
        decoder.Decode(Assert.Single(chunks.Chunks).Chunk);
        await decoder.FlushAsync(TestContext.Current.CancellationToken);

        var audio = Assert.Single(frames.Audio);
        Assert.Equal((48000, 2, 2, 20_000L), (audio.SampleRate, audio.Channels, audio.Frames, audio.Timestamp));
        Assert.Equal([0.25f, -0.5f, 1f, 0f], audio.Samples.ToArray());
    }

    [Fact]
    public async Task Reset_drops_what_was_queued_and_flush_delivers_only_what_came_after_it()
    {
        var frames = new Output();
        using var decoder = _client.Codecs!.CreateDecoder(new MediaCodecConfig(MediaCodecKind.VideoDecoder, "vp8"), frames);
        decoder.Decode(Chunk(Frame(8, 8, 1, 1_000)));

        decoder.Reset();
        decoder.Decode(Chunk(Frame(8, 8, 2, 2_000)));
        await decoder.FlushAsync(TestContext.Current.CancellationToken);

        Assert.Equal([2_000L], frames.Frames.Select(f => f.Timestamp));
    }

    // flush() then decode() without waiting: the flush's end (Flushed) comes after the outputs before it and before the new
    // chunk's output, on the media process's wire and in the renderer.
    [Fact]
    public async Task A_flush_completes_after_the_outputs_before_it_and_before_those_of_the_next_chunk()
    {
        var events = new ConcurrentQueue<string>();
        using var decoder = _client.Codecs!.CreateDecoder(new MediaCodecConfig(MediaCodecKind.VideoDecoder, "ordered"), new Recording(events));
        decoder.Decode(Chunk(Frame(1, 1, 1, 1_000)));
        var first = decoder.FlushAsync(TestContext.Current.CancellationToken);
        decoder.Decode(Chunk(Frame(1, 1, 2, 2_000)));

        await decoder.FlushAsync(TestContext.Current.CancellationToken);
        await first;

        Assert.Equal(["frame 1000", "flushed", "frame 2000", "flushed"], events);
    }

    [Fact]
    public async Task A_codec_the_media_process_cannot_make_reports_an_error_and_its_flush_fails()
    {
        var output = new Output();
        using var decoder = _client.Codecs!.CreateDecoder(new MediaCodecConfig(MediaCodecKind.VideoDecoder, "hev1.1.6.L93.B0"), output);

        await Assert.ThrowsAsync<IOException>(() => decoder.FlushAsync(TestContext.Current.CancellationToken));

        Assert.Contains("hev1", Assert.Single(output.Errors));
    }

    private static CodecVideoFrame Frame(int width, int height, byte value, long timestamp)
    {
        var pixels = new byte[width * 4 * height];
        pixels.AsSpan().Fill(value);
        return new CodecVideoFrame(width, height, width * 4, pixels, timestamp, 33_333);
    }

    // The fake encoder's chunk of a frame: width, height and the frame's bytes.
    private static EncodedMediaChunk Chunk(CodecVideoFrame frame)
    {
        var data = new byte[8 + frame.Pixels.Length];
        BitConverter.TryWriteBytes(data, frame.Width);
        BitConverter.TryWriteBytes(data.AsSpan(4), frame.Height);
        frame.Pixels.Span.CopyTo(data.AsSpan(8));
        return new EncodedMediaChunk(true, frame.Timestamp, frame.Duration, data);
    }

    /// <summary>What a codec put out, as the proxies delivered it.</summary>
    private sealed class Output : IMediaDecoderOutput, IMediaEncoderOutput
    {
        public List<CodecVideoFrame> Frames { get; } = [];

        public List<CodecAudioData> Audio { get; } = [];

        public List<(EncodedMediaChunk Chunk, ReadOnlyMemory<byte> Description)> Chunks { get; } = [];

        public ConcurrentQueue<string> Errors { get; } = new();

        public void Frame(CodecVideoFrame frame) => Frames.Add(frame);

        void IMediaDecoderOutput.Audio(CodecAudioData data) => Audio.Add(data);

        public void Chunk(EncodedMediaChunk chunk, ReadOnlyMemory<byte> description) => Chunks.Add((chunk, description.ToArray()));

        public void Error(string message) => Errors.Enqueue(message);
    }

    /// <summary>A decoder's output that records the frames' timestamps and the flushes' ends, in the order they come.</summary>
    private sealed class Recording(ConcurrentQueue<string> events) : IMediaDecoderOutput
    {
        public void Frame(CodecVideoFrame frame) => events.Enqueue($"frame {frame.Timestamp}");

        public void Audio(CodecAudioData data) => events.Enqueue($"audio {data.Timestamp}");

        public void Error(string message) => events.Enqueue($"error {message}");

        public void Flushed() => events.Enqueue("flushed");
    }

    private sealed class CodecBackend(TestMediaBackend inner, IMediaCodecs codecs) : IMediaBackend
    {
        public MediaSupport CanPlayType(string mimeType) => inner.CanPlayType(mimeType);

        public IMediaPlayer CreatePlayer(IMediaByteSource source, IVideoFrameSink frames) => inner.CreatePlayer(source, frames);

        public MediaSupport CanPlaySegments(string mimeType) => inner.CanPlaySegments(mimeType);

        public IMediaSegmentPlayer CreateSegmentPlayer(IVideoFrameSink frames) => inner.CreateSegmentPlayer(frames);

        public IMediaCodecs? Codecs => codecs;

        public IAudioOutput? CreateAudioOutput() => inner.CreateAudioOutput();

        public DecodedAudio? DecodeAudio(byte[] file, int sampleRate) => inner.DecodeAudio(file, sampleRate);
    }

    /// <summary>
    /// Fake codecs: the inputs wait in a queue and come out on a thread of their own at the flush, as a pipeline's streaming
    /// thread delivers them. The encoder's chunk is the frame itself (width, height, pixels), the first one carries a description.
    /// </summary>
    private sealed class FakeCodecs : IMediaCodecs
    {
        public bool IsSupported(MediaCodecConfig config) => config.Codec is "vp8" or "opus" or "ordered";

        public IMediaDecoder CreateDecoder(MediaCodecConfig config, IMediaDecoderOutput output) =>
            config.Codec == "ordered" ? new Streaming(output)
            : IsSupported(config) ? new Codec(config, output, null) : throw new NotSupportedException($"No decoder of \"{config.Codec}\".");

        public IMediaEncoder CreateEncoder(MediaCodecConfig config, IMediaEncoderOutput output) =>
            IsSupported(config) ? new Codec(config, null, output) : throw new NotSupportedException($"No encoder of \"{config.Codec}\".");

        /// <summary>
        /// The decoder "ordered": every chunk comes out at once on a thread of its own, as a pipeline's streaming thread
        /// delivers, and a flush's end comes to the output on that thread after the outputs before it (the contract's order).
        /// </summary>
        private sealed class Streaming : IMediaDecoder
        {
            private readonly BlockingCollection<Action> _work = new();
            private readonly IMediaDecoderOutput _output;

            public Streaming(IMediaDecoderOutput output)
            {
                _output = output;
                new Thread(() =>
                {
                    foreach (var work in _work.GetConsumingEnumerable())
                    {
                        work();
                    }
                }) { IsBackground = true, Name = "Fake streaming decoder" }.Start();
            }

            public void Decode(EncodedMediaChunk chunk)
            {
                var data = chunk.Data.ToArray();
                _work.Add(() => _output.Frame(new CodecVideoFrame(1, 1, 4, data.AsMemory(8, 4), chunk.Timestamp, chunk.Duration)));
            }

            public Task FlushAsync(CancellationToken cancellationToken)
            {
                var flushed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _work.Add(() =>
                {
                    _output.Flushed();
                    flushed.TrySetResult();
                });
                return flushed.Task;
            }

            public void Reset()
            {
            }

            public void Dispose() => _work.CompleteAdding();
        }

        private sealed class Codec(MediaCodecConfig config, IMediaDecoderOutput? decoded, IMediaEncoderOutput? encoded) : IMediaDecoder, IMediaEncoder
        {
            private readonly ConcurrentQueue<Action> _queued = new();
            private bool _first = true;

            public void Decode(EncodedMediaChunk chunk)
            {
                var data = chunk.Data.ToArray();
                if (config.Kind == MediaCodecKind.AudioDecoder)
                {
                    var samples = new float[data.Length / sizeof(float)];
                    Buffer.BlockCopy(data, 0, samples, 0, data.Length);
                    _queued.Enqueue(() => decoded!.Audio(new CodecAudioData(config.SampleRate, config.Channels, samples.Length / config.Channels, samples, chunk.Timestamp)));
                    return;
                }

                var (width, height) = (BitConverter.ToInt32(data, 0), BitConverter.ToInt32(data, 4));
                _queued.Enqueue(() => decoded!.Frame(new CodecVideoFrame(width, height, width * 4, data.AsMemory(8), chunk.Timestamp, chunk.Duration)));
            }

            public void Encode(CodecVideoFrame frame, bool keyFrame)
            {
                var chunk = Chunk(frame) with { Key = keyFrame || _first };
                ReadOnlyMemory<byte> description = _first ? new byte[] { 9, 8, 7 } : ReadOnlyMemory<byte>.Empty;
                _first = false;
                _queued.Enqueue(() => encoded!.Chunk(chunk, description));
            }

            public void Encode(CodecAudioData data)
            {
                var bytes = new byte[data.Samples.Length * sizeof(float)];
                Buffer.BlockCopy(data.Samples.ToArray(), 0, bytes, 0, bytes.Length);
                _queued.Enqueue(() => encoded!.Chunk(new EncodedMediaChunk(true, data.Timestamp, null, bytes), ReadOnlyMemory<byte>.Empty));
            }

            public Task FlushAsync(CancellationToken cancellationToken) => Task.Run(() =>
            {
                while (_queued.TryDequeue(out var output))
                {
                    output();
                }

                decoded?.Flushed();
                encoded?.Flushed();
            }, cancellationToken);

            public void Reset() => _queued.Clear();

            public void Dispose()
            {
            }
        }
    }
}
