using System.Runtime.InteropServices;
using Silk.NET.WebGPU;
using Buffer = Silk.NET.WebGPU.Buffer;

namespace ManagedWebEngine.Gpu.WebGpu;

internal sealed unsafe class WgpuBuffer : IGpuBuffer
{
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
        var callback = new PfnBufferMapCallback((result, _) =>
        {
            status = result;
            done = true;
        });
        _device.Api.BufferMapAsync(Handle, (MapMode)mode, (nuint)offset, (nuint)size, callback, null);
        while (!done)
        {
            _device.Poll();
        }

        GC.KeepAlive(callback);
        _mapped = status == BufferMapAsyncStatus.Success;
        return _mapped;
    }

    public byte[] ReadMapped(ulong offset, ulong size)
    {
        if (!_mapped)
        {
            throw new InvalidOperationException("The buffer is not mapped.");
        }

        var range = _device.Api.BufferGetMappedRange(Handle, (nuint)offset, (nuint)size);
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

        var range = _device.Api.BufferGetMappedRange(Handle, (nuint)offset, (nuint)data.Length);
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
            _device.Api.BufferUnmap(Handle);
            _mapped = false;
        }
    }

    public void Destroy() => _device.Api.BufferDestroy(Handle);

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
            view = _api.TextureCreateView(Handle, null);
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
            view = _api.TextureCreateView(Handle, &native);
        }

        var api = _api;
        return new WgpuObject(() => api.TextureViewRelease(view)) { Pointer = (nint)view };
    }

    public void Destroy() => _api.TextureDestroy(Handle);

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

        return new WgpuRenderPass(device.Api, device.Api.CommandEncoderBeginRenderPass(_encoder, &native));
    }

    public IGpuComputePassEncoder BeginComputePass(string? label = null)
    {
        using var arena = new Arena();
        var native = new ComputePassDescriptor { Label = arena.Utf8(label) };
        return new WgpuComputePass(device.Api, device.Api.CommandEncoderBeginComputePass(_encoder, &native));
    }

    public void CopyBufferToBuffer(IGpuBuffer source, ulong sourceOffset, IGpuBuffer destination, ulong destinationOffset, ulong size) =>
        device.Api.CommandEncoderCopyBufferToBuffer(_encoder, ((WgpuBuffer)source).Handle, sourceOffset, ((WgpuBuffer)destination).Handle,
            destinationOffset, size);

    public void CopyBufferToTexture(GpuImageCopyBuffer source, GpuImageCopyTexture destination, GpuExtent3D size)
    {
        var from = Copy(source);
        var to = Copy(destination);
        var extent = new Extent3D(size.Width, size.Height, size.DepthOrArrayLayers);
        device.Api.CommandEncoderCopyBufferToTexture(_encoder, &from, &to, &extent);
    }

    public void CopyTextureToBuffer(GpuImageCopyTexture source, GpuImageCopyBuffer destination, GpuExtent3D size)
    {
        var from = Copy(source);
        var to = Copy(destination);
        var extent = new Extent3D(size.Width, size.Height, size.DepthOrArrayLayers);
        device.Api.CommandEncoderCopyTextureToBuffer(_encoder, &from, &to, &extent);
    }

    public void CopyTextureToTexture(GpuImageCopyTexture source, GpuImageCopyTexture destination, GpuExtent3D size)
    {
        var from = Copy(source);
        var to = Copy(destination);
        var extent = new Extent3D(size.Width, size.Height, size.DepthOrArrayLayers);
        device.Api.CommandEncoderCopyTextureToTexture(_encoder, &from, &to, &extent);
    }

    public IGpuCommandBuffer Finish(string? label = null)
    {
        using var arena = new Arena();
        var descriptor = new CommandBufferDescriptor { Label = arena.Utf8(label) };
        var buffer = device.Api.CommandEncoderFinish(_encoder, &descriptor);
        var api = device.Api;
        return new WgpuObject(() => api.CommandBufferRelease(buffer)) { Pointer = (nint)buffer };
    }

    public static ImageCopyTexture Copy(GpuImageCopyTexture copy) => new()
    {
        Texture = ((WgpuTexture)copy.Texture).Handle,
        MipLevel = copy.MipLevel,
        Origin = new Origin3D(copy.X, copy.Y, copy.Z),
        Aspect = Names.Parse<TextureAspect>(copy.Aspect),
    };

    private static ImageCopyBuffer Copy(GpuImageCopyBuffer copy) => new()
    {
        Buffer = ((WgpuBuffer)copy.Buffer).Handle,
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

internal sealed unsafe class WgpuRenderPass(WebGPU api, RenderPassEncoder* pass) : IGpuRenderPassEncoder
{
    public void SetPipeline(IGpuRenderPipeline pipeline) => api.RenderPassEncoderSetPipeline(pass, ((WgpuRenderPipeline)pipeline).Handle);

    public void SetBindGroup(uint index, IGpuBindGroup? group, IReadOnlyList<uint>? dynamicOffsets = null)
    {
        var offsets = dynamicOffsets?.ToArray() ?? [];
        fixed (uint* pointer = offsets)
        {
            api.RenderPassEncoderSetBindGroup(pass, index, group is null ? null : (BindGroup*)WgpuObject.Of(group), (nuint)offsets.Length, pointer);
        }
    }

    public void SetVertexBuffer(uint slot, IGpuBuffer? buffer, ulong offset = 0, ulong? size = null) =>
        api.RenderPassEncoderSetVertexBuffer(pass, slot, buffer is null ? null : ((WgpuBuffer)buffer).Handle, offset,
            size ?? (buffer is null ? 0 : buffer.Size - offset));

    public void SetIndexBuffer(IGpuBuffer buffer, string format, ulong offset = 0, ulong? size = null) =>
        api.RenderPassEncoderSetIndexBuffer(pass, ((WgpuBuffer)buffer).Handle, Names.Parse<IndexFormat>(format), offset,
            size ?? buffer.Size - offset);

    public void SetViewport(float x, float y, float width, float height, float minDepth, float maxDepth) =>
        api.RenderPassEncoderSetViewport(pass, x, y, width, height, minDepth, maxDepth);

    public void SetScissorRect(uint x, uint y, uint width, uint height) => api.RenderPassEncoderSetScissorRect(pass, x, y, width, height);

    public void SetBlendConstant(GpuColor color)
    {
        var native = new Color(color.R, color.G, color.B, color.A);
        api.RenderPassEncoderSetBlendConstant(pass, &native);
    }

    public void Draw(uint vertexCount, uint instanceCount = 1, uint firstVertex = 0, uint firstInstance = 0) =>
        api.RenderPassEncoderDraw(pass, vertexCount, instanceCount, firstVertex, firstInstance);

    public void DrawIndexed(uint indexCount, uint instanceCount = 1, uint firstIndex = 0, int baseVertex = 0, uint firstInstance = 0) =>
        api.RenderPassEncoderDrawIndexed(pass, indexCount, instanceCount, firstIndex, baseVertex, firstInstance);

    public void End()
    {
        api.RenderPassEncoderEnd(pass);
        api.RenderPassEncoderRelease(pass);
    }
}

internal sealed unsafe class WgpuComputePass(WebGPU api, ComputePassEncoder* pass) : IGpuComputePassEncoder
{
    public void SetPipeline(IGpuComputePipeline pipeline) => api.ComputePassEncoderSetPipeline(pass, ((WgpuComputePipeline)pipeline).Handle);

    public void SetBindGroup(uint index, IGpuBindGroup? group, IReadOnlyList<uint>? dynamicOffsets = null)
    {
        var offsets = dynamicOffsets?.ToArray() ?? [];
        fixed (uint* pointer = offsets)
        {
            api.ComputePassEncoderSetBindGroup(pass, index, group is null ? null : (BindGroup*)WgpuObject.Of(group), (nuint)offsets.Length, pointer);
        }
    }

    public void DispatchWorkgroups(uint x, uint y = 1, uint z = 1) => api.ComputePassEncoderDispatchWorkgroups(pass, x, y, z);

    public void End()
    {
        api.ComputePassEncoderEnd(pass);
        api.ComputePassEncoderRelease(pass);
    }
}

/// <summary>
/// The canvas context: an offscreen texture of the canvas's size per frame. <see cref="Present"/> copies it into a buffer,
/// maps it and converts it to BGRA8 premultiplied (rgba8unorm swapped, opaque alpha forced to 255).
/// </summary>
internal sealed class WgpuCanvasContext(int width, int height) : IGpuCanvasContext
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
        if (_current is null || _device is null)
        {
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

        texture.Dispose();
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
        _current?.Dispose();
        _current = null;
    }
}
