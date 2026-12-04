namespace ManagedWebEngine.Gpu.WebGl;

/// <summary>
/// WebGL 2's texture calls (#1221): immutable storage, 3D and 2D array textures, their copies; the unsigned and non-square
/// matrix uniforms; and readPixels into a PIXEL_PACK_BUFFER.
/// </summary>
internal sealed partial class WebGlContext
{
    // The pixel store parameters WebGL 2 adds: client data is read and written with them by the context, the driver keeps 0.
    private int _unpackRowLength, _unpackImageHeight, _unpackSkipPixels, _unpackSkipRows, _unpackSkipImages;
    private int _packRowLength, _packSkipPixels, _packSkipRows;

    private static bool Is3DTarget(int target) => target is Gl.Texture3D or Gl.Texture2DArray;

    private GlTexture? Bound3DTexture(int target, string function)
    {
        if (!Is3DTarget(target))
        {
            Fail(Gl.InvalidEnum, function, "invalid target");
            return null;
        }

        var unit = _textureUnits[_activeUnit];
        var texture = target == Gl.Texture3D ? unit.Tex3D : unit.Array;
        if (texture is null)
        {
            Fail(Gl.InvalidOperation, function, "no texture bound to target");
        }

        return texture;
    }

    private bool CheckSize3(string function, int target, int level, int width, int height, int depth)
    {
        if (level < 0)
        {
            return Fail(Gl.InvalidValue, function, "level < 0");
        }

        var max = target == Gl.Texture3D ? _max3DTextureSize : _maxTextureSize;
        var maxDepth = target == Gl.Texture3D ? _max3DTextureSize : _maxArrayLayers;
        if (width < 0 || height < 0 || depth < 0 || width > max >> level || height > max >> level
            || depth > (target == Gl.Texture3D ? maxDepth >> level : maxDepth))
        {
            return Fail(Gl.InvalidValue, function, "width, height or depth out of range");
        }

        return true;
    }

    // Client pixels need the unpack buffer unbound; the driver reads them from the buffer otherwise (WebGL 2.0, section 5.35).
    private bool CheckNoUnpackBuffer(string function) =>
        _pixelUnpackBuffer is null || Fail(Gl.InvalidOperation, function, "a buffer is bound to PIXEL_UNPACK_BUFFER");

    public void TexStorage2D(int target, int levels, int internalformat, int width, int height)
    {
        const string function = "texStorage2D";
        if (!Begin() || BoundTexture(target, function, faces: false) is not { } texture)
        {
            return;
        }

        if (!CheckStorage(function, texture, levels, internalformat, width, height, 1)
            || !CheckLevelAndSize(function, target, 0, width, height))
        {
            return;
        }

        _gl.TexStorage2D(target, levels, internalformat, width, height);
        texture.Immutable = true;
        var (format, type) = ZeroFormat(internalformat);
        var faces = target == Gl.Texture2D ? [Gl.Texture2D] : Enumerable.Range(Gl.TextureCubeMapPositiveX, 6).ToArray();
        int w = width, h = height;
        for (var level = 0; level < levels; level++)
        {
            foreach (var face in faces)
            {
                texture.Levels[(face, level)] = (w, h, format, type);
                texture.Images3[(face, level)] = (1, internalformat);
                ZeroSubImage(face, level, w, h, 1, format, type);
            }

            (w, h) = (Math.Max(1, w / 2), Math.Max(1, h / 2));
        }
    }

    public void TexStorage3D(int target, int levels, int internalformat, int width, int height, int depth)
    {
        const string function = "texStorage3D";
        if (!Begin() || Bound3DTexture(target, function) is not { } texture
            || !CheckStorage(function, texture, levels, internalformat, width, height, depth)
            || !CheckSize3(function, target, 0, width, height, depth))
        {
            return;
        }

        if (target == Gl.Texture3D && FormatClass(internalformat) is 'd' or 's')
        {
            Fail(Gl.InvalidOperation, function, "depth formats are not 3D textures");
            return;
        }

        _gl.TexStorage3D(target, levels, internalformat, width, height, depth);
        texture.Immutable = true;
        var (format, type) = ZeroFormat(internalformat);
        int w = width, h = height, d = depth;
        for (var level = 0; level < levels; level++)
        {
            texture.Levels[(target, level)] = (w, h, format, type);
            texture.Images3[(target, level)] = (d, internalformat);
            ZeroSubImage(target, level, w, h, d, format, type);
            (w, h, d) = (Math.Max(1, w / 2), Math.Max(1, h / 2), target == Gl.Texture3D ? Math.Max(1, d / 2) : d);
        }
    }

    private bool CheckStorage(string function, GlTexture texture, int levels, int internalformat, int width, int height, int depth)
    {
        if (!Formats.ContainsKey(internalformat) || IsUnsized(internalformat))
        {
            return Fail(Gl.InvalidEnum, function, "invalid internalformat");
        }

        if (levels < 1 || width < 1 || height < 1 || depth < 1)
        {
            return Fail(Gl.InvalidValue, function, "levels, width, height or depth < 1");
        }

        if (texture.Immutable)
        {
            return Fail(Gl.InvalidOperation, function, "texture is immutable");
        }

        var max = Math.Max(width, Math.Max(height, texture.Target == Gl.Texture3D ? depth : 1));
        return levels <= (int)Math.Floor(Math.Log2(max)) + 1 || Fail(Gl.InvalidOperation, function, "too many levels");
    }

    // Writes zeros into a whole image (2D: depth 1), in blocks of rows from one small buffer: storage starts undefined.
    private void ZeroSubImage(int target, int level, int width, int height, int depth, int format, int type)
    {
        if (width == 0 || height == 0 || depth == 0 || format is Gl.DepthComponent or Gl.DepthStencil)
        {
            // Depth images are not uploaded through texSubImage; the driver's storage of them is not readable by the page.
            return;
        }

        long rowBytes = (long)width * BytesPerPixel(format, type);
        var rows = (int)Math.Clamp(ZeroChunk / rowBytes, 1, height);
        var zeros = new byte[rowBytes * rows];
        _gl.PixelStorei(Gl.UnpackAlignment, 1);
        for (var z = 0; z < depth; z++)
        {
            for (var y = 0; y < height; y += rows)
            {
                var count = Math.Min(rows, height - y);
                var data = zeros.AsSpan(0, (int)(rowBytes * count));
                if (Is3DTarget(target))
                {
                    _gl.TexSubImage3D(target, level, 0, y, z, width, count, 1, format, type, data);
                }
                else
                {
                    _gl.TexSubImage2D(target, level, 0, y, width, count, format, type, data);
                }
            }
        }

        _gl.PixelStorei(Gl.UnpackAlignment, _unpackAlignment);
    }

    public void TexImage3D(int target, int level, int internalformat, int width, int height, int depth, int border, int format, int type,
        ReadOnlySpan<byte> pixels, bool hasPixels, WebGlArrayType arrayType)
    {
        const string function = "texImage3D";
        if (!Begin() || Bound3DTexture(target, function) is not { } texture || !CheckFormat2(function, internalformat, format, type)
            || !CheckSize3(function, target, level, width, height, depth) || !CheckNoUnpackBuffer(function))
        {
            return;
        }

        if (border != 0)
        {
            Fail(Gl.InvalidValue, function, "border != 0");
            return;
        }

        if (texture.Immutable)
        {
            Fail(Gl.InvalidOperation, function, "texture is immutable");
            return;
        }

        if (target == Gl.Texture3D && FormatClass(internalformat) is 'd' or 's')
        {
            Fail(Gl.InvalidOperation, function, "depth formats are not 3D textures");
            return;
        }

        byte[]? data = null;
        if (hasPixels && !CheckClientPixels(function, pixels, width, height, depth, format, type, arrayType, out data))
        {
            return;
        }

        _gl.TexImage3D(target, level, internalformat, width, height, depth, 0, format, type, data ?? []);
        if (data is null)
        {
            ZeroSubImage(target, level, width, height, depth, format, type);
        }

        texture.Levels[(target, level)] = (width, height, format, type);
        texture.Images3[(target, level)] = (depth, internalformat);
    }

    public void TexSubImage3D(int target, int level, int xoffset, int yoffset, int zoffset, int width, int height, int depth, int format,
        int type, ReadOnlySpan<byte> pixels, WebGlArrayType arrayType)
    {
        const string function = "texSubImage3D";
        if (!Begin() || !CheckNoUnpackBuffer(function) || !CheckSubImage3(function, target, level, xoffset, yoffset, zoffset, width, height, depth, format, type))
        {
            return;
        }

        if (CheckClientPixels(function, pixels, width, height, depth, format, type, arrayType, out var data))
        {
            _gl.TexSubImage3D(target, level, xoffset, yoffset, zoffset, width, height, depth, format, type, data);
        }
    }

    // The checks of texSubImage3D: a defined image, the format and type of its internal format, and the box inside it.
    private bool CheckSubImage3(string function, int target, int level, int xoffset, int yoffset, int zoffset, int width, int height,
        int depth, int format, int type)
    {
        if (Bound3DTexture(target, function) is not { } texture)
        {
            return false;
        }

        if (!texture.Levels.TryGetValue((target, level), out var image) || !texture.Images3.TryGetValue((target, level), out var image3))
        {
            return Fail(Gl.InvalidOperation, function, "no previously defined texture image");
        }

        if (!CheckFormat2(function, image3.InternalFormat, format, type))
        {
            return false;
        }

        return (xoffset >= 0 && yoffset >= 0 && zoffset >= 0 && width >= 0 && height >= 0 && depth >= 0 && xoffset + width <= image.Width
            && yoffset + height <= image.Height && zoffset + depth <= image3.Depth) || Fail(Gl.InvalidValue, function, "dimensions out of range");
    }

    // ---- Uploads from the PIXEL_UNPACK_BUFFER (WebGL 2.0, section 5.35) ----

    public void TexImage2D(int target, int level, int internalformat, int width, int height, int border, int format, int type, long offset)
    {
        const string function = "texImage2D";
        if (!Begin() || BoundTexture(target, function, faces: true) is not { } texture || !CheckFormat2(function, internalformat, format, type)
            || !CheckMutable(function, texture) || !CheckLevelAndSize(function, target, level, width, height) || !CheckBorder(function, border)
            || !CheckUnpackOffset(function, offset, width, height, 1, format, type))
        {
            return;
        }

        FromUnpackBuffer(() => _gl.TexImage2DFromBuffer(target, level, internalformat, width, height, format, type, (nint)offset));
        DefineImage(texture, target, level, width, height, internalformat, format, type);
    }

    public void TexSubImage2D(int target, int level, int xoffset, int yoffset, int width, int height, int format, int type, long offset)
    {
        const string function = "texSubImage2D";
        if (Begin() && CheckSubImage(function, target, level, xoffset, yoffset, width, height, format, type, fromBuffer: true)
            && CheckUnpackOffset(function, offset, width, height, 1, format, type))
        {
            FromUnpackBuffer(() => _gl.TexSubImage2DFromBuffer(target, level, xoffset, yoffset, width, height, format, type, (nint)offset));
        }
    }

    public void TexImage3D(int target, int level, int internalformat, int width, int height, int depth, int border, int format, int type,
        long offset)
    {
        const string function = "texImage3D";
        if (!Begin() || Bound3DTexture(target, function) is not { } texture || !CheckFormat2(function, internalformat, format, type)
            || !CheckSize3(function, target, level, width, height, depth) || !CheckBorder(function, border) || !CheckMutable(function, texture)
            || !CheckNot3DDepth(function, target, internalformat) || !CheckUnpackOffset(function, offset, width, height, depth, format, type))
        {
            return;
        }

        FromUnpackBuffer(() => _gl.TexImage3DFromBuffer(target, level, internalformat, width, height, depth, format, type, (nint)offset));
        texture.Levels[(target, level)] = (width, height, format, type);
        texture.Images3[(target, level)] = (depth, internalformat);
    }

    public void TexSubImage3D(int target, int level, int xoffset, int yoffset, int zoffset, int width, int height, int depth, int format,
        int type, long offset)
    {
        const string function = "texSubImage3D";
        if (Begin() && CheckSubImage3(function, target, level, xoffset, yoffset, zoffset, width, height, depth, format, type)
            && CheckUnpackOffset(function, offset, width, height, depth, format, type))
        {
            FromUnpackBuffer(() => _gl.TexSubImage3DFromBuffer(target, level, xoffset, yoffset, zoffset, width, height, depth, format, type,
                (nint)offset));
        }
    }

    private bool CheckBorder(string function, int border) => border == 0 || Fail(Gl.InvalidValue, function, "border != 0");

    private bool CheckMutable(string function, GlTexture texture) =>
        !texture.Immutable || Fail(Gl.InvalidOperation, function, "texture is immutable");

    private bool CheckNot3DDepth(string function, int target, int internalformat) =>
        !(target == Gl.Texture3D && FormatClass(internalformat) is 'd' or 's')
        || Fail(Gl.InvalidOperation, function, "depth formats are not 3D textures");

    // An upload from the unpack buffer: one is bound, the offset is aligned to the type, the bytes the unpack parameters ask
    // for lie inside the buffer, no flipY or premultiply (they are not applied to buffer data), and transform feedback does not
    // write into it.
    private bool CheckUnpackOffset(string function, long offset, int width, int height, int depth, int format, int type)
    {
        if (_pixelUnpackBuffer is null)
        {
            return Fail(Gl.InvalidOperation, function, "no PIXEL_UNPACK_BUFFER bound");
        }

        if (offset < 0)
        {
            return Fail(Gl.InvalidValue, function, "negative offset");
        }

        var element = type switch
        {
            Gl.UnsignedByte or Gl.Byte => 1,
            Gl.Short or Gl.UnsignedShort or Gl.HalfFloat or Gl.UnsignedShort565 or Gl.UnsignedShort4444 or Gl.UnsignedShort5551 => 2,
            _ => 4,
        };
        if (offset % element != 0)
        {
            return Fail(Gl.InvalidOperation, function, "offset not a multiple of the type's size");
        }

        if (_flipY || _premultiply)
        {
            return Fail(Gl.InvalidOperation, function, "FLIP_Y or PREMULTIPLY_ALPHA isn't allowed while uploading from PBO");
        }

        if (offset + UnpackSize(width, height, depth, format, type) > _pixelUnpackBuffer.Size)
        {
            return Fail(Gl.InvalidOperation, function, "buffer is not large enough for request");
        }

        return !IsCapturing(_pixelUnpackBuffer) || Fail(Gl.InvalidOperation, function, "buffer is bound for transform feedback");
    }

    // The driver reads the unpack buffer itself, with the page's unpack parameters for this call only.
    private void FromUnpackBuffer(Action upload)
    {
        _gl.PixelStorei(Gl.UnpackRowLength, _unpackRowLength);
        _gl.PixelStorei(Gl.UnpackImageHeight, _unpackImageHeight);
        _gl.PixelStorei(Gl.UnpackSkipPixels, _unpackSkipPixels);
        _gl.PixelStorei(Gl.UnpackSkipRows, _unpackSkipRows);
        _gl.PixelStorei(Gl.UnpackSkipImages, _unpackSkipImages);
        upload();
        foreach (var pname in new[] { Gl.UnpackRowLength, Gl.UnpackImageHeight, Gl.UnpackSkipPixels, Gl.UnpackSkipRows, Gl.UnpackSkipImages })
        {
            _gl.PixelStorei(pname, 0);
        }
    }

    // ---- Uploads from DOM sources with an explicit size (WebGL 2.0, section 5.35) ----

    public void TexImage2D(int target, int level, int internalformat, int width, int height, int border, int format, int type, WebGlPixels source)
    {
        if (!Begin() || !CheckBorder("texImage2D", border))
        {
            return;
        }

        if (Crop("texImage2D", source, _unpackSkipPixels, _unpackSkipRows, width, height) is { } part)
        {
            TexImage2D(target, level, internalformat, format, type, part);
        }
    }

    public void TexSubImage2D(int target, int level, int xoffset, int yoffset, int width, int height, int format, int type, WebGlPixels source)
    {
        if (Begin() && Crop("texSubImage2D", source, _unpackSkipPixels, _unpackSkipRows, width, height) is { } part)
        {
            TexSubImage2D(target, level, xoffset, yoffset, format, type, part);
        }
    }

    public void TexImage3D(int target, int level, int internalformat, int width, int height, int depth, int border, int format, int type,
        WebGlPixels source)
    {
        const string function = "texImage3D";
        if (!Begin() || Bound3DTexture(target, function) is not { } texture
            || !CheckTexImageFormat(function, texture, internalformat, format, type) || !CheckDomSourceFormat(function, format, type)
            || !CheckSize3(function, target, level, width, height, depth) || !CheckBorder(function, border)
            || !CheckNot3DDepth(function, target, internalformat) || SourceImages(function, source, width, height, depth, format, type) is not { } data)
        {
            return;
        }

        _gl.PixelStorei(Gl.UnpackAlignment, 1);
        _gl.TexImage3D(target, level, internalformat, width, height, depth, 0, format, type, data);
        _gl.PixelStorei(Gl.UnpackAlignment, _unpackAlignment);
        texture.Levels[(target, level)] = (width, height, format, type);
        texture.Images3[(target, level)] = (depth, internalformat);
    }

    public void TexSubImage3D(int target, int level, int xoffset, int yoffset, int zoffset, int width, int height, int depth, int format,
        int type, WebGlPixels source)
    {
        const string function = "texSubImage3D";
        if (!Begin() || !CheckNoUnpackBuffer(function) || !CheckDomSourceFormat(function, format, type)
            || !CheckSubImage3(function, target, level, xoffset, yoffset, zoffset, width, height, depth, format, type)
            || SourceImages(function, source, width, height, depth, format, type) is not { } data)
        {
            return;
        }

        _gl.PixelStorei(Gl.UnpackAlignment, 1);
        _gl.TexSubImage3D(target, level, xoffset, yoffset, zoffset, width, height, depth, format, type, data);
        _gl.PixelStorei(Gl.UnpackAlignment, _unpackAlignment);
    }

    // The images of a 3D upload from a DOM source, one below the other in it, each converted to the format and type.
    private byte[]? SourceImages(string function, WebGlPixels source, int width, int height, int depth, int format, int type)
    {
        var imageRows = _unpackImageHeight > 0 ? _unpackImageHeight : height;
        var size = (long)width * height * BytesPerPixel(format, type);
        var data = new byte[size * depth];
        for (var z = 0; z < depth; z++)
        {
            if (Crop(function, source, _unpackSkipPixels, _unpackSkipRows + (_unpackSkipImages + z) * imageRows, width, height) is not { } part)
            {
                return null;
            }

            Convert(part, format, type).CopyTo(data, z * size);
        }

        return data;
    }

    // The rectangle of a DOM source's pixels (rows top to bottom); outside the source it is INVALID_OPERATION.
    private WebGlPixels? Crop(string function, WebGlPixels source, int x, int y, int width, int height)
    {
        if (width < 0 || height < 0 || (long)x + width > source.Width || (long)y + height > source.Height)
        {
            Fail(width < 0 || height < 0 ? Gl.InvalidValue : Gl.InvalidOperation, function, "the rectangle is outside the source");
            return null;
        }

        if (x == 0 && y == 0 && width == source.Width && height == source.Height)
        {
            return source;
        }

        var rgba = new byte[width * height * 4];
        for (var row = 0; row < height; row++)
        {
            source.Rgba.AsSpan(((y + row) * source.Width + x) * 4, width * 4).CopyTo(rgba.AsSpan(row * width * 4));
        }

        return new WebGlPixels(width, height, rgba, source.Premultiplied);
    }

    /// <summary>
    /// Checks an ArrayBufferView of a 3D upload against the type and the size the unpack parameters ask for, and returns its
    /// images tightly in rows of the unpack alignment (UNPACK_FLIP_Y_WEBGL and UNPACK_PREMULTIPLY_ALPHA_WEBGL are not allowed
    /// for 3D uploads: WebGL 2.0, section 5.14.8).
    /// </summary>
    private bool CheckClientPixels(string function, ReadOnlySpan<byte> pixels, int width, int height, int depth, int format, int type,
        WebGlArrayType arrayType, out byte[] data)
    {
        data = [];
        if (arrayType != ArrayTypeFor(type) && !(type == Gl.UnsignedByte && arrayType == WebGlArrayType.Uint8Clamped))
        {
            return Fail(Gl.InvalidOperation, function, $"ArrayBufferView not {ArrayName(ArrayTypeFor(type))}");
        }

        if (_flipY || _premultiply)
        {
            return Fail(Gl.InvalidOperation, function, "FLIP_Y or PREMULTIPLY_ALPHA isn't allowed for uploading 3D textures");
        }

        if (pixels.Length < UnpackSize(width, height, depth, format, type))
        {
            return Fail(Gl.InvalidOperation, function, "ArrayBufferView not big enough for request");
        }

        data = ExtractImages(pixels, width, height, depth, format, type);
        return true;
    }

    // The bytes an upload reads with the unpack parameters (OpenGL ES 3.0, section 3.7.2).
    private long UnpackSize(int width, int height, int depth, int format, int type)
    {
        if (width == 0 || height == 0 || depth == 0)
        {
            return 0;
        }

        long pixel = BytesPerPixel(format, type);
        long rowPixels = _unpackRowLength > 0 ? _unpackRowLength : width;
        var row = (rowPixels * pixel + _unpackAlignment - 1) / _unpackAlignment * _unpackAlignment;
        long imageRows = _unpackImageHeight > 0 ? _unpackImageHeight : height;
        return (_unpackSkipImages + depth - 1) * imageRows * row + (_unpackSkipRows + height - 1) * row + (_unpackSkipPixels + width) * pixel;
    }

    // The images an upload reads, as rows padded to the unpack alignment without the skipped rows, pixels and images.
    private byte[] ExtractImages(ReadOnlySpan<byte> pixels, int width, int height, int depth, int format, int type)
    {
        var pixel = BytesPerPixel(format, type);
        long rowPixels = _unpackRowLength > 0 ? _unpackRowLength : width;
        var sourceRow = (rowPixels * pixel + _unpackAlignment - 1) / _unpackAlignment * _unpackAlignment;
        long imageRows = _unpackImageHeight > 0 ? _unpackImageHeight : height;
        var row = (long)width * pixel;
        var targetRow = (row + _unpackAlignment - 1) / _unpackAlignment * _unpackAlignment;
        var data = new byte[targetRow * height * depth];
        for (var z = 0; z < depth; z++)
        {
            for (var y = 0; y < height; y++)
            {
                var source = (_unpackSkipImages + z) * imageRows * sourceRow + (_unpackSkipRows + y) * sourceRow + (long)_unpackSkipPixels * pixel;
                pixels.Slice((int)source, (int)row).CopyTo(data.AsSpan((int)(((long)z * height + y) * targetRow)));
            }
        }

        return data;
    }

    public void CopyTexSubImage3D(int target, int level, int xoffset, int yoffset, int zoffset, int x, int y, int width, int height)
    {
        const string function = "copyTexSubImage3D";
        if (!Begin() || Bound3DTexture(target, function) is not { } texture || !CheckFramebuffer(function, _readFramebuffer))
        {
            return;
        }

        if (!texture.Levels.TryGetValue((target, level), out var image) || !texture.Images3.TryGetValue((target, level), out var image3))
        {
            Fail(Gl.InvalidOperation, function, "no previously defined texture image");
            return;
        }

        if (xoffset < 0 || yoffset < 0 || zoffset < 0 || width < 0 || height < 0 || xoffset + width > image.Width
            || yoffset + height > image.Height || zoffset >= image3.Depth)
        {
            Fail(Gl.InvalidValue, function, "rectangle out of range");
            return;
        }

        BeforeDraw();
        var (_, source, offset) = InsideFramebuffer(x, y, width, height);
        if (source.Width > 0 && source.Height > 0)
        {
            _gl.CopyTexSubImage3D(target, level, xoffset + offset.X, yoffset + offset.Y, zoffset, source.X, source.Y, source.Width, source.Height);
        }
    }

    public void CompressedTexImage3D(int target, int level, int internalformat, int width, int height, int depth, int border, ReadOnlySpan<byte> data)
    {
        // No compressed texture format is offered (no WEBGL_compressed_texture_* extension).
        if (Begin())
        {
            Fail(Gl.InvalidEnum, "compressedTexImage3D", "invalid internalformat");
        }
    }

    public void CompressedTexSubImage3D(int target, int level, int xoffset, int yoffset, int zoffset, int width, int height, int depth,
        int format, ReadOnlySpan<byte> data)
    {
        if (Begin())
        {
            Fail(Gl.InvalidEnum, "compressedTexSubImage3D", "invalid format");
        }
    }

    public int GetFragDataLocation(IWebGlObject? value, string name)
    {
        if (!Begin() || !Check<GlProgram>(value, "getFragDataLocation", out var program, allowNull: false))
        {
            return -1;
        }

        if (!program!.Linked)
        {
            Fail(Gl.InvalidOperation, "getFragDataLocation", "program not linked");
            return -1;
        }

        return _gl.GetFragDataLocation(program.Name, name);
    }

    public void Uniformui(IWebGlObject? value, int components, ReadOnlySpan<uint> values)
    {
        var function = $"uniform{components}ui";
        if (CheckUniform(function, value, 'u', components, values.Length) is not { } location)
        {
            return;
        }

        var count = Math.Min(values.Length / components, location.Uniform.ArraySize);
        _gl.Uniformuiv(components, location.Uniform.Location, count, values[..(count * components)]);
    }

    public void UniformMatrix(IWebGlObject? value, int columns, int rows, bool transpose, ReadOnlySpan<float> values)
    {
        var function = columns == rows ? $"uniformMatrix{columns}fv" : $"uniformMatrix{columns}x{rows}fv";
        if (CheckUniform(function, value, 'm', columns * rows, values.Length) is not { } location)
        {
            return;
        }

        if (location.Uniform.Type != MatrixType(columns, rows))
        {
            Fail(Gl.InvalidOperation, function, "wrong uniform function for type");
            return;
        }

        var count = Math.Min(values.Length / (columns * rows), location.Uniform.ArraySize);
        _gl.UniformMatrixfv(columns, rows, location.Uniform.Location, count, transpose, values[..(count * columns * rows)]);
    }

    private static int MatrixType(int columns, int rows) => (columns, rows) switch
    {
        (2, 2) => Gl.FloatMat2,
        (3, 3) => Gl.FloatMat3,
        (4, 4) => Gl.FloatMat4,
        (2, 3) => Gl.FloatMat2x3,
        (2, 4) => Gl.FloatMat2x4,
        (3, 2) => Gl.FloatMat3x2,
        (3, 4) => Gl.FloatMat3x4,
        (4, 2) => Gl.FloatMat4x2,
        _ => Gl.FloatMat4x3,
    };

    public void ReadPixels(int x, int y, int width, int height, int format, int type, long offset)
    {
        const string function = "readPixels";
        if (!Begin())
        {
            return;
        }

        if (_pixelPackBuffer is null)
        {
            Fail(Gl.InvalidOperation, function, "no PIXEL_PACK_BUFFER bound");
            return;
        }

        if (!CheckReadFormat(function, format, type))
        {
            return;
        }

        if (width < 0 || height < 0 || offset < 0)
        {
            Fail(Gl.InvalidValue, function, offset < 0 ? "negative offset" : "invalid dimensions");
            return;
        }

        if (offset % Math.Max(1, TypeSize(type)) != 0)
        {
            Fail(Gl.InvalidOperation, function, "offset not a multiple of the type's size");
            return;
        }

        if (offset + PackSize(width, height, format, type) > _pixelPackBuffer.Size)
        {
            Fail(Gl.InvalidOperation, function, "buffer is not large enough for dimensions");
            return;
        }

        if (IsCapturing(_pixelPackBuffer))
        {
            Fail(Gl.InvalidOperation, function, "buffer is bound for transform feedback");
            return;
        }

        if (!CheckFramebuffer(function, _readFramebuffer) || width == 0 || height == 0)
        {
            return;
        }

        if (_clearBeforeDraw && _readFramebuffer is null)
        {
            ClearDrawingBuffer();
        }

        // Only the part inside the framebuffer is read; the driver applies the pack parameters for the buffer's layout.
        var (fbWidth, fbHeight) = FramebufferSize(_readFramebuffer);
        int x0 = Math.Max(x, 0), y0 = Math.Max(y, 0), x1 = Math.Min(x + width, fbWidth), y1 = Math.Min(y + height, fbHeight);
        if (x0 >= x1 || y0 >= y1)
        {
            return;
        }

        _gl.PixelStorei(Gl.PackRowLength, _packRowLength > 0 ? _packRowLength : width);
        _gl.PixelStorei(Gl.PackSkipPixels, _packSkipPixels + x0 - x);
        _gl.PixelStorei(Gl.PackSkipRows, _packSkipRows + y0 - y);
        _gl.ReadPixelsToBuffer(x0, y0, x1 - x0, y1 - y0, format, type, (nint)offset);
        _gl.PixelStorei(Gl.PackRowLength, 0);
        _gl.PixelStorei(Gl.PackSkipPixels, 0);
        _gl.PixelStorei(Gl.PackSkipRows, 0);
    }

    // The bytes readPixels writes with the pack parameters.
    private long PackSize(int width, int height, int format, int type)
    {
        if (width == 0 || height == 0)
        {
            return 0;
        }

        long pixel = BytesPerPixel(format, type);
        long rowPixels = _packRowLength > 0 ? _packRowLength : width;
        var row = (rowPixels * pixel + _packAlignment - 1) / _packAlignment * _packAlignment;
        return (_packSkipRows + height - 1) * row + (_packSkipPixels + width) * pixel;
    }

    /// <summary>
    /// WebGL 2's readPixels formats: RGBA with UNSIGNED_BYTE for normalized, RGBA with FLOAT for float, RGBA_INTEGER with INT or
    /// UNSIGNED_INT for integer color buffers, or the implementation's own pair (OpenGL ES 3.0, section 4.3.1).
    /// </summary>
    private bool CheckReadFormat(string function, int format, int type)
    {
        if (!Formats.Values.Any(f => f.Format == format) || !Formats.Values.Any(f => f.Types.Contains(type)))
        {
            return Fail(Gl.InvalidEnum, function, "invalid format or type");
        }

        var kind = _readFramebuffer is null ? 'n'
            : _readFramebuffer.Attachments.TryGetValue(_readFramebuffer.ReadBuffer, out var attachment) ? FormatClass(AttachmentFormat(attachment)) : 'n';
        var standard = kind switch
        {
            'f' => (Gl.Rgba, Gl.Float),
            'i' => (Gl.RgbaInteger, Gl.Int),
            'u' => (Gl.RgbaInteger, Gl.UnsignedInt),
            _ => (Gl.Rgba, Gl.UnsignedByte),
        };
        if ((format, type) == standard)
        {
            return true;
        }

        Span<int> implementation = stackalloc int[2];
        _gl.GetIntegerv(Gl.ImplementationColorReadFormat, implementation[..1]);
        _gl.GetIntegerv(Gl.ImplementationColorReadType, implementation[1..]);
        return (format, type) == (implementation[0], implementation[1]) || Fail(Gl.InvalidOperation, function, "invalid format/type combination");
    }

    // texImage2D's format checks: WebGL 1's own, or WebGL 2's table, no unpack buffer and a texture that is not immutable.
    private bool CheckTexImageFormat(string function, GlTexture texture, int internalformat, int format, int type)
    {
        if (!_webgl2)
        {
            return CheckFormat(function, internalformat, format, type, checkInternal: true);
        }

        return CheckFormat2(function, internalformat, format, type) && CheckNoUnpackBuffer(function)
            && (!texture.Immutable || Fail(Gl.InvalidOperation, function, "texture is immutable"));
    }

    // An ArrayBufferView of a 2D upload: its kind against the type and its size; in WebGL 2 with the unpack parameters,
    // whose rows and pixels are taken out here.
    private bool CheckClientPixels2D(string function, ReadOnlySpan<byte> pixels, int width, int height, int format, int type,
        WebGlArrayType arrayType, out byte[] data)
    {
        data = [];
        var kindFits = arrayType == ArrayTypeFor(type) || (_webgl2 && type == Gl.UnsignedByte && arrayType == WebGlArrayType.Uint8Clamped);
        if (!kindFits)
        {
            return Fail(Gl.InvalidOperation, function, $"ArrayBufferView not {ArrayName(ArrayTypeFor(type))}");
        }

        if (pixels.Length < (_webgl2 ? UnpackSize(width, height, 1, format, type) : ImageSize(width, height, format, type, _unpackAlignment)))
        {
            return Fail(Gl.InvalidOperation, function, "ArrayBufferView not big enough for request");
        }

        data = _webgl2 ? ExtractImages(pixels, width, height, 1, format, type) : pixels.ToArray();
        return true;
    }

    private void DefineImage(GlTexture texture, int target, int level, int width, int height, int internalformat, int format, int type)
    {
        texture.Levels[(target, level)] = (width, height, format, type);
        if (_webgl2)
        {
            texture.Images3[(target, level)] = (1, internalformat);
        }
    }

    // WebGL 2's TexImageSource table (WebGL 2.0, section 5.35): normalized and float color formats, and the 8-bit unsigned
    // integer ones; the other format checks run on the internal format.
    private bool CheckDomSourceFormat(string function, int format, int type) =>
        !_webgl2
        || (format is not (Gl.DepthComponent or Gl.DepthStencil)
            && type is Gl.UnsignedByte or Gl.HalfFloat or Gl.Float or Gl.UnsignedShort565 or Gl.UnsignedShort4444 or Gl.UnsignedShort5551
                or Gl.UnsignedInt2101010Rev or Gl.UnsignedInt10F11F11FRev or Gl.UnsignedInt5999Rev
            && (format is not (Gl.RedInteger or Gl.RgInteger or Gl.RgbInteger or Gl.RgbaInteger) || type == Gl.UnsignedByte))
        || Fail(Gl.InvalidOperation, function, "format and type not supported for image sources");

    // copyTexImage2D's internal formats in WebGL 2: the unsized ones and the normalized color formats (OpenGL ES 3.0, table 3.15).
    private bool CheckCopyFormat2(string function, GlTexture texture, int internalformat)
    {
        if (!(IsUnsized(internalformat) || internalformat is Gl.R8 or Gl.Rg8 or Gl.Rgb8 or Gl.Rgb565 or Gl.Rgba4 or Gl.Rgb5A1 or Gl.Rgba8
            or Gl.Rgb10A2 or Gl.Srgb8 or Gl.Srgb8Alpha8))
        {
            return Fail(Gl.InvalidEnum, function, "invalid internalformat");
        }

        return !texture.Immutable || Fail(Gl.InvalidOperation, function, "texture is immutable");
    }

    // WebGL 2's generateMipmap: any size, a color-renderable and filterable base level (OpenGL ES 3.0, section 3.8.10).
    private void GenerateMipmap2(string function, int target, GlTexture texture)
    {
        var baseTarget = target == Gl.TextureCubeMap ? Gl.TextureCubeMapPositiveX : target;
        if (!texture.Levels.TryGetValue((baseTarget, 0), out var image) || !texture.Images3.TryGetValue((baseTarget, 0), out var image3))
        {
            Fail(Gl.InvalidOperation, function, "level 0 not defined");
            return;
        }

        var internalformat = image3.InternalFormat;
        var filterable = FormatClass(internalformat) switch
        {
            'n' => IsColorRenderable(internalformat) || IsUnsized(internalformat),
            'f' => IsColorRenderable(internalformat)
                && (internalformat is Gl.R16F or Gl.Rg16F or Gl.Rgba16F or Gl.R11FG11FB10F || Has("OES_texture_float_linear")),
            _ => false,
        };
        if (!filterable)
        {
            Fail(Gl.InvalidOperation, function, "level 0 not color-renderable and filterable");
            return;
        }

        _gl.GenerateMipmap(target);
        if (texture.Immutable)
        {
            return;
        }

        var faces = target == Gl.TextureCubeMap ? Enumerable.Range(Gl.TextureCubeMapPositiveX, 6).ToArray() : [target];
        var (w, h, d, level) = (image.Width, image.Height, image3.Depth, 0);
        while (w > 1 || h > 1 || (target == Gl.Texture3D && d > 1))
        {
            (w, h, level) = (Math.Max(1, w / 2), Math.Max(1, h / 2), level + 1);
            d = target == Gl.Texture3D ? Math.Max(1, d / 2) : d;
            foreach (var face in faces)
            {
                texture.Levels[(face, level)] = (w, h, image.Format, image.Type);
                texture.Images3[(face, level)] = (d, internalformat);
            }
        }
    }

    // WebGL 2's readPixels into an ArrayBufferView: its formats, the pack parameters, and no PIXEL_PACK_BUFFER bound.
    private void ReadPixels2(int x, int y, int width, int height, int format, int type, Span<byte> pixels, WebGlArrayType arrayType)
    {
        const string function = "readPixels";
        if (_pixelPackBuffer is not null)
        {
            Fail(Gl.InvalidOperation, function, "a buffer is bound to PIXEL_PACK_BUFFER");
            return;
        }

        if (!CheckReadFormat(function, format, type))
        {
            return;
        }

        if (width < 0 || height < 0)
        {
            Fail(Gl.InvalidValue, function, "invalid dimensions");
            return;
        }

        if (arrayType != ArrayTypeFor(type) && !(type == Gl.UnsignedByte && arrayType == WebGlArrayType.Uint8Clamped))
        {
            Fail(Gl.InvalidOperation, function, $"ArrayBufferView not {ArrayName(ArrayTypeFor(type))}");
            return;
        }

        if (pixels.Length < PackSize(width, height, format, type))
        {
            Fail(Gl.InvalidOperation, function, "buffer is not large enough for dimensions");
            return;
        }

        if (!CheckFramebuffer(function, _readFramebuffer) || width == 0 || height == 0)
        {
            return;
        }

        var (fbWidth, fbHeight) = FramebufferSize(_readFramebuffer);
        int x0 = Math.Max(x, 0), y0 = Math.Max(y, 0), x1 = Math.Min(x + width, fbWidth), y1 = Math.Min(y + height, fbHeight);
        if (x0 >= x1 || y0 >= y1)
        {
            return;
        }

        if (_clearBeforeDraw && _readFramebuffer is null)
        {
            ClearDrawingBuffer();
        }

        // The part inside the framebuffer, tightly packed, then placed by the pack parameters (pixels outside keep their values).
        var pixel = BytesPerPixel(format, type);
        var inner = new byte[(long)(x1 - x0) * (y1 - y0) * pixel];
        _gl.PixelStorei(Gl.PackAlignment, 1);
        _gl.ReadPixels(x0, y0, x1 - x0, y1 - y0, format, type, inner);
        _gl.PixelStorei(Gl.PackAlignment, _packAlignment);
        long rowPixels = _packRowLength > 0 ? _packRowLength : width;
        var rowLength = (rowPixels * pixel + _packAlignment - 1) / _packAlignment * _packAlignment;
        for (var row = y0; row < y1; row++)
        {
            var target = (_packSkipRows + row - y) * rowLength + (long)(_packSkipPixels + x0 - x) * pixel;
            inner.AsSpan((row - y0) * (x1 - x0) * pixel, (x1 - x0) * pixel).CopyTo(pixels[(int)target..]);
        }
    }
}
