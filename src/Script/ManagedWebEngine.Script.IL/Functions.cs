using ManagedWebEngine.Script.Parser;

namespace ManagedWebEngine.Script.IL;

/// <summary>
/// The compiled code of a function or script: <paramref name="callee"/> is null for a script; <paramref name="newTarget"/> is
/// undefined for a call, the constructor <c>new</c> named for a construct.
/// </summary>
internal delegate object FunctionCode(ScriptFunctionObject? callee, object thisValue, object[] arguments, object newTarget);

internal enum FunctionKind
{
    Normal,
    Arrow,
    Method,

    /// <summary>The constructor of a class without <c>extends</c>: <c>this</c> is made before its body runs.</summary>
    BaseConstructor,

    /// <summary>The constructor of a class with <c>extends</c>: <c>this</c> is bound by <c>super(...)</c>.</summary>
    DerivedConstructor,
}

/// <summary>
/// What every function object of one function literal shares: the AST, the compile-time scope it was written in, and its
/// code, compiled on the first call (lazy compilation) and shared by every realm that runs the same script text.
/// </summary>
internal sealed class FunctionTemplate
{
    private readonly Lazy<ResumableCode>? _resumable;
    private readonly int? _sourceStart;
    private readonly CompileScope? _outer;
    private readonly Lock _tiers = new();

    // The tiers of the code (#1650): the expression tree is built on the first call and, unless the body has a loop, interpreted
    // for that call; the second call compiles the same tree to machine code, which every later call runs.
    private FunctionCode? _compiled;
    private FunctionCode? _interpreted;
    private System.Linq.Expressions.Expression<FunctionCode>? _tree;

    public FunctionTemplate(IFunction node, CompileScope? outer, FunctionKind kind, string name, string? source = null, int? sourceStart = null)
    {
        Source = source;
        _sourceStart = sourceStart;
        Node = node;
        Kind = kind;
        Name = name;
        Strict = node.Strict;
        Length = node.Params.TakeWhile(p => p is not (AssignmentPattern or RestElement)).Count();
        _outer = outer;
        IsAsync = node.Async && !node.Generator;
        IsGenerator = node.Generator;
        IsAsyncGenerator = node.Async && node.Generator;
        if (node.Async || node.Generator)
        {
            _resumable = new Lazy<ResumableCode>(() => CompileTime.Measure(() => Compiler.CompileResumable(this, outer)), LazyThreadSafetyMode.ExecutionAndPublication);
        }
    }

    /// <summary>A template whose code is written in C# (the default constructor of a class).</summary>
    public FunctionTemplate(FunctionCode code, FunctionKind kind, string name)
    {
        Node = null!;
        Kind = kind;
        Name = name;
        Strict = true;
        _compiled = code;
    }

    /// <summary>The function's AST; null only for a template made from C# code.</summary>
    public IFunction Node { get; }

    /// <summary>The whole text of the script the function was written in (for Function.prototype.toString).</summary>
    public string? Source { get; }

    /// <summary>
    /// The function's own source text, for Function.prototype.toString (for a method or accessor of an object literal from
    /// its property on); null without the script's text.
    /// </summary>
    public string? SourceText => Source is { } source && Node is Node node && node.End.Offset <= source.Length
        ? source[(_sourceStart ?? node.Start.Offset)..node.End.Offset]
        : null;

    public bool Strict { get; }

    public FunctionKind Kind { get; }

    public string Name { get; }

    public int Length { get; }

    /// <summary>
    /// The code of the next call (#1650): a function is compiled to machine code only from its second call on. Its first call
    /// runs the expression tree in the interpreter, since RyuJIT's compile of the large functions of a script bundle that run
    /// once (module factories, set-up code) cost far more than running them; a body with a loop is compiled at once, as is
    /// one with a debugger's sequence points and a body that runs once per realm (<see cref="RunsOnce"/>) is only interpreted.
    /// </summary>
    public FunctionCode Code => _compiled ?? NextTier();

    private FunctionCode NextTier()
    {
        lock (_tiers)
        {
            if (_compiled is { } compiled)
            {
                return compiled;
            }

            if (_tree is not { } tree)
            {
                var (built, hasLoop) = CompileTime.Measure(() => Compiler.FunctionTree(this, _outer));
                if (RunsOnce)
                {
                    return _compiled = CompileTime.Measure(() => built.Compile(preferInterpretation: true));
                }

                _tree = built;
                if (!hasLoop && Debug is null && TryInterpret(built) is { } interpreted)
                {
                    return _interpreted = interpreted;
                }

                tree = built;
            }

            try
            {
                _compiled = CompileTime.Measure(() => tree.Compile());
            }
            catch (Exception) when (_interpreted is not null)
            {
                // A tree the interpreter runs but the compiler refuses keeps running in the interpreter.
                _compiled = _interpreted;
            }

            _tree = null;
            _interpreted = null;
            return _compiled;
        }
    }

    /// <summary>The tree in the interpreter; null when the interpreter refuses it (the compiler then takes it at once).</summary>
    private static FunctionCode? TryInterpret(System.Linq.Expressions.Expression<FunctionCode> tree)
    {
        try
        {
            return CompileTime.Measure(() => tree.Compile(preferInterpretation: true));
        }
        catch (Exception exception) when (exception is NotSupportedException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>An async function (not an async generator): its body is a resumable state machine.</summary>
    public bool IsAsync { get; }

    /// <summary>A generator or async generator function (#1414): its body is a resumable state machine too.</summary>
    public bool IsGenerator { get; }

    public bool IsAsyncGenerator { get; }

    public ResumableCode Resumable => _resumable!.Value;

    /// <summary>With a debugger: the script whose sequence points the function's code gets (Debugger.cs); null without one.</summary>
    public DebugScript? Debug { get; init; }

    /// <summary>
    /// The method a class field's initializer is compiled to (<c>return &lt;initializer&gt;</c>): no tail position, so its
    /// calls are no proper tail calls (#1587).
    /// </summary>
    public bool IsFieldInitializer { get; init; }

    /// <summary>
    /// Its body runs once per realm (the outer function of a binding script, <see cref="Realm.RunBindingScript"/>), so it is
    /// interpreted rather than compiled to machine code (#1590): RyuJIT's optimizing compile of those large bodies cost most of
    /// a document realm's setup, and they only define the functions and classes that are compiled (on their first call) as usual.
    /// Set before the first call.
    /// </summary>
    public bool RunsOnce { get; set; }

    /// <summary>Its code resolves names at run time (it contains direct eval or with, or sits in such code); set when compiled.</summary>
    public bool UsesDynamicLookups { get; set; }
}

/// <summary>A function written in script: its template and the scope it closes over.</summary>
internal sealed class ScriptFunctionObject : JsFunction
{
    public ScriptFunctionObject(Realm realm, FunctionTemplate template, Env? closure)
        : base(template.IsAsyncGenerator ? realm.AsyncGeneratorFunctionPrototype
            : template.IsGenerator ? realm.GeneratorFunctionPrototype
            : template.IsAsync ? realm.AsyncFunctionPrototype : realm.FunctionPrototype)
    {
        Template = template;
        Closure = closure;
        Realm = realm;
        Origin = realm.CurrentOrigin;
        DefineOwn("length", new PropertySlot((double)template.Length, PropertyFlags.Configurable));
        DefineOwn("name", new PropertySlot(template.Name, PropertyFlags.Configurable));
        if (template.Kind == FunctionKind.Normal && !template.Strict && !template.IsAsync && !template.IsGenerator)
        {
            // As V8: a sloppy function has own caller and arguments (null), so Function.prototype's throwing accessors
            // apply only to strict functions.
            DefineOwn("caller", new PropertySlot(null!, PropertyFlags.None));
            DefineOwn("arguments", new PropertySlot(null!, PropertyFlags.None));
        }

        if (template.Kind == FunctionKind.Normal && !template.Node.Generator && !template.IsAsync)
        {
            var prototype = new JsObject(realm.ObjectPrototype);
            prototype.DefineOwn("constructor", new PropertySlot(this, PropertyFlags.Writable | PropertyFlags.Configurable));
            DefineOwn("prototype", new PropertySlot(prototype, PropertyFlags.Writable));
        }
        else if (template.IsGenerator)
        {
            // A generator function's prototype: the prototype of its generator objects, without a constructor.
            var prototype = new JsObject(template.IsAsyncGenerator ? realm.AsyncGeneratorPrototype : realm.GeneratorPrototype);
            DefineOwn("prototype", new PropertySlot(prototype, PropertyFlags.Writable));
        }
    }

    public FunctionTemplate Template { get; }

    /// <summary>
    /// The realm the function was made in: it runs there, so its global names are its own window's also when another realm's
    /// code calls it, a frame's event dispatch for example (#1638).
    /// </summary>
    public Realm Realm { get; }

    /// <summary>The script or module the function was made in, for the frames of Error.prototype.stack; null when made by the host.</summary>
    public ScriptOrigin? Origin { get; init; }

    public Env? Closure { get; }

    /// <summary>The URL of the classic script the function is in (null: unknown), the referrer of an import() in it (#1571).</summary>
    public string? ScriptUrl { get; init; }

    /// <summary>[[HomeObject]]: the object whose prototype <c>super.x</c> looks in (methods of classes and object literals).</summary>
    public JsObject? HomeObject { get; set; }

    /// <summary>
    /// The source text when it is not the function node's own: a class constructor's is its class, a method's its whole
    /// definition with the key (Function.prototype.toString).
    /// </summary>
    public string? SourceOverride { get; set; }

    /// <summary>[[Fields]] of a class constructor: the instance fields, in order (null while there are none).</summary>
    public List<ClassField>? Fields { get; set; }

    /// <summary>[[PrivateMethods]] of a class constructor: the instance private methods and accessors (null while there are none).</summary>
    public List<PrivateElement>? PrivateMethods { get; set; }

    /// <summary>The initializers the decorators of instance methods and accessors added (#1470), run before the fields.</summary>
    public List<JsFunction>? ExtraInitializers { get; set; }

    public bool IsClassConstructor => Template.Kind is FunctionKind.BaseConstructor or FunctionKind.DerivedConstructor;

    public override bool IsConstructor => !Template.IsAsync && !Template.IsGenerator && Template.Kind is FunctionKind.Normal or FunctionKind.BaseConstructor or FunctionKind.DerivedConstructor;

    /// <summary>The source text of the function (Function.prototype.toString), null for a function made from C# code.</summary>
    public string? SourceText
    {
        get
        {
            if (SourceOverride is not null)
            {
                return SourceOverride;
            }

            return Template.SourceText;
        }
    }

    public override object Call(object thisValue, object[] arguments)
    {
        var realm = Operations.CurrentRealm!;
        if (!ReferenceEquals(realm, Realm))
        {
            return Realm.RunCalledFromOtherRealm(() => Call(thisValue, arguments));
        }

        if (IsClassConstructor)
        {
            throw Operations.TypeError($"Class constructor {Operations.Get(this, "name") as string ?? Template.Name} cannot be invoked without 'new'");
        }

        thisValue = BindThis(realm, thisValue);
        if (Template.IsAsync)
        {
            return AsyncFunctionRun.Start(realm, this, thisValue, arguments);
        }

        if (Template.IsGenerator)
        {
            return GeneratorRun.Start(realm, this, thisValue, arguments);
        }

        realm.EnterCall(this);
        var debugger = realm.DebugState;
        debugger?.Enter(this, thisValue);
        try
        {
            var result = Template.Code(this, thisValue, arguments, Undefined.Value);
            return result is PendingTailCall tail ? RunTailCalls(realm, debugger, tail) : result;
        }
        finally
        {
            debugger?.Exit();
            realm.ExitCall();
        }
    }

    public override object Construct(object[] arguments, JsFunction newTarget)
    {
        if (!IsConstructor)
        {
            throw Operations.TypeError($"{Template.Name} is not a constructor");
        }

        var realm = Operations.CurrentRealm!;
        if (!ReferenceEquals(realm, Realm))
        {
            return Realm.RunCalledFromOtherRealm(() => Construct(arguments, newTarget));
        }

        JsObject? instance = null;
        if (Template.Kind != FunctionKind.DerivedConstructor)
        {
            var prototype = Operations.Get(newTarget, "prototype") as JsObject ?? realm.ObjectPrototype;
            instance = new JsObject(prototype);
        }

        realm.EnterCall(this);
        var debugger = realm.DebugState;
        debugger?.Enter(this, (object?)instance ?? Undefined.Value);
        try
        {
            if (instance is null)
            {
                // The compiled code of a derived constructor checks its result and returns its this binding.
                return Template.Code(this, Hole.Value, arguments, newTarget);
            }

            if (Template.Kind == FunctionKind.BaseConstructor)
            {
                ClassRuntime.InitializeInstanceElements(instance, this);
            }

            var result = Template.Code(this, instance, arguments, newTarget);
            if (result is PendingTailCall tail)
            {
                result = RunTailCalls(realm, debugger, tail);
            }

            return result is JsObject ? result : instance;
        }
        finally
        {
            debugger?.Exit();
            realm.ExitCall();
        }
    }

    /// <summary>
    /// OrdinaryCallBindThis: a sloppy function (not an arrow function) gets the global object for null and undefined and an
    /// object for a primitive; any other function gets its this value as it is.
    /// </summary>
    private object BindThis(Realm realm, object thisValue) => Template.Kind == FunctionKind.Arrow || Template.Strict ? thisValue
        : thisValue is null or Undefined ? realm.GlobalObject : thisValue is JsObject ? thisValue : Operations.ToObject(thisValue);

    /// <summary>
    /// A call in tail position of strict code can be a proper tail call (#1587): <see cref="PendingTailCall"/> marks a function's
    /// result as the call it ends with. Only a plain [[Call]] of script code can be one: not a class constructor (it throws),
    /// not an async function or generator (its body runs in a state machine of its own).
    /// </summary>
    public bool CanTailCall => !IsClassConstructor && !Template.IsAsync && !Template.IsGenerator;

    /// <summary>
    /// The proper tail calls (#1587): the callee of each takes over the frame of the function that ended with it, at the same
    /// call depth (so the stack does not grow and the recursion limit counts it once), and the debugger's frame becomes the
    /// callee's, until a function returns a value.
    /// </summary>
    private static object RunTailCalls(Realm realm, ILDebugger? debugger, PendingTailCall tail)
    {
        object result = tail;
        while (result is PendingTailCall next)
        {
            var function = next.Function;
            var thisValue = function.BindThis(realm, next.ThisValue);

            realm.ReplaceCall(function);
            debugger?.Exit();
            debugger?.Enter(function, thisValue);
            result = function.Template.Code(function, thisValue, next.Arguments, Undefined.Value);
        }

        return result;
    }
}

/// <summary>
/// The result of a function whose strict code ends with a call in tail position (#1587): the call itself, which the caller's
/// <see cref="ScriptFunctionObject.Call"/> (or Construct) makes once the function's frame is gone. Never a JavaScript value:
/// only the compiled code of a function returns it, and only to those two.
/// </summary>
internal sealed class PendingTailCall(ScriptFunctionObject function, object thisValue, object[] arguments)
{
    public ScriptFunctionObject Function { get; } = function;

    public object ThisValue { get; } = thisValue;

    public object[] Arguments { get; } = arguments;
}
