using System.Diagnostics;
using ManagedWebEngine.Text;

namespace ManagedWebEngine.Core;

/// <summary>
/// The page's fonts, counting the time of matching, fallback and loading web fonts into the page's task split (#1648). The
/// layout, the canvases and the image cache use these; the shaper the fonts underneath, so its own font work counts once, as
/// shaping (<see cref="TimedTextShaper"/>).
/// </summary>
internal sealed class TimedPageFonts(IPageFontSystem fonts, PagePerformance performance) : IPageFontSystem
{
    public int Generation => fonts.Generation;

    public FontFace Match(in FontQuery query)
    {
        var start = Stopwatch.GetTimestamp();
        var face = fonts.Match(query);
        performance.AddText(Stopwatch.GetTimestamp() - start);
        return face;
    }

    public FontFace? MatchForCodePoint(int codePoint, in FontQuery query, string? language)
    {
        var start = Stopwatch.GetTimestamp();
        var face = fonts.MatchForCodePoint(codePoint, query, language);
        performance.AddText(Stopwatch.GetTimestamp() - start);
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
            performance.AddText(Stopwatch.GetTimestamp() - start);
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
            performance.AddText(Stopwatch.GetTimestamp() - start);
        }
    }

    public FontFace Get(FontFaceId id) => fonts.Get(id);

    public IPageFontSystem CreatePageFonts() => fonts.CreatePageFonts();

    public void Clear() => fonts.Clear();

    public void Dispose() => fonts.Dispose();
}

/// <summary>The page's text shaper, counting the time of shaping a run into the page's task split (#1648).</summary>
internal sealed class TimedTextShaper(ITextShaper shaper, PagePerformance performance) : ITextShaper, IDisposable
{
    public ShapedText Shape(ReadOnlySpan<char> text, in ShapeOptions options)
    {
        var start = Stopwatch.GetTimestamp();
        var shaped = shaper.Shape(text, options);
        performance.AddText(Stopwatch.GetTimestamp() - start);
        return shaped;
    }

    public void Dispose() => (shaper as IDisposable)?.Dispose();
}
