using System.Text;
using ManagedWebEngine.Contracts.Tests.Net;
using SkiaSharp;

namespace ManagedWebEngine.RealSites.Tests;

public class MailCorpusTests
{
    private const string Related = "From: kim@musterfirma.example\r\n"
        + "Subject: =?utf-8?q?Gr=C3=BC=C3=9Fe?= =?utf-8?b?IGF1cyBkZW0gQsO8cm8=?=\r\n"
        + "MIME-Version: 1.0\r\n"
        + "Content-Type: multipart/related;\r\n boundary=\"=_outer\"\r\n"
        + "\r\n"
        + "preamble\r\n"
        + "--=_outer\r\n"
        + "Content-Type: multipart/alternative; boundary=inner\r\n"
        + "\r\n"
        + "--inner\r\n"
        + "Content-Type: text/plain; charset=utf-8\r\n"
        + "\r\n"
        + "Nur Text\r\n"
        + "--inner\r\n"
        + "Content-Type: text/html; charset=\"iso-8859-1\"\r\n"
        + "Content-Transfer-Encoding: quoted-printable\r\n"
        + "\r\n"
        + "<p style=3D\"color:red\">Gr=FC=DFe, ein sehr langer Satz, der wei=\r\n"
        + "ter geht.</p><img src=3D\"cid:logo@mail\"><img src=3D'cid:fehlt@mail'>\r\n"
        + "--inner--\r\n"
        + "--=_outer\r\n"
        + "Content-Type: image/png\r\n"
        + "Content-Transfer-Encoding: base64\r\n"
        + "Content-ID: <logo@mail>\r\n"
        + "\r\n"
        + "AQID\r\nBA==\r\n"
        + "--=_outer--\r\n"
        + "epilogue\r\n";

    [Fact]
    public void A_mail_gives_its_html_part_its_cid_parts_and_its_subject()
    {
        var mail = MailMessage.Parse(Encoding.ASCII.GetBytes(Related));

        Assert.Equal("Grüße aus dem Büro", mail.Subject);
        Assert.Equal("<p style=\"color:red\">Grüße, ein sehr langer Satz, der weiter geht.</p><img src=\"cid:logo@mail\"><img src='cid:fehlt@mail'>\n",
            mail.Html);
        var part = Assert.Single(mail.Parts);
        Assert.Equal("logo@mail", part.Key);
        Assert.Equal("image/png", part.Value.MimeType);
        Assert.Equal([1, 2, 3, 4], part.Value.Data);
    }

    [Fact]
    public void Chromium_gets_the_cid_parts_as_data_urls_and_a_missing_part_as_it_is()
    {
        var mail = MailMessage.Parse(Encoding.ASCII.GetBytes(Related));

        var html = mail.HtmlWithDataUrls();

        Assert.Contains("<img src=\"data:image/png;base64,AQIDBA==\">", html, StringComparison.Ordinal);
        Assert.Contains("<img src='cid:fehlt@mail'>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void A_mail_without_html_part_cannot_be_read()
    {
        Assert.Throws<FormatException>(() => MailMessage.Parse(Encoding.ASCII.GetBytes("Subject: x\r\nContent-Type: text/plain\r\n\r\nText\r\n")));
    }

    [Fact]
    public void Every_mail_of_the_corpus_has_an_html_part_and_every_cid_it_names()
    {
        var files = Directory.GetFiles(Path.Combine(RepositoryRoot(), "tests", "data", "mail-corpus"), "*.eml");

        Assert.True(files.Length >= 30, $"{files.Length} mails");
        foreach (var file in files)
        {
            var mail = MailMessage.Parse(File.ReadAllBytes(file));
            Assert.False(string.IsNullOrWhiteSpace(mail.Subject), file);
            Assert.DoesNotContain("cid:", mail.HtmlWithDataUrls(), StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void A_remote_image_is_as_large_as_its_path_says_and_always_the_same()
    {
        var (status, type, body) = MailCorpus.RemoteResponse(new Uri("http://img.shop.example/hero-600x220.jpg"));

        Assert.Equal((200, "image/png"), (status, type));
        using var image = SKBitmap.Decode(body);
        Assert.Equal((600, 220), (image.Width, image.Height));
        Assert.Equal(body, MailCorpus.RemoteResponse(new Uri("http://img.shop.example/hero-600x220.jpg")).Body);
        Assert.NotEqual(image.GetPixel(0, 0), SKBitmap.Decode(MailCorpus.RemoteResponse(new Uri("http://img.shop.example/logo-600x220.png")).Body).GetPixel(0, 0));
    }

    [Fact]
    public void A_tracking_pixel_a_style_sheet_and_a_font_get_their_answers()
    {
        using var pixel = SKBitmap.Decode(MailCorpus.RemoteResponse(new Uri("http://t.shop.example/open/1/pixel.gif")).Body);
        Assert.Equal((1, 1), (pixel.Width, pixel.Height));
        var css = MailCorpus.RemoteResponse(new Uri("http://static.shop.example/mail.css"));
        Assert.Equal((200, "text/css", MailCorpus.RemoteStyleSheet), (css.Status, css.ContentType, Encoding.UTF8.GetString(css.Body)));
        Assert.Equal(404, MailCorpus.RemoteResponse(new Uri("http://fonts.shop.example/font.woff2")).Status);
    }

    [Fact]
    public void The_origin_of_a_proxy_request_is_its_absolute_url_or_its_connect_target()
    {
        Assert.Equal("http://img.shop.example", MailCorpus.ProxyOrigin(Request("GET", "http://img.shop.example/a.png")));
        Assert.Equal("http://img.shop.example:8080", MailCorpus.ProxyOrigin(Request("GET", "http://img.shop.example:8080/a.png")));
        Assert.Equal("https://img.shop.example", MailCorpus.ProxyOrigin(Request("CONNECT", "img.shop.example:443")));
        Assert.Null(MailCorpus.ProxyOrigin(Request("GET", "/a.png")));
    }

    private static readonly MailChromiumRun Chromium = new(null, "a", "b");

    private static MailEngineRun Engine(string? problem = null, string[]? before = null, int blocked = 2, string[]? origins = null,
        string[]? after = null, int requestsAfter = 2) =>
        new(problem, before ?? [], blocked, origins ?? ["http://img.shop.example"], after ?? ["http://img.shop.example"], requestsAfter, [], "x", "y");

    [Fact]
    public void A_mail_passes_without_requests_before_the_release_with_its_origins_reported_and_alike_states()
    {
        Assert.Empty(MailCorpus.Judge(Engine(), Chromium, 0.9, 0.85));
        Assert.Empty(MailCorpus.Judge(Engine(blocked: 0, origins: [], after: [], requestsAfter: 0), Chromium, 1, 1));
    }

    [Fact]
    public void A_mail_fails_for_a_request_before_the_release_an_unreported_origin_or_no_load_after_the_release()
    {
        Assert.Equal(["1 requests before the release (GET http://img.shop.example/a.png)"],
            MailCorpus.Judge(Engine(before: ["GET http://img.shop.example/a.png"]), Chromium, 1, 1));
        Assert.Equal(["origins not reported as blocked: http://t.shop.example"],
            MailCorpus.Judge(Engine(after: ["http://img.shop.example", "http://t.shop.example"]), Chromium, 1, 1));
        Assert.Equal(["2 blocked loads, but no request after the release"],
            MailCorpus.Judge(Engine(after: [], requestsAfter: 0), Chromium, 1, 1));
    }

    [Fact]
    public void A_mail_fails_when_the_engine_did_not_show_it_chromium_did_not_run_or_a_state_differs()
    {
        Assert.Equal(["engine: no load within the timeout"],
            MailCorpus.Judge(Engine("no load within the timeout", after: [], requestsAfter: 0), Chromium, null, null));
        Assert.Equal(["no comparison: not installed"], MailCorpus.Judge(Engine(), new MailChromiumRun("not installed", null, null), null, null));
        Assert.Equal(["released: similarity ~70 % below 85 %"], MailCorpus.Judge(Engine(), Chromium, 0.9, 0.7));
        Assert.Equal(["blocked: no screenshot to compare"], MailCorpus.Judge(Engine(), Chromium, null, 0.9));
    }

    private static ReceivedRequest Request(string method, string target) => new(method, target, [], []);

    private static string RepositoryRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "ManagedWebEngine.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new InvalidOperationException("The repository root was not found.");
    }
}
