namespace ManagedWebEngine.Text.HarfBuzz;

/// <summary>
/// The web fonts of one page on top of a <see cref="HarfBuzzFontSystem"/>. The family list is walked in order (CSS Fonts
/// 4, 5); for each family a web font of that name wins over a system or embedded font of the same name. Among the web
/// faces of a family the CSS font matching algorithm (5.2: stretch, then style, then weight, on the descriptor ranges)
/// picks the closest, and unicode-range picks the face per code point. The faces live in the shared system's face table, so their ids
/// are unique. Used by one engine thread.
/// </summary>
internal sealed class HarfBuzzPageFontSystem(HarfBuzzFontSystem shared) : IPageFontSystem
{
    private readonly List<(FontFace Face, WebFontDescriptor Descriptor)> _web = [];

    public FontFace Match(in FontQuery query)
    {
        foreach (var family in query.Families)
        {
            if (BestFaces(family, query) is { Count: > 0 } faces)
            {
                return faces[0].Face;
            }

            if (shared.MatchFamily(family, query) is { } face)
            {
                return face;
            }
        }

        return shared.MatchDefault(query);
    }

    public FontFace? MatchForCodePoint(int codePoint, in FontQuery query, string? language)
    {
        foreach (var family in query.Families)
        {
            if (BestFaces(family, query) is { } faces)
            {
                foreach (var (face, _) in faces)
                {
                    if (face.Covers(codePoint) && shared.HasGlyph(face.Id, codePoint))
                    {
                        return face;
                    }
                }
            }
            else if (shared.MatchFamily(family, query) is { } face && shared.HasGlyph(face.Id, codePoint))
            {
                return face;
            }
        }

        var others = query.Families.Where(family => !IsWebFamily(family)).ToList();
        return shared.MatchForCodePoint(codePoint, query with { Families = others }, language);
    }

    public FontFace Load(ReadOnlyMemory<byte> fontData, int collectionIndex = 0) => shared.Load(fontData, collectionIndex);

    public FontFace Get(FontFaceId id) => shared.Get(id);

    public IPageFontSystem CreatePageFonts() => shared.CreatePageFonts();

    public FontFace AddWebFont(ReadOnlyMemory<byte> fontData, WebFontDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        var face = shared.AddWebFace(fontData, descriptor);
        _web.Add((face, descriptor));
        Generation++;
        return face;
    }

    public int Generation { get; private set; }

    public void Clear()
    {
        shared.Remove(_web.Select(web => web.Face.Id));
        _web.Clear();
        Generation++;
    }

    public void Dispose() => Clear();

    private bool IsWebFamily(string family) =>
        _web.Exists(web => string.Equals(web.Descriptor.Family, family, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The faces of the web family with the closest descriptors to the query, the last declared first (it wins where
    /// unicode-ranges overlap); null if the page has no web font of that family.
    /// </summary>
    private List<(FontFace Face, WebFontDescriptor Descriptor)>? BestFaces(string family, FontQuery query)
    {
        List<(FontFace Face, WebFontDescriptor Descriptor, (int, int, int) Distance)>? candidates = null;
        for (var i = _web.Count - 1; i >= 0; i--)
        {
            var (face, descriptor) = _web[i];
            if (string.Equals(descriptor.Family, family, StringComparison.OrdinalIgnoreCase))
            {
                candidates ??= [];
                candidates.Add((face, descriptor, Distance(descriptor, query)));
            }
        }

        if (candidates is null)
        {
            return null;
        }

        var best = candidates.Min(c => c.Distance);
        return candidates.Where(c => c.Distance == best).Select(c => (c.Face, c.Descriptor)).ToList();
    }

    internal static (int Stretch, int Slant, int Weight) Distance(WebFontDescriptor descriptor, FontQuery query) => (
        StretchDistance(query.Stretch, descriptor.MinStretch, descriptor.MaxStretch),
        HarfBuzzFontSystem.SlantDistance(query.Slant, descriptor.Slant),
        HarfBuzzFontSystem.WeightDistance(query.Weight, Math.Clamp(query.Weight, descriptor.MinWeight, descriptor.MaxWeight)));

    /// <summary>Normal width and narrower: narrower faces first, then wider; wider than normal: wider first, then narrower.</summary>
    private static int StretchDistance(int wanted, int min, int max)
    {
        if (wanted >= min && wanted <= max)
        {
            return 0;
        }

        if (wanted <= 100)
        {
            return max < wanted ? wanted - max : 1000 + min - wanted;
        }

        return min > wanted ? min - wanted : 1000 + wanted - max;
    }
}
