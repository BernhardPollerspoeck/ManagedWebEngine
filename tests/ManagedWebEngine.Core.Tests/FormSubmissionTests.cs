using System.Text;
using ManagedWebEngine.Contracts.Tests.Net;
using ManagedWebEngine.Host;
using ManagedWebEngine.Net.HttpClient;
using static ManagedWebEngine.Core.Tests.TextSelectionTests;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// Operating and submitting forms through the engine's messages (#1180), with the real parser, style engine, layout and HTTP
/// transport against a local server: the server serves the form page at /form and answers every other request with a small
/// page; the test acts as the host (it sends the Navigate the engine asks for with <see cref="FormSubmitted"/>) and checks
/// what the server received.
/// </summary>
public sealed class FormSubmissionTests
{
    private static readonly PageId Id = TextSelectionTests.Page;

    private const string Style = "<style>body{margin:0;font:16px sans-serif}.a{position:absolute;left:10px;margin:0;box-sizing:border-box}</style>";

    private static LocalHttpServer EchoServer(string form) => LocalHttpServer.Respond(request => request.Target switch
    {
        "/form" => LocalHttpServer.Response("HTTP/1.1 200 OK", Style + form, ("Content-Type", "text/html; charset=utf-8")),
        "/r303" => LocalHttpServer.Response("HTTP/1.1 303 See Other", "", ("Location", "/echo")),
        "/r307" => LocalHttpServer.Response("HTTP/1.1 307 Temporary Redirect", "", ("Location", "/echo")),
        _ => LocalHttpServer.Response("HTTP/1.1 200 OK", "<p>" + request.Method + " " + request.Target, ("Content-Type", "text/html")),
    });

    private static async Task<Session> OpenAsync(LocalHttpServer server) =>
        await Session.OpenAsync(string.Empty, new HttpClientTransport(), server.Url("/form"));

    /// <summary>Acts as the host for a submitted form: navigates with its method and body and waits for the commit.</summary>
    private static async Task FollowAsync(Session session, FormSubmitted form)
    {
        await session.SendAsync(new Navigate(Id, new NavigationId(2), form.Url, form.Method, form.Body, form.ContentType));
        await session.ReadUntilAsync<NavigationCommitted>(m => m.Navigation == new NavigationId(2));
    }

    private static async Task<FormSubmitted?> SubmittedAsync(Session session) =>
        (await session.SyncAsync()).OfType<FormSubmitted>().SingleOrDefault();

    [Fact]
    public async Task A_get_form_puts_the_successful_controls_and_the_clicked_button_into_the_query()
    {
        await using var server = EchoServer("""
            <form action="/echo?old=1" method="get">
              <input name="q" value="a b&amp;c" class="a" style="top:0;width:100px;height:20px">
              <input type="hidden" name="h" value="x">
              <input type="checkbox" name="c" checked>
              <input type="checkbox" name="unchecked">
              <input name="off" value="no" disabled>
              <fieldset disabled><input name="inside" value="no"></fieldset>
              <input value="no name">
              <button name="go" value="Go" class="a" style="top:40px;width:60px;height:24px">Go</button>
              <button name="other" value="O" class="a" style="top:80px;width:60px;height:24px">Other</button>
            </form>
            """);
        await using var session = await OpenAsync(server);

        await session.ClickAsync(40, 52, 1000);
        var form = await SubmittedAsync(session);

        Assert.NotNull(form);
        Assert.Equal((server.Url("/echo?q=a+b%26c&h=x&c=on&go=Go"), "GET", (byte[]?)null, (string?)null),
            (form.Url, form.Method, form.Body, form.ContentType));
        await FollowAsync(session, form);
        var received = server.Received.ToArray().Last(r => r.Target != "/favicon.ico");
        Assert.Equal(("GET", "/echo?q=a+b%26c&h=x&c=on&go=Go"), (received.Method, received.Target));
    }

    [Fact]
    public async Task A_post_form_sends_radio_groups_labels_and_select_multiple_urlencoded()
    {
        await using var server = EchoServer("""
            <form action="/echo" method="post">
              <input type="radio" name="r" value="1" checked class="a" style="top:0;width:20px;height:20px">
              <input type="radio" name="r" value="2" class="a" style="top:30px;width:20px;height:20px">
              <label class="a" style="top:60px;width:120px;height:20px"><input type="checkbox" name="agree">Agree</label>
              <select name="s" multiple><option selected>A</option><option>B</option><option value="c" selected>C</option></select>
              <select name="d"><option>one</option><option value="2">two</option></select>
              <input type="submit" class="a" style="top:100px;width:80px;height:24px">
            </form>
            """);
        await using var session = await OpenAsync(server);

        await session.ClickAsync(20, 40, 1000);
        await session.ClickAsync(80, 70, 2000);
        await session.ClickAsync(50, 112, 3000);
        var form = await SubmittedAsync(session);

        Assert.NotNull(form);
        Assert.Equal(("POST", "application/x-www-form-urlencoded"), (form.Method, form.ContentType));
        Assert.Equal("r=2&agree=on&s=A&s=c&d=one", Encoding.ASCII.GetString(form.Body!));
        await FollowAsync(session, form);
        var received = server.Received.ToArray().Last(r => r.Target != "/favicon.ico");
        Assert.Equal(("POST", "/echo", "application/x-www-form-urlencoded", "r=2&agree=on&s=A&s=c&d=one"),
            (received.Method, received.Target, received.Header("Content-Type"), Encoding.ASCII.GetString(received.Body)));
    }

    [Theory]
    [InlineData("text/plain")]
    [InlineData("multipart/form-data")]
    public async Task Enter_submits_implicitly_in_the_form_s_encoding(string enctype)
    {
        await using var server = EchoServer($"""
            <form action="/echo" method="post" enctype="{enctype}">
              <input name="a" value="x y" class="a" style="top:0;width:100px;height:20px">
              <textarea name="t">l1
            l2</textarea>
            </form>
            """);
        await using var session = await OpenAsync(server);

        await session.ClickAsync(50, 10, 1000);
        await session.KeyAsync("Enter", Modifiers.None);
        var form = await SubmittedAsync(session);

        Assert.NotNull(form);
        var body = Encoding.UTF8.GetString(form.Body!);
        if (enctype == "text/plain")
        {
            Assert.Equal(("text/plain;charset=UTF-8", "a=x y\r\nt=l1\r\nl2\r\n"), (form.ContentType, body));
        }
        else
        {
            Assert.StartsWith("multipart/form-data; boundary=", form.ContentType);
            var boundary = form.ContentType![30..];
            Assert.Equal($"--{boundary}\r\nContent-Disposition: form-data; name=\"a\"\r\n\r\nx y\r\n"
                + $"--{boundary}\r\nContent-Disposition: form-data; name=\"t\"\r\n\r\nl1\r\nl2\r\n--{boundary}--\r\n", body);
        }

        await FollowAsync(session, form);
        var received = server.Received.ToArray().Last(r => r.Target != "/favicon.ico");
        Assert.Equal((form.ContentType, body), (received.Header("Content-Type"), Encoding.UTF8.GetString(received.Body)));
    }

    [Fact]
    public async Task Constraint_validation_blocks_submission_until_the_field_is_valid()
    {
        await using var server = EchoServer("""
            <form action="/echo">
              <input name="e" type="email" required class="a" style="top:0;width:200px;height:20px">
              <input name="n" type="number" min="1" max="10" step="2" value="3">
              <input name="p" pattern="[a-z]+" value="abc">
              <button class="a" style="top:60px;width:60px;height:24px">Send</button>
            </form>
            """);
        await using var session = await OpenAsync(server);

        await session.ClickAsync(40, 72, 1000);
        Assert.Null(await SubmittedAsync(session));

        await session.ClickAsync(50, 10, 2000);
        await session.SendAsync(new TextInput(Id, "bad"));
        await session.ClickAsync(40, 72, 3000);
        Assert.Null(await SubmittedAsync(session));

        await session.ClickAsync(190, 10, 4000);
        await session.SendAsync(new TextInput(Id, "@example.org"));
        await session.ClickAsync(40, 72, 5000);
        var form = await SubmittedAsync(session);

        Assert.NotNull(form);
        Assert.Equal(server.Url("/echo?e=bad%40example.org&n=3&p=abc"), form.Url);
    }

    [Theory]
    [InlineData("/foo", false)]
    [InlineData("not a url", false)]
    [InlineData("https://example.test/a", true)]
    public async Task A_url_field_accepts_only_absolute_urls(string value, bool submits)
    {
        await using var server = EchoServer($"""
            <form action="/echo"><input name="u" type="url" value="{value}">
            <button class="a" style="top:60px;width:60px;height:24px">Send</button></form>
            """);
        await using var session = await OpenAsync(server);

        await session.ClickAsync(40, 72, 1000);

        Assert.Equal(submits, await SubmittedAsync(session) is not null);
    }

    [Fact]
    public async Task The_validation_bubble_of_a_list_box_is_not_clipped_by_it()
    {
        await using var server = EchoServer("""
            <form action="/echo">
              <select name="s" multiple required size="2" class="a" style="top:0;width:120px"><option>A</option><option>B</option></select>
              <button class="a" style="top:150px;width:60px;height:24px">Send</button>
            </form>
            """);
        await using var session = await OpenAsync(server);

        await session.ClickAsync(40, 162, 1000);
        Assert.Null(await SubmittedAsync(session));

        // The light yellow bubble shows below the list box (two rows of about 22 px), outside its box.
        var pixels = await session.FramePixelsAsync();
        Assert.Contains(Enumerable.Range(50, 40), y => Pixel(pixels, 20, y) is (255, 255, 225));
    }

    private static (byte R, byte G, byte B) Pixel(byte[] bgra, int x, int y)
    {
        var index = (y * 400 + x) * 4;
        return (bgra[index + 2], bgra[index + 1], bgra[index]);
    }

    [Fact]
    public async Task The_drop_down_opens_picks_by_mouse_and_keys_and_reset_restores_it()
    {
        await using var server = EchoServer("""
            <form action="/echo">
              <select name="d" class="a" style="top:0;width:120px;height:22px"><option>one</option><option>two</option><option>three</option></select>
              <button type="reset" class="a" style="top:150px;width:60px;height:24px">Reset</button>
            </form>
            """);
        await using var session = await OpenAsync(server);

        // Opens, then the second row of the list below the control.
        await session.ClickAsync(50, 11, 1000);
        await session.FramePixelsAsync();
        await session.ClickAsync(30, 55, 2000);
        await session.KeyAsync("Enter", Modifiers.None);
        Assert.Equal(server.Url("/echo?d=two"), (await SubmittedAsync(session))?.Url);

        // Space opens, the arrows move, Enter picks; Enter on the closed select submits.
        await session.KeyAsync(" ", Modifiers.None);
        await session.KeyAsync("ArrowDown", Modifiers.None);
        await session.KeyAsync("Enter", Modifiers.None);
        await session.KeyAsync("Enter", Modifiers.None);
        Assert.Equal(server.Url("/echo?d=three"), (await SubmittedAsync(session))?.Url);

        await session.ClickAsync(40, 162, 3000);
        await session.ClickAsync(50, 11, 4000);
        await session.KeyAsync("Escape", Modifiers.None);
        await session.KeyAsync("Enter", Modifiers.None);
        Assert.Equal(server.Url("/echo?d=one"), (await SubmittedAsync(session))?.Url);
    }

    [Theory]
    [InlineData("/r303", "GET", "")]
    [InlineData("/r307", "POST", "a=1")]
    public async Task A_redirect_after_post_continues_as_get_for_303_and_keeps_the_post_for_307(string path, string method, string body)
    {
        await using var server = EchoServer("<p>start");
        await using var session = await OpenAsync(server);

        await FollowAsync(session, new FormSubmitted(Id, server.Url(path), "POST", Encoding.ASCII.GetBytes("a=1"),
            "application/x-www-form-urlencoded"));

        // The pages' icon requests (#1298) are not part of this test.
        var documents = server.Received.Where(r => r.Target != "/favicon.ico").ToList();
        Assert.Equal([("POST", path, "a=1"), (method, "/echo", body)],
            documents.Skip(1).Select(r => (r.Method, r.Target, Encoding.ASCII.GetString(r.Body))));

        // A reload posts again what is still a POST, and loads the page a 303 led to.
        await session.SendAsync(new Reload(Id, new NavigationId(3)));
        await session.ReadUntilAsync<NavigationCommitted>(m => m.Navigation == new NavigationId(3));
        Assert.Equal(method == "POST" ? ("POST", path, "a=1") : ("GET", "/echo", ""),
            server.Received.Where(r => r.Target != "/favicon.ico").Skip(3).Select(r => (r.Method, r.Target, Encoding.ASCII.GetString(r.Body))).First());
    }
}
