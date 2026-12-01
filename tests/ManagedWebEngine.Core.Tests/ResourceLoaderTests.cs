using System.Text;
using ManagedWebEngine.Net;

namespace ManagedWebEngine.Core.Tests;

public sealed class ResourceLoaderTests
{
    private static readonly ResourceLoader Loader = new(new NoNetwork());

    [Fact]
    public async Task Decodes_base64_and_percent_encoded_data_urls()
    {
        var base64 = await Loader.LoadAsync(Fakes.Url("data:text/css;charset=utf-8;base64,cCB7IH0="), RequestDestination.Style,
            TestContext.Current.CancellationToken);
        var plain = await Loader.LoadAsync(Fakes.Url("data:text/html,%3Cp%3Ehi"), RequestDestination.Document,
            TestContext.Current.CancellationToken);

        Assert.Equal(("text/css", "utf-8", "p { }"), (base64.MimeType, base64.Charset, Encoding.UTF8.GetString(base64.Body)));
        Assert.Equal(("text/html", "<p>hi"), (plain.MimeType, Encoding.UTF8.GetString(plain.Body)));
        Assert.Equal(200, plain.Status);
    }

    [Fact]
    public async Task Reads_file_urls_with_the_mime_type_of_the_extension()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("mwe-loader-").FullName, "page.html");
        await File.WriteAllTextAsync(path, "<p>file", TestContext.Current.CancellationToken);

        var loaded = await Loader.LoadAsync(Fakes.Url(new Uri(path).AbsoluteUri), RequestDestination.Document,
            TestContext.Current.CancellationToken);

        Assert.Equal(("text/html", "<p>file"), (loaded.MimeType, Encoding.UTF8.GetString(loaded.Body)));
    }

    [Fact]
    public async Task A_missing_file_and_an_unknown_scheme_fail_with_a_net_exception()
    {
        var missing = await Assert.ThrowsAsync<NetException>(() => Loader.LoadAsync(Fakes.Url("file:///no/such/file.html"),
            RequestDestination.Document, TestContext.Current.CancellationToken));
        var scheme = await Assert.ThrowsAsync<NetException>(() => Loader.LoadAsync(Fakes.Url("gopher://example.test/"),
            RequestDestination.Document, TestContext.Current.CancellationToken));

        Assert.Equal(NetErrorKind.Other, missing.Kind);
        Assert.Equal(NetErrorKind.UnsupportedScheme, scheme.Kind);
    }

    [Fact]
    public async Task Follows_redirects_relative_to_the_current_url()
    {
        var transport = new Redirecting();
        var loaded = await new ResourceLoader(transport).LoadAsync(Fakes.Url("http://example.test/a/start"), RequestDestination.Document,
            TestContext.Current.CancellationToken);

        Assert.Equal("http://example.test/a/target", loaded.Url.Href);
        Assert.Equal(["http://example.test/a/start", "http://example.test/a/target"], transport.Requested);
    }

    [Theory]
    [InlineData("text/html; charset=\"ISO-8859-1\"", "text/html", "ISO-8859-1")]
    [InlineData("Text/CSS", "text/css", null)]
    [InlineData("", null, null)]
    public void Parses_content_type(string value, string? mimeType, string? charset) =>
        Assert.Equal((mimeType, charset), ResourceLoader.ParseContentType(value));

    private sealed class NoNetwork : IHttpTransport
    {
        public Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken) =>
            throw new NetException(NetErrorKind.ConnectionRefused, "No network in this test.");
    }

    private sealed class Redirecting : IHttpTransport
    {
        public List<string> Requested { get; } = [];

        public Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken)
        {
            Requested.Add(request.Url.Href);
            var headers = new HeaderList();
            var redirect = request.Url.Path.EndsWith("/start", StringComparison.Ordinal);
            if (redirect)
            {
                headers.Add("Location", "target");
            }

            headers.Add("Content-Type", "text/html");
            return Task.FromResult(new HttpResponse
            {
                Url = request.Url,
                Status = redirect ? 302 : 200,
                StatusText = redirect ? "Found" : "OK",
                Headers = headers,
                Protocol = HttpProtocol.Http11,
                Body = new MemoryStream(Encoding.UTF8.GetBytes("<p>done")),
            });
        }
    }
}
