using ManagedWebEngine.Conformance.Wpt;

namespace ManagedWebEngine.Conformance.Wpt.Tests;

public sealed class ReftestPageTests
{
    [Fact]
    public void Match_and_mismatch_links_are_read_in_any_attribute_order_and_quoting()
    {
        var page = ReftestPage.Parse("""
            <!DOCTYPE html>
            <link rel="help" href="https://drafts.csswg.org/">
            <link rel="match" href="a-ref.html">
            <LINK href='b-notref.html' REL=mismatch>
            <link rel=stylesheet href=style.css>
            """);

        Assert.Equal([new ReferenceLink(Relation.Match, "a-ref.html"), new ReferenceLink(Relation.Mismatch, "b-notref.html")], page.References);
        Assert.True(page.IsReftest);
        Assert.False(page.NeedsJavaScript);
    }

    [Fact]
    public void A_page_without_reference_links_is_no_reftest()
    {
        Assert.False(ReftestPage.Parse("<p>reference</p>").IsReftest);
    }

    [Fact]
    public void Fuzzy_metas_are_read_and_chosen_per_reference()
    {
        var page = ReftestPage.Parse("""
            <link rel="match" href="a-ref.html"><link rel="match" href="b-ref.html">
            <meta name="fuzzy" content="b-ref.html:0-5;0-50">
            <meta content="maxDifference=0-1;totalPixels=0-10" name=fuzzy>
            """);

        Assert.Equal(new Fuzzy("b-ref.html", 0, 5, 0, 50), page.FuzzyFor("b-ref.html"));
        Assert.Equal(new Fuzzy(null, 0, 1, 0, 10), page.FuzzyFor("a-ref.html"));
    }

    [Fact]
    public void Without_fuzzy_meta_the_comparison_is_exact()
    {
        Assert.Null(ReftestPage.Parse("<link rel=match href=a-ref.html>").FuzzyFor("a-ref.html"));
    }

    [Theory]
    [InlineData("<script>document.title = 'x';</script>")]
    [InlineData("<SCRIPT src=\"/common/reftest-wait.js\"></SCRIPT>")]
    [InlineData("<script src=\"/resources/testharness.js\"></script>")]
    public void Scripts_and_testharness_need_javascript(string markup)
    {
        Assert.True(ReftestPage.Parse("<link rel=match href=a-ref.html>" + markup).NeedsJavaScript);
    }
}
