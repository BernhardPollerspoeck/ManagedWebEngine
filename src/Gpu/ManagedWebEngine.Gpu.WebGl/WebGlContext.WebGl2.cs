namespace ManagedWebEngine.Gpu.WebGl;

/// <summary>
/// WebGL 2.0 (#1221): the OpenGL ES 3.0 additions with WebGL 2.0's rules in front of the driver: vertex array objects,
/// the new buffer targets and indexed bindings (uniform buffers, transform feedback), samplers, queries, sync objects,
/// transform feedback, framebuffer blits, draw and read buffers, and the buffer and pixel copies.
/// </summary>
internal sealed partial class WebGlContext : IWebGl2Context
{
    private readonly bool _webgl2;

    private sealed class GlVertexArray(WebGlContext owner, int generation, uint name, VertexAttrib[] attribs) : GlObject(owner, generation, name)
    {
        public override WebGlObjectKind Kind => WebGlObjectKind.VertexArrayObject;

        public VertexAttrib[] Attribs { get; } = attribs;

        public GlBuffer? ElementBuffer { get; set; }

        public bool EverBound { get; set; }
    }

    // The bound vertex array object (null: the default one), and the default one's arrays and element buffer while another is bound.
    private GlVertexArray? _vertexArray;
    private VertexAttrib[] _defaultAttribs = [];
    private GlBuffer? _defaultElementBuffer;

    // The generic bindings of the WebGL 2 targets.
    private GlBuffer? _copyReadBuffer, _copyWriteBuffer, _pixelPackBuffer, _pixelUnpackBuffer, _uniformBuffer, _transformFeedbackBuffer;
    private GlIndexedBinding[] _uniformBindings = [];
    private GlSampler?[] _samplerUnits = [];
    private readonly Dictionary<int, GlQuery> _activeQueries = [];
    private GlTransformFeedback? _transformFeedback;
    private GlTransformFeedback _defaultTransformFeedback = null!;
    private GlFramebuffer? _readFramebuffer;
    private int[] _defaultDrawBuffers = [Gl.BackName];
    private int _defaultReadBuffer = Gl.BackName;
    private int _maxColorAttachments = 1, _maxDrawBuffers = 1, _max3DTextureSize, _maxArrayLayers, _maxUniformBufferBindings,
        _maxTransformFeedbackSeparateAttribs, _uniformBufferOffsetAlignment = 1;

    private GlTransformFeedback CurrentTransformFeedback => _transformFeedback ?? _defaultTransformFeedback;

    private bool TransformFeedbackRunning => _webgl2 && CurrentTransformFeedback is { Active: true, Paused: false };

    private void InitializeWebGl2()
    {
        if (!_webgl2)
        {
            return;
        }

        _maxColorAttachments = Math.Max(1, GetInt(Gl.MaxColorAttachments, 4));
        _maxDrawBuffers = Math.Max(1, GetInt(Gl.MaxDrawBuffers, 4));
        _max3DTextureSize = GetInt(Gl.Max3DTextureSize, 256);
        _maxArrayLayers = GetInt(Gl.MaxArrayTextureLayers, 256);
        _maxUniformBufferBindings = GetInt(Gl.MaxUniformBufferBindings, 24);
        _maxTransformFeedbackSeparateAttribs = GetInt(Gl.MaxTransformFeedbackSeparateAttribs, 4);
        _uniformBufferOffsetAlignment = GetInt(Gl.UniformBufferOffsetAlignment, 256);
        _uniformBindings = new GlIndexedBinding[_maxUniformBufferBindings];
        _samplerUnits = new GlSampler?[_maxTextureUnits];
        _activeQueries.Clear();
        _defaultTransformFeedback = new GlTransformFeedback(this, _generation, 0, _maxTransformFeedbackSeparateAttribs);
        _transformFeedback = null;
        _vertexArray = null;
        _defaultAttribs = _attribs;
        _defaultElementBuffer = null;
        _copyReadBuffer = _copyWriteBuffer = _pixelPackBuffer = _pixelUnpackBuffer = _uniformBuffer = _transformFeedbackBuffer = null;
        _readFramebuffer = null;
        _defaultDrawBuffers = [Gl.BackName];
        _defaultReadBuffer = Gl.BackName;
        _unpackRowLength = _unpackImageHeight = _unpackSkipPixels = _unpackSkipRows = _unpackSkipImages = 0;
        _packRowLength = _packSkipPixels = _packSkipRows = 0;
    }

    // ---- Buffers ----

    private bool IsBufferTarget(int target) => target is Gl.ArrayBuffer or Gl.ElementArrayBuffer
        || (_webgl2 && target is Gl.CopyReadBuffer or Gl.CopyWriteBuffer or Gl.PixelPackBuffer or Gl.PixelUnpackBuffer
            or Gl.TransformFeedbackBuffer or Gl.UniformBuffer);

    // The generic binding of a buffer target.
    private ref GlBuffer? BufferSlot(int target)
    {
        switch (target)
        {
            case Gl.ArrayBuffer:
                return ref _arrayBuffer;
            case Gl.ElementArrayBuffer:
                return ref _elementBuffer;
            case Gl.CopyReadBuffer:
                return ref _copyReadBuffer;
            case Gl.CopyWriteBuffer:
                return ref _copyWriteBuffer;
            case Gl.PixelPackBuffer:
                return ref _pixelPackBuffer;
            case Gl.PixelUnpackBuffer:
                return ref _pixelUnpackBuffer;
            case Gl.TransformFeedbackBuffer:
                return ref _transformFeedbackBuffer;
            default:
                return ref _uniformBuffer;
        }
    }

    /// <summary>
    /// WebGL 2.0, section 5.1: a buffer that held element indices is never bound to another data target and the other way
    /// round; the copy targets take either kind. The first data binding fixes the kind.
    /// </summary>
    private bool CheckBufferKind(string function, int target, GlBuffer buffer)
    {
        buffer.EverBound = true;
        if (target is Gl.CopyReadBuffer or Gl.CopyWriteBuffer)
        {
            return true;
        }

        var kind = target == Gl.ElementArrayBuffer ? Gl.ElementArrayBuffer : Gl.ArrayBuffer;
        if (buffer.Target != 0 && buffer.Target != kind)
        {
            return Fail(Gl.InvalidOperation, function, "buffers can not be used with multiple targets");
        }

        if (buffer.Target == 0 && kind == Gl.ElementArrayBuffer && buffer.Size > 0)
        {
            // Data written through a copy target before: the index checks need its copy.
            var shadow = new byte[buffer.Size];
            _gl.BindBuffer(Gl.CopyReadBuffer, buffer.Name);
            _gl.GetBufferSubData(Gl.CopyReadBuffer, 0, shadow);
            _gl.BindBuffer(Gl.CopyReadBuffer, _copyReadBuffer?.Name ?? 0);
            buffer.Shadow = shadow;
        }

        buffer.Target = kind;
        return true;
    }

    public void BindBufferBase(int target, int index, IWebGlObject? buffer) => BindIndexed("bindBufferBase", target, index, buffer, 0, 0, range: false);

    public void BindBufferRange(int target, int index, IWebGlObject? buffer, long offset, long size) =>
        BindIndexed("bindBufferRange", target, index, buffer, offset, size, range: true);

    private void BindIndexed(string function, int target, int index, IWebGlObject? value, long offset, long size, bool range)
    {
        if (!Begin() || !Check<GlBuffer>(value, function, out var buffer))
        {
            return;
        }

        if (target is not (Gl.TransformFeedbackBuffer or Gl.UniformBuffer))
        {
            Fail(Gl.InvalidEnum, function, "invalid target");
            return;
        }

        var bindings = target == Gl.UniformBuffer ? _uniformBindings : CurrentTransformFeedback.Buffers;
        if (index < 0 || index >= bindings.Length)
        {
            Fail(Gl.InvalidValue, function, "index out of range");
            return;
        }

        if (target == Gl.TransformFeedbackBuffer && CurrentTransformFeedback.Active)
        {
            Fail(Gl.InvalidOperation, function, "transform feedback is active");
            return;
        }

        if (range && buffer is not null)
        {
            if (offset < 0 || size <= 0)
            {
                Fail(Gl.InvalidValue, function, offset < 0 ? "offset < 0" : "size <= 0");
                return;
            }

            var alignment = target == Gl.UniformBuffer ? _uniformBufferOffsetAlignment : 4;
            if (offset % alignment != 0 || (target == Gl.TransformFeedbackBuffer && size % 4 != 0))
            {
                Fail(Gl.InvalidValue, function, "offset or size not aligned");
                return;
            }
        }

        if (buffer is not null && !CheckBufferKind(function, target, buffer))
        {
            return;
        }

        bindings[index] = new GlIndexedBinding(buffer, range ? offset : 0, range ? size : 0);
        BufferSlot(target) = buffer;
        if (range && buffer is not null)
        {
            _gl.BindBufferRange(target, (uint)index, buffer.Name, (nint)offset, (nint)size);
        }
        else
        {
            _gl.BindBufferBase(target, (uint)index, buffer?.Name ?? 0);
        }
    }

    // A buffer the active, unpaused transform feedback writes into may not be read or written otherwise (WebGL 2.0, section 5.1).
    private bool IsCapturing(GlBuffer? buffer) =>
        buffer is not null && TransformFeedbackRunning && CurrentTransformFeedback.Buffers.Any(b => b.Buffer == buffer);

    public void CopyBufferSubData(int readTarget, int writeTarget, long readOffset, long writeOffset, long size)
    {
        const string function = "copyBufferSubData";
        if (!Begin())
        {
            return;
        }

        var source = BoundBuffer(readTarget, function, out var valid);
        if (!valid)
        {
            return;
        }

        var target = BoundBuffer(writeTarget, function, out valid);
        if (!valid || source is null || target is null)
        {
            return;
        }

        if (readOffset < 0 || writeOffset < 0 || size < 0)
        {
            Fail(Gl.InvalidValue, function, "offset or size < 0");
            return;
        }

        if (readOffset + size > source.Size || writeOffset + size > target.Size)
        {
            Fail(Gl.InvalidValue, function, "buffer overflow");
            return;
        }

        if (source == target && Math.Max(readOffset, writeOffset) < Math.Min(readOffset, writeOffset) + size)
        {
            Fail(Gl.InvalidValue, function, "ranges overlap");
            return;
        }

        if ((source.Target == Gl.ElementArrayBuffer) != (target.Target == Gl.ElementArrayBuffer) && source.Target != 0 && target.Target != 0)
        {
            Fail(Gl.InvalidOperation, function, "cannot copy between element array and other buffers");
            return;
        }

        if (IsCapturing(source) || IsCapturing(target))
        {
            Fail(Gl.InvalidOperation, function, "buffer is bound for transform feedback");
            return;
        }

        _gl.CopyBufferSubData(readTarget, writeTarget, (nint)readOffset, (nint)writeOffset, (nint)size);
        if (target.Shadow is not null)
        {
            if (source.Shadow is not null)
            {
                source.Shadow.AsSpan((int)readOffset, (int)size).CopyTo(target.Shadow.AsSpan((int)writeOffset));
            }
            else
            {
                _gl.GetBufferSubData(writeTarget, (nint)writeOffset, target.Shadow.AsSpan((int)writeOffset, (int)size));
            }
        }
    }

    public void GetBufferSubData(int target, long srcByteOffset, Span<byte> destination)
    {
        const string function = "getBufferSubData";
        if (!Begin())
        {
            return;
        }

        var buffer = BoundBuffer(target, function, out var valid);
        if (!valid || buffer is null)
        {
            return;
        }

        if (srcByteOffset < 0)
        {
            Fail(Gl.InvalidValue, function, "offset < 0");
            return;
        }

        if (srcByteOffset + destination.Length > buffer.Size)
        {
            Fail(Gl.InvalidValue, function, "buffer overflow");
            return;
        }

        if (IsCapturing(buffer))
        {
            Fail(Gl.InvalidOperation, function, "buffer is bound for transform feedback");
            return;
        }

        _gl.GetBufferSubData(target, (nint)srcByteOffset, destination);
    }

    public object? GetIndexedParameter(int target, int index)
    {
        const string function = "getIndexedParameter";
        if (!Begin())
        {
            return null;
        }

        GlIndexedBinding[] bindings;
        switch (target)
        {
            case Gl.TransformFeedbackBufferBinding or Gl.TransformFeedbackBufferStart or Gl.TransformFeedbackBufferSize:
                bindings = CurrentTransformFeedback.Buffers;
                break;
            case Gl.UniformBufferBinding or Gl.UniformBufferStart or Gl.UniformBufferSize:
                bindings = _uniformBindings;
                break;
            default:
                return Invalid(Gl.InvalidEnum, function, "invalid parameter name");
        }

        if (index < 0 || index >= bindings.Length)
        {
            return Invalid(Gl.InvalidValue, function, "index out of range");
        }

        var binding = bindings[index];
        return target switch
        {
            Gl.TransformFeedbackBufferBinding or Gl.UniformBufferBinding => binding.Buffer,
            Gl.TransformFeedbackBufferStart or Gl.UniformBufferStart => binding.Offset,
            _ => binding.Size,
        };
    }

    // ---- Vertex array objects ----

    public IWebGlObject? CreateVertexArray()
    {
        if (!Begin())
        {
            return null;
        }

        var attribs = new VertexAttrib[_maxVertexAttribs];
        for (var i = 0; i < attribs.Length; i++)
        {
            attribs[i] = new VertexAttrib();
        }

        return new GlVertexArray(this, _generation, _gl.GenVertexArray(), attribs);
    }

    public void BindVertexArray(IWebGlObject? value)
    {
        if (!Begin() || !Check<GlVertexArray>(value, "bindVertexArray", out var vertexArray))
        {
            return;
        }

        SwitchVertexArray(vertexArray);
        _gl.BindVertexArray(vertexArray?.Name ?? 0);
    }

    // The arrays of the vertex array object become the current ones; the generic attribute values are context state and move along.
    private void SwitchVertexArray(GlVertexArray? vertexArray)
    {
        if (_vertexArray is null)
        {
            _defaultElementBuffer = _elementBuffer;
        }
        else
        {
            _vertexArray.ElementBuffer = _elementBuffer;
        }

        var attribs = vertexArray?.Attribs ?? _defaultAttribs;
        for (var i = 0; i < attribs.Length; i++)
        {
            (attribs[i].Current, attribs[i].CurrentInts, attribs[i].CurrentKind) = (_attribs[i].Current, _attribs[i].CurrentInts, _attribs[i].CurrentKind);
        }

        _attribs = attribs;
        _elementBuffer = vertexArray is null ? _defaultElementBuffer : vertexArray.ElementBuffer;
        if (vertexArray is not null)
        {
            vertexArray.EverBound = true;
        }

        _vertexArray = vertexArray;
    }

    // ---- Vertex attributes and drawing ----

    public void VertexAttribIPointer(int index, int size, int type, int stride, long offset)
    {
        const string function = "vertexAttribIPointer";
        if (!Begin() || !CheckIndex(function, index))
        {
            return;
        }

        if (type is not (Gl.Byte or Gl.UnsignedByte or Gl.Short or Gl.UnsignedShort or Gl.Int or Gl.UnsignedInt))
        {
            Fail(Gl.InvalidEnum, function, "invalid type");
            return;
        }

        if (!CheckPointer(function, size, type, stride, offset))
        {
            return;
        }

        var attrib = _attribs[index];
        (attrib.Buffer, attrib.Size, attrib.Type, attrib.Normalized, attrib.Stride, attrib.Offset, attrib.Integer) =
            (_arrayBuffer, size, type, false, stride, offset, true);
        _gl.VertexAttribIPointer((uint)index, size, type, stride, (nint)offset);
    }

    public void VertexAttribI4i(int index, ReadOnlySpan<int> values)
    {
        if (Begin() && CheckIndex("vertexAttribI4i", index) && CheckLength("vertexAttribI4i", values.Length, 4))
        {
            (_attribs[index].CurrentInts, _attribs[index].CurrentKind) = (values[..4].ToArray(), 'i');
            _gl.VertexAttribI4iv((uint)index, values[..4]);
        }
    }

    public void VertexAttribI4ui(int index, ReadOnlySpan<uint> values)
    {
        if (Begin() && CheckIndex("vertexAttribI4ui", index) && CheckLength("vertexAttribI4ui", values.Length, 4))
        {
            var ints = new int[4];
            for (var i = 0; i < 4; i++)
            {
                ints[i] = unchecked((int)values[i]);
            }

            (_attribs[index].CurrentInts, _attribs[index].CurrentKind) = (ints, 'u');
            _gl.VertexAttribI4uiv((uint)index, values[..4]);
        }
    }

    private bool CheckLength(string function, int length, int needed) =>
        length >= needed || Fail(Gl.InvalidValue, function, "array too small");

    public void DrawRangeElements(int mode, int start, int end, int count, int type, long offset)
    {
        if (!Begin())
        {
            return;
        }

        if (end < start)
        {
            Fail(Gl.InvalidValue, "drawRangeElements", "end < start");
            return;
        }

        // The range is a hint: the index checks read the element buffer as drawElements does.
        DrawElements("drawRangeElements", mode, count, type, offset, 0);
    }

    // The checks WebGL 2 adds before a draw: transform feedback's primitive mode and its buffers, and the uniform blocks' buffers.
    private bool CheckDraw2(string function, int mode, bool elements)
    {
        if (!_webgl2)
        {
            return true;
        }

        var feedback = CurrentTransformFeedback;
        if (feedback is { Active: true, Paused: false })
        {
            if (elements)
            {
                return Fail(Gl.InvalidOperation, function, "transform feedback is active");
            }

            if (mode != feedback.PrimitiveMode)
            {
                return Fail(Gl.InvalidOperation, function, "mode differs from the transform feedback's primitive mode");
            }
        }

        foreach (var (binding, dataSize) in _program!.UniformBlocks)
        {
            var bound = binding < _uniformBindings.Length ? _uniformBindings[binding] : default;
            if (bound.Buffer is null || bound.Buffer.Deleted)
            {
                return Fail(Gl.InvalidOperation, function, "no buffer is bound to a uniform block's binding point");
            }

            var available = bound.Size == 0 ? bound.Buffer.Size - bound.Offset : Math.Min(bound.Size, bound.Buffer.Size - bound.Offset);
            if (available < dataSize)
            {
                return Fail(Gl.InvalidOperation, function, "uniform buffer is too small");
            }

            if (IsCapturing(bound.Buffer))
            {
                return Fail(Gl.InvalidOperation, function, "a uniform buffer is bound for transform feedback");
            }
        }

        if (elements && IsCapturing(_elementBuffer))
        {
            return Fail(Gl.InvalidOperation, function, "the element array buffer is bound for transform feedback");
        }

        foreach (var location in _program.AttribLocations)
        {
            if (location < _attribs.Length && _attribs[location].Enabled && IsCapturing(_attribs[location].Buffer))
            {
                return Fail(Gl.InvalidOperation, function, "a vertex buffer is bound for transform feedback");
            }
        }

        return true;
    }

    // ---- Framebuffers ----

    private GlFramebuffer? FramebufferFor(int target) => target == Gl.ReadFramebuffer ? _readFramebuffer : _framebuffer;

    private bool IsFramebufferTarget(int target) => target == Gl.Framebuffer || (_webgl2 && target is Gl.ReadFramebuffer or Gl.DrawFramebuffer);

    // The bound framebuffers again, after a call that bound another one.
    private void RestoreFramebufferBindings()
    {
        _gl.BindFramebuffer(Gl.Framebuffer, _framebuffer?.Name ?? _fbo);
        if (_webgl2 && _readFramebuffer != _framebuffer)
        {
            _gl.BindFramebuffer(Gl.ReadFramebuffer, _readFramebuffer?.Name ?? _fbo);
        }
    }

    public void BlitFramebuffer(int srcX0, int srcY0, int srcX1, int srcY1, int dstX0, int dstY0, int dstX1, int dstY1, int mask, int filter)
    {
        const string function = "blitFramebuffer";
        if (!Begin())
        {
            return;
        }

        if ((mask & ~(Gl.ColorBufferBit | Gl.DepthBufferBit | Gl.StencilBufferBit)) != 0)
        {
            Fail(Gl.InvalidValue, function, "invalid mask");
            return;
        }

        if (filter is not (Gl.Nearest or Gl.Linear))
        {
            Fail(Gl.InvalidEnum, function, "invalid filter");
            return;
        }

        if (filter == Gl.Linear && (mask & (Gl.DepthBufferBit | Gl.StencilBufferBit)) != 0)
        {
            Fail(Gl.InvalidOperation, function, "LINEAR filter with depth or stencil");
            return;
        }

        if (!CheckFramebuffer(function, _readFramebuffer) || !CheckFramebuffer(function, _framebuffer))
        {
            return;
        }

        if (_readFramebuffer == _framebuffer)
        {
            Fail(Gl.InvalidOperation, function, "source and destination are the same framebuffer");
            return;
        }

        BeforeDraw();
        _gl.BlitFramebuffer(srcX0, srcY0, srcX1, srcY1, dstX0, dstY0, dstX1, dstY1, mask, filter);
    }

    public void FramebufferTextureLayer(int target, int attachment, IWebGlObject? value, int level, int layer)
    {
        const string function = "framebufferTextureLayer";
        if (!Begin() || !Check<GlTexture>(value, function, out var texture))
        {
            return;
        }

        if (!IsFramebufferTarget(target) || !IsAttachmentPoint(attachment))
        {
            Fail(Gl.InvalidEnum, function, "invalid target or attachment");
            return;
        }

        if (FramebufferFor(target) is not { } framebuffer)
        {
            Fail(Gl.InvalidOperation, function, "no framebuffer bound");
            return;
        }

        if (texture is not null)
        {
            if (texture.Target is not (Gl.Texture3D or Gl.Texture2DArray))
            {
                Fail(Gl.InvalidOperation, function, "texture is not a 3D or 2D array texture");
                return;
            }

            var max = texture.Target == Gl.Texture3D ? _max3DTextureSize : _maxArrayLayers;
            if (level < 0 || layer < 0 || layer >= max || (texture.Target == Gl.Texture3D && level > Math.Log2(_max3DTextureSize)))
            {
                Fail(Gl.InvalidValue, function, "level or layer out of range");
                return;
            }
        }

        SetAttachment(framebuffer, attachment, texture is null ? null : new GlAttachment(texture, texture.Target, level, layer));
        _gl.FramebufferTextureLayer(target, attachment, texture?.Name ?? 0, level, layer);
    }

    public void InvalidateFramebuffer(int target, ReadOnlySpan<int> attachments) =>
        CheckInvalidate("invalidateFramebuffer", target, attachments, 0, 0);

    public void InvalidateSubFramebuffer(int target, ReadOnlySpan<int> attachments, int x, int y, int width, int height) =>
        CheckInvalidate("invalidateSubFramebuffer", target, attachments, width, height);

    // The invalidation is only a hint to the driver: after the checks nothing is invalidated, so no page reads undefined pixels.
    private void CheckInvalidate(string function, int target, ReadOnlySpan<int> attachments, int width, int height)
    {
        if (!Begin())
        {
            return;
        }

        if (!IsFramebufferTarget(target))
        {
            Fail(Gl.InvalidEnum, function, "invalid target");
            return;
        }

        if (width < 0 || height < 0)
        {
            Fail(Gl.InvalidValue, function, "width or height < 0");
            return;
        }

        var framebuffer = FramebufferFor(target);
        foreach (var attachment in attachments)
        {
            var valid = framebuffer is null
                ? attachment is Gl.ColorName or Gl.DepthName or Gl.StencilName
                : IsAttachmentPoint(attachment);
            if (!valid)
            {
                Fail(framebuffer is null || attachment is >= Gl.ColorAttachment0 and < Gl.ColorAttachment0 + 32 ? Gl.InvalidOperation : Gl.InvalidEnum,
                    function, "invalid attachment");
                return;
            }
        }
    }

    public void ReadBuffer(int source)
    {
        const string function = "readBuffer";
        if (!Begin())
        {
            return;
        }

        var isColor = source >= Gl.ColorAttachment0 && source < Gl.ColorAttachment0 + _maxColorAttachments;
        if (source is not (Gl.NoneName or Gl.BackName) && !isColor)
        {
            Fail(Gl.InvalidEnum, function, "invalid read buffer");
            return;
        }

        if (_readFramebuffer is null)
        {
            if (isColor)
            {
                Fail(Gl.InvalidOperation, function, "COLOR_ATTACHMENTi on the default framebuffer");
                return;
            }

            _defaultReadBuffer = source;
            _gl.ReadBuffer(source == Gl.BackName ? Gl.ColorAttachment0 : Gl.NoneName);
            return;
        }

        if (source == Gl.BackName)
        {
            Fail(Gl.InvalidOperation, function, "BACK on a framebuffer object");
            return;
        }

        _readFramebuffer.ReadBuffer = source;
        _gl.ReadBuffer(source);
    }

    public void DrawBuffers(ReadOnlySpan<int> buffers)
    {
        const string function = "drawBuffers";
        if (!Begin())
        {
            return;
        }

        if (_framebuffer is null)
        {
            if (buffers.Length != 1 || buffers[0] is not (Gl.BackName or Gl.NoneName))
            {
                Fail(Gl.InvalidOperation, function, "the default framebuffer takes one buffer, BACK or NONE");
                return;
            }

            _defaultDrawBuffers = [buffers[0]];
            _gl.DrawBuffers([buffers[0] == Gl.BackName ? Gl.ColorAttachment0 : Gl.NoneName]);
            return;
        }

        if (buffers.Length > _maxDrawBuffers)
        {
            Fail(Gl.InvalidValue, function, "more than MAX_DRAW_BUFFERS");
            return;
        }

        for (var i = 0; i < buffers.Length; i++)
        {
            if (buffers[i] != Gl.NoneName && buffers[i] != Gl.ColorAttachment0 + i)
            {
                Fail(Gl.InvalidOperation, function, "buffer i must be COLOR_ATTACHMENTi or NONE");
                return;
            }
        }

        _framebuffer.DrawBuffers = buffers.ToArray();
        _gl.DrawBuffers(buffers);
    }

    // The kind of the image a draw buffer writes: 'n' or 'f' (clearBufferfv), 'i', 'u', or '\0' when nothing is attached there.
    private char DrawBufferClass(int drawbuffer)
    {
        if (_framebuffer is null)
        {
            return drawbuffer == 0 && _defaultDrawBuffers[0] == Gl.BackName ? 'n' : '\0';
        }

        if (drawbuffer >= _framebuffer.DrawBuffers.Length || _framebuffer.DrawBuffers[drawbuffer] == Gl.NoneName
            || !_framebuffer.Attachments.TryGetValue(_framebuffer.DrawBuffers[drawbuffer], out var attachment))
        {
            return '\0';
        }

        return FormatClass(AttachmentFormat(attachment));
    }

    // The internal format of an attached image.
    private static int AttachmentFormat(GlAttachment attachment) => attachment.Object switch
    {
        GlRenderbuffer renderbuffer => renderbuffer.InternalFormat,
        GlTexture texture when texture.Images3.TryGetValue((attachment.TexTarget, attachment.Level), out var image) => image.InternalFormat,
        GlTexture texture when texture.Levels.TryGetValue((attachment.TexTarget, attachment.Level), out var level) => level.Format,
        _ => 0,
    };

    public void ClearBufferfv(int buffer, int drawbuffer, ReadOnlySpan<float> values)
    {
        if (CheckClearBuffer("clearBufferfv", buffer, drawbuffer, values.Length, buffer == Gl.ColorName ? "nf" : "d"))
        {
            _gl.ClearBufferfv(buffer, drawbuffer, values);
        }
    }

    public void ClearBufferiv(int buffer, int drawbuffer, ReadOnlySpan<int> values)
    {
        if (CheckClearBuffer("clearBufferiv", buffer, drawbuffer, values.Length, buffer == Gl.ColorName ? "i" : "x"))
        {
            _gl.ClearBufferiv(buffer, drawbuffer, values);
        }
    }

    public void ClearBufferuiv(int buffer, int drawbuffer, ReadOnlySpan<uint> values)
    {
        if (CheckClearBuffer("clearBufferuiv", buffer, drawbuffer, values.Length, "u"))
        {
            _gl.ClearBufferuiv(buffer, drawbuffer, values);
        }
    }

    public void ClearBufferfi(int buffer, int drawbuffer, float depth, int stencil)
    {
        if (CheckClearBuffer("clearBufferfi", buffer, drawbuffer, 1, "s"))
        {
            _gl.ClearBufferfi(buffer, drawbuffer, depth, stencil);
        }
    }

    // The buffer each clearBuffer call takes (color for fv, iv, uiv; depth for fv, stencil for iv, depth-stencil for fi), the
    // draw buffer's range, the length of the values and the kind of the image it clears (WebGL 2.0, section 5.14.11).
    private bool CheckClearBuffer(string function, int buffer, int drawbuffer, int length, string classes)
    {
        if (!Begin())
        {
            return false;
        }

        var validBuffer = classes switch
        {
            "nf" => buffer == Gl.ColorName,
            "d" => buffer == Gl.DepthName,
            "i" => buffer == Gl.ColorName,
            "x" => buffer == Gl.StencilName,
            "u" => buffer == Gl.ColorName,
            _ => buffer == Gl.DepthStencil,
        };
        if (!validBuffer)
        {
            return Fail(Gl.InvalidEnum, function, "invalid buffer");
        }

        if (drawbuffer < 0 || (buffer == Gl.ColorName ? drawbuffer >= _maxDrawBuffers : drawbuffer != 0))
        {
            return Fail(Gl.InvalidValue, function, "invalid drawbuffer");
        }

        if (length < (buffer == Gl.ColorName ? 4 : 1))
        {
            return Fail(Gl.InvalidValue, function, "invalid array size");
        }

        if (!CheckFramebuffer(function))
        {
            return false;
        }

        if (buffer == Gl.ColorName && DrawBufferClass(drawbuffer) is var kind and not '\0' && !classes.Contains(kind))
        {
            return Fail(Gl.InvalidOperation, function, "clearBuffer function does not match the buffer's type");
        }

        BeforeDraw();
        return true;
    }

    public object? GetInternalformatParameter(int target, int internalformat, int pname)
    {
        const string function = "getInternalformatParameter";
        if (!Begin())
        {
            return null;
        }

        if (target != Gl.Renderbuffer || pname != Gl.Samples)
        {
            return Invalid(Gl.InvalidEnum, function, target != Gl.Renderbuffer ? "invalid target" : "invalid parameter name");
        }

        var cls = FormatClass(internalformat);
        if (!(IsColorRenderable(internalformat) || internalformat is Gl.DepthComponent16 or Gl.DepthComponent24 or Gl.DepthComponent32F
            or Gl.Depth24Stencil8 or Gl.Depth32FStencil8 or Gl.StencilIndex8) || IsUnsized(internalformat))
        {
            return Invalid(Gl.InvalidEnum, function, "invalid internalformat");
        }

        if (cls is 'i' or 'u')
        {
            return Array.Empty<int>();
        }

        Span<int> count = stackalloc int[1];
        _gl.GetInternalformativ(target, internalformat, Gl.NumSampleCounts, count);
        var samples = new int[Math.Max(count[0], 0)];
        if (samples.Length > 0)
        {
            _gl.GetInternalformativ(target, internalformat, Gl.Samples, samples);
        }

        return samples;
    }

    public void RenderbufferStorageMultisample(int target, int samples, int internalformat, int width, int height)
    {
        if (Begin())
        {
            RenderbufferStorage("renderbufferStorageMultisample", target, samples, internalformat, width, height);
        }
    }

    // ---- Uniform buffer objects ----

    public IReadOnlyList<int>? GetUniformIndices(IWebGlObject? value, IReadOnlyList<string> names)
    {
        if (!Begin() || !Check<GlProgram>(value, "getUniformIndices", out var program, allowNull: false))
        {
            return null;
        }

        if (!program!.Linked)
        {
            Fail(Gl.InvalidOperation, "getUniformIndices", "program not linked");
            return null;
        }

        var indices = new uint[names.Count];
        _gl.GetUniformIndices(program.Name, names, indices);
        return [.. indices.Select(i => unchecked((int)i))];
    }

    public object? GetActiveUniforms(IWebGlObject? value, IReadOnlyList<int> indices, int pname)
    {
        const string function = "getActiveUniforms";
        if (!Begin() || !Check<GlProgram>(value, function, out var program, allowNull: false))
        {
            return null;
        }

        if (pname is not (0x8A37 or 0x8A38 or 0x8A3A or 0x8A3B or 0x8A3C or 0x8A3D or 0x8A3E))
        {
            return Invalid(Gl.InvalidEnum, function, "invalid parameter name");
        }

        Span<int> count = stackalloc int[1];
        _gl.GetProgramiv(program!.Name, Gl.ActiveUniforms, count);
        var active = count[0];
        if (indices.Any(i => i < 0 || i >= active))
        {
            return Invalid(Gl.InvalidValue, function, "index out of range");
        }

        var list = indices.Select(i => (uint)i).ToArray();
        var result = new int[list.Length];
        _gl.GetActiveUniformsiv(program.Name, list, pname, result);
        return pname switch
        {
            0x8A3E => result.Select(v => v != 0).ToArray(), // UNIFORM_IS_ROW_MAJOR
            _ => result,
        };
    }

    public int GetUniformBlockIndex(IWebGlObject? value, string name)
    {
        if (!Begin() || !Check<GlProgram>(value, "getUniformBlockIndex", out var program, allowNull: false))
        {
            return Gl.InvalidIndex;
        }

        return unchecked((int)_gl.GetUniformBlockIndex(program!.Name, name));
    }

    private bool CheckBlockIndex(string function, GlProgram program, int blockIndex) =>
        (blockIndex >= 0 && blockIndex < program.UniformBlocks.Count) || Fail(Gl.InvalidValue, function, "invalid uniform block index");

    public object? GetActiveUniformBlockParameter(IWebGlObject? value, int blockIndex, int pname)
    {
        const string function = "getActiveUniformBlockParameter";
        if (!Begin() || !Check<GlProgram>(value, function, out var program, allowNull: false) || !CheckBlockIndex(function, program!, blockIndex))
        {
            return null;
        }

        switch (pname)
        {
            case Gl.UniformBlockBinding:
                return program!.UniformBlocks[blockIndex].Binding;
            case Gl.UniformBlockDataSize:
                return program!.UniformBlocks[blockIndex].DataSize;
            case Gl.UniformBlockActiveUniforms or Gl.UniformBlockActiveUniformIndices:
                Span<int> count = stackalloc int[1];
                _gl.GetActiveUniformBlockiv(program!.Name, (uint)blockIndex, Gl.UniformBlockActiveUniforms, count);
                if (pname == Gl.UniformBlockActiveUniforms)
                {
                    return count[0];
                }

                var indices = new int[Math.Max(count[0], 0)];
                _gl.GetActiveUniformBlockiv(program.Name, (uint)blockIndex, pname, indices);
                return indices.Select(i => (uint)i).ToArray();
            case Gl.UniformBlockReferencedByVertexShader or Gl.UniformBlockReferencedByFragmentShader:
                Span<int> flag = stackalloc int[1];
                _gl.GetActiveUniformBlockiv(program!.Name, (uint)blockIndex, pname, flag);
                return flag[0] != 0;
            default:
                return Invalid(Gl.InvalidEnum, function, "invalid parameter name");
        }
    }

    public string? GetActiveUniformBlockName(IWebGlObject? value, int blockIndex)
    {
        const string function = "getActiveUniformBlockName";
        return Begin() && Check<GlProgram>(value, function, out var program, allowNull: false) && CheckBlockIndex(function, program!, blockIndex)
            ? _gl.GetActiveUniformBlockName(program!.Name, (uint)blockIndex)
            : null;
    }

    public void UniformBlockBinding(IWebGlObject? value, int blockIndex, int binding)
    {
        const string function = "uniformBlockBinding";
        if (!Begin() || !Check<GlProgram>(value, function, out var program, allowNull: false) || !CheckBlockIndex(function, program!, blockIndex))
        {
            return;
        }

        if (binding < 0 || binding >= _maxUniformBufferBindings)
        {
            Fail(Gl.InvalidValue, function, "binding out of range");
            return;
        }

        program!.UniformBlocks[blockIndex] = program.UniformBlocks[blockIndex] with { Binding = binding };
        _gl.UniformBlockBinding(program.Name, (uint)blockIndex, (uint)binding);
    }

    // After a successful link: the program's uniform blocks and transform feedback varyings.
    private void ReadProgramInterface2(GlProgram program)
    {
        program.UniformBlocks.Clear();
        if (!_webgl2)
        {
            return;
        }

        Span<int> value = stackalloc int[1];
        _gl.GetProgramiv(program.Name, Gl.ActiveUniformBlocks, value);
        var blocks = value[0];
        for (var i = 0u; i < blocks; i++)
        {
            _gl.GetActiveUniformBlockiv(program.Name, i, Gl.UniformBlockBinding, value);
            var binding = value[0];
            _gl.GetActiveUniformBlockiv(program.Name, i, Gl.UniformBlockDataSize, value);
            program.UniformBlocks.Add((binding, value[0]));
        }

        _gl.GetProgramiv(program.Name, Gl.TransformFeedbackVaryings, value);
        program.TransformFeedbackVaryingCount = value[0];
        _gl.GetProgramiv(program.Name, Gl.TransformFeedbackBufferMode, value);
        program.TransformFeedbackBufferMode = value[0] == 0 ? Gl.InterleavedAttribs : value[0];
    }

    // ---- Samplers ----

    public IWebGlObject? CreateSampler() => Begin() ? new GlSampler(this, _generation, _gl.GenSampler()) : null;

    public void BindSampler(int unit, IWebGlObject? value)
    {
        if (!Begin() || !Check<GlSampler>(value, "bindSampler", out var sampler))
        {
            return;
        }

        if (unit < 0 || unit >= _samplerUnits.Length)
        {
            Fail(Gl.InvalidValue, "bindSampler", "texture unit out of range");
            return;
        }

        _samplerUnits[unit] = sampler;
        _gl.BindSampler((uint)unit, sampler?.Name ?? 0);
    }

    // The parameters a sampler takes and their values (WebGL 2.0, section 5.25; OpenGL ES 3.0, table 6.10).
    private bool CheckSamplerParameter(string function, int pname, float value, bool texture)
    {
        var param = (int)value;
        bool? valid = pname switch
        {
            Gl.TextureMinFilter => param is Gl.Nearest or Gl.Linear or (>= Gl.NearestMipmapNearest and <= Gl.LinearMipmapLinear),
            Gl.TextureMagFilter => param is Gl.Nearest or Gl.Linear,
            Gl.TextureWrapS or Gl.TextureWrapT or Gl.TextureWrapR => param is Gl.Repeat or Gl.ClampToEdge or Gl.MirroredRepeat,
            Gl.TextureCompareMode => param is Gl.NoneName or Gl.CompareRefToTexture,
            Gl.TextureCompareFunc => IsCompare(param),
            Gl.TextureMinLod or Gl.TextureMaxLod => true,
            Gl.TextureBaseLevel or Gl.TextureMaxLevel when texture => param >= 0 ? true : null,
            Gl.TextureMaxAnisotropyExt when Has("EXT_texture_filter_anisotropic") => value >= 1 ? true : null,
            _ => false,
        };
        return valid switch
        {
            null => Fail(Gl.InvalidValue, function, "invalid parameter"),
            false when pname is not (Gl.TextureMinFilter or Gl.TextureMagFilter or Gl.TextureWrapS or Gl.TextureWrapT or Gl.TextureWrapR
                or Gl.TextureCompareMode or Gl.TextureCompareFunc) => Fail(Gl.InvalidEnum, function, "invalid parameter name"),
            false => Fail(Gl.InvalidEnum, function, "invalid parameter"),
            _ => true,
        };
    }

    public void SamplerParameteri(IWebGlObject? value, int pname, int param)
    {
        if (Begin() && Check<GlSampler>(value, "samplerParameteri", out var sampler, allowNull: false)
            && CheckSamplerParameter("samplerParameteri", pname, param, texture: false))
        {
            _gl.SamplerParameteri(sampler!.Name, pname, param);
        }
    }

    public void SamplerParameterf(IWebGlObject? value, int pname, float param)
    {
        if (Begin() && Check<GlSampler>(value, "samplerParameterf", out var sampler, allowNull: false)
            && CheckSamplerParameter("samplerParameterf", pname, param, texture: false))
        {
            _gl.SamplerParameterf(sampler!.Name, pname, param);
        }
    }

    public object? GetSamplerParameter(IWebGlObject? value, int pname)
    {
        if (!Begin() || !Check<GlSampler>(value, "getSamplerParameter", out var sampler, allowNull: false))
        {
            return null;
        }

        switch (pname)
        {
            case Gl.TextureMinLod or Gl.TextureMaxLod:
            case Gl.TextureMaxAnisotropyExt when Has("EXT_texture_filter_anisotropic"):
                return _gl.GetSamplerParameterf(sampler!.Name, pname);
            case Gl.TextureMinFilter or Gl.TextureMagFilter or Gl.TextureWrapS or Gl.TextureWrapT or Gl.TextureWrapR or Gl.TextureCompareMode
                or Gl.TextureCompareFunc:
                return _gl.GetSamplerParameteri(sampler!.Name, pname);
            default:
                return Invalid(Gl.InvalidEnum, "getSamplerParameter", "invalid parameter name");
        }
    }

    // ---- Queries ----

    public IWebGlObject? CreateQuery() => Begin() ? new GlQuery(this, _generation, _gl.GenQuery()) : null;

    private static bool IsQueryTarget(int target) =>
        target is Gl.AnySamplesPassed or Gl.AnySamplesPassedConservative or Gl.TransformFeedbackPrimitivesWritten;

    // The two occlusion targets share one slot (OpenGL ES 3.0, section 4.1.6).
    private static int QuerySlot(int target) => target == Gl.AnySamplesPassedConservative ? Gl.AnySamplesPassed : target;

    public void BeginQuery(int target, IWebGlObject? value)
    {
        const string function = "beginQuery";
        if (!Begin() || !Check<GlQuery>(value, function, out var query))
        {
            return;
        }

        if (!IsQueryTarget(target))
        {
            Fail(Gl.InvalidEnum, function, "invalid target");
            return;
        }

        if (query is null)
        {
            Fail(Gl.InvalidOperation, function, "query object is null");
            return;
        }

        if (_activeQueries.ContainsKey(QuerySlot(target)) || _activeQueries.ContainsValue(query))
        {
            Fail(Gl.InvalidOperation, function, "a query is already active for target, or the query is active");
            return;
        }

        if (query.Target != 0 && query.Target != target)
        {
            Fail(Gl.InvalidOperation, function, "target does not match query");
            return;
        }

        query.Target = target;
        _activeQueries[QuerySlot(target)] = query;
        _gl.BeginQuery(target, query.Name);
    }

    public void EndQuery(int target)
    {
        if (!Begin())
        {
            return;
        }

        if (!IsQueryTarget(target))
        {
            Fail(Gl.InvalidEnum, "endQuery", "invalid target");
            return;
        }

        if (!_activeQueries.TryGetValue(QuerySlot(target), out var query) || query.Target != target)
        {
            Fail(Gl.InvalidOperation, "endQuery", "target query is not active");
            return;
        }

        _activeQueries.Remove(QuerySlot(target));
        _gl.EndQuery(target);
    }

    public IWebGlObject? GetQuery(int target, int pname)
    {
        if (!Begin())
        {
            return null;
        }

        if (!IsQueryTarget(target) || pname != Gl.CurrentQuery)
        {
            Fail(Gl.InvalidEnum, "getQuery", "invalid target or parameter name");
            return null;
        }

        return _activeQueries.TryGetValue(QuerySlot(target), out var query) && query.Target == target ? query : null;
    }

    public object? GetQueryParameter(IWebGlObject? value, int pname)
    {
        const string function = "getQueryParameter";
        if (!Begin() || !Check<GlQuery>(value, function, out var query, allowNull: false))
        {
            return null;
        }

        if (pname is not (Gl.QueryResult or Gl.QueryResultAvailable))
        {
            return Invalid(Gl.InvalidEnum, function, "invalid parameter name");
        }

        if (query!.Target == 0 || _activeQueries.ContainsValue(query))
        {
            return Invalid(Gl.InvalidOperation, function, "query is active or was never begun");
        }

        // The result is read only once the driver has it: asking for it earlier would block the engine thread until the GPU is done.
        var available = _gl.GetQueryObjectui(query.Name, Gl.QueryResultAvailable) != 0;
        if (pname == Gl.QueryResultAvailable)
        {
            return available;
        }

        var result = available ? _gl.GetQueryObjectui(query.Name, Gl.QueryResult) : 0;
        return query.Target == Gl.TransformFeedbackPrimitivesWritten ? (int)result : result != 0;
    }

    // ---- Sync objects ----

    public IWebGlObject? FenceSync(int condition, int flags)
    {
        if (!Begin())
        {
            return null;
        }

        if (condition != Gl.SyncGpuCommandsComplete)
        {
            Fail(Gl.InvalidEnum, "fenceSync", "invalid condition");
            return null;
        }

        if (flags != 0)
        {
            Fail(Gl.InvalidValue, "fenceSync", "invalid flags");
            return null;
        }

        return new GlSync(this, _generation, _gl.FenceSync(condition, flags));
    }

    public int ClientWaitSync(IWebGlObject? value, int flags, long timeout)
    {
        const string function = "clientWaitSync";
        if (!Begin() || !Check<GlSync>(value, function, out var sync, allowNull: false))
        {
            return Gl.WaitFailed;
        }

        if ((flags & ~Gl.SyncFlushCommandsBit) != 0)
        {
            Fail(Gl.InvalidValue, function, "invalid flags");
            return Gl.WaitFailed;
        }

        // MAX_CLIENT_WAIT_TIMEOUT_WEBGL is 0: the engine thread never blocks on the GPU.
        if (timeout != 0)
        {
            Fail(Gl.InvalidOperation, function, "timeout > MAX_CLIENT_WAIT_TIMEOUT_WEBGL");
            return Gl.WaitFailed;
        }

        return _gl.ClientWaitSync(sync!.Handle, flags, 0);
    }

    public void WaitSync(IWebGlObject? value, int flags, long timeout)
    {
        if (!Begin() || !Check<GlSync>(value, "waitSync", out var sync, allowNull: false))
        {
            return;
        }

        if (flags != 0 || timeout != -1)
        {
            Fail(Gl.InvalidValue, "waitSync", flags != 0 ? "invalid flags" : "timeout must be TIMEOUT_IGNORED");
            return;
        }

        _gl.WaitSync(sync!.Handle, 0, ulong.MaxValue);
    }

    public object? GetSyncParameter(IWebGlObject? value, int pname)
    {
        if (!Begin() || !Check<GlSync>(value, "getSyncParameter", out var sync, allowNull: false))
        {
            return null;
        }

        return pname switch
        {
            Gl.ObjectType => Gl.SyncFence,
            Gl.SyncCondition => Gl.SyncGpuCommandsComplete,
            Gl.SyncFlags => 0,
            Gl.SyncStatus => _gl.GetSynci(sync!.Handle, Gl.SyncStatus),
            _ => Invalid(Gl.InvalidEnum, "getSyncParameter", "invalid parameter name"),
        };
    }

    // ---- Transform feedback ----

    public IWebGlObject? CreateTransformFeedback() =>
        Begin() ? new GlTransformFeedback(this, _generation, _gl.GenTransformFeedback(), _maxTransformFeedbackSeparateAttribs) : null;

    public void BindTransformFeedback(int target, IWebGlObject? value)
    {
        const string function = "bindTransformFeedback";
        if (!Begin() || !Check<GlTransformFeedback>(value, function, out var feedback))
        {
            return;
        }

        if (target != 0x8E22)
        {
            Fail(Gl.InvalidEnum, function, "invalid target");
            return;
        }

        if (TransformFeedbackRunning)
        {
            Fail(Gl.InvalidOperation, function, "transform feedback is active and not paused");
            return;
        }

        if (feedback is not null)
        {
            feedback.EverBound = true;
        }

        _transformFeedback = feedback;
        _gl.BindTransformFeedback(target, feedback?.Name ?? 0);
    }

    public void BeginTransformFeedback(int primitiveMode)
    {
        const string function = "beginTransformFeedback";
        if (!Begin())
        {
            return;
        }

        if (primitiveMode is not (Gl.Points or Gl.Lines or Gl.Triangles))
        {
            Fail(Gl.InvalidEnum, function, "invalid primitive mode");
            return;
        }

        var feedback = CurrentTransformFeedback;
        if (feedback.Active)
        {
            Fail(Gl.InvalidOperation, function, "transform feedback is already active");
            return;
        }

        if (_program is not { Linked: true } program || program.TransformFeedbackVaryingCount == 0)
        {
            Fail(Gl.InvalidOperation, function, "no program with transform feedback varyings in use");
            return;
        }

        var needed = program.TransformFeedbackBufferMode == Gl.SeparateAttribs ? program.TransformFeedbackVaryingCount : 1;
        for (var i = 0; i < needed; i++)
        {
            if (feedback.Buffers[i].Buffer is null || feedback.Buffers[i].Buffer!.Deleted)
            {
                Fail(Gl.InvalidOperation, function, "not all transform feedback buffers are bound");
                return;
            }
        }

        (feedback.Active, feedback.Paused, feedback.PrimitiveMode, feedback.Program) = (true, false, primitiveMode, program);
        _gl.BeginTransformFeedback(primitiveMode);
    }

    public void EndTransformFeedback()
    {
        if (!Begin())
        {
            return;
        }

        var feedback = CurrentTransformFeedback;
        if (!feedback.Active)
        {
            Fail(Gl.InvalidOperation, "endTransformFeedback", "transform feedback is not active");
            return;
        }

        (feedback.Active, feedback.Paused, feedback.Program) = (false, false, null);
        _gl.EndTransformFeedback();
    }

    public void PauseTransformFeedback()
    {
        if (!Begin())
        {
            return;
        }

        var feedback = CurrentTransformFeedback;
        if (!feedback.Active || feedback.Paused)
        {
            Fail(Gl.InvalidOperation, "pauseTransformFeedback", "transform feedback is not active or already paused");
            return;
        }

        feedback.Paused = true;
        _gl.PauseTransformFeedback();
    }

    public void ResumeTransformFeedback()
    {
        if (!Begin())
        {
            return;
        }

        var feedback = CurrentTransformFeedback;
        if (!feedback.Active || !feedback.Paused)
        {
            Fail(Gl.InvalidOperation, "resumeTransformFeedback", "transform feedback is not active or not paused");
            return;
        }

        if (feedback.Program != _program)
        {
            Fail(Gl.InvalidOperation, "resumeTransformFeedback", "the program in use changed");
            return;
        }

        feedback.Paused = false;
        _gl.ResumeTransformFeedback();
    }

    public void TransformFeedbackVaryings(IWebGlObject? value, IReadOnlyList<string> varyings, int bufferMode)
    {
        const string function = "transformFeedbackVaryings";
        if (!Begin() || !Check<GlProgram>(value, function, out var program, allowNull: false))
        {
            return;
        }

        if (bufferMode is not (Gl.InterleavedAttribs or Gl.SeparateAttribs))
        {
            Fail(Gl.InvalidEnum, function, "invalid buffer mode");
            return;
        }

        if (bufferMode == Gl.SeparateAttribs && varyings.Count > _maxTransformFeedbackSeparateAttribs)
        {
            Fail(Gl.InvalidValue, function, "too many varyings");
            return;
        }

        _gl.TransformFeedbackVaryings(program!.Name, varyings, bufferMode);
    }

    public WebGlActiveInfo? GetTransformFeedbackVarying(IWebGlObject? value, int index)
    {
        const string function = "getTransformFeedbackVarying";
        if (!Begin() || !Check<GlProgram>(value, function, out var program, allowNull: false))
        {
            return null;
        }

        if (!program!.Linked || index < 0 || index >= program.TransformFeedbackVaryingCount)
        {
            Fail(program.Linked ? Gl.InvalidValue : Gl.InvalidOperation, function, program.Linked ? "index out of range" : "program not linked");
            return null;
        }

        return _gl.GetTransformFeedbackVarying(program.Name, (uint)index) is { } varying
            ? new WebGlActiveInfo(varying.Size, varying.Type, varying.Name)
            : null;
    }
}
