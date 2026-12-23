using ManagedWebEngine.Primitives;
using ManagedWebEngine.Text;

namespace ManagedWebEngine.TestDoubles;

/// <summary>A font system with one synthetic face (1000 units per em, ascent 800, descent 200) for every query.</summary>
public sealed class FixedAdvanceFontSystem : IFontSystem
{
    public static readonly FontMetrics DesignMetrics = new(800, 200, 0, 500, 700, -100, 50);

    private readonly Dictionary<FontFaceId, FontFace> _faces = [];

    public FixedAdvanceFontSystem()
    {
        Face = Add(ReadOnlyMemory<byte>.Empty);
    }

    /// <summary>The face every query matches.</summary>
    public FontFace Face { get; }

    public FontFace Match(in FontQuery query) => Face;

    public FontFace? MatchForCodePoint(int codePoint, in FontQuery query, string? language) => Face;

    /// <summary>Accepts any data that starts with an OpenType/TrueType signature; anything else is a broken font file.</summary>
    public FontFace Load(ReadOnlyMemory<byte> fontData, int collectionIndex = 0)
    {
        var span = fontData.Span;
        var signature = span.Length >= 4 ? System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(span) : 0u;
        if (signature is not (0x00010000 or 0x4F54544F or 0x74727565 or 0x74746366))
        {
            throw new FontLoadException("Not an OpenType or TrueType font file.");
        }

        return Add(fontData);
    }

    public FontFace Get(FontFaceId id) => _faces[id];

    /// <summary>Web fonts with the same synthetic metrics; a query whose family list names one of them gets it.</summary>
    public IPageFontSystem CreatePageFonts() => new PageFonts(this);

    private FontFace Add(ReadOnlyMemory<byte> data, string family = "Test")
    {
        var face = new FontFace(new FontFaceId(_faces.Count + 1), family, 400, FontSlant.Upright, data, 0, 1000, DesignMetrics);
        _faces.Add(face.Id, face);
        return face;
    }

    private sealed class PageFonts(FixedAdvanceFontSystem fonts) : IPageFontSystem
    {
        private readonly List<FontFace> _web = [];

        public FontFace Match(in FontQuery query)
        {
            foreach (var family in query.Families)
            {
                if (_web.FirstOrDefault(face => string.Equals(face.FamilyName, family, StringComparison.OrdinalIgnoreCase)) is { } web)
                {
                    return web;
                }
            }

            return fonts.Face;
        }

        public FontFace? MatchForCodePoint(int codePoint, in FontQuery query, string? language) => Match(query);

        public FontFace Load(ReadOnlyMemory<byte> fontData, int collectionIndex = 0) => fonts.Load(fontData, collectionIndex);

        public FontFace Get(FontFaceId id) => fonts.Get(id);

        public IPageFontSystem CreatePageFonts() => fonts.CreatePageFonts();

        public FontFace AddWebFont(ReadOnlyMemory<byte> fontData, WebFontDescriptor descriptor)
        {
            fonts.Load(fontData);
            var face = fonts.Add(fontData, descriptor.Family);
            _web.Add(face);
            Generation++;
            return face;
        }

        public int Generation { get; private set; }

        public void Clear()
        {
            _web.Clear();
            Generation++;
        }

        public void Dispose() => Clear();
    }
}

/// <summary>
/// A shaper that maps every UTF-16 code unit to one glyph (glyph id = code unit) with an advance of
/// <c>SizePx * AdvanceEm</c> plus letter spacing (and word spacing after a space), in one run of the matched face; right-to-left
/// runs in visual order.
/// </summary>
public sealed class FixedAdvanceShaper(IFontSystem fonts, float advanceEm = 0.5f) : ITextShaper
{
    public ShapedText Shape(ReadOnlySpan<char> text, in ShapeOptions options)
    {
        var face = fonts.Match(options.Font);
        var glyphs = new ushort[text.Length];
        var advances = new float[text.Length];
        var clusters = new int[text.Length];
        var width = 0f;
        for (var i = 0; i < text.Length; i++)
        {
            glyphs[i] = text[i];
            advances[i] = options.SizePx * advanceEm + options.LetterSpacing + (text[i] == ' ' ? options.WordSpacing : 0);
            clusters[i] = i;
            width += advances[i];
        }

        if (options.Direction == TextDirection.Rtl)
        {
            // Like HarfBuzz: the glyphs of a right-to-left run come in visual order.
            Array.Reverse(glyphs);
            Array.Reverse(advances);
            Array.Reverse(clusters);
        }

        var run = new GlyphRun(face.Id, options.SizePx, 0, text.Length, glyphs, advances, new Point[text.Length], clusters, width);
        return new ShapedText([run], width);
    }
}
