using ManagedWebEngine.Script.Parser;

namespace ManagedWebEngine.Script.IL;

/// <summary>The compiled code of a function or script: <paramref name="callee"/> is null for a script.</summary>
internal delegate object FunctionCode(ScriptFunctionObject? callee, object thisValue, object[] arguments);

internal enum FunctionKind
{
    Normal,
    Arrow,
    Method,
}

/// <summary>
/// What every function object of one function literal shares: the AST, the compile-time scope it was written in, and its
/// code, compiled on the first call (lazy compilation) and shared by every realm that runs the same script text.
/// </summary>
internal sealed class FunctionTemplate
{
    private readonly Lazy<FunctionCode> _code;
    private readonly int? _sourceStart;

    public FunctionTemplate(IFunction node, CompileScope? outer, FunctionKind kind, string name, string source, int? sourceStart = null)
    {
        Source = source;
        _sourceStart = sourceStart;
        Node = node;
        Kind = kind;
        Name = name;
        Length = node.Params.TakeWhile(p => p is Identifier).Count();
        _code = new Lazy<FunctionCode>(() => Compiler.CompileFunction(this, outer), LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public IFunction Node { get; }

    /// <summary>The text of the whole script the function was written in.</summary>
    public string Source { get; }

    /// <summary>The function's own source text, for Function.prototype.toString.</summary>
    public string SourceText => Node is Node node && node.End.Offset <= Source.Length
        ? Source[(_sourceStart ?? node.Start.Offset)..node.End.Offset]
        : $"function {Name}() {{ [native code] }}";

    public FunctionKind Kind { get; }

    public string Name { get; }

    public int Length { get; }

    public FunctionCode Code => _code.Value;
}

/// <summary>A function written in script: its template and the scope it closes over.</summary>
internal sealed class ScriptFunctionObject : JsFunction
{
    public ScriptFunctionObject(Realm realm, FunctionTemplate template, Env? closure) : base(realm.FunctionPrototype)
    {
        Template = template;
        Closure = closure;
        DefineOwn("length", new PropertySlot((double)template.Length, PropertyFlags.Configurable));
        DefineOwn("name", new PropertySlot(template.Name, PropertyFlags.Configurable));
        if (template.Kind == FunctionKind.Normal && !template.Node.Strict)
        {
            // As V8: a sloppy function has own caller and arguments (null), so Function.prototype's throwing accessors
            // apply only to strict functions.
            DefineOwn("caller", new PropertySlot(null!, PropertyFlags.None));
            DefineOwn("arguments", new PropertySlot(null!, PropertyFlags.None));
        }

        if (template.Kind == FunctionKind.Normal)
        {
            var prototype = new JsObject(realm.ObjectPrototype);
            prototype.DefineOwn("constructor", new PropertySlot(this, PropertyFlags.Writable | PropertyFlags.Configurable));
            DefineOwn("prototype", new PropertySlot(prototype, PropertyFlags.Writable));
        }
    }

    public FunctionTemplate Template { get; }

    public Env? Closure { get; }

    public override bool IsConstructor => Template.Kind == FunctionKind.Normal;

    public override object Call(object thisValue, object[] arguments)
    {
        var realm = Operations.CurrentRealm!;
        if (Template.Kind != FunctionKind.Arrow && !Template.Node.Strict)
        {
            thisValue = thisValue is null or Undefined ? realm.GlobalObject : thisValue is JsObject ? thisValue : Operations.ToObject(thisValue);
        }

        realm.EnterCall();
        try
        {
            return Template.Code(this, thisValue, arguments);
        }
        finally
        {
            realm.ExitCall();
        }
    }

    public override object Construct(object[] arguments, JsFunction newTarget)
    {
        if (!IsConstructor)
        {
            throw Operations.TypeError($"{Template.Name} is not a constructor");
        }

        return base.Construct(arguments, newTarget);
    }
}
