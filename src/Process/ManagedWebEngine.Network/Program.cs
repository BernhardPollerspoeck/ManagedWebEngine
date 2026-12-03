using ManagedWebEngine.Ipc;
using ManagedWebEngine.Net.Cache;
using ManagedWebEngine.Net.Cookies;
using ManagedWebEngine.Net.HttpClient;

// ManagedWebEngine.Network --endpoint <pipe-name-or-socket-path> [--allow <sid>]
// Started by the host (NetworkProcess.Start), not by people, and the composition root of the network process: one HTTP
// transport, cookie jar and HTTP cache for every renderer of the engine. Prints "listening" once renderers can connect and
// ends when its standard input closes (the host disposed it or ended). With --allow the renderers' sandbox identity (their
// AppContainer SID on Windows) may connect to the pipe too. Its first input line is the host's control secret.
string? endpoint = null;
string? allowed = null;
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
using var http = new HttpClientTransport();
var serve = NetworkServer.ServeAsync(http, new InMemoryCookieStore(), new MemoryHttpCache(), endpoint, () =>
{
    Console.Out.WriteLine("listening");
    Console.Out.Flush();
}, stop.Token, allowed, controlSecret is { Length: > 0 } ? controlSecret : null, new ClientWebSocketTransport());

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
