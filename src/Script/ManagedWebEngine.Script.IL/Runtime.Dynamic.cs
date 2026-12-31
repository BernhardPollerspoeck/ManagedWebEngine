namespace ManagedWebEngine.Script.IL;

/// <summary>The run-time side of the dynamic mode: names looked up in the environments, with objects, eval's declarations.</summary>
internal static partial class Runtime
{
    private const int OnWithObject = -2;
    private const int InExtra = -1;

    public static JsObject WithObject(object value) =>
        value is null or Undefined ? throw Operations.TypeError("Cannot convert undefined or null to object") : Operations.ToObject(value);

    public static Env WithEnv(Env? parent, JsObject target, CompileScope scope) => new(parent, 0, scope) { With = target };

    /// <summary>HasBinding of a with object's environment (ECMA-262 9.1.1.2.1): a name its Symbol.unscopables blocks is not bound.</summary>
    private static bool Unscopable(JsObject target, string name) =>
        Operations.Get(target, JsSymbol.Unscopables) is JsObject unscopables && Operations.ToBoolean(Operations.Get(unscopables, name));

    /// <summary>GetBindingValue of a with object's environment (9.1.1.2.6): the binding may be gone since HasBinding.</summary>
    private static object WithGet(JsObject target, string name, bool strict) =>
        Operations.HasProperty(target, name) ? Operations.Get(target, name)
            : strict ? throw Operations.ReferenceError($"{name} is not defined") : Undefined.Value;

    /// <summary>The environment that holds a name: a with object that has it, a slot of that name, or a var of an eval.</summary>
    private static Env? Find(Env? env, string name, out int index)
    {
        for (var e = env; e is not null; e = e.Parent)
        {
            if (e.With is { } target)
            {
                if (Operations.HasProperty(target, name) && !Unscopable(target, name))
                {
                    index = OnWithObject;
                    return e;
                }

                continue;
            }

            if (e.Scope is { } scope && scope.Names.TryGetValue(name, out var entry) && entry.Index < e.Slots.Length)
            {
                index = entry.Index;
                return e;
            }

            if (e.Extra is { } extra && extra.ContainsKey(name))
            {
                index = InExtra;
                return e;
            }
        }

        index = 0;
        return null;
    }

    public static object LookupGet(Env? env, string name, bool strict)
    {
        var e = Find(env, name, out var index);
        return e is null ? GetGlobal(name)
            : index == OnWithObject ? WithGet(e.With!, name, strict)
            : index == InExtra ? e.Extra![name]
            : Flat(CheckInitialized(e.Slots[index], name));
    }

    public static object LookupSet(Env? env, string name, object value, bool strict)
    {
        var e = Find(env, name, out var index);
        if (e is null)
        {
            return SetGlobal(name, value, strict);
        }

        if (index == OnWithObject)
        {
            // SetMutableBinding (9.1.1.2.5): a binding the unscopables lookup deleted is a ReferenceError in strict code.
            if (strict && !Operations.HasProperty(e.With!, name))
            {
                throw Operations.ReferenceError($"{name} is not defined");
            }

            return Operations.Set(e.With!, name, value, strict);
        }

        if (index == InExtra)
        {
            e.Extra![name] = value;
            return value;
        }

        var entry = e.Scope!.Names[name];
        if (entry.Lexical)
        {
            CheckInitialized(e.Slots[index], name);
        }

        if (entry.Const)
        {
            // A function expression's own name is immutable: sloppy code ignores the assignment.
            return entry.Lexical || strict ? throw Operations.TypeError("Assignment to constant variable.") : value;
        }

        e.Slots[index] = value;
        return value;
    }

    public static string LookupTypeOf(Env? env, string name) =>
        Find(env, name, out _) is null ? TypeOfGlobal(name) : Operations.TypeOf(LookupGet(env, name, false));

    public static bool LookupDelete(Env? env, string name)
    {
        var e = Find(env, name, out var index);
        return e is null ? DeleteGlobal(name)
            : index == OnWithObject ? Operations.Delete(e.With!, name, false)
            : index == InExtra && e.Extra!.Remove(name);
    }

    /// <summary>The function a called name refers to and the this value of the call (the with object it was found on).</summary>
    public static ValueTuple<object, object> LookupCallee(Env? env, string name)
    {
        var e = Find(env, name, out var index);
        return e is not null && index == OnWithObject ? (Operations.Get(e.With!, name), e.With!) : (LookupGet(env, name, false), Undefined.Value);
    }

    /// <summary>this of eval code: the nearest this binding of the caller, else the global object (an indirect eval).</summary>
    public static object LookupThis(Env? env)
    {
        for (var e = env; e is not null; e = e.Parent)
        {
            if (e.With is null && e.Scope is { } scope && scope.Names.TryGetValue("%this", out var entry) && entry.Index < e.Slots.Length)
            {
                return e.Slots[entry.Index];
            }
        }

        return R.GlobalObject;
    }

    /// <summary>The variable environment a sloppy eval declares its vars in: the nearest function's, or null for the global one.</summary>
    private static Env? VarEnvOf(Env? env)
    {
        for (var e = env; e is not null; e = e.Parent)
        {
            if (e.Scope is { VarScope: true })
            {
                return e;
            }
        }

        return null;
    }

    /// <summary>
    /// The vars (and functions) of sloppy eval code (EvalDeclarationInstantiation): a let, const or class of the same name
    /// between the eval and its variable environment is a SyntaxError; the new vars can be deleted.
    /// </summary>
    public static void EvalDeclareVars(Env? caller, string[] names, string[] functions)
    {
        var realm = R;
        var varEnv = VarEnvOf(caller);
        foreach (var name in names)
        {
            for (var e = caller; e is not null; e = e.Parent)
            {
                if (e.Scope is { } scope && scope.Names.TryGetValue(name, out var entry) && entry.Lexical)
                {
                    throw new JsThrow(realm.MakeError("SyntaxError", $"Identifier '{name}' has already been declared"));
                }

                if (e == varEnv)
                {
                    break;
                }
            }

            if (varEnv is null && realm.GlobalLexicals.ContainsKey(name))
            {
                throw new JsThrow(realm.MakeError("SyntaxError", $"Identifier '{name}' has already been declared"));
            }

            // CanDeclareGlobalFunction and CanDeclareGlobalVar: checked for all names before any is declared.
            if (varEnv is null && realm.GlobalObject.GetOwn(name) is var existing)
            {
                var function = functions.Contains(name);
                var cannot = existing is null
                    ? !realm.GlobalObject.Extensible
                    : function && (existing.Flags & PropertyFlags.Configurable) == 0
                        && (existing.IsAccessor || (existing.Flags & (PropertyFlags.Writable | PropertyFlags.Enumerable)) != (PropertyFlags.Writable | PropertyFlags.Enumerable));
                if (cannot)
                {
                    throw Operations.TypeError($"Cannot declare global {(function ? "function" : "variable")} {name}");
                }
            }
        }

        foreach (var name in names)
        {
            if (varEnv is null)
            {
                if (realm.GlobalObject.GetOwn(name) is null)
                {
                    realm.GlobalObject.DefineOwn(name, new PropertySlot(Undefined.Value, PropertyFlags.All));
                }
            }
            else if (!varEnv.Scope!.Names.ContainsKey(name))
            {
                (varEnv.Extra ??= new Dictionary<string, object>(StringComparer.Ordinal)).TryAdd(name, Undefined.Value);
            }
        }
    }

    public static void EvalDeclareFunction(Env? caller, string name, object function)
    {
        var varEnv = VarEnvOf(caller);
        if (varEnv is null)
        {
            var global = R.GlobalObject;
            var existing = global.GetOwn(name);
            if (existing is null || (existing.Flags & PropertyFlags.Configurable) != 0)
            {
                global.DefineOwn(name, new PropertySlot(function, PropertyFlags.All));
            }
            else
            {
                Operations.Set(global, name, function, false);
            }
        }
        else if (varEnv.Scope!.Names.TryGetValue(name, out var entry) && entry.Index < varEnv.Slots.Length)
        {
            varEnv.Slots[entry.Index] = function;
        }
        else
        {
            (varEnv.Extra ??= new Dictionary<string, object>(StringComparer.Ordinal))[name] = function;
        }
    }

    /// <summary>The globals of a sloppy script's block-level functions (B.3.2.2): undefined until their declaration is reached.</summary>
    public static void DeclareAnnexBGlobals(string[] names)
    {
        var realm = R;
        foreach (var name in names)
        {
            if (!realm.GlobalLexicals.ContainsKey(name) && realm.GlobalObject.GetOwn(name) is null && realm.GlobalObject.Extensible)
            {
                realm.GlobalObject.DefineOwn(name, new PropertySlot(Undefined.Value, PropertyFlags.Writable | PropertyFlags.Enumerable));
            }
        }
    }

    public static void AnnexBSetGlobal(string name, object value)
    {
        if (!R.GlobalLexicals.ContainsKey(name))
        {
            Operations.Set(R.GlobalObject, name, value, false);
        }
    }

    /// <summary><c>eval(...)</c> in code: a direct eval when the callee is the realm's eval function, else an ordinary call.</summary>
    public static object CallEval(object callee, object thisValue, object[] arguments, Env? env, bool strict, bool inParameters)
    {
        var realm = R;
        if (!ReferenceEquals(callee, realm.EvalFunction))
        {
            return Operations.Call(callee, thisValue, arguments, "eval");
        }

        if (arguments.Length == 0)
        {
            return Undefined.Value;
        }

        return arguments[0] is string text ? realm.RunEval(text, strict, env, inParameters) : arguments[0];
    }

    /// <summary>
    /// <see cref="CallEval"/> in tail position of strict code (#1587): a function other than the realm's eval is a proper tail
    /// call where it allows one; a direct eval never is.
    /// </summary>
    public static object TailCallEval(object callee, object thisValue, object[] arguments, Env? env, bool strict, bool inParameters) =>
        ReferenceEquals(callee, R.EvalFunction)
            ? CallEval(callee, thisValue, arguments, env, strict, inParameters)
            : TailCall(callee, thisValue, arguments, "eval");
}
