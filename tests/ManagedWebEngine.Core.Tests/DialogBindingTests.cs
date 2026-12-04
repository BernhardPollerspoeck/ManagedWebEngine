using System.Text;
using ManagedWebEngine.Css.AngleSharp;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Html;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Script;
using ManagedWebEngine.Script.Jint;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// HTMLDialogElement, the popover API, inert reflection and the :modal and :popover-open pseudo-classes through the real
/// stack (#1236): the AngleSharp parser, Jint and the AngleSharp style engine for matches().
/// </summary>
public sealed class DialogBindingTests
{
    private const string Page = """
        <!DOCTYPE html>
        <html><body><div id="page">page</div>
        <dialog id="d"><form method="dialog"><button value="ok">OK</button></form></dialog>
        <div id="menu" popover><div id="sub" popover="auto"></div></div><div id="toast" popover="manual"></div><div id="none"></div>
        </body></html>
        """;

    [Fact]
    public void Dialog_members_open_and_close_and_fire_cancel_and_close()
    {
        var (log, document) = Run("""
            const d = document.getElementById('d');
            log(d instanceof HTMLDialogElement, d.open, JSON.stringify(d.returnValue));
            d.addEventListener('cancel', e => log('cancel', e.cancelable));
            d.addEventListener('close', () => log('close', d.open, d.returnValue));
            d.show();
            log(d.open, d.matches(':modal'));
            try { d.showModal(); } catch (e) { log(e.name); }
            d.close('first');
            d.showModal();
            log(d.open, d.matches(':modal'), d.matches('dialog:modal'));
            d.requestClose('second');
            d.returnValue = 'set';
            log(d.returnValue);
            """);

        Assert.Equal(
        [
            "true false \"\"",
            "true false",
            "InvalidStateError",
            "close false first",
            "true true true",
            "cancel true",
            "close false second",
            "set",
        ], log);
        Assert.Empty(document.TopLayer);
    }

    [Fact]
    public void Popover_members_reflect_show_hide_and_toggle_with_beforetoggle_and_toggle()
    {
        var (log, document) = Run("""
            const menu = document.getElementById('menu'), sub = document.getElementById('sub'), toast = document.getElementById('toast');
            log(menu.popover, sub.popover, toast.popover, document.getElementById('none').popover);
            menu.addEventListener('beforetoggle', e => log('beforetoggle', e.oldState, e.newState, e instanceof ToggleEvent));
            menu.addEventListener('toggle', e => log('toggle', e.newState));
            toast.showPopover();
            menu.showPopover();
            sub.showPopover();
            log(menu.matches(':popover-open'), sub.matches(':popover-open'), toast.matches(':popover-open'));
            log(menu.togglePopover(), sub.matches(':popover-open'), toast.matches(':popover-open'));
            log(menu.togglePopover(true), menu.togglePopover({ force: true }));
            menu.hidePopover();
            try { document.getElementById('none').showPopover(); } catch (e) { log(e.name); }
            menu.popover = 'manual';
            log(menu.getAttribute('popover'), menu.popover);
            """);

        Assert.Equal(
        [
            "auto auto manual null",
            "beforetoggle closed open true",
            "toggle open",
            "true true true",
            "beforetoggle open closed true",
            "toggle closed",
            "false false true",
            "beforetoggle closed open true",
            "toggle open",
            "true true",
            "beforetoggle open closed true",
            "toggle closed",
            "NotSupportedError",
            "manual manual",
        ], log);
        Assert.Equal("toast", Assert.Single(document.TopLayer).GetAttribute("id"));
    }

    [Fact]
    public void Inert_reflects_the_attribute()
    {
        var (log, document) = Run("""
            const page = document.getElementById('page');
            log(page.inert);
            page.inert = true;
            log(page.inert, page.hasAttribute('inert'));
            """);

        Assert.Equal(["false", "true true"], log);
        Assert.True(Document.IsInert(document.GetElementById("page")!.FirstChild!));
    }

    private static (List<string> Log, Document Document) Run(string script)
    {
        var url = Url.TryParse("https://dom.test/page.html", null, out var parsed) ? parsed! : throw new InvalidOperationException();
        var document = new AngleSharpHtmlParser().ParseDocument(Encoding.UTF8.GetBytes(Page), new HtmlParseOptions(url)).Document;
        var cssParser = new AngleSharpCssParser();
        var log = new List<string>();
        using var runner = new ScriptRunner(new JintScriptEngine(), document, new AngleSharpHtmlParser(), cssParser, new AngleSharpStyleEngine(cssParser),
            ScriptLimits.Default, (level, text, _, _) => log.Add(level == Host.ConsoleLevel.Log ? text : $"{level}: {text}"),
            (_, _) => null, (_, _) => null,
            (_, _) => Task.FromException<ScriptResponse>(new InvalidOperationException("No network in this test.")),
            _ => Task.FromResult<ScriptSource?>(null));
        runner.Run(new ScriptSource("function log(...args) { console.log(args.map(String).join(' ')); }\n" + script, url.Href));
        return (log, document);
    }
}
