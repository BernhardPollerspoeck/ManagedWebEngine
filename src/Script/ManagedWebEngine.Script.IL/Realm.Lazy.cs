using System.Diagnostics;

namespace ManagedWebEngine.Script.IL;

/// <summary>
/// The binding groups outside the DOM core that install on the first access to one of their global names (#1623): a new
/// document's realm puts only placeholders of their names on the global object, in the order and with the attributes the
/// group gives them, so <c>Object.getOwnPropertyNames(window)</c>, <c>in</c> and <c>typeof</c> are the same before and after.
/// </summary>
internal sealed partial class Realm
{
    /// <summary>
    /// Runs <paramref name="install"/> now in the engine's first realm of this kind (which learns the names it adds), else
    /// puts a placeholder for each of those names on the global object, and the first access to one of them runs it: the
    /// group, which another trigger can install too (null when it is installed already).
    /// </summary>
    private LazyBindingGroup? InstallLazily(string group, Action install)
    {
        var key = group + (_options.Worker is not null ? "/worker" : _options.AudioWorklet is not null ? "/worklet" : "/window");
        if (!_engine.LazyGroups.TryGetValue(key, out var names))
        {
            var before = new HashSet<string>(GlobalObject.OwnKeys(), StringComparer.Ordinal);
            install();
            names = [.. GlobalObject.OwnKeys().Where(name => !before.Contains(name)).Select(name => (name, GlobalObject.GetOwn(name)!.Flags))];
            _engine.LazyGroups.TryAdd(key, names);
            return null;
        }

        // In dictionary mode no inline cache reads the global's slots past GetOwn (a realm with a document has far more
        // globals than a shape holds anyway).
        GlobalObject.ToDictionary();
        var pending = new LazyBindingGroup(this, install, [.. names.Select(n => n.Name)]);
        foreach (var (name, flags) in names)
        {
            GlobalObject.DefineOwn(name, new PropertySlot(pending, flags));
        }

        return pending;
    }

    /// <summary>
    /// WebGL 1 and 2 (#1623), the largest group by far: installed on the first access to one of its global names or on the
    /// first <c>getContext('webgl' | 'experimental-webgl' | 'webgl2')</c>. <c>HTMLCanvasElement.prototype.getContext</c> is
    /// one native function of the realm from the start, before and after: it hands WebGL's ids to WebGL's <c>getContext</c>
    /// (once installed, every id, as WebGL's wraps the others) and the other ids to the one of WebGPU and the 2D context.
    /// </summary>
    private void InstallWebGl()
    {
        var canvasPrototype = (JsObject)Operations.Get((JsObject)Operations.Get(GlobalObject, "HTMLCanvasElement"), "prototype");
        var others = (JsFunction)canvasPrototype.GetOwn("getContext")!.Value;
        JsFunction? webGl = null;
        var group = InstallLazily("webgl", () =>
        {
            // WebGL's script wraps the getContext it finds: the one of WebGPU and the 2D context, whatever the page put there.
            var current = canvasPrototype.GetOwn("getContext");
            canvasPrototype.DefineOwn("getContext", new PropertySlot(others, PropertyFlags.All));
            try
            {
                _ = new Bindings.WebGlBindings(this);
                webGl = (JsFunction)canvasPrototype.GetOwn("getContext")!.Value;
            }
            finally
            {
                if (current is not null)
                {
                    canvasPrototype.DefineOwn("getContext", current);
                }
            }
        });
        canvasPrototype.DefineOwn("getContext", new PropertySlot(new NativeFunction(this, "getContext", 2, (self, args) =>
        {
            // An object as the id could convert differently twice: WebGL installs first and converts it once. No other value
            // converts with a side effect (a symbol to its description, as String() does).
            if (webGl is null && args.Length > 0
                && (args[0] is JsObject || (args[0] is string or JsRope && Operations.ToString(args[0]) is "webgl" or "experimental-webgl" or "webgl2")))
            {
                group?.Install();
            }

            return (webGl ?? others).Call(self, args);
        }), PropertyFlags.All));
    }

    /// <summary>A binding group whose names are still placeholders on the global object.</summary>
    internal sealed class LazyBindingGroup(Realm realm, Action install, string[] names)
    {
        private bool _installed;

        /// <summary>
        /// Installs the group as the realm's set-up would have: in its realm, under no limit of the page; the time it takes does
        /// not count against the time limit of its realm nor of the realm whose script reached it. A name the group no longer
        /// defines goes away; so do all its names when it fails, whose error (a defect of the bindings) reaches the script.
        /// </summary>
        public void Install()
        {
            if (_installed)
            {
                return;
            }

            _installed = true;
            var previous = Operations.CurrentRealm;
            var settingUp = realm._settingUp;
            var started = Stopwatch.GetTimestamp();
            // In its own realm, so the group's script runs as a nested job of the running one (no end of job, no microtasks).
            Operations.CurrentRealm = realm;
            realm._settingUp = true;
            try
            {
                install();
            }
            finally
            {
                realm._settingUp = settingUp;
                Operations.CurrentRealm = previous;
                var elapsed = Stopwatch.GetTimestamp() - started;
                if (realm._deadline != long.MaxValue)
                {
                    realm._deadline += elapsed;
                }

                if (previous is not null && !ReferenceEquals(previous, realm) && previous._deadline != long.MaxValue)
                {
                    previous._deadline += elapsed;
                }

                var global = (JsGlobalObject)realm.GlobalObject;
                foreach (var name in names)
                {
                    global.RemovePlaceholder(name, this);
                }
            }
        }
    }
}

/// <summary>
/// The global object of a realm: an ordinary object whose placeholders of binding groups installed on first access (#1623)
/// install their group on any look-up of their name (get, set, define, delete, <c>in</c>, property descriptors). Its own keys
/// (the placeholders' names among them) need no installation.
/// </summary>
internal sealed class JsGlobalObject(JsObject prototype) : JsObject(prototype)
{
    public override PropertySlot? GetOwn(string key)
    {
        var slot = GetStored(key);
        if (slot?.Value is Realm.LazyBindingGroup group)
        {
            group.Install();
            slot = GetStored(key);
            // A name its group has not defined yet while it installs is not there yet, as in a realm that installs it at once.
            if (slot?.Value is Realm.LazyBindingGroup)
            {
                return null;
            }
        }

        return slot;
    }

    /// <summary>The names whose group is not installed yet.</summary>
    public int PendingNames => StoredKeys.Count(key => GetStored(key)?.Value is Realm.LazyBindingGroup);

    /// <summary>Removes a placeholder of <paramref name="group"/> its installation did not replace.</summary>
    public void RemovePlaceholder(string key, Realm.LazyBindingGroup group)
    {
        if (GetStored(key) is { } slot && ReferenceEquals(slot.Value, group))
        {
            Unstore(key);
        }
    }
}
