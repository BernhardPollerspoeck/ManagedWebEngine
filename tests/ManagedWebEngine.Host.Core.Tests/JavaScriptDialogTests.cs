namespace ManagedWebEngine.Host.Core.Tests;

/// <summary>The script dialogs of the web view core (#1271): the event, its defaults, answers later, beforeunload and closing.</summary>
public sealed class JavaScriptDialogTests
{
    private static readonly PageId Page = CoreHarness.Page;

    [Theory]
    [InlineData(JavaScriptDialogKind.Alert, true)]
    [InlineData(JavaScriptDialogKind.Confirm, false)]
    [InlineData(JavaScriptDialogKind.Prompt, false)]
    [InlineData(JavaScriptDialogKind.BeforeUnload, true)]
    public async Task Without_a_handler_the_defaults_answer_at_once(JavaScriptDialogKind kind, bool accepted)
    {
        await using var harness = CoreHarness.Start();

        harness.Deliver(new JavaScriptDialogRequested(Page, 7, kind, "Sure?", kind == JavaScriptDialogKind.Prompt ? "x" : null, "https://start.test"));

        Assert.Equal(new JavaScriptDialogClosed(Page, 7, accepted, null), harness.Engine.Sent[^1]);
    }

    [Fact]
    public async Task A_handler_sees_the_dialog_and_answers_later_and_only_its_first_answer_counts()
    {
        await using var harness = CoreHarness.Start();
        WebViewJavaScriptDialogEventArgs? seen = null;
        harness.Core.JavaScriptDialogRequested += (_, args) =>
        {
            seen = args;
            args.Handled = true;
        };

        harness.Deliver(new JavaScriptDialogRequested(Page, 3, JavaScriptDialogKind.Prompt, "Your name?", "Ann", "https://start.test"));
        Assert.NotNull(seen);
        Assert.Equal(JavaScriptDialogKind.Prompt, seen.Kind);
        Assert.Equal("Your name?", seen.Message);
        Assert.Equal("Ann", seen.DefaultText);
        Assert.Equal("https://start.test", seen.Origin);
        Assert.DoesNotContain(harness.Engine.Sent, m => m is JavaScriptDialogClosed);

        seen.Accept("Bob");
        seen.Dismiss();

        Assert.Equal([new JavaScriptDialogClosed(Page, 3, true, "Bob")], harness.Engine.Sent.OfType<JavaScriptDialogClosed>());
        Assert.True(seen.IsAnswered);
    }

    [Fact]
    public async Task A_navigation_the_page_kept_restores_the_history_and_the_address()
    {
        await using var harness = CoreHarness.Start();
        var core = harness.Core;
        var first = harness.LastNavigate;
        harness.Deliver(new NavigationStarted(Page, first.Navigation, first.Url));
        harness.Deliver(new NavigationCommitted(Page, first.Navigation, first.Url, 200));

        core.Navigate("https://other.test/");
        Assert.True(core.CanGoBack);
        var kept = harness.LastNavigate;
        harness.Deliver(new NavigationFailed(Page, kept.Navigation, kept.Url, NavigationError.Cancelled, "The page asked to stay."));

        Assert.Equal("https://start.test/", core.Source);
        Assert.False(core.CanGoBack);
        Assert.False(core.IsLoading);
    }

    [Fact]
    public async Task Request_close_completes_with_the_pages_answer()
    {
        await using var harness = CoreHarness.Start();

        var stay = harness.Core.RequestCloseAsync();
        Assert.IsType<RequestClose>(harness.Engine.Sent[^1]);
        harness.Deliver(new CloseCancelled(Page));
        Assert.False(await stay);

        var leave = harness.Core.RequestCloseAsync();
        harness.Deliver(new CloseAllowed(Page));
        Assert.True(await leave);

        // A page that crashes, or a connection that ends, while the close waits lets the close go on.
        var crashing = harness.Core.RequestCloseAsync();
        harness.Deliver(new PageCrashed(Page, PageCrashReason.Exited, "The renderer exited."));
        Assert.True(await crashing);

        harness.Core.Reload();
        var ending = harness.Core.RequestCloseAsync();
        harness.Engine.Complete();
        harness.Pump(() => ending.IsCompleted);
        Assert.True(await ending);

        // Before the page exists there is nothing to ask.
        var unborn = new WebViewCore();
        Assert.True(await unborn.RequestCloseAsync());
    }
}
