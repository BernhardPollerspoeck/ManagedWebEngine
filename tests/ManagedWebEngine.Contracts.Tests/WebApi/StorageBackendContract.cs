using ManagedWebEngine.Contracts.Tests.Net;
using ManagedWebEngine.WebApi;
using ManagedWebEngine.WebApi.Storage;

namespace ManagedWebEngine.Contracts.Tests.WebApi;

/// <summary>The contract of <see cref="IStorageBackend"/> and <see cref="IStorageArea"/>, run against every backend.</summary>
public abstract class StorageBackendContract
{
    protected abstract IStorageBackend CreateBackend(long quota = StorageQuota.DefaultBytes);

    [Fact]
    public void Sets_gets_and_lists_items_in_the_order_they_were_first_set()
    {
        var area = CreateBackend().Open("https://example.com");

        Assert.True(area.Set("b", "1"));
        Assert.True(area.Set("a", "2"));
        Assert.True(area.Set("b", "3"));

        Assert.Equal("https://example.com", area.Origin);
        Assert.Equal("3", area.Get("b"));
        Assert.Null(area.Get("missing"));
        Assert.Equal(["b", "a"], area.Keys);
    }

    [Fact]
    public void Remove_and_clear_drop_items()
    {
        var area = CreateBackend().Open("https://example.com");
        area.Set("a", "1");
        area.Set("b", "2");

        Assert.True(area.Remove("a"));
        Assert.False(area.Remove("a"));
        Assert.Equal(["b"], area.Keys);

        area.Clear();
        Assert.Empty(area.Keys);
        Assert.Equal(0, area.Usage);
    }

    [Fact]
    public void Origins_are_isolated_and_the_same_origin_sees_the_same_items()
    {
        var backend = CreateBackend();

        backend.Open("https://example.com").Set("k", "v");

        Assert.Equal("v", backend.Open("https://example.com").Get("k"));
        Assert.Null(backend.Open("https://example.com:8443").Get("k"));
        Assert.Null(backend.Open("http://example.com").Get("k"));
        Assert.Empty(backend.Open("file://").Keys);
    }

    [Fact]
    public void Usage_counts_two_bytes_per_code_unit_and_a_set_beyond_the_quota_changes_nothing()
    {
        var area = CreateBackend(quota: 20).Open("https://example.com");

        Assert.True(area.Set("ab", "cdef"));
        Assert.Equal(12, area.Usage);
        Assert.Equal(20, area.Quota);

        Assert.False(area.Set("x", "1234"));
        Assert.Equal(12, area.Usage);
        Assert.Null(area.Get("x"));

        // Replacing a value counts only the new size.
        Assert.True(area.Set("ab", "cdefghij"));
        Assert.Equal(20, area.Usage);
    }

    [Fact]
    public void The_default_quota_is_five_mebibytes()
    {
        var area = CreateBackend().Open("https://example.com");

        Assert.Equal(5L * 1024 * 1024, area.Quota);
        Assert.True(area.Set("k", new string('x', (int)(StorageQuota.DefaultBytes / 2) - 1)));
        Assert.False(area.Set("l", "y"));
    }
}

public sealed class MemoryStorageBackendContract : StorageBackendContract
{
    protected override IStorageBackend CreateBackend(long quota) => new MemoryStorageBackend(quota);
}

public sealed class FileStorageBackendContract : StorageBackendContract, IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "mwe-storage-" + Guid.NewGuid().ToString("N"));

    protected override IStorageBackend CreateBackend(long quota) => new FileStorageBackend(_folder, quota);

    [Fact]
    public void Items_survive_a_new_backend_on_the_same_folder_with_their_order()
    {
        var area = new FileStorageBackend(_folder).Open("http://localhost:8080");
        area.Set("z", "1");
        area.Set("a", "ü \"quoted\"\n");

        var reopened = new FileStorageBackend(_folder).Open("http://localhost:8080");

        Assert.Equal(["z", "a"], reopened.Keys);
        Assert.Equal("ü \"quoted\"\n", reopened.Get("a"));
        Assert.Equal(area.Usage, reopened.Usage);
        Assert.Single(Directory.GetFiles(_folder));
    }

    [Fact]
    public void A_broken_file_counts_as_empty()
    {
        var backend = new FileStorageBackend(_folder);
        Directory.CreateDirectory(_folder);
        File.WriteAllText(backend.PathOf("https://example.com"), "{not json");

        Assert.Empty(backend.Open("https://example.com").Keys);
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }
}

/// <summary>
/// localStorage of the renderer processes (#1565): the network process's server in this process keeps a memory backend, and
/// a renderer's <see cref="ManagedWebEngine.Ipc.NetworkClient.Storage"/> runs the contract through the wire format.
/// </summary>
public sealed class ProxiedStorageBackendContract : StorageBackendContract, IAsyncDisposable
{
    private readonly List<NetworkProxyFixture> _fixtures = [];

    protected override IStorageBackend CreateBackend(long quota)
    {
        var fixture = new NetworkProxyFixture(storage: new MemoryStorageBackend(quota));
        _fixtures.Add(fixture);
        return fixture.Client.Storage;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var fixture in _fixtures)
        {
            await fixture.DisposeAsync();
        }
    }
}
