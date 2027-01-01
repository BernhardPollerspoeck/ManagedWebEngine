using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Script.Bindings;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>
/// The network and data APIs of a realm with a document (#1492): the Streams Standard with the Compression Streams
/// (<see cref="StreamsScript"/>) and fetch with Headers, Request, Response, FormData, URL, URLSearchParams, Blob, File,
/// FileReader, TextEncoder, TextDecoder and their streams, XMLHttpRequest, WebSocket, EventSource and DataTransfer
/// (<see cref="NetworkScript"/>), the same JavaScript Jint runs (contracts.md 9.102), on top of this realm's EventTarget,
/// Event, AbortController and DOMException. This class gives the scripts their native operations: requests, WebSockets and
/// event streams through the <see cref="IScriptHost"/>, URL parsing with the engine's own <see cref="Url"/>, the text and
/// compression codecs of Script.Bindings and the engine's data transfers. Bytes cross as binary strings (one character per
/// byte). Engine thread only.
/// </summary>
internal sealed class NetworkBindings
{
    private readonly Realm _realm;
    private readonly Url? _documentUrl;
    private readonly ConditionalWeakTable<object, Handle> _handles = new();

    public NetworkBindings(Realm realm, string documentUrl)
    {
        _realm = realm;
        Url.TryParse(documentUrl, null, out _documentUrl);

        var streamsNative = NewObject();
        Set(streamsNative, "compressor", 1, args => Codec(StreamCodec.Compressor(Str(args, 0))));
        Set(streamsNative, "decompressor", 1, args => Codec(StreamCodec.Decompressor(Str(args, 0))));
        var streams = Streams = (JsObject)realm.RunBindingScript(StreamsScript.Source, StreamsScript.SourceUrl, [streamsNative]);

        var native = NewObject();
        native.DefineOwn("baseUrl", new PropertySlot(_documentUrl?.Href ?? documentUrl, PropertyFlags.All));
        Set(native, "send", 6, Send);
        Set(native, "parseUrl", 2, ParseUrl);
        Set(native, "utf8Encode", 1, args => Binary(TextCodec.Utf8Encode(args.Length > 0 ? Str(args, 0) : string.Empty)));
        Set(native, "encodingName", 1, args => TextCodec.EncodingName(args.Length > 0 ? Str(args, 0) : string.Empty) ?? (object)null!);
        Set(native, "decode", 4, args =>
            TextCodec.Decode(FromBinary(Str(args, 0)), Str(args, 1), Bool(args, 2), Bool(args, 3))
            ?? throw Operations.TypeError("Failed to execute 'decode' on 'TextDecoder': The encoded data was not valid."));
        Set(native, "decoder", 3, args =>
        {
            var decoder = new TextCodec.StreamDecoder(Str(args, 0), Bool(args, 1), Bool(args, 2));
            var result = NewObject();
            Set(result, "decode", 2, a => decoder.Decode(FromBinary(Str(a, 0)), Bool(a, 1))
                ?? throw Operations.TypeError("Failed to execute 'decode' on 'TextDecoderStream': The encoded data was not valid."));
            return result;
        });
        Set(native, "binToBuffer", 1, args => Buffer(FromBinary(Str(args, 0))));
        Set(native, "bytesToBin", 1, args => Binary(Bytes(WebIdl.Arg(args, 0))));
        Set(native, "openWebSocket", 3, OpenWebSocket);
        Set(native, "openStream", 4, OpenStream);
        Set(native, "createBlobUrl", 2, args =>
        {
            try
            {
                return realm.Host.CreateBlobUrl(FromBinary(Str(args, 0)), Str(args, 1));
            }
            catch (NotSupportedException)
            {
                return null!;
            }
        });
        Set(native, "revokeObjectURL", 1, args =>
        {
            realm.Host.RevokeObjectUrl(Str(args, 0));
            return Undefined.Value;
        });
        // setFormValue(internals, value, state) of ElementInternals (#1572), and the files of a file input and a form's
        // entries (#1640, as in Jint).
        Set(native, "setFormValue", 3, SetFormValue);
        Set(native, "inputFiles", 2, InputFiles);
        Set(native, "setInputFiles", 2, SetInputFiles);
        Set(native, "formEntries", 2, FormEntries);
        Set(native, "formAssociatedEntries", 1, FormAssociatedEntries);

        DefineDataTransferNatives(native);
        realm.RunBindingScript(NetworkScript.Source, NetworkScript.SourceUrl, [native, streams]);
    }

    /// <summary>
    /// The operations of the streams' script the other bindings use (isStreamObject, transferKind, transfer, receive,
    /// useMessageChannel): the structured clone transfers streams with them (#1640), as Jint's StreamsBindings.
    /// </summary>
    public JsObject Streams { get; }

    // ----- Requests -----

    /// <summary>
    /// send(method, url, headers, body, credentials, done): starts a request and returns its abort function. done runs later,
    /// in the host's completion task, with ("ok", response), ("abort") or ("error", message).
    /// </summary>
    private object Send(object[] args)
    {
        var method = Str(args, 0);
        var url = Str(args, 1);
        var headers = new List<KeyValuePair<string, string>>();
        foreach (var pair in Items(WebIdl.Arg(args, 2)))
        {
            headers.Add(new(Operations.ToString(Operations.Get(pair, "0")), Operations.ToString(Operations.Get(pair, "1"))));
        }

        var body = FromBinary(Str(args, 3));
        var credentials = Str(args, 4) switch
        {
            "omit" => ScriptCredentials.Omit,
            "include" => ScriptCredentials.Include,
            _ => ScriptCredentials.SameOrigin,
        };
        var done = WebIdl.Arg(args, 5);
        var abort = new CancellationTokenSource();
        Task<ScriptResponse>? task = null;
        var completion = _realm.CallbackOf(new NativeFunction(_realm, "complete", 0, (_, _) =>
        {
            abort.Dispose();
            Complete(task!, done);
            return Undefined.Value;
        }));
        task = _realm.Host.Fetch(new ScriptRequest(method, url, headers, body, credentials), completion, abort.Token);
        return new NativeFunction(_realm, "abort", 0, (_, _) =>
        {
            try
            {
                abort.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already complete: nothing to abort.
            }

            return Undefined.Value;
        });
    }

    private static void Complete(Task<ScriptResponse> task, object done)
    {
        if (task.IsCanceled)
        {
            Operations.Call(done, Undefined.Value, ["abort"], "done");
            return;
        }

        if (task.IsFaulted)
        {
            Operations.Call(done, Undefined.Value, ["error", task.Exception.InnerException?.Message ?? "Network error"], "done");
            return;
        }

        var response = task.Result;
        var result = Runtime.CreateObject();
        result.DefineOwn("status", new PropertySlot((double)response.Status, PropertyFlags.All));
        result.DefineOwn("statusText", new PropertySlot(response.StatusText, PropertyFlags.All));
        result.DefineOwn("url", new PropertySlot(response.Url, PropertyFlags.All));
        result.DefineOwn("redirected", new PropertySlot(response.Redirected, PropertyFlags.All));
        result.DefineOwn("headers", new PropertySlot(
            Runtime.CreateArray([.. response.Headers.Select(header => Runtime.CreateArray([header.Key, header.Value]))]), PropertyFlags.All));
        result.DefineOwn("body", new PropertySlot(Binary(response.Body), PropertyFlags.All));
        Operations.Call(done, Undefined.Value, ["ok", result], "done");
    }

    /// <summary>
    /// openWebSocket(url, protocols, onEvent): opens a connection through <see cref="IScriptHost.OpenWebSocket"/> and returns
    /// { send(isText, bytes), close(code, reason) }; onEvent runs later, in the host's tasks, with the host's event arguments.
    /// </summary>
    private object OpenWebSocket(object[] args)
    {
        var url = Str(args, 0);
        var protocols = Items(WebIdl.Arg(args, 1)).Select(Operations.ToString).ToList();
        var onEvent = WebIdl.Arg(args, 2) as JsFunction ?? throw Operations.TypeError("Illegal invocation");
        var socket = _realm.Host.OpenWebSocket(url, protocols, _realm.CallbackOf(onEvent));
        var result = NewObject();
        Set(result, "send", 2, a =>
        {
            socket.Send(Bool(a, 0), FromBinary(Str(a, 1)));
            return Undefined.Value;
        });
        Set(result, "close", 2, a =>
        {
            socket.Close(WebIdl.Arg(a, 0) is Undefined or null ? null : (int)Operations.ToNumber(a[0]), Str(a, 1));
            return Undefined.Value;
        });
        return result;
    }

    /// <summary>
    /// openStream(url, withCredentials, lastEventId, onEvent): an EventSource's request through
    /// <see cref="IScriptHost.FetchStream"/> (GET, Accept: text/event-stream, Last-Event-ID when not empty, credentials included
    /// or same-origin) and returns { close() }. onEvent runs later, in the host's tasks: ("response", status, content type),
    /// ("data", text) with the body decoded as UTF-8 across chunks, ("end") or ("error", message).
    /// </summary>
    private object OpenStream(object[] args)
    {
        var headers = new List<KeyValuePair<string, string>> { new("Accept", "text/event-stream") };
        var lastEventId = Str(args, 2);
        if (lastEventId.Length > 0)
        {
            headers.Add(new("Last-Event-ID", lastEventId));
        }

        var request = new ScriptRequest("GET", Str(args, 0), headers, [], Bool(args, 1) ? ScriptCredentials.Include : ScriptCredentials.SameOrigin);
        var onEvent = WebIdl.Arg(args, 3);
        var decoder = new UTF8Encoding(false).GetDecoder();
        // The host's arguments arrive converted to this realm's values; the body's chunks as binary strings.
        var relay = new NativeFunction(_realm, "onEvent", 0, (_, arguments) =>
        {
            var kind = Str(arguments, 0);
            object[] values = kind switch
            {
                "response" => [kind, Operations.ToNumber(WebIdl.Arg(arguments, 1)), WebIdl.Arg(arguments, 2) is string type ? type : null!],
                "data" => [kind, Decode(decoder, Str(arguments, 1))],
                "error" => [kind, Str(arguments, 1)],
                _ => [kind],
            };
            return Operations.Call(onEvent, Undefined.Value, values, "onEvent");
        });
        var stream = _realm.Host.FetchStream(request, _realm.CallbackOf(relay));
        var result = NewObject();
        Set(result, "close", 0, _ =>
        {
            stream.Close();
            return Undefined.Value;
        });
        return result;

        static string Decode(Decoder decoder, string binary)
        {
            var bytes = FromBinary(binary);
            var chars = new char[decoder.GetCharCount(bytes, flush: false)];
            var count = decoder.GetChars(bytes, chars, flush: false);
            return new string(chars, 0, count);
        }
    }

    /// <summary>parseUrl(input, base): the absolute URL (href), or null if it does not parse; base null for the document's URL.</summary>
    private object ParseUrl(object[] args)
    {
        var baseUrl = _documentUrl;
        if (WebIdl.Arg(args, 1) is not (Undefined or null) && !Url.TryParse(Str(args, 1), null, out baseUrl))
        {
            return null!;
        }

        return Url.TryParse(Str(args, 0), baseUrl, out var url) ? url!.Href : null!;
    }

    // ----- Data transfers -----

    /// <summary>The opaque script handle of an engine object (a data transfer or one of its items).</summary>
    private sealed class Handle(JsObject prototype, object target) : JsObject(prototype)
    {
        public object Target { get; } = target;
    }

    private object? _transferOf;
    private object? _handleOfTransfer;

    /// <summary>The script DataTransfer of <paramref name="transfer"/>: the same object for the same data transfer.</summary>
    public object WrapDataTransfer(DataTransfer? transfer) =>
        transfer is null || _transferOf is null ? null! : Operations.Call(_transferOf, Undefined.Value, [HandleOf(transfer)], "transferOf");

    /// <summary>The engine's data transfer of a script DataTransfer; null for any other value.</summary>
    public DataTransfer? UnwrapDataTransfer(object value) =>
        _handleOfTransfer is not null && Operations.Call(_handleOfTransfer, Undefined.Value, [value], "handleOfTransfer") is Handle { Target: DataTransfer transfer }
            ? transfer
            : null;

    private Handle HandleOf(object target) => _handles.GetValue(target, t => new Handle(_realm.ObjectPrototype, t));

    private static T Target<T>(object[] args, int index)
        where T : class =>
        WebIdl.Arg(args, index) is Handle { Target: T target } ? target : throw Operations.TypeError("Illegal invocation");

    private void DefineDataTransferNatives(JsObject native)
    {
        // The script's DataTransfer of an engine data transfer and back, for ClipboardEvent.clipboardData (#1494).
        Set(native, "dtRegister", 2, args =>
        {
            _transferOf = WebIdl.Arg(args, 0);
            _handleOfTransfer = WebIdl.Arg(args, 1);
            return Undefined.Value;
        });
        Set(native, "dtNew", 0, _ => HandleOf(new DataTransfer()));
        Set(native, "dtGetData", 2, args => Target<DataTransfer>(args, 0).GetData(Str(args, 1)));
        Set(native, "dtSetData", 3, args =>
        {
            Target<DataTransfer>(args, 0).SetData(Str(args, 1), Str(args, 2));
            return Undefined.Value;
        });
        Set(native, "dtClearData", 2, args =>
        {
            Target<DataTransfer>(args, 0).ClearData(WebIdl.Arg(args, 1) is Undefined or null ? null : Str(args, 1));
            return Undefined.Value;
        });
        Set(native, "dtTypes", 1, args => Runtime.CreateArray([.. Target<DataTransfer>(args, 0).Types]));
        Set(native, "dtItems", 1, args => Runtime.CreateArray([.. Target<DataTransfer>(args, 0).Items.Select(item => (object)HandleOf(item))]));
        Set(native, "dtItem", 2, args =>
        {
            // [kind, type, data or file entry]; the third is null while the data transfer is protected.
            var item = Target<DataTransferItem>(args, 0);
            var transfer = Target<DataTransfer>(args, 1);
            object data = transfer.Mode == DataTransferMode.Protected || !transfer.Items.Contains(item) ? null!
                : item.File is { } file ? FileEntry(file) : item.Data;
            return Runtime.CreateArray([item.Kind, item.Type, data]);
        });
        Set(native, "dtFiles", 1, args =>
        {
            var transfer = Target<DataTransfer>(args, 0);
            return transfer.Mode == DataTransferMode.Protected
                ? Runtime.CreateArray([])
                : Runtime.CreateArray([.. transfer.Items.Where(item => item.File is not null)
                    .Select(item => Runtime.CreateArray([HandleOf(item), FileEntry(item.File!)]))]);
        });
        Set(native, "dtAddString", 3, args =>
        {
            var added = Target<DataTransfer>(args, 0).AddString(Str(args, 1), Str(args, 2), out var exists);
            return exists ? false : added is null ? null! : HandleOf(added);
        });
        Set(native, "dtAddFile", 5, args =>
        {
            var file = new SelectedFile(Str(args, 1), Str(args, 2), (long)Operations.ToNumber(WebIdl.Arg(args, 3)), FromBinary(Str(args, 4)));
            return Target<DataTransfer>(args, 0).AddFile(file) is { } added ? HandleOf(added) : null!;
        });
        Set(native, "dtRemove", 2, args =>
        {
            Target<DataTransfer>(args, 0).RemoveAt((int)Operations.ToNumber(WebIdl.Arg(args, 1)));
            return Undefined.Value;
        });
        Set(native, "dtClear", 1, args =>
        {
            Target<DataTransfer>(args, 0).Clear();
            return Undefined.Value;
        });
        Set(native, "dtEffect", 2, args =>
        {
            var transfer = Target<DataTransfer>(args, 0);
            return Str(args, 1) == "drop" ? transfer.DropEffect : transfer.EffectAllowed;
        });
        Set(native, "dtSetEffect", 3, args =>
        {
            var transfer = Target<DataTransfer>(args, 0);
            if (Str(args, 1) == "drop")
            {
                transfer.DropEffect = Str(args, 2);
            }
            else
            {
                transfer.EffectAllowed = Str(args, 2);
            }

            return Undefined.Value;
        });
        // setDragImage takes an element: none reaches it without the own engine's element wrappers.
        Set(native, "dtSetDragImage", 4, _ => Undefined.Value);
        Set(native, "dtWritable", 1, args => Target<DataTransfer>(args, 0).Mode == DataTransferMode.ReadWrite);
    }

    private static object FileEntry(SelectedFile file) => Runtime.CreateArray([file.Name, file.Type, (double)file.LastModified, Binary(file.Bytes)]);

    // ----- Values -----

    private JsObject NewObject() => new(_realm.ObjectPrototype);

    private void Set(JsObject target, string name, int length, Func<object[], object> body) =>
        target.DefineOwn(name, new PropertySlot(new NativeFunction(_realm, name, length, (_, args) => body(args)), PropertyFlags.All));

    /// <summary>A codec for the streams: write(bytes) and end(), each [the bytes produced so far, the error's message or undefined].</summary>
    private JsObject Codec(StreamCodec.ICodec codec)
    {
        var result = NewObject();
        Set(result, "write", 1, args => Step(codec.Write(Bytes(WebIdl.Arg(args, 0)))));
        Set(result, "end", 0, _ => Step(codec.End()));
        return result;

        object Step((byte[] Bytes, string? Error) step) => Runtime.CreateArray([Buffer(step.Bytes), step.Error ?? (object)Undefined.Value]);
    }

    private JsArrayBuffer Buffer(byte[] bytes)
    {
        var buffer = new JsArrayBuffer(_realm.ArrayBufferPrototype, bytes.Length, null);
        bytes.CopyTo(buffer.Data, 0);
        return buffer;
    }

    /// <summary>The bytes a Uint8Array (or another view) shows.</summary>
    private static byte[] Bytes(object value) => value switch
    {
        JsTypedArray view => view.Buffer.Data.AsSpan(view.ByteOffset, view.Length * view.ElementSize).ToArray(),
        JsArrayBuffer buffer => buffer.Data.AsSpan(0, buffer.ByteLength).ToArray(),
        _ => throw Operations.TypeError("Illegal invocation"),
    };

    private static readonly ConditionalWeakTable<IReadOnlyList<SelectedFile>, object> FileListStamps = [];
    private static long _lastFileListStamp;

    /// <summary>
    /// inputFiles(input, stamp): the files chosen for a file input (#1273) as [stamp, [[name, type, lastModified, bytes,
    /// relativePath], ...]], or null when the input's files are still those of <c>stamp</c>, so its FileList stays the same
    /// object until the choice changes (as Jint's).
    /// </summary>
    private object InputFiles(object[] args)
    {
        if (WebIdl.Arg(args, 0) is not HostObject { Target: Element input })
        {
            return null!;
        }

        IReadOnlyList<SelectedFile> files = input.FormState?.Files ?? [];
        var stamp = files.Count == 0 ? 0L : (long)FileListStamps.GetValue(files, _ => Interlocked.Increment(ref _lastFileListStamp));
        if (WebIdl.Arg(args, 1) is double known && (long)known == stamp)
        {
            return null!;
        }

        return Runtime.CreateArray([(double)stamp, Runtime.CreateArray([.. files.Select(file =>
            Runtime.CreateArray([file.Name, file.Type, (double)file.LastModified, Binary(file.Bytes), file.RelativePath]))])]);
    }

    /// <summary>setInputFiles(input, [[name, type, lastModified, bytes, relativePath], ...]): the files of a FileList a script assigned.</summary>
    private object SetInputFiles(object[] args)
    {
        if (WebIdl.Arg(args, 0) is not HostObject { Target: Element input } || WebIdl.Arg(args, 1) is not JsArray entries)
        {
            return Undefined.Value;
        }

        var files = new List<SelectedFile>();
        foreach (var entry in Items(entries))
        {
            var file = Items(entry).ToArray();
            files.Add(new SelectedFile(Operations.ToString(file[0]), Operations.ToString(file[1]), (long)Operations.ToNumber(file[2]),
                FromBinary(Operations.ToString(file[3])), Operations.ToString(file[4])));
        }

        input.GetOrCreateFormState(string.Empty).Files = files;
        return Undefined.Value;
    }

    /// <summary>
    /// formEntries(form, submitter): the engine's entry list of the form (#1315) as [[name, value], ...], a file entry as
    /// [name, value, [name, type, lastModified, bytes, relativePath]] (as Jint's).
    /// </summary>
    private object FormEntries(object[] args)
    {
        if (WebIdl.Arg(args, 0) is not HostObject { Target: Element form })
        {
            return Runtime.CreateArray([]);
        }

        var submitter = WebIdl.Arg(args, 1) is HostObject { Target: Element element } ? element : null;
        return Runtime.CreateArray([.. _realm.Host.FormEntryList(form, submitter).Select(entry => entry.File is { } file
            ? Runtime.CreateArray([entry.Name, entry.Value,
                Runtime.CreateArray([file.Name, file.Type, (double)file.LastModified, Binary(file.Bytes), file.RelativePath])])
            : Runtime.CreateArray([entry.Name, entry.Value]))]);
    }

    /// <summary>
    /// formAssociatedEntries(element): null for an element that is no form-associated custom element, else the entries it adds
    /// to new FormData(form), each [name, string] or [name, [name, type, lastModified, bytes]] (#1307, as Jint's).
    /// </summary>
    private static object FormAssociatedEntries(object[] args)
    {
        if (WebIdl.Arg(args, 0) is not HostObject { Target: Element element } || !FormValidation.IsFormAssociatedCustomElement(element))
        {
            return null!;
        }

        IReadOnlyList<FormEntry> entries = FormValidation.IsDisabled(element) ? [] : element.Internals!.Entries();
        return Runtime.CreateArray([.. entries.Select(entry => Runtime.CreateArray([entry.Name, entry.File is { } file ? FileEntry(file) : entry.Value]))]);
    }

    /// <summary>
    /// setFormValue(internals, value, state) of ElementInternals: each of value and state is null, a string, ['file',
    /// [name, type, lastModified, bytes]] or ['entries', [[name, string or [name, type, lastModified, bytes]], ...]].
    /// </summary>
    private object SetFormValue(object[] args)
    {
        if (args.Length < 3 || _realm.Bindings is not { } bindings)
        {
            throw Operations.TypeError("Illegal invocation");
        }

        bindings.SetFormValue(args[0], ToFormValue(args[1]), ToFormValue(args[2]));
        return Undefined.Value;
    }

    private static FormValue? ToFormValue(object value)
    {
        if (value is null or Undefined)
        {
            return null;
        }

        if (value is not JsArray tagged)
        {
            return new FormValue(Operations.ToString(value), null, null);
        }

        var parts = Items(tagged).ToList();
        if (Operations.ToString(parts[0]) == "file")
        {
            return new FormValue(null, ToSelectedFile(parts[1]), null);
        }

        var entries = new List<FormEntry>();
        foreach (var item in Items(parts[1]))
        {
            var entry = Items(item).ToList();
            var name = Operations.ToString(entry[0]);
            entries.Add(entry[1] is JsArray fileTuple
                ? new FormEntry(name, Operations.ToString(Items(fileTuple).First()), ToSelectedFile(fileTuple))
                : new FormEntry(name, Operations.ToString(entry[1]), null));
        }

        return new FormValue(null, null, entries);
    }

    private static SelectedFile ToSelectedFile(object tuple)
    {
        var file = Items(tuple).ToList();
        return new SelectedFile(Operations.ToString(file[0]), Operations.ToString(file[1]), (long)Operations.ToNumber(file[2]),
            FromBinary(Operations.ToString(file[3])));
    }

    /// <summary>The elements of an array-like (length and indexes); nothing for undefined or null.</summary>
    private static IEnumerable<object> Items(object list)
    {
        if (list is not JsObject array)
        {
            yield break;
        }

        var length = (int)Operations.ToNumber(Operations.Get(array, "length"));
        for (var i = 0; i < length; i++)
        {
            yield return Operations.Get(array, i.ToString(CultureInfo.InvariantCulture));
        }
    }

    private static string Str(object[] args, int index) => Operations.ToString(WebIdl.Arg(args, index));

    private static bool Bool(object[] args, int index) => Operations.ToBoolean(WebIdl.Arg(args, index));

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
}
