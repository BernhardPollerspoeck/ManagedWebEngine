namespace ManagedWebEngine.Host.Core.Tests;

/// <summary>
/// Permissions per site in the web view core (#1504): a request asks the handler, is refused without one, a remembered
/// decision answers the next request and every query without asking, "only this time" stores nothing; the store lists and
/// resets its decisions, survives a restart and puts a damaged file aside.
/// </summary>
public sealed class SitePermissionTests : IDisposable
{
    private const string Site = "https://meet.test";
    private static readonly PageId Page = CoreHarness.Page;
    private readonly string _folder = Directory.CreateTempSubdirectory("mwe-permissions-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task A_request_is_refused_without_a_handler_and_asks_the_handler_otherwise()
    {
        await using var harness = CoreHarness.Start();
        harness.Deliver(new PermissionRequested(Page, 1, Site, [PermissionKind.Camera]));
        Assert.Equal(new PermissionAnswered(Page, 1, Allowed: false, PermissionState.Prompt), harness.Engine.Sent[^1]);

        WebViewPermissionEventArgs? seen = null;
        harness.Core.PermissionRequested += (_, e) =>
        {
            seen = e;
            e.GetDeferral();
        };
        harness.Deliver(new PermissionRequested(Page, 2, Site, [PermissionKind.Camera, PermissionKind.Microphone]));
        Assert.Equal(Site, seen?.Origin);
        Assert.Equal([PermissionKind.Camera, PermissionKind.Microphone], seen!.Kinds);
        Assert.DoesNotContain(harness.Engine.Sent, m => m is PermissionAnswered { RequestId: 2 });

        seen!.Allow = true;
        seen.Complete();
        seen.Complete();
        Assert.Single(harness.Engine.Sent, m => m is PermissionAnswered { RequestId: 2 });
        // No store: allowed this time, nothing stored.
        Assert.Equal(new PermissionAnswered(Page, 2, Allowed: true, PermissionState.Prompt), harness.Engine.Sent[^1]);
    }

    [Fact]
    public async Task A_remembered_decision_answers_without_asking_and_only_this_time_stores_nothing()
    {
        await using var harness = CoreHarness.Start();
        var store = new SitePermissionStore(_folder);
        harness.Core.PermissionStore = store;
        var asked = 0;
        (bool Allow, bool Remember) next = (true, false);
        harness.Core.PermissionRequested += (_, e) =>
        {
            asked++;
            (e.Allow, e.Remember) = next;
        };

        // Only this time: allowed, nothing stored, so the next request asks again.
        harness.Deliver(new PermissionRequested(Page, 1, Site, [PermissionKind.Camera]));
        Assert.Equal(new PermissionAnswered(Page, 1, Allowed: true, PermissionState.Prompt), harness.Engine.Sent[^1]);
        Assert.Empty(store.List());

        next = (true, true);
        harness.Deliver(new PermissionRequested(Page, 2, Site, [PermissionKind.Camera]));
        Assert.Equal(new PermissionAnswered(Page, 2, Allowed: true, PermissionState.Granted), harness.Engine.Sent[^1]);
        Assert.Equal(2, asked);

        // Stored: the next request and the query are answered without the handler.
        harness.Deliver(new PermissionRequested(Page, 3, Site, [PermissionKind.Camera]));
        harness.Deliver(new PermissionRequested(Page, 4, Site, [PermissionKind.Camera], Query: true));
        harness.Deliver(new PermissionRequested(Page, 5, Site, [PermissionKind.Microphone], Query: true));
        Assert.Equal(2, asked);
        Assert.Contains(new PermissionAnswered(Page, 3, Allowed: true, PermissionState.Granted), harness.Engine.Sent);
        Assert.Contains(new PermissionAnswered(Page, 4, Allowed: true, PermissionState.Granted), harness.Engine.Sent);
        Assert.Contains(new PermissionAnswered(Page, 5, Allowed: false, PermissionState.Prompt), harness.Engine.Sent);

        // Blocked and remembered: the microphone is refused from now on, also together with the allowed camera.
        next = (false, true);
        harness.Deliver(new PermissionRequested(Page, 6, Site, [PermissionKind.Microphone]));
        harness.Deliver(new PermissionRequested(Page, 7, Site, [PermissionKind.Camera, PermissionKind.Microphone]));
        Assert.Equal(3, asked);
        Assert.Contains(new PermissionAnswered(Page, 6, Allowed: false, PermissionState.Denied), harness.Engine.Sent);
        Assert.Contains(new PermissionAnswered(Page, 7, Allowed: false, PermissionState.Denied), harness.Engine.Sent);
        // Another site has its own decisions.
        harness.Deliver(new PermissionRequested(Page, 8, "https://other.test", [PermissionKind.Camera], Query: true));
        Assert.Contains(new PermissionAnswered(Page, 8, Allowed: false, PermissionState.Prompt), harness.Engine.Sent);
    }

    [Fact]
    public void The_store_lists_resets_and_reads_its_decisions_after_a_restart()
    {
        var store = new SitePermissionStore(_folder);
        store.Set(Site, PermissionKind.Microphone, PermissionState.Denied);
        store.Set(Site, PermissionKind.Camera, PermissionState.Granted);
        store.Set("https://a.test", PermissionKind.DisplayCapture, PermissionState.Granted);

        var reopened = new SitePermissionStore(_folder);
        Assert.Equal(
            [
                new SitePermission("https://a.test", PermissionKind.DisplayCapture, PermissionState.Granted),
                new SitePermission(Site, PermissionKind.Camera, PermissionState.Granted),
                new SitePermission(Site, PermissionKind.Microphone, PermissionState.Denied),
            ],
            reopened.List());

        Assert.True(reopened.Reset(Site, PermissionKind.Camera));
        Assert.Equal(PermissionState.Prompt, reopened.Get(Site, PermissionKind.Camera));
        Assert.True(reopened.Reset(Site));
        Assert.False(reopened.Reset(Site));
        Assert.Equal([new SitePermission("https://a.test", PermissionKind.DisplayCapture, PermissionState.Granted)],
            new SitePermissionStore(_folder).List());
        Assert.Equal([SitePermissionStore.FileName], Directory.GetFiles(_folder).Select(Path.GetFileName));
    }

    [Fact]
    public async Task A_damaged_file_is_put_aside_and_every_permission_is_prompt()
    {
        var path = Path.Combine(_folder, SitePermissionStore.FileName);
        await File.WriteAllTextAsync(path, """{ "permissions": [ { "origin": "https://meet.test", "kind": "camera", "state": "gran""",
            TestContext.Current.CancellationToken);

        var store = new SitePermissionStore(_folder);

        Assert.Empty(store.List());
        Assert.Equal(PermissionState.Prompt, store.Get(Site, PermissionKind.Camera));
        Assert.False(File.Exists(path));
        Assert.Single(Directory.GetFiles(_folder, SitePermissionStore.FileName + ".damaged-*"));
        store.Set(Site, PermissionKind.Camera, PermissionState.Granted);
        Assert.Equal(PermissionState.Granted, new SitePermissionStore(_folder).Get(Site, PermissionKind.Camera));
    }
}
