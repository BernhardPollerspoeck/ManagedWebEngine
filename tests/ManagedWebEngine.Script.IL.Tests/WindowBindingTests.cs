using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>
/// The window's bindings of the own engine in a realm with a document (#1475): the global object as the window, location,
/// history, navigator, the timers and animation frames, the dialogs, matchMedia, the event classes, the event handlers and
/// their content attributes with the host's CSP check, performance and MutationObserver.
/// </summary>
public sealed class WindowBindingTests
{
    private const string PageUrl = "https://example.test/a/b?q=1#top";

    private readonly TestHost _host = new() { DocumentUrl = PageUrl };
    private readonly Document _document = new(Url.TryParse(PageUrl, null, out var url) ? url! : throw new InvalidOperationException());

    private IScriptRealm CreateRealm() =>
        new ILScriptEngine().CreateRealm(new ScriptRealmOptions(PageUrl, _host) { Document = _document });

    private string Run(IScriptRealm realm, string script)
    {
        var result = realm.Evaluate(new ScriptSource(script, "test.js"));
        Assert.True(result.Succeeded, result.Error?.Message);
        return string.Join("\n", _host.Lines);
    }

    [Fact]
    public void The_global_object_is_the_window_and_its_event_target()
    {
        using var realm = CreateRealm();
        var output = Run(realm, """
            console.log(window === globalThis, self === window, frames === window, top === window, parent === window);
            console.log(Object.getPrototypeOf(window) === Window.prototype, window instanceof EventTarget, String(window.opener));
            let seen = [];
            addEventListener('ping', function (e) { seen.push(this === window, e.currentTarget === window); });
            window.dispatchEvent(new Event('ping'));
            console.log(seen.join());
            window.onload = function (e) { seen.push('onload ' + e.type); return false; };
            const load = new Event('load', { cancelable: true });
            dispatchEvent(load);
            console.log(seen.at(-1), load.defaultPrevented, typeof window.onload, window.onclick);
            window.onload = 42;
            console.log(window.onload);
            """);
        Assert.Equal(
            "true true true true true\ntrue true null\ntrue,true\nonload load true function null\nnull", output);
    }

    [Fact]
    public void Location_history_and_navigator_go_to_the_host()
    {
        using var realm = CreateRealm();
        var output = Run(realm, """
            console.log(location.href, location.origin, location.protocol, location.host, location.pathname, location.search, location.hash);
            location.hash = 'next';
            location.assign('c');
            location.replace('/d');
            history.pushState({ a: [1, 2] }, '', '/e');
            console.log(history.length, JSON.stringify(history.state), history.state === history.state);
            try { history.pushState(null, '', 'https://other.test/'); } catch (e) { console.log(e.name, e instanceof DOMException); }
            history.back();
            console.log(navigator.userAgent, navigator.language, navigator.languages === navigator.languages, navigator.languages.join());
            console.log(String(location), location instanceof Location, Object.prototype.toString.call(history));
            """);
        Assert.Equal(
            "https://example.test/a/b?q=1#top https://example.test https: example.test /a/b ?q=1 #top\n"
            + "2 {\"a\":[1,2]} true\nSecurityError true\ntest en true en\nhttps://example.test/a/b?q=1#top true [object History]",
            output);
        Assert.Equal(
        [
            "navigate https://example.test/a/b?q=1#next False", "navigate https://example.test/a/c False",
            "navigate https://example.test/d True", "push https://example.test/e {\"a\":[1,2]} False", "traverse -1",
        ], _host.Calls);
    }

    [Fact]
    public void Timers_frames_dialogs_and_matchMedia_go_to_the_host()
    {
        using var realm = CreateRealm();
        Run(realm, """
            setTimeout(function (a, b) { console.log('timeout', this === window, a, b); }, 5, 'x', 'y');
            setTimeout("console.log('string handler')");
            requestAnimationFrame(t => console.log('frame', t));
            try { requestAnimationFrame(1); } catch (e) { console.log(e.name); }
            console.log(confirm('sure?'), prompt('name?', 'n'), matchMedia('(min-width: 100px)').matches, matchMedia('print').matches);
            console.log(innerWidth, innerHeight, devicePixelRatio, scrollY);
            scrollBy(0, 10);
            """);
        _host.RunEventLoop(realm);
        Assert.True(realm.Invoke(_host.Frames[0], [16.5]).Succeeded);
        Assert.Equal(["TypeError", "true answer true false", "800 600 1 0", "timeout true x y", "string handler", "frame 16.5"], _host.Lines);
        Assert.Equal(["Confirm sure?", "Prompt name?", "scroll 0 10"], _host.Calls);
    }

    [Fact]
    public void A_string_timer_is_refused_when_the_host_refuses_string_compilation()
    {
        using var realm = CreateRealm();
        _host.StringCompilationRefusal = "Refused to evaluate a string as JavaScript.";
        Run(realm, "setTimeout(\"console.log('ran')\");");
        _host.RunEventLoop(realm);
        Assert.Equal(["error: EvalError: Refused to evaluate a string as JavaScript."], _host.Lines);
    }

    [Fact]
    public void The_event_classes_take_their_dictionaries()
    {
        using var realm = CreateRealm();
        var output = Run(realm, """
            const click = new MouseEvent('click', { bubbles: true, clientX: 5, clientY: 6, ctrlKey: true, button: 1, view: window });
            console.log(click instanceof UIEvent, click instanceof Event, click.bubbles, click.clientX, click.y, click.ctrlKey,
              click.shiftKey, click.button, click.view === window, click.getModifierState('Control'));
            const key = new KeyboardEvent('keydown', { key: 'a', code: 'KeyA', repeat: true });
            console.log(key.key, key.code, key.repeat, KeyboardEvent.DOM_KEY_LOCATION_NUMPAD, Object.prototype.toString.call(key));
            const custom = new CustomEvent('c', { detail: { n: 1 } });
            console.log(custom.detail.n, new PopStateEvent('popstate', { state: [3] }).state[0], WheelEvent.DOM_DELTA_PAGE);
            console.log(new PointerEvent('pointerdown', { pointerType: 'pen', isPrimary: true }).pointerType, new FocusEvent('focus').relatedTarget);
            try { new UIEvent('x', { view: {} }); } catch (e) { console.log(e.name); }
            try { new BeforeUnloadEvent('beforeunload'); } catch (e) { console.log(e.name); }
            """);
        Assert.Equal(
            "true true true 5 6 true false 1 true true\na KeyA true 3 [object KeyboardEvent]\n1 3 2\npen null\nTypeError\nTypeError",
            output);
    }

    [Fact]
    public void Handler_attributes_compile_after_the_hosts_check_and_mutation_observers_see_the_changes()
    {
        var html = _document.AppendChild(_document.CreateElement("html"));
        var body = (Element)html.AppendChild(_document.CreateElement("body"));
        var button = _document.CreateElement("button");
        body.AppendChild(button);
        button.SetAttribute("onclick", "globalThis.button = this; console.log('clicked', event.type, typeof document);");
        using var realm = CreateRealm();
        button.DispatchEvent(new Event("click"));
        Run(realm, """
            const observer = new MutationObserver((records, o) => {
              console.log(records.length, records[0].type, records[0].attributeName, records[0].oldValue, o === observer, records[0].target === button);
            });
            observer.observe(button, { attributeOldValue: true });
            try { observer.observe(button, {}); } catch (e) { console.log(e.name); }
            """);
        button.SetAttribute("title", "one");
        _host.RunEventLoop(realm);
        _host.RefuseHandlerAttributes = true;
        button.SetAttribute("onclick", "console.log('must not run')");
        button.DispatchEvent(new Event("click"));
        Assert.Equal(["clicked click object", "TypeError", "1 attributes title null true true"], _host.Lines);
    }

    [Fact]
    public void Performance_marks_measures_and_observers()
    {
        using var realm = CreateRealm();
        Run(realm, """
            new PerformanceObserver((list, o) => console.log('observed', list.getEntries().map(e => e.entryType + ':' + e.name).join())).observe({ entryTypes: ['mark', 'measure'] });
            performance.mark('a', { startTime: 10, detail: { x: 1 } });
            performance.mark('b', { startTime: 25 });
            const m = performance.measure('a-b', 'a', 'b');
            console.log(m.startTime, m.duration, m instanceof PerformanceMeasure, performance.getEntriesByType('mark').length,
              performance.getEntriesByName('a')[0].detail.x, typeof performance.now(), performance.timeOrigin > 0);
            try { performance.measure('x', 'missing'); } catch (e) { console.log(e.name); }
            performance.clearMarks('a');
            console.log(performance.getEntries().map(e => e.name).join());
            """);
        _host.RunEventLoop(realm);
        Assert.Equal(["10 15 true 2 1 number true", "SyntaxError", "a-b,b", "observed mark:a,measure:a-b,mark:b"], _host.Lines);
    }
}
