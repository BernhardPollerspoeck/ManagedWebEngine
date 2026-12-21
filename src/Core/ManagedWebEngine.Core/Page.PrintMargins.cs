using System.Globalization;
using System.Text;
using ManagedWebEngine.Css;
using ManagedWebEngine.Host;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Text;

namespace ManagedWebEngine.Core;

/// <summary>
/// The page margins of a printed page (#1455): the @page margin boxes (CSS Paged Media 3, §4.2 and §5.3) and the host's
/// headers and footers (date and title at the top, URL and "page/pages" at the bottom, as in Chrome), one line each, drawn
/// into the page's display list, so the PDF and the printer's raster bands show the same.
/// </summary>
internal sealed partial class Page
{
    // Chrome's headers and footers: 8pt sans-serif, black.
    private const float HeaderFontSize = 8 * 96 / 72f;

    // A header or footer needs a margin of at least twice its font size; below, it is left out (as in Chrome).
    private const float HeaderMinMargin = 2 * HeaderFontSize;

    // The gap between two texts of a header or footer.
    private const float HeaderGap = 12;

    private static readonly Color HeaderColor = new(0, 0, 0, 255);

    private List<DisplayItem> PageMarginItems(PrintedPageBox box, int pageNumber, int pageCount, PrintToPdf request, Dom.Document document)
    {
        var items = new List<DisplayItem>();
        foreach (var marginBox in box.MarginBoxes)
        {
            var style = marginBox.Style;
            var text = MarginBoxText(style.Content ?? [], pageNumber, pageCount);
            var (defaultAlign, defaultVertical) = DefaultAlignment(marginBox.Name);
            var align = style.TextAlign switch
            {
                TextAlign.Left or TextAlign.Justify => 0f,
                TextAlign.Center => 0.5f,
                TextAlign.Right or TextAlign.End => 1f,
                _ => defaultAlign,
            };
            var vertical = style.VerticalAlign.Kind switch
            {
                VerticalAlignKind.Top or VerticalAlignKind.TextTop => 0f,
                VerticalAlignKind.Middle => 0.5f,
                VerticalAlignKind.Bottom or VerticalAlignKind.TextBottom => 1f,
                _ => defaultVertical,
            };
            var font = new FontQuery(style.FontFamily, style.FontWeight, style.FontStyle switch
            {
                FontStyle.Italic => FontSlant.Italic,
                FontStyle.Oblique => FontSlant.Oblique,
                _ => FontSlant.Upright,
            }, (int)style.FontStretch);
            var area = MarginBoxArea(marginBox.Name, box);
            // A margin box's overflow is visible (§5.3): its text is not cut.
            AddLine(items, text, area, float.PositiveInfinity, font, style.FontSize, style.Color, align, vertical);
        }

        if (!request.HeadersAndFooters)
        {
            return items;
        }

        // The page's own margin boxes go first: an edge with one of them gets no header or footer.
        var font8 = new FontQuery(["sans-serif"], 400, FontSlant.Upright);
        var width = box.Size.Width - box.Left - box.Right;
        if (box.Top >= HeaderMinMargin && !box.MarginBoxes.Any(b => b.Name is >= PageMarginBoxName.TopLeftCorner and <= PageMarginBoxName.TopRightCorner))
        {
            var area = new Rect(box.Left, 0, width, box.Top);
            var date = request.HeaderDate ?? string.Empty;
            var dateWidth = AddLine(items, date, area, width / 2, font8, HeaderFontSize, HeaderColor, 0, 0.5f);
            var titleRoom = dateWidth > 0 ? width - 2 * (dateWidth + HeaderGap) : width;
            AddLine(items, document.Title, area, titleRoom, font8, HeaderFontSize, HeaderColor, 0.5f, 0.5f);
        }

        if (box.Bottom >= HeaderMinMargin && !box.MarginBoxes.Any(b => b.Name is >= PageMarginBoxName.BottomRightCorner and <= PageMarginBoxName.BottomLeftCorner))
        {
            var area = new Rect(box.Left, box.Size.Height - box.Bottom, width, box.Bottom);
            var number = string.Create(CultureInfo.InvariantCulture, $"{pageNumber}/{pageCount}");
            var numberWidth = AddLine(items, number, area, width, font8, HeaderFontSize, HeaderColor, 1, 0.5f);
            AddLine(items, document.Url.Href, area, width - numberWidth - HeaderGap, font8, HeaderFontSize, HeaderColor, 0, 0.5f);
        }

        return items;
    }

    /// <summary>
    /// One line of text in <paramref name="area"/>, at most <paramref name="maxWidth"/> wide (cut with an ellipsis), placed by
    /// <paramref name="align"/> and <paramref name="vertical"/> (0 start, 0.5 centre, 1 end); returns its width.
    /// </summary>
    private float AddLine(List<DisplayItem> items, string text, Rect area, float maxWidth, FontQuery font, float size, Color color, float align, float vertical)
    {
        if (text.Length == 0 || maxWidth <= 0 || area.Height <= 0)
        {
            return 0;
        }

        var options = new ShapeOptions(font, size, TextDirection.Ltr);
        var shaped = _shaper.Shape(text, options);
        if (shaped.Width > maxWidth)
        {
            // The longest start of the text that fits with the ellipsis.
            var (low, high) = (0, text.Length - 1);
            ShapedText? fitting = null;
            while (low <= high)
            {
                var middle = (low + high) / 2;
                var candidate = _shaper.Shape(string.Concat(text.AsSpan(0, middle).TrimEnd(), "…"), options);
                if (candidate.Width <= maxWidth)
                {
                    fitting = candidate;
                    low = middle + 1;
                }
                else
                {
                    high = middle - 1;
                }
            }

            if (fitting is null)
            {
                return 0;
            }

            shaped = fitting;
        }

        if (shaped.Runs.Count == 0)
        {
            return 0;
        }

        var metrics = _fonts.Get(shaped.Runs[0].Font).GetMetrics(size);
        var x = area.X + (area.Width - shaped.Width) * align;

        var baseline = area.Y + (area.Height - (metrics.Ascent + metrics.Descent)) * vertical + metrics.Ascent;
        foreach (var run in shaped.Runs)
        {
            var positions = new Point[run.GlyphIds.Length];
            var pen = 0f;
            for (var i = 0; i < positions.Length; i++)
            {
                var offset = i < run.Offsets.Length ? run.Offsets[i] : default;
                positions[i] = new Point(pen + offset.X, offset.Y);
                pen += i < run.Advances.Length ? run.Advances[i] : 0;
            }

            items.Add(new DrawGlyphs(run.Font, run.SizePx, new Point(x, baseline), run.GlyphIds, positions, color) { Synthesis = run.Synthesis });
            x += run.Width;
        }

        return shaped.Width;
    }

    // The content of a margin box as text: strings, and counter(page) and counter(pages); any other counter is 0 in the page
    // context. Quotes draw nothing.
    internal static string MarginBoxText(IReadOnlyList<ContentItem> content, int pageNumber, int pageCount)
    {
        var text = new StringBuilder();
        foreach (var item in content)
        {
            switch (item)
            {
                case ContentString s:
                    text.Append(s.Text);
                    break;
                case CounterContent counter:
                    var value = counter.Name switch
                    {
                        "page" => pageNumber,
                        "pages" => pageCount,
                        _ => 0,
                    };
                    text.Append(FormatCounter(value, counter.Style));
                    break;
            }
        }

        return text.ToString();
    }

    private static string FormatCounter(int value, ListStyleType style) => style switch
    {
        ListStyleType.None => string.Empty,
        ListStyleType.LowerRoman when value is > 0 and < 4000 => Roman(value).ToLowerInvariant(),
        ListStyleType.UpperRoman when value is > 0 and < 4000 => Roman(value),
        ListStyleType.LowerAlpha when value > 0 => Alpha(value, 'a'),
        ListStyleType.UpperAlpha when value > 0 => Alpha(value, 'A'),
        _ => value.ToString(CultureInfo.InvariantCulture),
    };

    private static string Roman(int value)
    {
        ReadOnlySpan<int> values = [1000, 900, 500, 400, 100, 90, 50, 40, 10, 9, 5, 4, 1];
        string[] symbols = ["M", "CM", "D", "CD", "C", "XC", "L", "XL", "X", "IX", "V", "IV", "I"];
        var text = new StringBuilder();
        for (var i = 0; i < values.Length; i++)
        {
            for (; value >= values[i]; value -= values[i])
            {
                text.Append(symbols[i]);
            }
        }

        return text.ToString();
    }

    private static string Alpha(int value, char first)
    {
        var text = new StringBuilder();
        for (; value > 0; value = (value - 1) / 26)
        {
            text.Insert(0, (char)(first + (value - 1) % 26));
        }

        return text.ToString();
    }

    // The default text-align and vertical-align of each box (Paged Media 3, §5.3, table 1), as 0 start, 0.5 centre, 1 end.
    private static (float Align, float Vertical) DefaultAlignment(PageMarginBoxName name) => name switch
    {
        PageMarginBoxName.TopLeftCorner or PageMarginBoxName.BottomLeftCorner => (1, 0.5f),
        PageMarginBoxName.TopRightCorner or PageMarginBoxName.BottomRightCorner => (0, 0.5f),
        PageMarginBoxName.TopLeft or PageMarginBoxName.BottomLeft => (0, 0.5f),
        PageMarginBoxName.TopCenter or PageMarginBoxName.BottomCenter => (0.5f, 0.5f),
        PageMarginBoxName.TopRight or PageMarginBoxName.BottomRight => (1, 0.5f),
        PageMarginBoxName.LeftTop or PageMarginBoxName.RightTop => (0.5f, 0),
        PageMarginBoxName.LeftMiddle or PageMarginBoxName.RightMiddle => (0.5f, 0.5f),
        _ => (0.5f, 1),
    };

    /// <summary>
    /// The area of a margin box on the page (Paged Media 3, §5.3, simplified): the corners are the corners of the margins; the
    /// boxes of an edge share its length between the page's margins, a third each when its middle box is there, else a half
    /// each, or all of it for a single box.
    /// </summary>
    private static Rect MarginBoxArea(PageMarginBoxName name, PrintedPageBox box)
    {
        var (width, height) = (box.Size.Width, box.Size.Height);
        var (top, right, bottom, left) = (box.Top, box.Right, box.Bottom, box.Left);
        var across = width - left - right;
        var down = height - top - bottom;
        var names = box.MarginBoxes.Select(b => b.Name).ToHashSet();
        return name switch
        {
            PageMarginBoxName.TopLeftCorner => new Rect(0, 0, left, top),
            PageMarginBoxName.TopRightCorner => new Rect(width - right, 0, right, top),
            PageMarginBoxName.BottomRightCorner => new Rect(width - right, height - bottom, right, bottom),
            PageMarginBoxName.BottomLeftCorner => new Rect(0, height - bottom, left, bottom),
            PageMarginBoxName.TopLeft or PageMarginBoxName.TopCenter or PageMarginBoxName.TopRight =>
                Horizontal(Slot(name, PageMarginBoxName.TopLeft, PageMarginBoxName.TopCenter, PageMarginBoxName.TopRight), 0, top),
            PageMarginBoxName.BottomLeft or PageMarginBoxName.BottomCenter or PageMarginBoxName.BottomRight =>
                Horizontal(Slot(name, PageMarginBoxName.BottomLeft, PageMarginBoxName.BottomCenter, PageMarginBoxName.BottomRight), height - bottom, bottom),
            PageMarginBoxName.LeftTop or PageMarginBoxName.LeftMiddle or PageMarginBoxName.LeftBottom =>
                Vertical(Slot(name, PageMarginBoxName.LeftTop, PageMarginBoxName.LeftMiddle, PageMarginBoxName.LeftBottom), 0, left),
            _ => Vertical(Slot(name, PageMarginBoxName.RightTop, PageMarginBoxName.RightMiddle, PageMarginBoxName.RightBottom), width - right, right),
        };

        // The start and length of a box along its edge, as fractions of the edge.
        (float Start, float Length) Slot(PageMarginBoxName box, PageMarginBoxName first, PageMarginBoxName middle, PageMarginBoxName last)
        {
            if (names.Contains(middle))
            {
                return box == first ? (0, 1 / 3f) : box == middle ? (1 / 3f, 1 / 3f) : (2 / 3f, 1 / 3f);
            }

            if (!names.Contains(box == first ? last : first))
            {
                return (0, 1);
            }

            return box == first ? (0, 0.5f) : (0.5f, 0.5f);
        }

        Rect Horizontal((float Start, float Length) slot, float y, float h) => new(left + slot.Start * across, y, slot.Length * across, h);

        Rect Vertical((float Start, float Length) slot, float x, float w) => new(x, top + slot.Start * down, w, slot.Length * down);
    }
}
