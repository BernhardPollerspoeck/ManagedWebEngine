using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Security.Tests;

public sealed class OriginTests
{
    internal static Url Url(string href) => Primitives.Url.TryParse(href, null, out var url) ? url! : throw new ArgumentException(href);

    [Theory]
    [InlineData("https://Example.COM/a?b#c", "https://example.com")]
    [InlineData("http://example.com:80/", "http://example.com")]
    [InlineData("http://example.com:8080/x", "http://example.com:8080")]
    [InlineData("https://127.0.0.1:4443/", "https://127.0.0.1:4443")]
    [InlineData("data:text/html,hi", "null")]
    [InlineData("file:///tmp/page.html", "null")]
    [InlineData("about:blank", "null")]
    public void The_origin_of_a_url_is_its_scheme_host_and_port_or_opaque(string href, string serialized)
    {
        Assert.Equal(serialized, Url(href).Origin.Serialize());
    }

    [Fact]
    public void Tuple_origins_compare_by_scheme_host_and_port()
    {
        var origin = Url("https://example.com/a").Origin;

        Assert.True(origin.IsSameOrigin(Url("https://example.com:443/b?c").Origin));
        Assert.False(origin.IsSameOrigin(Url("http://example.com/a").Origin));
        Assert.False(origin.IsSameOrigin(Url("https://www.example.com/a").Origin));
        Assert.False(origin.IsSameOrigin(Url("https://example.com:8443/a").Origin));
    }

    [Fact]
    public void An_opaque_origin_is_same_origin_only_with_itself()
    {
        var url = Url("data:text/html,hi");
        var opaque = url.Origin;

        Assert.True(opaque.IsOpaque);
        Assert.True(opaque.IsSameOrigin(opaque));
        Assert.False(opaque.IsSameOrigin(url.Origin));
        Assert.False(opaque.IsSameOrigin(Origin.CreateOpaque()));
        Assert.False(opaque.IsSameOrigin(Url("https://example.com/").Origin));
    }

    [Fact]
    public void A_document_keeps_its_origin_and_can_be_given_another()
    {
        var document = new Dom.Document(Url("about:blank"));
        var first = document.Origin;
        var inherited = Url("https://example.com/").Origin;

        Assert.Same(first, document.Origin);
        document.Origin = inherited;
        Assert.True(document.Origin.IsSameOrigin(Url("https://example.com/other").Origin));
    }
}
