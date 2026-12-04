using ManagedWebEngine.Host;
using ManagedWebEngine.Ipc;
using ManagedWebEngine.Net.Cache;
using ManagedWebEngine.Net.Cookies;
using ManagedWebEngine.Net.HttpClient;

// ManagedWebEngine.Network --endpoint <pipe-name-or-socket-path> [--allow <sid>] [--user-agent <json>]
// Started by the host (NetworkProcess.Start), not by people, and the composition root of the network process: one HTTP
// transport, cookie jar and HTTP cache for every renderer of the engine. Prints "listening" once renderers can connect and
// ends when its standard input closes (the host disposed it or ended). With --allow the renderers' sandbox identity (their
// AppContainer SID on Windows) may connect to the pipe too. Its first input line is the host's control secret. --user-agent
// carries the host's identity options (#1274): the transports send the own identity when a request names none.
string? endpoint = null;
string? allowed = null;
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
    Console.Error.WriteLine("Usage: ManagedWebEngine.Network --endpoint <name> [--allow <sid>]");
    return 2;
}

// The host's first line on standard input: the secret of its control connection (it grants sandboxed renderers the folders
// they may read files from).
var controlSecret = Console.In.ReadLine();
using var stop = new CancellationTokenSource();
var ownUserAgent = UserAgents.Own(userAgent).UserAgent;
using var http = new HttpClientTransport { UserAgent = ownUserAgent };
var serve = NetworkServer.ServeAsync(http, new InMemoryCookieStore(), new MemoryHttpCache(), endpoint, () =>
{
    Console.Out.WriteLine("listening");
    Console.Out.Flush();
}, stop.Token, allowed, controlSecret is { Length: > 0 } ? controlSecret : null, new ClientWebSocketTransport { UserAgent = ownUserAgent });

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
