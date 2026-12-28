using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Interop;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Images;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Script.Bindings;
using ManagedWebEngine.Text;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>
/// The 2D canvas API of a realm with a document (#1200): HTMLCanvasElement's getContext('2d'), toDataURL and toBlob,
/// CanvasRenderingContext2D, Path2D, ImageData, CanvasGradient, CanvasPattern, TextMetrics, ImageBitmap and
/// createImageBitmap. The interfaces and the context's state are written in JavaScript (<see cref="CanvasScript"/>, shared with the own engine Script.IL, #1577); this class
/// gives them the native operations: drawing on the canvas's bitmap (<see cref="IScriptHost.GetCanvas2D"/>), image sources,
/// colour and font parsing. Paths cross as flat number arrays, the state as a plain object per call.
/// </summary>
internal sealed partial class CanvasBindings
{
    /// <summary>The script URL of the canvas interfaces' JavaScript; never a page position.</summary>
    public const string SourceUrl = CanvasScript.SourceUrl;

    // Path commands of the flat arrays.
    private const int MoveTo = 0, LineTo = 1, Quad = 2, Bezier = 3, ArcTo = 4, Ellipse = 5, Rect = 6, RoundRect = 7, Close = 8,
        AddPath = 9, PathTransform = 10;

    private readonly Engine _engine;
    private readonly IScriptHost _host;

    // Image bitmaps (of img and canvas elements, ImageBitmap) behind opaque handle objects of the script.
    private readonly ConditionalWeakTable<ObjectInstance, Bitmap> _bitmaps = new();

    /// <summary>
    /// The WebCodecs bindings' function that gives a VideoFrame's pixels (#1512): RGBA with width and height, null for a closed
    /// frame, undefined for anything that is no VideoFrame. Set by <see cref="WebCodecsBindings"/>; undefined without it.
    /// </summary>
    public JsValue VideoFrameRgba { get; set; } = JsValue.Undefined;

    public CanvasBindings(Engine engine, IScriptHost host)
    {
        _engine = engine;
        _host = host;

        var native = new JsObject(engine);
        native.Set("has", Function("has", (_, args) => _host.GetCanvas2D(Canvas(args[0])) is not null));
        native.Set("save", Function("save", (_, args) => Surface(args[0], s => s.Save())));
        native.Set("restore", Function("restore", (_, args) => Surface(args[0], s => s.Restore())));
        native.Set("reset", Function("reset", (_, args) => Draw(args[0], s => s.Reset())));
        native.Set("fill", Function("fill", (_, args) =>
        {
            var state = State(args[3]);
            return Draw(args[0], s => s.Fill(Path(args[1], state.Transform), Rule(args[2]), state));
        }));
        native.Set("stroke", Function("stroke", (_, args) =>
        {
            var state = State(args[2]);
            return Draw(args[0], s => s.Stroke(Path(args[1], state.Transform), state));
        }));
        native.Set("clip", Function("clip", (_, args) =>
        {
            var transform = Matrix(args[3]);
            return Surface(args[0], s => s.Clip(Path(args[1], transform), Rule(args[2]), transform));
        }));
        native.Set("clearRect", Function("clearRect", (_, args) =>
            Draw(args[0], s => s.ClearRect(new Primitives.Rect(F(args[1]), F(args[2]), F(args[3]), F(args[4])), Matrix(args[5])))));
        native.Set("text", Function("text", (_, args) =>
        {
            var state = State(args[6]);
            float? maxWidth = args[4].IsUndefined() ? null : F(args[4]);
            return Draw(args[0], s => s.DrawText(TypeConverter.ToString(args[1]), F(args[2]), F(args[3]), maxWidth,
                TypeConverter.ToBoolean(args[5]), state));
        }));
        native.Set("measure", Function("measure", Measure));
        native.Set("drawImage", Function("drawImage", (_, args) =>
        {
            if (!_bitmaps.TryGetValue((ObjectInstance)args[1], out var bitmap))
            {
                return JsValue.Undefined;
            }

            var state = State(args[10]);
            return Draw(args[0], s => s.DrawImage(bitmap,
                new Primitives.Rect(F(args[2]), F(args[3]), F(args[4]), F(args[5])),
                new Primitives.Rect(F(args[6]), F(args[7]), F(args[8]), F(args[9])), state));
        }));
        native.Set("getImageData", Function("getImageData", (_, args) =>
        {
            var surface = _host.GetCanvas2D(Canvas(args[0]));
            int x = I(args[1]), y = I(args[2]), width = I(args[3]), height = I(args[4]);
            var bytes = surface?.GetImageData(x, y, width, height) ?? new byte[width * height * 4];
            return _engine.Intrinsics.Uint8ClampedArray.Construct(bytes);
        }));
        native.Set("putImageData", Function("putImageData", (_, args) =>
        {
            var data = args[1].AsUint8ClampedArray();
            return Draw(args[0], s => s.PutImageData(data, I(args[2]), I(args[3]), I(args[4]), I(args[5]),
                new PixelRect(I(args[6]), I(args[7]), I(args[8]), I(args[9]))));
        }));
        native.Set("png", Function("png", (_, args) =>
        {
            var png = _host.GetCanvas2D(Canvas(args[0]))?.EncodePng() ?? [];
            return TypeConverter.ToBoolean(args[1])
                ? _engine.Intrinsics.ArrayBuffer.Construct(png)
                : png.Length == 0 ? "data:," : "data:image/png;base64," + Convert.ToBase64String(png);
        }));
        native.Set("isPointInPath", Function("isPointInPath", (_, args) =>
        {
            var surface = _host.GetCanvas2D(Canvas(args[0]));
            var transform = Matrix(args[5]);
            return surface is not null && surface.IsPointInPath(Path(args[1], transform), F(args[2]), F(args[3]), Rule(args[4]), transform);
        }));
        native.Set("isPointInStroke", Function("isPointInStroke", (_, args) =>
        {
            var surface = _host.GetCanvas2D(Canvas(args[0]));
            var state = State(args[4]);
            return surface is not null && surface.IsPointInStroke(Path(args[1], state.Transform), F(args[2]), F(args[3]), state);
        }));
        native.Set("bitmapOf", Function("bitmapOf", (_, args) =>
            args[0] is NodeWrapper { Node: Element element } && _host.GetCanvasImageSource(element) is { } bitmap ? Handle(bitmap) : JsValue.Null));
        native.Set("videoFrameRgba", Function("videoFrameRgba", (_, args) =>
            VideoFrameRgba.IsUndefined() ? JsValue.Undefined : _engine.Call(VideoFrameRgba, args[0])));
        native.Set("bitmapFromData", Function("bitmapFromData", (_, args) => Handle(FromImageData(args[0].AsUint8ClampedArray(), I(args[1]), I(args[2])))));
        native.Set("bitmapSize", Function("bitmapSize", (_, args) =>
            _bitmaps.TryGetValue((ObjectInstance)args[0], out var bitmap)
                ? new JsArray(_engine, [bitmap.Width, bitmap.Height])
                : new JsArray(_engine, [0, 0])));
        native.Set("bitmapCrop", Function("bitmapCrop", (_, args) =>
            _bitmaps.TryGetValue((ObjectInstance)args[0], out var bitmap)
                ? Handle(Crop(bitmap, I(args[1]), I(args[2]), I(args[3]), I(args[4])))
                : JsValue.Null));
        native.Set("parseColor", Function("parseColor", (_, args) =>
            _host.ParseCanvasColor(TypeConverter.ToString(args[0])) is { } color
                ? new JsArray(_engine, [(int)color.R, (int)color.G, (int)color.B, (int)color.A])
                : JsValue.Null));
        native.Set("parseFont", Function("parseFont", (_, args) =>
            ParseFont(TypeConverter.ToString(args[0])) is { } font
                ? new JsArray(_engine, [new JsArray(_engine, [.. font.Font.Families.Select(f => (JsValue)f)]), font.Font.SizePx,
                    font.Font.Weight, (int)font.Font.Slant, font.Serialized])
                : JsValue.Null));
        var install = engine.Evaluate(Prepared);
        engine.Call(install, native);
    }

    private ClrFunction Function(string name, Func<JsValue, JsValue[], JsValue> body) => new(_engine, name, body);

    private static Element Canvas(JsValue value) =>
        value is NodeWrapper { Node: Element element } ? element : throw new InvalidOperationException("Not a canvas element.");

    private JsValue Surface(JsValue canvas, Action<ICanvas2DSurface> action)
    {
        if (_host.GetCanvas2D(Canvas(canvas)) is { } surface)
        {
            action(surface);
        }

        return JsValue.Undefined;
    }

    // A drawing call: the canvas's bitmap changed, so the host shows it with the next frame.
    private JsValue Draw(JsValue canvas, Action<ICanvas2DSurface> action)
    {
        var element = Canvas(canvas);
        if (_host.GetCanvas2D(element) is { } surface)
        {
            action(surface);
            _host.CanvasDrawn(element);
        }

        return JsValue.Undefined;
    }

    private JsValue Measure(JsValue thisValue, JsValue[] args)
    {
        var state = State(args[2]);
        var surface = _host.GetCanvas2D(Canvas(args[0]));
        if (surface is null)
        {
            return JsValue.Null;
        }

        var m = surface.MeasureText(TypeConverter.ToString(args[1]), state);
        return new JsArray(_engine,
        [
            m.Width, m.ActualBoundingBoxLeft, m.ActualBoundingBoxRight, m.FontBoundingBoxAscent, m.FontBoundingBoxDescent,
            m.ActualBoundingBoxAscent, m.ActualBoundingBoxDescent, m.EmHeightAscent, m.EmHeightDescent, m.HangingBaseline,
            m.AlphabeticBaseline, m.IdeographicBaseline,
        ]);
    }

    private ObjectInstance Handle(Bitmap bitmap)
    {
        var handle = new JsObject(_engine);
        _bitmaps.Add(handle, bitmap);
        return handle;
    }

    private static float F(JsValue value) => (float)TypeConverter.ToNumber(value);

    private static int I(JsValue value) => (int)Math.Clamp(Math.Floor(TypeConverter.ToNumber(value)), int.MinValue, int.MaxValue);

    private static CanvasFillRule Rule(JsValue value) => TypeConverter.ToString(value) == "evenodd" ? CanvasFillRule.EvenOdd : CanvasFillRule.NonZero;

    private static float[] Numbers(JsValue value)
    {
        if (value is not ObjectInstance array)
        {
            return [];
        }

        var length = (int)TypeConverter.ToNumber(array.Get("length"));
        var result = new float[length];
        for (var i = 0; i < length; i++)
        {
            result[i] = (float)TypeConverter.ToNumber(array.Get(i));
        }

        return result;
    }

    private static Matrix2D Matrix(JsValue value)
    {
        var m = Numbers(value);
        return m.Length == 6 ? new Matrix2D(m[0], m[1], m[2], m[3], m[4], m[5]) : Matrix2D.Identity;
    }

    /// <summary>
    /// A path from its flat array. The current default path carries the transform of its commands (PathTransform markers:
    /// each point is transformed when it is added, HTML §4.12.5.1.14); segments whose transform differs from the drawing's
    /// are mapped into the drawing's coordinates.
    /// </summary>
    private static CanvasPath Path(JsValue value, Matrix2D drawTransform)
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

    private CanvasDrawState State(JsValue value)
    {
        var o = (ObjectInstance)value;
        var shadow = Numbers(o.Get("sc"));
        var font = (ObjectInstance)o.Get("f");
        return new CanvasDrawState
        {
            Transform = Matrix(o.Get("m")),
            Style = Style(o.Get("st")),
            GlobalAlpha = F(o.Get("a")),
            Composite = (CanvasCompositeOperation)I(o.Get("op")),
            LineWidth = F(o.Get("lw")),
            LineCap = (CanvasLineCap)I(o.Get("cap")),
            LineJoin = (CanvasLineJoin)I(o.Get("join")),
            MiterLimit = F(o.Get("ml")),
            LineDash = Numbers(o.Get("dash")),
            LineDashOffset = F(o.Get("doff")),
            ShadowColor = shadow.Length == 4 ? new Color((byte)shadow[0], (byte)shadow[1], (byte)shadow[2], (byte)shadow[3]) : default,
            ShadowBlur = F(o.Get("sb")),
            ShadowOffsetX = F(o.Get("sx")),
            ShadowOffsetY = F(o.Get("sy")),
            Font = new CanvasFont([.. Strings(font.Get(0))], F(font.Get(1)), I(font.Get(2)), (FontSlant)I(font.Get(3))),
            TextAlign = (CanvasTextAlign)I(o.Get("ta")),
            TextBaseline = (CanvasTextBaseline)I(o.Get("tb")),
            Direction = I(o.Get("dir")) == 1 ? TextDirection.Rtl : TextDirection.Ltr,
            ImageSmoothing = TypeConverter.ToBoolean(o.Get("sm")),
        };
    }

    private static IEnumerable<string> Strings(JsValue value)
    {
        var array = (ObjectInstance)value;
        var length = (int)TypeConverter.ToNumber(array.Get("length"));
        for (var i = 0; i < length; i++)
        {
            yield return TypeConverter.ToString(array.Get(i));
        }
    }

    // A style object of the script: { c: [r, g, b, a] }, { k: kind, g: geometry, s: [offset, r, g, b, a, ...] } or { p: handle, r: repeat, m: matrix }.
    private CanvasStyle Style(JsValue value)
    {
        var o = (ObjectInstance)value;
        var color = o.Get("c");
        if (!color.IsUndefined())
        {
            var c = Numbers(color);
            return new CanvasColor(new Color((byte)c[0], (byte)c[1], (byte)c[2], (byte)c[3]));
        }

        var pattern = o.Get("p");
        if (!pattern.IsUndefined())
        {
            if (!_bitmaps.TryGetValue((ObjectInstance)pattern, out var bitmap))
            {
                return new CanvasColor(default);
            }

            var repeat = TypeConverter.ToString(o.Get("r")) switch
            {
                "repeat-x" => TileRepeat.X,
                "repeat-y" => TileRepeat.Y,
                "no-repeat" => TileRepeat.None,
                _ => TileRepeat.Both,
            };
            return new CanvasPattern(bitmap, repeat, Matrix(o.Get("m")));
        }

        var g = Numbers(o.Get("g"));
        var s = Numbers(o.Get("s"));
        var stops = new GradientColorStop[s.Length / 5];
        for (var i = 0; i < stops.Length; i++)
        {
            var at = i * 5;
            stops[i] = new GradientColorStop(s[at], new Color((byte)s[at + 1], (byte)s[at + 2], (byte)s[at + 3], (byte)s[at + 4]));
        }

        return TypeConverter.ToString(o.Get("k")) switch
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

    /// <summary>
    /// The CSS font shorthand of the context's font attribute (HTML, §4.12.5.1.12): optional style, variant, weight and
    /// stretch keywords, a size (relative sizes against the default 10px), an optional line height (ignored) and a family
    /// list. Null if it does not parse (the attribute then keeps its value). Serialized with the size in px.
    /// </summary>
    internal static (CanvasFont Font, string Serialized)? ParseFont(string text)
    {
        var match = FontPattern().Match(text.Trim());
        if (!match.Success)
        {
            return null;
        }

        var weight = 400;
        var slant = FontSlant.Upright;
        foreach (var keyword in match.Groups["pre"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            switch (keyword.ToLowerInvariant())
            {
                case "italic":
                    slant = FontSlant.Italic;
                    break;
                case "oblique":
                    slant = FontSlant.Oblique;
                    break;
                case "bold" or "bolder":
                    weight = 700;
                    break;
                case "lighter":
                    weight = 100;
                    break;
                case var number when int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var value):
                    if (value is < 1 or > 1000)
                    {
                        return null;
                    }

                    weight = value;
                    break;
            }
        }

        var size = SizePx(match.Groups["size"].Value.ToLowerInvariant());
        if (size is null)
        {
            return null;
        }

        var families = new List<string>();
        foreach (var part in match.Groups["family"].Value.Split(','))
        {
            var family = part.Trim();
            if (family.Length >= 2 && (family[0] is '"' or '\'') && family[^1] == family[0])
            {
                family = family[1..^1];
            }
            else if (family.Length == 0 || family.Any(c => c is '"' or '\'' or ';' or '{' or '}' or '/'))
            {
                return null;
            }

            families.Add(family);
        }

        var serialized = string.Join(' ', new[]
        {
            slant == FontSlant.Italic ? "italic" : slant == FontSlant.Oblique ? "oblique" : null,
            weight == 400 ? null : weight == 700 ? "bold" : weight.ToString(CultureInfo.InvariantCulture),
            size.Value.ToString(CultureInfo.InvariantCulture) + "px",
            string.Join(", ", match.Groups["family"].Value.Split(',').Select(part => part.Trim())),
        }.Where(part => part is not null));
        return (new CanvasFont(families, size.Value, weight, slant), serialized);
    }

    private static float? SizePx(string size)
    {
        var keyword = size switch
        {
            "xx-small" => 9f, "x-small" => 10f, "small" => 13f, "medium" => 16f, "large" => 18f, "x-large" => 24f,
            "xx-large" => 32f, "xxx-large" => 48f, "smaller" => 10f / 1.2f, "larger" => 12f,
            _ => (float?)null,
        };
        if (keyword is not null)
        {
            return keyword;
        }

        var unit = UnitPattern().Match(size);
        if (!unit.Success || !float.TryParse(unit.Groups["n"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || value < 0)
        {
            return null;
        }

        return unit.Groups["u"].Value switch
        {
            "px" => value,
            "pt" => value * 4 / 3,
            "pc" => value * 16,
            "in" => value * 96,
            "cm" => value * 96 / 2.54f,
            "mm" => value * 96 / 25.4f,
            "q" => value * 96 / 101.6f,
            "em" or "rem" => value * 10,
            "%" => value / 10,
            "" when value == 0 => 0,
            _ => null,
        };
    }

    [GeneratedRegex(@"^(?<pre>(?:(?:normal|italic|oblique|small-caps|bold|bolder|lighter|\d{1,4}|ultra-condensed|extra-condensed|condensed|semi-condensed|semi-expanded|expanded|extra-expanded|ultra-expanded)\s+)*)(?<size>(?:[+]?\d*\.?\d+(?:px|pt|pc|in|cm|mm|q|em|rem|%)?)|xx-small|x-small|small|medium|large|x-large|xx-large|xxx-large|smaller|larger)(?:\s*/\s*\S+)?\s+(?<family>\S.*)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FontPattern();

    [GeneratedRegex(@"^\+?(?<n>\d*\.?\d+)(?<u>[a-z%]*)$", RegexOptions.CultureInvariant)]
    private static partial Regex UnitPattern();

    // Parsed once per process: every realm with a document evaluates the same script.
    private static readonly Prepared<Acornima.Ast.Script> Prepared = Engine.PrepareScript(CanvasScript.Source, SourceUrl);
}
