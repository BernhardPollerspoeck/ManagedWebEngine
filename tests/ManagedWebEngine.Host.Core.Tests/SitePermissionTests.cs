namespace ManagedWebEngine.Host.Core.Tests;

/// <summary>
/// Permissions per site in the web view core (#1504): a request asks the handler, is refused without one, a remembered
/// decision answers the next request and every query without asking, "only this time" stores nothing, the answer carries the
/// state of each kind, and a request without kinds, with an unknown kind or an opaque origin is refused without asking; the
/// store lists and resets its decisions, survives a restart, keeps entries of later versions, guards its folder and puts a
/// damaged file aside.
/// </summary>
public sealed class SitePermissionTests : IDisposable
{
    private const string Site = "https://meet.test";
    private const PermissionState Prompt = PermissionState.Prompt;
    private const PermissionState Granted = PermissionState.Granted;
    private const PermissionState Denied = PermissionState.Denied;
    private static readonly PageId Page = CoreHarness.Page;
    private readonly string _folder = Directory.CreateTempSubdirectory("mwe-permissions-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task A_request_is_refused_without_a_handler_and_asks_the_handler_otherwise()
    {
        await using var harness = CoreHarness.Start();
        harness.Deliver(new PermissionRequested(Page, 1, Site, [PermissionKind.Camera]));
        Assert.Equal(new PermissionAnswered(Page, 1, Allowed: false, [Prompt]), harness.Engine.Sent[^1]);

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

        seen.Allow = true;
        seen.Complete();
        seen.Complete();
        Assert.Single(harness.Engine.Sent, m => m is PermissionAnswered { RequestId: 2 });
        // No store: allowed this time, nothing stored.
        Assert.Equal(new PermissionAnswered(Page, 2, Allowed: true, [Prompt, Prompt]), harness.Engine.Sent[^1]);
    }

    [Fact]
    public async Task A_remembered_decision_answers_without_asking_and_only_this_time_stores_nothing()
    {
        await using var harness = CoreHarness.Start();
        using var store = new SitePermissionStore(_folder);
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
        Assert.Equal(new PermissionAnswered(Page, 1, Allowed: true, [Prompt]), harness.Engine.Sent[^1]);
        Assert.Empty(store.List());

        next = (true, true);
        harness.Deliver(new PermissionRequested(Page, 2, Site, [PermissionKind.Camera]));
        Assert.Equal(new PermissionAnswered(Page, 2, Allowed: true, [Granted]), harness.Engine.Sent[^1]);
        Assert.Equal(2, asked);

        // Stored: the next request and the query are answered without the handler.
        harness.Deliver(new PermissionRequested(Page, 3, Site, [PermissionKind.Camera]));
        harness.Deliver(new PermissionRequested(Page, 4, Site, [PermissionKind.Camera], Query: true));
        harness.Deliver(new PermissionRequested(Page, 5, Site, [PermissionKind.Microphone], Query: true));
        Assert.Equal(2, asked);
        Assert.Contains(new PermissionAnswered(Page, 3, Allowed: true, [Granted]), harness.Engine.Sent);
        Assert.Contains(new PermissionAnswered(Page, 4, Allowed: true, [Granted]), harness.Engine.Sent);
        Assert.Contains(new PermissionAnswered(Page, 5, Allowed: false, [Prompt]), harness.Engine.Sent);

        // Camera stored, microphone not: "only this time" for both keeps the camera's state granted in the answer.
        next = (true, false);
        harness.Deliver(new PermissionRequested(Page, 6, Site, [PermissionKind.Camera, PermissionKind.Microphone]));
        Assert.Equal(new PermissionAnswered(Page, 6, Allowed: true, [Granted, Prompt]), harness.Engine.Sent[^1]);

        // Blocked and remembered: the microphone is refused from now on, also together with the allowed camera, whose state stays granted.
        next = (false, true);
        harness.Deliver(new PermissionRequested(Page, 7, Site, [PermissionKind.Microphone]));
        harness.Deliver(new PermissionRequested(Page, 8, Site, [PermissionKind.Camera, PermissionKind.Microphone]));
        Assert.Equal(4, asked);
        Assert.Contains(new PermissionAnswered(Page, 7, Allowed: false, [Denied]), harness.Engine.Sent);
        Assert.Contains(new PermissionAnswered(Page, 8, Allowed: false, [Granted, Denied]), harness.Engine.Sent);
        // Another site has its own decisions.
        harness.Deliver(new PermissionRequested(Page, 9, "https://other.test", [PermissionKind.Camera], Query: true));
        Assert.Contains(new PermissionAnswered(Page, 9, Allowed: false, [Prompt]), harness.Engine.Sent);
    }

    [Fact]
    public async Task Requests_without_kinds_with_an_unknown_kind_or_an_opaque_origin_are_refused_without_asking_or_storing()
    {
        await using var harness = CoreHarness.Start();
        using var store = new SitePermissionStore(_folder);
        harness.Core.PermissionStore = store;
        var asked = 0;
        harness.Core.PermissionRequested += (_, e) =>
        {
            asked++;
            (e.Allow, e.Remember) = (true, true);
        };

        harness.Deliver(new PermissionRequested(Page, 1, Site, []));
        harness.Deliver(new PermissionRequested(Page, 2, Site, [(PermissionKind)7]));
        harness.Deliver(new PermissionRequested(Page, 3, "null", [PermissionKind.Camera]));
        harness.Deliver(new PermissionRequested(Page, 4, "data:text/html,x", [PermissionKind.Camera]));
        harness.Deliver(new PermissionRequested(Page, 5, Site + "/path", [PermissionKind.Camera]));

        Assert.Equal(0, asked);
        Assert.Empty(store.List());
        Assert.Equal(
            [
                new PermissionAnswered(Page, 1, false, []),
                new PermissionAnswered(Page, 2, false, [Denied]),
                new PermissionAnswered(Page, 3, false, [Denied]),
                new PermissionAnswered(Page, 4, false, [Denied]),
                new PermissionAnswered(Page, 5, false, [Denied]),
            ],
            harness.Engine.Sent.OfType<PermissionAnswered>());
    }

    [Fact]
    public void The_store_lists_resets_and_reads_its_decisions_after_a_restart_and_guards_its_folder()
    {
        using (var store = new SitePermissionStore(_folder))
        {
            store.Set(Site, PermissionKind.Microphone, Denied);
            store.Set(Site, PermissionKind.Camera, Granted);
            store.Set("https://a.test", PermissionKind.DisplayCapture, Granted);
            // One store per folder.
            Assert.Throws<IOException>(() => new SitePermissionStore(_folder));
        }

        using (var reopened = new SitePermissionStore(_folder))
        {
            Assert.Equal(
                [
                    new SitePermission("https://a.test", PermissionKind.DisplayCapture, Granted),
                    new SitePermission(Site, PermissionKind.Camera, Granted),
                    new SitePermission(Site, PermissionKind.Microphone, Denied),
                ],
                reopened.List());

            Assert.True(reopened.Reset(Site, PermissionKind.Camera));
            Assert.Equal(Prompt, reopened.Get(Site, PermissionKind.Camera));
            Assert.True(reopened.Reset(Site));
            Assert.False(reopened.Reset(Site));
        }

        using var last = new SitePermissionStore(_folder);
        Assert.Equal([new SitePermission("https://a.test", PermissionKind.DisplayCapture, Granted)], last.List());
        Assert.Equal(["permissions.json", "permissions.lock"], Directory.GetFiles(_folder).Select(Path.GetFileName).Order());
    }

    [Fact]
    public async Task Entries_of_a_later_version_are_kept_and_a_damaged_file_is_put_aside()
    {
        var path = Path.Combine(_folder, SitePermissionStore.FileName);
        await File.WriteAllTextAsync(path, """
            { "version": 2, "permissions": [
              { "origin": "https://meet.test", "kind": "camera", "state": "granted" },
              { "origin": "https://meet.test", "kind": "geolocation", "state": "granted" },
              { "origin": "https://meet.test", "kind": "microphone", "state": "ask-weekly" } ] }
            """, TestContext.Current.CancellationToken);
        using (var store = new SitePermissionStore(_folder))
        {
            Assert.Equal([new SitePermission(Site, PermissionKind.Camera, Granted)], store.List());
            store.Set(Site, PermissionKind.DisplayCapture, Denied);
        }

        var written = await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken);
        Assert.Contains("\"geolocation\"", written, StringComparison.Ordinal);
        Assert.Contains("\"ask-weekly\"", written, StringComparison.Ordinal);

        await File.WriteAllTextAsync(path, """{ "permissions": [ { "origin": "https://meet.test", "kind": "camera", "state": "gran""",
            TestContext.Current.CancellationToken);
        using (var store = new SitePermissionStore(_folder))
        {
            Assert.Empty(store.List());
            Assert.Equal(Prompt, store.Get(Site, PermissionKind.Camera));
            Assert.False(File.Exists(path));
            Assert.Single(Directory.GetFiles(_folder, SitePermissionStore.FileName + ".damaged-*"));
            store.Set(Site, PermissionKind.Camera, Granted);
        }

        using var reopened = new SitePermissionStore(_folder);
        Assert.Equal(Granted, reopened.Get(Site, PermissionKind.Camera));
    }
}
