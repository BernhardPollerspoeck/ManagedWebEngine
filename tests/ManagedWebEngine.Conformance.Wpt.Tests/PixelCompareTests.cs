using ManagedWebEngine.Conformance.Wpt;

namespace ManagedWebEngine.Conformance.Wpt.Tests;

public sealed class PixelCompareTests
{
    [Fact]
    public void Identical_buffers_have_no_difference()
    {
        byte[] pixels = [1, 2, 3, 255, 4, 5, 6, 255];
        Assert.Equal(new PixelDifference(0, 0), PixelCompare.Compare(pixels, pixels));
    }

    [Fact]
    public void The_largest_colour_channel_difference_and_the_differing_pixels_are_counted()
    {
        byte[] a = [10, 10, 10, 255, 0, 0, 0, 255, 50, 50, 50, 255];
        byte[] b = [13, 10, 10, 255, 0, 0, 0, 255, 50, 41, 50, 255];
        Assert.Equal(new PixelDifference(9, 2), PixelCompare.Compare(a, b));
    }

    [Fact]
    public void Alpha_is_not_compared()
    {
        Assert.Equal(new PixelDifference(0, 0), PixelCompare.Compare([1, 2, 3, 255], [1, 2, 3, 0]));
    }
}
