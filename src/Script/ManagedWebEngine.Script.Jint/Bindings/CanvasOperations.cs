using System.Globalization;
using System.Text.RegularExpressions;
using ManagedWebEngine.Images;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Text;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>
/// The engine-neutral native operations of the 2D canvas bindings (contracts.md 9.102, #1495), which both script engines call
/// for <see cref="ManagedWebEngine.Script.Bindings.CanvasScript"/>: a path from its flat number array, ImageData to an image
/// bitmap, the crop of an image bitmap and the context's font attribute. They work on the canvas contract's types, which
/// Script.Bindings may not reference, so Script.IL shares this file as source.
/// </summary>
internal static partial class CanvasOperations
{
    // Path commands of the flat arrays.
    private const int MoveTo = 0, LineTo = 1, Quad = 2, Bezier = 3, ArcTo = 4, Ellipse = 5, Rect = 6, RoundRect = 7, Close = 8,
        AddPath = 9, PathTransform = 10;

    /// <summary>
    /// A path from its flat array. The current default path carries the transform of its commands (PathTransform markers:
    /// each point is transformed when it is added, HTML §4.12.5.1.14); segments whose transform differs from the drawing's
    /// are mapped into the drawing's coordinates.
    /// </summary>
    internal static CanvasPath Path(float[] numbers, Matrix2D drawTransform)
    {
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

    // ImageData (RGBA straight alpha) to a bitmap (BGRA premultiplied), for createImageBitmap.
    internal static Bitmap FromImageData(byte[] rgba, int width, int height)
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
    internal static Bitmap Crop(Bitmap bitmap, int x, int y, int width, int height)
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

}
