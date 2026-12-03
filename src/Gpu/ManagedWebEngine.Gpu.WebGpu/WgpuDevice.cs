using Silk.NET.WebGPU;
using Buffer = Silk.NET.WebGPU.Buffer;

namespace ManagedWebEngine.Gpu.WebGpu;

/// <summary>A wgpu device and its queue, with the error scopes and the uncaptured-error and device-lost notifications.</summary>
internal sealed unsafe class WgpuDevice : IGpuDevice
{
    private readonly PfnErrorCallback _uncapturedCallback;
    private readonly PfnDeviceLostCallback _lostCallback;
    private int _scopes;
    private bool _lost;

    private WgpuDevice(WgpuGpu gpu, PfnDeviceLostCallback lostCallback)
    {
        Gpu = gpu;
        _lostCallback = lostCallback;
        _uncapturedCallback = new PfnErrorCallback((type, message, _) =>
            UncapturedError?.Invoke(new GpuError(Names.ErrorType(type), Names.Text(message))));
    }

    public WgpuGpu Gpu { get; }

    public WebGPU Api => Gpu.Api;

    public Device* Handle { get; private set; }

    public IGpuQueue Queue { get; private set; } = null!;

    public IReadOnlyDictionary<string, double> Limits { get; private set; } = null!;

    public event Action<GpuError>? UncapturedError;

    public event Action<string, string>? Lost;

    public static WgpuDevice Create(WgpuGpu gpu, Adapter* adapter, string? label)
    {
        WgpuDevice? created = null;
        var lostCallback = new PfnDeviceLostCallback((reason, message, _) =>
            created?.RaiseLost(reason == DeviceLostReason.Destroyed ? "destroyed" : "unknown", Names.Text(message)));
        created = new WgpuDevice(gpu, lostCallback);

        using var arena = new Arena();
        var descriptor = new DeviceDescriptor
        {
            Label = arena.Utf8(label),
            DeviceLostCallback = lostCallback,
        };
        Device* device = null;
        string? failure = null;
        using var callback = new PfnRequestDeviceCallback((status, result, message, _) =>
        {
            if (status == RequestDeviceStatus.Success)
            {
                device = result;
            }
            else
            {
                failure = Names.Text(message);
            }
        });
        gpu.Api.AdapterRequestDevice(adapter, &descriptor, callback, null);
        if (device is null)
        {
            lostCallback.Dispose();
            created._uncapturedCallback.Dispose();
            throw new InvalidOperationException("The adapter could not create a device: " + failure);
        }

        created.Handle = device;
        gpu.Api.DeviceSetUncapturedErrorCallback(device, created._uncapturedCallback, null);
        created.Queue = new WgpuQueue(created, gpu.Api.DeviceGetQueue(device));
        SupportedLimits limits = default;
        gpu.Api.DeviceGetLimits(device, &limits);
        created.Limits = ToDictionary(limits.Limits);
        return created;
    }

    /// <summary>The limits by their IDL names: the field names of webgpu.h's WGPULimits with a lower-case first letter.</summary>
    public static IReadOnlyDictionary<string, double> ToDictionary(Limits limits)
    {
        var result = new Dictionary<string, double>(StringComparer.Ordinal);
        object boxed = limits;
        foreach (var field in typeof(Limits).GetFields())
        {
            var name = char.ToLowerInvariant(field.Name[0]) + field.Name[1..];
            result[name] = Convert.ToDouble(field.GetValue(boxed), System.Globalization.CultureInfo.InvariantCulture);
        }

        return result;
    }

    /// <summary>Waits until the GPU finished all submitted work and every callback ran.</summary>
    public void Poll() => Gpu.Wgpu.DevicePoll(Live, true, null);

    public IGpuBuffer CreateBuffer(GpuBufferDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        using var arena = new Arena();
        var native = new BufferDescriptor
        {
            Label = arena.Utf8(descriptor.Label),
            Usage = (BufferUsage)descriptor.Usage,
            Size = descriptor.Size,
            MappedAtCreation = descriptor.MappedAtCreation,
        };
        return new WgpuBuffer(this, Api.DeviceCreateBuffer(Live, &native), descriptor);
    }

    public IGpuTexture CreateTexture(GpuTextureDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        using var arena = new Arena();
        var native = new TextureDescriptor
        {
            Label = arena.Utf8(descriptor.Label),
            Usage = (TextureUsage)descriptor.Usage,
            Dimension = Names.TextureDimension(descriptor.Dimension),
            Size = new Extent3D(descriptor.Size.Width, descriptor.Size.Height, descriptor.Size.DepthOrArrayLayers),
            Format = Names.Format(descriptor.Format),
            MipLevelCount = descriptor.MipLevelCount,
            SampleCount = descriptor.SampleCount,
        };
        return new WgpuTexture(this, Api.DeviceCreateTexture(Live, &native), descriptor);
    }

    public IGpuSampler CreateSampler(GpuSamplerDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        using var arena = new Arena();
        var native = new SamplerDescriptor
        {
            Label = arena.Utf8(descriptor.Label),
            AddressModeU = Names.Parse<AddressMode>(descriptor.AddressModeU),
            AddressModeV = Names.Parse<AddressMode>(descriptor.AddressModeV),
            AddressModeW = Names.Parse<AddressMode>(descriptor.AddressModeW),
            MagFilter = Names.Parse<FilterMode>(descriptor.MagFilter),
            MinFilter = Names.Parse<FilterMode>(descriptor.MinFilter),
            MipmapFilter = Names.Parse<MipmapFilterMode>(descriptor.MipmapFilter),
            LodMinClamp = descriptor.LodMinClamp,
            LodMaxClamp = descriptor.LodMaxClamp,
            Compare = descriptor.Compare is null ? CompareFunction.Undefined : Names.Parse<CompareFunction>(descriptor.Compare),
            MaxAnisotropy = descriptor.MaxAnisotropy,
        };
        var sampler = Api.DeviceCreateSampler(Live, &native);
        return new WgpuObject(() => Api.SamplerRelease(sampler)) { Pointer = (nint)sampler };
    }

    public IGpuShaderModule CreateShaderModule(string code, string? label = null)
    {
        ArgumentNullException.ThrowIfNull(code);
        using var arena = new Arena();
        var wgsl = new ShaderModuleWGSLDescriptor
        {
            Chain = new ChainedStruct { SType = SType.ShaderModuleWgslDescriptor },
            Code = arena.Utf8(code),
        };
        var native = new ShaderModuleDescriptor { NextInChain = &wgsl.Chain, Label = arena.Utf8(label) };
        var module = Api.DeviceCreateShaderModule(Live, &native);
        return new WgpuObject(() => Api.ShaderModuleRelease(module)) { Pointer = (nint)module };
    }

    public IGpuBindGroupLayout CreateBindGroupLayout(IReadOnlyList<GpuBindGroupLayoutEntry> entries, string? label = null)
    {
        ArgumentNullException.ThrowIfNull(entries);
        using var arena = new Arena();
        var native = arena.Array<BindGroupLayoutEntry>(entries.Count);
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            native[i] = new BindGroupLayoutEntry { Binding = entry.Binding, Visibility = (ShaderStage)entry.Visibility };
            if (entry.BufferType is { } bufferType)
            {
                native[i].Buffer = new BufferBindingLayout
                {
                    Type = Names.Parse<BufferBindingType>(bufferType),
                    HasDynamicOffset = entry.HasDynamicOffset,
                    MinBindingSize = entry.MinBindingSize,
                };
            }

            if (entry.SamplerType is { } samplerType)
            {
                native[i].Sampler = new SamplerBindingLayout { Type = Names.Parse<SamplerBindingType>(samplerType) };
            }

            if (entry.TextureSampleType is { } sampleType)
            {
                native[i].Texture = new TextureBindingLayout
                {
                    SampleType = Names.Parse<TextureSampleType>(sampleType),
                    ViewDimension = Names.ViewDimension(entry.ViewDimension),
                    Multisampled = entry.Multisampled,
                };
            }

            if (entry.StorageTextureAccess is { } access)
            {
                native[i].StorageTexture = new StorageTextureBindingLayout
                {
                    Access = Names.Parse<StorageTextureAccess>(access),
                    Format = Names.Format(entry.StorageTextureFormat ?? throw new ArgumentException("A storage texture binding needs a format.")),
                    ViewDimension = Names.ViewDimension(entry.ViewDimension),
                };
            }
        }

        var descriptor = new BindGroupLayoutDescriptor { Label = arena.Utf8(label), EntryCount = (nuint)entries.Count, Entries = native };
        var layout = Api.DeviceCreateBindGroupLayout(Live, &descriptor);
        return new WgpuObject(() => Api.BindGroupLayoutRelease(layout)) { Pointer = (nint)layout };
    }

    public IGpuPipelineLayout CreatePipelineLayout(IReadOnlyList<IGpuBindGroupLayout> bindGroupLayouts, string? label = null)
    {
        ArgumentNullException.ThrowIfNull(bindGroupLayouts);
        using var arena = new Arena();
        var layouts = arena.Array<nint>(bindGroupLayouts.Count);
        for (var i = 0; i < bindGroupLayouts.Count; i++)
        {
            layouts[i] = WgpuObject.Of(bindGroupLayouts[i]);
        }

        var descriptor = new PipelineLayoutDescriptor
        {
            Label = arena.Utf8(label),
            BindGroupLayoutCount = (nuint)bindGroupLayouts.Count,
            BindGroupLayouts = (BindGroupLayout**)layouts,
        };
        var layout = Api.DeviceCreatePipelineLayout(Live, &descriptor);
        return new WgpuObject(() => Api.PipelineLayoutRelease(layout)) { Pointer = (nint)layout };
    }

    public IGpuBindGroup CreateBindGroup(IGpuBindGroupLayout layout, IReadOnlyList<GpuBindGroupEntry> entries, string? label = null)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(entries);
        using var arena = new Arena();
        var native = arena.Array<BindGroupEntry>(entries.Count);
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            native[i] = new BindGroupEntry
            {
                Binding = entry.Binding,
                Buffer = entry.Buffer is { } buffer ? WgpuBuffer.Of(buffer) : null,
                Offset = entry.Offset,
                Size = entry.Size ?? (entry.Buffer is { } b ? b.Size - entry.Offset : 0),
                Sampler = entry.Sampler is null ? null : (Sampler*)WgpuObject.Of(entry.Sampler),
                TextureView = entry.TextureView is null ? null : (TextureView*)WgpuObject.Of(entry.TextureView),
            };
        }

        var descriptor = new BindGroupDescriptor
        {
            Label = arena.Utf8(label),
            Layout = (BindGroupLayout*)WgpuObject.Of(layout),
            EntryCount = (nuint)entries.Count,
            Entries = native,
        };
        var group = Api.DeviceCreateBindGroup(Live, &descriptor);
        return new WgpuObject(() => Api.BindGroupRelease(group)) { Pointer = (nint)group };
    }

    public IGpuRenderPipeline CreateRenderPipeline(GpuRenderPipelineDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        using var arena = new Arena();
        var vertex = descriptor.Vertex;
        var buffers = arena.Array<VertexBufferLayout>(vertex.Buffers.Count);
        for (var i = 0; i < vertex.Buffers.Count; i++)
        {
            if (vertex.Buffers[i] is not { } layout)
            {
                // An empty slot: no attributes (webgpu.h's "unused" layout).
                buffers[i] = new VertexBufferLayout { StepMode = VertexStepMode.VertexBufferNotUsed };
                continue;
            }

            var attributes = arena.Array<VertexAttribute>(layout.Attributes.Count);
            for (var a = 0; a < layout.Attributes.Count; a++)
            {
                var attribute = layout.Attributes[a];
                attributes[a] = new VertexAttribute
                {
                    Format = Names.Parse<VertexFormat>(attribute.Format),
                    Offset = attribute.Offset,
                    ShaderLocation = attribute.ShaderLocation,
                };
            }

            buffers[i] = new VertexBufferLayout
            {
                ArrayStride = layout.ArrayStride,
                StepMode = Names.Parse<VertexStepMode>(layout.StepMode),
                AttributeCount = (nuint)layout.Attributes.Count,
                Attributes = attributes,
            };
        }

        var native = new RenderPipelineDescriptor
        {
            Label = arena.Utf8(descriptor.Label),
            Layout = descriptor.Layout is null ? null : (PipelineLayout*)WgpuObject.Of(descriptor.Layout),
            Vertex = new VertexState
            {
                Module = (ShaderModule*)WgpuObject.Of(vertex.Module),
                EntryPoint = arena.Utf8(vertex.EntryPoint ?? "main"),
                BufferCount = (nuint)vertex.Buffers.Count,
                Buffers = buffers,
            },
            Primitive = new PrimitiveState
            {
                Topology = Names.Parse<PrimitiveTopology>(descriptor.Primitive.Topology),
                StripIndexFormat = descriptor.Primitive.StripIndexFormat is { } strip ? Names.Parse<IndexFormat>(strip) : IndexFormat.Undefined,
                FrontFace = Names.Parse<FrontFace>(descriptor.Primitive.FrontFace),
                CullMode = Names.Parse<CullMode>(descriptor.Primitive.CullMode),
            },
            Multisample = new MultisampleState
            {
                Count = descriptor.Multisample.Count,
                Mask = descriptor.Multisample.Mask,
                AlphaToCoverageEnabled = descriptor.Multisample.AlphaToCoverageEnabled,
            },
        };
        if (descriptor.DepthStencil is { } depth)
        {
            var keep = new StencilFaceState
            {
                Compare = CompareFunction.Always, FailOp = StencilOperation.Keep, DepthFailOp = StencilOperation.Keep,
                PassOp = StencilOperation.Keep,
            };
            native.DepthStencil = arena.One(new DepthStencilState
            {
                Format = Names.Format(depth.Format),
                DepthWriteEnabled = depth.DepthWriteEnabled,
                DepthCompare = Names.Parse<CompareFunction>(depth.DepthCompare),
                StencilFront = keep,
                StencilBack = keep,
                StencilReadMask = 0xFFFFFFFF,
                StencilWriteMask = 0xFFFFFFFF,
            });
        }

        if (descriptor.Fragment is { } fragment)
        {
            var targets = arena.Array<ColorTargetState>(fragment.Targets.Count);
            for (var i = 0; i < fragment.Targets.Count; i++)
            {
                if (fragment.Targets[i] is not { } target)
                {
                    targets[i] = new ColorTargetState { Format = TextureFormat.Undefined };
                    continue;
                }

                targets[i] = new ColorTargetState
                {
                    Format = Names.Format(target.Format),
                    WriteMask = (ColorWriteMask)target.WriteMask,
                    Blend = target.Blend is { } blend
                        ? arena.One(new BlendState { Color = Component(blend.Color), Alpha = Component(blend.Alpha) })
                        : null,
                };
            }

            native.Fragment = arena.One(new FragmentState
            {
                Module = (ShaderModule*)WgpuObject.Of(fragment.Module),
                EntryPoint = arena.Utf8(fragment.EntryPoint ?? "main"),
                TargetCount = (nuint)fragment.Targets.Count,
                Targets = targets,
            });
        }

        var pipeline = Api.DeviceCreateRenderPipeline(Live, &native);
        return new WgpuRenderPipeline(this, pipeline);
    }

    public IGpuComputePipeline CreateComputePipeline(GpuComputePipelineDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        using var arena = new Arena();
        var native = new ComputePipelineDescriptor
        {
            Label = arena.Utf8(descriptor.Label),
            Layout = descriptor.Layout is null ? null : (PipelineLayout*)WgpuObject.Of(descriptor.Layout),
            Compute = new ProgrammableStageDescriptor
            {
                Module = (ShaderModule*)WgpuObject.Of(descriptor.Module),
                EntryPoint = arena.Utf8(descriptor.EntryPoint ?? "main"),
            },
        };
        var pipeline = Api.DeviceCreateComputePipeline(Live, &native);
        return new WgpuComputePipeline(this, pipeline);
    }

    public IGpuCommandEncoder CreateCommandEncoder(string? label = null)
    {
        using var arena = new Arena();
        var descriptor = new CommandEncoderDescriptor { Label = arena.Utf8(label) };
        return new WgpuCommandEncoder(this, Api.DeviceCreateCommandEncoder(Live, &descriptor));
    }

    public void PushErrorScope(string filter)
    {
        Api.DevicePushErrorScope(Live, Names.Parse<ErrorFilter>(filter));
        _scopes++;
    }

    public GpuError? PopErrorScope()
    {
        if (_scopes == 0)
        {
            throw new InvalidOperationException("There is no error scope to pop.");
        }

        _scopes--;
        GpuError? error = null;
        using var callback = new PfnErrorCallback((type, message, _) =>
        {
            if (type != ErrorType.NoError)
            {
                error = new GpuError(Names.ErrorType(type), Names.Text(message));
            }
        });
        Api.DevicePopErrorScope(Live, callback, null);
        Poll();
        return error;
    }

    public void Destroy()
    {
        if (Handle is null || _lost)
        {
            return;
        }

        Api.DeviceDestroy(Handle);
        RaiseLost("destroyed", "The device was destroyed.");
    }

    public void Dispose()
    {
        if (Handle is not null)
        {
            Destroy();
            // wgpuDeviceGetQueue gave a reference of its own (webgpu.h: getters that return objects add one).
            ((WgpuQueue)Queue).Release();
            Api.DeviceRelease(Handle);
            Handle = null;
            // Only now: wgpu may call them up to the release.
            _uncapturedCallback.Dispose();
            _lostCallback.Dispose();
        }
    }

    // The handle of a device that is not disposed; a call on a disposed device is refused instead of passing null on.
    private Device* Live => Handle is not null ? Handle : throw new ObjectDisposedException(nameof(IGpuDevice), "The device was released.");

    private void RaiseLost(string reason, string message)
    {
        if (_lost)
        {
            return;
        }

        _lost = true;
        Lost?.Invoke(reason, message);
    }

    private static BlendComponent Component(GpuBlendComponent component) => new()
    {
        Operation = Names.Parse<BlendOperation>(component.Operation),
        SrcFactor = Names.Parse<BlendFactor>(component.SrcFactor),
        DstFactor = Names.Parse<BlendFactor>(component.DstFactor),
    };
}

/// <summary>A wgpu object without operations of its own (sampler, shader module, layouts, bind group, view, command buffer).</summary>
internal sealed class WgpuObject(Action release)
    : IGpuSampler, IGpuShaderModule, IGpuBindGroupLayout, IGpuPipelineLayout, IGpuBindGroup, IGpuTextureView, IGpuCommandBuffer
{
    private Action? _release = release;

    public nint Pointer { get; init; }

    /// <summary>
    /// The native pointer of a live object. A released one (a submitted command buffer, a disposed object) is refused, so
    /// a freed pointer never reaches wgpu.
    /// </summary>
    public static nint Of(object value) => value switch
    {
        WgpuObject { _release: null } => throw new InvalidOperationException("The object was already used up (a submitted command buffer) or released."),
        WgpuObject wgpu => wgpu.Pointer,
        _ => throw new ArgumentException("The object belongs to another GPU backend."),
    };

    ~WgpuObject() => Dispose();

    public void Dispose()
    {
        Interlocked.Exchange(ref _release, null)?.Invoke();
        GC.SuppressFinalize(this);
    }
}

internal sealed unsafe class WgpuRenderPipeline(WgpuDevice device, RenderPipeline* pipeline) : IGpuRenderPipeline
{
    /// <summary>The native handle of a live object of this backend; a released one is refused instead of passing null on.</summary>
    public static RenderPipeline* Of(IGpuRenderPipeline value)
    {
        var own = value as WgpuRenderPipeline ?? throw new ArgumentException("The object belongs to another GPU backend.");
        return own.Handle is not null ? own.Handle : throw new InvalidOperationException("The object was released.");
    }

    public RenderPipeline* Handle { get; private set; } = pipeline;

    public IGpuBindGroupLayout GetBindGroupLayout(uint index)
    {
        var layout = device.Api.RenderPipelineGetBindGroupLayout(
            Handle is not null ? Handle : throw new ObjectDisposedException(nameof(IGpuRenderPipeline)), index);
        return new WgpuObject(() => device.Api.BindGroupLayoutRelease(layout)) { Pointer = (nint)layout };
    }

    ~WgpuRenderPipeline() => Dispose();

    public void Dispose()
    {
        if (Handle is not null)
        {
            device.Api.RenderPipelineRelease(Handle);
            Handle = null;
        }

        GC.SuppressFinalize(this);
    }
}

internal sealed unsafe class WgpuComputePipeline(WgpuDevice device, ComputePipeline* pipeline) : IGpuComputePipeline
{
    /// <summary>The native handle of a live object of this backend; a released one is refused instead of passing null on.</summary>
    public static ComputePipeline* Of(IGpuComputePipeline value)
    {
        var own = value as WgpuComputePipeline ?? throw new ArgumentException("The object belongs to another GPU backend.");
        return own.Handle is not null ? own.Handle : throw new InvalidOperationException("The object was released.");
    }

    public ComputePipeline* Handle { get; private set; } = pipeline;

    public IGpuBindGroupLayout GetBindGroupLayout(uint index)
    {
        var layout = device.Api.ComputePipelineGetBindGroupLayout(
            Handle is not null ? Handle : throw new ObjectDisposedException(nameof(IGpuComputePipeline)), index);
        return new WgpuObject(() => device.Api.BindGroupLayoutRelease(layout)) { Pointer = (nint)layout };
    }

    ~WgpuComputePipeline() => Dispose();

    public void Dispose()
    {
        if (Handle is not null)
        {
            device.Api.ComputePipelineRelease(Handle);
            Handle = null;
        }

        GC.SuppressFinalize(this);
    }
}

internal sealed unsafe class WgpuQueue(WgpuDevice device, Queue* queue) : IGpuQueue
{
    // The queue of a device that is not released; a call after that is refused instead of passing null on.
    private Queue* Live => queue is not null ? queue : throw new ObjectDisposedException(nameof(IGpuQueue), "The device was released.");

    /// <summary>Releases the queue's reference; called once by its device's Dispose.</summary>
    public void Release()
    {
        if (queue is not null)
        {
            device.Api.QueueRelease(queue);
            queue = null;
        }
    }

    public void Submit(IReadOnlyList<IGpuCommandBuffer> commandBuffers)
    {
        ArgumentNullException.ThrowIfNull(commandBuffers);
        var handles = stackalloc nint[Math.Max(1, commandBuffers.Count)];
        for (var i = 0; i < commandBuffers.Count; i++)
        {
            handles[i] = WgpuObject.Of(commandBuffers[i]);
        }

        device.Api.QueueSubmit(Live, (nuint)commandBuffers.Count, (CommandBuffer**)handles);
        foreach (var buffer in commandBuffers)
        {
            // A submitted command buffer can never be used again.
            buffer.Dispose();
        }
    }

    public void WriteBuffer(IGpuBuffer buffer, ulong bufferOffset, ReadOnlySpan<byte> data)
    {
        fixed (byte* bytes = data)
        {
            device.Api.QueueWriteBuffer(Live, WgpuBuffer.Of(buffer), bufferOffset, bytes, (nuint)data.Length);
        }
    }

    public void WriteTexture(GpuImageCopyTexture destination, ReadOnlySpan<byte> data, GpuTextureDataLayout layout, GpuExtent3D size)
    {
        var copy = WgpuCommandEncoder.Copy(destination);
        var native = WgpuCommandEncoder.DataLayout(layout);
        var extent = new Extent3D(size.Width, size.Height, size.DepthOrArrayLayers);
        fixed (byte* bytes = data)
        {
            device.Api.QueueWriteTexture(Live, &copy, bytes, (nuint)data.Length, &native, &extent);
        }
    }

    public void WaitIdle() => device.Poll();
}
