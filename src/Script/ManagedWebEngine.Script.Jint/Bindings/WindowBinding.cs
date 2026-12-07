using System.Globalization;
using Jint;
using Jint.Native;
using Jint.Native.Json;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>
/// The window and layout APIs (#1173): getComputedStyle, the element geometry (getBoundingClientRect, getClientRects,
/// offset*, client*, scroll*, scrollIntoView), the viewport (innerWidth, devicePixelRatio, scrollX, scrollTo, ...),
/// requestAnimationFrame, matchMedia, navigator, location and history. Style and layout come from Core through
/// <see cref="IScriptHost"/>, which lays the dirty part out before it answers. DOMRect, location, history, navigator and
/// MediaQueryList are small JS classes over native functions (<see cref="WindowSource"/>).
/// </summary>
internal sealed partial class DomBindings
{
    private JsValue _rectFactory = JsValue.Undefined;
    private JsValue _rectListFactory = JsValue.Undefined;
    private string? _stateText;
    private JsValue _stateValue = JsValue.Null;

    private void DefineWindow()
    {
        var native = new JsObject(Engine);
        NativeFunction(native, "url", _ => Host.DocumentUrl);
        NativeFunction(native, "resolve", args =>
        {
            var input = TypeConverter.ToString(args[0]);
            return Url.TryParse(input, DocumentUrlParsed(), out var resolved)
                ? resolved!.Href
                : throw DomError("SyntaxError", $"'{input}' is not a valid URL.");
        });
        NativeFunction(native, "parts", args =>
        {
            if (!Url.TryParse(TypeConverter.ToString(args[0]), null, out var url))
            {
                return JsValue.Null;
            }

            var u = url!;
            var host = u.Port is { } port ? $"{u.Host}:{port.ToString(CultureInfo.InvariantCulture)}" : u.Host;
            var origin = u.Scheme is "http" or "https" or "ws" or "wss" or "ftp" ? $"{u.Scheme}://{host}" : "null";
            return new JsArray(Engine, [
                u.Href, u.Scheme + ":", host, u.Host, u.Port?.ToString(CultureInfo.InvariantCulture) ?? string.Empty, u.Path,
                u.Query.Length > 0 ? "?" + u.Query : string.Empty, u.Fragment.Length > 0 ? "#" + u.Fragment : string.Empty, origin,
            ]);
        });
        NativeFunction(native, "navigate", args =>
        {
            Host.Navigate(TypeConverter.ToString(args[0]), TypeConverter.ToBoolean(args[1]));
            return JsValue.Undefined;
        });
        NativeFunction(native, "reload", _ =>
        {
            Host.Reload();
            return JsValue.Undefined;
        });
        NativeFunction(native, "push", args =>
        {
            Host.PushHistory(TypeConverter.ToString(args[0]), args[1].IsNull() ? null : TypeConverter.ToString(args[1]),
                TypeConverter.ToBoolean(args[2]));
            return JsValue.Undefined;
        });
        NativeFunction(native, "go", args =>
        {
            Host.TraverseHistory(TypeConverter.ToInt32(args[0]));
            return JsValue.Undefined;
        });
        NativeFunction(native, "historyLength", _ => Host.HistoryLength);
        NativeFunction(native, "historyState", _ => ParseState(Host.HistoryState));
        NativeFunction(native, "serialize", args => SerializeState(args[0]) is { } text ? text : JsValue.Null);
        NativeFunction(native, "matches", args => Host.MatchMedia(TypeConverter.ToString(args[0])));
        // The document's identity comes from Core (#1274): the User-Agent header of the document's requests and its values.
        NativeFunction(native, "userAgent", _ => Host.Navigator.UserAgent);
        NativeFunction(native, "appVersion", _ => Host.Navigator.AppVersion);
        NativeFunction(native, "oscpu", _ => Host.Navigator.Oscpu is { } oscpu ? oscpu : JsValue.Undefined);
        // The languages come from Core (#1295): navigator.language is the first entry of navigator.languages.
        NativeFunction(native, "language", _ => Host.Navigator.Languages is [var first, ..] ? first : "en-US");
        NativeFunction(native, "languages", _ => new JsArray(Engine, [.. Host.Navigator.Languages.Select(language => (JsValue)language)]));
        NativeFunction(native, "platform", _ => Host.Navigator.Platform);
        NativeFunction(native, "domError", args => DomError(TypeConverter.ToString(args[0]), TypeConverter.ToString(args[1])).Error);

        var factories = (ObjectInstance)Engine.Call(Engine.Evaluate(Engine.PrepareScript(WindowSource, SourceUrl)), JsValue.Undefined,
            [native]);
        _rectFactory = factories.Get("rect");
        _rectListFactory = factories.Get("rectList");

        DefineViewport();
        DefineGeometry();
        DefineComputedStyle();
        DefineObservers();
    }

    /// <summary>
    /// The WorkerNavigator of a worker's global scope (#1295): <c>language</c> and <c>languages</c>, the creator's languages;
    /// the other navigator values stay with the window.
    /// </summary>
    private void DefineWorkerNavigator()
    {
        var native = new JsObject(Engine);
        NativeFunction(native, "language", _ => Host.Navigator.Languages is [var first, ..] ? first : "en-US");
        NativeFunction(native, "languages", _ => new JsArray(Engine, [.. Host.Navigator.Languages.Select(language => (JsValue)language)]));
        Engine.Call(Engine.Evaluate(Engine.PrepareScript(WorkerNavigatorSource, SourceUrl)), JsValue.Undefined, [native]);
    }

    private const string WorkerNavigatorSource = """
        (function (native) {
          let languages;
          class WorkerNavigator {
            get language() { return native.language(); }
            get languages() { return languages ??= Object.freeze(native.languages()); }
          }
          Object.defineProperty(globalThis, 'WorkerNavigator', { value: WorkerNavigator, writable: true, configurable: true, enumerable: false });
          const navigator = new WorkerNavigator();
          Object.defineProperty(globalThis, 'navigator', { get() { return navigator; }, configurable: true, enumerable: true });
        })
        """;

    private void NativeFunction(ObjectInstance target, string name, Func<JsValue[], JsValue> body) =>
        target.FastSetProperty(name, new PropertyDescriptor(
            new ClrFunction(Engine, name, (_, args) => Guard(() => body(Pad(args, 3)))), true, false, true));

    private static JsValue[] Pad(JsValue[] args, int count)
    {
        if (args.Length >= count)
        {
            return args;
        }

        var padded = new JsValue[count];
        for (var i = 0; i < count; i++)
        {
            padded[i] = i < args.Length ? args[i] : JsValue.Undefined;
        }

        return padded;
    }

    private Url? DocumentUrlParsed() => Url.TryParse(Host.DocumentUrl, null, out var url) ? url : null;

    /// <summary>A history state as JSON (the structured clone of HTML approximated by JSON); null for undefined and null.</summary>
    public string? SerializeState(JsValue state)
    {
        if (state.IsUndefined() || state.IsNull())
        {
            return null;
        }

        var json = new JsonSerializer(Engine).Serialize(state);
        return json.IsUndefined()
            ? throw DomError("DataCloneError", "The state could not be cloned.")
            : json.ToString();
    }

    /// <summary>A serialized history state as a script value; the same object while the text stays the same (history.state).</summary>
    public JsValue ParseState(string? text)
    {
        if (text is null)
        {
            return JsValue.Null;
        }

        if (!string.Equals(text, _stateText, StringComparison.Ordinal))
        {
            _stateValue = new JsonParser(Engine).Parse(text);
            _stateText = text;
        }

        return _stateValue;
    }

    private void DefineViewport()
    {
        // Own properties of the global object: Jint's global scope does not look through its prototype chain for bare names.
        var window = Engine.Global;
        // The frame tree (#1287): the number of iframes (replaceable, as in browsers) and the embedding iframe element.
        Accessor(window, "length", _ => Host.FrameCount, (_, value) =>
            window.DefineOwnProperty("length", new PropertyDescriptor(value, writable: true, enumerable: true, configurable: true)));
        Accessor(window, "frameElement", _ => Wrap(Host.FrameElement));
        // window[i] and frames[i] (#1324): the frames' windows, from an object below Window.prototype.
        var windowPrototype = window.Prototype!;
        windowPrototype.Prototype = new WindowFramesWrapper(this, windowPrototype.Prototype);
        Accessor(window, "innerWidth", _ => Host.GetViewport().InnerWidth);
        Accessor(window, "innerHeight", _ => Host.GetViewport().InnerHeight);
        Accessor(window, "outerWidth", _ => Host.GetViewport().InnerWidth);
        Accessor(window, "outerHeight", _ => Host.GetViewport().InnerHeight);
        Accessor(window, "devicePixelRatio", _ => Host.GetViewport().DevicePixelRatio);
        Accessor(window, "scrollX", _ => Host.GetViewport().ScrollX);
        Accessor(window, "scrollY", _ => Host.GetViewport().ScrollY);
        Accessor(window, "pageXOffset", _ => Host.GetViewport().ScrollX);
        Accessor(window, "pageYOffset", _ => Host.GetViewport().ScrollY);
        Method(window, "scrollTo", 2, (_, args) => ScrollViewport(args, relative: false));
        Method(window, "scroll", 2, (_, args) => ScrollViewport(args, relative: false));
        Method(window, "scrollBy", 2, (_, args) => ScrollViewport(args, relative: true));
        Method(window, "requestAnimationFrame", 1, (_, args) =>
        {
            if (args.Length == 0 || args[0] is not global::Jint.Native.Function.Function)
            {
                throw TypeError("Failed to execute 'requestAnimationFrame': parameter 1 is not of type 'Function'.");
            }

            return Host.RequestAnimationFrame(new JintRealm.JintCallback(args[0], [], null));
        });
        Method(window, "cancelAnimationFrame", 1, (_, args) =>
        {
            if (args.Length > 0 && TypeConverter.ToNumber(args[0]) is var id and > 0 and <= int.MaxValue)
            {
                Host.CancelAnimationFrame((int)id);
            }

            return JsValue.Undefined;
        });
    }

    /// <summary>scrollTo(x, y), scrollTo({ left, top }) and the same for scrollBy (added to the current position).</summary>
    private JsValue ScrollViewport(JsValue[] args, bool relative)
    {
        var viewport = Host.GetViewport();
        var (x, y) = ScrollArguments(args, relative ? 0 : viewport.ScrollX, relative ? 0 : viewport.ScrollY);
        Host.ScrollViewport(relative ? viewport.ScrollX + x : x, relative ? viewport.ScrollY + y : y, BehaviorOf(args), relative);
        return JsValue.Undefined;
    }

    /// <summary>The behavior member of a scroll call's options object (#1292): auto when there is none, or an unknown value.</summary>
    private static ScriptScrollBehavior BehaviorOf(JsValue[] args) =>
        args.Length > 0 && args[0] is ObjectInstance options
            ? options.Get("behavior").ToString() switch
            {
                "smooth" => ScriptScrollBehavior.Smooth,
                "instant" => ScriptScrollBehavior.Instant,
                _ => ScriptScrollBehavior.Auto,
            }
            : ScriptScrollBehavior.Auto;

    /// <summary>The x and y of scroll arguments: two numbers, or an options object whose missing left or top keep the given values.</summary>
    private static (double X, double Y) ScrollArguments(JsValue[] args, double currentX, double currentY)
    {
        if (args.Length > 0 && args[0] is ObjectInstance options)
        {
            var left = options.Get("left");
            var top = options.Get("top");
            return (left.IsUndefined() ? currentX : Finite(TypeConverter.ToNumber(left)),
                top.IsUndefined() ? currentY : Finite(TypeConverter.ToNumber(top)));
        }

        return (args.Length > 0 ? Finite(TypeConverter.ToNumber(args[0])) : currentX,
            args.Length > 1 ? Finite(TypeConverter.ToNumber(args[1])) : currentY);
    }

    private static double Finite(double value) => double.IsFinite(value) ? value : 0;

    private JsValue Rect(Rect rect) => Engine.Call(_rectFactory, JsValue.Undefined, [rect.X, rect.Y, rect.Width, rect.Height]);

    private void DefineGeometry()
    {
        var element = _prototypes["Element"];
        Method(element, "getBoundingClientRect", 0, (t, _) =>
        {
            var rects = LayoutOf(This<Element>(t))?.ClientRects ?? [];
            if (rects.Length == 0)
            {
                return Rect(default);
            }

            float left = float.MaxValue, top = float.MaxValue, right = float.MinValue, bottom = float.MinValue;
            foreach (var rect in rects)
            {
                left = Math.Min(left, rect.X);
                top = Math.Min(top, rect.Y);
                right = Math.Max(right, rect.X + rect.Width);
                bottom = Math.Max(bottom, rect.Y + rect.Height);
            }

            return Rect(new Rect(left, top, right - left, bottom - top));
        });
        Method(element, "getClientRects", 0, (t, _) =>
        {
            var rects = LayoutOf(This<Element>(t))?.ClientRects ?? [];
            return Engine.Call(_rectListFactory, JsValue.Undefined, [new JsArray(Engine, rects.Select(Rect).ToArray())]);
        });
        // checkVisibility (CSSOM View): false without a box (display: none on it or an ancestor), and with the
        // checkVisibilityCSS or visibilityProperty option also for visibility other than visible.
        Method(element, "checkVisibility", 0, (t, args) =>
        {
            var target = This<Element>(t);
            if (LayoutOf(target) is not { ClientRects.Length: > 0 })
            {
                return false;
            }

            var options = args.Length > 0 ? args[0] as ObjectInstance : null;
            var checkCss = options is not null
                && (TypeConverter.ToBoolean(options.Get("checkVisibilityCSS")) || TypeConverter.ToBoolean(options.Get("visibilityProperty")));
            return !checkCss || HostOf(target).GetComputedStyle(target, null).GetValueOrDefault("visibility", "visible") == "visible";
        });
        Method(element, "scrollIntoView", 0, (t, args) =>
        {
            var alignToTop = args.Length == 0 || args[0].IsUndefined()
                || (args[0] is ObjectInstance options ? options.Get("block").ToString() != "end" : TypeConverter.ToBoolean(args[0]));
            var element = This<Element>(t);
            HostOf(element).ScrollIntoView(element, alignToTop, BehaviorOf(args));
            return JsValue.Undefined;
        });
        Accessor(element, "clientTop", t => LayoutOf(This<Element>(t))?.Client.Y ?? 0);
        Accessor(element, "clientLeft", t => LayoutOf(This<Element>(t))?.Client.X ?? 0);
        Accessor(element, "clientWidth", t => ClientSize(This<Element>(t), width: true));
        Accessor(element, "clientHeight", t => ClientSize(This<Element>(t), width: false));
        Accessor(element, "scrollWidth", t => LayoutOf(This<Element>(t))?.ScrollWidth ?? 0);
        Accessor(element, "scrollHeight", t => LayoutOf(This<Element>(t))?.ScrollHeight ?? 0);
        Accessor(element, "scrollTop", t => LayoutOf(This<Element>(t))?.ScrollTop ?? 0, (t, value) =>
        {
            var target = This<Element>(t);
            HostOf(target).ScrollElement(target, LayoutOf(target)?.ScrollLeft ?? 0, Finite(TypeConverter.ToNumber(value)));
        });
        Accessor(element, "scrollLeft", t => LayoutOf(This<Element>(t))?.ScrollLeft ?? 0, (t, value) =>
        {
            var target = This<Element>(t);
            HostOf(target).ScrollElement(target, Finite(TypeConverter.ToNumber(value)), LayoutOf(target)?.ScrollTop ?? 0);
        });
        Method(element, "scrollTo", 2, (t, args) => ScrollElement(This<Element>(t), args, relative: false));
        Method(element, "scroll", 2, (t, args) => ScrollElement(This<Element>(t), args, relative: false));
        Method(element, "scrollBy", 2, (t, args) => ScrollElement(This<Element>(t), args, relative: true));

        var html = _prototypes["HTMLElement"];
        Accessor(html, "offsetParent", t => Wrap(LayoutOf(This<Element>(t))?.OffsetParent));
        Accessor(html, "offsetLeft", t => LayoutOf(This<Element>(t))?.Offset.X ?? 0);
        Accessor(html, "offsetTop", t => LayoutOf(This<Element>(t))?.Offset.Y ?? 0);
        Accessor(html, "offsetWidth", t => LayoutOf(This<Element>(t))?.Offset.Width ?? 0);
        Accessor(html, "offsetHeight", t => LayoutOf(This<Element>(t))?.Offset.Height ?? 0);
    }

    /// <summary>clientWidth and clientHeight; for the root element (and the body in quirks mode) the viewport's size.</summary>
    private JsValue ClientSize(Element element, bool width)
    {
        // A frame's root element (#1325) answers with the frame's own viewport.
        var document = element.OwnerDocument ?? Document;
        if (element == document.DocumentElement || (element.LocalName == "body" && document.Mode == DocumentMode.Quirks && element == document.Body))
        {
            var viewport = HostOf(element).GetViewport();
            return width ? viewport.InnerWidth : viewport.InnerHeight;
        }

        var client = LayoutOf(element)?.Client ?? default;
        return width ? client.Width : client.Height;
    }

    private JsValue ScrollElement(Element element, JsValue[] args, bool relative)
    {
        var layout = LayoutOf(element);
        var left = layout?.ScrollLeft ?? 0;
        var top = layout?.ScrollTop ?? 0;
        var (x, y) = ScrollArguments(args, relative ? 0 : left, relative ? 0 : top);
        HostOf(element).ScrollElement(element, relative ? left + x : x, relative ? top + y : y, BehaviorOf(args), relative);
        return JsValue.Undefined;
    }

    private void DefineComputedStyle()
    {
        // The computed style object: read-only, live (every read asks the host), an instance of CSSStyleDeclaration.
        var prototype = new JsObject(Engine) { Prototype = _prototypes["CSSStyleDeclaration"] };
        _prototypes["ComputedStyle"] = prototype;
        Accessor(prototype, "length", t => This<ComputedStyleWrapper>(t, "CSSStyleDeclaration").Length);
        Accessor(prototype, "cssText", _ => string.Empty, (_, _) => throw ReadOnlyStyle());
        Method(prototype, "item", 1, (t, args) =>
            This<ComputedStyleWrapper>(t, "CSSStyleDeclaration").Item(Index(args)) ?? new JsString(string.Empty));
        Method(prototype, "getPropertyValue", 1, (t, args) =>
            This<ComputedStyleWrapper>(t, "CSSStyleDeclaration").Value(Text(args, 0, "getPropertyValue")) ?? string.Empty);
        Method(prototype, "getPropertyPriority", 1, (_, _) => string.Empty);
        Method(prototype, "setProperty", 2, (_, _) => throw ReadOnlyStyle());
        Method(prototype, "removeProperty", 1, (_, _) => throw ReadOnlyStyle());

        Engine.Global.FastSetProperty("getComputedStyle", new PropertyDescriptor(
            new ClrFunction(Engine, "getComputedStyle", (_, args) => Guard(() =>
            {
                if (args.Length == 0 || args[0] is not NodeWrapper { Node: Element element } wrapper || wrapper.Bindings != this)
                {
                    throw TypeError("Failed to execute 'getComputedStyle' on 'Window': parameter 1 is not of type 'Element'.");
                }

                var pseudo = args.Length > 1 && !args[1].IsNull() && !args[1].IsUndefined() ? TypeConverter.ToString(args[1]) : null;
                pseudo = pseudo switch
                {
                    "::before" or ":before" => "::before",
                    "::after" or ":after" => "::after",
                    _ => null,
                };
                return new ComputedStyleWrapper(this, prototype, element, pseudo);
            }), 1), true, false, true));
    }

    private JavaScriptException ReadOnlyStyle() =>
        DomError("NoModificationAllowedError", "Failed to execute on 'CSSStyleDeclaration': the computed style is read-only.");

    // DOMRect and DOMRectList, location, history, navigator and matchMedia over the native functions. Runs once per realm
    // before any page script; returns the factories the native side needs.
    private const string WindowSource = """
        (function (native) {
          const define = (name, value) =>
            Object.defineProperty(globalThis, name, { value, writable: true, configurable: true, enumerable: false });

          class DOMRectReadOnly {
            #x; #y; #width; #height;
            constructor(x = 0, y = 0, width = 0, height = 0) {
              this.#x = Number(x); this.#y = Number(y); this.#width = Number(width); this.#height = Number(height);
            }
            get x() { return this.#x; } get y() { return this.#y; }
            get width() { return this.#width; } get height() { return this.#height; }
            get left() { return Math.min(this.#x, this.#x + this.#width); }
            get right() { return Math.max(this.#x, this.#x + this.#width); }
            get top() { return Math.min(this.#y, this.#y + this.#height); }
            get bottom() { return Math.max(this.#y, this.#y + this.#height); }
            toJSON() {
              return { x: this.x, y: this.y, width: this.width, height: this.height,
                       top: this.top, right: this.right, bottom: this.bottom, left: this.left };
            }
          }
          class DOMRect extends DOMRectReadOnly {}
          class DOMRectList {
            #rects;
            constructor(rects) { this.#rects = rects; rects.forEach((rect, i) => Object.defineProperty(this, i, { value: rect, enumerable: true })); }
            get length() { return this.#rects.length; }
            item(index) { return this.#rects[index] ?? null; }
            [Symbol.iterator]() { return this.#rects[Symbol.iterator](); }
          }
          define('DOMRectReadOnly', DOMRectReadOnly);
          define('DOMRect', DOMRect);
          define('DOMRectList', DOMRectList);

          const parts = () => native.parts(native.url());
          const withPart = (index, value) => {
            const p = parts();
            const host = index === 2 ? value : index === 3 ? value + (p[4] ? ':' + p[4] : '') : index === 4 ? p[3] + (value ? ':' + value : '') : p[2];
            const protocol = index === 1 ? (value.endsWith(':') ? value : value + ':') : p[1];
            const path = index === 5 ? (value.startsWith('/') ? value : '/' + value) : p[5];
            const search = index === 6 ? (value === '' || value === '?' ? '' : (value.startsWith('?') ? value : '?' + value)) : p[6];
            const hash = index === 7 ? (value === '' || value === '#' ? '' : (value.startsWith('#') ? value : '#' + value)) : p[7];
            return protocol + (host || protocol === 'file:' ? '//' + host : '') + path + search + hash;
          };
          class Location {
            get href() { return native.url(); }
            set href(value) { native.navigate(native.resolve(String(value)), false); }
            get protocol() { return parts()[1]; } set protocol(v) { native.navigate(withPart(1, String(v)), false); }
            get host() { return parts()[2]; } set host(v) { native.navigate(withPart(2, String(v)), false); }
            get hostname() { return parts()[3]; } set hostname(v) { native.navigate(withPart(3, String(v)), false); }
            get port() { return parts()[4]; } set port(v) { native.navigate(withPart(4, String(v)), false); }
            get pathname() { return parts()[5]; } set pathname(v) { native.navigate(withPart(5, String(v)), false); }
            get search() { return parts()[6]; } set search(v) { native.navigate(withPart(6, String(v)), false); }
            get hash() { return parts()[7]; } set hash(v) { native.navigate(withPart(7, String(v)), false); }
            get origin() { return parts()[8]; }
            get ancestorOrigins() { return []; }
            assign(url) { native.navigate(native.resolve(String(url)), false); }
            replace(url) { native.navigate(native.resolve(String(url)), true); }
            reload() { native.reload(); }
            toString() { return native.url(); }
            valueOf() { return this; }
          }
          const location = new Location();
          define('Location', Location);
          Object.defineProperty(globalThis, 'location', {
            get() { return location; },
            set(value) { location.href = value; },
            configurable: true, enumerable: true
          });

          const sameOrigin = (url) => {
            const a = native.parts(url), b = parts();
            return a !== null && a[8] === b[8] && (a[8] !== 'null' || a[1] === b[1]);
          };
          const change = (state, url, replace, method) => {
            const serialized = native.serialize(state);
            let target = native.url();
            if (url !== undefined && url !== null) {
              target = native.resolve(String(url));
              if (!sameOrigin(target)) {
                throw native.domError('SecurityError',
                  `Failed to execute '${method}' on 'History': A history state object with URL '${target}' cannot be created in a document with origin '${parts()[8]}'.`);
              }
            }
            native.push(target, serialized, replace);
          };
          class History {
            get length() { return native.historyLength(); }
            get state() { return native.historyState(); }
            get scrollRestoration() { return 'auto'; }
            set scrollRestoration(value) { }
            pushState(state, unused, url) { change(state, url, false, 'pushState'); }
            replaceState(state, unused, url) { change(state, url, true, 'replaceState'); }
            back() { native.go(-1); }
            forward() { native.go(1); }
            go(delta = 0) { native.go(Math.trunc(Number(delta)) || 0); }
          }
          define('History', History);
          const history = new History();
          Object.defineProperty(globalThis, 'history', { get() { return history; }, configurable: true, enumerable: true });

          let languages;
          class Navigator {
            get userAgent() { return native.userAgent(); }
            get appName() { return 'Netscape'; }
            get appCodeName() { return 'Mozilla'; }
            get appVersion() { return native.appVersion(); }
            get product() { return 'Gecko'; }
            get productSub() { return '20100101'; }
            get vendor() { return ''; }
            get language() { return native.language(); }
            get languages() { return languages ??= Object.freeze(native.languages()); }
            get platform() { return native.platform(); }
            get onLine() { return true; }
            get cookieEnabled() { return true; }
            get hardwareConcurrency() { return 1; }
            get maxTouchPoints() { return 0; }
            get webdriver() { return false; }
          }
          // navigator.oscpu exists only in the masked (Firefox) identity; navigator.userAgentData never (#1274).
          if (native.oscpu() !== undefined) {
            Object.defineProperty(Navigator.prototype, 'oscpu', { get() { return native.oscpu(); }, configurable: true, enumerable: true });
          }
          define('Navigator', Navigator);
          const navigator = new Navigator();
          Object.defineProperty(globalThis, 'navigator', { get() { return navigator; }, configurable: true, enumerable: true });

          // MediaQueryList: evaluated on every read of matches; change fires when a resize changed the outcome.
          const lists = [];
          class MediaQueryList extends EventTarget {
            #media; #matches; #onchange = null;
            constructor(media) { super(); this.#media = media; this.#matches = native.matches(media); }
            get media() { return this.#media; }
            get matches() { return native.matches(this.#media); }
            get onchange() { return this.#onchange; }
            set onchange(value) {
              if (this.#onchange) this.removeEventListener('change', this.#onchange);
              this.#onchange = typeof value === 'function' ? value : null;
              if (this.#onchange) this.addEventListener('change', this.#onchange);
            }
            addListener(listener) { this.addEventListener('change', listener); }
            removeListener(listener) { this.removeEventListener('change', listener); }
            _update() {
              const now = native.matches(this.#media);
              if (now !== this.#matches) {
                this.#matches = now;
                const event = new Event('change');
                Object.defineProperty(event, 'matches', { value: now });
                Object.defineProperty(event, 'media', { value: this.#media });
                this.dispatchEvent(event);
              }
            }
          }
          const update = MediaQueryList.prototype._update;
          delete MediaQueryList.prototype._update;
          define('MediaQueryList', MediaQueryList);
          define('matchMedia', function matchMedia(query) {
            if (arguments.length === 0) throw new TypeError("Failed to execute 'matchMedia' on 'Window': 1 argument required, but only 0 present.");
            const list = new MediaQueryList(String(query));
            lists.push(list);
            return list;
          });
          addEventListener('resize', () => { for (const list of lists) update.call(list); });

          return {
            rect: (x, y, width, height) => new DOMRect(x, y, width, height),
            rectList: (rects) => new DOMRectList(rects)
          };
        })
        """;
}

/// <summary>
/// The object of <c>getComputedStyle</c>: read-only and live, every read asks the host for the element's computed style
/// now. Properties by dashed and camelCase name, the property names by index.
/// </summary>
internal sealed class ComputedStyleWrapper(DomBindings bindings, ObjectInstance prototype, Element element, string? pseudo)
    : ListWrapper(bindings, prototype)
{
    private IReadOnlyDictionary<string, string> Values() => Bindings.HostOf(element).GetComputedStyle(element, pseudo);

    public override int Length => Values().Count(pair => !pair.Key.StartsWith("--", StringComparison.Ordinal));

    public override JsValue? Item(int index)
    {
        var names = Values().Keys.Where(key => !key.StartsWith("--", StringComparison.Ordinal)).OrderBy(key => key, StringComparer.Ordinal)
            .ToList();
        return index >= 0 && index < names.Count ? new JsString(names[index]) : null;
    }

    /// <summary>The value of a property by dashed name (a custom property as declared); null if the element has none.</summary>
    public string? Value(string name)
    {
        var values = Values();
        return values.TryGetValue(name.StartsWith("--", StringComparison.Ordinal) ? name : name.ToLowerInvariant(), out var value)
            ? value
            : null;
    }

    public override JsValue Get(JsValue property, JsValue receiver)
    {
        if (property.IsString() && !base.HasProperty(property))
        {
            var key = property.AsString();
            var values = Values();
            if (values.TryGetValue(key, out var value) || values.TryGetValue(Dashed(key), out value))
            {
                return value;
            }
        }

        return base.Get(property, receiver);
    }

    public override bool Set(JsValue property, JsValue value, JsValue receiver) =>
        property.IsString() && Values().ContainsKey(Dashed(property.AsString()))
            ? throw Bindings.DomError("NoModificationAllowedError", "The computed style is read-only.")
            : base.Set(property, value, receiver);

    private static string Dashed(string key)
    {
        if (!key.Any(char.IsAsciiLetterUpper))
        {
            return key;
        }

        var builder = new System.Text.StringBuilder(key.Length + 4);
        if (key.StartsWith("webkit", StringComparison.Ordinal))
        {
            builder.Append('-');
        }

        foreach (var c in key)
        {
            if (char.IsAsciiLetterUpper(c))
            {
                builder.Append('-').Append(char.ToLowerInvariant(c));
            }
            else
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }
}
