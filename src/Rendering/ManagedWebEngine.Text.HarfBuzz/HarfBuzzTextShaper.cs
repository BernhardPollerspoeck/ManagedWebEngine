using System.Globalization;
using System.Text;
using HarfBuzzSharp;
using ManagedWebEngine.Primitives;
using HbBuffer = HarfBuzzSharp.Buffer;
using HbScript = HarfBuzzSharp.Script;

namespace ManagedWebEngine.Text.HarfBuzz;

/// <summary>
/// Shapes text with HarfBuzz. Splits the text into runs by font (fallback per character where the primary face has no
/// glyph, or where the code point is outside its unicode-range) and by script, and shapes each run in the given direction. Works with any <see cref="IFontSystem"/>: it opens
/// the faces from <see cref="FontFace.Data"/>. One instance per engine thread.
/// </summary>
public sealed class HarfBuzzTextShaper(IFontSystem fonts) : ITextShaper, IDisposable
{
    private static readonly Feature[] NoLigatures = [new(Tag.Parse("liga"), 0), new(Tag.Parse("clig"), 0)];

    private readonly Dictionary<FontFaceId, FontFile> _files = [];

    public ShapedText Shape(ReadOnlySpan<char> text, in ShapeOptions options)
    {
        if (text.IsEmpty)
        {
            return new ShapedText([], 0);
        }

        var primary = fonts.Match(options.Font);
        var runs = new List<GlyphRun>();
        var width = 0f;
        foreach (var (start, length, face, script) in Itemize(text, primary, options))
        {
            var run = ShapeRun(text, start, length, face, script, options);
            runs.Add(run);
            width += run.Width;
        }

        return new ShapedText(runs, width);
    }

    public void Dispose()
    {
        foreach (var file in _files.Values)
        {
            file.Dispose();
        }

        _files.Clear();
    }

    /// <summary>Runs of one face and one script. Marks, joiners and controls stay with the character before them.</summary>
    private List<(int Start, int Length, FontFace Face, HbScript Script)> Itemize(ReadOnlySpan<char> text, FontFace primary, in ShapeOptions options)
    {
        var items = new List<(int Start, int Length, FontFace Face, HbScript Script)>();
        var unicode = UnicodeFunctions.Default;
        var runStart = 0;
        FontFace? runFace = null;
        var runScript = HbScript.Common;
        for (var i = 0; i < text.Length;)
        {
            Rune.DecodeFromUtf16(text[i..], out var rune, out var consumed);
            var codePoint = rune.Value;
            var script = unicode.GetScript(codePoint);
            var attaches = runFace is not null && AttachesToPrevious(rune);

            var face = attaches ? runFace! : FaceFor(codePoint, primary, options);
            var scriptChanges = !IsNeutral(script) && !IsNeutral(runScript) && script != runScript;
            if (runFace is not null && (face.Id != runFace.Id || scriptChanges))
            {
                items.Add((runStart, i - runStart, runFace, runScript));
                runStart = i;
                runScript = HbScript.Common;
            }

            runFace = face;
            if (!IsNeutral(script))
            {
                runScript = script;
            }

            i += consumed;
        }

        items.Add((runStart, text.Length - runStart, runFace!, runScript));
        return items;
    }

    private FontFace FaceFor(int codePoint, FontFace primary, in ShapeOptions options)
    {
        if (codePoint < 0x20 || (primary.Covers(codePoint) && File(primary).HasGlyph(codePoint)))
        {
            return primary;
        }

        // A code point without any face shapes as .notdef of the primary face (design section 4.4).
        return fonts.MatchForCodePoint(codePoint, options.Font, options.Language) ?? primary;
    }

    private static bool AttachesToPrevious(Rune rune) =>
        Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark
            or UnicodeCategory.EnclosingMark or UnicodeCategory.Format or UnicodeCategory.Control
        || rune.Value is >= 0xFE00 and <= 0xFE0F or >= 0xE0100 and <= 0xE01EF;

    private static bool IsNeutral(HbScript script) =>
        script == HbScript.Common || script == HbScript.Inherited || script == HbScript.Unknown;

    private GlyphRun ShapeRun(ReadOnlySpan<char> text, int start, int length, FontFace face, HbScript script, in ShapeOptions options)
    {
        var file = File(face);
        using var buffer = new HbBuffer();
        buffer.AddUtf16(text, start, length);
        buffer.Direction = options.Direction == TextDirection.Rtl ? Direction.RightToLeft : Direction.LeftToRight;
        if (!IsNeutral(script))
        {
            buffer.Script = script;
        }

        if (options.Language is { Length: > 0 } language)
        {
            buffer.Language = new Language(language);
        }

        buffer.ClusterLevel = ClusterLevel.MonotoneCharacters;
        buffer.GuessSegmentProperties();
        // Letter spacing turns off optional ligatures (CSS Text 3, letter-spacing).
        file.Font.Shape(buffer, options.LetterSpacing != 0 ? NoLigatures : []);

        var infos = buffer.GlyphInfos;
        var positions = buffer.GlyphPositions;
        var scale = options.SizePx / file.UnitsPerEm;
        var glyphIds = new ushort[infos.Length];
        var advances = new float[infos.Length];
        var offsets = new Point[infos.Length];
        var clusters = new int[infos.Length];
        var width = 0f;
        for (var g = 0; g < infos.Length; g++)
        {
            var cluster = (int)infos[g].Cluster;
            glyphIds[g] = (ushort)infos[g].Codepoint;
            clusters[g] = cluster;
            offsets[g] = new Point(positions[g].XOffset * scale, -positions[g].YOffset * scale);
            var advance = positions[g].XAdvance * scale;
            // Spacing goes after the last glyph of a cluster (in logical order).
            var lastOfCluster = g + 1 == infos.Length || infos[g + 1].Cluster != infos[g].Cluster;
            if (lastOfCluster)
            {
                advance += options.LetterSpacing;
                if (text[cluster] is ' ' or '\u00A0')
                {
                    advance += options.WordSpacing;
                }
            }

            advances[g] = advance;
            width += advance;
        }

        return new GlyphRun(face.Id, options.SizePx, start, length, glyphIds, advances, offsets, clusters, width);
    }

    private FontFile File(FontFace face)
    {
        if (!_files.TryGetValue(face.Id, out var file))
        {
            file = new FontFile(face.Data, face.CollectionIndex);
            _files.Add(face.Id, file);
        }

        return file;
    }
}
