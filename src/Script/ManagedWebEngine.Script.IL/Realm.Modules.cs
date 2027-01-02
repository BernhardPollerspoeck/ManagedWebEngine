using System.Diagnostics;
using ManagedWebEngine.Script.Parser;

namespace ManagedWebEngine.Script.IL;

/// <summary>
/// ES modules of the own engine (#1416): the module map per realm (keyed by URL and type), loading through the host
/// (<see cref="IScriptHost.ResolveModule"/>, <see cref="IScriptHost.LoadModule"/>, each URL once per realm), linking and
/// evaluation as Cyclic Module Records with top-level await (ECMAScript 2025, 16.2.1.6), dynamic import() and JSON modules;
/// import defer and the source phase imports (#1586, the proposals as test262 tests them): a deferred import links its
/// module but evaluates only its asynchronous dependencies until the deferred namespace is used, and a source phase
/// import of a JavaScript module is a SyntaxError (a JavaScript module has no module source object).
/// </summary>
internal sealed partial class Realm
{
    private readonly Dictionary<(string Url, string? Type), ModuleRecord> _moduleMap = [];

    /// <summary>The load errors of the module map: a URL that failed is not fetched again.</summary>
    private readonly Dictionary<(string Url, string? Type), object> _moduleErrors = [];

    private long _asyncOrder;

    /// <summary>The URL of the running classic script: the referrer of an import() in it.</summary>
    private string? _scriptUrl;

    /// <summary>The URL of the running classic script (null between scripts): the script of the functions its top level makes.</summary>
    public string? RunningScriptUrl => _scriptUrl;

    private static ScriptError SyntaxErrorOf(SyntaxError syntax, ScriptSource source) =>
        new(ScriptErrorKind.Syntax, "SyntaxError: " + syntax.Message, null, source.Url, syntax.Position.Line + source.LineOffset,
            syntax.Position.Column + 1) { Name = "SyntaxError" };

    public ScriptResult EvaluateModule(ScriptSource source, bool inline = false)
    {
        ArgumentNullException.ThrowIfNull(source);
        ObjectDisposedException.ThrowIf(_disposed, this);
        // The entry module's parse and compile are part of its time (#1650), as a classic script's.
        var preparedAt = (Stopwatch.GetTimestamp(), CompileTime.Now());
        var previous = Operations.CurrentRealm;
        var outermost = !ReferenceEquals(previous, this);
        Operations.CurrentRealm = this;
        ModuleRecord root;
        try
        {
            var key = (source.Url, (string?)null);
            if (!inline && _moduleMap.TryGetValue(key, out var existing))
            {
                root = existing;
            }
            else
            {
                var parsed = CompileTime.Measure(() => JavaScriptParser.ParseModule(source.Text));
                if (parsed.Error is { } syntax)
                {
                    Operations.CurrentRealm = previous;
                    return outermost
                        ? NotRun(source.Url, preparedAt, SyntaxErrorOf(syntax, source))
                        : new ScriptResult(SyntaxErrorOf(syntax, source));
                }

                root = CreateModule(source.BaseUrl ?? source.Url, parsed.Program!, source.Text, source.LineOffset);
                if (!inline)
                {
                    _moduleMap[key] = root;
                }
            }
        }
        catch (JsThrow thrown)
        {
            var error = ErrorOf(thrown.Value, source.Url) with { Kind = ScriptErrorKind.Syntax };
            Operations.CurrentRealm = previous;
            return outermost ? NotRun(source.Url, preparedAt, error) : new ScriptResult(error);
        }
        finally
        {
            Operations.CurrentRealm = previous;
        }

        return Run(source.Url, preparedAt: preparedAt, body: () =>
        {
            LoadGraph(root);
            Link(root);
            var promise = EvaluateGraph(root);
            if (promise.State == PromiseState.Rejected)
            {
                promise.IsHandled = true;
                throw new JsThrow(promise.Result);
            }

            return Undefined.Value;
        });
    }

    // ----- Loading -----

    /// <summary>A module record from parsed source: its requests, imports and exports, its compiled code and environment.</summary>
    private ModuleRecord CreateModule(string url, Parser.Program program, string text, int lineOffset = 0)
    {
        var module = new ModuleRecord(this, url) { LineOffset = lineOffset };
        ModuleRequest Request(Literal source, IReadOnlyList<ImportAttribute> attributes, ImportPhase phase = ImportPhase.Evaluation)
        {
            string? type = null;
            foreach (var attribute in attributes)
            {
                var key = attribute.Key switch { Identifier id => id.Name, Literal literal => Convert.ToString(literal.Value) ?? string.Empty, _ => string.Empty };
                if (key != "type")
                {
                    throw Operations.SyntaxError($"Import attribute \"{key}\" is not supported");
                }

                type = Convert.ToString(attribute.Value.Value);
            }

            var request = new ModuleRequest((string)source.Value!, type, phase);
            if (!module.Requests.Contains(request))
            {
                module.Requests.Add(request);
            }

            return request;
        }

        static string NameOf(Parser.Expression name) => name is Identifier id ? id.Name : (string)((Literal)name).Value!;

        foreach (var statement in program.Body)
        {
            switch (statement)
            {
                case ImportDeclaration import:
                    var importRequest = Request(import.Source, import.Attributes, import.Phase);
                    foreach (var specifier in import.Specifiers)
                    {
                        module.Imports.Add(specifier switch
                        {
                            ImportDefaultSpecifier d => new ImportEntry(importRequest,
                                import.Phase == ImportPhase.Source ? ModuleRecord.SourceImport : "default", d.Local.Name),
                            ImportNamespaceSpecifier n => new ImportEntry(importRequest, null, n.Local.Name),
                            ImportSpecifier s => new ImportEntry(importRequest, NameOf(s.Imported), s.Local.Name),
                            _ => throw new NotSupportedSyntaxException(specifier.GetType().Name),
                        });
                    }

                    break;
                case ExportAllDeclaration all:
                    var allRequest = Request(all.Source, all.Attributes);
                    if (all.Exported is null)
                    {
                        module.StarExports.Add(allRequest);
                    }
                    else
                    {
                        module.IndirectExports.Add(new IndirectExport(NameOf(all.Exported), allRequest, null));
                    }

                    break;
                case ExportNamedDeclaration { Declaration: { } declaration }:
                    foreach (var name in DeclaredNames(declaration))
                    {
                        module.LocalExports.Add((name, name));
                    }

                    break;
                case ExportNamedDeclaration { Source: { } from } named:
                    var namedRequest = Request(from, named.Attributes);
                    foreach (var specifier in named.Specifiers)
                    {
                        module.IndirectExports.Add(new IndirectExport(NameOf(specifier.Exported), namedRequest, NameOf(specifier.Local)));
                    }

                    break;
                case ExportDefaultDeclaration exportDefault:
                    module.LocalExports.Add(("default", exportDefault.Declaration switch
                    {
                        FunctionDeclaration { Id: { } id } => id.Name,
                        ClassDeclaration { Id: { } id } => id.Name,
                        _ => Compiler.DefaultBinding,
                    }));
                    break;
            }
        }

        // Local exports of imported names become indirect exports (16.2.1.7.1, ParseModule step 10).
        foreach (var named in program.Body.OfType<ExportNamedDeclaration>().Where(n => n.Declaration is null && n.Source is null))
        {
            foreach (var specifier in named.Specifiers)
            {
                var local = NameOf(specifier.Local);
                var exported = NameOf(specifier.Exported);
                if (module.Imports.FirstOrDefault(i => i.LocalName == local) is { } import)
                {
                    // export { ns } of import * as ns re-exports the namespace itself, as export * as ns would.
                    module.IndirectExports.Add(new IndirectExport(exported, import.Request, import.ImportName));
                }
                else
                {
                    module.LocalExports.Add((exported, local));
                }
            }
        }

        try
        {
            // With a debugger the module gets sequence points, as a classic script (Debugger.cs).
            CompileScope? scope = null;
            module.Code = CompileTime.Measure(() => Compiler.CompileModule(program, text, module, out scope,
                DebugState?.Parsed(url, text, lineOffset, program)));
            module.Scope = scope!;
        }
        catch (NotSupportedSyntaxException notSupported)
        {
            throw Operations.SyntaxError(notSupported.Message);
        }

        module.Env = NewModuleEnv(module.Scope);
        return module;
    }

    private static Env NewModuleEnv(CompileScope scope)
    {
        var env = new Env(null, scope.Names.Count, scope);
        foreach (var (_, (index, lexical, _)) in scope.Names)
        {
            env.Slots[index] = lexical ? Hole.Value : Undefined.Value;
        }

        return env;
    }

    private static IEnumerable<string> DeclaredNames(Statement declaration) => declaration switch
    {
        VariableDeclaration variables => variables.Declarations.SelectMany(d => PatternNames(d.Id)),
        FunctionDeclaration { Id: { } id } => [id.Name],
        ClassDeclaration { Id: { } id } => [id.Name],
        _ => [],
    };

    private static IEnumerable<string> PatternNames(Node? pattern) => pattern switch
    {
        Identifier id => [id.Name],
        ArrayPattern array => array.Elements.SelectMany(e => PatternNames(e)),
        ObjectPattern obj => obj.Properties.SelectMany(p => p is Property property ? PatternNames(property.Value) : PatternNames(p)),
        AssignmentPattern assignment => PatternNames(assignment.Left),
        RestElement rest => PatternNames(rest.Argument),
        _ => [],
    };

    /// <summary>The module a request of <paramref name="referrer"/> names, from the map or fetched by the host once.</summary>
    private ModuleRecord LoadRequest(string specifier, string? type, string referrerUrl)
    {
        if (type is not null && type != "json")
        {
            throw Operations.TypeError($"\"{type}\" is not a valid module type.");
        }

        var url = Host.ResolveModule(specifier, referrerUrl)
            ?? throw Operations.TypeError($"Failed to resolve module specifier \"{specifier}\" from {referrerUrl}");
        var key = (url, type);
        if (_moduleMap.TryGetValue(key, out var existing))
        {
            return existing;
        }

        if (_moduleErrors.TryGetValue(key, out var error))
        {
            throw new JsThrow(error);
        }

        try
        {
            var source = Host.LoadModule(url) ?? throw Operations.TypeError($"Failed to fetch module {url}");
            ModuleRecord module;
            if (type == "json")
            {
                module = new ModuleRecord(this, url);
                var scope = new CompileScope(null, null);
                scope.Add("default", false, false);
                module.Scope = scope;
                module.Env = NewModuleEnv(scope);
                module.Env.Slots[0] = new JsonReader(this, source.Text).ReadDocument();
                module.LocalExports.Add(("default", "default"));
                module.Status = ModuleStatus.Evaluated;
            }
            else
            {
                var parsed = CompileTime.Measure(() => JavaScriptParser.ParseModule(source.Text));
                if (parsed.Error is { } syntax)
                {
                    throw Operations.SyntaxError($"{syntax.Message} ({url}:{syntax.Position.Line})");
                }

                module = CreateModule(source.BaseUrl ?? url, parsed.Program!, source.Text);
            }

            _moduleMap[key] = module;
            return module;
        }
        catch (JsThrow thrown)
        {
            _moduleErrors[key] = thrown.Value;
            throw;
        }
    }

    /// <summary>Loads every module the graph below <paramref name="module"/> requests (LoadRequestedModules).</summary>
    private void LoadGraph(ModuleRecord module)
    {
        if (module.LoadStarted)
        {
            return;
        }

        module.LoadStarted = true;
        try
        {
            foreach (var request in module.Requests)
            {
                if (!module.Loaded.ContainsKey(request))
                {
                    module.Loaded[request] = LoadRequest(request.Specifier, request.Type, module.Url);
                }

                LoadGraph(module.Loaded[request]);
            }
        }
        catch
        {
            module.LoadStarted = false;
            throw;
        }
    }

    // ----- Linking -----

    private void Link(ModuleRecord module)
    {
        var stack = new List<ModuleRecord>();
        try
        {
            InnerModuleLinking(module, stack, 0);
        }
        catch (JsThrow)
        {
            foreach (var m in stack)
            {
                m.Status = ModuleStatus.Unlinked;
            }

            throw;
        }
    }

    private int InnerModuleLinking(ModuleRecord module, List<ModuleRecord> stack, int index)
    {
        if (module.Status is not ModuleStatus.Unlinked)
        {
            return index;
        }

        module.Status = ModuleStatus.Linking;
        module.DfsIndex = module.DfsAncestorIndex = index++;
        stack.Add(module);
        foreach (var request in module.Requests)
        {
            var required = module.Loaded[request];
            index = InnerModuleLinking(required, stack, index);
            if (required.Status == ModuleStatus.Linking)
            {
                module.DfsAncestorIndex = Math.Min(module.DfsAncestorIndex, required.DfsAncestorIndex);
            }
        }

        InitializeEnvironment(module);
        if (module.DfsAncestorIndex == module.DfsIndex)
        {
            while (true)
            {
                var done = stack[^1];
                stack.RemoveAt(stack.Count - 1);
                done.Status = ModuleStatus.Linked;
                if (ReferenceEquals(done, module))
                {
                    break;
                }
            }
        }

        return index;
    }

    /// <summary>InitializeEnvironment (16.2.1.7.3.1): checks the indirect exports, binds the imports, instantiates the functions.</summary>
    private void InitializeEnvironment(ModuleRecord module)
    {
        foreach (var indirect in module.IndirectExports)
        {
            var resolution = module.ResolveExport(indirect.ExportName, []);
            if (resolution is null || ReferenceEquals(resolution, ModuleRecord.Ambiguous))
            {
                throw Operations.SyntaxError(resolution is null
                    ? $"The requested module '{indirect.Request.Specifier}' does not provide an export named '{indirect.ImportName}'"
                    : $"The requested module '{indirect.Request.Specifier}' contains conflicting star exports for name '{indirect.ImportName}'");
            }
        }

        foreach (var import in module.Imports)
        {
            var imported = module.Loaded[import.Request];
            var slot = module.Scope.Names[import.LocalName].Index;
            if (import.ImportName is null)
            {
                module.Env.Slots[slot] = import.Request.Phase == ImportPhase.Defer ? imported.GetDeferredNamespace() : imported.GetNamespace();
                continue;
            }

            if (import.ImportName == ModuleRecord.SourceImport)
            {
                throw Operations.SyntaxError(ModuleRecord.SourceUnavailable(import.Request.Specifier));
            }

            var resolution = imported.ResolveExport(import.ImportName, []);
            if (resolution is null || ReferenceEquals(resolution, ModuleRecord.Ambiguous))
            {
                throw Operations.SyntaxError(resolution is null
                    ? $"The requested module '{import.Request.Specifier}' does not provide an export named '{import.ImportName}'"
                    : $"The requested module '{import.Request.Specifier}' contains conflicting star exports for name '{import.ImportName}'");
            }

            if (resolution.BindingName == ModuleRecord.SourceImport)
            {
                throw Operations.SyntaxError(ModuleRecord.SourceUnavailable(import.Request.Specifier));
            }

            module.Env.Slots[slot] = resolution.BindingName is null
                ? resolution.Deferred ? resolution.Module.GetDeferredNamespace() : resolution.Module.GetNamespace()
                : new ImportBinding(resolution.Module.Env, resolution.Module.Scope.Names[resolution.BindingName].Index);
        }

        if (module.Code is { } code)
        {
            // The module's functions are made here: in a frame of the module, so they know their origin (Realm.Frames.cs).
            EnterCall(null, new ScriptOrigin(module.Url, module.LineOffset));
            try
            {
                if (code.Sync is { } sync)
                {
                    sync(null, Undefined.Value, [module.Env, true], Undefined.Value);
                }
                else
                {
                    code.Async!(null, Undefined.Value, [module.Env, true], Undefined.Value, new Coroutine());
                }
            }
            finally
            {
                ExitCall();
            }
        }
    }

    // ----- Evaluation -----

    /// <summary>Evaluate (16.2.1.6.3): the promise of the graph's evaluation (settled at once unless the graph is async).</summary>
    private JsPromise EvaluateGraph(ModuleRecord module)
    {
        if (module.Status is ModuleStatus.EvaluatingAsync or ModuleStatus.Evaluated && module.CycleRoot is { } root)
        {
            module = root;
        }

        if (module.TopLevelPromise is { } existing)
        {
            return existing;
        }

        var promise = new JsPromise(PromisePrototype);
        module.TopLevelPromise = promise;
        var stack = new List<ModuleRecord>();
        try
        {
            InnerModuleEvaluation(module, stack, 0);
            if (!module.AsyncEvaluation)
            {
                ResolvePromise(promise, Undefined.Value);
            }
        }
        catch (JsThrow thrown)
        {
            foreach (var m in stack)
            {
                m.Status = ModuleStatus.Evaluated;
                m.HasError = true;
                m.EvaluationError = thrown.Value;
            }

            RejectPromise(promise, thrown.Value);
        }

        return promise;
    }

    private int InnerModuleEvaluation(ModuleRecord module, List<ModuleRecord> stack, int index)
    {
        if (module.Status is ModuleStatus.EvaluatingAsync or ModuleStatus.Evaluated)
        {
            return module.HasError ? throw new JsThrow(module.EvaluationError) : index;
        }

        if (module.Status == ModuleStatus.Evaluating)
        {
            return index;
        }

        module.Status = ModuleStatus.Evaluating;
        module.DfsIndex = module.DfsAncestorIndex = index++;
        module.PendingAsyncDependencies = 0;
        stack.Add(module);
        // A deferred import evaluates only the asynchronous modules below it now; a source phase import evaluates nothing.
        var evaluationList = new List<ModuleRecord>();
        foreach (var request in module.Requests)
        {
            var requested = module.Loaded[request];
            var modules = request.Phase switch
            {
                ImportPhase.Defer => GatherAsynchronousTransitiveDependencies(requested, [], []),
                ImportPhase.Source => [],
                _ => [requested],
            };
            foreach (var m in modules.Where(m => !evaluationList.Contains(m)))
            {
                evaluationList.Add(m);
            }
        }

        foreach (var evaluated in evaluationList)
        {
            var required = evaluated;
            index = InnerModuleEvaluation(required, stack, index);
            if (required.Status == ModuleStatus.Evaluating)
            {
                module.DfsAncestorIndex = Math.Min(module.DfsAncestorIndex, required.DfsAncestorIndex);
            }
            else
            {
                required = required.CycleRoot ?? required;
                if (required.HasError)
                {
                    throw new JsThrow(required.EvaluationError);
                }
            }

            if (required.AsyncEvaluation)
            {
                module.PendingAsyncDependencies++;
                required.AsyncParents.Add(module);
            }
        }

        if (module.PendingAsyncDependencies > 0 || module.HasTopLevelAwait)
        {
            module.AsyncEvaluation = true;
            module.AsyncOrder = ++_asyncOrder;
            if (module.PendingAsyncDependencies == 0)
            {
                ExecuteAsyncModule(module);
            }
        }
        else
        {
            ExecuteModule(module);
        }

        if (module.DfsAncestorIndex == module.DfsIndex)
        {
            while (true)
            {
                var done = stack[^1];
                stack.RemoveAt(stack.Count - 1);
                done.Status = done.AsyncEvaluation ? ModuleStatus.EvaluatingAsync : ModuleStatus.Evaluated;
                done.CycleRoot = module;
                if (ReferenceEquals(done, module))
                {
                    break;
                }
            }
        }

        return index;
    }

    /// <summary>
    /// GatherAsynchronousTransitiveDependencies (import defer): the modules with top-level await below a deferred import,
    /// which are evaluated at once; the search stops at them and at modules that are evaluating or evaluated. A module
    /// evaluated in a cycle whose root still awaits counts as that root, so the importer waits for it.
    /// </summary>
    private static List<ModuleRecord> GatherAsynchronousTransitiveDependencies(ModuleRecord module, HashSet<ModuleRecord> seen,
        List<ModuleRecord> result)
    {
        if (!seen.Add(module) || module.Status == ModuleStatus.Evaluating || module.Code is null)
        {
            return result;
        }

        var done = module.Status is ModuleStatus.EvaluatingAsync or ModuleStatus.Evaluated;
        var root = module.CycleRoot ?? module;
        var awaiting = done ? root.Status == ModuleStatus.EvaluatingAsync ? root : null : module.HasTopLevelAwait ? module : null;
        if (awaiting is not null && !result.Contains(awaiting))
        {
            result.Add(awaiting);
        }

        if (done || awaiting is not null)
        {
            return result;
        }

        foreach (var request in module.Requests)
        {
            GatherAsynchronousTransitiveDependencies(module.Loaded[request], seen, result);
        }

        return result;
    }

    /// <summary>
    /// ReadyForSyncExecution (import defer): the module and every module below it are evaluated already, or can be
    /// evaluated now without top-level await and without one of them evaluating.
    /// </summary>
    private static bool ReadyForSyncExecution(ModuleRecord module, HashSet<ModuleRecord> seen)
    {
        if (!seen.Add(module) || module.Status == ModuleStatus.Evaluated)
        {
            return true;
        }

        if (module.Status is ModuleStatus.Evaluating or ModuleStatus.EvaluatingAsync || module.HasTopLevelAwait)
        {
            return false;
        }

        return module.Requests.All(request => ReadyForSyncExecution(module.Loaded[request], seen));
    }

    /// <summary>
    /// EnsureDeferredNamespaceEvaluation (import defer): evaluates the module of a deferred namespace synchronously on its
    /// first use; a TypeError while it or a module below it evaluates or awaits, its evaluation error otherwise.
    /// </summary>
    public void EnsureDeferredEvaluation(ModuleRecord module)
    {
        if (module.Status == ModuleStatus.Evaluated && !module.HasError)
        {
            return;
        }

        if (!ReadyForSyncExecution(module, []))
        {
            throw Operations.TypeError($"Cannot evaluate the deferred module {module.Url} while it or a module it imports is evaluating");
        }

        var promise = EvaluateGraph(module);
        if (promise.State == PromiseState.Rejected)
        {
            promise.IsHandled = true;
            throw new JsThrow(promise.Result);
        }
    }

    private void ExecuteModule(ModuleRecord module)
    {
        if (module.Code?.Sync is { } code)
        {
            EnterCall(null, new ScriptOrigin(module.Url, module.LineOffset));
            DebugState?.Enter(null, Undefined.Value);
            try
            {
                code(null, Undefined.Value, [module.Env], Undefined.Value);
            }
            finally
            {
                DebugState?.Exit();
                ExitCall();
            }
        }
    }

    private void ExecuteAsyncModule(ModuleRecord module)
    {
        var promise = new JsPromise(PromisePrototype);
        new ModuleRun(this, module, promise).Step();
        PerformPromiseThen(promise, _ => AsyncModuleExecutionFulfilled(module), error => AsyncModuleExecutionRejected(module, error));
    }

    private void AsyncModuleExecutionFulfilled(ModuleRecord module)
    {
        if (module.Status == ModuleStatus.Evaluated)
        {
            return;
        }

        module.AsyncEvaluation = false;
        module.Status = ModuleStatus.Evaluated;
        if (module.TopLevelPromise is { } top)
        {
            ResolvePromise(top, Undefined.Value);
        }

        var execList = new List<ModuleRecord>();
        GatherAvailableAncestors(module, execList);
        foreach (var m in execList.OrderBy(m => m.AsyncOrder))
        {
            if (m.HasError)
            {
                continue;
            }

            if (m.HasTopLevelAwait)
            {
                ExecuteAsyncModule(m);
                continue;
            }

            try
            {
                ExecuteModule(m);
            }
            catch (JsThrow thrown)
            {
                AsyncModuleExecutionRejected(m, thrown.Value);
                continue;
            }

            m.AsyncEvaluation = false;
            m.Status = ModuleStatus.Evaluated;
            if (m.TopLevelPromise is { } parentTop)
            {
                ResolvePromise(parentTop, Undefined.Value);
            }
        }
    }

    private static void GatherAvailableAncestors(ModuleRecord module, List<ModuleRecord> execList)
    {
        foreach (var m in module.AsyncParents)
        {
            if (!execList.Contains(m) && !(m.CycleRoot ?? m).HasError)
            {
                m.PendingAsyncDependencies--;
                if (m.PendingAsyncDependencies == 0)
                {
                    execList.Add(m);
                    if (!m.HasTopLevelAwait)
                    {
                        GatherAvailableAncestors(m, execList);
                    }
                }
            }
        }
    }

    private void AsyncModuleExecutionRejected(ModuleRecord module, object error)
    {
        if (module.Status == ModuleStatus.Evaluated)
        {
            return;
        }

        module.HasError = true;
        module.EvaluationError = error;
        module.Status = ModuleStatus.Evaluated;
        module.AsyncEvaluation = false;
        if (module.TopLevelPromise is { } top)
        {
            RejectPromise(top, error);
        }

        foreach (var m in module.AsyncParents)
        {
            AsyncModuleExecutionRejected(m, error);
        }
    }

    // ----- import() -----

    /// <summary>
    /// import(specifier, options) (13.3.10.1): a promise of the module's namespace; loads, links and evaluates the graph in
    /// this job (the host fetches synchronously), so an error anywhere rejects the promise.
    /// </summary>
    public object DynamicImport(object specifier, object options, ModuleRecord? referrer, string? functionScriptUrl = null,
        ImportPhase phase = ImportPhase.Evaluation)
    {
        var promise = new JsPromise(PromisePrototype);
        try
        {
            var text = Operations.ToString(specifier);
            string? type = null;
            if (options is not Undefined)
            {
                if (options is not JsObject optionsObject)
                {
                    throw Operations.TypeError("The second argument of import() must be an object");
                }

                var attributes = Operations.Get(optionsObject, "with");
                if (attributes is not Undefined)
                {
                    if (attributes is not JsObject attributesObject)
                    {
                        throw Operations.TypeError("The 'with' option of import() must be an object");
                    }

                    foreach (var key in attributesObject.OwnKeys().ToList())
                    {
                        if (attributesObject.GetOwn(key) is not { } slot || (slot.Flags & PropertyFlags.Enumerable) == 0)
                        {
                            continue;
                        }

                        if (Operations.Get(attributesObject, key) is not string value)
                        {
                            throw Operations.TypeError($"The import attribute '{key}' must be a string");
                        }

                        if (key != "type")
                        {
                            throw Operations.TypeError($"Import attribute \"{key}\" is not supported");
                        }

                        type = value;
                    }
                }
            }

            // The host's loading completes in a later job (HostLoadImportedModule), never inside the evaluation that asked.
            // A function's own script first: an import() in a callback runs after its script's evaluation ended (#1571).
            var referrerUrl = referrer?.Url ?? functionScriptUrl ?? _scriptUrl ?? _options.DocumentUrl;
            PerformPromiseThen(PromiseResolveIntrinsic(Undefined.Value), _ =>
            {
                try
                {
                    var module = LoadRequest(text, type, referrerUrl);
                    if (phase == ImportPhase.Source)
                    {
                        // import.source(): only a module with a module source object (none of JavaScript and JSON) resolves.
                        throw Operations.SyntaxError(ModuleRecord.SourceUnavailable(text));
                    }

                    LoadGraph(module);
                    Link(module);
                    if (phase == ImportPhase.Defer)
                    {
                        // import.defer(): the asynchronous modules below it are evaluated, the module itself on first use.
                        var pending = GatherAsynchronousTransitiveDependencies(module, [], []);
                        var remaining = pending.Count;
                        if (remaining == 0)
                        {
                            ResolvePromise(promise, module.GetDeferredNamespace());
                        }

                        foreach (var dependency in pending)
                        {
                            // The first rejection settles the promise; later results of the other modules leave it as it is.
                            PerformPromiseThen(EvaluateGraph(dependency), _ =>
                            {
                                if (--remaining == 0 && promise.State == PromiseState.Pending)
                                {
                                    ResolvePromise(promise, module.GetDeferredNamespace());
                                }
                            }, error =>
                            {
                                if (promise.State == PromiseState.Pending)
                                {
                                    RejectPromise(promise, error);
                                }
                            });
                        }

                        return;
                    }

                    var evaluation = EvaluateGraph(module);
                    PerformPromiseThen(evaluation, _ => ResolvePromise(promise, module.GetNamespace()), error => RejectPromise(promise, error));
                }
                catch (JsThrow thrown)
                {
                    RejectPromise(promise, thrown.Value);
                }
            }, _ => { });
        }
        catch (JsThrow thrown)
        {
            RejectPromise(promise, thrown.Value);
        }

        return promise;
    }

    /// <summary>The run of a module body with top-level await, as an async function's (Coroutine.cs AsyncFunctionRun).</summary>
    private sealed class ModuleRun(Realm realm, ModuleRecord module, JsPromise promise) : Coroutine
    {
        public void Step()
        {
            while (true)
            {
                object result;
                Suspending = false;
                realm.EnterCall(null, new ScriptOrigin(module.Url, module.LineOffset));
                realm.DebugState?.Enter(null, Undefined.Value);
                try
                {
                    result = module.Code!.Async!(null, Undefined.Value, [module.Env], Undefined.Value, this);
                }
                catch (JsThrow thrown)
                {
                    realm.RejectPromise(promise, thrown.Value);
                    return;
                }
                finally
                {
                    realm.DebugState?.Exit();
                    realm.ExitCall();
                }

                if (!ReferenceEquals(result, Suspended))
                {
                    realm.ResolvePromise(promise, Undefined.Value);
                    return;
                }

                JsPromise awaited;
                try
                {
                    awaited = realm.PromiseResolveIntrinsic(SuspendValue);
                }
                catch (JsThrow thrown)
                {
                    SetResume(thrown.Value, throws: true);
                    continue;
                }

                realm.PerformPromiseThen(awaited, v =>
                {
                    SetResume(v, throws: false);
                    Step();
                }, e =>
                {
                    SetResume(e, throws: true);
                    Step();
                });
                return;
            }
        }
    }
}
