namespace ManagedWebEngine.Media;

/// <summary>
/// The codecs of WebCodecs (#1512): decoders and encoders of single chunks and frames, without a container and without a
/// player, as <c>VideoDecoder</c>, <c>VideoEncoder</c>, <c>AudioDecoder</c> and <c>AudioEncoder</c> use them. A media backend
/// that has them returns them from <see cref="IMediaBackend.Codecs"/>. Codec strings are those of the WebCodecs codec
/// registry ("vp8", "vp09.00.10.08", "av01.0.04M.08", "avc1.42001E", "opus", "mp4a.40.2"). Timestamps and durations are in
/// microseconds, as in WebCodecs. Own types only.
/// </summary>
public interface IMediaCodecs
{
    /// <summary>
    /// Whether this system can decode or encode <paramref name="config"/>: true only if the codec string is known and the
    /// system has the elements for it (what <c>isConfigSupported</c> reports, honestly, per system).
    /// </summary>
    bool IsSupported(MediaCodecConfig config);

    /// <summary>
    /// A decoder of <paramref name="config"/> (<see cref="MediaCodecKind.VideoDecoder"/> or <see cref="MediaCodecKind.AudioDecoder"/>);
    /// <see cref="NotSupportedException"/> if <see cref="IsSupported"/> says no. Its frames or audio data go to <paramref name="output"/>.
    /// </summary>
    IMediaDecoder CreateDecoder(MediaCodecConfig config, IMediaDecoderOutput output);

    /// <summary>
    /// An encoder of <paramref name="config"/> (<see cref="MediaCodecKind.VideoEncoder"/> or <see cref="MediaCodecKind.AudioEncoder"/>);
    /// <see cref="NotSupportedException"/> if <see cref="IsSupported"/> says no. Its chunks go to <paramref name="output"/>.
    /// </summary>
    IMediaEncoder CreateEncoder(MediaCodecConfig config, IMediaEncoderOutput output);
}

/// <summary>The four codec kinds of WebCodecs.</summary>
public enum MediaCodecKind : byte { VideoDecoder, VideoEncoder, AudioDecoder, AudioEncoder }

/// <summary>
/// A codec configuration (VideoDecoderConfig, VideoEncoderConfig, AudioDecoderConfig, AudioEncoderConfig in one record):
/// the codec string, for video the coded size (encoders: the frame size), for audio the sample rate and channel count, for
/// encoders the bitrate in bits per second (0: the encoder's default) and the frame rate, and for decoders the codec's
/// description (<c>description</c>: avcC for "avc1", AudioSpecificConfig for AAC, the OpusHead for Opus), empty without one.
/// <paramref name="AnnexB"/>: an H.264 encoder writes Annex B (start codes) instead of the avc format with a description.
/// </summary>
public sealed record MediaCodecConfig(MediaCodecKind Kind, string Codec)
{
    public int Width { get; init; }

    public int Height { get; init; }

    public int SampleRate { get; init; }

    public int Channels { get; init; }

    public long Bitrate { get; init; }

    public double Framerate { get; init; }

    public ReadOnlyMemory<byte> Description { get; init; }

    public bool AnnexB { get; init; }
}

/// <summary>An encoded chunk (EncodedVideoChunk, EncodedAudioChunk): key or delta, timestamp and duration in microseconds.</summary>
public sealed record EncodedMediaChunk(bool Key, long Timestamp, long? Duration, ReadOnlyMemory<byte> Data);

/// <summary>
/// A raw video frame of a decoder's output or an encoder's input: <paramref name="Width"/> by <paramref name="Height"/>
/// pixels, rows of <paramref name="Stride"/> bytes, 32-bit BGRA with premultiplied alpha (opaque video has alpha 255).
/// </summary>
public sealed record CodecVideoFrame(int Width, int Height, int Stride, ReadOnlyMemory<byte> Pixels, long Timestamp, long? Duration);

/// <summary>
/// Raw audio of a decoder's output or an encoder's input: <paramref name="Frames"/> frames of <paramref name="Channels"/>
/// interleaved 32-bit float samples (f32) at <paramref name="SampleRate"/>.
/// </summary>
public sealed record CodecAudioData(int SampleRate, int Channels, int Frames, ReadOnlyMemory<float> Samples, long Timestamp);

/// <summary>
/// A decoder. Its methods return at once and keep the order of their calls; the work runs on the decoder's own thread.
/// Used from one thread at a time.
/// </summary>
public interface IMediaDecoder : IDisposable
{
    /// <summary>Queues a chunk; its frames or audio data come to the output with the chunk's timestamp.</summary>
    void Decode(EncodedMediaChunk chunk);

    /// <summary>
    /// Completes once every queued chunk has come out (WebCodecs' <c>flush()</c>); the next chunk must be a key chunk. Its end
    /// also comes to the output, in the order of the outputs (<see cref="IMediaDecoderOutput.Flushed"/>).
    /// </summary>
    Task FlushAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Drops the queued chunks and every output not delivered yet (<c>reset()</c>, also <c>configure()</c> again): once it
    /// returned, no output of an earlier chunk comes.
    /// </summary>
    void Reset();
}

/// <summary>An encoder, as <see cref="IMediaDecoder"/>: in order, on its own thread, used from one thread at a time.</summary>
public interface IMediaEncoder : IDisposable
{
    /// <summary>Queues a video frame (video encoders); <paramref name="keyFrame"/> asks for a key chunk.</summary>
    void Encode(CodecVideoFrame frame, bool keyFrame);

    /// <summary>Queues audio (audio encoders).</summary>
    void Encode(CodecAudioData data);

    /// <summary>Completes once every queued input has come out as chunks; its end also comes to the output (<see cref="IMediaEncoderOutput.Flushed"/>).</summary>
    Task FlushAsync(CancellationToken cancellationToken);

    /// <summary>Drops the queued input and every chunk not delivered yet; once it returned, no chunk of earlier input comes.</summary>
    void Reset();
}

/// <summary>Where a decoder's output goes; called on the decoder's thread, in presentation order.</summary>
public interface IMediaDecoderOutput
{
    void Frame(CodecVideoFrame frame);

    void Audio(CodecAudioData data);

    /// <summary>The decoder failed (an EncodingError for the page); it delivers nothing after it.</summary>
    void Error(string message);

    /// <summary>
    /// A flush completed: after the last output before it and before any output of a later chunk, once per completed
    /// <see cref="IMediaDecoder.FlushAsync"/>, in the order of the flushes; none for a flush a reset cancelled.
    /// </summary>
    void Flushed()
    {
    }
}

/// <summary>Where an encoder's chunks go; called on the encoder's thread, in order.</summary>
public interface IMediaEncoderOutput
{
    /// <summary>
    /// A chunk; <paramref name="description"/> is the decoder description of the stream (avcC of an H.264 encoder in avc
    /// format), empty if the codec has none. The output's metadata carries it with the first chunk and after it changes.
    /// </summary>
    void Chunk(EncodedMediaChunk chunk, ReadOnlyMemory<byte> description);

    void Error(string message);

    /// <summary>A flush completed, as <see cref="IMediaDecoderOutput.Flushed"/>: in the order of the chunks.</summary>
    void Flushed()
    {
    }
}
