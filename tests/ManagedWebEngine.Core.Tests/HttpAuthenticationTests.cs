using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using ManagedWebEngine.Contracts.Tests.Net;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Net;
using ManagedWebEngine.Net.Cookies;
using ManagedWebEngine.Net.HttpClient;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Script.Jint;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// HTTP authentication (#1299): Basic and Digest with the real HTTP transport against a local server that checks the
/// Authorization header itself, through the resource loader and end to end through the engine and its host messages.
/// </summary>
public sealed partial class HttpAuthenticationTests : IAsyncDisposable
{
    private const string User = "anna";
    private const string Password = "pässwort";

    private readonly LocalHttpServer _server;
    private readonly LocalHttpServer _other;
    private readonly ResourceLoader _loader;

    public HttpAuthenticationTests()
    {
        _server = LocalHttpServer.Respond(Answer);
        _other = LocalHttpServer.Respond(request => request.Target.StartsWith("/page", StringComparison.Ordinal)
            ? Page($"<title>other</title><script>fetch('{_server.Url("/basic/data")}', {{ mode: 'no-cors', credentials: 'include' }})"
                + ".then(r => console.log('fetch ' + r.status), () => console.log('fetch failed'));</script>")
            : Page("<title>other</title>"));
        _loader = new ResourceLoader(new HttpClientTransport(), new InMemoryCookieStore()) { Auth = new MemoryHttpCredentialStore() };
    }

    public async ValueTask DisposeAsync()
    {
        await _server.DisposeAsync();
        await _other.DisposeAsync();
    }

    [Fact]
    public async Task Basic_asks_once_and_retries_with_the_credentials_in_utf8()
    {
        var asked = new List<AuthChallenge>();
        var resource = await Navigate(_server.Url("/basic/"), challenge =>
        {
            asked.Add(challenge);
            return new HttpCredential(User, Password);
        });

        Assert.Equal(200, resource.Status);
        var challenge = Assert.Single(asked);
        Assert.Equal("Basic", challenge.Scheme);
        Assert.Equal("Router", challenge.Realm);
        Assert.Equal("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{User}:{Password}")),
            _server.Received[^1].Header("Authorization"));
    }

    [Fact]
    public async Task A_wrong_password_asks_again_three_times_then_returns_the_401_page()
    {
        var asked = 0;
        var resource = await Navigate(_server.Url("/basic/"), _ =>
        {
            asked++;
            return new HttpCredential(User, "wrong");
        });

        Assert.Equal(3, asked);
        Assert.Equal(401, resource.Status);
        Assert.Contains("denied", Encoding.UTF8.GetString(resource.Body));
        Assert.Equal(4, _server.Received.Count);
    }

    [Fact]
    public async Task Cancel_returns_the_servers_401_body()
    {
        var resource = await Navigate(_server.Url("/basic/"), _ => null);

        Assert.Equal(401, resource.Status);
        Assert.Contains("denied", Encoding.UTF8.GetString(resource.Body));
        Assert.Single(_server.Received);
    }

    [Theory]
    [InlineData("MD5")]
    [InlineData("SHA-256")]
    public async Task Digest_answers_the_challenge_with_its_algorithm(string algorithm)
    {
        var asked = new List<AuthChallenge>();
        var resource = await Navigate(_server.Url($"/digest/{algorithm}?x=1"), challenge =>
        {
            asked.Add(challenge);
            return new HttpCredential(User, Password);
        });

        Assert.Equal(200, resource.Status);
        Assert.Equal("Digest", Assert.Single(asked).Scheme);
        var sent = DigestParameters(_server.Received[^1].Header("Authorization")!);
        Assert.Equal(algorithm, sent["algorithm"]);
        Assert.Equal("00000001", sent["nc"]);
        Assert.Equal("auth", sent["qop"]);
        Assert.Equal("opaque-value", sent["opaque"]);
    }

    [Fact]
    public async Task A_stale_nonce_is_retried_with_the_new_one_without_asking_again()
    {
        var asked = 0;
        var resource = await Navigate(_server.Url("/stale"), _ =>
        {
            asked++;
            return new HttpCredential(User, Password);
        });

        Assert.Equal(200, resource.Status);
        Assert.Equal(1, asked);
        Assert.Equal("new", DigestParameters(_server.Received[^1].Header("Authorization")!)["nonce"]);
    }

    [Fact]
    public async Task Known_credentials_go_pre_emptively_to_a_subresource_of_the_same_space()
    {
        await Navigate(_server.Url("/basic/"), _ => new HttpCredential(User, Password));
        _server.Received.Clear();

        var image = await _loader.LoadAsync(Fakes.Url(_server.Url("/basic/logo.png")), RequestDestination.Image,
            CookieContext.Subresource(Fakes.Url(_server.Url("/basic/"))), TestContext.Current.CancellationToken,
            policy: new RequestPolicy(Fakes.Url(_server.Url("/")).Origin, RequestMode.NoCors, RequestCredentials.Include));

        Assert.Equal(200, image.Status);
        var request = Assert.Single(_server.Received);
        Assert.StartsWith("Basic ", request.Header("Authorization"));
    }

    [Fact]
    public async Task Credentials_in_the_url_are_used_for_the_first_attempt_and_not_sent_in_the_request_line()
    {
        var url = _server.Url("/basic/").Replace("http://", $"http://{User}:{Uri.EscapeDataString(Password)}@", StringComparison.Ordinal);
        var resource = await Navigate(url, _ => throw new InvalidOperationException("The host must not be asked."));

        Assert.Equal(200, resource.Status);
        Assert.DoesNotContain("@", resource.Url.Href, StringComparison.Ordinal);
        Assert.All(_server.Received, request => Assert.Equal("/basic/", request.Target));
    }

    [Fact]
    public void The_challenge_parser_reads_several_challenges_with_quoted_values()
    {
        var challenges = HttpAuthentication.ParseChallenges(
            "Negotiate, Digest realm=\"a, \\\"b\\\"\", nonce=\"n\", algorithm=SHA-256, qop=\"auth,auth-int\", Basic realm=\"x\"");

        Assert.Equal(["Negotiate", "Digest", "Basic"], challenges.Select(c => c.Scheme));
        Assert.Equal("a, \"b\"", challenges[1].Realm);
        Assert.Equal("SHA-256", challenges[1].Algorithm);
        Assert.Same(challenges[1], HttpAuthentication.Choose(challenges));
    }

    [Fact]
    public async Task A_navigation_asks_the_host_and_a_cross_origin_page_s_subresources_never_do()
    {
        var services = Fakes.Services() with { Http = new HttpClientTransport(), Html = new AngleSharpHtmlParser(), Script = new JintScriptEngine() };
        await using var connection = InProcessEngine.Start(services);
        var page = new PageId(1);
        var cancellation = TestContext.Current.CancellationToken;
        var messages = connection.ReadMessagesAsync(cancellation).GetAsyncEnumerator(cancellation);
        await connection.SendAsync(new CreatePage(page, 200, 100, 1), cancellation);

        // Cancelled: the server's 401 page is the document.
        await connection.SendAsync(new Navigate(page, new NavigationId(1), _server.Url("/basic/")), cancellation);
        var request = await Next<AuthenticationRequested>(connection, messages);
        Assert.Equal(_server.Url("/basic/"), request.Url);
        Assert.Equal($"http://127.0.0.1:{_server.Port}", request.Origin);
        Assert.Equal("Router", request.Realm);
        Assert.Equal("Basic", request.Scheme);
        Assert.True(request.IsSecure);
        await connection.SendAsync(new AuthenticationAnswered(page, request.RequestId, Cancelled: true), cancellation);
        Assert.Equal(401, (await Next<NavigationCommitted>(connection, messages)).HttpStatus);
        Assert.Equal("denied", (await Next<TitleChanged>(connection, messages)).Title);

        // A cross-origin page's fetch of the protected space: no request to the host, the fetch just gets the 401.
        _server.Received.Clear();
        await connection.SendAsync(new Navigate(page, new NavigationId(2), _other.Url("/page")), cancellation);
        var seen = await Until<ConsoleMessage>(connection, messages, m => m.Text.StartsWith("fetch", StringComparison.Ordinal));
        Assert.DoesNotContain(seen, m => m is AuthenticationRequested);
        Assert.Contains(_server.Received, r => r.Target == "/basic/data" && r.Header("Authorization") is null);

        // Logged in: the answer's credentials load the page.
        await connection.SendAsync(new Navigate(page, new NavigationId(3), _server.Url("/basic/")), cancellation);
        request = await Next<AuthenticationRequested>(connection, messages);
        await connection.SendAsync(new AuthenticationAnswered(page, request.RequestId, false, User, Password), cancellation);
        Assert.Equal(200, (await Next<NavigationCommitted>(connection, messages)).HttpStatus);
    }

    private Task<LoadedResource> Navigate(string url, Func<AuthChallenge, HttpCredential?> host) =>
        _loader.LoadAsync(Fakes.Url(url), RequestDestination.Document, CookieContext.Navigation,
            TestContext.Current.CancellationToken, authenticate: (_, challenge, _) => Task.FromResult(host(challenge)));

    private static async Task<T> Next<T>(IEngineConnection connection, IAsyncEnumerator<EngineMessage> messages) where T : EngineMessage =>
        (T)(await Until<T>(connection, messages, _ => true))[^1];

    private static async Task<List<EngineMessage>> Until<T>(IEngineConnection connection, IAsyncEnumerator<EngineMessage> messages,
        Func<T, bool> match) where T : EngineMessage
    {
        var seen = new List<EngineMessage>();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        while (await messages.MoveNextAsync().AsTask().WaitAsync(timeout.Token))
        {
            var message = messages.Current;
            Assert.IsNotType<EngineFault>(message);
            if (message is FrameReady frame)
            {
                await connection.SendAsync(new FrameAck(frame.Page, frame.FrameId), timeout.Token);
            }

            seen.Add(message);
            if (message is T found && match(found))
            {
                return seen;
            }
        }

        throw new InvalidOperationException("The engine ended.");
    }

    private static byte[] Page(string html) =>
        LocalHttpServer.Response("HTTP/1.1 200 OK", "<!DOCTYPE html>" + html, ("Content-Type", "text/html; charset=utf-8"));

    private static byte[] Denied(params (string Name, string Value)[] headers) =>
        LocalHttpServer.Response("HTTP/1.1 401 Unauthorized", "<!DOCTYPE html><title>denied</title>denied",
            [("Content-Type", "text/html; charset=utf-8"), .. headers]);

    // The server's own check of the Authorization header, written independently of the engine's code.
    private static byte[] Answer(ReceivedRequest request)
    {
        var authorization = request.Header("Authorization");
        if (request.Target.StartsWith("/basic/", StringComparison.Ordinal))
        {
            return authorization == "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{User}:{Password}"))
                ? Page("<title>welcome</title>welcome")
                : Denied(("WWW-Authenticate", "Basic realm=\"Router\", charset=\"UTF-8\""));
        }

        if (request.Target.StartsWith("/digest/", StringComparison.Ordinal))
        {
            var algorithm = request.Target.Contains("SHA-256", StringComparison.Ordinal) ? "SHA-256" : "MD5";
            return ValidDigest(request, algorithm, "fixed")
                ? Page("<title>welcome</title>welcome")
                : Denied(("WWW-Authenticate", $"Digest realm=\"NAS\", qop=\"auth\", algorithm={algorithm}, nonce=\"fixed\", opaque=\"opaque-value\""),
                    ("WWW-Authenticate", "Basic realm=\"NAS\""));
        }

        if (request.Target == "/stale")
        {
            if (ValidDigest(request, "MD5", "new"))
            {
                return Page("<title>welcome</title>welcome");
            }

            var stale = ValidDigest(request, "MD5", "old");
            return Denied(("WWW-Authenticate",
                $"Digest realm=\"NAS\", qop=\"auth\", nonce=\"{(stale ? "new" : "old")}\"{(stale ? ", stale=true" : "")}"));
        }

        return Page("<title>open</title>open");
    }

    private static bool ValidDigest(ReceivedRequest request, string algorithm, string nonce)
    {
        if (request.Header("Authorization") is not { } header || !header.StartsWith("Digest ", StringComparison.Ordinal))
        {
            return false;
        }

        var p = DigestParameters(header);
        string H(string text) => Convert.ToHexStringLower(algorithm == "SHA-256"
            ? SHA256.HashData(Encoding.UTF8.GetBytes(text)) : MD5.HashData(Encoding.UTF8.GetBytes(text)));
        var expected = H($"{H($"{User}:NAS:{Password}")}:{nonce}:{p.GetValueOrDefault("nc")}:{p.GetValueOrDefault("cnonce")}:auth:"
            + H($"{request.Method}:{request.Target}"));
        return p.GetValueOrDefault("nonce") == nonce && p.GetValueOrDefault("uri") == request.Target && p.GetValueOrDefault("username") == User
            && p.GetValueOrDefault("response") == expected;
    }

    private static Dictionary<string, string> DigestParameters(string header) =>
        DigestParameter().Matches(header).ToDictionary(m => m.Groups[1].Value, m => m.Groups[3].Success ? m.Groups[3].Value : m.Groups[2].Value);

    [GeneratedRegex("(\\w+)=(\"([^\"]*)\"|[^,\\s]*)")]
    private static partial Regex DigestParameter();
}
