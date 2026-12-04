using ManagedWebEngine.Gpu;
using ManagedWebEngine.Images;

namespace ManagedWebEngine.Ipc;

/// <summary>
/// The renderer's GPU (#1222): <see cref="IGpu"/> and <see cref="IWebGlBackend"/> as proxies of the engine's GPU process.
/// Every adapter and every WebGL context lives on the connection that was current when it was made; when the GPU process
/// ends, that connection's devices are lost (device.lost) and its WebGL contexts are lost (webglcontextlost), and the next
/// adapter or restored context connects anew (<paramref name="connect"/> gets a new connection, the host starts the GPU
/// process again on it). Engine thread only.
/// </summary>
/// <param name="connect">A new connection to the GPU process.</param>
/// <param name="segmentDirectory">Where shared memory files go where there is no memfd (Windows): the renderer's session folder.</param>
public sealed class GpuClient(Func<Stream> connect, string segmentDirectory) : IGpu, IWebGlBackend, IDisposable
{
    private GpuChannel? _channel;
    private string? _preferredFormat;

    /// <summary>The current connection, made anew after the last one broke; null when the GPU process cannot be reached.</summary>
    internal GpuChannel? Channel()
    {
        if (_channel is { IsBroken: false })
        {
            return _channel;
        }

        try
        {
            _channel = new GpuChannel(connect(), segmentDirectory);
            return _channel;
        }
        catch (Exception exception) when (exception is IOException or System.Net.Sockets.SocketException or UnauthorizedAccessException
            or TimeoutException or OperationCanceledException)
        {
            return null;
        }
    }

    public string PreferredCanvasFormat
    {
        get
        {
            if (_preferredFormat is null && Channel() is { } channel)
            {
                channel.Command(GpuOp.PreferredCanvasFormat);
                _preferredFormat = channel.Call()?.ReadString();
            }

            return _preferredFormat ?? "bgra8unorm";
        }
    }

    public IGpuAdapter? RequestAdapter(GpuRequestAdapterOptions options)
    {
        if (Channel() is not { } channel)
        {
            return null;
        }

        var id = channel.NewId();
        var w = channel.Command(GpuOp.RequestAdapter);
        w.Write(id);
        w.WriteNullable(options.PowerPreference);
        w.Write(options.ForceFallbackAdapter);
        if (channel.Call() is not { } r || !r.ReadBoolean())
        {
            return null;
        }

        var info = new GpuAdapterInfo(r.ReadString(), r.ReadString(), r.ReadString(), r.ReadString());
        return new AdapterProxy(channel, id, info, r.ReadBoolean(), r.ReadLimits());
    }

    public IGpuCanvasContext CreateCanvasContext(int width, int height)
    {
        var channel = Channel() ?? throw new InvalidOperationException("The GPU process cannot be reached.");
        var id = channel.NewId();
        var w = channel.Command(GpuOp.CreateCanvasContext);
        w.Write(id);
        w.Write(width);
        w.Write(height);
        return new CanvasContextProxy(channel, id, width, height);
    }

    public IWebGlContext? CreateContext(int width, int height, WebGlContextAttributes attributes) =>
        WebGlContextProxy.Create(this, width, height, attributes);

    public void Dispose() => _channel?.Dispose();
}

/// <summary>A proxy of an object in the GPU process: its handle, released when it is disposed.</summary>
internal abstract class GpuObjectProxy(GpuChannel channel, int id) : IDisposable
{
    private bool _disposed;

    public GpuChannel Channel { get; } = channel;

    public int Id { get; } = id;

    protected bool IsDisposed => _disposed;

    public virtual void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            Channel.Command(GpuOp.Release).Write(Id);
        }
    }

    protected BinaryWriter Command(GpuOp op, int upload = 0)
    {
        var w = Channel.Command(op, upload);
        w.Write(Id);
        return w;
    }
}

internal sealed class AdapterProxy(GpuChannel channel, int id, GpuAdapterInfo info, bool fallback, IReadOnlyDictionary<string, double> limits)
    : GpuObjectProxy(channel, id), IGpuAdapter
{
    public GpuAdapterInfo Info => info;

    public bool IsFallbackAdapter => fallback;

    public IReadOnlyDictionary<string, double> Limits => limits;

    public IGpuDevice RequestDevice(string? label = null)
    {
        var deviceId = Channel.NewId();
        var w = Command(GpuOp.RequestDevice);
        w.Write(deviceId);
        w.WriteNullable(label);
        var deviceLimits = Channel.Call() is { } r ? r.ReadLimits() : new Dictionary<string, double>(limits);
        var device = new DeviceProxy(Channel, deviceId, deviceLimits);
        if (Channel.IsBroken)
        {
            // A device of a lost GPU process is lost from the start.
            SynchronizationContext.Current?.Post(_ => device.OnLost("unknown", "The GPU process ended."), null);
        }

        return device;
    }
}

internal sealed class DeviceProxy : GpuObjectProxy, IGpuDevice
{
    private bool _lost;

    public DeviceProxy(GpuChannel channel, int id, IReadOnlyDictionary<string, double> limits) : base(channel, id)
    {
        Limits = limits;
        Queue = new QueueProxy(this);
        channel.Event += OnEvent;
        channel.Broken += OnBroken;
    }

    private void OnBroken() => OnLost("unknown", "The GPU process ended.");

    public IGpuQueue Queue { get; }

    public IReadOnlyDictionary<string, double> Limits { get; }

    public event Action<GpuError>? UncapturedError;

    public event Action<string, string>? Lost;

    public void OnLost(string reason, string message)
    {
        if (!_lost)
        {
            _lost = true;
            Lost?.Invoke(reason, message);
        }
    }

    private void OnEvent(GpuEventKind kind, int handle, string first, string second)
    {
        if (handle != Id)
        {
            return;
        }

        if (kind == GpuEventKind.UncapturedError)
        {
            UncapturedError?.Invoke(new GpuError(first, second));
        }
        else if (kind == GpuEventKind.DeviceLost)
        {
            OnLost(first, second);
        }
    }

    public void CheckUsable()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
    }

    private (int Id, BinaryWriter Writer) Create(GpuOp op, int upload = 0)
    {
        CheckUsable();
        var id = Channel.NewId();
        var w = Command(op, upload);
        w.Write(id);
        return (id, w);
    }

    public IGpuBuffer CreateBuffer(GpuBufferDescriptor descriptor)
    {
        var (id, w) = Create(GpuOp.CreateBuffer);
        w.Write(descriptor.Size);
        w.Write(descriptor.Usage);
        w.Write(descriptor.MappedAtCreation);
        w.WriteNullable(descriptor.Label);
        return new BufferProxy(Channel, id, descriptor.Size, descriptor.Usage);
    }

    public IGpuTexture CreateTexture(GpuTextureDescriptor d)
    {
        var (id, w) = Create(GpuOp.CreateTexture);
        w.WriteExtent(d.Size);
        w.Write(d.Format);
        w.Write(d.Usage);
        w.Write(d.Dimension);
        w.Write(d.MipLevelCount);
        w.Write(d.SampleCount);
        w.WriteNullable(d.Label);
        return new TextureProxy(Channel, id, d.Size, d.Format, d.Usage, d.Dimension, d.MipLevelCount, d.SampleCount);
    }

    public IGpuSampler CreateSampler(GpuSamplerDescriptor d)
    {
        var (id, w) = Create(GpuOp.CreateSampler);
        w.Write(d.AddressModeU);
        w.Write(d.AddressModeV);
        w.Write(d.AddressModeW);
        w.Write(d.MagFilter);
        w.Write(d.MinFilter);
        w.Write(d.MipmapFilter);
        w.Write(d.LodMinClamp);
        w.Write(d.LodMaxClamp);
        w.WriteNullable(d.Compare);
        w.Write(d.MaxAnisotropy);
        w.WriteNullable(d.Label);
        return new HandleProxy(Channel, id);
    }

    public IGpuShaderModule CreateShaderModule(string code, string? label = null)
    {
        var (id, w) = Create(GpuOp.CreateShaderModule);
        w.Write(code);
        w.WriteNullable(label);
        return new HandleProxy(Channel, id);
    }

    public IGpuBindGroupLayout CreateBindGroupLayout(IReadOnlyList<GpuBindGroupLayoutEntry> entries, string? label = null)
    {
        var (id, w) = Create(GpuOp.CreateBindGroupLayout);
        w.Write(entries.Count);
        foreach (var e in entries)
        {
            w.Write(e.Binding);
            w.Write(e.Visibility);
            w.WriteNullable(e.BufferType);
            w.Write(e.HasDynamicOffset);
            w.Write(e.MinBindingSize);
            w.WriteNullable(e.SamplerType);
            w.WriteNullable(e.TextureSampleType);
            w.Write(e.ViewDimension);
            w.Write(e.Multisampled);
            w.WriteNullable(e.StorageTextureAccess);
            w.WriteNullable(e.StorageTextureFormat);
        }

        w.WriteNullable(label);
        return new HandleProxy(Channel, id);
    }

    public IGpuPipelineLayout CreatePipelineLayout(IReadOnlyList<IGpuBindGroupLayout> bindGroupLayouts, string? label = null)
    {
        var (id, w) = Create(GpuOp.CreatePipelineLayout);
        w.Write(bindGroupLayouts.Count);
        foreach (var layout in bindGroupLayouts)
        {
            w.Write(Handle(layout));
        }

        w.WriteNullable(label);
        return new HandleProxy(Channel, id);
    }

    public IGpuBindGroup CreateBindGroup(IGpuBindGroupLayout layout, IReadOnlyList<GpuBindGroupEntry> entries, string? label = null)
    {
        var (id, w) = Create(GpuOp.CreateBindGroup);
        w.Write(Handle(layout));
        w.Write(entries.Count);
        foreach (var e in entries)
        {
            w.Write(e.Binding);
            w.Write(Handle(e.Buffer));
            w.Write(e.Offset);
            w.WriteNullableULong(e.Size);
            w.Write(Handle(e.Sampler));
            w.Write(Handle(e.TextureView));
        }

        w.WriteNullable(label);
        return new HandleProxy(Channel, id);
    }

    public IGpuRenderPipeline CreateRenderPipeline(GpuRenderPipelineDescriptor d)
    {
        var (id, w) = Create(GpuOp.CreateRenderPipeline);
        w.Write(Handle(d.Layout));
        w.Write(Handle(d.Vertex.Module));
        w.WriteNullable(d.Vertex.EntryPoint);
        w.Write(d.Vertex.Buffers.Count);
        foreach (var buffer in d.Vertex.Buffers)
        {
            w.Write(buffer is not null);
            if (buffer is not null)
            {
                w.Write(buffer.ArrayStride);
                w.Write(buffer.StepMode);
                w.Write(buffer.Attributes.Count);
                foreach (var a in buffer.Attributes)
                {
                    w.Write(a.Format);
                    w.Write(a.Offset);
                    w.Write(a.ShaderLocation);
                }
            }
        }

        w.Write(d.Fragment is not null);
        if (d.Fragment is { } fragment)
        {
            w.Write(Handle(fragment.Module));
            w.WriteNullable(fragment.EntryPoint);
            w.Write(fragment.Targets.Count);
            foreach (var target in fragment.Targets)
            {
                w.Write(target is not null);
                if (target is not null)
                {
                    w.Write(target.Format);
                    w.Write(target.Blend is not null);
                    if (target.Blend is { } blend)
                    {
                        foreach (var c in new[] { blend.Color, blend.Alpha })
                        {
                            w.Write(c.Operation);
                            w.Write(c.SrcFactor);
                            w.Write(c.DstFactor);
                        }
                    }

                    w.Write(target.WriteMask);
                }
            }
        }

        w.Write(d.Primitive.Topology);
        w.WriteNullable(d.Primitive.StripIndexFormat);
        w.Write(d.Primitive.FrontFace);
        w.Write(d.Primitive.CullMode);
        w.Write(d.DepthStencil is not null);
        if (d.DepthStencil is { } depth)
        {
            w.Write(depth.Format);
            w.Write(depth.DepthWriteEnabled);
            w.Write(depth.DepthCompare);
        }

        w.Write(d.Multisample.Count);
        w.Write(d.Multisample.Mask);
        w.Write(d.Multisample.AlphaToCoverageEnabled);
        w.WriteNullable(d.Label);
        return new PipelineProxy(Channel, id);
    }

    public IGpuComputePipeline CreateComputePipeline(GpuComputePipelineDescriptor d)
    {
        var (id, w) = Create(GpuOp.CreateComputePipeline);
        w.Write(Handle(d.Layout));
        w.Write(Handle(d.Module));
        w.WriteNullable(d.EntryPoint);
        w.WriteNullable(d.Label);
        return new PipelineProxy(Channel, id);
    }

    public IGpuCommandEncoder CreateCommandEncoder(string? label = null)
    {
        var (id, w) = Create(GpuOp.CreateCommandEncoder);
        w.WriteNullable(label);
        return new CommandEncoderProxy(Channel, id);
    }

    public void PushErrorScope(string filter) => Command(GpuOp.PushErrorScope).Write(filter);

    public GpuError? PopErrorScope()
    {
        Command(GpuOp.PopErrorScope);
        return Channel.Call() is { } r && r.ReadBoolean() ? new GpuError(r.ReadString(), r.ReadString()) : null;
    }

    public void Destroy() => Command(GpuOp.DeviceDestroy);

    public override void Dispose()
    {
        if (!IsDisposed)
        {
            Channel.Event -= OnEvent;
            Channel.Broken -= OnBroken;
        }

        base.Dispose();
    }

    /// <summary>The handle of a proxy (0 for null).</summary>
    public static int Handle(object? proxy) => proxy switch
    {
        null => 0,
        GpuObjectProxy p => p.Id,
        _ => throw new ArgumentException("A GPU object of another backend.", nameof(proxy)),
    };
}

internal sealed class QueueProxy(DeviceProxy device) : IGpuQueue
{
    public void Submit(IReadOnlyList<IGpuCommandBuffer> commandBuffers)
    {
        device.CheckUsable();
        foreach (var buffer in commandBuffers)
        {
            if (buffer is CommandBufferProxy { Submitted: true })
            {
                throw new InvalidOperationException("The command buffer was submitted already.");
            }
        }

        var w = device.Channel.Command(GpuOp.Submit);
        w.Write(device.Id);
        w.Write(commandBuffers.Count);
        foreach (var buffer in commandBuffers)
        {
            ((CommandBufferProxy)buffer).Submitted = true;
            w.Write(DeviceProxy.Handle(buffer));
        }
    }

    public void WriteBuffer(IGpuBuffer buffer, ulong bufferOffset, ReadOnlySpan<byte> data)
    {
        device.CheckUsable();
        var w = device.Channel.Command(GpuOp.WriteBuffer, data.Length);
        w.Write(device.Id);
        w.Write(DeviceProxy.Handle(buffer));
        w.Write(bufferOffset);
        w.WriteData(data, device.Channel.Shared);
    }

    public void WriteTexture(GpuImageCopyTexture destination, ReadOnlySpan<byte> data, GpuTextureDataLayout layout, GpuExtent3D size)
    {
        device.CheckUsable();
        var w = device.Channel.Command(GpuOp.WriteTexture, data.Length);
        w.Write(device.Id);
        w.WriteImageCopyTexture(destination);
        w.WriteLayout(layout);
        w.WriteExtent(size);
        w.WriteData(data, device.Channel.Shared);
    }

    public void WaitIdle()
    {
        device.Channel.Command(GpuOp.WaitIdle).Write(device.Id);
        device.Channel.Call();
    }
}

internal static class GpuProxyWriting
{
    public static void WriteImageCopyTexture(this BinaryWriter w, GpuImageCopyTexture t)
    {
        w.Write(DeviceProxy.Handle(t.Texture));
        w.Write(t.MipLevel);
        w.Write(t.X);
        w.Write(t.Y);
        w.Write(t.Z);
        w.Write(t.Aspect);
    }

    public static void WriteImageCopyBuffer(this BinaryWriter w, GpuImageCopyBuffer b)
    {
        w.Write(DeviceProxy.Handle(b.Buffer));
        w.WriteLayout(b.Layout);
    }

    public static void WriteOffsets(this BinaryWriter w, IReadOnlyList<uint>? offsets)
    {
        w.Write(offsets?.Count ?? -1);
        foreach (var offset in offsets ?? [])
        {
            w.Write(offset);
        }
    }
}

/// <summary>An object without calls of its own (sampler, shader module, layouts, bind group, texture view).</summary>
internal sealed class HandleProxy(GpuChannel channel, int id)
    : GpuObjectProxy(channel, id), IGpuSampler, IGpuShaderModule, IGpuBindGroupLayout, IGpuPipelineLayout, IGpuBindGroup, IGpuTextureView;

internal sealed class BufferProxy(GpuChannel channel, int id, ulong size, uint usage) : GpuObjectProxy(channel, id), IGpuBuffer
{
    public ulong Size => size;

    public uint Usage => usage;

    public bool Map(uint mode, ulong offset, ulong size)
    {
        var w = Command(GpuOp.BufferMap);
        w.Write(mode);
        w.Write(offset);
        w.Write(size);
        return Channel.Call()?.ReadBoolean() ?? false;
    }

    public byte[] ReadMapped(ulong offset, ulong size)
    {
        var w = Command(GpuOp.BufferReadMapped);
        w.Write(offset);
        w.Write(size);
        return Channel.Call() is { } r ? r.ReadData(Channel.Shared).ToArray() : new byte[size];
    }

    public void WriteMapped(ulong offset, ReadOnlySpan<byte> data)
    {
        var w = Command(GpuOp.BufferWriteMapped, data.Length);
        w.Write(offset);
        w.WriteData(data, Channel.Shared);
    }

    public void Unmap() => Command(GpuOp.BufferUnmap);

    public void Destroy() => Command(GpuOp.BufferDestroy);
}

internal sealed class TextureProxy(GpuChannel channel, int id, GpuExtent3D size, string format, uint usage, string dimension, uint mipLevels,
    uint samples, bool owned = true) : GpuObjectProxy(channel, id), IGpuTexture
{
    public GpuExtent3D Size => size;

    public string Format => format;

    public uint Usage => usage;

    public string Dimension => dimension;

    public uint MipLevelCount => mipLevels;

    public uint SampleCount => samples;

    public IGpuTextureView CreateView(GpuTextureViewDescriptor? d = null)
    {
        var id = Channel.NewId();
        var w = Command(GpuOp.CreateView);
        w.Write(id);
        w.Write(d is not null);
        if (d is not null)
        {
            w.WriteNullable(d.Format);
            w.WriteNullable(d.Dimension);
            w.Write(d.BaseMipLevel);
            w.WriteNullableUInt(d.MipLevelCount);
            w.Write(d.BaseArrayLayer);
            w.WriteNullableUInt(d.ArrayLayerCount);
            w.Write(d.Aspect);
            w.WriteNullable(d.Label);
        }

        return new HandleProxy(Channel, id);
    }

    public void Destroy() => Command(GpuOp.TextureDestroy);

    public override void Dispose()
    {
        // A canvas's current texture belongs to its context; its handle is released with the present.
        if (owned)
        {
            base.Dispose();
        }
    }

    public void Release() => base.Dispose();
}

internal sealed class PipelineProxy(GpuChannel channel, int id) : GpuObjectProxy(channel, id), IGpuRenderPipeline, IGpuComputePipeline
{
    public IGpuBindGroupLayout GetBindGroupLayout(uint index)
    {
        var id = Channel.NewId();
        var w = Command(GpuOp.GetBindGroupLayout);
        w.Write(id);
        w.Write(index);
        return new HandleProxy(Channel, id);
    }
}

internal sealed class CommandBufferProxy(GpuChannel channel, int id) : GpuObjectProxy(channel, id), IGpuCommandBuffer
{
    public bool Submitted { get; set; }
}

/// <summary>An encoder: its state (open, in a pass, finished) is kept here, so a misuse throws at once, as in this process.</summary>
internal sealed class CommandEncoderProxy(GpuChannel channel, int id) : GpuObjectProxy(channel, id), IGpuCommandEncoder
{
    private bool _inPass;
    private bool _finished;

    private void CheckOpen()
    {
        if (_finished)
        {
            throw new InvalidOperationException("The command encoder is finished.");
        }

        if (_inPass)
        {
            throw new InvalidOperationException("The command encoder has an open pass.");
        }
    }

    public void PassEnded() => _inPass = false;

    public IGpuRenderPassEncoder BeginRenderPass(GpuRenderPassDescriptor d)
    {
        CheckOpen();
        var passId = Channel.NewId();
        var w = Command(GpuOp.BeginRenderPass);
        w.Write(passId);
        w.Write(d.ColorAttachments.Count);
        foreach (var a in d.ColorAttachments)
        {
            w.Write(a is not null);
            if (a is not null)
            {
                w.Write(DeviceProxy.Handle(a.View));
                w.WriteColor(a.ClearValue);
                w.Write(a.LoadOp);
                w.Write(a.StoreOp);
                w.Write(DeviceProxy.Handle(a.ResolveTarget));
            }
        }

        w.Write(d.DepthStencilAttachment is not null);
        if (d.DepthStencilAttachment is { } depth)
        {
            w.Write(DeviceProxy.Handle(depth.View));
            w.Write(depth.DepthClearValue);
            w.WriteNullable(depth.DepthLoadOp);
            w.WriteNullable(depth.DepthStoreOp);
            w.Write(depth.DepthReadOnly);
        }

        w.WriteNullable(d.Label);
        _inPass = true;
        return new RenderPassProxy(this, passId);
    }

    public IGpuComputePassEncoder BeginComputePass(string? label = null)
    {
        CheckOpen();
        var passId = Channel.NewId();
        var w = Command(GpuOp.BeginComputePass);
        w.Write(passId);
        w.WriteNullable(label);
        _inPass = true;
        return new ComputePassProxy(this, passId);
    }

    public void CopyBufferToBuffer(IGpuBuffer source, ulong sourceOffset, IGpuBuffer destination, ulong destinationOffset, ulong size)
    {
        CheckOpen();
        var w = Command(GpuOp.CopyBufferToBuffer);
        w.Write(DeviceProxy.Handle(source));
        w.Write(sourceOffset);
        w.Write(DeviceProxy.Handle(destination));
        w.Write(destinationOffset);
        w.Write(size);
    }

    public void CopyBufferToTexture(GpuImageCopyBuffer source, GpuImageCopyTexture destination, GpuExtent3D size)
    {
        CheckOpen();
        var w = Command(GpuOp.CopyBufferToTexture);
        w.WriteImageCopyBuffer(source);
        w.WriteImageCopyTexture(destination);
        w.WriteExtent(size);
    }

    public void CopyTextureToBuffer(GpuImageCopyTexture source, GpuImageCopyBuffer destination, GpuExtent3D size)
    {
        CheckOpen();
        var w = Command(GpuOp.CopyTextureToBuffer);
        w.WriteImageCopyTexture(source);
        w.WriteImageCopyBuffer(destination);
        w.WriteExtent(size);
    }

    public void CopyTextureToTexture(GpuImageCopyTexture source, GpuImageCopyTexture destination, GpuExtent3D size)
    {
        CheckOpen();
        var w = Command(GpuOp.CopyTextureToTexture);
        w.WriteImageCopyTexture(source);
        w.WriteImageCopyTexture(destination);
        w.WriteExtent(size);
    }

    public IGpuCommandBuffer Finish(string? label = null)
    {
        CheckOpen();
        var bufferId = Channel.NewId();
        var w = Command(GpuOp.Finish);
        w.Write(bufferId);
        w.WriteNullable(label);
        _finished = true;
        return new CommandBufferProxy(Channel, bufferId);
    }
}

internal sealed class RenderPassProxy(CommandEncoderProxy encoder, int id) : IGpuRenderPassEncoder
{
    private bool _ended;

    private BinaryWriter Command(GpuOp op)
    {
        if (_ended)
        {
            throw new InvalidOperationException("The render pass has ended.");
        }

        var w = encoder.Channel.Command(op);
        w.Write(id);
        return w;
    }

    public void SetPipeline(IGpuRenderPipeline pipeline) => Command(GpuOp.RenderSetPipeline).Write(DeviceProxy.Handle(pipeline));

    public void SetBindGroup(uint index, IGpuBindGroup? group, IReadOnlyList<uint>? dynamicOffsets = null)
    {
        var w = Command(GpuOp.RenderSetBindGroup);
        w.Write(index);
        w.Write(DeviceProxy.Handle(group));
        w.WriteOffsets(dynamicOffsets);
    }

    public void SetVertexBuffer(uint slot, IGpuBuffer? buffer, ulong offset = 0, ulong? size = null)
    {
        var w = Command(GpuOp.RenderSetVertexBuffer);
        w.Write(slot);
        w.Write(DeviceProxy.Handle(buffer));
        w.Write(offset);
        w.WriteNullableULong(size);
    }

    public void SetIndexBuffer(IGpuBuffer buffer, string format, ulong offset = 0, ulong? size = null)
    {
        var w = Command(GpuOp.RenderSetIndexBuffer);
        w.Write(DeviceProxy.Handle(buffer));
        w.Write(format);
        w.Write(offset);
        w.WriteNullableULong(size);
    }

    public void SetViewport(float x, float y, float width, float height, float minDepth, float maxDepth)
    {
        var w = Command(GpuOp.RenderSetViewport);
        foreach (var value in new[] { x, y, width, height, minDepth, maxDepth })
        {
            w.Write(value);
        }
    }

    public void SetScissorRect(uint x, uint y, uint width, uint height)
    {
        var w = Command(GpuOp.RenderSetScissorRect);
        w.Write(x);
        w.Write(y);
        w.Write(width);
        w.Write(height);
    }

    public void SetBlendConstant(GpuColor color) => Command(GpuOp.RenderSetBlendConstant).WriteColor(color);

    public void Draw(uint vertexCount, uint instanceCount = 1, uint firstVertex = 0, uint firstInstance = 0)
    {
        var w = Command(GpuOp.RenderDraw);
        w.Write(vertexCount);
        w.Write(instanceCount);
        w.Write(firstVertex);
        w.Write(firstInstance);
    }

    public void DrawIndexed(uint indexCount, uint instanceCount = 1, uint firstIndex = 0, int baseVertex = 0, uint firstInstance = 0)
    {
        var w = Command(GpuOp.RenderDrawIndexed);
        w.Write(indexCount);
        w.Write(instanceCount);
        w.Write(firstIndex);
        w.Write(baseVertex);
        w.Write(firstInstance);
    }

    public void End()
    {
        Command(GpuOp.RenderEnd);
        _ended = true;
        encoder.PassEnded();
    }
}

internal sealed class ComputePassProxy(CommandEncoderProxy encoder, int id) : IGpuComputePassEncoder
{
    private bool _ended;

    private BinaryWriter Command(GpuOp op)
    {
        if (_ended)
        {
            throw new InvalidOperationException("The compute pass has ended.");
        }

        var w = encoder.Channel.Command(op);
        w.Write(id);
        return w;
    }

    public void SetPipeline(IGpuComputePipeline pipeline) => Command(GpuOp.ComputeSetPipeline).Write(DeviceProxy.Handle(pipeline));

    public void SetBindGroup(uint index, IGpuBindGroup? group, IReadOnlyList<uint>? dynamicOffsets = null)
    {
        var w = Command(GpuOp.ComputeSetBindGroup);
        w.Write(index);
        w.Write(DeviceProxy.Handle(group));
        w.WriteOffsets(dynamicOffsets);
    }

    public void DispatchWorkgroups(uint x, uint y = 1, uint z = 1)
    {
        var w = Command(GpuOp.ComputeDispatch);
        w.Write(x);
        w.Write(y);
        w.Write(z);
    }

    public void End()
    {
        Command(GpuOp.ComputeEnd);
        _ended = true;
        encoder.PassEnded();
    }
}

internal sealed class CanvasContextProxy(GpuChannel channel, int id, int width, int height) : GpuObjectProxy(channel, id), IGpuCanvasContext
{
    private (string Format, uint Usage)? _configuration;
    private TextureProxy? _current;

    // The texture of the last frame keeps its handle one frame longer: a script that still uses it gets the validation error
    // of a destroyed texture, as in this process.
    private TextureProxy? _previous;

    public int Width { get; private set; } = width;

    public int Height { get; private set; } = height;

    public void Resize(int width, int height)
    {
        (Width, Height) = (width, height);
        var w = Command(GpuOp.CanvasResize);
        w.Write(width);
        w.Write(height);
    }

    public void Configure(IGpuDevice device, string format, uint usage, string alphaMode)
    {
        var w = Command(GpuOp.CanvasConfigure);
        w.Write(DeviceProxy.Handle(device));
        w.Write(format);
        w.Write(usage);
        w.Write(alphaMode);
        _configuration = (format, usage);
        ReleaseCurrent();
    }

    public void Unconfigure()
    {
        Command(GpuOp.CanvasUnconfigure);
        _configuration = null;
        ReleaseCurrent();
    }

    public IGpuTexture GetCurrentTexture()
    {
        var (format, usage) = _configuration ?? throw new InvalidOperationException("The canvas context is not configured.");
        if (_current is null)
        {
            var textureId = Channel.NewId();
            Command(GpuOp.CanvasGetCurrentTexture).Write(textureId);
            _current = new TextureProxy(Channel, textureId, new GpuExtent3D((uint)Width, (uint)Height), format, usage, "2d", 1, 1, owned: false);
        }

        return _current;
    }

    public Bitmap? Present()
    {
        Command(GpuOp.CanvasPresent);
        var frame = Channel.Call() is { } r ? r.ReadBitmap(Channel.Shared) : null;
        ReleaseCurrent();
        return frame;
    }

    private void ReleaseCurrent()
    {
        _previous?.Release();
        _previous = _current;
        _current = null;
    }

    public override void Dispose()
    {
        ReleaseCurrent();
        ReleaseCurrent();
        base.Dispose();
    }
}
