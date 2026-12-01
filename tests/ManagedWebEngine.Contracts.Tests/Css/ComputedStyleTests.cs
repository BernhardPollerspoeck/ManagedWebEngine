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
    public void Cursor_is_inherited_and_outline_is_not()
    {
        var parent = ComputedStyle.Initial with
        {
            Cursor = Cursor.Wait, OutlineStyle = OutlineStyle.Solid, OutlineWidth = 2, OutlineOffset = 1, OutlineColor = new(255, 0, 0, 255),
        };

        var child = ComputedStyle.InheritFrom(parent);

        Assert.Equal(Cursor.Wait, child.Cursor);
        Assert.Equal((OutlineStyle.None, 0f, 0f), (child.OutlineStyle, child.OutlineWidth, child.OutlineOffset));
        Assert.True(ComputedStyle.IsInherited(PropertyId.Cursor));
        Assert.All(new[] { PropertyId.OutlineWidth, PropertyId.OutlineStyle, PropertyId.OutlineColor, PropertyId.OutlineOffset },
            property => Assert.False(ComputedStyle.IsInherited(property)));
        Assert.Equal(Cursor.Auto, ComputedStyle.Initial.Cursor);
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
