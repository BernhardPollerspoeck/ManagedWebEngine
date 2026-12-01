using ManagedWebEngine.Text;

namespace ManagedWebEngine.Contracts.Tests.Text;

/// <summary>The contract of <see cref="ITextShaper"/>: properties every shaper has, whatever its fonts.</summary>
public abstract class TextShaperContract
{
    protected abstract ITextShaper CreateShaper();

    private static ShapeOptions Options => new(new FontQuery(["sans-serif"], 400, FontSlant.Upright), 16, TextDirection.Ltr);

    [Fact]
    public void Width_is_the_sum_of_the_run_widths_and_advances()
    {
        var shaped = CreateShaper().Shape("Hello world", Options);

        Assert.NotEmpty(shaped.Runs);
        Assert.Equal(shaped.Width, shaped.Runs.Sum(r => r.Width), 3);
        Assert.All(shaped.Runs, run => Assert.Equal(run.Width, run.Advances.Sum(), 3));
    }

    [Fact]
    public void Runs_cover_the_text_and_clusters_point_into_it()
    {
        const string text = "Hello world";
        var shaped = CreateShaper().Shape(text, Options);

        Assert.Equal(text.Length, shaped.Runs.Sum(r => r.TextLength));
        Assert.All(shaped.Runs, run =>
        {
            Assert.Equal(run.GlyphIds.Length, run.Advances.Length);
            Assert.Equal(run.GlyphIds.Length, run.Clusters.Length);
            Assert.All(run.Clusters, cluster => Assert.InRange(cluster, 0, text.Length - 1));
        });
    }

    [Fact]
    public void Empty_text_has_zero_width()
    {
        Assert.Equal(0, CreateShaper().Shape([], Options).Width);
    }
}

public sealed class FixedAdvanceShaperContract : TextShaperContract
{
    protected override ITextShaper CreateShaper() => new TestDoubles.FixedAdvanceShaper(new TestDoubles.FixedAdvanceFontSystem());
}

/// <summary>HarfBuzz with the embedded fonts only, so the result does not depend on the installed fonts.</summary>
public sealed class HarfBuzzTextShaperContract : TextShaperContract
{
    protected override ITextShaper CreateShaper() =>
        new ManagedWebEngine.Text.HarfBuzz.HarfBuzzTextShaper(new ManagedWebEngine.Text.HarfBuzz.HarfBuzzFontSystem(useSystemFonts: false));
}
