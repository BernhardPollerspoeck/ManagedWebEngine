using static ManagedWebEngine.Security.Tests.OriginTests;

namespace ManagedWebEngine.Security.Tests;

public sealed class SiteTests
{
    [Theory]
    [InlineData("https://a.example.com/", "https://b.example.com/", true)]
    [InlineData("https://example.com/", "https://www.example.com:8443/", true)]
    [InlineData("https://a.example.co.uk/", "https://b.example.co.uk/", true)]
    [InlineData("https://a.co.uk/", "https://b.co.uk/", false)]
    [InlineData("https://alice.github.io/", "https://bob.github.io/", false)]
    [InlineData("http://example.com/", "https://example.com/", false)]
    [InlineData("https://example.com/", "https://example.org/", false)]
    [InlineData("http://127.0.0.1:1/", "http://127.0.0.1:2/", true)]
    [InlineData("http://127.0.0.1/", "http://127.0.0.2/", false)]
    [InlineData("http://localhost:1/", "http://localhost:2/", true)]
    public void Same_site_is_the_same_scheme_and_registrable_domain(string a, string b, bool sameSite)
    {
        Assert.Equal(sameSite, Sites.IsSameSite(Url(a).Origin, Url(b).Origin));
    }

    [Fact]
    public void An_opaque_origin_is_same_site_only_with_itself()
    {
        var opaque = Url("data:text/html,x").Origin;

        Assert.True(Sites.IsSameSite(opaque, opaque));
        Assert.False(Sites.IsSameSite(opaque, Url("https://example.com/").Origin));
    }
}
