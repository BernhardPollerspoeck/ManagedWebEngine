using ManagedWebEngine.Conformance.Wpt;

namespace ManagedWebEngine.Conformance.Wpt.Tests;

public sealed class AcidTests
{
    [Fact]
    public void Identical_renderings_pass()
    {
        Assert.Equal("Acid2: passed.", Acid.Line(AcidTest.Acid2, new PixelDifference(0, 0), null));
        Assert.Equal("Acid1: passed.", Acid.Line(AcidTest.Acid1, new PixelDifference(0, 0), null));
    }

    [Fact]
    public void Differing_renderings_fail_with_the_number_of_differing_pixels()
    {
        Assert.Equal("Acid2: failed (1234 differing pixels).", Acid.Line(AcidTest.Acid2, new PixelDifference(255, 1234), null));
        Assert.Equal("Acid1: failed (56789 differing pixels).", Acid.Line(AcidTest.Acid1, new PixelDifference(255, 56789), null));
    }

    [Fact]
    public void Renderings_of_different_sizes_fail()
    {
        Assert.Equal("Acid2: failed (the test and the reference differ in size).",
            Acid.Line(AcidTest.Acid2, new PixelDifference(255, int.MaxValue), null));
    }

    [Fact]
    public void A_page_that_did_not_render_fails_with_the_reason()
    {
        Assert.Equal("Acid2: failed (the test did not render: no frame within 30 s).",
            Acid.Line(AcidTest.Acid2, null, "the test did not render: no frame within 30 s"));
        Assert.Equal("Acid1: failed (the reference did not render: no frame within 30 s).",
            Acid.Line(AcidTest.Acid1, null, "the reference did not render: no frame within 30 s"));
    }

    [Fact]
    public void Each_acid_test_has_its_own_page_id_and_screenshots()
    {
        Assert.Equal("test5526c.htm", AcidTest.Acid1.TestPage);
        Assert.Equal("test.html#top", AcidTest.Acid2.TestPage);
        Assert.Equal(("acid1-test.png", "acid1-reference.png"), (AcidTest.Acid1.TestPng, AcidTest.Acid1.ReferencePng));
        Assert.Equal(("acid2-test.png", "acid2-reference.png"), (AcidTest.Acid2.TestPng, AcidTest.Acid2.ReferencePng));
    }
}
