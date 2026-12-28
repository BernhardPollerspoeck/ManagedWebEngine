using ManagedWebEngine.Host;
using ManagedWebEngine.Ipc;
using ManagedWebEngine.Net;
using ManagedWebEngine.Net.Cache;
using ManagedWebEngine.Net.Cookies;
using ManagedWebEngine.Net.HttpClient;
using ManagedWebEngine.WebApi.Storage;

// ManagedWebEngine.Network --endpoint <pipe-name-or-socket-path> [--allow <sid>] [--cookies <folder>] [--cache <folder>]
//     [--cache-size <bytes>] [--storage <folder>] [--indexeddb <folder>] [--user-agent <json>]
// Started by the host (NetworkProcess.Start), not by people, and the composition root of the network process: one HTTP
// transport, cookie jar and HTTP cache for every renderer of the engine. Prints "listening" once renderers can connect and
// ends when its standard input closes (the host disposed it or ended). With --allow the renderers' sandbox identity (their
// AppContainer SID on Windows) may connect to the pipe too. With --cookies the persistent cookies are kept in that folder
// (FileCookieStore); without, the cookie jar is in memory. With --cache the HTTP cache is kept on disk in that folder
// (FileHttpCache, #1431, at most --cache-size bytes, 256 MB by default); without, it is in memory. The renderers' localStorage
// and IndexedDB live here too (#1565): with --storage in that folder (FileStorageBackend), with --indexeddb in that one
// (FileIndexedDbBackend), without in memory, shared by every renderer either way. Its first input line is the host's control secret. --user-agent
// carries the host's identity options (#1274): the transports send the own identity when a request names none. With --files
// (Linux, #1464) file: requests are checked and opened by the host on that socket. With --sandbox (Linux, #1464; the host
// starts it through the sandbox launcher where it can) it installs its seccomp filter first: no program, no ptrace, no mount.
string? endpoint = null;
string? hostFiles = null;
var sandboxed = false;
string? allowed = null;
string? cookieFolder = null;
string? cacheFolder = null;
string? storageFolder = null;
string? indexedDbFolder = null;
var cacheMaxBytes = FileHttpCache.DefaultMaxBytes;
var userAgent = new UserAgentOptions();
for (var i = 0; i < args.Length; i++)
{
    if (args[i] == "--endpoint" && i + 1 < args.Length)
    {
        endpoint = args[++i];
        continue;
    }

    if (args[i] == "--allow" && i + 1 < args.Length)
    {
        allowed = args[++i];
        continue;
    }

    if (args[i] == "--cookies" && i + 1 < args.Length)
    {
        cookieFolder = args[++i];
        continue;
    }

    if (args[i] == "--cache" && i + 1 < args.Length)
    {
        cacheFolder = args[++i];
        continue;
    }

    if (args[i] == "--storage" && i + 1 < args.Length)
    {
        storageFolder = args[++i];
        continue;
    }

    if (args[i] == "--indexeddb" && i + 1 < args.Length)
    {
        indexedDbFolder = args[++i];
        continue;
    }

    if (args[i] == "--cache-size" && i + 1 < args.Length && long.TryParse(args[i + 1], System.Globalization.NumberStyles.None,
        System.Globalization.CultureInfo.InvariantCulture, out var size) && size > 0)
    {
        cacheMaxBytes = size;
        i++;
        continue;
    }

    if (args[i] == "--files" && i + 1 < args.Length)
    {
        hostFiles = args[++i];
        continue;
    }

    if (args[i] == "--sandbox" && i + 1 < args.Length && args[i + 1] is "full" or "filter")
    {
        sandboxed = true;
        i++;
        continue;
    }

    if (args[i] == "--user-agent" && i + 1 < args.Length)
    {
        userAgent = IpcSerializer.DeserializeUserAgent(args[++i]);
        continue;
    }

    Console.Error.WriteLine($"Invalid argument \"{args[i]}\".");
    return 2;
}

if (endpoint is null)
{
    Console.Error.WriteLine("Usage: ManagedWebEngine.Network --endpoint <name> [--allow <sid>] [--cookies <folder>] [--cache <folder>] [--cache-size <bytes>] [--storage <folder>] [--indexeddb <folder>] [--files <path>] [--sandbox full|filter]");
    return 2;
}

// Its Unix domain sockets come first (#1464): its filter allows none to be created, so it reaches no other local service.
// The endpoint listens before the renderers connect, the connection to the host's file socket serves every file: request.
var sockets = OperatingSystem.IsWindows() ? null : NetworkSockets.Open(endpoint, hostFiles);

if (sandboxed)
{
    ManagedWebEngine.Sandbox.Linux.SeccompFilter.Install(ManagedWebEngine.Sandbox.Linux.SandboxProfile.Network);
}

// The host's first line on standard input: the secret of its control connection (it grants sandboxed renderers the folders
// they may read files from).
var controlSecret = Console.In.ReadLine();
using var stop = new CancellationTokenSource();
var ownUserAgent = UserAgents.Own(userAgent).UserAgent;
var acceptLanguage = UserAgents.AcceptLanguage(UserAgents.Languages(userAgent), false);
// One list of certificate exceptions (#1300) for both transports; only the host adds to it, through the server's control connection.
var certificateExceptions = new CertificateExceptionList();
using var http = new HttpClientTransport { UserAgent = ownUserAgent, AcceptLanguage = acceptLanguage, CertificateExceptions = certificateExceptions };
// Disposed when the program ends, which writes the cookie file's pending changes.
using var fileCookies = OpenCookies(cookieFolder);
// The HTTP cache on disk (#1431), or in memory when no folder is named or another engine has it open; disposed when the
// program ends, which writes its pending bodies and index.
var cache = cacheFolder is null ? new MemoryHttpCache() : FileHttpCache.OpenOrInMemory(cacheFolder, cacheMaxBytes);
using var fileCache = cache as IDisposable;
var serve = NetworkServer.ServeAsync(http, (ICookieStore?)fileCookies ?? new InMemoryCookieStore(), cache, endpoint, () =>
{
    Console.Out.WriteLine("listening");
    Console.Out.Flush();
}, stop.Token, allowed, controlSecret is { Length: > 0 } ? controlSecret : null,
    new ClientWebSocketTransport { UserAgent = ownUserAgent, AcceptLanguage = acceptLanguage, CertificateExceptions = certificateExceptions },
    // The known HTTP credentials of every renderer (#1299): in memory for the network process's lifetime, never on disk.
    new MemoryHttpCredentialStore(), certificateExceptions, sockets,
    // localStorage and IndexedDB of every renderer (#1565).
    storageFolder is null ? new MemoryStorageBackend() : new FileStorageBackend(storageFolder),
    indexedDbFolder is null ? new MemoryIndexedDbBackend() : new FileIndexedDbBackend(indexedDbFolder));

// The host's end of standard input closes when it disposes the network process or ends in any way.
var hostGone = Task.Run(async () =>
{
    while (await Console.In.ReadLineAsync() is not null)
    {
    }
});
await Task.WhenAny(serve, hostGone);
await stop.CancelAsync();
await serve;
return 0;

// The folder is in use when another engine (or a network process that has not ended yet) has it open: then the cookies of this
// one stay in memory, with a warning.
static FileCookieStore? OpenCookies(string? folder)
{
    if (folder is null)
    {
        return null;
    }

    try
    {
        return new FileCookieStore(folder);
    }
    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine($"ManagedWebEngine warning: the cookies are kept in memory only ({exception.Message}).");
        return null;
    }
}
