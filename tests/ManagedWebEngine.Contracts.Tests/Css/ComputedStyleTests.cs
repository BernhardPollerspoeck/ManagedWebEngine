using ManagedWebEngine.Css;

namespace ManagedWebEngine.Contracts.Tests.Css;

/// <summary>ComputedStyle's shared static code: initial values, inheritance and equality by content.</summary>
public sealed class ComputedStyleTests
{
    [Fact]
    public void InheritFrom_copies_inherited_properties_only()
    {
        var parent = ComputedStyle.Initial with { Color = new(255, 0, 0, 255), FontSize = 20, Width = new(5, LengthKind.Length) };

        var child = ComputedStyle.InheritFrom(parent);

        Assert.Equal(parent.Color, child.Color);
        Assert.Equal(20, child.FontSize);
        Assert.Equal(LengthKind.Auto, child.Width.Kind);
        Assert.True(ComputedStyle.IsInherited(PropertyId.Color));
        Assert.False(ComputedStyle.IsInherited(PropertyId.Width));
    }

    [Fact]
    public void Background_layers_start_with_one_initial_layer_and_compare_by_content()
    {
        Assert.Equal(BackgroundLayer.Initial, Assert.Single(ComputedStyle.Initial.BackgroundLayers));
        Assert.Equal((BackgroundBox.BorderBox, BackgroundBox.PaddingBox), (BackgroundLayer.Initial.Clip, BackgroundLayer.Initial.Origin));

        static Gradient Gradient() => new(GradientKind.Conic, true, [new GradientStop(new(255, 0, 0, 255), new LengthPercentage(25, true))]);
        var a = ComputedStyle.Initial with { BackgroundLayers = [BackgroundLayer.Initial with { Image = Gradient() }, BackgroundLayer.Initial] };
        var b = ComputedStyle.Initial with { BackgroundLayers = [BackgroundLayer.Initial with { Image = Gradient() }, BackgroundLayer.Initial] };

        Assert.Equal(a, b);
        Assert.NotEqual(a, ComputedStyle.Initial);
        Assert.Throws<ArgumentException>(() => ComputedStyle.Initial with { BackgroundLayers = [] });
    }

    [Fact]
    public void CreateAnonymous_sets_the_display()
    {
        var block = new Display(DisplayOutside.Block, DisplayInside.Flow, false);

        Assert.Equal(block, ComputedStyle.CreateAnonymous(ComputedStyle.Initial, block).Display);
        Assert.Equal(DisplayOutside.Inline, ComputedStyle.Initial.Display.Outside);
    }

    [Fact]
    public void Styles_with_equal_font_family_lists_are_equal()
    {
        var a = ComputedStyle.Initial with { FontFamily = ["Arial", "sans-serif"] };
        var b = ComputedStyle.Initial with { FontFamily = new List<string> { "Arial", "sans-serif" } };

        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, ComputedStyle.Initial);
    }
}
