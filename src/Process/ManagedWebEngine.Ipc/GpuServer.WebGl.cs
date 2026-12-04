using ManagedWebEngine.Gpu;

namespace ManagedWebEngine.Ipc;

// The WebGL commands of a connection (see WebGlProxy.cs for their arguments).
public static partial class GpuServer
{
    private sealed partial class Connection
    {
        // The handles of the WebGL objects, to name the objects getParameter and getAttachedShaders return.
        private readonly Dictionary<object, int> _ids = new(ReferenceEqualityComparer.Instance);
        private int _nextServerId;

        private void Forget(object value) => _ids.Remove(value);

        private void PutWebGl(int id, IWebGlObject? value)
        {
            if (value is not null)
            {
                _objects[id] = value;
                _ids[value] = id;
            }
        }

        // An object argument: 0 is null; a handle the connection does not know (an object of a context lost with an earlier
        // GPU process) is a foreign object, which the context refuses with INVALID_OPERATION.
        private IWebGlObject? Obj(BinaryReader r) => Obj(r.ReadInt32(), (WebGlObjectKind)r.ReadByte());

        private IWebGlObject? Obj(int id, WebGlObjectKind kind)
        {
            return id == 0 ? null : _objects.TryGetValue(id, out var value) && value is IWebGlObject obj ? obj : new ForeignObject(kind);
        }

        private void WriteObject(BinaryWriter w, IWebGlObject obj)
        {
            if (!_ids.TryGetValue(obj, out var id))
            {
                id = --_nextServerId;
                PutWebGl(id, obj);
            }

            w.Write(id);
            w.Write((byte)obj.Kind);
        }

        private void WriteValue(BinaryWriter w, object? value)
        {
            switch (value)
            {
                case null:
                    w.Write((byte)0);
                    break;
                case int i:
                    w.Write((byte)1);
                    w.Write(i);
                    break;
                case float f:
                    w.Write((byte)2);
                    w.Write(f);
                    break;
                case bool b:
                    w.Write((byte)3);
                    w.Write(b);
                    break;
                case string s:
                    w.Write((byte)4);
                    w.Write(s);
                    break;
                case int[] ints:
                    w.Write((byte)5);
                    w.Write(ints.Length);
                    Array.ForEach(ints, w.Write);
                    break;
                case float[] floats:
                    w.Write((byte)6);
                    w.Write(floats.Length);
                    Array.ForEach(floats, w.Write);
                    break;
                case bool[] bools:
                    w.Write((byte)7);
                    w.Write(bools.Length);
                    Array.ForEach(bools, w.Write);
                    break;
                case IWebGlObject obj:
                    w.Write((byte)8);
                    WriteObject(w, obj);
                    break;
                case long l:
                    w.Write((byte)9);
                    w.Write(l);
                    break;
                case double d:
                    w.Write((byte)10);
                    w.Write(d);
                    break;
                case uint u:
                    w.Write((byte)11);
                    w.Write(u);
                    break;
                case uint[] uints:
                    w.Write((byte)12);
                    w.Write(uints.Length);
                    Array.ForEach(uints, w.Write);
                    break;
                default:
                    throw new InvalidOperationException($"A WebGL value of type {value.GetType().Name} cannot cross to the renderer.");
            }
        }

        private static void WriteInfo(BinaryWriter w, WebGlActiveInfo? info)
        {
            w.Write(info is not null);
            if (info is not null)
            {
                w.Write(info.Size);
                w.Write(info.Type);
                w.Write(info.Name);
            }
        }

        private static float[] Floats(ReadOnlySpan<byte> bytes) => System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(bytes).ToArray();

        private static int[] Ints(ReadOnlySpan<byte> bytes) => System.Runtime.InteropServices.MemoryMarshal.Cast<byte, int>(bytes).ToArray();

        private WebGlPixels ReadPixelsSource(BinaryReader r)
        {
            var (width, height) = (r.ReadInt32(), r.ReadInt32());
            var premultiplied = r.ReadBoolean();
            return new WebGlPixels(width, height, r.ReadData(_shared).ToArray(), premultiplied);
        }

        private void ExecuteWebGl(GpuOp op, BinaryReader r, BinaryWriter w)
        {
            if (op == GpuOp.WebGlCreateContext)
            {
                var id = r.ReadInt32();
                var (width, height) = (r.ReadInt32(), r.ReadInt32());
                var asked = new WebGlContextAttributes
                {
                    Alpha = r.ReadBoolean(), Depth = r.ReadBoolean(), Stencil = r.ReadBoolean(), Antialias = r.ReadBoolean(),
                    PremultipliedAlpha = r.ReadBoolean(), PreserveDrawingBuffer = r.ReadBoolean(),
                };
                var created = webGl?.CreateContext(width, height, asked);
                w.Write(created is not null);
                if (created is not null)
                {
                    _objects[id] = created;
                    created.Warning = message => AddEvent(GpuEventKind.WebGlWarning, id, message, "");
                    WriteContextState(w, created);
                }

                return;
            }

            var gl = Get<IWebGlContext>(r.ReadInt32());
            switch (op)
            {
                case GpuOp.WebGlResize:
                    w.Write(gl.Resize(r.ReadInt32(), r.ReadInt32()));
                    w.Write(gl.Width);
                    w.Write(gl.Height);
                    break;
                case GpuOp.WebGlSnapshot:
                    w.WriteBitmap(gl.Snapshot(), _shared);
                    break;
                case GpuOp.WebGlPresent:
                    w.WriteBitmap(gl.Present(), _shared);
                    break;
                case GpuOp.WebGlEnableExtension:
                    w.Write(gl.EnableExtension(r.ReadString()));
                    break;
                case GpuOp.WebGlLoseContext:
                    gl.LoseContext();
                    break;
                case GpuOp.WebGlRestoreContext:
                    gl.RestoreContext();
                    WriteContextState(w, gl);
                    break;
                case GpuOp.WebGlGetError:
                    w.Write(gl.GetError());
                    break;
                case GpuOp.WebGlGetParameter:
                    WriteValue(w, gl.GetParameter(r.ReadInt32()));
                    break;
                case GpuOp.WebGlState:
                    State(gl, (WebGlStateCall)r.ReadByte(), r.ReadDouble(), r.ReadDouble(), r.ReadDouble(), r.ReadDouble());
                    break;
                case GpuOp.WebGlIsEnabled:
                    w.Write(gl.IsEnabled(r.ReadInt32()));
                    break;
                case GpuOp.WebGlFinish:
                    gl.Finish();
                    break;
                case GpuOp.WebGlClear:
                    gl.Clear(r.ReadInt32());
                    break;
                case GpuOp.WebGlDrawArrays:
                    gl.DrawArrays(r.ReadInt32(), r.ReadInt32(), r.ReadInt32());
                    break;
                case GpuOp.WebGlDrawElements:
                    gl.DrawElements(r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt64());
                    break;
                case GpuOp.WebGlDrawArraysInstanced:
                    gl.DrawArraysInstanced(r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32());
                    break;
                case GpuOp.WebGlDrawElementsInstanced:
                    gl.DrawElementsInstanced(r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt64(), r.ReadInt32());
                    break;
                case GpuOp.WebGlVertexAttribDivisor:
                    gl.VertexAttribDivisor(r.ReadInt32(), r.ReadInt32());
                    break;
                case GpuOp.WebGlReadPixels:
                {
                    var (x, y, width, height, format, type) = (r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32());
                    var pixels = new byte[r.ReadInt32()];
                    var arrayType = (WebGlArrayType)r.ReadByte();
                    gl.ReadPixels(x, y, width, height, format, type, pixels, arrayType);
                    w.WriteData(pixels, _shared);
                    break;
                }
                case GpuOp.WebGlCreateObject:
                {
                    var id = r.ReadInt32();
                    var kind = (WebGlObjectKind)r.ReadByte();
                    var type = r.ReadInt32();
                    var created = kind switch
                    {
                        WebGlObjectKind.Buffer => gl.CreateBuffer(),
                        WebGlObjectKind.Framebuffer => gl.CreateFramebuffer(),
                        WebGlObjectKind.Program => gl.CreateProgram(),
                        WebGlObjectKind.Renderbuffer => gl.CreateRenderbuffer(),
                        WebGlObjectKind.Shader => gl.CreateShader(type),
                        WebGlObjectKind.Texture => gl.CreateTexture(),
                        _ => throw new InvalidDataException($"No create call for {kind}."),
                    };
                    PutWebGl(id, created);
                    w.Write(created is not null);
                    break;
                }
                case GpuOp.WebGlDelete:
                {
                    // The renderer sends no release for WebGL objects: a deleted one is forgotten here (a later use of its
                    // handle is a foreign object, refused like the deleted one).
                    var id = r.ReadInt32();
                    var kind = (WebGlObjectKind)r.ReadByte();
                    var deleted = Obj(id, kind);
                    gl.Delete(deleted);
                    if (deleted is not null and not ForeignObject && _objects.Remove(id))
                    {
                        Forget(deleted);
                    }

                    break;
                }
                case GpuOp.WebGlIsObject:
                    w.Write(gl.IsObject(Obj(r)));
                    break;
                case GpuOp.WebGlBindBuffer:
                    gl.BindBuffer(r.ReadInt32(), Obj(r));
                    break;
                case GpuOp.WebGlBufferDataSize:
                    gl.BufferData(r.ReadInt32(), r.ReadInt64(), r.ReadInt32());
                    break;
                case GpuOp.WebGlBufferData:
                {
                    var target = r.ReadInt32();
                    var usage = r.ReadInt32();
                    gl.BufferData(target, r.ReadData(_shared), usage);
                    break;
                }
                case GpuOp.WebGlBufferSubData:
                {
                    var target = r.ReadInt32();
                    var offset = r.ReadInt64();
                    gl.BufferSubData(target, offset, r.ReadData(_shared));
                    break;
                }
                case GpuOp.WebGlGetBufferParameter:
                    WriteValue(w, gl.GetBufferParameter(r.ReadInt32(), r.ReadInt32()));
                    break;
                case GpuOp.WebGlBindFramebuffer:
                    gl.BindFramebuffer(r.ReadInt32(), Obj(r));
                    break;
                case GpuOp.WebGlCheckFramebufferStatus:
                    w.Write(gl.CheckFramebufferStatus(r.ReadInt32()));
                    break;
                case GpuOp.WebGlFramebufferRenderbuffer:
                    gl.FramebufferRenderbuffer(r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), Obj(r));
                    break;
                case GpuOp.WebGlFramebufferTexture2D:
                    gl.FramebufferTexture2D(r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), Obj(r), r.ReadInt32());
                    break;
                case GpuOp.WebGlGetFramebufferAttachmentParameter:
                    WriteValue(w, gl.GetFramebufferAttachmentParameter(r.ReadInt32(), r.ReadInt32(), r.ReadInt32()));
                    break;
                case GpuOp.WebGlBindRenderbuffer:
                    gl.BindRenderbuffer(r.ReadInt32(), Obj(r));
                    break;
                case GpuOp.WebGlRenderbufferStorage:
                    gl.RenderbufferStorage(r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32());
                    break;
                case GpuOp.WebGlGetRenderbufferParameter:
                    WriteValue(w, gl.GetRenderbufferParameter(r.ReadInt32(), r.ReadInt32()));
                    break;
                case GpuOp.WebGlBindTexture:
                    gl.BindTexture(r.ReadInt32(), Obj(r));
                    break;
                case GpuOp.WebGlTexImage2D:
                {
                    var (target, level, internalformat, width, height, border, format, type) = (r.ReadInt32(), r.ReadInt32(), r.ReadInt32(),
                        r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32());
                    var hasPixels = r.ReadBoolean();
                    var arrayType = (WebGlArrayType)r.ReadByte();
                    gl.TexImage2D(target, level, internalformat, width, height, border, format, type, r.ReadData(_shared), hasPixels, arrayType);
                    break;
                }
                case GpuOp.WebGlTexImage2DSource:
                    gl.TexImage2D(r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), ReadPixelsSource(r));
                    break;
                case GpuOp.WebGlTexSubImage2D:
                {
                    var (target, level, x, y, width, height, format, type) = (r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32(),
                        r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32());
                    var arrayType = (WebGlArrayType)r.ReadByte();
                    gl.TexSubImage2D(target, level, x, y, width, height, format, type, r.ReadData(_shared), arrayType);
                    break;
                }
                case GpuOp.WebGlTexSubImage2DSource:
                    gl.TexSubImage2D(r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), ReadPixelsSource(r));
                    break;
                case GpuOp.WebGlCompressedTexImage2D:
                {
                    var (target, level, internalformat, width, height, border) = (r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32(),
                        r.ReadInt32(), r.ReadInt32());
                    gl.CompressedTexImage2D(target, level, internalformat, width, height, border, r.ReadData(_shared));
                    break;
                }
                case GpuOp.WebGlCompressedTexSubImage2D:
                {
                    var (target, level, x, y, width, height, format) = (r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32(),
                        r.ReadInt32(), r.ReadInt32(), r.ReadInt32());
                    gl.CompressedTexSubImage2D(target, level, x, y, width, height, format, r.ReadData(_shared));
                    break;
                }
                case GpuOp.WebGlCopyTexImage2D:
                    gl.CopyTexImage2D(r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32(),
                        r.ReadInt32());
                    break;
                case GpuOp.WebGlCopyTexSubImage2D:
                    gl.CopyTexSubImage2D(r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32(),
                        r.ReadInt32());
                    break;
                case GpuOp.WebGlGenerateMipmap:
                    gl.GenerateMipmap(r.ReadInt32());
                    break;
                case GpuOp.WebGlTexParameterf:
                    gl.TexParameterf(r.ReadInt32(), r.ReadInt32(), r.ReadSingle());
                    break;
                case GpuOp.WebGlTexParameteri:
                    gl.TexParameteri(r.ReadInt32(), r.ReadInt32(), r.ReadInt32());
                    break;
                case GpuOp.WebGlGetTexParameter:
                    WriteValue(w, gl.GetTexParameter(r.ReadInt32(), r.ReadInt32()));
                    break;
                case GpuOp.WebGlShaderSource:
                    gl.ShaderSource(Obj(r), r.ReadString());
                    break;
                case GpuOp.WebGlCompileShader:
                    gl.CompileShader(Obj(r));
                    break;
                case GpuOp.WebGlGetShaderParameter:
                    WriteValue(w, gl.GetShaderParameter(Obj(r), r.ReadInt32()));
                    break;
                case GpuOp.WebGlGetShaderInfoLog:
                    w.WriteNullable(gl.GetShaderInfoLog(Obj(r)));
                    break;
                case GpuOp.WebGlGetShaderSource:
                    w.WriteNullable(gl.GetShaderSource(Obj(r)));
                    break;
                case GpuOp.WebGlGetShaderPrecisionFormat:
                {
                    var format = gl.GetShaderPrecisionFormat(r.ReadInt32(), r.ReadInt32());
                    w.Write(format is not null);
                    if (format is not null)
                    {
                        w.Write(format.RangeMin);
                        w.Write(format.RangeMax);
                        w.Write(format.Precision);
                    }

                    break;
                }
                case GpuOp.WebGlAttachShader:
                    gl.AttachShader(Obj(r), Obj(r));
                    break;
                case GpuOp.WebGlDetachShader:
                    gl.DetachShader(Obj(r), Obj(r));
                    break;
                case GpuOp.WebGlGetAttachedShaders:
                {
                    var shaders = gl.GetAttachedShaders(Obj(r));
                    w.Write(shaders?.Count ?? -1);
                    foreach (var shader in shaders ?? [])
                    {
                        WriteObject(w, shader);
                    }

                    break;
                }
                case GpuOp.WebGlBindAttribLocation:
                    gl.BindAttribLocation(Obj(r), r.ReadInt32(), r.ReadString());
                    break;
                case GpuOp.WebGlLinkProgram:
                    gl.LinkProgram(Obj(r));
                    break;
                case GpuOp.WebGlValidateProgram:
                    gl.ValidateProgram(Obj(r));
                    break;
                case GpuOp.WebGlUseProgram:
                    gl.UseProgram(Obj(r));
                    break;
                case GpuOp.WebGlGetProgramParameter:
                    WriteValue(w, gl.GetProgramParameter(Obj(r), r.ReadInt32()));
                    break;
                case GpuOp.WebGlGetProgramInfoLog:
                    w.WriteNullable(gl.GetProgramInfoLog(Obj(r)));
                    break;
                case GpuOp.WebGlGetActiveAttrib:
                    WriteInfo(w, gl.GetActiveAttrib(Obj(r), r.ReadInt32()));
                    break;
                case GpuOp.WebGlGetActiveUniform:
                    WriteInfo(w, gl.GetActiveUniform(Obj(r), r.ReadInt32()));
                    break;
                case GpuOp.WebGlGetAttribLocation:
                    w.Write(gl.GetAttribLocation(Obj(r), r.ReadString()));
                    break;
                case GpuOp.WebGlGetUniformLocation:
                {
                    var program = Obj(r);
                    var id = r.ReadInt32();
                    var location = gl.GetUniformLocation(program, r.ReadString());
                    PutWebGl(id, location);
                    w.Write(location is not null);
                    break;
                }
                case GpuOp.WebGlGetUniform:
                    WriteValue(w, gl.GetUniform(Obj(r), Obj(r)));
                    break;
                case GpuOp.WebGlUniformf:
                {
                    var location = Obj(r);
                    var components = r.ReadInt32();
                    gl.Uniformf(location, components, Floats(r.ReadData(_shared)));
                    break;
                }
                case GpuOp.WebGlUniformi:
                {
                    var location = Obj(r);
                    var components = r.ReadInt32();
                    gl.Uniformi(location, components, Ints(r.ReadData(_shared)));
                    break;
                }
                case GpuOp.WebGlUniformMatrix:
                {
                    var location = Obj(r);
                    var (dimension, transpose) = (r.ReadInt32(), r.ReadBoolean());
                    gl.UniformMatrix(location, dimension, transpose, Floats(r.ReadData(_shared)));
                    break;
                }
                case GpuOp.WebGlVertexAttribf:
                {
                    var index = r.ReadInt32();
                    gl.VertexAttribf(index, Floats(r.ReadData(_shared)));
                    break;
                }
                case GpuOp.WebGlVertexAttribPointer:
                    gl.VertexAttribPointer(r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadBoolean(), r.ReadInt32(), r.ReadInt64());
                    break;
                case GpuOp.WebGlGetVertexAttrib:
                    WriteValue(w, gl.GetVertexAttrib(r.ReadInt32(), r.ReadInt32()));
                    break;
                case GpuOp.WebGlGetVertexAttribOffset:
                    w.Write(gl.GetVertexAttribOffset(r.ReadInt32(), r.ReadInt32()));
                    break;
                default:
                    throw new InvalidDataException($"Unknown WebGL command {(ushort)op}.");
            }
        }

        private static void WriteContextState(BinaryWriter w, IWebGlContext gl)
        {
            w.Write(gl.Width);
            w.Write(gl.Height);
            var a = gl.Attributes;
            w.Write(a.Alpha);
            w.Write(a.Depth);
            w.Write(a.Stencil);
            w.Write(a.Antialias);
            w.Write(a.PremultipliedAlpha);
            w.Write(a.PreserveDrawingBuffer);
            w.Write(gl.SupportedExtensions.Count);
            foreach (var name in gl.SupportedExtensions)
            {
                w.Write(name);
            }
        }

        private static void State(IWebGlContext gl, WebGlStateCall call, double a, double b, double c, double d)
        {
            int I(double v) => (int)v;
            bool B(double v) => v != 0;
            float F(double v) => (float)v;
            switch (call)
            {
                case WebGlStateCall.ActiveTexture: gl.ActiveTexture(I(a)); break;
                case WebGlStateCall.BlendColor: gl.BlendColor(F(a), F(b), F(c), F(d)); break;
                case WebGlStateCall.BlendEquation: gl.BlendEquation(I(a)); break;
                case WebGlStateCall.BlendEquationSeparate: gl.BlendEquationSeparate(I(a), I(b)); break;
                case WebGlStateCall.BlendFunc: gl.BlendFunc(I(a), I(b)); break;
                case WebGlStateCall.BlendFuncSeparate: gl.BlendFuncSeparate(I(a), I(b), I(c), I(d)); break;
                case WebGlStateCall.ClearColor: gl.ClearColor(F(a), F(b), F(c), F(d)); break;
                case WebGlStateCall.ClearDepth: gl.ClearDepth(F(a)); break;
                case WebGlStateCall.ClearStencil: gl.ClearStencil(I(a)); break;
                case WebGlStateCall.ColorMask: gl.ColorMask(B(a), B(b), B(c), B(d)); break;
                case WebGlStateCall.CullFace: gl.CullFace(I(a)); break;
                case WebGlStateCall.DepthFunc: gl.DepthFunc(I(a)); break;
                case WebGlStateCall.DepthMask: gl.DepthMask(B(a)); break;
                case WebGlStateCall.DepthRange: gl.DepthRange(F(a), F(b)); break;
                case WebGlStateCall.Disable: gl.Disable(I(a)); break;
                case WebGlStateCall.Enable: gl.Enable(I(a)); break;
                case WebGlStateCall.FrontFace: gl.FrontFace(I(a)); break;
                case WebGlStateCall.Hint: gl.Hint(I(a), I(b)); break;
                case WebGlStateCall.LineWidth: gl.LineWidth(F(a)); break;
                case WebGlStateCall.PixelStorei: gl.PixelStorei(I(a), I(b)); break;
                case WebGlStateCall.PolygonOffset: gl.PolygonOffset(F(a), F(b)); break;
                case WebGlStateCall.SampleCoverage: gl.SampleCoverage(F(a), B(b)); break;
                case WebGlStateCall.Scissor: gl.Scissor(I(a), I(b), I(c), I(d)); break;
                case WebGlStateCall.StencilFunc: gl.StencilFunc(I(a), I(b), I(c)); break;
                case WebGlStateCall.StencilFuncSeparate: gl.StencilFuncSeparate(I(a), I(b), I(c), I(d)); break;
                case WebGlStateCall.StencilMask: gl.StencilMask(I(a)); break;
                case WebGlStateCall.StencilMaskSeparate: gl.StencilMaskSeparate(I(a), I(b)); break;
                case WebGlStateCall.StencilOp: gl.StencilOp(I(a), I(b), I(c)); break;
                case WebGlStateCall.StencilOpSeparate: gl.StencilOpSeparate(I(a), I(b), I(c), I(d)); break;
                case WebGlStateCall.Viewport: gl.Viewport(I(a), I(b), I(c), I(d)); break;
                case WebGlStateCall.Flush: gl.Flush(); break;
                case WebGlStateCall.DisableVertexAttribArray: gl.DisableVertexAttribArray(I(a)); break;
                case WebGlStateCall.EnableVertexAttribArray: gl.EnableVertexAttribArray(I(a)); break;
                default: throw new InvalidDataException($"Unknown WebGL state call {call}.");
            }
        }
    }

    private sealed class ForeignObject(WebGlObjectKind kind) : IWebGlObject
    {
        public WebGlObjectKind Kind => kind;
    }
}
