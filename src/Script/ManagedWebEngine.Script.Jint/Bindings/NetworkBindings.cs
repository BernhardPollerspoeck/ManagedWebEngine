using System.Text;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Interop;
using ManagedWebEngine.Primitives;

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
            Binary(Encoding.UTF8.GetBytes(ToUsvString(args.Length > 0 ? TypeConverter.ToString(args[0]) : string.Empty)))));
        native.Set("encodingName", Function("encodingName", (_, args) =>
            EncodingName(args.Length > 0 ? TypeConverter.ToString(args[0]) : string.Empty) is { } name ? name : JsValue.Null));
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

    /// <summary>decode(bytes, encoding, fatal, ignoreBOM): the text; a TypeError for invalid data when fatal.</summary>
    private JsValue Decode(JsValue thisValue, JsValue[] args)
    {
        var bytes = FromBinary(TypeConverter.ToString(args[0]));
        var fatal = TypeConverter.ToBoolean(args[2]);
        var ignoreBom = TypeConverter.ToBoolean(args[3]);
        Encoding encoding = TypeConverter.ToString(args[1]) switch
        {
            "utf-16le" => new UnicodeEncoding(false, false, fatal),
            "utf-16be" => new UnicodeEncoding(true, false, fatal),
            "windows-1252" => Encoding.Latin1,
            _ => new UTF8Encoding(false, fatal),
        };
        var preamble = TypeConverter.ToString(args[1]) switch
        {
            "utf-16le" => new byte[] { 0xFF, 0xFE },
            "utf-16be" => [0xFE, 0xFF],
            "windows-1252" => [],
            _ => [0xEF, 0xBB, 0xBF],
        };
        var start = !ignoreBom && preamble.Length > 0 && bytes.AsSpan().StartsWith(preamble) ? preamble.Length : 0;
        try
        {
            return encoding.GetString(bytes, start, bytes.Length - start);
        }
        catch (DecoderFallbackException)
        {
            throw new JavaScriptException(_engine.Intrinsics.TypeError, "Failed to execute 'decode' on 'TextDecoder': The encoded data was not valid.");
        }
    }

    /// <summary>
    /// decoder(encoding, fatal, ignoreBOM): a streaming decoder for TextDecoderStream, an object with decode(bytes, flush) that
    /// keeps the bytes of a character split between chunks; a TypeError for invalid data when fatal.
    /// </summary>
    private JsValue Decoder(JsValue thisValue, JsValue[] args)
    {
        var name = TypeConverter.ToString(args[0]);
        var fatal = TypeConverter.ToBoolean(args[1]);
        var ignoreBom = TypeConverter.ToBoolean(args[2]);
        Encoding encoding = name switch
        {
            "utf-16le" => new UnicodeEncoding(false, false, fatal),
            "utf-16be" => new UnicodeEncoding(true, false, fatal),
            "windows-1252" => Encoding.Latin1,
            _ => new UTF8Encoding(false, fatal),
        };
        var preamble = name switch
        {
            "utf-16le" => new byte[] { 0xFF, 0xFE },
            "utf-16be" => [0xFE, 0xFF],
            "windows-1252" => [],
            _ => [0xEF, 0xBB, 0xBF],
        };
        var decoder = encoding.GetDecoder();
        var head = new List<byte>();
        var bomChecked = ignoreBom || preamble.Length == 0;
        var result = new JsObject(_engine);
        result.Set("decode", Function("decode", (_, a) =>
        {
            var bytes = FromBinary(TypeConverter.ToString(a[0]));
            var flush = TypeConverter.ToBoolean(a[1]);
            if (!bomChecked)
            {
                // The byte order mark is taken off once, when the first bytes show whether they start with it.
                head.AddRange(bytes);
                if (head.Count < preamble.Length && !flush && preamble.AsSpan(0, head.Count).SequenceEqual(head.ToArray()))
                {
                    return string.Empty;
                }

                bytes = [.. head];
                if (bytes.AsSpan().StartsWith(preamble))
                {
                    bytes = bytes[preamble.Length..];
                }

                bomChecked = true;
            }

            try
            {
                var chars = new char[decoder.GetCharCount(bytes, 0, bytes.Length, flush)];
                var count = decoder.GetChars(bytes, 0, bytes.Length, chars, 0, flush);
                return new string(chars, 0, count);
            }
            catch (DecoderFallbackException)
            {
                throw new JavaScriptException(_engine.Intrinsics.TypeError, "Failed to execute 'decode' on 'TextDecoderStream': The encoded data was not valid.");
            }
        }));
        return result;
    }

    /// <summary>The encodings TextDecoder knows, by their labels (Encoding standard); null for any other label.</summary>
    private static string? EncodingName(string label) => label.Trim().ToLowerInvariant() switch
    {
        "utf-8" or "utf8" or "unicode-1-1-utf-8" or "unicode11utf8" or "unicode20utf8" or "x-unicode20utf8" => "utf-8",
        "utf-16le" or "utf-16" or "ucs-2" or "unicode" or "csunicode" or "iso-10646-ucs-2" or "unicodefeff" => "utf-16le",
        "utf-16be" or "unicodefffe" => "utf-16be",
        "windows-1252" or "latin1" or "iso-8859-1" or "ascii" or "us-ascii" or "cp1252" or "l1" or "iso8859-1" or "x-cp1252" => "windows-1252",
        _ => null,
    };

    /// <summary>A string with lone surrogates replaced by U+FFFD (USVString conversion).</summary>
    private static string ToUsvString(string text)
    {
        StringBuilder? builder = null;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            var valid = !char.IsSurrogate(c) || (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]));
            if (!valid)
            {
                builder ??= new StringBuilder(text, 0, i, text.Length);
                builder.Append('�');
                continue;
            }

            builder?.Append(c);
            if (char.IsHighSurrogate(c))
            {
                i++;
                builder?.Append(text[i]);
            }
        }

        return builder?.ToString() ?? text;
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

    private const string Source = """
        (function (native, streams) {
          'use strict';
          const g = globalThis;
          const state = new WeakMap();
          const blobBytes = new WeakMap();
          const immutable = new WeakSet();
          const S = (o) => state.get(o);
          const define = (name, value) => Object.defineProperty(g, name, { value, writable: true, enumerable: false, configurable: true });
          const tag = (C, name) => Object.defineProperty(C.prototype, Symbol.toStringTag, { value: name, configurable: true });

          const binToBytes = (bin) => new Uint8Array(native.binToBuffer(bin));
          const bytesToBin = (bytes) => native.bytesToBin(bytes);
          const utf8 = (text) => binToBytes(native.utf8Encode(String(text)));
          const decodeUtf8 = (bytes) => native.decode(bytesToBin(bytes), 'utf-8', false, false);
          function bufferSource(value) {
            if (value instanceof ArrayBuffer) return new Uint8Array(value.slice(0));
            if (ArrayBuffer.isView(value)) return new Uint8Array(value.buffer.slice(value.byteOffset, value.byteOffset + value.byteLength));
            return null;
          }
          function concat(chunks) {
            let length = 0;
            for (const chunk of chunks) length += chunk.length;
            const bytes = new Uint8Array(length);
            let offset = 0;
            for (const chunk of chunks) { bytes.set(chunk, offset); offset += chunk.length; }
            return bytes;
          }
          function pairsOf(init, what) {
            const pairs = [];
            if (init === undefined || init === null) return pairs;
            if (typeof init === 'object' && typeof init[Symbol.iterator] === 'function') {
              for (const pair of init) {
                const items = Array.from(pair);
                if (items.length !== 2) throw new TypeError(`Failed to construct '${what}': each pair must have exactly two items.`);
                pairs.push([String(items[0]), String(items[1])]);
              }
              return pairs;
            }
            if (typeof init === 'object' || typeof init === 'function') {
              for (const key of Object.keys(init)) pairs.push([key, String(init[key])]);
              return pairs;
            }
            throw new TypeError(`Failed to construct '${what}': the argument is not a sequence or a record.`);
          }
          function iterate(list, kind) {
            let index = 0;
            return {
              next() {
                if (index >= list.length) return { value: undefined, done: true };
                const [name, value] = list[index++];
                return { value: kind === 'keys' ? name : kind === 'values' ? value : [name, value], done: false };
              },
              [Symbol.iterator]() { return this; },
            };
          }

          // TextEncoder, TextDecoder
          class TextEncoder {
            get encoding() { return 'utf-8'; }
            encode(input = '') { return utf8(input); }
            // Encoding: the whole code points of the source that fit into the destination (the .NET runtime's jiterpreter, #1258).
            encodeInto(source, destination) {
              if (!(destination instanceof Uint8Array)) throw new TypeError("Failed to execute 'encodeInto' on 'TextEncoder': parameter 2 is not of type 'Uint8Array'.");
              const text = String(source);
              const all = utf8(text);
              if (all.length <= destination.length) {
                destination.set(all);
                return { read: text.length, written: all.length };
              }
              let read = 0, written = 0;
              for (const ch of text) {
                const bytes = utf8(ch);
                if (written + bytes.length > destination.length) break;
                destination.set(bytes, written);
                written += bytes.length;
                read += ch.length;
              }
              return { read, written };
            }
          }
          class TextDecoder {
            constructor(label = 'utf-8', options = {}) {
              const encoding = native.encodingName(String(label));
              if (encoding === null) throw new RangeError(`Failed to construct 'TextDecoder': The encoding label provided ('${label}') is invalid.`);
              state.set(this, { encoding, fatal: !!(options && options.fatal), ignoreBOM: !!(options && options.ignoreBOM) });
            }
            get encoding() { return S(this).encoding; }
            get fatal() { return S(this).fatal; }
            get ignoreBOM() { return S(this).ignoreBOM; }
            decode(input = undefined) {
              if (input === undefined || input === null) return '';
              const bytes = bufferSource(input);
              if (bytes === null) throw new TypeError("Failed to execute 'decode' on 'TextDecoder': The provided value is not of type '(ArrayBuffer or ArrayBufferView)'.");
              const s = S(this);
              return native.decode(bytesToBin(bytes), s.encoding, s.fatal, s.ignoreBOM);
            }
          }

          // TextEncoderStream, TextDecoderStream (Encoding, #1430): transform streams over the encoder and a streaming decoder.
          class TextEncoderStream {
            constructor() {
              let pending = null;
              return streams.transformStream(TextEncoderStream.prototype, (chunk, enqueue) => {
                let text = String(chunk);
                if (pending !== null) { text = pending + text; pending = null; }
                const last = text.charCodeAt(text.length - 1);
                if (last >= 0xD800 && last <= 0xDBFF) { pending = text[text.length - 1]; text = text.slice(0, -1); }
                if (text.length > 0) enqueue(utf8(text));
              }, (enqueue) => { if (pending !== null) enqueue(new Uint8Array([0xEF, 0xBF, 0xBD])); });
            }
            get encoding() { streams.readableOf(this, 'encoding'); return 'utf-8'; }
            get readable() { return streams.readableOf(this, 'readable'); }
            get writable() { return streams.writableOf(this, 'writable'); }
          }
          const textDecoderStreams = new WeakMap();
          class TextDecoderStream {
            constructor(label = 'utf-8', options = {}) {
              const encoding = native.encodingName(String(label));
              if (encoding === null) throw new RangeError(`Failed to construct 'TextDecoderStream': The encoding label provided ('${label}') is invalid.`);
              const fatal = !!(options && options.fatal), ignoreBOM = !!(options && options.ignoreBOM);
              const decoder = native.decoder(encoding, fatal, ignoreBOM);
              const api = streams.transformStream(TextDecoderStream.prototype, (chunk, enqueue) => {
                const bytes = bufferSource(chunk);
                if (bytes === null) throw new TypeError("Failed to execute 'write' on 'TextDecoderStream': The provided value is not of type '(ArrayBuffer or ArrayBufferView)'.");
                const text = decoder.decode(bytesToBin(bytes), false);
                if (text.length > 0) enqueue(text);
              }, (enqueue) => {
                const text = decoder.decode('', true);
                if (text.length > 0) enqueue(text);
              });
              textDecoderStreams.set(api, { encoding, fatal, ignoreBOM });
              return api;
            }
            get encoding() { return textDecoderStreams.get(this).encoding; }
            get fatal() { return textDecoderStreams.get(this).fatal; }
            get ignoreBOM() { return textDecoderStreams.get(this).ignoreBOM; }
            get readable() { return streams.readableOf(this, 'readable'); }
            get writable() { return streams.writableOf(this, 'writable'); }
          }

          // Blob, File
          function partBytes(part) {
            if (part instanceof Blob) return blobBytes.get(part);
            return bufferSource(part) || utf8(part);
          }
          class Blob {
            constructor(parts = [], options = {}) {
              if (parts === null || typeof parts !== 'object' || typeof parts[Symbol.iterator] !== 'function') {
                throw new TypeError("Failed to construct 'Blob': The provided value cannot be converted to a sequence.");
              }
              const chunks = [];
              for (const part of parts) chunks.push(partBytes(part));
              blobBytes.set(this, concat(chunks));
              const type = options && options.type !== undefined ? String(options.type) : '';
              state.set(this, { type: /^[\x20-\x7e]*$/.test(type) ? type.toLowerCase() : '' });
            }
            get size() { return blobBytes.get(this).length; }
            get type() { return S(this).type; }
            slice(start = 0, end = undefined, type = '') {
              const bytes = blobBytes.get(this);
              const size = bytes.length;
              const clamp = (value) => value < 0 ? Math.max(size + value, 0) : Math.min(value, size);
              const from = clamp(Math.trunc(Number(start)) || 0);
              const to = end === undefined ? size : clamp(Math.trunc(Number(end)) || 0);
              return new Blob([bytes.slice(from, Math.max(from, to))], { type });
            }
            text() { return Promise.resolve(decodeUtf8(blobBytes.get(this))); }
            arrayBuffer() { return Promise.resolve(blobBytes.get(this).slice().buffer); }
            bytes() { return Promise.resolve(blobBytes.get(this).slice()); }
            stream() {
              const bytes = blobBytes.get(this);
              return streams.byteStream((c) => { if (bytes.length > 0) c.enqueue(bytes.slice()); c.close(); });
            }
          }
          class File extends Blob {
            constructor(parts, name, options = {}) {
              if (arguments.length < 2) throw new TypeError("Failed to construct 'File': 2 arguments required.");
              super(parts, options);
              const s = S(this);
              s.name = String(name);
              s.lastModified = options && options.lastModified !== undefined ? Number(options.lastModified) : Date.now();
            }
            get name() { return S(this).name; }
            get lastModified() { return S(this).lastModified; }
          }

          // URLSearchParams
          function formEncode(text) {
            return encodeURIComponent(String(text).replace(/[\ud800-\udbff](?![\udc00-\udfff])|(?<![\ud800-\udbff])[\udc00-\udfff]/g, '�'))
              .replace(/[!'()~]/g, (c) => '%' + c.charCodeAt(0).toString(16).toUpperCase()).replace(/%20/g, '+');
          }
          function formDecode(text) {
            const bytes = utf8(text.replace(/\+/g, ' '));
            const out = [];
            const hex = (c) => (c >= 48 && c <= 57) || (c >= 65 && c <= 70) || (c >= 97 && c <= 102);
            for (let i = 0; i < bytes.length; i++) {
              if (bytes[i] === 37 && i + 2 < bytes.length && hex(bytes[i + 1]) && hex(bytes[i + 2])) {
                out.push(parseInt(String.fromCharCode(bytes[i + 1], bytes[i + 2]), 16));
                i += 2;
              } else {
                out.push(bytes[i]);
              }
            }
            return decodeUtf8(new Uint8Array(out));
          }
          function parseQuery(text) {
            const list = [];
            for (const part of text.split('&')) {
              if (part === '') continue;
              const equals = part.indexOf('=');
              list.push(equals < 0 ? [formDecode(part), ''] : [formDecode(part.slice(0, equals)), formDecode(part.slice(equals + 1))]);
            }
            return list;
          }
          class URLSearchParams {
            constructor(init = '') {
              let list;
              if (init instanceof URLSearchParams) list = S(init).list.map((pair) => pair.slice());
              else if (typeof init === 'object' && init !== null) list = pairsOf(init, 'URLSearchParams');
              else { const text = String(init); list = parseQuery(text.startsWith('?') ? text.slice(1) : text); }
              state.set(this, { list, owner: null });
            }
            get size() { return S(this).list.length; }
            append(name, value) { S(this).list.push([String(name), String(value)]); update(this); }
            delete(name, value = undefined) {
              const s = S(this);
              name = String(name);
              s.list = s.list.filter(([n, v]) => n !== name || (value !== undefined && v !== String(value)));
              update(this);
            }
            get(name) { const pair = S(this).list.find(([n]) => n === String(name)); return pair ? pair[1] : null; }
            getAll(name) { return S(this).list.filter(([n]) => n === String(name)).map(([, v]) => v); }
            has(name, value = undefined) { return S(this).list.some(([n, v]) => n === String(name) && (value === undefined || v === String(value))); }
            set(name, value) {
              const s = S(this);
              name = String(name);
              const index = s.list.findIndex(([n]) => n === name);
              if (index < 0) s.list.push([name, String(value)]);
              else { s.list[index][1] = String(value); s.list = s.list.filter(([n], i) => i <= index || n !== name); }
              update(this);
            }
            sort() {
              const s = S(this);
              s.list = s.list.map((pair, index) => [pair, index])
                .sort((a, b) => (a[0][0] < b[0][0] ? -1 : a[0][0] > b[0][0] ? 1 : a[1] - b[1])).map(([pair]) => pair);
              update(this);
            }
            forEach(callback, thisArg = undefined) { for (const [n, v] of S(this).list.slice()) callback.call(thisArg, v, n, this); }
            entries() { return iterate(S(this).list, 'entries'); }
            keys() { return iterate(S(this).list, 'keys'); }
            values() { return iterate(S(this).list, 'values'); }
            [Symbol.iterator]() { return this.entries(); }
            toString() { return S(this).list.map(([n, v]) => formEncode(n) + '=' + formEncode(v)).join('&'); }
          }
          function update(params) {
            const owner = S(params).owner;
            if (owner) {
              const text = params.toString();
              setHref(owner, hrefWith(S(owner).parts, { search: text === '' ? '' : '?' + text }), false);
            }
          }

          // URL
          const URL_PARTS = /^([a-zA-Z][a-zA-Z0-9+.-]*:)(?:\/\/(?:([^:@\/?#]*)(?::([^@\/?#]*))?@)?(\[[^\]]*\]|[^:\/?#]*)(?::(\d*))?)?([^?#]*)(\?[^#]*)?(#.*)?$/;
          const SPECIAL_PORTS = { 'http:': '80', 'https:': '443', 'ws:': '80', 'wss:': '443', 'ftp:': '21' };
          function split(href) {
            const m = URL_PARTS.exec(href);
            return {
              protocol: m[1].toLowerCase(), username: m[2] || '', password: m[3] || '', hostname: m[4] || '', port: m[5] || '',
              pathname: m[6] || '', search: m[7] && m[7] !== '?' ? m[7] : '', hash: m[8] && m[8] !== '#' ? m[8] : '',
              hasAuthority: href.slice(m[1].length).startsWith('//'),
            };
          }
          function hrefWith(parts, changes) {
            const p = Object.assign({}, parts, changes);
            let text = p.protocol;
            if (p.hasAuthority) {
              text += '//';
              if (p.username || p.password) text += p.username + (p.password ? ':' + p.password : '') + '@';
              text += p.hostname + (p.port ? ':' + p.port : '');
            }
            return text + p.pathname + p.search + p.hash;
          }
          function setHref(url, href, refreshParams) {
            const parsed = native.parseUrl(href, null);
            if (parsed === null) return false;
            const s = S(url);
            s.href = parsed;
            s.parts = split(parsed);
            if (SPECIAL_PORTS[s.parts.protocol] === s.parts.port) s.parts.port = '';
            if (refreshParams && s.params) S(s.params).list = parseQuery(s.parts.search.slice(1));
            return true;
          }
          class URL {
            constructor(url, base = undefined) {
              const href = native.parseUrl(String(url), base === undefined ? undefined : (base instanceof URL ? base.href : String(base)));
              if (href === null || (base !== undefined && native.parseUrl(String(base), null) === null)) {
                throw new TypeError(`Failed to construct 'URL': Invalid URL`);
              }
              state.set(this, { href: '', parts: null, params: null });
              setHref(this, href, false);
            }
            static canParse(url, base = undefined) { try { new URL(url, base); return true; } catch { return false; } }
            // URL.createObjectURL(blob) and URL.revokeObjectURL(url) (#1272): a blob: URL of the document's or worker's store.
            static createObjectURL(obj) {
              if (arguments.length < 1) throw new TypeError("Failed to execute 'createObjectURL' on 'URL': 1 argument required, but only 0 present.");
              if (!(obj instanceof Blob)) throw new TypeError("Failed to execute 'createObjectURL' on 'URL': Overload resolution failed.");
              const url = native.createBlobUrl(bytesToBin(blobBytes.get(obj)), obj.type);
              if (url === null) throw new DOMException("Failed to execute 'createObjectURL' on 'URL': Object URLs are not available.", 'NotSupportedError');
              return url;
            }
            static revokeObjectURL(url) {
              if (arguments.length < 1) throw new TypeError("Failed to execute 'revokeObjectURL' on 'URL': 1 argument required, but only 0 present.");
              native.revokeObjectURL(String(url));
            }
            static parse(url, base = undefined) { try { return new URL(url, base); } catch { return null; } }
            get href() { return S(this).href; }
            set href(value) { if (!setHref(this, String(value), true)) throw new TypeError(`Failed to set the 'href' property on 'URL': Invalid URL`); }
            get origin() {
              const p = S(this).parts;
              return SPECIAL_PORTS[p.protocol] !== undefined ? p.protocol + '//' + p.hostname + (p.port ? ':' + p.port : '') : 'null';
            }
            get protocol() { return S(this).parts.protocol; }
            set protocol(value) { const v = String(value).replace(/:.*$/, ''); setHref(this, hrefWith(S(this).parts, { protocol: v + ':' }), false); }
            get username() { return S(this).parts.username; }
            set username(value) { setHref(this, hrefWith(S(this).parts, { username: encodeURIComponent(String(value)) }), false); }
            get password() { return S(this).parts.password; }
            set password(value) { setHref(this, hrefWith(S(this).parts, { password: encodeURIComponent(String(value)) }), false); }
            get host() { const p = S(this).parts; return p.hostname + (p.port ? ':' + p.port : ''); }
            set host(value) {
              const m = /^([^:\/?#]*)(?::(\d*))?/.exec(String(value));
              setHref(this, hrefWith(S(this).parts, { hostname: m[1], port: m[2] !== undefined ? m[2] : S(this).parts.port }), false);
            }
            get hostname() { return S(this).parts.hostname; }
            set hostname(value) { setHref(this, hrefWith(S(this).parts, { hostname: String(value).replace(/[:\/?#].*$/, '') }), false); }
            get port() { return S(this).parts.port; }
            set port(value) { const m = /^\d*/.exec(String(value)); setHref(this, hrefWith(S(this).parts, { port: m[0] }), false); }
            get pathname() { return S(this).parts.pathname; }
            set pathname(value) {
              let path = String(value).replace(/[?#]/g, (c) => encodeURIComponent(c));
              if (S(this).parts.hasAuthority && !path.startsWith('/')) path = '/' + path;
              setHref(this, hrefWith(S(this).parts, { pathname: path }), false);
            }
            get search() { return S(this).parts.search; }
            set search(value) {
              let text = String(value).replace(/#/g, '%23');
              if (text.startsWith('?')) text = text.slice(1);
              setHref(this, hrefWith(S(this).parts, { search: text === '' ? '' : '?' + text }), true);
            }
            get searchParams() {
              const s = S(this);
              if (!s.params) { s.params = new URLSearchParams(s.parts.search); S(s.params).owner = this; }
              return s.params;
            }
            get hash() { return S(this).parts.hash; }
            set hash(value) {
              let text = String(value);
              if (text.startsWith('#')) text = text.slice(1);
              setHref(this, hrefWith(S(this).parts, { hash: text === '' ? '' : '#' + text }), false);
            }
            toString() { return S(this).href; }
            toJSON() { return S(this).href; }
          }

          // FormData
          function entryValue(value, filename) {
            if (value instanceof Blob) {
              if (!(value instanceof File) || filename !== undefined) {
                return new File([value], filename !== undefined ? String(filename) : value instanceof File ? value.name : 'blob', { type: value.type });
              }
              return value;
            }
            return String(value);
          }
          class FormData {
            constructor(form = undefined, submitter = null) {
              const list = [];
              if (form !== undefined) {
                if (!form || form.localName !== 'form') throw new TypeError("Failed to construct 'FormData': parameter 1 is not of type 'HTMLFormElement'.");
                if (submitter !== null && submitter !== undefined) {
                  // HTML (FormData constructor): the submitter must be a submit button of this form.
                  const tag = submitter.localName;
                  const isSubmit = tag === 'button' ? submitter.type === 'submit' : tag === 'input' && (submitter.type === 'submit' || submitter.type === 'image');
                  if (!isSubmit) throw new TypeError("Failed to construct 'FormData': The specified element is not a submit button.");
                  if (submitter.form !== form) throw new DOMException("Failed to construct 'FormData': The specified element is not owned by this form element.", 'NotFoundError');
                }
                // The engine's entry list (#1315), the one a submission sends: [name, value] or [name, value, [file]].
                for (const [name, value, file] of native.formEntries(form, submitter === undefined ? null : submitter)) {
                  if (!file) { list.push([name, value]); continue; }
                  const [fileName, type, lastModified, bin, relativePath] = file;
                  const entry = new File([binToBytes(bin)], fileName, { type, lastModified });
                  S(entry).relativePath = relativePath;
                  list.push([name, entry]);
                }
              }
              state.set(this, { list });
            }
            append(name, value, filename = undefined) { S(this).list.push([String(name), entryValue(value, filename)]); }
            delete(name) { const s = S(this); s.list = s.list.filter(([n]) => n !== String(name)); }
            get(name) { const pair = S(this).list.find(([n]) => n === String(name)); return pair ? pair[1] : null; }
            getAll(name) { return S(this).list.filter(([n]) => n === String(name)).map(([, v]) => v); }
            has(name) { return S(this).list.some(([n]) => n === String(name)); }
            set(name, value, filename = undefined) {
              const s = S(this);
              name = String(name);
              const entry = [name, entryValue(value, filename)];
              const index = s.list.findIndex(([n]) => n === name);
              if (index < 0) s.list.push(entry);
              else s.list = s.list.filter(([n], i) => i <= index || n !== name).map((pair, i) => (i === index ? entry : pair));
            }
            forEach(callback, thisArg = undefined) { for (const [n, v] of S(this).list.slice()) callback.call(thisArg, v, n, this); }
            entries() { return iterate(S(this).list, 'entries'); }
            keys() { return iterate(S(this).list, 'keys'); }
            values() { return iterate(S(this).list, 'values'); }
            [Symbol.iterator]() { return this.entries(); }
          }
          // setFormValue of ElementInternals (#1307): a File or a FormData goes to the engine as plain data, anything else as
          // a string; null and undefined submit nothing. Without a state the value is the state.
          const fileTuple = (file) => [file.name, file.type, file.lastModified, bytesToBin(blobBytes.get(file))];
          const fileFromTuple = ([name, type, lastModified, bin]) => new File([binToBytes(bin)], name, { type, lastModified });
          const formValue = (value) => {
            if (value === null || value === undefined) return null;
            if (value instanceof File) return ['file', fileTuple(value)];
            if (value instanceof FormData) return ['entries', S(value).list.map(([n, v]) => [n, v instanceof File ? fileTuple(v) : v])];
            return String(value);
          };
          if (typeof g.ElementInternals === 'function') {
            Object.defineProperty(g.ElementInternals.prototype, 'setFormValue', {
              value: function setFormValue(value, state = undefined) {
                if (arguments.length < 1) throw new TypeError("Failed to execute 'setFormValue' on 'ElementInternals': 1 argument required, but only 0 present.");
                const converted = formValue(value);
                native.setFormValue(this, converted, arguments.length > 1 && state !== undefined ? formValue(state) : converted);
              },
              writable: true, enumerable: true, configurable: true,
            });
          }
          function multipart(formData) {
            const boundary = '----ManagedWebEngineFormBoundary' + Math.random().toString(36).slice(2, 14);
            const escape = (text) => text.replace(/\r/g, '%0D').replace(/\n/g, '%0A').replace(/"/g, '%22');
            const chunks = [];
            for (const [name, value] of S(formData).list) {
              let head = `--${boundary}\r\nContent-Disposition: form-data; name="${escape(name)}"`;
              if (value instanceof File) {
                head += `; filename="${escape(value.name)}"\r\nContent-Type: ${value.type || 'application/octet-stream'}`;
                chunks.push(utf8(head + '\r\n\r\n'), blobBytes.get(value), utf8('\r\n'));
              } else {
                chunks.push(utf8(head + '\r\n\r\n' + value.replace(/\r(?!\n)|(?<!\r)\n/g, '\r\n') + '\r\n'));
              }
            }
            chunks.push(utf8(`--${boundary}--\r\n`));
            return { bytes: concat(chunks), type: 'multipart/form-data; boundary=' + boundary };
          }

          // Headers
          const TOKEN = /^[!#$%&'*+\-.^_`|~0-9A-Za-z]+$/;
          function headerName(name, what) {
            name = String(name);
            if (!TOKEN.test(name)) throw new TypeError(`Failed to execute '${what}' on 'Headers': Invalid name`);
            return name;
          }
          function headerValue(value, what) {
            value = String(value).replace(/^[\t\n\r ]+|[\t\n\r ]+$/g, '');
            if (/[\0\r\n]/.test(value)) throw new TypeError(`Failed to execute '${what}' on 'Headers': Invalid value`);
            return value;
          }
          // The Fetch standard's forbidden request headers: a script's request never sets them, the loader does.
          const FORBIDDEN = ['accept-charset', 'accept-encoding', 'access-control-request-headers', 'access-control-request-method',
            'connection', 'content-length', 'cookie', 'cookie2', 'date', 'dnt', 'expect', 'host', 'keep-alive', 'origin', 'referer',
            'set-cookie', 'te', 'trailer', 'transfer-encoding', 'upgrade', 'via'];
          const forbidden = (name) => { const lower = name.toLowerCase(); return FORBIDDEN.includes(lower) || lower.startsWith('proxy-') || lower.startsWith('sec-'); };
          const requestGuard = new WeakSet();
          function mutable(headers, what) {
            if (immutable.has(headers)) throw new TypeError(`Failed to execute '${what}' on 'Headers': Headers are immutable`);
          }
          function sortedHeaders(headers) {
            const names = [...new Set(S(headers).list.map(([n]) => n.toLowerCase()))].sort();
            const result = [];
            for (const name of names) {
              if (name === 'set-cookie') for (const value of headers.getSetCookie()) result.push([name, value]);
              else result.push([name, headers.get(name)]);
            }
            return result;
          }
          class Headers {
            constructor(init = undefined) {
              state.set(this, { list: [] });
              if (init instanceof Headers) for (const [n, v] of S(init).list) this.append(n, v);
              else for (const [n, v] of pairsOf(init, 'Headers')) this.append(n, v);
            }
            append(name, value) {
              mutable(this, 'append');
              name = headerName(name, 'append');
              value = headerValue(value, 'append');
              if (requestGuard.has(this) && forbidden(name)) return;
              S(this).list.push([name, value]);
            }
            delete(name) {
              mutable(this, 'delete');
              const lower = headerName(name, 'delete').toLowerCase();
              if (requestGuard.has(this) && forbidden(lower)) return;
              S(this).list = S(this).list.filter(([n]) => n.toLowerCase() !== lower);
            }
            get(name) {
              const lower = headerName(name, 'get').toLowerCase();
              const values = S(this).list.filter(([n]) => n.toLowerCase() === lower).map(([, v]) => v);
              return values.length === 0 ? null : values.join(', ');
            }
            getSetCookie() { return S(this).list.filter(([n]) => n.toLowerCase() === 'set-cookie').map(([, v]) => v); }
            has(name) { const lower = headerName(name, 'has').toLowerCase(); return S(this).list.some(([n]) => n.toLowerCase() === lower); }
            set(name, value) {
              mutable(this, 'set');
              name = headerName(name, 'set');
              value = headerValue(value, 'set');
              if (requestGuard.has(this) && forbidden(name)) return;
              const lower = name.toLowerCase();
              const s = S(this);
              const index = s.list.findIndex(([n]) => n.toLowerCase() === lower);
              if (index < 0) s.list.push([name, value]);
              else { s.list[index] = [s.list[index][0], value]; s.list = s.list.filter(([n], i) => i <= index || n.toLowerCase() !== lower); }
            }
            forEach(callback, thisArg = undefined) { for (const [n, v] of sortedHeaders(this)) callback.call(thisArg, v, n, this); }
            entries() { return iterate(sortedHeaders(this), 'entries'); }
            keys() { return iterate(sortedHeaders(this), 'keys'); }
            values() { return iterate(sortedHeaders(this), 'values'); }
            [Symbol.iterator]() { return this.entries(); }
          }

          // Bodies of Request and Response
          function extractBody(body, what) {
            if (body === undefined || body === null) return null;
            if (streams.isReadable(body)) {
              if (streams.locked(body) || streams.disturbed(body)) throw new TypeError(`Failed to construct '${what}': The ReadableStream is locked or disturbed.`);
              return { bytes: null, stream: body, type: null };
            }
            if (body instanceof Blob) return { bytes: blobBytes.get(body), type: body.type || null };
            if (body instanceof URLSearchParams) return { bytes: utf8(body.toString()), type: 'application/x-www-form-urlencoded;charset=UTF-8' };
            if (body instanceof FormData) return multipart(body);
            const bytes = bufferSource(body);
            if (bytes !== null) return { bytes, type: null };
            return { bytes: utf8(body), type: 'text/plain;charset=UTF-8' };
          }
          // The body stream of a Request or Response over the bytes the engine holds (Streams Standard, #1430): a byte stream
          // with the bytes in one chunk; reading it uses the body up. A body given as a ReadableStream is that stream itself.
          function bodyStream(s) {
            return streams.byteStream((controller) => {
              s.bodyUsed = true;
              if (s.body.length > 0) controller.enqueue(s.body.slice());
              controller.close();
            });
          }
          function consume(object, what) {
            const s = S(object);
            if (s.streamBody) {
              if (streams.locked(s.stream)) return Promise.reject(new TypeError(`Failed to execute '${what}' on '${object[Symbol.toStringTag]}': body stream is locked`));
              if (streams.disturbed(s.stream)) return Promise.reject(new TypeError(`Failed to execute '${what}' on '${object[Symbol.toStringTag]}': body stream already read`));
              return streams.readAllBytes(s.stream).then(concat);
            }
            if (s.stream && streams.locked(s.stream)) return Promise.reject(new TypeError(`Failed to execute '${what}' on '${object[Symbol.toStringTag]}': body stream is locked`));
            if (s.bodyUsed) return Promise.reject(new TypeError(`Failed to execute '${what}' on '${object[Symbol.toStringTag]}': body stream already read`));
            if (s.body !== null) s.bodyUsed = true;
            return Promise.resolve(s.body === null ? new Uint8Array(0) : s.body);
          }
          class Body {
            get body() {
              const s = S(this);
              if (s.streamBody) return s.stream;
              if (s.body === null) return null;
              return s.stream || (s.stream = bodyStream(s));
            }
            get bodyUsed() { const s = S(this); return s.streamBody ? streams.disturbed(s.stream) : s.bodyUsed; }
            text() { return consume(this, 'text').then(decodeUtf8); }
            json() { return consume(this, 'json').then((bytes) => JSON.parse(decodeUtf8(bytes))); }
            arrayBuffer() { return consume(this, 'arrayBuffer').then((bytes) => bytes.slice().buffer); }
            bytes() { return consume(this, 'bytes').then((bytes) => bytes.slice()); }
            blob() {
              return consume(this, 'blob').then((bytes) => new Blob([bytes], { type: S(this).headers.get('content-type') || '' }));
            }
          }

          // Request
          const NORMALIZED_METHODS = ['DELETE', 'GET', 'HEAD', 'OPTIONS', 'POST', 'PUT'];
          function normalizeMethod(method, what) {
            method = String(method);
            if (!TOKEN.test(method)) throw new TypeError(`Failed to execute '${what}': '${method}' is not a valid HTTP method.`);
            const upper = method.toUpperCase();
            if (['CONNECT', 'TRACE', 'TRACK'].includes(upper)) throw new TypeError(`Failed to execute '${what}': '${method}' HTTP method is unsupported.`);
            return NORMALIZED_METHODS.includes(upper) ? upper : method;
          }
          class Request extends Body {
            constructor(input, init = {}) {
              super();
              init = init || {};
              const source = input instanceof Request ? S(input) : null;
              let url = source ? source.url : native.parseUrl(String(input), undefined);
              if (url === null) throw new TypeError(`Failed to construct 'Request': Failed to parse URL from ${input}`);
              const method = init.method !== undefined ? normalizeMethod(init.method, "construct 'Request'") : source ? source.method : 'GET';
              const headers = new Headers();
              requestGuard.add(headers);
              const given = new Headers(init.headers !== undefined ? init.headers : source ? source.headers : undefined);
              for (const [n, v] of S(given).list) headers.append(n, v);
              let body = source ? source.body : null;
              let stream = source && source.streamBody ? source.stream : null;
              if (init.body !== undefined && init.body !== null) {
                if (method === 'GET' || method === 'HEAD') throw new TypeError("Failed to construct 'Request': Request with GET/HEAD method cannot have body.");
                const extracted = extractBody(init.body, 'Request');
                body = extracted.bytes;
                stream = extracted.stream || null;
                if (extracted.type !== null && !headers.has('content-type')) headers.append('Content-Type', extracted.type);
              }
              // A ReadableStream body (#1430) needs duplex 'half': the request is sent while the stream is read.
              const duplex = init.duplex !== undefined ? String(init.duplex) : source ? source.duplex : undefined;
              if (duplex !== undefined && duplex !== 'half') throw new TypeError(`Failed to construct 'Request': The provided value '${duplex}' is not a valid enum value of type RequestDuplex.`);
              if (stream !== null && init.body !== undefined && duplex !== 'half') throw new TypeError("Failed to construct 'Request': The duplex member must be specified for a request with a streaming body");
              if (source && init.body === undefined && source.bodyUsed) throw new TypeError("Failed to construct 'Request': Cannot construct a Request with a Request object that has already been used.");
              const credentials = String(init.credentials !== undefined ? init.credentials : source ? source.credentials : 'same-origin');
              if (!['omit', 'same-origin', 'include'].includes(credentials)) throw new TypeError(`Failed to construct 'Request': The provided value '${credentials}' is not a valid enum value of type RequestCredentials.`);
              let signal = init.signal !== undefined ? init.signal : source ? source.signal : null;
              if (signal === null) signal = new AbortController().signal;
              state.set(this, {
                url, method, headers, body, bodyUsed: false, credentials, signal, duplex,
                stream, streamBody: stream !== null,
                mode: String(init.mode !== undefined ? init.mode : source ? source.mode : 'cors'),
                cache: String(init.cache !== undefined ? init.cache : source ? source.cache : 'default'),
                redirect: String(init.redirect !== undefined ? init.redirect : source ? source.redirect : 'follow'),
              });
            }
            get url() { return S(this).url; }
            get method() { return S(this).method; }
            get headers() { return S(this).headers; }
            get credentials() { return S(this).credentials; }
            get signal() { return S(this).signal; }
            get mode() { return S(this).mode; }
            get cache() { return S(this).cache; }
            get redirect() { return S(this).redirect; }
            get duplex() { return 'half'; }
            clone() {
              if (this.bodyUsed) throw new TypeError("Failed to execute 'clone' on 'Request': Request body is already used");
              const s = S(this);
              if (!s.streamBody) return new Request(this);
              const [mine, theirs] = streams.tee(s.stream);
              s.stream = mine;
              const r = new Request(this);
              S(r).stream = theirs;
              return r;
            }
          }

          // Response
          class Response extends Body {
            constructor(body = null, init = {}) {
              super();
              init = init || {};
              const status = init.status !== undefined ? Number(init.status) : 200;
              if (!(status >= 200 && status <= 599)) throw new RangeError(`Failed to construct 'Response': The status provided (${status}) is outside the range [200, 599].`);
              const headers = new Headers(init.headers);
              let bytes = null;
              let stream = null;
              if (body !== null && body !== undefined) {
                if ([204, 205, 304].includes(status)) throw new TypeError("Failed to construct 'Response': Response with null body status cannot have body");
                const extracted = extractBody(body, 'Response');
                bytes = extracted.bytes;
                stream = extracted.stream || null;
                if (extracted.type !== null && !headers.has('content-type')) headers.append('Content-Type', extracted.type);
              }
              state.set(this, {
                status, statusText: init.statusText !== undefined ? String(init.statusText) : '', headers, body: bytes, bodyUsed: false,
                type: 'default', url: '', redirected: false, stream, streamBody: stream !== null,
              });
            }
            static error() { const r = new Response(); Object.assign(S(r), { status: 0, type: 'error' }); immutable.add(S(r).headers); return r; }
            static json(data, init = {}) {
              const text = JSON.stringify(data);
              if (text === undefined) throw new TypeError("Failed to execute 'json' on 'Response': The data is not JSON serializable");
              const headers = new Headers(init && init.headers);
              if (!headers.has('content-type')) headers.set('Content-Type', 'application/json');
              return new Response(text, Object.assign({}, init, { headers }));
            }
            static redirect(url, status = 302) {
              const href = native.parseUrl(String(url), undefined);
              if (href === null) throw new TypeError(`Failed to execute 'redirect' on 'Response': Invalid URL`);
              if (![301, 302, 303, 307, 308].includes(status)) throw new RangeError("Failed to execute 'redirect' on 'Response': Invalid status code");
              const r = new Response(null, { status, headers: { Location: href } });
              immutable.add(S(r).headers);
              return r;
            }
            get ok() { const status = S(this).status; return status >= 200 && status <= 299; }
            get status() { return S(this).status; }
            get statusText() { return S(this).statusText; }
            get headers() { return S(this).headers; }
            get type() { return S(this).type; }
            get url() { return S(this).url; }
            get redirected() { return S(this).redirected; }
            clone() {
              const s = S(this);
              if (this.bodyUsed) throw new TypeError("Failed to execute 'clone' on 'Response': Response body is already used");
              const r = new Response();
              Object.assign(S(r), s, { headers: new Headers(s.headers), stream: null });
              if (s.streamBody) [s.stream, S(r).stream] = streams.tee(s.stream);
              if (immutable.has(s.headers)) immutable.add(S(r).headers);
              return r;
            }
          }
          function networkResponse(data) {
            const r = new Response();
            const headers = new Headers();
            for (const [n, v] of data.headers) {
              try { headers.append(n, v); } catch { /* a header the Headers rules reject is left out */ }
            }
            immutable.add(headers);
            Object.assign(S(r), {
              status: data.status, statusText: data.statusText, headers, body: binToBytes(data.body), type: 'basic', url: data.url, redirected: data.redirected,
            });
            return r;
          }
          const requestHeaders = (headers) => S(headers).list.map((pair) => pair.slice());
          const abortError = () => new DOMException('The operation was aborted.', 'AbortError');

          // fetch
          function fetch(input, init = undefined) {
            return new Promise((resolve, reject) => {
              const request = new Request(input, init);
              const s = S(request);
              const signal = s.signal;
              if (signal.aborted) { reject(signal.reason); return; }
              if (s.body !== null) s.bodyUsed = input instanceof Request && (init === undefined || init.body === undefined) ? (S(input).bodyUsed = true) : false;
              // Watched from the start, also while a stream body is read.
              let settled = false;
              let abort = null;
              let cancelBody = null;
              const onAbort = () => {
                if (settled) return;
                settled = true;
                if (abort) abort();
                if (cancelBody) cancelBody(signal.reason);
                reject(signal.reason);
              };
              signal.addEventListener('abort', onAbort);
              const fail = (error) => {
                signal.removeEventListener('abort', onAbort);
                if (settled) return;
                settled = true;
                reject(error);
              };
              if (s.streamBody) {
                // A ReadableStream body (#1430): read to its end, then sent with the request; an abort cancels it.
                if (streams.locked(s.stream) || streams.disturbed(s.stream)) { fail(new TypeError('Failed to fetch: the request body stream is locked or disturbed')); return; }
                streams.readAllBytes(s.stream, (cancel) => { cancelBody = cancel; })
                  .then((chunks) => { cancelBody = null; send(concat(chunks)); }, () => fail(new TypeError('Failed to fetch')));
              } else send(s.body);
              function send(body) {
                if (settled) return;
                abort = native.send(s.method, s.url, requestHeaders(s.headers), body === null ? '' : bytesToBin(body), s.credentials, (kind, data) => {
                  signal.removeEventListener('abort', onAbort);
                  if (settled) return;
                  settled = true;
                  if (kind === 'ok') resolve(networkResponse(data));
                  else if (kind === 'abort') reject(abortError());
                  else reject(new TypeError('Failed to fetch'));
                });
              }
            });
          }

          // ProgressEvent
          class ProgressEvent extends Event {
            constructor(type, init = {}) {
              super(type, init);
              init = init || {};
              state.set(this, { lengthComputable: !!init.lengthComputable, loaded: Number(init.loaded) || 0, total: Number(init.total) || 0 });
            }
            get lengthComputable() { return S(this).lengthComputable; }
            get loaded() { return S(this).loaded; }
            get total() { return S(this).total; }
          }

          // XMLHttpRequest
          const XHR_STATES = { UNSENT: 0, OPENED: 1, HEADERS_RECEIVED: 2, LOADING: 3, DONE: 4 };
          const XHR_EVENTS = ['readystatechange', 'loadstart', 'progress', 'abort', 'error', 'load', 'timeout', 'loadend'];
          class XMLHttpRequestEventTarget extends EventTarget {}
          class XMLHttpRequestUpload extends XMLHttpRequestEventTarget {}
          function handlerProperties(C, names) {
            for (const name of names) {
              Object.defineProperty(C.prototype, 'on' + name, {
                get() { const s = S(this); return s.handlers && s.handlers[name] || null; },
                set(value) {
                  const s = S(this);
                  s.handlers = s.handlers || {};
                  const first = !(name in s.handlers);
                  s.handlers[name] = typeof value === 'function' ? value : null;
                  if (first) this.addEventListener(name, (event) => { const h = S(this).handlers[name]; if (h) h.call(this, event); });
                },
                enumerable: true, configurable: true,
              });
            }
          }
          handlerProperties(XMLHttpRequestEventTarget, XHR_EVENTS.filter((name) => name !== 'readystatechange'));
          function invalidState(what) { return new DOMException(`Failed to execute '${what}' on 'XMLHttpRequest': The object's state must be OPENED.`, 'InvalidStateError'); }
          function fire(target, type, loaded = 0, total = 0, lengthComputable = false) {
            target.dispatchEvent(type === 'readystatechange' ? new Event(type) : new ProgressEvent(type, { loaded, total, lengthComputable }));
          }
          function changeState(xhr, readyState) {
            S(xhr).readyState = readyState;
            fire(xhr, 'readystatechange');
          }
          function stopTimer(s) {
            if (s.timer !== null) { clearTimeout(s.timer); s.timer = null; }
          }
          function requestError(xhr, type) {
            const s = S(xhr);
            stopTimer(s);
            s.send = false;
            s.response = null;
            s.failed = true;
            changeState(xhr, XHR_STATES.DONE);
            fire(xhr, type);
            fire(xhr, 'loadend');
          }
          function charsetOf(contentType) {
            const m = /;\s*charset\s*=\s*"?([^";]+)/i.exec(contentType || '');
            return m && native.encodingName(m[1]) || 'utf-8';
          }
          class XMLHttpRequest extends XMLHttpRequestEventTarget {
            constructor() {
              super();
              state.set(this, {
                readyState: 0, method: 'GET', url: null, headers: [], send: false, response: null, failed: false, responseType: '',
                withCredentials: false, timeout: 0, timer: null, abort: null, upload: new XMLHttpRequestUpload(), handlers: null,
                mimeType: null, cached: undefined,
              });
            }
            get readyState() { return S(this).readyState; }
            get status() { const r = S(this).response; return r ? r.status : 0; }
            get statusText() { const r = S(this).response; return r ? r.statusText : ''; }
            get responseURL() { const r = S(this).response; return r ? r.url : ''; }
            get upload() { return S(this).upload; }
            get withCredentials() { return S(this).withCredentials; }
            set withCredentials(value) {
              const s = S(this);
              if (s.readyState > XHR_STATES.OPENED || s.send) throw new DOMException("Failed to set the 'withCredentials' property on 'XMLHttpRequest': The value may only be set if the object's state is UNSENT or OPENED.", 'InvalidStateError');
              s.withCredentials = !!value;
            }
            get timeout() { return S(this).timeout; }
            set timeout(value) { S(this).timeout = Math.max(0, Math.trunc(Number(value)) || 0); }
            get responseType() { return S(this).responseType; }
            set responseType(value) {
              const s = S(this);
              value = String(value);
              if (!['', 'arraybuffer', 'blob', 'document', 'json', 'text'].includes(value)) return;
              if (s.readyState >= XHR_STATES.LOADING) throw new DOMException("Failed to set the 'responseType' property on 'XMLHttpRequest': The response type cannot be set if the object's state is LOADING or DONE.", 'InvalidStateError');
              s.responseType = value;
            }
            get responseText() {
              const s = S(this);
              if (s.responseType !== '' && s.responseType !== 'text') throw new DOMException(`Failed to read the 'responseText' property from 'XMLHttpRequest': The value is only accessible if the object's 'responseType' is '' or 'text' (was '${s.responseType}').`, 'InvalidStateError');
              if (s.readyState < XHR_STATES.LOADING || !s.response) return '';
              return native.decode(s.response.body, charsetOf(s.mimeType || this.getResponseHeader('content-type')), false, false);
            }
            get responseXML() { return null; }
            get response() {
              const s = S(this);
              if (s.responseType === '' || s.responseType === 'text') return this.responseText;
              if (s.readyState !== XHR_STATES.DONE || !s.response) return null;
              if (s.cached !== undefined) return s.cached;
              const bytes = binToBytes(s.response.body);
              if (s.responseType === 'json') { try { s.cached = JSON.parse(decodeUtf8(bytes)); } catch { s.cached = null; } }
              else if (s.responseType === 'arraybuffer') s.cached = bytes.buffer;
              else if (s.responseType === 'blob') s.cached = new Blob([bytes], { type: s.mimeType || this.getResponseHeader('content-type') || '' });
              else s.cached = null;
              return s.cached;
            }
            open(method, url, async = true, username = undefined, password = undefined) {
              if (arguments.length < 2) throw new TypeError("Failed to execute 'open' on 'XMLHttpRequest': 2 arguments required.");
              method = normalizeMethod(method, "open' on 'XMLHttpRequest");
              const href = native.parseUrl(String(url), undefined);
              if (href === null) throw new DOMException(`Failed to execute 'open' on 'XMLHttpRequest': Invalid URL`, 'SyntaxError');
              if (!async) throw new DOMException("Failed to execute 'open' on 'XMLHttpRequest': Synchronous requests are not supported.", 'InvalidAccessError');
              const s = S(this);
              if (s.abort) { s.abort(); s.abort = null; }
              stopTimer(s);
              Object.assign(s, { method, url: href, headers: [], send: false, response: null, failed: false, cached: undefined });
              if (s.readyState !== XHR_STATES.OPENED) changeState(this, XHR_STATES.OPENED);
            }
            setRequestHeader(name, value) {
              const s = S(this);
              if (s.readyState !== XHR_STATES.OPENED || s.send) throw invalidState('setRequestHeader');
              name = String(name);
              if (!TOKEN.test(name)) throw new DOMException(`Failed to execute 'setRequestHeader' on 'XMLHttpRequest': '${name}' is not a valid HTTP header field name.`, 'SyntaxError');
              value = String(value).replace(/^[\t\n\r ]+|[\t\n\r ]+$/g, '');
              if (forbidden(name)) return;
              const existing = s.headers.find(([n]) => n.toLowerCase() === name.toLowerCase());
              if (existing) existing[1] += ', ' + value;
              else s.headers.push([name, value]);
            }
            getResponseHeader(name) {
              const s = S(this);
              if (!s.response || s.readyState < XHR_STATES.HEADERS_RECEIVED) return null;
              const lower = String(name).toLowerCase();
              const values = s.response.headers.filter(([n]) => n.toLowerCase() === lower).map(([, v]) => v);
              return values.length === 0 ? null : values.join(', ');
            }
            getAllResponseHeaders() {
              const s = S(this);
              if (!s.response || s.readyState < XHR_STATES.HEADERS_RECEIVED) return '';
              const names = [...new Set(s.response.headers.map(([n]) => n.toLowerCase()))].sort();
              return names.map((name) => name + ': ' + this.getResponseHeader(name) + '\r\n').join('');
            }
            overrideMimeType(mime) {
              const s = S(this);
              if (s.readyState >= XHR_STATES.LOADING) throw new DOMException("Failed to execute 'overrideMimeType' on 'XMLHttpRequest': MimeType cannot be overridden when the state is LOADING or DONE.", 'InvalidStateError');
              s.mimeType = String(mime);
            }
            send(body = null) {
              const s = S(this);
              if (s.readyState !== XHR_STATES.OPENED || s.send) throw invalidState('send');
              let bytes = '';
              if (s.method !== 'GET' && s.method !== 'HEAD' && body !== null && body !== undefined) {
                const extracted = extractBody(body);
                bytes = bytesToBin(extracted.bytes);
                if (extracted.type !== null && !s.headers.some(([n]) => n.toLowerCase() === 'content-type')) s.headers.push(['Content-Type', extracted.type]);
              }
              s.send = true;
              fire(this, 'loadstart');
              if (!s.send) return;
              if (s.timeout > 0) {
                s.timer = setTimeout(() => {
                  s.timer = null;
                  if (!s.send) return;
                  if (s.abort) { s.abort(); s.abort = null; }
                  requestError(this, 'timeout');
                }, s.timeout);
              }
              const abort = native.send(s.method, s.url, s.headers.map((pair) => pair.slice()), bytes, s.withCredentials ? 'include' : 'same-origin', (kind, data) => {
                if (s.abort !== abort) return;
                s.abort = null;
                stopTimer(s);
                if (kind !== 'ok') { if (kind === 'error') requestError(this, 'error'); return; }
                s.response = data;
                const length = data.body.length;
                changeState(this, XHR_STATES.HEADERS_RECEIVED);
                if (s.abort !== null || s.readyState !== XHR_STATES.HEADERS_RECEIVED) return;
                changeState(this, XHR_STATES.LOADING);
                if (s.readyState !== XHR_STATES.LOADING) return;
                fire(this, 'progress', length, length, true);
                s.send = false;
                changeState(this, XHR_STATES.DONE);
                fire(this, 'load', length, length, true);
                fire(this, 'loadend', length, length, true);
              });
              s.abort = abort;
            }
            abort() {
              const s = S(this);
              if (s.abort) { s.abort(); s.abort = null; }
              if ((s.readyState === XHR_STATES.OPENED && s.send) || s.readyState === XHR_STATES.HEADERS_RECEIVED || s.readyState === XHR_STATES.LOADING) {
                requestError(this, 'abort');
              }
              if (s.readyState === XHR_STATES.DONE) {
                s.readyState = XHR_STATES.UNSENT;
                s.response = null;
              }
            }
          }
          handlerProperties(XMLHttpRequest, ['readystatechange']);
          for (const [name, value] of Object.entries(XHR_STATES)) {
            Object.defineProperty(XMLHttpRequest, name, { value, enumerable: true });
            Object.defineProperty(XMLHttpRequest.prototype, name, { value, enumerable: true });
          }

          // WebSocket, MessageEvent, CloseEvent
          class MessageEvent extends Event {
            constructor(type, init = {}) {
              if (arguments.length === 0) throw new TypeError("Failed to construct 'MessageEvent': 1 argument required, but only 0 present.");
              super(type, init);
              init = init || {};
              state.set(this, {
                data: init.data === undefined ? null : init.data, origin: init.origin === undefined ? '' : String(init.origin),
                lastEventId: init.lastEventId === undefined ? '' : String(init.lastEventId), source: init.source || null,
                ports: Object.freeze(init.ports ? Array.from(init.ports) : []),
              });
            }
            get data() { return S(this).data; }
            get origin() { return S(this).origin; }
            get lastEventId() { return S(this).lastEventId; }
            get source() { return S(this).source; }
            get ports() { return S(this).ports; }
          }
          class CloseEvent extends Event {
            constructor(type, init = {}) {
              super(type, init);
              init = init || {};
              state.set(this, { wasClean: !!init.wasClean, code: (Number(init.code) || 0) & 0xFFFF, reason: init.reason === undefined ? '' : String(init.reason) });
            }
            get wasClean() { return S(this).wasClean; }
            get code() { return S(this).code; }
            get reason() { return S(this).reason; }
          }
          const WS_STATES = { CONNECTING: 0, OPEN: 1, CLOSING: 2, CLOSED: 3 };
          function webSocketEvent(ws, kind, a, b, c) {
            const s = S(ws);
            switch (kind) {
              case 'open':
                if (s.readyState !== WS_STATES.CONNECTING) return;
                s.readyState = WS_STATES.OPEN;
                s.protocol = a;
                s.extensions = b;
                ws.dispatchEvent(new Event('open'));
                return;
              case 'message': {
                if (s.readyState !== WS_STATES.OPEN) return;
                const data = a === 'text' ? b : s.binaryType === 'arraybuffer' ? binToBytes(b).buffer : new Blob([binToBytes(b)]);
                ws.dispatchEvent(new MessageEvent('message', { data, origin: /^wss?:\/\/[^/?#]*/.exec(s.url)[0] }));
                return;
              }
              case 'sent':
                s.buffered = Math.max(0, s.buffered - a);
                return;
              case 'error':
                s.readyState = WS_STATES.CLOSED;
                ws.dispatchEvent(new Event('error'));
                return;
              case 'close':
                s.readyState = WS_STATES.CLOSED;
                ws.dispatchEvent(new CloseEvent('close', { wasClean: c, code: a, reason: b }));
                return;
            }
          }
          class WebSocket extends EventTarget {
            constructor(url, protocols = []) {
              super();
              if (arguments.length === 0) throw new TypeError("Failed to construct 'WebSocket': 1 argument required, but only 0 present.");
              let href = native.parseUrl(String(url), null);
              if (href === null) throw new DOMException(`Failed to construct 'WebSocket': The URL '${url}' is invalid.`, 'SyntaxError');
              if (href.startsWith('http:')) href = 'ws:' + href.slice(5);
              else if (href.startsWith('https:')) href = 'wss:' + href.slice(6);
              const scheme = href.slice(0, href.indexOf(':'));
              if (scheme !== 'ws' && scheme !== 'wss') {
                throw new DOMException(`Failed to construct 'WebSocket': The URL's scheme must be either 'http', 'https', 'ws', or 'wss'. '${scheme}' is not allowed.`, 'SyntaxError');
              }
              const hash = href.indexOf('#');
              if (hash >= 0) {
                throw new DOMException(`Failed to construct 'WebSocket': The URL contains a fragment identifier ('${href.slice(hash + 1)}'). Fragment identifiers are not allowed in WebSocket URLs.`, 'SyntaxError');
              }
              const list = typeof protocols === 'string' ? [protocols] : Array.from(protocols, String);
              for (let i = 0; i < list.length; i++) {
                if (!TOKEN.test(list[i])) throw new DOMException(`Failed to construct 'WebSocket': The subprotocol '${list[i]}' is invalid.`, 'SyntaxError');
                if (list.indexOf(list[i]) !== i) throw new DOMException(`Failed to construct 'WebSocket': The subprotocol '${list[i]}' is duplicated.`, 'SyntaxError');
              }
              state.set(this, { url: href, readyState: WS_STATES.CONNECTING, protocol: '', extensions: '', binaryType: 'blob', buffered: 0, socket: null });
              const ws = this;
              S(this).socket = native.openWebSocket(href, list, (kind, a, b, c) => webSocketEvent(ws, kind, a, b, c));
            }
            get url() { return S(this).url; }
            get readyState() { return S(this).readyState; }
            get bufferedAmount() { return S(this).buffered; }
            get protocol() { return S(this).protocol; }
            get extensions() { return S(this).extensions; }
            get binaryType() { return S(this).binaryType; }
            set binaryType(value) {
              // An enumeration attribute: other values are ignored.
              if (value === 'blob' || value === 'arraybuffer') S(this).binaryType = value;
            }
            send(data) {
              if (arguments.length === 0) throw new TypeError("Failed to execute 'send' on 'WebSocket': 1 argument required, but only 0 present.");
              const s = S(this);
              if (s.readyState === WS_STATES.CONNECTING) throw new DOMException("Failed to execute 'send' on 'WebSocket': Still in CONNECTING state.", 'InvalidStateError');
              let text = false;
              let bin;
              if (data instanceof Blob) bin = bytesToBin(blobBytes.get(data));
              else if (data instanceof ArrayBuffer || ArrayBuffer.isView(data)) bin = bytesToBin(bufferSource(data));
              else {
                text = true;
                bin = native.utf8Encode(String(data));
              }
              // After close() the data only counts towards bufferedAmount, as in browsers.
              s.buffered += bin.length;
              if (s.readyState === WS_STATES.OPEN) s.socket.send(text, bin);
            }
            close(code, reason) {
              if (code !== undefined) {
                code = Math.trunc(Number(code)) & 0xFFFF;
                if (code !== 1000 && (code < 3000 || code > 4999)) {
                  throw new DOMException(`Failed to execute 'close' on 'WebSocket': The close code must be either 1000, or between 3000 and 4999. ${code} is neither.`, 'InvalidAccessError');
                }
              }
              reason = reason === undefined ? '' : String(reason);
              if (native.utf8Encode(reason).length > 123) {
                throw new DOMException("Failed to execute 'close' on 'WebSocket': The message must not be greater than 123 bytes.", 'SyntaxError');
              }
              const s = S(this);
              if (s.readyState >= WS_STATES.CLOSING) return;
              s.readyState = WS_STATES.CLOSING;
              // A reason needs a code: 1000 when only the reason is given.
              s.socket.close(code === undefined ? (reason === '' ? null : 1000) : code, reason);
            }
          }
          handlerProperties(WebSocket, ['open', 'message', 'error', 'close']);
          for (const [name, value] of Object.entries(WS_STATES)) {
            Object.defineProperty(WebSocket, name, { value, enumerable: true });
            Object.defineProperty(WebSocket.prototype, name, { value, enumerable: true });
          }

          // EventSource (#1247): the stream is parsed here as it arrives (HTML, "Interpreting an event stream"); the host
          // fetches it and decodes it as UTF-8.
          const ES_STATES = { CONNECTING: 0, OPEN: 1, CLOSED: 2 };
          function esConnect(es) {
            const s = S(es);
            Object.assign(s, { line: '', cr: false, bom: true, data: '', eventType: '', opened: false, timer: 0 });
            const stream = native.openStream(s.url, s.withCredentials, s.lastEventId, (kind, a, b) => {
              if (S(es).stream === stream) esEvent(es, kind, a, b);
            });
            s.stream = stream;
          }
          function esFail(es) {
            const s = S(es);
            s.readyState = ES_STATES.CLOSED;
            if (s.stream) { s.stream.close(); s.stream = null; }
            es.dispatchEvent(new Event('error'));
          }
          function esReconnect(es) {
            const s = S(es);
            if (s.stream) { s.stream.close(); s.stream = null; }
            if (s.readyState === ES_STATES.CLOSED) return;
            s.readyState = ES_STATES.CONNECTING;
            es.dispatchEvent(new Event('error'));
            if (s.readyState !== ES_STATES.CONNECTING) return;
            s.timer = setTimeout(() => {
              s.timer = 0;
              if (s.readyState === ES_STATES.CONNECTING) esConnect(es);
            }, s.retry);
          }
          function esEvent(es, kind, a, b) {
            const s = S(es);
            if (s.readyState === ES_STATES.CLOSED) return;
            switch (kind) {
              case 'response': {
                const type = b === null ? '' : String(b).split(';')[0].trim().toLowerCase();
                if (a !== 200 || type !== 'text/event-stream') { esFail(es); return; }
                s.opened = true;
                s.readyState = ES_STATES.OPEN;
                es.dispatchEvent(new Event('open'));
                return;
              }
              case 'data':
                if (s.opened) esParse(es, a);
                return;
              case 'end':
              case 'error':
                // The pending data of an unfinished event is discarded.
                esReconnect(es);
                return;
            }
          }
          function esParse(es, text) {
            const s = S(es);
            if (s.bom) {
              if (text.length === 0) return;
              if (text.charCodeAt(0) === 0xFEFF) text = text.slice(1);
              s.bom = false;
            }
            let start = 0;
            for (let i = 0; i < text.length; i++) {
              const c = text.charCodeAt(i);
              if (c === 10 && s.cr) { s.cr = false; start = i + 1; continue; }
              s.cr = false;
              if (c === 13 || c === 10) {
                const line = s.line + text.slice(start, i);
                s.line = '';
                s.cr = c === 13;
                start = i + 1;
                esLine(es, line);
                if (S(es).stream === null) return;
              }
            }
            s.line += text.slice(start);
          }
          function esLine(es, line) {
            const s = S(es);
            if (line === '') { esDispatch(es); return; }
            if (line.charCodeAt(0) === 58) return; // a comment
            const colon = line.indexOf(':');
            const field = colon < 0 ? line : line.slice(0, colon);
            let value = colon < 0 ? '' : line.slice(colon + 1);
            if (value.charCodeAt(0) === 32) value = value.slice(1);
            switch (field) {
              case 'event': s.eventType = value; break;
              case 'data': s.data += value + '\n'; break;
              case 'id': if (value.indexOf('\0') < 0) s.idBuffer = value; break;
              case 'retry': if (/^[0-9]+$/.test(value)) s.retry = parseInt(value, 10); break;
            }
          }
          function esDispatch(es) {
            const s = S(es);
            s.lastEventId = s.idBuffer;
            if (s.data === '') { s.eventType = ''; return; }
            const data = s.data.slice(0, -1);
            const type = s.eventType === '' ? 'message' : s.eventType;
            s.data = '';
            s.eventType = '';
            if (s.readyState === ES_STATES.CLOSED) return;
            es.dispatchEvent(new MessageEvent(type, { data, origin: new URL(s.url).origin, lastEventId: s.lastEventId }));
          }
          class EventSource extends EventTarget {
            constructor(url, init) {
              if (new.target === undefined) throw new TypeError("Failed to construct 'EventSource': Please use the 'new' operator.");
              if (arguments.length === 0) throw new TypeError("Failed to construct 'EventSource': 1 argument required, but only 0 present.");
              super();
              const href = native.parseUrl(String(url), null);
              if (href === null) throw new DOMException(`Failed to construct 'EventSource': Cannot open an EventSource to '${url}'. The URL is invalid.`, 'SyntaxError');
              state.set(this, { url: href, withCredentials: !!(init && init.withCredentials), readyState: ES_STATES.CONNECTING,
                lastEventId: '', idBuffer: '', retry: 3000, stream: null });
              esConnect(this);
            }
            get url() { return S(this).url; }
            get withCredentials() { return S(this).withCredentials; }
            get readyState() { return S(this).readyState; }
            close() {
              const s = S(this);
              s.readyState = ES_STATES.CLOSED;
              if (s.stream) { s.stream.close(); s.stream = null; }
              if (s.timer) { clearTimeout(s.timer); s.timer = 0; }
            }
          }
          handlerProperties(EventSource, ['open', 'message', 'error']);
          for (const [name, value] of Object.entries(ES_STATES)) {
            Object.defineProperty(EventSource, name, { value, enumerable: true });
            Object.defineProperty(EventSource.prototype, name, { value, enumerable: true });
          }

          // FileList and HTMLInputElement.files (#1273): the files Core read for a file input, as File objects; the list stays
          // the same object until the choice changes.
          class FileList {
            constructor() { throw new TypeError('Illegal constructor'); }
            get length() { return S(this).files.length; }
            item(index) { const files = S(this).files; index = Number(index) >>> 0; return index < files.length ? files[index] : null; }
            [Symbol.iterator]() { return S(this).files[Symbol.iterator](); }
          }
          function fileList(files) {
            const list = Object.create(FileList.prototype);
            state.set(list, { files });
            files.forEach((file, index) => Object.defineProperty(list, index, { value: file, enumerable: true }));
            return list;
          }
          const inputLists = new WeakMap();
          if (typeof g.HTMLInputElement === 'function') {
            Object.defineProperty(g.HTMLInputElement.prototype, 'files', {
              get() {
                if (String(this.type).toLowerCase() !== 'file') return null;
                const cached = inputLists.get(this);
                const fresh = native.inputFiles(this, cached ? cached.stamp : -1);
                if (fresh === null && cached) return cached.list;
                const files = (fresh ? fresh[1] : []).map(([name, type, lastModified, bin, relativePath]) => {
                  const file = new File([binToBytes(bin)], name, { type, lastModified });
                  S(file).relativePath = relativePath;
                  return file;
                });
                const list = fileList(files);
                inputLists.set(this, { stamp: fresh ? fresh[0] : 0, list });
                return list;
              },
              set(value) {
                // HTML: setting files to a FileList (e.g. of a DataTransfer) replaces the chosen files; null is ignored.
                if (String(this.type).toLowerCase() !== 'file' || value === null) return;
                if (!(value instanceof FileList)) throw new TypeError("Failed to set the 'files' property on 'HTMLInputElement': The provided value is not of type 'FileList'.");
                native.setInputFiles(this, S(value).files.map((file) => [file.name, file.type, file.lastModified, bytesToBin(blobBytes.get(file)), file.webkitRelativePath]));
              },
              enumerable: true, configurable: true,
            });
          }
          // DataTransfer, DataTransferItemList and DataTransferItem (HTML 6.11.3; #1273, #1423): script objects over the engine's
          // data transfer (native.dt*), the same object for the same data transfer and item; files keep their File object.
          const transfers = new WeakMap();
          const transferItems = new WeakMap();
          const transferFiles = new WeakMap();
          function fileOfItem(item, [name, type, lastModified, bin]) {
            let file = transferFiles.get(item);
            if (!file) { file = new File([binToBytes(bin)], name, { type, lastModified }); transferFiles.set(item, file); }
            return file;
          }
          function transferItem(item, handle) {
            let object = transferItems.get(item);
            if (!object) { object = Object.create(DataTransferItem.prototype); state.set(object, { item, handle }); transferItems.set(item, object); }
            return object;
          }
          function initTransfer(transfer, handle) {
            const list = Object.create(DataTransferItemList.prototype);
            const items = new Proxy(list, {
              get(target, key) {
                if (typeof key === 'string' && /^(0|[1-9][0-9]*)$/.test(key)) {
                  const all = native.dtItems(handle);
                  return Number(key) < all.length ? transferItem(all[Number(key)], handle) : undefined;
                }
                return Reflect.get(target, key, target);
              },
              has(target, key) {
                if (typeof key === 'string' && /^(0|[1-9][0-9]*)$/.test(key)) return Number(key) < native.dtItems(handle).length;
                return Reflect.has(target, key);
              },
            });
            state.set(list, { handle });
            state.set(items, { handle });
            state.set(transfer, { handle, items });
            transfers.set(handle, transfer);
          }
          class DataTransferItemList {
            constructor() { throw new TypeError('Illegal constructor'); }
            get length() { return native.dtItems(S(this).handle).length; }
            add(data, type = undefined) {
              const handle = S(this).handle;
              if (data instanceof File) {
                const item = native.dtAddFile(handle, data.name, data.type, data.lastModified, bytesToBin(blobBytes.get(data)));
                if (item === null) return null;
                transferFiles.set(item, data);
                return transferItem(item, handle);
              }
              if (arguments.length < 2) throw new TypeError("Failed to execute 'add' on 'DataTransferItemList': parameter 1 is not of type 'File'.");
              const item = native.dtAddString(handle, String(data), String(type));
              if (item === false) {
                throw new DOMException(`Failed to execute 'add' on 'DataTransferItemList': An item already exists for type '${String(type).toLowerCase()}'.`, 'NotSupportedError');
              }
              return item === null ? null : transferItem(item, handle);
            }
            remove(index) {
              const handle = S(this).handle;
              if (!native.dtWritable(handle)) throw new DOMException("Failed to execute 'remove' on 'DataTransferItemList': The list is not writable.", 'InvalidStateError');
              native.dtRemove(handle, Number(index) >>> 0);
            }
            clear() { native.dtClear(S(this).handle); }
            [Symbol.iterator]() {
              const handle = S(this).handle;
              return native.dtItems(handle).map((item) => transferItem(item, handle))[Symbol.iterator]();
            }
          }
          class DataTransferItem {
            constructor() { throw new TypeError('Illegal constructor'); }
            get kind() { const s = S(this); return native.dtItems(s.handle).includes(s.item) ? native.dtItem(s.item, s.handle)[0] : ''; }
            get type() { const s = S(this); return native.dtItems(s.handle).includes(s.item) ? native.dtItem(s.item, s.handle)[1] : ''; }
            getAsString(callback) {
              const s = S(this);
              const [kind, , data] = native.dtItem(s.item, s.handle);
              if (typeof callback !== 'function' || kind !== 'string' || data === null) return;
              g.setTimeout(() => callback(data), 0);
            }
            getAsFile() {
              const s = S(this);
              const [kind, , entry] = native.dtItem(s.item, s.handle);
              return kind === 'file' && entry !== null ? fileOfItem(s.item, entry) : null;
            }
          }
          class DataTransfer {
            constructor() { initTransfer(this, native.dtNew()); }
            get dropEffect() { return native.dtEffect(S(this).handle, 'drop'); }
            set dropEffect(value) { native.dtSetEffect(S(this).handle, 'drop', String(value)); }
            get effectAllowed() { return native.dtEffect(S(this).handle, 'allowed'); }
            set effectAllowed(value) { native.dtSetEffect(S(this).handle, 'allowed', String(value)); }
            get items() { return S(this).items; }
            get types() { return Object.freeze(native.dtTypes(S(this).handle)); }
            get files() { return fileList(native.dtFiles(S(this).handle).map(([item, entry]) => fileOfItem(item, entry))); }
            getData(format) {
              if (arguments.length < 1) throw new TypeError("Failed to execute 'getData' on 'DataTransfer': 1 argument required, but only 0 present.");
              return native.dtGetData(S(this).handle, String(format));
            }
            setData(format, data) {
              if (arguments.length < 2) throw new TypeError(`Failed to execute 'setData' on 'DataTransfer': 2 arguments required, but only ${arguments.length} present.`);
              native.dtSetData(S(this).handle, String(format), String(data));
            }
            clearData(format = undefined) { native.dtClearData(S(this).handle, format === undefined ? null : String(format)); }
            setDragImage(image, x, y) {
              if (arguments.length < 3) throw new TypeError(`Failed to execute 'setDragImage' on 'DataTransfer': 3 arguments required, but only ${arguments.length} present.`);
              if (typeof g.Element !== 'function' || !(image instanceof g.Element)) throw new TypeError("Failed to execute 'setDragImage' on 'DataTransfer': parameter 1 is not of type 'Element'.");
              native.dtSetDragImage(S(this).handle, image, Number(x), Number(y));
            }
          }
          native.dtRegister((handle) => {
            if (!transfers.has(handle)) initTransfer(Object.create(DataTransfer.prototype), handle);
            return transfers.get(handle);
          }, (value) => (value instanceof DataTransfer && state.has(value) ? S(value).handle : null));
          Object.defineProperty(File.prototype, 'webkitRelativePath', { get() { return S(this).relativePath || ''; }, enumerable: true, configurable: true });

          // FileReader (File API 6): reads a Blob in memory, the events in later tasks as the specification orders them.
          const later = g.setTimeout.bind(g);
          const FILE_READER_STATES = { EMPTY: 0, LOADING: 1, DONE: 2 };
          const BASE64 = 'ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/';
          function base64(bytes) {
            let out = '';
            for (let i = 0; i < bytes.length; i += 3) {
              const n = (bytes[i] << 16) | ((bytes[i + 1] || 0) << 8) | (bytes[i + 2] || 0);
              out += BASE64[(n >> 18) & 63] + BASE64[(n >> 12) & 63] + (i + 1 < bytes.length ? BASE64[(n >> 6) & 63] : '=') + (i + 2 < bytes.length ? BASE64[n & 63] : '=');
            }
            return out;
          }
          // atob and btoa (HTML 8.3): forgiving base64 over Latin-1 strings.
          function atob(data) {
            let text = String(data).replace(/[\t\n\f\r ]/g, '');
            if (text.length % 4 === 0) text = text.replace(/==?$/, '');
            if (text.length % 4 === 1 || /[^A-Za-z0-9+/]/.test(text)) throw new DOMException("Failed to execute 'atob' on 'Window': The string to be decoded is not correctly encoded.", 'InvalidCharacterError');
            let out = '', buffer = 0, bits = 0;
            for (const c of text) {
              buffer = (buffer << 6) | BASE64.indexOf(c);
              bits += 6;
              if (bits >= 8) { bits -= 8; out += String.fromCharCode((buffer >> bits) & 255); }
            }
            return out;
          }
          function btoa(data) {
            const text = String(data);
            if (/[^\x00-\xff]/.test(text)) throw new DOMException("Failed to execute 'btoa' on 'Window': The string to be encoded contains characters outside of the Latin1 range.", 'InvalidCharacterError');
            return base64(binToBytes(text));
          }
          class FileReader extends EventTarget {
            constructor() { super(); state.set(this, { readyState: 0, result: null, error: null, handlers: null, read: 0 }); }
            get readyState() { return S(this).readyState; }
            get result() { return S(this).result; }
            get error() { return S(this).error; }
            readAsArrayBuffer(blob) { read(this, blob, 'readAsArrayBuffer', (bytes) => bytes.slice().buffer); }
            readAsBinaryString(blob) { read(this, blob, 'readAsBinaryString', (bytes) => bytesToBin(bytes)); }
            readAsText(blob, encoding = undefined) {
              read(this, blob, 'readAsText', (bytes) => {
                let label = 'utf-8';
                if (encoding !== undefined) { try { new TextDecoder(String(encoding)); label = String(encoding); } catch (e) { } }
                return new TextDecoder(label).decode(bytes);
              });
            }
            readAsDataURL(blob) { read(this, blob, 'readAsDataURL', (bytes) => 'data:' + (blob.type || 'application/octet-stream') + ';base64,' + base64(bytes)); }
            abort() {
              const s = S(this);
              if (s.readyState !== 1) { s.result = null; return; }
              s.readyState = 2;
              s.result = null;
              s.read++;
              this.dispatchEvent(new ProgressEvent('abort'));
              if (s.readyState !== 1) this.dispatchEvent(new ProgressEvent('loadend'));
            }
          }
          for (const [name, value] of Object.entries(FILE_READER_STATES)) {
            Object.defineProperty(FileReader, name, { value, enumerable: true });
            Object.defineProperty(FileReader.prototype, name, { value, enumerable: true });
          }
          handlerProperties(FileReader, ['loadstart', 'progress', 'load', 'abort', 'error', 'loadend']);
          function read(reader, blob, what, convert) {
            if (!(blob instanceof Blob)) throw new TypeError(`Failed to execute '${what}' on 'FileReader': parameter 1 is not of type 'Blob'.`);
            const s = S(reader);
            if (s.readyState === 1) throw new DOMException(`Failed to execute '${what}' on 'FileReader': The object is already busy reading Blobs.`, 'InvalidStateError');
            s.readyState = 1;
            s.result = null;
            s.error = null;
            const id = ++s.read;
            const bytes = blobBytes.get(blob);
            const total = bytes.length;
            later(() => {
              if (s.read !== id) return;
              reader.dispatchEvent(new ProgressEvent('loadstart', { loaded: 0, total, lengthComputable: true }));
              later(() => {
                if (s.read !== id) return;
                if (total > 0) reader.dispatchEvent(new ProgressEvent('progress', { loaded: total, total, lengthComputable: true }));
                if (s.read !== id) return;
                s.readyState = 2;
                s.result = convert(bytes);
                reader.dispatchEvent(new ProgressEvent('load', { loaded: total, total, lengthComputable: true }));
                if (s.readyState !== 1) reader.dispatchEvent(new ProgressEvent('loadend', { loaded: total, total, lengthComputable: true }));
              }, 0);
            }, 0);
          }

          for (const [C, name] of [[EventSource, 'EventSource'], [TextEncoder, 'TextEncoder'], [TextDecoder, 'TextDecoder'], [Blob, 'Blob'], [File, 'File'],
            [URLSearchParams, 'URLSearchParams'], [URL, 'URL'], [FormData, 'FormData'], [Headers, 'Headers'], [Request, 'Request'],
            [Response, 'Response'], [ProgressEvent, 'ProgressEvent'], [FileList, 'FileList'], [FileReader, 'FileReader'], [DataTransfer, 'DataTransfer'], [DataTransferItemList, 'DataTransferItemList'], [DataTransferItem, 'DataTransferItem'], [XMLHttpRequestEventTarget, 'XMLHttpRequestEventTarget'],
            [XMLHttpRequestUpload, 'XMLHttpRequestUpload'], [XMLHttpRequest, 'XMLHttpRequest'], [MessageEvent, 'MessageEvent'],
            [CloseEvent, 'CloseEvent'], [WebSocket, 'WebSocket'], [TextEncoderStream, 'TextEncoderStream'], [TextDecoderStream, 'TextDecoderStream']]) {
            tag(C, name);
            define(name, C);
          }
          define('fetch', fetch);
          if (typeof g.atob !== 'function') { define('atob', atob); define('btoa', btoa); }
        })
        """;
}
