using System.Runtime.InteropServices;
using Silk.NET.WebGPU;
using Buffer = Silk.NET.WebGPU.Buffer;

namespace ManagedWebEngine.Gpu.WebGpu;

internal sealed unsafe class WgpuBuffer : IGpuBuffer
{
    /// <summary>The native handle of a live object of this backend; a released one is refused instead of passing null on.</summary>
    public static Buffer* Of(IGpuBuffer value)
    {
        var own = value as WgpuBuffer ?? throw new ArgumentException("The object belongs to another GPU backend.");
        return own.Handle is not null ? own.Handle : throw new InvalidOperationException("The object was released.");
    }

    private readonly WgpuDevice _device;
    private bool _mapped;

    public WgpuBuffer(WgpuDevice device, Buffer* buffer, GpuBufferDescriptor descriptor)
    {
        _device = device;
        Handle = buffer;
        Size = descriptor.Size;
        Usage = descriptor.Usage;
        _mapped = descriptor.MappedAtCreation;
    }

    public Buffer* Handle { get; private set; }

    public ulong Size { get; }

    public uint Usage { get; }

    public bool Map(uint mode, ulong offset, ulong size)
    {
        var status = BufferMapAsyncStatus.Unknown;
        var done = false;
        using var callback = new PfnBufferMapCallback((result, _) =>
        {
            status = result;
            done = true;
        });
        _device.Api.BufferMapAsync(Of(this), (MapMode)mode, (nuint)offset, (nuint)size, callback, null);
        while (!done)
        {
            _device.Poll();
        }

        _mapped = status == BufferMapAsyncStatus.Success;
        return _mapped;
    }

    public byte[] ReadMapped(ulong offset, ulong size)
    {
        if (!_mapped)
        {
            throw new InvalidOperationException("The buffer is not mapped.");
        }

        var range = _device.Api.BufferGetMappedRange(Of(this), (nuint)offset, (nuint)size);
        if (range is null)
        {
            throw new InvalidOperationException("The range is not mapped.");
        }

        return new ReadOnlySpan<byte>(range, checked((int)size)).ToArray();
    }

    public void WriteMapped(ulong offset, ReadOnlySpan<byte> data)
    {
        if (!_mapped)
        {
            throw new InvalidOperationException("The buffer is not mapped.");
        }

        var range = _device.Api.BufferGetMappedRange(Of(this), (nuint)offset, (nuint)data.Length);
        if (range is null)
        {
            throw new InvalidOperationException("The range is not mapped.");
        }

        data.CopyTo(new Span<byte>(range, data.Length));
    }

    public void Unmap()
    {
        if (_mapped)
        {
            _device.Api.BufferUnmap(Of(this));
            _mapped = false;
        }
    }

    public void Destroy() => _device.Api.BufferDestroy(Of(this));

    ~WgpuBuffer() => Release();

    public void Dispose()
    {
        Release();
        GC.SuppressFinalize(this);
    }

    private void Release()
    {
        if (Handle is not null)
        {
            _device.Api.BufferRelease(Handle);
            Handle = null;
        }
    }
}

internal sealed unsafe class WgpuTexture : IGpuTexture
{
    /// <summary>The native handle of a live object of this backend; a released one is refused instead of passing null on.</summary>
    public static Texture* Of(IGpuTexture value)
    {
        var own = value as WgpuTexture ?? throw new ArgumentException("The object belongs to another GPU backend.");
        return own.Handle is not null ? own.Handle : throw new InvalidOperationException("The object was released.");
    }

    private readonly WebGPU _api;

    public WgpuTexture(WgpuDevice device, Texture* texture, GpuTextureDescriptor descriptor)
    {
        _api = device.Api;
        Handle = texture;
        Size = descriptor.Size;
        Format = descriptor.Format;
        Usage = descriptor.Usage;
        Dimension = descriptor.Dimension;
        MipLevelCount = descriptor.MipLevelCount;
        SampleCount = descriptor.SampleCount;
    }

    public Texture* Handle { get; private set; }

    public GpuExtent3D Size { get; }

    public string Format { get; }

    public uint Usage { get; }

    public string Dimension { get; }

    public uint MipLevelCount { get; }

    public uint SampleCount { get; }

    public IGpuTextureView CreateView(GpuTextureViewDescriptor? descriptor = null)
    {
        TextureView* view;
        if (descriptor is null)
        {
            view = _api.TextureCreateView(Of(this), null);
        }
        else
        {
            using var arena = new Arena();
            var native = new TextureViewDescriptor
            {
                Label = arena.Utf8(descriptor.Label),
                Format = descriptor.Format is null ? TextureFormat.Undefined : Names.Format(descriptor.Format),
                Dimension = Names.ViewDimension(descriptor.Dimension),
                BaseMipLevel = descriptor.BaseMipLevel,
                MipLevelCount = descriptor.MipLevelCount ?? uint.MaxValue,
                BaseArrayLayer = descriptor.BaseArrayLayer,
                ArrayLayerCount = descriptor.ArrayLayerCount ?? uint.MaxValue,
                Aspect = Names.Parse<TextureAspect>(descriptor.Aspect),
            };
            view = _api.TextureCreateView(Of(this), &native);
        }

        var api = _api;
        return new WgpuObject(() => api.TextureViewRelease(view)) { Pointer = (nint)view };
    }

    public void Destroy() => _api.TextureDestroy(Of(this));

    ~WgpuTexture() => Release();

    public void Dispose()
    {
        Release();
        GC.SuppressFinalize(this);
    }

    private void Release()
    {
        if (Handle is not null)
        {
            _api.TextureRelease(Handle);
            Handle = null;
        }
    }
}

internal sealed unsafe class WgpuCommandEncoder(WgpuDevice device, CommandEncoder* encoder) : IGpuCommandEncoder
{
    private CommandEncoder* _encoder = encoder;
    private bool _passOpen;

    // The encoder while it records: after finish() (or with a pass still open) a call is refused, so wgpu never gets a
    // released encoder or one a pass still holds.
    private CommandEncoder* Recording => _encoder is null
        ? throw new InvalidOperationException("The command encoder is finished.")
        : _passOpen ? throw new InvalidOperationException("The command encoder has a pass that has not ended.") : _encoder;

    public IGpuRenderPassEncoder BeginRenderPass(GpuRenderPassDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        using var arena = new Arena();
        var colors = arena.Array<RenderPassColorAttachment>(descriptor.ColorAttachments.Count);
        for (var i = 0; i < descriptor.ColorAttachments.Count; i++)
        {
            if (descriptor.ColorAttachments[i] is not { } attachment)
            {
                continue;
            }

            colors[i] = new RenderPassColorAttachment
            {
                View = (TextureView*)WgpuObject.Of(attachment.View),
                DepthSlice = uint.MaxValue, // WGPU_DEPTH_SLICE_UNDEFINED
                ResolveTarget = attachment.ResolveTarget is null ? null : (TextureView*)WgpuObject.Of(attachment.ResolveTarget),
                LoadOp = Names.Parse<LoadOp>(attachment.LoadOp),
                StoreOp = Names.Parse<StoreOp>(attachment.StoreOp),
                ClearValue = new Color(attachment.ClearValue.R, attachment.ClearValue.G, attachment.ClearValue.B, attachment.ClearValue.A),
            };
        }

        var native = new RenderPassDescriptor
        {
            Label = arena.Utf8(descriptor.Label),
            ColorAttachmentCount = (nuint)descriptor.ColorAttachments.Count,
            ColorAttachments = colors,
        };
        if (descriptor.DepthStencilAttachment is { } depth)
        {
            native.DepthStencilAttachment = arena.One(new RenderPassDepthStencilAttachment
            {
                View = (TextureView*)WgpuObject.Of(depth.View),
                DepthClearValue = depth.DepthClearValue,
                DepthLoadOp = depth.DepthLoadOp is null ? LoadOp.Undefined : Names.Parse<LoadOp>(depth.DepthLoadOp),
                DepthStoreOp = depth.DepthStoreOp is null ? StoreOp.Undefined : Names.Parse<StoreOp>(depth.DepthStoreOp),
                DepthReadOnly = depth.DepthReadOnly,
                StencilLoadOp = LoadOp.Undefined,
                StencilStoreOp = StoreOp.Undefined,
                StencilReadOnly = true,
            });
        }

        var pass = device.Api.CommandEncoderBeginRenderPass(Recording, &native);
        _passOpen = true;
        return new WgpuRenderPass(device.Api, pass, () => _passOpen = false);
    }

    public IGpuComputePassEncoder BeginComputePass(string? label = null)
    {
        using var arena = new Arena();
        var native = new ComputePassDescriptor { Label = arena.Utf8(label) };
        var pass = device.Api.CommandEncoderBeginComputePass(Recording, &native);
        _passOpen = true;
        return new WgpuComputePass(device.Api, pass, () => _passOpen = false);
    }

    public void CopyBufferToBuffer(IGpuBuffer source, ulong sourceOffset, IGpuBuffer destination, ulong destinationOffset, ulong size) =>
        device.Api.CommandEncoderCopyBufferToBuffer(Recording, WgpuBuffer.Of(source), sourceOffset, WgpuBuffer.Of(destination),
            destinationOffset, size);

    public void CopyBufferToTexture(GpuImageCopyBuffer source, GpuImageCopyTexture destination, GpuExtent3D size)
    {
        var from = Copy(source);
        var to = Copy(destination);
        var extent = new Extent3D(size.Width, size.Height, size.DepthOrArrayLayers);
        device.Api.CommandEncoderCopyBufferToTexture(Recording, &from, &to, &extent);
    }

    public void CopyTextureToBuffer(GpuImageCopyTexture source, GpuImageCopyBuffer destination, GpuExtent3D size)
    {
        var from = Copy(source);
        var to = Copy(destination);
        var extent = new Extent3D(size.Width, size.Height, size.DepthOrArrayLayers);
        device.Api.CommandEncoderCopyTextureToBuffer(Recording, &from, &to, &extent);
    }

    public void CopyTextureToTexture(GpuImageCopyTexture source, GpuImageCopyTexture destination, GpuExtent3D size)
    {
        var from = Copy(source);
        var to = Copy(destination);
        var extent = new Extent3D(size.Width, size.Height, size.DepthOrArrayLayers);
        device.Api.CommandEncoderCopyTextureToTexture(Recording, &from, &to, &extent);
    }

    public IGpuCommandBuffer Finish(string? label = null)
    {
        using var arena = new Arena();
        var descriptor = new CommandBufferDescriptor { Label = arena.Utf8(label) };
        var buffer = device.Api.CommandEncoderFinish(Recording, &descriptor);
        Release();
        var api = device.Api;
        return new WgpuObject(() => api.CommandBufferRelease(buffer)) { Pointer = (nint)buffer };
    }

    public static ImageCopyTexture Copy(GpuImageCopyTexture copy) => new()
    {
        Texture = WgpuTexture.Of(copy.Texture),
        MipLevel = copy.MipLevel,
        Origin = new Origin3D(copy.X, copy.Y, copy.Z),
        Aspect = Names.Parse<TextureAspect>(copy.Aspect),
    };

    private static ImageCopyBuffer Copy(GpuImageCopyBuffer copy) => new()
    {
        Buffer = WgpuBuffer.Of(copy.Buffer),
        Layout = DataLayout(copy.Layout),
    };

    // webgpu.h's WGPU_COPY_STRIDE_UNDEFINED for a stride the script left out (0 in the contract).
    public static TextureDataLayout DataLayout(GpuTextureDataLayout layout) => new()
    {
        Offset = layout.Offset,
        BytesPerRow = layout.BytesPerRow == 0 ? uint.MaxValue : layout.BytesPerRow,
        RowsPerImage = layout.RowsPerImage == 0 ? uint.MaxValue : layout.RowsPerImage,
    };

    ~WgpuCommandEncoder() => Release();

    public void Dispose()
    {
        Release();
        GC.SuppressFinalize(this);
    }

    private void Release()
    {
        if (_encoder is not null)
        {
            device.Api.CommandEncoderRelease(_encoder);
            _encoder = null;
        }
    }
}

internal sealed unsafe class WgpuRenderPass(WebGPU api, RenderPassEncoder* pass, Action ended) : IGpuRenderPassEncoder
{
    private RenderPassEncoder* _pass = pass;

    // The pass until end(), which releases it: a later call is refused instead of using the freed encoder.
    private RenderPassEncoder* Open => _pass is not null ? _pass : throw new InvalidOperationException("The render pass has ended.");

    public void SetPipeline(IGpuRenderPipeline pipeline) => api.RenderPassEncoderSetPipeline(Open, WgpuRenderPipeline.Of(pipeline));

    public void SetBindGroup(uint index, IGpuBindGroup? group, IReadOnlyList<uint>? dynamicOffsets = null)
    {
        var offsets = dynamicOffsets?.ToArray() ?? [];
        fixed (uint* pointer = offsets)
        {
            api.RenderPassEncoderSetBindGroup(Open, index, group is null ? null : (BindGroup*)WgpuObject.Of(group), (nuint)offsets.Length, pointer);
        }
    }

    public void SetVertexBuffer(uint slot, IGpuBuffer? buffer, ulong offset = 0, ulong? size = null) =>
        api.RenderPassEncoderSetVertexBuffer(Open, slot, buffer is null ? null : WgpuBuffer.Of(buffer), offset,
            size ?? (buffer is null ? 0 : buffer.Size - offset));

    public void SetIndexBuffer(IGpuBuffer buffer, string format, ulong offset = 0, ulong? size = null) =>
        api.RenderPassEncoderSetIndexBuffer(Open, WgpuBuffer.Of(buffer), Names.Parse<IndexFormat>(format), offset,
            size ?? buffer.Size - offset);

    public void SetViewport(float x, float y, float width, float height, float minDepth, float maxDepth) =>
        api.RenderPassEncoderSetViewport(Open, x, y, width, height, minDepth, maxDepth);

    public void SetScissorRect(uint x, uint y, uint width, uint height) => api.RenderPassEncoderSetScissorRect(Open, x, y, width, height);

    public void SetBlendConstant(GpuColor color)
    {
        var native = new Color(color.R, color.G, color.B, color.A);
        api.RenderPassEncoderSetBlendConstant(Open, &native);
    }

    public void Draw(uint vertexCount, uint instanceCount = 1, uint firstVertex = 0, uint firstInstance = 0) =>
        api.RenderPassEncoderDraw(Open, vertexCount, instanceCount, firstVertex, firstInstance);

    public void DrawIndexed(uint indexCount, uint instanceCount = 1, uint firstIndex = 0, int baseVertex = 0, uint firstInstance = 0) =>
        api.RenderPassEncoderDrawIndexed(Open, indexCount, instanceCount, firstIndex, baseVertex, firstInstance);

    public void End()
    {
        var open = Open;
        api.RenderPassEncoderEnd(open);
        api.RenderPassEncoderRelease(open);
        _pass = null;
        ended();
    }
}

internal sealed unsafe class WgpuComputePass(WebGPU api, ComputePassEncoder* pass, Action ended) : IGpuComputePassEncoder
{
    private ComputePassEncoder* _pass = pass;

    private ComputePassEncoder* Open => _pass is not null ? _pass : throw new InvalidOperationException("The compute pass has ended.");

    public void SetPipeline(IGpuComputePipeline pipeline) => api.ComputePassEncoderSetPipeline(Open, WgpuComputePipeline.Of(pipeline));

    public void SetBindGroup(uint index, IGpuBindGroup? group, IReadOnlyList<uint>? dynamicOffsets = null)
    {
        var offsets = dynamicOffsets?.ToArray() ?? [];
        fixed (uint* pointer = offsets)
        {
            api.ComputePassEncoderSetBindGroup(Open, index, group is null ? null : (BindGroup*)WgpuObject.Of(group), (nuint)offsets.Length, pointer);
        }
    }

    public void DispatchWorkgroups(uint x, uint y = 1, uint z = 1) => api.ComputePassEncoderDispatchWorkgroups(Open, x, y, z);

    public void End()
    {
        var open = Open;
        api.ComputePassEncoderEnd(open);
        api.ComputePassEncoderRelease(open);
        _pass = null;
        ended();
    }
}

/// <summary>
/// The canvas context: an offscreen texture of the canvas's size per frame. <see cref="Present"/> copies it into a buffer,
/// maps it and converts it to BGRA8 premultiplied (rgba8unorm swapped, opaque alpha forced to 255).
/// </summary>
internal sealed unsafe class WgpuCanvasContext(int width, int height) : IGpuCanvasContext
{
    private WgpuDevice? _device;
    private string _format = "bgra8unorm";
    private uint _usage;
    private bool _opaque;
    private IGpuTexture? _current;

    public int Width { get; private set; } = width;

    public int Height { get; private set; } = height;

    public void Resize(int width, int height)
    {
        Width = width;
        Height = height;
        DropCurrent();
    }

    public void Configure(IGpuDevice device, string format, uint usage, string alphaMode)
    {
        if (format is not ("bgra8unorm" or "rgba8unorm"))
        {
            throw new ArgumentException($"The canvas format '{format}' is not supported (bgra8unorm or rgba8unorm).");
        }

        _device = device as WgpuDevice ?? throw new ArgumentException("The device belongs to another GPU backend.");
        _format = format;
        _usage = usage;
        _opaque = alphaMode != "premultiplied";
        DropCurrent();
    }

    public void Unconfigure()
    {
        _device = null;
        DropCurrent();
    }

    public IGpuTexture GetCurrentTexture()
    {
        if (_device is null)
        {
            throw new InvalidOperationException("The context is not configured.");
        }

        return _current ??= _device.CreateTexture(new GpuTextureDescriptor(
            new GpuExtent3D((uint)Math.Max(1, Width), (uint)Math.Max(1, Height)), _format,
            _usage | GpuTextureUsage.RenderAttachment | GpuTextureUsage.CopySrc));
    }

    public Images.Bitmap? Present()
    {
        if (_current is null || _device is null || _device.Handle is null)
        {
            // Nothing drawn, or the device was released (its page went): nothing to present.
            _current = null;
            return null;
        }

        var texture = _current;
        _current = null;
        var width = (int)texture.Size.Width;
        var height = (int)texture.Size.Height;
        var rowBytes = (uint)(width * 4);
        var paddedRow = (rowBytes + 255) / 256 * 256; // bytesPerRow must be a multiple of 256
        using var readback = _device.CreateBuffer(new GpuBufferDescriptor(paddedRow * (ulong)height,
            GpuBufferUsage.CopyDst | GpuBufferUsage.MapRead));
        using (var encoder = _device.CreateCommandEncoder())
        {
            encoder.CopyTextureToBuffer(new GpuImageCopyTexture(texture), new GpuImageCopyBuffer(readback, new GpuTextureDataLayout(0, paddedRow, (uint)height)),
                new GpuExtent3D((uint)width, (uint)height));
            _device.Queue.Submit([encoder.Finish()]);
        }

        // The script may still hold this texture: destroyed, so using it is a validation error; released by the garbage collector.
        texture.Destroy();
        if (!readback.Map(GpuBufferUsage.MapModeRead, 0, readback.Size))
        {
            return null;
        }

        var padded = readback.ReadMapped(0, readback.Size);
        readback.Unmap();
        var pixels = new byte[width * height * 4];
        var swap = _format == "rgba8unorm";
        for (var y = 0; y < height; y++)
        {
            var source = padded.AsSpan(y * (int)paddedRow, (int)rowBytes);
            var target = pixels.AsSpan(y * (int)rowBytes, (int)rowBytes);
            source.CopyTo(target);
            for (var x = 0; x < target.Length; x += 4)
            {
                if (swap)
                {
                    (target[x], target[x + 2]) = (target[x + 2], target[x]);
                }

                if (_opaque)
                {
                    target[x + 3] = 255;
                }
            }
        }

        return new Images.Bitmap(width, height, (int)rowBytes, pixels);
    }

    public void Dispose() => DropCurrent();

    private void DropCurrent()
    {
        // Destroyed, not released: the script may still hold it (getCurrentTexture()).
        _current?.Destroy();
        _current = null;
    }
}
