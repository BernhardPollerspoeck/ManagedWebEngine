using ManagedWebEngine.Css;

namespace ManagedWebEngine.Css.AngleSharp.Tests;

public sealed class UserSelectTests
{
    [Theory]
    [InlineData("user-select: none", UserSelect.None)]
    [InlineData("user-select: text", UserSelect.Text)]
    [InlineData("user-select: all", UserSelect.All)]
    [InlineData("user-select: auto", UserSelect.Auto)]
    [InlineData("", UserSelect.Auto)]
    public void User_select_keywords_compute(string declarations, UserSelect expected)
    {
        Assert.Equal(expected, StyledDocument.Declarations(declarations).UserSelect);
    }

    [Fact]
    public void User_select_is_inherited_and_a_descendant_can_turn_it_back_on()
    {
        var page = new StyledDocument();
        var outer = page.Add("div", ("id", "outer"));
        var inner = page.Add(outer, "span");
        var back = page.Add(outer, "em");
        page.Style("#outer { user-select: none } em { user-select: text }");

        Assert.Equal(UserSelect.None, StyledDocument.Of(inner).UserSelect);
        Assert.Equal(UserSelect.Text, StyledDocument.Of(back).UserSelect);
        Assert.Equal(UserSelect.None, ComputedStyle.InheritFrom(StyledDocument.Of(outer)).UserSelect);
    }
}
