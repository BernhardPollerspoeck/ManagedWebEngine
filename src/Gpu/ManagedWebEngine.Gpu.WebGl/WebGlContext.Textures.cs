namespace ManagedWebEngine.Gpu.WebGl;

/// <summary>Textures: targets, format and type combinations, the size of the data, and the DOM sources' pixels.</summary>
internal sealed partial class WebGlContext
{
    private object? Invalid(int error, string function, string message)
    {
        Fail(error, function, message);
        return null;
    }

    public void BindTexture(int target, IWebGlObject? value)
    {
        if (!Begin() || !Check<GlTexture>(value, "bindTexture", out var texture))
        {
            return;
        }

        if (target is not (Gl.Texture2D or Gl.TextureCubeMap) && !(_webgl2 && Is3DTarget(target)))
        {
            Fail(Gl.InvalidEnum, "bindTexture", "invalid target");
            return;
        }

        if (texture is not null)
        {
            if (texture.Target != 0 && texture.Target != target)
            {
                Fail(Gl.InvalidOperation, "bindTexture", "textures can not be used with multiple targets");
                return;
            }

            texture.Target = target;
        }

        switch (target)
        {
            case Gl.Texture2D:
                _textureUnits[_activeUnit].Tex2D = texture;
                break;
            case Gl.TextureCubeMap:
                _textureUnits[_activeUnit].Cube = texture;
                break;
            case Gl.Texture3D:
                _textureUnits[_activeUnit].Tex3D = texture;
                break;
            default:
                _textureUnits[_activeUnit].Array = texture;
                break;
        }

        _gl.BindTexture(target, texture?.Name ?? 0);
    }

    // The texture bound to a texImage target (TEXTURE_2D or a cube face), or to a texParameter target.
    private GlTexture? BoundTexture(int target, string function, bool faces)
    {
        var isFace = target is >= Gl.TextureCubeMapPositiveX and <= Gl.TextureCubeMapNegativeZ;
        if (!faces && _webgl2 && Is3DTarget(target))
        {
            return Bound3DTexture(target, function);
        }

        if (!(target == Gl.Texture2D || (faces ? isFace : target == Gl.TextureCubeMap)))
        {
            Fail(Gl.InvalidEnum, function, "invalid target");
            return null;
        }

        var texture = target == Gl.Texture2D ? _textureUnits[_activeUnit].Tex2D : _textureUnits[_activeUnit].Cube;
        if (texture is null)
        {
            Fail(Gl.InvalidOperation, function, "no texture bound to target");
        }

        return texture;
    }

    private static int Components(int format) => format switch
    {
        Gl.Alpha or Gl.Luminance or Gl.Red or Gl.RedInteger or Gl.DepthComponent => 1,
        Gl.LuminanceAlpha or Gl.Rg or Gl.RgInteger or Gl.DepthStencil => 2,
        Gl.Rgb or Gl.RgbInteger => 3,
        _ => 4,
    };

    private static int BytesPerPixel(int format, int type) => type switch
    {
        Gl.UnsignedByte or Gl.Byte => Components(format),
        Gl.Short or Gl.UnsignedShort or Gl.HalfFloat or Gl.HalfFloatOes => Components(format) * 2,
        Gl.Float or Gl.Int or Gl.UnsignedInt => Components(format) * 4,
        Gl.UnsignedShort565 or Gl.UnsignedShort4444 or Gl.UnsignedShort5551 => 2,
        Gl.Float32UnsignedInt248Rev => 8,
        _ => 4,
    };

    // WebGL 1.0, section 5.14.8: format equals internalformat, and the types each format takes.
    private bool CheckFormat(string function, int internalformat, int format, int type, bool checkInternal)
    {
        if (format is not (Gl.Alpha or Gl.Luminance or Gl.LuminanceAlpha or Gl.Rgb or Gl.Rgba))
        {
            return Fail(Gl.InvalidEnum, function, "invalid format");
        }

        if (type is not (Gl.UnsignedByte or Gl.UnsignedShort565 or Gl.UnsignedShort4444 or Gl.UnsignedShort5551)
            && !(type == Gl.Float && Has("OES_texture_float")))
        {
            return Fail(Gl.InvalidEnum, function, "invalid texture type");
        }

        if (checkInternal && internalformat != format)
        {
            return Fail(Gl.InvalidOperation, function, "format does not match internalformat");
        }

        var fits = type switch
        {
            Gl.UnsignedShort565 => format == Gl.Rgb,
            Gl.UnsignedShort4444 or Gl.UnsignedShort5551 => format == Gl.Rgba,
            _ => true,
        };
        return fits || Fail(Gl.InvalidOperation, function, "invalid type for format");
    }

    private bool CheckLevelAndSize(string function, int target, int level, int width, int height)
    {
        if (_webgl2 && Is3DTarget(target))
        {
            return Fail(Gl.InvalidEnum, function, "invalid target");
        }

        if (level < 0)
        {
            return Fail(Gl.InvalidValue, function, "level < 0");
        }

        var max = target == Gl.Texture2D ? _maxTextureSize : _maxCubeSize;
        if (width < 0 || height < 0 || width > max >> level || height > max >> level)
        {
            return Fail(Gl.InvalidValue, function, "width or height out of range");
        }

        if (target != Gl.Texture2D && width != height)
        {
            return Fail(Gl.InvalidValue, function, "width != height for cube map");
        }

        if (!_webgl2 && level > 0 && (!IsPowerOfTwo(width) || !IsPowerOfTwo(height)))
        {
            return Fail(Gl.InvalidValue, function, "level > 0 not power of 2");
        }

        return true;
    }

    private static bool IsPowerOfTwo(int value) => value > 0 && (value & (value - 1)) == 0;

    private static WebGlArrayType ArrayTypeFor(int type) => type switch
    {
        Gl.UnsignedByte => WebGlArrayType.Uint8,
        Gl.Byte => WebGlArrayType.Int8,
        Gl.Short => WebGlArrayType.Int16,
        Gl.Int => WebGlArrayType.Int32,
        Gl.Float => WebGlArrayType.Float32,
        Gl.UnsignedInt or Gl.UnsignedInt2101010Rev or Gl.UnsignedInt10F11F11FRev or Gl.UnsignedInt5999Rev or Gl.UnsignedInt248 => WebGlArrayType.Uint32,
        Gl.Float32UnsignedInt248Rev => WebGlArrayType.None,
        _ => WebGlArrayType.Uint16,
    };

    private static string ArrayName(WebGlArrayType type) => type switch
    {
        WebGlArrayType.None => "null",
        WebGlArrayType.Float32 => "Float32Array",
        _ => type + "Array",
    };

    // The bytes an image of this size takes with the unpack alignment.
    private static long ImageSize(int width, int height, int format, int type, int alignment)
    {
        if (width == 0 || height == 0)
        {
            return 0;
        }

        long row = (long)width * BytesPerPixel(format, type);
        var padded = (row + alignment - 1) / alignment * alignment;
        return padded * (height - 1) + row;
    }

    public void TexImage2D(int target, int level, int internalformat, int width, int height, int border, int format, int type,
        ReadOnlySpan<byte> pixels, bool hasPixels, WebGlArrayType arrayType)
    {
        const string function = "texImage2D";
        if (!Begin() || BoundTexture(target, function, faces: true) is not { } texture
            || !CheckTexImageFormat(function, texture, internalformat, format, type)
            || !CheckLevelAndSize(function, target, level, width, height))
        {
            return;
        }

        if (border != 0)
        {
            Fail(Gl.InvalidValue, function, "border != 0");
            return;
        }

        byte[]? data = null;
        if (hasPixels)
        {
            if (!CheckClientPixels2D(function, pixels, width, height, format, type, arrayType, out var source))
            {
                return;
            }

            data = Unpack(source, width, height, format, type);
        }
        else
        {
            // No pixels: the image starts as zeros, not as whatever the driver's memory held (WebGL 1.0, section 4.1).
            ZeroTexImage(target, level, internalformat, width, height, format, type);
            DefineImage(texture, target, level, width, height, internalformat, format, type);
            return;
        }

        _gl.TexImage2D(target, level, internalformat, width, height, 0, format, type, data);
        DefineImage(texture, target, level, width, height, internalformat, format, type);
    }

    public void TexImage2D(int target, int level, int internalformat, int format, int type, WebGlPixels source)
    {
        const string function = "texImage2D";
        if (!Begin() || BoundTexture(target, function, faces: true) is not { } texture
            || !CheckTexImageFormat(function, texture, internalformat, format, type) || !CheckDomSourceFormat(function, format, type)
            || !CheckLevelAndSize(function, target, level, source.Width, source.Height))
        {
            return;
        }

        var data = Convert(source, format, type);
        _gl.PixelStorei(Gl.UnpackAlignment, 1);
        _gl.TexImage2D(target, level, internalformat, source.Width, source.Height, 0, format, type, data);
        _gl.PixelStorei(Gl.UnpackAlignment, _unpackAlignment);
        DefineImage(texture, target, level, source.Width, source.Height, internalformat, format, type);
    }

    public void TexSubImage2D(int target, int level, int xoffset, int yoffset, int width, int height, int format, int type,
        ReadOnlySpan<byte> pixels, WebGlArrayType arrayType)
    {
        const string function = "texSubImage2D";
        if (!Begin() || !CheckSubImage(function, target, level, xoffset, yoffset, width, height, format, type))
        {
            return;
        }

        if (!CheckClientPixels2D(function, pixels, width, height, format, type, arrayType, out var source))
        {
            return;
        }

        _gl.TexSubImage2D(target, level, xoffset, yoffset, width, height, format, type, Unpack(source, width, height, format, type));
    }

    public void TexSubImage2D(int target, int level, int xoffset, int yoffset, int format, int type, WebGlPixels source)
    {
        const string function = "texSubImage2D";
        if (!Begin() || !CheckDomSourceFormat(function, format, type)
            || !CheckSubImage(function, target, level, xoffset, yoffset, source.Width, source.Height, format, type))
        {
            return;
        }

        var data = Convert(source, format, type);
        _gl.PixelStorei(Gl.UnpackAlignment, 1);
        _gl.TexSubImage2D(target, level, xoffset, yoffset, source.Width, source.Height, format, type, data);
        _gl.PixelStorei(Gl.UnpackAlignment, _unpackAlignment);
    }

    private bool CheckSubImage(string function, int target, int level, int x, int y, int width, int height, int format, int type,
        bool fromBuffer = false)
    {
        if (BoundTexture(target, function, faces: true) is not { } texture || (!_webgl2 && !CheckFormat(function, format, format, type, checkInternal: false))
            || (_webgl2 && !fromBuffer && !CheckNoUnpackBuffer(function)))
        {
            return false;
        }

        if (!texture.Levels.TryGetValue((target, level), out var image))
        {
            return Fail(Gl.InvalidOperation, function, "no previously defined texture image");
        }

        if (_webgl2 ? !CheckFormat2(function, texture.Images3.TryGetValue((target, level), out var image3) ? image3.InternalFormat : image.Format, format, type)
            : image.Format != format || image.Type != type)
        {
            return Fail(Gl.InvalidOperation, function, "type and format do not match texture");
        }

        if (x < 0 || y < 0 || width < 0 || height < 0 || x + width > image.Width || y + height > image.Height)
        {
            return Fail(Gl.InvalidValue, function, "dimensions out of range");
        }

        return true;
    }

    // An ArrayBufferView's rows, flipped by UNPACK_FLIP_Y_WEBGL and premultiplied by UNPACK_PREMULTIPLY_ALPHA_WEBGL
    // (8-bit RGBA and luminance-alpha).
    private byte[] Unpack(ReadOnlySpan<byte> pixels, int width, int height, int format, int type)
    {
        var size = (int)ImageSize(width, height, format, type, _unpackAlignment);
        var data = pixels[..size].ToArray();
        if (_premultiply && type == Gl.UnsignedByte && format is Gl.Rgba or Gl.LuminanceAlpha)
        {
            var components = Components(format);
            var row = width * components;
            var padded = (row + _unpackAlignment - 1) / _unpackAlignment * _unpackAlignment;
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < row; x += components)
                {
                    var i = y * padded + x;
                    var a = data[i + components - 1];
                    for (var c = 0; c < components - 1; c++)
                    {
                        data[i + c] = (byte)(data[i + c] * a / 255);
                    }
                }
            }
        }

        if (_flipY && height > 1)
        {
            var row = (int)((long)width * BytesPerPixel(format, type));
            var padded = (row + _unpackAlignment - 1) / _unpackAlignment * _unpackAlignment;
            var swap = new byte[row];
            for (var y = 0; y < height / 2; y++)
            {
                var top = data.AsSpan(y * padded, row);
                var bottom = data.AsSpan((height - 1 - y) * padded, row);
                top.CopyTo(swap);
                bottom.CopyTo(top);
                swap.CopyTo(bottom);
            }
        }

        return data;
    }

    // One pixel (components 0 to 255) in a format and type: WebGL 1's, and WebGL 2's TexImageSource formats (WebGL 2.0,
    // section 5.35): one to four components as bytes (the integer formats get the byte values), half floats or floats, and the
    // packed types.
    private static void Encode(Span<byte> target, int format, int type, float r, float g, float b, float a)
    {
        int R = (int)r, G = (int)g, B = (int)b, A = (int)a;
        switch (type)
        {
            case Gl.UnsignedShort565:
                BitConverter.TryWriteBytes(target, (ushort)(((R >> 3) << 11) | ((G >> 2) << 5) | (B >> 3)));
                return;
            case Gl.UnsignedShort4444:
                BitConverter.TryWriteBytes(target, (ushort)(((R >> 4) << 12) | ((G >> 4) << 8) | ((B >> 4) << 4) | (A >> 4)));
                return;
            case Gl.UnsignedShort5551:
                BitConverter.TryWriteBytes(target, (ushort)(((R >> 3) << 11) | ((G >> 3) << 6) | ((B >> 3) << 1) | (A >> 7)));
                return;
            case Gl.UnsignedInt2101010Rev:
                BitConverter.TryWriteBytes(target, (uint)Math.Round(r * 1023 / 255) | ((uint)Math.Round(g * 1023 / 255) << 10)
                    | ((uint)Math.Round(b * 1023 / 255) << 20) | ((uint)Math.Round(a * 3 / 255) << 30));
                return;
            case Gl.UnsignedInt10F11F11FRev:
                // Unsigned 11- and 10-bit floats share half precision's exponent: its bits without the low mantissa bits.
                BitConverter.TryWriteBytes(target, (uint)(HalfBits(r / 255) >> 4) | ((uint)(HalfBits(g / 255) >> 4) << 11)
                    | ((uint)(HalfBits(b / 255) >> 5) << 22));
                return;
            case Gl.UnsignedInt5999Rev:
                BitConverter.TryWriteBytes(target, Rgb9E5(r / 255, g / 255, b / 255));
                return;
        }

        ReadOnlySpan<float> values = format switch
        {
            Gl.Alpha => [a],
            Gl.Luminance or Gl.Red or Gl.RedInteger => [r],
            Gl.LuminanceAlpha => [r, a],
            Gl.Rg or Gl.RgInteger => [r, g],
            Gl.Rgb or Gl.RgbInteger => [r, g, b],
            _ => [r, g, b, a],
        };
        for (var i = 0; i < values.Length; i++)
        {
            switch (type)
            {
                case Gl.Float:
                    BitConverter.TryWriteBytes(target[(i * 4)..], values[i] / 255);
                    break;
                case Gl.HalfFloat or Gl.HalfFloatOes:
                    BitConverter.TryWriteBytes(target[(i * 2)..], HalfBits(values[i] / 255));
                    break;
                default:
                    target[i] = (byte)(int)values[i];
                    break;
            }
        }
    }

    private static ushort HalfBits(float value) => BitConverter.HalfToUInt16Bits((Half)value);

    // RGB9_E5: three 9-bit mantissas with a shared 5-bit exponent (OpenGL ES 3.0, section 3.8.3.2).
    private static uint Rgb9E5(float r, float g, float b)
    {
        var max = Math.Max(r, Math.Max(g, b));
        if (max <= 0)
        {
            return 0;
        }

        var exponent = Math.Max(-16, (int)Math.Floor(Math.Log2(max))) + 1 + 15;
        var denominator = Math.Pow(2, exponent - 15 - 9);
        if ((int)Math.Round(max / denominator) == 512)
        {
            denominator *= 2;
            exponent++;
        }

        uint Mantissa(float v) => (uint)Math.Clamp(Math.Round(v / denominator), 0, 511);
        return Mantissa(r) | (Mantissa(g) << 9) | (Mantissa(b) << 18) | ((uint)exponent << 27);
    }

    // A DOM source's RGBA8 pixels in the format and type asked for, tightly packed, after flipY and the alpha conversion.
    private byte[] Convert(WebGlPixels source, int format, int type)
    {
        int width = source.Width, height = source.Height;
        var bpp = BytesPerPixel(format, type);
        var result = new byte[width * height * bpp];
        for (var y = 0; y < height; y++)
        {
            var sourceRow = _flipY ? height - 1 - y : y;
            for (var x = 0; x < width; x++)
            {
                var s = (sourceRow * width + x) * 4;
                float r = source.Rgba[s], g = source.Rgba[s + 1], b = source.Rgba[s + 2], a = source.Rgba[s + 3];
                if (source.Premultiplied && !_premultiply && a > 0)
                {
                    r = Math.Min(255, r * 255 / a);
                    g = Math.Min(255, g * 255 / a);
                    b = Math.Min(255, b * 255 / a);
                }
                else if (!source.Premultiplied && _premultiply)
                {
                    r = r * a / 255;
                    g = g * a / 255;
                    b = b * a / 255;
                }

                Encode(result.AsSpan((y * width + x) * bpp, bpp), format, type, r, g, b, a);
            }
        }

        return result;
    }

    public void CompressedTexImage2D(int target, int level, int internalformat, int width, int height, int border, ReadOnlySpan<byte> data)
    {
        // No compressed texture format is offered (no WEBGL_compressed_texture_* extension).
        if (Begin())
        {
            Fail(Gl.InvalidEnum, "compressedTexImage2D", "invalid internalformat");
        }
    }

    public void CompressedTexSubImage2D(int target, int level, int xoffset, int yoffset, int width, int height, int format, ReadOnlySpan<byte> data)
    {
        if (Begin())
        {
            Fail(Gl.InvalidEnum, "compressedTexSubImage2D", "invalid format");
        }
    }

    public void CopyTexImage2D(int target, int level, int internalformat, int x, int y, int width, int height, int border)
    {
        const string function = "copyTexImage2D";
        if (!Begin() || BoundTexture(target, function, faces: true) is not { } texture
            || !(_webgl2 ? CheckCopyFormat2(function, texture, internalformat) : CheckFormat(function, internalformat, internalformat, Gl.UnsignedByte, checkInternal: false))
            || !CheckLevelAndSize(function, target, level, width, height) || !CheckFramebuffer(function, _readFramebuffer))
        {
            return;
        }

        var (copyFormat, copyType) = _webgl2 ? ZeroFormat(internalformat) : (internalformat, Gl.UnsignedByte);

        if (border != 0)
        {
            Fail(Gl.InvalidValue, function, "border != 0");
            return;
        }

        BeforeDraw();
        var (inside, source, offset) = InsideFramebuffer(x, y, width, height);
        if (inside)
        {
            _gl.CopyTexImage2D(target, level, internalformat, x, y, width, height, 0);
        }
        else
        {
            // Texels whose source lies outside the framebuffer are zero (WebGL 1.0, section 5.14.12): a zero image, then
            // the part inside copied into it.
            ZeroTexImage(target, level, internalformat, width, height, copyFormat, copyType);
            if (source.Width > 0 && source.Height > 0)
            {
                _gl.CopyTexSubImage2D(target, level, offset.X, offset.Y, source.X, source.Y, source.Width, source.Height);
            }
        }

        DefineImage(texture, target, level, width, height, internalformat, copyFormat, copyType);
    }

    public void CopyTexSubImage2D(int target, int level, int xoffset, int yoffset, int x, int y, int width, int height)
    {
        const string function = "copyTexSubImage2D";
        if (!Begin() || BoundTexture(target, function, faces: true) is not { } texture || !CheckFramebuffer(function, _readFramebuffer))
        {
            return;
        }

        if (!texture.Levels.TryGetValue((target, level), out var image))
        {
            Fail(Gl.InvalidOperation, function, "no previously defined texture image");
            return;
        }

        if (xoffset < 0 || yoffset < 0 || width < 0 || height < 0 || xoffset + width > image.Width || yoffset + height > image.Height)
        {
            Fail(Gl.InvalidValue, function, "rectangle out of range");
            return;
        }

        BeforeDraw();

        // Only the part of the source inside the framebuffer is copied; the texels of the rest keep their (defined) values.
        var (_, source, offset) = InsideFramebuffer(x, y, width, height);
        if (source.Width > 0 && source.Height > 0)
        {
            _gl.CopyTexSubImage2D(target, level, xoffset + offset.X, yoffset + offset.Y, source.X, source.Y, source.Width, source.Height);
        }
    }

    // Defines an image whose texels are all zero: the driver allocates it, then blocks of rows are written from one small
    // zero buffer, so even a 16384×16384 float image needs no managed buffer of its size.
    private void ZeroTexImage(int target, int level, int internalformat, int width, int height, int format, int type)
    {
        _gl.TexImage2D(target, level, internalformat, width, height, 0, format, type, []);
        if (width == 0 || height == 0)
        {
            return;
        }

        long rowBytes = (long)width * BytesPerPixel(format, type);
        var rows = (int)Math.Clamp(ZeroChunk / rowBytes, 1, height);
        var zeros = new byte[rowBytes * rows];
        _gl.PixelStorei(Gl.UnpackAlignment, 1);
        for (var y = 0; y < height; y += rows)
        {
            var count = Math.Min(rows, height - y);
            _gl.TexSubImage2D(target, level, 0, y, width, count, format, type, zeros.AsSpan(0, (int)(rowBytes * count)));
        }

        _gl.PixelStorei(Gl.UnpackAlignment, _unpackAlignment);
    }

    // The part of a source rectangle inside the bound framebuffer, and where it starts relative to the rectangle.
    private (bool Inside, (int X, int Y, int Width, int Height) Source, (int X, int Y) Offset) InsideFramebuffer(int x, int y, int width, int height)
    {
        var (fbWidth, fbHeight) = FramebufferSize(_readFramebuffer);
        int x0 = Math.Max(x, 0), y0 = Math.Max(y, 0);
        int x1 = (int)Math.Min((long)x + width, fbWidth), y1 = (int)Math.Min((long)y + height, fbHeight);
        var inside = x0 == x && y0 == y && x1 == (long)x + width && y1 == (long)y + height;
        return (inside, (x0, y0, Math.Max(x1 - x0, 0), Math.Max(y1 - y0, 0)), (x0 - x, y0 - y));
    }

    public void GenerateMipmap(int target)
    {
        const string function = "generateMipmap";
        if (!Begin() || BoundTexture(target, function, faces: false) is not { } texture)
        {
            return;
        }

        if (_webgl2)
        {
            GenerateMipmap2(function, target, texture);
            return;
        }

        var baseTarget = target == Gl.Texture2D ? Gl.Texture2D : Gl.TextureCubeMapPositiveX;
        if (!texture.Levels.TryGetValue((baseTarget, 0), out var image) || !IsPowerOfTwo(image.Width) || !IsPowerOfTwo(image.Height))
        {
            Fail(Gl.InvalidOperation, function, "level 0 not power of 2 or not all the same size");
            return;
        }

        _gl.GenerateMipmap(target);
        var (w, h, level) = (image.Width, image.Height, 0);
        while (w > 1 || h > 1)
        {
            (w, h, level) = (Math.Max(1, w / 2), Math.Max(1, h / 2), level + 1);
            texture.Levels[(baseTarget, level)] = (w, h, image.Format, image.Type);
        }
    }

    private bool CheckTexParameter(string function, int target, int pname, float value)
    {
        if (BoundTexture(target, function, faces: false) is null)
        {
            return false;
        }

        if (_webgl2)
        {
            return CheckSamplerParameter(function, pname, value, texture: true);
        }

        var param = (int)value;
        var valid = pname switch
        {
            Gl.TextureMinFilter => param is Gl.Nearest or Gl.Linear or (>= Gl.NearestMipmapNearest and <= Gl.LinearMipmapLinear),
            Gl.TextureMagFilter => param is Gl.Nearest or Gl.Linear,
            Gl.TextureWrapS or Gl.TextureWrapT => param is Gl.Repeat or Gl.ClampToEdge or Gl.MirroredRepeat,
            Gl.TextureMaxAnisotropyExt when Has("EXT_texture_filter_anisotropic") => true,
            _ => (bool?)null,
        };
        if (valid is null)
        {
            return Fail(Gl.InvalidEnum, function, "invalid parameter name");
        }

        if (pname == Gl.TextureMaxAnisotropyExt && value < 1)
        {
            return Fail(Gl.InvalidValue, function, "invalid parameter");
        }

        return valid.Value || Fail(Gl.InvalidEnum, function, "invalid parameter");
    }

    public void TexParameterf(int target, int pname, float param)
    {
        if (Begin() && CheckTexParameter("texParameterf", target, pname, param))
        {
            _gl.TexParameterf(target, pname, param);
        }
    }

    public void TexParameteri(int target, int pname, int param)
    {
        if (Begin() && CheckTexParameter("texParameteri", target, pname, param))
        {
            _gl.TexParameteri(target, pname, param);
        }
    }

    public object? GetTexParameter(int target, int pname)
    {
        if (!Begin() || BoundTexture(target, "getTexParameter", faces: false) is null)
        {
            return null;
        }

        if (pname == Gl.TextureMaxAnisotropyExt && Has("EXT_texture_filter_anisotropic"))
        {
            Span<float> f = stackalloc float[1];
            _gl.GetTexParameterfv(target, pname, f);
            return f[0];
        }

        if (_webgl2 && pname is Gl.TextureMinLod or Gl.TextureMaxLod)
        {
            Span<float> lod = stackalloc float[1];
            _gl.GetTexParameterfv(target, pname, lod);
            return lod[0];
        }

        if (_webgl2 && pname == Gl.TextureImmutableFormat)
        {
            return BoundTexture(target, "getTexParameter", faces: false)!.Immutable;
        }

        if (pname is not (Gl.TextureMinFilter or Gl.TextureMagFilter or Gl.TextureWrapS or Gl.TextureWrapT)
            && !(_webgl2 && pname is Gl.TextureWrapR or Gl.TextureBaseLevel or Gl.TextureMaxLevel or Gl.TextureCompareMode
                or Gl.TextureCompareFunc or Gl.TextureImmutableLevels))
        {
            return Invalid(Gl.InvalidEnum, "getTexParameter", "invalid parameter name");
        }

        Span<int> value = stackalloc int[1];
        _gl.GetTexParameteriv(target, pname, value);
        return value[0];
    }
}
