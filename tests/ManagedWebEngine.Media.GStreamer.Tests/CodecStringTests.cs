namespace ManagedWebEngine.Media.GStreamer.Tests;

/// <summary>The WebCodecs codec strings the GStreamer codecs know (#1512); no GStreamer needed.</summary>
public sealed class CodecStringTests
{
    [Theory]
    [InlineData("vp8", "vp8")]
    [InlineData("vp09.00.10.08", "vp9")]
    [InlineData("av01.0.04M.08", "av1")]
    [InlineData("avc1.42001E", "h264")]
    [InlineData("avc3.64001f", "h264")]
    [InlineData("opus", "opus")]
    [InlineData("mp4a.40.2", "aac")]
    [InlineData("mp4a.40.29", "aac")]
    [InlineData("vp9", null)]
    [InlineData("avc1", null)]
    [InlineData("avc1.42001", null)]
    [InlineData("avc1.ZZ001E", null)]
    [InlineData("VP8", null)]
    [InlineData(" vp8", null)]
    [InlineData("mp4a.40", null)]
    public void A_codec_string_maps_to_its_family_or_to_none(string codec, string? family) =>
        Assert.Equal(family, GStreamerCodecs.Family(codec));
}
