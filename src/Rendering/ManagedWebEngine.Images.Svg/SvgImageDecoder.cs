using SkiaSharp;
using Svg;
using Svg.Skia;

namespace ManagedWebEngine.Images.Svg;

/// <summary>
/// Parses SVG documents with Svg.Skia into <see cref="IVectorImage"/>s. An SVG used as an image loads nothing else:
/// no DTDs, external entities, images or elements.
/// </summary>
public sealed class SvgImageDecoder : IVectorImageDecoder
{
    static SvgImageDecoder()
    {
        SvgDocument.DisableDtdProcessing = true;
        SvgDocument.ResolveExternalXmlEntites = ExternalType.None;
        SvgDocument.ResolveExternalImages = ExternalType.None;
        SvgDocument.ResolveExternalElements = ExternalType.None;
    }

    /// <summary>The MIME type hint is not needed: the document is recognised by its root element.</summary>
    public IVectorImage? Decode(ReadOnlySpan<byte> data, string? mimeTypeHint)
    {
        if (data.IsEmpty)
        {
            return null;
        }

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
