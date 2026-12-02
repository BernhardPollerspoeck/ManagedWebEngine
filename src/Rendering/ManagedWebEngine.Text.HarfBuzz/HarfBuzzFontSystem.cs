using SkiaSharp;

namespace ManagedWebEngine.Text.HarfBuzz;

/// <summary>
/// Finds fonts by family list, weight and slant: fonts loaded through <see cref="Load"/> first, then the installed system
/// fonts (found through Skia's font manager), then the embedded default fonts (Noto Sans regular and bold, Noto Sans Mono, Noto Sans
/// Hebrew and Noto Sans Arabic for fallback).
/// Font files are TrueType, OpenType or WOFF 1.0. The web fonts of a page live in <see cref="CreatePageFonts"/>.
/// The embedded fonts make text render where no font is installed. Thread-safe.
/// </summary>
public sealed class HarfBuzzFontSystem : IFontSystem, IDisposable
{
    /// <summary>The family of the embedded default font, used for every generic family but monospace.</summary>
    public const string DefaultFamily = "Noto Sans";

    /// <summary>The family of the embedded monospace font.</summary>
    public const string MonospaceFamily = "Noto Sans Mono";

    private static readonly string[] EmbeddedFiles = ["NotoSans-Regular.ttf", "NotoSans-Bold.ttf", "NotoSansMono-Regular.ttf",
        "NotoSansHebrew-Regular.ttf", "NotoSansArabic-Regular.ttf"];

    private static readonly string[] SansSerif = ["Arial", "Helvetica", "Liberation Sans", "DejaVu Sans", "Noto Sans"];
    private static readonly string[] Serif = ["Times New Roman", "Times", "Liberation Serif", "DejaVu Serif", "Noto Serif"];
    private static readonly string[] Monospace = ["Consolas", "Courier New", "Liberation Mono", "DejaVu Sans Mono", "Noto Sans Mono"];

    private readonly Lock _lock = new();
    private readonly bool _useSystemFonts;
    private readonly List<Entry?> _faces = [];
    private readonly List<Entry> _loaded = [];
    private readonly List<Entry> _embedded = [];
    private readonly Dictionary<string, Entry?> _systemMatches = [];
    private readonly Dictionary<(string Family, int Weight, SKFontStyleSlant Slant, int Width), Entry?> _systemFaces = [];
    private readonly Dictionary<string, List<Entry>> _familyFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(int CodePoint, FontFaceId Primary, int Weight, FontSlant Slant, int Stretch, string? Language), FontFace?> _fallbacks = [];
    private bool _systemFontsUnavailable;

    /// <param name="useSystemFonts">
    /// False restricts the font system to the embedded fonts and the fonts passed to <see cref="Load"/>, so results do not
    /// depend on the fonts installed on the machine (tests, render screenshots).
    /// </param>
    /// <param name="genericFamilyFiles">
    /// Font files that stand for a generic family, e.g. "serif" to the regular and bold file of a test font. A query for that
    /// family picks the closest of these faces by weight and slant, before system and embedded fonts. The faces also count
    /// as loaded fonts (by their own family name and for fallback). A file that is no font throws <see cref="FontLoadException"/>.
    /// </param>
    public HarfBuzzFontSystem(bool useSystemFonts = true, IReadOnlyDictionary<string, IReadOnlyList<string>>? genericFamilyFiles = null)
    {
        _useSystemFonts = useSystemFonts;
        foreach (var file in EmbeddedFiles)
        {
            _embedded.Add(Add(EmbeddedFont(file), 0));
        }

        foreach (var (family, paths) in genericFamilyFiles ?? new Dictionary<string, IReadOnlyList<string>>())
        {
            var entries = paths.Select(path => Add(File.ReadAllBytes(path), 0)).ToList();
            _loaded.AddRange(entries);
            _familyFiles[family] = entries;
        }
    }

    public FontFace Match(in FontQuery query)
    {
        lock (_lock)
        {
            foreach (var family in query.Families)
            {
                if (MatchFamilyLocked(family, query) is { } face)
                {
                    return face;
                }
            }

            return MatchDefaultLocked(query);
        }
    }

    /// <summary>The face of one family of a list (a given file, or a generic or named family that is there); null if it has none.</summary>
    internal FontFace? MatchFamily(string family, in FontQuery query)
    {
        lock (_lock)
        {
            return MatchFamilyLocked(family, query);
        }
    }

    /// <summary>The face when no family of a list is there: the sans-serif fonts, at last the embedded default font.</summary>
    internal FontFace MatchDefault(in FontQuery query)
    {
        lock (_lock)
        {
            return MatchDefaultLocked(query);
        }
    }

    private FontFace? MatchFamilyLocked(string family, in FontQuery query)
    {
        if (_familyFiles.TryGetValue(family, out var files) && Best(files, query) is { } given)
        {
            return given.Face;
        }

        foreach (var name in GenericFamily(family) ?? [family])
        {
            if (Find(name, query) is { } face)
            {
                return face;
            }
        }

        return null;
    }

    private FontFace MatchDefaultLocked(in FontQuery query)
    {
        if (_familyFiles.TryGetValue("sans-serif", out var sansSerif) && Best(sansSerif, query) is { } givenDefault)
        {
            return givenDefault.Face;
        }

        foreach (var name in SansSerif)
        {
            if (Find(name, query) is { } face)
            {
                return face;
            }
        }

        return Best(_embedded.Where(e => e.Face.FamilyName == DefaultFamily), query)!.Face;
    }

    public FontFace? MatchForCodePoint(int codePoint, in FontQuery query, string? language)
    {
        var primary = Match(query);
        lock (_lock)
        {
            if (primary.Covers(codePoint) && _faces[primary.Id.Value - 1]!.File.HasGlyph(codePoint))
            {
                return primary;
            }

            var key = (codePoint, primary.Id, query.Weight, query.Slant, query.Stretch, language);
            if (!_fallbacks.TryGetValue(key, out var fallback))
            {
                fallback = (Best(_loaded.Where(e => e.File.HasGlyph(codePoint)), query)
                    ?? SystemFallback(codePoint, primary.FamilyName, query, language)
                    ?? Best(_embedded.Where(e => e.File.HasGlyph(codePoint)), query))?.Face;
                _fallbacks[key] = fallback;
            }

            return fallback;
        }
    }

    public FontFace Load(ReadOnlyMemory<byte> fontData, int collectionIndex = 0)
    {
        lock (_lock)
        {
            var entry = Add(fontData, collectionIndex);
            _loaded.Add(entry);
            _fallbacks.Clear();
            return entry.Face;
        }
    }

    public FontFace Get(FontFaceId id)
    {
        lock (_lock)
        {
            if (id.Value < 1 || id.Value > _faces.Count || _faces[id.Value - 1] is not { } entry)
            {
                throw new ArgumentOutOfRangeException(nameof(id), id.Value, "No face of this font system has this id.");
            }

            return entry.Face;
        }
    }

    public IPageFontSystem CreatePageFonts() => new HarfBuzzPageFontSystem(this);

    /// <summary>A web font face: in the face table (so <see cref="Get"/> knows it), but in no family matching of its own.</summary>
    internal FontFace AddWebFace(ReadOnlyMemory<byte> data, WebFontDescriptor descriptor)
    {
        lock (_lock)
        {
            return Add(data, 0, descriptor).Face;
        }
    }

    /// <summary>Drops web font faces; their ids are not given out again.</summary>
    internal void Remove(IEnumerable<FontFaceId> ids)
    {
        lock (_lock)
        {
            foreach (var id in ids)
            {
                if (_faces[id.Value - 1] is { } entry)
                {
                    entry.File.Dispose();
                    _faces[id.Value - 1] = null;
                }
            }
        }
    }

    internal bool HasGlyph(FontFaceId id, int codePoint)
    {
        lock (_lock)
        {
            return _faces[id.Value - 1] is { } entry && entry.File.HasGlyph(codePoint);
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            foreach (var entry in _faces)
            {
                entry?.File.Dispose();
            }
        }
    }

    /// <summary>The concrete families a CSS generic family stands for, in order; null if the name is not generic.</summary>
    private static string[]? GenericFamily(string family) => family.ToLowerInvariant() switch
    {
        "sans-serif" or "system-ui" or "ui-sans-serif" or "ui-rounded" or "cursive" or "fantasy" => SansSerif,
        "serif" or "ui-serif" => [.. Serif, DefaultFamily],
        "monospace" or "ui-monospace" => Monospace,
        _ => null,
    };

    private FontFace? Find(string family, in FontQuery query)
    {
        var candidates = _loaded.Where(e => string.Equals(e.Face.FamilyName, family, StringComparison.OrdinalIgnoreCase));
        return (Best(candidates, query) ?? SystemMatch(family, query)
            ?? Best(_embedded.Where(e => string.Equals(e.Face.FamilyName, family, StringComparison.OrdinalIgnoreCase)), query))?.Face;
    }

    /// <summary>
    /// The face closest to the query's stretch, slant and weight, in that order (CSS Fonts 4, font matching algorithm,
    /// simplified).
    /// </summary>
    private static Entry? Best(IEnumerable<Entry> candidates, FontQuery query) =>
        candidates.OrderBy(e => StretchDistance(query.Stretch, e.Face.Stretch)).ThenBy(e => SlantDistance(query.Slant, e.Face.Slant))
            .ThenBy(e => WeightDistance(query.Weight, e.Face.Weight)).FirstOrDefault();

    // Up to normal width the closest narrower face comes first, then wider ones; above normal the other way round.
    private static int StretchDistance(int wanted, int actual)
    {
        if (wanted == actual)
        {
            return 0;
        }

        return wanted <= 100
            ? actual < wanted ? wanted - actual : 1000 + actual - wanted
            : actual > wanted ? actual - wanted : 1000 + wanted - actual;
    }

    /// <summary>CSS Fonts 4, 5.2: italic falls back to oblique, oblique to italic, both then to upright; upright to oblique, then italic.</summary>
    internal static int SlantDistance(FontSlant wanted, FontSlant actual) => (wanted, actual) switch
    {
        _ when wanted == actual => 0,
        (FontSlant.Italic, FontSlant.Oblique) or (FontSlant.Oblique, FontSlant.Italic) or (FontSlant.Upright, FontSlant.Oblique) => 1,
        _ => 2,
    };

    internal static int WeightDistance(int wanted, int actual)
    {
        if (wanted == actual)
        {
            return 0;
        }

        if (wanted < 400)
        {
            return actual < wanted ? wanted - actual : 1000 + actual - wanted;
        }

        if (wanted > 500)
        {
            return actual > wanted ? actual - wanted : 1000 + wanted - actual;
        }

        // 400 to 500: heavier up to 500 first, then lighter, then heavier than 500.
        return actual > wanted && actual <= 500 ? actual - wanted : actual < wanted ? 1000 + wanted - actual : 2000 + actual - wanted;
    }

    private Entry? SystemMatch(string family, FontQuery query)
    {
        if (!SystemFontsAvailable)
        {
            return null;
        }

        var key = $"{family.ToLowerInvariant()}|{query.Weight}|{query.Slant}|{query.Stretch}";
        if (!_systemMatches.TryGetValue(key, out var entry))
        {
            entry = TrySkia(() =>
            {
                using var typeface = SKFontManager.Default.MatchFamily(family, Style(query));
                return typeface is not null && string.Equals(typeface.FamilyName, family, StringComparison.OrdinalIgnoreCase)
                    ? FromTypeface(typeface)
                    : null;
            });
            _systemMatches[key] = entry;
        }

        return entry;
    }

    private Entry? SystemFallback(int codePoint, string family, FontQuery query, string? language)
    {
        if (!SystemFontsAvailable)
        {
            return null;
        }

        var entry = TrySkia(() =>
        {
            using var typeface = SKFontManager.Default.MatchCharacter(family, Style(query), language is null ? [] : [language], codePoint);
            return typeface is null ? null : FromTypeface(typeface);
        });
        return entry is not null && entry.File.HasGlyph(codePoint) ? entry : null;
    }

    private bool SystemFontsAvailable => _useSystemFonts && !_systemFontsUnavailable;

    /// <summary>Runs a Skia lookup; where Skia's native library cannot load (no fontconfig), system fonts are off for good.</summary>
    private Entry? TrySkia(Func<Entry?> lookup)
    {
        try
        {
            return lookup();
        }
        catch (Exception ex) when (ex is DllNotFoundException or TypeInitializationException or EntryPointNotFoundException or BadImageFormatException)
        {
            _systemFontsUnavailable = true;
            return null;
        }
    }

    /// <summary>The face of a Skia typeface; the font file is read once per typeface, later lookups hit the cache.</summary>
    private Entry? FromTypeface(SKTypeface typeface)
    {
        var key = (typeface.FamilyName, typeface.FontWeight, typeface.FontSlant, typeface.FontWidth);
        if (_systemFaces.TryGetValue(key, out var entry))
        {
            return entry;
        }

        using (var stream = typeface.OpenStream(out var index))
        {
            if (stream is not null)
            {
                using var data = SKData.Create(stream);
                try
                {
                    entry = Add(data.ToArray(), index);
                }
                catch (FontLoadException)
                {
                    entry = null;
                }
            }
        }

        _systemFaces[key] = entry;
        return entry;
    }

    private static SKFontStyle Style(FontQuery query)
    {
        var slant = query.Slant switch
        {
            FontSlant.Italic => SKFontStyleSlant.Italic,
            FontSlant.Oblique => SKFontStyleSlant.Oblique,
            _ => SKFontStyleSlant.Upright,
        };
        var width = query.Stretch switch
        {
            <= 56 => 1, <= 68 => 2, <= 81 => 3, <= 93 => 4, <= 106 => 5, <= 118 => 6, <= 137 => 7, <= 175 => 8, _ => 9,
        };
        return new SKFontStyle(query.Weight, width, slant);
    }

    /// <summary>Opens the font (a WOFF 1.0 file is decoded first); a web font takes family, weight, slant and range from its descriptor.</summary>
    private Entry Add(ReadOnlyMemory<byte> data, int collectionIndex, WebFontDescriptor? descriptor = null)
    {
        if (WoffDecoder.IsWoff2(data.Span))
        {
            throw new FontLoadException("WOFF2 font files are not supported.");
        }

        if (WoffDecoder.IsWoff(data.Span))
        {
            data = WoffDecoder.Decode(data.Span);
        }

        var file = new FontFile(data, collectionIndex);
        var (weight, slant, stretch) = file.ReadStyle();
        var family = file.ReadFamilyName() ?? string.Empty;
        if (descriptor is not null)
        {
            (family, weight, slant, stretch) = (descriptor.Family, descriptor.MinWeight, descriptor.Slant, descriptor.MinStretch);
        }

        var face = new FontFace(new FontFaceId(_faces.Count + 1), family, weight, slant, data,
            collectionIndex, file.UnitsPerEm, file.ReadDesignMetrics())
        {
            Stretch = stretch,
            UnicodeRanges = descriptor?.UnicodeRanges ?? [],
        };
        var entry = new Entry(face, file);
        _faces.Add(entry);
        return entry;
    }

    private static byte[] EmbeddedFont(string file)
    {
        using var stream = typeof(HarfBuzzFontSystem).Assembly.GetManifestResourceStream($"ManagedWebEngine.Text.HarfBuzz.Fonts.{file}")
            ?? throw new InvalidOperationException($"The embedded font {file} is missing.");
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private sealed record Entry(FontFace Face, FontFile File);
}
