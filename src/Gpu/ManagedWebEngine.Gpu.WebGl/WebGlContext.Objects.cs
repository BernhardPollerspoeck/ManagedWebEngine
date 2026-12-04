namespace ManagedWebEngine.Gpu.WebGl;

/// <summary>Object creation and deletion, buffers, renderbuffers and framebuffers with their completeness.</summary>
internal sealed partial class WebGlContext
{
    private GlBuffer? _arrayBuffer, _elementBuffer;
    private GlFramebuffer? _framebuffer;
    private GlRenderbuffer? _renderbuffer;
    private (GlTexture? Tex2D, GlTexture? Cube)[] _textureUnits = [];

    public IWebGlObject? CreateBuffer() => Begin() ? new GlBuffer(this, _generation, _gl.GenBuffer()) : null;

    public IWebGlObject? CreateFramebuffer() => Begin() ? new GlFramebuffer(this, _generation, _gl.GenFramebuffer()) : null;

    public IWebGlObject? CreateProgram() => Begin() ? new GlProgram(this, _generation, _gl.CreateProgram()) : null;

    public IWebGlObject? CreateRenderbuffer() => Begin() ? new GlRenderbuffer(this, _generation, _gl.GenRenderbuffer()) : null;

    public IWebGlObject? CreateTexture() => Begin() ? new GlTexture(this, _generation, _gl.GenTexture()) : null;

    public IWebGlObject? CreateShader(int type)
    {
        if (!Begin())
        {
            return null;
        }

        if (type is not (Gl.VertexShader or Gl.FragmentShader))
        {
            Fail(Gl.InvalidEnum, "createShader", "invalid shader type");
            return null;
        }

        return new GlShader(this, _generation, _gl.CreateShader(type), type);
    }

    public bool IsObject(IWebGlObject? obj) =>
        !_lost && obj is GlObject o && o.Owner == this && o.Generation == _generation && !o.Deleted && o switch
        {
            GlBuffer b => b.Target != 0,
            GlFramebuffer f => f.EverBound,
            GlRenderbuffer r => r.EverBound,
            GlTexture t => t.Target != 0,
            _ => true,
        };

    public void Delete(IWebGlObject? value)
    {
        if (!Begin() || value is null)
        {
            return;
        }

        if (value is not GlObject obj || obj.Owner != this || obj.Generation != _generation)
        {
            Fail(Gl.InvalidOperation, "delete" + value.Kind, "object does not belong to this context");
            return;
        }

        if (obj.Deleted)
        {
            return;
        }

        obj.Deleted = true;
        switch (obj)
        {
            case GlBuffer buffer:
                if (_arrayBuffer == buffer)
                {
                    _arrayBuffer = null;
                }

                if (_elementBuffer == buffer)
                {
                    _elementBuffer = null;
                }

                foreach (var attrib in _attribs.Where(a => a.Buffer == buffer))
                {
                    attrib.Buffer = null;
                }

                _gl.DeleteBuffer(buffer.Name);
                break;
            case GlTexture texture:
                for (var i = 0; i < _textureUnits.Length; i++)
                {
                    if (_textureUnits[i].Tex2D == texture)
                    {
                        _textureUnits[i].Tex2D = null;
                    }

                    if (_textureUnits[i].Cube == texture)
                    {
                        _textureUnits[i].Cube = null;
                    }
                }

                DetachFromFramebuffer(texture);
                _gl.DeleteTexture(texture.Name);
                break;
            case GlRenderbuffer renderbuffer:
                if (_renderbuffer == renderbuffer)
                {
                    _renderbuffer = null;
                }

                DetachFromFramebuffer(renderbuffer);
                _gl.DeleteRenderbuffer(renderbuffer.Name);
                break;
            case GlFramebuffer framebuffer:
                if (_framebuffer == framebuffer)
                {
                    _framebuffer = null;
                    _gl.BindFramebuffer(Gl.Framebuffer, _fbo);
                }

                _gl.DeleteFramebuffer(framebuffer.Name);
                break;
            case GlShader shader:
                _gl.DeleteShader(shader.Name);
                break;
            case GlProgram program:
                _gl.DeleteProgram(program.Name);
                break;
        }
    }

    // A deleted image is detached from the bound framebuffer only (GL ES 2.0, section 4.4.5).
    private void DetachFromFramebuffer(GlObject image)
    {
        if (_framebuffer is null)
        {
            return;
        }

        foreach (var (point, attachment) in _framebuffer.Attachments.ToList())
        {
            if (attachment.Object == image)
            {
                _framebuffer.Attachments.Remove(point);
            }
        }
    }

    public void BindBuffer(int target, IWebGlObject? value)
    {
        if (!Begin() || !Check<GlBuffer>(value, "bindBuffer", out var buffer))
        {
            return;
        }

        if (target is not (Gl.ArrayBuffer or Gl.ElementArrayBuffer))
        {
            Fail(Gl.InvalidEnum, "bindBuffer", "invalid target");
            return;
        }

        if (buffer is not null)
        {
            if (buffer.Target != 0 && buffer.Target != target)
            {
                Fail(Gl.InvalidOperation, "bindBuffer", "buffers can not be used with multiple targets");
                return;
            }

            buffer.Target = target;
        }

        if (target == Gl.ArrayBuffer)
        {
            _arrayBuffer = buffer;
        }
        else
        {
            _elementBuffer = buffer;
        }

        _gl.BindBuffer(target, buffer?.Name ?? 0);
    }

    private GlBuffer? BoundBuffer(int target, string function, out bool valid)
    {
        valid = target is Gl.ArrayBuffer or Gl.ElementArrayBuffer;
        if (!valid)
        {
            Fail(Gl.InvalidEnum, function, "invalid target");
            return null;
        }

        var buffer = target == Gl.ArrayBuffer ? _arrayBuffer : _elementBuffer;
        if (buffer is null)
        {
            valid = false;
            Fail(Gl.InvalidOperation, function, "no buffer");
        }

        return buffer;
    }

    public void BufferData(int target, long size, int usage)
    {
        if (!Begin())
        {
            return;
        }

        var buffer = BoundBuffer(target, "bufferData", out var valid);
        if (!valid || buffer is null || !CheckUsage(usage))
        {
            return;
        }

        if (size < 0)
        {
            Fail(Gl.InvalidValue, "bufferData", "size < 0");
            return;
        }

        if (size > MaxBufferSize)
        {
            Fail(Gl.OutOfMemory, "bufferData", "cannot allocate buffer");
            return;
        }

        byte[]? shadow = null;
        if (target == Gl.ElementArrayBuffer)
        {
            try
            {
                shadow = new byte[size];
            }
            catch (OutOfMemoryException)
            {
                Fail(Gl.OutOfMemory, "bufferData", "cannot allocate buffer");
                return;
            }
        }

        // The driver's storage starts undefined: it is written with zeros in chunks, so nothing of the driver's memory shows.
        _gl.BufferData(target, (nint)size, [], usage);
        var zeros = new byte[(int)Math.Min(size, ZeroChunk)];
        for (long offset = 0; offset < size; offset += zeros.Length)
        {
            _gl.BufferSubData(target, (nint)offset, zeros.AsSpan(0, (int)Math.Min(zeros.Length, size - offset)));
        }

        buffer.Size = size;
        buffer.Usage = usage;
        buffer.Shadow = shadow;
    }

    // The largest buffer a page may ask for (Chrome refuses larger ones too), and the size of the zero writes.
    private const long MaxBufferSize = int.MaxValue;
    private const int ZeroChunk = 1 << 20;

    private bool CheckUsage(int usage) =>
        usage is Gl.StreamDraw or Gl.StaticDraw or Gl.DynamicDraw || Fail(Gl.InvalidEnum, "bufferData", "invalid usage");

    public void BufferData(int target, ReadOnlySpan<byte> data, int usage)
    {
        if (!Begin())
        {
            return;
        }

        var buffer = BoundBuffer(target, "bufferData", out var valid);
        if (!valid || buffer is null)
        {
            return;
        }

        if (!CheckUsage(usage))
        {
            return;
        }

        _gl.BufferData(target, data.Length, data, usage);
        buffer.Size = data.Length;
        buffer.Usage = usage;
        buffer.Shadow = target == Gl.ElementArrayBuffer ? data.ToArray() : null;
    }

    public void BufferSubData(int target, long offset, ReadOnlySpan<byte> data)
    {
        if (!Begin())
        {
            return;
        }

        var buffer = BoundBuffer(target, "bufferSubData", out var valid);
        if (!valid || buffer is null)
        {
            return;
        }

        if (offset < 0)
        {
            Fail(Gl.InvalidValue, "bufferSubData", "offset < 0");
            return;
        }

        if (offset + data.Length > buffer.Size)
        {
            Fail(Gl.InvalidValue, "bufferSubData", "buffer overflow");
            return;
        }

        _gl.BufferSubData(target, (nint)offset, data);
        if (buffer.Shadow is not null)
        {
            data.CopyTo(buffer.Shadow.AsSpan((int)offset));
        }
    }

    public object? GetBufferParameter(int target, int pname)
    {
        if (!Begin())
        {
            return null;
        }

        var buffer = BoundBuffer(target, "getBufferParameter", out var valid);
        if (!valid || buffer is null)
        {
            return null;
        }

        return pname switch
        {
            Gl.BufferSize => (int)buffer.Size,
            Gl.BufferUsage => buffer.Usage,
            _ => Invalid(Gl.InvalidEnum, "getBufferParameter", "invalid parameter name"),
        };
    }

    public void BindFramebuffer(int target, IWebGlObject? value)
    {
        if (!Begin() || !Check<GlFramebuffer>(value, "bindFramebuffer", out var framebuffer))
        {
            return;
        }

        if (target != Gl.Framebuffer)
        {
            Fail(Gl.InvalidEnum, "bindFramebuffer", "invalid target");
            return;
        }

        if (framebuffer is not null)
        {
            framebuffer.EverBound = true;
        }

        _framebuffer = framebuffer;
        _gl.BindFramebuffer(target, framebuffer?.Name ?? _fbo);
    }

    public void BindRenderbuffer(int target, IWebGlObject? value)
    {
        if (!Begin() || !Check<GlRenderbuffer>(value, "bindRenderbuffer", out var renderbuffer))
        {
            return;
        }

        if (target != Gl.Renderbuffer)
        {
            Fail(Gl.InvalidEnum, "bindRenderbuffer", "invalid target");
            return;
        }

        if (renderbuffer is not null)
        {
            renderbuffer.EverBound = true;
        }

        _renderbuffer = renderbuffer;
        _gl.BindRenderbuffer(target, renderbuffer?.Name ?? 0);
    }

    public void RenderbufferStorage(int target, int internalformat, int width, int height)
    {
        if (!Begin())
        {
            return;
        }

        if (target != Gl.Renderbuffer)
        {
            Fail(Gl.InvalidEnum, "renderbufferStorage", "invalid target");
            return;
        }

        if (_renderbuffer is null)
        {
            Fail(Gl.InvalidOperation, "renderbufferStorage", "no bound renderbuffer");
            return;
        }

        if (internalformat is not (Gl.Rgba4 or Gl.Rgb565 or Gl.Rgb5A1 or Gl.DepthComponent16 or Gl.StencilIndex8 or Gl.DepthStencil))
        {
            Fail(Gl.InvalidEnum, "renderbufferStorage", "invalid internalformat");
            return;
        }

        if (width < 0 || height < 0 || width > _maxRenderbufferSize || height > _maxRenderbufferSize)
        {
            Fail(Gl.InvalidValue, "renderbufferStorage", "size out of range");
            return;
        }

        // WebGL's DEPTH_STENCIL is the driver's packed format.
        _gl.RenderbufferStorage(target, internalformat == Gl.DepthStencil ? (_packedDepthStencil ? Gl.Depth24Stencil8Oes : Gl.DepthComponent16) : internalformat,
            width, height);
        _renderbuffer.Width = width;
        _renderbuffer.Height = height;
        _renderbuffer.InternalFormat = internalformat;
        _renderbuffer.Initialized = false;
    }

    public object? GetRenderbufferParameter(int target, int pname)
    {
        if (!Begin())
        {
            return null;
        }

        if (target != Gl.Renderbuffer)
        {
            Fail(Gl.InvalidEnum, "getRenderbufferParameter", "invalid target");
            return null;
        }

        if (_renderbuffer is null)
        {
            Fail(Gl.InvalidOperation, "getRenderbufferParameter", "no renderbuffer bound");
            return null;
        }

        switch (pname)
        {
            case Gl.RenderbufferWidth:
                return _renderbuffer.Width;
            case Gl.RenderbufferHeight:
                return _renderbuffer.Height;
            case Gl.RenderbufferInternalFormat:
                return _renderbuffer.InternalFormat;
            case >= Gl.RenderbufferRedSize and <= Gl.RenderbufferStencilSize:
                Span<int> value = stackalloc int[1];
                _gl.GetRenderbufferParameteriv(target, pname, value);
                return value[0];
            default:
                Fail(Gl.InvalidEnum, "getRenderbufferParameter", "invalid parameter name");
                return null;
        }
    }

    private static bool IsAttachmentPoint(int attachment) =>
        attachment is Gl.ColorAttachment0 or Gl.DepthAttachment or Gl.StencilAttachment or Gl.DepthStencilAttachment;

    public void FramebufferRenderbuffer(int target, int attachment, int renderbufferTarget, IWebGlObject? value)
    {
        if (!Begin() || !Check<GlRenderbuffer>(value, "framebufferRenderbuffer", out var renderbuffer))
        {
            return;
        }

        if (target != Gl.Framebuffer || renderbufferTarget != Gl.Renderbuffer || !IsAttachmentPoint(attachment))
        {
            Fail(Gl.InvalidEnum, "framebufferRenderbuffer", "invalid target or attachment");
            return;
        }

        if (_framebuffer is null)
        {
            Fail(Gl.InvalidOperation, "framebufferRenderbuffer", "no framebuffer bound");
            return;
        }

        SetAttachment(attachment, renderbuffer is null ? null : new GlAttachment(renderbuffer, 0, 0));
        var name = renderbuffer?.Name ?? 0;
        if (attachment == Gl.DepthStencilAttachment)
        {
            _gl.FramebufferRenderbuffer(target, Gl.DepthAttachment, renderbufferTarget, name);
            _gl.FramebufferRenderbuffer(target, Gl.StencilAttachment, renderbufferTarget, name);
        }
        else
        {
            _gl.FramebufferRenderbuffer(target, attachment, renderbufferTarget, name);
        }
    }

    public void FramebufferTexture2D(int target, int attachment, int textarget, IWebGlObject? value, int level)
    {
        if (!Begin() || !Check<GlTexture>(value, "framebufferTexture2D", out var texture))
        {
            return;
        }

        if (target != Gl.Framebuffer || !IsAttachmentPoint(attachment)
            || textarget is not (Gl.Texture2D or (>= Gl.TextureCubeMapPositiveX and <= Gl.TextureCubeMapNegativeZ)))
        {
            Fail(Gl.InvalidEnum, "framebufferTexture2D", "invalid target or attachment");
            return;
        }

        if (level != 0)
        {
            Fail(Gl.InvalidValue, "framebufferTexture2D", "level not 0");
            return;
        }

        if (_framebuffer is null)
        {
            Fail(Gl.InvalidOperation, "framebufferTexture2D", "no framebuffer bound");
            return;
        }

        SetAttachment(attachment, texture is null ? null : new GlAttachment(texture, textarget, level));
        _gl.FramebufferTexture2D(target, attachment == Gl.DepthStencilAttachment ? Gl.DepthAttachment : attachment, textarget,
            texture?.Name ?? 0, level);
    }

    // WebGL 1.0, section 6.6: DEPTH_STENCIL_ATTACHMENT is its own attachment point beside DEPTH and STENCIL.
    private void SetAttachment(int attachment, GlAttachment? value)
    {
        if (value is { } attached)
        {
            _framebuffer!.Attachments[attachment] = attached;
        }
        else
        {
            _framebuffer!.Attachments.Remove(attachment);
        }
    }

    public object? GetFramebufferAttachmentParameter(int target, int attachment, int pname)
    {
        if (!Begin())
        {
            return null;
        }

        if (target != Gl.Framebuffer || !IsAttachmentPoint(attachment))
        {
            Fail(Gl.InvalidEnum, "getFramebufferAttachmentParameter", "invalid target or attachment");
            return null;
        }

        if (_framebuffer is null)
        {
            Fail(Gl.InvalidOperation, "getFramebufferAttachmentParameter", "no framebuffer bound");
            return null;
        }

        _framebuffer.Attachments.TryGetValue(attachment, out var attached);
        switch (pname)
        {
            case Gl.FramebufferAttachmentObjectType:
                return attached.Object switch { GlTexture => 0x1702, GlRenderbuffer => Gl.Renderbuffer, _ => 0 };
            case Gl.FramebufferAttachmentObjectName:
                return attached.Object;
            case Gl.FramebufferAttachmentTextureLevel when attached.Object is GlTexture:
                return attached.Level;
            case Gl.FramebufferAttachmentTextureCubeMapFace when attached.Object is GlTexture:
                return attached.TexTarget == Gl.Texture2D ? 0 : attached.TexTarget;
            default:
                Fail(Gl.InvalidEnum, "getFramebufferAttachmentParameter", "invalid parameter name");
                return null;
        }
    }

    public int CheckFramebufferStatus(int target)
    {
        if (!Begin())
        {
            return 0;
        }

        if (target != Gl.Framebuffer)
        {
            Fail(Gl.InvalidEnum, "checkFramebufferStatus", "invalid target");
            return 0;
        }

        return FramebufferStatus();
    }

    /// <summary>The bound framebuffer's completeness: WebGL's own rules first (WebGL 1.0, section 6.6), then the driver's.</summary>
    private int FramebufferStatus()
    {
        if (_framebuffer is null)
        {
            return Gl.FramebufferComplete;
        }

        var attachments = _framebuffer.Attachments;
        if (attachments.Count == 0)
        {
            return Gl.FramebufferIncompleteMissingAttachment;
        }

        var hasDepth = attachments.ContainsKey(Gl.DepthAttachment);
        var hasStencil = attachments.ContainsKey(Gl.StencilAttachment);
        var hasDepthStencil = attachments.ContainsKey(Gl.DepthStencilAttachment);
        if ((hasDepth ? 1 : 0) + (hasStencil ? 1 : 0) + (hasDepthStencil ? 1 : 0) > 1)
        {
            return Gl.FramebufferUnsupported;
        }

        (int Width, int Height)? size = null;
        foreach (var (point, attachment) in attachments)
        {
            int width, height, format;
            switch (attachment.Object)
            {
                case GlRenderbuffer renderbuffer:
                    (width, height, format) = (renderbuffer.Width, renderbuffer.Height, renderbuffer.InternalFormat);
                    break;
                case GlTexture texture when texture.Levels.TryGetValue((attachment.TexTarget, attachment.Level), out var image):
                    (width, height) = (image.Width, image.Height);
                    format = image.Type == Gl.UnsignedByte && image.Format is Gl.Rgba or Gl.Rgb ? Gl.Rgba
                        : image.Type == Gl.Float && image.Format is Gl.Rgba && Has("OES_texture_float") ? Gl.Rgba : 0;
                    break;
                default:
                    return Gl.FramebufferIncompleteAttachment;
            }

            var formatFits = point switch
            {
                Gl.ColorAttachment0 => format is Gl.Rgba4 or Gl.Rgb5A1 or Gl.Rgb565 or Gl.Rgba,
                Gl.DepthAttachment => format == Gl.DepthComponent16,
                Gl.StencilAttachment => format == Gl.StencilIndex8,
                _ => format == Gl.DepthStencil,
            };
            if (!formatFits || width == 0 || height == 0)
            {
                return Gl.FramebufferIncompleteAttachment;
            }

            if (size is { } known && known != (width, height))
            {
                return Gl.FramebufferIncompleteDimensions;
            }

            size = (width, height);
        }

        return _gl.CheckFramebufferStatus(Gl.Framebuffer) is var driver and not 0 ? driver : Gl.FramebufferComplete;
    }

    // Draws, clears, reads and copies need a complete framebuffer; its renderbuffers whose storage was never written are
    // cleared first, so no page reads what the driver's memory held (WebGL 1.0, section 4.1).
    private bool CheckFramebuffer(string function)
    {
        if (FramebufferStatus() != Gl.FramebufferComplete)
        {
            return Fail(Gl.InvalidFramebufferOperation, function, "framebuffer incomplete");
        }

        if (_framebuffer is null)
        {
            return true;
        }

        var mask = 0;
        foreach (var (point, attachment) in _framebuffer.Attachments)
        {
            if (attachment.Object is GlRenderbuffer { Initialized: false } renderbuffer)
            {
                mask |= point switch
                {
                    Gl.ColorAttachment0 => Gl.ColorBufferBit,
                    Gl.DepthAttachment => Gl.DepthBufferBit,
                    Gl.StencilAttachment => Gl.StencilBufferBit,
                    _ => Gl.DepthBufferBit | Gl.StencilBufferBit,
                };
                renderbuffer.Initialized = true;
            }
        }

        if (mask != 0)
        {
            ClearWithDefaults(_framebuffer.Name, mask);
        }

        return true;
    }
}
