using System.Diagnostics;
using System.Globalization;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Script.Bindings;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>The host object of the window's location (HTML 7.2.4); its values come from the host's document URL.</summary>
internal sealed class LocationData
{
}

/// <summary>The host object of the window's history (HTML 7.2.3), with its scroll restoration mode.</summary>
internal sealed class HistoryData
{
    public string ScrollRestoration { get; set; } = "auto";
}

/// <summary>The host object of the window's navigator (HTML 8.9.1), with its languages array once read.</summary>
internal sealed class NavigatorData
{
    public JsArray? Languages { get; set; }
}

/// <summary>The host object of the window's screen (CSSOM View 4.3).</summary>
internal sealed class ScreenData
{
}

/// <summary>A MediaQueryList (CSSOM View 4.2): an event target over its query; matches asks the host each time.</summary>
internal sealed class MediaQueryListData(string media, bool matches) : EventTarget
{
    public string Media { get; } = media;

    /// <summary>The outcome at the last evaluation, so a resize that changes it fires change.</summary>
    public bool Matches { get; set; } = matches;
}

/// <summary>A MediaQueryListEvent (CSSOM View 4.2): the change event of a MediaQueryList.</summary>
internal sealed class MediaQueryListEventData(string type) : Event(type)
{
    public string Media { get; init; } = string.Empty;

    public bool Matches { get; init; }
}

/// <summary>A DOMRect or DOMRectReadOnly (Geometry 1, 4).</summary>
internal sealed class RectData(double x, double y, double width, double height, bool readOnly)
{
    public double X { get; set; } = x;

    public double Y { get; set; } = y;

    public double Width { get; set; } = width;

    public double Height { get; set; } = height;

    public bool ReadOnly { get; } = readOnly;
}

/// <summary>A DOMRectList (Geometry 1, 6): the rectangles of getClientRects.</summary>
internal sealed class RectListData(IReadOnlyList<RectData> rects)
{
    public IReadOnlyList<RectData> Rects { get; } = rects;
}

/// <summary>The computed style of an element (CSSOM 6.7): a read-only CSSStyleDeclaration whose values the host computes.</summary>
internal sealed class ComputedStyleData(Element element, string? pseudoElement)
{
    public Element Element { get; } = element;

    public string? PseudoElement { get; } = pseudoElement;
}

/// <summary>
/// The window's named properties object (HTML 7.2.2.3, WebIDL 3.7.4): its own properties are the elements of the
/// document by their id, looked up on every access (the document's id map), writable and configurable, as Chrome has them,
/// unless the prototype chain above has the name. Only ids: the names of embed, form, img and object elements are not looked up.
/// </summary>
internal sealed class WindowProperties : JsObject
{
    private readonly Func<string, object?> _named;

    public WindowProperties(JsObject? prototype, Func<string, object?> named) : base(prototype)
    {
        _named = named;
        // Every access goes through the overridden internal methods, as for a proxy.
        IsProxy = true;
    }

    protected override bool IsExoticStorage => true;

    // A name the prototype chain above has (addEventListener, toString) is not a named property (WebIDL 3.7.4.1).
    public override PropertySlot? GetOwn(string key) =>
        base.GetOwn(key) ?? (key.Length > 0 && !(Prototype is { } parent && Operations.HasProperty(parent, key)) && _named(key) is { } value
            ? new PropertySlot(value, PropertyFlags.Writable | PropertyFlags.Configurable)
            : null);

    public override PropertySlot? GetOwnKey(object key) => key is string name ? GetOwn(name) : base.GetOwnKey(key);

    public override bool HasProperty(object key) => GetOwnKey(key) is not null || (Prototype is { } parent && Operations.HasProperty(parent, key));

    public override object Get(object key, object receiver)
    {
        if (GetOwnKey(key) is { } slot)
        {
            return slot.IsAccessor ? slot.Getter is JsFunction getter ? getter.CallGetter(receiver) : Undefined.Value : slot.Value;
        }

        return Prototype is { } parent ? Operations.GetFrom(parent, key, receiver) : Undefined.Value;
    }
}

/// <summary>
/// The window (HTML 7.2, #1475): the global object is the wrapper of <see cref="Window"/>, its prototype Window.prototype
/// below EventTarget.prototype, and the window's members are its own properties (WebIDL [Global]): window, self, the frame
/// links, location, history, navigator, screen, the viewport, the timers, requestAnimationFrame, requestIdleCallback, the
/// dialogs, matchMedia, getComputedStyle and the geometry interfaces. Everything comes from the host (<see cref="IScriptHost"/>),
/// as for Jint.
/// </summary>
internal sealed partial class DomBindings
{
    // Every MediaQueryList the page made, held as Jint does: one with change listeners must stay alive (matchMedia(q).onchange = f).
    private readonly List<MediaQueryListData> _mediaQueryLists = [];
    private string _windowName = string.Empty;
    private object _opener = null!;
    private string? _stateText;
    private object _stateValue = null!;

    private IScriptHost Host => Realm.Host;

    private InterfaceDefinition WindowInterface() => new("Window", "EventTarget", 0, null, []);

    /// <summary>Makes the global object the window: its prototype and its own members.</summary>
    private void SetUpWindow()
    {
        var global = Realm.GlobalObject;
        global.Prototype = _prototypes["Window"];
        // Named access on the window (HTML 7.2.2.3, #1606): the named properties object between Window.prototype and
        // EventTarget.prototype, so an element's id resolves as a global name after the window's own members.
        _prototypes["Window"].Prototype = new WindowProperties(_prototypes["Window"].Prototype,
            name => Document.GetElementById(name) is { } element ? Wrap(element) : null);
        Window.AddEventListener("resize", new MediaQueryUpdate(this));
        var location = Wrap(new LocationData());
        var history = Wrap(new HistoryData());
        var navigator = Wrap(new NavigatorData());
        var screen = Wrap(new ScreenData());
        var performance = Wrap(_performance);
        DefineMembers(global,
        [
            new AttributeMember("window", _ => global),
            new AttributeMember("self", _ => global, (_, value) => Replace("self", value)),
            new AttributeMember("frames", _ => global, (_, value) => Replace("frames", value)),
            new AttributeMember("parent", _ => global, (_, value) => Replace("parent", value)),
            new AttributeMember("top", _ => global),
            new AttributeMember("opener", _ => _opener, (_, value) => _opener = value),
            new AttributeMember("closed", _ => false),
            new AttributeMember("length", _ => (double)Host.FrameCount, (_, value) => Replace("length", value)),
            new AttributeMember("name", _ => _windowName, (_, value) => _windowName = WebIdl.DomString(value)),
            new AttributeMember("location", _ => location, (_, value) => Navigate(WebIdl.DomString(value), replace: false)),
            new AttributeMember("history", _ => history),
            new AttributeMember("navigator", _ => navigator),
            new AttributeMember("clientInformation", _ => navigator),
            new AttributeMember("screen", _ => screen),
            new AttributeMember("performance", _ => performance),
            new AttributeMember("innerWidth", _ => Host.GetViewport().InnerWidth),
            new AttributeMember("innerHeight", _ => Host.GetViewport().InnerHeight),
            new AttributeMember("outerWidth", _ => Host.GetViewport().InnerWidth),
            new AttributeMember("outerHeight", _ => Host.GetViewport().InnerHeight),
            new AttributeMember("devicePixelRatio", _ => Host.GetViewport().DevicePixelRatio),
            new AttributeMember("scrollX", _ => Host.GetViewport().ScrollX),
            new AttributeMember("scrollY", _ => Host.GetViewport().ScrollY),
            new AttributeMember("pageXOffset", _ => Host.GetViewport().ScrollX),
            new AttributeMember("pageYOffset", _ => Host.GetViewport().ScrollY),
            new OperationMember("scrollTo", 2, (_, args) => ScrollViewport(args, relative: false)),
            new OperationMember("scroll", 2, (_, args) => ScrollViewport(args, relative: false)),
            new OperationMember("scrollBy", 2, (_, args) => ScrollViewport(args, relative: true)),
            new OperationMember("setTimeout", 1, (_, args) => SetTimer(args, repeat: false)),
            new OperationMember("setInterval", 1, (_, args) => SetTimer(args, repeat: true)),
            new OperationMember("clearTimeout", 0, (_, args) => ClearTimer(args)),
            new OperationMember("clearInterval", 0, (_, args) => ClearTimer(args)),
            new OperationMember("requestAnimationFrame", 1, (_, args) =>
            {
                WebIdl.Require(args, 1, "Window", "requestAnimationFrame");
                var callback = args[0] as JsFunction ?? throw Operations.TypeError(
                    "Failed to execute 'requestAnimationFrame' on 'Window': The callback provided as parameter 1 is not a function.");
                return (double)Host.RequestAnimationFrame(Realm.CallbackOf(callback));
            }),
            new OperationMember("cancelAnimationFrame", 1, (_, args) =>
            {
                WebIdl.Require(args, 1, "Window", "cancelAnimationFrame");
                Host.CancelAnimationFrame(Operations.ToInt32(args[0]));
                return Undefined.Value;
            }),
            new OperationMember("requestIdleCallback", 1, (_, args) => RequestIdleCallback(args)),
            new OperationMember("cancelIdleCallback", 1, (_, args) =>
            {
                WebIdl.Require(args, 1, "Window", "cancelIdleCallback");
                Host.CancelIdleCallback(Operations.ToInt32(args[0]));
                return Undefined.Value;
            }),
            new OperationMember("alert", 0, (_, args) =>
            {
                Host.ShowDialog(ScriptDialogKind.Alert, args.Length > 0 ? WebIdl.DomString(args[0]) : string.Empty, null);
                return Undefined.Value;
            }),
            new OperationMember("confirm", 0, (_, args) =>
                Host.ShowDialog(ScriptDialogKind.Confirm, args.Length > 0 ? WebIdl.DomString(args[0]) : string.Empty, null).Accepted),
            new OperationMember("prompt", 0, (_, args) =>
            {
                var answer = Host.ShowDialog(ScriptDialogKind.Prompt, args.Length > 0 ? WebIdl.DomString(args[0]) : string.Empty,
                    args.Length > 1 ? WebIdl.DomString(args[1]) : string.Empty);
                return answer.Accepted ? answer.Text ?? string.Empty : null!;
            }),
            new OperationMember("print", 0, (_, _) =>
            {
                Host.Print();
                return Undefined.Value;
            }),
            new OperationMember("reportError", 1, (_, args) => ReportError(args)),
            new OperationMember("focus", 0, (_, _) => Undefined.Value),
            new OperationMember("blur", 0, (_, _) => Undefined.Value),
            new OperationMember("matchMedia", 1, (_, args) =>
            {
                WebIdl.Require(args, 1, "Window", "matchMedia");
                var media = WebIdl.DomString(args[0]);
                var list = new MediaQueryListData(media, Host.MatchMedia(media));
                _mediaQueryLists.Add(list);
                return Wrap(list);
            }),
            new OperationMember("getComputedStyle", 1, (_, args) =>
            {
                WebIdl.Require(args, 1, "Window", "getComputedStyle");
                if (args[0] is not HostObject { Target: Element element } wrapper || wrapper.Bindings != this)
                {
                    throw Operations.TypeError("Failed to execute 'getComputedStyle' on 'Window': parameter 1 is not of type 'Element'.");
                }

                var pseudo = args.Length > 1 && args[1] is not (Undefined or null) ? WebIdl.DomString(args[1]) : null;
                return Wrap(new ComputedStyleData(element, string.IsNullOrEmpty(pseudo) ? null : pseudo));
            }),
        ], null);
    }

    /// <summary>A [Replaceable] attribute's setter: the value becomes an own data property of the global object.</summary>
    private void Replace(string name, object value) =>
        Realm.GlobalObject.DefineOwn(name, new PropertySlot(value, PropertyFlags.Writable | PropertyFlags.Enumerable | PropertyFlags.Configurable));

    // ----- Timers -----

    /// <summary>
    /// setTimeout and setInterval (HTML 8.6): a function is called with the window as this and the extra arguments; any other
    /// handler is source text, compiled when the timer fires as global code under the host's string compilation check (CSP).
    /// </summary>
    private object SetTimer(object[] args, bool repeat)
    {
        var handler = WebIdl.Arg(args, 0);
        var delay = args.Length > 1 ? Operations.ToNumber(args[1]) : 0;
        if (double.IsNaN(delay) || delay < 0)
        {
            delay = 0;
        }

        JsFunction run;
        if (handler is JsFunction function)
        {
            var extra = args.Length > 2 ? args[2..] : [];
            run = new NativeFunction(Realm, string.Empty, 0, (_, _) => function.Call(Realm.GlobalObject, extra));
        }
        else
        {
            var source = WebIdl.DomString(handler);
            run = new NativeFunction(Realm, string.Empty, 0, (_, _) => Realm.RunEval(source, false, null, false));
        }

        return (double)Host.SetTimer(Realm.CallbackOf(run), delay, repeat);
    }

    private object ClearTimer(object[] args)
    {
        Host.ClearTimer(args.Length > 0 ? Operations.ToInt32(args[0]) : 0);
        return Undefined.Value;
    }

    /// <summary>requestIdleCallback (#1245): the host calls back with didTimeout and the time left, which become an IdleDeadline.</summary>
    private object RequestIdleCallback(object[] args)
    {
        WebIdl.Require(args, 1, "Window", "requestIdleCallback");
        var callback = args[0] as JsFunction ?? throw Operations.TypeError(
            "Failed to execute 'requestIdleCallback' on 'Window': The callback provided as parameter 1 is not a function.");
        var options = WebIdl.Dictionary(WebIdl.Arg(args, 1), "Window", "requestIdleCallback", "IdleRequestOptions");
        var timeout = WebIdl.Member(options, "timeout") is Undefined ? 0 : Operations.ToNumber(WebIdl.Member(options, "timeout"));
        return (double)Host.RequestIdleCallback(Realm.CallbackOf(arguments =>
        {
            var didTimeout = arguments.Count > 0 && arguments[0] is true;
            // The time left counts down from the host's figure to the deadline (requestIdleCallback 4.2, timeRemaining()).
            var deadlineTime = Stopwatch.GetTimestamp()
                + (long)((arguments.Count > 1 && arguments[1] is double ms ? ms : 0) / 1000 * Stopwatch.Frequency);
            var deadline = new JsObject(Realm.ObjectPrototype);
            deadline.DefineOwn("didTimeout", new PropertySlot(didTimeout, PropertyFlags.Configurable));
            deadline.DefineOwn("timeRemaining", new PropertySlot(
                new NativeFunction(Realm, "timeRemaining", 0, (_, _) =>
                    Math.Max(0, (double)(deadlineTime - Stopwatch.GetTimestamp()) * 1000 / Stopwatch.Frequency)), PropertyFlags.Writable | PropertyFlags.Configurable));
            return callback.Call(Undefined.Value, [deadline]);
        }), double.IsNaN(timeout) ? 0 : timeout);
    }

    // ----- Viewport -----

    /// <summary>scrollTo(x, y), scrollTo({ left, top, behavior }) and the same for scrollBy (added to the current position).</summary>
    private object ScrollViewport(object[] args, bool relative)
    {
        var viewport = Host.GetViewport();
        var (x, y) = ScrollArguments(args, relative ? 0 : viewport.ScrollX, relative ? 0 : viewport.ScrollY);
        Host.ScrollViewport(relative ? viewport.ScrollX + x : x, relative ? viewport.ScrollY + y : y, BehaviorOf(args), relative);
        return Undefined.Value;
    }

    /// <summary>The x and y of scroll arguments: two numbers, or an options object whose missing left or top keep the given values.</summary>
    private static (double X, double Y) ScrollArguments(object[] args, double currentX, double currentY)
    {
        if (args.Length > 0 && args[0] is JsObject options)
        {
            var left = Operations.Get(options, "left");
            var top = Operations.Get(options, "top");
            return (left is Undefined ? currentX : Finite(Operations.ToNumber(left)), top is Undefined ? currentY : Finite(Operations.ToNumber(top)));
        }

        return (args.Length > 0 ? Finite(Operations.ToNumber(args[0])) : currentX, args.Length > 1 ? Finite(Operations.ToNumber(args[1])) : currentY);
    }

    /// <summary>The behavior member of a scroll call's options object: auto when there is none, or an unknown value.</summary>
    private static ScriptScrollBehavior BehaviorOf(object[] args) =>
        args.Length > 0 && args[0] is JsObject options
            ? WebIdl.DomString(Operations.Get(options, "behavior")) switch
            {
                "smooth" => ScriptScrollBehavior.Smooth,
                "instant" => ScriptScrollBehavior.Instant,
                _ => ScriptScrollBehavior.Auto,
            }
            : ScriptScrollBehavior.Auto;

    private static double Finite(double value) => double.IsFinite(value) ? value : 0;

    private InterfaceDefinition ScreenInterface() => new("Screen", null, 0, null,
    [
        new AttributeMember("width", self => Screen(self).InnerWidth),
        new AttributeMember("height", self => Screen(self).InnerHeight),
        new AttributeMember("availWidth", self => Screen(self).InnerWidth),
        new AttributeMember("availHeight", self => Screen(self).InnerHeight),
        new AttributeMember("availLeft", self => Branded<ScreenData>(self, 0.0)),
        new AttributeMember("availTop", self => Branded<ScreenData>(self, 0.0)),
        new AttributeMember("colorDepth", self => Branded<ScreenData>(self, 24.0)),
        new AttributeMember("pixelDepth", self => Branded<ScreenData>(self, 24.0)),
    ]);

    private ScriptViewport Screen(object self)
    {
        This<ScreenData>(self);
        return Host.GetViewport();
    }

    // ----- Location -----

    private Url? DocumentUrlParsed() => Url.TryParse(Host.DocumentUrl, null, out var url) ? url : null;

    /// <summary>A URL resolved against the document's (HTML "encoding-parsing a URL"); a failure is the SyntaxError DOMException.</summary>
    private Url Resolve(string input) =>
        Url.TryParse(input, DocumentUrlParsed(), out var resolved) ? resolved! : throw DomError("SyntaxError", $"'{input}' is not a valid URL.");

    private void Navigate(string input, bool replace) => Host.Navigate(Resolve(input).Href, replace);

    private Url Current(object self)
    {
        This<LocationData>(self);
        return DocumentUrlParsed() ?? throw DomError("SyntaxError", "The document's URL is not valid.");
    }

    private Action<object, object> LocationSetter(Func<Url, string, string> rebuild) => (self, value) =>
        Navigate(rebuild(Current(self), WebIdl.DomString(value)), replace: false);

    private InterfaceDefinition LocationInterface() => new("Location", null, 0, null,
    [
        new AttributeMember("href", self => Current(self).Href, LocationSetter((_, value) => value)),
        new AttributeMember("origin", self => UrlRules.Origin(Current(self))),
        new AttributeMember("protocol", self => Current(self).Scheme + ":", LocationSetter((url, value) => UrlRules.Rebuild(url, scheme: value.TrimEnd(':')))),
        new AttributeMember("host", self => UrlRules.Host(Current(self)), LocationSetter((url, value) => UrlRules.Rebuild(url, host: value))),
        new AttributeMember("hostname", self => Current(self).Host, LocationSetter((url, value) =>
            UrlRules.Rebuild(url, host: url.Port is { } port ? $"{value}:{port.ToString(CultureInfo.InvariantCulture)}" : value))),
        new AttributeMember("port", self => Current(self).Port?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            LocationSetter((url, value) => UrlRules.Rebuild(url, host: value.Length > 0 ? $"{url.Host}:{value}" : url.Host))),
        new AttributeMember("pathname", self => Current(self).Path, LocationSetter((url, value) =>
            UrlRules.Rebuild(url, path: value.StartsWith('/') ? value : "/" + value))),
        new AttributeMember("search", self => UrlRules.Search(Current(self)), LocationSetter((url, value) =>
            UrlRules.Rebuild(url, search: value.Length == 0 ? string.Empty : value.StartsWith('?') ? value : "?" + value))),
        new AttributeMember("hash", self => UrlRules.Hash(Current(self)), LocationSetter((url, value) =>
            UrlRules.Rebuild(url, hash: value.Length == 0 ? string.Empty : value.StartsWith('#') ? value : "#" + value))),
        new OperationMember("assign", 1, (self, args) => 
        {
            This<LocationData>(self);
            WebIdl.Require(args, 1, "Location", "assign");
            Navigate(WebIdl.DomString(args[0]), replace: false);
            return Undefined.Value;
        }),
        new OperationMember("replace", 1, (self, args) => 
        {
            This<LocationData>(self);
            WebIdl.Require(args, 1, "Location", "replace");
            Navigate(WebIdl.DomString(args[0]), replace: true);
            return Undefined.Value;
        }),
        new OperationMember("reload", 0, (self, _) =>
        {
            This<LocationData>(self);
            Host.Reload();
            return Undefined.Value;
        }),
        new OperationMember("toString", 0, (self, _) => Current(self).Href),
    ]);

    // ----- History -----

    /// <summary>A history state as JSON (HTML's structured clone approximated by JSON, as in Jint); null for undefined and null.</summary>
    public string? SerializeState(object state)
    {
        if (state is Undefined or null)
        {
            return null;
        }

        return Realm.JsonStringify(state) is string text ? text : throw DomError("DataCloneError", "The state could not be cloned.");
    }

    /// <summary>A serialized history state as a script value; the same object while the text stays the same (history.state).</summary>
    public object ParseState(string? text)
    {
        if (text is null)
        {
            return null!;
        }

        if (!string.Equals(text, _stateText, StringComparison.Ordinal))
        {
            _stateValue = Realm.JsonParse(text);
            _stateText = text;
        }

        return _stateValue;
    }

    private object PushState(object self, object[] args, bool replace, string operation)
    {
        This<HistoryData>(self);
        WebIdl.Require(args, 2, "History", operation);
        var state = SerializeState(args[0]);
        // HTML "URL and history update steps" step: the realm checks the target (Core relies on it, IScriptHost.PushHistory).
        var current = DocumentUrlParsed() ?? throw DomError("SecurityError",
            $"Failed to execute '{operation}' on 'History': The document's URL '{Host.DocumentUrl}' is not a valid URL.");
        var url = current.Href;
        if (args.Length > 2 && args[2] is not (Undefined or null))
        {
            var target = Resolve(WebIdl.DomString(args[2]));
            if (!UrlRules.CanRewrite(current, target))
            {
                throw DomError("SecurityError",
                    $"Failed to execute '{operation}' on 'History': A history state object with URL '{target.Href}' cannot be created in a document with origin '{UrlRules.Origin(current)}' and URL '{current.Href}'.");
            }

            url = target.Href;
        }

        Host.PushHistory(url, state, replace);
        return Undefined.Value;
    }

    private InterfaceDefinition HistoryInterface() => new("History", null, 0, null,
    [
        new AttributeMember("length", self => Branded<HistoryData>(self, () => (double)Host.HistoryLength)),
        new AttributeMember("state", self => Branded<HistoryData>(self, () => ParseState(Host.HistoryState))),
        new AttributeMember("scrollRestoration", self => This<HistoryData>(self).ScrollRestoration, (self, value) =>
        {
            var history = This<HistoryData>(self);
            var mode = WebIdl.DomString(value);
            if (mode is "auto" or "manual")
            {
                history.ScrollRestoration = mode;
            }
        }),
        new OperationMember("pushState", 2, (self, args) => PushState(self, args, replace: false, "pushState")),
        new OperationMember("replaceState", 2, (self, args) => PushState(self, args, replace: true, "replaceState")),
        new OperationMember("back", 0, (self, _) => Traverse(self, -1)),
        new OperationMember("forward", 0, (self, _) => Traverse(self, 1)),
        new OperationMember("go", 0, (self, args) => Traverse(self, args.Length > 0 ? Operations.ToInt32(args[0]) : 0)),
    ]);

    private object Traverse(object self, int delta)
    {
        This<HistoryData>(self);
        if (delta == 0)
        {
            Host.Reload();
        }
        else
        {
            Host.TraverseHistory(delta);
        }

        return Undefined.Value;
    }

    // ----- Navigator -----

    private ScriptNavigator NavigatorOf(object self)
    {
        This<NavigatorData>(self);
        return Host.Navigator;
    }

    private InterfaceDefinition NavigatorInterface() => new("Navigator", null, 0, null,
    [
        new AttributeMember("userAgent", self => NavigatorOf(self).UserAgent),
        new AttributeMember("appVersion", self => NavigatorOf(self).AppVersion),
        new AttributeMember("platform", self => NavigatorOf(self).Platform),
        new AttributeMember("oscpu", self => NavigatorOf(self).Oscpu is { } oscpu ? oscpu : Undefined.Value),
        new AttributeMember("appName", self => Branded<NavigatorData>(self, "Netscape")),
        new AttributeMember("appCodeName", self => Branded<NavigatorData>(self, "Mozilla")),
        new AttributeMember("product", self => Branded<NavigatorData>(self, "Gecko")),
        new AttributeMember("productSub", self => Branded<NavigatorData>(self, "20030107")),
        new AttributeMember("vendor", self => Branded<NavigatorData>(self, "Google Inc.")),
        new AttributeMember("vendorSub", self => Branded<NavigatorData>(self, string.Empty)),
        new AttributeMember("language", self => NavigatorOf(self).Languages is [var first, ..] ? first : "en-US"),
        new AttributeMember("languages", self =>
        {
            var data = This<NavigatorData>(self);
            if (data.Languages is null)
            {
                data.Languages = new JsArray(Realm.ArrayPrototype);
                data.Languages.Items.AddRange(Host.Navigator.Languages);
            }

            return data.Languages;
        }),
        new AttributeMember("onLine", self => Branded<NavigatorData>(self, true)),
        new AttributeMember("cookieEnabled", self => Branded<NavigatorData>(self, true)),
        new AttributeMember("webdriver", self => Branded<NavigatorData>(self, false)),
        new AttributeMember("pdfViewerEnabled", self => Branded<NavigatorData>(self, false)),
        new AttributeMember("hardwareConcurrency", self => Branded<NavigatorData>(self, (double)Environment.ProcessorCount)),
        new AttributeMember("maxTouchPoints", self => Branded<NavigatorData>(self, 0.0)),
        new OperationMember("javaEnabled", 0, (self, _) => Branded<NavigatorData>(self, false)),
    ]);

    // ----- matchMedia -----

    private InterfaceDefinition MediaQueryListInterface() => new("MediaQueryList", "EventTarget", 0, null,
    [
        new AttributeMember("media", self => This<MediaQueryListData>(self).Media),
        new AttributeMember("matches", self => Host.MatchMedia(This<MediaQueryListData>(self).Media)),
        new AttributeMember("onchange", self => GetHandler(This<MediaQueryListData>(self), "change"),
            (self, value) => SetHandler(This<MediaQueryListData>(self), "change", value)),
        // The legacy addListener and removeListener (CSSOM View 4.2): a change listener, as addEventListener('change').
        new OperationMember("addListener", 1, (self, args) =>
        {
            var list = This<MediaQueryListData>(self);
            if (WebIdl.Arg(args, 0) is JsObject callback)
            {
                list.AddEventListener("change", ListenerOf(callback), new EventListenerOptions(false));
            }

            return Undefined.Value;
        }),
        new OperationMember("removeListener", 1, (self, args) =>
        {
            var list = This<MediaQueryListData>(self);
            if (WebIdl.Arg(args, 0) is JsObject callback && _listeners.TryGetValue(callback, out var listener))
            {
                list.RemoveEventListener("change", listener, false);
            }

            return Undefined.Value;
        }),
    ]);

    private InterfaceDefinition MediaQueryListEventInterface() => new("MediaQueryListEvent", "Event", 1, args =>
    {
        var (type, init, bubbles, cancelable, composed) = EventInit(args, "MediaQueryListEvent", "MediaQueryListEventInit");
        return new MediaQueryListEventData(type)
        {
            Bubbles = bubbles, Cancelable = cancelable, Composed = composed, Media = WebIdl.StringMember(init, "media"),
            Matches = WebIdl.Boolean(WebIdl.Member(init, "matches")),
        };
    },
    [
        new AttributeMember("media", self => This<MediaQueryListEventData>(self).Media),
        new AttributeMember("matches", self => This<MediaQueryListEventData>(self).Matches),
    ]);

    // ----- Picture-in-Picture (#1508) -----

    // The window of a video in Picture-in-Picture: its size and resize, as Jint's.
    private InterfaceDefinition PictureInPictureWindowInterface() => new("PictureInPictureWindow", "EventTarget", 0, null,
    [
        new AttributeMember("width", self => (double)This<PictureInPictureWindow>(self).Width),
        new AttributeMember("height", self => (double)This<PictureInPictureWindow>(self).Height),
        new AttributeMember("onresize", self => GetHandler(This<PictureInPictureWindow>(self), "resize"),
            (self, value) => SetHandler(This<PictureInPictureWindow>(self), "resize", value)),
    ]);

    private InterfaceDefinition PictureInPictureEventInterface() => new("PictureInPictureEvent", "Event", 2, args =>
    {
        var (type, init, bubbles, cancelable, composed) = EventInit(args, "PictureInPictureEvent", "PictureInPictureEventInit");
        return new PictureInPictureEvent(type)
        {
            Bubbles = bubbles, Cancelable = cancelable, Composed = composed,
            PictureInPictureWindow = WebIdl.Member(init, "pictureInPictureWindow") is HostObject { Target: PictureInPictureWindow window } wrapper
                && wrapper.Bindings == this
                ? window
                : throw Operations.TypeError("Failed to construct 'PictureInPictureEvent': member pictureInPictureWindow is not of type 'PictureInPictureWindow'."),
        };
    },
    [
        new AttributeMember("pictureInPictureWindow", self => Wrap(This<PictureInPictureEvent>(self).PictureInPictureWindow)),
    ]);

    /// <summary>
    /// After a resize of the window, every live MediaQueryList whose outcome changed fires change (CSSOM View 4.2,
    /// "evaluate media queries and report changes"), in the order the lists were made, as in Jint.
    /// </summary>
    private sealed class MediaQueryUpdate(DomBindings bindings) : IEventListener
    {
        public void HandleEvent(Event @event)
        {
            foreach (var list in bindings._mediaQueryLists.ToArray())
            {
                if (bindings.Host.MatchMedia(list.Media) is var matches && matches != list.Matches)
                {
                    list.Matches = matches;
                    list.DispatchEvent(new MediaQueryListEventData("change") { Media = list.Media, Matches = matches, IsTrusted = true });
                }
            }
        }
    }

    // ----- Geometry -----

    private IEnumerable<InterfaceDefinition> GeometryInterfaces()
    {
        RectData Construct(object[] args, bool readOnly) => new(
            Coordinate(args, 0), Coordinate(args, 1), Coordinate(args, 2), Coordinate(args, 3), readOnly);

        List<InterfaceMember> readOnlyMembers =
        [
            new AttributeMember("x", self => This<RectData>(self).X),
            new AttributeMember("y", self => This<RectData>(self).Y),
            new AttributeMember("width", self => This<RectData>(self).Width),
            new AttributeMember("height", self => This<RectData>(self).Height),
            new AttributeMember("top", self => Math.Min(This<RectData>(self).Y, This<RectData>(self).Y + This<RectData>(self).Height)),
            new AttributeMember("right", self => Math.Max(This<RectData>(self).X, This<RectData>(self).X + This<RectData>(self).Width)),
            new AttributeMember("bottom", self => Math.Max(This<RectData>(self).Y, This<RectData>(self).Y + This<RectData>(self).Height)),
            new AttributeMember("left", self => Math.Min(This<RectData>(self).X, This<RectData>(self).X + This<RectData>(self).Width)),
            new OperationMember("toJSON", 0, (self, _) =>
            {
                var json = new JsObject(Realm.ObjectPrototype);
                foreach (var name in (string[])["x", "y", "width", "height", "top", "right", "bottom", "left"])
                {
                    Operations.Set(json, name, Operations.Get(self, name), true);
                }

                return json;
            }),
        ];
        yield return new InterfaceDefinition("DOMRectReadOnly", null, 0, args => Construct(args, readOnly: true), readOnlyMembers);
        yield return new InterfaceDefinition("DOMRect", "DOMRectReadOnly", 0, args => Construct(args, readOnly: false),
        [
            new AttributeMember("x", self => This<RectData>(self).X, (self, value) => This<RectData>(self).X = Operations.ToNumber(value)),
            new AttributeMember("y", self => This<RectData>(self).Y, (self, value) => This<RectData>(self).Y = Operations.ToNumber(value)),
            new AttributeMember("width", self => This<RectData>(self).Width, (self, value) => This<RectData>(self).Width = Operations.ToNumber(value)),
            new AttributeMember("height", self => This<RectData>(self).Height, (self, value) => This<RectData>(self).Height = Operations.ToNumber(value)),
        ]);
        yield return new InterfaceDefinition("DOMRectList", null, 0, null,
        [
            new AttributeMember("length", self => (double)This<RectListData>(self).Rects.Count),
            new OperationMember("item", 1, (self, args) =>
            {
                var rects = This<RectListData>(self).Rects;
                var index = args.Length > 0 ? Operations.ToUint32(Operations.ToNumber(args[0])) : 0;
                return index < rects.Count ? Wrap(rects[(int)index]) : null!;
            }),
        ]);
    }

    private static double Coordinate(object[] args, int index) => args.Length > index && args[index] is not Undefined ? Operations.ToNumber(args[index]) : 0;

    /// <summary>A rectangle of the host as a DOMRect of this realm (getBoundingClientRect, the observers' entries).</summary>
    public object Rect(Rect rect, bool readOnly = false) => Wrap(new RectData(rect.X, rect.Y, rect.Width, rect.Height, readOnly));

    // ----- getComputedStyle -----

    private IReadOnlyDictionary<string, string> StyleOf(object self)
    {
        var style = This<ComputedStyleData>(self);
        return Host.GetComputedStyle(style.Element, style.PseudoElement);
    }

    /// <summary>
    /// A CSSStyleDeclaration member: <paramref name="declared"/> for element.style's declaration block, <paramref name="computed"/>
    /// with the host's computed values for getComputedStyle; anything else is the brand check's TypeError.
    /// </summary>
    private object StyleMember(object self, Func<StyleData, object> declared, Func<IReadOnlyDictionary<string, string>, object> computed) =>
        self is HostObject { Target: ComputedStyleData } ? computed(StyleOf(self)) : declared(This<StyleData>(self));

    /// <summary>The error of a change to a computed style, which is read-only.</summary>
    private JsThrow ComputedStyleReadOnly(string what) =>
        DomError("NoModificationAllowedError", $"Failed to {what} 'CSSStyleDeclaration': These styles are computed, and therefore read-only.");

    /// <summary>
    /// The named properties of a computed style (style.color, style.backgroundColor, style['font-size']): own accessors of
    /// the wrapper, one per property the host computes, in both spellings; each reads the current value, a write throws.
    /// </summary>
    private void DefineStyleProperties(HostObject wrapper, ComputedStyleData style)
    {
        foreach (var name in Host.GetComputedStyle(style.Element, style.PseudoElement).Keys)
        {
            var property = name;
            var getter = new NativeFunction(Realm, "get " + property, 0, (_, _) =>
                Host.GetComputedStyle(style.Element, style.PseudoElement).TryGetValue(property, out var value) ? value : string.Empty);
            var slot = new PropertySlot(Undefined.Value, PropertyFlags.Accessor | PropertyFlags.Enumerable | PropertyFlags.Configurable)
            {
                Getter = getter,
                // Read-only, as Jint's: a write throws NoModificationAllowedError (CSSOM 6.7), also in sloppy code.
                Setter = new NativeFunction(Realm, "set " + property, 1, (_, _) => throw ComputedStyleReadOnly($"set the '{property}' property on")),
            };
            wrapper.DefineOwn(property, slot);
            if (!property.StartsWith("--", StringComparison.Ordinal) && property.Contains('-'))
            {
                wrapper.DefineOwn(CamelCase(property), slot);
            }
        }
    }

    private static string CamelCase(string property)
    {
        var parts = property.TrimStart('-').Split('-');
        return parts[0] + string.Concat(parts.Skip(1).Select(part => part.Length == 0 ? part : char.ToUpperInvariant(part[0]) + part[1..]));
    }

    /// <summary>
    /// The frame's window and document on the iframe element (HTML 4.8.5, #1582), as Jint's: the window forwarder of the messaging
    /// bindings (full access while the frame's document is of the same origin, asked on every access) and the frame realm's own
    /// wrapper of its document while it is of the same origin, null otherwise.
    /// </summary>
    private void SetUpFrames() => DefineMembers(_prototypes["HTMLIFrameElement"],
    [
        new AttributeMember("contentWindow", self => Realm.Messaging?.WindowObject(Host.ContentWindow(This<Element>(self))) ?? null!),
        new AttributeMember("contentDocument", self =>
            Host.ContentWindow(This<Element>(self)) is { SamePage: true, SameOriginRealm: Realm { Bindings: { } frame, Disposed: false } realm }
                && realm != Realm
                ? frame.Wrap(frame.Document)
                : null!),
    ], null);
}
