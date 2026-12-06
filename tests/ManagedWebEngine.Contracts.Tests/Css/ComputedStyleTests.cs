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
    public void Pointer_events_is_inherited_with_auto_as_initial_value()
    {
        var child = ComputedStyle.InheritFrom(ComputedStyle.Initial with { PointerEvents = PointerEvents.None });

        Assert.Equal(PointerEvents.None, child.PointerEvents);
        Assert.True(ComputedStyle.IsInherited(PropertyId.PointerEvents));
        Assert.Equal(PointerEvents.Auto, ComputedStyle.Initial.PointerEvents);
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

    [Fact]
    public void Resolve_takes_percentages_and_calc_expressions_of_the_basis()
    {
        var calc = new CalcSum(new CalcPercentage(100), new CalcLength(-32, LengthUnit.Px));

        Assert.Equal(10, new LengthPercentage(10, false).Resolve(500));
        Assert.Equal(50, new LengthPercentage(10, true).Resolve(500));
        Assert.Equal(468, new LengthPercentage(0, true) { Calc = calc }.Resolve(500));
        Assert.Equal(468, new LengthPercentageAuto(0, LengthKind.Percentage) { Calc = calc }.Resolve(500));
        Assert.Equal(0, new LengthPercentageAuto(0, LengthKind.Auto).Resolve(500));
        Assert.Equal(400, new MaxSize(80, LengthKind.Percentage).Resolve(500));
        Assert.Equal(0, new MaxSize(0, LengthKind.None).Resolve(500));
    }

    [Fact]
    public void Min_max_and_clamp_resolve_against_the_basis()
    {
        // min(600px, 100%) and clamp(16px, 2.5%, 32px)
        var min = new MaxSize(0, LengthKind.Percentage) { Calc = new CalcMin(new CalcLength(600, LengthUnit.Px), new CalcPercentage(100)) };
        var clamp = new CalcMax(new CalcLength(16, LengthUnit.Px), new CalcMin(new CalcPercentage(2.5f), new CalcLength(32, LengthUnit.Px)));

        Assert.Equal(400, min.Resolve(400));
        Assert.Equal(600, min.Resolve(1000));
        Assert.Equal(16, clamp.Resolve(400));
        Assert.Equal(25, clamp.Resolve(1000));
        Assert.Equal(32, clamp.Resolve(2000));
    }

    [Fact]
    public void Lengths_with_equal_calc_expressions_are_equal()
    {
        var a = new LengthPercentage(0, true) { Calc = new CalcSum(new CalcPercentage(50), new CalcLength(4, LengthUnit.Px)) };
        var b = new LengthPercentage(0, true) { Calc = new CalcSum(new CalcPercentage(50), new CalcLength(4, LengthUnit.Px)) };

        Assert.Equal(a, b);
        Assert.NotEqual(a, new LengthPercentage(0, true));
        Assert.Throws<InvalidOperationException>(() => new CalcLength(1, LengthUnit.Em).Resolve(100));
    }

    [Theory]
    [InlineData(WritingMode.HorizontalTb, Direction.Ltr, PhysicalSide.Top, PhysicalSide.Bottom, PhysicalSide.Left, PhysicalSide.Right)]
    [InlineData(WritingMode.HorizontalTb, Direction.Rtl, PhysicalSide.Top, PhysicalSide.Bottom, PhysicalSide.Right, PhysicalSide.Left)]
    [InlineData(WritingMode.VerticalRl, Direction.Ltr, PhysicalSide.Right, PhysicalSide.Left, PhysicalSide.Top, PhysicalSide.Bottom)]
    [InlineData(WritingMode.VerticalRl, Direction.Rtl, PhysicalSide.Right, PhysicalSide.Left, PhysicalSide.Bottom, PhysicalSide.Top)]
    [InlineData(WritingMode.VerticalLr, Direction.Ltr, PhysicalSide.Left, PhysicalSide.Right, PhysicalSide.Top, PhysicalSide.Bottom)]
    [InlineData(WritingMode.SidewaysLr, Direction.Ltr, PhysicalSide.Left, PhysicalSide.Right, PhysicalSide.Bottom, PhysicalSide.Top)]
    public void Logical_sides_map_to_physical_sides_by_writing_mode_and_direction(WritingMode mode, Direction direction,
        PhysicalSide blockStart, PhysicalSide blockEnd, PhysicalSide inlineStart, PhysicalSide inlineEnd)
    {
        Assert.Equal(blockStart, WritingModes.Physical(LogicalSide.BlockStart, mode, direction));
        Assert.Equal(blockEnd, WritingModes.Physical(LogicalSide.BlockEnd, mode, direction));
        Assert.Equal(inlineStart, WritingModes.Physical(LogicalSide.InlineStart, mode, direction));
        Assert.Equal(inlineEnd, WritingModes.Physical(LogicalSide.InlineEnd, mode, direction));
    }

    [Fact]
    public void Flow_relative_properties_map_to_physical_ones_and_writing_mode_is_inherited()
    {
        Assert.Equal(PropertyId.Height, WritingModes.Physical(PropertyId.InlineSize, WritingMode.VerticalRl, Direction.Ltr));
        Assert.Equal(PropertyId.Width, WritingModes.Physical(PropertyId.InlineSize, WritingMode.HorizontalTb, Direction.Ltr));
        Assert.Equal(PropertyId.MarginRight, WritingModes.Physical(PropertyId.MarginBlockStart, WritingMode.VerticalRl, Direction.Ltr));
        Assert.Equal(PropertyId.Color, WritingModes.Physical(PropertyId.Color, WritingMode.VerticalRl, Direction.Ltr));
        Assert.True(WritingModes.IsLogical(PropertyId.MaxBlockSize));
        Assert.False(WritingModes.IsLogical(PropertyId.WritingMode));
        Assert.True(ComputedStyle.IsInherited(PropertyId.WritingMode));
        var parent = ComputedStyle.Initial with { WritingMode = WritingMode.VerticalRl, TextOrientation = TextOrientation.Upright };
        Assert.Equal(WritingMode.VerticalRl, ComputedStyle.InheritFrom(parent).WritingMode);
        Assert.Equal(TextOrientation.Upright, ComputedStyle.InheritFrom(parent).TextOrientation);
        Assert.True(parent.IsVerticalWritingMode);
    }
}
