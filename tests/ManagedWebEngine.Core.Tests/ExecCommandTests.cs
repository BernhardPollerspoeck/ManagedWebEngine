using ManagedWebEngine.Host;
using SkiaSharp;
using static ManagedWebEngine.Core.Tests.TextSelectionTests;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// document.execCommand, the queryCommand* methods and designMode (#1421) with the real parser, style engine, layout and Jint:
/// each command on a selection marked with [ and ] in the host's markup, the DOM it leaves, its beforeinput and input, and
/// Ctrl+B, Ctrl+I and Ctrl+U in a focused host.
/// </summary>
public sealed class ExecCommandTests
{
    private static readonly PageId Id = TextSelectionTests.Page;

    private const string Style = "<style>body{margin:0;font:20px monospace;background:#fff}#e{width:400px;outline:none}p{margin:0}</style>";

    // t(markup, command, value): the markup into the host, the selection between [ and ], the command; logs
    // "command|result|innerHTML".
    private const string Harness = "<script>const e=document.getElementById('e');"
        + "function sel(html){e.innerHTML=html;let s=null,f=null;const n=[];const walk=x=>{if(x.nodeType==3)n.push(x);for(const c of x.childNodes)walk(c);};walk(e);"
        + "for(const x of n){let i;while((i=x.data.search(/[\\[\\]]/))>=0){const c=x.data[i];"
        + "x.deleteData(i,1);if(c=='[')s=[x,i];else f=[x,i];}}getSelection().setBaseAndExtent(s[0],s[1],f[0],f[1]);}"
        + "function t(html,cmd,val){sel(html);const r=document.execCommand(cmd,false,val);console.log([cmd,r,e.innerHTML].join('|'));}"
        + "</script>";

    [Fact]
    public async Task The_commands_format_the_selection_across_inline_and_block_boundaries()
    {
        await using var session = await Session.OpenAsync(Style + "<div id=e contenteditable></div>" + Harness + "<script>"
            + "t('foo[bar]baz','bold');"
            + "t('foo<b>[bar]</b>baz','bold');"
            + "t('<b>fo[ob]ar</b>','bold');"
            + "t('<p>a[b</p><p>c]d</p>','italic');"
            + "t('a[b]c','underline');t('a[b]c','strikeThrough');t('a[b]c','subscript');t('a<sub>[b]</sub>c','superscript');"
            + "document.execCommand('styleWithCSS',false,'true');t('a[b]c','bold');document.execCommand('styleWithCSS',false,'false');"
            + "t('<p>[a</p><p>b]</p>','insertOrderedList');"
            + "t('<ol><li>[a</li><li>b]</li></ol>','insertOrderedList');"
            + "t('<ol><li>[a]</li></ol>','insertUnorderedList');"
            + "t('<p>[a]</p>','formatBlock','<h1>');"
            + "t('[a]b','formatBlock','pre');"
            + "t('foo[bar]baz','createLink','http://x/');"
            + "t('<a href=\"http://x/\">f[o]o</a>','unlink');"
            + "t('a[]b','insertHTML','<i>x</i>');"
            + "t('a[]b','insertText','xy');"
            + "t('a[]b','insertImage','i.png');"
            + "t('a[]b','insertHorizontalRule');"
            + "t('ab[]c','delete');t('a[]bc','forwardDelete');"
            + "t('<p>ab[]cd</p>','insertParagraph');t('ab[]cd','insertLineBreak');"
            + "t('<p>[a]</p>','justifyCenter');t('<p>[a]</p>','justifyFull');"
            + "t('<p>[a]</p>','indent');"
            + "t('<blockquote style=\"margin: 0 0 0 40px; border: none; padding: 0px;\"><p>[a]</p></blockquote>','outdent');"
            + "t('<ul><li>a</li><li>[b]</li></ul>','indent');"
            + "t('[a]','foreColor','red');t('[a]','backColor','yellow');t('[a]','fontName','serif');t('[a]','fontSize','5');"
            + "t('<b>[a</b><i>b]</i>','removeFormat');"
            + "t('<p>[a]</p>','bogus');"
            + "</script>", scripts: true);

        Assert.Equal(
        [
            "bold|true|foo<b>bar</b>baz",
            "bold|true|foobarbaz",
            "bold|true|<b>fo</b>ob<b>ar</b>",
            "italic|true|<p>a<i>b</i></p><p><i>c</i>d</p>",
            "underline|true|a<u>b</u>c",
            "strikeThrough|true|a<strike>b</strike>c",
            "subscript|true|a<sub>b</sub>c",
            "superscript|true|a<sup>b</sup>c",
            "bold|true|a<span style=\"font-weight: bold;\">b</span>c",
            "insertOrderedList|true|<ol><li>a</li><li>b</li></ol>",
            "insertOrderedList|true|a<br>b<br>",
            "insertUnorderedList|true|<ul><li>a</li></ul>",
            "formatBlock|true|<h1>a</h1>",
            "formatBlock|true|<pre>ab</pre>",
            "createLink|true|foo<a href=\"http://x/\">bar</a>baz",
            "unlink|true|<a href=\"http://x/\">f</a>o<a href=\"http://x/\">o</a>",
            "insertHTML|true|a<i>x</i>b",
            "insertText|true|axyb",
            "insertImage|true|a<img src=\"i.png\">b",
            "insertHorizontalRule|true|a<hr>b",
            "delete|true|ac",
            "forwardDelete|true|ac",
            "insertParagraph|true|<p>ab</p><p>cd</p>",
            "insertLineBreak|true|ab<br>cd",
            "justifyCenter|true|<p style=\"text-align: center;\">a</p>",
            "justifyFull|true|<p style=\"text-align: justify;\">a</p>",
            "indent|true|<blockquote style=\"margin: 0 0 0 40px; border: none; padding: 0px;\"><p>a</p></blockquote>",
            "outdent|true|<p>a</p>",
            "indent|true|<ul><li>a</li><ul><li>b</li></ul></ul>",
            "foreColor|true|<font color=\"red\">a</font>",
            "backColor|true|<span style=\"background-color: yellow;\">a</span>",
            "fontName|true|<font face=\"serif\">a</font>",
            "fontSize|true|<font size=\"5\">a</font>",
            "removeFormat|true|ab",
            "bogus|false|<p>a</p>",
        ], Lines(session.Received));
    }

    [Fact]
    public async Task Queries_reflect_the_selection_and_commands_outside_an_editing_host_do_nothing()
    {
        await using var session = await Session.OpenAsync(Style + "<div id=e contenteditable></div><p id=o>outside</p>" + Harness + "<script>"
            + "const q=(c)=>[document.queryCommandState(c),document.queryCommandValue(c)].join(':');"
            + "const p=document.getElementById('o');console.log('position',document.body.compareDocumentPosition(e),e.compareDocumentPosition(document.body),"
            + "e.compareDocumentPosition(p),p.compareDocumentPosition(e),e.compareDocumentPosition(e),document.location===location);"
            + "console.log(document.queryCommandSupported('bold'),document.queryCommandSupported('BOLD'),document.queryCommandSupported('nope'));"
            + "sel('<b>a[b]c</b>');console.log('b',q('bold'),q('italic'),document.queryCommandEnabled('bold'));"
            + "sel('<span style=\"font-weight: bold\">a[b]c</span>');console.log('css',q('bold'));"
            + "sel('<p>a[b]c</p><b>d</b>');console.log('mixed',q('bold'));"
            + "sel('<i>[a]</i><u>b</u>');console.log('i',q('italic'),q('underline'));"
            + "sel('<h2>a[]b</h2>');console.log('block',document.queryCommandValue('formatBlock'));"
            + "sel('<ol><li>a[]b</li></ol>');console.log('list',q('insertOrderedList'),q('insertUnorderedList'));"
            + "sel('<p style=\"text-align: center\">a[]b</p>');console.log('align',q('justifyCenter'),q('justifyLeft'));"
            + "sel('<span style=\"color: rgb(255, 0, 0)\">a[]b</span>');console.log('color',document.queryCommandValue('foreColor'));"
            + "console.log('separator',document.queryCommandValue('defaultParagraphSeparator'),document.execCommand('defaultParagraphSeparator',false,'p'),"
            + "document.queryCommandValue('defaultParagraphSeparator'));"
            + "const o=document.getElementById('o');getSelection().setBaseAndExtent(o.firstChild,0,o.firstChild,3);"
            + "console.log('outside',document.queryCommandEnabled('bold'),document.execCommand('bold'),o.innerHTML,document.queryCommandState('bold'));"
            + "</script>", scripts: true);

        Assert.Equal(
        [
            "position 20 10 4 2 0 true",
            "true true false",
            "b true:true false:false true",
            "css true:true",
            "mixed false:false",
            "i true:true false:false",
            "block h2",
            "list true:true false:false",
            "align true:center false:center",
            "color rgb(255, 0, 0)",
            "separator div true p",
            "outside false false outside false",
        ], Lines(session.Received));
    }

    [Fact]
    public async Task Commands_fire_a_cancelable_beforeinput_and_input_and_a_canceled_one_changes_nothing()
    {
        await using var session = await Session.OpenAsync(Style + "<div id=e contenteditable></div>" + Harness + "<script>"
            + "e.addEventListener('beforeinput',v=>{console.log(['before',v.inputType,v.data,v.cancelable].join('|'));if(window.cancel)v.preventDefault();});"
            + "e.addEventListener('input',v=>console.log(['input',v.inputType,v.data].join('|')));"
            + "t('a[b]c','bold');t('<p>[a]</p>','insertUnorderedList');t('[a]','foreColor','red');t('a[]b','insertText','x');"
            + "window.cancel=true;t('a[b]c','italic');"
            + "</script>", scripts: true);

        Assert.Equal(
        [
            "before|formatBold||true", "input|formatBold|", "bold|true|a<b>b</b>c",
            "before|insertUnorderedList||true", "input|insertUnorderedList|", "insertUnorderedList|true|<ul><li>a</li></ul>",
            "before|formatFontColor|red|true", "input|formatFontColor|red", "foreColor|true|<font color=\"red\">a</font>",
            "before|insertText|x|true", "input|insertText|x", "insertText|true|axb",
            "before|formatItalic||true", "italic|false|abc",
        ], Lines(session.Received));
    }

    [Fact]
    public async Task DesignMode_makes_the_body_the_editing_host()
    {
        await using var session = await Session.OpenAsync(Style + "<p id=p>hello</p><script>"
            + "console.log(document.designMode,document.execCommand('insertText',false,'x'));"
            + "document.designMode='ON';const p=document.getElementById('p');"
            + "getSelection().setBaseAndExtent(p.firstChild,0,p.firstChild,5);"
            + "console.log(document.designMode,document.execCommand('bold'),p.innerHTML,p.isContentEditable);"
            + "document.designMode='off';console.log(document.designMode,document.execCommand('italic'),p.innerHTML);"
            + "</script>", scripts: true);

        Assert.Equal(["off false", "on true <b>hello</b> true", "off false <b>hello</b>"], Lines(session.Received));

        // Back on, with a link inside the body focused: the body still edits typed text.
        await session.SendAsync(new EvaluateScript(Id, 1, "document.designMode='on';document.body.insertAdjacentHTML('beforeend','<a id=a href=#>link</a>');"
            + "document.getElementById('a').focus();{const t=document.getElementById('p').firstChild.firstChild;getSelection().collapse(t,5);}"
            + "document.body.addEventListener('input',v=>console.log(v.inputType+'|'+document.getElementById('p').innerHTML));", true, false, null));
        await session.SendAsync(new TextInput(Id, "!"));
        Assert.Contains("insertText|<b>hello!</b>", Lines(await session.SyncAsync()));
    }

    [Fact]
    public async Task QueryCommandEnabled_and_execCommand_agree_on_a_selection_that_leaves_the_host()
    {
        await using var session = await Session.OpenAsync(Style + "<div id=e contenteditable>in</div><p id=o>out</p><script>"
            + "const e=document.getElementById('e'),o=document.getElementById('o');"
            + "getSelection().setBaseAndExtent(e.firstChild,0,o.firstChild,2);"
            + "console.log(document.queryCommandEnabled('bold'),document.execCommand('bold'),e.innerHTML);"
            + "getSelection().setBaseAndExtent(e.firstChild,0,e.firstChild,2);"
            + "console.log(document.queryCommandEnabled('bold'),document.execCommand('bold'),e.innerHTML);"
            + "</script>", scripts: true);

        Assert.Equal(["false false in", "true true <b>in</b>"], Lines(session.Received));
    }

    [Fact]
    public async Task Ctrl_b_i_and_u_format_the_selection_in_a_focused_host()
    {
        await using var session = await Session.OpenAsync(Style
            + "<style>#e b{font-family:sans-serif}#e i{color:#06c}</style>"
            + "<div id=e contenteditable style=\"padding:4px;border:1px solid #888\">Plain bold italic under</div>"
            + "<script>const e=document.getElementById('e');e.focus();const x=e.firstChild;"
            + "e.addEventListener('input',v=>console.log(v.inputType+'|'+e.innerHTML));</script>", scripts: true);

        await session.SendAsync(new EvaluateScript(Id, 1, "{const n=e.firstChild;getSelection().setBaseAndExtent(n,6,n,10)}", true, false, null));
        await session.KeyAsync("b", Modifiers.Control);
        await session.SendAsync(new EvaluateScript(Id, 2,
            "{const n=e.childNodes[2];getSelection().setBaseAndExtent(n,1,n,7)}", true, false, null));
        await session.KeyAsync("i", Modifiers.Control);
        await session.SendAsync(new EvaluateScript(Id, 3,
            "{const m=e.lastChild;getSelection().setBaseAndExtent(m,1,m,6)}", true, false, null));
        await session.KeyAsync("u", Modifiers.Control);
        var messages = await session.SyncAsync();

        Assert.Equal(
        [
            "formatBold|Plain <b>bold</b> italic under",
            "formatItalic|Plain <b>bold</b> <i>italic</i> under",
            "formatUnderline|Plain <b>bold</b> <i>italic</i> <u>under</u>",
        ], Lines(messages));
        SaveScreenshot(await session.FramePixelsAsync(), "formatted.png");
    }

    private static string[] Lines(List<EngineMessage> messages) =>
        [.. messages.OfType<ConsoleMessage>().Select(m => m.Text)];

    /// <summary>Writes the frame as PNG to <c>screenshots/exec-command/</c> (MANAGEDWEBENGINE_SCREENSHOTS, else the output folder).</summary>
    private static void SaveScreenshot(byte[] pixels, string name)
    {
        var root = Environment.GetEnvironmentVariable("MANAGEDWEBENGINE_SCREENSHOTS") is { Length: > 0 } folder
            ? folder
            : Path.Combine(AppContext.BaseDirectory, "screenshots");
        var target = Path.Combine(root, "exec-command");
        Directory.CreateDirectory(target);
        var info = new SKImageInfo(TextSelectionTests.Width, TextSelectionTests.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var image = SKImage.FromPixelCopy(info, pixels, TextSelectionTests.Width * 4);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(Path.Combine(target, name), png.ToArray());
    }
}
