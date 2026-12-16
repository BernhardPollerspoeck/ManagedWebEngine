namespace ManagedWebEngine.RealSites.Tests;

public class SiteListTests
{
    [Fact]
    public void Parses_names_and_urls_and_skips_comments_and_blank_lines()
    {
        var sites = SiteList.Parse("# the list\n\nwikipedia   https://de.wikipedia.org/wiki/Wien\r\n  hacker-news\thttps://news.ycombinator.com/  \n");

        Assert.Equal(
            [new Site("wikipedia", "https://de.wikipedia.org/wiki/Wien"), new Site("hacker-news", "https://news.ycombinator.com/")],
            sites);
    }

    [Theory]
    [InlineData("wikipedia", "Line 1: expected a short name and a URL")]
    [InlineData("wikipedia https://a.example/ extra", "Line 1: expected a short name and a URL")]
    [InlineData("Wikipedia https://a.example/", "Line 1: the name \"Wikipedia\" is not lower-case")]
    [InlineData("wiki_pedia https://a.example/", "Line 1: the name \"wiki_pedia\" is not lower-case")]
    [InlineData("wikipedia ftp://a.example/", "Line 1: \"ftp://a.example/\" is not an http or https URL")]
    [InlineData("wikipedia a.example", "Line 1: \"a.example\" is not an http or https URL")]
    [InlineData("a https://a.example/\n# comment\na https://b.example/", "Line 3: the name \"a\" is used twice")]
    public void Rejects_a_line_that_is_not_a_site(string text, string message)
    {
        var exception = Assert.Throws<FormatException>(() => SiteList.Parse(text));

        Assert.StartsWith(message, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_committed_list_holds_the_sites_of_the_ticket()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder!.FullName, "ManagedWebEngine.slnx")))
        {
            folder = folder.Parent;
        }

        var sites = SiteList.Load(Path.Combine(folder.FullName, "tests", "real-sites.txt"));

        Assert.Equal(14, sites.Count);
        Assert.Equal("https://de.wikipedia.org/wiki/Wien", sites[0].Url);
        Assert.Contains(sites, site => site.Url == "https://anvil.qsp.app/");
    }

    [Fact]
    public void The_bot_check_list_holds_the_checks_and_sign_in_pages_of_the_investigation()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder!.FullName, "ManagedWebEngine.slnx")))
        {
            folder = folder.Parent;
        }

        var sites = SiteList.Load(Path.Combine(folder.FullName, "tests", "bot-checks.txt"));

        Assert.Equal(["cloudflare-turnstile", "cloudflare-challenge", "recaptcha-v2", "hcaptcha", "google-signin", "microsoft-signin", "github-signin"],
            sites.Select(site => site.Name));
        Assert.Contains(sites, site => site.Url.StartsWith("https://login.microsoftonline.com/", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("https://accounts.google.com/ServiceLogin", "google.com")]
    [InlineData("https://www.scrapingcourse.com/cloudflare-challenge", "scrapingcourse.com")]
    [InlineData("http://127.0.0.1:8080/page.html", "127.0.0.1")]
    public void The_firefox_mask_goes_on_the_registrable_domain_of_the_site(string url, string site) =>
        Assert.Equal(site, EngineRunner.MaskSite(url));
}
