using System.Linq.Expressions;
using ManagedWebEngine.Script.Parser;
using E = System.Linq.Expressions.Expression;
using JsExpression = ManagedWebEngine.Script.Parser.Expression;
using MemberExpression = ManagedWebEngine.Script.Parser.MemberExpression;

namespace ManagedWebEngine.Script.IL;

/// <summary>Optional chaining and tagged templates.</summary>
internal sealed partial class Compiler
{
    private static readonly E TrueConstant = E.Constant(true, typeof(object));

    /// <summary>
    /// The links of an optional chain, innermost first: each passes its value on to <paramref name="rest"/>, the links after
    /// it. A <c>?.</c> whose left side is null or undefined skips all of them: the whole chain is <paramref name="shortValue"/>.
    /// </summary>
    private E Chain(JsExpression node, Func<E, E> rest, E shortValue)
    {
        switch (node)
        {
            case MemberExpression member when member.Object is not Super:
                return Chain(member.Object, target => Guarded(target, member.Optional, shortValue, t => rest(GetMember(t, member))), shortValue);
            case CallExpression call:
                {
                    if (call.Callee is ParenthesizedExpression { Expression: ChainExpression { Expression: MemberExpression chained } })
                    {
                        // (a?.b)?.(): the inner chain's object is the function's this.
                        var thisValue = E.Variable(typeof(object), "thisValue");
                        return E.Block(typeof(object), [thisValue], E.Assign(thisValue, UndefinedConstant),
                            Guarded(ChainedCallee(chained, thisValue), call.Optional, shortValue, function =>
                                rest(E.Call(Op(nameof(Operations.Call)), function, thisValue, CallArguments(call, call.Arguments), E.Constant(Describe(chained))))));
                    }

                    var callee = call.Callee is ParenthesizedExpression { Expression: MemberExpression inner } ? inner : call.Callee;
                    if (callee is MemberExpression member && member.Object is not Super)
                    {
                        // The function's this is the member's object.
                        return Chain(member.Object, target => Guarded(target, member.Optional, shortValue, t =>
                            Guarded(GetMember(t, member), call.Optional, shortValue, function =>
                                rest(E.Call(Op(nameof(Operations.Call)), function, t, CallArguments(call, call.Arguments), E.Constant(Describe(member)))))), shortValue);
                    }

                    return Chain(callee, value => Guarded(value, call.Optional, shortValue, function =>
                        rest(E.Call(Op(nameof(Operations.Call)), function, UndefinedConstant, CallArguments(call, call.Arguments), E.Constant(Describe(callee))))), shortValue);
                }

            default:
                return rest(Expr(node));
        }
    }

    /// <summary>The value in a temporary; when the link is optional and the value null or undefined, the short value instead.</summary>
    private static E Guarded(E value, bool optional, E shortValue, Func<E, E> body)
    {
        var temp = E.Variable(typeof(object), "link");
        return E.Block(typeof(object), [temp], E.Assign(temp, value),
            optional
                ? E.Condition(E.OrElse(E.TypeIs(temp, typeof(Undefined)), E.Equal(temp, E.Constant(null))), shortValue, body(temp), typeof(object))
                : body(temp));
    }

    /// <summary><c>(a?.b)()</c>: the parentheses end the chain, but the call keeps <c>a</c> as its this.</summary>
    private E CallParenthesizedChain(MemberExpression member, CallExpression call)
    {
        var thisValue = E.Variable(typeof(object), "thisValue");
        return E.Block(typeof(object), [thisValue], E.Assign(thisValue, UndefinedConstant),
            E.Call(Op(nameof(Operations.Call)), ChainedCallee(member, thisValue), thisValue, CallArguments(call, call.Arguments), E.Constant(Describe(member))));
    }

    /// <summary>The value of the chain <c>a?.b</c> in parentheses, keeping <c>a</c> in <paramref name="thisValue"/>.</summary>
    private E ChainedCallee(MemberExpression member, ParameterExpression thisValue) =>
        Chain(member.Object, target => Guarded(target, member.Optional, UndefinedConstant,
            t => E.Block(typeof(object), E.Assign(thisValue, t), GetMember(t, member))), UndefinedConstant);

    /// <summary><c>delete a?.b</c>: true when the chain short-circuits.</summary>
    private E DeleteChain(MemberExpression member) =>
        Chain(member.Object, target => Guarded(target, member.Optional, TrueConstant,
            t => Box(E.Call(Op(nameof(Operations.Delete)), t, Key(member), E.Constant(_fn.Strict)))), TrueConstant);

    /// <summary>
    /// <c>tag`a${b}c`</c>: the tag is called with the site's template object (one per realm and source location, frozen,
    /// with its frozen raw strings) and the substitutions; a member tag gets its object as this.
    /// </summary>
    private E TaggedTemplate(TaggedTemplateExpression tagged)
    {
        var arguments = E.NewArrayInit(typeof(object),
            [E.Call(Rt(nameof(Runtime.GetTemplateObject)), E.Constant(tagged.Quasi)), .. tagged.Quasi.Expressions.Select(Expr)]);
        var tag = tagged.Tag is ParenthesizedExpression { Expression: MemberExpression inner } ? inner : tagged.Tag;
        if (tag is MemberExpression member && member.Object is not Super)
        {
            var target = E.Variable(typeof(object), "target");
            var function = E.Variable(typeof(object), "tag");
            return E.Block(typeof(object), [target, function], E.Assign(target, Expr(member.Object)), E.Assign(function, GetMember(target, member)),
                E.Call(Op(nameof(Operations.Call)), function, target, arguments, E.Constant(Describe(member))));
        }

        var callee = E.Variable(typeof(object), "tag");
        return E.Block(typeof(object), [callee], E.Assign(callee, Expr(tag)),
            E.Call(Op(nameof(Operations.Call)), callee, UndefinedConstant, arguments, E.Constant(Describe(tag))));
    }
}
