using ManagedWebEngine.Script.Bindings;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>
/// The WebIDL conversions of the bindings (WebIDL 3.2) in one place (contracts.md 9.102): JavaScript values to the types the
/// interface tables name, with Chrome's messages for the TypeErrors. The integer conversions are the engine-neutral ones.
/// </summary>
internal static class WebIdl
{
    /// <summary>The argument count check of an operation: fewer than <paramref name="required"/> is a TypeError.</summary>
    public static void Require(object[] args, int required, string interfaceName, string operation)
    {
        if (args.Length < required)
        {
            throw Operations.TypeError(
                $"Failed to execute '{operation}' on '{interfaceName}': {required} argument{(required == 1 ? string.Empty : "s")} required, but only {args.Length} present.");
        }
    }

    /// <summary>The argument count check of a constructor.</summary>
    public static void RequireConstruct(object[] args, int required, string interfaceName)
    {
        if (args.Length < required)
        {
            throw Operations.TypeError(
                $"Failed to construct '{interfaceName}': {required} argument{(required == 1 ? string.Empty : "s")} required, but only {args.Length} present.");
        }
    }

    public static object Arg(object[] args, int index) => index < args.Length ? args[index] : Undefined.Value;

    /// <summary>DOMString: ToString (a symbol is a TypeError).</summary>
    public static string DomString(object value) => Operations.ToString(value);

    /// <summary>boolean: ToBoolean.</summary>
    public static bool Boolean(object value) => Operations.ToBoolean(value);

    /// <summary>unsigned short (plain, modulo).</summary>
    public static double UnsignedShort(object value) => WebIdlNumbers.ToUnsignedShort(Operations.ToNumber(value))!.Value;

    /// <summary>unsigned long (plain, modulo).</summary>
    public static double UnsignedLong(object value) => WebIdlNumbers.ToUnsignedLong(Operations.ToNumber(value))!.Value;

    /// <summary>
    /// A dictionary argument: undefined and null are the empty dictionary (null here), an object is read member by member,
    /// anything else is a TypeError.
    /// </summary>
    public static JsObject? Dictionary(object value, string interfaceName, string operation, string dictionaryName) => value switch
    {
        Undefined or null => null,
        JsObject o => o,
        _ => throw Operations.TypeError($"Failed to execute '{operation}' on '{interfaceName}': The provided value is not of type '{dictionaryName}'."),
    };

    /// <summary>A dictionary member: undefined when the dictionary is absent.</summary>
    public static object Member(JsObject? dictionary, string name) => dictionary is null ? Undefined.Value : Operations.Get(dictionary, name);

    /// <summary>
    /// A nullable callback interface (EventListener): null for undefined and null, the object (a function or an object with
    /// handleEvent, which is looked up when it is called) otherwise; a primitive is a TypeError.
    /// </summary>
    public static JsObject? CallbackInterface(object value, string interfaceName, string operation, int position) => value switch
    {
        Undefined or null => null,
        JsObject o => o,
        _ => throw Operations.TypeError(
            $"Failed to execute '{operation}' on '{interfaceName}': parameter {position} is not of type 'Object'."),
    };
}
