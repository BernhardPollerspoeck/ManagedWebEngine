using System.Linq.Expressions;
using ManagedWebEngine.Script.Parser;
using E = System.Linq.Expressions.Expression;

namespace ManagedWebEngine.Script.IL;

/// <summary>
/// <c>using</c> and <c>await using</c> declarations (explicit resource management, #1470): a block, function body, module
/// body or loop that declares one is a disposal scope. Its code runs as the block of a try statement whose finally block
/// disposes the resources the declarations added (<see cref="DisposeCapability"/>), in reverse order, with the completion
/// of the block: a throw is suppressed by a later disposal error, a return, break or continue goes on after the disposal.
/// </summary>
internal sealed partial class Compiler
{
    /// <summary>The resources of the innermost disposal scope being compiled, which a using declaration adds to.</summary>
    private ParameterExpression? _disposables;

    /// <summary>The for statement being compiled is already in the disposal scope of the using declaration in its head.</summary>
    private bool _forUsingScope;

    private static bool IsUsing(Node? node) => node is VariableDeclaration { Kind: VariableKind.Using or VariableKind.AwaitUsing };

    private static bool DeclaresUsing(IEnumerable<Statement> statements, out bool async)
    {
        async = false;
        var any = false;
        foreach (var statement in statements)
        {
            var declaration = statement switch
            {
                VariableDeclaration d => d,
                ExportNamedDeclaration { Declaration: VariableDeclaration d } => d,
                _ => null,
            };
            if (IsUsing(declaration))
            {
                any = true;
                async |= declaration!.Kind == VariableKind.AwaitUsing;
            }
        }

        return any;
    }

    /// <summary>The value a using declaration binds: added to the scope's resources first.</summary>
    private E UsingValue(E value, VariableKind kind) =>
        E.Call(Rt(nameof(Runtime.AddDisposable)), _disposables!, value, E.Constant(kind == VariableKind.AwaitUsing));

    /// <summary>
    /// One iteration of a for-of or for await whose head declares a using binding: the value is added to the iteration's
    /// resources and bound, the body runs, and the value is disposed at the end of the iteration.
    /// </summary>
    private E UsingIteration(VariableDeclaration declaration, E value, Statement body) =>
        DisposalScope(declaration.Kind == VariableKind.AwaitUsing, () => E.Block(typeof(void),
            WriteName(((Identifier)declaration.Declarations[0].Id).Name, UsingValue(value, declaration.Kind), initialize: true),
            Statement(body)));

    /// <summary>
    /// The code <paramref name="compileBody"/> compiles, in a disposal scope (as <see cref="Try"/> does a finally block).
    /// With <paramref name="async"/> (an <c>await using</c> in it) each disposal's result is awaited.
    /// </summary>
    private E DisposalScope(bool async, Func<E> compileBody)
    {
        var disposables = E.Variable(typeof(DisposeCapability), "disposables");
        var pending = E.Variable(typeof(Exception), "pending");
        var frame = new FinallyFrame(_fn.Jumps.Count, false, pending);
        _fn.Locals.Add(disposables);
        _fn.Locals.Add(pending);
        _fn.Locals.Add(frame.Kind);
        _fn.Locals.Add(frame.Value);
        var outer = _disposables;
        _disposables = disposables;
        _fn.Finally.Add(frame);
        E body;
        try
        {
            body = compileBody();
        }
        finally
        {
            _fn.Finally.Remove(frame);
            _disposables = outer;
        }

        E dispose;
        if (!async)
        {
            dispose = E.Call(Rt(nameof(Runtime.DisposeScope)), disposables, pending);
        }
        else
        {
            var next = E.Variable(typeof(object), "next");
            var thrown = E.Variable(typeof(JsThrow), "thrown");
            var top = E.Label("disposeNext");
            var end = E.Label("disposeEnd");
            _fn.Locals.Add(next);
            dispose = E.Block(typeof(void),
                E.Call(Rt(nameof(Runtime.DisposeBegin)), disposables, pending),
                E.Label(top),
                E.Assign(next, E.Call(Rt(nameof(Runtime.DisposeNext)), disposables)),
                E.IfThen(E.ReferenceEqual(next, E.Constant(DisposeCapability.Done)), E.Goto(end)),
                E.TryCatch(
                    E.Block(typeof(void), E.Call(typeof(Coroutine).GetMethod(nameof(Coroutine.AwaitMarker))!, next)),
                    E.Catch(thrown, E.Call(Rt(nameof(Runtime.DisposeFailed)), disposables, thrown))),
                E.Goto(top),
                E.Label(end),
                E.Call(Rt(nameof(Runtime.DisposeEnd)), disposables));
        }

        var exception = E.Variable(typeof(Exception), "exception");
        var list = new List<E>
        {
            E.Assign(disposables, E.New(typeof(DisposeCapability))),
            E.Assign(frame.Kind, E.Constant(FinallyFrame.Normal)),
            E.Assign(pending, E.Constant(null, typeof(Exception))),
            // Every exception, a limit too, ends the scope; the disposal skips what is no JavaScript completion.
            E.TryCatch(E.Block(typeof(void), body),
                E.Catch(exception, E.Block(typeof(void), E.Assign(pending, exception), E.Assign(frame.Kind, E.Constant(FinallyFrame.Throw))))),
            E.Label(frame.Exit),
            dispose,
            E.IfThen(E.Equal(frame.Kind, E.Constant(FinallyFrame.Throw)), E.Call(Rt(nameof(Runtime.Rethrow)), pending)),
        };
        for (var i = 0; i < frame.Targets.Count; i++)
        {
            var (entry, isContinue) = frame.Targets[i];
            list.Add(E.IfThen(E.Equal(frame.Kind, E.Constant(FinallyFrame.FirstTarget + i)),
                Jump(entry, isContinue, entry is null ? frame.Value : null)));
        }

        list.Add(E.Empty());
        return E.Block(typeof(void), list);
    }
}
