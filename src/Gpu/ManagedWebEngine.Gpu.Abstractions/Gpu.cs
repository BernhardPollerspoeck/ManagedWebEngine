using ManagedWebEngine.Images;

namespace ManagedWebEngine.Gpu;

/// <summary>
/// The WebGPU backend (WebGPU, §4.2, GPU): finds an adapter and creates the canvas contexts of &lt;canvas&gt; elements. The
/// contract follows the WebGPU API closely: enumerations are their IDL strings (<c>"rgba8unorm"</c>, <c>"triangle-list"</c>),
/// usage and visibility flags the numbers of their IDL constants (GPUBufferUsage, GPUTextureUsage, GPUShaderStage). The
/// asynchronous calls of the API are synchronous here (they wait for the GPU); the script bindings wrap them in promises.
/// Engine thread only.
/// </summary>
public interface IGpu
{
    /// <summary>navigator.gpu.getPreferredCanvasFormat(): "bgra8unorm" or "rgba8unorm".</summary>
    string PreferredCanvasFormat { get; }

    /// <summary>navigator.gpu.requestAdapter(): an adapter, or null when there is no usable one (no driver).</summary>
    IGpuAdapter? RequestAdapter(GpuRequestAdapterOptions options);

    /// <summary>The context of a canvas of <paramref name="width"/> by <paramref name="height"/> pixels (canvas.getContext('webgpu')).</summary>
    IGpuCanvasContext CreateCanvasContext(int width, int height);
}

/// <summary>GPURequestAdapterOptions: powerPreference "low-power" or "high-performance" (null: no preference).</summary>
public sealed record GpuRequestAdapterOptions(string? PowerPreference = null, bool ForceFallbackAdapter = false);

/// <summary>GPUAdapterInfo.</summary>
public sealed record GpuAdapterInfo(string Vendor, string Architecture, string Device, string Description);

/// <summary>GPUAdapter.</summary>
public interface IGpuAdapter : IDisposable
{
    GpuAdapterInfo Info { get; }

    /// <summary>True for a software adapter (lavapipe, llvmpipe, SwiftShader).</summary>
    bool IsFallbackAdapter { get; }

    /// <summary>The adapter's limits by their IDL names (maxTextureDimension2D, maxBindGroups, ...).</summary>
    IReadOnlyDictionary<string, double> Limits { get; }

    /// <summary>adapter.requestDevice(): a device with the default limits and no optional features.</summary>
    IGpuDevice RequestDevice(string? label = null);
}

/// <summary>An error of a device: <see cref="Type"/> is "validation", "out-of-memory" or "internal" (GPUError).</summary>
public sealed record GpuError(string Type, string Message);

/// <summary>GPUDevice. Errors of its calls go to the innermost error scope of their type, otherwise to <see cref="UncapturedError"/>.</summary>
public interface IGpuDevice : IDisposable
{
    IGpuQueue Queue { get; }

    IReadOnlyDictionary<string, double> Limits { get; }

    /// <summary>An error no error scope caught (the uncapturederror event).</summary>
    event Action<GpuError>? UncapturedError;

    /// <summary>The device was lost (device.lost): the reason is "destroyed" or "unknown", then the message.</summary>
    event Action<string, string>? Lost;

    IGpuBuffer CreateBuffer(GpuBufferDescriptor descriptor);

    IGpuTexture CreateTexture(GpuTextureDescriptor descriptor);

    IGpuSampler CreateSampler(GpuSamplerDescriptor descriptor);

    /// <summary>A WGSL shader module.</summary>
    IGpuShaderModule CreateShaderModule(string code, string? label = null);

    IGpuBindGroupLayout CreateBindGroupLayout(IReadOnlyList<GpuBindGroupLayoutEntry> entries, string? label = null);

    IGpuPipelineLayout CreatePipelineLayout(IReadOnlyList<IGpuBindGroupLayout> bindGroupLayouts, string? label = null);

    IGpuBindGroup CreateBindGroup(IGpuBindGroupLayout layout, IReadOnlyList<GpuBindGroupEntry> entries, string? label = null);

    IGpuRenderPipeline CreateRenderPipeline(GpuRenderPipelineDescriptor descriptor);

    IGpuComputePipeline CreateComputePipeline(GpuComputePipelineDescriptor descriptor);

    IGpuCommandEncoder CreateCommandEncoder(string? label = null);

    /// <summary>pushErrorScope(): <paramref name="filter"/> is "validation", "out-of-memory" or "internal".</summary>
    void PushErrorScope(string filter);

    /// <summary>popErrorScope(): the first error the scope caught, or null; throws <see cref="InvalidOperationException"/> without a scope.</summary>
    GpuError? PopErrorScope();

    /// <summary>destroy(): the device is lost with the reason "destroyed".</summary>
    void Destroy();
}

/// <summary>GPUQueue.</summary>
public interface IGpuQueue
{
    void Submit(IReadOnlyList<IGpuCommandBuffer> commandBuffers);

    void WriteBuffer(IGpuBuffer buffer, ulong bufferOffset, ReadOnlySpan<byte> data);

    void WriteTexture(GpuImageCopyTexture destination, ReadOnlySpan<byte> data, GpuTextureDataLayout layout, GpuExtent3D size);

    /// <summary>onSubmittedWorkDone(): returns once the GPU finished the submitted work.</summary>
    void WaitIdle();
}

/// <summary>GPUBufferDescriptor: <see cref="Usage"/> is a combination of the GPUBufferUsage flags.</summary>
public sealed record GpuBufferDescriptor(ulong Size, uint Usage, bool MappedAtCreation = false, string? Label = null);

/// <summary>The GPUBufferUsage and GPUMapMode flags.</summary>
public static class GpuBufferUsage
{
    public const uint MapRead = 0x0001, MapWrite = 0x0002, CopySrc = 0x0004, CopyDst = 0x0008, Index = 0x0010, Vertex = 0x0020,
        Uniform = 0x0040, Storage = 0x0080, Indirect = 0x0100, QueryResolve = 0x0200;

    public const uint MapModeRead = 0x0001, MapModeWrite = 0x0002;
}

/// <summary>The GPUTextureUsage flags.</summary>
public static class GpuTextureUsage
{
    public const uint CopySrc = 0x01, CopyDst = 0x02, TextureBinding = 0x04, StorageBinding = 0x08, RenderAttachment = 0x10;
}

/// <summary>The GPUShaderStage flags.</summary>
public static class GpuShaderStage
{
    public const uint Vertex = 0x1, Fragment = 0x2, Compute = 0x4;
}

/// <summary>GPUBuffer.</summary>
public interface IGpuBuffer : IDisposable
{
    ulong Size { get; }

    uint Usage { get; }

    /// <summary>mapAsync(): maps the range for reading or writing (GPUMapMode); false if the mapping failed (a validation error).</summary>
    bool Map(uint mode, ulong offset, ulong size);

    /// <summary>The current bytes of a mapped range (getMappedRange()).</summary>
    byte[] ReadMapped(ulong offset, ulong size);

    /// <summary>Writes into a range mapped for writing or mapped at creation; the bytes reach the buffer on <see cref="Unmap"/>.</summary>
    void WriteMapped(ulong offset, ReadOnlySpan<byte> data);

    void Unmap();

    void Destroy();
}

/// <summary>GPUTextureDescriptor: <see cref="Dimension"/> is "1d", "2d" or "3d", <see cref="Usage"/> the GPUTextureUsage flags.</summary>
public sealed record GpuTextureDescriptor(GpuExtent3D Size, string Format, uint Usage, string Dimension = "2d", uint MipLevelCount = 1,
    uint SampleCount = 1, string? Label = null);

/// <summary>GPUExtent3D.</summary>
public readonly record struct GpuExtent3D(uint Width, uint Height = 1, uint DepthOrArrayLayers = 1);

/// <summary>GPUTexture.</summary>
public interface IGpuTexture : IDisposable
{
    GpuExtent3D Size { get; }

    string Format { get; }

    uint Usage { get; }

    string Dimension { get; }

    uint MipLevelCount { get; }

    uint SampleCount { get; }

    IGpuTextureView CreateView(GpuTextureViewDescriptor? descriptor = null);

    void Destroy();
}

/// <summary>GPUTextureViewDescriptor: null members take the texture's own values.</summary>
public sealed record GpuTextureViewDescriptor(string? Format = null, string? Dimension = null, uint BaseMipLevel = 0, uint? MipLevelCount = null,
    uint BaseArrayLayer = 0, uint? ArrayLayerCount = null, string Aspect = "all", string? Label = null);

public interface IGpuTextureView : IDisposable;

/// <summary>GPUSamplerDescriptor.</summary>
public sealed record GpuSamplerDescriptor(string AddressModeU = "clamp-to-edge", string AddressModeV = "clamp-to-edge",
    string AddressModeW = "clamp-to-edge", string MagFilter = "nearest", string MinFilter = "nearest", string MipmapFilter = "nearest",
    float LodMinClamp = 0, float LodMaxClamp = 32, string? Compare = null, ushort MaxAnisotropy = 1, string? Label = null);

public interface IGpuSampler : IDisposable;

public interface IGpuShaderModule : IDisposable;

/// <summary>GPUBindGroupLayoutEntry: exactly one of the binding layouts is set.</summary>
public sealed record GpuBindGroupLayoutEntry(uint Binding, uint Visibility)
{
    /// <summary>GPUBufferBindingLayout.type: "uniform", "storage" or "read-only-storage".</summary>
    public string? BufferType { get; init; }

    public bool HasDynamicOffset { get; init; }

    public ulong MinBindingSize { get; init; }

    /// <summary>GPUSamplerBindingLayout.type: "filtering", "non-filtering" or "comparison".</summary>
    public string? SamplerType { get; init; }

    /// <summary>GPUTextureBindingLayout.sampleType: "float", "unfilterable-float", "depth", "sint" or "uint".</summary>
    public string? TextureSampleType { get; init; }

    /// <summary>The view dimension of a texture or storage texture binding ("2d" by default).</summary>
    public string ViewDimension { get; init; } = "2d";

    public bool Multisampled { get; init; }

    /// <summary>GPUStorageTextureBindingLayout.access: "write-only", "read-only" or "read-write".</summary>
    public string? StorageTextureAccess { get; init; }

    public string? StorageTextureFormat { get; init; }
}

public interface IGpuBindGroupLayout : IDisposable;

public interface IGpuPipelineLayout : IDisposable;

/// <summary>GPUBindGroupEntry: a buffer range (size null: to the end), a sampler or a texture view.</summary>
public sealed record GpuBindGroupEntry(uint Binding)
{
    public IGpuBuffer? Buffer { get; init; }

    public ulong Offset { get; init; }

    public ulong? Size { get; init; }

    public IGpuSampler? Sampler { get; init; }

    public IGpuTextureView? TextureView { get; init; }
}

public interface IGpuBindGroup : IDisposable;

/// <summary>GPURenderPipelineDescriptor: a null <see cref="Layout"/> is layout: 'auto'.</summary>
public sealed record GpuRenderPipelineDescriptor(IGpuPipelineLayout? Layout, GpuVertexState Vertex)
{
    public GpuFragmentState? Fragment { get; init; }

    public GpuPrimitiveState Primitive { get; init; } = new();

    public GpuDepthStencilState? DepthStencil { get; init; }

    public GpuMultisampleState Multisample { get; init; } = new();

    public string? Label { get; init; }
}

/// <summary>GPUVertexState: a null buffer layout leaves its slot empty.</summary>
public sealed record GpuVertexState(IGpuShaderModule Module, string? EntryPoint, IReadOnlyList<GpuVertexBufferLayout?> Buffers);

/// <summary>GPUVertexBufferLayout: <see cref="StepMode"/> is "vertex" or "instance".</summary>
public sealed record GpuVertexBufferLayout(ulong ArrayStride, string StepMode, IReadOnlyList<GpuVertexAttribute> Attributes);

/// <summary>GPUVertexAttribute: <see cref="Format"/> is a GPUVertexFormat ("float32x3", ...).</summary>
public sealed record GpuVertexAttribute(string Format, ulong Offset, uint ShaderLocation);

/// <summary>GPUFragmentState: a null target leaves its attachment unwritten.</summary>
public sealed record GpuFragmentState(IGpuShaderModule Module, string? EntryPoint, IReadOnlyList<GpuColorTargetState?> Targets);

/// <summary>GPUColorTargetState: <see cref="WriteMask"/> is the GPUColorWrite flags (0xF: all).</summary>
public sealed record GpuColorTargetState(string Format, GpuBlendState? Blend = null, uint WriteMask = 0xF);

public sealed record GpuBlendState(GpuBlendComponent Color, GpuBlendComponent Alpha);

/// <summary>GPUBlendComponent: operation "add", factors as "one", "src-alpha", "one-minus-src-alpha", ...</summary>
public sealed record GpuBlendComponent(string Operation = "add", string SrcFactor = "one", string DstFactor = "zero");

/// <summary>GPUPrimitiveState.</summary>
public sealed record GpuPrimitiveState(string Topology = "triangle-list", string? StripIndexFormat = null, string FrontFace = "ccw",
    string CullMode = "none");

/// <summary>GPUDepthStencilState (the stencil faces keep their defaults: always, keep).</summary>
public sealed record GpuDepthStencilState(string Format, bool DepthWriteEnabled = false, string DepthCompare = "always");

public sealed record GpuMultisampleState(uint Count = 1, uint Mask = 0xFFFFFFFF, bool AlphaToCoverageEnabled = false);

/// <summary>GPUComputePipelineDescriptor: a null <see cref="Layout"/> is layout: 'auto'.</summary>
public sealed record GpuComputePipelineDescriptor(IGpuPipelineLayout? Layout, IGpuShaderModule Module, string? EntryPoint,
    string? Label = null);

public interface IGpuRenderPipeline : IDisposable
{
    /// <summary>getBindGroupLayout(): the layout of a group, also of an automatic pipeline layout.</summary>
    IGpuBindGroupLayout GetBindGroupLayout(uint index);
}

public interface IGpuComputePipeline : IDisposable
{
    IGpuBindGroupLayout GetBindGroupLayout(uint index);
}

/// <summary>GPUColor.</summary>
public readonly record struct GpuColor(double R, double G, double B, double A);

/// <summary>GPURenderPassColorAttachment: <see cref="LoadOp"/> "clear" or "load", <see cref="StoreOp"/> "store" or "discard".</summary>
public sealed record GpuRenderPassColorAttachment(IGpuTextureView View, GpuColor ClearValue, string LoadOp, string StoreOp)
{
    public IGpuTextureView? ResolveTarget { get; init; }
}

/// <summary>GPURenderPassDepthStencilAttachment (depth only; a stencil aspect is neither loaded nor stored).</summary>
public sealed record GpuRenderPassDepthStencilAttachment(IGpuTextureView View, float DepthClearValue = 0, string? DepthLoadOp = null,
    string? DepthStoreOp = null, bool DepthReadOnly = false);

/// <summary>GPURenderPassDescriptor: a null color attachment leaves its slot empty.</summary>
public sealed record GpuRenderPassDescriptor(IReadOnlyList<GpuRenderPassColorAttachment?> ColorAttachments,
    GpuRenderPassDepthStencilAttachment? DepthStencilAttachment = null, string? Label = null);

/// <summary>GPUImageCopyTexture.</summary>
public sealed record GpuImageCopyTexture(IGpuTexture Texture, uint MipLevel = 0, uint X = 0, uint Y = 0, uint Z = 0, string Aspect = "all");

/// <summary>GPUImageDataLayout: a stride of 0 is one the script left out (allowed for a single row or a single image).</summary>
public readonly record struct GpuTextureDataLayout(ulong Offset, uint BytesPerRow, uint RowsPerImage);

/// <summary>GPUImageCopyBuffer.</summary>
public sealed record GpuImageCopyBuffer(IGpuBuffer Buffer, GpuTextureDataLayout Layout);

/// <summary>GPUCommandEncoder.</summary>
public interface IGpuCommandEncoder : IDisposable
{
    IGpuRenderPassEncoder BeginRenderPass(GpuRenderPassDescriptor descriptor);

    IGpuComputePassEncoder BeginComputePass(string? label = null);

    void CopyBufferToBuffer(IGpuBuffer source, ulong sourceOffset, IGpuBuffer destination, ulong destinationOffset, ulong size);

    void CopyBufferToTexture(GpuImageCopyBuffer source, GpuImageCopyTexture destination, GpuExtent3D size);

    void CopyTextureToBuffer(GpuImageCopyTexture source, GpuImageCopyBuffer destination, GpuExtent3D size);

    void CopyTextureToTexture(GpuImageCopyTexture source, GpuImageCopyTexture destination, GpuExtent3D size);

    IGpuCommandBuffer Finish(string? label = null);
}

public interface IGpuCommandBuffer : IDisposable;

/// <summary>GPURenderPassEncoder.</summary>
public interface IGpuRenderPassEncoder
{
    void SetPipeline(IGpuRenderPipeline pipeline);

    void SetBindGroup(uint index, IGpuBindGroup? group, IReadOnlyList<uint>? dynamicOffsets = null);

    void SetVertexBuffer(uint slot, IGpuBuffer? buffer, ulong offset = 0, ulong? size = null);

    /// <summary><paramref name="format"/> is "uint16" or "uint32".</summary>
    void SetIndexBuffer(IGpuBuffer buffer, string format, ulong offset = 0, ulong? size = null);

    void SetViewport(float x, float y, float width, float height, float minDepth, float maxDepth);

    void SetScissorRect(uint x, uint y, uint width, uint height);

    void SetBlendConstant(GpuColor color);

    void Draw(uint vertexCount, uint instanceCount = 1, uint firstVertex = 0, uint firstInstance = 0);

    void DrawIndexed(uint indexCount, uint instanceCount = 1, uint firstIndex = 0, int baseVertex = 0, uint firstInstance = 0);

    void End();
}

/// <summary>GPUComputePassEncoder.</summary>
public interface IGpuComputePassEncoder
{
    void SetPipeline(IGpuComputePipeline pipeline);

    void SetBindGroup(uint index, IGpuBindGroup? group, IReadOnlyList<uint>? dynamicOffsets = null);

    void DispatchWorkgroups(uint x, uint y = 1, uint z = 1);

    void End();
}

/// <summary>
/// GPUCanvasContext: presents into an offscreen texture of the canvas's size. Each frame the engine calls
/// <see cref="Present"/>, which reads the current texture back and starts a new one; a context without a new
/// <see cref="GetCurrentTexture"/> since the last present keeps its last frame.
/// </summary>
public interface IGpuCanvasContext : IDisposable
{
    int Width { get; }

    int Height { get; }

    /// <summary>The canvas's width or height attribute changed: the next current texture has the new size.</summary>
    void Resize(int width, int height);

    /// <summary>configure(): <paramref name="format"/> "bgra8unorm" or "rgba8unorm", <paramref name="alphaMode"/> "opaque" or "premultiplied".</summary>
    void Configure(IGpuDevice device, string format, uint usage, string alphaMode);

    void Unconfigure();

    /// <summary>getCurrentTexture(): the texture of the frame being drawn; throws <see cref="InvalidOperationException"/> before configure().</summary>
    IGpuTexture GetCurrentTexture();

    /// <summary>
    /// The frame drawn since the last call (BGRA8 premultiplied, the canvas's size), or null when nothing new was drawn;
    /// the next <see cref="GetCurrentTexture"/> gives a new texture.
    /// </summary>
    Bitmap? Present();
}
