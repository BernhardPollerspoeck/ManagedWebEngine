using System.Net;
using ManagedWebEngine.Conformance.Wpt;

namespace ManagedWebEngine.Conformance.Wpt.Tests;

public sealed class StaticFileServerTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("mwe-static-server-").FullName;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void The_companion_file_names_the_headers_of_one_file_in_their_order()
    {
        const string companion = "# a comment\n\nxhtml.1\tContent-Type: text/xml\nmissing.png\tStatus: 404\r\nmissing.png\tContent-Type: image/png\nbroken line\n";

        Assert.Equal([("Content-Type", "text/xml")], StaticFileServer.HeadersOf(companion, "xhtml.1"));
        Assert.Equal([("Status", "404"), ("Content-Type", "image/png")], StaticFileServer.HeadersOf(companion, "missing.png"));
        Assert.Empty(StaticFileServer.HeadersOf(companion, "other.html"));
    }

    [Fact]
    public async Task A_file_the_companion_file_names_gets_its_status_content_type_and_headers()
    {
        await File.WriteAllTextAsync(Path.Combine(_folder, "empty.css"), "<!DOCTYPE HTML>", Cancel);
        await File.WriteAllBytesAsync(Path.Combine(_folder, "support-a.png"), [0x89, 0x50], Cancel);
        await File.WriteAllTextAsync(Path.Combine(_folder, "xhtml.1"), "<html/>", Cancel);
        await File.WriteAllTextAsync(Path.Combine(_folder, StaticFileServer.HeadersFile),
            "empty.css\tContent-Type: text/html; charset=utf-8\nsupport-a.png\tStatus: 404\nsupport-a.png\tContent-Type: image/png\n"
            + "xhtml.1\tContent-Type: text/xml\nxhtml.1\tX-Acid: three\n", Cancel);
        using var server = new StaticFileServer(_folder);
        using var client = new HttpClient();

        using var css = await client.GetAsync(server.BaseUrl + "empty.css", Cancel);
        using var missing = await client.GetAsync(server.BaseUrl + "support-a.png", Cancel);
        using var xhtml = await client.GetAsync(server.BaseUrl + "xhtml.1", Cancel);

        Assert.Equal(HttpStatusCode.OK, css.StatusCode);
        Assert.Equal("text/html; charset=utf-8", css.Content.Headers.ContentType?.ToString());
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal("image/png", missing.Content.Headers.ContentType?.MediaType);
        Assert.Equal([0x89, 0x50], await missing.Content.ReadAsByteArrayAsync(Cancel));
        Assert.Equal("text/xml", xhtml.Content.Headers.ContentType?.MediaType);
        Assert.Equal(["three"], xhtml.Headers.GetValues("X-Acid"));
    }

    [Fact]
    public async Task Without_a_companion_file_the_extension_decides_and_a_missing_file_is_404()
    {
        await File.WriteAllTextAsync(Path.Combine(_folder, "style.css"), "p {}", Cancel);
        await File.WriteAllTextAsync(Path.Combine(_folder, "page.html"), "<p>", Cancel);
        using var server = new StaticFileServer(_folder);
        using var client = new HttpClient();

        using var css = await client.GetAsync(server.BaseUrl + "style.css", Cancel);
        using var html = await client.GetAsync(server.BaseUrl + "page.html", Cancel);
        using var missing = await client.GetAsync(server.BaseUrl + "missing.png", Cancel);

        Assert.Equal("text/css", css.Content.Headers.ContentType?.MediaType);
        Assert.Equal("text/html", html.Content.Headers.ContentType?.MediaType);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }
}
