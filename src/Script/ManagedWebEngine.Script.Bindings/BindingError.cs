namespace ManagedWebEngine.Script.Bindings;

/// <summary>
/// A TypeError or RangeError of the engine-neutral binding rules (#1475): each engine's bindings throw it as the JavaScript
/// error of that name with the message; a DOMException comes as the DOM's <see cref="Dom.DomException"/>.
/// </summary>
public sealed class BindingError(string errorName, string message) : Exception(message)
{
    /// <summary>TypeError or RangeError.</summary>
    public string ErrorName { get; } = errorName;

    public static BindingError Type(string message) => new("TypeError", message);

    public static BindingError Range(string message) => new("RangeError", message);
}
