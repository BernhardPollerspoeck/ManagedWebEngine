using System.Globalization;
using System.Runtime.CompilerServices;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Interop;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Script.Bindings;
using ManagedWebEngine.Gpu;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>
/// WebGPU in a realm with a document (#1219): navigator.gpu, GPUAdapter, GPUDevice and the GPU* object interfaces, error
/// scopes, uncapturederror and device.lost, and canvas.getContext('webgpu'). The interfaces, their promises and the
/// descriptor defaults are written in JavaScript (<see cref="Source"/>); this class passes the calls through to the host's
/// <see cref="IGpu"/>. GPU objects cross as opaque handle objects, descriptors as plain objects with handles in them.
/// </summary>
internal sealed partial class GpuBindings : IDisposable
{
    /// <summary>The script URL of the WebGPU interfaces' JavaScript; never a page position.</summary>
    public const string SourceUrl = GpuScript.SourceUrl;

    private const string Source = GpuScript.Source;

    private readonly Engine _engine;
    private readonly IScriptHost _host;

    // Contract objects behind opaque handle objects of the script, and the one handle of each object.
    private readonly ConditionalWeakTable<ObjectInstance, object> _objects = new();
    private readonly ConditionalWeakTable<object, ObjectInstance> _handles = new();

    // The adapters and devices of this realm: released with the realm, so a page's GPU memory goes when the page goes.
    private readonly List<IDisposable> _owned = [];
    private bool _disposed;

    public GpuBindings(Engine engine, IScriptHost host)
    {
        _engine = engine;
        _host = host;

        var native = new JsObject(engine);
        void Set(string name, Func<JsValue[], JsValue> body) => native.Set(name, new ClrFunction(engine, name, (_, args) => Call(body, args)));
        void Do(string name, Action<JsValue[]> body) => Set(name, args =>
        {
            body(args);
            return JsValue.Undefined;
        });

        // ---- GPU, GPUAdapter ----
        Set("preferredFormat", _ => _host.Gpu?.PreferredCanvasFormat ?? "bgra8unorm");
        Set("requestAdapter", args => _host.Gpu?.RequestAdapter(new GpuRequestAdapterOptions(Str(args[0]), TypeConverter.ToBoolean(args[1])))
            is { } adapter ? Handle(Own(adapter)) : JsValue.Null);
        Set("adapterInfo", args =>
        {
            var adapter = Get<IGpuAdapter>(args[0]);
            var info = adapter.Info;
            return new JsArray(_engine, [info.Vendor, info.Architecture, info.Device, info.Description, adapter.IsFallbackAdapter]);
        });
        Set("adapterLimits", args => Limits(Get<IGpuAdapter>(args[0]).Limits));
        Set("requestDevice", args => Handle(Own(Get<IGpuAdapter>(args[0]).RequestDevice(Str(args[1])))));

        // ---- GPUDevice ----
        Set("deviceLimits", args => Limits(Get<IGpuDevice>(args[0]).Limits));
        Do("deviceListen", args =>
        {
            var device = Get<IGpuDevice>(args[0]);
            JsValue onError = args[1], onLost = args[2];
            // Not into a realm that is going away (releasing its devices loses them).
            device.UncapturedError += error =>
            {
                if (!_disposed)
                {
                    _engine.Call(onError, error.Type, error.Message);
                }
            };
            // A device lost from outside a script (its GPU process ended, #1222) resolves device.lost in a task of its own, so the
            // promise's reactions run at that task's microtask checkpoint.
            device.Lost += (reason, message) =>
            {
                if (!_disposed)
                {
                    _host.SetTimer(new JintRealm.JintCallback(onLost, [reason, message], null), 0, repeat: false);
                }
            };
        });
        Do("deviceDestroy", args => Get<IGpuDevice>(args[0]).Destroy());
        Do("pushErrorScope", args => Get<IGpuDevice>(args[0]).PushErrorScope(TypeConverter.ToString(args[1])));
        Set("popErrorScope", args => Get<IGpuDevice>(args[0]).PopErrorScope() is { } error
            ? new JsArray(_engine, [error.Type, error.Message])
            : JsValue.Null);
        Set("createBuffer", args => Handle(Get<IGpuDevice>(args[0]).CreateBuffer(new GpuBufferDescriptor(ULong(args[1]), UInt(args[2]),
            TypeConverter.ToBoolean(args[3]), Str(args[4])))));
        Set("createTexture", args =>
        {
            var d = args[1];
            return Handle(Get<IGpuDevice>(args[0]).CreateTexture(new GpuTextureDescriptor(Extent(P(d, "size")),
                TypeConverter.ToString(P(d, "format")), UInt(P(d, "usage")), Str(P(d, "dimension")) ?? "2d", UInt(P(d, "mipLevelCount"), 1),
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
        Set("createShaderModule", args => Handle(Get<IGpuDevice>(args[0]).CreateShaderModule(TypeConverter.ToString(args[1]), Str(args[2]))));
        Set("createBindGroupLayout", args => Handle(Get<IGpuDevice>(args[0]).CreateBindGroupLayout(
            [.. Items(args[1]).Select(LayoutEntry)], Str(args[2]))));
        Set("createPipelineLayout", args => Handle(Get<IGpuDevice>(args[0]).CreatePipelineLayout(
            [.. Items(args[1]).Select(Get<IGpuBindGroupLayout>)], Str(args[2]))));
        Set("createBindGroup", args => Handle(Get<IGpuDevice>(args[0]).CreateBindGroup(Get<IGpuBindGroupLayout>(args[1]),
            [.. Items(args[2]).Select(GroupEntry)], Str(args[3]))));
        Set("createRenderPipeline", args => Handle(Get<IGpuDevice>(args[0]).CreateRenderPipeline(RenderPipeline(args[1]))));
        Set("createComputePipeline", args => Handle(Get<IGpuDevice>(args[0]).CreateComputePipeline(new GpuComputePipelineDescriptor(
            args[1].IsNull() ? null : Get<IGpuPipelineLayout>(args[1]), Get<IGpuShaderModule>(args[2]), Str(args[3]), Str(args[4])))));
        Set("bindGroupLayoutOf", args => _objects.TryGetValue((ObjectInstance)args[0], out var pipeline) && pipeline is IGpuRenderPipeline render
            ? Handle(render.GetBindGroupLayout(UInt(args[1])))
            : Handle(Get<IGpuComputePipeline>(args[0]).GetBindGroupLayout(UInt(args[1]))));
        Set("createCommandEncoder", args => Handle(Get<IGpuDevice>(args[0]).CreateCommandEncoder(Str(args[1]))));

        // ---- GPUBuffer, GPUTexture ----
        Set("bufferMap", args => Get<IGpuBuffer>(args[0]).Map(UInt(args[1]), ULong(args[2]), ULong(args[3])));
        Set("bufferRead", args => _engine.Intrinsics.ArrayBuffer.Construct(Get<IGpuBuffer>(args[0]).ReadMapped(ULong(args[1]), ULong(args[2]))));
        Do("bufferWrite", args => Get<IGpuBuffer>(args[0]).WriteMapped(ULong(args[1]), args[2].AsUint8Array()));
        Do("bufferUnmap", args => Get<IGpuBuffer>(args[0]).Unmap());
        Do("bufferDestroy", args => Get<IGpuBuffer>(args[0]).Destroy());
        Set("textureView", args =>
        {
            var d = args[1];
            var texture = Get<IGpuTexture>(args[0]);
            return Handle(d.IsUndefined() || d.IsNull()
                ? texture.CreateView()
                : texture.CreateView(new GpuTextureViewDescriptor(Str(P(d, "format")), Str(P(d, "dimension")), UInt(P(d, "baseMipLevel")),
                    P(d, "mipLevelCount").IsUndefined() ? null : UInt(P(d, "mipLevelCount")), UInt(P(d, "baseArrayLayer")),
                    P(d, "arrayLayerCount").IsUndefined() ? null : UInt(P(d, "arrayLayerCount")), Str(P(d, "aspect")) ?? "all",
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
            args[2].IsNull() ? null : Get<IGpuBindGroup>(args[2]), [.. Items(args[3]).Select(v => UInt(v))]));
        Do("rpSetVertexBuffer", args => Get<IGpuRenderPassEncoder>(args[0]).SetVertexBuffer(UInt(args[1]),
            args[2].IsNull() ? null : Get<IGpuBuffer>(args[2]), ULong(args[3]), args[4].IsUndefined() ? null : ULong(args[4])));
        Do("rpSetIndexBuffer", args => Get<IGpuRenderPassEncoder>(args[0]).SetIndexBuffer(Get<IGpuBuffer>(args[1]),
            TypeConverter.ToString(args[2]), ULong(args[3]), args[4].IsUndefined() ? null : ULong(args[4])));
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
            args[2].IsNull() ? null : Get<IGpuBindGroup>(args[2]), [.. Items(args[3]).Select(v => UInt(v))]));
        Do("cpDispatch", args => Get<IGpuComputePassEncoder>(args[0]).DispatchWorkgroups(UInt(args[1]), UInt(args[2], 1), UInt(args[3], 1)));
        Do("cpEnd", args => Get<IGpuComputePassEncoder>(args[0]).End());

        // ---- GPUQueue ----
        Do("queueSubmit", args => Get<IGpuDevice>(args[0]).Queue.Submit([.. Items(args[1]).Select(Get<IGpuCommandBuffer>)]));
        Do("queueWriteBuffer", args => Get<IGpuDevice>(args[0]).Queue.WriteBuffer(Get<IGpuBuffer>(args[1]), ULong(args[2]), args[3].AsUint8Array()));
        Do("queueWriteTexture", args => Get<IGpuDevice>(args[0]).Queue.WriteTexture(CopyTexture(args[1]), args[2].AsUint8Array(),
            Layout(args[3]), Extent(args[4])));
        Do("queueIdle", args => Get<IGpuDevice>(args[0]).Queue.WaitIdle());

        // ---- GPUCanvasContext ----
        Set("canvasContext", args => _host.GetGpuCanvas(Canvas(args[0])) is { } context ? Handle(context) : JsValue.Null);
        Do("configure", args => Get<IGpuCanvasContext>(args[0]).Configure(Get<IGpuDevice>(args[1]), TypeConverter.ToString(args[2]),
            UInt(args[3]), TypeConverter.ToString(args[4])));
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

        var install = engine.Evaluate(Prepared);
        engine.Call(install, native);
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

    private JsValue Call(Func<JsValue[], JsValue> body, JsValue[] args)
    {
        try
        {
            return body(args);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or InvalidCastException or OverflowException)
        {
            // A descriptor the contract refuses (an unknown enum value, a missing member) is a TypeError, as in the IDL binding;
            // an operation in the wrong state is an OperationError.
            if (e is InvalidOperationException)
            {
                throw new JavaScriptException(_engine.Intrinsics.Error, e.Message);
            }

            throw new JavaScriptException(_engine.Intrinsics.TypeError, e.Message);
        }
    }

    private JsValue Handle(object value)
    {
        if (_handles.TryGetValue(value, out var existing))
        {
            return existing;
        }

        var handle = new JsObject(_engine);
        _objects.AddOrUpdate(handle, value);
        _handles.AddOrUpdate(value, handle);
        return handle;
    }

    private T Get<T>(JsValue handle) where T : class =>
        handle is ObjectInstance instance && _objects.TryGetValue(instance, out var value) && value is T typed
            ? typed
            : throw new ArgumentException($"The argument is not a {typeof(T).Name[1..]}.");

    private static Element Canvas(JsValue value) =>
        value is NodeWrapper { Node: Element element } ? element : throw new ArgumentException("The argument is not a canvas element.");

    private JsObject Limits(IReadOnlyDictionary<string, double> limits)
    {
        var result = new JsObject(_engine);
        foreach (var (name, value) in limits)
        {
            result.Set(name, value);
        }

        return result;
    }

    private static JsValue P(JsValue value, string name) => value is ObjectInstance instance ? instance.Get(name) : JsValue.Undefined;

    private static IEnumerable<JsValue> Items(JsValue value)
    {
        if (value is not ObjectInstance array)
        {
            yield break;
        }

        var length = (uint)TypeConverter.ToLength(array.Get("length"));
        for (uint i = 0; i < length; i++)
        {
            yield return array.Get(i.ToString(CultureInfo.InvariantCulture));
        }
    }

    private static string? Str(JsValue value) => value.IsUndefined() || value.IsNull() ? null : TypeConverter.ToString(value);

    private static double Num(JsValue value, double fallback = 0) => value.IsUndefined() ? fallback : TypeConverter.ToNumber(value);

    private static uint UInt(JsValue value, uint fallback = 0) => value.IsUndefined() ? fallback : (uint)TypeConverter.ToNumber(value);

    private static ulong ULong(JsValue value) => value.IsUndefined() ? 0 : (ulong)TypeConverter.ToNumber(value);

    // GPUExtent3D: [w, h, d] or { width, height, depthOrArrayLayers }.
    private static GpuExtent3D Extent(JsValue value) => value is JsArray
        ? new GpuExtent3D(UInt(P(value, "0")), UInt(P(value, "1"), 1), UInt(P(value, "2"), 1))
        : new GpuExtent3D(UInt(P(value, "width")), UInt(P(value, "height"), 1), UInt(P(value, "depthOrArrayLayers"), 1));

    // GPUColor: [r, g, b, a] or { r, g, b, a }.
    private static GpuColor Color(JsValue value) => value is JsArray
        ? new GpuColor(Num(P(value, "0")), Num(P(value, "1")), Num(P(value, "2")), Num(P(value, "3")))
        : new GpuColor(Num(P(value, "r")), Num(P(value, "g")), Num(P(value, "b")), Num(P(value, "a")));

    private static GpuTextureDataLayout Layout(JsValue value) =>
        new(ULong(P(value, "offset")), UInt(P(value, "bytesPerRow")), UInt(P(value, "rowsPerImage")));

    private GpuImageCopyTexture CopyTexture(JsValue value)
    {
        var origin = P(value, "origin");
        return new GpuImageCopyTexture(Get<IGpuTexture>(P(value, "texture")), UInt(P(value, "mipLevel")),
            origin is JsArray ? UInt(P(origin, "0")) : UInt(P(origin, "x")),
            origin is JsArray ? UInt(P(origin, "1")) : UInt(P(origin, "y")),
            origin is JsArray ? UInt(P(origin, "2")) : UInt(P(origin, "z")),
            Str(P(value, "aspect")) ?? "all");
    }

    private GpuImageCopyBuffer CopyBuffer(JsValue value) => new(Get<IGpuBuffer>(P(value, "buffer")), Layout(value));

    private static GpuBindGroupLayoutEntry LayoutEntry(JsValue entry)
    {
        JsValue buffer = P(entry, "buffer"), sampler = P(entry, "sampler"), texture = P(entry, "texture"), storage = P(entry, "storageTexture");
        return new GpuBindGroupLayoutEntry(UInt(P(entry, "binding")), UInt(P(entry, "visibility")))
        {
            BufferType = buffer.IsObject() ? Str(P(buffer, "type")) ?? "uniform" : null,
            HasDynamicOffset = buffer.IsObject() && TypeConverter.ToBoolean(P(buffer, "hasDynamicOffset")),
            MinBindingSize = buffer.IsObject() ? ULong(P(buffer, "minBindingSize")) : 0,
            SamplerType = sampler.IsObject() ? Str(P(sampler, "type")) ?? "filtering" : null,
            TextureSampleType = texture.IsObject() ? Str(P(texture, "sampleType")) ?? "float" : null,
            Multisampled = texture.IsObject() && TypeConverter.ToBoolean(P(texture, "multisampled")),
            ViewDimension = Str(P(texture.IsObject() ? texture : storage, "viewDimension")) ?? "2d",
            StorageTextureAccess = storage.IsObject() ? Str(P(storage, "access")) ?? "write-only" : null,
            StorageTextureFormat = storage.IsObject() ? Str(P(storage, "format")) : null,
        };
    }

    // { binding, sampler } , { binding, textureView } or { binding, resource: { buffer, offset, size } }: the JavaScript half
    // names the kind, as one backend object may stand for several kinds.
    private GpuBindGroupEntry GroupEntry(JsValue entry)
    {
        var binding = UInt(P(entry, "binding"));
        if (P(entry, "sampler") is ObjectInstance sampler)
        {
            return new GpuBindGroupEntry(binding) { Sampler = Get<IGpuSampler>(sampler) };
        }

        if (P(entry, "textureView") is ObjectInstance view)
        {
            return new GpuBindGroupEntry(binding) { TextureView = Get<IGpuTextureView>(view) };
        }

        var resource = P(entry, "resource");
        return new GpuBindGroupEntry(binding)
        {
            Buffer = Get<IGpuBuffer>(P(resource, "buffer")),
            Offset = ULong(P(resource, "offset")),
            Size = P(resource, "size").IsUndefined() ? null : ULong(P(resource, "size")),
        };
    }

    private GpuRenderPipelineDescriptor RenderPipeline(JsValue d)
    {
        var vertex = P(d, "vertex");
        var descriptor = new GpuRenderPipelineDescriptor(P(d, "layout").IsNull() ? null : Get<IGpuPipelineLayout>(P(d, "layout")),
            new GpuVertexState(Get<IGpuShaderModule>(P(vertex, "module")), Str(P(vertex, "entryPoint")),
                [.. Items(P(vertex, "buffers")).Select(b => b.IsNull() || b.IsUndefined() ? null : new GpuVertexBufferLayout(ULong(P(b, "arrayStride")),
                    Str(P(b, "stepMode")) ?? "vertex",
                    [.. Items(P(b, "attributes")).Select(a => new GpuVertexAttribute(TypeConverter.ToString(P(a, "format")), ULong(P(a, "offset")),
                        UInt(P(a, "shaderLocation"))))]))]))
        {
            Label = Str(P(d, "label")),
        };
        if (P(d, "fragment") is ObjectInstance fragment)
        {
            descriptor = descriptor with
            {
                Fragment = new GpuFragmentState(Get<IGpuShaderModule>(P(fragment, "module")), Str(P(fragment, "entryPoint")),
                    [.. Items(P(fragment, "targets")).Select(t => t.IsNull() || t.IsUndefined() ? null : new GpuColorTargetState(
                        TypeConverter.ToString(P(t, "format")),
                        P(t, "blend") is ObjectInstance blend ? new GpuBlendState(Blend(P(blend, "color")), Blend(P(blend, "alpha"))) : null,
                        UInt(P(t, "writeMask"), 0xF)))]),
            };
        }

        if (P(d, "primitive") is ObjectInstance primitive)
        {
            descriptor = descriptor with
            {
                Primitive = new GpuPrimitiveState(Str(P(primitive, "topology")) ?? "triangle-list", Str(P(primitive, "stripIndexFormat")),
                    Str(P(primitive, "frontFace")) ?? "ccw", Str(P(primitive, "cullMode")) ?? "none"),
            };
        }

        if (P(d, "depthStencil") is ObjectInstance depth)
        {
            descriptor = descriptor with
            {
                DepthStencil = new GpuDepthStencilState(TypeConverter.ToString(P(depth, "format")),
                    TypeConverter.ToBoolean(P(depth, "depthWriteEnabled")), Str(P(depth, "depthCompare")) ?? "always"),
            };
        }

        if (P(d, "multisample") is ObjectInstance multisample)
        {
            descriptor = descriptor with
            {
                Multisample = new GpuMultisampleState(UInt(P(multisample, "count"), 1), UInt(P(multisample, "mask"), 0xFFFFFFFF),
                    TypeConverter.ToBoolean(P(multisample, "alphaToCoverageEnabled"))),
            };
        }

        return descriptor;
    }

    private static GpuBlendComponent Blend(JsValue value) =>
        new(Str(P(value, "operation")) ?? "add", Str(P(value, "srcFactor")) ?? "one", Str(P(value, "dstFactor")) ?? "zero");

    private GpuRenderPassDescriptor RenderPass(JsValue d)
    {
        var colors = Items(P(d, "colorAttachments")).Select(c => c.IsNull() || c.IsUndefined() ? null : new GpuRenderPassColorAttachment(
            Get<IGpuTextureView>(P(c, "view")), P(c, "clearValue").IsUndefined() ? default : Color(P(c, "clearValue")),
            TypeConverter.ToString(P(c, "loadOp")), TypeConverter.ToString(P(c, "storeOp")))
        {
            ResolveTarget = P(c, "resolveTarget").IsUndefined() || P(c, "resolveTarget").IsNull() ? null : Get<IGpuTextureView>(P(c, "resolveTarget")),
        }).ToList();
        GpuRenderPassDepthStencilAttachment? depth = null;
        if (P(d, "depthStencilAttachment") is ObjectInstance ds)
        {
            depth = new GpuRenderPassDepthStencilAttachment(Get<IGpuTextureView>(P(ds, "view")), (float)Num(P(ds, "depthClearValue")),
                Str(P(ds, "depthLoadOp")), Str(P(ds, "depthStoreOp")), TypeConverter.ToBoolean(P(ds, "depthReadOnly")));
        }

        return new GpuRenderPassDescriptor(colors, depth, Str(P(d, "label")));
    }

    // Parsed once per process: every realm with a document evaluates the same script.
    private static readonly Prepared<Acornima.Ast.Script> Prepared = Engine.PrepareScript(Source, SourceUrl);
}
