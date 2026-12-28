using ManagedWebEngine.Contracts.Tests.Net;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Net.HttpClient;
using ManagedWebEngine.Script;
using ManagedWebEngine.Script.IL;
using ManagedWebEngine.Script.Jint;
using ManagedWebEngine.WebApi.Storage;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// IndexedDB (#1196) on real pages of a local server: upgradeneeded and versionchange, key paths and auto-increment, unique
/// and multiEntry indexes, cursor directions, transaction lifetimes (auto-commit, inactive after the task, abort and
/// ConstraintError) and blocked opens, each page logging what it saw.
/// </summary>
public sealed class IndexedDbTests
{
    private const string Helpers = """
        const req = (r) => new Promise((ok, fail) => { r.onsuccess = () => ok(r.result); r.onerror = (e) => { e.preventDefault(); fail(r.error); }; });
        const done = (t) => new Promise((ok, fail) => { t.oncomplete = () => ok('complete'); t.onabort = () => ok('abort ' + (t.error && t.error.name)); });
        const log = (...a) => console.log(a.join(' '));
        const walk = (source, query, direction) => new Promise((ok) => {
          const seen = [];
          const r = source.openCursor(query, direction);
          r.onsuccess = () => { const c = r.result; if (!c) { ok(seen.join(' ')); return; } seen.push(c.key + ':' + c.primaryKey); c.continue(); };
        });
        """;

    [Fact]
    public async Task Schema_keys_indexes_and_cursors_work_and_transactions_commit_on_their_own()
    {
        var log = await Run("""
            const open = indexedDB.open('app', 2);
            open.onupgradeneeded = (e) => {
              const db = open.result;
              log('upgrade', e.oldVersion, e.newVersion, open.transaction.mode, e instanceof IDBVersionChangeEvent);
              const people = db.createObjectStore('people', { keyPath: 'id', autoIncrement: true });
              people.createIndex('email', 'email', { unique: true });
              people.createIndex('tags', 'tags', { multiEntry: true });
              db.createObjectStore('nested', { keyPath: 'a.b' });
              db.createObjectStore('plain');
            };
            const db = await req(open);
            log('open', db.version, [...db.objectStoreNames].join(','), open.transaction);

            let tx = db.transaction(['people', 'nested', 'plain'], 'readwrite');
            const people = tx.objectStore('people');
            const k1 = await req(people.add({ name: 'ann', email: 'a@x', tags: ['x', 'y'] }));
            const k2 = await req(people.add({ name: 'bob', email: 'b@x', tags: ['y'] }));
            const k3 = await req(people.put({ id: 10, name: 'cid', email: 'c@x', tags: [] }));
            const k4 = await req(people.add({ name: 'dan', email: 'd@x', tags: ['x'] }));
            log('auto', k1, k2, k3, k4, JSON.stringify(await req(people.get(2))));
            log('unique', await req(people.add({ name: 'eve', email: 'a@x' })).then(() => 'stored', (e) => e.name));
            const nested = tx.objectStore('nested');
            log('path', await req(nested.put({ a: { b: 'deep' }, v: 1 })));
            try { nested.put({ a: 1 }); } catch (e) { log('no key', e.name); }
            const plain = tx.objectStore('plain');
            await req(plain.put('d', new Date(5)));
            await req(plain.put('s', 'text'));
            await req(plain.put('a', [1, 'x']));
            await req(plain.put('n', -1));
            await req(plain.put('b', new Uint8Array([1, 2]).buffer));
            log('order', (await req(plain.getAll())).join(','), (await req(plain.getAllKeys())).map((k) => Object.prototype.toString.call(k).slice(8, -1)).join(','));
            log('tx end', await done(tx));
            try { people.get(1); } catch (e) { log('after', e.name); }

            tx = db.transaction('people');
            const store = tx.objectStore('people');
            log('next', await walk(store.index('tags')));
            log('nextunique', await walk(store.index('tags'), null, 'nextunique'));
            log('prev', await walk(store.index('tags'), null, 'prev'));
            log('prevunique', await walk(store.index('tags'), null, 'prevunique'));
            log('range', await walk(store, IDBKeyRange.bound(2, 10, true)), store.index('email').keyPath, await req(store.index('email').getKey('b@x')));
            log('count', await req(store.count()), await req(store.index('tags').count('x')));
            try { store.put({ name: 'z' }); } catch (e) { log('readonly', e.name); }
            log('cmp', indexedDB.cmp([1], 'a'), indexedDB.cmp('a', 1), indexedDB.cmp(new Date(0), 0));
            log('dbs', JSON.stringify(await indexedDB.databases()));
            """);

        Assert.Equal(
        [
            "upgrade 0 2 versionchange true",
            "open 2 nested,people,plain ",
            "auto 1 2 10 11 {\"name\":\"bob\",\"email\":\"b@x\",\"tags\":[\"y\"],\"id\":2}",
            "unique ConstraintError",
            "path deep",
            "no key DataError",
            "order n,d,s,b,a Number,Date,String,ArrayBuffer,Array",
            "tx end complete",
            "after TransactionInactiveError",
            "next x:1 x:11 y:1 y:2",
            "nextunique x:1 y:1",
            "prev y:2 y:1 x:11 x:1",
            "prevunique y:1 x:1",
            "range 10:10 email 2",
            "count 4 2",
            "readonly ReadOnlyError",
            "cmp 1 1 1",
            "dbs [{\"name\":\"app\",\"version\":2}]",
        ], log);
    }

    [Fact]
    public async Task Version_changes_block_on_open_connections_and_aborts_undo_everything()
    {
        var log = await Run("""
            const first = await req(indexedDB.open('v', 1));
            first.onversionchange = (e) => { log('versionchange', e.oldVersion, e.newVersion); };
            const upgrade = indexedDB.open('v', 2);
            upgrade.onblocked = (e) => { log('blocked', e.oldVersion, e.newVersion); first.close(); };
            upgrade.onupgradeneeded = (e) => {
              const db = upgrade.result;
              const store = db.createObjectStore('s', { autoIncrement: true });
              store.put('one');
              upgrade.transaction.oncomplete = () => log('upgrade complete');
            };
            const second = await req(upgrade);
            log('second', second.version, [...second.objectStoreNames].join(','));

            let tx = second.transaction('s', 'readwrite');
            tx.objectStore('s').put('two');
            tx.objectStore('s').put('three');
            const aborted = done(tx);
            tx.abort();
            log('abort', await aborted, String(tx.error));
            tx = second.transaction('s', 'readwrite');
            const store = tx.objectStore('s');
            log('after abort', JSON.stringify(await req(store.getAll())), await req(store.add('four')));
            const r = store.openCursor(null, 'prev');
            await new Promise((ok) => { r.onsuccess = () => { const c = r.result; if (!c) { ok(); return; } if (c.value === 'one') c.update('ONE'); else c.delete(); c.continue(); }; });
            log('cursor', JSON.stringify(await req(store.getAll())));
            const failing = second.transaction('s', 'readwrite');
            failing.objectStore('s').add('dup', 1);
            log('constraint', await done(failing));
            const late = second.transaction('s');
            await new Promise((ok) => setTimeout(ok, 0));
            try { late.objectStore('s').get(1); } catch (e) { log('inactive', e.name); }
            second.close();

            const bad = indexedDB.open('v', 3);
            bad.onupgradeneeded = () => { bad.result.createObjectStore('lost'); bad.transaction.abort(); };
            log('upgrade abort', await req(bad).then(() => 'opened', (e) => e.name));
            const again = await req(indexedDB.open('v'));
            log('kept', again.version, [...again.objectStoreNames].join(','));
            again.close();
            log('older', await req(indexedDB.open('v', 1)).then(() => 'opened', (e) => e.name));
            const deleted = indexedDB.deleteDatabase('v');
            log('deleted', await req(deleted).then(() => 'ok'), JSON.stringify(await indexedDB.databases()));
            """);

        Assert.Equal(
        [
            "versionchange 1 2",
            "blocked 1 2",
            "upgrade complete",
            "second 2 s",
            "abort abort null null",
            "after abort [\"one\"] 2",
            "cursor [\"ONE\"]",
            "constraint abort ConstraintError",
            "inactive TransactionInactiveError",
            "upgrade abort AbortError",
            "kept 2 s",
            "older VersionError",
            "deleted ok []",
        ], log);
    }

    [Fact]
    public async Task A_commit_the_disk_refuses_aborts_the_transaction_with_an_unknown_error()
    {
        var folder = Path.Combine(Path.GetTempPath(), "mwe-idb-core-" + Guid.NewGuid().ToString("N"));
        try
        {
            var backend = new FileIndexedDbBackend(folder);
            void Prepare(string origin)
            {
                var database = backend.Open(origin).Open("disk");
                var upgrade = database.Begin(versionChange: true);
                upgrade.SetVersion(1);
                upgrade.CreateStore("s", null, autoIncrement: true);
                upgrade.Commit();
                File.SetAttributes(backend.PathOf(origin, "disk"), FileAttributes.ReadOnly);
            }

            var log = await Run("""
                const db = await req(indexedDB.open('disk', 1));
                const tx = db.transaction('s', 'readwrite');
                tx.objectStore('s').add('lost');
                log('commit', await done(tx));
                const read = db.transaction('s');
                log('count', await req(read.objectStore('s').count()));
                """, backend, Prepare);

            Assert.Equal(["commit abort UnknownError", "count 0"], log);
        }
        finally
        {
            foreach (var file in Directory.Exists(folder) ? Directory.GetFiles(folder, "*", SearchOption.AllDirectories) : [])
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }

            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Values_one_engine_stored_the_other_engine_reads()
    {
        // The same bytes of the structured clone codec in Jint and in the own engine (#1493): each writes, the other reads.
        const string write = """
            const open = indexedDB.open('shared', 1);
            open.onupgradeneeded = () => open.result.createObjectStore('values').createIndex('byText', 'text');
            const db = await req(open);
            const tx = db.transaction('values', 'readwrite');
            const store = tx.objectStore('values');
            const shared = { n: 1 };
            store.put({ text: 'héllo', number: -0.5, big: 12345678901234567890n, nested: { a: [1, , 3], b: shared, c: shared },
              date: new Date(86400000), re: /a+b/gi, map: new Map([['k', 1]]), set: new Set([2, 'x']), bytes: new Uint8Array([1, 2, 255]),
              nothing: null, undef: undefined, yes: true }, 'record');
            store.put('plain', [1, 'two']);
            log('written', await done(tx));
            """;
        const string read = """
            const db = await req(indexedDB.open('shared', 1));
            const store = db.transaction('values').objectStore('values');
            const v = await req(store.get('record'));
            log(v.text, Object.is(v.number, -0.5), typeof v.big, String(v.big), v.nested.a.length, 1 in v.nested.a, v.nested.b === v.nested.c);
            log(v.date.toISOString(), v.re.source, v.re.flags, v.map.get('k'), [...v.set].join(), v.bytes.constructor.name, [...v.bytes].join());
            log(String(v.nothing), 'undef' in v, String(v.undef), v.yes, JSON.stringify(await req(store.getAllKeys())), await req(store.get([1, 'two'])));
            log('index', await req(store.index('byText').getKey('héllo')));
            """;
        string[] expected =
        [
            "héllo true bigint 12345678901234567890 3 false true",
            "1970-01-02T00:00:00.000Z a+b gi 1 2,x Uint8Array 1,2,255",
            "null true undefined true [\"record\",[1,\"two\"]] plain",
            "index record",
        ];
        foreach (var (writer, reader) in new (IScriptEngine, IScriptEngine)[] { (new JintScriptEngine(), new ILScriptEngine()), (new ILScriptEngine(), new JintScriptEngine()) })
        {
            var backend = new MemoryIndexedDbBackend();
            await using var server = LocalHttpServer.Respond(request => LocalHttpServer.Response("HTTP/1.1 200 OK",
                Page(request.Target.StartsWith("/write", StringComparison.Ordinal) ? write : read), ("Content-Type", "text/html; charset=utf-8")));
            Assert.Equal(["written complete"], await Load(server.Url("/write"), writer, backend));
            Assert.Equal(expected, await Load(server.Url("/read"), reader, backend));
        }
    }

    private static string Page(string script) =>
        "<!DOCTYPE html><script>" + Helpers + "(async () => { try {\n" + script + "\n} catch (e) { log('failed', e && e.name, e && e.message); } log('end'); })();</script>";

    [Fact]
    public async Task A_begin_or_an_abort_the_backend_fails_ends_the_transaction_and_later_ones_still_run()
    {
        // #1565: the network process's backend can fail a begin (no turn in time) and, once its connection is lost, an abort.
        // The upgrade to version 2 fails; a later open without an upgrade and its transactions must still run.
        var log = await Run("""
            const open = (version) => {
              const r = indexedDB.open('flaky', version);
              r.onupgradeneeded = (e) => { if (e.oldVersion === 0) r.result.createObjectStore('s'); };
              return req(r);
            };
            const first = await open(1);
            log('open', first.version);
            first.close();
            try { await open(2); log('upgrade ok'); } catch (e) { log('upgrade failed', e.name); }
            const db = await open(1);
            log('open again', db.version);
            let tx = db.transaction('s', 'readwrite');
            tx.objectStore('s').put('a', 1);
            log('put', await done(tx));
            tx = db.transaction('s', 'readwrite');
            tx.objectStore('s').put('break', 2);
            log('broken', await done(tx));
            tx = db.transaction('s', 'readwrite');
            tx.objectStore('s').put('b', 3);
            log('after', await done(tx));
            """, new FlakyIndexedDb());

        Assert.Equal(["open 1", "upgrade failed UnknownError", "open again 1", "put complete", "broken abort UnknownError", "after complete"],
            log.Where(l => !l.StartsWith("Uncaught", StringComparison.Ordinal)));
    }

    private static async Task<List<string>> Run(string script, WebApi.IIndexedDbBackend? backend = null, Action<string>? prepare = null)
    {
        var page = Page(script);
        await using var server = LocalHttpServer.Respond(_ => LocalHttpServer.Response("HTTP/1.1 200 OK", page, ("Content-Type", "text/html; charset=utf-8")));
        prepare?.Invoke(server.Url("/").TrimEnd('/'));
        return await Load(server.Url("/"), new JintScriptEngine(), backend ?? new MemoryIndexedDbBackend());
    }

    private static async Task<List<string>> Load(string url, IScriptEngine engine, WebApi.IIndexedDbBackend backend)
    {
        await using var connection = InProcessEngine.Start(Fakes.Services() with
        {
            Http = new HttpClientTransport(),
            Html = new AngleSharpHtmlParser(),
            Script = engine,
            IndexedDb = backend,
        });
        var token = TestContext.Current.CancellationToken;
        await connection.SendAsync(new CreatePage(new PageId(1), 400, 300, 1), token);
        await connection.SendAsync(new Navigate(new PageId(1), new NavigationId(1), url), token);
        var log = new List<string>();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            await foreach (var message in connection.ReadMessagesAsync(timeout.Token))
            {
                Assert.IsNotType<EngineFault>(message);
                switch (message)
                {
                    case FrameReady frame:
                        await connection.SendAsync(new FrameAck(frame.Page, frame.FrameId), token);
                        break;
                    case ConsoleMessage console when console.Text == "end":
                        return log;
                    case ConsoleMessage console:
                        log.Add(console.Text);
                        break;
                    case var other when other.GetType().Name.Contains("Error", StringComparison.Ordinal):
                        log.Add(other.ToString()!);
                        break;
                }
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
        }

        throw new TimeoutException("The page did not finish: " + string.Join(" | ", log));
    }

    /// <summary>
    /// A memory backend that fails the first upgrade of an existing database, and whose transaction fails a put of the value
    /// "break" and then its abort,
    /// as the network process's backend does when it gives no turn in time or its connection is lost (#1565).
    /// </summary>
    private sealed class FlakyIndexedDb : WebApi.IIndexedDbBackend
    {
        private readonly MemoryIndexedDbBackend _inner = new();
        private bool _failedUpgrade;

        public WebApi.IIndexedDbOrigin Open(string origin) => new Origin(this, _inner.Open(origin));

        private sealed class Origin(FlakyIndexedDb backend, WebApi.IIndexedDbOrigin inner) : WebApi.IIndexedDbOrigin
        {
            string WebApi.IIndexedDbOrigin.Origin => inner.Origin;

            public IReadOnlyList<WebApi.IndexedDbDatabaseInfo> Databases => inner.Databases;

            public WebApi.IIndexedDbDatabase Open(string name) => new Database(backend, inner.Open(name));

            public bool Delete(string name) => inner.Delete(name);
        }

        private sealed class Database(FlakyIndexedDb backend, WebApi.IIndexedDbDatabase inner) : WebApi.IIndexedDbDatabase
        {
            public string Name => inner.Name;

            public long Version => inner.Version;

            public IReadOnlyList<WebApi.IndexedDbStoreSchema> Stores => inner.Stores;

            public WebApi.IIndexedDbTransaction Begin(bool versionChange)
            {
                if (versionChange && inner.Version > 0 && !backend._failedUpgrade)
                {
                    backend._failedUpgrade = true;
                    throw new IOException("No turn in time.");
                }

                return new Transaction(inner.Begin(versionChange));
            }
        }

        private sealed class Transaction(WebApi.IIndexedDbTransaction inner) : WebApi.IIndexedDbTransaction
        {
            private bool _broken;

            public IReadOnlyList<WebApi.IndexedDbStoreSchema> Stores => inner.Stores;

            public void SetVersion(long version) => inner.SetVersion(version);

            public void CreateStore(string name, WebApi.IndexedDbKeyPath? keyPath, bool autoIncrement) => inner.CreateStore(name, keyPath, autoIncrement);

            public void DeleteStore(string name) => inner.DeleteStore(name);

            public void RenameStore(string name, string newName) => inner.RenameStore(name, newName);

            public bool CreateIndex(string store, WebApi.IndexedDbIndexSchema index,
                IReadOnlyList<KeyValuePair<WebApi.IndexedDbKey, IReadOnlyList<WebApi.IndexedDbKey>>> entries) => inner.CreateIndex(store, index, entries);

            public void DeleteIndex(string store, string name) => inner.DeleteIndex(store, name);

            public void RenameIndex(string store, string name, string newName) => inner.RenameIndex(store, name, newName);

            public WebApi.IndexedDbKey? GenerateKey(string store) => inner.GenerateKey(store);

            public WebApi.IndexedDbPutResult Put(string store, WebApi.IndexedDbKey key, byte[] value,
                IReadOnlyDictionary<string, IReadOnlyList<WebApi.IndexedDbKey>> indexKeys, bool noOverwrite)
            {
                if (System.Text.Encoding.UTF8.GetString(value).Contains("break", StringComparison.Ordinal))
                {
                    _broken = true;
                    throw new IOException("The connection to the network process broke.");
                }

                return inner.Put(store, key, value, indexKeys, noOverwrite);
            }

            public int Delete(string store, WebApi.IndexedDbKeyRange range) => inner.Delete(store, range);

            public void Clear(string store) => inner.Clear(store);

            public IReadOnlyList<WebApi.IndexedDbRecord> GetAll(string store, string? index, WebApi.IndexedDbKeyRange? range,
                WebApi.IndexedDbDirection direction, int count) => inner.GetAll(store, index, range, direction, count);

            public int Count(string store, string? index, WebApi.IndexedDbKeyRange? range) => inner.Count(store, index, range);

            public WebApi.IndexedDbRecord? Next(string store, string? index, WebApi.IndexedDbKeyRange? range, WebApi.IndexedDbDirection direction,
                WebApi.IndexedDbKey? key, WebApi.IndexedDbKey? primaryKey, WebApi.IndexedDbKey? target, WebApi.IndexedDbKey? targetPrimaryKey) =>
                inner.Next(store, index, range, direction, key, primaryKey, target, targetPrimaryKey);

            public void Commit() => inner.Commit();

            public void Abort()
            {
                // Undone in the backend either way; once broken, the call itself fails, as over a lost connection.
                inner.Abort();
                if (_broken)
                {
                    throw new IOException("The connection to the network process broke.");
                }
            }
        }
    }
}
