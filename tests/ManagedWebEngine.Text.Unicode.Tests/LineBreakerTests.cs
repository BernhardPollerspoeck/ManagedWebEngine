using ManagedWebEngine.Text;
using ManagedWebEngine.Text.Unicode;

namespace ManagedWebEngine.Text.Unicode.Tests;

public sealed class LineBreakerTests
{
    /// <summary>The text with "|" before every allowed and "!" before every mandatory break.</summary>
    private static string Mark(string text)
    {
        var result = new LineBreakKind[text.Length];
        new UnicodeLineBreaker().FindBreakOpportunities(text, "en", result);
        var marked = new System.Text.StringBuilder();
        for (var i = 0; i < text.Length; i++)
        {
            marked.Append(result[i] switch { LineBreakKind.Allowed => "|", LineBreakKind.Mandatory => "!", _ => "" });
            marked.Append(text[i]);
        }

        return marked.ToString();
    }

    [Fact]
    public void Mixed_sentence_breaks_after_spaces_hyphens_between_ideographs_and_at_line_feeds()
    {
        Assert.Equal("The |well-|known |\u6771|\u4EAC|\u90FD\u3002 |(see |page |5), |$10 |or |50% |off!\n!Next",
            Mark("The well-known \u6771\u4EAC\u90FD\u3002 (see page 5), $10 or 50% off!\nNext"));
    }

    [Theory]
    [InlineData("a b", "a |b")]
    [InlineData("a   b", "a   |b")]
    [InlineData("a\r\nb", "a\r\n!b")]
    [InlineData("a\rb", "a\r!b")]
    [InlineData("a\u2028b", "a\u2028!b")]
    [InlineData("a\u00A0b", "a\u00A0b")]
    [InlineData("a \u00A0b", "a |\u00A0b")]
    [InlineData("a\u200Bb", "a\u200B|b")]
    [InlineData("a\u3000b", "a\u3000|b")]
    [InlineData("a\u2060b c", "a\u2060b |c")]
    [InlineData("-5", "-5")]
    [InlineData("3.14", "3.14")]
    [InlineData("1/2", "1/2")]
    [InlineData("a/b", "a/|b")]
    [InlineData("a\u2014b", "a|\u2014|b")]
    [InlineData("a\u2014\u2014b", "a|\u2014\u2014|b")]
    [InlineData("\"a b\"", "\"a |b\"")]
    [InlineData("( a )", "( a )")]
    [InlineData("e\u0301 x", "e\u0301 |x")]
    [InlineData("\u3042\u3063\u305F", "\u3042\u3063|\u305F")]
    [InlineData("\uD840\uDC00\uD840\uDC01", "\uD840\uDC00|\uD840\uDC01")]
    public void Common_line_break_classes(string text, string expected)
    {
        Assert.Equal(expected, Mark(text));
    }

    [Fact]
    public void A_short_result_span_throws()
    {
        Assert.Throws<ArgumentException>(() => new UnicodeLineBreaker().FindBreakOpportunities("abc", null, new LineBreakKind[2]));
    }
}
