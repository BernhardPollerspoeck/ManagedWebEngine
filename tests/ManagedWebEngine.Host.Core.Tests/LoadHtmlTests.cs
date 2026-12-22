namespace ManagedWebEngine.Host.Core.Tests;

/// <summary>
/// HTML from a string in the web view core (#1458): LoadHtml sends the HTML with its base URL and makes an about:blank history
/// entry that keeps it, so going back to it, a script's reload and the document's own pushState entries send it again; the
/// page's cid: URLs are answered with the resolver's part, and without a resolver, when it has none or fails, or for a URL
/// that is no cid: URL, with no bytes.
/// </summary>
public sealed class LoadHtmlTests
{
    private static readonly PageId Page = CoreHarness.Page;

    [Fact]
    public async Task LoadHtml_sends_the_html_and_its_history_entry_shows_it_again_after_going_back()
    {
        await using var harness = CoreHarness.Start();
        harness.Core.LoadHtml("<p>mail</p>", "https://mail.test/");

        var load = Assert.IsType<LoadHtml>(harness.Engine.Sent[^1]);
        Assert.Equal(("<p>mail</p>", "https://mail.test/"), (load.Html, load.BaseUrl));
        Assert.Equal("about:blank", harness.Core.Source);
        Assert.Equal(["https://start.test/", "about:blank"], harness.Core.History.Entries);

        harness.Core.Navigate("https://other.test/");
        harness.Core.GoBack();

        var again = Assert.IsType<LoadHtml>(harness.Engine.Sent[^1]);
        Assert.Equal(("<p>mail</p>", "https://mail.test/"), (again.Html, again.BaseUrl));
        Assert.NotEqual(load.Navigation, again.Navigation);
    }

    [Fact]
    public async Task The_html_survives_a_script_reload_pushState_and_an_empty_about_blank_after_it()
    {
        await using var harness = CoreHarness.Start();
        harness.Core.LoadHtml("<p>mail</p>");

        // location.reload(): the engine asks to replace the entry with its own URL; the HTML comes again.
        harness.Deliver(new NavigationRequested(Page, "about:blank", Replace: true));
        Assert.Equal("<p>mail</p>", Assert.IsType<LoadHtml>(harness.Engine.Sent[^1]).Html);

        // A pushState entry of the HTML's document keeps it: coming back from another document shows the HTML.
        harness.Deliver(new HistoryEntryChanged(Page, "about:blank#part", null, Replace: false));
        harness.Core.Navigate("https://other.test/");
        harness.Core.GoBack();
        Assert.Equal("<p>mail</p>", Assert.IsType<LoadHtml>(harness.Engine.Sent[^1]).Html);

        // An empty about:blank after the HTML is an entry of its own; the HTML's entry stays.
        harness.Core.Navigate("about:blank");
        Assert.Equal("about:blank", Assert.IsType<Navigate>(harness.Engine.Sent[^1]).Url);
        Assert.Equal(["https://start.test/", "about:blank", "about:blank#part", "about:blank"], harness.Core.History.Entries);
        harness.Core.GoBack();
        Assert.Equal("<p>mail</p>", Assert.IsType<LoadHtml>(harness.Engine.Sent[^1]).Html);
    }

    [Fact]
    public async Task A_cid_url_is_answered_with_the_resolvers_part_and_without_one_with_no_bytes()
    {
        await using var harness = CoreHarness.Start();

        harness.Deliver(new InlineResourceRequested(Page, 1, "cid:part1@mail"));
        Assert.Equal(new InlineResourceAnswered(Page, 1, null, null), harness.Engine.Sent[^1]);

        harness.Core.InlineResourceResolver = url => Task.FromResult(url == "cid:part1@mail"
            ? new WebViewInlineResource("image/png", [1, 2, 3])
            : url == "cid:broken@mail" ? throw new InvalidOperationException("broken") : null);
        harness.Deliver(new InlineResourceRequested(Page, 2, "cid:part1@mail"));
        harness.Pump(() => harness.Engine.Sent.Any(m => m is InlineResourceAnswered { RequestId: 2 }));
        harness.Deliver(new InlineResourceRequested(Page, 3, "cid:other@mail"));
        harness.Pump(() => harness.Engine.Sent.Any(m => m is InlineResourceAnswered { RequestId: 3 }));
        harness.Deliver(new InlineResourceRequested(Page, 4, "cid:broken@mail"));
        harness.Pump(() => harness.Engine.Sent.Any(m => m is InlineResourceAnswered { RequestId: 4 }));

        // Whatever a renderer sends, the resolver hears only cid: URLs.
        var heard = new List<string>();
        var resolver = harness.Core.InlineResourceResolver;
        harness.Core.InlineResourceResolver = url =>
        {
            heard.Add(url);
            return resolver!(url);
        };
        harness.Deliver(new InlineResourceRequested(Page, 5, "file:///etc/passwd"));
        harness.Pump(() => harness.Engine.Sent.Any(m => m is InlineResourceAnswered { RequestId: 5 }));
        Assert.Empty(heard);

        var answers = harness.Engine.Sent.OfType<InlineResourceAnswered>().ToList();
        Assert.Contains(new InlineResourceAnswered(Page, 2, "image/png", [1, 2, 3]), answers);
        Assert.Contains(new InlineResourceAnswered(Page, 3, null, null), answers);
        Assert.Contains(new InlineResourceAnswered(Page, 4, null, null), answers);
        Assert.Contains(new InlineResourceAnswered(Page, 5, null, null), answers);
    }
}
