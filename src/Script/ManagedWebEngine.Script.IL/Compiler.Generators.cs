using ManagedWebEngine.Script.Parser;
using E = System.Linq.Expressions.Expression;

namespace ManagedWebEngine.Script.IL;

/// <summary>Generators, async generators and for await (#1414): yield points on the resumable state machine of #1411.</summary>
internal sealed partial class Compiler
{
    private static readonly System.Reflection.MethodInfo YieldMarkerMethod = typeof(Coroutine).GetMethod(nameof(Coroutine.YieldMarker))!;
    private static readonly System.Reflection.MethodInfo YieldDelegateMarkerMethod = typeof(Coroutine).GetMethod(nameof(Coroutine.YieldDelegateMarker))!;
    private static readonly System.Reflection.MethodInfo AwaitMarkerMethod = typeof(Coroutine).GetMethod(nameof(Coroutine.AwaitMarker))!;

    private static System.Reflection.MethodInfo Gen(string name) => typeof(GeneratorRuntime).GetMethod(name)!;

    /// <summary><c>yield</c>: in an async generator its operand is awaited first (27.6.3.8 AsyncGeneratorYield).</summary>
    private E Yield(YieldExpression yield)
    {
        if (yield.Delegate)
        {
            return YieldStar(yield.Argument!);
        }

        E value = yield.Argument is null ? UndefinedConstant : Expr(yield.Argument);
        if (_fn.AsyncGenerator)
        {
            value = E.Call(AwaitMarkerMethod, value);
        }

        return E.Call(YieldMarkerMethod, value);
    }

    /// <summary>
    /// <c>yield*</c> (15.5.5): each step calls the inner iterator's next, throw or return with what the generator was resumed
    /// with; a sync generator hands the inner result on as it is, an async one awaits it and yields its value.
    /// </summary>
    private E YieldStar(Parser.Expression argument)
    {
        var isAsync = _fn.AsyncGenerator;
        var record = E.Variable(typeof(IteratorRecord), "delegate");
        var received = E.Variable(typeof(object), "received");
        var inner = E.Variable(typeof(object), "inner");
        var result = E.Variable(typeof(object), "delegated");
        var done = E.Label("delegateDone");
        _fn.Locals.Add(record);
        _fn.Locals.Add(received);
        _fn.Locals.Add(inner);
        _fn.Locals.Add(result);
        E call = E.Call(Gen(nameof(GeneratorRuntime.DelegateCall)), record, received, E.Constant(isAsync));
        if (isAsync)
        {
            call = E.Call(AwaitMarkerMethod, call);
        }

        E yielded = isAsync ? E.Call(Gen(nameof(GeneratorRuntime.IteratorValue)), inner) : inner;
        return E.Block(typeof(object),
            E.Assign(record, isAsync
                ? E.Call(Gen(nameof(GeneratorRuntime.GetAsyncIterator)), Expr(argument))
                : E.Call(It(nameof(Iteration.GetIterator)), Expr(argument))),
            E.Assign(received, E.Constant(ResumeRecord.Start, typeof(object))),
            E.Loop(E.Block(typeof(void),
                E.Assign(inner, call),
                E.IfThen(E.Call(Gen(nameof(GeneratorRuntime.DelegateDone)), inner, received),
                    E.Block(typeof(void), E.Assign(result, E.Call(Gen(nameof(GeneratorRuntime.IteratorValue)), inner)), E.Break(done))),
                E.Assign(received, E.Call(YieldDelegateMarkerMethod, yielded)))),
            E.Label(done),
            result);
    }

    /// <summary>
    /// for await (14.7.5.6): each step awaits next()'s result; leaving the loop early calls the iterator's return() (its
    /// promise is not awaited).
    /// </summary>
    private E ForAwait(ForOfStatement loop, IReadOnlyList<string> labels)
    {
        var record = E.Variable(typeof(IteratorRecord), "iterator");
        _fn.Locals.Add(record);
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

            setup.Add(E.Assign(record, E.Call(Gen(nameof(GeneratorRuntime.GetAsyncIterator)), Expr(loop.Right))));
            var value = E.Field(record, nameof(IteratorRecord.Value));
            var usingDeclaration = IsUsing(loop.Left) ? (VariableDeclaration)loop.Left : null;
            var assign = loop.Left switch
            {
                VariableDeclaration { Declarations: [var declarator] } declaration when usingDeclaration is not null => E.Empty(),
                VariableDeclaration { Declarations: [var declarator] } declaration =>
                    Bind(declarator.Id, value, declaration.Kind == VariableKind.Var ? BindingMode.Var : BindingMode.Initialize),
                Parser.Expression target => Bind(target, value, BindingMode.Assign),
                _ => throw new NotSupportedSyntaxException("This for-await target"),
            };
            _fn.Jumps.Add(entry);
            // A using declaration in the head: each iteration's value is disposed at the end of that iteration.
            var body = usingDeclaration is null
                ? Statement(loop.Body)
                : DisposalScope(usingDeclaration.Kind == VariableKind.AwaitUsing, () => E.Block(typeof(void),
                    WriteName(((Identifier)usingDeclaration.Declarations[0].Id).Name, UsingValue(value, usingDeclaration.Kind), initialize: true),
                    Statement(loop.Body)));
            _fn.Jumps.Remove(entry);
            var top = E.Label("top");
            var step = E.Call(Gen(nameof(GeneratorRuntime.AsyncStepResult)), record,
                E.Call(AwaitMarkerMethod, E.Call(Gen(nameof(GeneratorRuntime.AsyncNext)), record)));
            var iteration = E.Block(typeof(void),
                E.Label(top),
                E.IfThen(E.Not(step), E.Break(entry.Break)),
                scope is null ? E.Empty() : EnterScope(scope),
                assign,
                body,
                E.Label(entry.Continue!),
                E.Call(Rt(nameof(Runtime.Tick))),
                E.Goto(top));
            return E.Block(typeof(void),
                E.Block(typeof(void), setup),
                E.TryFinally(GuardIterator(record, iteration), E.Call(Gen(nameof(GeneratorRuntime.CloseAsyncNoWait)), record)),
                E.Label(entry.Break));
        }
        finally
        {
            _scope = outer;
        }
    }
}
