using static ManagedWebEngine.Security.Tests.OriginTests;

namespace ManagedWebEngine.Security.Tests;

public sealed class ReferrerTests
{
    private const string Page = "https://user:pw@a.test/dir/page.html?q=1#frag";
    private const string Full = "https://a.test/dir/page.html?q=1";
    private const string OriginOnly = "https://a.test/";

    // Targets: same origin, cross origin (https), downgrade (http).
    [Theory]
    [InlineData(ReferrerPolicy.StrictOriginWhenCrossOrigin, Full, OriginOnly, null)]
    [InlineData(ReferrerPolicy.NoReferrer, null, null, null)]
    [InlineData(ReferrerPolicy.NoReferrerWhenDowngrade, Full, Full, null)]
    [InlineData(ReferrerPolicy.SameOrigin, Full, null, null)]
    [InlineData(ReferrerPolicy.Origin, OriginOnly, OriginOnly, OriginOnly)]
    [InlineData(ReferrerPolicy.StrictOrigin, OriginOnly, OriginOnly, null)]
    [InlineData(ReferrerPolicy.OriginWhenCrossOrigin, Full, OriginOnly, OriginOnly)]
    [InlineData(ReferrerPolicy.UnsafeUrl, Full, Full, Full)]
    public void Each_policy_gives_the_referrer_of_the_standard(ReferrerPolicy policy, string? sameOrigin, string? crossOrigin, string? downgrade)
    {
        var referrer = Url(Page);

        Assert.Equal(sameOrigin, Referrers.Compute(referrer, Url("https://a.test/other"), policy));
        Assert.Equal(crossOrigin, Referrers.Compute(referrer, Url("https://b.test/x"), policy));
        Assert.Equal(downgrade, Referrers.Compute(referrer, Url("http://b.test/x"), policy));
    }

    [Fact]
    public void Documents_that_are_not_http_send_no_referrer()
    {
        Assert.Null(Referrers.Compute(Url("file:///tmp/page.html"), Url("https://b.test/"), ReferrerPolicy.UnsafeUrl));
        Assert.Null(Referrers.Compute(Url("data:text/html,x"), Url("https://b.test/"), ReferrerPolicy.UnsafeUrl));
        Assert.Null(Referrers.Compute(null, Url("https://b.test/"), ReferrerPolicy.UnsafeUrl));
    }

    [Fact]
    public void Tokens_parse_case_insensitively_and_the_header_takes_its_last_known_token()
    {
        Assert.Equal(ReferrerPolicy.NoReferrer, Referrers.ParseToken(" No-Referrer "));
        Assert.Null(Referrers.ParseToken("never"));
        Assert.Null(Referrers.ParseToken(""));
        Assert.Equal(ReferrerPolicy.UnsafeUrl, Referrers.ParseHeader("no-referrer, unsafe-url, unknown"));
        Assert.Null(Referrers.ParseHeader("unknown"));
    }
}
