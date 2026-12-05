using System.Text.Json;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Net.Cookies.Tests;

public sealed class FileCookieStoreTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("mwe-cookies-").FullName;
    private readonly TestClock _clock = new();

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Persistent_cookies_survive_a_dispose_and_reopen_with_all_attributes_and_session_cookies_do_not()
    {
        IReadOnlyList<Cookie> before;
        using (var store = new FileCookieStore(_folder, _clock))
        {
            Set(store, "https://www.example.com/app/page", "session=1", "login=abc; Max-Age=3600; Secure; HttpOnly; SameSite=Strict",
                "wide=1; Domain=example.com; Path=/; Expires=Fri, 01 Jan 2027 00:00:00 GMT; SameSite=None; Secure");
            _clock.Advance();
            before = store.GetCookies(Url("https://www.example.com/app/x"), CookieContext.Navigation);
        }

        using var reopened = new FileCookieStore(_folder, _clock);
        var after = reopened.GetCookies(Url("https://www.example.com/app/x"), CookieContext.Navigation);

        Assert.Equal(["login", "session", "wide"], before.Select(c => c.Name).Order());
        Assert.Equal(before.Where(c => c.Name != "session"), after);
    }

    [Fact]
    public void Expired_cookies_vanish_on_load()
    {
        using (var store = new FileCookieStore(_folder, _clock))
        {
            Set(store, "https://example.com/", "short=1; Max-Age=60", "long=1; Max-Age=86400");
        }

        _clock.Advance(TimeSpan.FromMinutes(2));
        using var reopened = new FileCookieStore(_folder, _clock);

        Assert.Equal(["long"], reopened.GetCookies(Url("https://example.com/"), CookieContext.Navigation).Select(c => c.Name));
    }

    [Fact]
    public void A_damaged_file_is_moved_aside_and_the_store_starts_empty()
    {
        File.WriteAllText(Path.Combine(_folder, "cookies.json"), "{\"cookies\": [ {\"name\": ");

        using var store = new FileCookieStore(_folder, _clock);

        Assert.Empty(store.GetCookies(Url("https://example.com/"), CookieContext.Navigation));
        Assert.False(File.Exists(store.FilePath));
        var aside = Assert.Single(Directory.GetFiles(_folder, "cookies.json.damaged-*"));
        Assert.Equal("{\"cookies\": [ {\"name\": ", File.ReadAllText(aside));
    }

    [Fact]
    public async Task Concurrent_writes_leave_a_valid_file_with_every_cookie()
    {
        using (var store = new FileCookieStore(_folder, _clock))
        {
            await Task.WhenAll(Enumerable.Range(0, 8).Select(worker => Task.Run(() =>
            {
                for (var i = 0; i < 25; i++)
                {
                    Set(store, $"https://site{worker}-{i}.com/", "id=1; Max-Age=3600");
                    store.Flush();
                }
            }, TestContext.Current.CancellationToken)));

            using var written = JsonDocument.Parse(File.ReadAllBytes(store.FilePath));
            Assert.Equal(200, written.RootElement.GetProperty("cookies").GetArrayLength());
        }

        using var reopened = new FileCookieStore(_folder, _clock);
        Assert.All(Enumerable.Range(0, 200), n =>
            Assert.Single(reopened.GetCookies(Url($"https://site{n / 25}-{n % 25}.com/"), CookieContext.Navigation)));
        Assert.Empty(Directory.GetFiles(_folder, "*.tmp"));
    }

    [Fact]
    public async Task A_change_is_written_a_few_seconds_later_without_dispose()
    {
        using var store = new FileCookieStore(_folder, _clock);

        Set(store, "https://example.com/", "id=1; Max-Age=3600");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(FileCookieStore.WriteDelay * 5);
        while (!File.Exists(store.FilePath))
        {
            await Task.Delay(50, timeout.Token);
        }

        Assert.Contains("\"id\"", File.ReadAllText(store.FilePath), StringComparison.Ordinal);
    }

    [Fact]
    public void One_store_per_folder()
    {
        using (new FileCookieStore(_folder, _clock))
        {
            var exception = Assert.Throws<IOException>(() => new FileCookieStore(_folder, _clock));
            Assert.Contains("in use by another engine", exception.Message, StringComparison.Ordinal);
        }

        using var next = new FileCookieStore(_folder, _clock);
    }

    [Fact]
    public void The_last_access_survives_a_reopen_so_the_least_recently_used_cookie_is_evicted()
    {
        using (var store = new FileCookieStore(_folder, _clock))
        {
            Set(store, "https://www.example.com/", "keep=1; Domain=example.com; Max-Age=3600");
            for (var i = 0; i < InMemoryCookieStore.MaxCookiesPerDomain - 1; i++)
            {
                _clock.Advance();
                Set(store, "https://example.com/", $"c{i}=1; Max-Age=3600");
            }

            // Reading "keep" (the only cookie of www) makes it the most recently used.
            _clock.Advance();
            store.GetCookies(Url("https://www.example.com/"), CookieContext.Navigation);
        }

        using var reopened = new FileCookieStore(_folder, _clock);
        _clock.Advance();
        Set(reopened, "https://example.com/", "new=1; Max-Age=3600");
        var all = reopened.GetCookies(Url("https://example.com/"), CookieContext.Navigation).Select(c => c.Name).ToList();

        Assert.Equal(InMemoryCookieStore.MaxCookiesPerDomain, all.Count);
        Assert.Contains("keep", all);
        Assert.Contains("new", all);
        Assert.DoesNotContain("c0", all);
    }

    private static void Set(ICookieStore store, string url, params string[] lines)
    {
        var headers = new HeaderList();
        foreach (var line in lines)
        {
            headers.Add("Set-Cookie", line);
        }

        store.SetCookies(Url(url), headers, CookieContext.Navigation);
    }

    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

        public void Advance() => _now += TimeSpan.FromSeconds(1);

        public void Advance(TimeSpan by) => _now += by;

        public override DateTimeOffset GetUtcNow() => _now;
    }

    private static Url Url(string href) => Primitives.Url.TryParse(href, null, out var url) ? url! : throw new ArgumentException(href);
}
