using ManagedWebEngine.Conformance.Wpt;

namespace ManagedWebEngine.Conformance.Wpt.Tests;

/// <summary>The decision logic on made-up pages: each page "renders" to a colour, and different colours differ.</summary>
public sealed class ReftestJudgeTests
{
    private readonly Dictionary<string, string> _markup = [];
    private readonly Dictionary<string, string> _colour = [];
    private readonly List<(string, string)> _compared = [];

    private void Page(string name, string colour, string markup = "")
    {
        _markup[name] = markup;
        _colour[name] = colour;
    }

    private bool Passes(string name) => ReftestJudge.Passes(name,
        url => ReftestPage.Parse(_markup[url]),
        (_, href) => href,
        (a, b) =>
        {
            _compared.Add((a, b));
            return _colour[a] == _colour[b] ? new PixelDifference(0, 0) : new PixelDifference(_colour[a] == "almost-green" || _colour[b] == "almost-green" ? 2 : 255, 100);
        });

    [Fact]
    public void A_match_passes_when_the_renderings_are_identical()
    {
        Page("test", "green", "<link rel=match href=ref>");
        Page("ref", "green");
        Assert.True(Passes("test"));
    }

    [Fact]
    public void A_match_fails_when_the_renderings_differ()
    {
        Page("test", "red", "<link rel=match href=ref>");
        Page("ref", "green");
        Assert.False(Passes("test"));
    }

    [Fact]
    public void A_mismatch_passes_only_when_the_renderings_differ()
    {
        Page("test", "red", "<link rel=mismatch href=ref>");
        Page("same", "green", "<link rel=mismatch href=ref>");
        Page("ref", "green");
        Assert.True(Passes("test"));
        Assert.False(Passes("same"));
    }

    [Fact]
    public void Fuzzy_allows_small_differences_for_match()
    {
        Page("test", "almost-green", "<link rel=match href=ref><meta name=fuzzy content=\"0-2;0-100\">");
        Page("strict", "almost-green", "<link rel=match href=ref><meta name=fuzzy content=\"0-1;0-100\">");
        Page("ref", "green");
        Assert.True(Passes("test"));
        Assert.False(Passes("strict"));
    }

    [Fact]
    public void Fuzzy_makes_a_mismatch_with_a_small_difference_fail()
    {
        Page("test", "almost-green", "<link rel=mismatch href=ref><meta name=fuzzy content=\"0-2;0-100\">");
        Page("ref", "green");
        Assert.False(Passes("test"));
    }

    [Fact]
    public void One_of_several_match_references_is_enough()
    {
        Page("test", "green", "<link rel=match href=red-ref><link rel=match href=green-ref>");
        Page("red-ref", "red");
        Page("green-ref", "green");
        Assert.True(Passes("test"));
    }

    [Fact]
    public void Every_mismatch_reference_must_differ()
    {
        Page("test", "green", "<link rel=match href=green-ref><link rel=mismatch href=red-ref><link rel=mismatch href=other-green>");
        Page("green-ref", "green");
        Page("red-ref", "red");
        Page("other-green", "green");
        Assert.False(Passes("test"));
    }

    [Fact]
    public void A_reference_chain_passes_when_every_link_holds()
    {
        Page("test", "green", "<link rel=match href=middle>");
        Page("middle", "green", "<link rel=mismatch href=end>");
        Page("end", "red");
        Assert.True(Passes("test"));
        Assert.Contains(("middle", "end"), _compared);
    }

    [Fact]
    public void A_reference_chain_fails_when_a_later_link_fails()
    {
        Page("test", "green", "<link rel=match href=middle>");
        Page("middle", "green", "<link rel=match href=end>");
        Page("end", "red");
        Assert.False(Passes("test"));
    }

    [Fact]
    public void A_failing_chain_lets_another_match_reference_pass()
    {
        Page("test", "green", "<link rel=match href=middle><link rel=match href=plain>");
        Page("middle", "green", "<link rel=match href=end>");
        Page("end", "red");
        Page("plain", "green");
        Assert.True(Passes("test"));
    }

    [Fact]
    public void A_cycle_in_a_chain_ends()
    {
        Page("a", "green", "<link rel=match href=b>");
        Page("b", "green", "<link rel=match href=a>");
        Assert.True(Passes("a"));
    }
}
