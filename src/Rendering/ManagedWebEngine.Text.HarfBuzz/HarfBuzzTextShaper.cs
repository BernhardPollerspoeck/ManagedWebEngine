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

    // The size of synthetic small caps relative to the font size, as in Blink and Gecko.
    private const float SyntheticSmallCapsScale = 0.7f;

    private readonly Dictionary<FontFaceId, FontFile> _files = [];

    public ShapedText Shape(ReadOnlySpan<char> text, in ShapeOptions options)
    {
        if (text.IsEmpty)
        {
            return new ShapedText([], 0);
        }

        var primary = fonts.Match(options.Font);
        var runs = new List<GlyphRun>();
        string? upper = null;
        foreach (var (start, length, face, script) in Itemize(text, primary, options))
        {
            var file = File(face);
            var (lower, capitals) = SyntheticCaps(file, options.Features);
            if (!lower && !capitals)
            {
                runs.Add(ShapeRun(text, start, length, face, script, options, options.SizePx, Features(options, withCaps: true)));
                continue;
            }

            // Synthetic small caps (CSS Fonts 4, 6.3): the letters the face cannot turn into small caps are shaped as
            // uppercase at a smaller size. ToUpperInvariant maps one UTF-16 unit to one, so text indexes stay valid.
            upper ??= text.ToString().ToUpperInvariant();
            var features = Features(options, withCaps: false);
            var segments = new List<(int Start, int Length, bool Small)>();
            var segmentStart = start;
            bool? segmentSmall = null;
            for (var i = start; i < start + length; i++)
            {
                var c = text[i];
                bool? small = lower && char.IsLower(c) && upper[i] != c ? true
                    : capitals && char.IsUpper(c) ? true
                    : char.IsLetter(c) ? false
                    : null;
                if (small is null || small == segmentSmall)
                {
                    continue;
                }

                if (segmentSmall is not null)
                {
                    segments.Add((segmentStart, i - segmentStart, segmentSmall.Value));
                    segmentStart = i;
                }

                segmentSmall = small;
            }

            segments.Add((segmentStart, start + length - segmentStart, segmentSmall ?? false));
            foreach (var segment in segments)
            {
                runs.Add(segment.Small
                    ? ShapeRun(upper, segment.Start, segment.Length, face, script, options, options.SizePx * SyntheticSmallCapsScale, features)
                    : ShapeRun(text, segment.Start, segment.Length, face, script, options, options.SizePx, features));
            }
        }

        return new ShapedText(runs, runs.Sum(r => r.Width));
    }

    /// <summary>
    /// Whether the face lacks the requested small caps: for lowercase letters (smcp, or pcap which falls back to small
    /// caps) and for capitals (c2sc, c2pc). The last setting of a tag counts.
    /// </summary>
    private static (bool Lowercase, bool Capitals) SyntheticCaps(FontFile file, IReadOnlyList<FontFeature>? features)
    {
        if (features is null || features.Count == 0)
        {
            return (false, false);
        }

        bool smcp = false, pcap = false, c2sc = false, c2pc = false;
        foreach (var feature in features)
        {
            switch (feature.Tag)
            {
                case "smcp": smcp = feature.Value != 0; break;
                case "pcap": pcap = feature.Value != 0; break;
                case "c2sc": c2sc = feature.Value != 0; break;
                case "c2pc": c2pc = feature.Value != 0; break;
            }
        }

        var lowercaseReal = (smcp && file.HasFeature("smcp")) || (pcap && file.HasFeature("pcap"));
        var capitalsReal = (c2sc && file.HasFeature("c2sc")) || (c2pc && file.HasFeature("c2pc"));
        return ((smcp || pcap) && !lowercaseReal, (c2sc || c2pc) && !capitalsReal);
    }

    /// <summary>The HarfBuzz features: no optional ligatures with letter spacing (CSS Text 3), then the requested ones.</summary>
    private static Feature[] Features(in ShapeOptions options, bool withCaps)
    {
        var features = new List<Feature>();
        if (options.LetterSpacing != 0)
        {
            features.AddRange(NoLigatures);
        }

        foreach (var feature in options.Features ?? [])
        {
            if (withCaps || feature.Tag is not ("smcp" or "pcap" or "c2sc" or "c2pc"))
            {
                features.Add(new Feature(Tag.Parse(feature.Tag), (uint)Math.Max(0, feature.Value)));
            }
        }

        return [.. features];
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

    private GlyphRun ShapeRun(ReadOnlySpan<char> text, int start, int length, FontFace face, HbScript script, in ShapeOptions options,
        float sizePx, Feature[] features)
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
        file.Font.Shape(buffer, features);

        var infos = buffer.GlyphInfos;
        var positions = buffer.GlyphPositions;
        var scale = sizePx / file.UnitsPerEm;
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

        return new GlyphRun(face.Id, sizePx, start, length, glyphIds, advances, offsets, clusters, width)
        {
            Synthesis = face.SynthesisFor(options.Font),
        };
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
