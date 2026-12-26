using System.Collections.Concurrent;
using ManagedWebEngine.Media;
using ManagedWebEngine.Media.GStreamer;

namespace ManagedWebEngine.Contracts.Tests.Media;

/// <summary>
/// The WebCodecs codecs of the GStreamer backend (#1512) against the system's GStreamer: a test video (red, then green 64×48
/// frames, generated in the test) encoded and decoded back, VP8 and H.264 where the system has their elements (otherwise the
/// test skips itself and says which codec is missing), with the timestamps kept, <c>flush</c> delivering every output before
/// it completes and <c>reset</c> dropping what was queued. They skip themselves where GStreamer is missing (as in the agent
/// container), so no class is left out by name for them.
/// </summary>
public sealed class GStreamerCodecsTests
{
    private const int Width = 64, Height = 48;

    [Theory]
    [InlineData("vp8")]
    [InlineData("avc1.42001E")]
    public async Task A_test_video_encodes_and_decodes_back_with_its_timestamps(string codec)
    {
        var codecs = Codecs();
        var encoderConfig = new MediaCodecConfig(MediaCodecKind.VideoEncoder, codec) { Width = Width, Height = Height, Framerate = 30 };
        var decoderConfig = new MediaCodecConfig(MediaCodecKind.VideoDecoder, codec);
        Assert.SkipUnless(codecs.IsSupported(encoderConfig) && codecs.IsSupported(decoderConfig), $"This system has no GStreamer encoder and decoder for {codec}.");

        var encoded = new Outputs();
        using (var encoder = codecs.CreateEncoder(encoderConfig, encoded))
        {
            for (var i = 0; i < 10; i++)
            {
                encoder.Encode(Frame(i < 5 ? ((byte)0, (byte)0, (byte)255) : ((byte)0, (byte)255, (byte)0), i * 33_333L), keyFrame: i == 0);
            }

            await encoder.FlushAsync(TestContext.Current.CancellationToken);
        }

        Assert.Null(encoded.Failure);
        var chunks = encoded.Chunks.ToList();
        Assert.Equal(10, chunks.Count);
        Assert.True(chunks[0].Chunk.Key);
        Assert.Equal(Enumerable.Range(0, 10).Select(i => i * 33_333L), chunks.Select(c => c.Chunk.Timestamp).Order());

        // H.264 in avc format hands its avcC over as the decoder description, as VideoEncoder's metadata does.
        var description = chunks.Select(c => c.Description).FirstOrDefault(d => !d.IsEmpty);
        var decoded = new Outputs();
        using (var decoder = codecs.CreateDecoder(decoderConfig with { Description = description }, decoded))
        {
            foreach (var (chunk, _) in chunks)
            {
                decoder.Decode(chunk);
            }

            await decoder.FlushAsync(TestContext.Current.CancellationToken);
        }

        Assert.Null(decoded.Failure);
        var frames = decoded.Frames.ToList();
        Assert.Equal(chunks.Select(c => c.Chunk.Timestamp).Order(), frames.Select(f => f.Timestamp));
        Assert.All(frames, f => Assert.Equal((Width, Height), (f.Width, f.Height)));
        var (_, g, r) = Center(frames[1]);
        Assert.True(r > 200 && g < 60, $"The second frame is red: r {r}, g {g}.");
        (_, g, r) = Center(frames[8]);
        Assert.True(g > 200 && r < 60, $"The ninth frame is green: r {r}, g {g}.");
    }

    [Fact]
    public async Task Reset_drops_the_queued_chunks_and_the_decoder_decodes_again_from_a_key_chunk()
    {
        var codecs = Codecs();
        var encoderConfig = new MediaCodecConfig(MediaCodecKind.VideoEncoder, "vp8") { Width = Width, Height = Height, Framerate = 30 };
        var decoderConfig = new MediaCodecConfig(MediaCodecKind.VideoDecoder, "vp8");
        Assert.SkipUnless(codecs.IsSupported(encoderConfig) && codecs.IsSupported(decoderConfig), "This system has no GStreamer VP8 encoder and decoder.");

        var encoded = new Outputs();
        using (var encoder = codecs.CreateEncoder(encoderConfig, encoded))
        {
            encoder.Encode(Frame(((byte)0, (byte)0, (byte)255), 0), keyFrame: true);
            await encoder.FlushAsync(TestContext.Current.CancellationToken);
        }

        var key = Assert.Single(encoded.Chunks).Chunk;
        var decoded = new Outputs();
        using var decoder = codecs.CreateDecoder(decoderConfig, decoded);
        decoder.Decode(key);
        var pending = decoder.FlushAsync(TestContext.Current.CancellationToken);
        decoder.Reset();
        // GStreamer may have drained before the reset (the flush completed) or not (the reset cancelled it): both are right;
        // what counts is that no output of before comes once Reset returned.
        var beforeReset = decoded.Frames.Count;
        try
        {
            await pending;
        }
        catch (OperationCanceledException)
        {
        }

        decoder.Decode(key with { Timestamp = 5_000 });
        await decoder.FlushAsync(TestContext.Current.CancellationToken);
        Assert.Equal([5_000L], decoded.Frames.Skip(beforeReset).Select(f => f.Timestamp));
    }

    [Fact]
    public void IsSupported_knows_no_made_up_codec_and_no_video_codec_for_audio()
    {
        var codecs = Codecs();
        Assert.False(codecs.IsSupported(new MediaCodecConfig(MediaCodecKind.VideoDecoder, "vp9")));
        Assert.False(codecs.IsSupported(new MediaCodecConfig(MediaCodecKind.VideoDecoder, "nonsense")));
        Assert.False(codecs.IsSupported(new MediaCodecConfig(MediaCodecKind.AudioDecoder, "vp8") { SampleRate = 48000, Channels = 2 }));
        Assert.False(codecs.IsSupported(new MediaCodecConfig(MediaCodecKind.VideoEncoder, "vp8")));
    }

    private static IMediaCodecs Codecs()
    {
        var backend = GStreamerMediaBackend.TryCreate();
        Assert.SkipWhen(backend is null, "GStreamer is not installed.");
        return backend!.Codecs!;
    }

    private static CodecVideoFrame Frame((byte B, byte G, byte R) color, long timestamp)
    {
        var pixels = new byte[Width * Height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (color.B, color.G, color.R, 255);
        }

        return new CodecVideoFrame(Width, Height, Width * 4, pixels, timestamp, 33_333);
    }

    private static (byte B, byte G, byte R) Center(CodecVideoFrame frame)
    {
        var at = Height / 2 * frame.Stride + Width / 2 * 4;
        var pixels = frame.Pixels.Span;
        return (pixels[at], pixels[at + 1], pixels[at + 2]);
    }

    private sealed class Outputs : IMediaDecoderOutput, IMediaEncoderOutput
    {
        public ConcurrentQueue<CodecVideoFrame> Frames { get; } = new();

        public ConcurrentQueue<(EncodedMediaChunk Chunk, ReadOnlyMemory<byte> Description)> Chunks { get; } = new();

        public string? Failure { get; private set; }

        public void Frame(CodecVideoFrame frame) => Frames.Enqueue(frame);

        public void Audio(CodecAudioData data)
        {
        }

        public void Chunk(EncodedMediaChunk chunk, ReadOnlyMemory<byte> description) => Chunks.Enqueue((chunk, description));

        public void Error(string message) => Failure = message;
    }
}
