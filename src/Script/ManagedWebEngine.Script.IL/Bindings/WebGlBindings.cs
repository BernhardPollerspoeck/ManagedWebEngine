using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Gpu;
using ManagedWebEngine.Script.Bindings;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>
/// WebGL 1 and 2 of a realm with a document (#1220, #1221, #1577): the JavaScript of <see cref="WebGlScript"/>, the same Jint
/// runs (getContext('webgl', 'experimental-webgl', 'webgl2'), WebGLRenderingContext, WebGL2RenderingContext, the WebGL*
/// object wrappers, WebGLActiveInfo, WebGLShaderPrecisionFormat, WebGLContextEvent and the extensions), which turns typed
/// array arguments into bytes and a kind; this class calls the canvas's context (<see cref="IScriptHost.GetWebGl"/>), whose
/// validation layer checks every call. Engine thread only.
/// </summary>
internal sealed class WebGlBindings
{
    private readonly Realm _realm;
    private readonly DomBindings _dom;
    private readonly IScriptHost _host;
    private readonly ConditionalWeakTable<IWebGlObject, JsObject> _wrappers = new();
    private readonly ConditionalWeakTable<JsObject, IWebGlObject> _objects = new();
    private readonly object _wrap;

    public WebGlBindings(Realm realm, DomBindings dom)
    {
        _realm = realm;
        _dom = dom;
        _host = realm.Host;
        var native = new JsObject(realm.ObjectPrototype);
        void Set(string name, Func<object[], object> body) =>
            native.DefineOwn(name, new PropertySlot(new NativeFunction(realm, name, 0, (_, args) => Result(body(Pad(args)))), PropertyFlags.All));
        void Def(string name, Func<IWebGlContext, object[], object?> body) =>
            Set(name, args => Context(args[0]) is { } context ? body(context, args[1..])! : Undefined.Value);
        void Do(string name, Action<IWebGlContext, object[]> body) => Def(name, (c, a) =>
        {
            body(c, a);
            return Undefined.Value;
        });
        void Draw(string name, Action<IWebGlContext, object[]> body) => Set(name, args =>
        {
            if (Context(args[0]) is { } context)
            {
                body(context, args[1..]);
                _host.CanvasDrawn(Canvas(args[0]));
            }

            return Undefined.Value;
        });

        // WebGL 2's natives (#1221): only on a WebGL 2 context.
        void Def2(string name, Func<IWebGl2Context, object[], object?> body) =>
            Set(name, args => Context(args[0]) is IWebGl2Context context ? body(context, args[1..])! : Undefined.Value);
        void Do2(string name, Action<IWebGl2Context, object[]> body) => Def2(name, (c, a) =>
        {
            body(c, a);
            return Undefined.Value;
        });
        void Draw2(string name, Action<IWebGl2Context, object[]> body) => Set(name, args =>
        {
            if (Context(args[0]) is IWebGl2Context context)
            {
                body(context, args[1..]);
                _host.CanvasDrawn(Canvas(args[0]));
            }

            return Undefined.Value;
        });

        Set("create", a => _host.GetWebGl(Canvas(a[0]), new WebGlContextAttributes
        {
            Alpha = B(a[2]), Depth = B(a[3]), Stencil = B(a[4]), Antialias = B(a[5]), PremultipliedAlpha = B(a[6]),
            PreserveDrawingBuffer = B(a[7]),
        }, webgl2: B(a[1])) is not null);
        Def("size", (c, _) => List([c.Width, c.Height]));
        Def("attributes", (c, _) => List(
        [
            c.Attributes.Alpha, c.Attributes.Depth, c.Attributes.Stencil, c.Attributes.Antialias, c.Attributes.PremultipliedAlpha,
            c.Attributes.PreserveDrawingBuffer,
        ]));
        Def("isContextLost", (c, _) => c.IsContextLost);
        Def("supportedExtensions", (c, _) => List([.. c.SupportedExtensions.Select(e => (object)e)]));
        Def("enableExtension", (c, a) => c.EnableExtension(S(a[0])));
        Do("loseContext", (c, _) => c.LoseContext());
        Draw("restoreContext", (c, _) => c.RestoreContext());
        // A context lost from outside (its GPU process ended, #1222): the page hears it in a task of its own on the engine thread.
        Do("listenLost", (c, a) =>
        {
            var onLost = a[0];
            var callback = _realm.CallbackOf(onLost as JsFunction ?? throw Operations.TypeError("Illegal invocation"));
            c.Lost += () => _host.SetTimer(callback, 0, repeat: false);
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
        Do("pixelStorei", (c, a) => c.PixelStorei(I(a[0]), a[1] is bool ? (B(a[1]) ? 1 : 0) : I(a[1])));
        Do("polygonOffset", (c, a) => c.PolygonOffset(F(a[0]), F(a[1])));
        Do("sampleCoverage", (c, a) => c.SampleCoverage(F(a[0]), B(a[1])));
        Do("scissor", (c, a) => c.Scissor(I(a[0]), I(a[1]), I(a[2]), I(a[3])));
        Do("stencilFunc", (c, a) => c.StencilFunc(I(a[0]), I(a[1]), U(a[2])));
        Do("stencilFuncSeparate", (c, a) => c.StencilFuncSeparate(I(a[0]), I(a[1]), I(a[2]), U(a[3])));
        Do("stencilMask", (c, a) => c.StencilMask(U(a[0])));
        Do("stencilMaskSeparate", (c, a) => c.StencilMaskSeparate(I(a[0]), U(a[1])));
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
            return _realm.NewTypedArray(ElementKind.Uint8, pixels);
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
            a[8] is null ? [] : Bytes(a[8]), a[8] is not null, Kind(a[9])));
        Do("texImageData", (c, a) => c.TexImage2D(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]),
            new WebGlPixels(I(a[6]), I(a[7]), Bytes(a[5]), Premultiplied: false)));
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
            new WebGlPixels(I(a[7]), I(a[8]), Bytes(a[6]), Premultiplied: false)));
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
            ? List([f.RangeMin, f.RangeMax, f.Precision])
            : null!);
        Do("attachShader", (c, a) => c.AttachShader(Obj(a[0]), Obj(a[1])));
        Do("detachShader", (c, a) => c.DetachShader(Obj(a[0]), Obj(a[1])));
        Def("getAttachedShaders", (c, a) => c.GetAttachedShaders(Obj(a[0])) is { } shaders
            ? List([.. shaders.Select(Wrap)])
            : null!);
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


        Do2("bindBufferBase", (c, a) => c.BindBufferBase(I(a[0]), I(a[1]), Obj(a[2])));
        Do2("bindBufferRange", (c, a) => c.BindBufferRange(I(a[0]), I(a[1]), Obj(a[2]), L(a[3]), L(a[4])));
        Do2("copyBufferSubData", (c, a) => c.CopyBufferSubData(I(a[0]), I(a[1]), L(a[2]), L(a[3]), L(a[4])));
        Def2("getBufferSubData", (c, a) =>
        {
            var bytes = new byte[Math.Max(I(a[2]), 0)];
            c.GetBufferSubData(I(a[0]), L(a[1]), bytes);
            return _realm.NewTypedArray(ElementKind.Uint8, bytes);
        });
        Def2("getIndexedParameter", (c, a) => Result(c.GetIndexedParameter(I(a[0]), I(a[1]))));
        Def2("createVertexArray", (c, _) => Wrap(c.CreateVertexArray()));
        Do2("bindVertexArray", (c, a) => c.BindVertexArray(Obj(a[0])));
        Do2("vertexAttribIPointer", (c, a) => c.VertexAttribIPointer(I(a[0]), I(a[1]), I(a[2]), I(a[3]), L(a[4])));
        Do2("vertexAttribI4i", (c, a) => c.VertexAttribI4i(I(a[0]), MemoryMarshal.Cast<byte, int>(Bytes(a[1]))));
        Do2("vertexAttribI4ui", (c, a) => c.VertexAttribI4ui(I(a[0]), MemoryMarshal.Cast<byte, uint>(Bytes(a[1]))));
        Do2("drawBuffers", (c, a) => c.DrawBuffers(MemoryMarshal.Cast<byte, int>(Bytes(a[0]))));
        Do2("readBuffer", (c, a) => c.ReadBuffer(I(a[0])));
        Do2("framebufferTextureLayer", (c, a) => c.FramebufferTextureLayer(I(a[0]), I(a[1]), Obj(a[2]), I(a[3]), I(a[4])));
        Do2("invalidateFramebuffer", (c, a) => c.InvalidateFramebuffer(I(a[0]), MemoryMarshal.Cast<byte, int>(Bytes(a[1]))));
        Do2("invalidateSubFramebuffer", (c, a) =>
            c.InvalidateSubFramebuffer(I(a[0]), MemoryMarshal.Cast<byte, int>(Bytes(a[1])), I(a[2]), I(a[3]), I(a[4]), I(a[5])));
        Def2("getInternalformatParameter", (c, a) => Result(c.GetInternalformatParameter(I(a[0]), I(a[1]), I(a[2]))));
        Do2("renderbufferStorageMultisample", (c, a) => c.RenderbufferStorageMultisample(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4])));
        Do2("texStorage2D", (c, a) => c.TexStorage2D(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4])));
        Do2("texStorage3D", (c, a) => c.TexStorage3D(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]), I(a[5])));
        Do2("texImage3D", (c, a) =>
        {
            var hasPixels = a[9] is not null;
            c.TexImage3D(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]), I(a[5]), I(a[6]), I(a[7]), I(a[8]), hasPixels ? Bytes(a[9]) : [],
                hasPixels, Kind(a[10]));
        });
        Do2("texSubImage3D", (c, a) => c.TexSubImage3D(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]), I(a[5]), I(a[6]), I(a[7]), I(a[8]),
            I(a[9]), Bytes(a[10]), Kind(a[11])));
        Do2("texImage2DOffset", (c, a) => c.TexImage2D(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]), I(a[5]), I(a[6]), I(a[7]), L(a[8])));
        Do2("texSubImage2DOffset", (c, a) => c.TexSubImage2D(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]), I(a[5]), I(a[6]), I(a[7]), L(a[8])));
        Do2("texImage3DOffset", (c, a) =>
            c.TexImage3D(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]), I(a[5]), I(a[6]), I(a[7]), I(a[8]), L(a[9])));
        Do2("texSubImage3DOffset", (c, a) =>
            c.TexSubImage3D(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]), I(a[5]), I(a[6]), I(a[7]), I(a[8]), I(a[9]), L(a[10])));
        Do2("texImage2DSource", (c, a) =>
        {
            if (DomSource(a[8..]) is { } source)
            {
                c.TexImage2D(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]), I(a[5]), I(a[6]), I(a[7]), source);
            }
        });
        Do2("texSubImage2DSource", (c, a) =>
        {
            if (DomSource(a[8..]) is { } source)
            {
                c.TexSubImage2D(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]), I(a[5]), I(a[6]), I(a[7]), source);
            }
        });
        Do2("texImage3DSource", (c, a) =>
        {
            if (DomSource(a[9..]) is { } source)
            {
                c.TexImage3D(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]), I(a[5]), I(a[6]), I(a[7]), I(a[8]), source);
            }
        });
        Do2("texSubImage3DSource", (c, a) =>
        {
            if (DomSource(a[10..]) is { } source)
            {
                c.TexSubImage3D(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]), I(a[5]), I(a[6]), I(a[7]), I(a[8]), I(a[9]), source);
            }
        });
        Do2("copyTexSubImage3D", (c, a) => c.CopyTexSubImage3D(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]), I(a[5]), I(a[6]), I(a[7]), I(a[8])));
        Do2("compressedTexImage3D", (c, a) => c.CompressedTexImage3D(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]), I(a[5]), I(a[6]), Bytes(a[7])));
        Do2("compressedTexSubImage3D", (c, a) =>
            c.CompressedTexSubImage3D(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]), I(a[5]), I(a[6]), I(a[7]), I(a[8]), Bytes(a[9])));
        Def2("getFragDataLocation", (c, a) => c.GetFragDataLocation(Obj(a[0]), S(a[1])));
        Do2("uniformui", (c, a) => c.Uniformui(Obj(a[0]), I(a[1]), MemoryMarshal.Cast<byte, uint>(Bytes(a[2]))));
        Do2("uniformMatrix2", (c, a) => c.UniformMatrix(Obj(a[0]), I(a[1]), I(a[2]), B(a[3]), MemoryMarshal.Cast<byte, float>(Bytes(a[4]))));
        Def2("getUniformIndices", (c, a) => c.GetUniformIndices(Obj(a[0]), Strings(a[1])) is { } indices
            ? List([.. indices.Select(i => (object)(double)unchecked((uint)i))])
            : null!);
        Def2("getActiveUniforms", (c, a) => Result(c.GetActiveUniforms(Obj(a[0]), Ints(a[1]), I(a[2]))));
        Def2("getUniformBlockIndex", (c, a) => (double)unchecked((uint)c.GetUniformBlockIndex(Obj(a[0]), S(a[1]))));
        Def2("getActiveUniformBlockParameter", (c, a) => Result(c.GetActiveUniformBlockParameter(Obj(a[0]), I(a[1]), I(a[2]))));
        Def2("getActiveUniformBlockName", (c, a) => c.GetActiveUniformBlockName(Obj(a[0]), I(a[1])) is { } name ? name : null!);
        Do2("uniformBlockBinding", (c, a) => c.UniformBlockBinding(Obj(a[0]), I(a[1]), I(a[2])));
        Def2("createSampler", (c, _) => Wrap(c.CreateSampler()));
        Do2("bindSampler", (c, a) => c.BindSampler(I(a[0]), Obj(a[1])));
        Do2("samplerParameteri", (c, a) => c.SamplerParameteri(Obj(a[0]), I(a[1]), I(a[2])));
        Do2("samplerParameterf", (c, a) => c.SamplerParameterf(Obj(a[0]), I(a[1]), F(a[2])));
        Def2("getSamplerParameter", (c, a) => Result(c.GetSamplerParameter(Obj(a[0]), I(a[1]))));
        Def2("createQuery", (c, _) => Wrap(c.CreateQuery()));
        Do2("beginQuery", (c, a) => c.BeginQuery(I(a[0]), Obj(a[1])));
        Do2("endQuery", (c, a) => c.EndQuery(I(a[0])));
        Def2("getQuery", (c, a) => Wrap(c.GetQuery(I(a[0]), I(a[1]))));
        Def2("getQueryParameter", (c, a) => Result(c.GetQueryParameter(Obj(a[0]), I(a[1]))));
        Def2("fenceSync", (c, a) => Wrap(c.FenceSync(I(a[0]), I(a[1]))));
        Def2("clientWaitSync", (c, a) => c.ClientWaitSync(Obj(a[0]), I(a[1]), L(a[2])));
        Do2("waitSync", (c, a) => c.WaitSync(Obj(a[0]), I(a[1]), L(a[2])));
        Def2("getSyncParameter", (c, a) => Result(c.GetSyncParameter(Obj(a[0]), I(a[1]))));
        Def2("createTransformFeedback", (c, _) => Wrap(c.CreateTransformFeedback()));
        Do2("bindTransformFeedback", (c, a) => c.BindTransformFeedback(I(a[0]), Obj(a[1])));
        Do2("beginTransformFeedback", (c, a) => c.BeginTransformFeedback(I(a[0])));
        Do2("endTransformFeedback", (c, _) => c.EndTransformFeedback());
        Do2("pauseTransformFeedback", (c, _) => c.PauseTransformFeedback());
        Do2("resumeTransformFeedback", (c, _) => c.ResumeTransformFeedback());
        Do2("transformFeedbackVaryings", (c, a) => c.TransformFeedbackVaryings(Obj(a[0]), Strings(a[1]), I(a[2])));
        Def2("getTransformFeedbackVarying", (c, a) => Info(c.GetTransformFeedbackVarying(Obj(a[0]), I(a[1]))));


        Draw2("drawRangeElements", (c, a) => c.DrawRangeElements(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]), L(a[5])));
        Draw2("clearBufferfv", (c, a) => c.ClearBufferfv(I(a[0]), I(a[1]), MemoryMarshal.Cast<byte, float>(Bytes(a[2]))));
        Draw2("clearBufferiv", (c, a) => c.ClearBufferiv(I(a[0]), I(a[1]), MemoryMarshal.Cast<byte, int>(Bytes(a[2]))));
        Draw2("clearBufferuiv", (c, a) => c.ClearBufferuiv(I(a[0]), I(a[1]), MemoryMarshal.Cast<byte, uint>(Bytes(a[2]))));
        Draw2("clearBufferfi", (c, a) => c.ClearBufferfi(I(a[0]), I(a[1]), F(a[2]), I(a[3])));
        Draw2("blitFramebuffer", (c, a) => c.BlitFramebuffer(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]), I(a[5]), I(a[6]), I(a[7]), I(a[8]), I(a[9])));
        Def2("readPixelsOffset", (c, a) =>
        {
            c.ReadPixels(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]), I(a[5]), L(a[6]));
            return Undefined.Value;
        });

        _wrap = realm.RunBindingScript(WebGlScript.Source, WebGlScript.SourceUrl, [native]);
    }

    // The natives take at most a dozen arguments; the script passes all of them, but a missing one reads as undefined.
    private static object[] Pad(object[] args)
    {
        if (args.Length >= 16)
        {
            return args;
        }

        var padded = new object[16];
        Array.Fill(padded, Undefined.Value);
        args.CopyTo(padded, 0);
        return padded;
    }

    // The element behind an element wrapper of this realm.
    private Element Canvas(object value) =>
        value is HostObject { Target: Element element } wrapper && wrapper.Bindings == _dom
            ? element
            : throw new InvalidOperationException("Not a canvas element.");

    // The canvas's context; it was created by getContext, so the host has it (resized to the canvas's current size).
    private IWebGlContext? Context(object canvas) => _host.GetWebGl(Canvas(canvas), new WebGlContextAttributes());

    private object Wrap(IWebGlObject? obj)
    {
        if (obj is null)
        {
            return null!;
        }

        if (!_wrappers.TryGetValue(obj, out var wrapper))
        {
            wrapper = (JsObject)Operations.Call(_wrap, Undefined.Value, [obj.Kind.ToString()], "wrap");
            _wrappers.Add(obj, wrapper);
            _objects.Add(wrapper, obj);
        }

        return wrapper;
    }

    private IWebGlObject? Obj(object? value)
    {
        if (value is null or Undefined)
        {
            return null;
        }

        return value is JsObject o && _objects.TryGetValue(o, out var obj)
            ? obj
            : throw Operations.TypeError("parameter is not of the WebGL object type.");
    }

    private object Info(WebGlActiveInfo? info) =>
        info is null ? null! : List([info.Size, info.Type, info.Name]);

    // An array of the script, its numbers as numbers.
    private object List(object?[] items) => Runtime.CreateArray([.. items.Select(item => Result(item))]);

    // A value of the script: numbers as doubles, arrays of numbers as typed arrays, WebGL objects as their wrappers.
    private object Result(object? value) => value switch
    {
        null => null!,
        bool or double or string or JsObject or Undefined => value,
        int i => (double)i,
        long l => (double)l,
        float f => (double)f,
        uint u => (double)u,
        int[] ints => _realm.NewTypedArray(ElementKind.Int32, MemoryMarshal.AsBytes(ints.AsSpan()).ToArray()),
        uint[] uints => _realm.NewTypedArray(ElementKind.Uint32, MemoryMarshal.AsBytes(uints.AsSpan()).ToArray()),
        float[] floats => _realm.NewTypedArray(ElementKind.Float32, MemoryMarshal.AsBytes(floats.AsSpan()).ToArray()),
        bool[] bools => Runtime.CreateArray([.. bools.Select(v => (object)v)]),
        IWebGlObject obj => Wrap(obj),
        _ => Undefined.Value,
    };

    // An img or canvas element's pixels, RGBA premultiplied (the image cache keeps BGRA premultiplied).
    private WebGlPixels? Pixels(object value)
    {
        if (value is not HostObject { Target: Element element } wrapper || wrapper.Bindings != _dom
            || _host.GetCanvasImageSource(element) is not { } bitmap)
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

    // A DOM source's pixels: an img or canvas element (null while it has no pixels), or ImageData's pixels with its size.
    private WebGlPixels? DomSource(object[] source) =>
        source[0] is null ? new WebGlPixels(I(source[2]), I(source[3]), Bytes(source[1]), Premultiplied: false) : Pixels(source[0]);

    /// <summary>The bytes a typed array (or an ArrayBuffer) shows, copied.</summary>
    private static byte[] Bytes(object value) => value switch
    {
        JsTypedArray view => view.Buffer.Data.AsSpan(view.ByteOffset, view.Length * view.ElementSize).ToArray(),
        JsArrayBuffer buffer => buffer.Data.AsSpan(0, buffer.ByteLength).ToArray(),
        _ => [],
    };

    private static WebGlArrayType Kind(object value) =>
        Enum.TryParse<WebGlArrayType>(Operations.ToString(value), out var kind) ? kind : WebGlArrayType.None;

    private static int I(object value) => Operations.ToInt32(value);

    private static int U(object value) => unchecked((int)Operations.ToUint32(Operations.ToNumber(value)));

    private static long L(object value)
    {
        var number = Operations.ToNumber(value);
        return double.IsFinite(number) ? (long)Math.Truncate(number) : 0;
    }

    private static float F(object value) => (float)Operations.ToNumber(value);

    private static bool B(object value) => Operations.ToBoolean(value);

    private static string S(object value) => Operations.ToString(value);

    private static IEnumerable<object> Items(object value)
    {
        if (value is not JsObject array)
        {
            yield break;
        }

        var length = (int)Operations.ToNumber(Operations.Get(array, "length"));
        for (var i = 0; i < length; i++)
        {
            yield return Operations.Get(array, i.ToString(CultureInfo.InvariantCulture));
        }
    }

    // A JavaScript array of numbers.
    private static int[] Ints(object value) => [.. Items(value).Select(I)];

    // A JavaScript array of strings.
    private static string[] Strings(object value) => [.. Items(value).Select(S)];
}
