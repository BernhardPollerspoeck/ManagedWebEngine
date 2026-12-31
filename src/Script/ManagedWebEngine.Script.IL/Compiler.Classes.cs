using System.Linq.Expressions;
using System.Reflection;
using ManagedWebEngine.Script.Parser;
using E = System.Linq.Expressions.Expression;
using JsExpression = ManagedWebEngine.Script.Parser.Expression;
using MemberExpression = ManagedWebEngine.Script.Parser.MemberExpression;

namespace ManagedWebEngine.Script.IL;

/// <summary>
/// Classes (#1407): ClassDefinitionEvaluation, private names, <c>super</c>, <c>new.target</c> and the this binding of
/// derived constructors. A class body opens a scope of its own with the inner class binding (const, in its TDZ until the
/// methods are defined) and one slot per private name (<c>#x</c>), filled with a fresh <see cref="PrivateName"/> each time
/// the class is evaluated; methods close over it like any function over its scope.
/// </summary>
internal sealed partial class Compiler
{
    private enum AccessKind
    {
        Plain,
        Private,
        Super,
    }

    private static MethodInfo Cr(string name) => typeof(ClassRuntime).GetMethod(name, BindingFlags.Public | BindingFlags.Static)
        ?? throw new MissingMethodException(nameof(ClassRuntime), name);

    private static MethodInfo Cb(string name) => typeof(ClassBuilder).GetMethod(name, BindingFlags.Public | BindingFlags.Instance)
        ?? throw new MissingMethodException(nameof(ClassBuilder), name);

    /// <summary>The this value: in a derived constructor (and arrows in it) checked against its TDZ.</summary>
    private E ThisValue()
    {
        for (var s = _scope; s is not null; s = s.Parent)
        {
            if (s.Names.ContainsKey("%this"))
            {
                var slot = Resolve("%this")!.Value.Slot;
                return s.DerivedThis ? E.Call(Cr(nameof(ClassRuntime.CheckThis)), slot) : slot;
            }
        }

        return _fn.This;
    }

    /// <summary>The nearest non-arrow function: its [[HomeObject]] for super.x, the class for super(...).</summary>
    private E CalleeRef() => Resolve("%callee")?.Slot ?? throw new NotSupportedSyntaxException("'super' outside of a method");

    private E PrivateRef(PrivateIdentifier name) =>
        Resolve("#" + name.Name)?.Slot ?? throw new NotSupportedSyntaxException($"The private name #{name.Name} outside of its class");

    /// <summary>The object and key of a member expression, and whether it is a property, a private name or super.</summary>
    private (E Obj, E Key, AccessKind Kind) Access(MemberExpression member)
    {
        if (member.Object is Super)
        {
            var key = member.Computed ? Expr(member.Property) : E.Constant(((Identifier)member.Property).Name, typeof(object));
            return (ThisValue(), key, AccessKind.Super);
        }

        return member.Property is PrivateIdentifier name
            ? (Expr(member.Object), PrivateRef(name), AccessKind.Private)
            : (Expr(member.Object), Key(member), AccessKind.Plain);
    }

    private E GetAccess(AccessKind kind, E obj, E key) => kind switch
    {
        AccessKind.Plain when key is ConstantExpression { Value: string name } && !JsObject.IsIndex(name) =>
            E.Call(E.Constant(new PropertyCache(name)), CacheGet, obj),
        AccessKind.Plain => E.Call(Op(nameof(Operations.GetIndexed)), obj, key),
        AccessKind.Private => E.Call(Cr(nameof(ClassRuntime.PrivateGet)), obj, key),
        _ => E.Call(Cr(nameof(ClassRuntime.SuperGet)), CalleeRef(), obj, key),
    };

    private E SetAccess(AccessKind kind, E obj, E key, E value) => kind switch
    {
        AccessKind.Plain when key is ConstantExpression { Value: string name } && !JsObject.IsIndex(name) =>
            E.Call(E.Constant(new PropertyCache(name)), CacheSet, obj, value, E.Constant(_fn.Strict)),
        AccessKind.Plain => E.Call(Op(nameof(Operations.SetIndexed)), obj, key, value, E.Constant(_fn.Strict)),
        AccessKind.Private => E.Call(Cr(nameof(ClassRuntime.PrivateSet)), obj, key, value),
        _ => E.Call(Cr(nameof(ClassRuntime.SuperSet)), CalleeRef(), obj, key, value, E.Constant(_fn.Strict)),
    };

    /// <summary><c>super(...)</c>: construct the parent with new.target, bind this, initialize the fields.</summary>
    private E SuperCall(CallExpression call)
    {
        var thisSlot = Resolve("%this")?.Slot ?? throw new NotSupportedSyntaxException("'super' outside of a constructor");
        var newTarget = Resolve("%newtarget")!.Value.Slot;
        var callee = CalleeRef();
        var result = E.Variable(typeof(object), "superResult");
        return E.Block(typeof(object), [result],
            E.Assign(result, E.Call(Cr(nameof(ClassRuntime.SuperConstruct)), callee, newTarget, CallArguments(call, call.Arguments))),
            E.Assign(thisSlot, E.Call(Cr(nameof(ClassRuntime.BindThis)), thisSlot, result)),
            E.Call(Cr(nameof(ClassRuntime.InitializeFields)), result, callee));
    }

    /// <summary>The key of a non-computed property name.</summary>
    private static string StaticKey(JsExpression key) => key switch
    {
        Identifier id => id.Name,
        Literal { Value: string s } => s,
        Literal { Value: double d } => Operations.NumberToString(d),
        Literal { Value: System.Numerics.BigInteger b } => b.ToString(System.Globalization.CultureInfo.InvariantCulture),
        _ => throw new NotSupportedSyntaxException("This property key"),
    };

    private static bool IsAnonymousFunctionDefinition(JsExpression? value) => value switch
    {
        FunctionExpression { Id: null } or ArrowFunctionExpression or ClassExpression { Id: null } => true,
        ParenthesizedExpression p => IsAnonymousFunctionDefinition(p.Expression),
        _ => false,
    };

    /// <summary>
    /// The source text of a method is its whole definition, key and get/set included, but without <c>static</c> and the
    /// whitespace and comments after it (Function.prototype.toString).
    /// </summary>
    private E WithSource(E function, Node definition)
    {
        if (_source is null || definition.End.Offset > _source.Length)
        {
            return function;
        }

        var start = definition.Start.Offset;
        if (definition is MethodDefinition { Static: true } && string.CompareOrdinal(_source, start, "static", 0, 6) == 0)
        {
            start = SkipTrivia(_source, start + 6);
        }

        return E.Call(Cr(nameof(ClassRuntime.WithSource)), function, E.Constant(_source[start..definition.End.Offset]));
    }

    /// <summary>The offset of the next token: past whitespace, line terminators and comments.</summary>
    private static int SkipTrivia(string source, int i)
    {
        while (i < source.Length)
        {
            if (char.IsWhiteSpace(source[i]) || source[i] == '\uFEFF')
            {
                i++;
            }
            else if (source[i] == '/' && i + 1 < source.Length && source[i + 1] == '*')
            {
                var end = source.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? source.Length : end + 2;
            }
            else if (source[i] == '/' && i + 1 < source.Length && source[i + 1] == '/')
            {
                while (i < source.Length && source[i] is not ('\n' or '\r' or '\u2028' or '\u2029'))
                {
                    i++;
                }
            }
            else
            {
                break;
            }
        }

        return i;
    }

    /// <summary>ClassDefinitionEvaluation; the value is the class's constructor.</summary>
    private E Class(Identifier? id, JsExpression? superClass, ClassBody body, string name, Node node)
    {
        var outer = _scope;
        var scope = new CompileScope(_scope, _fn);
        if (id is not null)
        {
            scope.Add(id.Name, true, true);
        }

        var privateNames = body.Body.Select(member => member switch
        {
            MethodDefinition { Key: PrivateIdentifier p } => p.Name,
            PropertyDefinition { Key: PrivateIdentifier p } => p.Name,
            _ => null,
        }).OfType<string>().Distinct().ToList();
        foreach (var privateName in privateNames)
        {
            scope.Add("#" + privateName, false, true);
        }

        // The class's decorators are evaluated before its definition, in the scope around it (#1470).
        var classDecorators = node switch
        {
            ClassDeclaration declaration => declaration.Decorators,
            ClassExpression expression => expression.Decorators,
            _ => [],
        };
        var decorated = classDecorators.Count > 0 || body.Body.Any(member => member is MethodDefinition { Decorators.Count: > 0 } or PropertyDefinition { Decorators.Count: > 0 });
        var classDecoratorValues = E.Variable(typeof(object[]), "classDecorators");
        E? evaluateClassDecorators = decorated ? E.Assign(classDecoratorValues, E.NewArrayInit(typeof(object), classDecorators.Select(Expr))) : null;
        scope.EnvVar = E.Variable(typeof(Env), "classEnv");
        _fn.Locals.Add(scope.EnvVar);
        if (decorated)
        {
            _fn.Locals.Add(classDecoratorValues);
        }

        _scope = scope;
        try
        {
            var builder = E.Variable(typeof(ClassBuilder), "classBuilder");
            var list = new List<E>();
            if (evaluateClassDecorators is not null)
            {
                list.Add(evaluateClassDecorators);
            }

            list.Add(EnterScope(scope));
            foreach (var privateName in privateNames)
            {
                list.Add(Assign(scope, "#" + privateName, E.Call(Cr(nameof(ClassRuntime.NewPrivateName)), E.Constant("#" + privateName))));
            }

            var derived = superClass is not null;
            list.Add(E.Assign(builder, E.Call(Cr(nameof(ClassRuntime.BeginClass)), E.Constant(derived),
                superClass is null ? UndefinedConstant : Expr(superClass))));

            var kind = derived ? FunctionKind.DerivedConstructor : FunctionKind.BaseConstructor;
            var constructorNode = body.Body.OfType<MethodDefinition>().FirstOrDefault(m => m.Kind == MethodKind.Constructor && !m.Static);
            var constructor = constructorNode is not null
                ? MakeFunction(constructorNode.Value, name, kind)
                : E.Call(Rt(nameof(Runtime.MakeFunction)), E.Constant(new FunctionTemplate(
                    derived ? ClassRuntime.DefaultDerivedConstructor : ClassRuntime.DefaultBaseConstructor, kind, name)), CurrentEnv(), CalleeOrNull());
            var source = _source is not null && node.End.Offset <= _source.Length ? _source[node.Start.Offset..node.End.Offset] : null;
            list.Add(E.Call(builder, Cb(nameof(ClassBuilder.SetConstructor)), constructor, E.Constant(name), E.Constant(source, typeof(string))));

            foreach (var member in body.Body)
            {
                var memberDecorators = member switch
                {
                    MethodDefinition method => method.Decorators,
                    PropertyDefinition field => field.Decorators,
                    _ => [],
                };
                if (memberDecorators.Count > 0)
                {
                    // Evaluated before the element's key; the next Define call takes them.
                    list.Add(E.Call(builder, Cb(nameof(ClassBuilder.SetDecorators)), E.NewArrayInit(typeof(object), memberDecorators.Select(Expr))));
                }

                switch (member)
                {
                    case MethodDefinition { Kind: MethodKind.Constructor, Static: false }:
                        break;
                    case MethodDefinition method:
                        {
                            var methodKind = method.Kind switch { MethodKind.Get => 1, MethodKind.Set => 2, _ => 0 };
                            if (method.Key is PrivateIdentifier privateKey)
                            {
                                list.Add(E.Call(builder, Cb(nameof(ClassBuilder.DefinePrivateMethod)), E.Constant(method.Static), PrivateRef(privateKey),
                                    WithSource(MakeFunction(method.Value, "#" + privateKey.Name, FunctionKind.Method), method), E.Constant(methodKind)));
                            }
                            else
                            {
                                var key = method.Computed ? Expr(method.Key) : E.Constant(StaticKey(method.Key), typeof(object));
                                var staticName = method.Computed ? string.Empty : StaticKey(method.Key);
                                list.Add(E.Call(builder, Cb(nameof(ClassBuilder.DefineMethod)), E.Constant(method.Static), key,
                                    WithSource(MakeFunction(method.Value, staticName, FunctionKind.Method), method), E.Constant(methodKind)));
                            }

                            break;
                        }

                    case PropertyDefinition field:
                        {
                            var key = field.Key is PrivateIdentifier privateKey
                                ? PrivateRef(privateKey)
                                : field.Computed ? Expr(field.Key) : E.Constant(StaticKey(field.Key), typeof(object));
                            E initializer = UndefinedConstant;
                            if (field.Value is not null)
                            {
                                // The initializer is a method of its own, called with the instance (or the class) as this.
                                var function = new FunctionExpression(null, [], new FunctionBody([new ReturnStatement(field.Value)]), false, false, true,
                                    field.ValueScope!);
                                initializer = MakeFunction(function, string.Empty, FunctionKind.Method, fieldInitializer: true);
                            }

                            list.Add(E.Call(builder, Cb(field.Accessor ? nameof(ClassBuilder.DefineAutoAccessor) : nameof(ClassBuilder.DefineField)),
                                E.Constant(field.Static), key, initializer, E.Constant(IsAnonymousFunctionDefinition(field.Value))));
                            break;
                        }

                    case StaticBlock block:
                        {
                            var function = new FunctionExpression(null, [], new FunctionBody(block.Body), false, false, true, block.Scope);
                            list.Add(E.Call(builder, Cb(nameof(ClassBuilder.DefineStaticBlock)), MakeFunction(function, string.Empty, FunctionKind.Method)));
                            break;
                        }
                }
            }

            if (decorated)
            {
                list.Add(E.Call(builder, Cb(nameof(ClassBuilder.ApplyDecorators)), classDecoratorValues, E.Constant(name)));
            }

            if (id is not null)
            {
                list.Add(Assign(scope, id.Name, E.Property(builder, nameof(ClassBuilder.Result))));
            }

            list.Add(E.Call(builder, Cb(nameof(ClassBuilder.Finish))));
            return E.Block(typeof(object), [builder], list);
        }
        finally
        {
            _scope = outer;
        }
    }
}
