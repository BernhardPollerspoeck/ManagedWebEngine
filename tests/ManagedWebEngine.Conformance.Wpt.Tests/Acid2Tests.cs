using ManagedWebEngine.Conformance.Wpt;

namespace ManagedWebEngine.Conformance.Wpt.Tests;

public sealed class Acid2Tests
{
    [Fact]
    public void Identical_renderings_pass()
    {
        Assert.Equal("Acid2: passed.", Acid2.Line(new PixelDifference(0, 0), null));
    }

    [Fact]
    public void Differing_renderings_fail_with_the_number_of_differing_pixels()
    {
        Assert.Equal("Acid2: failed (1234 differing pixels).", Acid2.Line(new PixelDifference(255, 1234), null));
    }

    [Fact]
    public void Renderings_of_different_sizes_fail()
    {
        Assert.Equal("Acid2: failed (the test and the reference differ in size).", Acid2.Line(new PixelDifference(255, int.MaxValue), null));
    }

    [Fact]
    public void A_page_that_did_not_render_fails_with_the_reason()
    {
        Assert.Equal("Acid2: failed (the test did not render: no frame within 30 s).",
            Acid2.Line(null, "the test did not render: no frame within 30 s"));
    }
}
