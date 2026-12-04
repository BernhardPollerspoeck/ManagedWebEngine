using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Dom.Tests;

/// <summary>The custom element state of elements (#1244): undefined for valid custom element names and is values.</summary>
public sealed class CustomElementStateTests
{
    [Theory]
    [InlineData("x-item", true)]
    [InlineData("my-élément", true)]
    [InlineData("a-", true)]
    [InlineData("item", false)]
    [InlineData("X-item", false)]
    [InlineData("x-Item", false)]
    [InlineData("1-item", false)]
    [InlineData("font-face", false)]
    [InlineData("annotation-xml", false)]
    [InlineData("x-it em", false)]
    public void Valid_custom_element_names(string name, bool valid) => Assert.Equal(valid, Element.IsValidCustomElementName(name));

    [Fact]
    public void Html_elements_with_a_custom_name_or_an_is_value_start_undefined()
    {
        var document = TestDocuments.Create();

        Assert.Equal(CustomElementState.Undefined, document.CreateElement("x-item").CustomElementState);
        Assert.Equal(CustomElementState.Uncustomized, document.CreateElement("div").CustomElementState);
        Assert.Equal(CustomElementState.Uncustomized, document.CreateElementNS("http://www.w3.org/2000/svg", "x-item").CustomElementState);
        var button = document.CreateElement("button");
        button.IsValue = "fancy-button";
        Assert.Equal(CustomElementState.Undefined, button.CustomElementState);
        Assert.Equal("fancy-button", ((Element)button.CloneNode()).IsValue);
        Assert.Equal(CustomElementState.Undefined, ((Element)button.CloneNode()).CustomElementState);
    }

    [Fact]
    public void A_state_change_marks_the_element_style_dirty()
    {
        var (document, _, _, body) = TestDocuments.CreateHtml();
        var item = (Element)body.AppendChild(document.CreateElement("x-item"));
        item.ClearStyleFlags();

        item.CustomElementState = CustomElementState.Custom;

        Assert.NotEqual(NodeFlags.None, item.Flags & (NodeFlags.StyleDirty | NodeFlags.SubtreeStyleDirty));
    }
}
