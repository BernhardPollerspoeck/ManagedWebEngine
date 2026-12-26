using System.Runtime.InteropServices;

namespace ManagedWebEngine.Ipc;

/// <summary>
/// The ring buffer of an audio output in the media process (#1509), in a shared memory segment the renderer creates: a 64-byte
/// header, then <see cref="Frames"/> frames of interleaved 32-bit floats. The renderer writes frames and moves
/// <see cref="Written"/>; the media process takes them for its device and moves <see cref="Taken"/>, and publishes the device's
/// clock (<see cref="Played"/>) and latency. So the sound needs no message per block. Both counters only grow; a frame's
/// place is its count modulo <see cref="Frames"/>. The media process never trusts the renderer's counter beyond the ring.
/// </summary>
internal sealed class AudioRing(MappedSegment segment, int frames, int channels)
{
    public const int HeaderSize = 64;

    /// <summary>The most sound a ring may hold, in seconds: the media process refuses a larger one.</summary>
    public const int MaxRingSeconds = 10;
    private const int WrittenOffset = 0, TakenOffset = 8, PlayedOffset = 16, LatencyOffset = 24;

    public MappedSegment Segment => segment;

    public int Frames => frames;

    public int Channels => channels;

    public static long SizeFor(int frames, int channels) => HeaderSize + (long)frames * channels * sizeof(float);

    public long Written
    {
        get => Volatile.Read(ref Field(WrittenOffset));
        set => Volatile.Write(ref Field(WrittenOffset), value);
    }

    public long Taken
    {
        get => Volatile.Read(ref Field(TakenOffset));
        set => Volatile.Write(ref Field(TakenOffset), value);
    }

    public long Played
    {
        get => Volatile.Read(ref Field(PlayedOffset));
        set => Volatile.Write(ref Field(PlayedOffset), value);
    }

    public double Latency
    {
        get => BitConverter.Int64BitsToDouble(Volatile.Read(ref Field(LatencyOffset)));
        set => Volatile.Write(ref Field(LatencyOffset), BitConverter.DoubleToInt64Bits(value));
    }

    /// <summary>The samples of up to <paramref name="count"/> frames from frame number <paramref name="position"/> on, up to the ring's end.</summary>
    public Span<float> Samples(long position, int count)
    {
        var start = (int)(position % frames);
        var length = Math.Min(count, frames - start);
        return MemoryMarshal.Cast<byte, float>(segment.Bytes(SizeFor(frames, channels))[HeaderSize..]).Slice(start * channels, length * channels);
    }

    private ref long Field(int offset) => ref MemoryMarshal.Cast<byte, long>(segment.Bytes(HeaderSize))[offset / sizeof(long)];
}
