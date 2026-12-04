namespace ManagedWebEngine.Gpu.WebGl;

/// <summary>The fixed-function state calls, with WebGL's enum and value checks.</summary>
internal sealed partial class WebGlContext
{
    private static readonly int[] BlendFactors =
        [0, 1, 0x0300, 0x0301, 0x0302, 0x0303, 0x0304, 0x0305, 0x0306, 0x0307, 0x0308, 0x8001, 0x8002, 0x8003, 0x8004];

    private static readonly int[] Caps =
        [Gl.Blend, Gl.CullFaceCap, Gl.DepthTest, Gl.Dither, Gl.PolygonOffsetFill, Gl.SampleAlphaToCoverage, Gl.SampleCoverage, Gl.ScissorTest, Gl.StencilTest];

    private static readonly int[] StencilOps = [Gl.Keep, Gl.Zero, Gl.Replace, Gl.Incr, Gl.Decr, Gl.Invert, Gl.IncrWrap, Gl.DecrWrap];

    private static bool IsCompare(int func) => func is >= Gl.Never and <= Gl.Always;

    private static bool IsFace(int face) => face is Gl.Front or Gl.Back or Gl.FrontAndBack;

    private bool IsBlendEquation(int mode) => mode is Gl.FuncAdd or Gl.FuncSubtract or Gl.FuncReverseSubtract || (_webgl2 && mode is Gl.Min or Gl.Max);

    // WebGL 2 adds RASTERIZER_DISCARD and PRIMITIVE_RESTART_FIXED_INDEX.
    private bool IsCap(int cap) => Caps.Contains(cap) || (_webgl2 && cap is Gl.RasterizerDiscard or Gl.PrimitiveRestartFixedIndex);

    private int _activeUnit;
    private bool _flipY, _premultiply;
    private int _unpackAlignment = 4, _packAlignment = 4, _colorspaceConversion = Gl.BrowserDefaultWebGl;

    public void ActiveTexture(int texture)
    {
        if (!Begin())
        {
            return;
        }

        if (texture < Gl.Texture0 || texture >= Gl.Texture0 + _maxTextureUnits)
        {
            Fail(Gl.InvalidEnum, "activeTexture", "texture unit out of range");
            return;
        }

        _activeUnit = texture - Gl.Texture0;
        _gl.ActiveTexture(texture);
    }

    public void BlendColor(float red, float green, float blue, float alpha)
    {
        if (Begin())
        {
            _gl.BlendColor(red, green, blue, alpha);
        }
    }

    public void BlendEquation(int mode)
    {
        if (Begin() && (IsBlendEquation(mode) || Fail(Gl.InvalidEnum, "blendEquation", "invalid mode")))
        {
            _gl.BlendEquation(mode);
        }
    }

    public void BlendEquationSeparate(int modeRgb, int modeAlpha)
    {
        if (Begin() && (IsBlendEquation(modeRgb) && IsBlendEquation(modeAlpha) || Fail(Gl.InvalidEnum, "blendEquationSeparate", "invalid mode")))
        {
            _gl.BlendEquationSeparate(modeRgb, modeAlpha);
        }
    }

    public void BlendFunc(int sfactor, int dfactor)
    {
        if (Begin() && CheckBlendFactors("blendFunc", sfactor, dfactor))
        {
            _gl.BlendFunc(sfactor, dfactor);
        }
    }

    public void BlendFuncSeparate(int srcRgb, int dstRgb, int srcAlpha, int dstAlpha)
    {
        if (Begin() && CheckBlendFactors("blendFuncSeparate", srcRgb, dstRgb) && CheckBlendFactors("blendFuncSeparate", srcAlpha, dstAlpha))
        {
            _gl.BlendFuncSeparate(srcRgb, dstRgb, srcAlpha, dstAlpha);
        }
    }

    // WebGL 1.0, section 6.13: constant colour and constant alpha may not be combined.
    private bool CheckBlendFactors(string function, int source, int destination)
    {
        if (!BlendFactors.Contains(source) || !BlendFactors.Contains(destination))
        {
            return Fail(Gl.InvalidEnum, function, "invalid factor");
        }

        static bool IsColor(int f) => f is 0x8001 or 0x8002;
        static bool IsAlpha(int f) => f is 0x8003 or 0x8004;
        if ((IsColor(source) && IsAlpha(destination)) || (IsAlpha(source) && IsColor(destination)))
        {
            return Fail(Gl.InvalidOperation, function, "incompatible src and dst");
        }

        return true;
    }

    public void ClearColor(float red, float green, float blue, float alpha)
    {
        if (Begin())
        {
            _gl.ClearColor(red, green, blue, alpha);
        }
    }

    public void ClearDepth(float depth)
    {
        if (Begin())
        {
            _gl.ClearDepthf(Math.Clamp(depth, 0, 1));
        }
    }

    public void ClearStencil(int s)
    {
        if (Begin())
        {
            _gl.ClearStencil(s);
        }
    }

    public void ColorMask(bool red, bool green, bool blue, bool alpha)
    {
        if (Begin())
        {
            _gl.ColorMask(red, green, blue, alpha);
        }
    }

    public void CullFace(int mode)
    {
        if (Begin() && (IsFace(mode) || Fail(Gl.InvalidEnum, "cullFace", "invalid mode")))
        {
            _gl.CullFace(mode);
        }
    }

    public void DepthFunc(int func)
    {
        if (Begin() && (IsCompare(func) || Fail(Gl.InvalidEnum, "depthFunc", "invalid function")))
        {
            _gl.DepthFunc(func);
        }
    }

    public void DepthMask(bool flag)
    {
        if (Begin())
        {
            _gl.DepthMask(flag);
        }
    }

    public void DepthRange(float zNear, float zFar)
    {
        if (!Begin())
        {
            return;
        }

        if (zNear > zFar)
        {
            Fail(Gl.InvalidOperation, "depthRange", "zNear > zFar");
            return;
        }

        _gl.DepthRangef(Math.Clamp(zNear, 0, 1), Math.Clamp(zFar, 0, 1));
    }

    public void Disable(int cap)
    {
        if (Begin() && (IsCap(cap) || Fail(Gl.InvalidEnum, "disable", "invalid capability")))
        {
            _gl.Disable(cap);
        }
    }

    public void Enable(int cap)
    {
        if (Begin() && (IsCap(cap) || Fail(Gl.InvalidEnum, "enable", "invalid capability")))
        {
            _gl.Enable(cap);
        }
    }

    public bool IsEnabled(int cap)
    {
        if (!Begin())
        {
            return false;
        }

        return IsCap(cap) ? _gl.IsEnabled(cap) : Fail(Gl.InvalidEnum, "isEnabled", "invalid capability");
    }

    public void FrontFace(int mode)
    {
        if (Begin() && (mode is Gl.Cw or Gl.Ccw || Fail(Gl.InvalidEnum, "frontFace", "invalid mode")))
        {
            _gl.FrontFace(mode);
        }
    }

    public void Hint(int target, int mode)
    {
        if (!Begin())
        {
            return;
        }

        var validTarget = target == Gl.GenerateMipmapHint || (target == Gl.FragmentShaderDerivativeHintOes && Has("OES_standard_derivatives"));
        if (!validTarget || mode is not (Gl.DontCare or Gl.Fastest or Gl.Nicest))
        {
            Fail(Gl.InvalidEnum, "hint", validTarget ? "invalid mode" : "invalid target");
            return;
        }

        _gl.Hint(target, mode);
    }

    public void LineWidth(float width)
    {
        if (!Begin())
        {
            return;
        }

        if (float.IsNaN(width) || width <= 0)
        {
            Fail(Gl.InvalidValue, "lineWidth", "invalid width");
            return;
        }

        _gl.LineWidth(width);
    }

    public void PixelStorei(int pname, int param)
    {
        if (!Begin())
        {
            return;
        }

        switch (pname)
        {
            case Gl.UnpackFlipYWebGl:
                _flipY = param != 0;
                return;
            case Gl.UnpackPremultiplyAlphaWebGl:
                _premultiply = param != 0;
                return;
            case Gl.UnpackColorspaceConversionWebGl:
                if (param is not (Gl.BrowserDefaultWebGl or 0))
                {
                    Fail(Gl.InvalidValue, "pixelStorei", "invalid parameter for UNPACK_COLORSPACE_CONVERSION_WEBGL");
                    return;
                }

                _colorspaceConversion = param;
                return;
            case Gl.UnpackAlignment or Gl.PackAlignment:
                if (param is not (1 or 2 or 4 or 8))
                {
                    Fail(Gl.InvalidValue, "pixelStorei", "invalid parameter for alignment");
                    return;
                }

                if (pname == Gl.UnpackAlignment)
                {
                    _unpackAlignment = param;
                }
                else
                {
                    _packAlignment = param;
                }

                _gl.PixelStorei(pname, param);
                return;
            case Gl.UnpackRowLength or Gl.UnpackImageHeight or Gl.UnpackSkipPixels or Gl.UnpackSkipRows or Gl.UnpackSkipImages
                or Gl.PackRowLength or Gl.PackSkipPixels or Gl.PackSkipRows when _webgl2:
                // Kept by the context, which reads and writes client memory with them; the driver keeps 0.
                if (param < 0)
                {
                    Fail(Gl.InvalidValue, "pixelStorei", "negative value");
                    return;
                }

                switch (pname)
                {
                    case Gl.UnpackRowLength:
                        _unpackRowLength = param;
                        break;
                    case Gl.UnpackImageHeight:
                        _unpackImageHeight = param;
                        break;
                    case Gl.UnpackSkipPixels:
                        _unpackSkipPixels = param;
                        break;
                    case Gl.UnpackSkipRows:
                        _unpackSkipRows = param;
                        break;
                    case Gl.UnpackSkipImages:
                        _unpackSkipImages = param;
                        break;
                    case Gl.PackRowLength:
                        _packRowLength = param;
                        break;
                    case Gl.PackSkipPixels:
                        _packSkipPixels = param;
                        break;
                    default:
                        _packSkipRows = param;
                        break;
                }

                return;
            default:
                Fail(Gl.InvalidEnum, "pixelStorei", "invalid parameter name");
                return;
        }
    }

    public void PolygonOffset(float factor, float units)
    {
        if (Begin())
        {
            _gl.PolygonOffset(factor, units);
        }
    }

    public void SampleCoverage(float value, bool invert)
    {
        if (Begin())
        {
            _gl.SampleCoverage(Math.Clamp(value, 0, 1), invert);
        }
    }

    public void Scissor(int x, int y, int width, int height)
    {
        if (Begin() && (width >= 0 && height >= 0 || Fail(Gl.InvalidValue, "scissor", "negative size")))
        {
            _gl.Scissor(x, y, width, height);
        }
    }

    public void StencilFunc(int func, int reference, int mask) => StencilFuncSeparate(Gl.FrontAndBack, func, reference, mask, "stencilFunc");

    public void StencilFuncSeparate(int face, int func, int reference, int mask) =>
        StencilFuncSeparate(face, func, reference, mask, "stencilFuncSeparate");

    private void StencilFuncSeparate(int face, int func, int reference, int mask, string function)
    {
        if (Begin() && (IsFace(face) && IsCompare(func) || Fail(Gl.InvalidEnum, function, IsFace(face) ? "invalid function" : "invalid face")))
        {
            _gl.StencilFuncSeparate(face, func, reference, (uint)mask);
        }
    }

    public void StencilMask(int mask)
    {
        if (Begin())
        {
            _gl.StencilMask((uint)mask);
        }
    }

    public void StencilMaskSeparate(int face, int mask)
    {
        if (Begin() && (IsFace(face) || Fail(Gl.InvalidEnum, "stencilMaskSeparate", "invalid face")))
        {
            _gl.StencilMaskSeparate(face, (uint)mask);
        }
    }

    public void StencilOp(int fail, int zfail, int zpass) => StencilOpSeparate(Gl.FrontAndBack, fail, zfail, zpass, "stencilOp");

    public void StencilOpSeparate(int face, int fail, int zfail, int zpass) => StencilOpSeparate(face, fail, zfail, zpass, "stencilOpSeparate");

    private void StencilOpSeparate(int face, int fail, int zfail, int zpass, string function)
    {
        if (Begin() && (IsFace(face) && StencilOps.Contains(fail) && StencilOps.Contains(zfail) && StencilOps.Contains(zpass)
            || Fail(Gl.InvalidEnum, function, IsFace(face) ? "invalid op" : "invalid face")))
        {
            _gl.StencilOpSeparate(face, fail, zfail, zpass);
        }
    }

    public void Viewport(int x, int y, int width, int height)
    {
        if (Begin() && (width >= 0 && height >= 0 || Fail(Gl.InvalidValue, "viewport", "negative size")))
        {
            _gl.Viewport(x, y, width, height);
        }
    }

    public void Flush()
    {
        if (Begin())
        {
            _gl.Flush();
        }
    }

    public void Finish()
    {
        if (Begin())
        {
            _gl.Finish();
        }
    }
}
