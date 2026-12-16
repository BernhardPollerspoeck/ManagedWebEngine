using ManagedWebEngine.Contracts.Tests.Net;
using ManagedWebEngine.Host;
using Session = ManagedWebEngine.Core.Tests.TextSelectionTests.Session;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// The password manager hooks (#1392): login forms found with their fields, kinds and boxes; logins submitted by the person
/// (button, Enter, requestSubmit, the SPA pattern), never a password a script set, once per entered password; the host's fill.
/// </summary>
public sealed class LoginHookTests
{
    private static readonly PageId Page = TextSelectionTests.Page;

    private const string Style = "<style>body{margin:0;font:16px/20px sans-serif}input,button{position:absolute;left:0;margin:0;"
        + "box-sizing:border-box;width:150px;height:20px;border:1px solid}</style>";

    private const string SignIn = Style + """
        <form id="login" action="http://127.0.0.1:9/session" method="post">
          <input id="user" name="user" style="top:0">
          <input id="pass" name="pass" type="password" style="top:30px">
          <button id="go" style="top:60px">Sign in</button>
        </form>
        <script>
          window.log = [];
          for (const id of ['user', 'pass']) {
            document.getElementById(id).addEventListener('input', e => log.push(id + ':input:' + e.target.value));
            document.getElementById(id).addEventListener('change', e => log.push(id + ':change'));
          }
        </script>
        """;

    // The forms are found with the first frame, which may come before the page is complete.
    private static async Task<LoginFormsFound> FoundAsync(Session session, Func<LoginFormsFound, bool>? filter = null)
    {
        filter ??= m => m.Forms.Length > 0;
        return session.Received.OfType<LoginFormsFound>().FirstOrDefault(filter) ?? await session.ReadUntilAsync(filter);
    }

    // The newest login reported, also one that came before the answer to a script.
    private static async Task<LoginSubmitted> LoginAsync(Session session, int before)
    {
        await session.SyncAsync();
        return session.Received.Skip(before).OfType<LoginSubmitted>().Single();
    }

    private static async Task TypeAsync(Session session, float x, float y, string text, long time)
    {
        await session.ClickAsync(x, y, time);
        await session.KeyAsync("End", Modifiers.None);
        await session.SendAsync(new TextInput(Page, text));
    }

    private static long s_request = 1000;

    private static async Task<string> EvalAsync(Session session, string expression)
    {
        var id = Interlocked.Increment(ref s_request);
        await session.SendAsync(new EvaluateScript(Page, id, expression, true, false, null));
        var result = await session.ReadUntilAsync<ScriptEvaluated>(m => m.RequestId == id);
        return result.Result?.Json is { } json ? System.Text.Json.JsonSerializer.Deserialize<string>(json) ?? string.Empty : string.Empty;
    }

    [Fact]
    public async Task A_sign_in_form_is_found_with_its_fields_kinds_and_boxes()
    {
        await using var session = await Session.OpenAsync(SignIn, scripts: true);

        var found = await FoundAsync(session);
        Assert.Equal("null", found.FrameOrigin);
        Assert.Equal("0", found.FrameId);
        var form = Assert.Single(found.Forms);
        Assert.Equal("http://127.0.0.1:9", form.ActionOrigin);
        Assert.Equal(LoginFieldKind.Username, form.Username!.Value.Kind);
        Assert.Equal(new BoxRect(0, 0, 150, 20), form.Username.Value.Bounds);
        var password = Assert.Single(form.Passwords);
        Assert.Equal(LoginFieldKind.CurrentPassword, password.Kind);
        Assert.Equal(new BoxRect(0, 30, 150, 20), password.Bounds);
    }

    [Fact]
    public async Task Sign_up_change_and_formless_groups_get_their_kinds()
    {
        const string html = Style + """
            <form id="up"><input autocomplete="email" type="email" name="mail"><input name="other">
              <input type="password" autocomplete="new-password"><input type="password" autocomplete="new-password"></form>
            <form id="change"><input type="password"><input type="password"><input type="password"></form>
            <div id="loose"><input id="name"><input type="password"></div>
            """;
        await using var session = await Session.OpenAsync(html);

        var forms = (await FoundAsync(session)).Forms;
        Assert.Equal(3, forms.Length);
        Assert.Equal([LoginFieldKind.NewPassword, LoginFieldKind.NewPassword], forms[0].Passwords.Select(p => p.Kind));
        Assert.Equal("email", forms[0].Username!.Value.Autocomplete);
        Assert.Equal([LoginFieldKind.CurrentPassword, LoginFieldKind.NewPassword, LoginFieldKind.NewPassword], forms[1].Passwords.Select(p => p.Kind));
        Assert.Null(forms[1].Username);
        Assert.Equal(LoginFieldKind.CurrentPassword, Assert.Single(forms[2].Passwords).Kind);
        Assert.NotNull(forms[2].Username);
    }

    [Fact]
    public async Task Fields_a_script_inserts_later_and_a_form_in_a_same_process_iframe_are_found()
    {
        const string html = Style + """
            <iframe style="position:absolute;left:200px;top:10px;width:180px;height:80px;border:0"
              srcdoc="<body style='margin:0'><form><input style='display:block;width:100px;height:20px;margin:0'><input type='password' style='display:block;width:100px;height:20px;margin:0'></form>"></iframe>
            <script>setTimeout(() => document.body.insertAdjacentHTML('beforeend', '<form><input><input type=password></form>'), 50);</script>
            """;
        await using var session = await Session.OpenAsync(html, scripts: true);

        var frame = await FoundAsync(session, m => m.FrameId != "0" && m.Forms.Length > 0);
        // The frame's fields keep the user agent's padding and border: 24 px high, the password field below the first.
        Assert.Equal(new BoxRect(200, 34, 106, 24), Assert.Single(Assert.Single(frame.Forms).Passwords).Bounds);
        var top = await FoundAsync(session, m => m.FrameId == "0" && m.Forms.Length > 0);
        Assert.Single(top.Forms);
    }

    [Fact]
    public async Task Typing_and_clicking_submit_reports_the_login_once_and_focus_is_reported()
    {
        await using var session = await Session.OpenAsync(SignIn, scripts: true);
        var form = Assert.Single((await FoundAsync(session)).Forms);

        await session.ClickAsync(10, 10, 1000);
        var focused = await session.ReadUntilAsync<LoginFieldFocused>();
        Assert.Equal((form.FormId, LoginFieldKind.Username), (focused.FormId, focused.Field.Kind));
        await session.SendAsync(new TextInput(Page, "alice"));
        await TypeAsync(session, 10, 40, "s3cret", 2000);
        await session.ClickAsync(10, 70, 3000);
        var login = await session.ReadUntilAsync<LoginSubmitted>();
        Assert.Equal(("alice", "s3cret", (string?)null, LoginSubmissionKind.SignIn), (login.Username, login.Password, login.NewPassword, login.Kind));
        Assert.Equal("http://127.0.0.1:9/session", login.ActionUrl);
        Assert.DoesNotContain("s3cret", login.ToString(), StringComparison.Ordinal);

        // The same password again (Enter, requestSubmit): no second report.
        await session.KeyAsync("Enter", Modifiers.None);
        await EvalAsync(session, "document.getElementById('login').requestSubmit(), 'x'");
        Assert.Empty((await session.SyncAsync()).OfType<LoginSubmitted>());

        // A new password with Enter, and another with requestSubmit: each reported.
        await TypeAsync(session, 10, 40, "2", 4000);
        await session.KeyAsync("Enter", Modifiers.None);
        Assert.Equal("s3cret2", (await session.ReadUntilAsync<LoginSubmitted>()).Password);
        await TypeAsync(session, 10, 40, "3", 5000);
        var before = session.Received.Count;
        await EvalAsync(session, "document.getElementById('login').requestSubmit(), 'x'");
        Assert.Equal("s3cret23", (await LoginAsync(session, before)).Password);
    }

    [Fact]
    public async Task A_password_a_script_set_is_not_reported()
    {
        await using var session = await Session.OpenAsync(SignIn, scripts: true);
        await FoundAsync(session);

        await EvalAsync(session, "document.getElementById('user').value = 'bob'; document.getElementById('pass').value = 'scripted'; 'x'");
        await EvalAsync(session, "document.getElementById('login').requestSubmit(), 'x'");
        Assert.Empty((await session.SyncAsync()).OfType<LoginSubmitted>());

        // Typed, then overwritten by a script: not reported either.
        await TypeAsync(session, 10, 40, "typed", 1000);
        await EvalAsync(session, "document.getElementById('pass').value = 'other'; document.getElementById('login').requestSubmit(), 'x'");
        Assert.Empty((await session.SyncAsync()).OfType<LoginSubmitted>());
    }

    [Theory]
    [InlineData("document.getElementById('box').remove()")]
    [InlineData("document.getElementById('box').style.display = 'none'")]
    [InlineData("history.pushState(null, '', '#home')")]
    public async Task A_login_without_form_submission_is_reported_after_a_request(string after)
    {
        var html = Style + """
            <div id="box"><input id="user" style="top:0"><input id="pass" type="password" style="top:30px"></div>
            """;
        await using var session = await Session.OpenAsync(html, scripts: true);
        await FoundAsync(session);
        await TypeAsync(session, 10, 10, "carol", 1000);
        await TypeAsync(session, 10, 40, "pw-carol", 2000);

        // Without a request first nothing counts.
        await EvalAsync(session, "document.getElementById('pass').style.visibility = 'visible', 'x'");
        Assert.Empty((await session.SyncAsync()).OfType<LoginSubmitted>());

        var before = session.Received.Count;
        await EvalAsync(session, "fetch('http://127.0.0.1:9/login').catch(() => {}); " + after + "; 'x'");
        var login = session.Received.Skip(before).OfType<LoginSubmitted>().FirstOrDefault() ?? await session.ReadUntilAsync<LoginSubmitted>();
        Assert.Equal(("carol", "pw-carol"), (login.Username, login.Password));
        await EvalAsync(session, "history.pushState(null, '', '#again'), 'x'");
        Assert.Empty((await session.SyncAsync()).OfType<LoginSubmitted>());
    }

    [Fact]
    public async Task Fill_sets_both_fields_as_user_input_hides_the_password_from_scripts_until_a_click_and_matches_autofill()
    {
        // Over http: a login is filled only into a page with an origin of its own.
        await using var server = LocalHttpServer.Respond(_ => LocalHttpServer.Response("HTTP/1.1 200 OK", SignIn, ("Content-Type", "text/html; charset=utf-8")));
        await using var session = await Session.OpenAsync(SignIn, new ManagedWebEngine.Net.HttpClient.HttpClientTransport(), server.Url("/login"), scripts: true);
        var found = await FoundAsync(session);
        var origin = server.Url(string.Empty);
        Assert.Equal(origin, found.FrameOrigin);
        var form = Assert.Single(found.Forms);

        // Another origin (the frame navigated since): refused.
        await session.SendAsync(new FillLogin(Page, form.FormId, "https://elsewhere.test", "eve", "nope"));
        Assert.Equal("", await EvalAsync(session, "document.getElementById('user').value"));

        await session.SendAsync(new FillLogin(Page, form.FormId, origin, "dave", "filled-pw"));
        Assert.Equal("user:input:dave,user:change,pass:input:,pass:change", await EvalAsync(session, "log.join(',')"));
        Assert.Equal("dave||true|true", await EvalAsync(session,
            "const u = document.getElementById('user'), p = document.getElementById('pass');"
            + "[u.value, p.value, u.matches(':autofill'), p.matches(':-webkit-autofill')].join('|')"));

        // Neither FormData nor the selection tells the password or its length before the person interacts.
        Assert.Equal("dave||0|0", await EvalAsync(session,
            "const d = new FormData(document.getElementById('login')), q = document.getElementById('pass');"
            + "[d.get('user'), d.get('pass'), q.selectionStart, q.selectionEnd].join('|')"));

        // A click in the page shows the password to scripts; the filled login is reported as entered.
        await session.ClickAsync(300, 150, 1000);
        Assert.Equal("filled-pw|filled-pw|9", await EvalAsync(session,
            "const r = document.getElementById('pass'); [r.value, new FormData(document.getElementById('login')).get('pass'), r.selectionEnd].join('|')"));
        var before = session.Received.Count;
        await EvalAsync(session, "document.getElementById('login').requestSubmit(), 'x'");
        var login = await LoginAsync(session, before);
        Assert.Equal(("dave", "filled-pw"), (login.Username, login.Password));

        // Editing a field ends its :autofill.
        await TypeAsync(session, 10, 10, "x", 2000);
        Assert.Equal("false|true", await EvalAsync(session,
            "[document.getElementById('user').matches(':autofill'), document.getElementById('pass').matches(':autofill')].join('|')"));
    }

    [Fact]
    public async Task No_login_is_filled_into_a_page_with_an_opaque_origin()
    {
        // A data: page has the opaque origin "null", as every file, data: and sandboxed document: it names no site.
        await using var session = await Session.OpenAsync(SignIn, scripts: true);
        var found = await FoundAsync(session);
        Assert.Equal("null", found.FrameOrigin);

        await session.SendAsync(new FillLogin(Page, Assert.Single(found.Forms).FormId, "null", "dave", "filled-pw"));
        Assert.Equal("|false", await EvalAsync(session,
            "[document.getElementById('user').value, document.getElementById('pass').matches(':autofill')].join('|')"));
    }

    [Fact]
    public async Task No_password_reaches_the_console_the_network_log_or_any_message_but_the_login()
    {
        // The real transport: the requests go to a closed local port and fail, after the log saw them.
        await using var session = await Session.OpenAsync(SignIn, new ManagedWebEngine.Net.HttpClient.HttpClientTransport(), scripts: true);
        await session.SendAsync(new SetNetworkEnabled(Page, true));
        await FoundAsync(session);
        await TypeAsync(session, 10, 10, "gina", 1000);
        await TypeAsync(session, 10, 40, "Top-Secret 1", 2000);

        // A script's request with the password in its body, and the host's navigation for the form's submission.
        await EvalAsync(session, "fetch('http://127.0.0.1:9/api', { method: 'POST', body: JSON.stringify({ p: document.getElementById('pass').value }) }).catch(() => {}); 'x'");
        await session.ClickAsync(10, 70, 3000);
        var form = await session.ReadUntilAsync<FormSubmitted>();
        await session.SendAsync(new Navigate(Page, new NavigationId(2), form.Url, form.Method, form.Body, form.ContentType));
        await session.ReadUntilAsync<NetworkRequestStarted>(m => m.Url == form.Url);
        await session.SyncAsync();

        var requests = session.Received.OfType<NetworkRequestStarted>().ToList();
        Assert.Contains(requests, r => r.Url == "http://127.0.0.1:9/api");
        Assert.All(requests, r => Assert.DoesNotContain("Top-Secret", System.Text.Encoding.UTF8.GetString(r.PostData ?? []), StringComparison.Ordinal));
        Assert.Single(session.Received.OfType<LoginSubmitted>());
        Assert.All(session.Received.Where(m => m is not (LoginSubmitted or FormSubmitted)), m =>
        {
            Assert.DoesNotContain("Top-Secret", m.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("Top-Secret", (m as ConsoleMessage)?.Text ?? string.Empty, StringComparison.Ordinal);
        });
    }
}
