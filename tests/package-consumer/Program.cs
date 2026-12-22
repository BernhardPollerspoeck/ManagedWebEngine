// The package consumer of #1480: renders one page in-process and out-of-process with the engine from the packages only,
// and says how the out-of-process renderer is sandboxed. Exit code 0 when both PNGs were written.
using ManagedWebEngine.Host.Headless;
using ManagedWebEngine.Ipc;

var folder = Directory.CreateTempSubdirectory("mwe-package-consumer-").FullName;
try
{
    var page = Path.Combine(folder, "page.html");
    File.WriteAllText(page, "<!doctype html><title>Package consumer</title><h1>ManagedWebEngine from its packages</h1>"
        + "<div style='width:200px;height:100px;background:#c00'></div>");
    var url = new Uri(page).AbsoluteUri;
    var failed = false;
    foreach (var outOfProcess in new[] { false, true })
    {
        var png = Path.Combine(folder, outOfProcess ? "out-of-process.png" : "in-process.png");
        var result = await HeadlessRenderer.RenderToPngAsync(url, 400, 300, 1, false, png, outOfProcess: outOfProcess);
        var ok = result.Succeeded && File.Exists(png) && new FileInfo(png).Length > 0;
        Console.WriteLine($"{(outOfProcess ? "out-of-process" : "in-process")}: {(ok ? $"rendered, {new FileInfo(png).Length} bytes" : $"failed: {result.Error}")}");
        failed |= !ok;
    }

    await using (var engine = (IpcEngineConnection)HeadlessEngine.StartOutOfProcess())
    {
        Console.WriteLine($"out-of-process renderer: process {engine.ProcessId}, sandbox {engine.Sandbox}, Landlock {engine.Landlock}");
    }

    return failed ? 1 : 0;
}
finally
{
    Directory.Delete(folder, recursive: true);
}
