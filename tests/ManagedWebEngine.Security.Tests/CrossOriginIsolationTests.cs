using static ManagedWebEngine.Security.Tests.OriginTests;

namespace ManagedWebEngine.Security.Tests;

public sealed class CrossOriginIsolationTests
{
    [Theory]
    [InlineData("same-origin", CrossOriginOpenerPolicy.SameOrigin)]
    [InlineData("same-origin-allow-popups", CrossOriginOpenerPolicy.SameOriginAllowPopups)]
    [InlineData("noopener-allow-popups", CrossOriginOpenerPolicy.NoopenerAllowPopups)]
    [InlineData("unsafe-none", CrossOriginOpenerPolicy.UnsafeNone)]
    [InlineData("same-origin; report-to=\"coop\"", CrossOriginOpenerPolicy.SameOrigin)]
    [InlineData("  same-origin  ", CrossOriginOpenerPolicy.SameOrigin)]
    [InlineData("\"same-origin\"", CrossOriginOpenerPolicy.UnsafeNone)]
    [InlineData("same-origin, same-origin", CrossOriginOpenerPolicy.UnsafeNone)]
    [InlineData("bogus", CrossOriginOpenerPolicy.UnsafeNone)]
    [InlineData("", CrossOriginOpenerPolicy.UnsafeNone)]
    [InlineData(null, CrossOriginOpenerPolicy.UnsafeNone)]
    public void The_opener_policy_header_parses_as_a_token_with_parameters(string? header, CrossOriginOpenerPolicy expected) =>
        Assert.Equal(expected, CrossOriginIsolation.ParseOpenerPolicy(header));

    [Theory]
    [InlineData("require-corp", CrossOriginEmbedderPolicy.RequireCorp)]
    [InlineData("credentialless", CrossOriginEmbedderPolicy.Credentialless)]
    [InlineData("require-corp;report-to=\"coep\"", CrossOriginEmbedderPolicy.RequireCorp)]
    [InlineData("unsafe-none", CrossOriginEmbedderPolicy.UnsafeNone)]
    [InlineData("require-corp credentialless", CrossOriginEmbedderPolicy.UnsafeNone)]
    [InlineData("REQUIRE-CORP-X", CrossOriginEmbedderPolicy.UnsafeNone)]
    [InlineData(null, CrossOriginEmbedderPolicy.UnsafeNone)]
    public void The_embedder_policy_header_parses_as_a_token_with_parameters(string? header, CrossOriginEmbedderPolicy expected) =>
        Assert.Equal(expected, CrossOriginIsolation.ParseEmbedderPolicy(header));

    [Fact]
    public void Only_a_secure_context_with_coop_same_origin_and_a_coep_is_isolated()
    {
        Assert.True(CrossOriginIsolation.IsIsolated(true, CrossOriginOpenerPolicy.SameOrigin, CrossOriginEmbedderPolicy.RequireCorp));
        Assert.True(CrossOriginIsolation.IsIsolated(true, CrossOriginOpenerPolicy.SameOrigin, CrossOriginEmbedderPolicy.Credentialless));
        Assert.False(CrossOriginIsolation.IsIsolated(false, CrossOriginOpenerPolicy.SameOrigin, CrossOriginEmbedderPolicy.RequireCorp));
        Assert.False(CrossOriginIsolation.IsIsolated(true, CrossOriginOpenerPolicy.SameOriginAllowPopups, CrossOriginEmbedderPolicy.RequireCorp));
        Assert.False(CrossOriginIsolation.IsIsolated(true, CrossOriginOpenerPolicy.SameOrigin, CrossOriginEmbedderPolicy.UnsafeNone));
    }

    [Fact]
    public void Require_corp_blocks_a_cross_origin_response_without_corp()
    {
        var page = Url("https://a.test/").Origin;
        const CrossOriginEmbedderPolicy coep = CrossOriginEmbedderPolicy.RequireCorp;

        Assert.False(CrossOriginIsolation.AllowsResponse(page, Url("https://b.test/i.png"), null, coep, false));
        Assert.True(CrossOriginIsolation.AllowsResponse(page, Url("https://a.test/i.png"), null, coep, true));
        Assert.True(CrossOriginIsolation.AllowsResponse(page, Url("https://b.test/i.png"), "cross-origin", coep, true));
        Assert.True(CrossOriginIsolation.AllowsResponse(page, Url("https://cdn.a.test/i.png"), "same-site", coep, true));
        Assert.False(CrossOriginIsolation.AllowsResponse(page, Url("https://cdn.a.test/i.png"), "same-origin", coep, true));
        Assert.False(CrossOriginIsolation.AllowsResponse(page, Url("https://b.test/i.png"), "bogus", coep, false));
    }

    [Fact]
    public void Credentialless_needs_corp_only_for_requests_with_credentials_and_unsafe_none_never()
    {
        var page = Url("https://a.test/").Origin;

        Assert.True(CrossOriginIsolation.AllowsResponse(page, Url("https://b.test/i.png"), null, CrossOriginEmbedderPolicy.Credentialless, false));
        Assert.False(CrossOriginIsolation.AllowsResponse(page, Url("https://b.test/i.png"), null, CrossOriginEmbedderPolicy.Credentialless, true));
        Assert.True(CrossOriginIsolation.AllowsResponse(page, Url("https://b.test/i.png"), null, CrossOriginEmbedderPolicy.UnsafeNone, true));
        Assert.False(CrossOriginIsolation.AllowsResponse(page, Url("https://b.test/i.png"), "same-origin", CrossOriginEmbedderPolicy.UnsafeNone, false));
    }
}
