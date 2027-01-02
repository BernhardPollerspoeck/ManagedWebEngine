using System.Runtime.ExceptionServices;
using ManagedWebEngine.Script.Parser;

namespace ManagedWebEngine.Script.IL;

/// <summary>The helpers of the compiled code that need the realm: globals, function objects, literals, limits.</summary>
internal static partial class Runtime
{
    private static Realm R => Operations.CurrentRealm!;

    /// <summary>
    /// Declares a script's (or indirect eval code's) global names; <paramref name="functions"/> are the function declarations
    /// of eval code, checked before anything is declared; eval's var and function bindings are deletable.
    /// </summary>
    public static void DeclareGlobals(string[] lexical, string[] constants, string[] vars, string[] functions, bool deletable)
    {
        var realm = R;
        foreach (var name in functions)
        {
            // CanDeclareGlobalFunction: a non-configurable global may only be replaced when it is a writable, enumerable data property.
            if (realm.GlobalObject.GetOwn(name) is { } existing && (existing.Flags & PropertyFlags.Configurable) == 0
                && (existing.IsAccessor || (existing.Flags & (PropertyFlags.Writable | PropertyFlags.Enumerable)) != (PropertyFlags.Writable | PropertyFlags.Enumerable)))
            {
                throw Operations.TypeError($"Cannot redefine property: {name}");
            }
        }

        foreach (var name in lexical)
        {
            if (realm.GlobalLexicals.ContainsKey(name) || realm.GlobalObject.GetOwn(name) is { } slot && (slot.Flags & PropertyFlags.Configurable) == 0)
            {
                throw new JsThrow(realm.MakeError("SyntaxError", $"Identifier '{name}' has already been declared"));
            }
        }

        foreach (var name in vars)
        {
            if (realm.GlobalLexicals.ContainsKey(name))
            {
                throw new JsThrow(realm.MakeError("SyntaxError", $"Identifier '{name}' has already been declared"));
            }
        }

        foreach (var name in lexical)
        {
            realm.GlobalLexicals[name] = new GlobalBinding { Value = Hole.Value, Const = constants.Contains(name) };
        }

        foreach (var name in vars)
        {
            if (realm.GlobalObject.GetOwn(name) is null)
            {
                realm.GlobalObject.DefineOwn(name, new PropertySlot(Undefined.Value,
                    PropertyFlags.Writable | PropertyFlags.Enumerable | (deletable ? PropertyFlags.Configurable : PropertyFlags.None)));
            }
        }
    }

    public static void DeclareGlobalFunction(string name, object function, bool deletable)
    {
        var global = R.GlobalObject;
        var existing = global.GetOwn(name);
        if (existing is null || (existing.Flags & PropertyFlags.Configurable) != 0)
        {
            global.DefineOwn(name, new PropertySlot(function,
                PropertyFlags.Writable | PropertyFlags.Enumerable | (deletable ? PropertyFlags.Configurable : PropertyFlags.None)));
        }
        else
        {
            Operations.Set(global, name, function, false);
        }
    }

    /// <summary>
    /// A function object of <paramref name="template"/>, made by the code of <paramref name="creator"/> (null: a script's,
    /// a module's or eval code's top level): it keeps the URL of the script it is in, the referrer of an import() in it
    /// when it runs later (#1571).
    /// </summary>
    public static object MakeFunction(FunctionTemplate template, Env? closure, ScriptFunctionObject? creator) =>
        new ScriptFunctionObject(R, template, closure) { ScriptUrl = creator is null ? R.RunningScriptUrl : creator.ScriptUrl };

    /// <summary>
    /// import(specifier, options), import.defer() and import.source() (<paramref name="phase"/>) of a module
    /// (<paramref name="referrer"/>) or a script (null), in the code of <paramref name="callee"/> (null: top-level code).
    /// </summary>
    public static object DynamicImport(object specifier, object options, ModuleRecord? referrer, ScriptFunctionObject? callee,
        ImportPhase phase) =>
        R.DynamicImport(specifier, options, referrer, callee?.ScriptUrl, phase);

    /// <summary>A variable's value as code reads it: a lazily concatenated string (#1419) flattened.</summary>
    public static object Flat(object value) => value is JsRope rope ? rope.ToString() : value;

    /// <summary>
    /// <c>name += right</c> on a local variable whose value is not read (an expression statement): a long string result is a
    /// <see cref="JsRope"/> that the next append extends in place; any other operands take the <c>+</c> operator.
    /// </summary>
    public static object Append(object old, object right)
    {
        if (old is JsRope rope)
        {
            return rope.Append(AppendText(right));
        }

        if (old is string text)
        {
            var tail = AppendText(right);
            return text.Length + tail.Length >= JsRope.MinLength ? new JsRope(text, tail) : string.Concat(text, tail);
        }

        return Operations.Add(old, right);
    }

    private static string AppendText(object right) => right switch
    {
        string s => s,
        double d => Operations.NumberToString(d),
        _ => Operations.ToString(Operations.ToPrimitive(right)),
    };

    public static object CheckInitialized(object value, string name) => value switch
    {
        Hole => throw Operations.ReferenceError($"Cannot access '{name}' before initialization"),
        ImportBinding import => Flat(CheckInitialized(import.Env.Slots[import.Index], name)),
        _ => value,
    };

    public static object ThrowConstAssignment(object current, string name)
    {
        CheckInitialized(current, name);
        throw Operations.TypeError("Assignment to constant variable.");
    }

    public static object GetGlobal(string name)
    {
        var realm = R;
        if (realm.GlobalLexicals.TryGetValue(name, out var binding))
        {
            return CheckInitialized(binding.Value, name);
        }

        var slot = Operations.Find(realm.GlobalObject, name) ?? throw Operations.ReferenceError($"{name} is not defined");
        return slot.IsAccessor ? slot.Getter is JsFunction getter ? getter.CallGetter(realm.GlobalObject) : Undefined.Value : slot.Value;
    }

    public static string TypeOfGlobal(string name)
    {
        var realm = R;
        return realm.GlobalLexicals.ContainsKey(name) || Operations.Find(realm.GlobalObject, name) is not null
            ? Operations.TypeOf(GetGlobal(name))
            : "undefined";
    }

    public static object InitializeGlobal(string name, object value)
    {
        R.GlobalLexicals[name].Value = value;
        return value;
    }

    public static object SetGlobal(string name, object value, bool strict)
    {
        var realm = R;
        if (realm.GlobalLexicals.TryGetValue(name, out var binding))
        {
            CheckInitialized(binding.Value, name);
            if (binding.Const)
            {
                throw Operations.TypeError("Assignment to constant variable.");
            }

            binding.Value = value;
            return value;
        }

        if (strict && Operations.Find(realm.GlobalObject, name) is null)
        {
            throw Operations.ReferenceError($"{name} is not defined");
        }

        return Operations.Set(realm.GlobalObject, name, value, strict);
    }

    public static bool DeleteGlobal(string name) => !R.GlobalLexicals.ContainsKey(name) && R.GlobalObject.DeleteOwn(name);

    public static Env CopyEnv(Env env)
    {
        var copy = new Env(env.Parent, env.Slots.Length, env.Scope);
        Array.Copy(env.Slots, copy.Slots, env.Slots.Length);
        return copy;
    }

    /// <summary>The loop back-edge check: the time and statement limits.</summary>
    public static void Tick() => R.Tick();

    public static string[] ForInKeys(object target)
    {
        if (target is null or Undefined)
        {
            return [];
        }

        var keys = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (target is string s)
        {
            for (var i = 0; i < s.Length; i++)
            {
                keys.Add(i.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }

            return [.. keys];
        }

        for (var o = Operations.ToObject(target); o is not null; o = o.GetPrototypeOf())
        {
            // The keys of the last object on the chain (mostly Object.prototype) shadow nothing further up, so they are only
            // looked up in the seen keys, not added (#1636); a proxy's [[GetPrototypeOf]] is a trap and keeps its place.
            var last = !o.IsProxy && o.GetPrototypeOf() is null;
            foreach (var key in o.OwnKeys())
            {
                if ((last ? !seen.Contains(key) : seen.Add(key)) && o.GetOwn(key) is { } slot && (slot.Flags & PropertyFlags.Enumerable) != 0)
                {
                    keys.Add(key);
                }
            }
        }

        return [.. keys];
    }

    /// <summary>A key deleted during the for-in loop is not visited (a proxy is asked only once, as EnumerateObjectProperties does).</summary>
    public static bool ForInStillHas(object target, string key) =>
        target is not JsObject o || o.IsProxy || Operations.Find(o, key) is not null;

    public static object CreateArray(object[] items)
    {
        var array = new JsArray(R.ArrayPrototype);
        array.Items.AddRange(items);
        return array;
    }

    public static JsObject CreateObject() => new(R.ObjectPrototype);

    // ----- Proper tail calls (#1587): compiled into the calls in tail position of strict code -----

    /// <summary>
    /// A call in tail position. When the callee allows a proper tail call (<see cref="ScriptFunctionObject.CanTailCall"/>), the
    /// call is not made here: it returns a <see cref="PendingTailCall"/>, which the running function returns as its result, and
    /// <see cref="ScriptFunctionObject.Call"/> makes the call in that function's frame. Any other callee (a built-in, a bound
    /// function, a proxy, an async function, a generator, a class) is called at once.
    /// </summary>
    public static object TailCall(object callee, object thisValue, object[] arguments, string description) =>
        callee is ScriptFunctionObject { CanTailCall: true } function
            ? new PendingTailCall(function, thisValue, arguments)
            : Operations.Call(callee, thisValue, arguments, description);

    /// <summary><see cref="Operations.CallMember"/> in tail position.</summary>
    public static object TailCallMember(object target, object key, object[] arguments, string description) =>
        TailCall(Operations.GetIndexed(target, key), target, arguments, description);

    // ----- The frames of Error.prototype.stack (Realm.Frames.cs): compiled into every call and construct -----

    /// <summary>A call's or construct's evaluated arguments: the frame is at its site (<see cref="CallSite"/>) from now on.</summary>
    public static object[] At(object[] arguments, long site)
    {
        R.At(site);
        return arguments;
    }

    // ----- The debugger's sequence points (Debugger.cs): compiled only into code of a realm with a debugger -----

    public static void DebugStep(DebugPoint point, Env? env)
    {
        var realm = R;
        realm.At(point.Site);
        realm.DebugState?.Step(point, env);
    }

    public static object[] DebugAt(object[] arguments, DebugPoint point)
    {
        var realm = R;
        realm.At(point.Site);
        realm.DebugState?.At(point);
        return arguments;
    }

    public static void DebuggerStatement(DebugPoint point, Env? env) => R.DebugState?.DebuggerStatement(point, env);

    public static object DebugThrow(object value)
    {
        R.DebugState?.Throw(value);
        return value;
    }

    /// <summary>Makes every own property non-configurable (data properties also non-writable) and the object non-extensible.</summary>
    public static void Freeze(JsObject target)
    {
        foreach (var key in target.OwnPropertyKeys().ToList())
        {
            var slot = target.GetOwnKey(key)!;
            var flags = slot.Flags & ~PropertyFlags.Configurable;
            if (!slot.IsAccessor)
            {
                flags &= ~PropertyFlags.Writable;
            }

            target.DefineOwnKey(key, new PropertySlot(slot.Value, flags) { Getter = slot.Getter, Setter = slot.Setter });
        }

        target.Extensible = false;
    }

    /// <summary>
    /// The template object of a tagged template's site (ECMA-262 13.2.8.4 GetTemplateObject): the cooked strings (undefined
    /// for an invalid escape) and, as its non-enumerable raw property, the raw strings, both frozen; one per realm and site.
    /// </summary>
    public static object GetTemplateObject(TemplateLiteral site)
    {
        var realm = R;
        if (realm.TemplateObjects.TryGetValue(site, out var cached))
        {
            return cached;
        }

        var cooked = new JsArray(realm.ArrayPrototype);
        var raw = new JsArray(realm.ArrayPrototype);
        foreach (var quasi in site.Quasis)
        {
            cooked.Items.Add(quasi.Cooked is { } text ? text : Undefined.Value);
            raw.Items.Add(quasi.Raw);
        }

        Freeze(raw);
        cooked.DefineOwn("raw", new PropertySlot(raw, PropertyFlags.None));
        Freeze(cooked);
        realm.TemplateObjects[site] = cooked;
        return cooked;
    }

    /// <summary>Throws the exception again with its original stack trace: a throw that waited for a finally block.</summary>
    public static void Rethrow(Exception exception) => ExceptionDispatchInfo.Throw(exception);

    /// <summary>
    /// A jump out of a finally block drops a pending JavaScript exception or a generator's return() (#1414: a JavaScript
    /// completion, overridden as a return statement would be), but a limit or an engine error still unwinds.
    /// </summary>
    public static void RethrowIfNotScript(Exception? pending)
    {
        if (pending is not null and not JsThrow and not GeneratorReturn)
        {
            ExceptionDispatchInfo.Throw(pending);
        }
    }

    public static void DefineData(JsObject target, object key, object value) => target.DefineOwnKey(key, new PropertySlot(value, PropertyFlags.All));

    public static void DefineAccessor(JsObject target, object key, object function, bool getter)
    {
        var slot = target.GetOwnKey(key);
        if (slot is null || !slot.IsAccessor)
        {
            slot = new PropertySlot(Undefined.Value, PropertyFlags.Enumerable | PropertyFlags.Configurable | PropertyFlags.Accessor);
            target.DefineOwnKey(key, slot);
        }

        if (getter)
        {
            slot.Getter = function;
        }
        else
        {
            slot.Setter = function;
        }
    }

    /// <summary>SetFunctionName for a computed key: a symbol gives "[description]", a prefix "get" or "set" goes in front.</summary>
    public static object SetFunctionName(object function, object key, string prefix)
    {
        var name = key is JsSymbol symbol ? symbol.Description is string description ? "[" + description + "]" : string.Empty : (string)key;
        ((JsObject)function).DefineOwn("name", new PropertySlot(prefix.Length > 0 ? prefix + " " + name : name, PropertyFlags.Configurable));
        return function;
    }

    public static void SetLiteralPrototype(JsObject target, object prototype)
    {
        if (prototype is JsObject or null)
        {
            target.Prototype = prototype as JsObject;
        }
    }

    public static object Concat(object[] parts) => string.Concat(parts.Select(p => (string)p));

    public static object CreateArguments(ScriptFunctionObject callee, object[] arguments) =>
        FillArguments(new JsObject(R.ObjectPrototype) { Internal = "Arguments" }, callee, arguments);

    /// <summary>The arguments object of a sloppy function with simple parameters: index i aliases the slot parameterSlots[i].</summary>
    public static object CreateMappedArguments(ScriptFunctionObject callee, object[] arguments, Env env, int[] parameterSlots)
    {
        var mapped = parameterSlots.Take(arguments.Length).ToArray();
        return FillArguments(new MappedArguments(R.ObjectPrototype, env, mapped) { Internal = "Arguments" }, callee, arguments);
    }

    private static JsObject FillArguments(JsObject result, ScriptFunctionObject callee, object[] arguments)
    {
        var realm = R;
        for (var i = 0; i < arguments.Length; i++)
        {
            result.DefineOwn(i.ToString(System.Globalization.CultureInfo.InvariantCulture), new PropertySlot(arguments[i], PropertyFlags.All));
        }

        result.DefineOwn("length", new PropertySlot((double)arguments.Length, PropertyFlags.Writable | PropertyFlags.Configurable));
        result.DefineOwnKey(JsSymbol.Iterator, new PropertySlot(realm.ArrayValues, PropertyFlags.Writable | PropertyFlags.Configurable));
        if (callee.Template.Strict)
        {
            var thrower = realm.ThrowTypeError;
            result.DefineOwn("callee", new PropertySlot(Undefined.Value, PropertyFlags.Accessor) { Getter = thrower, Setter = thrower });
        }
        else
        {
            result.DefineOwn("callee", new PropertySlot(callee, PropertyFlags.Writable | PropertyFlags.Configurable));
        }

        return result;
    }
}

/// <summary>A global let, const or class binding (the global declarative record).</summary>
internal sealed class GlobalBinding
{
    public object Value = Hole.Value;
    public bool Const;
}
