namespace ManagedWebEngine.Gpu.WebGl;

/// <summary>getParameter: the tracked bindings and WebGL's own values, the rest from the driver by its result type.</summary>
internal sealed partial class WebGlContext
{
    private static readonly HashSet<int> BoolParameters =
        [Gl.Blend, Gl.CullFaceCap, Gl.DepthTest, Gl.DepthWritemask, Gl.Dither, Gl.PolygonOffsetFill, Gl.SampleAlphaToCoverage,
            Gl.SampleCoverage, Gl.ScissorTest, Gl.StencilTest, 0x80AB];

    private static readonly HashSet<int> FloatParameters = [0x0B21, 0x8038, 0x2A00, 0x80AA, Gl.DepthClearValue];

    private static readonly Dictionary<int, int> FloatArrayParameters = new()
    {
        [Gl.ColorClearValue] = 4, [0x8005] = 4, [0x0B70] = 2, [0x846E] = 2, [0x846D] = 2,
    };

    private static readonly Dictionary<int, int> IntArrayParameters = new() { [0x0BA2] = 4, [0x0C10] = 4, [Gl.MaxViewportDims] = 2 };

    private static readonly HashSet<int> IntParameters =
    [
        0x0D52, 0x0D53, 0x0D54, 0x0D55, 0x0D56, 0x0D57, 0x0D50, 0x80A8, 0x80A9, 0x0D02, 0x80C9, 0x80CB, 0x80C8, 0x80CA, 0x8009,
        0x883D, 0x0B45, 0x0B74, 0x0B46, 0x8192, Gl.MaxCombinedTextureImageUnits, Gl.MaxCubeMapTextureSize, Gl.MaxFragmentUniformVectors,
        Gl.MaxRenderbufferSize, Gl.MaxTextureImageUnits, Gl.MaxTextureSize, Gl.MaxVaryingVectors, Gl.MaxVertexAttribs,
        Gl.MaxVertexTextureImageUnits, Gl.MaxVertexUniformVectors, 0x0B92, 0x0B94, 0x0B95, 0x0B96, 0x0B93, 0x0B97, Gl.StencilWritemask,
        0x8800, 0x8801, 0x8802, 0x8803, 0x8CA3, 0x8CA4, Gl.StencilBackWritemask, Gl.StencilClearValue, 0x0D51,
    ];

    public object? GetParameter(int pname)
    {
        if (!Begin())
        {
            return null;
        }

        switch (pname)
        {
            case Gl.ArrayBufferBinding:
                return _arrayBuffer;
            case Gl.ElementArrayBufferBinding:
                return _elementBuffer;
            case Gl.FramebufferBinding:
                return _framebuffer;
            case Gl.RenderbufferBinding:
                return _renderbuffer;
            case Gl.CurrentProgram:
                return _program;
            case Gl.TextureBinding2D:
                return _textureUnits[_activeUnit].Tex2D;
            case Gl.TextureBindingCubeMap:
                return _textureUnits[_activeUnit].Cube;
            case Gl.ActiveTextureName:
                return Gl.Texture0 + _activeUnit;
            case Gl.UnpackFlipYWebGl:
                return _flipY;
            case Gl.UnpackPremultiplyAlphaWebGl:
                return _premultiply;
            case Gl.UnpackColorspaceConversionWebGl:
                return _colorspaceConversion;
            case Gl.UnpackAlignment:
                return _unpackAlignment;
            case Gl.PackAlignment:
                return _packAlignment;
            case Gl.Vendor:
                return "WebKit";
            case Gl.RendererName:
                return "WebKit WebGL";
            case Gl.Version:
                return "WebGL 1.0 (OpenGL ES 2.0 ManagedWebEngine)";
            case Gl.ShadingLanguageVersion:
                return "WebGL GLSL ES 1.0 (OpenGL ES GLSL ES 1.0 ManagedWebEngine)";
            case Gl.CompressedTextureFormats:
                return Array.Empty<int>();
            case Gl.ImplementationColorReadFormat:
                return Gl.Rgba;
            case Gl.ImplementationColorReadType:
                return Gl.UnsignedByte;
            case Gl.FragmentShaderDerivativeHintOes when Has("OES_standard_derivatives"):
                break;
            case Gl.MaxTextureMaxAnisotropyExt when Has("EXT_texture_filter_anisotropic"):
                Span<float> anisotropy = stackalloc float[1];
                _gl.GetFloatv(pname, anisotropy);
                return anisotropy[0];
            case Gl.ColorWritemask:
                Span<byte> mask = stackalloc byte[4];
                _gl.GetBooleanv(pname, mask);
                return new[] { mask[0] != 0, mask[1] != 0, mask[2] != 0, mask[3] != 0 };
            default:
                if (BoolParameters.Contains(pname))
                {
                    Span<byte> flag = stackalloc byte[1];
                    _gl.GetBooleanv(pname, flag);
                    return flag[0] != 0;
                }

                if (FloatParameters.Contains(pname))
                {
                    Span<float> value = stackalloc float[1];
                    _gl.GetFloatv(pname, value);
                    return value[0];
                }

                if (FloatArrayParameters.TryGetValue(pname, out var floats))
                {
                    var values = new float[floats];
                    _gl.GetFloatv(pname, values);
                    return values;
                }

                if (IntArrayParameters.TryGetValue(pname, out var ints))
                {
                    var values = new int[ints];
                    _gl.GetIntegerv(pname, values);
                    return values;
                }

                if (!IntParameters.Contains(pname))
                {
                    return Invalid(Gl.InvalidEnum, "getParameter", "invalid parameter name");
                }

                break;
        }

        Span<int> result = stackalloc int[1];
        _gl.GetIntegerv(pname, result);
        return result[0];
    }
}
