using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using E = System.Linq.Expressions.Expression;

namespace ManagedWebEngine.Script.IL;

/// <summary>
/// Turns the expression tree of a resumable function (an async function; generators in round 3) into a state machine
/// (contracts.md 9.102). Each suspension point (<see cref="Coroutine.AwaitMarker"/>) becomes "suspend and return" and a resume
/// label; the code's start dispatches on <see cref="Coroutine.State"/> to the label. Expression trees cannot jump into an
/// expression or into a try block, so:
/// <list type="bullet">
/// <item>an await inside an expression is spilled: the operands before it are evaluated into temporaries first and the await
/// becomes a statement of its own (as Roslyn does);</item>
/// <item>a try block with a resume point starts with a dispatch of its own, and the dispatch outside jumps to just before it;</item>
/// <item>a catch handler with an await runs after the try (the handler only stores the exception);</item>
/// <item>a .NET finally (the iterator close of for-of) does not run while the code unwinds to suspend.</item>
/// </list>
/// Then every variable becomes a box in <see cref="Coroutine.Locals"/>, so its value survives the suspension.
/// </summary>
internal sealed class ResumableLowering
{
    private static readonly MethodInfo AwaitMarker = typeof(Coroutine).GetMethod(nameof(Coroutine.AwaitMarker))!;
    private static readonly MethodInfo SuspendMethod = typeof(Coroutine).GetMethod(nameof(Coroutine.Suspend))!;
    private static readonly MethodInfo ResumedMethod = typeof(Coroutine).GetMethod(nameof(Coroutine.Resumed))!;
    private static readonly MethodInfo ResumedRawMethod = typeof(Coroutine).GetMethod(nameof(Coroutine.ResumedRaw))!;
    private static readonly MethodInfo YieldMarker = typeof(Coroutine).GetMethod(nameof(Coroutine.YieldMarker))!;
    private static readonly MethodInfo YieldDelegateMarker = typeof(Coroutine).GetMethod(nameof(Coroutine.YieldDelegateMarker))!;
    private static readonly MethodInfo StartMarker = typeof(Coroutine).GetMethod(nameof(Coroutine.StartMarker))!;

    private static int MarkerKind(MethodInfo method) =>
        method == AwaitMarker ? Coroutine.KindAwait
        : method == YieldMarker ? Coroutine.KindYield
        : method == YieldDelegateMarker ? Coroutine.KindDelegate
        : method == StartMarker ? Coroutine.KindStart
        : -1;
    private static readonly FieldInfo StateField = typeof(Coroutine).GetField(nameof(Coroutine.State))!;
    private static readonly FieldInfo SuspendingField = typeof(Coroutine).GetField(nameof(Coroutine.Suspending))!;
    private static readonly FieldInfo LocalsField = typeof(Coroutine).GetField(nameof(Coroutine.Locals))!;

    private readonly ParameterExpression _coroutine;
    private readonly LabelTarget _return;
    private readonly HashSet<ParameterExpression> _invariant;
    private readonly HashSet<E> _hasAwait = new(ReferenceEqualityComparer.Instance);
    private readonly List<ParameterExpression> _temps = [];
    private readonly HashSet<ParameterExpression> _spills = [];
    private readonly Stack<List<(int State, LabelTarget Label)>> _regions = new();
    private int _next = 1;

    private ResumableLowering(ParameterExpression coroutine, LabelTarget returnLabel, IEnumerable<ParameterExpression> parameters)
    {
        _coroutine = coroutine;
        _return = returnLabel;
        _invariant = [.. parameters, coroutine];
    }

    /// <summary>The body of the resumable function's lambda: <paramref name="body"/> (which ends with the return label) as a state machine.</summary>
    public static E Lower(E body, ParameterExpression coroutine, LabelTarget returnLabel, IEnumerable<ParameterExpression> parameters)
    {
        var lowering = new ResumableLowering(coroutine, returnLabel, parameters);
        new AwaitFinder(lowering._hasAwait).Visit(body);
        var root = new List<(int, LabelTarget)>();
        lowering._regions.Push(root);
        var lowered = lowering.LowerStatement(body);
        var list = new List<E> { Dispatch(coroutine, root) };
        list.Add(lowered);
        var machine = E.Block(body.Type, lowering._temps, list);
        return Hoisting.Hoist(machine, coroutine);
    }

    private bool Has(E? node) => node is not null && _hasAwait.Contains(node);

    private ParameterExpression Temp(Type type)
    {
        var temp = E.Variable(type, "spill");
        _temps.Add(temp);
        _spills.Add(temp);
        return temp;
    }

    private static E Dispatch(ParameterExpression coroutine, List<(int State, LabelTarget Label)> region) =>
        region.Count == 0
            ? E.Empty()
            : E.Switch(typeof(void), E.Field(coroutine, StateField), null, null,
                region.Select(r => E.SwitchCase(E.Goto(r.Label), E.Constant(r.State))));

    private static bool IsStatement(E node) => node.NodeType is ExpressionType.Block or ExpressionType.Conditional or ExpressionType.Loop
        or ExpressionType.Label or ExpressionType.Goto or ExpressionType.Try or ExpressionType.Switch;

    /// <summary>A node whose value is not used: where a resume label may stand.</summary>
    private E LowerStatement(E node)
    {
        if (!Has(node))
        {
            return node;
        }

        var pre = new List<E>();
        switch (node)
        {
            case BlockExpression block:
            {
                var list = new List<E>();
                for (var i = 0; i < block.Expressions.Count; i++)
                {
                    var child = block.Expressions[i];
                    if (i == block.Expressions.Count - 1 && block.Type != typeof(void))
                    {
                        list.Add(LowerValue(child, list));
                    }
                    else
                    {
                        AddStatement(child, list);
                    }
                }

                return E.Block(block.Type, block.Variables, list);
            }

            case ConditionalExpression conditional:
            {
                var test = LowerValue(conditional.Test, pre);
                pre.Add(E.Condition(test, LowerStatement(conditional.IfTrue), LowerStatement(conditional.IfFalse), typeof(void)));
                return E.Block(typeof(void), pre);
            }

            case LoopExpression loop:
                return E.Loop(LowerStatement(loop.Body), loop.BreakLabel, loop.ContinueLabel);
            case LabelExpression label:
            {
                var value = LowerValue(label.DefaultValue!, pre);
                pre.Add(E.Label(label.Target, value));
                return E.Block(label.Type, pre);
            }

            case GotoExpression jump:
            {
                var value = LowerValue(jump.Value!, pre);
                pre.Add(E.MakeGoto(jump.Kind, jump.Target, value, jump.Type));
                return E.Block(typeof(void), pre);
            }

            case TryExpression tryExpression:
                return LowerTry(tryExpression);
            case SwitchExpression switchExpression:
            {
                var value = LowerValue(switchExpression.SwitchValue, pre);
                pre.Add(E.Switch(typeof(void), value, switchExpression.DefaultBody is null ? null : LowerStatement(switchExpression.DefaultBody),
                    switchExpression.Comparison,
                    switchExpression.Cases.Select(c => E.SwitchCase(LowerStatement(c.Body), c.TestValues))));
                return E.Block(typeof(void), pre);
            }

            default:
                pre.Add(LowerValue(node, pre));
                return E.Block(typeof(void), pre);
        }
    }

    private void AddStatement(E child, List<E> list)
    {
        if (IsStatement(child))
        {
            list.Add(LowerStatement(child));
        }
        else
        {
            list.Add(LowerValue(child, list));
        }
    }

    /// <summary>A node whose value is used: the statements it needs first go to <paramref name="pre"/>, its value is returned.</summary>
    private E LowerValue(E node, List<E> pre)
    {
        if (!Has(node))
        {
            return node;
        }

        switch (node)
        {
            case MethodCallExpression call when MarkerKind(call.Method) is var kind && kind >= 0:
            {
                var operand = LowerValue(call.Arguments[0], pre);
                var state = _next++;
                var label = E.Label("resume" + state);
                _regions.Peek().Add((state, label));
                pre.Add(E.Return(_return, E.Call(_coroutine, SuspendMethod, operand, E.Constant(state), E.Constant(kind))));
                pre.Add(E.Label(label));
                var result = Temp(typeof(object));
                pre.Add(E.Assign(result, E.Call(_coroutine, kind == Coroutine.KindDelegate ? ResumedRawMethod : ResumedMethod)));
                return result;
            }

            case BlockExpression block:
            {
                _temps.AddRange(block.Variables);
                for (var i = 0; i < block.Expressions.Count - 1; i++)
                {
                    AddStatement(block.Expressions[i], pre);
                }

                var last = LowerValue(block.Expressions[^1], pre);
                if (block.Type == typeof(void) || last.Type == block.Type)
                {
                    return last;
                }

                return E.Convert(last, block.Type);
            }

            case ConditionalExpression conditional:
            {
                var test = LowerValue(conditional.Test, pre);
                if (conditional.Type == typeof(void))
                {
                    pre.Add(E.IfThenElse(test, LowerStatement(conditional.IfTrue), LowerStatement(conditional.IfFalse)));
                    return E.Empty();
                }

                var temp = Temp(conditional.Type);
                pre.Add(E.IfThenElse(test, AssignTo(temp, conditional.IfTrue), AssignTo(temp, conditional.IfFalse)));
                return temp;
            }

            case BinaryExpression { NodeType: ExpressionType.AndAlso or ExpressionType.OrElse, Method: null } logical when Has(logical.Right):
            {
                var temp = Temp(logical.Type);
                pre.Add(E.Assign(temp, LowerValue(logical.Left, pre)));
                pre.Add(E.IfThen(logical.NodeType == ExpressionType.AndAlso ? temp : E.Not(temp), AssignTo(temp, logical.Right)));
                return temp;
            }

            case BinaryExpression { NodeType: ExpressionType.Assign } assign:
            {
                switch (assign.Left)
                {
                    case ParameterExpression:
                        return assign.Update(assign.Left, null, LowerValue(assign.Right, pre));
                    case IndexExpression index:
                    {
                        var operands = Spill([index.Object, .. index.Arguments, assign.Right], pre, force: true);
                        var target = index.Update(operands[0]!, operands[1..^1]!);
                        return E.Assign(target, operands[^1]!);
                    }

                    case System.Linq.Expressions.MemberExpression member:
                    {
                        var operands = Spill([member.Expression, assign.Right], pre, force: true);
                        return E.Assign(member.Update(operands[0]), operands[1]!);
                    }

                    default:
                        throw Unsupported();
                }
            }

            case BinaryExpression binary when binary.NodeType is not (ExpressionType.AndAlso or ExpressionType.OrElse or ExpressionType.Coalesce):
            {
                var operands = Spill([binary.Left, binary.Right], pre);
                return binary.Update(operands[0]!, binary.Conversion, operands[1]!);
            }

            case System.Linq.Expressions.UnaryExpression unary when unary.NodeType is not (ExpressionType.PreIncrementAssign
                or ExpressionType.PostIncrementAssign or ExpressionType.PreDecrementAssign or ExpressionType.PostDecrementAssign):
                return unary.Update(LowerValue(unary.Operand, pre));
            case MethodCallExpression call:
            {
                var operands = Spill([call.Object, .. call.Arguments], pre);
                return call.Update(operands[0], operands[1..]!);
            }

            case InvocationExpression invocation:
            {
                var operands = Spill([invocation.Expression, .. invocation.Arguments], pre);
                return invocation.Update(operands[0]!, operands[1..]!);
            }

            case System.Linq.Expressions.NewExpression construct:
                return construct.Update(Spill([.. construct.Arguments], pre)!);
            case NewArrayExpression array:
                return array.Update(Spill([.. array.Expressions], pre)!);
            case IndexExpression index:
            {
                var operands = Spill([index.Object, .. index.Arguments], pre);
                return index.Update(operands[0]!, operands[1..]!);
            }

            case System.Linq.Expressions.MemberExpression member:
                return member.Update(LowerValue(member.Expression!, pre));
            case TypeBinaryExpression typeBinary:
                return typeBinary.Update(LowerValue(typeBinary.Expression, pre));
            default:
                if (IsStatement(node) && node.Type == typeof(void))
                {
                    pre.Add(LowerStatement(node));
                    return E.Empty();
                }

                throw Unsupported();
        }
    }

    private E AssignTo(ParameterExpression temp, E value)
    {
        var list = new List<E>();
        var lowered = LowerValue(value, list);
        list.Add(E.Assign(temp, lowered.Type == temp.Type ? lowered : E.Convert(lowered, temp.Type)));
        return E.Block(typeof(void), list);
    }

    /// <summary>
    /// The operands of one node in their order: those before the last one with an await are evaluated into temporaries
    /// first (all but the last with <paramref name="force"/>: the parts of an assignment's target).
    /// </summary>
    private E?[] Spill(E?[] operands, List<E> pre, bool force = false)
    {
        var last = -1;
        for (var i = 0; i < operands.Length; i++)
        {
            if (Has(operands[i]))
            {
                last = i;
            }
        }

        if (force && last >= 0)
        {
            last = Math.Max(last, operands.Length - 1);
        }

        var result = new E?[operands.Length];
        for (var i = 0; i < operands.Length; i++)
        {
            var operand = operands[i];
            if (operand is null || i > last)
            {
                result[i] = operand;
                continue;
            }

            var value = LowerValue(operand, pre);
            if (i < last && !IsInvariant(value))
            {
                var temp = Temp(value.Type);
                pre.Add(E.Assign(temp, value));
                value = temp;
            }

            result[i] = value;
        }

        return result;
    }

    private bool IsInvariant(E value) => value is ConstantExpression or DefaultExpression
        || (value is ParameterExpression parameter && (_invariant.Contains(parameter) || _spills.Contains(parameter)));

    private E LowerTry(TryExpression node)
    {
        if (Has(node.Finally) || Has(node.Fault) || node.Handlers.Any(h => h.Filter is not null && Has(h.Body)))
        {
            throw Unsupported();
        }

        var list = new List<E>();
        var region = new List<(int State, LabelTarget Label)>();
        _regions.Push(region);
        E body;
        try
        {
            body = LowerStatement(node.Body);
        }
        finally
        {
            _regions.Pop();
        }

        if (region.Count > 0)
        {
            var entry = E.Label("tryEntry");
            foreach (var (state, _) in region)
            {
                _regions.Peek().Add((state, entry));
            }

            body = E.Block(typeof(void), Dispatch(_coroutine, region), body);
            list.Add(E.Label(entry));
        }

        var handlers = new List<CatchBlock>();
        var deferred = new List<(int Index, CatchBlock Handler)>();
        ParameterExpression? caught = null;
        ParameterExpression? which = null;
        foreach (var handler in node.Handlers)
        {
            if (!Has(handler.Body))
            {
                handlers.Add(E.MakeCatchBlock(handler.Test, handler.Variable, E.Block(typeof(void), handler.Body), handler.Filter));
                continue;
            }

            caught ??= Temp(typeof(Exception));
            which ??= Temp(typeof(int));
            var variable = handler.Variable ?? E.Variable(handler.Test, "caught");
            deferred.Add((deferred.Count + 1, handler));
            handlers.Add(E.Catch(variable, E.Block(typeof(void), E.Assign(caught, variable), E.Assign(which, E.Constant(deferred.Count)))));
        }

        // A suspension unwinds through the try: its .NET finally (the iterator close of for-of) waits for the real end.
        var finallyBody = node.Finally is null || region.Count == 0 ? node.Finally : E.IfThen(E.Not(E.Field(_coroutine, SuspendingField)), node.Finally);
        var faultBody = node.Fault is null || region.Count == 0 ? node.Fault : E.IfThen(E.Not(E.Field(_coroutine, SuspendingField)), node.Fault);
        if (which is not null)
        {
            list.Insert(0, E.Assign(which, E.Constant(0)));
        }

        list.Add(faultBody is not null
            ? E.TryFault(E.Block(typeof(void), body), faultBody)
            : E.MakeTry(typeof(void), E.Block(typeof(void), body), finallyBody, null, handlers));
        foreach (var (index, handler) in deferred)
        {
            var steps = new List<E> { E.Assign(which!, E.Constant(0)) };
            var handlerBody = LowerStatement(handler.Body);
            if (handler.Variable is { } variable)
            {
                var replacement = Temp(variable.Type);
                steps.Add(E.Assign(replacement, E.Convert(caught!, variable.Type)));
                handlerBody = new Replace(variable, replacement).Visit(handlerBody);
            }

            steps.Add(handlerBody);
            list.Add(E.IfThen(E.Equal(which!, E.Constant(index)), E.Block(typeof(void), steps)));
        }

        list.Add(E.Empty());
        return E.Block(typeof(void), list);
    }

    private static NotSupportedSyntaxException Unsupported() => new("await in this position");

    /// <summary>Marks every node that contains a suspension point.</summary>
    private sealed class AwaitFinder(HashSet<E> marked) : ExpressionVisitor
    {
        private bool _found;

        public override E? Visit(E? node)
        {
            if (node is null)
            {
                return null;
            }

            var outer = _found;
            _found = false;
            base.Visit(node);
            if (node is MethodCallExpression call && MarkerKind(call.Method) >= 0)
            {
                _found = true;
            }

            if (_found)
            {
                marked.Add(node);
            }

            _found |= outer;
            return node;
        }

        protected override E VisitLambda<T>(Expression<T> node) => node;
    }

    private sealed class Replace(ParameterExpression from, E to) : ExpressionVisitor
    {
        protected override E VisitParameter(ParameterExpression node) => node == from ? to : node;
    }

    /// <summary>Every variable of a block becomes a <see cref="StrongBox{T}"/> in the coroutine's locals.</summary>
    private sealed class Hoisting : ExpressionVisitor
    {
        private readonly Dictionary<ParameterExpression, (int Index, ParameterExpression Box)> _boxes = [];

        public static E Hoist(BlockExpression machine, ParameterExpression coroutine)
        {
            var hoisting = new Hoisting();
            var body = hoisting.Visit(machine)!;
            var locals = E.Variable(typeof(object[]), "locals");
            var boxes = hoisting._boxes.Values.OrderBy(b => b.Index).ToList();
            var create = new List<E> { E.Assign(locals, E.NewArrayBounds(typeof(object), E.Constant(boxes.Count))), E.Assign(E.Field(coroutine, LocalsField), locals) };
            var load = new List<E> { E.Empty() };
            foreach (var (index, box) in boxes)
            {
                create.Add(E.Assign(box, E.New(box.Type)));
                create.Add(E.Assign(E.ArrayAccess(locals, E.Constant(index)), box));
                load.Add(E.Assign(box, E.Convert(E.ArrayAccess(locals, E.Constant(index)), box.Type)));
            }

            return E.Block(machine.Type, [locals, .. boxes.Select(b => b.Box)],
                E.Assign(locals, E.Field(coroutine, LocalsField)),
                E.IfThenElse(E.Equal(locals, E.Constant(null, typeof(object[]))), E.Block(typeof(void), create), E.Block(typeof(void), load)),
                body);
        }

        protected override E VisitBlock(BlockExpression node)
        {
            foreach (var variable in node.Variables)
            {
                if (!_boxes.ContainsKey(variable))
                {
                    _boxes[variable] = (_boxes.Count, E.Variable(typeof(StrongBox<>).MakeGenericType(variable.Type), variable.Name));
                }
            }

            return E.Block(node.Type, node.Expressions.Select(e => Visit(e)!));
        }

        protected override E VisitParameter(ParameterExpression node) =>
            _boxes.TryGetValue(node, out var box) ? E.Field(box.Box, "Value") : node;

        protected override E VisitLambda<T>(Expression<T> node) => node;
    }
}
