using System.Text.Json.Nodes;
using ManagedWebEngine.Host;

namespace ManagedWebEngine.Cdp;

/// <summary>
/// The Runtime domain (evaluate, callFunctionOn, getProperties, releaseObject(Group), execution contexts) and the DOM
/// domain's node methods of a page session. Isolated worlds share the page's realm (one realm per document); a DOM node
/// id stands for a remote object, and the DOM methods read the node through functions called on it.
/// </summary>
internal static class CdpRuntime
{
    private const int ServerError = -32000;

    public static async Task<JsonObject> DispatchAsync(string method, JsonObject parameters, CdpSession session, CdpClient client)
    {
        var target = session.Target;
        switch (method)
        {
            case "Runtime.enable":
                bool wasEnabled;
                lock (target.Gate)
                {
                    wasEnabled = session.RuntimeEnabled;
                    session.RuntimeEnabled = true;
                }

                if (!wasEnabled)
                {
                    target.ContextsJson().ForEach(context =>
                        client.SendEvent("Runtime.executionContextCreated", new JsonObject { ["context"] = context }, session.Id));
                }

                return [];

            case "Runtime.disable":
                lock (target.Gate)
                {
                    session.RuntimeEnabled = false;
                }

                return [];

            case "Runtime.runIfWaitingForDebugger" or "Runtime.addBinding" or "Runtime.discardConsoleEntries"
                or "Runtime.setAsyncCallStackDepth" or "DOM.enable" or "DOM.disable":
                return [];

            case "Runtime.evaluate":
                CheckContext(target, (int?)CdpClient.Number(parameters, "contextId"));
                return EvaluationJson(await target.EvaluateAsync(CdpClient.RequiredString(parameters, "expression"), ReturnByValue(parameters),
                    AwaitPromise(parameters), CdpClient.String(parameters, "objectGroup")).ConfigureAwait(false));

            case "Runtime.callFunctionOn":
                var objectId = CdpClient.String(parameters, "objectId");
                if (objectId is null)
                {
                    var contextId = (int?)CdpClient.Number(parameters, "executionContextId")
                        ?? throw new CdpException(ServerError, "Either ObjectId or executionContextId must be specified");
                    CheckContext(target, contextId);
                }

                var arguments = parameters["arguments"] is JsonArray list
                    ? list.Select(a => Argument(a as JsonObject ?? [])).ToArray()
                    : [];
                return EvaluationJson(await target.CallFunctionAsync(CdpClient.RequiredString(parameters, "functionDeclaration"),
                    new RemoteArgument(null, null, objectId), arguments, ReturnByValue(parameters), AwaitPromise(parameters),
                    CdpClient.String(parameters, "objectGroup")).ConfigureAwait(false));

            case "Runtime.getProperties":
                var properties = await target.GetPropertiesAsync(CdpClient.RequiredString(parameters, "objectId"),
                    parameters["ownProperties"]?.GetValue<bool>() ?? false).ConfigureAwait(false);
                if (properties.Exception is { } missing)
                {
                    throw new CdpException(ServerError, missing.Text);
                }

                return new JsonObject
                {
                    ["result"] = new JsonArray([.. properties.Properties.Select(p => (JsonNode)new JsonObject
                    {
                        ["name"] = p.Name,
                        ["value"] = RemoteObjectJson(p.Value),
                        ["writable"] = p.Writable,
                        ["configurable"] = p.Configurable,
                        ["enumerable"] = p.Enumerable,
                        ["isOwn"] = p.IsOwn,
                    })]),
                };

            case "Runtime.releaseObject":
                await target.ReleaseAsync(CdpClient.RequiredString(parameters, "objectId"), null).ConfigureAwait(false);
                return [];

            case "Runtime.releaseObjectGroup":
                await target.ReleaseAsync(null, CdpClient.RequiredString(parameters, "objectGroup")).ConfigureAwait(false);
                return [];

            case "DOM.resolveNode":
                RemoteValue resolved = await CallOnNodeAsync(target, parameters, "function() { return this; }", byValue: false,
                    CdpClient.String(parameters, "objectGroup")).ConfigureAwait(false);
                return new JsonObject { ["object"] = RemoteObjectJson(resolved) };

            case "DOM.describeNode":
                var node = await CallOnNodeAsync(target, parameters, DescribeNodeFunction, byValue: true, null).ConfigureAwait(false);
                var description = (JsonObject)JsonNode.Parse(node.Json!)!;
                var handle = await CallOnNodeAsync(target, parameters, "function() { return this; }", byValue: false, null).ConfigureAwait(false);
                var backendNodeId = target.AddNode(handle.ObjectId!);
                description["nodeId"] = 0;
                description["backendNodeId"] = backendNodeId;
                if (description["nodeName"]?.GetValue<string>() is "IFRAME" or "FRAME")
                {
                    description.Remove("frameId");
                }
                else
                {
                    description["frameId"] = target.Id;
                }

                return new JsonObject { ["node"] = description };

            case "DOM.getBoxModel":
                var model = await CallOnNodeAsync(target, parameters, BoxModelFunction, byValue: true, null).ConfigureAwait(false);
                if (model.Json is null or "null")
                {
                    throw new CdpException(ServerError, "Could not compute box model.");
                }

                return new JsonObject { ["model"] = JsonNode.Parse(model.Json) };

            case "DOM.getContentQuads":
                var quads = await CallOnNodeAsync(target, parameters, ContentQuadsFunction, byValue: true, null).ConfigureAwait(false);
                return new JsonObject { ["quads"] = JsonNode.Parse(quads.Json ?? "[]") };

            case "DOM.scrollIntoViewIfNeeded":
                await CallOnNodeAsync(target, parameters, ScrollIntoViewFunction, byValue: true, null).ConfigureAwait(false);
                return [];

            case "DOM.setFileInputFiles":
                // Playwright's setInputFiles (#1273): an open file chooser gets the files; otherwise the input is focused and
                // activated by Enter, and the target answers its request for files with them.
                var files = (parameters["files"] as JsonArray ?? throw new CdpException(ServerError, "Invalid parameters: files"))
                    .Select(file => Path.GetFullPath(file!.GetValue<string>())).ToArray();
                if (!target.AnswerFileChooser(files))
                {
                    await CallOnNodeAsync(target, parameters, FocusFileInputFunction, byValue: true, null).ConfigureAwait(false);
                    await target.ChooseFilesAsync(files).ConfigureAwait(false);
                }

                return [];

            case "DOM.querySelector":
                var selector = CdpClient.RequiredString(parameters, "selector");
                var found = await CallOnNodeAsync(target, parameters, "function(selector) { return this.querySelector(selector); }",
                    byValue: false, null, new RemoteArgument(JsonValue.Create(selector).ToJsonString(), null, null)).ConfigureAwait(false);
                return new JsonObject { ["nodeId"] = found.ObjectId is { } foundId ? target.AddNode(foundId) : 0 };

            case "DOM.querySelectorAll":
                var all = await CallOnNodeAsync(target, parameters, "function(selector) { return this.querySelectorAll(selector).length; }",
                    byValue: true, null, new RemoteArgument(JsonValue.Create(CdpClient.RequiredString(parameters, "selector")).ToJsonString(), null, null))
                    .ConfigureAwait(false);
                var ids = new JsonArray();
                for (var index = 0; index < int.Parse(all.Json ?? "0", System.Globalization.CultureInfo.InvariantCulture); index++)
                {
                    var item = await CallOnNodeAsync(target, parameters, "function(selector, i) { return this.querySelectorAll(selector)[i]; }",
                        byValue: false, null, new RemoteArgument(JsonValue.Create(CdpClient.RequiredString(parameters, "selector")).ToJsonString(), null, null),
                        new RemoteArgument(index.ToString(System.Globalization.CultureInfo.InvariantCulture), null, null)).ConfigureAwait(false);
                    ids.Add(target.AddNode(item.ObjectId!));
                }

                return new JsonObject { ["nodeIds"] = ids };

            default:
                throw new CdpException(-32601, $"'{method}' wasn't found");
        }
    }

    /// <summary>A CDP RemoteObject.</summary>
    public static JsonObject RemoteObjectJson(RemoteValue value)
    {
        var json = new JsonObject { ["type"] = value.Type };
        if (value.Subtype is { } subtype)
        {
            json["subtype"] = subtype;
        }

        if (value.ClassName is { } className)
        {
            json["className"] = className;
        }

        if (value.Json is { } text)
        {
            json["value"] = JsonNode.Parse(text);
        }

        if (value.Unserializable is { } unserializable)
        {
            json["unserializableValue"] = unserializable;
        }

        if (value.Description is { } description)
        {
            json["description"] = description;
        }

        if (value.ObjectId is { } objectId)
        {
            json["objectId"] = objectId;
        }

        return json;
    }

    private static JsonObject EvaluationJson(ScriptEvaluated evaluated)
    {
        if (evaluated.Exception is { } exception)
        {
            if (evaluated.Result is null && exception.Exception is null && exception.Text is "Cannot find context with specified id"
                or "Uncaught Execution context was destroyed.")
            {
                throw new CdpException(ServerError, exception.Text.Replace("Uncaught ", string.Empty, StringComparison.Ordinal));
            }

            var details = new JsonObject
            {
                ["exceptionId"] = 1,
                ["text"] = exception.Text,
                ["lineNumber"] = exception.Line,
                ["columnNumber"] = exception.Column,
                ["scriptId"] = "0",
                ["url"] = exception.Url,
            };
            var thrown = exception.Exception is { } value ? RemoteObjectJson(value) : new JsonObject { ["type"] = "undefined" };
            details["exception"] = thrown.DeepClone();
            return new JsonObject { ["result"] = thrown, ["exceptionDetails"] = details };
        }

        return new JsonObject { ["result"] = RemoteObjectJson(evaluated.Result!.Value) };
    }

    private static RemoteArgument Argument(JsonObject argument) =>
        new(argument.ContainsKey("value") ? argument["value"]?.ToJsonString() ?? "null" : null,
            CdpClient.String(argument, "unserializableValue"), CdpClient.String(argument, "objectId"));

    private static bool ReturnByValue(JsonObject parameters) => parameters["returnByValue"]?.GetValue<bool>() ?? false;

    private static bool AwaitPromise(JsonObject parameters) => parameters["awaitPromise"]?.GetValue<bool>() ?? false;

    private static void CheckContext(CdpTarget target, int? contextId)
    {
        if (!target.HasContext(contextId))
        {
            throw new CdpException(ServerError, "Cannot find context with specified id");
        }
    }

    /// <summary>Calls a function on the node a DOM method names (objectId, nodeId or backendNodeId).</summary>
    private static async Task<RemoteValue> CallOnNodeAsync(CdpTarget target, JsonObject parameters, string function, bool byValue,
        string? objectGroup, params RemoteArgument[] arguments)
    {
        var objectId = CdpClient.String(parameters, "objectId");
        if (objectId is null && (CdpClient.Number(parameters, "nodeId") ?? CdpClient.Number(parameters, "backendNodeId")) is { } nodeId)
        {
            objectId = target.NodeObject((int)nodeId);
            if (objectId is null && nodeId == 1)
            {
                // Node 1 is the document (DOM.getDocument).
                var document = await target.EvaluateAsync("document", false, false, null).ConfigureAwait(false);
                objectId = document.Result?.ObjectId;
            }
        }

        if (objectId is null)
        {
            throw new CdpException(ServerError, "Could not find node with given id");
        }

        var result = await target.CallFunctionAsync(function, new RemoteArgument(null, null, objectId), arguments, byValue, false, objectGroup)
            .ConfigureAwait(false);
        if (result.Exception is { } exception)
        {
            throw new CdpException(ServerError, exception.Text);
        }

        return result.Result!.Value;
    }

    private const string FocusFileInputFunction = """
        function() {
          if (this.localName !== 'input' || String(this.type).toLowerCase() !== 'file') throw new Error('Node is not a file input element');
          this.focus();
        }
        """;

    private const string DescribeNodeFunction = """
        function() {
          const node = this;
          const result = {
            nodeType: node.nodeType, nodeName: node.nodeName, localName: node.localName || '', nodeValue: node.nodeValue || '',
            childNodeCount: node.childNodes ? node.childNodes.length : 0,
          };
          if (node.nodeType === 1) {
            result.attributes = [];
            for (const attribute of Array.from(node.attributes)) result.attributes.push(attribute.name, attribute.value);
          }
          if (node.nodeType === 9) { result.documentURL = node.URL; result.baseURL = node.URL; result.xmlVersion = ''; }
          return result;
        }
        """;

    private const string BoxModelFunction = """
        function() {
          if (this.nodeType !== 1) return null;
          const rect = this.getBoundingClientRect();
          const style = getComputedStyle(this);
          const px = name => parseFloat(style.getPropertyValue(name)) || 0;
          const quad = (l, t, r, b) => [l, t, r, t, r, b, l, b];
          const border = quad(rect.left, rect.top, rect.right, rect.bottom);
          const padding = quad(rect.left + px('border-left-width'), rect.top + px('border-top-width'),
            rect.right - px('border-right-width'), rect.bottom - px('border-bottom-width'));
          const content = quad(padding[0] + px('padding-left'), padding[1] + px('padding-top'),
            padding[2] - px('padding-right'), padding[5] - px('padding-bottom'));
          const margin = quad(rect.left - px('margin-left'), rect.top - px('margin-top'),
            rect.right + px('margin-right'), rect.bottom + px('margin-bottom'));
          return { content, padding, border, margin, width: Math.round(rect.width), height: Math.round(rect.height) };
        }
        """;

    private const string ContentQuadsFunction = """
        function() {
          const element = this.nodeType === 1 ? this : this.parentElement;
          if (!element) return [];
          return Array.from(element.getClientRects()).filter(r => r.width > 0 && r.height > 0)
            .map(r => [r.left, r.top, r.right, r.top, r.right, r.bottom, r.left, r.bottom]);
        }
        """;

    private const string ScrollIntoViewFunction = """
        function() {
          const element = this.nodeType === 1 ? this : this.parentElement;
          if (!element) return false;
          const rect = element.getBoundingClientRect();
          if (rect.top >= 0 && rect.left >= 0 && rect.bottom <= innerHeight && rect.right <= innerWidth) return true;
          element.scrollIntoView();
          return true;
        }
        """;
}
