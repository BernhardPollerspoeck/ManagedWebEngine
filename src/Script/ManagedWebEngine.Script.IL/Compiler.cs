using System.Linq.Expressions;
using System.Reflection;
using ManagedWebEngine.Script.Parser;
using E = System.Linq.Expressions.Expression;
using JsExpression = ManagedWebEngine.Script.Parser.Expression;
using MemberExpression = ManagedWebEngine.Script.Parser.MemberExpression;
using UnaryExpression = ManagedWebEngine.Script.Parser.UnaryExpression;
using BinaryExpression = ManagedWebEngine.Script.Parser.BinaryExpression;
using ConditionalExpression = ManagedWebEngine.Script.Parser.ConditionalExpression;
using NewExpression = ManagedWebEngine.Script.Parser.NewExpression;

namespace ManagedWebEngine.Script.IL;

/// <summary>Syntax the skeleton does not compile yet: reported as a SyntaxError "... is not supported yet".</summary>
internal sealed class NotSupportedSyntaxException(string what) : Exception($"{what} is not supported yet");

/// <summary>A compile-time scope: the slots of a runtime <see cref="Env"/> (or the global scope, which has none).</summary>
internal sealed class CompileScope(CompileScope? parent, FunctionContext? function)
{
    public CompileScope? Parent { get; } = parent;

    public FunctionContext? Function { get; } = function;

    public Dictionary<string, (int Index, bool Lexical, bool Const)> Names { get; } = new(StringComparer.Ordinal);

    public ParameterExpression? EnvVar { get; set; }

    /// <summary>The scope of a derived constructor: its this binding is in its TDZ until <c>super(...)</c>.</summary>
    public bool DerivedThis { get; set; }

    /// <summary>Names can appear here at run time (a with object, vars of a sloppy direct eval, the caller of eval code): names not found before it are resolved at run time.</summary>
    public bool Dynamic { get; init; }

    /// <summary>The root of eval code: <c>this</c> too comes from the caller's environments.</summary>
    public bool EvalBoundary { get; init; }

    /// <summary>A function's (or strict eval code's) own variable environment, where a sloppy direct eval declares its vars.</summary>
    public bool VarScope { get; init; }

    /// <summary>The module of a module's top-level scope (#1416): import.meta and the referrer of import().</summary>
    public ModuleRecord? Module { get; init; }

    public int Add(string name, bool lexical, bool isConst)
    {
        if (Names.TryGetValue(name, out var existing))
        {
            return existing.Index;
        }

        var index = Names.Count;
        Names[name] = (index, lexical, isConst);
        return index;
    }
}

/// <summary>The function being compiled: its parameters and the jump targets of its statements.</summary>
internal sealed class FunctionContext(bool strict)
{
    public bool Strict { get; } = strict;

    public ParameterExpression Callee { get; } = E.Parameter(typeof(ScriptFunctionObject), "callee");

    public ParameterExpression This { get; } = E.Parameter(typeof(object), "thisValue");

    public ParameterExpression Arguments { get; } = E.Parameter(typeof(object[]), "arguments");

    public ParameterExpression NewTarget { get; } = E.Parameter(typeof(object), "newTarget");

    public LabelTarget Return { get; } = E.Label(typeof(object), "return");

    /// <summary>The function is an async generator: its yields await their operand (#1414).</summary>
    public bool AsyncGenerator { get; init; }

    /// <summary>
    /// Its calls in tail position are proper tail calls (#1587): strict code of a function that is no async function, generator
    /// or class constructor (whose result the construct checks in its own code).
    /// </summary>
    public bool TailCalls { get; init; }

    public List<JumpEntry> Jumps { get; } = [];

    /// <summary>The body has a loop of its own (not of a nested function): it is compiled on its first call (#1650).</summary>
    public bool HasLoop { get; set; }

    public List<ParameterExpression> Locals { get; } = [];

    /// <summary>The try statements with a finally block (and the finally blocks) the code being compiled is inside, innermost last.</summary>
    public List<FinallyFrame> Finally { get; } = [];

    /// <summary>The code resolves a name at run time (the dynamic mode of direct eval and with).</summary>
    public bool UsesDynamicLookups { get; set; }
}

internal sealed record JumpEntry(IReadOnlyList<string> Labels, LabelTarget Break, LabelTarget? Continue, bool Breakable);

/// <summary>
/// The compiler: the own parser's AST to expression trees, which the runtime compiles to IL in collectible dynamic
/// methods. Each script is compiled at once (interpreted without a loop of its own); each function is interpreted on its first call and compiled on its second (#1650).
/// </summary>
internal sealed partial class Compiler
{
    private readonly FunctionContext _fn;
    private readonly string? _source;
    private CompileScope _scope;
    private IReadOnlyList<string> _pendingLabels = [];

    // With a debugger (Debugger.cs): the script whose sequence points this code gets. Null without a debugger: then the code
    // has no debug checks.
    private DebugScript? _debug;

    // How many try blocks with a catch clause of this function enclose the code being compiled: the debugger's points there
    // know they are caught, and a return there is no tail call (#1587).
    private int _tryDepth;

    // How many for-of loops of this function enclose the code being compiled: their iterator is closed after a return.
    private int _forOfDepth;

    private Compiler(FunctionContext fn, CompileScope scope, string? source)
    {
        _fn = fn;
        _scope = scope;
        _source = source;
    }

    private static MethodInfo Op(string name) => typeof(Operations).GetMethod(name, BindingFlags.Public | BindingFlags.Static)
        ?? throw new MissingMethodException(nameof(Operations), name);

    private static MethodInfo Rt(string name) => typeof(Runtime).GetMethod(name, BindingFlags.Public | BindingFlags.Static)
        ?? throw new MissingMethodException(nameof(Runtime), name);

    private static readonly ConstantExpression UndefinedConstant = E.Constant(Undefined.Value, typeof(object));
    private static readonly FieldInfo SlotsField = typeof(Env).GetField(nameof(Env.Slots))!;
    private static readonly FieldInfo ParentField = typeof(Env).GetField(nameof(Env.Parent))!;

    private static readonly MethodInfo CacheGet = typeof(PropertyCache).GetMethod(nameof(PropertyCache.Get))!;
    private static readonly MethodInfo CacheSet = typeof(PropertyCache).GetMethod(nameof(PropertyCache.Set))!;
    private static readonly MethodInfo CacheCall = typeof(PropertyCache).GetMethod(nameof(PropertyCache.Call))!;
    private static readonly MethodInfo CacheTailCall = typeof(PropertyCache).GetMethod(nameof(PropertyCache.TailCall))!;

    private static readonly E TrueValue = E.Field(null, typeof(Operations).GetField(nameof(Operations.True))!);
    private static readonly E FalseValue = E.Field(null, typeof(Operations).GetField(nameof(Operations.False))!);

    /// <summary>A CLR value as a JS value: booleans as the two shared boxes, so comparisons allocate nothing (#1419).</summary>
    private static E Box(E value) => value.Type == typeof(object) ? value
        : value.Type == typeof(bool) ? E.Condition(value, TrueValue, FalseValue, typeof(object))
        : E.Convert(value, typeof(object));

    // ----- Entry points -----

    /// <summary>Compiles a script: the global declarations, then its statements.</summary>
    public static FunctionCode CompileProgram(Parser.Program program, string? source = null, DebugScript? debug = null)
    {
        var fn = new FunctionContext(program.Strict);
        var global = new CompileScope(null, null);
        var scope = new CompileScope(global, fn);
        scope.Add("%this", false, false);
        var compiler = new Compiler(fn, scope, source) { _debug = debug };
        var env = E.Variable(typeof(Env), "scriptEnv");
        scope.EnvVar = env;
        var body = new List<E>
        {
            E.Assign(env, NewEnv(E.Constant(null, typeof(Env)), 1, scope)),
            E.Assign(E.ArrayAccess(E.Field(env, SlotsField), E.Constant(0)), fn.This),
        };
        var lexical = program.Scope.Declarations.Where(d => d.Lexical).Select(d => d.Name).ToArray();
        var constants = program.Scope.Declarations.Where(d => d.Lexical && d.Kind == DeclarationKind.Const).Select(d => d.Name).ToArray();
        var vars = program.Scope.VarNames.ToArray();
        body.Add(E.Call(Rt(nameof(Runtime.DeclareGlobals)), E.Constant(lexical), E.Constant(constants), E.Constant(vars),
            E.Constant(Array.Empty<string>()), E.Constant(false)));
        if (!program.Strict)
        {
            body.Add(compiler.DeclareAnnexBGlobals(scope, program));
        }

        foreach (var function in program.Body.OfType<FunctionDeclaration>())
        {
            body.Add(E.Call(Rt(nameof(Runtime.DeclareGlobalFunction)), E.Constant(function.Id!.Name), compiler.MakeFunction(function, function.Id.Name),
                E.Constant(false)));
        }

        foreach (var statement in program.Body)
        {
            body.Add(compiler.Statement(statement));
        }

        body.Add(E.Label(fn.Return, UndefinedConstant));
        var block = E.Block(typeof(object), [env, .. fn.Locals], body);
        // A script's body runs once: without a loop of its own it is interpreted rather than compiled to machine code (#1650);
        // its functions are compiled on their second call.
        var lambda = E.Lambda<FunctionCode>(block, "script", [fn.Callee, fn.This, fn.Arguments, fn.NewTarget]);
        if (!fn.HasLoop && debug is null)
        {
            try
            {
                return lambda.Compile(preferInterpretation: true);
            }
            catch (Exception exception) when (exception is NotSupportedException or InvalidOperationException)
            {
                // The compiler takes a tree the interpreter refuses.
            }
        }

        return lambda.Compile();
    }

    /// <summary>
    /// The function the Function constructor makes: <paramref name="node"/> parsed from <paramref name="source"/>, closing
    /// over the global scope only.
    /// </summary>
    public static FunctionTemplate DynamicFunction(FunctionExpression node, string source, DebugScript? debug = null) =>
        new(node, new CompileScope(null, null), FunctionKind.Normal, "anonymous", source) { Debug = debug };

    /// <summary>
    /// A function body's expression tree (built lazily, on its first call) and whether it has a loop of its own; the template
    /// interprets or compiles it (#1650).
    /// </summary>
    public static (Expression<FunctionCode> Tree, bool HasLoop) FunctionTree(FunctionTemplate template, CompileScope? outer)
    {
        var (block, fn) = FunctionBody(template, outer);
        return (E.Lambda<FunctionCode>(block, template.Name.Length > 0 ? template.Name : "anonymous", [fn.Callee, fn.This, fn.Arguments, fn.NewTarget]),
            fn.HasLoop);
    }

    /// <summary>Compiles an async function's body as a resumable state machine (Compiler.Async.cs), lazily on its first call.</summary>
    public static ResumableCode CompileResumable(FunctionTemplate template, CompileScope? outer)
    {
        var (block, fn) = FunctionBody(template, outer);
        var coroutine = E.Parameter(typeof(Coroutine), "coroutine");
        var machine = ResumableLowering.Lower(block, coroutine, fn.Return, [fn.Callee, fn.This, fn.Arguments, fn.NewTarget]);
        return E.Lambda<ResumableCode>(machine, template.Name.Length > 0 ? template.Name : "anonymous",
            [fn.Callee, fn.This, fn.Arguments, fn.NewTarget, coroutine]).Compile();
    }

    private static (E Block, FunctionContext Fn) FunctionBody(FunctionTemplate template, CompileScope? outer)
    {
        var node = template.Node;
        var fn = new FunctionContext(node.Strict)
        {
            AsyncGenerator = template.IsAsyncGenerator,
            TailCalls = node.Strict && !template.IsAsync && !template.IsGenerator && !template.IsFieldInitializer
                && template.Kind is not (FunctionKind.BaseConstructor or FunctionKind.DerivedConstructor),
        };
        // A sloppy function with a direct eval: the eval may declare vars in it, so names not found are resolved at run time.
        var scope = new CompileScope(outer, fn) { VarScope = true, Dynamic = !node.Strict && node.Scope.HasDirectEval };
        var compiler = new Compiler(fn, scope, template.Source) { _debug = template.Debug };
        var env = E.Variable(typeof(Env), "functionEnv");
        scope.EnvVar = env;
        if (template.Kind != FunctionKind.Arrow)
        {
            // The function's own this, the function itself ([[HomeObject]] for super, the class for super(...)) and new.target.
            scope.Add("%this", false, false);
            scope.Add("%callee", false, false);
            scope.Add("%newtarget", false, false);
            scope.DerivedThis = template.Kind == FunctionKind.DerivedConstructor;
        }

        // A parameter list with defaults, patterns or a rest parameter initializes its names in order, each in its temporal
        // dead zone until then (`function f(a = b, b) {}` throws a ReferenceError); a simple list needs no check.
        var parameterNames = node.Scope.ParameterNames.ToList();
        var simpleParameters = node.Params.All(p => p is Identifier);
        foreach (var name in parameterNames)
        {
            scope.Add(name, !simpleParameters, false);
        }

        var usesArguments = template.Kind != FunctionKind.Arrow && (node.Scope.UsesArguments || node.Scope.HasDirectEval) && !parameterNames.Contains("arguments");
        if (usesArguments)
        {
            scope.Add("arguments", false, false);
        }

        foreach (var name in node.Scope.VarNames)
        {
            scope.Add(name, false, false);
        }

        foreach (var declaration in node.Scope.Declarations.Where(d => d.Lexical))
        {
            scope.Add(declaration.Name, true, declaration.Kind == DeclarationKind.Const);
        }

        if (!node.Strict && node.Body is FunctionBody functionBody)
        {
            compiler.DeclareAnnexBFunctions(scope, functionBody.Body, parameterNames);
        }

        if (node.Id is { } ownName && node is FunctionExpression && !scope.Names.ContainsKey(ownName.Name))
        {
            scope.Add(ownName.Name, false, true);
        }

        var body = new List<E>();
        var slots = E.Field(env, SlotsField);
        // The slot count is known only after the body is compiled (catch and block scopes add none here).
        var bodyStatements = new List<E>();
        if (node.IsExpressionBody)
        {
            bodyStatements.Add(E.Return(fn.Return, fn.TailCalls ? compiler.TailExpr((JsExpression)node.Body) : compiler.Expr((JsExpression)node.Body)));
        }
        else
        {
            var statements = ((FunctionBody)node.Body).Body;
            foreach (var function in statements.OfType<FunctionDeclaration>())
            {
                bodyStatements.Add(compiler.Assign(scope, function.Id!.Name, compiler.MakeFunction(function, function.Id.Name)));
            }

            if (DeclaresUsing(statements, out var async))
            {
                bodyStatements.Add(compiler.DisposalScope(async, () => E.Block(typeof(void), statements.Select(compiler.Statement).Append(E.Empty()))));
            }
            else
            {
                foreach (var statement in statements)
                {
                    bodyStatements.Add(compiler.Statement(statement));
                }
            }
        }

        body.Add(E.Assign(env, NewEnv(E.Property(fn.Callee, nameof(ScriptFunctionObject.Closure)), scope.Names.Count, scope)));
        foreach (var (name, (index, lexical, _)) in scope.Names)
        {
            body.Add(E.Assign(E.ArrayAccess(slots, E.Constant(index)), E.Constant(lexical ? Hole.Value : Undefined.Value, typeof(object))));
        }

        if (scope.Names.TryGetValue("%this", out var thisSlot))
        {
            body.Add(E.Assign(E.ArrayAccess(slots, E.Constant(thisSlot.Index)), fn.This));
            body.Add(E.Assign(E.ArrayAccess(slots, E.Constant(scope.Names["%callee"].Index)), E.Convert(fn.Callee, typeof(object))));
            body.Add(E.Assign(E.ArrayAccess(slots, E.Constant(scope.Names["%newtarget"].Index)), fn.NewTarget));
        }

        if (node.Id is { } selfName && node is FunctionExpression && scope.Names.TryGetValue(selfName.Name, out var self) && self.Const)
        {
            body.Add(E.Assign(E.ArrayAccess(slots, E.Constant(self.Index)), fn.Callee));
        }

        if (usesArguments)
        {
            body.Add(E.Assign(E.ArrayAccess(slots, E.Constant(scope.Names["arguments"].Index)),
                node.Strict || !node.Scope.HasSimpleParameters
                    ? E.Call(Rt(nameof(Runtime.CreateArguments)), fn.Callee, fn.Arguments)
                    : E.Call(Rt(nameof(Runtime.CreateMappedArguments)), fn.Callee, fn.Arguments, env,
                        E.Constant(ParameterSlots(scope, node.Params.Select(p => ((Identifier)p).Name).ToList())))));
        }

        // The parameters in order: names, defaults, patterns and the rest parameter (#1406); eval in a default value must
        // not declare a var named arguments (#1417).
        compiler._inParameters = true;
        for (var i = 0; i < node.Params.Count; i++)
        {
            var index = E.Constant(i);
            body.Add(node.Params[i] is RestElement rest
                ? compiler.Bind(rest.Argument, E.Call(It(nameof(Iteration.RestArguments)), fn.Arguments, index), BindingMode.Initialize)
                : compiler.BindElement((JsExpression)node.Params[i], () => E.Call(Op(nameof(Operations.Arg)), fn.Arguments, index), BindingMode.Initialize));
        }

        compiler._inParameters = false;

        if (template.IsGenerator)
        {
            // A generator call runs up to here: its parameters bind (and throw) at the call, its body on the first next().
            body.Add(E.Call(typeof(Coroutine).GetMethod(nameof(Coroutine.StartMarker))!, UndefinedConstant));
        }

        body.AddRange(bodyStatements);
        body.Add(E.Label(fn.Return, UndefinedConstant));
        template.UsesDynamicLookups = fn.UsesDynamicLookups;
        var block = E.Block(typeof(object), [env, .. fn.Locals], body);
        if (template.Kind == FunctionKind.DerivedConstructor)
        {
            // A derived constructor returns an object it returns, else its this binding, which super(...) must have bound.
            block = E.Block(typeof(object), [env, .. fn.Locals], E.Call(typeof(ClassRuntime).GetMethod(nameof(ClassRuntime.DerivedResult))!,
                E.Block(typeof(object), body), E.ArrayAccess(slots, E.Constant(thisSlot.Index))));
        }

        return (block, fn);
    }

    // ----- Scopes and variables -----

    private E CurrentEnv()
    {
        for (var s = _scope; s is not null; s = s.Parent)
        {
            if (s.Function == _fn && s.EnvVar is not null)
            {
                return s.EnvVar;
            }
        }

        return E.Constant(null, typeof(Env));
    }

    /// <summary>The slot of a name, or null for a global.</summary>
    private (E Slot, bool Lexical, bool Const)? Resolve(string name)
    {
        E? outerEnv = null;
        for (var s = _scope; s is not null; s = s.Parent)
        {
            if (s.EnvVar is null && s.Function is not null)
            {
                continue;
            }

            if (s.Function is null)
            {
                return null;
            }

            E envExpression;
            if (s.Function == _fn)
            {
                envExpression = s.EnvVar!;
            }
            else
            {
                outerEnv = outerEnv is null ? E.Field(fn_FunctionEnv(), ParentField) : E.Field(outerEnv, ParentField);
                envExpression = outerEnv;
            }

            if (s.Names.TryGetValue(name, out var entry))
            {
                return (E.ArrayAccess(E.Field(envExpression, SlotsField), E.Constant(entry.Index)), entry.Lexical, entry.Const);
            }
        }

        return null;
    }

    private E fn_FunctionEnv()
    {
        CompileScope? last = null;
        for (var s = _scope; s is not null && s.Function == _fn; s = s.Parent)
        {
            if (s.EnvVar is not null)
            {
                last = s;
            }
        }

        return last!.EnvVar!;
    }

    private E ReadName(string name)
    {
        if (NeedsDynamic(name))
        {
            return DynamicGet(name);
        }

        if (Resolve(name) is { } local)
        {
            return E.Call(Rt(nameof(Runtime.Flat)), local.Lexical ? E.Call(Rt(nameof(Runtime.CheckInitialized)), local.Slot, E.Constant(name)) : local.Slot);
        }

        return E.Call(Rt(nameof(Runtime.GetGlobal)), E.Constant(name));
    }

    /// <summary>
    /// <c>name += right</c> as a statement on a local, non-constant variable (#1419): the old value is read without flattening
    /// and the result may be a <see cref="JsRope"/>, so a loop of appends is linear. Null when the statement is no such append.
    /// </summary>
    private E? AppendStatement(JsExpression expression)
    {
        if (_completion is not null || expression is not AssignmentExpression { Operator: "+=", Left: Identifier id } assignment
            || NeedsDynamic(id.Name) || Resolve(id.Name) is not { Const: false } local)
        {
            return null;
        }

        var old = E.Variable(typeof(object), "old");
        var read = local.Lexical ? E.Call(Rt(nameof(Runtime.CheckInitialized)), local.Slot, E.Constant(id.Name)) : local.Slot;
        return E.Block(typeof(void), [old], E.Assign(old, read),
            WriteName(id.Name, E.Call(Rt(nameof(Runtime.Append)), old, Expr(assignment.Right))));
    }

    private E Assign(CompileScope scope, string name, E value) =>
        E.Assign(E.ArrayAccess(E.Field(scope.EnvVar!, SlotsField), E.Constant(scope.Names[name].Index)), value);

    private E WriteName(string name, E value, bool initialize = false)
    {
        if (NeedsDynamic(name))
        {
            return DynamicSet(name, value);
        }

        if (Resolve(name) is { } local)
        {
            if (initialize)
            {
                return E.Assign(local.Slot, value);
            }

            if (local.Const)
            {
                return E.Block(typeof(object), value, E.Call(Rt(nameof(Runtime.ThrowConstAssignment)), local.Slot, E.Constant(name)));
            }

            if (local.Lexical)
            {
                var temp = E.Variable(typeof(object), "value");
                return E.Block(typeof(object), [temp], E.Assign(temp, value),
                    E.Call(Rt(nameof(Runtime.CheckInitialized)), local.Slot, E.Constant(name)), E.Assign(local.Slot, temp));
            }

            return E.Assign(local.Slot, value);
        }

        return initialize
            ? E.Call(Rt(nameof(Runtime.InitializeGlobal)), E.Constant(name), value)
            : E.Call(Rt(nameof(Runtime.SetGlobal)), E.Constant(name), value, E.Constant(_fn.Strict));
    }

    /// <summary>Opens a block scope with the given lexical names; returns null when it declares nothing.</summary>
    private CompileScope? OpenScope(ScopeInfo? info)
    {
        if (info is null || !info.Declarations.Any())
        {
            return null;
        }

        var scope = new CompileScope(_scope, _fn);
        foreach (var declaration in info.Declarations)
        {
            scope.Add(declaration.Name, declaration.Lexical, declaration.Kind == DeclarationKind.Const);
        }

        scope.EnvVar = E.Variable(typeof(Env), "blockEnv");
        _fn.Locals.Add(scope.EnvVar);
        _scope = scope;
        return scope;
    }

    private E EnterScope(CompileScope scope)
    {
        var list = new List<E>
        {
            E.Assign(scope.EnvVar!, NewEnv(ParentEnvOf(scope), scope.Names.Count, scope)),
        };
        foreach (var (_, (index, lexical, _)) in scope.Names)
        {
            list.Add(E.Assign(E.ArrayAccess(E.Field(scope.EnvVar!, SlotsField), E.Constant(index)),
                E.Constant(lexical ? Hole.Value : Undefined.Value, typeof(object))));
        }

        return E.Block(list);
    }

    private E ParentEnvOf(CompileScope scope)
    {
        for (var s = scope.Parent; s is not null && s.Function == _fn; s = s.Parent)
        {
            if (s.EnvVar is not null)
            {
                return s.EnvVar;
            }
        }

        return E.Constant(null, typeof(Env));
    }

    // ----- Functions -----

    private E MakeFunction(IFunction node, string name)
    {
        var kind = node is ArrowFunctionExpression ? FunctionKind.Arrow : FunctionKind.Normal;
        return MakeFunction(node, name, kind);
    }

    /// <summary><paramref name="sourceStart"/>: where a method's or accessor's source text starts (its property, not the parameters).</summary>
    private E MakeFunction(IFunction node, string name, FunctionKind kind, int? sourceStart = null, bool fieldInitializer = false)
    {
        var template = new FunctionTemplate(node, _scope, kind, node.Id?.Name ?? name, _source, sourceStart)
        {
            Debug = _debug,
            IsFieldInitializer = fieldInitializer,
        };
        return E.Call(Rt(nameof(Runtime.MakeFunction)), E.Constant(template), CurrentEnv(), CalleeOrNull());
    }

    /// <summary>The function whose code is compiled; null in eval code, which has no callee parameter (#1571).</summary>
    private E CalleeOrNull() => _completion is null ? _fn.Callee : E.Constant(null, typeof(ScriptFunctionObject));

    // ----- Statements -----

    private E StatementCore(Statement statement)
    {
        var labels = _pendingLabels;
        _pendingLabels = [];
        switch (statement)
        {
            case ExpressionStatement expression:
                return AppendStatement(expression.Expression) ?? E.Block(typeof(void), Completion(Expr(expression.Expression)));
            case BlockStatement block:
                return Block(block.Body, block.Scope, labels);
            case DebuggerStatement when _debug is not null:
                return E.Call(Rt(nameof(Runtime.DebuggerStatement)), E.Constant(NewDebugPoint(statement)), CurrentEnv());
            case EmptyStatement or DebuggerStatement:
                return E.Empty();
            case FunctionDeclaration:
                return E.Empty(); // hoisted to the start of its scope
            case VariableDeclaration declaration:
                return VariableDeclaration(declaration);
            case ReturnStatement ret:
                return Jump(null, isContinue: false, ret.Argument is null ? UndefinedConstant : InTailPosition() ? TailExpr(ret.Argument) : Expr(ret.Argument));
            case IfStatement ifStatement:
                return E.IfThenElse(Test(ifStatement.Test), Statement(ifStatement.Consequent),
                    ifStatement.Alternate is null ? E.Empty() : Statement(ifStatement.Alternate));
            case ThrowStatement throwStatement:
                return E.Throw(E.New(typeof(JsThrow).GetConstructor([typeof(object)])!, _debug is null
                    ? Expr(throwStatement.Argument)
                    : E.Call(Rt(nameof(Runtime.DebugThrow)), Expr(throwStatement.Argument))));
            case LabeledStatement labeled:
                return Labeled(labeled, labels);
            case BreakStatement breakStatement:
                return Jump(FindJump(breakStatement.Label?.Name, isContinue: false), isContinue: false, null);
            case ContinueStatement continueStatement:
                return Jump(FindJump(continueStatement.Label?.Name, isContinue: true), isContinue: true, null);
            case WhileStatement loop:
                _fn.HasLoop = true;
                return Loop(labels, null, loop.Test, null, loop.Body, testFirst: true);
            case DoWhileStatement loop:
                _fn.HasLoop = true;
                return Loop(labels, null, loop.Test, null, loop.Body, testFirst: false);
            case ForStatement loop:
                _fn.HasLoop = true;
                return For(loop, labels);
            case ForInStatement loop:
                _fn.HasLoop = true;
                return ForIn(loop, labels);
            case SwitchStatement switchStatement:
                return Switch(switchStatement, labels);
            case TryStatement tryStatement:
                return Try(tryStatement);
            case ForOfStatement loop:
                _fn.HasLoop = true;
                return ForOf(loop, labels);
            case WithStatement with:
                return With(with);
            case ClassDeclaration declaration:
                return E.Block(typeof(void), WriteName(declaration.Id!.Name,
                    Class(declaration.Id, declaration.SuperClass, declaration.Body, declaration.Id.Name, declaration), initialize: true));
            default:
                throw new NotSupportedSyntaxException(statement.GetType().Name);
        }
    }

    private E Block(IReadOnlyList<Statement> statements, ScopeInfo? info, IReadOnlyList<string> labels)
    {
        var outer = _scope;
        var scope = OpenScope(info);
        try
        {
            var list = new List<E>();
            if (scope is not null)
            {
                list.Add(EnterScope(scope));
                foreach (var function in statements.OfType<FunctionDeclaration>())
                {
                    list.Add(WriteName(function.Id!.Name, MakeFunction(function, function.Id.Name), initialize: true));
                }
            }

            E Body()
            {
                var body = new List<E>();
                JumpEntry? entry = null;
                if (labels.Count > 0)
                {
                    entry = new JumpEntry(labels, E.Label("labelEnd"), null, false);
                    _fn.Jumps.Add(entry);
                }

                foreach (var statement in statements)
                {
                    body.Add(Statement(statement));
                }

                if (entry is not null)
                {
                    _fn.Jumps.Remove(entry);
                    body.Add(E.Label(entry.Break));
                }

                body.Add(E.Empty());
                return E.Block(typeof(void), body);
            }

            list.Add(DeclaresUsing(statements, out var async) ? DisposalScope(async, Body) : Body());
            return E.Block(typeof(void), list);
        }
        finally
        {
            _scope = outer;
        }
    }

    private E Labeled(LabeledStatement labeled, IReadOnlyList<string> labels)
    {
        var all = labels.Append(labeled.Label.Name).ToList();
        if (labeled.Body is WhileStatement or DoWhileStatement or ForStatement or ForInStatement or ForOfStatement or LabeledStatement)
        {
            _pendingLabels = all;
            return Statement(labeled.Body);
        }

        if (labeled.Body is BlockStatement block)
        {
            return Block(block.Body, block.Scope, all);
        }

        var entry = new JumpEntry(all, E.Label("labelEnd"), null, false);
        _fn.Jumps.Add(entry);
        var body = Statement(labeled.Body);
        _fn.Jumps.Remove(entry);
        return E.Block(typeof(void), body, E.Label(entry.Break));
    }

    private JumpEntry FindJump(string? label, bool isContinue)
    {
        for (var i = _fn.Jumps.Count - 1; i >= 0; i--)
        {
            var entry = _fn.Jumps[i];
            if (label is null ? (isContinue ? entry.Continue is not null : entry.Breakable) : entry.Labels.Contains(label)
                && (!isContinue || entry.Continue is not null))
            {
                return entry;
            }
        }

        throw new NotSupportedSyntaxException($"A jump to label '{label}'");
    }

    private E Loop(IReadOnlyList<string> labels, E? setup, JsExpression? test, JsExpression? update, Statement body, bool testFirst,
        Func<E>? perIteration = null)
    {
        var entry = new JumpEntry(labels, E.Label("break"), E.Label("continue"), true);
        _fn.Jumps.Add(entry);
        var bodyExpression = Statement(body);
        _fn.Jumps.Remove(entry);
        var top = E.Label("top");
        var list = new List<E>();
        if (setup is not null)
        {
            list.Add(setup);
        }

        var check = test is null ? (E)E.Empty() : E.IfThen(E.Not(Test(test)), E.Break(entry.Break));
        list.Add(E.Label(top));
        if (testFirst)
        {
            list.Add(check);
        }

        list.Add(bodyExpression);
        list.Add(E.Label(entry.Continue!));
        list.Add(E.Call(Rt(nameof(Runtime.Tick))));
        if (perIteration is not null)
        {
            list.Add(perIteration());
        }

        if (update is not null)
        {
            list.Add(E.Block(typeof(void), Expr(update)));
        }

        if (!testFirst)
        {
            list.Add(check);
        }

        list.Add(E.Goto(top));
        list.Add(E.Label(entry.Break));
        return E.Block(typeof(void), list);
    }

    private E For(ForStatement loop, IReadOnlyList<string> labels)
    {
        if (IsUsing(loop.Init) && !_forUsingScope)
        {
            // The resources of a using declaration in the head are disposed when the whole loop ends.
            _forUsingScope = true;
            try
            {
                return DisposalScope(((VariableDeclaration)loop.Init!).Kind == VariableKind.AwaitUsing, () => For(loop, labels));
            }
            finally
            {
                _forUsingScope = false;
            }
        }

        _forUsingScope = false;
        var outer = _scope;
        var scope = OpenScope(loop.Scope);
        try
        {
            var setup = new List<E>();
            if (scope is not null)
            {
                setup.Add(EnterScope(scope));
            }

            switch (loop.Init)
            {
                case VariableDeclaration declaration:
                    setup.Add(VariableDeclaration(declaration));
                    break;
                case JsExpression expression:
                    setup.Add(E.Block(typeof(void), Expr(expression)));
                    break;
            }

            setup.Add(E.Empty());
            Func<E>? copy = scope is null ? null : () => E.Assign(scope.EnvVar!, E.Call(Rt(nameof(Runtime.CopyEnv)), scope.EnvVar!));
            return Loop(labels, E.Block(typeof(void), setup), loop.Test, loop.Update, loop.Body, testFirst: true, copy);
        }
        finally
        {
            _scope = outer;
        }
    }

    private E ForIn(ForInStatement loop, IReadOnlyList<string> labels)
    {
        var keys = E.Variable(typeof(string[]), "keys");
        var index = E.Variable(typeof(int), "index");
        var target = E.Variable(typeof(object), "target");
        _fn.Locals.Add(keys);
        _fn.Locals.Add(index);
        _fn.Locals.Add(target);
        var outer = _scope;
        var scope = OpenScope(loop.Scope);
        try
        {
            var entry = new JumpEntry(labels, E.Label("break"), E.Label("continue"), true);
            var setup = new List<E>();
            if (scope is not null)
            {
                setup.Add(EnterScope(scope));
            }

            setup.Add(E.Assign(target, Expr(loop.Right)));
            setup.Add(E.Assign(keys, E.Call(Rt(nameof(Runtime.ForInKeys)), target)));
            setup.Add(E.Assign(index, E.Constant(0)));
            var key = E.ArrayAccess(keys, index);
            E assign = loop.Left switch
            {
                VariableDeclaration { Declarations: [{ Id: Identifier id }] } declaration =>
                    WriteName(id.Name, key, initialize: declaration.Kind != VariableKind.Var),
                VariableDeclaration { Declarations: [var declarator] } declaration =>
                    Bind(declarator.Id, key, declaration.Kind == VariableKind.Var ? BindingMode.Var : BindingMode.Initialize),
                JsExpression left => Bind(left, key, BindingMode.Assign),
                _ => throw new NotSupportedSyntaxException("This for-in target"),
            };
            _fn.Jumps.Add(entry);
            var body = Statement(loop.Body);
            _fn.Jumps.Remove(entry);
            var top = E.Label("top");
            return E.Block(typeof(void),
                E.Block(typeof(void), setup),
                E.Label(top),
                E.IfThen(E.GreaterThanOrEqual(index, E.ArrayLength(keys)), E.Break(entry.Break)),
                E.IfThen(E.Call(Rt(nameof(Runtime.ForInStillHas)), target, key),
                    E.Block(typeof(void), scope is null ? E.Empty() : E.Assign(scope.EnvVar!, E.Call(Rt(nameof(Runtime.CopyEnv)), scope.EnvVar!)), assign, body)),
                E.Label(entry.Continue!),
                E.Call(Rt(nameof(Runtime.Tick))),
                E.PostIncrementAssign(index),
                E.Goto(top),
                E.Label(entry.Break));
        }
        finally
        {
            _scope = outer;
        }
    }

    private E Switch(SwitchStatement statement, IReadOnlyList<string> labels)
    {
        // The discriminant is evaluated outside the case block's scope.
        var value = E.Variable(typeof(object), "discriminant");
        _fn.Locals.Add(value);
        var list = new List<E> { E.Assign(value, Expr(statement.Discriminant)) };
        var outer = _scope;
        var scope = OpenScope(statement.Scope);
        try
        {
            var entry = new JumpEntry(labels, E.Label("switchEnd"), null, true);
            if (scope is not null)
            {
                list.Add(EnterScope(scope));
                foreach (var function in statement.Cases.SelectMany(c => c.Consequent).OfType<FunctionDeclaration>())
                {
                    list.Add(WriteName(function.Id!.Name, MakeFunction(function, function.Id.Name), initialize: true));
                }
            }

            var caseLabels = statement.Cases.Select(_ => E.Label("case")).ToArray();
            LabelTarget? defaultLabel = null;
            for (var i = 0; i < statement.Cases.Count; i++)
            {
                if (statement.Cases[i].Test is { } test)
                {
                    list.Add(E.IfThen(E.Call(Op(nameof(Operations.StrictEquals)), value, Expr(test)), E.Goto(caseLabels[i])));
                }
                else
                {
                    defaultLabel = caseLabels[i];
                }
            }

            list.Add(E.Goto(defaultLabel ?? entry.Break));
            _fn.Jumps.Add(entry);
            for (var i = 0; i < statement.Cases.Count; i++)
            {
                list.Add(E.Label(caseLabels[i]));
                foreach (var consequent in statement.Cases[i].Consequent)
                {
                    list.Add(Statement(consequent));
                }
            }

            _fn.Jumps.Remove(entry);
            list.Add(E.Label(entry.Break));
            return E.Block(typeof(void), list);
        }
        finally
        {
            _scope = outer;
        }
    }

    /// <summary>The try statement without its finally block: the block and the catch clause.</summary>
    private E TryCatch(TryStatement statement)
    {
        // The debugger's pause on uncaught exceptions: the points of a try block with a catch clause know they are caught.
        var catches = statement.Handler is not null ? 1 : 0;
        _tryDepth += catches;
        E block;
        try
        {
            block = Statement(statement.Block);
        }
        finally
        {
            _tryDepth -= catches;
        }

        CatchBlock? handler = null;
        if (statement.Handler is { } clause)
        {
            var exception = E.Variable(typeof(JsThrow), "exception");
            var outer = _scope;
            var scope = OpenScope(clause.Scope);
            try
            {
                var list = new List<E>();
                if (scope is not null)
                {
                    list.Add(EnterScope(scope));
                }

                switch (clause.Param)
                {
                    case null:
                        break;
                    case Identifier id:
                        list.Add(WriteName(id.Name, E.Property(exception, nameof(JsThrow.Value)), initialize: true));
                        break;
                    case JsExpression pattern:
                        list.Add(Bind(pattern, E.Property(exception, nameof(JsThrow.Value)), BindingMode.Initialize));
                        break;
                    default:
                        throw new NotSupportedSyntaxException("This catch parameter");
                }

                list.Add(Statement(clause.Body));
                handler = E.Catch(exception, E.Block(typeof(void), list));
            }
            finally
            {
                _scope = outer;
            }
        }

        return handler is null ? block : E.TryCatch(block, handler);
    }

    private E VariableDeclaration(VariableDeclaration declaration)
    {
        var list = new List<E>();
        foreach (var declarator in declaration.Declarations)
        {
            if (declarator.Id is not Identifier id)
            {
                list.Add(Bind(declarator.Id, Expr(declarator.Init!), declaration.Kind == VariableKind.Var ? BindingMode.Var : BindingMode.Initialize));
                continue;
            }

            if (declarator.Init is null)
            {
                if (declaration.Kind != VariableKind.Var)
                {
                    list.Add(WriteName(id.Name, UndefinedConstant, initialize: true));
                }

                continue;
            }

            var value = NamedValue(declarator.Init, id.Name);
            if (IsUsing(declaration))
            {
                value = UsingValue(value, declaration.Kind);
            }

            list.Add(WriteName(id.Name, value, initialize: declaration.Kind != VariableKind.Var));
        }

        list.Add(E.Empty());
        return E.Block(typeof(void), list);
    }

    /// <summary>An anonymous function gets the name of what it is assigned to.</summary>
    private E NamedValue(JsExpression value, string name) => value switch
    {
        FunctionExpression { Id: null } function => MakeFunction(function, name),
        ArrowFunctionExpression arrow => MakeFunction(arrow, name),
        ClassExpression { Id: null } classExpression => Class(null, classExpression.SuperClass, classExpression.Body, name, classExpression),
        ParenthesizedExpression { Expression: FunctionExpression { Id: null } or ArrowFunctionExpression or ClassExpression { Id: null } } p => NamedValue(p.Expression, name),
        _ => Expr(value),
    };

    // ----- Expressions -----

    private E Test(JsExpression expression) => E.Call(Op(nameof(Operations.ToBoolean)), Expr(expression));

    private E Expr(JsExpression expression)
    {
        switch (expression)
        {
            case Literal literal:
                return literal.Kind switch
                {
                    LiteralKind.Number => E.Constant(literal.Value, typeof(object)),
                    LiteralKind.String => E.Constant(literal.Value, typeof(object)),
                    LiteralKind.Boolean => E.Constant(literal.Value, typeof(object)),
                    LiteralKind.Null => E.Constant(null, typeof(object)),
                    LiteralKind.RegExp => E.Call(Op(nameof(Operations.RegExpLiteral)), E.Constant(literal.Regex!.Pattern), E.Constant(literal.Regex.Flags)),
                    _ => BigIntLiteral(literal),
                };
            case Identifier { Name: "undefined" } when !NeedsDynamic("undefined") && Resolve("undefined") is null:
                return E.Call(Rt(nameof(Runtime.GetGlobal)), E.Constant("undefined"));
            case Identifier id:
                return ReadName(id.Name);
            case ThisExpression when NeedsDynamic("%this"):
                return DynamicThis();
            case ThisExpression:
                return ThisValue();
            case ParenthesizedExpression p:
                return Expr(p.Expression);
            case SequenceExpression sequence:
                return E.Block(typeof(object), sequence.Expressions.Select(Expr));
            case ConditionalExpression conditional:
                return E.Condition(Test(conditional.Test), Expr(conditional.Consequent), Expr(conditional.Alternate), typeof(object));
            case LogicalExpression logical:
                return Logical(logical.Operator, Expr(logical.Left), () => Expr(logical.Right));
            case BinaryExpression { Operator: "in", Left: PrivateIdentifier privateName } privateIn:
                return E.Call(Cr(nameof(ClassRuntime.PrivateIn)), PrivateRef(privateName), Expr(privateIn.Right));
            case BinaryExpression { Operator: "+" or "-" or "*" or "/" or "%" } arithmetic:
                return Arithmetic(arithmetic);
            case BinaryExpression binary:
                return Binary(binary.Operator, Expr(binary.Left), Expr(binary.Right));
            case UnaryExpression unary:
                return Unary(unary);
            case UpdateExpression update:
                return Update(update);
            case AssignmentExpression assignment:
                return Assignment(assignment);
            case MemberExpression member:
                return Member(member);
            case CallExpression { Callee: Super } superCall:
                return SuperCall(superCall);
            case CallExpression call:
                return Call(call);
            case NewExpression newExpression:
                return E.Call(Op(nameof(Operations.Construct)), Expr(newExpression.Callee), CallArguments(newExpression, newExpression.Arguments),
                    E.Constant(Describe(newExpression.Callee)));
            case FunctionExpression function:
                return MakeFunction(function, string.Empty);
            case ArrowFunctionExpression arrow:
                return MakeFunction(arrow, string.Empty);
            case ArrayExpression array when array.Elements.Any(e => e is SpreadElement):
                return SpreadList(array.Elements, nameof(Iteration.ListToArray));
            case ArrayExpression array:
                return E.Call(Rt(nameof(Runtime.CreateArray)), E.NewArrayInit(typeof(object), array.Elements.Select(e => e switch
                {
                    null => E.Constant(Hole.Value, typeof(object)),
                    _ => Expr(e),
                })));
            case ObjectExpression obj:
                return ObjectLiteral(obj);
            case TemplateLiteral template:
                {
                    var parts = new List<E>();
                    for (var i = 0; i < template.Quasis.Count; i++)
                    {
                        parts.Add(E.Constant(template.Quasis[i].Cooked ?? string.Empty, typeof(object)));
                        if (i < template.Expressions.Count)
                        {
                            parts.Add(E.Call(Op(nameof(Operations.ToString)), [Expr(template.Expressions[i])]));
                        }
                    }

                    return E.Call(Rt(nameof(Runtime.Concat)), E.NewArrayInit(typeof(object), parts.Select(Box)));
                }

            case ClassExpression classExpression:
                return Class(classExpression.Id, classExpression.SuperClass, classExpression.Body, classExpression.Id?.Name ?? string.Empty, classExpression);
            case ChainExpression chain:
                return Chain(chain.Expression, value => value, UndefinedConstant);
            case TaggedTemplateExpression tagged:
                return TaggedTemplate(tagged);
            case YieldExpression yield:
                return Yield(yield);
            case AwaitExpression awaitExpression:
                // A suspension point: the state machine's lowering turns it into suspend and resume (Compiler.Async.cs).
                return E.Call(typeof(Coroutine).GetMethod(nameof(Coroutine.AwaitMarker))!, Expr(awaitExpression.Argument));
            case MetaProperty { Meta.Name: "new", Property.Name: "target" }:
                return Resolve("%newtarget") is { } newTarget ? newTarget.Slot : UndefinedConstant;
            case MetaProperty { Meta.Name: "import", Property.Name: "meta" }:
                return ImportMeta();
            case MetaProperty meta:
                throw new NotSupportedSyntaxException($"{meta.Meta.Name}.{meta.Property.Name}");
            case ImportExpression import:
                return DynamicImport(import);
            case SpreadElement:
                throw new NotSupportedSyntaxException("Spread");
            case Super:
                throw new NotSupportedSyntaxException("super");
            default:
                throw new NotSupportedSyntaxException(expression.GetType().Name);
        }
    }

    private static string Describe(JsExpression expression) => expression switch
    {
        Identifier id => id.Name,
        MemberExpression { Computed: false, Property: Identifier p } m => Describe(m.Object) + "." + p.Name,
        MemberExpression { Property: PrivateIdentifier p } m => Describe(m.Object) + ".#" + p.Name,
        MemberExpression m => Describe(m.Object) + "[...]",
        Super => "super",
        ThisExpression => "this",
        ParenthesizedExpression p => Describe(p.Expression),
        _ => "expression",
    };

    private E Arguments(IReadOnlyList<JsExpression> arguments) => arguments.Any(a => a is SpreadElement)
        ? SpreadList(arguments, nameof(Iteration.ToArguments))
        : E.NewArrayInit(typeof(object), arguments.Select(Expr));

    private E Key(MemberExpression member) => member.Computed
        ? Expr(member.Property)
        : member.Property is Identifier id ? E.Constant(id.Name, typeof(object)) : throw new NotSupportedSyntaxException("A private name");

    private E Member(MemberExpression member)
    {
        if (member.Object is Super || member.Property is PrivateIdentifier)
        {
            var (obj, key, kind) = Access(member);
            return GetAccess(kind, obj, key);
        }

        return GetMember(Expr(member.Object), member);
    }

    /// <summary>Reads the member's property (or private name) of an already evaluated object.</summary>
    private E GetMember(E target, MemberExpression member) => member.Property is PrivateIdentifier name
        ? E.Call(Cr(nameof(ClassRuntime.PrivateGet)), target, PrivateRef(name))
        : !member.Computed && member.Property is Identifier id
            ? E.Call(E.Constant(new PropertyCache(id.Name)), CacheGet, target)
            : E.Call(Op(nameof(Operations.GetIndexed)), target, Key(member));

    private E Call(CallExpression call)
    {
        if (call.Callee is ParenthesizedExpression { Expression: ChainExpression { Expression: MemberExpression chained } })
        {
            return CallParenthesizedChain(chained, call);
        }

        var callee = call.Callee is ParenthesizedExpression { Expression: MemberExpression inner } ? inner : call.Callee;
        if (callee is MemberExpression member)
        {
            if (member.Object is Super)
            {
                var (thisValue, superKey, _) = Access(member);
                return E.Call(Cr(nameof(ClassRuntime.SuperCallMember)), CalleeRef(), thisValue, superKey, CallArguments(call, call.Arguments), E.Constant(Describe(member.Property)));
            }

            if (member.Property is PrivateIdentifier)
            {
                var (obj, key, _) = Access(member);
                var target = E.Variable(typeof(object), "target");
                return E.Block(typeof(object), [target], E.Assign(target, obj),
                    E.Call(Op(nameof(Operations.Call)), E.Call(Cr(nameof(ClassRuntime.PrivateGet)), target, key), target, CallArguments(call, call.Arguments),
                        E.Constant(Describe(member))));
            }

            return !member.Computed && member.Property is Identifier method
                ? E.Call(E.Constant(new PropertyCache(method.Name)), CacheCall, Expr(member.Object), CallArguments(call, call.Arguments), E.Constant(Describe(member)))
                : E.Call(Op(nameof(Operations.CallMember)), Expr(member.Object), Key(member), CallArguments(call, call.Arguments), E.Constant(Describe(member)));
        }

        if (call.Callee is Identifier { Name: "eval" })
        {
            return DirectEval(call);
        }

        if (callee is Identifier dynamic && NeedsDynamic(dynamic.Name))
        {
            return DynamicCall(dynamic.Name, call);
        }

        return E.Call(Op(nameof(Operations.Call)), Expr(callee), UndefinedConstant, CallArguments(call, call.Arguments), E.Constant(Describe(callee)));
    }

    /// <summary>
    /// A return statement here is in tail position (#1587, HasCallInTailPosition), unless code of this function runs after it:
    /// in the try block of a try with a catch clause (<see cref="_tryDepth"/>); in the try block or catch block of a try with a
    /// finally block, or in a disposal scope of <c>using</c> (each an open <see cref="FinallyFrame"/> that is no finally block
    /// itself); in a for-of loop, which closes its iterator (<see cref="_forOfDepth"/>).
    /// </summary>
    private bool InTailPosition() => _fn.TailCalls && _tryDepth == 0 && _forOfDepth == 0 && _fn.Finally.TrueForAll(frame => frame.IsFinallyBlock);

    /// <summary>
    /// An expression in tail position (#1587): a call at its end (through parentheses, the last expression of a comma, both
    /// branches of a conditional, the right side of a logical operator) is a proper tail call.
    /// </summary>
    private E TailExpr(JsExpression expression)
    {
        switch (expression)
        {
            case ParenthesizedExpression p:
                return TailExpr(p.Expression);
            case SequenceExpression sequence:
                return E.Block(typeof(object), sequence.Expressions.Take(sequence.Expressions.Count - 1).Select(Expr).Append(TailExpr(sequence.Expressions[^1])));
            case ConditionalExpression conditional:
                return E.Condition(Test(conditional.Test), TailExpr(conditional.Consequent), TailExpr(conditional.Alternate), typeof(object));
            case LogicalExpression logical:
                return Logical(logical.Operator, Expr(logical.Left), () => TailExpr(logical.Right));
            case CallExpression { Callee: not Super } or TaggedTemplateExpression:
                return AsTailCall(Expr(expression));
            default:
                return Expr(expression);
        }
    }

    /// <summary>The compiled call (or the block that ends with it) as a tail call; a call of another kind (super, eval) stays as it is.</summary>
    private static E AsTailCall(E call) => call switch
    {
        MethodCallExpression m when m.Method == Op(nameof(Operations.Call)) => E.Call(Rt(nameof(Runtime.TailCall)), m.Arguments),
        MethodCallExpression m when m.Method == Op(nameof(Operations.CallMember)) => E.Call(Rt(nameof(Runtime.TailCallMember)), m.Arguments),
        MethodCallExpression m when m.Method == CacheCall => E.Call(m.Object, CacheTailCall, m.Arguments),
        MethodCallExpression m when m.Method == Rt(nameof(Runtime.CallEval)) => E.Call(Rt(nameof(Runtime.TailCallEval)), m.Arguments),
        BlockExpression block => E.Block(block.Type, block.Variables, block.Expressions.Take(block.Expressions.Count - 1).Append(AsTailCall(block.Expressions[^1]))),
        _ => call,
    };

    /// <summary>
    /// A call's arguments; with a debugger, once they are evaluated the frame's position becomes the call's, so the call stack
    /// shows where each caller is.
    /// </summary>
    private E CallArguments(Node call, IReadOnlyList<JsExpression> argumentNodes) => _debug is null
        // No temporary: in an async function or generator every local is kept across its awaits and yields.
        ? E.Call(Rt(nameof(Runtime.At)), Arguments(argumentNodes), E.Constant(CallSite.Of(call.Start.Line, call.Start.Column + 1)))
        : E.Call(Rt(nameof(Runtime.DebugAt)), Arguments(argumentNodes), E.Constant(NewDebugPoint(call)));

    private DebugPoint NewDebugPoint(Node node) => ILDebugger.NewPoint(_debug!, node.Start, _tryDepth > 0);

    private E ObjectLiteral(ObjectExpression obj)
    {
        var target = E.Variable(typeof(JsObject), "object");
        var computedKey = E.Variable(typeof(object), "computedKey");
        var list = new List<E> { E.Assign(target, E.Call(Rt(nameof(Runtime.CreateObject)))) };
        foreach (var node in obj.Properties)
        {
            if (node is SpreadElement spread)
            {
                list.Add(E.Call(It(nameof(Iteration.SpreadObject)), target, Expr(spread.Argument)));
                continue;
            }

            if (node is not Property property)
            {
                throw new NotSupportedSyntaxException(node.GetType().Name);
            }

            if (property.Computed)
            {
                list.Add(E.Assign(computedKey, E.Call(Op(nameof(Operations.ToPropertyKey)), Expr(property.Key))));
            }

            var key = property.Computed ? computedKey : (E)E.Constant(StaticKey(property.Key));
            var staticName = property.Computed ? string.Empty : (string)((ConstantExpression)key).Value!;

            // SetFunctionName with a computed key (a string or a symbol) happens at run time.
            E Named(E function, string prefix) => property.Computed
                ? E.Call(Rt(nameof(Runtime.SetFunctionName)), function, computedKey, E.Constant(prefix))
                : function;
            switch (property.Kind)
            {
                case PropertyKind.Get or PropertyKind.Set:
                    {
                        var function = E.Call(Cr(nameof(ClassRuntime.WithHome)), WithSource(
                            MakeFunction((IFunction)property.Value, (property.Kind == PropertyKind.Get ? "get " : "set ") + staticName, FunctionKind.Method), property), target);
                        list.Add(E.Call(Rt(nameof(Runtime.DefineAccessor)), target, key, Named(function, property.Kind == PropertyKind.Get ? "get" : "set"),
                            E.Constant(property.Kind == PropertyKind.Get)));
                        break;
                    }

                case PropertyKind.Init when !property.Computed && !property.Shorthand && !property.Method && staticName == "__proto__":
                    list.Add(E.Call(Rt(nameof(Runtime.SetLiteralPrototype)), target, Expr(property.Value)));
                    break;
                default:
                    {
                        var value = property.Method
                            ? Named(E.Call(Cr(nameof(ClassRuntime.WithHome)), WithSource(MakeFunction((IFunction)property.Value, staticName, FunctionKind.Method), property), target), string.Empty)
                            : property.Computed
                                ? IsAnonymousFunction(property.Value) ? Named(Expr(property.Value), string.Empty) : Expr(property.Value)
                                : NamedValue(property.Value, staticName);
                        list.Add(E.Call(Rt(nameof(Runtime.DefineData)), target, key, value));
                        break;
                    }
            }
        }

        list.Add(E.Convert(target, typeof(object)));
        return E.Block(typeof(object), [target, computedKey], list);
    }

    private static bool IsAnonymousFunction(JsExpression value) => value switch
    {
        FunctionExpression { Id: null } or ArrowFunctionExpression => true,
        ParenthesizedExpression p => IsAnonymousFunction(p.Expression),
        _ => false,
    };

    private E Logical(string op, E left, Func<E> right)
    {
        var temp = E.Variable(typeof(object), "left");
        E test = op switch
        {
            "&&" => E.Not(E.Call(Op(nameof(Operations.ToBoolean)), temp)),
            "||" => E.Call(Op(nameof(Operations.ToBoolean)), temp),
            _ => E.Not(E.OrElse(E.TypeIs(temp, typeof(Undefined)), E.Equal(temp, E.Constant(null)))),
        };
        return E.Block(typeof(object), [temp], E.Assign(temp, left), E.Condition(test, temp, right(), typeof(object)));
    }

    /// <summary>
    /// A tree of <c>+ - * / %</c> (#1419): each operand is tested for a number once, the operations on two numbers run on
    /// unboxed doubles and only the tree's result is boxed (<see cref="Operations.Num"/>); any other operand takes the
    /// operator's full semantics at its node, in the same order of evaluation.
    /// </summary>
    private E Arithmetic(BinaryExpression tree)
    {
        var variables = new List<ParameterExpression>();
        var body = new List<E>();
        var (fast, number, value, leaf) = ArithmeticNode(tree, variables, body);
        body.Add(leaf ? value : E.Condition(fast, E.Call(Op(nameof(Operations.Num)), number), value, typeof(object)));
        return E.Block(typeof(object), variables, body);
    }

    private (ParameterExpression Fast, ParameterExpression Number, ParameterExpression Value, bool Leaf) ArithmeticNode(
        JsExpression node, List<ParameterExpression> variables, List<E> body)
    {
        while (node is ParenthesizedExpression p)
        {
            node = p.Expression;
        }

        var fast = E.Variable(typeof(bool), "isNumber");
        var number = E.Variable(typeof(double), "number");
        var value = E.Variable(typeof(object), "value");
        variables.AddRange([fast, number, value]);
        if (node is BinaryExpression { Operator: "+" or "-" or "*" or "/" or "%" } binary)
        {
            var left = ArithmeticNode(binary.Left, variables, body);
            var right = ArithmeticNode(binary.Right, variables, body);
            E Boxed((ParameterExpression Fast, ParameterExpression Number, ParameterExpression Value, bool Leaf) n) =>
                n.Leaf ? n.Value : E.Condition(n.Fast, E.Call(Op(nameof(Operations.Num)), n.Number), n.Value, typeof(object));
            E onNumbers = binary.Operator switch
            {
                "+" => E.Add(left.Number, right.Number),
                "-" => E.Subtract(left.Number, right.Number),
                "*" => E.Multiply(left.Number, right.Number),
                "/" => E.Divide(left.Number, right.Number),
                _ => E.Modulo(left.Number, right.Number),
            };
            body.Add(E.Assign(fast, E.AndAlso(left.Fast, right.Fast)));
            body.Add(E.IfThenElse(fast, E.Assign(number, onNumbers), E.Assign(value, Binary(binary.Operator, Boxed(left), Boxed(right)))));
            return (fast, number, value, false);
        }

        body.Add(E.Assign(value, Expr(node)));
        body.Add(E.Assign(fast, E.TypeIs(value, typeof(double))));
        body.Add(E.IfThen(fast, E.Assign(number, E.Unbox(value, typeof(double)))));
        return (fast, number, value, true);
    }

    private static E Binary(string op, E left, E right) => op switch
    {
        "+" => E.Call(Op(nameof(Operations.Add)), left, right),
        "-" or "*" or "/" or "%" or "**" or "&" or "|" or "^" or "<<" or ">>" or ">>>" =>
            E.Call(Op(nameof(Operations.Arithmetic)), E.Constant(op), left, right),
        "<" or ">" or "<=" or ">=" => Box(E.Call(Op(nameof(Operations.Compare)), E.Constant(op), left, right)),
        "===" => Box(E.Call(Op(nameof(Operations.StrictEquals)), left, right)),
        "!==" => Box(E.Not(E.Call(Op(nameof(Operations.StrictEquals)), left, right))),
        "==" => Box(E.Call(Op(nameof(Operations.LooseEquals)), left, right)),
        "!=" => Box(E.Not(E.Call(Op(nameof(Operations.LooseEquals)), left, right))),
        "in" => Box(E.Call(Op(nameof(Operations.In)), left, right)),
        "instanceof" => Box(E.Call(Op(nameof(Operations.InstanceOf)), left, right)),
        _ => throw new NotSupportedSyntaxException($"The operator {op}"),
    };

    private E Unary(UnaryExpression unary)
    {
        switch (unary.Operator)
        {
            case "typeof" when unary.Argument is ParenthesizedExpression { Expression: var inner }:
                return Unary(unary with { Argument = inner });
            case "typeof" when unary.Argument is Identifier dynamic && NeedsDynamic(dynamic.Name):
                return DynamicTypeOf(dynamic.Name);
            case "typeof" when unary.Argument is Identifier id && Resolve(id.Name) is null:
                return E.Call(Rt(nameof(Runtime.TypeOfGlobal)), E.Constant(id.Name));
            case "typeof":
                return E.Call(Op(nameof(Operations.TypeOf)), Expr(unary.Argument));
            case "delete":
                return unary.Argument switch
                {
                    MemberExpression { Object: Super } => E.Block(typeof(object), ThisValue(),
                        E.Throw(E.Call(Op(nameof(Operations.ReferenceError)), E.Constant("Unsupported reference to 'super'"))), UndefinedConstant),
                    MemberExpression member => Box(E.Call(Op(nameof(Operations.Delete)), Expr(member.Object), Key(member), E.Constant(_fn.Strict))),
                    Identifier dynamic when NeedsDynamic(dynamic.Name) => DynamicDelete(dynamic.Name),
                    Identifier id when Resolve(id.Name) is null => Box(E.Call(Rt(nameof(Runtime.DeleteGlobal)), E.Constant(id.Name))),
                    Identifier => E.Constant(false, typeof(object)),
                    ParenthesizedExpression { Expression: var inner } => Unary(unary with { Argument = inner }),
                    ChainExpression { Expression: MemberExpression member } => DeleteChain(member),
                    _ => E.Block(typeof(object), Expr(unary.Argument), E.Constant(true, typeof(object))),
                };
            case "void":
                return E.Block(typeof(object), Expr(unary.Argument), UndefinedConstant);
            case "!":
                return Box(E.Not(Test(unary.Argument)));
            case "-":
                return E.Call(Op(nameof(Operations.Negate)), Expr(unary.Argument));
            case "+":
                return Box(E.Call(Op(nameof(Operations.ToNumber)), Expr(unary.Argument)));
            case "~":
                return E.Call(Op(nameof(Operations.BitNot)), Expr(unary.Argument));
            default:
                throw new NotSupportedSyntaxException($"The operator {unary.Operator}");
        }
    }

    /// <summary>Reads a target, computes the new value from the old one, writes it; the result is what <paramref name="result"/> picks.</summary>
    private E ReadModifyWrite(JsExpression target, Func<E, E> compute, Func<E, E, E>? result = null)
    {
        var old = E.Variable(typeof(object), "old");
        var updated = E.Variable(typeof(object), "updated");
        result ??= (_, n) => n;
        switch (target)
        {
            case ParenthesizedExpression p:
                return ReadModifyWrite(p.Expression, compute, result);
            case Identifier id:
                return E.Block(typeof(object), [old, updated], E.Assign(old, ReadName(id.Name)), E.Assign(updated, compute(old)),
                    WriteName(id.Name, updated), result(old, updated));
            case MemberExpression member:
                {
                    var obj = E.Variable(typeof(object), "target");
                    var key = E.Variable(typeof(object), "key");
                    var (objValue, keyValue, kind) = Access(member);
                    // A constant key stays a constant: the read and the write get inline caches (#1419).
                    var keyRef = keyValue is ConstantExpression ? keyValue : key;
                    return E.Block(typeof(object), [obj, key, old, updated],
                        E.Assign(obj, objValue),
                        E.Assign(key, keyValue),
                        E.Assign(old, GetAccess(kind, obj, keyRef)),
                        E.Assign(updated, compute(old)),
                        SetAccess(kind, obj, keyRef, updated),
                        result(old, updated));
                }

            default:
                throw new NotSupportedSyntaxException("This assignment target");
        }
    }

    private E Update(UpdateExpression update)
    {
        var op = update.Operator == "++" ? "+" : "-";
        var number = E.Variable(typeof(object), "number");
        return E.Block(typeof(object), [number], ReadModifyWrite(update.Argument,
            old => E.Block(typeof(object), E.Assign(number, E.Call(Op(nameof(Operations.ToNumeric)), old)), Step(number, op)),
            (_, updated) => update.Prefix ? updated : number));
    }

    private E AssignMember(MemberExpression member, Func<E, E> value, string op)
    {
        var obj = E.Variable(typeof(object), "target");
        var key = E.Variable(typeof(object), "key");
        var (objValue, keyValue, kind) = Access(member);
        return E.Block(typeof(object), [obj, key], E.Assign(obj, objValue), E.Assign(key, keyValue),
            SetAccess(kind, obj, keyValue is ConstantExpression ? keyValue : key, value(obj)));
    }

    private E Assignment(AssignmentExpression assignment)
    {
        var target = assignment.Left;
        while (target is ParenthesizedExpression p)
        {
            target = p.Expression;
        }

        if (assignment.Operator == "=")
        {
            return target switch
            {
                Identifier id => AssignIdentifier(id, NamedValue(assignment.Right, id.Name)),
                MemberExpression member => AssignMember(member, _ => Expr(assignment.Right), "="),
                ArrayPattern or ObjectPattern or ArrayExpression or ObjectExpression => DestructuringAssignment(target, assignment.Right),
                _ => throw new NotSupportedSyntaxException("This assignment target"),
            };
        }

        if (assignment.Operator is "&&=" or "||=" or "??=")
        {
            var logical = assignment.Operator[..2];
            return target switch
            {
                Identifier id => Logical(logical, ReadName(id.Name), () => AssignIdentifier(id, NamedValue(assignment.Right, id.Name))),
                MemberExpression member => LogicalMember(member, logical, assignment.Right),
                _ => throw new NotSupportedSyntaxException("This assignment target"),
            };
        }

        var op = assignment.Operator[..^1];
        return ReadModifyWrite(target, old => Binary(op, old, Expr(assignment.Right)));
    }

    private E AssignIdentifier(Identifier id, E value)
    {
        // Strict code assigning to an undeclared name throws before the value is evaluated only for globals: keep order simple.
        return WriteName(id.Name, value);
    }

    private E LogicalMember(MemberExpression member, string op, JsExpression right)
    {
        var obj = E.Variable(typeof(object), "target");
        var key = E.Variable(typeof(object), "key");
        var (objValue, keyValue, kind) = Access(member);
        return E.Block(typeof(object), [obj, key], E.Assign(obj, objValue), E.Assign(key, keyValue),
            Logical(op, GetAccess(kind, obj, key), () => SetAccess(kind, obj, key, Expr(right))));
    }
}
