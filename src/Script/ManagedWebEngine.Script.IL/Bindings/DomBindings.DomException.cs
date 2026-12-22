using ManagedWebEngine.Script.Bindings;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>The host object of a DOMException: its name and message (WebIDL 3.14.1).</summary>
internal sealed record DomExceptionData(string Name, string Message);

/// <summary>DOMException (WebIDL 3.14): its prototype inherits from Error.prototype; names, codes and constants from the shared table.</summary>
internal sealed partial class DomBindings
{
    private InterfaceDefinition DomExceptionInterface()
    {
        List<InterfaceMember> members =
        [
            new AttributeMember("name", self => This<DomExceptionData>(self).Name),
            new AttributeMember("message", self => This<DomExceptionData>(self).Message),
            new AttributeMember("code", self => (double)DomExceptionNames.CodeOf(This<DomExceptionData>(self).Name)),
        ];
        members.AddRange(DomExceptionNames.Constants.Select(c => new ConstantMember(c.Key, c.Value)));
        return new InterfaceDefinition("DOMException", null, 0,
            args => new DomExceptionData(
                WebIdl.Arg(args, 1) is Undefined ? "Error" : WebIdl.DomString(args[1]),
                WebIdl.Arg(args, 0) is Undefined ? string.Empty : WebIdl.DomString(args[0])),
            members, ErrorPrototype: true);
    }
}
