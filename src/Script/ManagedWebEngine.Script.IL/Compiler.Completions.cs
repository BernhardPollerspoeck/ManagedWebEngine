using System.Linq.Expressions;
using ManagedWebEngine.Script.Parser;
using E = System.Linq.Expressions.Expression;

namespace ManagedWebEngine.Script.IL;

/// <summary>
/// A try statement with a finally block while its block and catch clause compile (<see cref="IsFinallyBlock"/> false), or
/// its finally block while that compiles (true). Expression trees cannot leave a .NET finally, so the finally block is not
/// one: it is ordinary code after the try, and the completion of the block (normal, a throw, a return, a break or a
/// continue to a target outside) waits in <see cref="Kind"/> until the finally block ran and then is dispatched.
/// </summary>
internal sealed class FinallyFrame(int jumpDepth, bool isFinallyBlock, ParameterExpression pending)
{
    /// <summary>The completions: none (normal), a throw, then 2 + the index of the target in <see cref="Targets"/>.</summary>
    public const int Normal = 0;

    public const int Throw = 1;

    public const int FirstTarget = 2;

    /// <summary>The number of jump targets around the try statement: a target below it lies outside.</summary>
    public int JumpDepth { get; } = jumpDepth;

    public bool IsFinallyBlock { get; } = isFinallyBlock;

    /// <summary>The exception the block ended with, or null.</summary>
    public ParameterExpression Pending { get; } = pending;

    public ParameterExpression Kind { get; } = E.Variable(typeof(int), "completion");

    /// <summary>The value of a pending return.</summary>
    public ParameterExpression Value { get; } = E.Variable(typeof(object), "completionValue");

    /// <summary>Where the block goes on a break, continue or return to outside: the start of the finally block.</summary>
    public LabelTarget Exit { get; } = E.Label("finally");

    /// <summary>The targets outside the block jumped to from inside: a return (no entry), a break or a continue.</summary>
    public List<(JumpEntry? Entry, bool IsContinue)> Targets { get; } = [];
}

internal sealed partial class Compiler
{
    /// <summary>
    /// A return (<paramref name="entry"/> null), break or continue. Leaving the block of a try statement with a finally block
    /// goes to its finally block first; leaving a finally block drops a pending JavaScript exception, but never a limit.
    /// </summary>
    private E Jump(JumpEntry? entry, bool isContinue, E? returnValue)
    {
        var list = new List<E>();
        ParameterExpression? value = null;
        if (entry is null)
        {
            value = E.Variable(typeof(object), "returnValue");
            list.Add(E.Assign(value, returnValue ?? UndefinedConstant));
        }

        var index = entry is null ? -1 : _fn.Jumps.IndexOf(entry);
        for (var i = _fn.Finally.Count - 1; i >= 0; i--)
        {
            var frame = _fn.Finally[i];
            if (index >= frame.JumpDepth)
            {
                break;
            }

            if (frame.IsFinallyBlock)
            {
                list.Add(E.Call(Rt(nameof(Runtime.RethrowIfNotScript)), frame.Pending));
                continue;
            }

            var target = frame.Targets.IndexOf((entry, isContinue));
            if (target < 0)
            {
                target = frame.Targets.Count;
                frame.Targets.Add((entry, isContinue));
            }

            list.Add(E.Assign(frame.Kind, E.Constant(FinallyFrame.FirstTarget + target)));
            if (value is not null)
            {
                list.Add(E.Assign(frame.Value, value));
            }

            list.Add(E.Goto(frame.Exit));
            return E.Block(typeof(void), value is null ? [] : [value], list);
        }

        list.Add(entry is null ? E.Return(_fn.Return, value) : isContinue ? E.Continue(entry.Continue!) : E.Break(entry.Break));
        return E.Block(typeof(void), value is null ? [] : [value], list);
    }

    private E Try(TryStatement statement)
    {
        if (statement.Finalizer is null)
        {
            return TryCatch(statement);
        }

        var pending = E.Variable(typeof(Exception), "pending");
        var frame = new FinallyFrame(_fn.Jumps.Count, false, pending);
        _fn.Locals.Add(pending);
        _fn.Locals.Add(frame.Kind);
        _fn.Locals.Add(frame.Value);
        E block;
        _fn.Finally.Add(frame);
        try
        {
            block = TryCatch(statement);
        }
        finally
        {
            _fn.Finally.Remove(frame);
        }

        E finalizer;
        var finallyBlock = new FinallyFrame(_fn.Jumps.Count, true, pending);
        _fn.Finally.Add(finallyBlock);
        try
        {
            finalizer = Statement(statement.Finalizer);
        }
        finally
        {
            _fn.Finally.Remove(finallyBlock);
        }

        var exception = E.Variable(typeof(Exception), "exception");
        var list = new List<E>
        {
            E.Assign(frame.Kind, E.Constant(FinallyFrame.Normal)),
            E.Assign(pending, E.Constant(null, typeof(Exception))),
            // Every exception, a limit too, runs the finally block, as a .NET finally would.
            E.TryCatch(E.Block(typeof(void), block),
                E.Catch(exception, E.Block(typeof(void), E.Assign(pending, exception), E.Assign(frame.Kind, E.Constant(FinallyFrame.Throw))))),
            E.Label(frame.Exit),
            finalizer,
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
