using System.Linq.Expressions;
using System.Reflection;
using ManagedWebEngine.Script.Parser;
using E = System.Linq.Expressions.Expression;

namespace ManagedWebEngine.Script.IL;

/// <summary>Compiled eval code: the caller's environment in (null for an indirect eval), the completion value out.</summary>
internal delegate object EvalCode(Env? caller);

/// <summary>
/// The dynamic mode of the compiler (contracts.md 9.102): direct eval and with. Every environment knows the names of its
/// slots; a name whose lookup passes a scope where names can appear at run time (a with object, the vars a sloppy direct
/// eval declares, the caller of eval code) is resolved at run time by walking the environments. Names found before such a
/// scope, and every name of a function without direct eval or with, keep their fixed slot.
/// </summary>
internal sealed partial class Compiler
{
    private static readonly ConstructorInfo EnvConstructor = typeof(Env).GetConstructor([typeof(Env), typeof(int), typeof(CompileScope)])!;

    /// <summary>The completion value of eval code; null outside eval code.</summary>
    private ParameterExpression? _completion;

    /// <summary>Compiling a parameter's default value: eval there must not declare a var named arguments.</summary>
    private bool _inParameters;

    private static E NewEnv(E parent, int size, CompileScope scope) => E.New(EnvConstructor, parent, E.Constant(size), E.Constant(scope));

    /// <summary>Compiles eval code (direct or indirect); its free names are resolved at run time in the caller's environments.</summary>
    public static EvalCode CompileEval(Parser.Program program, string? source = null, DebugScript? debug = null)
    {
        var strict = program.Strict;
        var fn = new FunctionContext(strict);
        var boundary = new CompileScope(null, null) { Dynamic = true, EvalBoundary = true };
        // Strict eval code has its own variable environment; sloppy eval code declares its vars in the caller's.
        var scope = new CompileScope(boundary, fn) { VarScope = strict };
        var completion = E.Variable(typeof(object), "completion");
        var compiler = new Compiler(fn, scope, source) { _completion = completion, _debug = debug };
        var caller = E.Parameter(typeof(Env), "caller");
        var env = E.Variable(typeof(Env), "evalEnv");
        scope.EnvVar = env;
        var varNames = program.Scope.VarNames.ToArray();
        if (strict)
        {
            foreach (var name in varNames)
            {
                scope.Add(name, false, false);
            }
        }

        foreach (var declaration in program.Scope.Declarations.Where(d => d.Lexical))
        {
            scope.Add(declaration.Name, true, declaration.Kind == DeclarationKind.Const);
        }

        var statements = new List<E>();
        if (!strict && varNames.Length > 0)
        {
            var functionNames = program.Body.OfType<FunctionDeclaration>().Select(f => f.Id!.Name).Distinct().ToArray();
            statements.Add(E.Call(Rt(nameof(Runtime.EvalDeclareVars)), caller, E.Constant(varNames), E.Constant(functionNames)));
        }

        foreach (var function in program.Body.OfType<FunctionDeclaration>())
        {
            var value = compiler.MakeFunction(function, function.Id!.Name);
            statements.Add(strict
                ? compiler.Assign(scope, function.Id.Name, value)
                : E.Call(Rt(nameof(Runtime.EvalDeclareFunction)), caller, E.Constant(function.Id.Name), value));
        }

        foreach (var statement in program.Body)
        {
            statements.Add(compiler.Statement(statement));
        }

        var body = new List<E> { E.Assign(env, NewEnv(caller, scope.Names.Count, scope)), E.Assign(completion, UndefinedConstant) };
        foreach (var (_, (index, lexical, _)) in scope.Names)
        {
            body.Add(E.Assign(E.ArrayAccess(E.Field(env, SlotsField), E.Constant(index)), E.Constant(lexical ? Hole.Value : Undefined.Value, typeof(object))));
        }

        body.AddRange(statements);
        body.Add(E.Label(fn.Return, UndefinedConstant));
        body.Add(completion);
        var block = E.Block(typeof(object), [env, completion, .. fn.Locals], body);
        return E.Lambda<EvalCode>(block, "eval", [caller]).Compile();
    }

    /// <summary>Whether a name is resolved at run time: it is not declared before a scope where names can appear.</summary>
    private bool NeedsDynamic(string name)
    {
        var self = name == "%this";
        for (var s = _scope; s is not null; s = s.Parent)
        {
            if (s.Names.ContainsKey(name))
            {
                return false;
            }

            if (self ? s.EvalBoundary : s.Dynamic)
            {
                return true;
            }
        }

        return false;
    }

    private E Statement(Statement statement)
    {
        if (AnnexBAssignment(statement) is { } annexB)
        {
            return annexB;
        }

        var compiled = StatementCore(statement);
        if (_debug is not null && statement is not (BlockStatement or EmptyStatement or DebuggerStatement))
        {
            // A sequence point (Debugger.cs): the debugger may pause before the statement.
            compiled = E.Block(typeof(void), E.Call(Rt(nameof(Runtime.DebugStep)), E.Constant(NewDebugPoint(statement)), CurrentEnv()), compiled);
        }

        // eval's completion value: a statement with a value of its own starts as undefined (UpdateEmpty(..., undefined)).
        return _completion is not null && statement is IfStatement or WhileStatement or DoWhileStatement or ForStatement
            or ForInStatement or ForOfStatement or SwitchStatement or TryStatement or WithStatement
            ? E.Block(typeof(void), E.Assign(_completion, UndefinedConstant), compiled)
            : compiled;
    }

    private E Completion(E value) => _completion is null ? value : E.Assign(_completion, value);

    private E With(WithStatement statement)
    {
        var target = E.Call(Rt(nameof(Runtime.WithObject)), Expr(statement.Object));
        var outer = _scope;
        var scope = new CompileScope(_scope, _fn) { Dynamic = true };
        scope.EnvVar = E.Variable(typeof(Env), "withEnv");
        _fn.Locals.Add(scope.EnvVar);
        var enter = E.Assign(scope.EnvVar, E.Call(Rt(nameof(Runtime.WithEnv)), ParentEnvOf(scope), target, E.Constant(scope)));
        _scope = scope;
        try
        {
            return E.Block(typeof(void), enter, Statement(statement.Body));
        }
        finally
        {
            _scope = outer;
        }
    }

    private E Dynamic(E lookup)
    {
        _fn.UsesDynamicLookups = true;
        return lookup;
    }

    private E DynamicGet(string name) => Dynamic(E.Call(Rt(nameof(Runtime.LookupGet)), CurrentEnv(), E.Constant(name), E.Constant(_fn.Strict)));

    private E DynamicSet(string name, E value) => Dynamic(
        E.Call(Rt(nameof(Runtime.LookupSet)), CurrentEnv(), E.Constant(name), value, E.Constant(_fn.Strict)));

    private E DynamicThis() => Dynamic(E.Call(Rt(nameof(Runtime.LookupThis)), CurrentEnv()));

    private E DynamicTypeOf(string name) => Dynamic(E.Call(Rt(nameof(Runtime.LookupTypeOf)), CurrentEnv(), E.Constant(name)));

    private E DynamicDelete(string name) => Dynamic(Box(E.Call(Rt(nameof(Runtime.LookupDelete)), CurrentEnv(), E.Constant(name))));

    /// <summary>A call of a name resolved at run time: a function found on a with object is called with the object as this.</summary>
    private E DynamicCall(string name, CallExpression call)
    {
        _fn.UsesDynamicLookups = true;
        var callee = E.Variable(typeof(ValueTuple<object, object>), "callee");
        return E.Block(typeof(object), [callee],
            E.Assign(callee, E.Call(Rt(nameof(Runtime.LookupCallee)), CurrentEnv(), E.Constant(name))),
            E.Call(Op(nameof(Operations.Call)), E.Field(callee, "Item1"), E.Field(callee, "Item2"), CallArguments(call, call.Arguments), E.Constant(name)));
    }

    /// <summary><c>eval(...)</c>: a direct eval when the name is the realm's eval function, else an ordinary call.</summary>
    private E DirectEval(CallExpression call)
    {
        var callee = E.Variable(typeof(ValueTuple<object, object>), "callee");
        var lookup = NeedsDynamic("eval")
            ? (E)E.Call(Rt(nameof(Runtime.LookupCallee)), CurrentEnv(), E.Constant("eval"))
            : E.New(typeof(ValueTuple<object, object>).GetConstructor([typeof(object), typeof(object)])!, ReadName("eval"), UndefinedConstant);
        return E.Block(typeof(object), [callee],
            E.Assign(callee, lookup),
            E.Call(Rt(nameof(Runtime.CallEval)), E.Field(callee, "Item1"), E.Field(callee, "Item2"), CallArguments(call, call.Arguments), CurrentEnv(),
                E.Constant(_fn.Strict), E.Constant(_inParameters)));
    }
}
