namespace ManagedWebEngine.Host.Core.Tests;

/// <summary>The web view core against the scripted engine connection, without any UI framework.</summary>
public sealed class WebViewCoreTests
{
    private static readonly PageId Page = CoreHarness.Page;

    [Fact]
    public async Task The_first_viewport_creates_the_page_in_device_pixels_and_the_waiting_navigation_follows()
    {
        await using var harness = CoreHarness.Start(scale: 2);
        var core = harness.Core;

        Assert.Collection(harness.Engine.Sent,
            m => Assert.Equal(new CreatePage(Page, 800, 600, 2), m),
            m => Assert.Equal(new SetHistoryLength(Page, 1), m),
            m => Assert.Equal(new SetUserAgentMasks(Page, []), m),
            m => Assert.Equal("https://start.test/", Assert.IsType<Navigate>(m).Url));
        Assert.True(core.IsPageCreated);
        Assert.True(core.IsLoading);
        Assert.Equal("https://start.test/", core.Source);

        core.SetViewport(500, 300, 2);
        Assert.Equal(new Resize(Page, 1000, 600, 2), harness.Engine.Sent[^1]);
    }

    [Fact]
    public async Task Input_maps_to_host_messages_in_device_pixels_and_ctrl_v_asks_the_wrapper_for_the_clipboard()
    {
        await using var harness = CoreHarness.Start(scale: 2);
        var core = harness.Core;
        var pasteRequests = 0;
        core.PasteRequested += (_, _) => pasteRequests++;
        var sent = harness.Engine.Sent.Count;

        core.SendPointer(new WebViewPointerInput(PointerAction.Down, 10, 20.5, MouseButton.Left, MouseButtons.Left, Modifiers.Shift, 7));
        core.SendWheel(new WebViewWheelInput(5, 6, 0, 3, WheelDeltaMode.Line, Modifiers.None, 8));
        core.SendKey(new WebViewKeyInput(KeyAction.Down, "Tab", "Tab", Modifiers.Shift));
        core.SendText("ab");
        core.SendText(string.Empty);
        core.SendKey(new WebViewKeyInput(KeyAction.Down, "v", "v", Modifiers.Control));
        core.Paste("pasted");

        // Every input is numbered (#1460), the empty text sends nothing.
        Assert.Equal<HostMessage>([
            new PointerInput(Page, PointerAction.Down, 20, 41, MouseButton.Left, MouseButtons.Left, Modifiers.Shift, 7) { Sequence = 1 },
            new WheelInput(Page, 10, 12, 0, 3, WheelDeltaMode.Line, Modifiers.None, 8) { Sequence = 2 },
            new KeyInput(Page, KeyAction.Down, "Tab", "Tab", Modifiers.Shift, false, 0) { Sequence = 3 },
            new TextInput(Page, "ab") { Sequence = 4 },
            new KeyInput(Page, KeyAction.Down, "v", "v", Modifiers.Control, false, 0) { Sequence = 5 },
            new PasteText(Page, "pasted"),
        ], harness.Engine.Sent.Skip(sent));
        Assert.Equal(1, pasteRequests);
    }

    [Fact]
    public async Task History_walks_back_and_forward_and_pushed_entries_go_back_with_popstate()
    {
        await using var harness = CoreHarness.Start();
        var core = harness.Core;
        var states = 0;
        core.StateChanged += (_, _) => states++;

        core.Navigate("https://a.test/");
        Assert.True(core.CanGoBack);
        core.GoBack();
        Assert.Equal("https://start.test/", harness.LastNavigate.Url);
        Assert.Equal(("https://start.test/", false, true), (core.Source, core.CanGoBack, core.CanGoForward));
        core.GoForward();
        Assert.Equal("https://a.test/", harness.LastNavigate.Url);
        Assert.True(states > 0);

        var navigations = harness.Engine.Sent.OfType<Navigate>().Count();
        harness.Deliver(new HistoryEntryChanged(Page, "https://a.test/p1", "{\"n\":1}", false));
        Assert.Equal("https://a.test/p1", core.Source);
        Assert.Equal(new SetHistoryLength(Page, 3), harness.Engine.Sent.OfType<SetHistoryLength>().Last());
        harness.Deliver(new HistoryTraversalRequested(Page, -1));
        Assert.Equal(new PopState(Page, "https://a.test/", null), harness.Engine.Sent.OfType<PopState>().Last());
        Assert.Equal(navigations, harness.Engine.Sent.OfType<Navigate>().Count());
        Assert.Equal(["https://start.test/", "https://a.test/", "https://a.test/p1"], core.History.Entries);
    }

    [Fact]
    public async Task Navigation_events_and_load_state_follow_only_the_current_navigation()
    {
        await using var harness = CoreHarness.Start();
        var core = harness.Core;
        var events = new List<string>();
        core.NavigationStarted += (_, e) => events.Add($"started {e.Url}");
        core.NavigationCommitted += (_, e) => events.Add($"committed {e.Url} {core.Source}");
        core.TitleChanged += (_, e) => events.Add($"title {e.Title}");
        var navigation = harness.LastNavigate.Navigation;

        harness.Deliver(new NavigationStarted(Page, new NavigationId(99), "https://other.test/"));
        harness.Deliver(new NavigationStarted(Page, navigation, "https://start.test/"));
        harness.Deliver(new NavigationCommitted(Page, navigation, "https://start.test/home", 200));
        harness.Deliver(new TitleChanged(Page, "Home"));
        harness.Deliver(new LoadStateChanged(Page, navigation, LoadState.Complete));

        Assert.Equal(["started https://start.test/", "committed https://start.test/home https://start.test/home", "title Home"], events);
        Assert.Equal(("Home", false), (core.Title, core.IsLoading));
        Assert.Equal(["https://start.test/home"], core.History.Entries);
    }

    [Fact]
    public async Task The_favicon_follows_the_engine_and_a_committed_navigation_resets_it()
    {
        await using var harness = CoreHarness.Start();
        var core = harness.Core;
        var events = new List<string?>();
        core.FaviconChanged += (_, e) => events.Add(e.Favicon?.Url);
        var navigation = harness.LastNavigate.Navigation;
        harness.Deliver(new NavigationStarted(Page, navigation, "https://start.test/"));
        harness.Deliver(new NavigationCommitted(Page, navigation, "https://start.test/", 200));
        Assert.Null(core.Favicon);
        Assert.Empty(events);

        harness.Deliver(new FaviconChanged(Page, "https://start.test/favicon.ico", [1, 2, 3]));
        harness.Deliver(new FaviconChanged(Page, "https://start.test/unread.png", [4, 5]));
        Assert.Equal("https://start.test/unread.png", core.Favicon?.Url);
        Assert.Equal([4, 5], core.Favicon!.Png);

        core.Navigate("https://next.test/");
        var next = harness.LastNavigate.Navigation;
        harness.Deliver(new NavigationStarted(Page, next, "https://next.test/"));
        Assert.NotNull(core.Favicon);
        harness.Deliver(new NavigationCommitted(Page, next, "https://next.test/", 200));

        Assert.Null(core.Favicon);
        Assert.Equal(["https://start.test/favicon.ico", "https://start.test/unread.png", null], events);
    }

    [Fact]
    public async Task Every_message_of_the_page_is_passed_on_and_other_pages_are_not()
    {
        await using var harness = CoreHarness.Start();
        var received = new List<EngineMessage>();
        harness.Core.EngineMessageReceived += (_, message) => received.Add(message);

        harness.Engine.Deliver(new DomDocumentReplaced(new PageId(2)));
        harness.Deliver(new DomChildren(Page, 7, 0, [], []));
        harness.Deliver(new TitleChanged(Page, "Passed on"));

        Assert.Equal([typeof(DomChildren), typeof(TitleChanged)], received.Select(m => m.GetType()));
        Assert.Equal("Passed on", harness.Core.Title);
    }

    [Fact]
    public async Task A_clicked_link_navigates_unless_a_handler_takes_it()
    {
        await using var harness = CoreHarness.Start();
        var core = harness.Core;
        var clicked = new List<string>();
        core.LinkClicked += (_, e) =>
        {
            clicked.Add(e.Url);
            e.Handled = e.Url.StartsWith("mailto:", StringComparison.Ordinal);
        };

        harness.Deliver(new LinkClicked(Page, "https://start.test/next.html"));
        Assert.Equal("https://start.test/next.html", harness.LastNavigate.Url);
        Assert.Equal(["https://start.test/", "https://start.test/next.html"], core.History.Entries);
        Assert.True(core.CanGoBack);

        var sent = harness.Engine.Sent.Count;
        harness.Deliver(new LinkClicked(Page, "mailto:someone@a.test"));
        Assert.Equal(sent, harness.Engine.Sent.Count);
        Assert.Equal("https://start.test/next.html", core.Source);
        Assert.Equal(2, core.History.Entries.Count);
        Assert.Equal(["https://start.test/next.html", "mailto:someone@a.test"], clicked);
    }

    [Fact]
    public async Task A_new_window_without_a_handler_is_declined()
    {
        await using var harness = CoreHarness.Start();

        harness.Deliver(new NewWindowRequested(Page, 7, "https://start.test/popup", "", default, false, true));

        Assert.Equal(new DeclineNewWindow(Page, 7), harness.Engine.Sent.OfType<DeclineNewWindow>().Single());
        Assert.Equal(["https://start.test/"], harness.Core.History.Entries);
    }

    [Fact]
    public async Task A_new_window_from_a_handler_gets_its_own_page_with_the_opener_and_its_messages()
    {
        await using var harness = CoreHarness.Start();
        var popup = new WebViewCore(harness.Context);
        WebViewNewWindowRequestedEventArgs? asked = null;
        harness.Core.NewWindowRequested += (_, e) =>
        {
            asked = e;
            e.NewWindow = popup;
        };
        var closeRequested = 0;
        popup.WindowCloseRequested += (_, _) => closeRequested++;

        harness.Deliver(new NewWindowRequested(Page, 3, "https://start.test/login", "auth", new WindowFeatures(null, null, 480, 600, true),
            false, true, "POST", [1, 2], "text/plain"));
        popup.StartReading();
        popup.SetViewport(480, 600, 1);
        harness.Pump(() => harness.Engine.Sent.OfType<Navigate>().Any(n => n.Page == popup.Page));

        Assert.Equal("auth", asked!.Name);
        Assert.Equal(480, asked.Features.Width);
        Assert.NotEqual(Page, popup.Page);
        var create = harness.Engine.Sent.OfType<CreatePage>().Single(c => c.Page == popup.Page);
        Assert.Equal((Page, 3L), (create.Opener, create.OpenerRequest));
        var navigate = harness.Engine.Sent.OfType<Navigate>().Single(n => n.Page == popup.Page);
        Assert.Equal(("https://start.test/login", "POST"), (navigate.Url, navigate.Method));
        Assert.Empty(harness.Engine.Sent.OfType<DeclineNewWindow>());

        // The opener's core reads the connection and passes the popup's messages on.
        harness.Engine.Deliver(new TitleChanged(popup.Page, "Sign in"));
        harness.Engine.Deliver(new WindowCloseRequested(popup.Page));
        harness.Pump(() => closeRequested == 1);
        Assert.Equal("Sign in", popup.Title);
        Assert.Equal(string.Empty, harness.Core.Title);
        Assert.Equal(1, closeRequested);

        popup.ClosePage();
        harness.Pump(() => harness.Engine.Sent.OfType<ClosePage>().Any(c => c.Page == popup.Page));
    }

    [Fact]
    public async Task Popups_keep_getting_their_messages_when_the_opener_stops_reading_or_a_popup_in_between_closes()
    {
        await using var harness = CoreHarness.Start();
        var popups = new List<WebViewCore>();
        void Open(WebViewCore opener, long request)
        {
            var popup = new WebViewCore(harness.Context);
            opener.NewWindowRequested += (_, e) => e.NewWindow ??= popup;
            harness.Engine.Deliver(new NewWindowRequested(opener.Page, request, "https://start.test/popup" + request, "", default, false, true));
            harness.Pump(() => popup.Page != Page && popup.Source is not null);
            popup.StartReading();
            popup.SetViewport(200, 100, 1);
            popups.Add(popup);
        }

        // The opener opens a popup, which opens one of its own.
        Open(harness.Core, 1);
        Open(popups[0], 2);
        var (first, second) = (popups[0], popups[1]);

        // The opener's window closes: the first popup reads now, and still passes the opener's own messages on.
        harness.Core.StopReading();
        harness.Engine.Deliver(new TitleChanged(first.Page, "First"));
        harness.Engine.Deliver(new TitleChanged(second.Page, "Second"));
        harness.Engine.Deliver(new TitleChanged(Page, "Opener"));
        harness.Pump(() => first.Title == "First" && second.Title == "Second" && harness.Core.Title == "Opener");

        // The first popup closes (it was reading): the second keeps its messages, and the opener's view too.
        first.ClosePage();
        var closeRequested = 0;
        second.WindowCloseRequested += (_, _) => closeRequested++;
        harness.Engine.Deliver(new WindowCloseRequested(second.Page));
        harness.Engine.Deliver(new TitleChanged(Page, "Opener again"));
        harness.Pump(() => closeRequested == 1 && harness.Core.Title == "Opener again");

        // The opener's page closes as well: the second popup reads alone.
        harness.Core.ClosePage();
        harness.Engine.Deliver(new TitleChanged(second.Page, "Alone"));
        harness.Pump(() => second.Title == "Alone");
        second.StopReading();
    }

    [Fact]
    public async Task A_file_picker_request_is_cancelled_without_a_handler_and_answered_once_by_one()
    {
        await using var harness = CoreHarness.Start();
        harness.Deliver(new FilePickerRequested(Page, 3, [new FileAcceptToken(".txt")], Multiple: false, Directory: false));
        Assert.Equal(new FilesChosen(Page, 3, []), Assert.Single(harness.Engine.Sent.OfType<FilesChosen>()));

        WebViewFilePickerRequestedEventArgs? request = null;
        harness.Core.FilePickerRequested += (_, e) => request = e;
        harness.Deliver(new FilePickerRequested(Page, 4, [new FileAcceptToken("image/*"), new FileAcceptToken(".png")], true, false));
        Assert.NotNull(request);
        Assert.Equal(["image/*", ".png"], request.Accept);
        Assert.True(request.Multiple);
        Assert.False(request.Directory);
        Assert.Single(harness.Engine.Sent.OfType<FilesChosen>());

        // The handler answers later (after its dialog); a second answer is ignored.
        var path = Path.GetFullPath("photo.png");
        request.Choose([path]);
        request.Cancel();
        harness.Pump(() => harness.Engine.Sent.OfType<FilesChosen>().Count() == 2);
        Assert.Equal(new FilesChosen(Page, 4, [new ChosenFile(path)]), harness.Engine.Sent.OfType<FilesChosen>().Last());
        Assert.Equal(2, harness.Engine.Sent.OfType<FilesChosen>().Count());
    }

    [Fact]
    public async Task Continue_anyway_on_the_warning_page_goes_on_unless_a_handler_takes_it()
    {
        await using var harness = CoreHarness.Start();
        var requested = new List<string>();
        harness.Core.UnsafeUrlContinueRequested += (_, e) =>
        {
            requested.Add(e.Url);
            e.Handled = e.Threat == UrlThreat.Phishing;
        };

        harness.Deliver(new UnsafeUrlContinueRequested(Page, "https://bad.test/", UrlThreat.Malware));
        harness.Deliver(new UnsafeUrlContinueRequested(Page, "https://phish.test/", UrlThreat.Phishing));

        Assert.Equal(new ContinueToUnsafeUrl(Page, "https://bad.test/"), Assert.Single(harness.Engine.Sent.OfType<ContinueToUnsafeUrl>()));
        Assert.Equal(["https://bad.test/", "https://phish.test/"], requested);
    }

    [Fact]
    public async Task Continue_on_the_certificate_warning_page_goes_on_unless_a_handler_cancels_and_the_page_reports_not_secure()
    {
        await using var harness = CoreHarness.Start();
        var core = harness.Core;
        var requested = new List<WebViewCertificateErrorContinueRequestedEventArgs>();
        var unsafeUrl = 0;
        core.UnsafeUrlContinueRequested += (_, _) => unsafeUrl++;
        core.CertificateErrorContinueRequested += (_, e) =>
        {
            requested.Add(e);
            e.Cancel = e.Reason == CertificateErrorKind.NameMismatch;
        };
        var from = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        CertificateErrorContinueRequested Request(string url, string host, CertificateErrorKind reason, string fingerprint) =>
            new(Page, url, host, reason, "CN=" + host, "CN=" + host, from.ToUnixTimeMilliseconds(), from.AddYears(1).ToUnixTimeMilliseconds(),
                fingerprint);

        // Without a certificate error of the current navigation, a request (only the renderer sends it) goes nowhere.
        core.Navigate("https://router.test/");
        harness.Deliver(Request("https://router.test/", "router.test", CertificateErrorKind.Untrusted, "AB12"));
        Assert.Empty(requested);

        // The current navigation ended on the warning page: its URL's request reaches the handler, another URL's does not.
        harness.Deliver(new NavigationFailed(Page, harness.LastNavigate.Navigation, "https://router.test/", NavigationError.Certificate, "untrusted"));
        harness.Deliver(Request("https://bank.test/", "bank.test", CertificateErrorKind.Untrusted, "EF56"));
        harness.Deliver(Request("https://router.test/", "router.test", CertificateErrorKind.Untrusted, "AB12"));
        core.Navigate("https://nas.test/");
        harness.Deliver(new NavigationFailed(Page, harness.LastNavigate.Navigation, "https://nas.test/", NavigationError.Certificate, "name"));
        harness.Deliver(Request("https://nas.test/", "nas.test", CertificateErrorKind.NameMismatch, "CD34"));

        // The URL check's event and answer stay apart from the certificate's; the cancelled one sends nothing.
        Assert.Equal(new ContinueWithCertificateError(Page, "https://router.test/", "router.test", "AB12"),
            Assert.Single(harness.Engine.Sent.OfType<ContinueWithCertificateError>()));
        Assert.Empty(harness.Engine.Sent.OfType<ContinueToUnsafeUrl>());
        Assert.Equal(0, unsafeUrl);
        Assert.Equal(["router.test", "nas.test"], requested.Select(e => e.Host));
        Assert.Equal(("CN=router.test", from, "AB12"), (requested[0].Subject, requested[0].NotBefore, requested[0].Sha256Fingerprint));

        // The security state: not secure while the committed document came through an accepted invalid certificate.
        core.Navigate("https://router.test/");
        var navigation = harness.LastNavigate.Navigation;
        var changes = 0;
        core.StateChanged += (_, _) => changes++;
        harness.Deliver(new NavigationCommitted(Page, navigation, "https://router.test/", 200) { CertificateErrorAllowed = true });
        Assert.True(core.IsCertificateErrorAllowed);
        Assert.True(changes > 0);

        core.Navigate("https://example.test/");
        harness.Deliver(new NavigationCommitted(Page, harness.LastNavigate.Navigation, "https://example.test/", 200));
        Assert.False(core.IsCertificateErrorAllowed);
    }

    [Fact]
    public async Task Back_to_safety_goes_back_when_the_history_allows_it_and_otherwise_replaces_the_entry_with_about_blank()
    {
        await using var harness = CoreHarness.Start();
        var core = harness.Core;

        // The flagged page is the first entry: nothing to go back to, so about:blank takes its place.
        harness.Deliver(new UnsafeUrlBackRequested(Page, "https://start.test/"));
        Assert.Equal("about:blank", harness.LastNavigate.Url);
        Assert.Equal(["about:blank"], core.History.Entries);
        Assert.False(core.CanGoBack);

        core.Navigate("https://bad.test/");
        Assert.True(core.CanGoBack);
        harness.Deliver(new UnsafeUrlBackRequested(Page, "https://bad.test/"));
        Assert.False(core.CanGoBack);
        Assert.Equal("about:blank", harness.LastNavigate.Url);
        Assert.Equal(["about:blank", "https://bad.test/"], core.History.Entries);
    }

    [Fact]
    public async Task Push_state_and_back_follow_in_the_history_and_address_and_location_assigns_and_replaces()
    {
        await using var harness = CoreHarness.Start();
        var core = harness.Core;

        // The page pushed an entry with state, then replaced it: no load, the address follows.
        var navigations = harness.Engine.Sent.OfType<Navigate>().Count();
        harness.Deliver(new HistoryEntryChanged(Page, "https://start.test/p1", "{\"n\":1}", false));
        harness.Deliver(new HistoryEntryChanged(Page, "https://start.test/p1?x", "{\"n\":2}", true));
        Assert.Equal("https://start.test/p1?x", core.Source);
        Assert.Equal(["https://start.test/", "https://start.test/p1?x"], core.History.Entries);
        Assert.True(core.CanGoBack);
        Assert.Equal(new SetHistoryLength(Page, 2), harness.Engine.Sent.OfType<SetHistoryLength>().Last());

        // Back (the page's history.back()) goes to the first entry of the same document: popstate without state, no load.
        harness.Deliver(new HistoryTraversalRequested(Page, -1));
        Assert.Equal("https://start.test/", core.Source);
        Assert.Equal(new PopState(Page, "https://start.test/", null), harness.Engine.Sent.OfType<PopState>().Last());
        core.GoForward();
        Assert.Equal(new PopState(Page, "https://start.test/p1?x", "{\"n\":2}"), harness.Engine.Sent.OfType<PopState>().Last());
        Assert.Equal(navigations, harness.Engine.Sent.OfType<Navigate>().Count());

        // location.assign loads a new document; back from it to a pushed entry of the old document loads that document.
        harness.Deliver(new NavigationRequested(Page, "https://other.test/", false));
        Assert.Equal("https://other.test/", harness.LastNavigate.Url);
        core.GoBack();
        Assert.Equal("https://start.test/p1?x", harness.LastNavigate.Url);

        // location.replace replaces the current entry.
        harness.Deliver(new NavigationRequested(Page, "https://start.test/replaced", true));
        Assert.Equal("https://start.test/replaced", harness.LastNavigate.Url);
        Assert.Equal(["https://start.test/", "https://start.test/replaced", "https://other.test/"], core.History.Entries);

        // history.go(0) reloads.
        harness.Deliver(new HistoryTraversalRequested(Page, 0));
        Assert.IsType<Reload>(harness.Engine.Sent[^1]);
    }

    [Fact]
    public async Task A_refresh_replaces_the_refreshing_page_so_back_does_not_return_to_it()
    {
        await using var harness = CoreHarness.Start();
        var core = harness.Core;
        harness.Deliver(new NavigationRequested(Page, "https://start.test/refreshing", false));
        Assert.Equal(["https://start.test/", "https://start.test/refreshing"], core.History.Entries);

        // The engine's meta refresh (#1293) asks with Replace: the refreshing page's entry becomes the target.
        harness.Deliver(new NavigationRequested(Page, "https://start.test/target", true));

        Assert.Equal("https://start.test/target", harness.LastNavigate.Url);
        Assert.Equal(["https://start.test/", "https://start.test/target"], core.History.Entries);
        core.GoBack();
        Assert.Equal("https://start.test/", harness.LastNavigate.Url);
    }

    [Fact]
    public async Task After_going_back_a_pushed_entry_drops_the_forward_entries_and_the_engine_gets_the_length_again()
    {
        await using var harness = CoreHarness.Start();
        var core = harness.Core;

        // Entries A, B, C of one document (pushState), then back to B and pushState(D): C goes, the length stays 3, and the
        // engine (which counted D on top) is told 3 again.
        harness.Deliver(new HistoryEntryChanged(Page, "https://start.test/b", null, false));
        harness.Deliver(new HistoryEntryChanged(Page, "https://start.test/c", null, false));
        harness.Deliver(new HistoryTraversalRequested(Page, -1));
        Assert.Equal("https://start.test/b", core.Source);
        var sent = harness.Engine.Sent.Count;

        harness.Deliver(new HistoryEntryChanged(Page, "https://start.test/d", "{\"d\":1}", false));

        Assert.Equal(["https://start.test/", "https://start.test/b", "https://start.test/d"], core.History.Entries);
        Assert.Equal(new SetHistoryLength(Page, 3), Assert.Single(harness.Engine.Sent.Skip(sent).OfType<SetHistoryLength>()));
        Assert.False(core.CanGoForward);
    }

    [Fact]
    public async Task A_submitted_form_navigates_with_its_method_and_body_into_a_new_history_entry()
    {
        await using var harness = CoreHarness.Start();

        harness.Deliver(new FormSubmitted(Page, "https://start.test/echo", "POST", [97, 61, 49], "application/x-www-form-urlencoded"));

        var navigate = harness.LastNavigate;
        Assert.Equal(("https://start.test/echo", "POST", "a=1", "application/x-www-form-urlencoded"),
            (navigate.Url, navigate.Method, System.Text.Encoding.ASCII.GetString(navigate.Body!), navigate.ContentType));
        Assert.Equal(["https://start.test/", "https://start.test/echo"], harness.Core.History.Entries);
    }

    [Fact]
    public async Task Reload_stop_and_engine_faults()
    {
        await using var harness = CoreHarness.Start();
        var core = harness.Core;
        string? error = null;
        core.Error += (_, e) => error = e.Message;

        core.Reload();
        Assert.IsType<Reload>(harness.Engine.Sent[^1]);
        Assert.True(core.IsLoading);
        core.Stop();
        Assert.Equal(new Stop(Page), harness.Engine.Sent[^1]);
        Assert.False(core.IsLoading);

        core.Reload();
        harness.Deliver(new EngineFault(Page, "boom"));
        Assert.Contains("boom", error);
        Assert.False(core.IsLoading);
    }

    [Fact]
    public async Task Before_the_page_exists_reload_and_stop_send_nothing_and_a_navigation_waits()
    {
        var context = new QueueContext();
        var engine = new TestDoubles.ScriptedEngineConnection();
        var core = new WebViewCore(context) { Connection = engine };

        core.Reload();
        core.Stop();
        core.Navigate("https://later.test/");
        Assert.Empty(engine.Sent);
        Assert.Equal("https://later.test/", core.Source);

        core.SetViewport(0, 300, 1);
        Assert.Empty(engine.Sent);
        core.SetViewport(400, 300, 1);
        Assert.Equal("https://later.test/", Assert.IsType<Navigate>(engine.Sent[^1]).Url);
        await engine.DisposeAsync();
    }

    [Fact]
    public async Task Zoom_scales_the_device_scale_is_clamped_and_keeps_the_scroll_position_proportionally()
    {
        await using var harness = CoreHarness.Start();
        var core = harness.Core;
        var created = Assert.IsType<CreatePage>(harness.Engine.Sent[0]);
        harness.Deliver(new DocumentSizeChanged(Page, 400, 2000));
        harness.Deliver(new ScrollPositionChanged(Page, 0, 500));
        Assert.Equal((2000 - 300, 300), (core.Scrollbar.Maximum, core.Scrollbar.ViewportSize));

        core.ZoomFactor = 2;
        Assert.Equal(new Resize(Page, created.Width, created.Height, 2), harness.Engine.Sent[^1]);
        Assert.Equal((2000 - 150, 150), (core.Scrollbar.Maximum, core.Scrollbar.ViewportSize));

        // A frame still at the old scale changes nothing; the first one at the new scale brings the new document height.
        var old = harness.Engine.DeliverFrame(Page, 1, 1, new byte[4]);
        harness.Pump(() => harness.Engine.Sent.Contains(new FrameAck(Page, old.FrameId)));
        Assert.Empty(harness.Engine.Sent.OfType<ScrollTo>());
        harness.Deliver(new DocumentSizeChanged(Page, 200, 3000));
        var zoomed = harness.Engine.DeliverFrame(Page, 1, 1, new byte[4], deviceScale: 2);
        harness.Pump(() => harness.Engine.Sent.OfType<ScrollTo>().Any());
        Assert.Equal(new ScrollTo(Page, 0, 750), Assert.Single(harness.Engine.Sent.OfType<ScrollTo>()));
        Assert.Contains(new FrameAck(Page, zoomed.FrameId), harness.Engine.Sent);
        Assert.Equal(zoomed, core.LastFrame);

        core.ZoomFactor = 10;
        Assert.Equal(WebViewCore.MaxZoomFactor, core.ZoomFactor);
        core.ZoomFactor = 0.1;
        Assert.Equal(WebViewCore.MinZoomFactor, core.ZoomFactor);
        Assert.Equal(new Resize(Page, created.Width, created.Height, 0.25f), harness.Engine.Sent[^1]);
        var sent = harness.Engine.Sent.Count;
        core.ZoomFactor = 0.2;
        Assert.Equal(sent, harness.Engine.Sent.Count);
    }

    [Fact]
    public async Task A_frame_is_copied_without_the_row_padding_raised_on_the_context_and_acked()
    {
        await using var harness = CoreHarness.Start();
        var core = harness.Core;
        var raisedOnContext = false;
        core.FrameReceived += (_, _) => raisedOnContext = SynchronizationContext.Current == harness.Context;

        // Two pixels wide, rows of 12 bytes (one pixel of padding) through the stride the frame names.
        var pixels = new byte[] { 1, 2, 3, 255, 4, 5, 6, 255, 9, 9, 9, 9, 7, 8, 9, 255, 10, 11, 12, 255, 9, 9, 9, 9 };
        var ready = new FrameReady(Page, 41, 2, 2, 1, new FrameBufferHandle(0, 12, pixels.Length));
        var padded = harness.Engine.DeliverFrame(Page, 3, 2, pixels);
        harness.Pump(() => harness.Engine.Sent.Contains(new FrameAck(Page, padded.FrameId)));
        Assert.True(raisedOnContext);
        Assert.Equal(padded, core.LastFrame);
        Assert.Equal((3, 2, 1f, 12), (core.Frame!.Width, core.Frame.Height, core.Frame.Scale, core.Frame.Stride));
        Assert.Equal(pixels, core.Frame.Pixels);

        harness.Deliver(ready with { Buffer = padded.Buffer });
        Assert.Equal([1, 2, 3, 255, 4, 5, 6, 255, 7, 8, 9, 255, 10, 11, 12, 255], core.Frame.Pixels);
        Assert.Contains(new FrameAck(Page, 41), harness.Engine.Sent);
    }

    [Fact]
    public async Task A_drawn_frame_with_new_input_reports_its_host_time_once()
    {
        await using var harness = CoreHarness.Start();
        var core = harness.Core;
        var frame = harness.Engine.DeliverFrame(Page, 1, 1, new byte[4]);
        harness.Pump(() => harness.Engine.Sent.Contains(new FrameAck(Page, frame.FrameId)));

        // A frame without new input: drawing it reports nothing.
        core.FramePresented();
        Assert.Empty(harness.Engine.Sent.OfType<FramePresented>());

        // A frame that shows input 7: its first drawing reports the time since its arrival, later drawings nothing.
        harness.Deliver(frame with { FrameId = 2, InputSequence = 7, InputReceivedUs = 1_000, ReadyUs = 3_000 });
        core.FramePresented();
        core.FramePresented();
        var presented = Assert.Single(harness.Engine.Sent.OfType<FramePresented>());
        Assert.Equal((2L, 7L), (presented.FrameId, presented.InputSequence));
        Assert.InRange(presented.HostMs, 0, 60_000);

        // The same input in a later frame is not new.
        harness.Deliver(frame with { FrameId = 3, InputSequence = 7, InputReceivedUs = 0, ReadyUs = 4_000 });
        core.FramePresented();
        Assert.Single(harness.Engine.Sent.OfType<FramePresented>());
    }

    [Fact]
    public async Task A_popups_frame_with_input_is_measured_by_the_popups_core_not_by_the_openers()
    {
        await using var harness = CoreHarness.Start();
        var popup = new WebViewCore(harness.Context);
        harness.Core.NewWindowRequested += (_, e) => e.NewWindow = popup;
        harness.Deliver(new NewWindowRequested(Page, 3, "https://start.test/popup", "", default, false, true));
        popup.StartReading();
        popup.SetViewport(200, 100, 1);
        harness.Pump(() => harness.Engine.Sent.OfType<Navigate>().Any(n => n.Page == popup.Page));

        // The opener's core reads the connection and passes the popup's frame on: only the popup's drawing reports it.
        var frame = harness.Engine.DeliverFrame(popup.Page, 1, 1, new byte[4]);
        harness.Pump(() => harness.Engine.Sent.Contains(new FrameAck(popup.Page, frame.FrameId)));
        harness.Engine.Deliver(frame with { FrameId = 2, InputSequence = 9, InputReceivedUs = 1_000, ReadyUs = 2_000 });
        harness.Pump(() => popup.LastFrame?.FrameId == 2);
        harness.Core.FramePresented();
        Assert.Empty(harness.Engine.Sent.OfType<FramePresented>());
        popup.FramePresented();
        var presented = Assert.Single(harness.Engine.Sent.OfType<FramePresented>());
        Assert.Equal((popup.Page, 2L, 9L), (presented.Page, presented.FrameId, presented.InputSequence));
    }

    [Fact]
    public async Task A_crashed_page_holds_the_crash_state_until_reload_restarts_it()
    {
        await using var harness = CoreHarness.Start();
        var core = harness.Core;
        WebViewCrashedEventArgs? crashed = null;
        core.Crashed += (_, e) => crashed = e;

        harness.Deliver(new PageCrashed(Page, PageCrashReason.Unresponsive, "The renderer process did not respond for 10 s and was ended."));
        Assert.Equal(PageCrashReason.Unresponsive, crashed!.Reason);
        Assert.Equal((true, false, PageCrashReason.Unresponsive), (core.IsCrashed, core.IsLoading, core.CrashReason));
        Assert.Equal("This page is not responding", core.CrashHeading);
        Assert.StartsWith("The renderer process did not respond", core.CrashDetails);

        core.Reload();
        Assert.IsType<Reload>(harness.Engine.Sent[^2]);
        Assert.Equal(new SetHistoryLength(Page, 1), harness.Engine.Sent[^1]);
        Assert.False(core.IsCrashed);
        Assert.True(core.IsLoading);
    }

    [Fact]
    public async Task A_page_ended_by_its_memory_limit_names_that_on_the_crash_page()
    {
        await using var harness = CoreHarness.Start(startUrl: null);
        var core = harness.Core;
        harness.Deliver(new PageCrashed(Page, PageCrashReason.OutOfMemory, "The renderer process ran out of memory and ended."));

        Assert.Equal((true, PageCrashReason.OutOfMemory), (core.IsCrashed, core.CrashReason));
        Assert.Equal("This page ran out of memory", core.CrashHeading);
        Assert.StartsWith("The renderer process ran out of memory and ended.", core.CrashDetails, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reload_of_a_crashed_page_without_url_restarts_it_without_loading()
    {
        await using var harness = CoreHarness.Start(startUrl: null);
        var core = harness.Core;
        harness.Deliver(new PageCrashed(Page, PageCrashReason.Exited, "The renderer process ended unexpectedly (exit code 137)."));
        Assert.Equal("This page crashed", core.CrashHeading);

        core.Reload();

        Assert.IsType<Reload>(harness.Engine.Sent[^2]);
        Assert.Equal(new SetHistoryLength(Page, 1), harness.Engine.Sent[^1]);
        Assert.False(core.IsCrashed);
        Assert.False(core.IsLoading);
    }

    [Fact]
    public async Task A_navigation_ends_the_crash_state_and_tells_the_new_renderer_the_history_length()
    {
        await using var harness = CoreHarness.Start();
        var core = harness.Core;
        harness.Deliver(new PageCrashed(Page, PageCrashReason.Exited, "Gone."));

        core.Navigate("https://after.test/");

        Assert.Equal("https://after.test/", Assert.IsType<Navigate>(harness.Engine.Sent[^2]).Url);
        Assert.Equal(new SetHistoryLength(Page, 2), harness.Engine.Sent[^1]);
        Assert.False(core.IsCrashed);
    }

    [Fact]
    public async Task Clipboard_cursor_scroll_console_and_faults_are_raised_as_events()
    {
        await using var harness = CoreHarness.Start();
        var core = harness.Core;
        var events = new List<string>();
        core.CopyRequested += (_, e) => events.Add($"copy {e.Text}");
        core.CursorChanged += (_, _) => events.Add($"cursor {core.Cursor}");
        core.ScrollChanged += (_, _) => events.Add($"scroll {core.ScrollY} {core.Scrollbar.Value}");
        core.ConsoleMessageReceived += (_, e) => events.Add($"console {e.Level} {e.Text}");
        core.Error += (_, e) => events.Add($"error {e.Message}");
        // Another page's message is not the view's: no event.
        harness.Engine.Deliver(new DomDocumentReplaced(new PageId(2)));

        harness.Deliver(new CopyToClipboard(Page, "copied"));
        harness.Deliver(new CursorChanged(Page, CursorKind.Pointer));
        harness.Deliver(new ScrollPositionChanged(Page, 0, 40));
        harness.Deliver(new ConsoleMessage(Page, ConsoleLevel.Warn, "careful", "https://start.test/a.js", 3));
        harness.Deliver(new EngineFault(Page, "boom"));

        Assert.Equal(["copy copied", "cursor Pointer", "scroll 40 40", "console Warn careful", "error The engine reported an error: boom"],
            events);
    }

    [Fact]
    public async Task Find_find_next_and_stop_find_go_to_the_engine_and_its_results_are_raised()
    {
        await using var harness = CoreHarness.Start();
        var core = harness.Core;
        var results = new List<string>();
        core.FindResultChanged += (_, e) => results.Add($"{e.ActiveMatchOrdinal} of {e.Matches} {e.FinalUpdate}");

        // Without a search, find next has nothing to look for.
        core.FindNext();
        core.Find("Hello", new FindOptions { MatchCase = true });
        core.FindNext(forward: false);
        core.StopFind(keepSelection: true);
        core.FindNext();
        harness.Pump(() => harness.Engine.Sent.OfType<StopFind>().Any());
        harness.Deliver(new FindResult(Page, 12, 3, true));

        Assert.Equal<HostMessage>([new Find(Page, "Hello", true, true, false), new Find(Page, "Hello", false, true, true), new StopFind(Page, true)],
            [.. harness.Engine.Sent.Where(message => message is Find or StopFind)]);
        Assert.Equal(["3 of 12 True"], results);
    }

    [Fact]
    public async Task The_accessibility_mirror_fills_only_after_it_is_enabled_and_follows_changes_and_focus()
    {
        await using var harness = CoreHarness.Start();
        var core = harness.Core;
        var mirror = core.Accessibility;
        var changes = new List<AccessibilityMirrorChangedEventArgs>();
        mirror.Changed += (_, e) => changes.Add(e);

        harness.Deliver(new AccessibilityTreeChanged(Page, [Node(1, 0, 0, "document", "Ignored")], []));
        Assert.Equal(0, mirror.Count);

        core.EnableAccessibility();
        var request = Assert.IsType<GetAccessibilityTree>(harness.Engine.Sent[^1]);
        harness.Deliver(new AccessibilityTree(Page, request.RequestId, [
            Node(1, 0, 0, "document", "Start"),
            Node(3, 1, 1, "link", "Next page", AccessibilityStates.Focusable | AccessibilityStates.Focused, y: 150),
            Node(2, 1, 0, "heading", "Welcome", y: 110),
        ]));
        Assert.True(Assert.Single(changes).DocumentReplaced);
        Assert.Equal((1, 3), (mirror.RootId, mirror.FocusedId));
        Assert.Equal([2, 3], mirror.ChildIdsOf(1));

        harness.Deliver(new ScrollPositionChanged(Page, 0, 100));
        core.ZoomFactor = 2;
        Assert.Equal(new WebViewRect(20, 100, 160, 40), core.NodeBounds(mirror.NodeOf(3)!.Value));

        harness.Deliver(new AccessibilityTreeChanged(Page, [
            Node(2, 1, 0, "heading", "Welcome back", AccessibilityStates.Focusable | AccessibilityStates.Focused, y: 110),
            Node(4, 1, 1, "button", "Sign in", y: 200),
        ], [3]));
        var change = changes[^1];
        Assert.False(change.DocumentReplaced);
        Assert.Equal([1], change.ChildrenChanged);
        Assert.Equal(("Welcome", "Welcome back"), (Assert.Single(change.Updated).Old.Name, change.Updated[0].New.Name));
        Assert.True(change.FocusChanged);
        Assert.Equal((2, false), (mirror.FocusedId, mirror.Contains(3)));

        core.PerformAccessibilityAction(4, AccessibilityAction.Click);
        Assert.Equal(new PerformAccessibilityAction(Page, 4, AccessibilityAction.Click), harness.Engine.Sent[^1]);
    }

    [Fact]
    public async Task The_scrollbar_geometry_hit_tests_pages_and_drags()
    {
        await using var harness = CoreHarness.Start();
        var core = harness.Core;
        harness.Deliver(new DocumentSizeChanged(Page, 400, 1200));
        harness.Deliver(new ScrollPositionChanged(Page, 0, 450));
        var scrollbar = core.Scrollbar;
        var track = new WebViewRect(400, 0, 12, 300);

        // The thumb is a quarter of the track (300 of 1200 CSS px), halfway down (450 of 900).
        Assert.Equal(new WebViewRect(400, 112.5, 12, 75), scrollbar.ThumbBounds(track));
        Assert.Equal(ScrollbarPart.TrackAbove, scrollbar.HitTest(track, 405, 10));
        Assert.Equal(ScrollbarPart.Thumb, scrollbar.HitTest(track, 405, 150));
        Assert.Equal(ScrollbarPart.TrackBelow, scrollbar.HitTest(track, 405, 290));
        Assert.Equal(ScrollbarPart.None, scrollbar.HitTest(track, 10, 150));

        scrollbar.Press(track, 405, 290);
        Assert.Equal(new ScrollTo(Page, 0, 450 + 262.5f), harness.Engine.Sent[^1]);

        Assert.Equal(ScrollbarPart.Thumb, scrollbar.Press(track, 405, 150));
        scrollbar.Drag(track, 150 + 22.5);
        Assert.Equal(new ScrollTo(Page, 0, 450 + 90), harness.Engine.Sent[^1]);
        scrollbar.Drag(track, 1000);
        Assert.Equal(new ScrollTo(Page, 0, 900), harness.Engine.Sent[^1]);
        scrollbar.Release();
        Assert.False(scrollbar.IsDragging);
    }

    private static AccessibilityNode Node(int id, int parent, int index, string role, string name, AccessibilityStates states = default,
        float y = 0) =>
        new(id, parent, index, role, name, string.Empty, string.Empty, states, 0, 10, y, 80, 20);

    [Fact]
    public async Task Continue_as_firefox_adds_the_site_to_the_list_by_default_and_the_mask_events_follow()
    {
        var masks = new UserAgentMaskList();
        await using var harness = CoreHarness.Start(startUrl: null);
        var core = harness.Core;
        core.UserAgentMasks = masks;
        core.Navigate("https://www.example.com/");
        var events = new List<string>();
        core.UserAgentMaskActive += (_, e) => events.Add($"active {e.Site} {e.MaskUserAgent}");
        core.UserAgentMaskEnded += (_, e) => events.Add($"ended {e.Site} {e.MaskUserAgent}");

        core.ShowUserAgentMaskWarning();
        Assert.Equal(new ShowUserAgentMaskWarning(Page), harness.Engine.Sent[^1]);

        harness.Deliver(new UserAgentMaskRequested(Page, "example.com", "own", "firefox"));
        Assert.Equal(["example.com"], masks.Sites);
        Assert.Equal(new SetUserAgentMasks(Page, [new UserAgentMaskSite("example.com")]), harness.Engine.Sent[^1]);
        Assert.False(core.IsUserAgentMasked);

        harness.Deliver(new UserAgentMaskActive(Page, "example.com", "firefox"));
        Assert.True(core.IsUserAgentMasked);
        Assert.Equal("example.com", core.MaskedSite);

        // Another site: the engine ends the mask.
        harness.Deliver(new UserAgentMaskEnded(Page, "example.com"));
        Assert.False(core.IsUserAgentMasked);
        Assert.Null(core.MaskedSite);
        Assert.Equal(["active example.com firefox", "ended example.com firefox"], events);

        // Confirmed again for a site on the list already: the page still gets the list, which loads the warning page's URL.
        var sent = harness.Engine.Sent.Count;
        harness.Deliver(new UserAgentMaskRequested(Page, "example.com", "own", "firefox"));
        Assert.Equal(sent + 1, harness.Engine.Sent.Count);
        Assert.Equal(new SetUserAgentMasks(Page, [new UserAgentMaskSite("example.com")]), harness.Engine.Sent[^1]);
    }

    [Fact]
    public async Task A_handler_that_cancels_keeps_the_site_off_the_list()
    {
        var masks = new UserAgentMaskList();
        await using var harness = CoreHarness.Start();
        harness.Core.UserAgentMasks = masks;
        WebViewUserAgentMaskRequestedEventArgs? asked = null;
        harness.Core.UserAgentMaskRequested += (_, e) =>
        {
            asked = e;
            e.Cancel = true;
        };
        var sent = harness.Engine.Sent.Count;

        harness.Deliver(new UserAgentMaskRequested(Page, "example.com", "own", "firefox"));

        Assert.Equal(("example.com", "own", "firefox"), (asked!.Site, asked.OwnUserAgent, asked.MaskUserAgent));
        Assert.Empty(masks.Sites);
        Assert.Equal(sent, harness.Engine.Sent.Count);
    }

    [Fact]
    public async Task Two_cores_share_a_list_and_each_sends_every_change_to_its_page_and_ending_a_mask_reloads()
    {
        Assert.Same(UserAgentMaskList.Default, new WebViewCore().UserAgentMasks);
        var masks = new UserAgentMaskList();
        masks.Add("kept.test");
        await using var first = CoreHarness.Start(startUrl: null);
        await using var second = CoreHarness.Start(startUrl: null);
        first.Core.UserAgentMasks = masks;
        second.Core.UserAgentMasks = masks;
        Assert.Equal(new SetUserAgentMasks(Page, [new UserAgentMaskSite("kept.test")]), first.Engine.Sent[^1]);
        Assert.Equal(new SetUserAgentMasks(Page, [new UserAgentMaskSite("kept.test")]), second.Engine.Sent[^1]);

        first.Core.Navigate("https://www.example.com/");
        first.Deliver(new UserAgentMaskRequested(Page, "Example.com", "own", "firefox"));
        var both = new SetUserAgentMasks(Page, [new UserAgentMaskSite("example.com"), new UserAgentMaskSite("kept.test")]);
        Assert.Equal(both, first.Engine.Sent[^1]);
        second.Pump(() => second.Engine.Sent[^1].Equals(both));

        // Ending the mask: the list without the site goes to the page before the reload.
        first.Core.EndUserAgentMask("example.com");
        var kept = new SetUserAgentMasks(Page, [new UserAgentMaskSite("kept.test")]);
        Assert.Equal(kept, first.Engine.Sent[^2]);
        Assert.IsType<Reload>(first.Engine.Sent[^1]);
        second.Pump(() => second.Engine.Sent[^1].Equals(kept));
        Assert.Equal(["kept.test"], masks.Sites);

        // A stopped core no longer follows the list.
        second.Core.StopReading();
        var sent = second.Engine.Sent.Count;
        masks.Add("other.test");
        second.Context.RunPending();
        Assert.Equal(sent, second.Engine.Sent.Count);
    }

    [Fact]
    public async Task The_test_mode_is_sent_with_the_page_before_its_first_navigation()
    {
        var context = new QueueContext();
        var engine = new TestDoubles.ScriptedEngineConnection();
        var core = new WebViewCore(context) { Connection = engine, UserAgentMasks = new UserAgentMaskList(), UserAgentMaskTest = true };
        core.Navigate("https://www.example.com/");
        core.StartReading();
        core.SetViewport(400, 300, 1);

        Assert.Collection(engine.Sent,
            m => Assert.IsType<CreatePage>(m),
            m => Assert.IsType<SetHistoryLength>(m),
            m => Assert.Equal(new SetUserAgentMasks(Page, []), m),
            m => Assert.Equal(new SetUserAgentMaskTest(Page, true), m),
            m => Assert.Equal("https://www.example.com/", Assert.IsType<Navigate>(m).Url));

        core.UserAgentMaskTest = false;
        Assert.Equal(new SetUserAgentMaskTest(Page, false), engine.Sent[^1]);
        core.StopReading();
        await engine.DisposeAsync();
    }
}
