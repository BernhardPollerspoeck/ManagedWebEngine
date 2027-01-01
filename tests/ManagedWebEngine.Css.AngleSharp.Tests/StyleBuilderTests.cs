using System.Reflection;
using ManagedWebEngine.Css;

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

    [Fact]
    public void Has_every_init_property_of_the_record_with_its_type()
    {
        var builder = typeof(StyleBuilder).GetProperties(BindingFlags.Public | BindingFlags.Instance).ToDictionary(p => p.Name);
        var initProperties = typeof(ComputedStyle).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.SetMethod is { } set && set.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(System.Runtime.CompilerServices.IsExternalInit)))
            .ToList();
        var missing = initProperties
            .Where(p => !builder.TryGetValue(p.Name, out var own) || own.PropertyType != p.PropertyType || own.SetMethod is null)
            .Select(p => p.Name)
            .ToList();

        Assert.True(initProperties.Count > 150, $"{initProperties.Count} init properties found");
        Assert.Empty(missing);
    }

    [Fact]
    public void Builds_the_style_it_loaded()
    {
        var style = StyledDocument.Declarations(ManyValues);

        Assert.Equal(style, new StyleBuilder().Load(style).Build());
    }

    [Fact]
    public void Inherits_as_the_record_does()
    {
        var parent = StyledDocument.Declarations(ManyValues);

        Assert.Equal(ComputedStyle.InheritFrom(parent), new StyleBuilder().Inherit(parent).Build());
    }
}
