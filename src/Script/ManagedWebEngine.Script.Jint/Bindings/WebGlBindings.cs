using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Interop;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Gpu;
using ManagedWebEngine.Script.Bindings;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>
/// WebGL 1 of a realm with a document (#1220): HTMLCanvasElement's getContext('webgl') and 'experimental-webgl',
/// WebGLRenderingContext with its methods and constants, the WebGL* object wrappers, WebGLActiveInfo,
/// WebGLShaderPrecisionFormat, WebGLContextEvent and the extensions. The interfaces are written in JavaScript
/// (<see cref="WebGlScript"/>, shared with the own engine Script.IL, #1577), which turns typed array arguments into bytes and a kind; this class calls the canvas's context
/// (<see cref="IScriptHost.GetWebGl"/>), whose validation layer checks every call.
/// </summary>
internal sealed partial class WebGlBindings
{
    /// <summary>The script URL of the WebGL interfaces' JavaScript; never a page position.</summary>
    public const string SourceUrl = WebGlScript.SourceUrl;

    private static readonly Prepared<Acornima.Ast.Script> Prepared = Engine.PrepareScript(WebGlScript.Source, SourceUrl);

    private readonly Engine _engine;
    private readonly IScriptHost _host;
    private readonly ConditionalWeakTable<IWebGlObject, ObjectInstance> _wrappers = new();
    private readonly ConditionalWeakTable<ObjectInstance, IWebGlObject> _objects = new();
    private readonly JsValue _wrap;

    public WebGlBindings(Engine engine, IScriptHost host)
    {
        _engine = engine;
        _host = host;
        var native = new JsObject(engine);
        void Def(string name, Func<IWebGlContext, JsValue[], JsValue> body) =>
            native.Set(name, new ClrFunction(engine, name, (_, args) =>
                Context(args[0]) is { } context ? body(context, args[1..]) : JsValue.Undefined));
        void Do(string name, Action<IWebGlContext, JsValue[]> body) => Def(name, (c, a) =>
        {
            body(c, a);
            return JsValue.Undefined;
        });
        void Draw(string name, Action<IWebGlContext, JsValue[]> body) => native.Set(name, new ClrFunction(engine, name, (_, args) =>
        {
            if (Context(args[0]) is { } context)
            {
                body(context, args[1..]);
                _host.CanvasDrawn(Canvas(args[0]));
            }

            return JsValue.Undefined;
        }));

        native.Set("create", new ClrFunction(engine, "create", (_, a) => _host.GetWebGl(Canvas(a[0]), new WebGlContextAttributes
        {
            Alpha = B(a[2]), Depth = B(a[3]), Stencil = B(a[4]), Antialias = B(a[5]), PremultipliedAlpha = B(a[6]),
            PreserveDrawingBuffer = B(a[7]),
        }, webgl2: B(a[1])) is not null));
        Def("size", (c, _) => new JsArray(engine, [c.Width, c.Height]));
        Def("attributes", (c, _) => new JsArray(engine,
        [
            c.Attributes.Alpha, c.Attributes.Depth, c.Attributes.Stencil, c.Attributes.Antialias, c.Attributes.PremultipliedAlpha,
            c.Attributes.PreserveDrawingBuffer,
        ]));
        Def("isContextLost", (c, _) => c.IsContextLost);
        Def("supportedExtensions", (c, _) => new JsArray(engine, [.. c.SupportedExtensions.Select(e => (JsValue)e)]));
        Def("enableExtension", (c, a) => c.EnableExtension(S(a[0])));
        Do("loseContext", (c, _) => c.LoseContext());
        Draw("restoreContext", (c, _) => c.RestoreContext());
        // A context lost from outside (its GPU process ended, #1222): the page hears it in a task of its own on the engine thread.
        Do("listenLost", (c, a) =>
        {
            var onLost = a[0];
            c.Lost += () => host.SetTimer(new JintRealm.JintCallback(onLost, [], null), 0, repeat: false);
        });
        Def("getError", (c, _) => c.GetError());
        Def("getParameter", (c, a) => Result(c.GetParameter(I(a[0]))));

        Do("activeTexture", (c, a) => c.ActiveTexture(I(a[0])));
        Do("blendColor", (c, a) => c.BlendColor(F(a[0]), F(a[1]), F(a[2]), F(a[3])));
        Do("blendEquation", (c, a) => c.BlendEquation(I(a[0])));
        Do("blendEquationSeparate", (c, a) => c.BlendEquationSeparate(I(a[0]), I(a[1])));
        Do("blendFunc", (c, a) => c.BlendFunc(I(a[0]), I(a[1])));
        Do("blendFuncSeparate", (c, a) => c.BlendFuncSeparate(I(a[0]), I(a[1]), I(a[2]), I(a[3])));
        Do("clearColor", (c, a) => c.ClearColor(F(a[0]), F(a[1]), F(a[2]), F(a[3])));
        Do("clearDepth", (c, a) => c.ClearDepth(F(a[0])));
        Do("clearStencil", (c, a) => c.ClearStencil(I(a[0])));
        Do("colorMask", (c, a) => c.ColorMask(B(a[0]), B(a[1]), B(a[2]), B(a[3])));
        Do("cullFace", (c, a) => c.CullFace(I(a[0])));
        Do("depthFunc", (c, a) => c.DepthFunc(I(a[0])));
        Do("depthMask", (c, a) => c.DepthMask(B(a[0])));
        Do("depthRange", (c, a) => c.DepthRange(F(a[0]), F(a[1])));
        Do("disable", (c, a) => c.Disable(I(a[0])));
        Do("enable", (c, a) => c.Enable(I(a[0])));
        Def("isEnabled", (c, a) => c.IsEnabled(I(a[0])));
        Do("frontFace", (c, a) => c.FrontFace(I(a[0])));
        Do("hint", (c, a) => c.Hint(I(a[0]), I(a[1])));
        Do("lineWidth", (c, a) => c.LineWidth(F(a[0])));
        Do("pixelStorei", (c, a) => c.PixelStorei(I(a[0]), a[1].IsBoolean() ? (B(a[1]) ? 1 : 0) : I(a[1])));
        Do("polygonOffset", (c, a) => c.PolygonOffset(F(a[0]), F(a[1])));
        Do("sampleCoverage", (c, a) => c.SampleCoverage(F(a[0]), B(a[1])));
        Do("scissor", (c, a) => c.Scissor(I(a[0]), I(a[1]), I(a[2]), I(a[3])));
        Do("stencilFunc", (c, a) => c.StencilFunc(I(a[0]), I(a[1]), (int)TypeConverter.ToUint32(a[2])));
        Do("stencilFuncSeparate", (c, a) => c.StencilFuncSeparate(I(a[0]), I(a[1]), I(a[2]), (int)TypeConverter.ToUint32(a[3])));
        Do("stencilMask", (c, a) => c.StencilMask((int)TypeConverter.ToUint32(a[0])));
        Do("stencilMaskSeparate", (c, a) => c.StencilMaskSeparate(I(a[0]), (int)TypeConverter.ToUint32(a[1])));
        Do("stencilOp", (c, a) => c.StencilOp(I(a[0]), I(a[1]), I(a[2])));
        Do("stencilOpSeparate", (c, a) => c.StencilOpSeparate(I(a[0]), I(a[1]), I(a[2]), I(a[3])));
        Do("viewport", (c, a) => c.Viewport(I(a[0]), I(a[1]), I(a[2]), I(a[3])));
        Do("flush", (c, _) => c.Flush());
        Do("finish", (c, _) => c.Finish());

        Draw("clear", (c, a) => c.Clear(I(a[0])));
        Draw("drawArrays", (c, a) => c.DrawArrays(I(a[0]), I(a[1]), I(a[2])));
        Draw("drawElements", (c, a) => c.DrawElements(I(a[0]), I(a[1]), I(a[2]), L(a[3])));
        Draw("drawArraysInstanced", (c, a) => c.DrawArraysInstanced(I(a[0]), I(a[1]), I(a[2]), I(a[3])));
        Draw("drawElementsInstanced", (c, a) => c.DrawElementsInstanced(I(a[0]), I(a[1]), I(a[2]), L(a[3]), I(a[4])));
        Do("vertexAttribDivisor", (c, a) => c.VertexAttribDivisor(I(a[0]), I(a[1])));
        Def("readPixels", (c, a) =>
        {
            // The view's own bytes go in, so the pixels outside the framebuffer keep what they were.
            var pixels = Bytes(a[6]);
            c.ReadPixels(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]), I(a[5]), pixels, Kind(a[7]));
            return engine.Intrinsics.Uint8Array.Construct(pixels);
        });

        Def("createBuffer", (c, _) => Wrap(c.CreateBuffer()));
        Def("createFramebuffer", (c, _) => Wrap(c.CreateFramebuffer()));
        Def("createProgram", (c, _) => Wrap(c.CreateProgram()));
        Def("createRenderbuffer", (c, _) => Wrap(c.CreateRenderbuffer()));
        Def("createShader", (c, a) => Wrap(c.CreateShader(I(a[0]))));
        Def("createTexture", (c, _) => Wrap(c.CreateTexture()));
        Do("delete", (c, a) => c.Delete(Obj(a[0])));
        Def("isObject", (c, a) => c.IsObject(Obj(a[0])));

        Do("bindBuffer", (c, a) => c.BindBuffer(I(a[0]), Obj(a[1])));
        Do("bufferDataSize", (c, a) => c.BufferData(I(a[0]), L(a[1]), I(a[2])));
        Do("bufferData", (c, a) => c.BufferData(I(a[0]), Bytes(a[1]), I(a[2])));
        Do("bufferSubData", (c, a) => c.BufferSubData(I(a[0]), L(a[1]), Bytes(a[2])));
        Def("getBufferParameter", (c, a) => Result(c.GetBufferParameter(I(a[0]), I(a[1]))));
        Do("bindFramebuffer", (c, a) => c.BindFramebuffer(I(a[0]), Obj(a[1])));
        Def("checkFramebufferStatus", (c, a) => c.CheckFramebufferStatus(I(a[0])));
        Do("framebufferRenderbuffer", (c, a) => c.FramebufferRenderbuffer(I(a[0]), I(a[1]), I(a[2]), Obj(a[3])));
        Do("framebufferTexture2D", (c, a) => c.FramebufferTexture2D(I(a[0]), I(a[1]), I(a[2]), Obj(a[3]), I(a[4])));
        Def("getFramebufferAttachmentParameter", (c, a) => Result(c.GetFramebufferAttachmentParameter(I(a[0]), I(a[1]), I(a[2]))));
        Do("bindRenderbuffer", (c, a) => c.BindRenderbuffer(I(a[0]), Obj(a[1])));
        Do("renderbufferStorage", (c, a) => c.RenderbufferStorage(I(a[0]), I(a[1]), I(a[2]), I(a[3])));
        Def("getRenderbufferParameter", (c, a) => Result(c.GetRenderbufferParameter(I(a[0]), I(a[1]))));

        Do("bindTexture", (c, a) => c.BindTexture(I(a[0]), Obj(a[1])));
        Do("texImage2D", (c, a) => c.TexImage2D(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]), I(a[5]), I(a[6]), I(a[7]),
            a[8].IsNull() ? [] : Bytes(a[8]), !a[8].IsNull(), Kind(a[9])));
        Do("texImageData", (c, a) => c.TexImage2D(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]),
            new WebGlPixels(I(a[6]), I(a[7]), a[5].AsUint8ClampedArray(), Premultiplied: false)));
        Do("texImageElement", (c, a) =>
        {
            if (Pixels(a[5]) is { } pixels)
            {
                c.TexImage2D(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]), pixels);
            }
        });
        Do("texSubImage2D", (c, a) => c.TexSubImage2D(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]), I(a[5]), I(a[6]), I(a[7]),
            Bytes(a[8]), Kind(a[9])));
        Do("texSubImageData", (c, a) => c.TexSubImage2D(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]), I(a[5]),
            new WebGlPixels(I(a[7]), I(a[8]), a[6].AsUint8ClampedArray(), Premultiplied: false)));
        Do("texSubImageElement", (c, a) =>
        {
            if (Pixels(a[6]) is { } pixels)
            {
                c.TexSubImage2D(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]), I(a[5]), pixels);
            }
        });
        Do("compressedTexImage2D", (c, a) => c.CompressedTexImage2D(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]), I(a[5]), Bytes(a[6])));
        Do("compressedTexSubImage2D", (c, a) => c.CompressedTexSubImage2D(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]), I(a[5]), I(a[6]),
            Bytes(a[7])));
        Do("copyTexImage2D", (c, a) => c.CopyTexImage2D(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]), I(a[5]), I(a[6]), I(a[7])));
        Do("copyTexSubImage2D", (c, a) => c.CopyTexSubImage2D(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]), I(a[5]), I(a[6]), I(a[7])));
        Do("generateMipmap", (c, a) => c.GenerateMipmap(I(a[0])));
        Do("texParameterf", (c, a) => c.TexParameterf(I(a[0]), I(a[1]), F(a[2])));
        Do("texParameteri", (c, a) => c.TexParameteri(I(a[0]), I(a[1]), I(a[2])));
        Def("getTexParameter", (c, a) => Result(c.GetTexParameter(I(a[0]), I(a[1]))));

        Do("shaderSource", (c, a) => c.ShaderSource(Obj(a[0]), S(a[1])));
        Do("compileShader", (c, a) => c.CompileShader(Obj(a[0])));
        Def("getShaderParameter", (c, a) => Result(c.GetShaderParameter(Obj(a[0]), I(a[1]))));
        Def("getShaderInfoLog", (c, a) => Result(c.GetShaderInfoLog(Obj(a[0]))));
        Def("getShaderSource", (c, a) => Result(c.GetShaderSource(Obj(a[0]))));
        Def("getShaderPrecisionFormat", (c, a) => c.GetShaderPrecisionFormat(I(a[0]), I(a[1])) is { } f
            ? new JsArray(engine, [f.RangeMin, f.RangeMax, f.Precision])
            : JsValue.Null);
        Do("attachShader", (c, a) => c.AttachShader(Obj(a[0]), Obj(a[1])));
        Do("detachShader", (c, a) => c.DetachShader(Obj(a[0]), Obj(a[1])));
        Def("getAttachedShaders", (c, a) => c.GetAttachedShaders(Obj(a[0])) is { } shaders
            ? new JsArray(engine, [.. shaders.Select(Wrap)])
            : JsValue.Null);
        Do("bindAttribLocation", (c, a) => c.BindAttribLocation(Obj(a[0]), I(a[1]), S(a[2])));
        Do("linkProgram", (c, a) => c.LinkProgram(Obj(a[0])));
        Do("validateProgram", (c, a) => c.ValidateProgram(Obj(a[0])));
        Do("useProgram", (c, a) => c.UseProgram(Obj(a[0])));
        Def("getProgramParameter", (c, a) => Result(c.GetProgramParameter(Obj(a[0]), I(a[1]))));
        Def("getProgramInfoLog", (c, a) => Result(c.GetProgramInfoLog(Obj(a[0]))));
        Def("getActiveAttrib", (c, a) => Info(c.GetActiveAttrib(Obj(a[0]), I(a[1]))));
        Def("getActiveUniform", (c, a) => Info(c.GetActiveUniform(Obj(a[0]), I(a[1]))));
        Def("getAttribLocation", (c, a) => c.GetAttribLocation(Obj(a[0]), S(a[1])));
        Def("getUniformLocation", (c, a) => Wrap(c.GetUniformLocation(Obj(a[0]), S(a[1]))));
        Def("getUniform", (c, a) => Result(c.GetUniform(Obj(a[0]), Obj(a[1]))));

        Do("uniformf", (c, a) => c.Uniformf(Obj(a[0]), I(a[1]), MemoryMarshal.Cast<byte, float>(Bytes(a[2]))));
        Do("uniformi", (c, a) => c.Uniformi(Obj(a[0]), I(a[1]), MemoryMarshal.Cast<byte, int>(Bytes(a[2]))));
        Do("uniformMatrix", (c, a) => c.UniformMatrix(Obj(a[0]), I(a[1]), B(a[2]), MemoryMarshal.Cast<byte, float>(Bytes(a[3]))));
        Do("enableVertexAttribArray", (c, a) => c.EnableVertexAttribArray(I(a[0])));
        Do("disableVertexAttribArray", (c, a) => c.DisableVertexAttribArray(I(a[0])));
        Do("vertexAttribf", (c, a) => c.VertexAttribf(I(a[0]), MemoryMarshal.Cast<byte, float>(Bytes(a[1]))));
        Do("vertexAttribPointer", (c, a) => c.VertexAttribPointer(I(a[0]), I(a[1]), I(a[2]), B(a[3]), I(a[4]), L(a[5])));
        Def("getVertexAttrib", (c, a) => Result(c.GetVertexAttrib(I(a[0]), I(a[1]))));
        Def("getVertexAttribOffset", (c, a) => c.GetVertexAttribOffset(I(a[0]), I(a[1])));

        DefineWebGl2(engine, native);
        var install = engine.Evaluate(Prepared);
        _wrap = engine.Call(install, native);
    }

    private static Element Canvas(JsValue value) =>
        value is NodeWrapper { Node: Element element } ? element : throw new InvalidOperationException("Not a canvas element.");

    // The canvas's context; it was created by getContext, so the host has it (resized to the canvas's current size).
    private IWebGlContext? Context(JsValue canvas) => _host.GetWebGl(Canvas(canvas), new WebGlContextAttributes());

    private JsValue Wrap(IWebGlObject? obj)
    {
        if (obj is null)
        {
            return JsValue.Null;
        }

        if (!_wrappers.TryGetValue(obj, out var wrapper))
        {
            wrapper = (ObjectInstance)_engine.Call(_wrap, obj.Kind.ToString());
            _wrappers.Add(obj, wrapper);
            _objects.Add(wrapper, obj);
        }

        return wrapper;
    }

    private IWebGlObject? Obj(JsValue value)
    {
        if (value.IsNull() || value.IsUndefined())
        {
            return null;
        }

        return value is ObjectInstance o && _objects.TryGetValue(o, out var obj)
            ? obj
            : throw new JavaScriptException(_engine.Intrinsics.TypeError, "parameter is not of the WebGL object type.");
    }

    private JsValue Info(WebGlActiveInfo? info) =>
        info is null ? JsValue.Null : new JsArray(_engine, [info.Size, info.Type, info.Name]);

    private JsValue Result(object? value) => value switch
    {
        null => JsValue.Null,
        bool b => b,
        int i => i,
        long l => l,
        float f => f,
        string s => s,
        uint u => (double)u,
        int[] ints => _engine.Intrinsics.Int32Array.Construct(ints),
        uint[] uints => _engine.Intrinsics.Uint32Array.Construct(uints),
        float[] floats => _engine.Intrinsics.Float32Array.Construct(floats),
        bool[] bools => new JsArray(_engine, [.. bools.Select(v => (JsValue)v)]),
        IWebGlObject obj => Wrap(obj),
        _ => JsValue.Undefined,
    };

    // An img or canvas element's pixels, RGBA premultiplied (the image cache keeps BGRA premultiplied).
    private WebGlPixels? Pixels(JsValue value)
    {
        if (value is not NodeWrapper { Node: Element element } || _host.GetCanvasImageSource(element) is not { } bitmap)
        {
            return null;
        }

        var source = bitmap.Pixels.Span;
        var rgba = new byte[bitmap.Width * bitmap.Height * 4];
        for (var y = 0; y < bitmap.Height; y++)
        {
            for (var x = 0; x < bitmap.Width; x++)
            {
                var s = y * bitmap.Stride + x * 4;
                var t = (y * bitmap.Width + x) * 4;
                rgba[t] = source[s + 2];
                rgba[t + 1] = source[s + 1];
                rgba[t + 2] = source[s];
                rgba[t + 3] = source[s + 3];
            }
        }

        return new WebGlPixels(bitmap.Width, bitmap.Height, rgba, Premultiplied: true);
    }

    private static byte[] Bytes(JsValue value) => value.AsUint8Array();

    private static WebGlArrayType Kind(JsValue value) =>
        Enum.TryParse<WebGlArrayType>(TypeConverter.ToString(value), out var kind) ? kind : WebGlArrayType.None;

    private static int I(JsValue value) => TypeConverter.ToInt32(value);

    private static long L(JsValue value)
    {
        var number = TypeConverter.ToNumber(value);
        return double.IsFinite(number) ? (long)Math.Truncate(number) : 0;
    }

    private static float F(JsValue value) => (float)TypeConverter.ToNumber(value);

    private static bool B(JsValue value) => TypeConverter.ToBoolean(value);

    private static string S(JsValue value) => TypeConverter.ToString(value);
}
