using System.Runtime.InteropServices;
using Jint;
using Jint.Native;
using Jint.Runtime;
using Jint.Runtime.Interop;
using ManagedWebEngine.Gpu;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>The natives of WebGL2RenderingContext (#1221): each calls the canvas's WebGL 2 context, whose validation checks it.</summary>
internal sealed partial class WebGlBindings
{
    private void DefineWebGl2(Engine engine, JsObject native)
    {
        void Def(string name, Func<IWebGl2Context, JsValue[], JsValue> body) =>
            native.Set(name, new ClrFunction(engine, name, (_, args) =>
                Context(args[0]) is IWebGl2Context context ? body(context, args[1..]) : JsValue.Undefined));
        void Do(string name, Action<IWebGl2Context, JsValue[]> body) => Def(name, (c, a) =>
        {
            body(c, a);
            return JsValue.Undefined;
        });
        Do("bindBufferBase", (c, a) => c.BindBufferBase(I(a[0]), I(a[1]), Obj(a[2])));
        Do("bindBufferRange", (c, a) => c.BindBufferRange(I(a[0]), I(a[1]), Obj(a[2]), L(a[3]), L(a[4])));
        Do("copyBufferSubData", (c, a) => c.CopyBufferSubData(I(a[0]), I(a[1]), L(a[2]), L(a[3]), L(a[4])));
        Def("getBufferSubData", (c, a) =>
        {
            var bytes = new byte[Math.Max(I(a[2]), 0)];
            c.GetBufferSubData(I(a[0]), L(a[1]), bytes);
            return engine.Intrinsics.Uint8Array.Construct(bytes);
        });
        Def("getIndexedParameter", (c, a) => Result(c.GetIndexedParameter(I(a[0]), I(a[1]))));
        Def("createVertexArray", (c, _) => Wrap(c.CreateVertexArray()));
        Do("bindVertexArray", (c, a) => c.BindVertexArray(Obj(a[0])));
        Do("vertexAttribIPointer", (c, a) => c.VertexAttribIPointer(I(a[0]), I(a[1]), I(a[2]), I(a[3]), L(a[4])));
        Do("vertexAttribI4i", (c, a) => c.VertexAttribI4i(I(a[0]), MemoryMarshal.Cast<byte, int>(Bytes(a[1]))));
        Do("vertexAttribI4ui", (c, a) => c.VertexAttribI4ui(I(a[0]), MemoryMarshal.Cast<byte, uint>(Bytes(a[1]))));
        Do("drawBuffers", (c, a) => c.DrawBuffers(MemoryMarshal.Cast<byte, int>(Bytes(a[0]))));
        Do("readBuffer", (c, a) => c.ReadBuffer(I(a[0])));
        Do("framebufferTextureLayer", (c, a) => c.FramebufferTextureLayer(I(a[0]), I(a[1]), Obj(a[2]), I(a[3]), I(a[4])));
        Do("invalidateFramebuffer", (c, a) => c.InvalidateFramebuffer(I(a[0]), MemoryMarshal.Cast<byte, int>(Bytes(a[1]))));
        Do("invalidateSubFramebuffer", (c, a) =>
            c.InvalidateSubFramebuffer(I(a[0]), MemoryMarshal.Cast<byte, int>(Bytes(a[1])), I(a[2]), I(a[3]), I(a[4]), I(a[5])));
        Def("getInternalformatParameter", (c, a) => Result(c.GetInternalformatParameter(I(a[0]), I(a[1]), I(a[2]))));
        Do("renderbufferStorageMultisample", (c, a) => c.RenderbufferStorageMultisample(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4])));
        Do("texStorage2D", (c, a) => c.TexStorage2D(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4])));
        Do("texStorage3D", (c, a) => c.TexStorage3D(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]), I(a[5])));
        Do("texImage3D", (c, a) =>
        {
            var hasPixels = !a[9].IsNull();
            c.TexImage3D(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]), I(a[5]), I(a[6]), I(a[7]), I(a[8]), hasPixels ? Bytes(a[9]) : [],
                hasPixels, Kind(a[10]));
        });
        Do("texSubImage3D", (c, a) => c.TexSubImage3D(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]), I(a[5]), I(a[6]), I(a[7]), I(a[8]),
            I(a[9]), Bytes(a[10]), Kind(a[11])));
        Do("texImage2DOffset", (c, a) => c.TexImage2D(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]), I(a[5]), I(a[6]), I(a[7]), L(a[8])));
        Do("texSubImage2DOffset", (c, a) => c.TexSubImage2D(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]), I(a[5]), I(a[6]), I(a[7]), L(a[8])));
        Do("texImage3DOffset", (c, a) =>
            c.TexImage3D(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]), I(a[5]), I(a[6]), I(a[7]), I(a[8]), L(a[9])));
        Do("texSubImage3DOffset", (c, a) =>
            c.TexSubImage3D(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]), I(a[5]), I(a[6]), I(a[7]), I(a[8]), I(a[9]), L(a[10])));
        Do("texImage2DSource", (c, a) =>
        {
            if (DomSource(a[8..]) is { } source)
            {
                c.TexImage2D(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]), I(a[5]), I(a[6]), I(a[7]), source);
            }
        });
        Do("texSubImage2DSource", (c, a) =>
        {
            if (DomSource(a[8..]) is { } source)
            {
                c.TexSubImage2D(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]), I(a[5]), I(a[6]), I(a[7]), source);
            }
        });
        Do("texImage3DSource", (c, a) =>
        {
            if (DomSource(a[9..]) is { } source)
            {
                c.TexImage3D(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]), I(a[5]), I(a[6]), I(a[7]), I(a[8]), source);
            }
        });
        Do("texSubImage3DSource", (c, a) =>
        {
            if (DomSource(a[10..]) is { } source)
            {
                c.TexSubImage3D(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]), I(a[5]), I(a[6]), I(a[7]), I(a[8]), I(a[9]), source);
            }
        });
        Do("copyTexSubImage3D", (c, a) => c.CopyTexSubImage3D(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]), I(a[5]), I(a[6]), I(a[7]), I(a[8])));
        Do("compressedTexImage3D", (c, a) => c.CompressedTexImage3D(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]), I(a[5]), I(a[6]), Bytes(a[7])));
        Do("compressedTexSubImage3D", (c, a) =>
            c.CompressedTexSubImage3D(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]), I(a[5]), I(a[6]), I(a[7]), I(a[8]), Bytes(a[9])));
        Def("getFragDataLocation", (c, a) => c.GetFragDataLocation(Obj(a[0]), S(a[1])));
        Do("uniformui", (c, a) => c.Uniformui(Obj(a[0]), I(a[1]), MemoryMarshal.Cast<byte, uint>(Bytes(a[2]))));
        Do("uniformMatrix2", (c, a) => c.UniformMatrix(Obj(a[0]), I(a[1]), I(a[2]), B(a[3]), MemoryMarshal.Cast<byte, float>(Bytes(a[4]))));
        Def("getUniformIndices", (c, a) => c.GetUniformIndices(Obj(a[0]), Strings(a[1])) is { } indices
            ? new JsArray(engine, [.. indices.Select(i => (JsValue)(double)unchecked((uint)i))])
            : JsValue.Null);
        Def("getActiveUniforms", (c, a) => Result(c.GetActiveUniforms(Obj(a[0]), Ints(a[1]), I(a[2]))));
        Def("getUniformBlockIndex", (c, a) => (double)unchecked((uint)c.GetUniformBlockIndex(Obj(a[0]), S(a[1]))));
        Def("getActiveUniformBlockParameter", (c, a) => Result(c.GetActiveUniformBlockParameter(Obj(a[0]), I(a[1]), I(a[2]))));
        Def("getActiveUniformBlockName", (c, a) => c.GetActiveUniformBlockName(Obj(a[0]), I(a[1])) is { } name ? name : JsValue.Null);
        Do("uniformBlockBinding", (c, a) => c.UniformBlockBinding(Obj(a[0]), I(a[1]), I(a[2])));
        Def("createSampler", (c, _) => Wrap(c.CreateSampler()));
        Do("bindSampler", (c, a) => c.BindSampler(I(a[0]), Obj(a[1])));
        Do("samplerParameteri", (c, a) => c.SamplerParameteri(Obj(a[0]), I(a[1]), I(a[2])));
        Do("samplerParameterf", (c, a) => c.SamplerParameterf(Obj(a[0]), I(a[1]), F(a[2])));
        Def("getSamplerParameter", (c, a) => Result(c.GetSamplerParameter(Obj(a[0]), I(a[1]))));
        Def("createQuery", (c, _) => Wrap(c.CreateQuery()));
        Do("beginQuery", (c, a) => c.BeginQuery(I(a[0]), Obj(a[1])));
        Do("endQuery", (c, a) => c.EndQuery(I(a[0])));
        Def("getQuery", (c, a) => Wrap(c.GetQuery(I(a[0]), I(a[1]))));
        Def("getQueryParameter", (c, a) => Result(c.GetQueryParameter(Obj(a[0]), I(a[1]))));
        Def("fenceSync", (c, a) => Wrap(c.FenceSync(I(a[0]), I(a[1]))));
        Def("clientWaitSync", (c, a) => c.ClientWaitSync(Obj(a[0]), I(a[1]), L(a[2])));
        Do("waitSync", (c, a) => c.WaitSync(Obj(a[0]), I(a[1]), L(a[2])));
        Def("getSyncParameter", (c, a) => Result(c.GetSyncParameter(Obj(a[0]), I(a[1]))));
        Def("createTransformFeedback", (c, _) => Wrap(c.CreateTransformFeedback()));
        Do("bindTransformFeedback", (c, a) => c.BindTransformFeedback(I(a[0]), Obj(a[1])));
        Do("beginTransformFeedback", (c, a) => c.BeginTransformFeedback(I(a[0])));
        Do("endTransformFeedback", (c, _) => c.EndTransformFeedback());
        Do("pauseTransformFeedback", (c, _) => c.PauseTransformFeedback());
        Do("resumeTransformFeedback", (c, _) => c.ResumeTransformFeedback());
        Do("transformFeedbackVaryings", (c, a) => c.TransformFeedbackVaryings(Obj(a[0]), Strings(a[1]), I(a[2])));
        Def("getTransformFeedbackVarying", (c, a) => Info(c.GetTransformFeedbackVarying(Obj(a[0]), I(a[1]))));

        // The calls that draw: the canvas shows the next frame.
        void Drawing(string name, Action<IWebGl2Context, JsValue[]> body) => native.Set(name, new ClrFunction(engine, name, (_, args) =>
        {
            if (Context(args[0]) is IWebGl2Context context)
            {
                body(context, args[1..]);
                _host.CanvasDrawn(Canvas(args[0]));
            }

            return JsValue.Undefined;
        }));
        Drawing("drawRangeElements", (c, a) => c.DrawRangeElements(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]), L(a[5])));
        Drawing("clearBufferfv", (c, a) => c.ClearBufferfv(I(a[0]), I(a[1]), MemoryMarshal.Cast<byte, float>(Bytes(a[2]))));
        Drawing("clearBufferiv", (c, a) => c.ClearBufferiv(I(a[0]), I(a[1]), MemoryMarshal.Cast<byte, int>(Bytes(a[2]))));
        Drawing("clearBufferuiv", (c, a) => c.ClearBufferuiv(I(a[0]), I(a[1]), MemoryMarshal.Cast<byte, uint>(Bytes(a[2]))));
        Drawing("clearBufferfi", (c, a) => c.ClearBufferfi(I(a[0]), I(a[1]), F(a[2]), I(a[3])));
        Drawing("blitFramebuffer", (c, a) => c.BlitFramebuffer(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]), I(a[5]), I(a[6]), I(a[7]), I(a[8]), I(a[9])));
        Def("readPixelsOffset", (c, a) =>
        {
            c.ReadPixels(I(a[0]), I(a[1]), I(a[2]), I(a[3]), I(a[4]), I(a[5]), L(a[6]));
            return JsValue.Undefined;
        });
    }

    // A DOM source's pixels: an img or canvas element (null while it has no pixels), or ImageData's pixels with its size.
    private WebGlPixels? DomSource(JsValue[] source) =>
        source[0].IsNull() ? new WebGlPixels(I(source[2]), I(source[3]), source[1].AsUint8ClampedArray(), Premultiplied: false) : Pixels(source[0]);

    // A JavaScript array of numbers.
    private static int[] Ints(JsValue value) =>
        value is JsArray array ? [.. Enumerable.Range(0, (int)array.Length).Select(i => TypeConverter.ToInt32(array.Get(i)))] : [];

    // A JavaScript array of strings.
    private static string[] Strings(JsValue value) =>
        value is JsArray array ? [.. Enumerable.Range(0, (int)array.Length).Select(i => TypeConverter.ToString(array.Get(i)))] : [];
}
