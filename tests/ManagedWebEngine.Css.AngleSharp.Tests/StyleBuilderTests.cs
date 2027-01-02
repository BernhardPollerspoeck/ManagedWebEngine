using System.Reflection;
using ManagedWebEngine.Css;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp.Tests;

/// <summary>The builder the style computer collects a style in (#1618) has every property of the record and loses none.</summary>
public sealed class StyleBuilderTests
{
    private const string ManyValues = "display: flex; position: relative; color: rgb(10, 20, 30); font-size: 20px; font-weight: 700; "
        + "font-family: serif; line-height: 2; text-align: center; margin: 1px 2px 3px 4px; padding: 5px; border: 2px solid blue; "
        + "background-color: yellow; box-shadow: 1px 1px red; text-shadow: 2px 2px green; transform: rotate(10deg); opacity: 0.5; "
        + "transition-property: opacity; transition-duration: 1s; animation-name: spin; counter-reset: c 2; quotes: '<' '>'; "
        + "list-style-type: square; visibility: hidden; cursor: pointer; white-space: pre; letter-spacing: 1px; --x: 1; "
        + "container-type: inline-size; container-name: card; filter: blur(2px); grid-template-columns: 1fr 2fr; z-index: 3";

    // Every property ComputedStyle.InheritFrom copies, each away from its initial value.
    private const string InheritedValues = "visibility: hidden; font-family: serif; font-size: 20px; font-weight: 700; font-style: italic; "
        + "font-stretch: condensed; font-variant-caps: small-caps; font-variant-numeric: tabular-nums; font-variant-ligatures: none; "
        + "font-feature-settings: 'liga' 0; font-kerning: none; line-height: 2; color: red; text-align: center; text-transform: uppercase; "
        + "text-indent: 5px; white-space-collapse: preserve; text-wrap-mode: nowrap; word-break: break-all; overflow-wrap: anywhere; "
        + "letter-spacing: 1px; word-spacing: 2px; direction: rtl; writing-mode: vertical-rl; text-orientation: upright; "
        + "list-style-type: square; list-style-position: inside; list-style-image: url(dot.png); quotes: '<' '>'; "
        + "border-collapse: collapse; border-spacing: 3px 4px; caption-side: bottom; empty-cells: hide; text-shadow: 1px 1px red; "
        + "--x: 1; cursor: pointer; user-select: none; pointer-events: none; fill: red; stroke: blue; stroke-width: 3; "
        + "stroke-linecap: round; stroke-linejoin: round; stroke-dasharray: 1 2; fill-opacity: 0.5; stroke-opacity: 0.5; fill-rule: evenodd";

    // The number of properties ComputedStyle.InheritFrom copies: a new inherited property needs a value in InheritedValues.
    private const int InheritedCount = 48;

    [Fact]
    public void Has_every_init_property_of_the_record_with_its_type()
    {
        var builder = typeof(StyleBuilder).GetProperties(BindingFlags.Public | BindingFlags.Instance).ToDictionary(p => p.Name);
        var initProperties = InitProperties().ToList();
        var missing = initProperties
            .Where(p => !builder.TryGetValue(p.Name, out var own) || own.PropertyType != p.PropertyType || own.SetMethod is null)
            .Select(p => p.Name)
            .ToList();

        Assert.True(initProperties.Count > 150, $"{initProperties.Count} init properties found");
        Assert.Empty(missing);
    }

    [Theory]
    [InlineData(ManyValues)]
    [InlineData(InheritedValues)]
    public void Builds_the_style_it_loaded(string declarations)
    {
        var style = StyledDocument.Declarations(declarations);

        Assert.Equal(style, new StyleBuilder().Load(style).Build());
    }

    [Fact]
    public void Inherits_every_inherited_property_as_the_record_does()
    {
        var parent = StyledDocument.Declarations(InheritedValues);
        var inherited = ComputedStyle.InheritFrom(parent);

        // The fixture reaches every property InheritFrom copies: each of them differs from its initial value.
        var changed = InitProperties().Count(p => !Equals(p.GetValue(inherited), p.GetValue(ComputedStyle.Initial)));
        Assert.Equal(InheritedCount, changed);
        Assert.Equal(inherited, new StyleBuilder().Inherit(parent).Build());
    }

    [Fact]
    public void Currentcolor_in_list_style_image_is_the_elements_color_wherever_color_is_declared()
    {
        var style = StyledDocument.Declarations("list-style-image: linear-gradient(currentcolor, currentcolor); color: rgb(0, 128, 0)");

        Assert.All(Assert.IsType<Gradient>(style.ListStyleImage).Stops, stop => Assert.Equal(new Color(0, 128, 0, 255), stop.Color));
    }

    private static IEnumerable<PropertyInfo> InitProperties() =>
        typeof(ComputedStyle).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.SetMethod is { } set && set.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(System.Runtime.CompilerServices.IsExternalInit)));
}
