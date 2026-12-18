using System.Text;

namespace ManagedWebEngine.Host.Core.Tests;

/// <summary>
/// The clipboard of the web view core (#1423): copied HTML reaches the wrappers, a paste carries text, HTML and files, a page's
/// clipboard read is refused without a handler, answered after consent with what the wrapper's reader returns, also through a
/// deferral; and CF_HTML, Windows' HTML clipboard format, round-trips.
/// </summary>
public sealed class ClipboardTests
{
    private static readonly PageId Page = CoreHarness.Page;

    [Fact]
    public async Task Copied_html_reaches_the_wrapper_and_a_paste_carries_text_html_and_files()
    {
        await using var harness = CoreHarness.Start();
        WebViewClipboardEventArgs? copied = null;
        harness.Core.CopyRequested += (_, e) => copied = e;

        harness.Deliver(new CopyToClipboard(Page, "bold", "<b>bold</b>"));
        harness.Core.Paste(new WebViewClipboardContent("t", "<i>t</i>", [new ClipboardFile("image.png", "image/png", [1])]));
        harness.Core.Paste(new WebViewClipboardContent(string.Empty, string.Empty, []));

        Assert.Equal(("bold", "<b>bold</b>"), (copied?.Text, copied?.Html));
        var paste = Assert.IsType<PasteText>(harness.Engine.Sent[^1]);
        Assert.Equal(("t", "<i>t</i>", "image.png"), (paste.Text, paste.Html, paste.Files![0].Name));
    }

    [Fact]
    public async Task A_read_is_refused_without_a_handler_and_answered_with_the_clipboard_after_consent()
    {
        await using var harness = CoreHarness.Start();
        harness.Core.ClipboardReader = () => Task.FromResult(new WebViewClipboardContent("text", "<b>t</b>", []));

        harness.Deliver(new ClipboardReadRequested(Page, 1, "https://site.test"));
        Assert.Equal(new ClipboardReadAnswered(Page, 1, Allowed: false), harness.Engine.Sent[^1]);

        WebViewClipboardReadEventArgs? seen = null;
        harness.Core.ClipboardReadRequested += (_, e) =>
        {
            seen = e;
            e.GetDeferral();
        };
        harness.Deliver(new ClipboardReadRequested(Page, 2, "https://site.test"));
        Assert.Equal("https://site.test", seen?.Origin);
        Assert.DoesNotContain(harness.Engine.Sent, m => m is ClipboardReadAnswered { RequestId: 2 });

        seen!.Allow = true;
        seen.Complete();
        seen.Allow = false;
        seen.Complete();
        var answer = Assert.IsType<ClipboardReadAnswered>(harness.Engine.Sent[^1]);
        Assert.Equal((2L, true, "text", "<b>t</b>"), (answer.RequestId, answer.Allowed, answer.Text, answer.Html));
        Assert.Single(harness.Engine.Sent, m => m is ClipboardReadAnswered { RequestId: 2 });
    }

    [Fact]
    public void Cf_html_round_trips_and_its_offsets_count_utf8_bytes()
    {
        var cfHtml = ClipboardHtml.ToCfHtml("<b>Grüße</b>");
        var bytes = Encoding.UTF8.GetBytes(cfHtml);
        int Offset(string name) => int.Parse(cfHtml.Split("\r\n").Single(line => line.StartsWith(name, StringComparison.Ordinal))[(name.Length + 1)..]);

        Assert.StartsWith("Version:0.9\r\n", cfHtml, StringComparison.Ordinal);
        Assert.Equal("<b>Grüße</b>", Encoding.UTF8.GetString(bytes, Offset("StartFragment"), Offset("EndFragment") - Offset("StartFragment")));
        Assert.Equal(bytes.Length, Offset("EndHTML"));
        Assert.Equal("<b>Grüße</b>", ClipboardHtml.FromCfHtml(cfHtml));
        Assert.Equal("<i>x</i>", ClipboardHtml.FromCfHtml("<i>x</i>"));
    }
}
