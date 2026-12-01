using System.Text;
using ManagedWebEngine.Html.AngleSharp;

namespace ManagedWebEngine.Html.AngleSharp.Tests;

public sealed class EncodingSnifferTests
{
    private static (string Name, EncodingConfidence Confidence, int BomLength) Sniff(byte[] bytes, string? transport = null)
    {
        var result = EncodingSniffer.Sniff(bytes, transport);
        return (result.Name, result.Confidence, result.BomLength);
    }

    [Theory]
    [InlineData(new byte[] { 0xEF, 0xBB, 0xBF, 0x3C }, "UTF-8", 3)]
    [InlineData(new byte[] { 0xFE, 0xFF, 0x00, 0x3C }, "UTF-16BE", 2)]
    [InlineData(new byte[] { 0xFF, 0xFE, 0x3C, 0x00 }, "UTF-16LE", 2)]
    public void Bom_is_certain_and_wins_over_everything(byte[] bytes, string expected, int bomLength)
    {
        Assert.Equal((expected, EncodingConfidence.Certain, bomLength), Sniff(bytes, "iso-8859-2"));
    }

    [Theory]
    [InlineData("iso-8859-1", "windows-1252")]
    [InlineData(" ISO-8859-2 ", "ISO-8859-2")]
    [InlineData("utf8", "UTF-8")]
    [InlineData("shift_jis", "Shift_JIS")]
    public void Transport_label_is_resolved_to_the_whatwg_name(string label, string expected)
    {
        var bytes = Encoding.ASCII.GetBytes("<meta charset=utf-8>");

        Assert.Equal((expected, EncodingConfidence.Certain, 0), Sniff(bytes, label));
    }

    [Fact]
    public void Unknown_transport_label_falls_through_to_the_prescan()
    {
        var bytes = Encoding.ASCII.GetBytes("<meta charset=iso-8859-2>");

        Assert.Equal(("ISO-8859-2", EncodingConfidence.Tentative, 0), Sniff(bytes, "no-such-encoding"));
    }

    [Theory]
    [InlineData("<meta charset=utf-8>", "UTF-8")]
    [InlineData("<META CHARSET='ISO-8859-2'>", "ISO-8859-2")]
    [InlineData("<!-- <meta charset=koi8-r> --><meta charset=\"utf-8\">", "UTF-8")]
    [InlineData("<meta http-equiv=\"Content-Type\" content=\"text/html; charset=iso-8859-2\">", "ISO-8859-2")]
    [InlineData("<html lang=de><head><title>x</title><meta charset=utf-8>", "UTF-8")]
    [InlineData("<meta charset=utf-16le>", "UTF-8")]
    [InlineData("<meta charset=x-user-defined>", "windows-1252")]
    public void Meta_prescan_finds_the_declared_encoding(string markup, string expected)
    {
        Assert.Equal((expected, EncodingConfidence.Tentative, 0), Sniff(Encoding.ASCII.GetBytes(markup)));
    }

    [Theory]
    [InlineData("<meta content=\"text/html; charset=utf-8\">")]
    [InlineData("<p>no meta at all</p>")]
    [InlineData("<meta name=description content=x>")]
    public void Without_a_usable_declaration_the_default_is_windows_1252(string markup)
    {
        Assert.Equal(("windows-1252", EncodingConfidence.Tentative, 0), Sniff(Encoding.ASCII.GetBytes(markup)));
    }

    [Fact]
    public void Prescan_looks_only_at_the_first_1024_bytes()
    {
        var markup = "<!-- " + new string('x', 1100) + " --><meta charset=utf-8>";

        Assert.Equal("windows-1252", Sniff(Encoding.ASCII.GetBytes(markup)).Name);
    }

    [Theory]
    [InlineData("text/html; charset=utf-8", "utf-8")]
    [InlineData("charset = \"koi8-r\"", "koi8-r")]
    [InlineData("text/html", null)]
    public void Charset_is_extracted_from_a_content_attribute(string content, string? expected)
    {
        Assert.Equal(expected, EncodingSniffer.ExtractCharsetFromContent(content));
    }
}
