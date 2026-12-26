using System.Text;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Interop;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Script.Bindings;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>
/// The network APIs of a realm with a document: fetch with Headers, Request and Response, FormData, URLSearchParams, URL,
/// Blob and File (in memory), TextEncoder and TextDecoder, ProgressEvent, XMLHttpRequest (asynchronous only), WebSocket, EventSource (#1247)
/// with MessageEvent and CloseEvent. The
/// interfaces are written in JavaScript (<see cref="Source"/>, on top of the DOM bindings' EventTarget, Event,
/// AbortController and DOMException); this class gives them the few native operations: sending a request through
/// <see cref="IScriptHost.Fetch"/>, opening a WebSocket through <see cref="IScriptHost.OpenWebSocket"/>, URL parsing with the engine's own <see cref="Url"/>, and text encoding. Bytes cross
/// between the two sides as binary strings (one character per byte).
/// </summary>
internal sealed partial class NetworkBindings
{
    /// <summary>The script URL of the network interfaces' JavaScript; never a page position.</summary>
    public const string SourceUrl = "managedwebengine:network-bindings";

    private readonly Engine _engine;
    private readonly IScriptHost _host;
    private readonly Url? _documentUrl;

    public NetworkBindings(Engine engine, IScriptHost host, string documentUrl, JsValue streams)
    {
        _engine = engine;
        _host = host;
        Url.TryParse(documentUrl, null, out _documentUrl);

        var native = new JsObject(engine);
        native.Set("baseUrl", _documentUrl?.Href ?? documentUrl);
        native.Set("send", Function("send", Send));
        native.Set("parseUrl", Function("parseUrl", ParseUrl));
        native.Set("utf8Encode", Function("utf8Encode", (_, args) =>
            Binary(TextCodec.Utf8Encode(args.Length > 0 ? TypeConverter.ToString(args[0]) : string.Empty))));
        native.Set("encodingName", Function("encodingName", (_, args) =>
            TextCodec.EncodingName(args.Length > 0 ? TypeConverter.ToString(args[0]) : string.Empty) is { } name ? name : JsValue.Null));
        native.Set("decode", Function("decode", Decode));
        // Binary strings and bytes converted natively: a JavaScript loop over a response's bytes takes seconds in Jint for the
        // megabytes of a .NET WebAssembly app (#1258).
        native.Set("binToBuffer", Function("binToBuffer", (_, args) =>
            _engine.Intrinsics.ArrayBuffer.Construct(FromBinary(TypeConverter.ToString(args[0])))));
        native.Set("bytesToBin", Function("bytesToBin", (_, args) => Binary(args[0].AsUint8Array())));
        native.Set("openWebSocket", Function("openWebSocket", OpenWebSocket));
        native.Set("openStream", Function("openStream", OpenStream));
        native.Set("createBlobUrl", Function("createBlobUrl", (_, args) =>
        {
            try
            {
                return _host.CreateBlobUrl(FromBinary(TypeConverter.ToString(args[0])), TypeConverter.ToString(args[1]));
            }
            catch (NotSupportedException)
            {
                return JsValue.Null;
            }
        }));
        native.Set("revokeObjectURL", Function("revokeObjectURL", (_, args) =>
        {
            _host.RevokeObjectUrl(TypeConverter.ToString(args[0]));
            return JsValue.Undefined;
        }));
        native.Set("inputFiles", Function("inputFiles", InputFiles));
        native.Set("formEntries", Function("formEntries", FormEntries));
        native.Set("setInputFiles", Function("setInputFiles", SetInputFiles));
        native.Set("setFormValue", Function("setFormValue", SetFormValue));
        native.Set("formAssociatedEntries", Function("formAssociatedEntries", FormAssociatedEntries));
        native.Set("decoder", Function("decoder", Decoder));
        DefineDataTransferNatives(native);
        var install = engine.Evaluate(Prepared);
        engine.Call(install, native, streams);
    }

    private ClrFunction Function(string name, Func<JsValue, JsValue[], JsValue> body) => new(_engine, name, body);

    /// <summary>
    /// send(method, url, headers, body, credentials, done): starts a request and returns its abort function. done runs later,
    /// in the host's completion task, with ("ok", response), ("abort") or ("error", message).
    /// </summary>
    private JsValue Send(JsValue thisValue, JsValue[] args)
    {
        var method = TypeConverter.ToString(args[0]);
        var url = TypeConverter.ToString(args[1]);
        var headers = new List<KeyValuePair<string, string>>();
        if (args[2] is ObjectInstance list)
        {
            var length = (int)TypeConverter.ToNumber(list.Get("length"));
            for (var i = 0; i < length; i++)
            {
                var pair = (ObjectInstance)list.Get(i);
                headers.Add(new(TypeConverter.ToString(pair.Get(0)), TypeConverter.ToString(pair.Get(1))));
            }
        }

        var body = FromBinary(TypeConverter.ToString(args[3]));
        var credentials = TypeConverter.ToString(args[4]) switch
        {
            "omit" => ScriptCredentials.Omit,
            "include" => ScriptCredentials.Include,
            _ => ScriptCredentials.SameOrigin,
        };
        var done = args[5];
        var abort = new CancellationTokenSource();
        Task<ScriptResponse>? task = null;
        var completion = new JintRealm.JintCallback(Function("complete", (_, _) =>
        {
            abort.Dispose();
            Complete(task!, done);

            // The promise reactions the outcome queued (fetch's then callbacks) run now, inside this task.
            JintRealm.RunPromiseJobs(_engine);
            return JsValue.Undefined;
        }), [], null);
        task = _host.Fetch(new ScriptRequest(method, url, headers, body, credentials), completion, abort.Token);
        return Function("abort", (_, _) =>
        {
            try
            {
                abort.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already complete: nothing to abort.
            }

            return JsValue.Undefined;
        });
    }

    private void Complete(Task<ScriptResponse> task, JsValue done)
    {
        if (task.IsCanceled)
        {
            _engine.Call(done, "abort");
            return;
        }

        if (task.IsFaulted)
        {
            _engine.Call(done, "error", task.Exception.InnerException?.Message ?? "Network error");
            return;
        }

        var response = task.Result;
        var result = new JsObject(_engine);
        result.Set("status", response.Status);
        result.Set("statusText", response.StatusText);
        result.Set("url", response.Url);
        result.Set("redirected", response.Redirected);
        var headers = new JsValue[response.Headers.Count];
        for (var i = 0; i < headers.Length; i++)
        {
            headers[i] = new JsArray(_engine, [response.Headers[i].Key, response.Headers[i].Value]);
        }

        result.Set("headers", new JsArray(_engine, headers));
        result.Set("body", Binary(response.Body));
        _engine.Call(done, "ok", result);
    }

    /// <summary>
    /// openWebSocket(url, protocols, onEvent): opens a connection through <see cref="IScriptHost.OpenWebSocket"/> and returns
    /// { send(isText, bytes), close(code, reason) }; onEvent runs later, in the host's tasks, with the host's event arguments.
    /// </summary>
    private JsValue OpenWebSocket(JsValue thisValue, JsValue[] args)
    {
        var url = TypeConverter.ToString(args[0]);
        var protocols = new List<string>();
        if (args[1] is ObjectInstance list)
        {
            var length = (int)TypeConverter.ToNumber(list.Get("length"));
            for (var i = 0; i < length; i++)
            {
                protocols.Add(TypeConverter.ToString(list.Get(i)));
            }
        }

        var socket = _host.OpenWebSocket(url, protocols, new JintRealm.JintCallback(args[2], [], null));
        var result = new JsObject(_engine);
        result.Set("send", Function("send", (_, a) =>
        {
            socket.Send(TypeConverter.ToBoolean(a[0]), FromBinary(TypeConverter.ToString(a[1])));
            return JsValue.Undefined;
        }));
        result.Set("close", Function("close", (_, a) =>
        {
            socket.Close(a[0].IsNull() || a[0].IsUndefined() ? null : (int)TypeConverter.ToNumber(a[0]), TypeConverter.ToString(a[1]));
            return JsValue.Undefined;
        }));
        return result;
    }

    /// <summary>
    /// openStream(url, withCredentials, lastEventId, onEvent): an EventSource's request through
    /// <see cref="IScriptHost.FetchStream"/> (GET, Accept: text/event-stream, Last-Event-ID when not empty, credentials included
    /// or same-origin) and returns { close() }. onEvent runs later, in the host's tasks: ("response", status, content type),
    /// ("data", text) with the body decoded as UTF-8 across chunks, ("end") or ("error", message).
    /// </summary>
    private JsValue OpenStream(JsValue thisValue, JsValue[] args)
    {
        var headers = new List<KeyValuePair<string, string>> { new("Accept", "text/event-stream") };
        var lastEventId = TypeConverter.ToString(args[2]);
        if (lastEventId.Length > 0)
        {
            headers.Add(new("Last-Event-ID", lastEventId));
        }

        var request = new ScriptRequest("GET", TypeConverter.ToString(args[0]), headers, [],
            TypeConverter.ToBoolean(args[1]) ? ScriptCredentials.Include : ScriptCredentials.SameOrigin);
        var onEvent = args[3];
        var decoder = new UTF8Encoding(false).GetDecoder();
        var stream = _host.FetchStream(request, new JintRealm.JintCallback(JsValue.Undefined, [], null)
        {
            Native = arguments =>
            {
                var kind = (string)arguments[0]!;
                JsValue[] values = kind switch
                {
                    "response" => [kind, JsNumber.Create(Convert.ToDouble(arguments[1], System.Globalization.CultureInfo.InvariantCulture)), arguments[2] is string type ? new JsString(type) : JsValue.Null],
                    "data" => [kind, Decode(decoder, (string)arguments[1]!)],
                    "error" => [kind, new JsString((string)arguments[1]!)],
                    _ => [kind],
                };
                _engine.Call(onEvent, JsValue.Undefined, values);
            },
        });
        var result = new JsObject(_engine);
        result.Set("close", Function("close", (_, _) =>
        {
            stream.Close();
            return JsValue.Undefined;
        }));
        return result;

        static JsString Decode(Decoder decoder, string binary)
        {
            var bytes = Encoding.Latin1.GetBytes(binary);
            var chars = new char[decoder.GetCharCount(bytes, flush: false)];
            var count = decoder.GetChars(bytes, chars, flush: false);
            return new JsString(new string(chars, 0, count));
        }
    }

    /// <summary>parseUrl(input, base): the absolute URL (href), or null if it does not parse; base null for the document's URL.</summary>
    private JsValue ParseUrl(JsValue thisValue, JsValue[] args)
    {
        var baseUrl = _documentUrl;
        if (args.Length > 1 && !args[1].IsNull() && !args[1].IsUndefined())
        {
            if (!Url.TryParse(TypeConverter.ToString(args[1]), null, out baseUrl))
            {
                return JsValue.Null;
            }
        }

        return Url.TryParse(TypeConverter.ToString(args[0]), baseUrl, out var url) ? url!.Href : JsValue.Null;
    }

    /// <summary>decode(bytes, encoding, fatal, ignoreBOM): the text; a TypeError for invalid data when fatal (<see cref="TextCodec"/>).</summary>
    private JsValue Decode(JsValue thisValue, JsValue[] args) =>
        TextCodec.Decode(FromBinary(TypeConverter.ToString(args[0])), TypeConverter.ToString(args[1]), TypeConverter.ToBoolean(args[2]),
            TypeConverter.ToBoolean(args[3]))
        ?? throw new JavaScriptException(_engine.Intrinsics.TypeError, "Failed to execute 'decode' on 'TextDecoder': The encoded data was not valid.");

    /// <summary>
    /// decoder(encoding, fatal, ignoreBOM): a streaming decoder for TextDecoderStream, an object with decode(bytes, flush) that
    /// keeps the bytes of a character split between chunks; a TypeError for invalid data when fatal.
    /// </summary>
    private JsValue Decoder(JsValue thisValue, JsValue[] args)
    {
        var decoder = new TextCodec.StreamDecoder(TypeConverter.ToString(args[0]), TypeConverter.ToBoolean(args[1]), TypeConverter.ToBoolean(args[2]));
        var result = new JsObject(_engine);
        result.Set("decode", Function("decode", (_, a) =>
            decoder.Decode(FromBinary(TypeConverter.ToString(a[0])), TypeConverter.ToBoolean(a[1]))
            ?? throw new JavaScriptException(_engine.Intrinsics.TypeError, "Failed to execute 'decode' on 'TextDecoderStream': The encoded data was not valid.")));
        return result;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IReadOnlyList<Dom.SelectedFile>, object> FileListStamps = [];
    private static long _lastFileListStamp;

    /// <summary>
    /// inputFiles(input, stamp): the files chosen for a file input (#1273) as [stamp, [[name, type, lastModified, bytes,
    /// relativePath], ...]], or null when the input's files are still those of <c>stamp</c>, so its FileList stays the same
    /// object until the choice changes.
    /// </summary>
    private JsValue InputFiles(JsValue thisValue, JsValue[] args)
    {
        if (args.Length == 0 || args[0] is not NodeWrapper { Node: Dom.Element input })
        {
            return JsValue.Null;
        }

        IReadOnlyList<Dom.SelectedFile> files = input.FormState?.Files ?? [];
        var stamp = files.Count == 0 ? 0L : (long)FileListStamps.GetValue(files, _ => Interlocked.Increment(ref _lastFileListStamp));
        if (args.Length > 1 && args[1].IsNumber() && (long)args[1].AsNumber() == stamp)
        {
            return JsValue.Null;
        }

        var entries = files.Select(file => (JsValue)new JsArray(_engine,
            [file.Name, file.Type, file.LastModified, Binary(file.Bytes), file.RelativePath])).ToArray();
        return new JsArray(_engine, [stamp, new JsArray(_engine, entries)]);
    }

    /// <summary>
    /// formEntries(form, submitter): the engine's entry list of the form (#1315) as [[name, value], ...], a file entry as
    /// [name, value, [name, type, lastModified, bytes, relativePath]].
    /// </summary>
    private JsValue FormEntries(JsValue thisValue, JsValue[] args)
    {
        if (args.Length == 0 || args[0] is not NodeWrapper { Node: Dom.Element form })
        {
            return new JsArray(_engine);
        }

        var submitter = args.Length > 1 && args[1] is NodeWrapper { Node: Dom.Element element } ? element : null;
        var entries = _host.FormEntryList(form, submitter).Select(entry => (JsValue)(entry.File is { } file
            ? new JsArray(_engine, [entry.Name, entry.Value,
                new JsArray(_engine, [file.Name, file.Type, file.LastModified, Binary(file.Bytes), file.RelativePath])])
            : new JsArray(_engine, [entry.Name, entry.Value]))).ToArray();
        return new JsArray(_engine, entries);
    }

    /// <summary>setInputFiles(input, [[name, type, lastModified, bytes, relativePath], ...]): the files of a FileList a script assigned.</summary>
    private JsValue SetInputFiles(JsValue thisValue, JsValue[] args)
    {
        if (args.Length < 2 || args[0] is not NodeWrapper { Node: Dom.Element input } || args[1] is not JsArray entries)
        {
            return JsValue.Undefined;
        }

        var files = new List<Dom.SelectedFile>();
        foreach (var entry in entries)
        {
            var file = (JsArray)entry;
            files.Add(new Dom.SelectedFile(TypeConverter.ToString(file[0]), TypeConverter.ToString(file[1]), (long)TypeConverter.ToNumber(file[2]),
                FromBinary(TypeConverter.ToString(file[3])), TypeConverter.ToString(file[4])));
        }

        input.GetOrCreateFormState(string.Empty).Files = files;
        return JsValue.Undefined;
    }

    /// <summary>
    /// setFormValue(internals, value, state) of ElementInternals (#1307): each of value and state is null, a string, ['file',
    /// [name, type, lastModified, bytes]] or ['entries', [[name, string or [name, type, lastModified, bytes]], ...]].
    /// </summary>
    private JsValue SetFormValue(JsValue thisValue, JsValue[] args)
    {
        if (args.Length < 3 || args[0] is not InternalsWrapper internals)
        {
            throw new JavaScriptException(_engine.Intrinsics.TypeError, "Illegal invocation");
        }

        internals.Bindings.SetFormValue(internals, ToFormValue(args[1]), ToFormValue(args[2]));
        return JsValue.Undefined;
    }

    private static Dom.FormValue? ToFormValue(JsValue value)
    {
        if (value.IsNull() || value.IsUndefined())
        {
            return null;
        }

        if (value is not JsArray tagged)
        {
            return new Dom.FormValue(TypeConverter.ToString(value), null, null);
        }

        if (TypeConverter.ToString(tagged[0]) == "file")
        {
            return new Dom.FormValue(null, ToSelectedFile((JsArray)tagged[1]), null);
        }

        var entries = new List<Dom.FormEntry>();
        foreach (var item in (JsArray)tagged[1])
        {
            var entry = (JsArray)item;
            var name = TypeConverter.ToString(entry[0]);
            entries.Add(entry[1] is JsArray fileTuple
                ? new Dom.FormEntry(name, TypeConverter.ToString(fileTuple[0]), ToSelectedFile(fileTuple))
                : new Dom.FormEntry(name, TypeConverter.ToString(entry[1]), null));
        }

        return new Dom.FormValue(null, null, entries);
    }

    private static Dom.SelectedFile ToSelectedFile(JsArray file) =>
        new(TypeConverter.ToString(file[0]), TypeConverter.ToString(file[1]), (long)TypeConverter.ToNumber(file[2]),
            FromBinary(TypeConverter.ToString(file[3])));

    /// <summary>
    /// formAssociatedEntries(element): null for an element that is no form-associated custom element, else the entries it adds
    /// to new FormData(form), each [name, string] or [name, [name, type, lastModified, bytes]] (#1307).
    /// </summary>
    private JsValue FormAssociatedEntries(JsValue thisValue, JsValue[] args)
    {
        if (args.Length == 0 || args[0] is not NodeWrapper { Node: Dom.Element element }
            || DomBindings.FormAssociatedEntries(element) is not { } entries)
        {
            return JsValue.Null;
        }

        return new JsArray(_engine, [.. entries.Select(entry => (JsValue)new JsArray(_engine, [entry.Name, entry.File is { } file
            ? new JsArray(_engine, [file.Name, file.Type, file.LastModified, Binary(file.Bytes)])
            : new JsString(entry.Value)]))]);
    }

    private static string Binary(byte[] bytes) => Encoding.Latin1.GetString(bytes);

    private static byte[] FromBinary(string text)
    {
        var bytes = new byte[text.Length];
        for (var i = 0; i < text.Length; i++)
        {
            bytes[i] = (byte)text[i];
        }

        return bytes;
    }

    // Parsed once per process: every realm with a document (each iframe, each navigation) evaluates the same script.
    private static readonly Prepared<Acornima.Ast.Script> Prepared = Engine.PrepareScript(Source, SourceUrl);

    private const string Source = NetworkScript.Source;
}
