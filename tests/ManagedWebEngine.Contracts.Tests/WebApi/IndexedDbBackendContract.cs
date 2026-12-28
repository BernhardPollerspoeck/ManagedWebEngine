using ManagedWebEngine.Contracts.Tests.Net;
using ManagedWebEngine.WebApi;
using ManagedWebEngine.WebApi.Storage;

namespace ManagedWebEngine.Contracts.Tests.WebApi;

/// <summary>
/// The contract of <see cref="IIndexedDbBackend"/> (#1196), run against every backend: key ordering, key ranges,
/// auto-increment, unique indexes, cursor directions, abort and version change transactions, origins and deletion.
/// </summary>
public abstract class IndexedDbBackendContract
{
    private static readonly Dictionary<string, IReadOnlyList<IndexedDbKey>> NoIndexKeys = [];

    protected abstract IIndexedDbBackend CreateBackend();

    /// <summary>The backend again, as after a restart (the same backend for one that keeps nothing).</summary>
    protected abstract IIndexedDbBackend Reopen(IIndexedDbBackend backend);

    private static IndexedDbKey N(double n) => IndexedDbKey.FromNumber(n);

    private static IndexedDbKey T(string s) => IndexedDbKey.FromString(s);

    private static byte[] V(string s) => System.Text.Encoding.UTF8.GetBytes(s);

    private static string Text(byte[] value) => System.Text.Encoding.UTF8.GetString(value);

    private static IIndexedDbDatabase Create(IIndexedDbOrigin origin, string name, Action<IIndexedDbTransaction> upgrade, long version = 1)
    {
        var database = origin.Open(name);
        var transaction = database.Begin(versionChange: true);
        transaction.SetVersion(version);
        upgrade(transaction);
        transaction.Commit();
        return database;
    }

    [Fact]
    public void Keys_order_by_type_then_value()
    {
        IndexedDbKey[] ordered =
        [
            N(double.NegativeInfinity), N(-1), N(0), N(2), N(double.PositiveInfinity),
            IndexedDbKey.FromDate(-5), IndexedDbKey.FromDate(10),
            T(""), T("A"), T("a"), T("ab"), T("￿"),
            IndexedDbKey.FromBinary([]), IndexedDbKey.FromBinary([0]), IndexedDbKey.FromBinary([0, 1]), IndexedDbKey.FromBinary([1]),
            IndexedDbKey.FromArray([]), IndexedDbKey.FromArray([N(1)]), IndexedDbKey.FromArray([N(1), N(0)]), IndexedDbKey.FromArray([T("a")]),
            IndexedDbKey.FromArray([IndexedDbKey.FromArray([])]),
        ];

        for (var i = 0; i < ordered.Length; i++)
        {
            for (var j = 0; j < ordered.Length; j++)
            {
                Assert.Equal(Math.Sign(i.CompareTo(j)), IndexedDbKey.Compare(ordered[i], ordered[j]));
            }
        }

        Assert.Equal(N(0), N(-0.0));
        Assert.Throws<ArgumentException>(() => N(double.NaN));
    }

    [Fact]
    public void Key_ranges_include_their_bounds_unless_open()
    {
        var range = new IndexedDbKeyRange(N(1), N(3), true, false);

        Assert.False(range.Includes(N(1)));
        Assert.True(range.Includes(N(2)));
        Assert.True(range.Includes(N(3)));
        Assert.False(range.Includes(T("2")));
        Assert.True(IndexedDbKeyRange.Only(T("x")).Includes(T("x")));
        Assert.True(new IndexedDbKeyRange(null, null, false, false).Includes(IndexedDbKey.FromArray([])));
    }

    [Fact]
    public void A_new_database_has_version_zero_and_exists_once_a_version_is_committed()
    {
        var origin = CreateBackend().Open("https://example.com");

        Assert.Equal(0, origin.Open("db").Version);
        Assert.Empty(origin.Databases);

        Create(origin, "db", t => t.CreateStore("items", IndexedDbKeyPath.Of("id"), autoIncrement: false), version: 3);

        Assert.Equal([new IndexedDbDatabaseInfo("db", 3)], origin.Databases);
        var store = Assert.Single(origin.Open("db").Stores);
        Assert.Equal(new IndexedDbStoreSchema("items", IndexedDbKeyPath.Of("id"), false, []), store with { Indexes = [] });
    }

    [Fact]
    public void Aborting_a_version_change_undoes_version_schema_and_data()
    {
        var origin = CreateBackend().Open("https://example.com");
        var database = Create(origin, "db", t =>
        {
            t.CreateStore("kept", null, autoIncrement: false);
            t.Put("kept", N(1), V("one"), NoIndexKeys, noOverwrite: false);
        });

        var upgrade = database.Begin(versionChange: true);
        upgrade.SetVersion(2);
        upgrade.CreateStore("added", null, autoIncrement: true);
        upgrade.Put("kept", N(1), V("changed"), NoIndexKeys, noOverwrite: false);
        upgrade.RenameStore("kept", "renamed");
        Assert.Equal(["added", "renamed"], upgrade.Stores.Select(s => s.Name));
        upgrade.Abort();

        Assert.Equal(1, database.Version);
        Assert.Equal(["kept"], database.Stores.Select(s => s.Name));
        var read = database.Begin(versionChange: false);
        Assert.Equal("one", Text(Assert.Single(read.GetAll("kept", null, null, IndexedDbDirection.Next, 0)).Value));
        read.Commit();
        Assert.Throws<InvalidOperationException>(() => upgrade.Count("kept", null, null));
    }

    [Fact]
    public void Schema_changes_need_a_version_change_transaction()
    {
        var origin = CreateBackend().Open("https://example.com");
        var database = Create(origin, "db", t => t.CreateStore("s", null, autoIncrement: false));

        var transaction = database.Begin(versionChange: false);

        Assert.Throws<InvalidOperationException>(() => transaction.CreateStore("other", null, autoIncrement: false));
        Assert.Throws<KeyNotFoundException>(() => transaction.Count("missing", null, null));
        transaction.Commit();
    }

    [Fact]
    public void The_key_generator_counts_from_one_follows_explicit_numbers_and_rolls_back_on_abort()
    {
        var origin = CreateBackend().Open("https://example.com");
        var database = Create(origin, "db", t => t.CreateStore("s", null, autoIncrement: true));

        var first = database.Begin(versionChange: false);
        Assert.Equal(N(1), first.GenerateKey("s"));
        Assert.Equal(N(2), first.GenerateKey("s"));
        first.Put("s", N(10.5), V("x"), NoIndexKeys, noOverwrite: false);
        Assert.Equal(N(11), first.GenerateKey("s"));
        first.Put("s", N(3), V("lower"), NoIndexKeys, noOverwrite: false);
        first.Put("s", T("text"), V("text"), NoIndexKeys, noOverwrite: false);
        Assert.Equal(N(12), first.GenerateKey("s"));
        first.Commit();

        var aborted = database.Begin(versionChange: false);
        Assert.Equal(N(13), aborted.GenerateKey("s"));
        aborted.Put("s", N(100), V("y"), NoIndexKeys, noOverwrite: false);
        aborted.Abort();

        var after = database.Begin(versionChange: false);
        Assert.Equal(N(13), after.GenerateKey("s"));
        Assert.Equal(3, after.Count("s", null, null));
        after.Commit();

        var plain = Create(origin, "plain", t => t.CreateStore("s", null, autoIncrement: false)).Begin(false);
        Assert.Null(plain.GenerateKey("s"));
        plain.Commit();
    }

    [Fact]
    public void Add_does_not_overwrite_and_unique_indexes_refuse_a_second_record_with_the_same_key()
    {
        var origin = CreateBackend().Open("https://example.com");
        var database = Create(origin, "db", t =>
        {
            t.CreateStore("people", IndexedDbKeyPath.Of("id"), autoIncrement: false);
            Assert.True(t.CreateIndex("people", new IndexedDbIndexSchema("email", IndexedDbKeyPath.Of("email"), true, false), []));
        });
        var transaction = database.Begin(versionChange: false);
        Dictionary<string, IReadOnlyList<IndexedDbKey>> Email(string email) => new() { ["email"] = [T(email)] };

        Assert.Equal(IndexedDbPutResult.Stored, transaction.Put("people", N(1), V("ann"), Email("a@x"), noOverwrite: true));
        Assert.Equal(IndexedDbPutResult.KeyExists, transaction.Put("people", N(1), V("ann2"), Email("other@x"), noOverwrite: true));
        Assert.Equal(IndexedDbPutResult.IndexConstraint, transaction.Put("people", N(2), V("bob"), Email("a@x"), noOverwrite: false));
        // The record itself may keep its own index key when it is replaced.
        Assert.Equal(IndexedDbPutResult.Stored, transaction.Put("people", N(1), V("ann3"), Email("a@x"), noOverwrite: false));
        Assert.Equal(IndexedDbPutResult.Stored, transaction.Put("people", N(2), V("bob"), Email("b@x"), noOverwrite: false));

        var byEmail = transaction.GetAll("people", "email", IndexedDbKeyRange.Only(T("a@x")), IndexedDbDirection.Next, 0);
        Assert.Equal("ann3", Text(Assert.Single(byEmail).Value));
        Assert.Equal(N(1), byEmail[0].PrimaryKey);
        transaction.Commit();

        var upgrade = database.Begin(versionChange: true);
        upgrade.SetVersion(2);
        var duplicate = new IndexedDbIndexSchema("dup", IndexedDbKeyPath.Of("x"), true, false);
        Assert.False(upgrade.CreateIndex("people", duplicate, [new(N(1), [T("same")]), new(N(2), [T("same")])]));
        Assert.True(upgrade.CreateIndex("people", duplicate with { Unique = false }, [new(N(1), [T("same")]), new(N(2), [T("same")])]));
        Assert.Equal(2, upgrade.Count("people", "dup", IndexedDbKeyRange.Only(T("same"))));
        upgrade.Commit();
    }

    [Fact]
    public void Cursors_walk_an_index_in_all_four_directions()
    {
        var origin = CreateBackend().Open("https://example.com");
        var database = Create(origin, "db", t =>
        {
            t.CreateStore("s", null, autoIncrement: false);
            t.CreateIndex("s", new IndexedDbIndexSchema("tag", IndexedDbKeyPath.Of("tag"), false, true), []);
        });
        var transaction = database.Begin(versionChange: false);
        void Put(double key, params string[] tags) =>
            transaction.Put("s", N(key), V(key.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                new Dictionary<string, IReadOnlyList<IndexedDbKey>> { ["tag"] = [.. tags.Select(T)] }, noOverwrite: false);
        Put(1, "a", "b");
        Put(2, "b");
        Put(3, "a");
        Put(4, "c");

        string Walk(IndexedDbDirection direction, IndexedDbKeyRange? range = null)
        {
            var steps = new List<string>();
            IndexedDbRecord? record = null;
            while ((record = transaction.Next("s", "tag", range, direction, record?.Key, record?.PrimaryKey, null, null)) is not null)
            {
                steps.Add($"{record.Key.Text}{record.PrimaryKey.Number}");
            }

            return string.Join(' ', steps);
        }

        Assert.Equal("a1 a3 b1 b2 c4", Walk(IndexedDbDirection.Next));
        Assert.Equal("a1 b1 c4", Walk(IndexedDbDirection.NextUnique));
        Assert.Equal("c4 b2 b1 a3 a1", Walk(IndexedDbDirection.Prev));
        Assert.Equal("c4 b1 a1", Walk(IndexedDbDirection.PrevUnique));
        Assert.Equal("b1 b2", Walk(IndexedDbDirection.Next, new IndexedDbKeyRange(T("a"), T("c"), true, true)));

        var target = transaction.Next("s", "tag", null, IndexedDbDirection.Next, T("a"), N(1), T("b"), null);
        Assert.Equal(("b", 1d), (target!.Key.Text, target.PrimaryKey.Number));
        var targetPair = transaction.Next("s", "tag", null, IndexedDbDirection.Next, T("a"), N(1), T("b"), N(2));
        Assert.Equal(("b", 2d), (targetPair!.Key.Text, targetPair.PrimaryKey.Number));

        var storeKeys = transaction.GetAll("s", null, null, IndexedDbDirection.Prev, 2).Select(r => r.Key.Number);
        Assert.Equal([4d, 3d], storeKeys);
        var afterTwo = transaction.Next("s", null, null, IndexedDbDirection.Next, N(2), null, null, null);
        Assert.Equal(N(3), afterTwo!.Key);
        transaction.Commit();
    }

    [Fact]
    public void Delete_and_clear_remove_records_and_their_index_entries()
    {
        var origin = CreateBackend().Open("https://example.com");
        var database = Create(origin, "db", t =>
        {
            t.CreateStore("s", null, autoIncrement: false);
            t.CreateIndex("s", new IndexedDbIndexSchema("i", IndexedDbKeyPath.Of("i"), true, false), []);
        });
        var transaction = database.Begin(versionChange: false);
        for (var i = 1; i <= 5; i++)
        {
            transaction.Put("s", N(i), V("v"), new Dictionary<string, IReadOnlyList<IndexedDbKey>> { ["i"] = [N(i * 10)] }, noOverwrite: false);
        }

        Assert.Equal(2, transaction.Delete("s", new IndexedDbKeyRange(N(2), N(3), false, false)));
        Assert.Equal(3, transaction.Count("s", "i", null));
        Assert.Equal(IndexedDbPutResult.Stored,
            transaction.Put("s", N(9), V("v"), new Dictionary<string, IReadOnlyList<IndexedDbKey>> { ["i"] = [N(20)] }, noOverwrite: false));
        transaction.Clear("s");
        Assert.Equal(0, transaction.Count("s", null, null));
        Assert.Equal(0, transaction.Count("s", "i", null));
        transaction.Commit();
    }

    [Fact]
    public void Database_names_that_differ_only_in_case_are_two_databases()
    {
        var backend = CreateBackend();
        var origin = backend.Open("https://example.com");
        Create(origin, "Foo", t => t.CreateStore("upper", null, autoIncrement: false));
        Create(origin, "foo", t => t.CreateStore("lower", null, autoIncrement: false), version: 2);

        var reopened = Reopen(backend).Open("https://example.com");
        Assert.Equal([new IndexedDbDatabaseInfo("Foo", 1), new IndexedDbDatabaseInfo("foo", 2)], reopened.Databases);
        Assert.Equal(["upper"], reopened.Open("Foo").Stores.Select(s => s.Name));
        Assert.Equal(["lower"], reopened.Open("foo").Stores.Select(s => s.Name));
    }

    [Fact]
    public void Origins_are_isolated_deleted_databases_are_gone_and_committed_data_survives_a_reopen()
    {
        var backend = CreateBackend();
        var origin = backend.Open("https://example.com");
        var database = Create(origin, "db", t =>
        {
            t.CreateStore("s", IndexedDbKeyPath.Of("id"), autoIncrement: true);
            t.CreateIndex("s", new IndexedDbIndexSchema("n", new IndexedDbKeyPath(["a", "b"], true), false, false), []);
        });
        var write = database.Begin(versionChange: false);
        var key = write.GenerateKey("s")!;
        write.Put("s", key, V("value"), new Dictionary<string, IReadOnlyList<IndexedDbKey>> { ["n"] = [IndexedDbKey.FromArray([T("x"), IndexedDbKey.FromBinary([1, 2])])] },
            noOverwrite: false);
        write.Commit();
        var uncommitted = database.Begin(versionChange: false);
        uncommitted.Put("s", N(50), V("lost"), NoIndexKeys, noOverwrite: false);
        uncommitted.Abort();

        Assert.Empty(backend.Open("https://other.example").Databases);

        var reopened = Reopen(backend).Open("https://example.com").Open("db");
        Assert.Equal(1, reopened.Version);
        var schema = Assert.Single(reopened.Stores);
        Assert.Equal(new IndexedDbKeyPath(["a", "b"], true), Assert.Single(schema.Indexes).KeyPath);
        var read = reopened.Begin(versionChange: false);
        var record = Assert.Single(read.GetAll("s", "n", null, IndexedDbDirection.Next, 0));
        Assert.Equal(("value", N(1)), (Text(record.Value), record.PrimaryKey));
        Assert.Equal(N(2), read.GenerateKey("s"));
        read.Abort();

        Assert.True(origin.Delete("db"));
        Assert.False(origin.Delete("db"));
        Assert.Empty(origin.Databases);
        Assert.Equal(0, Reopen(backend).Open("https://example.com").Open("db").Version);
    }
}

public sealed class MemoryIndexedDbBackendContract : IndexedDbBackendContract
{
    protected override IIndexedDbBackend CreateBackend() => new MemoryIndexedDbBackend();

    protected override IIndexedDbBackend Reopen(IIndexedDbBackend backend) => backend;
}

public sealed class FileIndexedDbBackendContract : IndexedDbBackendContract, IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "mwe-idb-" + Guid.NewGuid().ToString("N"));

    protected override IIndexedDbBackend CreateBackend() => new FileIndexedDbBackend(_folder);

    protected override IIndexedDbBackend Reopen(IIndexedDbBackend backend) => new FileIndexedDbBackend(_folder);

    private static readonly Dictionary<string, IReadOnlyList<IndexedDbKey>> None = [];

    private static void PutOne(IIndexedDbDatabase database, double key)
    {
        var write = database.Begin(versionChange: false);
        write.Put("s", IndexedDbKey.FromNumber(key), [1, 2, 3], None, noOverwrite: false);
        write.Commit();
    }

    private static int CountOf(IIndexedDbDatabase database)
    {
        var read = database.Begin(versionChange: false);
        var count = read.Count("s", null, null);
        read.Commit();
        return count;
    }

    private IIndexedDbDatabase CreateWithStore(FileIndexedDbBackend backend)
    {
        var database = backend.Open("https://example.com").Open("db");
        var upgrade = database.Begin(versionChange: true);
        upgrade.SetVersion(1);
        upgrade.CreateStore("s", null, autoIncrement: false);
        upgrade.Commit();
        return database;
    }

    [Fact]
    public void A_block_cut_short_by_a_crash_is_cut_off_so_later_commits_survive()
    {
        var backend = new FileIndexedDbBackend(_folder);
        PutOne(CreateWithStore(backend), 1);
        var path = backend.PathOf("https://example.com", "db");
        File.WriteAllBytes(path, File.ReadAllBytes(path)[..^3]);

        var reopened = new FileIndexedDbBackend(_folder).Open("https://example.com").Open("db");
        Assert.Equal(1, reopened.Version);
        Assert.Equal(0, CountOf(reopened));
        PutOne(reopened, 2);
        PutOne(reopened, 3);

        Assert.Equal(2, CountOf(new FileIndexedDbBackend(_folder).Open("https://example.com").Open("db")));
    }

    [Fact]
    public void A_logged_transaction_that_does_not_fit_ends_the_replay_and_is_cut_off()
    {
        // Two backends on one folder (which the backend does not support): the second deletes the store, then the first,
        // which still has it, logs a record into it. That record cannot replay.
        var first = CreateWithStore(new FileIndexedDbBackend(_folder));
        var second = new FileIndexedDbBackend(_folder).Open("https://example.com").Open("db");
        var upgrade = second.Begin(versionChange: true);
        upgrade.SetVersion(2);
        upgrade.DeleteStore("s");
        upgrade.CreateStore("other", null, autoIncrement: false);
        upgrade.Commit();
        PutOne(first, 1);

        var reopened = new FileIndexedDbBackend(_folder).Open("https://example.com").Open("db");
        Assert.Equal(2, reopened.Version);
        Assert.Equal(["other"], reopened.Stores.Select(s => s.Name));
        var write = reopened.Begin(versionChange: false);
        write.Put("other", IndexedDbKey.FromNumber(5), [9], None, noOverwrite: false);
        write.Commit();

        var again = new FileIndexedDbBackend(_folder).Open("https://example.com").Open("db");
        var read = again.Begin(versionChange: false);
        Assert.Equal(1, read.Count("other", null, null));
        read.Commit();
    }

    [Fact]
    public void A_commit_that_cannot_be_written_is_undone()
    {
        var backend = new FileIndexedDbBackend(_folder);
        var database = CreateWithStore(backend);
        var path = backend.PathOf("https://example.com", "db");
        File.SetAttributes(path, FileAttributes.ReadOnly);
        try
        {
            var write = database.Begin(versionChange: false);
            write.Put("s", IndexedDbKey.FromNumber(1), [1], None, noOverwrite: false);
            Assert.ThrowsAny<Exception>(write.Commit);
            Assert.Throws<InvalidOperationException>(() => write.Count("s", null, null));
            Assert.Equal(0, CountOf(database));
        }
        finally
        {
            File.SetAttributes(path, FileAttributes.Normal);
        }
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
/// IndexedDB of the renderer processes (#1565): the network process's server in this process keeps a memory backend, and a
/// renderer's <see cref="ManagedWebEngine.Ipc.NetworkClient.IndexedDb"/> runs the contract through the wire format, the
/// exceptions of the backend included.
/// </summary>
public sealed class ProxiedIndexedDbBackendContract : IndexedDbBackendContract, IAsyncDisposable
{
    private readonly List<NetworkProxyFixture> _fixtures = [];

    protected override IIndexedDbBackend CreateBackend()
    {
        var fixture = new NetworkProxyFixture(indexedDb: new MemoryIndexedDbBackend());
        _fixtures.Add(fixture);
        return fixture.Client.IndexedDb;
    }

    protected override IIndexedDbBackend Reopen(IIndexedDbBackend backend) => backend;

    public async ValueTask DisposeAsync()
    {
        foreach (var fixture in _fixtures)
        {
            await fixture.DisposeAsync();
        }
    }
}
