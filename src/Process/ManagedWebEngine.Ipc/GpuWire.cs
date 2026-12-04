using ManagedWebEngine.Gpu;

namespace ManagedWebEngine.Ipc;

/// <summary>The kinds of the GPU process's messages (see <see cref="GpuWire"/>).</summary>
internal enum GpuMessageKind : byte
{
    // Renderer to GPU process: a batch of commands; with a result the last command's result comes back in the reply.
    Run = 1,

    // Renderer to GPU process: a new shared memory segment for uploads and read-backs (Linux: its descriptor follows over
    // the socket; Windows: the payload is the segment file's path).
    Segment = 2,

    // GPU process to renderer: the answer to every Run (events first, then the status and the result).
    Reply = 10,
}

/// <summary>The kinds of events the GPU process sends with each reply.</summary>
internal enum GpuEventKind : byte
{
    UncapturedError = 1,
    DeviceLost = 2,
    WebGlWarning = 3,
}

/// <summary>The commands of a batch: WebGPU's and WebGL's calls by their objects' handles.</summary>
internal enum GpuOp : ushort
{
    Release = 1,

    // WebGPU.
    PreferredCanvasFormat = 10,
    RequestAdapter,
    CreateCanvasContext,
    RequestDevice,
    CreateBuffer,
    CreateTexture,
    CreateSampler,
    CreateShaderModule,
    CreateBindGroupLayout,
    CreatePipelineLayout,
    CreateBindGroup,
    CreateRenderPipeline,
    CreateComputePipeline,
    CreateCommandEncoder,
    PushErrorScope,
    PopErrorScope,
    DeviceDestroy,
    Submit,
    WriteBuffer,
    WriteTexture,
    WaitIdle,
    BufferMap,
    BufferReadMapped,
    BufferWriteMapped,
    BufferUnmap,
    BufferDestroy,
    CreateView,
    TextureDestroy,
    GetBindGroupLayout,
    BeginRenderPass,
    BeginComputePass,
    CopyBufferToBuffer,
    CopyBufferToTexture,
    CopyTextureToBuffer,
    CopyTextureToTexture,
    Finish,
    RenderSetPipeline,
    RenderSetBindGroup,
    RenderSetVertexBuffer,
    RenderSetIndexBuffer,
    RenderSetViewport,
    RenderSetScissorRect,
    RenderSetBlendConstant,
    RenderDraw,
    RenderDrawIndexed,
    RenderEnd,
    ComputeSetPipeline,
    ComputeSetBindGroup,
    ComputeDispatch,
    ComputeEnd,
    CanvasResize,
    CanvasConfigure,
    CanvasUnconfigure,
    CanvasGetCurrentTexture,
    CanvasPresent,

    // WebGL: a context, then the calls of IWebGlContext.
    WebGlCreateContext = 200,
    WebGlResize,
    WebGlSnapshot,
    WebGlPresent,
    WebGlEnableExtension,
    WebGlLoseContext,
    WebGlRestoreContext,
    WebGlGetError,
    WebGlGetParameter,
    WebGlState,
    WebGlIsEnabled,
    WebGlFinish,
    WebGlClear,
    WebGlDrawArrays,
    WebGlDrawElements,
    WebGlDrawArraysInstanced,
    WebGlDrawElementsInstanced,
    WebGlVertexAttribDivisor,
    WebGlReadPixels,
    WebGlCreateObject,
    WebGlDelete,
    WebGlIsObject,
    WebGlBindBuffer,
    WebGlBufferDataSize,
    WebGlBufferData,
    WebGlBufferSubData,
    WebGlGetBufferParameter,
    WebGlBindFramebuffer,
    WebGlCheckFramebufferStatus,
    WebGlFramebufferRenderbuffer,
    WebGlFramebufferTexture2D,
    WebGlGetFramebufferAttachmentParameter,
    WebGlBindRenderbuffer,
    WebGlRenderbufferStorage,
    WebGlGetRenderbufferParameter,
    WebGlBindTexture,
    WebGlTexImage2D,
    WebGlTexImage2DSource,
    WebGlTexSubImage2D,
    WebGlTexSubImage2DSource,
    WebGlCompressedTexImage2D,
    WebGlCompressedTexSubImage2D,
    WebGlCopyTexImage2D,
    WebGlCopyTexSubImage2D,
    WebGlGenerateMipmap,
    WebGlTexParameterf,
    WebGlTexParameteri,
    WebGlGetTexParameter,
    WebGlShaderSource,
    WebGlCompileShader,
    WebGlGetShaderParameter,
    WebGlGetShaderInfoLog,
    WebGlGetShaderSource,
    WebGlGetShaderPrecisionFormat,
    WebGlAttachShader,
    WebGlDetachShader,
    WebGlGetAttachedShaders,
    WebGlBindAttribLocation,
    WebGlLinkProgram,
    WebGlValidateProgram,
    WebGlUseProgram,
    WebGlGetProgramParameter,
    WebGlGetProgramInfoLog,
    WebGlGetActiveAttrib,
    WebGlGetActiveUniform,
    WebGlGetAttribLocation,
    WebGlGetUniformLocation,
    WebGlGetUniform,
    WebGlUniformf,
    WebGlUniformi,
    WebGlUniformMatrix,
    WebGlVertexAttribf,
    WebGlVertexAttribPointer,
    WebGlGetVertexAttrib,
    WebGlGetVertexAttribOffset,
}

/// <summary>The state calls of WebGL without a result: one op (<see cref="GpuOp.WebGlState"/>) with this sub-kind and up to four numbers.</summary>
internal enum WebGlStateCall : byte
{
    ActiveTexture, BlendColor, BlendEquation, BlendEquationSeparate, BlendFunc, BlendFuncSeparate, ClearColor, ClearDepth, ClearStencil,
    ColorMask, CullFace, DepthFunc, DepthMask, DepthRange, Disable, Enable, FrontFace, Hint, LineWidth, PixelStorei, PolygonOffset,
    SampleCoverage, Scissor, StencilFunc, StencilFuncSeparate, StencilMask, StencilMaskSeparate, StencilOp, StencilOpSeparate, Viewport,
    Flush, DisableVertexAttribArray, EnableVertexAttribArray,
}

/// <summary>
/// The wire format between a renderer and the GPU process (#1222): binary messages on the stream as the network process's
/// (a 4-byte little-endian length, then the kind and the payload). A Run carries a batch of commands, each a <see cref="GpuOp"/>,
/// the length of its arguments (so a command that failed halfway is skipped whole) and its arguments, objects by the handles the renderer gave them; bytes of uploads and read-backs of at least
/// <see cref="SharedThreshold"/> bytes travel through the connection's shared memory segment, smaller ones inline.
/// </summary>
internal static class GpuWire
{
    /// <summary>Data from this size on goes through shared memory (when the connection has a segment large enough).</summary>
    public const int SharedThreshold = 4096;

    public static void WriteNullable(this BinaryWriter writer, string? value) => NetworkWire.WriteNullableString(writer, value);

    public static string? ReadNullable(this BinaryReader reader) => NetworkWire.ReadNullableString(reader);

    public static void WriteExtent(this BinaryWriter w, GpuExtent3D e)
    {
        w.Write(e.Width);
        w.Write(e.Height);
        w.Write(e.DepthOrArrayLayers);
    }

    public static GpuExtent3D ReadExtent(this BinaryReader r) => new(r.ReadUInt32(), r.ReadUInt32(), r.ReadUInt32());

    public static void WriteColor(this BinaryWriter w, GpuColor c)
    {
        w.Write(c.R);
        w.Write(c.G);
        w.Write(c.B);
        w.Write(c.A);
    }

    public static GpuColor ReadColor(this BinaryReader r) => new(r.ReadDouble(), r.ReadDouble(), r.ReadDouble(), r.ReadDouble());

    public static void WriteLayout(this BinaryWriter w, GpuTextureDataLayout l)
    {
        w.Write(l.Offset);
        w.Write(l.BytesPerRow);
        w.Write(l.RowsPerImage);
    }

    public static GpuTextureDataLayout ReadLayout(this BinaryReader r) => new(r.ReadUInt64(), r.ReadUInt32(), r.ReadUInt32());

    public static void WriteNullableULong(this BinaryWriter w, ulong? value)
    {
        w.Write(value is not null);
        if (value is { } v)
        {
            w.Write(v);
        }
    }

    public static ulong? ReadNullableULong(this BinaryReader r) => r.ReadBoolean() ? r.ReadUInt64() : null;

    public static void WriteNullableUInt(this BinaryWriter w, uint? value)
    {
        w.Write(value is not null);
        if (value is { } v)
        {
            w.Write(v);
        }
    }

    public static uint? ReadNullableUInt(this BinaryReader r) => r.ReadBoolean() ? r.ReadUInt32() : null;

    public static void WriteLimits(this BinaryWriter w, IReadOnlyDictionary<string, double> limits)
    {
        w.Write(limits.Count);
        foreach (var (name, value) in limits)
        {
            w.Write(name);
            w.Write(value);
        }
    }

    public static Dictionary<string, double> ReadLimits(this BinaryReader r)
    {
        var limits = new Dictionary<string, double>(StringComparer.Ordinal);
        for (var count = r.ReadInt32(); count > 0; count--)
        {
            limits[r.ReadString()] = r.ReadDouble();
        }

        return limits;
    }

    public static void WriteBitmap(this BinaryWriter w, Images.Bitmap? bitmap, GpuSharedMemory? shared)
    {
        w.Write(bitmap is not null);
        if (bitmap is not null)
        {
            w.Write(bitmap.Width);
            w.Write(bitmap.Height);
            w.Write(bitmap.Stride);
            w.WriteData(bitmap.Pixels.Span[..(bitmap.Stride * bitmap.Height)], shared);
        }
    }

    public static Images.Bitmap? ReadBitmap(this BinaryReader r, GpuSharedMemory? shared)
    {
        if (!r.ReadBoolean())
        {
            return null;
        }

        var width = r.ReadInt32();
        var height = r.ReadInt32();
        var stride = r.ReadInt32();
        return new Images.Bitmap(width, height, stride, r.ReadData(shared).ToArray());
    }

    /// <summary>Bytes inline, or through <paramref name="shared"/> when they are large and fit in its free space.</summary>
    public static void WriteData(this BinaryWriter w, ReadOnlySpan<byte> data, GpuSharedMemory? shared)
    {
        if (data.Length >= SharedThreshold && shared?.TryPut(data) is { } offset)
        {
            w.Write((byte)1);
            w.Write(offset);
            w.Write(data.Length);
            return;
        }

        w.Write((byte)0);
        w.Write(data.Length);
        w.Write(data);
    }

    /// <summary>Bytes written by <see cref="WriteData"/>: valid until the batch or reply is done (shared memory is reused then).</summary>
    public static ReadOnlySpan<byte> ReadData(this BinaryReader r, GpuSharedMemory? shared)
    {
        if (r.ReadByte() == 1)
        {
            var offset = r.ReadInt64();
            var length = r.ReadInt32();
            return (shared ?? throw new InvalidDataException("Shared data without a segment.")).Get(offset, length);
        }

        return r.ReadBytes(r.ReadInt32());
    }
}

/// <summary>
/// The shared memory of one GPU connection: a segment both processes map; the renderer fills it from <see cref="Start"/>
/// on with a batch's uploads, the GPU process fills it after them with the reply's read-backs. Only one batch is in flight per
/// connection, so the segment is free again once its reply arrived.
/// </summary>
internal sealed class GpuSharedMemory(MappedSegment segment) : IDisposable
{
    private long _next;

    public MappedSegment Segment { get; } = segment;

    /// <summary>The first free byte: where the GPU process puts the reply's data.</summary>
    public long Next => _next;

    public void Start(long offset = 0) => _next = offset;

    public long? TryPut(ReadOnlySpan<byte> data)
    {
        if (_next + data.Length > Segment.Capacity)
        {
            return null;
        }

        var offset = _next;
        data.CopyTo(Segment.Bytes(Segment.Capacity)[(int)offset..]);
        _next += data.Length;
        return offset;
    }

    public ReadOnlySpan<byte> Get(long offset, int length)
    {
        if (offset < 0 || length < 0 || offset + length > Segment.Capacity)
        {
            throw new InvalidDataException("Shared data outside the segment.");
        }

        return Segment.Bytes(Segment.Capacity).Slice((int)offset, length);
    }

    public void Dispose() => Segment.Dispose();
}
