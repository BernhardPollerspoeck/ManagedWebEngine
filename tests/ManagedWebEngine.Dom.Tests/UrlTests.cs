using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Dom.Tests;

public sealed class UrlTests
{
    [Fact]
    public void Parses_absolute_urls_into_parts()
    {
        Assert.True(Url.TryParse(" https://Example.test:8443/a/b?x=1#top ", null, out var url));

        Assert.Equal("https", url!.Scheme);
        Assert.Equal("example.test", url.Host);
        Assert.Equal(8443, url.Port);
        Assert.Equal("/a/b", url.Path);
        Assert.Equal("x=1", url.Query);
        Assert.Equal("top", url.Fragment);
        Assert.Equal("https://example.test:8443/a/b?x=1#top", url.ToString());
    }

    [Fact]
    public void Resolves_relative_urls_against_the_base()
    {
        Url.TryParse("https://example.test/dir/page.html", null, out var baseUrl);

        Assert.True(Url.TryParse("../img/a.png", baseUrl, out var url));
        Assert.Equal("https://example.test/img/a.png", url!.Href);
        Assert.Null(url.Port);
        Assert.Equal(url, Url.TryParse("https://example.test/img/a.png", null, out var same) ? same : null);
    }

    [Fact]
    public void Rejects_relative_input_without_a_base()
    {
        Assert.False(Url.TryParse("/only/a/path", null, out var url));
        Assert.Null(url);
    }
}
