using System.Text;
using ManagedWebEngine.Host;
using static ManagedWebEngine.Core.Tests.TextSelectionTests;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// The clipboard (#1423) through the engine's messages, with the real parser, layout and Jint: copy, cut and paste fire
/// ClipboardEvents whose clipboardData a page reads and changes, copying puts text and HTML on the host's clipboard, pasted
/// HTML is sanitized, and navigator.clipboard needs user activation, asks the host before reading and is refused to a
/// cross-origin frame.
/// </summary>
public sealed class ClipboardTests
{
    private static readonly PageId Id = TextSelectionTests.Page;

    private const string Style = "<style>body{margin:0;font:20px monospace;background:#fff}#e{width:400px;outline:none}p{margin:0}</style>";

    [Fact]
    public async Task A_copy_handler_with_setData_and_preventDefault_changes_the_copied_data_and_a_plain_copy_puts_text_and_html()
    {
        await using var session = await Session.OpenAsync(Style + "<p id=p>Hello <b>bold</b> world</p><script>"
            + "document.addEventListener('copy',e=>{console.log(['copy',e.constructor.name,e.isTrusted,e.cancelable,e.clipboardData.types.length].join('|'));"
            + "if(window.custom){e.clipboardData.setData('text','custom');e.clipboardData.setData('text/html','<i>x</i>');e.preventDefault();}"
            + "window.data=e.clipboardData;});</script>", scripts: true);

        await Ctrl(session, "a");
        await Ctrl(session, "c");
        var plain = await session.SyncAsync();
        var copied = plain.OfType<CopyToClipboard>().Single();
        Assert.Equal("Hello bold world", copied.Text);
        Assert.Contains("<b>bold</b>", copied.Html, StringComparison.Ordinal);
        Assert.Contains("copy|ClipboardEvent|true|true|0", Lines(plain));

        await session.SendAsync(new EvaluateScript(Id, 1, "window.custom=true", true, false, null));
        await Ctrl(session, "c");
        var custom = await session.SyncAsync();
        Assert.Equal(new CopyToClipboard(Id, "custom", "<i>x</i>"), custom.OfType<CopyToClipboard>().Single());

        // After the event its data is protected: nothing readable or writable any more.
        await session.SendAsync(new EvaluateScript(Id, 2, "data.setData('text/plain','late');console.log('after|'+data.getData('text/plain')+'|'+data.types.join(','))", true, false, null));
        Assert.Contains("after||text/plain,text/html", Lines(await session.SyncAsync()));
    }

    [Fact]
    public async Task A_canceled_cut_deletes_nothing_and_a_plain_cut_in_a_field_copies_and_deletes()
    {
        await using var session = await Session.OpenAsync(Style + "<input id=f value=abc><script>const f=document.getElementById('f');"
            + "f.addEventListener('cut',e=>{if(window.cancel)e.preventDefault();});f.focus();f.select();</script>", scripts: true);

        await session.SendAsync(new EvaluateScript(Id, 1, "window.cancel=true", true, false, null));
        await Ctrl(session, "x");
        await session.SendAsync(new EvaluateScript(Id, 2, "console.log('value|'+f.value)", true, false, null));
        var canceled = await session.SyncAsync();
        Assert.Empty(canceled.OfType<CopyToClipboard>());
        Assert.Contains("value|abc", Lines(canceled));

        await session.SendAsync(new EvaluateScript(Id, 3, "window.cancel=false", true, false, null));
        await Ctrl(session, "x");
        await session.SendAsync(new EvaluateScript(Id, 4, "console.log('value|'+f.value)", true, false, null));
        var cut = await session.SyncAsync();
        Assert.Equal(new CopyToClipboard(Id, "abc"), cut.OfType<CopyToClipboard>().Single());
        Assert.Contains("value|", Lines(cut));
    }

    [Fact]
    public async Task A_paste_handler_reads_text_html_and_files_and_a_canceled_paste_inserts_nothing()
    {
        await using var session = await Session.OpenAsync(Style + "<div id=e contenteditable>ab</div><script>const e=document.getElementById('e');"
            + "e.addEventListener('paste',ev=>{const d=ev.clipboardData;const f=d.files[0];"
            + "console.log(['paste',d.types.join(','),d.getData('text'),d.getData('text/html'),d.items.length,d.items[2].kind,d.items[2].getAsFile()===f,f.name,f.type,f.size,f instanceof File].join('|'));"
            + "d.setData('text/plain','changed');if(window.cancel)ev.preventDefault();});"
            + "e.addEventListener('input',v=>console.log(['input',v.inputType,e.innerHTML].join('|')));</script>", scripts: true);

        await session.ClickAsync(2 * 12 + 2, 12, 0);
        await session.SendAsync(new EvaluateScript(Id, 1, "window.cancel=true", true, false, null));
        await session.SendAsync(new PasteText(Id, "x y", "<i>x</i> y", [new ClipboardFile("image.png", "image/png", [1, 2, 3])]));
        await session.SendAsync(new EvaluateScript(Id, 2, "console.log('html|'+e.innerHTML)", true, false, null));
        var canceled = Lines(await session.SyncAsync());
        Assert.Contains("paste|text/plain,text/html,Files|x y|<i>x</i> y|3|file|true|image.png|image/png|3|true", canceled);
        Assert.Contains("html|ab", canceled);
        Assert.DoesNotContain(canceled, line => line.StartsWith("input|", StringComparison.Ordinal));

        // Not canceled: the HTML goes in at the caret (the read-only data kept its text).
        await session.SendAsync(new EvaluateScript(Id, 3, "window.cancel=false", true, false, null));
        await session.SendAsync(new PasteText(Id, "x y", "<i>x</i> y", [new ClipboardFile("image.png", "image/png", [1, 2, 3])]));
        Assert.Contains("input|insertFromPaste|ab<i>x</i> y", Lines(await session.SyncAsync()));
    }

    [Fact]
    public async Task Pasted_html_arrives_without_scripts_event_handlers_javascript_links_and_embedded_content()
    {
        await using var session = await Session.OpenAsync(Style + "<div id=e contenteditable style=\"height:40px\"></div><script>const e=document.getElementById('e');"
            + "e.addEventListener('input',v=>console.log(['input',e.innerHTML].join('|')));e.focus();</script>", scripts: true);

        await session.ClickAsync(10, 10, 0);
        await session.SendAsync(new PasteText(Id, "bold link ok",
            "<!--StartFragment--><b onclick=\"window.bad=1\" style=\"color:red\">bold</b><script>window.bad=2</script>"
            + "<a href=\" JAVA\tSCRIPT:window.bad=3\">link</a><a href=\"https://example.com/\">ok</a><iframe srcdoc=\"x\"></iframe>"
            + "<object data=\"x\"></object><style>p{}</style><!--EndFragment-->"));
        await session.SendAsync(new EvaluateScript(Id, 1, "console.log('bad|'+window.bad)", true, false, null));
        var log = Lines(await session.SyncAsync());

        Assert.Contains("input|<b style=\"color:red\">bold</b><a>link</a><a href=\"https://example.com/\">ok</a>", log);
        Assert.Contains("bad|undefined", log);
    }

    [Fact]
    public async Task Navigator_clipboard_needs_activation_asks_the_host_before_reading_and_is_refused_to_a_cross_origin_frame()
    {
        var pages = new Pages(new Dictionary<string, string>
        {
            ["https://site.test/"] = Style + "<body style='height:200px'><iframe src='https://other.test/frame' style='width:50px;height:50px'></iframe><script>"
                + "const log=(...a)=>console.log(a.join('|'));const name=(p)=>p.then(()=>'resolved',e=>e.name);"
                + "(async()=>{log('write-without',await name(navigator.clipboard.writeText('w')));log('read-without',await name(navigator.clipboard.readText()));})();"
                + "document.body.onclick=()=>{navigator.clipboard.writeText('written');frames[0].postMessage('go','*');setTimeout(async()=>{"
                + "const items=await navigator.clipboard.read();log('types',items[0].types.join(','));"
                + "const hb=await items[0].getType('text/html');log('html',await hb.text());log('refused',await name(navigator.clipboard.readText()));},0);};"
                + "</script></body>",
            ["https://other.test/frame"] = "<script>onmessage=async()=>{let r;try{await navigator.clipboard.writeText('x');r='resolved';}catch(e){r=e.name;}"
                + "console.log('frame|'+r);};</script>",
        });
        await using var session = await Session.OpenAsync(string.Empty, http: pages, url: "https://site.test/", scripts: true);

        // The page's first calls ran while it loaded, without activation.
        await session.SyncAsync();
        var start = Lines([.. session.Received]);
        Assert.Contains("write-without|NotAllowedError", start);
        Assert.Contains("read-without|NotAllowedError", start);

        await session.ClickAsync(300, 150, 0);
        var messages = await ReadUntilAsync(session, m => m is ClipboardReadRequested);
        Assert.Equal(new CopyToClipboard(Id, "written"), messages.OfType<CopyToClipboard>().Single());
        var read = messages.OfType<ClipboardReadRequested>().Single();
        Assert.Equal("https://site.test", read.Origin);
        await session.SendAsync(new ClipboardReadAnswered(Id, read.RequestId, true, "text", "<b>t</b>"));

        var second = await ReadUntilAsync(session, m => m is ClipboardReadRequested);
        await session.SendAsync(new ClipboardReadAnswered(Id, second.OfType<ClipboardReadRequested>().Single().RequestId, false));
        await ReadUntilAsync(session, m => m is ConsoleMessage { Text: var t } && t.StartsWith("refused", StringComparison.Ordinal));
        var log = Lines([.. session.Received]);
        Assert.Contains("types|text/plain,text/html", log);
        Assert.Contains("html|<b>t</b>", log);
        Assert.Contains("refused|NotAllowedError", log);
        Assert.Contains("frame|NotAllowedError", log);
    }

    private static ValueTask Ctrl(Session session, string key) =>
        session.SendAsync(new KeyInput(Id, KeyAction.Down, key, "Key" + key.ToUpperInvariant(), Modifiers.Control, false, 0));

    private static async Task<List<EngineMessage>> ReadUntilAsync(Session session, Func<EngineMessage, bool> until)
    {
        var all = new List<EngineMessage>();
        for (var i = 0; i < 200 && !all.Any(until); i++)
        {
            all.AddRange(await session.SyncAsync());
        }

        return all;
    }

    private static string[] Lines(List<EngineMessage> messages) => [.. messages.OfType<ConsoleMessage>().Select(m => m.Text)];

    /// <summary>The pages of the test by URL, as text/html.</summary>
    private sealed class Pages(Dictionary<string, string> pages) : Net.IHttpTransport
    {
        public Task<Net.HttpResponse> SendAsync(Net.HttpRequest request, CancellationToken cancellationToken)
        {
            var headers = new Net.HeaderList();
            headers.Add("Content-Type", "text/html; charset=utf-8");
            var found = pages.TryGetValue(request.Url.Href, out var html);
            return Task.FromResult(new Net.HttpResponse
            {
                Url = request.Url,
                Status = found ? 200 : 404,
                StatusText = found ? "OK" : "Not Found",
                Headers = headers,
                Protocol = Net.HttpProtocol.Http11,
                Body = new MemoryStream(Encoding.UTF8.GetBytes(html ?? string.Empty)),
            });
        }
    }
}
