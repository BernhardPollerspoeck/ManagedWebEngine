using ManagedWebEngine.WebApi;
using ManagedWebEngine.WebApi.Storage;

namespace ManagedWebEngine.Contracts.Tests.WebApi;

/// <summary>The contract of <see cref="ICacheStore"/>, the storage behind the Cache API (#1199).</summary>
public abstract class CacheStoreContract
{
    private const string Origin = "https://example.com";

    protected abstract ICacheStore CreateStore();

    private static CachedResponse Entry(string url, string body = "body", int status = 200) =>
        new(url, status, status == 200 ? "OK" : "Not Found", url, [new("Content-Type", "text/plain"), new("X-A", "1")],
            System.Text.Encoding.UTF8.GetBytes(body));

    [Fact]
    public void A_new_store_has_no_caches_and_matches_nothing()
    {
        var store = CreateStore();

        Assert.Empty(store.CacheNames(Origin));
        Assert.False(store.HasCache(Origin, "v1"));
        Assert.Null(store.Match(Origin, "v1", "https://example.com/a"));
        Assert.Empty(store.Keys(Origin, "v1"));
        Assert.False(store.DeleteCache(Origin, "v1"));
        Assert.False(store.Delete(Origin, "v1", "https://example.com/a"));
    }

    [Fact]
    public void Caches_are_listed_in_creation_order_and_opening_twice_creates_one()
    {
        var store = CreateStore();

        store.OpenCache(Origin, "b");
        store.OpenCache(Origin, "a");
        store.OpenCache(Origin, "b");

        Assert.Equal(["b", "a"], store.CacheNames(Origin));
        Assert.True(store.HasCache(Origin, "a"));
    }

    [Fact]
    public void Put_then_match_returns_the_whole_response()
    {
        var store = CreateStore();

        store.Put(Origin, "v1", Entry("https://example.com/a", "hello", 404));
        var found = store.Match(Origin, "v1", "https://example.com/a");

        Assert.NotNull(found);
        Assert.Equal(404, found.Status);
        Assert.Equal("Not Found", found.StatusText);
        Assert.Equal("https://example.com/a", found.ResponseUrl);
        Assert.Equal([new("Content-Type", "text/plain"), new("X-A", "1")], found.Headers);
        Assert.Equal("hello"u8.ToArray(), found.Body);
        Assert.True(store.HasCache(Origin, "v1"));
    }

    [Fact]
    public void Put_replaces_the_entry_of_the_same_url_and_moves_it_to_the_end()
    {
        var store = CreateStore();

        store.Put(Origin, "v1", Entry("https://example.com/a", "one"));
        store.Put(Origin, "v1", Entry("https://example.com/b"));
        store.Put(Origin, "v1", Entry("https://example.com/a", "two"));

        Assert.Equal(["https://example.com/b", "https://example.com/a"], store.Keys(Origin, "v1"));
        Assert.Equal("two"u8.ToArray(), store.Match(Origin, "v1", "https://example.com/a")!.Body);
    }

    [Fact]
    public void Delete_removes_an_entry_and_delete_cache_the_whole_cache()
    {
        var store = CreateStore();
        store.Put(Origin, "v1", Entry("https://example.com/a"));
        store.Put(Origin, "v1", Entry("https://example.com/b"));

        Assert.True(store.Delete(Origin, "v1", "https://example.com/a"));
        Assert.Equal(["https://example.com/b"], store.Keys(Origin, "v1"));
        Assert.True(store.DeleteCache(Origin, "v1"));
        Assert.Empty(store.CacheNames(Origin));
        Assert.Null(store.Match(Origin, "v1", "https://example.com/b"));
    }

    [Fact]
    public void Origins_do_not_see_each_others_caches()
    {
        var store = CreateStore();

        store.Put(Origin, "v1", Entry("https://example.com/a"));

        Assert.Empty(store.CacheNames("https://other.example"));
        Assert.Null(store.Match("https://other.example", "v1", "https://example.com/a"));
    }

    [Fact]
    public async Task Concurrent_puts_from_several_threads_all_arrive()
    {
        var store = CreateStore();

        await Task.WhenAll(Enumerable.Range(0, 20).Select(i =>
            Task.Run(() => store.Put(Origin, "v1", Entry($"https://example.com/{i}")), TestContext.Current.CancellationToken)));

        Assert.Equal(20, store.Keys(Origin, "v1").Count);
    }
}

public sealed class MemoryCacheStoreContract : CacheStoreContract
{
    protected override ICacheStore CreateStore() => new MemoryCacheStore();
}

public sealed class FileCacheStoreContract : CacheStoreContract, IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "mwe-cache-store-" + Guid.NewGuid().ToString("N"));

    protected override ICacheStore CreateStore() => new FileCacheStore(_folder);

    [Fact]
    public void A_second_store_on_the_same_folder_sees_what_the_first_stored()
    {
        new FileCacheStore(_folder).Put("https://example.com", "v1",
            new CachedResponse("https://example.com/a", 200, "OK", "https://example.com/a", [new("Content-Type", "text/html")], [1, 2, 3]));

        var again = new FileCacheStore(_folder);

        Assert.Equal(["v1"], again.CacheNames("https://example.com"));
        Assert.Equal([1, 2, 3], again.Match("https://example.com", "v1", "https://example.com/a")!.Body);
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }
}
