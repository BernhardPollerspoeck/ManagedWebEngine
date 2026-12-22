using ManagedWebEngine.Script.Parser;
using E = System.Linq.Expressions.Expression;
using JsExpression = ManagedWebEngine.Script.Parser.Expression;

namespace ManagedWebEngine.Script.IL;

/// <summary>for-of and spread (#1406): the iterator protocol in the compiled code.</summary>
internal sealed partial class Compiler
{
    /// <summary>
    /// for-of: the right side is evaluated with the loop's lexical names in their temporal dead zone; each iteration gets a
    /// fresh scope. Leaving the loop early (break, return, a labelled continue or break of an outer statement) closes the
    /// iterator; a throw closes it too, and the thrown value wins over errors of its return().
    /// </summary>
    private E ForOf(ForOfStatement loop, IReadOnlyList<string> labels)
    {
        if (loop.Await)
        {
            return ForAwait(loop, labels);
        }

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

            setup.Add(E.Assign(record, E.Call(It(nameof(Iteration.GetIterator)), Expr(loop.Right))));
            var value = E.Field(record, nameof(IteratorRecord.Value));
            var usingDeclaration = IsUsing(loop.Left) ? (VariableDeclaration)loop.Left : null;
            var assign = loop.Left switch
            {
                VariableDeclaration { Declarations: [var declarator] } declaration when usingDeclaration is not null => E.Empty(),
                VariableDeclaration { Declarations: [var declarator] } declaration =>
                    Bind(declarator.Id, value, declaration.Kind == VariableKind.Var ? BindingMode.Var : BindingMode.Initialize),
                JsExpression target => Bind(target, value, BindingMode.Assign),
                _ => throw new NotSupportedSyntaxException("This for-of target"),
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
            var iteration = E.Block(typeof(void),
                E.Label(top),
                E.IfThen(E.Not(E.Call(It(nameof(Iteration.Step)), record)), E.Break(entry.Break)),
                scope is null ? E.Empty() : EnterScope(scope),
                assign,
                body,
                E.Label(entry.Continue!),
                E.Call(Rt(nameof(Runtime.Tick))),
                E.Goto(top));
            return E.Block(typeof(void),
                E.Block(typeof(void), setup),
                E.TryFinally(GuardIterator(record, iteration), E.Call(It(nameof(Iteration.Close)), record)),
                E.Label(entry.Break));
        }
        finally
        {
            _scope = outer;
        }
    }

    /// <summary>The elements of an array literal or the arguments of a call: a plain array unless one is spread.</summary>
    private E SpreadList(IReadOnlyList<JsExpression?> elements, string finish)
    {
        var list = E.Variable(typeof(List<object>), "list");
        var steps = new List<E> { E.Assign(list, E.Call(It(nameof(Iteration.NewList)))) };
        foreach (var element in elements)
        {
            steps.Add(element switch
            {
                null => E.Call(It(nameof(Iteration.Append)), list, E.Constant(Hole.Value, typeof(object))),
                SpreadElement spread => E.Call(It(nameof(Iteration.AppendSpread)), list, Expr(spread.Argument)),
                _ => E.Call(It(nameof(Iteration.Append)), list, Expr(element)),
            });
        }

        steps.Add(E.Call(It(finish), list));
        return E.Block([list], steps);
    }
}
