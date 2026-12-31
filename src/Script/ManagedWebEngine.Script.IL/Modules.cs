using ManagedWebEngine.Script.Parser;

namespace ManagedWebEngine.Script.IL;

/// <summary>
/// An imported binding (#1416): the slot of the exporting module's environment, read through on every access, so the
/// import sees the export's current value (a live binding) and its temporal dead zone.
/// </summary>
internal sealed class ImportBinding(Env env, int index)
{
    public readonly Env Env = env;
    public readonly int Index = index;
}

internal enum ModuleStatus
{
    Unlinked,
    Linking,
    Linked,
    Evaluating,
    EvaluatingAsync,
    Evaluated,
}

/// <summary>
/// A module request: the specifier, the <c>type</c> import attribute (null for JavaScript) and the phase of the import
/// (#1586: <c>import defer</c> links the module but evaluates it on first use, <c>import source</c> wants its source object).
/// </summary>
internal sealed record ModuleRequest(string Specifier, string? Type, ImportPhase Phase = ImportPhase.Evaluation);

internal sealed record ImportEntry(ModuleRequest Request, string? ImportName, string LocalName);

internal sealed record IndirectExport(string ExportName, ModuleRequest Request, string? ImportName);

/// <summary>
/// A resolved export: the module and its local binding, or null for the module's namespace (export * as ns; its deferred
/// namespace when <paramref name="Deferred"/>, a re-exported <c>import defer * as ns</c>), or
/// <see cref="ModuleRecord.SourceImport"/> for a re-exported source phase import.
/// </summary>
internal sealed record ResolvedBinding(ModuleRecord Module, string? BindingName, bool Deferred = false);

/// <summary>
/// A Cyclic Module Record (ECMAScript 2025, 16.2.1.6) of the own engine, or a JSON module (a synthetic module with one
/// export, default). Kept in the realm's module map by URL and type.
/// </summary>
internal sealed class ModuleRecord(Realm realm, string url)
{
    public static readonly ResolvedBinding Ambiguous = new(null!, "*ambiguous*");

    /// <summary>The import name of a source phase import (<c>import source x</c>, #1586).</summary>
    public const string SourceImport = "*source*";

    public Realm Realm { get; } = realm;

    public string Url { get; } = url;

    /// <summary>The lines before an inline module in its document, for the frames of Error.prototype.stack.</summary>
    public int LineOffset { get; init; }

    public ModuleCode? Code;
    public CompileScope Scope = null!;
    public Env Env = null!;

    public readonly List<ModuleRequest> Requests = [];
    public readonly Dictionary<ModuleRequest, ModuleRecord> Loaded = [];
    public readonly List<ImportEntry> Imports = [];
    public readonly List<(string ExportName, string LocalName)> LocalExports = [];
    public readonly List<IndirectExport> IndirectExports = [];
    public readonly List<ModuleRequest> StarExports = [];

    public ModuleStatus Status;
    public bool HasError;
    public object EvaluationError = Undefined.Value;
    public int DfsIndex;
    public int DfsAncestorIndex;
    public ModuleRecord? CycleRoot;
    public bool HasTopLevelAwait => Code?.Async is not null;
    public bool AsyncEvaluation;
    public long AsyncOrder;
    public int PendingAsyncDependencies;
    public readonly List<ModuleRecord> AsyncParents = [];
    public JsPromise? TopLevelPromise;

    /// <summary>Set while the graph below is being loaded, so a cycle is loaded once.</summary>
    public bool LoadStarted;

    private ModuleNamespace? _namespace;
    private JsObject? _meta;

    /// <summary>import.meta: url and resolve(specifier).</summary>
    public object GetMeta()
    {
        if (_meta is null)
        {
            var meta = new JsObject(null);
            meta.DefineOwn("url", new PropertySlot(Url, PropertyFlags.All));
            meta.DefineOwn("resolve", new PropertySlot(new NativeFunction(Realm, "resolve", 1, (_, a) =>
            {
                var specifier = Operations.ToString(a.Length > 0 ? a[0] : Undefined.Value);
                return Realm.Host.ResolveModule(specifier, Url)
                    ?? throw Operations.TypeError($"Failed to resolve module specifier \"{specifier}\" from {Url}");
            }), PropertyFlags.All));
            _meta = meta;
        }

        return _meta;
    }

    private ModuleNamespace? _deferredNamespace;

    public ModuleNamespace GetNamespace()
    {
        if (_namespace is null)
        {
            var names = GetExportedNames([])
                .Where(name => ResolveExport(name, []) is { } binding && !ReferenceEquals(binding, Ambiguous))
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .ToList();
            _namespace = new ModuleNamespace(this, names, deferred: false);
        }

        return _namespace;
    }

    /// <summary>
    /// The deferred namespace object of <c>import defer * as ns</c> (#1586): an object of its own, whose string keys
    /// (but <c>then</c>) evaluate the module on first use.
    /// </summary>
    public ModuleNamespace GetDeferredNamespace() =>
        _deferredNamespace ??= new ModuleNamespace(this, GetNamespace().Exports.Where(name => name != "then").ToList(), deferred: true);

    /// <summary>GetExportedNames (16.2.1.6.2).</summary>
    public List<string> GetExportedNames(HashSet<ModuleRecord> exportStarSet)
    {
        if (!exportStarSet.Add(this))
        {
            return [];
        }

        var names = new List<string>();
        names.AddRange(LocalExports.Select(e => e.ExportName));
        names.AddRange(IndirectExports.Select(e => e.ExportName));
        foreach (var request in StarExports)
        {
            foreach (var name in Loaded[request].GetExportedNames(exportStarSet))
            {
                if (name != "default" && !names.Contains(name))
                {
                    names.Add(name);
                }
            }
        }

        return names;
    }

    /// <summary>ResolveExport (16.2.1.6.3): the binding, null when not found, or <see cref="Ambiguous"/>.</summary>
    public ResolvedBinding? ResolveExport(string exportName, List<(ModuleRecord, string)> resolveSet)
    {
        foreach (var (module, name) in resolveSet)
        {
            if (ReferenceEquals(module, this) && name == exportName)
            {
                return null; // a circular import request
            }
        }

        resolveSet.Add((this, exportName));
        foreach (var (export, local) in LocalExports)
        {
            if (export == exportName)
            {
                return new ResolvedBinding(this, local);
            }
        }

        foreach (var indirect in IndirectExports)
        {
            if (indirect.ExportName == exportName)
            {
                var imported = Loaded[indirect.Request];
                return indirect.ImportName switch
                {
                    null => new ResolvedBinding(imported, null, indirect.Request.Phase == ImportPhase.Defer),
                    SourceImport => new ResolvedBinding(imported, SourceImport),
                    _ => imported.ResolveExport(indirect.ImportName, resolveSet),
                };
            }
        }

        if (exportName == "default")
        {
            return null;
        }

        ResolvedBinding? star = null;
        foreach (var request in StarExports)
        {
            var resolution = Loaded[request].ResolveExport(exportName, resolveSet);
            if (ReferenceEquals(resolution, Ambiguous))
            {
                return Ambiguous;
            }

            if (resolution is null)
            {
                continue;
            }

            if (star is null)
            {
                star = resolution;
            }
            else if (!ReferenceEquals(resolution.Module, star.Module) || resolution.BindingName != star.BindingName)
            {
                return Ambiguous;
            }
        }

        return star;
    }

    /// <summary>The error of a source phase import of a JavaScript module: it has no module source object (16.2.1.7).</summary>
    public static string SourceUnavailable(string specifier) =>
        $"Source phase import object is not available for requested module '{specifier}'";

    /// <summary>The current value of a resolved binding (for the namespace object).</summary>
    public static object ValueOf(ResolvedBinding binding, string name)
    {
        if (binding.BindingName is null)
        {
            return binding.Deferred ? binding.Module.GetDeferredNamespace() : binding.Module.GetNamespace();
        }

        if (binding.BindingName == SourceImport)
        {
            throw Operations.SyntaxError(SourceUnavailable(binding.Module.Url));
        }

        var module = binding.Module;
        return Runtime.Flat(Runtime.CheckInitialized(module.Env.Slots[module.Scope.Names[binding.BindingName].Index], name));
    }
}

/// <summary>
/// A module namespace exotic object (10.4.6): the module's exports, sorted, read live; null prototype, not extensible.
/// A deferred one (import defer, #1586) evaluates its module before any internal method on a string key other than
/// <c>then</c> (EnsureDeferredNamespaceEvaluation), and leaves <c>then</c> out, so awaiting it does not evaluate.
/// </summary>
internal sealed class ModuleNamespace : JsObject
{
    protected override bool IsExoticStorage => true;

    private readonly ModuleRecord _module;
    private readonly List<string> _exports;
    private readonly HashSet<string> _set;

    private readonly bool _deferred;

    public ModuleNamespace(ModuleRecord module, List<string> exports, bool deferred) : base(null)
    {
        _module = module;
        _deferred = deferred;
        _exports = exports;
        _set = new HashSet<string>(exports, StringComparer.Ordinal);
        Extensible = false;
        // An exotic object: Operations' fast paths hand over to the internal methods below, as at a proxy.
        IsProxy = true;
        SymbolProperties[JsSymbol.ToStringTag] = new PropertySlot(deferred ? "Deferred Module" : "Module", PropertyFlags.None);
    }

    /// <summary>The exported names, sorted.</summary>
    public IReadOnlyList<string> Exports => _exports;

    private object Value(string name) => ModuleRecord.ValueOf(_module.ResolveExport(name, [])!, name);

    /// <summary>A deferred namespace's module is evaluated before an internal method on a string key but <c>then</c>.</summary>
    private void Trigger(object key)
    {
        if (_deferred && key is string name && name != "then")
        {
            _module.Realm.EnsureDeferredEvaluation(_module);
        }
    }

    public override PropertySlot? GetOwn(string key)
    {
        Trigger(key);
        return _set.Contains(key) ? new PropertySlot(Value(key), PropertyFlags.Writable | PropertyFlags.Enumerable) : null;
    }

    public override PropertySlot? GetOwnKey(object key) => key is string name ? GetOwn(name) : OrdinaryGetOwnKey(key);

    public override IEnumerable<string> OwnKeys()
    {
        Trigger(string.Empty);
        return _exports;
    }

    public override List<object> OwnPropertyKeys()
    {
        Trigger(string.Empty);
        return [.. _exports, .. SymbolProperties.Keys];
    }

    public override void DefineOwn(string key, PropertySlot slot) => throw Operations.TypeError($"Cannot redefine property: {key}");

    public override void DefineOwnKey(object key, PropertySlot slot) => throw Operations.TypeError("Cannot redefine property of a module namespace");

    public override bool DeleteOwn(string key)
    {
        Trigger(key);
        return !_set.Contains(key);
    }

    public override bool DeleteOwnKey(object key) => key is string name ? DeleteOwn(name) : !SymbolProperties.ContainsKey((JsSymbol)key);

    public override bool Delete(object key) => DeleteOwnKey(key);

    public override JsObject? GetPrototypeOf() => null;

    public override bool SetPrototypeOf(JsObject? prototype) => prototype is null;

    public override bool IsExtensible() => false;

    public override bool PreventExtensions() => true;

    public override bool DefineOwnProperty(object key, PropertyDescriptor descriptor)
    {
        Trigger(key);
        if (key is not string name)
        {
            var current = OrdinaryGetOwnKey(key);
            if (current is null || descriptor.IsAccessor || descriptor.Configurable == true || descriptor.Writable == true
                || descriptor.Enumerable == true || (descriptor.HasValue && !Operations.SameValue(descriptor.Value, current.Value)))
            {
                return false;
            }

            return true;
        }

        if (!_set.Contains(name))
        {
            return false;
        }

        var value = Value(name);
        return descriptor.Configurable != true && descriptor.Enumerable != false && !descriptor.IsAccessor && descriptor.Writable != false
            && (!descriptor.HasValue || Operations.SameValue(descriptor.Value, value));
    }

    public override bool HasProperty(object key)
    {
        Trigger(key);
        return key is string name ? _set.Contains(name) : SymbolProperties.ContainsKey((JsSymbol)key);
    }

    public override object Get(object key, object receiver)
    {
        Trigger(key);
        return key is string name
            ? _set.Contains(name) ? Value(name) : Undefined.Value
            : OrdinaryGetOwnKey(key)?.Value ?? Undefined.Value;
    }

    public override bool Set(object key, object value, object receiver) => false;
}
