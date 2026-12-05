namespace ManagedWebEngine.Host.Core.Tests;

/// <summary>The HTTP login of the web view core (#1299): the event, its default, an answer at once and one through a deferral.</summary>
public sealed class AuthenticationTests
{
    private static readonly PageId Page = CoreHarness.Page;

    [Fact]
    public async Task Without_a_handler_the_request_is_cancelled_at_once()
    {
        await using var harness = CoreHarness.Start();

        harness.Deliver(new AuthenticationRequested(Page, 4, "http://router.test/", "http://router.test", "Router", "Basic", false));

        Assert.Equal(new AuthenticationAnswered(Page, 4, Cancelled: true), harness.Engine.Sent[^1]);
    }

    [Fact]
    public async Task A_handler_sees_the_request_and_answers_with_user_name_and_password()
    {
        await using var harness = CoreHarness.Start();
        WebViewAuthenticationEventArgs? seen = null;
        harness.Core.AuthenticationRequested += (_, args) =>
        {
            seen = args;
            args.UserName = "anna";
            args.Password = "geheim";
        };

        harness.Deliver(new AuthenticationRequested(Page, 5, "https://nas.test/admin", "https://nas.test", "NAS", "Digest", true));

        Assert.NotNull(seen);
        Assert.Equal("https://nas.test/admin", seen.Url);
        Assert.Equal("https://nas.test", seen.Origin);
        Assert.Equal("NAS", seen.Realm);
        Assert.Equal("Digest", seen.Scheme);
        Assert.True(seen.IsSecure);
        Assert.Equal(new AuthenticationAnswered(Page, 5, false, "anna", "geheim"), harness.Engine.Sent[^1]);
    }

    [Fact]
    public async Task A_deferred_request_is_answered_later_and_only_its_first_answer_counts()
    {
        await using var harness = CoreHarness.Start();
        WebViewAuthenticationEventArgs? seen = null;
        harness.Core.AuthenticationRequested += (_, args) =>
        {
            seen = args;
            args.GetDeferral();
        };

        harness.Deliver(new AuthenticationRequested(Page, 6, "http://router.test/", "http://router.test", "Router", "Basic", false));
        Assert.NotNull(seen);
        Assert.DoesNotContain(harness.Engine.Sent, m => m is AuthenticationAnswered);

        seen.Cancel = true;
        seen.Complete();
        seen.Cancel = false;
        seen.UserName = "late";
        seen.Complete();

        Assert.Equal([new AuthenticationAnswered(Page, 6, Cancelled: true)], harness.Engine.Sent.OfType<AuthenticationAnswered>());
        Assert.True(seen.IsAnswered);
    }
}
