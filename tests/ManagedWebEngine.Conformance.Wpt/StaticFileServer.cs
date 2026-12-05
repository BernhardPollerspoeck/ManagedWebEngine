using System.Net;

namespace ManagedWebEngine.Conformance.Wpt;

/// <summary>
/// Serves the vendored WPT folder over HTTP on a free loopback port, so root-relative URLs (/css/support/..., /fonts/...)
/// resolve as on the WPT server. GET only, files only, with the content type of the WPT server for the extensions used,
/// and the generated wrapper pages of the .any.js and .window.js tests (<c>name.any.html</c>, <c>name.window.html</c>).
/// </summary>
internal sealed class StaticFileServer : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly string _root;

    public StaticFileServer(string root)
    {
        _root = Path.GetFullPath(root);
        for (var attempt = 0; ; attempt++)
        {
            var port = Random.Shared.Next(20000, 60000);
            try
            {
                _listener.Prefixes.Clear();
                _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
                _listener.Start();
                BaseUrl = $"http://127.0.0.1:{port}/";
                break;
            }
            catch (HttpListenerException) when (attempt < 20)
            {
            }
        }

        _ = Task.Run(Loop);
    }

    public string BaseUrl { get; private set; } = string.Empty;

    public void Dispose() => _listener.Close();

    private async Task Loop()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                return;
            }

            _ = Task.Run(() => Serve(context));
        }
    }

    private async Task Serve(HttpListenerContext context)
    {
        var response = context.Response;
        try
        {
            var urlPath = Uri.UnescapeDataString(context.Request.Url!.AbsolutePath);
            var path = Path.GetFullPath(Path.Combine(_root, urlPath.TrimStart('/')));
            // A folder URL serves its index.html (Speedometer's Perf-Dashboard workload loads "public/v3/").
            if (Directory.Exists(path))
            {
                path = Path.Combine(path, "index.html");
            }

            var script = ScriptTest.ScriptOf(path);
            if (!path.StartsWith(_root, StringComparison.Ordinal))
            {
                response.StatusCode = 404;
            }
            else if (!File.Exists(path) && script is not null && File.Exists(script))
            {
                // The wrapper page wptserve generates for an .any.js or .window.js test.
                var wrapper = ScriptTest.Wrapper(ScriptTest.ScriptOf(urlPath)!, ScriptTest.ParseMetadata(await File.ReadAllTextAsync(script)));
                var body = System.Text.Encoding.UTF8.GetBytes(wrapper);
                response.ContentType = "text/html";
                response.ContentLength64 = body.Length;
                await response.OutputStream.WriteAsync(body);
            }
            else if (!File.Exists(path))
            {
                response.StatusCode = 404;
            }
            else
            {
                var body = await File.ReadAllBytesAsync(path);
                response.ContentType = ContentType(path);
                response.ContentLength64 = body.Length;
                await response.OutputStream.WriteAsync(body);
            }
        }
        catch (Exception exception) when (exception is HttpListenerException or IOException or ObjectDisposedException)
        {
        }
        finally
        {
            try
            {
                response.Close();
            }
            catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException)
            {
            }
        }
    }

    private static string ContentType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".html" or ".htm" => "text/html",
        ".xht" or ".xhtml" => "application/xhtml+xml",
        ".css" => "text/css",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".bmp" => "image/bmp",
        ".ico" => "image/x-icon",
        ".svg" => "image/svg+xml",
        ".ttf" => "font/ttf",
        ".otf" => "font/otf",
        ".woff" => "font/woff",
        ".woff2" => "font/woff2",
        ".js" or ".mjs" => "text/javascript",
        ".json" => "application/json",
        // The WebAssembly tests (#1253): compileStreaming and instantiateStreaming need the MIME type.
        ".wasm" => "application/wasm",
        ".txt" => "text/plain",
        _ => "application/octet-stream",
    };
}
