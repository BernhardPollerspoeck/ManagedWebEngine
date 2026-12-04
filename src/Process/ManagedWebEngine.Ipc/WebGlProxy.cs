using System.Runtime.InteropServices;
using ManagedWebEngine.Gpu;
using ManagedWebEngine.Images;

namespace ManagedWebEngine.Ipc;

/// <summary>
/// A WebGL context in the GPU process (#1222). Calls without a result are batched; calls with one (getError, getParameter,
/// readPixels, a frame) are round trips. When the GPU process ends the context is lost (<see cref="Lost"/> on the engine
/// thread) and every call is a no-op until <see cref="RestoreContext"/> makes a new context in the restarted process; the
/// objects of the old one are refused there as objects of another context.
/// </summary>
internal sealed class WebGlContextProxy : IWebGlContext
{
    private readonly GpuClient _client;
    private readonly WebGlContextAttributes _asked;
    private GpuChannel _channel;
    private int _id;
    private int _generation;
    private (int Width, int Height) _askedSize;
    private bool _lostByScript;
    private bool _lostByProcess;

    // WebGL 1.0 5.14.12: the first getError after the context was lost answers CONTEXT_LOST_WEBGL, as WebGlContext does.
    private bool _lostReported;
    private bool _disposed;
    private readonly Dictionary<int, WebGlObjectProxy> _known = [];

    private WebGlContextProxy(GpuClient client, GpuChannel channel, int id, int width, int height, WebGlContextAttributes asked, BinaryReader state)
    {
        _client = client;
        _asked = asked;
        _askedSize = (width, height);
        _channel = channel;
        _id = id;
        ReadState(state);
        Attach(channel);
    }

    public static WebGlContextProxy? Create(GpuClient client, int width, int height, WebGlContextAttributes attributes)
    {
        if (client.Channel() is not { } channel)
        {
            return null;
        }

        var id = channel.NewId();
        WriteCreate(channel, id, width, height, attributes);
        return channel.Call() is { } r && r.ReadBoolean() ? new WebGlContextProxy(client, channel, id, width, height, attributes, r) : null;
    }

    private static void WriteCreate(GpuChannel channel, int id, int width, int height, WebGlContextAttributes a)
    {
        var w = channel.Command(GpuOp.WebGlCreateContext);
        w.Write(id);
        w.Write(width);
        w.Write(height);
        w.Write(a.Alpha);
        w.Write(a.Depth);
        w.Write(a.Stencil);
        w.Write(a.Antialias);
        w.Write(a.PremultipliedAlpha);
        w.Write(a.PreserveDrawingBuffer);
    }

    private void Attach(GpuChannel channel)
    {
        channel.Event += (kind, handle, message, _) =>
        {
            if (kind == GpuEventKind.WebGlWarning && handle == _id && channel == _channel)
            {
                Warning?.Invoke(message);
            }
        };
        channel.Broken += () =>
        {
            if (channel == _channel && !_disposed && !_lostByProcess)
            {
                _lostByProcess = true;
                _lostReported = false;
                Lost?.Invoke();
            }
        };
    }

    private void ReadState(BinaryReader r)
    {
        Width = r.ReadInt32();
        Height = r.ReadInt32();
        Attributes = new WebGlContextAttributes
        {
            Alpha = r.ReadBoolean(), Depth = r.ReadBoolean(), Stencil = r.ReadBoolean(), Antialias = r.ReadBoolean(),
            PremultipliedAlpha = r.ReadBoolean(), PreserveDrawingBuffer = r.ReadBoolean(),
        };
        var extensions = new string[r.ReadInt32()];
        for (var i = 0; i < extensions.Length; i++)
        {
            extensions[i] = r.ReadString();
        }

        SupportedExtensions = extensions;
    }

    private const int ContextLostWebGl = 0x9242;

    public int Width { get; private set; }

    public int Height { get; private set; }

    public WebGlContextAttributes Attributes { get; private set; } = new();

    public Action<string>? Warning { get; set; }

    public event Action? Lost;

    public bool IsContextLost => _lostByScript || _lostByProcess || _disposed;

    public IReadOnlyList<string> SupportedExtensions { get; private set; } = [];

    // A command of this context; a lost context drops it (WebGL: every call is a no-op).
    private BinaryWriter Command(GpuOp op, int upload = 0)
    {
        if (_lostByProcess || _disposed)
        {
            return BinaryWriter.Null;
        }

        var w = _channel.Command(op, upload);
        w.Write(_id);
        return w;
    }

    private BinaryReader? Call() => _lostByProcess || _disposed ? null : _channel.Call();

    private void WriteObject(BinaryWriter w, IWebGlObject? obj)
    {
        switch (obj)
        {
            case null:
                w.Write(0);
                w.Write((byte)0);
                break;
            case WebGlObjectProxy proxy when proxy.Context == this && proxy.Generation == _generation:
                w.Write(proxy.Id);
                w.Write((byte)proxy.Kind);
                break;
            default:
                // An object of another context, or of this one before it was restored: the GPU process refuses it.
                w.Write(-1);
                w.Write((byte)obj.Kind);
                break;
        }
    }

    private WebGlObjectProxy ReadObject(BinaryReader r)
    {
        var id = r.ReadInt32();
        var kind = (WebGlObjectKind)r.ReadByte();
        if (!_known.TryGetValue(id, out var proxy))
        {
            _known[id] = proxy = new WebGlObjectProxy(this, _generation, id, kind);
        }

        return proxy;
    }

    private WebGlObjectProxy? NewObject(WebGlObjectKind kind)
    {
        if (_lostByProcess || _disposed)
        {
            return null;
        }

        var proxy = new WebGlObjectProxy(this, _generation, _channel.NewId(), kind);
        _known[proxy.Id] = proxy;
        return proxy;
    }

    private object? ReadValue(BinaryReader r)
    {
        switch (r.ReadByte())
        {
            case 0: return null;
            case 1: return r.ReadInt32();
            case 2: return r.ReadSingle();
            case 3: return r.ReadBoolean();
            case 4: return r.ReadString();
            case 5: return Enumerable.Range(0, r.ReadInt32()).Select(_ => r.ReadInt32()).ToArray();
            case 6: return Enumerable.Range(0, r.ReadInt32()).Select(_ => r.ReadSingle()).ToArray();
            case 7: return Enumerable.Range(0, r.ReadInt32()).Select(_ => r.ReadBoolean()).ToArray();
            case 8: return ReadObject(r);
            case 9: return r.ReadInt64();
            case 10: return r.ReadDouble();
            case 11: return r.ReadUInt32();
            case 12: return Enumerable.Range(0, r.ReadInt32()).Select(_ => r.ReadUInt32()).ToArray();
            default: throw new InvalidDataException("Unknown WebGL value.");
        }
    }

    private object? Value(GpuOp op, Action<BinaryWriter> arguments)
    {
        arguments(Command(op));
        return Call() is { } r ? ReadValue(r) : null;
    }

    private void State(WebGlStateCall call, double a = 0, double b = 0, double c = 0, double d = 0)
    {
        var w = Command(GpuOp.WebGlState);
        w.Write((byte)call);
        w.Write(a);
        w.Write(b);
        w.Write(c);
        w.Write(d);
    }

    public bool Resize(int width, int height)
    {
        if (_askedSize == (width, height) || IsContextLost)
        {
            return false;
        }

        _askedSize = (width, height);
        var w = Command(GpuOp.WebGlResize);
        w.Write(width);
        w.Write(height);
        if (Call() is not { } r)
        {
            return false;
        }

        var created = r.ReadBoolean();
        (Width, Height) = (r.ReadInt32(), r.ReadInt32());
        return created;
    }

    public Bitmap? Snapshot()
    {
        Command(GpuOp.WebGlSnapshot);
        return Call()?.ReadBitmap(_channel.Shared);
    }

    public Bitmap? Present()
    {
        Command(GpuOp.WebGlPresent);
        return Call()?.ReadBitmap(_channel.Shared);
    }

    public bool EnableExtension(string name)
    {
        Command(GpuOp.WebGlEnableExtension).Write(name);
        return Call()?.ReadBoolean() ?? false;
    }

    public void LoseContext()
    {
        Command(GpuOp.WebGlLoseContext);
        _lostByScript = true;
    }

    public void RestoreContext()
    {
        if (_disposed)
        {
            return;
        }

        if (_lostByProcess)
        {
            // A new context in the restarted GPU process; the objects of the old one are invalid.
            if (_client.Channel() is not { } channel)
            {
                return;
            }

            var id = channel.NewId();
            WriteCreate(channel, id, _askedSize.Width, _askedSize.Height, _asked);
            if (channel.Call() is not { } created || !created.ReadBoolean())
            {
                return;
            }

            if (channel != _channel)
            {
                _channel = channel;
                Attach(channel);
            }

            _id = id;
            ReadState(created);
            _lostByProcess = false;
        }
        else
        {
            Command(GpuOp.WebGlRestoreContext);
            if (Call() is { } r)
            {
                ReadState(r);
            }
        }

        _lostByScript = false;
        _generation++;
        _known.Clear();
    }

    public int GetError()
    {
        if (_lostByProcess && !_disposed)
        {
            if (_lostReported)
            {
                return 0;
            }

            _lostReported = true;
            return ContextLostWebGl;
        }

        Command(GpuOp.WebGlGetError);
        return Call()?.ReadInt32() ?? 0;
    }

    public object? GetParameter(int pname) => Value(GpuOp.WebGlGetParameter, w => w.Write(pname));

    public void ActiveTexture(int texture) => State(WebGlStateCall.ActiveTexture, texture);
    public void BlendColor(float red, float green, float blue, float alpha) => State(WebGlStateCall.BlendColor, red, green, blue, alpha);
    public void BlendEquation(int mode) => State(WebGlStateCall.BlendEquation, mode);
    public void BlendEquationSeparate(int modeRgb, int modeAlpha) => State(WebGlStateCall.BlendEquationSeparate, modeRgb, modeAlpha);
    public void BlendFunc(int sfactor, int dfactor) => State(WebGlStateCall.BlendFunc, sfactor, dfactor);
    public void BlendFuncSeparate(int srcRgb, int dstRgb, int srcAlpha, int dstAlpha) =>
        State(WebGlStateCall.BlendFuncSeparate, srcRgb, dstRgb, srcAlpha, dstAlpha);
    public void ClearColor(float red, float green, float blue, float alpha) => State(WebGlStateCall.ClearColor, red, green, blue, alpha);
    public void ClearDepth(float depth) => State(WebGlStateCall.ClearDepth, depth);
    public void ClearStencil(int s) => State(WebGlStateCall.ClearStencil, s);
    public void ColorMask(bool red, bool green, bool blue, bool alpha) =>
        State(WebGlStateCall.ColorMask, red ? 1 : 0, green ? 1 : 0, blue ? 1 : 0, alpha ? 1 : 0);
    public void CullFace(int mode) => State(WebGlStateCall.CullFace, mode);
    public void DepthFunc(int func) => State(WebGlStateCall.DepthFunc, func);
    public void DepthMask(bool flag) => State(WebGlStateCall.DepthMask, flag ? 1 : 0);
    public void DepthRange(float zNear, float zFar) => State(WebGlStateCall.DepthRange, zNear, zFar);
    public void Disable(int cap) => State(WebGlStateCall.Disable, cap);
    public void Enable(int cap) => State(WebGlStateCall.Enable, cap);

    public bool IsEnabled(int cap)
    {
        Command(GpuOp.WebGlIsEnabled).Write(cap);
        return Call()?.ReadBoolean() ?? false;
    }

    public void FrontFace(int mode) => State(WebGlStateCall.FrontFace, mode);
    public void Hint(int target, int mode) => State(WebGlStateCall.Hint, target, mode);
    public void LineWidth(float width) => State(WebGlStateCall.LineWidth, width);
    public void PixelStorei(int pname, int param) => State(WebGlStateCall.PixelStorei, pname, param);
    public void PolygonOffset(float factor, float units) => State(WebGlStateCall.PolygonOffset, factor, units);
    public void SampleCoverage(float value, bool invert) => State(WebGlStateCall.SampleCoverage, value, invert ? 1 : 0);
    public void Scissor(int x, int y, int width, int height) => State(WebGlStateCall.Scissor, x, y, width, height);
    public void StencilFunc(int func, int reference, int mask) => State(WebGlStateCall.StencilFunc, func, reference, mask);
    public void StencilFuncSeparate(int face, int func, int reference, int mask) => State(WebGlStateCall.StencilFuncSeparate, face, func, reference, mask);
    public void StencilMask(int mask) => State(WebGlStateCall.StencilMask, mask);
    public void StencilMaskSeparate(int face, int mask) => State(WebGlStateCall.StencilMaskSeparate, face, mask);
    public void StencilOp(int fail, int zfail, int zpass) => State(WebGlStateCall.StencilOp, fail, zfail, zpass);
    public void StencilOpSeparate(int face, int fail, int zfail, int zpass) => State(WebGlStateCall.StencilOpSeparate, face, fail, zfail, zpass);
    public void Viewport(int x, int y, int width, int height) => State(WebGlStateCall.Viewport, x, y, width, height);
    public void Flush() => State(WebGlStateCall.Flush);

    public void Finish()
    {
        Command(GpuOp.WebGlFinish);
        Call();
    }

    public void Clear(int mask) => Command(GpuOp.WebGlClear).Write(mask);

    public void DrawArrays(int mode, int first, int count)
    {
        var w = Command(GpuOp.WebGlDrawArrays);
        w.Write(mode);
        w.Write(first);
        w.Write(count);
    }

    public void DrawElements(int mode, int count, int type, long offset)
    {
        var w = Command(GpuOp.WebGlDrawElements);
        w.Write(mode);
        w.Write(count);
        w.Write(type);
        w.Write(offset);
    }

    public void DrawArraysInstanced(int mode, int first, int count, int primcount)
    {
        var w = Command(GpuOp.WebGlDrawArraysInstanced);
        w.Write(mode);
        w.Write(first);
        w.Write(count);
        w.Write(primcount);
    }

    public void DrawElementsInstanced(int mode, int count, int type, long offset, int primcount)
    {
        var w = Command(GpuOp.WebGlDrawElementsInstanced);
        w.Write(mode);
        w.Write(count);
        w.Write(type);
        w.Write(offset);
        w.Write(primcount);
    }

    public void VertexAttribDivisor(int index, int divisor)
    {
        var w = Command(GpuOp.WebGlVertexAttribDivisor);
        w.Write(index);
        w.Write(divisor);
    }

    public void ReadPixels(int x, int y, int width, int height, int format, int type, Span<byte> pixels, WebGlArrayType arrayType)
    {
        var w = Command(GpuOp.WebGlReadPixels);
        foreach (var value in new[] { x, y, width, height, format, type, pixels.Length })
        {
            w.Write(value);
        }

        w.Write((byte)arrayType);
        if (Call() is { } r)
        {
            r.ReadData(_channel.Shared).CopyTo(pixels);
        }
    }

    private IWebGlObject? Create(WebGlObjectKind kind, int type = 0)
    {
        var proxy = NewObject(kind);
        if (proxy is null)
        {
            return null;
        }

        var w = Command(GpuOp.WebGlCreateObject);
        w.Write(proxy.Id);
        w.Write((byte)kind);
        w.Write(type);
        // A context that is lost by the script makes no objects; the GPU process says so.
        return _lostByScript ? Call() is { } r && r.ReadBoolean() ? proxy : null : proxy;
    }

    public IWebGlObject? CreateBuffer() => Create(WebGlObjectKind.Buffer);
    public IWebGlObject? CreateFramebuffer() => Create(WebGlObjectKind.Framebuffer);
    public IWebGlObject? CreateProgram() => Create(WebGlObjectKind.Program);
    public IWebGlObject? CreateRenderbuffer() => Create(WebGlObjectKind.Renderbuffer);

    public IWebGlObject? CreateShader(int type)
    {
        // An invalid type makes no shader (INVALID_ENUM): a round trip says whether it was made.
        var proxy = NewObject(WebGlObjectKind.Shader);
        if (proxy is null)
        {
            return null;
        }

        var w = Command(GpuOp.WebGlCreateObject);
        w.Write(proxy.Id);
        w.Write((byte)WebGlObjectKind.Shader);
        w.Write(type);
        return Call() is { } r && r.ReadBoolean() ? proxy : null;
    }

    public IWebGlObject? CreateTexture() => Create(WebGlObjectKind.Texture);

    public void Delete(IWebGlObject? obj)
    {
        // The GPU process forgets a deleted object, so deleting it again (a no-op in WebGL) stays here.
        var own = obj as WebGlObjectProxy is { } proxy && proxy.Context == this && proxy.Generation == _generation ? proxy : null;
        if (own is { Deleted: true })
        {
            return;
        }

        WriteObject(Command(GpuOp.WebGlDelete), obj);
        if (own is not null && !_lostByScript)
        {
            own.Deleted = true;
        }
    }

    public bool IsObject(IWebGlObject? obj)
    {
        WriteObject(Command(GpuOp.WebGlIsObject), obj);
        return Call()?.ReadBoolean() ?? false;
    }

    public void BindBuffer(int target, IWebGlObject? buffer)
    {
        var w = Command(GpuOp.WebGlBindBuffer);
        w.Write(target);
        WriteObject(w, buffer);
    }

    public void BufferData(int target, long size, int usage)
    {
        var w = Command(GpuOp.WebGlBufferDataSize);
        w.Write(target);
        w.Write(size);
        w.Write(usage);
    }

    public void BufferData(int target, ReadOnlySpan<byte> data, int usage)
    {
        var w = Command(GpuOp.WebGlBufferData, data.Length);
        w.Write(target);
        w.Write(usage);
        w.WriteData(data, _channel.Shared);
    }

    public void BufferSubData(int target, long offset, ReadOnlySpan<byte> data)
    {
        var w = Command(GpuOp.WebGlBufferSubData, data.Length);
        w.Write(target);
        w.Write(offset);
        w.WriteData(data, _channel.Shared);
    }

    public object? GetBufferParameter(int target, int pname) => Value(GpuOp.WebGlGetBufferParameter, w =>
    {
        w.Write(target);
        w.Write(pname);
    });

    public void BindFramebuffer(int target, IWebGlObject? framebuffer)
    {
        var w = Command(GpuOp.WebGlBindFramebuffer);
        w.Write(target);
        WriteObject(w, framebuffer);
    }

    public int CheckFramebufferStatus(int target)
    {
        Command(GpuOp.WebGlCheckFramebufferStatus).Write(target);
        return Call()?.ReadInt32() ?? 0;
    }

    public void FramebufferRenderbuffer(int target, int attachment, int renderbufferTarget, IWebGlObject? renderbuffer)
    {
        var w = Command(GpuOp.WebGlFramebufferRenderbuffer);
        w.Write(target);
        w.Write(attachment);
        w.Write(renderbufferTarget);
        WriteObject(w, renderbuffer);
    }

    public void FramebufferTexture2D(int target, int attachment, int textarget, IWebGlObject? texture, int level)
    {
        var w = Command(GpuOp.WebGlFramebufferTexture2D);
        w.Write(target);
        w.Write(attachment);
        w.Write(textarget);
        WriteObject(w, texture);
        w.Write(level);
    }

    public object? GetFramebufferAttachmentParameter(int target, int attachment, int pname) =>
        Value(GpuOp.WebGlGetFramebufferAttachmentParameter, w =>
        {
            w.Write(target);
            w.Write(attachment);
            w.Write(pname);
        });

    public void BindRenderbuffer(int target, IWebGlObject? renderbuffer)
    {
        var w = Command(GpuOp.WebGlBindRenderbuffer);
        w.Write(target);
        WriteObject(w, renderbuffer);
    }

    public void RenderbufferStorage(int target, int internalformat, int width, int height)
    {
        var w = Command(GpuOp.WebGlRenderbufferStorage);
        w.Write(target);
        w.Write(internalformat);
        w.Write(width);
        w.Write(height);
    }

    public object? GetRenderbufferParameter(int target, int pname) => Value(GpuOp.WebGlGetRenderbufferParameter, w =>
    {
        w.Write(target);
        w.Write(pname);
    });

    public void BindTexture(int target, IWebGlObject? texture)
    {
        var w = Command(GpuOp.WebGlBindTexture);
        w.Write(target);
        WriteObject(w, texture);
    }

    public void TexImage2D(int target, int level, int internalformat, int width, int height, int border, int format, int type,
        ReadOnlySpan<byte> pixels, bool hasPixels, WebGlArrayType arrayType)
    {
        var w = Command(GpuOp.WebGlTexImage2D, pixels.Length);
        foreach (var value in new[] { target, level, internalformat, width, height, border, format, type })
        {
            w.Write(value);
        }

        w.Write(hasPixels);
        w.Write((byte)arrayType);
        w.WriteData(pixels, _channel.Shared);
    }

    private void WriteSource(BinaryWriter w, WebGlPixels source)
    {
        w.Write(source.Width);
        w.Write(source.Height);
        w.Write(source.Premultiplied);
        w.WriteData(source.Rgba, _channel.Shared);
    }

    public void TexImage2D(int target, int level, int internalformat, int format, int type, WebGlPixels source)
    {
        var w = Command(GpuOp.WebGlTexImage2DSource, source.Rgba.Length);
        foreach (var value in new[] { target, level, internalformat, format, type })
        {
            w.Write(value);
        }

        WriteSource(w, source);
    }

    public void TexSubImage2D(int target, int level, int xoffset, int yoffset, int width, int height, int format, int type,
        ReadOnlySpan<byte> pixels, WebGlArrayType arrayType)
    {
        var w = Command(GpuOp.WebGlTexSubImage2D, pixels.Length);
        foreach (var value in new[] { target, level, xoffset, yoffset, width, height, format, type })
        {
            w.Write(value);
        }

        w.Write((byte)arrayType);
        w.WriteData(pixels, _channel.Shared);
    }

    public void TexSubImage2D(int target, int level, int xoffset, int yoffset, int format, int type, WebGlPixels source)
    {
        var w = Command(GpuOp.WebGlTexSubImage2DSource, source.Rgba.Length);
        foreach (var value in new[] { target, level, xoffset, yoffset, format, type })
        {
            w.Write(value);
        }

        WriteSource(w, source);
    }

    public void CompressedTexImage2D(int target, int level, int internalformat, int width, int height, int border, ReadOnlySpan<byte> data)
    {
        var w = Command(GpuOp.WebGlCompressedTexImage2D, data.Length);
        foreach (var value in new[] { target, level, internalformat, width, height, border })
        {
            w.Write(value);
        }

        w.WriteData(data, _channel.Shared);
    }

    public void CompressedTexSubImage2D(int target, int level, int xoffset, int yoffset, int width, int height, int format, ReadOnlySpan<byte> data)
    {
        var w = Command(GpuOp.WebGlCompressedTexSubImage2D, data.Length);
        foreach (var value in new[] { target, level, xoffset, yoffset, width, height, format })
        {
            w.Write(value);
        }

        w.WriteData(data, _channel.Shared);
    }

    public void CopyTexImage2D(int target, int level, int internalformat, int x, int y, int width, int height, int border)
    {
        var w = Command(GpuOp.WebGlCopyTexImage2D);
        foreach (var value in new[] { target, level, internalformat, x, y, width, height, border })
        {
            w.Write(value);
        }
    }

    public void CopyTexSubImage2D(int target, int level, int xoffset, int yoffset, int x, int y, int width, int height)
    {
        var w = Command(GpuOp.WebGlCopyTexSubImage2D);
        foreach (var value in new[] { target, level, xoffset, yoffset, x, y, width, height })
        {
            w.Write(value);
        }
    }

    public void GenerateMipmap(int target) => Command(GpuOp.WebGlGenerateMipmap).Write(target);

    public void TexParameterf(int target, int pname, float param)
    {
        var w = Command(GpuOp.WebGlTexParameterf);
        w.Write(target);
        w.Write(pname);
        w.Write(param);
    }

    public void TexParameteri(int target, int pname, int param)
    {
        var w = Command(GpuOp.WebGlTexParameteri);
        w.Write(target);
        w.Write(pname);
        w.Write(param);
    }

    public object? GetTexParameter(int target, int pname) => Value(GpuOp.WebGlGetTexParameter, w =>
    {
        w.Write(target);
        w.Write(pname);
    });

    public void ShaderSource(IWebGlObject? shader, string source)
    {
        var w = Command(GpuOp.WebGlShaderSource);
        WriteObject(w, shader);
        w.Write(source);
    }

    public void CompileShader(IWebGlObject? shader) => WriteObject(Command(GpuOp.WebGlCompileShader), shader);

    public object? GetShaderParameter(IWebGlObject? shader, int pname) => Value(GpuOp.WebGlGetShaderParameter, w =>
    {
        WriteObject(w, shader);
        w.Write(pname);
    });

    public string? GetShaderInfoLog(IWebGlObject? shader)
    {
        WriteObject(Command(GpuOp.WebGlGetShaderInfoLog), shader);
        return Call()?.ReadNullable();
    }

    public string? GetShaderSource(IWebGlObject? shader)
    {
        WriteObject(Command(GpuOp.WebGlGetShaderSource), shader);
        return Call()?.ReadNullable();
    }

    public WebGlShaderPrecisionFormat? GetShaderPrecisionFormat(int shaderType, int precisionType)
    {
        var w = Command(GpuOp.WebGlGetShaderPrecisionFormat);
        w.Write(shaderType);
        w.Write(precisionType);
        return Call() is { } r && r.ReadBoolean() ? new WebGlShaderPrecisionFormat(r.ReadInt32(), r.ReadInt32(), r.ReadInt32()) : null;
    }

    public void AttachShader(IWebGlObject? program, IWebGlObject? shader)
    {
        var w = Command(GpuOp.WebGlAttachShader);
        WriteObject(w, program);
        WriteObject(w, shader);
    }

    public void DetachShader(IWebGlObject? program, IWebGlObject? shader)
    {
        var w = Command(GpuOp.WebGlDetachShader);
        WriteObject(w, program);
        WriteObject(w, shader);
    }

    public IReadOnlyList<IWebGlObject>? GetAttachedShaders(IWebGlObject? program)
    {
        WriteObject(Command(GpuOp.WebGlGetAttachedShaders), program);
        if (Call() is not { } r)
        {
            return null;
        }

        var count = r.ReadInt32();
        return count < 0 ? null : Enumerable.Range(0, count).Select(_ => (IWebGlObject)ReadObject(r)).ToArray();
    }

    public void BindAttribLocation(IWebGlObject? program, int index, string name)
    {
        var w = Command(GpuOp.WebGlBindAttribLocation);
        WriteObject(w, program);
        w.Write(index);
        w.Write(name);
    }

    public void LinkProgram(IWebGlObject? program) => WriteObject(Command(GpuOp.WebGlLinkProgram), program);

    public void ValidateProgram(IWebGlObject? program) => WriteObject(Command(GpuOp.WebGlValidateProgram), program);

    public void UseProgram(IWebGlObject? program) => WriteObject(Command(GpuOp.WebGlUseProgram), program);

    public object? GetProgramParameter(IWebGlObject? program, int pname) => Value(GpuOp.WebGlGetProgramParameter, w =>
    {
        WriteObject(w, program);
        w.Write(pname);
    });

    public string? GetProgramInfoLog(IWebGlObject? program)
    {
        WriteObject(Command(GpuOp.WebGlGetProgramInfoLog), program);
        return Call()?.ReadNullable();
    }

    private WebGlActiveInfo? ActiveInfo(GpuOp op, IWebGlObject? program, int index)
    {
        var w = Command(op);
        WriteObject(w, program);
        w.Write(index);
        return Call() is { } r && r.ReadBoolean() ? new WebGlActiveInfo(r.ReadInt32(), r.ReadInt32(), r.ReadString()) : null;
    }

    public WebGlActiveInfo? GetActiveAttrib(IWebGlObject? program, int index) => ActiveInfo(GpuOp.WebGlGetActiveAttrib, program, index);

    public WebGlActiveInfo? GetActiveUniform(IWebGlObject? program, int index) => ActiveInfo(GpuOp.WebGlGetActiveUniform, program, index);

    public int GetAttribLocation(IWebGlObject? program, string name)
    {
        var w = Command(GpuOp.WebGlGetAttribLocation);
        WriteObject(w, program);
        w.Write(name);
        return Call()?.ReadInt32() ?? -1;
    }

    public IWebGlObject? GetUniformLocation(IWebGlObject? program, string name)
    {
        var proxy = NewObject(WebGlObjectKind.UniformLocation);
        if (proxy is null)
        {
            return null;
        }

        var w = Command(GpuOp.WebGlGetUniformLocation);
        WriteObject(w, program);
        w.Write(proxy.Id);
        w.Write(name);
        return Call() is { } r && r.ReadBoolean() ? proxy : null;
    }

    public object? GetUniform(IWebGlObject? program, IWebGlObject? location) => Value(GpuOp.WebGlGetUniform, w =>
    {
        WriteObject(w, program);
        WriteObject(w, location);
    });

    public void Uniformf(IWebGlObject? location, int components, ReadOnlySpan<float> values)
    {
        var bytes = MemoryMarshal.AsBytes(values);
        var w = Command(GpuOp.WebGlUniformf, bytes.Length);
        WriteObject(w, location);
        w.Write(components);
        w.WriteData(bytes, _channel.Shared);
    }

    public void Uniformi(IWebGlObject? location, int components, ReadOnlySpan<int> values)
    {
        var bytes = MemoryMarshal.AsBytes(values);
        var w = Command(GpuOp.WebGlUniformi, bytes.Length);
        WriteObject(w, location);
        w.Write(components);
        w.WriteData(bytes, _channel.Shared);
    }

    public void UniformMatrix(IWebGlObject? location, int dimension, bool transpose, ReadOnlySpan<float> values)
    {
        var bytes = MemoryMarshal.AsBytes(values);
        var w = Command(GpuOp.WebGlUniformMatrix, bytes.Length);
        WriteObject(w, location);
        w.Write(dimension);
        w.Write(transpose);
        w.WriteData(bytes, _channel.Shared);
    }

    public void DisableVertexAttribArray(int index) => State(WebGlStateCall.DisableVertexAttribArray, index);

    public void EnableVertexAttribArray(int index) => State(WebGlStateCall.EnableVertexAttribArray, index);

    public void VertexAttribf(int index, ReadOnlySpan<float> values)
    {
        var bytes = MemoryMarshal.AsBytes(values);
        var w = Command(GpuOp.WebGlVertexAttribf, bytes.Length);
        w.Write(index);
        w.WriteData(bytes, _channel.Shared);
    }

    public void VertexAttribPointer(int index, int size, int type, bool normalized, int stride, long offset)
    {
        var w = Command(GpuOp.WebGlVertexAttribPointer);
        w.Write(index);
        w.Write(size);
        w.Write(type);
        w.Write(normalized);
        w.Write(stride);
        w.Write(offset);
    }

    public object? GetVertexAttrib(int index, int pname) => Value(GpuOp.WebGlGetVertexAttrib, w =>
    {
        w.Write(index);
        w.Write(pname);
    });

    public long GetVertexAttribOffset(int index, int pname)
    {
        var w = Command(GpuOp.WebGlGetVertexAttribOffset);
        w.Write(index);
        w.Write(pname);
        return Call()?.ReadInt64() ?? 0;
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            if (!_lostByProcess)
            {
                _channel.Command(GpuOp.Release).Write(_id);
            }

            _disposed = true;
        }
    }
}

/// <summary>A WebGL object of a proxy context: its handle and the context's generation it was made in.</summary>
internal sealed class WebGlObjectProxy(WebGlContextProxy context, int generation, int id, WebGlObjectKind kind) : IWebGlObject
{
    public WebGlContextProxy Context { get; } = context;

    public int Generation { get; } = generation;

    public int Id { get; } = id;

    public WebGlObjectKind Kind { get; } = kind;

    /// <summary>Deleted by the script: the GPU process no longer knows its handle.</summary>
    public bool Deleted { get; set; }
}
