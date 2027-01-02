using System.Collections.Concurrent;
using SkiaSharp;
using Svg;
using Svg.Skia;
using Svg.Skia.TypefaceProviders;

namespace ManagedWebEngine.Images.Svg;

/// <summary>
/// Parses SVG documents with Svg.Skia into <see cref="IVectorImage"/>s. An SVG used as an image loads nothing else:
/// no DTDs, external entities, images or elements.
/// </summary>
/// <remarks>
/// On the real sites of #1651 one raster of a small badge with text took 0.9 to 1 s inside the paint task
/// (docs/investigations/paint-tasks.md), for two reasons. Svg.Skia's own typeface providers answer a family list with
/// families the system lacks (-apple-system, Segoe UI, ...) with nothing, 25 to 40 ms a call, and its fallback after that
/// is slow; so the typefaces come from <see cref="FamilyListTypefaces"/>, which resolves the list itself, once per list and
/// style. And the first SVG of a process pays for Svg.Skia's start (its parser's tables, the JIT of its drawing and text
/// code); so the first decoder of a process warms Svg.Skia up on a thread pool thread while the page loads, and every
/// decode waits for that warm-up to end first: Svg.Skia is never used from two threads at once, and an image exists only
/// after a decode, so its rasters come after the warm-up too.
/// </remarks>
public sealed class SvgImageDecoder : IVectorImageDecoder
{
    // A tiny SVG with what the first real ones draw: a rounded rect, a nested viewport with a stroked path, an animated
    // polyline, and text with letter spacing and tspans in the usual system and monospace font stacks (each part costs
    // the first SVG that has it 0.1 to 0.2 s on its own).
    private const string WarmUpSvg =
        "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"40\" height=\"10\" viewBox=\"0 0 40 10\">"
        + "<rect width=\"40\" height=\"10\" rx=\"2\" fill=\"#123\"/>"
        + "<svg x=\"1\" y=\"1\" width=\"8\" height=\"8\" viewBox=\"0 0 24 24\" fill=\"none\" stroke=\"white\" stroke-linecap=\"round\">"
        + "<path d=\"M12 2 4 5v6c0 5 3.5 8.5 8 11Z\"/></svg>"
        + "<polyline points=\"30,5 32,3 34,7\" fill=\"none\" stroke=\"#0a5\"><animate attributeName=\"opacity\" values=\"0.4;1\" dur=\"1s\" repeatCount=\"indefinite\"/></polyline>"
        + "<text x=\"10\" y=\"6\" font-family=\"-apple-system,BlinkMacSystemFont,Segoe UI,Roboto,Helvetica,Arial,sans-serif\" font-size=\"6\""
        + " font-weight=\"700\" fill=\"#fff\" letter-spacing=\"-0.01em\">W<tspan fill=\"#0a5\" font-weight=\"800\">u</tspan>"
        + "<tspan font-size=\"5\" font-weight=\"500\">.</tspan></text>"
        + "<text x=\"10\" y=\"9\" font-family=\"ui-monospace,SFMono-Regular,Menlo,Consolas,monospace\" font-size=\"4\" fill=\"#fff\">1h</text></svg>";

    // Started by the first decoder of the process, once.
    private static readonly Lazy<Task> WarmUpTask = new(() => Task.Run(WarmUp));

    static SvgImageDecoder()
    {
        SvgDocument.DisableDtdProcessing = true;
        SvgDocument.ResolveExternalXmlEntites = ExternalType.None;
        SvgDocument.ResolveExternalImages = ExternalType.None;
        SvgDocument.ResolveExternalElements = ExternalType.None;
    }

    public SvgImageDecoder() => _ = WarmUpTask.Value;

    /// <summary>The MIME type hint is not needed: the document is recognised by its root element.</summary>
    public IVectorImage? Decode(ReadOnlySpan<byte> data, string? mimeTypeHint)
    {
        if (data.IsEmpty)
        {
            return null;
        }

        // The warm-up never throws (see WarmUp).
        WarmUpTask.Value.Wait();
        SvgDocument document;
        try
        {
            using var stream = new MemoryStream(data.ToArray(), writable: false);
            document = SvgDocument.Open<SvgDocument>(stream);
        }
        catch (Exception)
        {
            // Broken XML, a root that is not <svg> or anything else the parser rejects: a broken image.
            return null;
        }

        return document is null ? null : new SvgImage(document);
    }

    // Parses and draws the warm-up SVG once; what fails here fails again for a real SVG, which then is a broken image.
    private static void WarmUp()
    {
        try
        {
            using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(WarmUpSvg), writable: false);
            new SvgImage(SvgDocument.Open<SvgDocument>(stream)).Rasterize(40, 10);
        }
        catch (Exception)
        {
            // Nothing to keep: the warm-up only fills Svg.Skia's tables and the JIT's code.
        }
    }

    /// <summary>
    /// The typeface of a font-family list: its first family the system's font manager has (generic families such as
    /// sans-serif and monospace through the system's aliases), else the default typeface in the same style; never null.
    /// One lookup per list and style for the whole process; the typefaces live as long as the process, as the font
    /// manager's own do.
    /// </summary>
    private sealed class FamilyListTypefaces : ITypefaceProvider
    {
        private static readonly ConcurrentDictionary<(string Families, SKFontStyleWeight Weight, SKFontStyleWidth Width, SKFontStyleSlant Slant), SKTypeface> Typefaces = new();

        public static readonly IList<ITypefaceProvider> Providers = [new FamilyListTypefaces()];

        public SKTypeface FromFamilyName(string fontFamily, SKFontStyleWeight fontWeight, SKFontStyleWidth fontWidth, SKFontStyleSlant fontStyle) =>
            Typefaces.GetOrAdd((fontFamily ?? "", fontWeight, fontWidth, fontStyle), static key =>
            {
                using var style = new SKFontStyle(key.Weight, key.Width, key.Slant);
                foreach (var name in key.Families.Split(','))
                {
                    var family = name.Trim().Trim('"', '\'').Trim();
                    if (family.Length > 0 && SKFontManager.Default.MatchFamily(family, style) is { } typeface)
                    {
                        return typeface;
                    }
                }

                return SKTypeface.FromFamilyName(null, style) ?? SKTypeface.Default;
            });
    }

    private sealed class SvgImage : IVectorImage
    {
        private readonly SvgDocument _document;
        private readonly SvgUnit _width;
        private readonly SvgUnit _height;
        private readonly SvgViewBox _viewBox;

        public SvgImage(SvgDocument document)
        {
            _document = document;
            _width = document.Width;
            _height = document.Height;
            _viewBox = document.ViewBox;
            Natural = NaturalOf(_width, _height, _viewBox);
        }

        public NaturalDimensions Natural { get; }

        public Bitmap? Rasterize(int width, int height)
        {
            if (width <= 0 || height <= 0 || (long)width * height * 4 > Array.MaxLength)
            {
                return null;
            }

            // The document is drawn as the outer <svg> of exactly this size; without a viewBox, one over its natural size
            // (or the target size) scales the content as browsers do for SVG images.
            _document.Width = new SvgUnit(SvgUnitType.Pixel, width);
            _document.Height = new SvgUnit(SvgUnitType.Pixel, height);
            _document.ViewBox = _viewBox.Width > 0 && _viewBox.Height > 0
                ? _viewBox
                : new SvgViewBox(0, 0, Natural.Width ?? width, Natural.Height ?? height);
            try
            {
                using var svg = new SKSvg();
                svg.Settings.TypefaceProviders = FamilyListTypefaces.Providers;
                var picture = svg.FromSvgDocument(_document);
                using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
                using (var canvas = new SKCanvas(bitmap))
                {
                    canvas.Clear(SKColors.Transparent);
                    if (picture is not null)
                    {
                        canvas.DrawPicture(picture);
                    }

                    canvas.Flush();
                }

                return new Bitmap(width, height, bitmap.RowBytes, bitmap.GetPixelSpan().ToArray());
            }
            catch (Exception)
            {
                // Content the renderer cannot draw makes the image broken, not the page.
                return null;
            }
            finally
            {
                _document.Width = _width;
                _document.Height = _height;
                _document.ViewBox = _viewBox;
            }
        }

        // SVG 2 §8.2 and CSS Images 3 §4.1: width and height in absolute units give the natural size (percentages, the
        // default 100 %, give none), the viewBox the ratio; one missing dimension follows from the other and the ratio.
        private static NaturalDimensions NaturalOf(SvgUnit width, SvgUnit height, SvgViewBox viewBox)
        {
            var w = Length(width);
            var h = Length(height);
            float? ratio = w is > 0 && h is > 0 ? w / h
                : viewBox.Width > 0 && viewBox.Height > 0 ? viewBox.Width / viewBox.Height
                : null;
            if (ratio is { } r)
            {
                w ??= h * r;
                h ??= w / r;
            }

            return new NaturalDimensions(w, h, ratio);
        }

        private static float? Length(SvgUnit unit)
        {
            if (unit.IsEmpty || unit.Value < 0)
            {
                return null;
            }

            return unit.Type switch
            {
                SvgUnitType.None or SvgUnitType.User or SvgUnitType.Pixel => unit.Value,
                SvgUnitType.Inch => unit.Value * 96,
                SvgUnitType.Centimeter => unit.Value * 96 / 2.54f,
                SvgUnitType.Millimeter => unit.Value * 96 / 25.4f,
                SvgUnitType.Point => unit.Value * 96 / 72,
                SvgUnitType.Pica => unit.Value * 16,
                SvgUnitType.Em => unit.Value * 16,
                SvgUnitType.Ex => unit.Value * 8,
                _ => null,
            };
        }
    }
}
