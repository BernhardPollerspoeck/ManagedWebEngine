using System.Diagnostics;
using ManagedWebEngine.Text;

namespace ManagedWebEngine.Core;

/// <summary>
/// The page's fonts, counting the time of matching, fallback and loading web fonts into the page's task split (#1648). The
/// layout, the shaper, the canvases and the image cache share them; the font work inside a shaping counts once, as shaping
/// (<see cref="TimedTextShaper"/>).
/// </summary>
internal sealed class TimedPageFonts(IPageFontSystem fonts, PagePerformance performance) : IPageFontSystem
{
    /// <summary>A shaping runs: it counts its font work itself.</summary>
    internal bool Shaping { get; set; }

    public int Generation => fonts.Generation;

    public FontFace Match(in FontQuery query)
    {
        var start = Stopwatch.GetTimestamp();
        var face = fonts.Match(query);
        Count(start);
        return face;
    }

    public FontFace? MatchForCodePoint(int codePoint, in FontQuery query, string? language)
    {
        var start = Stopwatch.GetTimestamp();
        var face = fonts.MatchForCodePoint(codePoint, query, language);
        Count(start);
        return face;
    }

    public FontFace Load(ReadOnlyMemory<byte> fontData, int collectionIndex = 0)
    {
        var start = Stopwatch.GetTimestamp();
        try
        {
            return fonts.Load(fontData, collectionIndex);
        }
        finally
        {
            Count(start);
        }
    }

    public FontFace AddWebFont(ReadOnlyMemory<byte> fontData, WebFontDescriptor descriptor)
    {
        var start = Stopwatch.GetTimestamp();
        try
        {
            return fonts.AddWebFont(fontData, descriptor);
        }
        finally
        {
            Count(start);
        }
    }

    public FontFace Get(FontFaceId id) => fonts.Get(id);

    public IPageFontSystem CreatePageFonts() => fonts.CreatePageFonts();

    public void Clear() => fonts.Clear();

    public void Dispose() => fonts.Dispose();

    private void Count(long start)
    {
        if (!Shaping)
        {
            performance.AddText(Stopwatch.GetTimestamp() - start);
        }
    }
}

/// <summary>
/// The page's text shaper, counting the time of shaping a run into the page's task split (#1648), the font work of the page's
/// <paramref name="fonts"/> in it included. With <paramref name="count"/> false it counts nothing, neither its own nor its
/// font work: the canvases' shaper, whose text is drawn in scripts and so is script time.
/// </summary>
internal sealed class TimedTextShaper(ITextShaper shaper, TimedPageFonts fonts, PagePerformance performance, bool count = true)
    : ITextShaper, IDisposable
{
    public ShapedText Shape(ReadOnlySpan<char> text, in ShapeOptions options)
    {
        var start = Stopwatch.GetTimestamp();
        var outer = !fonts.Shaping;
        fonts.Shaping = true;
        try
        {
            return shaper.Shape(text, options);
        }
        finally
        {
            if (outer)
            {
                fonts.Shaping = false;
                if (count)
                {
                    performance.AddText(Stopwatch.GetTimestamp() - start);
                }
            }
        }
    }

    public void Dispose() => (shaper as IDisposable)?.Dispose();
}
