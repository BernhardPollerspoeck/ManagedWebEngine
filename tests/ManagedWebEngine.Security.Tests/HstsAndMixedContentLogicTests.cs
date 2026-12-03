using ManagedWebEngine.Net;
using static ManagedWebEngine.Security.Tests.OriginTests;

namespace ManagedWebEngine.Security.Tests;

public sealed class HstsAndMixedContentLogicTests
{
    [Theory]
    [InlineData("max-age=31536000", 31536000, false)]
    [InlineData("max-age=600; includeSubDomains", 600, true)]
    [InlineData("  INCLUDESUBDOMAINS ;MAX-AGE=\"60\" ; preload", 60, true)]
    [InlineData("max-age=0", 0, false)]
    public void A_valid_header_gives_max_age_and_include_subdomains(string header, int seconds, bool subDomains)
    {
        Assert.Equal(new HstsPolicy(TimeSpan.FromSeconds(seconds), subDomains), HstsPolicy.Parse(header));
    }

    [Theory]
    [InlineData("")]
    [InlineData("includeSubDomains")]
    [InlineData("max-age=abc")]
    [InlineData("max-age=-1")]
    [InlineData("max-age=10; max-age=20")]
    public void A_header_without_a_valid_single_max_age_is_ignored(string header)
    {
        Assert.Null(HstsPolicy.Parse(header));
    }

    [Fact]
    public void A_host_is_known_after_its_header_over_https_until_max_age_runs_out_or_max_age_0_and_never_over_http_or_for_an_ip()
    {
        var time = new ManualTime();
        var store = new HstsStore(time);

        store.Note(Url("http://plain.test/"), Headers("max-age=600"));
        store.Note(Url("https://127.0.0.1/"), Headers("max-age=600"));
        store.Note(Url("https://Secure.Test/"), Headers("max-age=600"));

        Assert.False(store.IsKnownHost("plain.test"));
        Assert.False(store.IsKnownHost("127.0.0.1"));
        Assert.True(store.IsKnownHost("secure.test"));
        Assert.True(store.Applies(Url("http://SECURE.test:8080/a")));
        Assert.False(store.Applies(Url("https://secure.test/a")));
        Assert.False(store.IsKnownHost("sub.secure.test"));
        time.Now += TimeSpan.FromSeconds(601);
        Assert.False(store.IsKnownHost("secure.test"));

        store.Note(Url("https://secure.test/"), Headers("max-age=600"));
        store.Note(Url("https://secure.test/"), Headers("max-age=0"));
        Assert.False(store.IsKnownHost("secure.test"));
    }

    [Fact]
    public void Include_subdomains_covers_every_name_below_the_host_and_only_the_first_header_counts()
    {
        var store = new HstsStore();
        var headers = new HeaderList();
        headers.Add("Strict-Transport-Security", "max-age=600; includeSubDomains");
        headers.Add("Strict-Transport-Security", "max-age=0");

        store.Note(Url("https://example.test/"), headers);

        Assert.True(store.IsKnownHost("example.test"));
        Assert.True(store.IsKnownHost("a.b.example.test"));
        Assert.False(store.IsKnownHost("otherexample.test"));
        Assert.False(store.IsKnownHost("test"));
    }

    [Theory]
    [InlineData("https://example.test/", true)]
    [InlineData("http://localhost:8080/", true)]
    [InlineData("http://app.localhost/", true)]
    [InlineData("http://127.0.0.1:5000/", true)]
    [InlineData("http://127.8.9.10/", true)]
    [InlineData("http://[::1]:5000/", true)]
    [InlineData("data:text/plain,hi", true)]
    [InlineData("about:blank", true)]
    [InlineData("http://example.test/", false)]
    [InlineData("http://localhost.example.test/", false)]
    [InlineData("http://10.0.0.1/", false)]
    public void Https_and_loopback_urls_are_potentially_trustworthy(string href, bool trustworthy)
    {
        Assert.Equal(trustworthy, MixedContent.IsPotentiallyTrustworthy(Url(href)));
    }

    [Theory]
    [InlineData("https://page.test/", "http://cdn.test/a.png", RequestDestination.Image, MixedContent.Verdict.Upgraded)]
    [InlineData("https://page.test/", "http://cdn.test/a.js", RequestDestination.Other, MixedContent.Verdict.Blocked)]
    [InlineData("https://page.test/", "http://cdn.test/a.css", RequestDestination.Style, MixedContent.Verdict.Blocked)]
    [InlineData("https://page.test/", "http://cdn.test/a.woff", RequestDestination.Font, MixedContent.Verdict.Blocked)]
    [InlineData("https://page.test/", "http://cdn.test/frame.html", RequestDestination.Document, MixedContent.Verdict.Blocked)]
    [InlineData("https://page.test/", "http://localhost:8080/a.js", RequestDestination.Other, MixedContent.Verdict.Allowed)]
    [InlineData("https://page.test/", "https://cdn.test/a.js", RequestDestination.Other, MixedContent.Verdict.Allowed)]
    [InlineData("http://page.test/", "http://cdn.test/a.js", RequestDestination.Other, MixedContent.Verdict.Allowed)]
    [InlineData("http://localhost/", "http://cdn.test/a.js", RequestDestination.Other, MixedContent.Verdict.Allowed)]
    public void Only_an_https_page_upgrades_insecure_images_and_blocks_its_other_insecure_requests(string page, string href,
        RequestDestination destination, MixedContent.Verdict verdict)
    {
        Assert.Equal(verdict, MixedContent.Check(Url(page).Origin, Url(href), destination));
    }

    [Fact]
    public void A_top_level_navigation_is_never_mixed_content()
    {
        Assert.Equal(MixedContent.Verdict.Allowed, MixedContent.Check(null, Url("http://cdn.test/"), RequestDestination.Document));
    }

    [Theory]
    [InlineData("http://example.test/a?b=1#c", "https://example.test/a?b=1#c")]
    [InlineData("http://example.test:80/a", "https://example.test/a")]
    [InlineData("http://example.test:8080/a", "https://example.test:8080/a")]
    [InlineData("https://example.test/a", "https://example.test/a")]
    public void Upgrading_changes_the_scheme_and_port_80_and_keeps_any_other_port(string href, string upgraded)
    {
        Assert.Equal(upgraded, MixedContent.UpgradeToHttps(Url(href)).Href);
    }

    private static HeaderList Headers(string sts)
    {
        var headers = new HeaderList();
        headers.Add("Strict-Transport-Security", sts);
        return headers;
    }

    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
