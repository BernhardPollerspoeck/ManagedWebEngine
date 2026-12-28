using System.Globalization;
using System.Runtime.CompilerServices;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Gpu;
using ManagedWebEngine.Script.Bindings;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>
/// WebGPU in a realm with a document (#1219, #1577): the JavaScript of <see cref="GpuScript"/>, the same Jint runs
/// (navigator.gpu, GPUAdapter, GPUDevice and the GPU* object interfaces, error scopes, uncapturederror, device.lost and
/// canvas.getContext('webgpu')); this class passes the calls through to the host's <see cref="IGpu"/>. GPU objects cross
/// as opaque handle objects, descriptors as plain objects with handles in them. Engine thread only.
/// </summary>
internal sealed class GpuBindings : IDisposable
{
    private readonly Realm _realm;
    private readonly DomBindings _dom;
    private readonly IScriptHost _host;

    // Contract objects behind opaque handle objects of the script, and the one handle of each object.
    private readonly ConditionalWeakTable<JsObject, object> _objects = new();
    private readonly ConditionalWeakTable<object, JsObject> _handles = new();

    // The adapters and devices of this realm: released with the realm, so a page's GPU memory goes when the page goes.
    private readonly List<IDisposable> _owned = [];
    private bool _disposed;

    public GpuBindings(Realm realm, DomBindings dom)
    {
        _realm = realm;
        _dom = dom;
        _host = realm.Host;

        var native = new JsObject(realm.ObjectPrototype);
        void Set(string name, Func<object[], object> body) =>
            native.DefineOwn(name, new PropertySlot(new NativeFunction(realm, name, 0, (_, args) => Call(body, Pad(args))), PropertyFlags.All));
        void Do(string name, Action<object[]> body) => Set(name, args =>
        {
            body(args);
            return Undefined.Value;
        });

        // ---- GPU, GPUAdapter ----
        Set("preferredFormat", _ => _host.Gpu?.PreferredCanvasFormat ?? "bgra8unorm");
        Set("requestAdapter", args => _host.Gpu?.RequestAdapter(new GpuRequestAdapterOptions(Str(args[0]), Operations.ToBoolean(args[1])))
            is { } adapter ? Handle(Own(adapter)) : null!);
        Set("adapterInfo", args =>
        {
            var adapter = Get<IGpuAdapter>(args[0]);
            var info = adapter.Info;
            return List([info.Vendor, info.Architecture, info.Device, info.Description, adapter.IsFallbackAdapter]);
        });
        Set("adapterLimits", args => Limits(Get<IGpuAdapter>(args[0]).Limits));
        Set("requestDevice", args => Handle(Own(Get<IGpuAdapter>(args[0]).RequestDevice(Str(args[1])))));

        // ---- GPUDevice ----
        Set("deviceLimits", args => Limits(Get<IGpuDevice>(args[0]).Limits));
        Do("deviceListen", args =>
        {
            var device = Get<IGpuDevice>(args[0]);
            object onError = args[1], onLost = args[2];
            // Not into a realm that is going away (releasing its devices loses them).
            device.UncapturedError += error =>
            {
                if (!_disposed)
                {
                    Operations.Call(onError, Undefined.Value, [error.Type, error.Message], "uncapturederror");
                }
            };
            // A device lost from outside a script (its GPU process ended, #1222) resolves device.lost in a task of its own, so the
            // promise's reactions run at that task's microtask checkpoint.
            device.Lost += (reason, message) =>
            {
                if (!_disposed)
                {
                    _host.SetTimer(_realm.CallbackOf(_ => Operations.Call(onLost, Undefined.Value, [reason, message], "lost")), 0, repeat: false);
                }
            };
        });
        Do("deviceDestroy", args => Get<IGpuDevice>(args[0]).Destroy());
        Do("pushErrorScope", args => Get<IGpuDevice>(args[0]).PushErrorScope(Operations.ToString(args[1])));
        Set("popErrorScope", args => Get<IGpuDevice>(args[0]).PopErrorScope() is { } error
            ? List([error.Type, error.Message])
            : null!);
        Set("createBuffer", args => Handle(Get<IGpuDevice>(args[0]).CreateBuffer(new GpuBufferDescriptor(ULong(args[1]), UInt(args[2]),
            Operations.ToBoolean(args[3]), Str(args[4])))));
        Set("createTexture", args =>
        {
            var d = args[1];
            return Handle(Get<IGpuDevice>(args[0]).CreateTexture(new GpuTextureDescriptor(Extent(P(d, "size")),
                Operations.ToString(P(d, "format")), UInt(P(d, "usage")), Str(P(d, "dimension")) ?? "2d", UInt(P(d, "mipLevelCount"), 1),
                UInt(P(d, "sampleCount"), 1), Str(P(d, "label")))));
        });
        Set("createSampler", args =>
        {
            var d = args[1];
            return Handle(Get<IGpuDevice>(args[0]).CreateSampler(new GpuSamplerDescriptor(
                Str(P(d, "addressModeU")) ?? "clamp-to-edge", Str(P(d, "addressModeV")) ?? "clamp-to-edge",
                Str(P(d, "addressModeW")) ?? "clamp-to-edge", Str(P(d, "magFilter")) ?? "nearest", Str(P(d, "minFilter")) ?? "nearest",
                Str(P(d, "mipmapFilter")) ?? "nearest", (float)Num(P(d, "lodMinClamp"), 0), (float)Num(P(d, "lodMaxClamp"), 32),
                Str(P(d, "compare")), (ushort)UInt(P(d, "maxAnisotropy"), 1), Str(P(d, "label")))));
        });
        Set("createShaderModule", args => Handle(Get<IGpuDevice>(args[0]).CreateShaderModule(Operations.ToString(args[1]), Str(args[2]))));
        Set("createBindGroupLayout", args => Handle(Get<IGpuDevice>(args[0]).CreateBindGroupLayout(
            [.. Items(args[1]).Select(LayoutEntry)], Str(args[2]))));
        Set("createPipelineLayout", args => Handle(Get<IGpuDevice>(args[0]).CreatePipelineLayout(
            [.. Items(args[1]).Select(Get<IGpuBindGroupLayout>)], Str(args[2]))));
        Set("createBindGroup", args => Handle(Get<IGpuDevice>(args[0]).CreateBindGroup(Get<IGpuBindGroupLayout>(args[1]),
            [.. Items(args[2]).Select(GroupEntry)], Str(args[3]))));
        Set("createRenderPipeline", args => Handle(Get<IGpuDevice>(args[0]).CreateRenderPipeline(RenderPipeline(args[1]))));
        Set("createComputePipeline", args => Handle(Get<IGpuDevice>(args[0]).CreateComputePipeline(new GpuComputePipelineDescriptor(
            args[1] is null ? null : Get<IGpuPipelineLayout>(args[1]), Get<IGpuShaderModule>(args[2]), Str(args[3]), Str(args[4])))));
        Set("bindGroupLayoutOf", args => args[0] is JsObject pipelineHandle && _objects.TryGetValue(pipelineHandle, out var pipeline) && pipeline is IGpuRenderPipeline render
            ? Handle(render.GetBindGroupLayout(UInt(args[1])))
            : Handle(Get<IGpuComputePipeline>(args[0]).GetBindGroupLayout(UInt(args[1]))));
        Set("createCommandEncoder", args => Handle(Get<IGpuDevice>(args[0]).CreateCommandEncoder(Str(args[1]))));

        // ---- GPUBuffer, GPUTexture ----
        Set("bufferMap", args => Get<IGpuBuffer>(args[0]).Map(UInt(args[1]), ULong(args[2]), ULong(args[3])));
        Set("bufferRead", args => Buffer(Get<IGpuBuffer>(args[0]).ReadMapped(ULong(args[1]), ULong(args[2]))));
        Do("bufferWrite", args => Get<IGpuBuffer>(args[0]).WriteMapped(ULong(args[1]), Bytes(args[2])));
        Do("bufferUnmap", args => Get<IGpuBuffer>(args[0]).Unmap());
        Do("bufferDestroy", args => Get<IGpuBuffer>(args[0]).Destroy());
        Set("textureView", args =>
        {
            var d = args[1];
            var texture = Get<IGpuTexture>(args[0]);
            return Handle(d is Undefined || d is null
                ? texture.CreateView()
                : texture.CreateView(new GpuTextureViewDescriptor(Str(P(d, "format")), Str(P(d, "dimension")), UInt(P(d, "baseMipLevel")),
                    P(d, "mipLevelCount") is Undefined ? null : UInt(P(d, "mipLevelCount")), UInt(P(d, "baseArrayLayer")),
                    P(d, "arrayLayerCount") is Undefined ? null : UInt(P(d, "arrayLayerCount")), Str(P(d, "aspect")) ?? "all",
                    Str(P(d, "label")))));
        });
        Do("textureDestroy", args => Get<IGpuTexture>(args[0]).Destroy());

        // ---- GPUCommandEncoder and passes ----
        Set("beginRenderPass", args => Handle(Get<IGpuCommandEncoder>(args[0]).BeginRenderPass(RenderPass(args[1]))));
        Set("beginComputePass", args => Handle(Get<IGpuCommandEncoder>(args[0]).BeginComputePass(Str(args[1]))));
        Do("copyBufferToBuffer", args => Get<IGpuCommandEncoder>(args[0]).CopyBufferToBuffer(Get<IGpuBuffer>(args[1]), ULong(args[2]),
            Get<IGpuBuffer>(args[3]), ULong(args[4]), ULong(args[5])));
        Do("copyBufferToTexture", args => Get<IGpuCommandEncoder>(args[0]).CopyBufferToTexture(CopyBuffer(args[1]), CopyTexture(args[2]),
            Extent(args[3])));
        Do("copyTextureToBuffer", args => Get<IGpuCommandEncoder>(args[0]).CopyTextureToBuffer(CopyTexture(args[1]), CopyBuffer(args[2]),
            Extent(args[3])));
        Do("copyTextureToTexture", args => Get<IGpuCommandEncoder>(args[0]).CopyTextureToTexture(CopyTexture(args[1]), CopyTexture(args[2]),
            Extent(args[3])));
        Set("finish", args =>
        {
            var encoder = Get<IGpuCommandEncoder>(args[0]);
            var buffer = encoder.Finish(Str(args[1]));
            encoder.Dispose();
            return Handle(buffer);
        });
        Do("rpSetPipeline", args => Get<IGpuRenderPassEncoder>(args[0]).SetPipeline(Get<IGpuRenderPipeline>(args[1])));
        Do("rpSetBindGroup", args => Get<IGpuRenderPassEncoder>(args[0]).SetBindGroup(UInt(args[1]),
            args[2] is null ? null : Get<IGpuBindGroup>(args[2]), [.. Items(args[3]).Select(v => UInt(v))]));
        Do("rpSetVertexBuffer", args => Get<IGpuRenderPassEncoder>(args[0]).SetVertexBuffer(UInt(args[1]),
            args[2] is null ? null : Get<IGpuBuffer>(args[2]), ULong(args[3]), args[4] is Undefined ? null : ULong(args[4])));
        Do("rpSetIndexBuffer", args => Get<IGpuRenderPassEncoder>(args[0]).SetIndexBuffer(Get<IGpuBuffer>(args[1]),
            Operations.ToString(args[2]), ULong(args[3]), args[4] is Undefined ? null : ULong(args[4])));
        Do("rpSetViewport", args => Get<IGpuRenderPassEncoder>(args[0]).SetViewport((float)Num(args[1]), (float)Num(args[2]),
            (float)Num(args[3]), (float)Num(args[4]), (float)Num(args[5]), (float)Num(args[6])));
        Do("rpSetScissorRect", args => Get<IGpuRenderPassEncoder>(args[0]).SetScissorRect(UInt(args[1]), UInt(args[2]), UInt(args[3]),
            UInt(args[4])));
        Do("rpSetBlendConstant", args => Get<IGpuRenderPassEncoder>(args[0]).SetBlendConstant(Color(args[1])));
        Do("rpDraw", args => Get<IGpuRenderPassEncoder>(args[0]).Draw(UInt(args[1]), UInt(args[2], 1), UInt(args[3]), UInt(args[4])));
        Do("rpDrawIndexed", args => Get<IGpuRenderPassEncoder>(args[0]).DrawIndexed(UInt(args[1]), UInt(args[2], 1), UInt(args[3]),
            (int)Num(args[4], 0), UInt(args[5])));
        Do("rpEnd", args => Get<IGpuRenderPassEncoder>(args[0]).End());
        Do("cpSetPipeline", args => Get<IGpuComputePassEncoder>(args[0]).SetPipeline(Get<IGpuComputePipeline>(args[1])));
        Do("cpSetBindGroup", args => Get<IGpuComputePassEncoder>(args[0]).SetBindGroup(UInt(args[1]),
            args[2] is null ? null : Get<IGpuBindGroup>(args[2]), [.. Items(args[3]).Select(v => UInt(v))]));
        Do("cpDispatch", args => Get<IGpuComputePassEncoder>(args[0]).DispatchWorkgroups(UInt(args[1]), UInt(args[2], 1), UInt(args[3], 1)));
        Do("cpEnd", args => Get<IGpuComputePassEncoder>(args[0]).End());

        // ---- GPUQueue ----
        Do("queueSubmit", args => Get<IGpuDevice>(args[0]).Queue.Submit([.. Items(args[1]).Select(Get<IGpuCommandBuffer>)]));
        Do("queueWriteBuffer", args => Get<IGpuDevice>(args[0]).Queue.WriteBuffer(Get<IGpuBuffer>(args[1]), ULong(args[2]), Bytes(args[3])));
        Do("queueWriteTexture", args => Get<IGpuDevice>(args[0]).Queue.WriteTexture(CopyTexture(args[1]), Bytes(args[2]),
            Layout(args[3]), Extent(args[4])));
        Do("queueIdle", args => Get<IGpuDevice>(args[0]).Queue.WaitIdle());

        // ---- GPUCanvasContext ----
        Set("canvasContext", args => _host.GetGpuCanvas(Canvas(args[0])) is { } context ? Handle(context) : null!);
        Do("configure", args => Get<IGpuCanvasContext>(args[0]).Configure(Get<IGpuDevice>(args[1]), Operations.ToString(args[2]),
            UInt(args[3]), Operations.ToString(args[4])));
        Do("unconfigure", args => Get<IGpuCanvasContext>(args[0]).Unconfigure());
        Set("currentTexture", args =>
        {
            // Through the host, which gives the context the canvas's current size first (width or height may have changed).
            var canvas = Canvas(args[0]);
            var context = _host.GetGpuCanvas(canvas) ?? Get<IGpuCanvasContext>(args[1]);
            var texture = context.GetCurrentTexture();
            _host.GpuCanvasDrawn(canvas);
            return Handle(texture);
        });

        realm.RunBindingScript(GpuScript.Source, GpuScript.SourceUrl, [native]);
    }

    /// <summary>Releases the realm's devices and adapters (devices first); called when the realm is disposed.</summary>
    public void Dispose()
    {
        _disposed = true;
        foreach (var owned in Enumerable.Reverse(_owned))
        {
            owned.Dispose();
        }

        _owned.Clear();
    }

    private T Own<T>(T value) where T : IDisposable
    {
        _owned.Add(value);
        return value;
    }

    private object Call(Func<object[], object> body, object[] args)
    {
        try
        {
            return Result(body(args));
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or InvalidCastException or OverflowException)
        {
            // A descriptor the contract refuses (an unknown enum value, a missing member) is a TypeError, as in the IDL binding;
            // an operation in the wrong state is an OperationError.
            if (e is InvalidOperationException)
            {
                throw new JsThrow(_realm.MakeError("Error", e.Message));
            }

            throw Operations.TypeError(e.Message);
        }
    }

    private object Handle(object value)
    {
        if (_handles.TryGetValue(value, out var existing))
        {
            return existing;
        }

        var handle = new JsObject(_realm.ObjectPrototype);
        _objects.AddOrUpdate(handle, value);
        _handles.AddOrUpdate(value, handle);
        return handle;
    }

    private T Get<T>(object handle) where T : class =>
        handle is JsObject instance && _objects.TryGetValue(instance, out var value) && value is T typed
            ? typed
            : throw new ArgumentException($"The argument is not a {typeof(T).Name[1..]}.");

    private Element Canvas(object value) =>
        value is HostObject { Target: Element element } wrapper && wrapper.Bindings == _dom
            ? element
            : throw new ArgumentException("The argument is not a canvas element.");

    private JsObject Limits(IReadOnlyDictionary<string, double> limits)
    {
        var result = new JsObject(_realm.ObjectPrototype);
        foreach (var (name, value) in limits)
        {
            result.DefineOwn(name, new PropertySlot(value, PropertyFlags.All));
        }

        return result;
    }

    private static object P(object value, string name) => value is JsObject instance ? Operations.Get(instance, name) : Undefined.Value;

    private static IEnumerable<object> Items(object value)
    {
        if (value is not JsObject array)
        {
            yield break;
        }

        var length = (uint)Operations.ToNumber(Operations.Get(array, "length"));
        for (uint i = 0; i < length; i++)
        {
            yield return Operations.Get(array, i.ToString(CultureInfo.InvariantCulture));
        }
    }

    private static string? Str(object value) => value is Undefined || value is null ? null : Operations.ToString(value);

    private static double Num(object value, double fallback = 0) => value is Undefined ? fallback : Operations.ToNumber(value);

    private static uint UInt(object value, uint fallback = 0) => value is Undefined ? fallback : (uint)Operations.ToNumber(value);

    private static ulong ULong(object value) => value is Undefined ? 0 : (ulong)Operations.ToNumber(value);

    // GPUExtent3D: [w, h, d] or { width, height, depthOrArrayLayers }.
    private static GpuExtent3D Extent(object value) => value is JsArray
        ? new GpuExtent3D(UInt(P(value, "0")), UInt(P(value, "1"), 1), UInt(P(value, "2"), 1))
        : new GpuExtent3D(UInt(P(value, "width")), UInt(P(value, "height"), 1), UInt(P(value, "depthOrArrayLayers"), 1));

    // GPUColor: [r, g, b, a] or { r, g, b, a }.
    private static GpuColor Color(object value) => value is JsArray
        ? new GpuColor(Num(P(value, "0")), Num(P(value, "1")), Num(P(value, "2")), Num(P(value, "3")))
        : new GpuColor(Num(P(value, "r")), Num(P(value, "g")), Num(P(value, "b")), Num(P(value, "a")));

    private static GpuTextureDataLayout Layout(object value) =>
        new(ULong(P(value, "offset")), UInt(P(value, "bytesPerRow")), UInt(P(value, "rowsPerImage")));

    private GpuImageCopyTexture CopyTexture(object value)
    {
        var origin = P(value, "origin");
        return new GpuImageCopyTexture(Get<IGpuTexture>(P(value, "texture")), UInt(P(value, "mipLevel")),
            origin is JsArray ? UInt(P(origin, "0")) : UInt(P(origin, "x")),
            origin is JsArray ? UInt(P(origin, "1")) : UInt(P(origin, "y")),
            origin is JsArray ? UInt(P(origin, "2")) : UInt(P(origin, "z")),
            Str(P(value, "aspect")) ?? "all");
    }

    private GpuImageCopyBuffer CopyBuffer(object value) => new(Get<IGpuBuffer>(P(value, "buffer")), Layout(value));

    private static GpuBindGroupLayoutEntry LayoutEntry(object entry)
    {
        object buffer = P(entry, "buffer"), sampler = P(entry, "sampler"), texture = P(entry, "texture"), storage = P(entry, "storageTexture");
        return new GpuBindGroupLayoutEntry(UInt(P(entry, "binding")), UInt(P(entry, "visibility")))
        {
            BufferType = buffer is JsObject ? Str(P(buffer, "type")) ?? "uniform" : null,
            HasDynamicOffset = buffer is JsObject && Operations.ToBoolean(P(buffer, "hasDynamicOffset")),
            MinBindingSize = buffer is JsObject ? ULong(P(buffer, "minBindingSize")) : 0,
            SamplerType = sampler is JsObject ? Str(P(sampler, "type")) ?? "filtering" : null,
            TextureSampleType = texture is JsObject ? Str(P(texture, "sampleType")) ?? "float" : null,
            Multisampled = texture is JsObject && Operations.ToBoolean(P(texture, "multisampled")),
            ViewDimension = Str(P(texture is JsObject ? texture : storage, "viewDimension")) ?? "2d",
            StorageTextureAccess = storage is JsObject ? Str(P(storage, "access")) ?? "write-only" : null,
            StorageTextureFormat = storage is JsObject ? Str(P(storage, "format")) : null,
        };
    }

    // { binding, sampler } , { binding, textureView } or { binding, resource: { buffer, offset, size } }: the JavaScript half
    // names the kind, as one backend object may stand for several kinds.
    private GpuBindGroupEntry GroupEntry(object entry)
    {
        var binding = UInt(P(entry, "binding"));
        if (P(entry, "sampler") is JsObject sampler)
        {
            return new GpuBindGroupEntry(binding) { Sampler = Get<IGpuSampler>(sampler) };
        }

        if (P(entry, "textureView") is JsObject view)
        {
            return new GpuBindGroupEntry(binding) { TextureView = Get<IGpuTextureView>(view) };
        }

        var resource = P(entry, "resource");
        return new GpuBindGroupEntry(binding)
        {
            Buffer = Get<IGpuBuffer>(P(resource, "buffer")),
            Offset = ULong(P(resource, "offset")),
            Size = P(resource, "size") is Undefined ? null : ULong(P(resource, "size")),
        };
    }

    private GpuRenderPipelineDescriptor RenderPipeline(object d)
    {
        var vertex = P(d, "vertex");
        var descriptor = new GpuRenderPipelineDescriptor(P(d, "layout") is null ? null : Get<IGpuPipelineLayout>(P(d, "layout")),
            new GpuVertexState(Get<IGpuShaderModule>(P(vertex, "module")), Str(P(vertex, "entryPoint")),
                [.. Items(P(vertex, "buffers")).Select(b => b is null || b is Undefined ? null : new GpuVertexBufferLayout(ULong(P(b, "arrayStride")),
                    Str(P(b, "stepMode")) ?? "vertex",
                    [.. Items(P(b, "attributes")).Select(a => new GpuVertexAttribute(Operations.ToString(P(a, "format")), ULong(P(a, "offset")),
                        UInt(P(a, "shaderLocation"))))]))]))
        {
            Label = Str(P(d, "label")),
        };
        if (P(d, "fragment") is JsObject fragment)
        {
            descriptor = descriptor with
            {
                Fragment = new GpuFragmentState(Get<IGpuShaderModule>(P(fragment, "module")), Str(P(fragment, "entryPoint")),
                    [.. Items(P(fragment, "targets")).Select(t => t is null || t is Undefined ? null : new GpuColorTargetState(
                        Operations.ToString(P(t, "format")),
                        P(t, "blend") is JsObject blend ? new GpuBlendState(Blend(P(blend, "color")), Blend(P(blend, "alpha"))) : null,
                        UInt(P(t, "writeMask"), 0xF)))]),
            };
        }

        if (P(d, "primitive") is JsObject primitive)
        {
            descriptor = descriptor with
            {
                Primitive = new GpuPrimitiveState(Str(P(primitive, "topology")) ?? "triangle-list", Str(P(primitive, "stripIndexFormat")),
                    Str(P(primitive, "frontFace")) ?? "ccw", Str(P(primitive, "cullMode")) ?? "none"),
            };
        }

        if (P(d, "depthStencil") is JsObject depth)
        {
            descriptor = descriptor with
            {
                DepthStencil = new GpuDepthStencilState(Operations.ToString(P(depth, "format")),
                    Operations.ToBoolean(P(depth, "depthWriteEnabled")), Str(P(depth, "depthCompare")) ?? "always"),
            };
        }

        if (P(d, "multisample") is JsObject multisample)
        {
            descriptor = descriptor with
            {
                Multisample = new GpuMultisampleState(UInt(P(multisample, "count"), 1), UInt(P(multisample, "mask"), 0xFFFFFFFF),
                    Operations.ToBoolean(P(multisample, "alphaToCoverageEnabled"))),
            };
        }

        return descriptor;
    }

    private static GpuBlendComponent Blend(object value) =>
        new(Str(P(value, "operation")) ?? "add", Str(P(value, "srcFactor")) ?? "one", Str(P(value, "dstFactor")) ?? "zero");

    private GpuRenderPassDescriptor RenderPass(object d)
    {
        var colors = Items(P(d, "colorAttachments")).Select(c => c is null || c is Undefined ? null : new GpuRenderPassColorAttachment(
            Get<IGpuTextureView>(P(c, "view")), P(c, "clearValue") is Undefined ? default : Color(P(c, "clearValue")),
            Operations.ToString(P(c, "loadOp")), Operations.ToString(P(c, "storeOp")))
        {
            ResolveTarget = P(c, "resolveTarget") is Undefined || P(c, "resolveTarget") is null ? null : Get<IGpuTextureView>(P(c, "resolveTarget")),
        }).ToList();
        GpuRenderPassDepthStencilAttachment? depth = null;
        if (P(d, "depthStencilAttachment") is JsObject ds)
        {
            depth = new GpuRenderPassDepthStencilAttachment(Get<IGpuTextureView>(P(ds, "view")), (float)Num(P(ds, "depthClearValue")),
                Str(P(ds, "depthLoadOp")), Str(P(ds, "depthStoreOp")), Operations.ToBoolean(P(ds, "depthReadOnly")));
        }

        return new GpuRenderPassDescriptor(colors, depth, Str(P(d, "label")));
    }

    // The natives take at most a handful of arguments; a missing one reads as undefined.
    private static object[] Pad(object[] args)
    {
        if (args.Length >= 8)
        {
            return args;
        }

        var padded = new object[8];
        Array.Fill(padded, Undefined.Value);
        args.CopyTo(padded, 0);
        return padded;
    }

    // A value of the script: numbers as doubles.
    private static object Result(object? value) => value switch
    {
        null => null!,
        int i => (double)i,
        uint u => (double)u,
        long l => (double)l,
        ulong l => (double)l,
        float f => (double)f,
        _ => value,
    };

    private object List(object?[] items) => Runtime.CreateArray([.. items.Select(Result)]);

    private JsArrayBuffer Buffer(byte[] bytes)
    {
        var buffer = new JsArrayBuffer(_realm.ArrayBufferPrototype, 0, null) { Data = bytes };
        buffer.ByteLength = bytes.Length;
        return buffer;
    }

    /// <summary>The bytes a typed array (or an ArrayBuffer) shows, copied.</summary>
    private static byte[] Bytes(object value) => value switch
    {
        JsTypedArray view => view.Buffer.Data.AsSpan(view.ByteOffset, view.Length * view.ElementSize).ToArray(),
        JsArrayBuffer buffer => buffer.Data.AsSpan(0, buffer.ByteLength).ToArray(),
        _ => [],
    };
}
