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

    private IScriptRealm CreateRealm(ScriptLimits? limits = null) =>
        new ILScriptEngine().CreateRealm(new ScriptRealmOptions(PageUrl, _host) { Document = _document, Limits = limits ?? ScriptLimits.Default });

    /// <summary>
    /// A body with a div whose wrapper the script reaches as <c>globalThis.box</c> (through its handler attribute, until the
    /// DOM core binds document); call <see cref="RevealBox"/> after the realm exists.
    /// </summary>
    private (Element Body, Element Box) BodyWithBox()
    {
        var html = _document.AppendChild(_document.CreateElement("html"));
        var body = (Element)html.AppendChild(_document.CreateElement("body"));
        var box = _document.CreateElement("div");
        body.AppendChild(box);
        box.SetAttribute("onclick", "globalThis.box = this;");
        return (body, box);
    }

    private static void RevealBox(Element box) => box.DispatchEvent(new Event("click"));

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
            // A name of PerformanceTiming, as Jint's (#1624): navigationStart is 0, the others are not kept.
            const n = performance.measure('n', 'navigationStart', 'b');
            console.log(n.startTime, n.duration);
            try { performance.measure('y', 'domComplete'); } catch (e) { console.log(e.name); }
            performance.clearMarks('a');
            console.log(performance.getEntries().map(e => e.name).join());
            """);
        _host.RunEventLoop(realm);
        Assert.Equal(["10 15 true 2 1 number true", "SyntaxError", "0 25", "InvalidAccessError", "n,a-b,b", "observed measure:n,mark:a,measure:a-b,mark:b"], _host.Lines);
    }

    [Fact]
    public void Observers_idle_callbacks_computed_style_and_rectangles_go_through_the_host()
    {
        var (_, box) = BodyWithBox();
        using var realm = CreateRealm();
        RevealBox(box);
        Run(realm, """
            const io = new IntersectionObserver((entries, o) => {
              const e = entries[0];
              console.log('io', e.target === box, e.isIntersecting, e.intersectionRatio, e.boundingClientRect.width, e.rootBounds, o === io);
            }, { rootMargin: '10px 5%', threshold: [0.5, 0] });
            console.log(io.rootMargin, io.thresholds.join());
            io.observe(box);
            try { new IntersectionObserver(() => {}, { threshold: 2 }); } catch (e) { console.log(e.name); }
            try { new IntersectionObserver(() => {}, { rootMargin: 'x' }); } catch (e) { console.log(e.name); }
            const ro = new ResizeObserver(entries => console.log('ro', entries[0].contentRect.width, entries[0].borderBoxSize[0].inlineSize));
            ro.observe(box, { box: 'border-box' });
            try { ro.observe(box, { box: 'nope' }); } catch (e) { console.log(e.name); }
            requestIdleCallback(d => console.log('idle', d.didTimeout, d.timeRemaining() <= 30));
            const style = getComputedStyle(box);
            console.log(style.color, style.fontSize, style['font-size'], style.getPropertyValue('FONT-SIZE'), style.length, style.item(0));
            try { style.setProperty('color', 'red'); } catch (e) { console.log(e.name); }
            try { style.fontSize = '9px'; } catch (e) { console.log(e.name); }
            const rect = new DOMRect(1, 2, -3, 4);
            console.log(rect.left, rect.right, rect.bottom, JSON.stringify(rect), rect instanceof DOMRectReadOnly);
            const fixed = new DOMRectReadOnly(1, 2, 3, 4);
            fixed.x = 9;
            console.log(fixed.x);
            """);
        var area = new Rect(0, 0, 50, 20);
        Assert.True(realm.Invoke(_host.ObserverCallbacks[0], [new List<ScriptIntersectionEntry> { new(box, 5, null, area, area, true, 1) }]).Succeeded);
        Assert.True(realm.Invoke(_host.ObserverCallbacks[1], [new List<ScriptResizeEntry> { new(box, area, new Size(60, 30), new Size(50, 20), new Size(50, 20)) }]).Succeeded);
        Assert.True(realm.Invoke(_host.ObserverCallbacks[2], [false, 30.0]).Succeeded);
        Assert.Equal(
        [
            "10px 5% 10px 5% 0,0.5", "RangeError", "SyntaxError", "TypeError", "rgb(0, 0, 0) 16px 16px 16px 2 color", "NoModificationAllowedError", "NoModificationAllowedError",
            "-2 1 6 {\"x\":1,\"y\":2,\"width\":-3,\"height\":4,\"top\":2,\"right\":1,\"bottom\":6,\"left\":-2} true", "1",
            "io true true 1 50 null true", "ro 50 60", "idle false true",
        ], _host.Lines);
        Assert.Equal(["intersection 10px,5%,10px,5% 0,0.5", "observe intersection 1 div", "observe resize 2 div BorderBox"], _host.Calls);
    }

    [Fact]
    public void Location_setters_history_traversal_and_the_url_rewrite_rule()
    {
        using var realm = CreateRealm();
        var output = Run(realm, """
            location.pathname = 'x/y';
            location.search = 'a=1';
            location.href = '../up';
            history.go(0);
            history.forward();
            for (const url of ['http://example.test/', 'https://example.test:8443/', 'https://user@example.test/']) {
              try { history.replaceState(null, '', url); } catch (e) { console.log(e.name); }
            }
            history.replaceState(null, '', '?b=2#c');
            const custom = new CustomEvent('c');
            custom.initCustomEvent('d', true, false, 42);
            console.log(custom.type, custom.bubbles, custom.detail);
            """);
        Assert.Equal("SecurityError\nSecurityError\nSecurityError\nd true 42", output);
        Assert.Equal(
        [
            "navigate https://example.test/x/y?q=1#top False", "navigate https://example.test/a/b?a=1#top False",
            "navigate https://example.test/up False", "reload", "traverse 1", "push https://example.test/a/b?b=2#c  True",
        ], _host.Calls);
    }

    [Fact]
    public void Body_handlers_reflect_the_window_and_beforeunload_and_error_handlers_follow_their_rules()
    {
        var (body, _) = BodyWithBox();
        body.SetAttribute("onload", "console.log('body onload', this === window);");
        using var realm = CreateRealm();
        _document.DefaultView!.DispatchEvent(new Event("load"));
        Run(realm, """
            window.onbeforeunload = () => 'leave';
            window.onerror = function (message, filename, lineno, colno, error) {
              console.log('onerror', message, filename, error instanceof Error);
              return true;
            };
            const event = new ErrorEvent('error', { message: 'm', lineno: 3, colno: 4, error: 1 });
            console.log(event.message, event.lineno, event.colno, event.error, event instanceof Event);
            reportError(new Error('reported'));
            """);
        var beforeUnload = new BeforeUnloadEvent("beforeunload") { Cancelable = true };
        _document.DefaultView.DispatchEvent(beforeUnload);
        var thrown = realm.Evaluate(new ScriptSource("throw new TypeError('boom');", "thrower.js"));
        Assert.False(thrown.Succeeded);
        Assert.True(beforeUnload.DefaultPrevented);
        Assert.Equal("leave", beforeUnload.ReturnValue);
        Assert.Equal(
        [
            "body onload true", "m 3 4 1 true", "onerror Uncaught Error: reported test.js true", "onerror Uncaught TypeError: boom thrower.js true",
        ], _host.Lines);
    }

    [Fact]
    public void A_media_query_list_fires_change_when_a_resize_changes_its_outcome()
    {
        using var realm = CreateRealm();
        Run(realm, """
            const list = matchMedia('(min-width: 100px)');
            list.onchange = e => console.log('onchange', e.matches, e.media, e instanceof MediaQueryListEvent);
            list.addListener(e => console.log('listener', list.matches));
            matchMedia('(min-width: 100px)').onchange = () => console.log('unkept list');
            """);
        // A list the page did not keep still fires: the realm holds every list, as Jint does.
        GC.Collect();
        GC.WaitForPendingFinalizers();
        _document.DefaultView!.DispatchEvent(new Event("resize"));
        _host.MatchingMedia.Clear();
        _document.DefaultView.DispatchEvent(new Event("resize"));
        Assert.Equal(["onchange false (min-width: 100px) true", "listener false", "unkept list"], _host.Lines);
    }

    [Fact]
    public void Mutation_observers_stay_notified_after_a_callback_hits_a_limit_and_after_the_host_dropped_the_notify_microtask()
    {
        var (_, box) = BodyWithBox();
        using var realm = CreateRealm(new ScriptLimits { Timeout = TimeSpan.FromMilliseconds(200) });
        RevealBox(box);
        Run(realm, """
            new MutationObserver(() => { for (;;) {} }).observe(box, { attributes: true });
            new MutationObserver(records => console.log('second', records.length)).observe(box, { attributes: true });
            """);
        box.SetAttribute("title", "one");
        _host.RunEventLoop(realm);
        Assert.StartsWith("error: ", _host.Lines[0], StringComparison.Ordinal);
        _host.RunEventLoop(realm);
        Assert.Equal("second 1", _host.Lines[1]);

        // The host drops every queued microtask (as Core after a time limit); the next script queues the notification again.
        box.SetAttribute("title", "two");
        _host.Microtasks.Clear();
        Run(realm, "console.log('next script');");
        _host.RunEventLoop(realm);
        Assert.Equal("next script", _host.Lines[2]);
        Assert.StartsWith("error: ", _host.Lines[3], StringComparison.Ordinal);
        _host.RunEventLoop(realm);
        Assert.Equal(["second 1"], _host.Lines.Skip(4));
    }

    [Fact]
    public void Errors_of_scripts_of_another_origin_are_muted_and_listener_errors_reach_onerror()
    {
        using var realm = CreateRealm();
        Run(realm, """
            window.onerror = (message, filename, lineno, colno, error) => console.log('onerror', message, JSON.stringify(filename), lineno, colno, error);
            addEventListener('ping', () => { throw new RangeError('listener'); });
            dispatchEvent(new Event('ping'));
            """);
        var foreign = realm.Evaluate(new ScriptSource("throw new Error('secret token 1234');", "https://other.test/lib.js"));
        Assert.False(foreign.Succeeded);
        // An error made in eval or Function code of another origin's script is that script's error: muted too (#1497).
        Assert.False(realm.Evaluate(new ScriptSource("eval(\"throw new Error('secret 2')\");", "https://other.test/eval.js")).Succeeded);
        Assert.False(realm.Evaluate(new ScriptSource("new Function(\"throw new Error('secret 3')\")();", "https://other.test/function.js")).Succeeded);
        // So is the error of a function such code made, when a timer calls it: it belongs to the script that made it.
        Assert.True(realm.Evaluate(new ScriptSource("setTimeout(new Function(\"throw new Error('secret 4')\"));", "https://other.test/timer.js")).Succeeded);
        _host.RunEventLoop(realm);
        // An error the engine's own binding scripts make is the page script's that called them, at its call.
        Assert.False(realm.Evaluate(new ScriptSource("\n  new Request('/x', { method: 'GET', body: 'a' });", "page.js")).Succeeded);
        Assert.Equal(
        [
            // Line and column are where the error was made (#1497: the frames of Error.prototype.stack and uncaught errors).
            "onerror Uncaught RangeError: listener \"test.js\" 2 40 RangeError: listener", "Uncaught RangeError: listener",
            "onerror Script error. \"\" 0 0 null",
            "onerror Script error. \"\" 0 0 null",
            "onerror Script error. \"\" 0 0 null",
            "onerror Script error. \"\" 0 0 null",
            // The test host's own report of the timer's result (the console of a browser shows the error, only onerror is muted).
            "error: Error: secret 4",
            "onerror Uncaught TypeError: Failed to construct 'Request': Request with GET/HEAD method cannot have body. \"page.js\" 2 3 "
                + "TypeError: Failed to construct 'Request': Request with GET/HEAD method cannot have body.",
        ], _host.Lines);
    }

    [Fact]
    public void Legacy_key_codes_and_the_popstate_state_follow_jint_and_the_standard()
    {
        using var realm = CreateRealm();
        var output = Run(realm, """
            const codes = ['Enter', ' ', 'ArrowLeft', 'a', 'Process', 'F13'].map(key => {
              const e = new KeyboardEvent('keydown', { key });
              return e.keyCode + '/' + e.which;
            });
            console.log(codes.join(), new KeyboardEvent('keypress', { key: 'a' }).charCode);
            const state = { n: 1 };
            const pop = new PopStateEvent('popstate', { state });
            console.log(pop.state === state, pop.state === pop.state, new PopStateEvent('popstate').state);
            """);
        Assert.Equal("13/13,32/32,37/37,65/65,229/229,0/0 97\ntrue true null", output);
    }
}
