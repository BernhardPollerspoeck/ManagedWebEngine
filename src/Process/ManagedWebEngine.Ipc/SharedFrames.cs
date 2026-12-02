using System.IO.MemoryMappedFiles;
using ManagedWebEngine.Host;

namespace ManagedWebEngine.Ipc;

/// <summary>
/// Frames in shared memory: a ring of slots, each a memory-mapped file in the connection's session directory (on Linux in
/// /dev/shm when it exists). The renderer copies a frame's pixels into a free slot and sends FrameReady with a
/// <see cref="FrameBufferHandle"/> whose BufferIndex names the slot and the slot's segment; the slot is free again with the
/// host's FrameAck for that frame. A slot whose segment is too small for a frame gets a new, larger segment (the next
/// generation, a new file); the host maps a segment once and keeps it until the slot moves on to the next generation.
/// </summary>
internal static class SharedFrames
{
    /// <summary>Segments grow in steps of 1 MiB.</summary>
    private const long Granularity = 1024 * 1024;

    public static int EncodeIndex(int slot, int generation) => (slot << 16) | (generation & 0xFFFF);

    public static (int Slot, int Generation) DecodeIndex(int bufferIndex) => (bufferIndex >>> 16, bufferIndex & 0xFFFF);

    public static string SegmentPath(string directory, int slot, int generation) =>
        Path.Combine(directory, $"frames-{slot}-{generation}");

    public static long CapacityFor(long byteLength) => Math.Max(Granularity, (byteLength + Granularity - 1) / Granularity * Granularity);
}

/// <summary>One mapped segment with a pointer to its first byte.</summary>
internal sealed unsafe class MappedSegment : IDisposable
{
    private readonly MemoryMappedFile _file;
    private readonly MemoryMappedViewAccessor _view;
    private byte* _pointer;

    private MappedSegment(MemoryMappedFile file, MemoryMappedViewAccessor view, long capacity)
    {
        _file = file;
        _view = view;
        Capacity = capacity;
        view.SafeMemoryMappedViewHandle.AcquirePointer(ref _pointer);
        _pointer += view.PointerOffset;
    }

    public long Capacity { get; }

    /// <summary>A new segment file of <paramref name="capacity"/> bytes, deleted when the last process closes it.</summary>
    public static MappedSegment Create(string path, long capacity)
    {
        var stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete, 4096,
            FileOptions.DeleteOnClose);
        try
        {
            stream.SetLength(capacity);
            var file = MemoryMappedFile.CreateFromFile(stream, null, capacity, MemoryMappedFileAccess.ReadWrite, HandleInheritability.None,
                leaveOpen: false);
            return new MappedSegment(file, file.CreateViewAccessor(0, capacity, MemoryMappedFileAccess.ReadWrite), capacity);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>Maps an existing segment for reading (the host's side).</summary>
    public static MappedSegment Open(string path)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        try
        {
            var capacity = stream.Length;
            var file = MemoryMappedFile.CreateFromFile(stream, null, 0, MemoryMappedFileAccess.Read, HandleInheritability.None,
                leaveOpen: false);
            return new MappedSegment(file, file.CreateViewAccessor(0, capacity, MemoryMappedFileAccess.Read), capacity);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    public Span<byte> Bytes(long length)
    {
        if (length < 0 || length > Capacity || length > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(length), length, $"The segment holds {Capacity} bytes.");
        }

        return new Span<byte>(_pointer, (int)length);
    }

    public void Dispose()
    {
        if (_pointer != null)
        {
            _pointer = null;
            _view.SafeMemoryMappedViewHandle.ReleasePointer();
        }

        _view.Dispose();
        _file.Dispose();
    }
}

/// <summary>The renderer's side: copies frames into free slots and frees a slot with the host's FrameAck.</summary>
internal sealed class SharedFrameWriter(string directory) : IDisposable
{
    private readonly Lock _lock = new();
    private readonly List<Slot> _slots = [];

    public FrameBufferHandle Write(PageId page, long frameId, ReadOnlySpan<byte> pixels, int stride)
    {
        lock (_lock)
        {
            var index = _slots.FindIndex(s => s.Frame is null);
            if (index < 0)
            {
                index = _slots.Count;
                _slots.Add(new Slot());
            }

            var slot = _slots[index];
            if (slot.Segment is null || slot.Segment.Capacity < pixels.Length)
            {
                slot.Segment?.Dispose();
                slot.Generation = (slot.Generation + 1) & 0xFFFF;
                slot.Segment = MappedSegment.Create(SharedFrames.SegmentPath(directory, index, slot.Generation),
                    SharedFrames.CapacityFor(pixels.Length));
            }

            pixels.CopyTo(slot.Segment.Bytes(pixels.Length));
            slot.Frame = (page, frameId);
            return new FrameBufferHandle(SharedFrames.EncodeIndex(index, slot.Generation), stride, pixels.Length);
        }
    }

    public void Release(PageId page, long frameId)
    {
        lock (_lock)
        {
            foreach (var slot in _slots.Where(s => s.Frame == (page, frameId)))
            {
                slot.Frame = null;
            }
        }
    }

    public void ReleasePage(PageId page)
    {
        lock (_lock)
        {
            foreach (var slot in _slots.Where(s => s.Frame?.Page == page))
            {
                slot.Frame = null;
            }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            foreach (var slot in _slots)
            {
                slot.Segment?.Dispose();
            }

            _slots.Clear();
        }
    }

    private sealed class Slot
    {
        public MappedSegment? Segment { get; set; }

        public int Generation { get; set; }

        public (PageId Page, long FrameId)? Frame { get; set; }
    }
}

/// <summary>The host's side: maps each slot's current segment once and returns spans into it.</summary>
internal sealed class SharedFrameReader(string directory) : IFrameBuffers, IDisposable
{
    private readonly Lock _lock = new();
    private readonly Dictionary<int, (int Generation, MappedSegment Segment)> _segments = [];
    private bool _disposed;

    public ReadOnlySpan<byte> GetPixels(FrameBufferHandle handle)
    {
        var (slot, generation) = SharedFrames.DecodeIndex(handle.BufferIndex);
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_segments.TryGetValue(slot, out var mapped) || mapped.Generation != generation)
            {
                if (mapped.Segment is not null)
                {
                    mapped.Segment.Dispose();
                }

                mapped = (generation, MappedSegment.Open(SharedFrames.SegmentPath(directory, slot, generation)));
                _segments[slot] = mapped;
            }

            return mapped.Segment.Bytes(handle.ByteLength);
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            foreach (var (_, segment) in _segments.Values)
            {
                segment.Dispose();
            }

            _segments.Clear();
        }
    }
}
