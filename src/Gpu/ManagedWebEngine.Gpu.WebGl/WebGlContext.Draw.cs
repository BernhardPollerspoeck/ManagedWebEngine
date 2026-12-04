using System.Buffers.Binary;

namespace ManagedWebEngine.Gpu.WebGl;

/// <summary>Vertex attributes and drawing: the range checks of drawArrays and drawElements against the bound buffers.</summary>
internal sealed partial class WebGlContext
{
    private sealed class VertexAttrib
    {
        public bool Enabled;
        public GlBuffer? Buffer;
        public int Size = 4, Type = Gl.Float, Stride, Divisor;
        public bool Normalized, Integer;
        public long Offset;
        public float[] Current = [0, 0, 0, 1];

        // WebGL 2: the generic value of vertexAttribI4i and vertexAttribI4ui ('i', 'u'), or of vertexAttrib*f ('f').
        public int[] CurrentInts = [0, 0, 0, 1];
        public char CurrentKind = 'f';
    }

    private VertexAttrib[] _attribs = [];

    private static int TypeSize(int type) => type switch
    {
        Gl.Byte or Gl.UnsignedByte => 1,
        Gl.Short or Gl.UnsignedShort or Gl.HalfFloat => 2,
        _ => 4,
    };

    private bool CheckIndex(string function, int index) =>
        (index >= 0 && index < _maxVertexAttribs) || Fail(Gl.InvalidValue, function, "index out of range");

    public void EnableVertexAttribArray(int index)
    {
        if (Begin() && CheckIndex("enableVertexAttribArray", index))
        {
            _attribs[index].Enabled = true;
            _gl.EnableVertexAttribArray((uint)index);
        }
    }

    public void DisableVertexAttribArray(int index)
    {
        if (Begin() && CheckIndex("disableVertexAttribArray", index))
        {
            _attribs[index].Enabled = false;
            _gl.DisableVertexAttribArray((uint)index);
        }
    }

    public void VertexAttribf(int index, ReadOnlySpan<float> values)
    {
        var function = $"vertexAttrib{values.Length}f";
        if (!Begin() || !CheckIndex(function, index))
        {
            return;
        }

        float[] current = [0, 0, 0, 1];
        values.CopyTo(current);
        _attribs[index].Current = current;
        _attribs[index].CurrentKind = 'f';
        switch (values.Length)
        {
            case 1:
                _gl.VertexAttrib1fv((uint)index, values);
                break;
            case 2:
                _gl.VertexAttrib2fv((uint)index, values);
                break;
            case 3:
                _gl.VertexAttrib3fv((uint)index, values);
                break;
            default:
                _gl.VertexAttrib4fv((uint)index, values);
                break;
        }
    }

    public void VertexAttribPointer(int index, int size, int type, bool normalized, int stride, long offset)
    {
        const string function = "vertexAttribPointer";
        if (!Begin() || !CheckIndex(function, index))
        {
            return;
        }

        if (type is not (Gl.Byte or Gl.UnsignedByte or Gl.Short or Gl.UnsignedShort or Gl.Float)
            && !(_webgl2 && type is Gl.Int or Gl.UnsignedInt or Gl.HalfFloat or Gl.UnsignedInt2101010Rev or 0x8D9F))
        {
            Fail(Gl.InvalidEnum, function, "invalid type");
            return;
        }

        if (type is Gl.UnsignedInt2101010Rev or 0x8D9F && size != 4)
        {
            Fail(Gl.InvalidOperation, function, "size must be 4 for packed types");
            return;
        }

        if (!CheckPointer(function, size, type, stride, offset))
        {
            return;
        }

        var attrib = _attribs[index];
        (attrib.Buffer, attrib.Size, attrib.Type, attrib.Normalized, attrib.Stride, attrib.Offset, attrib.Integer) =
            (_arrayBuffer, size, type, normalized, stride, offset, false);
        _gl.VertexAttribPointer((uint)index, size, type, normalized, stride, (nint)offset);
    }

    // The size, stride and offset checks of vertexAttribPointer and vertexAttribIPointer (WebGL 1.0, section 6.4).
    private bool CheckPointer(string function, int size, int type, int stride, long offset)
    {
        if (size is < 1 or > 4)
        {
            return Fail(Gl.InvalidValue, function, "bad size");
        }

        if (stride is < 0 or > 255 || offset < 0)
        {
            return Fail(Gl.InvalidValue, function, stride is < 0 or > 255 ? "bad stride" : "negative offset");
        }

        var typeSize = TypeSize(type);
        if (stride % typeSize != 0 || offset % typeSize != 0)
        {
            return Fail(Gl.InvalidOperation, function, "stride or offset not valid for type");
        }

        return _arrayBuffer is not null || offset == 0 || Fail(Gl.InvalidOperation, function, "no ARRAY_BUFFER is bound and offset is non-zero");
    }

    public void VertexAttribDivisor(int index, int divisor)
    {
        var function = _webgl2 ? "vertexAttribDivisor" : "vertexAttribDivisorANGLE";
        if (!Begin() || !CheckExtension(function, "ANGLE_instanced_arrays") || !CheckIndex(function, index))
        {
            return;
        }

        _attribs[index].Divisor = Math.Max(divisor, 0);
        _gl.VertexAttribDivisor((uint)index, (uint)Math.Max(divisor, 0));
    }

    private bool CheckExtension(string function, string extension) =>
        Has(extension) || Fail(Gl.InvalidOperation, function, $"{extension} not enabled");

    public object? GetVertexAttrib(int index, int pname)
    {
        if (!Begin() || !CheckIndex("getVertexAttrib", index))
        {
            return null;
        }

        var attrib = _attribs[index];
        return pname switch
        {
            Gl.VertexAttribArrayBufferBinding => attrib.Buffer,
            Gl.VertexAttribArrayEnabled => attrib.Enabled,
            Gl.VertexAttribArraySize => attrib.Size,
            Gl.VertexAttribArrayStride => attrib.Stride,
            Gl.VertexAttribArrayType => attrib.Type,
            Gl.VertexAttribArrayNormalized => attrib.Normalized,
            Gl.CurrentVertexAttrib when attrib.CurrentKind == 'i' => attrib.CurrentInts.ToArray(),
            Gl.CurrentVertexAttrib when attrib.CurrentKind == 'u' => attrib.CurrentInts.Select(v => unchecked((uint)v)).ToArray(),
            Gl.CurrentVertexAttrib => attrib.Current.ToArray(),
            Gl.VertexAttribArrayDivisorAngle when Has("ANGLE_instanced_arrays") => attrib.Divisor,
            Gl.VertexAttribArrayInteger when _webgl2 => attrib.Integer,
            _ => Invalid(Gl.InvalidEnum, "getVertexAttrib", "invalid parameter name"),
        };
    }

    public long GetVertexAttribOffset(int index, int pname)
    {
        if (!Begin() || !CheckIndex("getVertexAttribOffset", index))
        {
            return 0;
        }

        if (pname != Gl.VertexAttribArrayPointer)
        {
            Fail(Gl.InvalidEnum, "getVertexAttribOffset", "invalid parameter name");
            return 0;
        }

        return _attribs[index].Offset;
    }

    public void Clear(int mask)
    {
        if (!Begin())
        {
            return;
        }

        if ((mask & ~(Gl.ColorBufferBit | Gl.DepthBufferBit | Gl.StencilBufferBit)) != 0)
        {
            Fail(Gl.InvalidValue, "clear", "invalid mask");
            return;
        }

        if (!CheckFramebuffer("clear"))
        {
            return;
        }

        BeforeDraw();
        _gl.Clear(mask);
    }

    public void DrawArrays(int mode, int first, int count) => DrawArrays("drawArrays", mode, first, count, 0);

    public void DrawArraysInstanced(int mode, int first, int count, int primcount)
    {
        var function = _webgl2 ? "drawArraysInstanced" : "drawArraysInstancedANGLE";
        if (Begin() && CheckExtension(function, "ANGLE_instanced_arrays"))
        {
            DrawArrays(function, mode, first, count, primcount);
        }
    }

    private void DrawArrays(string function, int mode, int first, int count, int primcount)
    {
        if (!Begin() || !CheckMode(function, mode))
        {
            return;
        }

        if (first < 0 || count < 0 || primcount < 0)
        {
            Fail(Gl.InvalidValue, function, first < 0 ? "first < 0" : "count < 0");
            return;
        }

        if (!CheckDrawState(function) || !CheckDraw2(function, mode, elements: false)
            || !CheckAttribs(function, count == 0 ? 0 : (long)first + count, primcount))
        {
            return;
        }

        if (count == 0 || (function != "drawArrays" && primcount == 0))
        {
            return;
        }

        BeforeDraw();
        if (function == "drawArrays")
        {
            _gl.DrawArrays(mode, first, count);
        }
        else
        {
            _gl.DrawArraysInstanced(mode, first, count, primcount);
        }
    }

    public void DrawElements(int mode, int count, int type, long offset) => DrawElements("drawElements", mode, count, type, offset, 0);

    public void DrawElementsInstanced(int mode, int count, int type, long offset, int primcount)
    {
        var function = _webgl2 ? "drawElementsInstanced" : "drawElementsInstancedANGLE";
        if (Begin() && CheckExtension(function, "ANGLE_instanced_arrays"))
        {
            DrawElements(function, mode, count, type, offset, primcount);
        }
    }

    private void DrawElements(string function, int mode, int count, int type, long offset, int primcount)
    {
        if (!Begin() || !CheckMode(function, mode))
        {
            return;
        }

        if (type is not (Gl.UnsignedByte or Gl.UnsignedShort) && !(type == Gl.UnsignedInt && Has("OES_element_index_uint")))
        {
            Fail(Gl.InvalidEnum, function, "type must be UNSIGNED_BYTE or UNSIGNED_SHORT");
            return;
        }

        if (count < 0 || offset < 0 || primcount < 0)
        {
            Fail(Gl.InvalidValue, function, count < 0 ? "count < 0" : "offset < 0");
            return;
        }

        var size = TypeSize(type);
        if (offset % size != 0)
        {
            Fail(Gl.InvalidOperation, function, "offset must be a multiple of the size of the type");
            return;
        }

        if (!CheckDrawState(function) || !CheckDraw2(function, mode, elements: true))
        {
            return;
        }

        if (_elementBuffer is null)
        {
            Fail(Gl.InvalidOperation, function, "no ELEMENT_ARRAY_BUFFER bound");
            return;
        }

        if (offset + (long)count * size > _elementBuffer.Size)
        {
            Fail(Gl.InvalidOperation, function, "insufficient buffer size");
            return;
        }

        // The largest index the draw reads, from the copy of the element buffer.
        long vertices = 0;
        if (count > 0)
        {
            var data = _elementBuffer.Shadow.AsSpan((int)offset, count * size);
            long max = 0;
            for (var i = 0; i < count; i++)
            {
                long index = size switch
                {
                    1 => data[i],
                    2 => BinaryPrimitives.ReadUInt16LittleEndian(data[(i * 2)..]),
                    _ => BinaryPrimitives.ReadUInt32LittleEndian(data[(i * 4)..]),
                };
                max = Math.Max(max, index);
            }

            vertices = max + 1;
        }

        if (!CheckAttribs(function, vertices, primcount) || count == 0 || (function is not ("drawElements" or "drawRangeElements") && primcount == 0))
        {
            return;
        }

        BeforeDraw();
        if (function is "drawElements" or "drawRangeElements")
        {
            _gl.DrawElements(mode, count, type, (nint)offset);
        }
        else
        {
            _gl.DrawElementsInstanced(mode, count, type, (nint)offset, primcount);
        }
    }

    private bool CheckMode(string function, int mode) =>
        mode is >= Gl.Points and <= Gl.TriangleFan || Fail(Gl.InvalidEnum, function, "invalid draw mode");

    private bool CheckDrawState(string function)
    {
        if (_program is null || !_program.Linked)
        {
            return Fail(Gl.InvalidOperation, function, "no valid shader program in use");
        }

        return CheckFramebuffer(function);
    }

    // Every enabled array the program reads must hold the vertices the draw reads (WebGL 1.0, section 6.5).
    private bool CheckAttribs(string function, long vertices, int instances)
    {
        foreach (var location in _program!.AttribLocations)
        {
            if (location >= _attribs.Length || !_attribs[location].Enabled)
            {
                continue;
            }

            var attrib = _attribs[location];
            if (attrib.Buffer is null || attrib.Buffer.Deleted)
            {
                return Fail(Gl.InvalidOperation, function, "no buffer is bound to enabled attribute");
            }

            var needed = attrib.Divisor == 0 ? vertices : instances == 0 ? 0 : (instances - 1) / attrib.Divisor + 1;
            if (needed == 0)
            {
                continue;
            }

            long elementSize = TypeSize(attrib.Type) * attrib.Size;
            var stride = attrib.Stride == 0 ? elementSize : attrib.Stride;
            var last = attrib.Offset + (needed - 1) * stride + elementSize;
            if (last > attrib.Buffer.Size)
            {
                return Fail(Gl.InvalidOperation, function, $"attempt to access out of range vertices in attribute {location}");
            }
        }

        return true;
    }

    public void ReadPixels(int x, int y, int width, int height, int format, int type, Span<byte> pixels, WebGlArrayType arrayType)
    {
        const string function = "readPixels";
        if (!Begin())
        {
            return;
        }

        if (_webgl2)
        {
            ReadPixels2(x, y, width, height, format, type, pixels, arrayType);
            return;
        }

        if (format is not (Gl.Rgba or Gl.Rgb or Gl.Alpha) || type is not (Gl.UnsignedByte or Gl.Float or Gl.UnsignedShort565 or Gl.UnsignedShort4444 or Gl.UnsignedShort5551))
        {
            Fail(Gl.InvalidEnum, function, "invalid format or type");
            return;
        }

        if (format != Gl.Rgba || type != Gl.UnsignedByte)
        {
            Fail(Gl.InvalidOperation, function, "format/type not RGBA/UNSIGNED_BYTE");
            return;
        }

        if (width < 0 || height < 0)
        {
            Fail(Gl.InvalidValue, function, "invalid dimensions");
            return;
        }

        if (arrayType != WebGlArrayType.Uint8)
        {
            Fail(Gl.InvalidOperation, function, "type UNSIGNED_BYTE but ArrayBufferView not Uint8Array or Uint8ClampedArray");
            return;
        }

        if (pixels.Length < ImageSize(width, height, format, type, _packAlignment))
        {
            Fail(Gl.InvalidOperation, function, "buffer is not large enough for dimensions");
            return;
        }

        if (!CheckFramebuffer(function) || width == 0 || height == 0)
        {
            return;
        }

        // Pixels outside the framebuffer stay as they are (WebGL 1.0, section 5.14.12): read the part inside only.
        var (fbWidth, fbHeight) = FramebufferSize();
        int x0 = Math.Max(x, 0), y0 = Math.Max(y, 0), x1 = Math.Min(x + width, fbWidth), y1 = Math.Min(y + height, fbHeight);
        if (x0 >= x1 || y0 >= y1)
        {
            return;
        }

        if (_clearBeforeDraw && _framebuffer is null)
        {
            ClearDrawingBuffer();
        }

        var inner = new byte[(long)(x1 - x0) * (y1 - y0) * 4];
        _gl.PixelStorei(Gl.PackAlignment, 4);
        _gl.ReadPixels(x0, y0, x1 - x0, y1 - y0, Gl.Rgba, Gl.UnsignedByte, inner);
        _gl.PixelStorei(Gl.PackAlignment, _packAlignment);
        var rowLength = (width * 4 + _packAlignment - 1) / _packAlignment * _packAlignment;
        for (var row = y0; row < y1; row++)
        {
            inner.AsSpan((row - y0) * (x1 - x0) * 4, (x1 - x0) * 4).CopyTo(pixels[((row - y) * rowLength + (x0 - x) * 4)..]);
        }
    }

    private (int Width, int Height) FramebufferSize() => FramebufferSize(_framebuffer);

    private (int Width, int Height) FramebufferSize(GlFramebuffer? framebuffer)
    {
        if (framebuffer is null)
        {
            return (Width, Height);
        }

        foreach (var attachment in framebuffer.Attachments.Values)
        {
            switch (attachment.Object)
            {
                case GlRenderbuffer renderbuffer:
                    return (renderbuffer.Width, renderbuffer.Height);
                case GlTexture texture when texture.Levels.TryGetValue((attachment.TexTarget, attachment.Level), out var image):
                    return (image.Width, image.Height);
            }
        }

        return (0, 0);
    }
}
