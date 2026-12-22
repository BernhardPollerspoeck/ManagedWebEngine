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
/// MutationObserver from script through the real stack: records are delivered in one microtask of Core's checkpoint after
/// the script, the options are checked as observe() does, takeRecords and disconnect work on the queue.
/// </summary>
public sealed class MutationObserverBindingTests
{
    private const string Page = """
        <!DOCTYPE html>
        <html><head><title>t</title></head><body><div id="main" class="a">text</div></body></html>
        """;

    [Fact]
    public void Several_changes_arrive_in_one_callback_in_a_microtask_after_the_script()
    {
        var log = Run("""
            const main = document.getElementById('main');
            const observer = new MutationObserver((records, self) => {
              log('callback', records.length, self === observer, this === undefined || this === globalThis);
              for (const r of records) {
                log(r.type, r.target.nodeName, r.addedNodes.length, r.removedNodes.length, r.attributeName, r.oldValue,
                  r instanceof MutationRecord, r.addedNodes === r.addedNodes);
              }
            });
            observer.observe(main, { childList: true, attributes: true, attributeOldValue: true, characterData: true, subtree: true });
            main.appendChild(document.createElement('span'));
            main.className = 'b';
            main.firstChild.data = 'changed';
            main.removeChild(main.lastChild);
            queueMicrotask(() => log('microtask queued after the changes'));
            log('script end');
            """);

        Assert.Equal(
        [
            "script end",
            "callback 4 true true",
            "childList DIV 1 0 null null true true",
            "attributes DIV 0 0 class a true true",
            "characterData #text 0 0 null null true true",
            "childList DIV 0 1 null null true true",
            "microtask queued after the changes",
        ], log);
    }

    [Fact]
    public void Observers_are_called_in_creation_order_and_one_registered_during_delivery_gets_a_later_callback()
    {
        var log = Run("""
            const main = document.getElementById('main');
            const first = new MutationObserver(records => {
              log('first', records.length);
              const late = new MutationObserver(r => log('late', r.length, r[0].attributeName));
              late.observe(main, { attributes: true });
              main.setAttribute('data-late', '1');
            });
            const second = new MutationObserver(records => log('second', records.map(r => r.attributeName).join()));
            second.observe(main, { attributes: true });
            first.observe(main, { attributes: true, attributeFilter: ['title'] });
            main.title = 'x';
            main.lang = 'en';
            """);

        // second takes data-late too: it is still pending in the same notify step when first's callback sets it.
        Assert.Equal(["first 1", "second title,lang,data-late", "late 1 data-late"], log);
    }

    [Fact]
    public void TakeRecords_empties_the_queue_and_disconnect_stops_delivery()
    {
        var log = Run("""
            const main = document.getElementById('main');
            const taken = new MutationObserver(() => log('taken: callback'));
            taken.observe(main, { attributes: true });
            const gone = new MutationObserver(() => log('gone: callback'));
            gone.observe(main, { attributes: true });
            main.id = 'x';
            const records = taken.takeRecords();
            log('took', records.length, records[0].attributeName, records[0].oldValue, taken.takeRecords().length);
            gone.disconnect();
            main.id = 'y';
            gone.disconnect();
            """);

        Assert.Equal(["took 1 id null 0", "taken: callback"], log);
    }

    [Fact]
    public void Observe_checks_its_options_like_the_standard()
    {
        var log = Run("""
            const main = document.getElementById('main');
            const observer = new MutationObserver(() => {});
            for (const options of [{}, { attributes: false, attributeOldValue: true }, { attributes: false, attributeFilter: [] },
                                   { characterData: false, characterDataOldValue: true }]) {
              try { observer.observe(main, options); log('accepted'); } catch (e) { log(e.name); }
            }
            try { observer.observe({}, { childList: true }); } catch (e) { log(e.name); }
            try { new MutationObserver(1); } catch (e) { log(e.name); }
            try { MutationObserver(() => {}); } catch (e) { log(e.name); }
            observer.observe(main, { attributeOldValue: true });
            observer.observe(main.firstChild, { characterDataOldValue: true });
            main.title = 'implied attributes';
            main.firstChild.data = 'implied characterData';
            log(observer.takeRecords().map(r => r.type + ':' + r.oldValue).join(), String(observer));
            """);

        Assert.Equal(
        [
            "TypeError", "TypeError", "TypeError", "TypeError", "TypeError", "TypeError", "TypeError",
            "attributes:null,characterData:text [object MutationObserver]",
        ], log);
    }

    [Fact]
    public void A_throwing_callback_is_reported_and_the_next_observer_still_runs()
    {
        var log = Run("""
            const main = document.getElementById('main');
            new MutationObserver(() => { throw new Error('boom'); }).observe(main, { attributes: true });
            new MutationObserver(() => log('second ran')).observe(main, { attributes: true });
            main.title = 'x';
            """);

        Assert.Equal(["Error: Uncaught Error: boom\n    at https://dom.test/page.html:3:36\n    at notifyMutationObservers (https://dom.test/page.html:3:22)",
            "second ran"], log);
    }

    private static List<string> Run(string script)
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
        return log;
    }
}
