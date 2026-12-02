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
    public void Custom_properties_are_empty_inherited_and_compared_by_content()
    {
        var parent = ComputedStyle.Initial with { CustomProperties = new Dictionary<string, string> { ["--a"] = "1px", ["--b"] = "red" } };
        var same = ComputedStyle.Initial with { CustomProperties = new Dictionary<string, string> { ["--b"] = "red", ["--a"] = "1px" } };

        Assert.Empty(ComputedStyle.Initial.CustomProperties);
        Assert.Same(parent.CustomProperties, ComputedStyle.InheritFrom(parent).CustomProperties);
        Assert.Same(parent.CustomProperties, ComputedStyle.CreateAnonymous(parent, ComputedStyle.Initial.Display).CustomProperties);
        Assert.Equal(parent, same);
        Assert.Equal(parent.GetHashCode(), same.GetHashCode());
        Assert.NotEqual(parent, ComputedStyle.Initial with { CustomProperties = new Dictionary<string, string> { ["--a"] = "2px", ["--b"] = "red" } });
        Assert.NotEqual(parent, ComputedStyle.Initial);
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
