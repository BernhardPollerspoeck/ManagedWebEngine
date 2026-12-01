namespace ManagedWebEngine.Net.Cookies.Tests;

public sealed class SetCookieParserTests
{
    [Theory]
    [InlineData("Wed, 21 Oct 2015 07:28:00 GMT", "2015-10-21T07:28:00")]
    [InlineData("Sunday, 06-Nov-94 08:49:37 GMT", "1994-11-06T08:49:37")]
    [InlineData("Sun Nov  6 08:49:37 1994", "1994-11-06T08:49:37")]
    [InlineData("1 jan 30 0:0:0", "2030-01-01T00:00:00")]
    [InlineData("Thu, 01-Jan-1970 00:00:01 GMT", "1970-01-01T00:00:01")]
    public void Parses_cookie_dates_in_the_common_formats(string text, string expected) =>
        Assert.Equal(DateTimeOffset.Parse(expected + "Z", System.Globalization.CultureInfo.InvariantCulture),
            SetCookieParser.ParseCookieDate(text));

    [Theory]
    [InlineData("Wed, 21 Oct 2015")]
    [InlineData("Wed, 30 Feb 2015 07:28:00 GMT")]
    [InlineData("Wed, 21 Foo 2015 07:28:00 GMT")]
    [InlineData("Wed, 21 Oct 1600 07:28:00 GMT")]
    [InlineData("Wed, 21 Oct 2015 24:00:00 GMT")]
    [InlineData("")]
    public void Rejects_invalid_cookie_dates(string text) => Assert.Null(SetCookieParser.ParseCookieDate(text));

    [Fact]
    public void Splits_name_value_and_attributes_with_whitespace_trimmed()
    {
        var cookie = SetCookieParser.Parse(" id = a b ; path=/x ; DOMAIN=.Example.COM; secure; HttpOnly; samesite=STRICT; Max-Age=10; unknown=1");

        Assert.NotNull(cookie);
        Assert.Equal(("id", "a b", "/x", "example.com"), (cookie.Name, cookie.Value, cookie.Path, cookie.Domain));
        Assert.Equal((true, true, CookieSameSite.Strict, 10L), (cookie.Secure, cookie.HttpOnly, cookie.SameSite, cookie.MaxAge));
    }

    [Fact]
    public void A_line_without_equals_is_a_nameless_cookie()
    {
        var cookie = SetCookieParser.Parse("justvalue; Path=/");

        Assert.Equal(("", "justvalue"), (cookie!.Name, cookie.Value));
    }

    [Theory]
    [InlineData("")]
    [InlineData("=")]
    [InlineData("  ; Path=/")]
    [InlineData("a=b\u0001c")]
    public void Ignores_empty_lines_and_control_characters(string line) => Assert.Null(SetCookieParser.Parse(line));

    [Fact]
    public void Ignores_a_name_and_value_longer_than_4096()
    {
        Assert.Null(SetCookieParser.Parse("a=" + new string('x', 4096)));
        Assert.NotNull(SetCookieParser.Parse("a=" + new string('x', 4095)));
    }

    [Theory]
    [InlineData("a=1; Max-Age=abc", null)]
    [InlineData("a=1; Max-Age=+5", null)]
    [InlineData("a=1; Max-Age=-5", -5L)]
    [InlineData("a=1; Max-Age=99999999999999999999", long.MaxValue)]
    public void Max_age_must_be_an_integer(string line, long? expected) => Assert.Equal(expected, SetCookieParser.Parse(line)!.MaxAge);

    [Fact]
    public void A_path_not_starting_with_a_slash_and_an_empty_domain_are_ignored()
    {
        var cookie = SetCookieParser.Parse("a=1; Path=relative; Domain=");

        Assert.Equal((null, null), (cookie!.Path, cookie.Domain));
    }

    [Fact]
    public void The_last_attribute_of_a_kind_wins()
    {
        var cookie = SetCookieParser.Parse("a=1; Path=/one; Path=/two; SameSite=None; SameSite=Lax");

        Assert.Equal(("/two", CookieSameSite.Lax), (cookie!.Path, cookie.SameSite));
    }
}
