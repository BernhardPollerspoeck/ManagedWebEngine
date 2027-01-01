using System.Runtime.CompilerServices;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Images;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Script.Bindings;
using ManagedWebEngine.Script.Jint.Bindings;
using ManagedWebEngine.Text;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>
/// The 2D canvas API of a realm with a document (#1495): the JavaScript Jint runs (<see cref="CanvasScript"/>, contracts.md
/// 9.102) with this realm's native operations, drawing on the canvas's surface (<see cref="IScriptHost.GetCanvas2D"/>),
/// image sources, colour and font parsing. Drawing calls are hot paths: paths and matrices cross as flat number arrays,
/// read straight from the array's elements; the shared <see cref="CanvasOperations"/> turn them into the canvas contract's
/// types. Engine thread only.
/// </summary>
internal sealed class CanvasBindings
{
    private readonly Realm _realm;
    private readonly IScriptHost _host;

    // Image bitmaps (of img and canvas elements, ImageBitmap) behind opaque handle objects of the script.
    private readonly ConditionalWeakTable<JsObject, Bitmap> _bitmaps = new();

    /// <summary>
    /// The WebCodecs bindings' function that gives a VideoFrame's pixels: RGBA with width and height, null for a closed frame,
    /// undefined for anything that is no VideoFrame. Set by <see cref="WebCodecsBindings"/>; undefined without it (as Jint's).
    /// </summary>
    public object VideoFrameRgba { get; set; } = Undefined.Value;

    public CanvasBindings(Realm realm)
    {
        _realm = realm;
        _host = realm.Host;

        var native = new JsObject(realm.ObjectPrototype);
        Set(native, "has", args => _host.GetCanvas2D(Canvas(args)) is not null);
        Set(native, "save", args => Surface(args, s => s.Save()));
        Set(native, "restore", args => Surface(args, s => s.Restore()));
        Set(native, "reset", args => Draw(args, s => s.Reset()));
        Set(native, "fill", args =>
        {
            var state = State(Arg(args, 3));
            return Draw(args, s => s.Fill(Path(Arg(args, 1), state.Transform), Rule(Arg(args, 2)), state));
        });
        Set(native, "stroke", args =>
        {
            var state = State(Arg(args, 2));
            return Draw(args, s => s.Stroke(Path(Arg(args, 1), state.Transform), state));
        });
        Set(native, "clip", args =>
        {
            var transform = Matrix(Arg(args, 3));
            return Surface(args, s => s.Clip(Path(Arg(args, 1), transform), Rule(Arg(args, 2)), transform));
        });
        Set(native, "clearRect", args =>
            Draw(args, s => s.ClearRect(new Rect(F(args, 1), F(args, 2), F(args, 3), F(args, 4)), Matrix(Arg(args, 5)))));
        Set(native, "text", args =>
        {
            var state = State(Arg(args, 6));
            float? maxWidth = Arg(args, 4) is Undefined ? null : F(args, 4);
            return Draw(args, s => s.DrawText(Operations.ToString(Arg(args, 1)), F(args, 2), F(args, 3), maxWidth,
                Operations.ToBoolean(Arg(args, 5)), state));
        });
        Set(native, "measure", Measure);
        Set(native, "drawImage", args =>
        {
            if (Arg(args, 1) is not JsObject handle || !_bitmaps.TryGetValue(handle, out var bitmap))
            {
                return Undefined.Value;
            }

            var state = State(Arg(args, 10));
            return Draw(args, s => s.DrawImage(bitmap,
                new Rect(F(args, 2), F(args, 3), F(args, 4), F(args, 5)),
                new Rect(F(args, 6), F(args, 7), F(args, 8), F(args, 9)), state));
        });
        Set(native, "getImageData", args =>
        {
            var surface = _host.GetCanvas2D(Canvas(args));
            int x = I(args, 1), y = I(args, 2), width = I(args, 3), height = I(args, 4);
            var bytes = surface?.GetImageData(x, y, width, height) ?? new byte[width * height * 4];
            return _realm.NewTypedArray(ElementKind.Uint8Clamped, bytes);
        });
        Set(native, "putImageData", args =>
        {
            var data = Bytes(Arg(args, 1));
            return Draw(args, s => s.PutImageData(data, I(args, 2), I(args, 3), I(args, 4), I(args, 5),
                new PixelRect(I(args, 6), I(args, 7), I(args, 8), I(args, 9))));
        });
        Set(native, "png", args =>
        {
            var png = _host.GetCanvas2D(Canvas(args))?.EncodePng() ?? [];
            if (Operations.ToBoolean(Arg(args, 1)))
            {
                var buffer = new JsArrayBuffer(_realm.ArrayBufferPrototype, png.Length, null);
                png.CopyTo(buffer.Data, 0);
                return buffer;
            }

            return png.Length == 0 ? "data:," : "data:image/png;base64," + Convert.ToBase64String(png);
        });
        Set(native, "isPointInPath", args =>
        {
            var surface = _host.GetCanvas2D(Canvas(args));
            var transform = Matrix(Arg(args, 5));
            return surface is not null && surface.IsPointInPath(Path(Arg(args, 1), transform), F(args, 2), F(args, 3), Rule(Arg(args, 4)), transform);
        });
        Set(native, "isPointInStroke", args =>
        {
            var surface = _host.GetCanvas2D(Canvas(args));
            var state = State(Arg(args, 4));
            return surface is not null && surface.IsPointInStroke(Path(Arg(args, 1), state.Transform), F(args, 2), F(args, 3), state);
        });
        Set(native, "bitmapOf", args =>
            Arg(args, 0) is HostObject { Target: Element element } && _host.GetCanvasImageSource(element) is { } bitmap ? Handle(bitmap) : null!);
        // A VideoFrame's pixels come from the WebCodecs bindings (#1512, #1640), as in Jint: undefined for no VideoFrame.
        Set(native, "videoFrameRgba", args =>
            VideoFrameRgba is Undefined ? Undefined.Value : Operations.Call(VideoFrameRgba, Undefined.Value, [Arg(args, 0)], "videoFrameRgba"));
        Set(native, "bitmapFromData", args => Handle(CanvasOperations.FromImageData(Bytes(Arg(args, 0)), I(args, 1), I(args, 2))));
        Set(native, "bitmapSize", args =>
            Arg(args, 0) is JsObject handle && _bitmaps.TryGetValue(handle, out var bitmap)
                ? Runtime.CreateArray([(double)bitmap.Width, (double)bitmap.Height])
                : Runtime.CreateArray([0.0, 0.0]));
        Set(native, "bitmapCrop", args =>
            Arg(args, 0) is JsObject handle && _bitmaps.TryGetValue(handle, out var bitmap)
                ? Handle(CanvasOperations.Crop(bitmap, I(args, 1), I(args, 2), I(args, 3), I(args, 4)))
                : null!);
        Set(native, "parseColor", args =>
            _host.ParseCanvasColor(Operations.ToString(Arg(args, 0))) is { } color
                ? Runtime.CreateArray([(double)color.R, (double)color.G, (double)color.B, (double)color.A])
                : null!);
        Set(native, "parseFont", args =>
        {
            if (CanvasOperations.ParseFont(Operations.ToString(Arg(args, 0))) is not { } font)
            {
                return null!;
            }

            var families = Runtime.CreateArray([.. font.Font.Families.Select(family => (object)family)]);
            return Runtime.CreateArray([families, (double)font.Font.SizePx, (double)font.Font.Weight, (double)(int)font.Font.Slant, font.Serialized]);
        });
        realm.RunBindingScript(CanvasScript.Source, CanvasScript.SourceUrl, [native]);
    }

    private void Set(JsObject target, string name, Func<object[], object> body) =>
        target.DefineOwn(name, new PropertySlot(new NativeFunction(_realm, name, 0, (_, args) => body(args)), PropertyFlags.All));

    private static object Arg(object[] args, int index) => index < args.Length ? args[index] : Undefined.Value;

    private static Element Canvas(object[] args) =>
        Arg(args, 0) is HostObject { Target: Element element } ? element : throw new InvalidOperationException("Not a canvas element.");

    private object Surface(object[] args, Action<ICanvas2DSurface> action)
    {
        if (_host.GetCanvas2D(Canvas(args)) is { } surface)
        {
            action(surface);
        }

        return Undefined.Value;
    }

    // A drawing call: the canvas's bitmap changed, so the host shows it with the next frame.
    private object Draw(object[] args, Action<ICanvas2DSurface> action)
    {
        var element = Canvas(args);
        if (_host.GetCanvas2D(element) is { } surface)
        {
            action(surface);
            _host.CanvasDrawn(element);
        }

        return Undefined.Value;
    }

    private object Measure(object[] args)
    {
        var state = State(Arg(args, 2));
        if (_host.GetCanvas2D(Canvas(args)) is not { } surface)
        {
            return null!;
        }

        var m = surface.MeasureText(Operations.ToString(Arg(args, 1)), state);
        return Runtime.CreateArray(
        [
            (double)m.Width, (double)m.ActualBoundingBoxLeft, (double)m.ActualBoundingBoxRight, (double)m.FontBoundingBoxAscent,
            (double)m.FontBoundingBoxDescent, (double)m.ActualBoundingBoxAscent, (double)m.ActualBoundingBoxDescent,
            (double)m.EmHeightAscent, (double)m.EmHeightDescent, (double)m.HangingBaseline, (double)m.AlphabeticBaseline,
            (double)m.IdeographicBaseline,
        ]);
    }

    private JsObject Handle(Bitmap bitmap)
    {
        var handle = new JsObject(_realm.ObjectPrototype);
        _bitmaps.Add(handle, bitmap);
        return handle;
    }

    private static float F(object[] args, int index) => (float)Operations.ToNumber(Arg(args, index));

    private static float F(object value) => (float)Operations.ToNumber(value);

    private static int I(object[] args, int index) => I(Arg(args, index));

    private static int I(object value) => (int)Math.Clamp(Math.Floor(Operations.ToNumber(value)), int.MinValue, int.MaxValue);

    private static CanvasFillRule Rule(object value) => Operations.ToString(value) == "evenodd" ? CanvasFillRule.EvenOdd : CanvasFillRule.NonZero;

    private static CanvasPath Path(object value, Matrix2D drawTransform) => CanvasOperations.Path(Numbers(value), drawTransform);

    /// <summary>The numbers of a flat array; a dense array of the bindings is read straight from its elements.</summary>
    private static float[] Numbers(object value)
    {
        if (value is JsArray array)
        {
            var items = array.Items;
            var result = new float[items.Count];
            for (var i = 0; i < result.Length; i++)
            {
                result[i] = items[i] switch
                {
                    double number => (float)number,
                    Hole => (float)Operations.ToNumber(Operations.Get(array, i.ToString(System.Globalization.CultureInfo.InvariantCulture))),
                    var other => (float)Operations.ToNumber(other),
                };
            }

            return result;
        }

        if (value is not JsObject list)
        {
            return [];
        }

        var length = (int)Operations.ToNumber(Operations.Get(list, "length"));
        var numbers = new float[length];
        for (var i = 0; i < length; i++)
        {
            numbers[i] = (float)Operations.ToNumber(Operations.Get(list, i.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }

        return numbers;
    }

    private static Matrix2D Matrix(object value)
    {
        var m = Numbers(value);
        return m.Length == 6 ? new Matrix2D(m[0], m[1], m[2], m[3], m[4], m[5]) : Matrix2D.Identity;
    }

    /// <summary>The bytes a Uint8ClampedArray (or another view) shows.</summary>
    private static byte[] Bytes(object value) => value switch
    {
        JsTypedArray view => view.Buffer.Data.AsSpan(view.ByteOffset, view.Length * view.ElementSize).ToArray(),
        JsArrayBuffer buffer => buffer.Data.AsSpan(0, buffer.ByteLength).ToArray(),
        _ => throw Operations.TypeError("Illegal invocation"),
    };

    private static object Get(JsObject o, string key) => Operations.Get(o, key);

    private CanvasDrawState State(object value)
    {
        var o = (JsObject)value;
        var shadow = Numbers(Get(o, "sc"));
        var font = (JsObject)Get(o, "f");
        return new CanvasDrawState
        {
            Transform = Matrix(Get(o, "m")),
            Style = Style(Get(o, "st")),
            GlobalAlpha = F(Get(o, "a")),
            Composite = (CanvasCompositeOperation)I(Get(o, "op")),
            LineWidth = F(Get(o, "lw")),
            LineCap = (CanvasLineCap)I(Get(o, "cap")),
            LineJoin = (CanvasLineJoin)I(Get(o, "join")),
            MiterLimit = F(Get(o, "ml")),
            LineDash = Numbers(Get(o, "dash")),
            LineDashOffset = F(Get(o, "doff")),
            ShadowColor = shadow.Length == 4 ? new Color((byte)shadow[0], (byte)shadow[1], (byte)shadow[2], (byte)shadow[3]) : default,
            ShadowBlur = F(Get(o, "sb")),
            ShadowOffsetX = F(Get(o, "sx")),
            ShadowOffsetY = F(Get(o, "sy")),
            Font = new CanvasFont([.. Strings(Get(font, "0"))], F(Get(font, "1")), I(Get(font, "2")), (FontSlant)I(Get(font, "3"))),
            TextAlign = (CanvasTextAlign)I(Get(o, "ta")),
            TextBaseline = (CanvasTextBaseline)I(Get(o, "tb")),
            Direction = I(Get(o, "dir")) == 1 ? TextDirection.Rtl : TextDirection.Ltr,
            ImageSmoothing = Operations.ToBoolean(Get(o, "sm")),
        };
    }

    private static IEnumerable<string> Strings(object value)
    {
        var array = (JsObject)value;
        var length = (int)Operations.ToNumber(Get(array, "length"));
        for (var i = 0; i < length; i++)
        {
            yield return Operations.ToString(Get(array, i.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }
    }

    // A style object of the script: { c: [r, g, b, a] }, { k: kind, g: geometry, s: [offset, r, g, b, a, ...] } or { p: handle, r: repeat, m: matrix }.
    private CanvasStyle Style(object value)
    {
        var o = (JsObject)value;
        var color = Get(o, "c");
        if (color is not Undefined)
        {
            var c = Numbers(color);
            return new CanvasColor(new Color((byte)c[0], (byte)c[1], (byte)c[2], (byte)c[3]));
        }

        var pattern = Get(o, "p");
        if (pattern is not Undefined)
        {
            if (pattern is not JsObject handle || !_bitmaps.TryGetValue(handle, out var bitmap))
            {
                return new CanvasColor(default);
            }

            var repeat = Operations.ToString(Get(o, "r")) switch
            {
                "repeat-x" => TileRepeat.X,
                "repeat-y" => TileRepeat.Y,
                "no-repeat" => TileRepeat.None,
                _ => TileRepeat.Both,
            };
            return new CanvasPattern(bitmap, repeat, Matrix(Get(o, "m")));
        }

        var g = Numbers(Get(o, "g"));
        var s = Numbers(Get(o, "s"));
        var stops = new GradientColorStop[s.Length / 5];
        for (var i = 0; i < stops.Length; i++)
        {
            var at = i * 5;
            stops[i] = new GradientColorStop(s[at], new Color((byte)s[at + 1], (byte)s[at + 2], (byte)s[at + 3], (byte)s[at + 4]));
        }

        return Operations.ToString(Get(o, "k")) switch
        {
            "radial" => new CanvasRadialGradient(g[0], g[1], g[2], g[3], g[4], g[5], stops),
            "conic" => new CanvasConicGradient(g[0], g[1], g[2], stops),
            _ => new CanvasLinearGradient(g[0], g[1], g[2], g[3], stops),
        };
    }
}
