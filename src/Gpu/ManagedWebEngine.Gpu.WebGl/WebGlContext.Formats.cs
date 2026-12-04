namespace ManagedWebEngine.Gpu.WebGl;

/// <summary>
/// WebGL 2's texture and renderbuffer formats (OpenGL ES 3.0, tables 3.2, 3.3 and 3.13; WebGL 2.0, section 5.14.8 and
/// EXT_color_buffer_float): each internal format with the format and types it takes and its kind.
/// </summary>
internal sealed partial class WebGlContext
{
    /// <summary>n: normalized fixed point, f: float, i: signed integer, u: unsigned integer, d: depth, s: depth and stencil, x: stencil.</summary>
    private readonly record struct GlFormat(int Format, int[] Types, char Class, bool ColorRenderable, bool FloatRenderable = false);

    private static readonly Dictionary<int, GlFormat> Formats = new()
    {
        [Gl.Rgba] = new(Gl.Rgba, [Gl.UnsignedByte, Gl.UnsignedShort4444, Gl.UnsignedShort5551], 'n', true),
        [Gl.Rgb] = new(Gl.Rgb, [Gl.UnsignedByte, Gl.UnsignedShort565], 'n', true),
        [Gl.LuminanceAlpha] = new(Gl.LuminanceAlpha, [Gl.UnsignedByte], 'n', false),
        [Gl.Luminance] = new(Gl.Luminance, [Gl.UnsignedByte], 'n', false),
        [Gl.Alpha] = new(Gl.Alpha, [Gl.UnsignedByte], 'n', false),
        [Gl.R8] = new(Gl.Red, [Gl.UnsignedByte], 'n', true),
        [Gl.R8Snorm] = new(Gl.Red, [Gl.Byte], 'n', false),
        [Gl.R16F] = new(Gl.Red, [Gl.HalfFloat, Gl.Float], 'f', false, true),
        [Gl.R32F] = new(Gl.Red, [Gl.Float], 'f', false, true),
        [Gl.R8ui] = new(Gl.RedInteger, [Gl.UnsignedByte], 'u', true),
        [Gl.R8i] = new(Gl.RedInteger, [Gl.Byte], 'i', true),
        [Gl.R16ui] = new(Gl.RedInteger, [Gl.UnsignedShort], 'u', true),
        [Gl.R16i] = new(Gl.RedInteger, [Gl.Short], 'i', true),
        [Gl.R32ui] = new(Gl.RedInteger, [Gl.UnsignedInt], 'u', true),
        [Gl.R32i] = new(Gl.RedInteger, [Gl.Int], 'i', true),
        [Gl.Rg8] = new(Gl.Rg, [Gl.UnsignedByte], 'n', true),
        [Gl.Rg8Snorm] = new(Gl.Rg, [Gl.Byte], 'n', false),
        [Gl.Rg16F] = new(Gl.Rg, [Gl.HalfFloat, Gl.Float], 'f', false, true),
        [Gl.Rg32F] = new(Gl.Rg, [Gl.Float], 'f', false, true),
        [Gl.Rg8ui] = new(Gl.RgInteger, [Gl.UnsignedByte], 'u', true),
        [Gl.Rg8i] = new(Gl.RgInteger, [Gl.Byte], 'i', true),
        [Gl.Rg16ui] = new(Gl.RgInteger, [Gl.UnsignedShort], 'u', true),
        [Gl.Rg16i] = new(Gl.RgInteger, [Gl.Short], 'i', true),
        [Gl.Rg32ui] = new(Gl.RgInteger, [Gl.UnsignedInt], 'u', true),
        [Gl.Rg32i] = new(Gl.RgInteger, [Gl.Int], 'i', true),
        [Gl.Rgb8] = new(Gl.Rgb, [Gl.UnsignedByte], 'n', true),
        [Gl.Srgb8] = new(Gl.Rgb, [Gl.UnsignedByte], 'n', false),
        [Gl.Rgb565] = new(Gl.Rgb, [Gl.UnsignedByte, Gl.UnsignedShort565], 'n', true),
        [Gl.Rgb8Snorm] = new(Gl.Rgb, [Gl.Byte], 'n', false),
        [Gl.R11FG11FB10F] = new(Gl.Rgb, [Gl.UnsignedInt10F11F11FRev, Gl.HalfFloat, Gl.Float], 'f', false, true),
        [Gl.Rgb9E5] = new(Gl.Rgb, [Gl.UnsignedInt5999Rev, Gl.HalfFloat, Gl.Float], 'f', false),
        [Gl.Rgb16F] = new(Gl.Rgb, [Gl.HalfFloat, Gl.Float], 'f', false),
        [Gl.Rgb32F] = new(Gl.Rgb, [Gl.Float], 'f', false),
        [Gl.Rgb8ui] = new(Gl.RgbInteger, [Gl.UnsignedByte], 'u', false),
        [Gl.Rgb8i] = new(Gl.RgbInteger, [Gl.Byte], 'i', false),
        [Gl.Rgb16ui] = new(Gl.RgbInteger, [Gl.UnsignedShort], 'u', false),
        [Gl.Rgb16i] = new(Gl.RgbInteger, [Gl.Short], 'i', false),
        [Gl.Rgb32ui] = new(Gl.RgbInteger, [Gl.UnsignedInt], 'u', false),
        [Gl.Rgb32i] = new(Gl.RgbInteger, [Gl.Int], 'i', false),
        [Gl.Rgba8] = new(Gl.Rgba, [Gl.UnsignedByte], 'n', true),
        [Gl.Srgb8Alpha8] = new(Gl.Rgba, [Gl.UnsignedByte], 'n', true),
        [Gl.Rgba8Snorm] = new(Gl.Rgba, [Gl.Byte], 'n', false),
        [Gl.Rgb5A1] = new(Gl.Rgba, [Gl.UnsignedByte, Gl.UnsignedShort5551, Gl.UnsignedInt2101010Rev], 'n', true),
        [Gl.Rgba4] = new(Gl.Rgba, [Gl.UnsignedByte, Gl.UnsignedShort4444], 'n', true),
        [Gl.Rgb10A2] = new(Gl.Rgba, [Gl.UnsignedInt2101010Rev], 'n', true),
        [Gl.Rgba16F] = new(Gl.Rgba, [Gl.HalfFloat, Gl.Float], 'f', false, true),
        [Gl.Rgba32F] = new(Gl.Rgba, [Gl.Float], 'f', false, true),
        [Gl.Rgba8ui] = new(Gl.RgbaInteger, [Gl.UnsignedByte], 'u', true),
        [Gl.Rgba8i] = new(Gl.RgbaInteger, [Gl.Byte], 'i', true),
        [Gl.Rgb10A2ui] = new(Gl.RgbaInteger, [Gl.UnsignedInt2101010Rev], 'u', true),
        [Gl.Rgba16ui] = new(Gl.RgbaInteger, [Gl.UnsignedShort], 'u', true),
        [Gl.Rgba16i] = new(Gl.RgbaInteger, [Gl.Short], 'i', true),
        [Gl.Rgba32ui] = new(Gl.RgbaInteger, [Gl.UnsignedInt], 'u', true),
        [Gl.Rgba32i] = new(Gl.RgbaInteger, [Gl.Int], 'i', true),
        [Gl.DepthComponent16] = new(Gl.DepthComponent, [Gl.UnsignedShort, Gl.UnsignedInt], 'd', false),
        [Gl.DepthComponent24] = new(Gl.DepthComponent, [Gl.UnsignedInt], 'd', false),
        [Gl.DepthComponent32F] = new(Gl.DepthComponent, [Gl.Float], 'd', false),
        [Gl.Depth24Stencil8] = new(Gl.DepthStencil, [Gl.UnsignedInt248], 's', false),
        [Gl.Depth32FStencil8] = new(Gl.DepthStencil, [Gl.Float32UnsignedInt248Rev], 's', false),
    };

    /// <summary>The kind of an image of this internal format: as a color, depth or stencil attachment, or for clearBuffer.</summary>
    private static char FormatClass(int internalformat) =>
        Formats.TryGetValue(internalformat, out var info) ? info.Class
        : internalformat == Gl.StencilIndex8 ? 'x' : internalformat == Gl.DepthStencil ? 's' : 'n';

    /// <summary>WebGL 2: whether an internal format is color-renderable (float formats with EXT_color_buffer_float).</summary>
    private bool IsColorRenderable(int internalformat) =>
        Formats.TryGetValue(internalformat, out var info) && (info.ColorRenderable || (info.FloatRenderable && Has("EXT_color_buffer_float")));

    private static bool IsUnsized(int internalformat) =>
        internalformat is Gl.Rgba or Gl.Rgb or Gl.LuminanceAlpha or Gl.Luminance or Gl.Alpha;

    /// <summary>WebGL 2.0's format and type table for texImage, texSubImage and texStorage.</summary>
    private bool CheckFormat2(string function, int internalformat, int format, int type)
    {
        if (!Formats.TryGetValue(internalformat, out var info))
        {
            return Fail(Gl.InvalidEnum, function, "invalid internalformat");
        }

        if (!Formats.Values.Any(f => f.Format == format))
        {
            return Fail(Gl.InvalidEnum, function, "invalid format");
        }

        if (!Formats.Values.Any(f => f.Types.Contains(type)))
        {
            return Fail(Gl.InvalidEnum, function, "invalid type");
        }

        return (info.Format == format && info.Types.Contains(type)) || Fail(Gl.InvalidOperation, function, "invalid format/type combination");
    }

    /// <summary>The format and a type an internal format's image is zeroed with.</summary>
    private static (int Format, int Type) ZeroFormat(int internalformat) =>
        Formats.TryGetValue(internalformat, out var info) ? (info.Format, info.Types[0]) : (Gl.Rgba, Gl.UnsignedByte);
}
