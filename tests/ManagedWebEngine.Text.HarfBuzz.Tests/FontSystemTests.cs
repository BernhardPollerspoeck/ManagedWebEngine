using System.Reflection;
using ManagedWebEngine.Text;
using ManagedWebEngine.Text.HarfBuzz;

namespace ManagedWebEngine.Text.HarfBuzz.Tests;

/// <summary>Font lookup, fallback, loading and metrics with the embedded fonts only.</summary>
public sealed class FontSystemTests : IDisposable
{
    private readonly HarfBuzzFontSystem _fonts = new(useSystemFonts: false);

    private static FontQuery Query(string family, int weight = 400, FontSlant slant = FontSlant.Upright) => new([family], weight, slant);

    [Theory]
    [InlineData("sans-serif", HarfBuzzFontSystem.DefaultFamily)]
    [InlineData("serif", HarfBuzzFontSystem.DefaultFamily)]
    [InlineData("monospace", HarfBuzzFontSystem.MonospaceFamily)]
    [InlineData("system-ui", HarfBuzzFontSystem.DefaultFamily)]
    [InlineData("No Such Font", HarfBuzzFontSystem.DefaultFamily)]
    [InlineData("noto sans mono", HarfBuzzFontSystem.MonospaceFamily)]
    public void Generic_and_unknown_families_resolve_to_the_embedded_fonts(string family, string expected)
    {
        Assert.Equal(expected, _fonts.Match(Query(family)).FamilyName);
    }

    [Fact]
    public void The_family_list_is_walked_in_order()
    {
        var face = _fonts.Match(new FontQuery(["No Such Font", "monospace", "sans-serif"], 400, FontSlant.Upright));

        Assert.Equal(HarfBuzzFontSystem.MonospaceFamily, face.FamilyName);
    }

    [Theory]
    [InlineData(100, 400)]
    [InlineData(400, 400)]
    [InlineData(500, 400)]
    [InlineData(600, 700)]
    [InlineData(700, 700)]
    [InlineData(900, 700)]
    public void Weight_picks_the_closest_face_by_the_css_rules(int weight, int expected)
    {
        Assert.Equal(expected, _fonts.Match(Query("sans-serif", weight)).Weight);
    }

    [Fact]
    public void Italic_without_an_italic_face_uses_the_upright_face()
    {
        var face = _fonts.Match(Query("sans-serif", 400, FontSlant.Italic));

        Assert.Equal(FontSlant.Upright, face.Slant);
        Assert.Equal(HarfBuzzFontSystem.DefaultFamily, face.FamilyName);
    }

    [Fact]
    public void Fallback_for_a_code_point_finds_a_face_that_has_the_glyph()
    {
        var sans = Query("sans-serif");

        Assert.Equal(HarfBuzzFontSystem.DefaultFamily, _fonts.MatchForCodePoint('a', sans, "en")!.FamilyName);
        Assert.Equal(HarfBuzzFontSystem.MonospaceFamily, _fonts.MatchForCodePoint(0x2500, sans, "en")!.FamilyName);
        Assert.Null(_fonts.MatchForCodePoint(0x4E00, sans, "zh"));
    }

    [Fact]
    public void Metrics_come_from_the_font_tables_scaled_to_the_size()
    {
        // Noto Sans, 1000 units per em: hhea ascender 1069, descender -293, line gap 0; OS/2 x-height 536, cap height 714;
        // post underline position -100, thickness 50.
        var metrics = _fonts.Match(Query("sans-serif")).GetMetrics(16);

        Assert.Equal(17.104f, metrics.Ascent, 3);
        Assert.Equal(4.688f, metrics.Descent, 3);
        Assert.Equal(0f, metrics.LineGap, 3);
        Assert.Equal(8.576f, metrics.XHeight, 3);
        Assert.Equal(11.424f, metrics.CapHeight, 3);
        Assert.Equal(-1.6f, metrics.UnderlineOffset, 3);
        Assert.Equal(0.8f, metrics.UnderlineThickness, 3);
    }

    [Fact]
    public void Get_returns_the_face_of_an_id()
    {
        var face = _fonts.Match(Query("monospace"));

        Assert.Same(face, _fonts.Get(face.Id));
        Assert.Throws<ArgumentOutOfRangeException>(() => _fonts.Get(new FontFaceId(9999)));
    }

    [Fact]
    public void A_loaded_font_reads_its_name_style_and_metrics_and_is_matched_first()
    {
        var bytes = _fonts.Match(Query("sans-serif", 700)).Data;

        var loaded = _fonts.Load(bytes);

        Assert.Equal(HarfBuzzFontSystem.DefaultFamily, loaded.FamilyName);
        Assert.Equal(700, loaded.Weight);
        Assert.Equal(FontSlant.Upright, loaded.Slant);
        Assert.Equal(1000, loaded.UnitsPerEm);
        Assert.Equal(loaded.Id, _fonts.Match(Query(HarfBuzzFontSystem.DefaultFamily, 700)).Id);
    }

    [Fact]
    public void Generic_families_map_to_the_given_font_files()
    {
        var mono = Path.GetTempFileName();
        var bold = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(mono, _fonts.Match(Query("monospace")).Data.ToArray());
            File.WriteAllBytes(bold, _fonts.Match(Query("sans-serif", 700)).Data.ToArray());
            var files = new Dictionary<string, IReadOnlyList<string>> { ["serif"] = [mono], ["sans-serif"] = [bold] };
            using var fonts = new HarfBuzzFontSystem(useSystemFonts: false, files);

            var serif = fonts.Match(Query("serif"));
            var unknown = fonts.Match(Query("No Such Font"));

            Assert.Equal(HarfBuzzFontSystem.MonospaceFamily, serif.FamilyName);
            // The given file, not the embedded monospace face (ids are given in the same order in every instance).
            Assert.NotEqual(_fonts.Match(Query("monospace")).Id, serif.Id);
            Assert.Equal(700, unknown.Weight);
            Assert.Equal(fonts.Match(Query("sans-serif", 100)).Id, unknown.Id);
        }
        finally
        {
            File.Delete(mono);
            File.Delete(bold);
        }
    }

    [Fact]
    public void A_given_file_that_is_no_font_throws_a_font_load_exception()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "no font");
            var files = new Dictionary<string, IReadOnlyList<string>> { ["serif"] = [path] };

            Assert.Throws<FontLoadException>(() => new HarfBuzzFontSystem(useSystemFonts: false, files));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Fallback_results_are_cached_and_a_loaded_font_takes_part_in_later_fallbacks()
    {
        var sans = Query("sans-serif");
        var embedded = _fonts.MatchForCodePoint(0x2500, sans, null);
        Assert.Same(embedded, _fonts.MatchForCodePoint(0x2500, sans, null));

        var loaded = _fonts.Load(embedded!.Data);

        Assert.Same(loaded, _fonts.MatchForCodePoint(0x2500, sans, null));
    }

    [Fact]
    public void A_broken_font_file_throws_a_font_load_exception()
    {
        Assert.Throws<FontLoadException>(() => _fonts.Load(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }));
        Assert.Throws<FontLoadException>(() => _fonts.Load(ReadOnlyMemory<byte>.Empty));
    }

    [Fact]
    public void With_system_fonts_a_match_is_always_found()
    {
        // Whatever is installed (or nothing, or no fontconfig): Match never fails and the face is shapeable.
        using var fonts = new HarfBuzzFontSystem();
        using var shaper = new HarfBuzzTextShaper(fonts);

        var face = fonts.Match(Query("sans-serif"));
        var shaped = shaper.Shape("Hello", new ShapeOptions(Query("sans-serif"), 16, TextDirection.Ltr));

        Assert.False(string.IsNullOrEmpty(face.FamilyName));
        Assert.True(shaped.Width > 0);
    }

    [Fact]
    public void No_harfbuzz_or_skia_type_appears_in_a_public_signature()
    {
        var violations = new List<string>();
        const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        foreach (var type in typeof(HarfBuzzFontSystem).Assembly.GetExportedTypes())
        {
            var used = new List<Type?> { type.BaseType };
            used.AddRange(type.GetInterfaces());
            foreach (var member in type.GetMembers(flags))
            {
                switch (member)
                {
                    case FieldInfo field:
                        used.Add(field.FieldType);
                        break;
                    case PropertyInfo property:
                        used.Add(property.PropertyType);
                        break;
                    case MethodBase method:
                        used.Add((method as MethodInfo)?.ReturnType);
                        used.AddRange(method.GetParameters().Select(p => p.ParameterType));
                        break;
                }
            }

            violations.AddRange(used.SelectMany(Flatten)
                .Where(t => t.Namespace is { } ns && (ns.StartsWith("HarfBuzzSharp", StringComparison.Ordinal) || ns.StartsWith("SkiaSharp", StringComparison.Ordinal)))
                .Select(t => $"{type}: {t}"));
        }

        Assert.Empty(violations);
    }

    private static IEnumerable<Type> Flatten(Type? type)
    {
        if (type is null)
        {
            yield break;
        }

        if (type.HasElementType)
        {
            foreach (var inner in Flatten(type.GetElementType()))
            {
                yield return inner;
            }

            yield break;
        }

        yield return type;
        if (type.IsGenericType)
        {
            foreach (var inner in type.GetGenericArguments().SelectMany(Flatten))
            {
                yield return inner;
            }
        }
    }

    public void Dispose() => _fonts.Dispose();
}
