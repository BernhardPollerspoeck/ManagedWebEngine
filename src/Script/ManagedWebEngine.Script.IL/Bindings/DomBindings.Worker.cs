namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>The host object of a worker's navigator (HTML 8.9.3, WorkerNavigator).</summary>
internal sealed class WorkerNavigatorData
{
    public JsArray? Languages { get; set; }
}

/// <summary>
/// A dedicated worker's global scope (#1493), as Jint's (#1197): the global object is the wrapper of the scope's event target,
/// its prototype DedicatedWorkerGlobalScope.prototype below WorkerGlobalScope.prototype and EventTarget.prototype; its own
/// members are self, location (href), navigator (language and languages, the creator's), performance, the timers and
/// reportError. postMessage,
/// close, importScripts, name and the onerror, onmessage and onmessageerror handlers come with the messaging script
/// (<see cref="MessagingBindings"/>).
/// </summary>
internal sealed partial class DomBindings
{
    private static InterfaceDefinition WorkerGlobalScopeInterface() => new("WorkerGlobalScope", "EventTarget", 0, null, []);

    private static InterfaceDefinition DedicatedWorkerGlobalScopeInterface() =>
        new("DedicatedWorkerGlobalScope", "WorkerGlobalScope", 0, null, []);

    private InterfaceDefinition WorkerNavigatorInterface() => new("WorkerNavigator", null, 0, null,
    [
        new AttributeMember("language", self =>
        {
            This<WorkerNavigatorData>(self);
            return Host.Navigator.Languages is [var first, ..] ? first : "en-US";
        }),
        new AttributeMember("languages", self =>
        {
            var data = This<WorkerNavigatorData>(self);
            if (data.Languages is null)
            {
                data.Languages = new JsArray(Realm.ArrayPrototype);
                data.Languages.Items.AddRange(Host.Navigator.Languages);
            }

            return data.Languages;
        }),
    ]);

    /// <summary>Makes the global object the worker's global scope: its prototype and its own members.</summary>
    private void SetUpWorkerScope()
    {
        var global = Realm.GlobalObject;
        global.Prototype = _prototypes["DedicatedWorkerGlobalScope"];
        var navigator = Wrap(new WorkerNavigatorData());
        var performance = Wrap(_performance);
        DefineMembers(global,
        [
            new AttributeMember("self", _ => global, (_, value) => Replace("self", value)),
            new AttributeMember("navigator", _ => navigator),
            new AttributeMember("performance", _ => performance),
            new OperationMember("setTimeout", 1, (_, args) => SetTimer(args, repeat: false)),
            new OperationMember("setInterval", 1, (_, args) => SetTimer(args, repeat: true)),
            new OperationMember("clearTimeout", 0, (_, args) => ClearTimer(args)),
            new OperationMember("clearInterval", 0, (_, args) => ClearTimer(args)),
            new OperationMember("reportError", 1, (_, args) => ReportError(args)),
        ], null);

        // location, as Jint's for a realm without a window: an object with the worker's URL as href and toString.
        var url = Realm.DocumentUrl;
        var location = new JsObject(Realm.ObjectPrototype);
        location.DefineOwn("href", new PropertySlot(url, PropertyFlags.Enumerable));
        location.DefineOwn("toString", new PropertySlot(new NativeFunction(Realm, "toString", 0, (_, _) => url),
            PropertyFlags.Writable | PropertyFlags.Configurable));
        global.DefineOwn("location", new PropertySlot(location, PropertyFlags.Writable | PropertyFlags.Configurable));
    }
}
