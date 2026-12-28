namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>
/// One interface of the bindings as a table row (contracts.md 9.102): its name, the interface it inherits from, its
/// constructor (null: <c>new</c> throws "Illegal constructor") and its members. <see cref="DomBindings"/> builds the interface
/// object and the prototype from it once per realm, when the realm is set up.
/// </summary>
/// <param name="Parent">The inherited interface; null for the root (its prototype inherits from Object.prototype, or from
/// Error.prototype with <paramref name="ErrorPrototype"/>).</param>
/// <param name="Construct">Creates the host object of <c>new</c> from the arguments (WebIDL-converted by the row itself).</param>
/// <param name="HtmlConstructor">An HTML element interface with [HTMLConstructor]: <c>new</c> (a custom element's
/// <c>super()</c>) constructs or upgrades a custom element of its <c>new.target</c> (#1572).</param>
internal sealed record InterfaceDefinition(string Name, string? Parent, int ConstructorLength, Func<object[], object>? Construct,
    IReadOnlyList<InterfaceMember> Members, bool ErrorPrototype = false, bool HtmlConstructor = false);

/// <summary>A member of an interface: an operation, an attribute or a constant.</summary>
internal abstract record InterfaceMember(string Name);

/// <summary>An operation on the prototype; <see cref="Call"/> gets the (brand-checked by itself) this value and the arguments.</summary>
internal sealed record OperationMember(string Name, int Length, Func<object, object[], object> Call) : InterfaceMember(Name);

/// <summary>An attribute on the prototype: an accessor with a getter and, unless read-only, a setter.</summary>
internal sealed record AttributeMember(string Name, Func<object, object> Get, Action<object, object>? Set = null) : InterfaceMember(Name);

/// <summary>A constant on the interface object and the prototype (not writable, enumerable, not configurable).</summary>
internal sealed record ConstantMember(string Name, double Value) : InterfaceMember(Name);

/// <summary>An existing function on the prototype (Array.prototype's iteration functions); <c>@@iterator</c> is Symbol.iterator.</summary>
internal sealed record FunctionMember(string Name, JsFunction Function, bool Enumerable) : InterfaceMember(Name);
