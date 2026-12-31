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

    // The capture backend (#1505): the devices (answered with Reply), and a camera or microphone opened under the stream id in
    // the payload (answered with Reply: opened, or the reason). A capture stream stops with DisposePlayer; a camera's frames
    // come as a player's (NeedSegment, Segment, Frame, FrameDone).
    ListDevices = 25,
    OpenVideo = 26,
    OpenAudio = 27,

    // The audio outputs of #1509: open (a request; the ring's shared memory follows as for Segment), stop and dispose (by the
    // output's id).
    OpenAudioOutput = 28,
    StopAudio = 29,
    DisposeAudio = 30,

    // getUserMedia out of process (#1506): the host's first message on a renderer's connection, the renderer's capture token
    // (the host writes it before it hands the connection over; any later Identify is refused).
    Identify = 31,
    // A screen opened under the stream id in the payload (#1514), answered and stopped as a camera, its frames as a camera's.
    // The payload is the stream id, then the source's kind and its fields; a PipeWire stream's descriptor follows the message on the socket (Linux).
    OpenScreen = 32,
    // decodeAudioData's files (#1510): the wanted rate and the file, answered with Reply: decoded (rate, channels, the
    // interleaved float samples) or not.
    DecodeAudio = 33,
    // A player's sound to the renderer instead of the device (#1511, a MediaElementAudioSourceNode): on or off (a bool); its
    // blocks of PCM come as Samples with the player's id.
    SetAudioSink = 34,
    // A screen the person chose (#1515), from the host: the only message on a connection of the host's own, answered with
    // Reply once taken. The renderer's capture token, then the kind: X11 with the screen's id (the renderer of that token
    // opens it once), or PipeWire with the node, its descriptor after the message on the socket (Linux; the renderer opens it
    // once with OpenScreen of kind PipeWireGranted, without a descriptor of its own).
    GrantScreen = 35,
    // The system's sound of a screen share (#1516) under the stream id in the payload, then the source's kind (1: what the
    // system plays, 2: the test tone and its frequency), the rate and the channels; answered and stopped as a microphone,
    // its PCM as a microphone's. What the system plays opens only once per grant of the host (GrantScreen of kind SystemAudio).
    OpenSystemAudio = 36,
    // WebCodecs (#1512; from 60 on, as 31 and 32 are taken): a codec's id is given by the renderer, like a player's;
    // CodecSupported and FlushCodec are requests answered with Reply. A decoder's video frames come through its shared memory
    // segment (NeedSegment, Segment, FrameDone by the codec's id), everything else inline.
    CodecSupported = 60,
    CreateCodec = 61,
    Decode = 62,
    EncodeFrame = 63,
    EncodeAudio = 64,
    FlushCodec = 65,
    ResetCodec = 66,
    DisposeCodec = 67,

    // Media process to renderer.
    Reply = 40,
    Event = 41,
    Read = 42,
    NeedSegment = 43,
    Frame = 44,
    Surface = 45,

    // The player's properties after a call that raises no event of its own (play, pause, seek, rate).
    State = 46,

    // The capture backend (#1505): the devices changed (id 0), a microphone's (or a player's, #1511) block of PCM, and a stream
    // that ended by itself.
    DevicesChanged = 47,
    Samples = 48,
    CaptureEnded = 49,

    // An event of an audio output (#1509): its kind and message.
    AudioEvent = 50,

    // A codec's outputs (#1512), each with the generation (the count of resets) it belongs to.
    CodecFrame = 51,
    CodecAudio = 52,
    CodecChunk = 53,
    CodecError = 54,

    // A flush of the codec completed, in the order of its outputs (IMediaDecoderOutput.Flushed).
    CodecFlushed = 55,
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

    /// <summary>The capture backend's devices and why it has none (#1505).</summary>
    public static void WriteDevices(this BinaryWriter writer, string? unavailableReason, IReadOnlyList<CaptureDevice> devices)
    {
        writer.WriteNullableString(unavailableReason);
        writer.Write(devices.Count);
        foreach (var device in devices)
        {
            writer.Write((byte)device.Kind);
            writer.Write(device.Id);
            writer.Write(device.Name);
            writer.Write(device.GroupId);
            writer.Write(device.Formats.Count);
            foreach (var format in device.Formats)
            {
                writer.Write(format.Width);
                writer.Write(format.Height);
                writer.Write(format.FrameRate);
                writer.Write(format.SampleRate);
                writer.Write(format.Channels);
            }
        }
    }

    public static (string? UnavailableReason, CaptureDevice[] Devices) ReadDevices(this BinaryReader reader)
    {
        var reason = reader.ReadNullableString();
        var devices = new CaptureDevice[reader.ReadInt32()];
        for (var i = 0; i < devices.Length; i++)
        {
            var (kind, id, name, group) = ((CaptureDeviceKind)reader.ReadByte(), reader.ReadString(), reader.ReadString(), reader.ReadString());
            var formats = new CaptureFormat[reader.ReadInt32()];
            for (var j = 0; j < formats.Length; j++)
            {
                formats[j] = new CaptureFormat(reader.ReadInt32(), reader.ReadInt32(), reader.ReadDouble(), reader.ReadInt32(), reader.ReadInt32());
            }

            devices[i] = new CaptureDevice(kind, id, name, group, formats);
        }

        return (reason, devices);
    }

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

/// <summary>
/// The kinds of screen sources on the wire (#1514), of OpenScreen and of the host's GrantScreen; SystemAudio (#1516) is no
/// screen source but the kind of a GrantScreen that allows the system's sound (OpenSystemAudio) once.
/// </summary>
internal enum ScreenSourceKind : byte { PipeWire = 1, X11 = 2, Test = 3, PipeWireGranted = 4, SystemAudio = 5 }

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
