using System.IO.MemoryMappedFiles;
using System.Net.Sockets;
using Microsoft.Win32.SafeHandles;
using ManagedWebEngine.Host;
using ManagedWebEngine.Sandbox.Linux;

namespace ManagedWebEngine.Ipc;

/// <summary>
/// Frames in shared memory: a ring of slots, each a memory-mapped file in the connection's session directory (on Linux in
/// /dev/shm when it exists). The renderer copies a frame's pixels into a free slot and sends FrameReady with a
/// <see cref="FrameBufferHandle"/> whose BufferIndex names the slot and the slot's segment; the slot is free again with the
/// host's FrameAck for that frame. A slot whose segment is too small for a frame gets a new, larger segment (the next
/// generation, a new file); the host maps a segment once and keeps it until the slot moves on to the next generation.
/// A sandboxed renderer (Linux) creates no files: each segment is an anonymous shared memory file (memfd) whose descriptor it
/// passes to the host over its frames channel (SCM_RIGHTS, with the segment's buffer index), before the frame that uses it.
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

    /// <summary>Maps a shared memory descriptor (memfd) the segment owns from now on; read-only for the host's side.</summary>
    public static MappedSegment FromDescriptor(int descriptor, bool writable)
    {
        var handle = new SafeFileHandle(descriptor, ownsHandle: true);
        try
        {
            var capacity = RandomAccess.GetLength(handle);
            var access = writable ? MemoryMappedFileAccess.ReadWrite : MemoryMappedFileAccess.Read;
            var file = MemoryMappedFile.CreateFromFile(handle, null, capacity, access, HandleInheritability.None, leaveOpen: false);
            return new MappedSegment(file, file.CreateViewAccessor(0, capacity, access), capacity);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    /// <summary>Maps an existing segment for reading (the host's side), or for writing too (the GPU process's side, #1222).</summary>
    public static MappedSegment Open(string path, bool writable = false)
    {
        var stream = new FileStream(path, FileMode.Open, writable ? FileAccess.ReadWrite : FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        try
        {
            var capacity = stream.Length;
            var access = writable ? MemoryMappedFileAccess.ReadWrite : MemoryMappedFileAccess.Read;
            var file = MemoryMappedFile.CreateFromFile(stream, null, 0, access, HandleInheritability.None, leaveOpen: false);
            return new MappedSegment(file, file.CreateViewAccessor(0, capacity, access), capacity);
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
/// <remarks>With <paramref name="descriptors"/> (a sandboxed renderer) the segments are memfds passed to the host over it.</remarks>
internal sealed class SharedFrameWriter(string directory, Socket? descriptors = null) : IDisposable
{
    private readonly Lock _lock = new();
    private readonly List<Slot> _slots = [];

    /// <summary>
    /// Copies a frame into a free slot. <paramref name="pictureInPicture"/>: a frame of the page's Picture-in-Picture stream
    /// (#1508), numbered on its own, so it is released by its own acknowledgement.
    /// </summary>
    public FrameBufferHandle Write(PageId page, long frameId, ReadOnlySpan<byte> pixels, int stride, bool pictureInPicture = false)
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
                if (descriptors is null)
                {
                    slot.Segment = MappedSegment.Create(SharedFrames.SegmentPath(directory, index, slot.Generation),
                        SharedFrames.CapacityFor(pixels.Length));
                }
                else
                {
                    var descriptor = DescriptorPassing.CreateSharedMemory(SharedFrames.CapacityFor(pixels.Length));
                    slot.Segment = MappedSegment.FromDescriptor(descriptor, writable: true);
                    // The host has the segment before the frame that names it.
                    DescriptorPassing.Send(descriptors, descriptor, SharedFrames.EncodeIndex(index, slot.Generation));
                }
            }

            pixels.CopyTo(slot.Segment.Bytes(pixels.Length));
            slot.Frame = (page, pictureInPicture, frameId);
            return new FrameBufferHandle(SharedFrames.EncodeIndex(index, slot.Generation), stride, pixels.Length);
        }
    }

    public void Release(PageId page, long frameId, bool pictureInPicture = false)
    {
        lock (_lock)
        {
            foreach (var slot in _slots.Where(s => s.Frame == (page, pictureInPicture, frameId)))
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

        public (PageId Page, bool PictureInPicture, long FrameId)? Frame { get; set; }
    }
}

/// <summary>The host's side: maps each slot's current segment once and returns spans into it.</summary>
internal sealed class SharedFrameReader : IFrameBuffers, IDisposable
{
    private static readonly TimeSpan ArrivalTimeout = TimeSpan.FromSeconds(5);
    // A monitor (not a Lock): GetPixels waits on it for a segment still on its way.
    private readonly object _lock = new();
    private readonly string _directory;
    private readonly Dictionary<int, (int Generation, MappedSegment Segment)> _segments = [];
    // A sandboxed renderer's segments as they arrive, by buffer index, until a frame names them.
    private readonly Dictionary<int, MappedSegment> _arrived = [];
    private readonly bool _passed;
    private readonly CancellationTokenSource _stop = new();
    private bool _disposed;

    /// <summary>With <paramref name="descriptors"/> the segments arrive as descriptors (a sandboxed renderer), else as files in <paramref name="directory"/>.</summary>
    public SharedFrameReader(string directory, Socket? descriptors = null)
    {
        _directory = directory;
        if (descriptors is not null)
        {
            _passed = true;
            new Thread(() => ReceiveSegments(descriptors)) { IsBackground = true, Name = "Frame segments" }.Start();
        }
    }

    private void ReceiveSegments(Socket descriptors)
    {
        try
        {
            while (true)
            {
                var (descriptor, index) = DescriptorPassing.Receive(descriptors, _stop.Token);
                if (descriptor < 0)
                {
                    continue;
                }

                if (!DescriptorPassing.IsSealed(descriptor))
                {
                    // A segment whose size the renderer could still change is never mapped: its frame fails, the host lives on.
                    DescriptorPassing.Close(descriptor);
                    continue;
                }

                var segment = MappedSegment.FromDescriptor(descriptor, writable: false);
                lock (_lock)
                {
                    if (_disposed)
                    {
                        segment.Dispose();
                        return;
                    }

                    if (_arrived.Remove(index, out var replaced))
                    {
                        replaced.Dispose();
                    }

                    _arrived[index] = segment;
                    Monitor.PulseAll(_lock);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or OperationCanceledException or ObjectDisposedException)
        {
            // The renderer is gone or the connection ends.
        }
    }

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

                mapped = (generation, _passed ? TakeArrived(handle.BufferIndex) : MappedSegment.Open(SharedFrames.SegmentPath(_directory, slot, generation)));
                _segments[slot] = mapped;
            }

            return mapped.Segment.Bytes(handle.ByteLength);
        }
    }

    // Called under _lock: the segment the renderer sent before this frame (it is on its way at most).
    private MappedSegment TakeArrived(int bufferIndex)
    {
        var deadline = DateTime.UtcNow + ArrivalTimeout;
        MappedSegment? segment;
        while (!_arrived.Remove(bufferIndex, out segment))
        {
            var left = deadline - DateTime.UtcNow;
            if (left <= TimeSpan.Zero)
            {
                throw new ArgumentException($"The renderer did not pass the shared memory of frame buffer {bufferIndex}.");
            }

            Monitor.Wait(_lock, left);
        }

        return segment;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _stop.Cancel();
            foreach (var (_, segment) in _segments.Values)
            {
                segment.Dispose();
            }

            foreach (var segment in _arrived.Values)
            {
                segment.Dispose();
            }

            _segments.Clear();
            _arrived.Clear();
        }
    }
}
