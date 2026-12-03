using ManagedWebEngine.Net;
using static ManagedWebEngine.Security.Tests.OriginTests;

namespace ManagedWebEngine.Security.Tests;

public sealed class CorsLogicTests
{
    private static HeaderList Headers(params (string Name, string Value)[] headers)
    {
        var list = new HeaderList();
        foreach (var (name, value) in headers)
        {
            list.Add(name, value);
        }

        return list;
    }

    [Fact]
    public void Simple_requests_need_no_preflight_and_others_do()
    {
        Assert.False(Cors.NeedsPreflight("GET", []));
        Assert.False(Cors.NeedsPreflight("POST", [new("Content-Type", "text/plain;charset=utf-8"), new("Accept", "*/*")]));
        Assert.True(Cors.NeedsPreflight("POST", [new("Content-Type", "application/json")]));
        Assert.True(Cors.NeedsPreflight("PUT", []));
        Assert.True(Cors.NeedsPreflight("GET", [new("X-Custom", "1")]));
        Assert.Equal(["content-type", "x-b"], Cors.UnsafeRequestHeaderNames([new("X-B", "1"), new("Content-Type", "application/json"), new("x-b", "2")]));
    }

    [Fact]
    public void The_cors_check_needs_the_origin_or_a_star_and_with_credentials_the_exact_origin_and_allow_credentials()
    {
        Assert.True(Cors.Check(Headers(("Access-Control-Allow-Origin", "*")), "https://a.test", credentials: false));
        Assert.False(Cors.Check(Headers(("Access-Control-Allow-Origin", "*")), "https://a.test", credentials: true));
        Assert.False(Cors.Check(Headers(("Access-Control-Allow-Origin", "https://b.test")), "https://a.test", credentials: false));
        Assert.False(Cors.Check(Headers(("Access-Control-Allow-Origin", "https://a.test")), "https://a.test", credentials: true));
        Assert.True(Cors.Check(Headers(("Access-Control-Allow-Origin", "https://a.test"), ("Access-Control-Allow-Credentials", "true")),
            "https://a.test", credentials: true));
        Assert.False(Cors.Check(new HeaderList(), "https://a.test", credentials: false));
    }

    [Fact]
    public void Exposed_headers_are_the_safelisted_ones_and_those_listed_never_set_cookie()
    {
        var headers = Headers(("Content-Type", "text/plain"), ("X-Public", "1"), ("X-Secret", "2"), ("Set-Cookie", "a=b"),
            ("Access-Control-Expose-Headers", "x-public"));
        var star = Headers(("X-Secret", "2"), ("Set-Cookie", "a=b"), ("Access-Control-Expose-Headers", "*"));

        Assert.Equal(["Content-Type", "X-Public"], Cors.ExposedHeaders(headers, credentials: false).Select(h => h.Key));
        Assert.Equal(["X-Secret", "Access-Control-Expose-Headers"], Cors.ExposedHeaders(star, credentials: false).Select(h => h.Key));
        Assert.Empty(Cors.ExposedHeaders(star, credentials: true));
    }

    [Fact]
    public void A_preflight_allows_listed_methods_and_headers_and_the_cache_keeps_them_until_max_age()
    {
        var time = new ManualTime();
        var cache = new CorsPreflightCache(time);
        var url = Url("https://b.test/api");
        var response = Headers(("Access-Control-Allow-Origin", "https://a.test"), ("Access-Control-Allow-Methods", "PUT, DELETE"),
            ("Access-Control-Allow-Headers", "X-Custom"), ("Access-Control-Max-Age", "10"));

        var result = Cors.CheckPreflight(204, response, "https://a.test", false, "PUT", ["x-custom"]);
        cache.Store("https://a.test", url, false, result);

        Assert.True(result.Passed);
        Assert.False(Cors.CheckPreflight(204, response, "https://a.test", false, "PATCH", []).Passed);
        Assert.False(Cors.CheckPreflight(204, response, "https://a.test", false, "PUT", ["x-other"]).Passed);
        Assert.False(Cors.CheckPreflight(500, response, "https://a.test", false, "PUT", []).Passed);
        Assert.True(cache.Allows("https://a.test", url, false, "DELETE", ["x-custom"]));
        Assert.False(cache.Allows("https://a.test", url, true, "DELETE", []));
        Assert.False(cache.Allows("https://c.test", url, false, "DELETE", []));
        time.Now += TimeSpan.FromSeconds(11);
        Assert.False(cache.Allows("https://a.test", url, false, "DELETE", []));
    }

    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
