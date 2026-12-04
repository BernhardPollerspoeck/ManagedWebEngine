namespace ManagedWebEngine.Gpu.WebGl;

/// <summary>Object creation and deletion, buffers, renderbuffers and framebuffers with their completeness.</summary>
internal sealed partial class WebGlContext
{
    private GlBuffer? _arrayBuffer, _elementBuffer;
    private GlFramebuffer? _framebuffer;
    private GlRenderbuffer? _renderbuffer;
    private (GlTexture? Tex2D, GlTexture? Cube, GlTexture? Tex3D, GlTexture? Array)[] _textureUnits = [];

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
            GlBuffer b => b.Target != 0 || b.EverBound,
            GlFramebuffer f => f.EverBound,
            GlVertexArray v => v.EverBound,
            GlTransformFeedback t => t.EverBound,
            GlQuery q => q.Target != 0,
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

        if (obj is GlTransformFeedback { Active: true })
        {
            Fail(Gl.InvalidOperation, "deleteTransformFeedback", "transform feedback is active");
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

                if (_webgl2)
                {
                    // The generic and indexed bindings of the current state lose it too (OpenGL ES 3.0, section 2.10.1).
                    foreach (var target in new[] { Gl.CopyReadBuffer, Gl.CopyWriteBuffer, Gl.PixelPackBuffer, Gl.PixelUnpackBuffer,
                        Gl.TransformFeedbackBuffer, Gl.UniformBuffer })
                    {
                        if (BufferSlot(target) == buffer)
                        {
                            BufferSlot(target) = null;
                        }
                    }

                    foreach (var bindings in new[] { _uniformBindings, CurrentTransformFeedback.Buffers })
                    {
                        for (var i = 0; i < bindings.Length; i++)
                        {
                            if (bindings[i].Buffer == buffer)
                            {
                                bindings[i] = default;
                            }
                        }
                    }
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

                    if (_textureUnits[i].Tex3D == texture)
                    {
                        _textureUnits[i].Tex3D = null;
                    }

                    if (_textureUnits[i].Array == texture)
                    {
                        _textureUnits[i].Array = null;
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
                }

                if (_readFramebuffer == framebuffer)
                {
                    _readFramebuffer = null;
                }

                RestoreFramebufferBindings();
                _gl.DeleteFramebuffer(framebuffer.Name);
                break;
            case GlVertexArray vertexArray:
                if (_vertexArray == vertexArray)
                {
                    SwitchVertexArray(null);
                    _gl.BindVertexArray(0);
                }

                _gl.DeleteVertexArray(vertexArray.Name);
                break;
            case GlSampler sampler:
                for (var i = 0; i < _samplerUnits.Length; i++)
                {
                    if (_samplerUnits[i] == sampler)
                    {
                        _samplerUnits[i] = null;
                    }
                }

                _gl.DeleteSampler(sampler.Name);
                break;
            case GlQuery query:
                foreach (var (slot, active) in _activeQueries.ToList())
                {
                    if (active == query)
                    {
                        _activeQueries.Remove(slot);
                        _gl.EndQuery(query.Target);
                    }
                }

                _gl.DeleteQuery(query.Name);
                break;
            case GlSync sync:
                _gl.DeleteSync(sync.Handle);
                break;
            case GlTransformFeedback feedback:
                if (_transformFeedback == feedback)
                {
                    _transformFeedback = null;
                    _gl.BindTransformFeedback(0x8E22, 0);
                }

                _gl.DeleteTransformFeedback(feedback.Name);
                break;
            case GlShader shader:
                _gl.DeleteShader(shader.Name);
                break;
            case GlProgram program:
                _gl.DeleteProgram(program.Name);
                break;
        }
    }

    // A deleted image is detached from the bound framebuffers only (GL ES 2.0, section 4.4.5).
    private void DetachFromFramebuffer(GlObject image)
    {
        foreach (var framebuffer in new[] { _framebuffer, _readFramebuffer }.Distinct())
        {
            if (framebuffer is null)
            {
                continue;
            }

            foreach (var (point, attachment) in framebuffer.Attachments.ToList())
            {
                if (attachment.Object == image)
                {
                    framebuffer.Attachments.Remove(point);
                }
            }
        }
    }

    public void BindBuffer(int target, IWebGlObject? value)
    {
        if (!Begin() || !Check<GlBuffer>(value, "bindBuffer", out var buffer))
        {
            return;
        }

        if (!IsBufferTarget(target))
        {
            Fail(Gl.InvalidEnum, "bindBuffer", "invalid target");
            return;
        }

        if (buffer is not null && _webgl2)
        {
            if (!CheckBufferKind("bindBuffer", target, buffer))
            {
                return;
            }
        }
        else if (buffer is not null)
        {
            if (buffer.Target != 0 && buffer.Target != target)
            {
                Fail(Gl.InvalidOperation, "bindBuffer", "buffers can not be used with multiple targets");
                return;
            }

            buffer.Target = target;
        }

        BufferSlot(target) = buffer;

        _gl.BindBuffer(target, buffer?.Name ?? 0);
    }

    private GlBuffer? BoundBuffer(int target, string function, out bool valid)
    {
        valid = IsBufferTarget(target);
        if (!valid)
        {
            Fail(Gl.InvalidEnum, function, "invalid target");
            return null;
        }

        var buffer = BufferSlot(target);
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
        if (buffer.Target == Gl.ElementArrayBuffer)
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
        usage is Gl.StreamDraw or Gl.StaticDraw or Gl.DynamicDraw
        || (_webgl2 && usage is Gl.StreamRead or Gl.StreamCopy or Gl.StaticRead or Gl.StaticCopy or Gl.DynamicRead or Gl.DynamicCopy)
        || Fail(Gl.InvalidEnum, "bufferData", "invalid usage");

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
        buffer.Shadow = buffer.Target == Gl.ElementArrayBuffer ? data.ToArray() : null;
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

        if (!IsFramebufferTarget(target))
        {
            Fail(Gl.InvalidEnum, "bindFramebuffer", "invalid target");
            return;
        }

        if (framebuffer is not null)
        {
            framebuffer.EverBound = true;
        }

        if (target != Gl.ReadFramebuffer)
        {
            _framebuffer = framebuffer;
        }

        if (target != Gl.DrawFramebuffer)
        {
            _readFramebuffer = framebuffer;
        }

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
        if (Begin())
        {
            RenderbufferStorage("renderbufferStorage", target, 0, internalformat, width, height);
        }
    }

    private void RenderbufferStorage(string function, int target, int samples, int internalformat, int width, int height)
    {
        if (target != Gl.Renderbuffer)
        {
            Fail(Gl.InvalidEnum, function, "invalid target");
            return;
        }

        if (_renderbuffer is null)
        {
            Fail(Gl.InvalidOperation, function, "no bound renderbuffer");
            return;
        }

        var valid = internalformat is Gl.Rgba4 or Gl.Rgb565 or Gl.Rgb5A1 or Gl.DepthComponent16 or Gl.StencilIndex8 or Gl.DepthStencil
            || (_webgl2 && ((IsColorRenderable(internalformat) && !IsUnsized(internalformat))
                || internalformat is Gl.DepthComponent24 or Gl.DepthComponent32F or Gl.Depth24Stencil8 or Gl.Depth32FStencil8));
        if (!valid)
        {
            Fail(Gl.InvalidEnum, function, "invalid internalformat");
            return;
        }

        if (width < 0 || height < 0 || width > _maxRenderbufferSize || height > _maxRenderbufferSize || samples < 0)
        {
            Fail(Gl.InvalidValue, function, "size out of range");
            return;
        }

        if (samples > 0 && (FormatClass(internalformat) is 'i' or 'u' || samples > GetInt(Gl.MaxSamples, 4)))
        {
            Fail(Gl.InvalidOperation, function, "samples out of range");
            return;
        }

        // WebGL's DEPTH_STENCIL is the driver's packed format.
        var driverFormat = internalformat == Gl.DepthStencil ? (_packedDepthStencil ? Gl.Depth24Stencil8Oes : Gl.DepthComponent16) : internalformat;
        if (samples > 0)
        {
            _gl.RenderbufferStorageMultisample(target, samples, driverFormat, width, height);
        }
        else
        {
            _gl.RenderbufferStorage(target, driverFormat, width, height);
        }

        _renderbuffer.Width = width;
        _renderbuffer.Height = height;
        _renderbuffer.Samples = samples;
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

    private bool IsAttachmentPoint(int attachment) =>
        attachment is Gl.ColorAttachment0 or Gl.DepthAttachment or Gl.StencilAttachment or Gl.DepthStencilAttachment
        || (_webgl2 && attachment > Gl.ColorAttachment0 && attachment < Gl.ColorAttachment0 + _maxColorAttachments);

    public void FramebufferRenderbuffer(int target, int attachment, int renderbufferTarget, IWebGlObject? value)
    {
        if (!Begin() || !Check<GlRenderbuffer>(value, "framebufferRenderbuffer", out var renderbuffer))
        {
            return;
        }

        if (!IsFramebufferTarget(target) || renderbufferTarget != Gl.Renderbuffer || !IsAttachmentPoint(attachment))
        {
            Fail(Gl.InvalidEnum, "framebufferRenderbuffer", "invalid target or attachment");
            return;
        }

        if (FramebufferFor(target) is not { } framebuffer)
        {
            Fail(Gl.InvalidOperation, "framebufferRenderbuffer", "no framebuffer bound");
            return;
        }

        SetAttachment(framebuffer, attachment, renderbuffer is null ? null : new GlAttachment(renderbuffer, 0, 0));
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

        if (!IsFramebufferTarget(target) || !IsAttachmentPoint(attachment)
            || textarget is not (Gl.Texture2D or (>= Gl.TextureCubeMapPositiveX and <= Gl.TextureCubeMapNegativeZ)))
        {
            Fail(Gl.InvalidEnum, "framebufferTexture2D", "invalid target or attachment");
            return;
        }

        // WebGL 2 attaches any mipmap level (OpenGL ES 3.0, section 4.4.2.4).
        if (_webgl2 ? level < 0 || level > Math.Log2(_maxTextureSize) : level != 0)
        {
            Fail(Gl.InvalidValue, "framebufferTexture2D", _webgl2 ? "level out of range" : "level not 0");
            return;
        }

        if (FramebufferFor(target) is not { } framebuffer)
        {
            Fail(Gl.InvalidOperation, "framebufferTexture2D", "no framebuffer bound");
            return;
        }

        if (_webgl2 && texture is not null && texture.Target != (textarget == Gl.Texture2D ? Gl.Texture2D : Gl.TextureCubeMap))
        {
            Fail(Gl.InvalidOperation, "framebufferTexture2D", "textarget does not match the texture's target");
            return;
        }

        SetAttachment(framebuffer, attachment, texture is null ? null : new GlAttachment(texture, textarget, level));
        _gl.FramebufferTexture2D(target, attachment == Gl.DepthStencilAttachment ? Gl.DepthAttachment : attachment, textarget,
            texture?.Name ?? 0, level);
    }

    // WebGL 1.0, section 6.6: DEPTH_STENCIL_ATTACHMENT is its own attachment point beside DEPTH and STENCIL. In WebGL 2 it
    // sets both DEPTH and STENCIL (OpenGL ES 3.0, section 4.4.2).
    private void SetAttachment(GlFramebuffer framebuffer, int attachment, GlAttachment? value)
    {
        foreach (var point in _webgl2 && attachment == Gl.DepthStencilAttachment ? [Gl.DepthAttachment, Gl.StencilAttachment] : new[] { attachment })
        {
            if (value is { } attached)
            {
                framebuffer.Attachments[point] = attached;
            }
            else
            {
                framebuffer.Attachments.Remove(point);
            }
        }
    }

    public object? GetFramebufferAttachmentParameter(int target, int attachment, int pname)
    {
        if (!Begin())
        {
            return null;
        }

        if (!IsFramebufferTarget(target) || !IsAttachmentPoint(attachment))
        {
            Fail(Gl.InvalidEnum, "getFramebufferAttachmentParameter", "invalid target or attachment");
            return null;
        }

        if (FramebufferFor(target) is not { } framebuffer)
        {
            Fail(Gl.InvalidOperation, "getFramebufferAttachmentParameter", "no framebuffer bound");
            return null;
        }

        GlAttachment attached;
        if (_webgl2 && attachment == Gl.DepthStencilAttachment)
        {
            framebuffer.Attachments.TryGetValue(Gl.DepthAttachment, out attached);
            framebuffer.Attachments.TryGetValue(Gl.StencilAttachment, out var stencil);
            if (attached.Object != stencil.Object)
            {
                Fail(Gl.InvalidOperation, "getFramebufferAttachmentParameter", "different objects are bound to DEPTH and STENCIL");
                return null;
            }
        }
        else
        {
            framebuffer.Attachments.TryGetValue(attachment, out attached);
        }

        switch (pname)
        {
            case Gl.FramebufferAttachmentObjectType:
                return attached.Object switch { GlTexture => 0x1702, GlRenderbuffer => Gl.Renderbuffer, _ => 0 };
            case Gl.FramebufferAttachmentObjectName:
                return attached.Object;
            case Gl.FramebufferAttachmentTextureLevel when attached.Object is GlTexture:
                return attached.Level;
            case Gl.FramebufferAttachmentTextureCubeMapFace when attached.Object is GlTexture:
                return attached.TexTarget is >= Gl.TextureCubeMapPositiveX and <= Gl.TextureCubeMapNegativeZ ? attached.TexTarget : 0;
            case Gl.FramebufferAttachmentTextureLayer when _webgl2 && attached.Object is GlTexture:
                return attached.Layer;
            case >= 0x8210 and <= 0x8217 when _webgl2 && attached.Object is not null:
                // COLOR_ENCODING, COMPONENT_TYPE and the component sizes come from the driver.
                Span<int> driverValue = stackalloc int[1];
                _gl.GetFramebufferAttachmentParameteriv(target, attachment, pname, driverValue);
                return driverValue[0];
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

        if (!IsFramebufferTarget(target))
        {
            Fail(Gl.InvalidEnum, "checkFramebufferStatus", "invalid target");
            return 0;
        }

        return FramebufferStatus(FramebufferFor(target), target);
    }

    /// <summary>The bound framebuffer's completeness: WebGL's own rules first (WebGL 1.0, section 6.6), then the driver's.</summary>
    private int FramebufferStatus(GlFramebuffer? framebuffer, int target = Gl.Framebuffer)
    {
        if (framebuffer is null)
        {
            return Gl.FramebufferComplete;
        }

        if (_webgl2)
        {
            return FramebufferStatus2(framebuffer, target);
        }

        var attachments = framebuffer.Attachments;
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
    private bool CheckFramebuffer(string function) => CheckFramebuffer(function, _framebuffer);

    private bool CheckFramebuffer(string function, GlFramebuffer? framebuffer)
    {
        if (FramebufferStatus(framebuffer, framebuffer == _framebuffer ? Gl.DrawFramebuffer : Gl.ReadFramebuffer) != Gl.FramebufferComplete)
        {
            return Fail(Gl.InvalidFramebufferOperation, function, "framebuffer incomplete");
        }

        if (framebuffer is null)
        {
            return true;
        }

        var mask = 0;
        List<int>? colors = null;
        // Taken first: in WebGL 2 one depth-stencil renderbuffer sits at DEPTH and at STENCIL.
        foreach (var (point, attachment) in framebuffer.Attachments.Where(a => a.Value.Object is GlRenderbuffer { Initialized: false }).ToList())
        {
            if (_webgl2 && point != Gl.ColorAttachment0 && point >= Gl.ColorAttachment0 && attachment.Object is GlRenderbuffer other)
            {
                (colors ??= []).Add(point - Gl.ColorAttachment0);
                other.Initialized = true;
                continue;
            }

            if (attachment.Object is GlRenderbuffer renderbuffer)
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

        if (_webgl2 && (mask & Gl.ColorBufferBit) != 0)
        {
            // In WebGL 2 every color attachment is cleared by its draw buffer slot, with the clearBuffer of its kind.
            (colors ??= []).Add(0);
            mask &= ~Gl.ColorBufferBit;
        }

        if (mask != 0)
        {
            ClearWithDefaults(framebuffer.Name, mask);
        }

        if (colors is not null)
        {
            ClearColorAttachments(framebuffer, colors);
        }

        return true;
    }

    /// <summary>WebGL 2's completeness rules (WebGL 2.0, section 5.35; OpenGL ES 3.0, section 4.4.4), then the driver's.</summary>
    private int FramebufferStatus2(GlFramebuffer framebuffer, int target)
    {
        var attachments = framebuffer.Attachments;
        if (attachments.Count == 0)
        {
            return Gl.FramebufferIncompleteMissingAttachment;
        }

        if (attachments.TryGetValue(Gl.DepthAttachment, out var depth) && attachments.TryGetValue(Gl.StencilAttachment, out var stencil)
            && depth.Object != stencil.Object)
        {
            return Gl.FramebufferUnsupported;
        }

        int? samples = null;
        foreach (var (point, attachment) in attachments)
        {
            var format = AttachmentFormat(attachment);
            int width, height;
            switch (attachment.Object)
            {
                case GlRenderbuffer renderbuffer:
                    (width, height) = (renderbuffer.Width, renderbuffer.Height);
                    break;
                case GlTexture texture when texture.Levels.TryGetValue((attachment.TexTarget, attachment.Level), out var image):
                    (width, height) = (image.Width, image.Height);
                    if (texture.Images3.TryGetValue((attachment.TexTarget, attachment.Level), out var image3) && attachment.Layer >= image3.Depth
                        && Is3DTarget(texture.Target))
                    {
                        return Gl.FramebufferIncompleteAttachment;
                    }

                    break;
                default:
                    return Gl.FramebufferIncompleteAttachment;
            }

            var cls = FormatClass(format);
            var formatFits = point switch
            {
                Gl.DepthAttachment => cls is 'd' or 's' || format == Gl.DepthStencil,
                Gl.StencilAttachment => cls is 's' or 'x' || format == Gl.DepthStencil,
                Gl.DepthStencilAttachment => cls == 's' || format == Gl.DepthStencil,
                _ => IsColorRenderable(format),
            };
            if (!formatFits || width == 0 || height == 0)
            {
                return Gl.FramebufferIncompleteAttachment;
            }

            if (attachment.Object is GlRenderbuffer)
            {
                var count = ((GlRenderbuffer)attachment.Object).Samples;
                if (samples is { } known && known != count)
                {
                    return Gl.FramebufferIncompleteMultisample;
                }

                samples = count;
            }
        }

        return _gl.CheckFramebufferStatus(target == Gl.ReadFramebuffer ? Gl.ReadFramebuffer : Gl.DrawFramebuffer) is var driver and not 0
            ? driver : Gl.FramebufferComplete;
    }

    // Zeros the color attachments at these indices (their storage was never written), each through clearBuffer of its kind
    // with only its draw buffer set, then restores the framebuffer's draw buffers, the masks and the scissor test.
    private void ClearColorAttachments(GlFramebuffer framebuffer, List<int> indices)
    {
        Span<byte> colorMask = stackalloc byte[4];
        _gl.GetBooleanv(Gl.ColorWritemask, colorMask);
        var scissor = _gl.IsEnabled(Gl.ScissorTest);
        _gl.BindFramebuffer(Gl.DrawFramebuffer, framebuffer.Name);
        _gl.Disable(Gl.ScissorTest);
        _gl.ColorMask(true, true, true, true);
        foreach (var index in indices)
        {
            var buffers = new int[index + 1];
            buffers[index] = Gl.ColorAttachment0 + index;
            _gl.DrawBuffers(buffers);
            switch (FormatClass(AttachmentFormat(framebuffer.Attachments[Gl.ColorAttachment0 + index])))
            {
                case 'i':
                    _gl.ClearBufferiv(Gl.ColorName, index, [0, 0, 0, 0]);
                    break;
                case 'u':
                    _gl.ClearBufferuiv(Gl.ColorName, index, [0, 0, 0, 0]);
                    break;
                default:
                    _gl.ClearBufferfv(Gl.ColorName, index, [0, 0, 0, 0]);
                    break;
            }
        }

        _gl.DrawBuffers(framebuffer.DrawBuffers);
        _gl.ColorMask(colorMask[0] != 0, colorMask[1] != 0, colorMask[2] != 0, colorMask[3] != 0);
        if (scissor)
        {
            _gl.Enable(Gl.ScissorTest);
        }

        RestoreFramebufferBindings();
    }
}
