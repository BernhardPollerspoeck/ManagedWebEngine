using System.Reflection;
using ManagedWebEngine.Script.Parser;
using E = System.Linq.Expressions.Expression;
using JsExpression = ManagedWebEngine.Script.Parser.Expression;
using MemberExpression = ManagedWebEngine.Script.Parser.MemberExpression;
using ParameterExpression = System.Linq.Expressions.ParameterExpression;

namespace ManagedWebEngine.Script.IL;

/// <summary>How a destructuring target is written: an assignment, a var binding, or the initialization of a let, const, parameter or catch binding.</summary>
internal enum BindingMode
{
    Assign,
    Var,
    Initialize,
}

/// <summary>Destructuring of all forms (#1406): binding and assignment patterns, defaults, holes, nesting and rest.</summary>
internal sealed partial class Compiler
{
    private static MethodInfo It(string name) => typeof(Iteration).GetMethod(name, BindingFlags.Public | BindingFlags.Static)
        ?? throw new MissingMethodException(nameof(Iteration), name);

    private static JsExpression Unparen(JsExpression expression)
    {
        while (expression is ParenthesizedExpression p)
        {
            expression = p.Expression;
        }

        return expression;
    }

    /// <summary>Binds <paramref name="target"/> (a name, a member in assignments, or a pattern) to <paramref name="value"/>, evaluated once.</summary>
    private E Bind(JsExpression target, E value, BindingMode mode)
    {
        switch (Unparen(target))
        {
            case Identifier id:
                return E.Block(typeof(void), WriteName(id.Name, Box(value), initialize: mode == BindingMode.Initialize));
            case MemberExpression member when mode == BindingMode.Assign:
                return E.Block(typeof(void), AssignMember(member, _ => Box(value), "="));
            case ArrayPattern array:
                return BindArray(array.Elements, value, mode);
            case ArrayExpression array:
                return BindArray(array.Elements, value, mode);
            case ObjectPattern obj:
                return BindObject(obj.Properties, value, mode);
            case ObjectExpression obj:
                return BindObject(obj.Properties, value, mode);
            case AssignmentPattern:
                return BindElement(target, () => Box(value), mode);
            default:
                throw new NotSupportedSyntaxException("This destructuring target");
        }
    }

    /// <summary>
    /// One element of a pattern, with its default: a member target's object and key are evaluated before the value is
    /// produced (the order of IteratorDestructuringAssignmentEvaluation and KeyedDestructuringAssignmentEvaluation).
    /// </summary>
    private E BindElement(JsExpression element, Func<E> produce, BindingMode mode)
    {
        var target = Unparen(element);
        JsExpression? defaultValue = null;
        if (target is AssignmentPattern withDefault)
        {
            target = Unparen(withDefault.Left);
            defaultValue = withDefault.Right;
        }

        E WithDefault()
        {
            if (defaultValue is null)
            {
                return Box(produce());
            }

            var produced = E.Variable(typeof(object), "produced");
            var fallback = target is Identifier name ? NamedValue(defaultValue, name.Name) : Expr(defaultValue);
            return E.Block(typeof(object), [produced], E.Assign(produced, Box(produce())),
                E.Condition(E.TypeIs(produced, typeof(Undefined)), fallback, produced, typeof(object)));
        }

        switch (target)
        {
            case Identifier id:
                return E.Block(typeof(void), WriteName(id.Name, WithDefault(), initialize: mode == BindingMode.Initialize));
            case MemberExpression member when mode == BindingMode.Assign:
                {
                    var obj = E.Variable(typeof(object), "target");
                    var key = E.Variable(typeof(object), "key");
                    return E.Block(typeof(void), [obj, key], E.Assign(obj, Expr(member.Object)), E.Assign(key, Key(member)),
                        E.Call(Op(nameof(Operations.SetIndexed)), obj, key, WithDefault(), E.Constant(_fn.Strict)));
                }

            default:
                {
                    var nested = E.Variable(typeof(object), "nested");
                    return E.Block(typeof(void), [nested], E.Assign(nested, WithDefault()), Bind(target, nested, mode));
                }
        }
    }

    /// <summary>An array pattern: iterates the value; closes the iterator when the pattern ends early or a step throws.</summary>
    private E BindArray(IReadOnlyList<JsExpression?> elements, E value, BindingMode mode)
    {
        var record = E.Variable(typeof(IteratorRecord), "iterator");
        var steps = new List<E>();
        foreach (var element in elements)
        {
            switch (element)
            {
                case null:
                    steps.Add(E.Call(It(nameof(Iteration.Skip)), record));
                    break;
                case RestElement rest:
                    steps.Add(BindElement(rest.Argument, () => E.Call(It(nameof(Iteration.Rest)), record), mode));
                    break;
                case SpreadElement spread:
                    steps.Add(BindElement(spread.Argument, () => E.Call(It(nameof(Iteration.Rest)), record), mode));
                    break;
                default:
                    steps.Add(BindElement(element, () => E.Call(It(nameof(Iteration.StepOrUndefined)), record), mode));
                    break;
            }
        }

        steps.Add(E.Empty());
        return E.Block(typeof(void), [record],
            E.Assign(record, E.Call(It(nameof(Iteration.GetIterator)), Box(value))),
            GuardIterator(record, E.Block(typeof(void), steps)),
            E.Call(It(nameof(Iteration.Close)), record));
    }

    /// <summary>
    /// Runs <paramref name="body"/>; a thrown JavaScript value closes the iterator (errors of its return() dropped) and goes
    /// on; any other exception (a limit) marks it done without running script.
    /// </summary>
    private static E GuardIterator(ParameterExpression record, E body)
    {
        var thrown = E.Variable(typeof(JsThrow), "thrown");
        var other = E.Variable(typeof(Exception), "other");
        return E.TryCatch(body,
            E.Catch(thrown, E.Block(typeof(void), E.Call(It(nameof(Iteration.CloseOnThrow)), record), E.Rethrow())),
            E.Catch(other, E.Block(typeof(void), E.Call(It(nameof(Iteration.Abandon)), record), E.Rethrow())));
    }

    /// <summary>An object pattern: each property by its key, then the rest without the keys named before it.</summary>
    private E BindObject(IReadOnlyList<Node> properties, E value, BindingMode mode)
    {
        var source = E.Variable(typeof(object), "source");
        var variables = new List<ParameterExpression> { source };
        var keys = new List<ParameterExpression>();
        var list = new List<E> { E.Assign(source, E.Call(Op(nameof(Operations.RequireObjectCoercible)), Box(value))) };
        foreach (var node in properties)
        {
            switch (node)
            {
                case Property property:
                    {
                        var key = E.Variable(typeof(object), "key");
                        variables.Add(key);
                        keys.Add(key);
                        list.Add(E.Assign(key, property.Computed
                            ? E.Call(Op(nameof(Operations.ToPropertyKey)), Expr(property.Key))
                            : E.Constant(StaticKey(property.Key), typeof(object))));
                        list.Add(BindElement(property.Value, () => E.Call(Op(nameof(Operations.GetIndexed)), source, key), mode));
                        break;
                    }

                case RestElement or SpreadElement:
                    {
                        var argument = node is RestElement rest ? rest.Argument : ((SpreadElement)node).Argument;
                        var excluded = E.NewArrayInit(typeof(object), keys);
                        list.Add(BindElement(argument, () => E.Call(It(nameof(Iteration.ObjectRest)), source, excluded), mode));
                        break;
                    }

                default:
                    throw new NotSupportedSyntaxException("This destructuring property");
            }
        }

        list.Add(E.Empty());
        return E.Block(typeof(void), variables, list);
    }

    /// <summary>The key of a non-computed property name.</summary>
    private static string StaticKey(JsExpression key) => key switch
    {
        Identifier id => id.Name,
        Literal { Value: string s } => s,
        Literal { Value: double d } => Operations.NumberToString(d),
        _ => throw new NotSupportedSyntaxException("This property key"),
    };

    /// <summary>A destructuring assignment expression: its value is the right-hand side.</summary>
    private E DestructuringAssignment(JsExpression pattern, JsExpression right)
    {
        var value = E.Variable(typeof(object), "value");
        return E.Block(typeof(object), [value], E.Assign(value, Expr(right)), Bind(pattern, value, BindingMode.Assign), value);
    }
}
