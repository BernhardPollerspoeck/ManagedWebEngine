using ManagedWebEngine.Css;

namespace ManagedWebEngine.Css.AngleSharp.Tests;

public sealed class SizingValueTests
{
    [Fact]
    public void Sizing_keywords_compute_for_width_height_and_min_max()
    {
        var style = StyledDocument.Declarations(
            "width: min-content; height: max-content; min-width: fit-content; max-width: max-content; max-height: fit-content(120px)");

        Assert.Equal(new LengthPercentageAuto(0, LengthKind.MinContent), style.Width);
        Assert.Equal(new LengthPercentageAuto(0, LengthKind.MaxContent), style.Height);
        Assert.Equal(new LengthPercentageAuto(0, LengthKind.FitContent), style.MinWidth);
        Assert.Equal(new MaxSize(0, LengthKind.MaxContent), style.MaxWidth);
        Assert.Equal(new MaxSize(120, LengthKind.FitContentLength), style.MaxHeight);
    }

    [Fact]
    public void Fit_content_function_resolves_its_length()
    {
        Assert.Equal(new LengthPercentageAuto(32, LengthKind.FitContentLength), StyledDocument.Declarations("width: fit-content(2em)").Width);
    }

    [Fact]
    public void Sizing_keywords_are_not_margins()
    {
        Assert.Equal(new LengthPercentageAuto(0, LengthKind.Length), StyledDocument.Declarations("margin-left: min-content").MarginLeft);
    }

    [Theory]
    [InlineData("16 / 9", 16f / 9, false)]
    [InlineData("2", 2f, false)]
    [InlineData("auto 4/3", 4f / 3, true)]
    [InlineData("auto", 0f, false)]
    [InlineData("0 / 1", 0f, false)]
    public void Aspect_ratio_computes_to_a_ratio(string text, float ratio, bool preferNatural)
    {
        var style = StyledDocument.Declarations("aspect-ratio: " + text);

        Assert.Equal(ratio, style.AspectRatio.Ratio, 4);
        Assert.Equal(preferNatural, style.AspectRatio.PreferNatural);
    }

    [Theory]
    [InlineData("left top", 0f, true, 0f, true)]
    [InlineData("right bottom", 100f, true, 100f, true)]
    [InlineData("top right", 100f, true, 0f, true)]
    [InlineData("20% 10px", 20f, true, 10f, false)]
    [InlineData("right", 100f, true, 50f, true)]
    [InlineData("top", 50f, true, 0f, true)]
    [InlineData("8px", 8f, false, 50f, true)]
    public void Object_position_computes_to_x_and_y(string text, float x, bool xPercent, float y, bool yPercent)
    {
        var style = StyledDocument.Declarations("object-position: " + text);

        Assert.Equal(new LengthPercentage(x, xPercent), style.ObjectPositionX);
        Assert.Equal(new LengthPercentage(y, yPercent), style.ObjectPositionY);
    }

    [Fact]
    public void Object_position_is_centred_initially()
    {
        var style = StyledDocument.Declarations("color: red");

        Assert.Equal(new LengthPercentage(50, true), style.ObjectPositionX);
        Assert.Equal(new LengthPercentage(50, true), style.ObjectPositionY);
        Assert.Equal(TextOverflow.Clip, style.TextOverflow);
        Assert.Equal(default, style.AspectRatio);
    }

    [Fact]
    public void Text_overflow_ellipsis_and_clip()
    {
        Assert.Equal(TextOverflow.Ellipsis, StyledDocument.Declarations("text-overflow: ellipsis").TextOverflow);
        Assert.Equal(TextOverflow.Clip, StyledDocument.Declarations("text-overflow: clip").TextOverflow);
    }
}
