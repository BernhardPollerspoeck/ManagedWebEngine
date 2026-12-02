using ManagedWebEngine.Host.Headless;
using ManagedWebEngine.Mcp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

// The MCP server over stdio: stdout carries only the protocol, so nothing else may write to it.
// mwe-mcp [--system-fonts]
var useSystemFonts = false;
foreach (var arg in args)
{
    if (arg == "--system-fonts")
    {
        useSystemFonts = true;
        continue;
    }

    Console.Error.WriteLine($"Invalid argument \"{arg}\".");
    Console.Error.WriteLine("Usage: ManagedWebEngine.Mcp [--system-fonts]");
    return 2;
}

await using var session = new BrowserSession(HeadlessEngine.Start(useSystemFonts), TimeSpan.FromSeconds(30));
var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
builder.Services.AddSingleton(session);
builder.Services.AddMcpServer(options => options.ServerInfo = new() { Name = "managedwebengine", Version = "0.1.0" })
    .WithStdioServerTransport()
    .WithTools<BrowserTools>();
await builder.Build().RunAsync();
return 0;
