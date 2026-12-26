using System.Buffers.Binary;
using ManagedWebEngine.Media;

namespace ManagedWebEngine.Ipc;

/// <summary>The kinds of the media process's messages (see <see cref="MediaWire"/>).</summary>
internal enum MediaMessageKind : byte
{
    // Renderer to media process. The id is a request's id where an answer (Reply) follows, else the player's or track's id.
    CanPlayType = 1,
    CanPlaySegments = 2,
    CreatePlayer = 3,
    CreateSegmentPlayer = 4,
    Load = 5,
    Play = 6,
    Pause = 7,
    Seek = 8,
    SetRate = 9,
    SetVolume = 10,
    SetMuted = 11,
    DisposePlayer = 12,
    AddTrack = 13,
    RemoveTrack = 14,
    SetDuration = 15,
    EndOfStream = 16,
    Append = 17,
    Remove = 18,
    Cancel = 19,
    ResetParser = 20,
    SetTimestampOffset = 21,

    // The answer to a Read: the resource's length (if known), then the bytes or an error message.
    ReadReply = 22,

    // A new shared memory segment for a player's frames (Linux: its descriptor follows over the socket; Windows: the payload
    // is the segment file's path), and the renderer copied the frame in it out.
    Segment = 23,
    FrameDone = 24,

    // WebCodecs (#1512): a codec's id is given by the renderer, like a player's; CodecSupported and FlushCodec are requests
    // answered with Reply. A decoder's video frames come through its shared memory segment (NeedSegment, Segment, FrameDone
    // by the codec's id), everything else inline.
    CodecSupported = 25,
    CreateCodec = 26,
    Decode = 27,
    EncodeFrame = 28,
    EncodeAudio = 29,
    FlushCodec = 30,
    ResetCodec = 31,
    DisposeCodec = 32,

    // Media process to renderer.
    Reply = 40,
    Event = 41,
    Read = 42,
    NeedSegment = 43,
    Frame = 44,
    Surface = 45,

    // The player's properties after a call that raises no event of its own (play, pause, seek, rate).
    State = 46,

    // A codec's outputs (#1512), each with the generation (the count of resets) it belongs to.
    CodecFrame = 47,
    CodecAudio = 48,
    CodecChunk = 49,
    CodecError = 50,

    // A flush of the codec completed, in the order of its outputs (IMediaDecoderOutput.Flushed).
    CodecFlushed = 51,
}

/// <summary>
/// The wire format between a renderer and the media process (#1486): binary messages on the stream, a 4-byte little-endian
/// length, then the kind (1 byte), an id (4 bytes) and the payload. The bytes of a resource travel inline (the media process
/// asks the renderer with Read, the renderer's byte source answers), the decoded frames through a shared memory segment per
/// player that the renderer creates (a memfd passed over the socket on Linux, a file in its session folder on Windows).
/// </summary>
internal static class MediaWire
{
    /// <summary>The most bytes one Read asks for.</summary>
    public const int MaxRead = 1024 * 1024;

    public static byte[] Message(MediaMessageKind kind, int id, Action<BinaryWriter>? payload = null)
    {
        using var buffer = new MemoryStream();
        using (var writer = new BinaryWriter(buffer, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(0);
            writer.Write((byte)kind);
            writer.Write(id);
            payload?.Invoke(writer);
        }

        var bytes = buffer.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(bytes, bytes.Length - 4);
        return bytes;
    }

    /// <summary>The next message (its kind, id and payload), or null at the end of the stream.</summary>
    public static async ValueTask<(MediaMessageKind Kind, int Id, BinaryReader Payload)?> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        var message = await MessageFraming.ReadAsync(stream, cancellationToken).ConfigureAwait(false);
        if (message is null)
        {
            return null;
        }

        if (message.Length < 5)
        {
            throw new InvalidDataException("A media message without kind and id.");
        }

        var reader = new BinaryReader(new MemoryStream(message, 5, message.Length - 5, writable: false), System.Text.Encoding.UTF8);
        return ((MediaMessageKind)message[0], BinaryPrimitives.ReadInt32LittleEndian(message.AsSpan(1)), reader);
    }

    /// <summary>What a player's properties say now: sent with every event and frame, so the renderer's proxy can answer them.</summary>
    public static void WriteSnapshot(this BinaryWriter writer, IMediaPlayer player)
    {
        writer.Write((byte)player.State);
        writer.Write(player.Duration);
        writer.Write(player.CurrentTime);
        writer.Write(player.VideoSize.Width);
        writer.Write(player.VideoSize.Height);
        writer.WriteRanges(player.Buffered);
    }

    public static MediaSnapshot ReadSnapshot(this BinaryReader reader) =>
        new((MediaPlayerState)reader.ReadByte(), reader.ReadDouble(), reader.ReadDouble(), new MediaSize(reader.ReadInt32(), reader.ReadInt32()),
            reader.ReadRanges());

    public static void WriteRanges(this BinaryWriter writer, IReadOnlyList<MediaTimeRange> ranges)
    {
        writer.Write(ranges.Count);
        foreach (var range in ranges)
        {
            writer.Write(range.Start);
            writer.Write(range.End);
        }
    }

    public static MediaTimeRange[] ReadRanges(this BinaryReader reader)
    {
        var ranges = new MediaTimeRange[reader.ReadInt32()];
        for (var i = 0; i < ranges.Length; i++)
        {
            ranges[i] = new MediaTimeRange(reader.ReadDouble(), reader.ReadDouble());
        }

        return ranges;
    }
}

/// <summary>The codec parts of the wire (#1512).</summary>
internal static class CodecWire
{
    public static void WriteConfig(this BinaryWriter writer, MediaCodecConfig config)
    {
        writer.Write((byte)config.Kind);
        writer.Write(config.Codec);
        writer.Write(config.Width);
        writer.Write(config.Height);
        writer.Write(config.SampleRate);
        writer.Write(config.Channels);
        writer.Write(config.Bitrate);
        writer.Write(config.Framerate);
        writer.WriteBytes(config.Description.Span);
        writer.Write(config.AnnexB);
    }

    public static MediaCodecConfig ReadConfig(this BinaryReader reader) =>
        new((MediaCodecKind)reader.ReadByte(), reader.ReadString())
        {
            Width = reader.ReadInt32(),
            Height = reader.ReadInt32(),
            SampleRate = reader.ReadInt32(),
            Channels = reader.ReadInt32(),
            Bitrate = reader.ReadInt64(),
            Framerate = reader.ReadDouble(),
            Description = reader.ReadBytes(reader.ReadInt32()),
            AnnexB = reader.ReadBoolean(),
        };

    public static void WriteChunk(this BinaryWriter writer, EncodedMediaChunk chunk)
    {
        writer.Write(chunk.Key);
        writer.Write(chunk.Timestamp);
        writer.WriteDuration(chunk.Duration);
        writer.WriteBytes(chunk.Data.Span);
    }

    public static EncodedMediaChunk ReadChunk(this BinaryReader reader) =>
        new(reader.ReadBoolean(), reader.ReadInt64(), reader.ReadDuration(), reader.ReadBytes(reader.ReadInt32()));

    public static void WriteAudio(this BinaryWriter writer, CodecAudioData data)
    {
        writer.Write(data.SampleRate);
        writer.Write(data.Channels);
        writer.Write(data.Frames);
        writer.Write(data.Timestamp);
        writer.WriteBytes(System.Runtime.InteropServices.MemoryMarshal.AsBytes(data.Samples.Span));
    }

    public static CodecAudioData ReadAudio(this BinaryReader reader)
    {
        var (sampleRate, channels, frames, timestamp) = (reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt64());
        var bytes = reader.ReadBytes(reader.ReadInt32());
        var samples = new float[bytes.Length / sizeof(float)];
        bytes.AsSpan(0, samples.Length * sizeof(float)).CopyTo(System.Runtime.InteropServices.MemoryMarshal.AsBytes(samples.AsSpan()));
        return new CodecAudioData(sampleRate, channels, frames, samples, timestamp);
    }

    public static void WriteDuration(this BinaryWriter writer, long? duration)
    {
        writer.Write(duration.HasValue);
        writer.Write(duration ?? 0);
    }

    public static long? ReadDuration(this BinaryReader reader)
    {
        var known = reader.ReadBoolean();
        var duration = reader.ReadInt64();
        return known ? duration : null;
    }
}

/// <summary>The outcome of a codec's flush in the media process.</summary>
internal enum CodecFlushStatus : byte { Done, Cancelled, Failed }

/// <summary>A player's properties as the media process last reported them.</summary>
internal sealed record MediaSnapshot(MediaPlayerState State, double Duration, double CurrentTime, MediaSize VideoSize,
    IReadOnlyList<MediaTimeRange> Buffered)
{
    public static readonly MediaSnapshot Opening = new(MediaPlayerState.Opening, double.NaN, 0, default, []);
}

/// <summary>The outcome of an append or a remove in the media process.</summary>
internal enum MediaTrackStatus : byte { Done, InvalidData, Cancelled, Failed }
