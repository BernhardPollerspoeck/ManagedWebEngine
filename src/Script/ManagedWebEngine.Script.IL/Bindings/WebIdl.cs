namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>
/// The WebIDL conversions of the bindings (WebIDL 3.2) in one place (contracts.md 9.102): JavaScript values to the types the
/// interface tables name, with Chrome's messages for the TypeErrors.
/// </summary>
internal static class WebIdl
{
    /// <summary>The argument count check of an operation: fewer than <paramref name="required"/> is a TypeError.</summary>
    public static void Require(object[] args, int required, string interfaceName, string operation) =>
        Require(args, required, $"Failed to execute '{operation}' on '{interfaceName}'");

    /// <summary>The argument count check of a constructor.</summary>
    public static void RequireConstruct(object[] args, int required, string interfaceName) =>
        Require(args, required, $"Failed to construct '{interfaceName}'");

    private static void Require(object[] args, int required, string what)
    {
        if (args.Length < required)
        {
            throw Operations.TypeError(
                $"{what}: {required} argument{(required == 1 ? string.Empty : "s")} required, but only {args.Length} present.");
        }
    }

    public static object Arg(object[] args, int index) => index < args.Length ? args[index] : Undefined.Value;

    /// <summary>DOMString: ToString (a symbol is a TypeError).</summary>
    public static string DomString(object value) => Operations.ToString(value);

    /// <summary>boolean: ToBoolean.</summary>
    public static bool Boolean(object value) => Operations.ToBoolean(value);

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

    /// <summary>A dictionary member as a double (unrestricted double): the fallback when it is absent.</summary>
    public static double NumberMember(JsObject? dictionary, string name, double fallback = 0) =>
        Member(dictionary, name) is var value and not Undefined ? Operations.ToNumber(value) : fallback;

    /// <summary>A dictionary member as a long (ToInt32): 0 when it is absent.</summary>
    public static int IntegerMember(JsObject? dictionary, string name) =>
        Member(dictionary, name) is var value and not Undefined ? Operations.ToInt32(value) : 0;

    /// <summary>A dictionary member as a DOMString: the fallback when it is absent.</summary>
    public static string StringMember(JsObject? dictionary, string name, string fallback = "") =>
        Member(dictionary, name) is var value and not Undefined ? DomString(value) : fallback;

    /// <summary>A dictionary member as a boolean, null when it is absent (the rules that ask whether a member was present).</summary>
    public static bool? OptionalBoolean(JsObject? dictionary, string name) =>
        Member(dictionary, name) is var value and not Undefined ? Boolean(value) : null;

    /// <summary>
    /// A sequence (WebIDL 3.2.21) read as an array-like object, its items converted by <paramref name="convert"/>; anything
    /// but an object is a TypeError.
    /// </summary>
    public static List<T> Sequence<T>(object value, Func<object, T> convert, string what)
    {
        if (value is not JsObject sequence)
        {
            throw Operations.TypeError(what + ": The provided value cannot be converted to a sequence.");
        }

        var list = new List<T>();
        var length = Operations.ToUint32(Operations.ToNumber(Operations.Get(sequence, "length")));
        for (var i = 0u; i < length; i++)
        {
            list.Add(convert(Operations.Get(sequence, i.ToString(System.Globalization.CultureInfo.InvariantCulture))));
        }

        return list;
    }
}
