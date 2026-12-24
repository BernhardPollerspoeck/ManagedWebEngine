using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Text;

/// <summary>Font discovery and loading. Thread-safe: fonts are shared across pages.</summary>
public interface IFontSystem
{
    /// <summary>Best face for the family list; walks the list, then the generic family, then the system default. Never null.</summary>
    FontFace Match(in FontQuery query);

    /// <summary>A face that has a glyph for the code point, for fallback. Null if no installed face has one.</summary>
    FontFace? MatchForCodePoint(int codePoint, in FontQuery query, string? language);

    /// <summary>Faces from bytes (test fonts; web fonts go through <see cref="CreatePageFonts"/>). A broken font file throws <see cref="FontLoadException"/>.</summary>
    FontFace Load(ReadOnlyMemory<byte> fontData, int collectionIndex = 0);

    FontFace Get(FontFaceId id);

    /// <summary>A new, empty set of web fonts for one page, on top of this font system.</summary>
    IPageFontSystem CreatePageFonts();
}

/// <summary>
/// The fonts of one page: its web fonts (@font-face) on top of the shared font system. In family matching the page's web
/// fonts come first; faces it does not have come from the shared font system. Face ids are unique across both, so
/// <see cref="IFontSystem.Get"/> answers for either. Used by one engine thread.
/// </summary>
public interface IPageFontSystem : IFontSystem, IDisposable
{
    /// <summary>
    /// Adds a web font face (TrueType, OpenType, WOFF 1.0 or WOFF2 bytes) under the descriptor's family, weight, slant and
    /// unicode-range. A broken or unsupported font file throws <see cref="FontLoadException"/>.
    /// </summary>
    FontFace AddWebFont(ReadOnlyMemory<byte> fontData, WebFontDescriptor descriptor);

    /// <summary>Forgets every web font of the page (a new document).</summary>
    void Clear();

    /// <summary>
    /// Changes with every web font added or cleared: the faces family matching finds may differ since (#1479). The layout
    /// lays text out again when it changed, instead of reusing its last results.
    /// </summary>
    int Generation { get; }
}

/// <summary>
/// The @font-face descriptors of a web font. Weight and stretch are ranges (a single value has Min == Max); an empty
/// <see cref="UnicodeRanges"/> covers every code point.
/// </summary>
public sealed record WebFontDescriptor(string Family)
{
    public int MinWeight { get; init; } = 400;

    public int MaxWeight { get; init; } = 400;

    public FontSlant Slant { get; init; }

    public int MinStretch { get; init; } = 100;

    public int MaxStretch { get; init; } = 100;

    public IReadOnlyList<CodePointRange> UnicodeRanges { get; init; } = [];
}

/// <summary>A range of code points, both ends included (unicode-range).</summary>
public readonly record struct CodePointRange(int First, int Last);

public readonly record struct FontQuery(IReadOnlyList<string> Families, int Weight, FontSlant Slant, int Stretch = 100);

public enum FontSlant : byte { Upright, Italic, Oblique }

public readonly record struct FontFaceId(int Value);

/// <summary>One font face, identified by its id; the font file bytes are shared, never copied per use.</summary>
public sealed class FontFace
{
    private readonly FontMetrics _designMetrics;

    /// <param name="designMetrics">The metrics in font design units (per <paramref name="unitsPerEm"/>), read from the font file.</param>
    public FontFace(FontFaceId id, string familyName, int weight, FontSlant slant, ReadOnlyMemory<byte> data,
        int collectionIndex, int unitsPerEm, FontMetrics designMetrics)
    {
        ArgumentNullException.ThrowIfNull(familyName);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(unitsPerEm);
        Id = id;
        FamilyName = familyName;
        Weight = weight;
        Slant = slant;
        Data = data;
        CollectionIndex = collectionIndex;
        UnitsPerEm = unitsPerEm;
        _designMetrics = designMetrics;
    }

    public FontFaceId Id { get; }

    public string FamilyName { get; }

    public int Weight { get; }

    public FontSlant Slant { get; }

    /// <summary>The font file bytes.</summary>
    public ReadOnlyMemory<byte> Data { get; }

    public int CollectionIndex { get; }

    public int UnitsPerEm { get; }

    /// <summary>The code points the face is used for (a web font's unicode-range); empty for every code point.</summary>
    public IReadOnlyList<CodePointRange> UnicodeRanges { get; init; } = [];

    /// <summary>True if the face is used for the code point: its <see cref="UnicodeRanges"/> are empty or contain it.</summary>
    public bool Covers(int codePoint)
    {
        if (UnicodeRanges.Count == 0)
        {
            return true;
        }

        foreach (var range in UnicodeRanges)
        {
            if (codePoint >= range.First && codePoint <= range.Last)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The width of the face as a percentage of normal (font-stretch: condensed = 75, expanded = 125).</summary>
    public int Stretch { get; init; } = 100;

    /// <summary>
    /// What a renderer has to fake when this face stands for the query (CSS Fonts 4, font-synthesis: auto): bold when the
    /// query asks for 600 or more and the face is lighter than 600, oblique when the query asks for italic or oblique and
    /// the face is upright.
    /// </summary>
    public FontSynthesis SynthesisFor(in FontQuery query) =>
        (query.Weight >= 600 && Weight < 600 ? FontSynthesis.Bold : FontSynthesis.None)
        | (query.Slant != FontSlant.Upright && Slant == FontSlant.Upright ? FontSynthesis.Oblique : FontSynthesis.None);

    /// <summary>Ascent, descent, line gap, x-height, cap height, underline position/thickness.</summary>
    public FontMetrics GetMetrics(float sizePx)
    {
        var scale = sizePx / UnitsPerEm;
        var m = _designMetrics;
        return new FontMetrics(m.Ascent * scale, m.Descent * scale, m.LineGap * scale, m.XHeight * scale, m.CapHeight * scale,
            m.UnderlineOffset * scale, m.UnderlineThickness * scale);
    }
}

/// <summary>Styles a renderer fakes for a face that lacks them: bold by emboldening the outlines, oblique by skewing them.</summary>
[Flags]
public enum FontSynthesis : byte { None = 0, Bold = 1, Oblique = 2 }

public readonly record struct FontMetrics(float Ascent, float Descent, float LineGap, float XHeight, float CapHeight,
    float UnderlineOffset, float UnderlineThickness);

/// <summary>A font file that cannot be read.</summary>
public sealed class FontLoadException : Exception
{
    public FontLoadException(string message, Exception? inner = null) : base(message, inner)
    {
    }
}

/// <summary>Shapes text. Used by one engine thread per instance.</summary>
public interface ITextShaper
{
    /// <summary>Itemizes the text by font fallback and script, shapes each run. Text is one paragraph-level segment of one style.</summary>
    ShapedText Shape(ReadOnlySpan<char> text, in ShapeOptions options);
}

public readonly record struct ShapeOptions(FontQuery Font, float SizePx, TextDirection Direction)
{
    /// <summary>BCP 47, from lang="".</summary>
    public string? Language { get; init; }

    public float LetterSpacing { get; init; }

    public float WordSpacing { get; init; }

    /// <summary>
    /// OpenType features for the whole text, in order (a later entry for the same tag wins); null or empty = the font's
    /// defaults. Small caps (smcp, c2sc, pcap, c2pc) are synthesized where the face lacks them: uppercase at a smaller size.
    /// </summary>
    public IReadOnlyList<FontFeature>? Features { get; init; }
}

/// <summary>An OpenType feature setting: a four-letter tag (e.g. "smcp", "liga") and its value (1 = on, 0 = off).</summary>
public readonly record struct FontFeature(string Tag, int Value);

public enum TextDirection : byte { Ltr, Rtl }

public sealed record ShapedText(IReadOnlyList<GlyphRun> Runs, float Width);

/// <summary>A shaped run of one face. Clusters: text index of each glyph.</summary>
public sealed record GlyphRun(
    FontFaceId Font, float SizePx, int TextStart, int TextLength,
    ushort[] GlyphIds, float[] Advances, Point[] Offsets, int[] Clusters,
    float Width)
{
    /// <summary>What the face lacks for the requested style and a renderer has to fake (see <see cref="FontFace.SynthesisFor"/>).</summary>
    public FontSynthesis Synthesis { get; init; }
}

/// <summary>UAX #14 line break opportunities. Used by one engine thread per instance.</summary>
public interface ILineBreaker
{
    /// <summary>result[i] says whether a break is allowed before text[i].</summary>
    void FindBreakOpportunities(ReadOnlySpan<char> text, string? language, Span<LineBreakKind> result);
}

public enum LineBreakKind : byte { None, Allowed, Mandatory }

/// <summary>UAX #9 (Unicode Bidirectional Algorithm) embedding levels of one paragraph. Used by one engine thread per instance.</summary>
public interface IBidiResolver
{
    /// <summary>
    /// Resolves the embedding levels of the paragraph (rules P2 to I2 and L1, without line breaking): levels[i] is the level
    /// of text[i]; both units of a surrogate pair get the same level. Characters that rule X9 removes (embedding controls,
    /// boundary neutrals) get the level of the character before them, or the paragraph level at the start.
    /// </summary>
    /// <param name="baseDirection">The paragraph direction; null finds it from the first strong character (P2, P3).</param>
    /// <returns>The paragraph embedding level: 0 for left-to-right, 1 for right-to-left.</returns>
    byte ResolveLevels(ReadOnlySpan<char> text, TextDirection? baseDirection, Span<byte> levels);
}

/// <summary>Rule L2 of UAX #9: the visual order of the units of one line from their embedding levels.</summary>
public static class BidiReordering
{
    /// <summary>
    /// The logical indices in visual order (left to right): from the highest level down to the lowest odd level, every
    /// maximal sequence at that level or higher is reversed.
    /// </summary>
    public static int[] VisualOrder(ReadOnlySpan<byte> levels)
    {
        var order = new int[levels.Length];
        byte highest = 0;
        var lowestOdd = byte.MaxValue;
        for (var i = 0; i < levels.Length; i++)
        {
            order[i] = i;
            highest = Math.Max(highest, levels[i]);
            if ((levels[i] & 1) == 1)
            {
                lowestOdd = Math.Min(lowestOdd, levels[i]);
            }
        }

        for (int level = highest; level >= lowestOdd && level > 0; level--)
        {
            for (var i = 0; i < order.Length; i++)
            {
                if (levels[order[i]] < level)
                {
                    continue;
                }

                var end = i;
                while (end + 1 < order.Length && levels[order[end + 1]] >= level)
                {
                    end++;
                }

                Array.Reverse(order, i, end - i + 1);
                i = end;
            }
        }

        return order;
    }
}
