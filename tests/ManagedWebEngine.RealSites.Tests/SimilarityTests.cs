namespace ManagedWebEngine.RealSites.Tests;

public class SimilarityTests
{
    private static byte[] Image(int width, int height, Func<int, int, (byte R, byte G, byte B)> color)
    {
        var rgba = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var (r, g, b) = color(x, y);
                var i = ((y * width) + x) * 4;
                (rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]) = (r, g, b, 255);
            }
        }

        return rgba;
    }

    [Fact]
    public void The_same_image_is_fully_similar()
    {
        var image = Image(64, 48, (x, y) => ((byte)(x * 3), (byte)(y * 5), 40));

        Assert.Equal(1, Similarity.Compare(64, 48, image, 64, 48, image));
    }

    [Fact]
    public void Black_and_white_are_not_similar()
    {
        var black = Image(64, 48, (_, _) => (0, 0, 0));
        var white = Image(64, 48, (_, _) => (255, 255, 255));

        Assert.Equal(0, Similarity.Compare(64, 48, black, 64, 48, white));
    }

    [Fact]
    public void Half_the_blocks_differing_gives_one_half()
    {
        var white = Image(64, 64, (_, _) => (255, 255, 255));
        var leftBlack = Image(64, 64, (x, _) => x < 32 ? ((byte)0, (byte)0, (byte)0) : ((byte)255, (byte)255, (byte)255));

        Assert.Equal(0.5, Similarity.Compare(64, 64, white, 64, 64, leftBlack));
    }

    [Fact]
    public void Small_differences_within_a_block_count_as_alike()
    {
        // Anti-aliasing and slightly other colours: every pixel off by up to 20, and single pixels flipped completely.
        var grey = Image(64, 64, (_, _) => (128, 128, 128));
        var noisy = Image(64, 64, (x, y) => x % 16 == 3 && y % 16 == 7
            ? ((byte)255, (byte)0, (byte)0)
            : ((byte)(128 + ((x + y) % 20)), (byte)(128 - ((x * y) % 20)), (byte)128));

        Assert.Equal(1, Similarity.Compare(64, 64, grey, 64, 64, noisy));
    }

    [Fact]
    public void An_area_only_one_image_has_counts_as_different()
    {
        var tall = Image(32, 64, (_, _) => (255, 255, 255));
        var short_ = Image(32, 32, (_, _) => (255, 255, 255));

        Assert.Equal(0.5, Similarity.Compare(32, 64, tall, 32, 32, short_));
    }
}
