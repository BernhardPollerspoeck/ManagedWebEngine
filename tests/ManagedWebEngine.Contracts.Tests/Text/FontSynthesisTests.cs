using ManagedWebEngine.Text;

namespace ManagedWebEngine.Contracts.Tests.Text;

/// <summary><see cref="FontFace.SynthesisFor"/>: what a renderer fakes when a face stands for a query (font-synthesis: auto).</summary>
public sealed class FontSynthesisTests
{
    [Theory]
    [InlineData(400, FontSlant.Upright, 700, FontSlant.Upright, FontSynthesis.Bold)]
    [InlineData(400, FontSlant.Upright, 600, FontSlant.Upright, FontSynthesis.Bold)]
    [InlineData(400, FontSlant.Upright, 500, FontSlant.Upright, FontSynthesis.None)]
    [InlineData(700, FontSlant.Upright, 900, FontSlant.Upright, FontSynthesis.None)]
    [InlineData(400, FontSlant.Upright, 400, FontSlant.Italic, FontSynthesis.Oblique)]
    [InlineData(400, FontSlant.Upright, 400, FontSlant.Oblique, FontSynthesis.Oblique)]
    [InlineData(400, FontSlant.Italic, 400, FontSlant.Oblique, FontSynthesis.None)]
    [InlineData(400, FontSlant.Italic, 400, FontSlant.Upright, FontSynthesis.None)]
    [InlineData(300, FontSlant.Upright, 800, FontSlant.Italic, FontSynthesis.Bold | FontSynthesis.Oblique)]
    public void Synthesis_follows_the_face_and_the_query(int faceWeight, FontSlant faceSlant, int weight, FontSlant slant, FontSynthesis expected)
    {
        var face = new FontFace(new FontFaceId(1), "Test", faceWeight, faceSlant, new byte[] { 1 }, 0, 1000, default);

        Assert.Equal(expected, face.SynthesisFor(new FontQuery(["Test"], weight, slant)));
    }

    [Fact]
    public void A_face_is_normal_width_unless_its_font_system_says_otherwise()
    {
        var face = new FontFace(new FontFaceId(1), "Test", 400, FontSlant.Upright, new byte[] { 1 }, 0, 1000, default);

        Assert.Equal(100, face.Stretch);
        Assert.Equal(75, new FontFace(new FontFaceId(2), "Test", 400, FontSlant.Upright, new byte[] { 1 }, 0, 1000, default) { Stretch = 75 }.Stretch);
    }
}
