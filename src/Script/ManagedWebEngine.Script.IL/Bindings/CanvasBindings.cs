using System.Globalization;
using System.Runtime.CompilerServices;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Images;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Script.Bindings;
using ManagedWebEngine.Text;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>
/// The 2D canvas API of a realm with a document (#1200, #1577): the JavaScript of <see cref="CanvasScript"/>, the same Jint
/// runs (getContext('2d'), toDataURL, toBlob, CanvasRenderingContext2D, Path2D, ImageData, CanvasGradient, CanvasPattern,
/// TextMetrics, ImageBitmap, createImageBitmap), over the canvas's bitmap (<see cref="IScriptHost.GetCanvas2D"/>). This
/// class gives the script its native operations: paths cross as flat number arrays, the state as a plain object per call,
/// image bitmaps as opaque handle objects. No VideoFrame source: the own engine has no WebCodecs yet. Engine thread only.
/// </summary>
internal sealed class CanvasBindings
{
    // Path commands of the flat arrays (CanvasScript writes them).
    private const int MoveTo = 0, LineTo = 1, Quad = 2, Bezier = 3, ArcTo = 4, Ellipse = 5, Rect = 6, RoundRect = 7, Close = 8,
        AddPath = 9, PathTransform = 10;

    private readonly Realm _realm;
    private readonly DomBindings _dom;
    private readonly IScriptHost _host;

    // Image bitmaps (of img and canvas elements, ImageBitmap) behind opaque handle objects of the script.
    private readonly ConditionalWeakTable<JsObject, Bitmap> _bitmaps = new();

    public CanvasBindings(Realm realm, DomBindings dom)
    {
        _realm = realm;
        _dom = dom;
        _host = realm.Host;
        var native = new JsObject(realm.ObjectPrototype);
        Set(native, "has", a => _host.GetCanvas2D(Canvas(a, 0)) is not null);
        Set(native, "save", a => Surface(a, s => s.Save()));
        Set(native, "restore", a => Surface(a, s => s.Restore()));
        Set(native, "reset", a => Draw(a, s => s.Reset()));
        Set(native, "fill", a =>
        {
            var state = State(Arg(a, 3));
            return Draw(a, s => s.Fill(Path(Arg(a, 1), state.Transform), Rule(Arg(a, 2)), state));
        });
        Set(native, "stroke", a =>
        {
            var state = State(Arg(a, 2));
            return Draw(a, s => s.Stroke(Path(Arg(a, 1), state.Transform), state));
        });
        Set(native, "clip", a =>
        {
            var transform = Matrix(Arg(a, 3));
            return Surface(a, s => s.Clip(Path(Arg(a, 1), transform), Rule(Arg(a, 2)), transform));
        });
        Set(native, "clearRect", a =>
            Draw(a, s => s.ClearRect(new Primitives.Rect(F(a, 1), F(a, 2), F(a, 3), F(a, 4)), Matrix(Arg(a, 5)))));
        Set(native, "text", a =>
        {
            var state = State(Arg(a, 6));
            float? maxWidth = Arg(a, 4) is Undefined ? null : F(a, 4);
            return Draw(a, s => s.DrawText(Operations.ToString(Arg(a, 1)), F(a, 2), F(a, 3), maxWidth,
                Operations.ToBoolean(Arg(a, 5)), state));
        });
        Set(native, "measure", Measure);
        Set(native, "drawImage", a =>
        {
            if (Arg(a, 1) is not JsObject handle || !_bitmaps.TryGetValue(handle, out var bitmap))
            {
                return Undefined.Value;
            }

            var state = State(Arg(a, 10));
            return Draw(a, s => s.DrawImage(bitmap, new Primitives.Rect(F(a, 2), F(a, 3), F(a, 4), F(a, 5)),
                new Primitives.Rect(F(a, 6), F(a, 7), F(a, 8), F(a, 9)), state));
        });
        Set(native, "getImageData", a =>
        {
            var surface = _host.GetCanvas2D(Canvas(a, 0));
            int x = I(a, 1), y = I(a, 2), width = I(a, 3), height = I(a, 4);
            var bytes = surface?.GetImageData(x, y, width, height) ?? new byte[width * height * 4];
            return _realm.NewTypedArray(ElementKind.Uint8Clamped, bytes);
        });
        Set(native, "putImageData", a =>
        {
            var data = Bytes(Arg(a, 1));
            return Draw(a, s => s.PutImageData(data, I(a, 2), I(a, 3), I(a, 4), I(a, 5), new PixelRect(I(a, 6), I(a, 7), I(a, 8), I(a, 9))));
        });
        Set(native, "png", a =>
        {
            var png = _host.GetCanvas2D(Canvas(a, 0))?.EncodePng() ?? [];
            if (Operations.ToBoolean(Arg(a, 1)))
            {
                var buffer = new JsArrayBuffer(_realm.ArrayBufferPrototype, 0, null) { Data = png };
                buffer.ByteLength = png.Length;
                return buffer;
            }

            return png.Length == 0 ? "data:," : "data:image/png;base64," + Convert.ToBase64String(png);
        });
        Set(native, "isPointInPath", a =>
        {
            var surface = _host.GetCanvas2D(Canvas(a, 0));
            var transform = Matrix(Arg(a, 5));
            return surface is not null && surface.IsPointInPath(Path(Arg(a, 1), transform), F(a, 2), F(a, 3), Rule(Arg(a, 4)), transform);
        });
        Set(native, "isPointInStroke", a =>
        {
            var surface = _host.GetCanvas2D(Canvas(a, 0));
            var state = State(Arg(a, 4));
            return surface is not null && surface.IsPointInStroke(Path(Arg(a, 1), state.Transform), F(a, 2), F(a, 3), state);
        });
        Set(native, "bitmapOf", a =>
            ElementOf(Arg(a, 0)) is { } element && _host.GetCanvasImageSource(element) is { } bitmap ? Handle(bitmap) : null!);
        // VideoFrame is WebCodecs (#1512), which the own engine does not have yet: no frame is ever a source.
        Set(native, "videoFrameRgba", _ => Undefined.Value);
        Set(native, "bitmapFromData", a => Handle(FromImageData(Bytes(Arg(a, 0)), I(a, 1), I(a, 2))));
        Set(native, "bitmapSize", a =>
            Arg(a, 0) is JsObject handle && _bitmaps.TryGetValue(handle, out var bitmap)
                ? Runtime.CreateArray([(double)bitmap.Width, (double)bitmap.Height])
                : Runtime.CreateArray([0d, 0d]));
        Set(native, "bitmapCrop", a =>
            Arg(a, 0) is JsObject handle && _bitmaps.TryGetValue(handle, out var bitmap)
                ? Handle(Crop(bitmap, I(a, 1), I(a, 2), I(a, 3), I(a, 4)))
                : null!);
        Set(native, "parseColor", a =>
            _host.ParseCanvasColor(Operations.ToString(Arg(a, 0))) is { } color
                ? Runtime.CreateArray([(double)color.R, (double)color.G, (double)color.B, (double)color.A])
                : null!);
        Set(native, "parseFont", a =>
            CanvasFontShorthand.Parse(Operations.ToString(Arg(a, 0))) is { } font
                ? Runtime.CreateArray([Runtime.CreateArray([.. font.Families]), (double)font.SizePx, (double)font.Weight, (double)font.Slant,
                    font.Serialized])
                : null!);
        realm.RunBindingScript(CanvasScript.Source, CanvasScript.SourceUrl, [native]);
    }

    private void Set(JsObject target, string name, Func<object[], object> body) =>
        target.DefineOwn(name, new PropertySlot(new NativeFunction(_realm, name, 0, (_, args) => body(args)), PropertyFlags.All));

    private static object Arg(object[] args, int index) => WebIdl.Arg(args, index);

    // The element behind an element wrapper of this realm; null for anything else.
    private Element? ElementOf(object value) =>
        value is HostObject { Target: Element element } wrapper && wrapper.Bindings == _dom ? element : null;

    private Element Canvas(object[] args, int index) =>
        ElementOf(Arg(args, index)) ?? throw new InvalidOperationException("Not a canvas element.");

    private object Surface(object[] args, Action<ICanvas2DSurface> action)
    {
        if (_host.GetCanvas2D(Canvas(args, 0)) is { } surface)
        {
            action(surface);
        }

        return Undefined.Value;
    }

    // A drawing call: the canvas's bitmap changed, so the host shows it with the next frame.
    private object Draw(object[] args, Action<ICanvas2DSurface> action)
    {
        var element = Canvas(args, 0);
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
        if (_host.GetCanvas2D(Canvas(args, 0)) is not { } surface)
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

    private static float F(object value) => (float)Operations.ToNumber(value);

    private static float F(object[] args, int index) => F(Arg(args, index));

    private static int I(object value) => (int)Math.Clamp(Math.Floor(Operations.ToNumber(value)), int.MinValue, int.MaxValue);

    private static int I(object[] args, int index) => I(Arg(args, index));

    private static CanvasFillRule Rule(object value) => Operations.ToString(value) == "evenodd" ? CanvasFillRule.EvenOdd : CanvasFillRule.NonZero;

    private static object Get(object target, string name) => Operations.Get(target, name);

    private static object Item(object target, int index) => Operations.Get(target, index.ToString(CultureInfo.InvariantCulture));

    /// <summary>The bytes a Uint8ClampedArray (or another view) shows, copied.</summary>
    private static byte[] Bytes(object value) => value switch
    {
        JsTypedArray view => view.Buffer.Data.AsSpan(view.ByteOffset, view.Length * view.ElementSize).ToArray(),
        JsArrayBuffer buffer => buffer.Data.AsSpan(0, buffer.ByteLength).ToArray(),
        _ => [],
    };

    private static float[] Numbers(object value)
    {
        if (value is not JsObject array)
        {
            return [];
        }

        var length = (int)Operations.ToNumber(Get(array, "length"));
        var result = new float[length];
        for (var i = 0; i < length; i++)
        {
            result[i] = F(Item(array, i));
        }

        return result;
    }

    private static Matrix2D Matrix(object value)
    {
        var m = Numbers(value);
        return m.Length == 6 ? new Matrix2D(m[0], m[1], m[2], m[3], m[4], m[5]) : Matrix2D.Identity;
    }

    /// <summary>
    /// A path from its flat array, as Jint's: the current default path carries the transform of its commands (PathTransform
    /// markers, HTML §4.12.5.1.14); segments whose transform differs from the drawing's are mapped into its coordinates.
    /// </summary>
    private static CanvasPath Path(object value, Matrix2D drawTransform)
    {
        var numbers = Numbers(value);
        var index = 0;
        var segments = new List<(Matrix2D Transform, List<CanvasPathCommand> Commands)> { (drawTransform, []) };
        ReadCommands(numbers, ref index, numbers.Length, segments);
        if (segments.All(segment => segment.Transform == drawTransform || segment.Commands.Count == 0))
        {
            return new CanvasPath([.. segments.SelectMany(segment => segment.Commands)]);
        }

        if (!drawTransform.TryInvert(out var inverse))
        {
            return new CanvasPath([]);
        }

        return new CanvasPath([.. segments.Where(segment => segment.Commands.Count > 0)
            .Select(segment => (CanvasPathCommand)new CanvasAddPath(new CanvasPath(segment.Commands), Matrix2D.Then(segment.Transform, inverse)))]);
    }

    private static void ReadCommands(float[] n, ref int i, int end, List<(Matrix2D Transform, List<CanvasPathCommand> Commands)> segments)
    {
        while (i < end)
        {
            var commands = segments[^1].Commands;
            var op = (int)n[i++];
            switch (op)
            {
                case MoveTo:
                    commands.Add(new CanvasMoveTo(n[i], n[i + 1]));
                    i += 2;
                    break;
                case LineTo:
                    commands.Add(new CanvasLineTo(n[i], n[i + 1]));
                    i += 2;
                    break;
                case Quad:
                    commands.Add(new CanvasQuadraticCurveTo(n[i], n[i + 1], n[i + 2], n[i + 3]));
                    i += 4;
                    break;
                case Bezier:
                    commands.Add(new CanvasBezierCurveTo(n[i], n[i + 1], n[i + 2], n[i + 3], n[i + 4], n[i + 5]));
                    i += 6;
                    break;
                case ArcTo:
                    commands.Add(new CanvasArcTo(n[i], n[i + 1], n[i + 2], n[i + 3], n[i + 4]));
                    i += 5;
                    break;
                case Ellipse:
                    commands.Add(new CanvasEllipse(n[i], n[i + 1], n[i + 2], n[i + 3], n[i + 4], n[i + 5], n[i + 6], n[i + 7] != 0));
                    i += 8;
                    break;
                case Rect:
                    commands.Add(new CanvasRectangle(n[i], n[i + 1], n[i + 2], n[i + 3]));
                    i += 4;
                    break;
                case RoundRect:
                    commands.Add(new CanvasRoundRectangle(new Primitives.Rect(n[i], n[i + 1], n[i + 2], n[i + 3]),
                        new CornerRadii(new Size(n[i + 4], n[i + 5]), new Size(n[i + 6], n[i + 7]), new Size(n[i + 8], n[i + 9]),
                            new Size(n[i + 10], n[i + 11]))));
                    i += 12;
                    break;
                case Close:
                    commands.Add(new CanvasClosePath());
                    break;
                case AddPath:
                {
                    var transform = new Matrix2D(n[i], n[i + 1], n[i + 2], n[i + 3], n[i + 4], n[i + 5]);
                    var length = (int)n[i + 6];
                    i += 7;
                    var nested = new List<(Matrix2D, List<CanvasPathCommand>)> { (Matrix2D.Identity, []) };
                    ReadCommands(n, ref i, i + length, nested);
                    commands.Add(new CanvasAddPath(new CanvasPath(nested[0].Item2), transform));
                    break;
                }

                case PathTransform:
                    segments.Add((new Matrix2D(n[i], n[i + 1], n[i + 2], n[i + 3], n[i + 4], n[i + 5]), []));
                    i += 6;
                    break;
                default:
                    return;
            }
        }
    }

    private CanvasDrawState State(object o)
    {
        var shadow = Numbers(Get(o, "sc"));
        var font = Get(o, "f");
        var families = Item(font, 0);
        var familyCount = (int)Operations.ToNumber(Get(families, "length"));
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
            Font = new CanvasFont([.. Enumerable.Range(0, familyCount).Select(i => Operations.ToString(Item(families, i)))],
                F(Item(font, 1)), I(Item(font, 2)), (FontSlant)I(Item(font, 3))),
            TextAlign = (CanvasTextAlign)I(Get(o, "ta")),
            TextBaseline = (CanvasTextBaseline)I(Get(o, "tb")),
            Direction = I(Get(o, "dir")) == 1 ? TextDirection.Rtl : TextDirection.Ltr,
            ImageSmoothing = Operations.ToBoolean(Get(o, "sm")),
        };
    }

    // A style object of the script: { c: [r, g, b, a] }, { k: kind, g: geometry, s: [offset, r, g, b, a, ...] } or { p: handle, r: repeat, m: matrix }.
    private CanvasStyle Style(object o)
    {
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

    // ImageData (RGBA straight alpha) to a bitmap (BGRA premultiplied), for createImageBitmap.
    private static Bitmap FromImageData(byte[] rgba, int width, int height)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i + 3 < pixels.Length && i + 3 < rgba.Length; i += 4)
        {
            var a = rgba[i + 3];
            pixels[i] = (byte)((rgba[i + 2] * a + 127) / 255);
            pixels[i + 1] = (byte)((rgba[i + 1] * a + 127) / 255);
            pixels[i + 2] = (byte)((rgba[i] * a + 127) / 255);
            pixels[i + 3] = a;
        }

        return new Bitmap(width, height, width * 4, pixels);
    }

    // A part of a bitmap; pixels outside it are transparent black.
    private static Bitmap Crop(Bitmap bitmap, int x, int y, int width, int height)
    {
        var pixels = new byte[width * height * 4];
        var source = bitmap.Pixels.Span;
        for (var row = 0; row < height; row++)
        {
            var sy = y + row;
            if (sy < 0 || sy >= bitmap.Height)
            {
                continue;
            }

            var from = Math.Max(0, x);
            var to = Math.Min(bitmap.Width, x + width);
            if (to > from)
            {
                source.Slice(sy * bitmap.Stride + from * 4, (to - from) * 4).CopyTo(pixels.AsSpan((row * width + from - x) * 4));
            }
        }

        return new Bitmap(width, height, width * 4, pixels);
    }
}
