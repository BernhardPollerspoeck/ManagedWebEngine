using System.IO.Compression;
using Jint;
using Jint.Native;
using Jint.Runtime;
using Jint.Runtime.Interop;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>
/// The Streams Standard in windows and workers (#1430): ReadableStream (default and byte streams, default and BYOB readers,
/// tee, pipeTo, pipeThrough, async iteration, ReadableStream.from), WritableStream with its writer, TransformStream, the
/// queuing strategies, CompressionStream and DecompressionStream, and the cross-realm transform that carries a transferred
/// stream over a MessagePort. The interfaces are written in JavaScript (<see cref="Source"/>) after the spec's abstract
/// operations, with the realm's promises as microtasks; this class gives them the compression on System.IO.Compression.
/// <see cref="Internals"/> is the object the network bindings (Request and Response bodies, TextEncoderStream,
/// TextDecoderStream) and the structured clone (transfer) use.
/// </summary>
internal sealed class StreamsBindings
{
    /// <summary>The script URL of the streams' JavaScript; never a page position.</summary>
    public const string SourceUrl = "managedwebengine:streams-bindings";

    private readonly Engine _engine;

    public StreamsBindings(Engine engine)
    {
        _engine = engine;
        var native = new JsObject(engine);
        native.Set("compressor", new ClrFunction(engine, "compressor", (_, args) => Compressor(TypeConverter.ToString(args[0]))));
        native.Set("decompressor", new ClrFunction(engine, "decompressor", (_, args) => Decompressor(TypeConverter.ToString(args[0]))));
        var install = engine.Evaluate(Prepared);
        Internals = engine.Call(install, native);
    }

    /// <summary>The streams' internal operations for the other bindings: isReadable, isWritable, locked, disturbed, ….</summary>
    public JsValue Internals { get; }

    /// <summary>Gives the cross-realm transform the realm's MessageChannel; called once the messaging bindings are in.</summary>
    public void UseMessageChannel(JsValue messageChannel) =>
        _engine.Call(((global::Jint.Native.Object.ObjectInstance)Internals).Get("useMessageChannel"), Internals, [messageChannel]);

    /// <summary>Whether <paramref name="candidate"/> is an object of the streams (a stream, reader, writer or controller).</summary>
    public bool IsStreamObject(JsValue candidate) =>
        _engine.Call(((global::Jint.Native.Object.ObjectInstance)Internals).Get("isStreamObject"), Internals, [candidate]).AsBoolean();

    /// <summary>
    /// The kind ("readable", "writable" or "transform") of <paramref name="stream"/> when it is a stream that can be
    /// transferred, null when it is no stream; throws a DataCloneError when it is locked. Changes nothing.
    /// </summary>
    public string? TransferKind(JsValue stream)
    {
        var kind = _engine.Call(((global::Jint.Native.Object.ObjectInstance)Internals).Get("transferKind"), Internals, [stream]);
        return kind.IsString() ? kind.AsString() : null;
    }

    /// <summary>
    /// Transfers <paramref name="stream"/>, checked with <see cref="TransferKind"/>: pipes it through a new message channel
    /// and returns the channel's other end (a TransformStream: the ends for its readable and its writable side).
    /// </summary>
    public (JsValue Port, JsValue WritablePort) Transfer(JsValue stream)
    {
        var pair = (global::Jint.Native.Object.ObjectInstance)_engine.Call(((global::Jint.Native.Object.ObjectInstance)Internals).Get("transfer"), Internals, [stream]);
        return (pair.Get("port"), pair.Get("writablePort"));
    }

    /// <summary>
    /// The stream that a transferred stream of <paramref name="kind"/> becomes in this realm, on its port (a TransformStream:
    /// its readable side on <paramref name="port"/>, its writable side on <paramref name="writablePort"/>).
    /// </summary>
    public JsValue Receive(string kind, JsValue port, JsValue writablePort) =>
        _engine.Call(((global::Jint.Native.Object.ObjectInstance)Internals).Get("receive"), Internals, [kind, port, writablePort]);

    private static CompressionLevel Level => CompressionLevel.Optimal;

    /// <summary>compressor(format): an object with write(bytes) and end(), each the compressed bytes produced so far and the error message, if any.</summary>
    private JsValue Compressor(string format)
    {
        var output = new MemoryStream();
        Stream compressor = format switch
        {
            "gzip" => new GZipStream(output, Level, leaveOpen: true),
            "deflate" => new ZLibStream(output, Level, leaveOpen: true),
            _ => new DeflateStream(output, Level, leaveOpen: true),
        };
        JsValue Take()
        {
            var bytes = output.ToArray();
            output.SetLength(0);
            return _engine.Intrinsics.ArrayBuffer.Construct(bytes);
        }

        JsValue Run(Action step)
        {
            try
            {
                step();
                return Result(Take(), null);
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException)
            {
                return Result(Take(), "Failed to compress: " + exception.Message);
            }
        }

        var result = new JsObject(_engine);
        result.Set("write", new ClrFunction(_engine, "write", (_, args) => Run(() => compressor.Write(args[0].AsUint8Array()))));
        result.Set("end", new ClrFunction(_engine, "end", (_, _) => Run(compressor.Dispose)));
        return result;
    }

    /// <summary>A codec step's result for the script: [the bytes it produced, the TypeError's message or undefined].</summary>
    private JsArray Result(JsValue bytes, string? error) =>
        new(_engine, [bytes, error is null ? JsValue.Undefined : new JsString(error)]);

    /// <summary>
    /// decompressor(format): an object with write(bytes) and end(). The compressed bytes are fed to the decompressor as they
    /// come; write returns what it could decompress so far, end the rest, each with the error message, if any. Damaged data, data after the end of the
    /// compressed data and deflate or deflate-raw data that stops early are a TypeError; gzip data that stops early ends the
    /// output where it stops.
    /// </summary>
    private JsValue Decompressor(string format)
    {
        var input = new ChunkFeed();
        Stream decompressor = format switch
        {
            "gzip" => new GZipStream(input, CompressionMode.Decompress),
            "deflate" => new ZLibStream(input, CompressionMode.Decompress),
            _ => new DeflateStream(input, CompressionMode.Decompress),
        };
        var ended = false;
        // Decompresses what has been fed so far; the bytes produced come back with the error, if any, so the stream gets
        // them before it errors (output before damaged data or before data after the end).
        JsArray Drain(bool last)
        {
            var output = new MemoryStream();
            var buffer = new byte[16384];
            string? error = null;
            try
            {
                while (!ended)
                {
                    input.Starved = false;
                    var read = decompressor.Read(buffer, 0, buffer.Length);
                    if (read > 0)
                    {
                        output.Write(buffer, 0, read);
                        continue;
                    }

                    // No output: the decompressor waits for the next chunk when it asked for input that is not there yet;
                    // otherwise its compressed data ended.
                    if (input.Starved)
                    {
                        break;
                    }

                    ended = true;
                }
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException)
            {
                // Damaged data: InvalidDataException, or zlib's own error (an IOException).
                error = "Failed to decompress: the compressed data is invalid.";
            }

            if (error is null && ended && input.Remaining > 0)
            {
                error = "Failed to decompress: there is data after the end of the compressed data.";
            }

            // deflate and deflate-raw end without asking for more input; one that still asks at the end was cut off. A gzip
            // decompressor always asks (for a next member), so cut-off gzip data ends the output where it stops.
            if (error is null && last && !ended && format != "gzip")
            {
                error = "Failed to decompress: the compressed data ended too early.";
            }

            return Result(_engine.Intrinsics.ArrayBuffer.Construct(output.ToArray()), error);
        }

        var result = new JsObject(_engine);
        result.Set("write", new ClrFunction(_engine, "write", (_, args) =>
        {
            var bytes = args[0].AsUint8Array();
            if (ended && bytes.Length > 0)
            {
                return Result(_engine.Intrinsics.ArrayBuffer.Construct(Array.Empty<byte>()), "Failed to decompress: there is data after the end of the compressed data.");
            }

            input.Add(bytes);
            return Drain(last: false);
        }));
        result.Set("end", new ClrFunction(_engine, "end", (_, _) => Drain(last: true)));
        return result;
    }

    /// <summary>
    /// The compressed input of a decompressor: the chunks written so far. A read with nothing queued returns 0 and marks the
    /// feed starved, so the decompressor stops and the next chunk continues it. The only seek is back within the current
    /// chunk.
    /// </summary>
    private sealed class ChunkFeed : Stream
    {
        private readonly Queue<byte[]> _chunks = new();
        private int _offset;

        public bool Starved { get; set; }

        public int Remaining => _chunks.Sum(c => c.Length) - _offset;

        public void Add(byte[] bytes)
        {
            if (bytes.Length > 0)
            {
                _chunks.Enqueue(bytes);
            }
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            while (_chunks.Count > 0 && _offset >= _chunks.Peek().Length)
            {
                _chunks.Dequeue();
                _offset = 0;
            }

            if (_chunks.Count == 0)
            {
                Starved = true;
                return 0;
            }

            var chunk = _chunks.Peek();
            var n = Math.Min(count, chunk.Length - _offset);
            Array.Copy(chunk, _offset, buffer, offset, n);
            _offset += n;
            return n;
        }

        public override bool CanRead => true;

        // Seekable only so far that the decompressor can hand back the input it read past the end of the compressed data
        // (it seeks back by the unused bytes of its last read, which came from the current chunk): they count as Remaining.
        public override bool CanSeek => true;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            if (origin != SeekOrigin.Current || offset > 0 || -offset > _offset)
            {
                throw new NotSupportedException();
            }

            _offset += (int)offset;
            return 0;
        }

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static readonly Prepared<Acornima.Ast.Script> Prepared = Engine.PrepareScript(Source, SourceUrl);

    private const string Source = """
        (function (native) {
          'use strict';
          const g = globalThis;
          const define = (name, value) => Object.defineProperty(g, name, { value, writable: true, enumerable: false, configurable: true });
          const tag = (C, name) => Object.defineProperty(C.prototype, Symbol.toStringTag, { value: name, configurable: true });
          const AbortSignalClass = g.AbortSignal;
          const AbortControllerClass = g.AbortController;
          const transferBuffer = ArrayBuffer.prototype.transfer;
          const detachedGetter = Object.getOwnPropertyDescriptor(ArrayBuffer.prototype, 'detached').get;
          const $ = new WeakMap();
          const illegal = () => { throw new TypeError('Illegal constructor'); };
          const isObject = (x) => (typeof x === 'object' && x !== null) || typeof x === 'function';

          // Promises
          function deferred() {
            const d = { state: 'pending' };
            d.promise = new Promise((resolve, reject) => {
              d.resolve = (v) => { if (d.state === 'pending') { d.state = 'fulfilled'; resolve(v); } };
              d.reject = (e) => { if (d.state === 'pending') { d.state = 'rejected'; reject(e); } };
            });
            return d;
          }
          const handled = (p) => { p.then(undefined, () => {}); return p; };
          const resolved = (v) => Promise.resolve(v);
          const rejected = (e) => Promise.reject(e);
          function rejectedDeferred(e) { const d = deferred(); d.reject(e); handled(d.promise); return d; }
          function resolvedDeferred(v) { const d = deferred(); d.resolve(v); return d; }
          function promiseCall(f, thisArg, args) {
            try { return resolved(Reflect.apply(f, thisArg, args)); } catch (e) { return rejected(e); }
          }

          // Buffers
          const isDetached = (buffer) => detachedGetter.call(buffer);
          const transfer = (buffer) => transferBuffer.call(buffer);
          function canTransfer(buffer) { return !(typeof SharedArrayBuffer === 'function' && buffer instanceof SharedArrayBuffer) && !isDetached(buffer); }
          function elementSizeOf(view) { return view instanceof DataView ? 1 : view.BYTES_PER_ELEMENT; }
          function viewCtorOf(view) {
            if (view instanceof DataView) return DataView;
            for (const C of [Int8Array, Uint8Array, Uint8ClampedArray, Int16Array, Uint16Array, Int32Array, Uint32Array,
              typeof Float16Array === 'function' ? Float16Array : Float32Array, Float32Array, Float64Array, BigInt64Array, BigUint64Array]) {
              if (view instanceof C) return C;
            }
            return Uint8Array;
          }
          function isView(x) { return ArrayBuffer.isView(x); }

          // Queue-with-sizes
          function resetQueue(c) { c.queue = []; c.queueTotalSize = 0; }
          function enqueueValueWithSize(c, value, size) {
            size = Number(size);
            if (!(size >= 0) || size === Infinity) throw new RangeError('The chunk size must be a finite, non-negative number.');
            c.queue.push({ value, size });
            c.queueTotalSize += size;
          }
          function dequeueValue(c) {
            const pair = c.queue.shift();
            c.queueTotalSize -= pair.size;
            if (c.queueTotalSize < 0) c.queueTotalSize = 0;
            return pair.value;
          }

          // Dictionaries and strategies
          function dict(value, what) {
            if (value === undefined || value === null) return {};
            if (!isObject(value)) throw new TypeError(`Failed to execute '${what}': the argument is not an object.`);
            return value;
          }
          function callback(value, what) {
            if (value === undefined) return undefined;
            if (typeof value !== 'function') throw new TypeError(`${what} is not a function.`);
            return value;
          }
          function readStrategy(strategy) {
            const s = dict(strategy, 'strategy');
            const highWaterMark = s.highWaterMark;
            const size = callback(s.size, 'size');
            return { highWaterMark: highWaterMark === undefined ? undefined : Number(highWaterMark), size };
          }
          function extractHighWaterMark(strategy, defaultHWM) {
            if (strategy.highWaterMark === undefined) return defaultHWM;
            const hwm = strategy.highWaterMark;
            if (Number.isNaN(hwm) || hwm < 0) throw new RangeError('The highWaterMark must be a non-negative number.');
            return hwm;
          }
          function extractSizeAlgorithm(strategy) {
            const size = strategy.size;
            return size === undefined ? () => 1 : (chunk) => size(chunk);
          }
          function enforceRange(value, what) {
            const n = Number(value);
            if (!Number.isFinite(n)) throw new TypeError(`${what} is not a finite number.`);
            const t = Math.trunc(n);
            if (t < 0 || t > Number.MAX_SAFE_INTEGER) throw new TypeError(`${what} is outside the accepted range.`);
            return t;
          }

          // ---- ReadableStream -------------------------------------------------------------------------------------------------
          class ReadableStream {
            constructor(underlyingSource = undefined, strategy = undefined) {
              const s = readStrategy(strategy);
              if (underlyingSource === undefined) underlyingSource = null;
              const sourceObject = underlyingSource;
              const source = dict(underlyingSource, 'ReadableStream');
              const autoAllocateChunkSize = source.autoAllocateChunkSize === undefined ? undefined : enforceRange(source.autoAllocateChunkSize, 'autoAllocateChunkSize');
              const cancel = callback(source.cancel, 'cancel');
              const pull = callback(source.pull, 'pull');
              const start = callback(source.start, 'start');
              const type = source.type === undefined ? undefined : String(source.type);
              if (type !== undefined && type !== 'bytes') throw new TypeError(`Failed to construct 'ReadableStream': The provided value '${type}' is not a valid enum value of type ReadableStreamType.`);
              const stream = initReadable(this);
              const d = { cancel, pull, start, autoAllocateChunkSize, object: sourceObject };
              if (type === 'bytes') {
                if (s.size !== undefined) throw new RangeError("Failed to construct 'ReadableStream': The strategy for a byte stream cannot have a size function.");
                setUpByteControllerFromSource(stream, d, extractHighWaterMark(s, 0));
              } else {
                setUpDefaultControllerFromSource(stream, d, extractHighWaterMark(s, 1), extractSizeAlgorithm(s));
              }
            }
            get locked() { return R(this, 'locked').reader !== undefined; }
            cancel(reason = undefined) {
              let stream;
              try { stream = R(this, 'cancel'); } catch (e) { return rejected(e); }
              if (stream.reader !== undefined) return rejected(new TypeError("Failed to execute 'cancel' on 'ReadableStream': Cannot cancel a locked stream"));
              return readableStreamCancel(stream, reason);
            }
            getReader(options = undefined) {
              const stream = R(this, 'getReader');
              const o = dict(options, 'getReader');
              const mode = o.mode === undefined ? undefined : String(o.mode);
              if (mode === undefined) return acquireDefaultReader(stream).api;
              if (mode !== 'byob') throw new TypeError(`Failed to execute 'getReader' on 'ReadableStream': The provided value '${mode}' is not a valid enum value of type ReadableStreamReaderMode.`);
              return acquireBYOBReader(stream).api;
            }
            pipeThrough(transform, options = undefined) {
              const stream = R(this, 'pipeThrough');
              if (!isObject(transform)) throw new TypeError("Failed to execute 'pipeThrough' on 'ReadableStream': parameter 1 is not an object.");
              const readable = transform.readable;
              if (!$.has(readable) || $.get(readable).kind !== 'readable') throw new TypeError("Failed to execute 'pipeThrough' on 'ReadableStream': readable is not a ReadableStream.");
              const writable = transform.writable;
              if (!$.has(writable) || $.get(writable).kind !== 'writable') throw new TypeError("Failed to execute 'pipeThrough' on 'ReadableStream': writable is not a WritableStream.");
              const o = pipeOptions(options);
              if (stream.reader !== undefined) throw new TypeError("Failed to execute 'pipeThrough' on 'ReadableStream': Cannot pipe a locked stream");
              const dest = $.get(writable);
              if (dest.writer !== undefined) throw new TypeError("Failed to execute 'pipeThrough' on 'ReadableStream': Cannot pipe to a locked stream");
              handled(readableStreamPipeTo(stream, dest, o.preventClose, o.preventAbort, o.preventCancel, o.signal));
              return readable;
            }
            pipeTo(destination, options = undefined) {
              let stream, o;
              try {
                stream = R(this, 'pipeTo');
                if (!$.has(destination) || $.get(destination).kind !== 'writable') throw new TypeError("Failed to execute 'pipeTo' on 'ReadableStream': parameter 1 is not of type 'WritableStream'.");
                o = pipeOptions(options);
              } catch (e) { return rejected(e); }
              const dest = $.get(destination);
              if (stream.reader !== undefined) return rejected(new TypeError("Failed to execute 'pipeTo' on 'ReadableStream': Cannot pipe a locked stream"));
              if (dest.writer !== undefined) return rejected(new TypeError("Failed to execute 'pipeTo' on 'ReadableStream': Cannot pipe to a locked stream"));
              return readableStreamPipeTo(stream, dest, o.preventClose, o.preventAbort, o.preventCancel, o.signal);
            }
            tee() {
              const stream = R(this, 'tee');
              return readableStreamTee(stream).map((b) => b.api);
            }
            values(options = undefined) {
              const stream = R(this, 'values');
              const o = dict(options, 'values');
              const preventCancel = !!o.preventCancel;
              const reader = acquireDefaultReader(stream);
              const iterator = Object.create(ReadableStreamAsyncIteratorPrototype);
              $.set(iterator, { kind: 'iterator', reader, preventCancel, finished: false, ongoing: undefined });
              return iterator;
            }
            static from(asyncIterable) { return readableStreamFromIterable(asyncIterable).api; }
          }
          Object.defineProperty(ReadableStream.prototype, Symbol.asyncIterator, { value: ReadableStream.prototype.values, writable: true, configurable: true });
          function pipeOptions(options) {
            const o = dict(options, 'pipeTo');
            const preventAbort = !!o.preventAbort;
            const preventCancel = !!o.preventCancel;
            const preventClose = !!o.preventClose;
            const signal = o.signal;
            if (signal !== undefined && !(AbortSignalClass && signal instanceof AbortSignalClass)) throw new TypeError("Failed to execute 'pipeTo' on 'ReadableStream': signal is not of type 'AbortSignal'.");
            return { preventAbort, preventCancel, preventClose, signal };
          }
          function R(api, what) {
            const r = $.get(api);
            if (!r || r.kind !== 'readable') throw new TypeError(`Failed to execute '${what}' on 'ReadableStream': Illegal invocation`);
            return r;
          }
          function initReadable(api) {
            const stream = { kind: 'readable', api, state: 'readable', reader: undefined, storedError: undefined, disturbed: false, controller: undefined };
            $.set(api, stream);
            return stream;
          }
          function createReadableStream(start, pull, cancel, hwm = 1, size = () => 1) {
            const api = Object.create(ReadableStream.prototype);
            const stream = initReadable(api);
            setUpDefaultController(stream, start, pull, cancel, hwm, size);
            return stream;
          }
          function createReadableByteStream(start, pull, cancel) {
            const api = Object.create(ReadableStream.prototype);
            const stream = initReadable(api);
            setUpByteController(stream, start, pull, cancel, 0, undefined);
            return stream;
          }
          const isLocked = (stream) => stream.reader !== undefined;

          function readableStreamCancel(stream, reason) {
            stream.disturbed = true;
            if (stream.state === 'closed') return resolved(undefined);
            if (stream.state === 'errored') return rejected(stream.storedError);
            readableStreamClose(stream);
            const reader = stream.reader;
            if (reader !== undefined && reader.type === 'byob') {
              const requests = reader.readIntoRequests;
              reader.readIntoRequests = [];
              for (const request of requests) request.close(undefined);
            }
            return stream.controller.cancelSteps(reason).then(() => undefined);
          }
          function readableStreamClose(stream) {
            stream.state = 'closed';
            const reader = stream.reader;
            if (reader === undefined) return;
            reader.closed.resolve(undefined);
            if (reader.type === 'default') {
              const requests = reader.readRequests;
              reader.readRequests = [];
              for (const request of requests) request.close();
            }
          }
          function readableStreamError(stream, e) {
            stream.state = 'errored';
            stream.storedError = e;
            const reader = stream.reader;
            if (reader === undefined) return;
            reader.closed.reject(e);
            handled(reader.closed.promise);
            if (reader.type === 'default') defaultReaderErrorReadRequests(reader, e);
            else byobReaderErrorReadIntoRequests(reader, e);
          }
          function addReadRequest(stream, request) { stream.reader.readRequests.push(request); }
          function addReadIntoRequest(stream, request) { stream.reader.readIntoRequests.push(request); }
          function fulfillReadRequest(stream, chunk, done) {
            const request = stream.reader.readRequests.shift();
            if (done) request.close(); else request.chunk(chunk);
          }
          function fulfillReadIntoRequest(stream, chunk, done) {
            const request = stream.reader.readIntoRequests.shift();
            if (done) request.close(chunk); else request.chunk(chunk);
          }
          const numReadRequests = (stream) => stream.reader.readRequests.length;
          const numReadIntoRequests = (stream) => stream.reader.readIntoRequests.length;
          const hasDefaultReader = (stream) => stream.reader !== undefined && stream.reader.type === 'default';
          const hasBYOBReader = (stream) => stream.reader !== undefined && stream.reader.type === 'byob';

          // Readers
          function readerGenericInitialize(reader, stream) {
            reader.stream = stream;
            stream.reader = reader;
            if (stream.state === 'readable') reader.closed = deferred();
            else if (stream.state === 'closed') reader.closed = resolvedDeferred(undefined);
            else reader.closed = rejectedDeferred(stream.storedError);
          }
          function readerGenericRelease(reader) {
            const stream = reader.stream;
            const error = new TypeError('This readable stream reader has been released and cannot be used anymore');
            if (stream.state === 'readable') { reader.closed.reject(error); handled(reader.closed.promise); }
            else reader.closed = rejectedDeferred(error);
            stream.controller.releaseSteps();
            stream.reader = undefined;
            reader.stream = undefined;
          }
          function readerGenericCancel(reader, reason) { return readableStreamCancel(reader.stream, reason); }
          function defaultReaderErrorReadRequests(reader, e) {
            const requests = reader.readRequests;
            reader.readRequests = [];
            for (const request of requests) request.error(e);
          }
          function byobReaderErrorReadIntoRequests(reader, e) {
            const requests = reader.readIntoRequests;
            reader.readIntoRequests = [];
            for (const request of requests) request.error(e);
          }
          function defaultReaderRelease(reader) {
            readerGenericRelease(reader);
            defaultReaderErrorReadRequests(reader, new TypeError('This readable stream reader has been released'));
          }
          function byobReaderRelease(reader) {
            readerGenericRelease(reader);
            byobReaderErrorReadIntoRequests(reader, new TypeError('This readable stream reader has been released'));
          }
          function defaultReaderRead(reader, request) {
            const stream = reader.stream;
            stream.disturbed = true;
            if (stream.state === 'closed') request.close();
            else if (stream.state === 'errored') request.error(stream.storedError);
            else stream.controller.pullSteps(request);
          }
          function promiseReadRequest() {
            const d = deferred();
            return { promise: d.promise, chunk: (value) => d.resolve({ value, done: false }), close: () => d.resolve({ value: undefined, done: true }), error: (e) => d.reject(e) };
          }
          function setUpDefaultReader(api, stream) {
            if (isLocked(stream)) throw new TypeError("Failed to construct 'ReadableStreamDefaultReader': ReadableStream is locked");
            const reader = { kind: 'reader', type: 'default', api, stream: undefined, closed: undefined, readRequests: [] };
            $.set(api, reader);
            readerGenericInitialize(reader, stream);
            return reader;
          }
          function acquireDefaultReader(stream) { return setUpDefaultReader(Object.create(ReadableStreamDefaultReader.prototype), stream); }
          function setUpBYOBReader(api, stream) {
            if (isLocked(stream)) throw new TypeError("Failed to construct 'ReadableStreamBYOBReader': ReadableStream is locked");
            if (stream.controller.type !== 'byte') throw new TypeError("Failed to construct 'ReadableStreamBYOBReader': Cannot use a BYOB reader with a non-byte stream");
            const reader = { kind: 'reader', type: 'byob', api, stream: undefined, closed: undefined, readIntoRequests: [] };
            $.set(api, reader);
            readerGenericInitialize(reader, stream);
            return reader;
          }
          function acquireBYOBReader(stream) { return setUpBYOBReader(Object.create(ReadableStreamBYOBReader.prototype), stream); }
          function Rd(api, type, name, what) {
            const r = $.get(api);
            if (!r || r.kind !== 'reader' || r.type !== type) throw new TypeError(`Failed to execute '${what}' on '${name}': Illegal invocation`);
            return r;
          }
          class ReadableStreamDefaultReader {
            constructor(stream) {
              const r = $.get(stream);
              if (!r || r.kind !== 'readable') throw new TypeError("Failed to construct 'ReadableStreamDefaultReader': parameter 1 is not of type 'ReadableStream'.");
              setUpDefaultReader(this, r);
            }
            get closed() {
              try { return Rd(this, 'default', 'ReadableStreamDefaultReader', 'closed').closed.promise; } catch (e) { return rejected(e); }
            }
            read() {
              let reader;
              try { reader = Rd(this, 'default', 'ReadableStreamDefaultReader', 'read'); } catch (e) { return rejected(e); }
              if (reader.stream === undefined) return rejected(new TypeError("Failed to execute 'read' on 'ReadableStreamDefaultReader': This readable stream reader has been released and cannot be used to read from its previous owner stream"));
              const request = promiseReadRequest();
              defaultReaderRead(reader, request);
              return request.promise;
            }
            releaseLock() {
              const reader = Rd(this, 'default', 'ReadableStreamDefaultReader', 'releaseLock');
              if (reader.stream === undefined) return;
              defaultReaderRelease(reader);
            }
            cancel(reason = undefined) {
              let reader;
              try { reader = Rd(this, 'default', 'ReadableStreamDefaultReader', 'cancel'); } catch (e) { return rejected(e); }
              if (reader.stream === undefined) return rejected(new TypeError("Failed to execute 'cancel' on 'ReadableStreamDefaultReader': This readable stream reader has been released and cannot be used to cancel its previous owner stream"));
              return readerGenericCancel(reader, reason);
            }
          }
          class ReadableStreamBYOBReader {
            constructor(stream) {
              const r = $.get(stream);
              if (!r || r.kind !== 'readable') throw new TypeError("Failed to construct 'ReadableStreamBYOBReader': parameter 1 is not of type 'ReadableStream'.");
              setUpBYOBReader(this, r);
            }
            get closed() {
              try { return Rd(this, 'byob', 'ReadableStreamBYOBReader', 'closed').closed.promise; } catch (e) { return rejected(e); }
            }
            read(view, options = undefined) {
              let reader, min;
              try {
                reader = Rd(this, 'byob', 'ReadableStreamBYOBReader', 'read');
                if (!isView(view)) throw new TypeError("Failed to execute 'read' on 'ReadableStreamBYOBReader': parameter 1 is not of type 'ArrayBufferView'.");
                const o = dict(options, 'read');
                min = o.min === undefined ? 1 : enforceRange(o.min, 'min');
              } catch (e) { return rejected(e); }
              if (view.byteLength === 0) return rejected(new TypeError('view must have non-zero byteLength'));
              if (view.buffer.byteLength === 0) return rejected(new TypeError("view's buffer must have non-zero byteLength"));
              if (isDetached(view.buffer)) return rejected(new TypeError("view's buffer has been detached"));
              if (min === 0) return rejected(new TypeError('min must be greater than 0'));
              if (!(view instanceof DataView)) { if (min > view.length) return rejected(new RangeError('min must not exceed the length of the view')); }
              else if (min > view.byteLength) return rejected(new RangeError('min must not exceed the byteLength of the view'));
              if (reader.stream === undefined) return rejected(new TypeError("Failed to execute 'read' on 'ReadableStreamBYOBReader': This readable stream reader has been released"));
              const d = deferred();
              const request = { chunk: (value) => d.resolve({ value, done: false }), close: (value) => d.resolve({ value, done: true }), error: (e) => d.reject(e) };
              const stream = reader.stream;
              stream.disturbed = true;
              if (stream.state === 'errored') request.error(stream.storedError);
              else byteControllerPullInto(stream.controller, view, min, request);
              return d.promise;
            }
            releaseLock() {
              const reader = Rd(this, 'byob', 'ReadableStreamBYOBReader', 'releaseLock');
              if (reader.stream === undefined) return;
              byobReaderRelease(reader);
            }
            cancel(reason = undefined) {
              let reader;
              try { reader = Rd(this, 'byob', 'ReadableStreamBYOBReader', 'cancel'); } catch (e) { return rejected(e); }
              if (reader.stream === undefined) return rejected(new TypeError("Failed to execute 'cancel' on 'ReadableStreamBYOBReader': This readable stream reader has been released"));
              return readerGenericCancel(reader, reason);
            }
          }

          // ReadableStreamDefaultController
          function C(api, type, name, what) {
            const c = $.get(api);
            if (!c || c.kind !== 'controller' || c.type !== type) throw new TypeError(`Failed to execute '${what}' on '${name}': Illegal invocation`);
            return c;
          }
          class ReadableStreamDefaultController {
            constructor() { illegal(); }
            get desiredSize() { return defaultControllerGetDesiredSize(C(this, 'default', 'ReadableStreamDefaultController', 'desiredSize')); }
            close() {
              const c = C(this, 'default', 'ReadableStreamDefaultController', 'close');
              if (!defaultControllerCanCloseOrEnqueue(c)) throw new TypeError("Failed to execute 'close' on 'ReadableStreamDefaultController': Unable to close a stream that is closed or has been requested to be closed");
              defaultControllerClose(c);
            }
            enqueue(chunk = undefined) {
              const c = C(this, 'default', 'ReadableStreamDefaultController', 'enqueue');
              if (!defaultControllerCanCloseOrEnqueue(c)) throw new TypeError("Failed to execute 'enqueue' on 'ReadableStreamDefaultController': Cannot enqueue a chunk into a readable stream that is closed or has been requested to be closed");
              defaultControllerEnqueue(c, chunk);
            }
            error(e = undefined) { defaultControllerError(C(this, 'default', 'ReadableStreamDefaultController', 'error'), e); }
          }
          function setUpDefaultController(stream, start, pull, cancel, hwm, size) {
            const api = Object.create(ReadableStreamDefaultController.prototype);
            const c = { kind: 'controller', type: 'default', api, stream, queue: [], queueTotalSize: 0, started: false, closeRequested: false,
              pullAgain: false, pulling: false, strategySizeAlgorithm: size, strategyHWM: hwm, pullAlgorithm: pull, cancelAlgorithm: cancel };
            $.set(api, c);
            c.cancelSteps = (reason) => { resetQueue(c); const result = c.cancelAlgorithm(reason); defaultControllerClearAlgorithms(c); return result; };
            c.pullSteps = (request) => {
              if (c.queue.length > 0) {
                const chunk = dequeueValue(c);
                if (c.closeRequested && c.queue.length === 0) { defaultControllerClearAlgorithms(c); readableStreamClose(stream); }
                else defaultControllerCallPullIfNeeded(c);
                request.chunk(chunk);
              } else {
                addReadRequest(stream, request);
                defaultControllerCallPullIfNeeded(c);
              }
            };
            c.releaseSteps = () => {};
            stream.controller = c;
            let startResult;
            startResult = start(api);
            resolved(startResult).then(() => { c.started = true; defaultControllerCallPullIfNeeded(c); }, (r) => defaultControllerError(c, r));
          }
          function setUpDefaultControllerFromSource(stream, d, hwm, size) {
            const o = d.object;
            const start = d.start ? (c) => Reflect.apply(d.start, o, [c]) : () => undefined;
            const pull = d.pull ? (c) => promiseCall(d.pull, o, [c]) : () => resolved(undefined);
            const cancel = d.cancel ? (r) => promiseCall(d.cancel, o, [r]) : () => resolved(undefined);
            setUpDefaultController(stream, start, (/* c */) => pull(stream.controller.api), cancel, hwm, size);
          }
          function defaultControllerCallPullIfNeeded(c) {
            if (!defaultControllerShouldCallPull(c)) return;
            if (c.pulling) { c.pullAgain = true; return; }
            c.pulling = true;
            c.pullAlgorithm().then(() => {
              c.pulling = false;
              if (c.pullAgain) { c.pullAgain = false; defaultControllerCallPullIfNeeded(c); }
            }, (e) => defaultControllerError(c, e));
          }
          function defaultControllerShouldCallPull(c) {
            const stream = c.stream;
            if (!defaultControllerCanCloseOrEnqueue(c)) return false;
            if (!c.started) return false;
            if (isLocked(stream) && hasDefaultReader(stream) && numReadRequests(stream) > 0) return true;
            return defaultControllerGetDesiredSize(c) > 0;
          }
          function defaultControllerClearAlgorithms(c) { c.pullAlgorithm = undefined; c.cancelAlgorithm = undefined; c.strategySizeAlgorithm = undefined; }
          function defaultControllerClose(c) {
            if (!defaultControllerCanCloseOrEnqueue(c)) return;
            c.closeRequested = true;
            if (c.queue.length === 0) { defaultControllerClearAlgorithms(c); readableStreamClose(c.stream); }
          }
          function defaultControllerEnqueue(c, chunk) {
            if (!defaultControllerCanCloseOrEnqueue(c)) return;
            const stream = c.stream;
            if (isLocked(stream) && numReadRequests(stream) > 0) fulfillReadRequest(stream, chunk, false);
            else {
              let size;
              try { size = c.strategySizeAlgorithm(chunk); } catch (e) { defaultControllerError(c, e); throw e; }
              try { enqueueValueWithSize(c, chunk, size); } catch (e) { defaultControllerError(c, e); throw e; }
            }
            defaultControllerCallPullIfNeeded(c);
          }
          function defaultControllerError(c, e) {
            if (c.stream.state !== 'readable') return;
            resetQueue(c);
            defaultControllerClearAlgorithms(c);
            readableStreamError(c.stream, e);
          }
          function defaultControllerGetDesiredSize(c) {
            const state = c.stream.state;
            if (state === 'errored') return null;
            if (state === 'closed') return 0;
            return c.strategyHWM - c.queueTotalSize;
          }
          function defaultControllerHasBackpressure(c) { return !defaultControllerShouldCallPull(c); }
          function defaultControllerCanCloseOrEnqueue(c) { return !c.closeRequested && c.stream.state === 'readable'; }

          // ReadableByteStreamController
          class ReadableByteStreamController {
            constructor() { illegal(); }
            get byobRequest() { return byteControllerGetBYOBRequest(C(this, 'byte', 'ReadableByteStreamController', 'byobRequest')); }
            get desiredSize() { return byteControllerGetDesiredSize(C(this, 'byte', 'ReadableByteStreamController', 'desiredSize')); }
            close() {
              const c = C(this, 'byte', 'ReadableByteStreamController', 'close');
              if (c.closeRequested) throw new TypeError("Failed to execute 'close' on 'ReadableByteStreamController': The stream has already been closed.");
              if (c.stream.state !== 'readable') throw new TypeError("Failed to execute 'close' on 'ReadableByteStreamController': The stream is not readable.");
              byteControllerClose(c);
            }
            enqueue(chunk) {
              const c = C(this, 'byte', 'ReadableByteStreamController', 'enqueue');
              if (!isView(chunk)) throw new TypeError("Failed to execute 'enqueue' on 'ReadableByteStreamController': parameter 1 is not of type 'ArrayBufferView'.");
              if (chunk.byteLength === 0) throw new TypeError("Failed to execute 'enqueue' on 'ReadableByteStreamController': chunk must have non-zero byteLength");
              if (chunk.buffer.byteLength === 0) throw new TypeError("Failed to execute 'enqueue' on 'ReadableByteStreamController': chunk's buffer must have non-zero byteLength");
              if (c.closeRequested) throw new TypeError("Failed to execute 'enqueue' on 'ReadableByteStreamController': The stream is closed.");
              if (c.stream.state !== 'readable') throw new TypeError("Failed to execute 'enqueue' on 'ReadableByteStreamController': The stream is not readable.");
              byteControllerEnqueue(c, chunk);
            }
            error(e = undefined) { byteControllerError(C(this, 'byte', 'ReadableByteStreamController', 'error'), e); }
          }
          class ReadableStreamBYOBRequest {
            constructor() { illegal(); }
            get view() {
              const r = $.get(this);
              if (!r || r.kind !== 'byobRequest') throw new TypeError('Illegal invocation');
              return r.view;
            }
            respond(bytesWritten) {
              const r = $.get(this);
              if (!r || r.kind !== 'byobRequest') throw new TypeError('Illegal invocation');
              bytesWritten = enforceRange(bytesWritten, 'bytesWritten');
              if (r.controller === undefined) throw new TypeError('This BYOB request has been invalidated');
              if (isDetached(r.view.buffer)) throw new TypeError("The BYOB request's buffer has been detached");
              byteControllerRespond(r.controller, bytesWritten);
            }
            respondWithNewView(view) {
              const r = $.get(this);
              if (!r || r.kind !== 'byobRequest') throw new TypeError('Illegal invocation');
              if (!isView(view)) throw new TypeError("Failed to execute 'respondWithNewView': parameter 1 is not of type 'ArrayBufferView'.");
              if (r.controller === undefined) throw new TypeError('This BYOB request has been invalidated');
              if (isDetached(view.buffer)) throw new TypeError("The given view's buffer has been detached");
              byteControllerRespondWithNewView(r.controller, view);
            }
          }
          function setUpByteController(stream, start, pull, cancel, hwm, autoAllocateChunkSize) {
            const api = Object.create(ReadableByteStreamController.prototype);
            const c = { kind: 'controller', type: 'byte', api, stream, queue: [], queueTotalSize: 0, started: false, closeRequested: false,
              pullAgain: false, pulling: false, byobRequest: null, strategyHWM: hwm, pullAlgorithm: pull, cancelAlgorithm: cancel,
              autoAllocateChunkSize, pendingPullIntos: [] };
            $.set(api, c);
            c.cancelSteps = (reason) => {
              byteControllerClearPendingPullIntos(c);
              resetQueue(c);
              const result = c.cancelAlgorithm(reason);
              byteControllerClearAlgorithms(c);
              return result;
            };
            c.pullSteps = (request) => {
              if (c.queueTotalSize > 0) { byteControllerFillReadRequestFromQueue(c, request); return; }
              const size = c.autoAllocateChunkSize;
              if (size !== undefined) {
                let buffer;
                try { buffer = new ArrayBuffer(size); } catch (e) { request.error(e); return; }
                c.pendingPullIntos.push({ buffer, bufferByteLength: size, byteOffset: 0, byteLength: size, bytesFilled: 0, minimumFill: 1,
                  elementSize: 1, viewConstructor: Uint8Array, readerType: 'default' });
              }
              addReadRequest(stream, request);
              byteControllerCallPullIfNeeded(c);
            };
            c.releaseSteps = () => {
              if (c.pendingPullIntos.length > 0) {
                const first = c.pendingPullIntos[0];
                first.readerType = 'none';
                c.pendingPullIntos = [first];
              }
            };
            stream.controller = c;
            const startResult = start(api);
            resolved(startResult).then(() => { c.started = true; byteControllerCallPullIfNeeded(c); }, (r) => byteControllerError(c, r));
          }
          function setUpByteControllerFromSource(stream, d, hwm) {
            const o = d.object;
            const start = d.start ? (c) => Reflect.apply(d.start, o, [c]) : () => undefined;
            const pull = d.pull ? (c) => promiseCall(d.pull, o, [c]) : () => resolved(undefined);
            const cancel = d.cancel ? (r) => promiseCall(d.cancel, o, [r]) : () => resolved(undefined);
            if (d.autoAllocateChunkSize === 0) throw new TypeError("Failed to construct 'ReadableStream': autoAllocateChunkSize must be greater than 0");
            setUpByteController(stream, start, () => pull(stream.controller.api), cancel, hwm, d.autoAllocateChunkSize);
          }
          function byteControllerGetBYOBRequest(c) {
            if (c.byobRequest === null && c.pendingPullIntos.length > 0) {
              const first = c.pendingPullIntos[0];
              const view = new Uint8Array(first.buffer, first.byteOffset + first.bytesFilled, first.byteLength - first.bytesFilled);
              const api = Object.create(ReadableStreamBYOBRequest.prototype);
              $.set(api, { kind: 'byobRequest', api, controller: c, view });
              c.byobRequest = api;
            }
            return c.byobRequest;
          }
          function byteControllerGetDesiredSize(c) {
            const state = c.stream.state;
            if (state === 'errored') return null;
            if (state === 'closed') return 0;
            return c.strategyHWM - c.queueTotalSize;
          }
          function byteControllerCallPullIfNeeded(c) {
            if (!byteControllerShouldCallPull(c)) return;
            if (c.pulling) { c.pullAgain = true; return; }
            c.pulling = true;
            c.pullAlgorithm().then(() => {
              c.pulling = false;
              if (c.pullAgain) { c.pullAgain = false; byteControllerCallPullIfNeeded(c); }
            }, (e) => byteControllerError(c, e));
          }
          function byteControllerShouldCallPull(c) {
            const stream = c.stream;
            if (stream.state !== 'readable') return false;
            if (c.closeRequested) return false;
            if (!c.started) return false;
            if (hasDefaultReader(stream) && numReadRequests(stream) > 0) return true;
            if (hasBYOBReader(stream) && numReadIntoRequests(stream) > 0) return true;
            return byteControllerGetDesiredSize(c) > 0;
          }
          function byteControllerClearAlgorithms(c) { c.pullAlgorithm = undefined; c.cancelAlgorithm = undefined; }
          function byteControllerClearPendingPullIntos(c) { byteControllerInvalidateBYOBRequest(c); c.pendingPullIntos = []; }
          function byteControllerClose(c) {
            const stream = c.stream;
            if (c.closeRequested || stream.state !== 'readable') return;
            if (c.queueTotalSize > 0) { c.closeRequested = true; return; }
            if (c.pendingPullIntos.length > 0) {
              const first = c.pendingPullIntos[0];
              if (first.bytesFilled % first.elementSize !== 0) {
                const e = new TypeError('Insufficient bytes to fill elements in the given buffer');
                byteControllerError(c, e);
                throw e;
              }
            }
            byteControllerClearAlgorithms(c);
            readableStreamClose(stream);
          }
          function byteControllerCommitPullIntoDescriptor(stream, d) {
            let done = false;
            if (stream.state === 'closed') done = true;
            const filledView = byteControllerConvertPullIntoDescriptor(d);
            if (d.readerType === 'default') fulfillReadRequest(stream, filledView, done);
            else fulfillReadIntoRequest(stream, filledView, done);
          }
          function byteControllerConvertPullIntoDescriptor(d) {
            const buffer = transfer(d.buffer);
            return new d.viewConstructor(buffer, d.byteOffset, d.bytesFilled / d.elementSize);
          }
          function byteControllerEnqueue(c, chunk) {
            const stream = c.stream;
            if (c.closeRequested || stream.state !== 'readable') return;
            const buffer = chunk.buffer, byteOffset = chunk.byteOffset, byteLength = chunk.byteLength;
            if (isDetached(buffer)) throw new TypeError("chunk's buffer is detached and so cannot be enqueued");
            const transferredBuffer = transfer(buffer);
            if (c.pendingPullIntos.length > 0) {
              const first = c.pendingPullIntos[0];
              if (isDetached(first.buffer)) throw new TypeError("The BYOB request's buffer has been detached and so cannot be filled with an enqueued chunk");
              byteControllerInvalidateBYOBRequest(c);
              first.buffer = transfer(first.buffer);
              if (first.readerType === 'none') byteControllerEnqueueDetachedPullIntoToQueue(c, first);
            }
            if (hasDefaultReader(stream)) {
              byteControllerProcessReadRequestsUsingQueue(c);
              if (numReadRequests(stream) === 0) byteControllerEnqueueChunkToQueue(c, transferredBuffer, byteOffset, byteLength);
              else {
                if (c.pendingPullIntos.length > 0) byteControllerShiftPendingPullInto(c);
                fulfillReadRequest(stream, new Uint8Array(transferredBuffer, byteOffset, byteLength), false);
              }
            } else if (hasBYOBReader(stream)) {
              byteControllerEnqueueChunkToQueue(c, transferredBuffer, byteOffset, byteLength);
              const filled = byteControllerProcessPullIntoDescriptorsUsingQueue(c);
              for (const d of filled) byteControllerCommitPullIntoDescriptor(stream, d);
            } else {
              byteControllerEnqueueChunkToQueue(c, transferredBuffer, byteOffset, byteLength);
            }
            byteControllerCallPullIfNeeded(c);
          }
          function byteControllerEnqueueChunkToQueue(c, buffer, byteOffset, byteLength) {
            c.queue.push({ buffer, byteOffset, byteLength });
            c.queueTotalSize += byteLength;
          }
          function byteControllerEnqueueClonedChunkToQueue(c, buffer, byteOffset, byteLength) {
            let clone;
            try { clone = buffer.slice(byteOffset, byteOffset + byteLength); } catch (e) { byteControllerError(c, e); throw e; }
            byteControllerEnqueueChunkToQueue(c, clone, 0, byteLength);
          }
          function byteControllerEnqueueDetachedPullIntoToQueue(c, d) {
            if (d.bytesFilled > 0) byteControllerEnqueueClonedChunkToQueue(c, d.buffer, d.byteOffset, d.bytesFilled);
            byteControllerShiftPendingPullInto(c);
          }
          function byteControllerError(c, e) {
            const stream = c.stream;
            if (stream.state !== 'readable') return;
            byteControllerClearPendingPullIntos(c);
            resetQueue(c);
            byteControllerClearAlgorithms(c);
            readableStreamError(stream, e);
          }
          function byteControllerFillHeadPullIntoDescriptor(c, size, d) { d.bytesFilled += size; }
          function byteControllerFillPullIntoDescriptorFromQueue(c, d) {
            const maxBytesToCopy = Math.min(c.queueTotalSize, d.byteLength - d.bytesFilled);
            const maxBytesFilled = d.bytesFilled + maxBytesToCopy;
            let totalBytesToCopyRemaining = maxBytesToCopy;
            let ready = false;
            const remainderBytes = maxBytesFilled % d.elementSize;
            const maxAlignedBytes = maxBytesFilled - remainderBytes;
            if (maxAlignedBytes >= d.minimumFill) { totalBytesToCopyRemaining = maxAlignedBytes - d.bytesFilled; ready = true; }
            const queue = c.queue;
            while (totalBytesToCopyRemaining > 0) {
              const head = queue[0];
              const bytesToCopy = Math.min(totalBytesToCopyRemaining, head.byteLength);
              const destStart = d.byteOffset + d.bytesFilled;
              new Uint8Array(d.buffer).set(new Uint8Array(head.buffer, head.byteOffset, bytesToCopy), destStart);
              if (head.byteLength === bytesToCopy) queue.shift();
              else { head.byteOffset += bytesToCopy; head.byteLength -= bytesToCopy; }
              c.queueTotalSize -= bytesToCopy;
              byteControllerFillHeadPullIntoDescriptor(c, bytesToCopy, d);
              totalBytesToCopyRemaining -= bytesToCopy;
            }
            return ready;
          }
          function byteControllerFillReadRequestFromQueue(c, request) {
            const entry = c.queue.shift();
            c.queueTotalSize -= entry.byteLength;
            byteControllerHandleQueueDrain(c);
            request.chunk(new Uint8Array(entry.buffer, entry.byteOffset, entry.byteLength));
          }
          function byteControllerHandleQueueDrain(c) {
            if (c.queueTotalSize === 0 && c.closeRequested) { byteControllerClearAlgorithms(c); readableStreamClose(c.stream); }
            else byteControllerCallPullIfNeeded(c);
          }
          function byteControllerInvalidateBYOBRequest(c) {
            if (c.byobRequest === null) return;
            const r = $.get(c.byobRequest);
            r.controller = undefined;
            r.view = null;
            c.byobRequest = null;
          }
          function byteControllerProcessPullIntoDescriptorsUsingQueue(c) {
            const filled = [];
            while (c.pendingPullIntos.length > 0) {
              if (c.queueTotalSize === 0) break;
              const d = c.pendingPullIntos[0];
              if (byteControllerFillPullIntoDescriptorFromQueue(c, d)) { byteControllerShiftPendingPullInto(c); filled.push(d); }
            }
            return filled;
          }
          function byteControllerProcessReadRequestsUsingQueue(c) {
            const reader = c.stream.reader;
            while (reader.readRequests.length > 0) {
              if (c.queueTotalSize === 0) return;
              byteControllerFillReadRequestFromQueue(c, reader.readRequests.shift());
            }
          }
          function byteControllerPullInto(c, view, min, request) {
            const stream = c.stream;
            const elementSize = elementSizeOf(view);
            const ctor = viewCtorOf(view);
            const minimumFill = min * elementSize;
            const byteOffset = view.byteOffset, byteLength = view.byteLength;
            let buffer;
            try { buffer = transfer(view.buffer); } catch (e) { request.error(e); return; }
            const d = { buffer, bufferByteLength: buffer.byteLength, byteOffset, byteLength, bytesFilled: 0, minimumFill, elementSize,
              viewConstructor: ctor, readerType: 'byob' };
            if (c.pendingPullIntos.length > 0) { c.pendingPullIntos.push(d); addReadIntoRequest(stream, request); return; }
            if (stream.state === 'closed') { request.close(new ctor(d.buffer, d.byteOffset, 0)); return; }
            if (c.queueTotalSize > 0) {
              if (byteControllerFillPullIntoDescriptorFromQueue(c, d)) {
                const filledView = byteControllerConvertPullIntoDescriptor(d);
                byteControllerHandleQueueDrain(c);
                request.chunk(filledView);
                return;
              }
              if (c.closeRequested) {
                const e = new TypeError('Insufficient bytes to fill elements in the given buffer');
                byteControllerError(c, e);
                request.error(e);
                return;
              }
            }
            c.pendingPullIntos.push(d);
            addReadIntoRequest(stream, request);
            byteControllerCallPullIfNeeded(c);
          }
          function byteControllerRespond(c, bytesWritten) {
            const first = c.pendingPullIntos[0];
            const state = c.stream.state;
            if (state === 'closed') { if (bytesWritten !== 0) throw new TypeError('bytesWritten must be 0 when calling respond() on a closed stream'); }
            else {
              if (bytesWritten === 0) throw new TypeError('bytesWritten must be greater than 0 when calling respond() on a readable stream');
              if (first.bytesFilled + bytesWritten > first.byteLength) throw new RangeError('bytesWritten out of range');
            }
            first.buffer = transfer(first.buffer);
            byteControllerRespondInternal(c, bytesWritten);
          }
          function byteControllerRespondInClosedState(c, first) {
            if (first.readerType === 'none') byteControllerShiftPendingPullInto(c);
            const stream = c.stream;
            if (hasBYOBReader(stream)) {
              const filled = [];
              while (filled.length < numReadIntoRequests(stream)) filled.push(byteControllerShiftPendingPullInto(c));
              for (const d of filled) byteControllerCommitPullIntoDescriptor(stream, d);
            }
          }
          function byteControllerRespondInReadableState(c, bytesWritten, d) {
            byteControllerFillHeadPullIntoDescriptor(c, bytesWritten, d);
            if (d.readerType === 'none') {
              byteControllerEnqueueDetachedPullIntoToQueue(c, d);
              for (const f of byteControllerProcessPullIntoDescriptorsUsingQueue(c)) byteControllerCommitPullIntoDescriptor(c.stream, f);
              return;
            }
            if (d.bytesFilled < d.minimumFill) return;
            byteControllerShiftPendingPullInto(c);
            const remainderSize = d.bytesFilled % d.elementSize;
            if (remainderSize > 0) {
              const end = d.byteOffset + d.bytesFilled;
              byteControllerEnqueueClonedChunkToQueue(c, d.buffer, end - remainderSize, remainderSize);
            }
            d.bytesFilled -= remainderSize;
            const filled = byteControllerProcessPullIntoDescriptorsUsingQueue(c);
            byteControllerCommitPullIntoDescriptor(c.stream, d);
            for (const f of filled) byteControllerCommitPullIntoDescriptor(c.stream, f);
          }
          function byteControllerRespondInternal(c, bytesWritten) {
            const first = c.pendingPullIntos[0];
            byteControllerInvalidateBYOBRequest(c);
            if (c.stream.state === 'closed') byteControllerRespondInClosedState(c, first);
            else byteControllerRespondInReadableState(c, bytesWritten, first);
            byteControllerCallPullIfNeeded(c);
          }
          function byteControllerRespondWithNewView(c, view) {
            const first = c.pendingPullIntos[0];
            const state = c.stream.state;
            if (state === 'closed') { if (view.byteLength !== 0) throw new TypeError("The view's length must be 0 when calling respondWithNewView() on a closed stream"); }
            else if (view.byteLength === 0) throw new TypeError("The view's length must be greater than 0 when calling respondWithNewView() on a readable stream");
            if (first.byteOffset + first.bytesFilled !== view.byteOffset) throw new RangeError('The region specified by view does not match byobRequest');
            if (first.bufferByteLength !== view.buffer.byteLength) throw new RangeError('The buffer of view has different capacity than byobRequest');
            if (first.bytesFilled + view.byteLength > first.byteLength) throw new RangeError('The region specified by view is larger than byobRequest');
            const viewByteLength = view.byteLength;
            first.buffer = transfer(view.buffer);
            byteControllerRespondInternal(c, viewByteLength);
          }
          function byteControllerShiftPendingPullInto(c) { return c.pendingPullIntos.shift(); }

          // Tee
          function readableStreamTee(stream) {
            const bytes = stream.controller.type === 'byte';
            const reader = acquireDefaultReader(stream);
            let reading = false, readAgain = false, canceled1 = false, canceled2 = false, reason1, reason2, branch1, branch2;
            const cancelPromise = deferred();
            const enqueue = (branch, chunk) => {
              if (bytes) byteControllerEnqueue(branch.controller, chunk);
              else defaultControllerEnqueue(branch.controller, chunk);
            };
            const close = (branch) => {
              if (bytes) {
                byteControllerClose(branch.controller);
                if (branch.controller.pendingPullIntos.length > 0) byteControllerRespond(branch.controller, 0);
              } else defaultControllerClose(branch.controller);
            };
            const error = (branch, e) => { if (bytes) byteControllerError(branch.controller, e); else defaultControllerError(branch.controller, e); };
            const pullAlgorithm = () => {
              if (reading) { readAgain = true; return resolved(undefined); }
              reading = true;
              defaultReaderRead(reader, {
                chunk: (chunk) => queueMicrotask(() => {
                  readAgain = false;
                  let chunk1 = chunk, chunk2 = chunk;
                  if (bytes && !canceled1 && !canceled2) chunk2 = new Uint8Array(chunk);
                  try {
                    if (!canceled1) enqueue(branch1, chunk1);
                    if (!canceled2) enqueue(branch2, chunk2);
                  } catch (e) {
                    error(branch1, e); error(branch2, e);
                    cancelPromise.resolve(readableStreamCancel(stream, e));
                  }
                  reading = false;
                  if (readAgain) pullAlgorithm();
                }),
                close: () => {
                  reading = false;
                  if (!canceled1) close(branch1);
                  if (!canceled2) close(branch2);
                  if (!canceled1 || !canceled2) cancelPromise.resolve(undefined);
                },
                error: () => { reading = false; },
              });
              return resolved(undefined);
            };
            const cancel1 = (reason) => {
              canceled1 = true; reason1 = reason;
              if (canceled2) cancelPromise.resolve(readableStreamCancel(stream, [reason1, reason2]));
              return cancelPromise.promise;
            };
            const cancel2 = (reason) => {
              canceled2 = true; reason2 = reason;
              if (canceled1) cancelPromise.resolve(readableStreamCancel(stream, [reason1, reason2]));
              return cancelPromise.promise;
            };
            const start = () => undefined;
            if (bytes) {
              branch1 = createReadableByteStream(start, pullAlgorithm, cancel1);
              branch2 = createReadableByteStream(start, pullAlgorithm, cancel2);
            } else {
              branch1 = createReadableStream(start, pullAlgorithm, cancel1);
              branch2 = createReadableStream(start, pullAlgorithm, cancel2);
            }
            reader.closed.promise.then(undefined, (r) => {
              error(branch1, r); error(branch2, r);
              if (!canceled1 || !canceled2) cancelPromise.resolve(undefined);
            });
            return [branch1, branch2];
          }

          // Piping
          function readableStreamPipeTo(source, dest, preventClose, preventAbort, preventCancel, signal) {
            const reader = acquireDefaultReader(source);
            const writer = acquireDefaultWriter(dest);
            source.disturbed = true;
            let shuttingDown = false;
            let currentWrite = resolved(undefined);
            const result = deferred();
            let abortAlgorithm;
            if (signal !== undefined) {
              abortAlgorithm = () => {
                const error = signal.reason;
                const actions = [];
                if (!preventAbort) actions.push(() => dest.state === 'writable' ? writableStreamAbort(dest, error) : resolved(undefined));
                if (!preventCancel) actions.push(() => source.state === 'readable' ? readableStreamCancel(source, error) : resolved(undefined));
                shutdownWithAnAction(() => Promise.all(actions.map((a) => a())), true, error);
              };
              if (signal.aborted) { abortAlgorithm(); return result.promise; }
              signal.addEventListener('abort', abortAlgorithm);
            }
            function pipeStep() {
              if (shuttingDown) return resolved(true);
              return writer.ready.promise.then(() => new Promise((resolveRead, rejectRead) => {
                defaultReaderRead(reader, {
                  chunk: (chunk) => { currentWrite = writerWrite(writer, chunk).then(undefined, () => {}); resolveRead(false); },
                  close: () => resolveRead(true),
                  error: rejectRead,
                });
              }));
            }
            function pipeLoop() {
              return new Promise((resolveLoop, rejectLoop) => {
                const next = (done) => { if (done) resolveLoop(); else pipeStep().then(next, rejectLoop); };
                next(false);
              });
            }
            function waitForWritesToFinish() {
              const old = currentWrite;
              return currentWrite.then(() => old !== currentWrite ? waitForWritesToFinish() : undefined);
            }
            function isOrBecomesErrored(stream, promise, action) {
              if (stream.state === 'errored') action(stream.storedError); else promise.then(undefined, action);
            }
            function isOrBecomesClosed(stream, promise, action) {
              if (stream.state === 'closed') action(); else promise.then(action, () => {});
            }
            function shutdownWithAnAction(action, originalIsError, originalError) {
              if (shuttingDown) return;
              shuttingDown = true;
              const rest = () => action().then(() => finalize(originalIsError, originalError), (e) => finalize(true, e));
              if (dest.state === 'writable' && !writableStreamCloseQueuedOrInFlight(dest)) waitForWritesToFinish().then(rest);
              else rest();
            }
            function shutdown(isError, error) {
              if (shuttingDown) return;
              shuttingDown = true;
              if (dest.state === 'writable' && !writableStreamCloseQueuedOrInFlight(dest)) waitForWritesToFinish().then(() => finalize(isError, error));
              else finalize(isError, error);
            }
            function finalize(isError, error) {
              writerRelease(writer);
              defaultReaderRelease(reader);
              if (signal !== undefined) signal.removeEventListener('abort', abortAlgorithm);
              if (isError) result.reject(error); else result.resolve(undefined);
            }
            isOrBecomesErrored(source, reader.closed.promise, (e) => {
              if (!preventAbort) shutdownWithAnAction(() => writableStreamAbort(dest, e), true, e); else shutdown(true, e);
            });
            isOrBecomesErrored(dest, writer.closed.promise, (e) => {
              if (!preventCancel) shutdownWithAnAction(() => readableStreamCancel(source, e), true, e); else shutdown(true, e);
            });
            isOrBecomesClosed(source, reader.closed.promise, () => {
              if (!preventClose) shutdownWithAnAction(() => writerCloseWithErrorPropagation(writer)); else shutdown();
            });
            if (writableStreamCloseQueuedOrInFlight(dest) || dest.state === 'closed') {
              const destClosed = new TypeError('the destination writable stream closed before all data could be piped to it');
              if (!preventCancel) shutdownWithAnAction(() => readableStreamCancel(source, destClosed), true, destClosed);
              else shutdown(true, destClosed);
            }
            handled(pipeLoop());
            return result.promise;
          }

          // Async iteration
          let AsyncIteratorPrototype = Object.prototype;
          try { AsyncIteratorPrototype = Object.getPrototypeOf(Object.getPrototypeOf((async function* () {}).prototype)); } catch (e) { }
          const ReadableStreamAsyncIteratorPrototype = Object.create(AsyncIteratorPrototype);
          function It(api) {
            const it = $.get(api);
            if (!it || it.kind !== 'iterator') throw new TypeError('Illegal invocation');
            return it;
          }
          function iteratorNextSteps(it) {
            if (it.finished) return resolved({ value: undefined, done: true });
            const reader = it.reader;
            if (reader.stream === undefined) return rejected(new TypeError('The iterator\'s reader has been released'));
            const d = deferred();
            defaultReaderRead(reader, {
              chunk: (value) => d.resolve({ value, done: false }),
              close: () => { defaultReaderRelease(reader); it.finished = true; d.resolve({ value: undefined, done: true }); },
              error: (e) => { defaultReaderRelease(reader); it.finished = true; d.reject(e); },
            });
            return d.promise;
          }
          function iteratorReturnSteps(it, value) {
            if (it.finished) return resolved({ value, done: true });
            it.finished = true;
            const reader = it.reader;
            if (reader.stream === undefined) return resolved({ value, done: true });
            if (!it.preventCancel) {
              const result = readerGenericCancel(reader, value);
              defaultReaderRelease(reader);
              return result.then(() => ({ value, done: true }));
            }
            defaultReaderRelease(reader);
            return resolved({ value, done: true });
          }
          Object.defineProperties(ReadableStreamAsyncIteratorPrototype, {
            next: { value: function next() {
              let it;
              try { it = It(this); } catch (e) { return rejected(e); }
              const steps = () => iteratorNextSteps(it);
              const p = it.ongoing ? it.ongoing.then(steps, steps) : steps();
              it.ongoing = p;
              const clear = () => { if (it.ongoing === p) it.ongoing = undefined; };
              p.then(clear, clear);
              return p;
            }, writable: true, configurable: true },
            return: { value: function (value = undefined) {
              let it;
              try { it = It(this); } catch (e) { return rejected(e); }
              const steps = () => iteratorReturnSteps(it, value);
              return it.ongoing ? it.ongoing.then(steps, steps) : steps();
            }, writable: true, configurable: true },
            [Symbol.toStringTag]: { value: 'ReadableStream AsyncIterator', configurable: true },
          });

          // ReadableStream.from
          function readableStreamFromIterable(asyncIterable) {
            let iterator, nextMethod;
            const asyncMethod = asyncIterable === undefined || asyncIterable === null ? undefined : asyncIterable[Symbol.asyncIterator];
            if (asyncMethod !== undefined && asyncMethod !== null) {
              if (typeof asyncMethod !== 'function') throw new TypeError("Failed to execute 'from' on 'ReadableStream': @@asyncIterator is not a function.");
              iterator = asyncMethod.call(asyncIterable);
              if (!isObject(iterator)) throw new TypeError("Failed to execute 'from' on 'ReadableStream': the iterator is not an object.");
              nextMethod = iterator.next;
            } else {
              const syncMethod = asyncIterable === undefined || asyncIterable === null ? undefined : asyncIterable[Symbol.iterator];
              if (typeof syncMethod !== 'function') throw new TypeError("Failed to execute 'from' on 'ReadableStream': The provided value is not an async iterable.");
              const syncIterator = syncMethod.call(asyncIterable);
              if (!isObject(syncIterator)) throw new TypeError("Failed to execute 'from' on 'ReadableStream': the iterator is not an object.");
              const syncNext = syncIterator.next;
              iterator = {
                next() {
                  const r = syncNext.call(syncIterator);
                  if (!isObject(r)) throw new TypeError('The iterator result is not an object.');
                  const done = !!r.done;
                  return resolved(r.value).then((value) => ({ value, done }));
                },
                return(reason) {
                  const ret = syncIterator.return;
                  if (ret === undefined || ret === null) return resolved({ value: reason, done: true });
                  const r = ret.call(syncIterator, reason);
                  if (!isObject(r)) throw new TypeError('The iterator result is not an object.');
                  return resolved(r.value).then((value) => ({ value, done: true }));
                },
              };
              nextMethod = iterator.next;
            }
            let stream;
            const pull = () => {
              let nextResult;
              try { nextResult = Reflect.apply(nextMethod, iterator, []); } catch (e) { return rejected(e); }
              return resolved(nextResult).then((r) => {
                if (!isObject(r)) throw new TypeError('The promise returned by the iterator.next() method must fulfill with an object');
                if (r.done) defaultControllerClose(stream.controller);
                else defaultControllerEnqueue(stream.controller, r.value);
              });
            };
            const cancel = (reason) => {
              let returnMethod;
              try {
                returnMethod = iterator.return;
                if (returnMethod === undefined || returnMethod === null) return resolved(undefined);
                if (typeof returnMethod !== 'function') throw new TypeError('return is not a function');
              } catch (e) { return rejected(e); }
              let returnResult;
              try { returnResult = Reflect.apply(returnMethod, iterator, [reason]); } catch (e) { return rejected(e); }
              return resolved(returnResult).then((r) => {
                if (!isObject(r)) throw new TypeError('The promise returned by the iterator.return() method must fulfill with an object');
              });
            };
            stream = createReadableStream(() => undefined, pull, cancel, 0);
            return stream;
          }

          // ---- WritableStream -------------------------------------------------------------------------------------------------
          const closeSentinel = {};
          class WritableStream {
            constructor(underlyingSink = undefined, strategy = undefined) {
              const s = readStrategy(strategy);
              if (underlyingSink === undefined) underlyingSink = null;
              const sinkObject = underlyingSink;
              const sink = dict(underlyingSink, 'WritableStream');
              const abort = callback(sink.abort, 'abort');
              const close = callback(sink.close, 'close');
              const start = callback(sink.start, 'start');
              const type = sink.type;
              const write = callback(sink.write, 'write');
              if (type !== undefined) throw new RangeError("Failed to construct 'WritableStream': Invalid type is specified");
              const stream = initWritable(this);
              const size = extractSizeAlgorithm(s);
              const hwm = extractHighWaterMark(s, 1);
              const o = sinkObject;
              setUpWritableController(stream,
                start ? (c) => Reflect.apply(start, o, [c]) : () => undefined,
                write ? (chunk) => promiseCall(write, o, [chunk, stream.controller.api]) : () => resolved(undefined),
                close ? () => promiseCall(close, o, []) : () => resolved(undefined),
                abort ? (reason) => promiseCall(abort, o, [reason]) : () => resolved(undefined),
                hwm, size);
            }
            get locked() { return W(this, 'locked').writer !== undefined; }
            abort(reason = undefined) {
              let stream;
              try { stream = W(this, 'abort'); } catch (e) { return rejected(e); }
              if (stream.writer !== undefined) return rejected(new TypeError("Failed to execute 'abort' on 'WritableStream': Cannot abort a locked stream"));
              return writableStreamAbort(stream, reason);
            }
            close() {
              let stream;
              try { stream = W(this, 'close'); } catch (e) { return rejected(e); }
              if (stream.writer !== undefined) return rejected(new TypeError("Failed to execute 'close' on 'WritableStream': Cannot close a locked stream"));
              if (writableStreamCloseQueuedOrInFlight(stream)) return rejected(new TypeError("Failed to execute 'close' on 'WritableStream': Cannot close an already-closing stream"));
              return writableStreamClose(stream);
            }
            getWriter() { return acquireDefaultWriter(W(this, 'getWriter')).api; }
          }
          function W(api, what) {
            const r = $.get(api);
            if (!r || r.kind !== 'writable') throw new TypeError(`Failed to execute '${what}' on 'WritableStream': Illegal invocation`);
            return r;
          }
          function initWritable(api) {
            const stream = { kind: 'writable', api, state: 'writable', storedError: undefined, writer: undefined, controller: undefined,
              inFlightWriteRequest: undefined, closeRequest: undefined, inFlightCloseRequest: undefined, pendingAbortRequest: undefined,
              writeRequests: [], backpressure: false };
            $.set(api, stream);
            return stream;
          }
          function createWritableStream(start, write, close, abort, hwm = 1, size = () => 1) {
            const api = Object.create(WritableStream.prototype);
            const stream = initWritable(api);
            setUpWritableController(stream, start, write, close, abort, hwm, size);
            return stream;
          }
          function writableStreamAbort(stream, reason) {
            if (stream.state === 'closed' || stream.state === 'errored') return resolved(undefined);
            stream.controller.abortController.abort(reason);
            const state = stream.state;
            if (state === 'closed' || state === 'errored') return resolved(undefined);
            if (stream.pendingAbortRequest !== undefined) return stream.pendingAbortRequest.d.promise;
            let wasAlreadyErroring = false;
            if (state === 'erroring') { wasAlreadyErroring = true; reason = undefined; }
            const d = deferred();
            stream.pendingAbortRequest = { d, reason, wasAlreadyErroring };
            if (!wasAlreadyErroring) writableStreamStartErroring(stream, reason);
            return d.promise;
          }
          function writableStreamClose(stream) {
            const state = stream.state;
            if (state === 'closed' || state === 'errored') return rejected(new TypeError('The stream is not in the writable state and cannot be closed'));
            const d = deferred();
            stream.closeRequest = d;
            const writer = stream.writer;
            if (writer !== undefined && stream.backpressure && state === 'writable') writer.ready.resolve(undefined);
            writableControllerClose(stream.controller);
            return d.promise;
          }
          function writableStreamAddWriteRequest(stream) {
            const d = deferred();
            stream.writeRequests.push(d);
            return d.promise;
          }
          function writableStreamCloseQueuedOrInFlight(stream) { return stream.closeRequest !== undefined || stream.inFlightCloseRequest !== undefined; }
          function writableStreamDealWithRejection(stream, error) {
            if (stream.state === 'writable') { writableStreamStartErroring(stream, error); return; }
            writableStreamFinishErroring(stream);
          }
          function writableStreamFinishErroring(stream) {
            stream.state = 'errored';
            stream.controller.errorSteps();
            const storedError = stream.storedError;
            for (const request of stream.writeRequests) request.reject(storedError);
            stream.writeRequests = [];
            if (stream.pendingAbortRequest === undefined) { writableStreamRejectCloseAndClosedPromiseIfNeeded(stream); return; }
            const abortRequest = stream.pendingAbortRequest;
            stream.pendingAbortRequest = undefined;
            if (abortRequest.wasAlreadyErroring) {
              abortRequest.d.reject(storedError);
              writableStreamRejectCloseAndClosedPromiseIfNeeded(stream);
              return;
            }
            stream.controller.abortSteps(abortRequest.reason).then(() => {
              abortRequest.d.resolve(undefined);
              writableStreamRejectCloseAndClosedPromiseIfNeeded(stream);
            }, (reason) => {
              abortRequest.d.reject(reason);
              writableStreamRejectCloseAndClosedPromiseIfNeeded(stream);
            });
          }
          function writableStreamFinishInFlightClose(stream) {
            stream.inFlightCloseRequest.resolve(undefined);
            stream.inFlightCloseRequest = undefined;
            if (stream.state === 'erroring') {
              stream.storedError = undefined;
              if (stream.pendingAbortRequest !== undefined) { stream.pendingAbortRequest.d.resolve(undefined); stream.pendingAbortRequest = undefined; }
            }
            stream.state = 'closed';
            if (stream.writer !== undefined) stream.writer.closed.resolve(undefined);
          }
          function writableStreamFinishInFlightCloseWithError(stream, error) {
            stream.inFlightCloseRequest.reject(error);
            stream.inFlightCloseRequest = undefined;
            if (stream.pendingAbortRequest !== undefined) { stream.pendingAbortRequest.d.reject(error); stream.pendingAbortRequest = undefined; }
            writableStreamDealWithRejection(stream, error);
          }
          function writableStreamFinishInFlightWrite(stream) { stream.inFlightWriteRequest.resolve(undefined); stream.inFlightWriteRequest = undefined; }
          function writableStreamFinishInFlightWriteWithError(stream, error) {
            stream.inFlightWriteRequest.reject(error);
            stream.inFlightWriteRequest = undefined;
            writableStreamDealWithRejection(stream, error);
          }
          function writableStreamHasOperationMarkedInFlight(stream) { return stream.inFlightWriteRequest !== undefined || stream.inFlightCloseRequest !== undefined; }
          function writableStreamRejectCloseAndClosedPromiseIfNeeded(stream) {
            if (stream.closeRequest !== undefined) { stream.closeRequest.reject(stream.storedError); stream.closeRequest = undefined; }
            const writer = stream.writer;
            if (writer !== undefined) { writer.closed.reject(stream.storedError); handled(writer.closed.promise); }
          }
          function writableStreamStartErroring(stream, reason) {
            const c = stream.controller;
            stream.state = 'erroring';
            stream.storedError = reason;
            const writer = stream.writer;
            if (writer !== undefined) writerEnsureReadyPromiseRejected(writer, reason);
            if (!writableStreamHasOperationMarkedInFlight(stream) && c.started) writableStreamFinishErroring(stream);
          }
          function writableStreamUpdateBackpressure(stream, backpressure) {
            const writer = stream.writer;
            if (writer !== undefined && backpressure !== stream.backpressure) {
              if (backpressure) writer.ready = deferred();
              else writer.ready.resolve(undefined);
            }
            stream.backpressure = backpressure;
          }

          // WritableStreamDefaultWriter
          function Wr(api, what) {
            const r = $.get(api);
            if (!r || r.kind !== 'writer') throw new TypeError(`Failed to execute '${what}' on 'WritableStreamDefaultWriter': Illegal invocation`);
            return r;
          }
          class WritableStreamDefaultWriter {
            constructor(stream) {
              const r = $.get(stream);
              if (!r || r.kind !== 'writable') throw new TypeError("Failed to construct 'WritableStreamDefaultWriter': parameter 1 is not of type 'WritableStream'.");
              setUpDefaultWriter(this, r);
            }
            get closed() { try { return Wr(this, 'closed').closed.promise; } catch (e) { return rejected(e); } }
            get desiredSize() {
              const writer = Wr(this, 'desiredSize');
              if (writer.stream === undefined) throw new TypeError("Failed to read the 'desiredSize' property from 'WritableStreamDefaultWriter': This writer has been released");
              return writerGetDesiredSize(writer);
            }
            get ready() { try { return Wr(this, 'ready').ready.promise; } catch (e) { return rejected(e); } }
            abort(reason = undefined) {
              let writer;
              try { writer = Wr(this, 'abort'); } catch (e) { return rejected(e); }
              if (writer.stream === undefined) return rejected(new TypeError("Failed to execute 'abort' on 'WritableStreamDefaultWriter': This writer has been released"));
              return writableStreamAbort(writer.stream, reason);
            }
            close() {
              let writer;
              try { writer = Wr(this, 'close'); } catch (e) { return rejected(e); }
              const stream = writer.stream;
              if (stream === undefined) return rejected(new TypeError("Failed to execute 'close' on 'WritableStreamDefaultWriter': This writer has been released"));
              if (writableStreamCloseQueuedOrInFlight(stream)) return rejected(new TypeError("Failed to execute 'close' on 'WritableStreamDefaultWriter': Cannot close an already-closing stream"));
              return writableStreamClose(stream);
            }
            releaseLock() {
              const writer = Wr(this, 'releaseLock');
              if (writer.stream === undefined) return;
              writerRelease(writer);
            }
            write(chunk = undefined) {
              let writer;
              try { writer = Wr(this, 'write'); } catch (e) { return rejected(e); }
              if (writer.stream === undefined) return rejected(new TypeError("Failed to execute 'write' on 'WritableStreamDefaultWriter': This writer has been released"));
              return writerWrite(writer, chunk);
            }
          }
          function setUpDefaultWriter(api, stream) {
            if (stream.writer !== undefined) throw new TypeError("Failed to construct 'WritableStreamDefaultWriter': WritableStream is locked");
            const writer = { kind: 'writer', api, stream, ready: undefined, closed: undefined };
            $.set(api, writer);
            stream.writer = writer;
            const state = stream.state;
            if (state === 'writable') {
              writer.ready = !writableStreamCloseQueuedOrInFlight(stream) && stream.backpressure ? deferred() : resolvedDeferred(undefined);
              writer.closed = deferred();
            } else if (state === 'erroring') {
              writer.ready = rejectedDeferred(stream.storedError);
              writer.closed = deferred();
            } else if (state === 'closed') {
              writer.ready = resolvedDeferred(undefined);
              writer.closed = resolvedDeferred(undefined);
            } else {
              writer.ready = rejectedDeferred(stream.storedError);
              writer.closed = rejectedDeferred(stream.storedError);
            }
            return writer;
          }
          function acquireDefaultWriter(stream) { return setUpDefaultWriter(Object.create(WritableStreamDefaultWriter.prototype), stream); }
          function writerCloseWithErrorPropagation(writer) {
            const stream = writer.stream;
            const state = stream.state;
            if (writableStreamCloseQueuedOrInFlight(stream) || state === 'closed') return resolved(undefined);
            if (state === 'errored') return rejected(stream.storedError);
            return writableStreamClose(stream);
          }
          function writerEnsureClosedPromiseRejected(writer, error) {
            if (writer.closed.state === 'pending') writer.closed.reject(error); else writer.closed = rejectedDeferred(error);
            handled(writer.closed.promise);
          }
          function writerEnsureReadyPromiseRejected(writer, error) {
            if (writer.ready.state === 'pending') writer.ready.reject(error); else writer.ready = rejectedDeferred(error);
            handled(writer.ready.promise);
          }
          function writerGetDesiredSize(writer) {
            const state = writer.stream.state;
            if (state === 'errored' || state === 'erroring') return null;
            if (state === 'closed') return 0;
            return writableControllerGetDesiredSize(writer.stream.controller);
          }
          function writerRelease(writer) {
            const releasedError = new TypeError('This writer has been released and cannot be used anymore');
            writerEnsureReadyPromiseRejected(writer, releasedError);
            writerEnsureClosedPromiseRejected(writer, releasedError);
            writer.stream.writer = undefined;
            writer.stream = undefined;
          }
          function writerWrite(writer, chunk) {
            const stream = writer.stream;
            const c = stream.controller;
            const chunkSize = writableControllerGetChunkSize(c, chunk);
            if (stream !== writer.stream) return rejected(new TypeError('This writer has been released'));
            const state = stream.state;
            if (state === 'errored') return rejected(stream.storedError);
            if (writableStreamCloseQueuedOrInFlight(stream) || state === 'closed') return rejected(new TypeError('The stream is closing or closed and cannot be written to'));
            if (state === 'erroring') return rejected(stream.storedError);
            const promise = writableStreamAddWriteRequest(stream);
            writableControllerWrite(c, chunk, chunkSize);
            return promise;
          }

          // WritableStreamDefaultController
          class WritableStreamDefaultController {
            constructor() { illegal(); }
            get signal() { return C(this, 'writable', 'WritableStreamDefaultController', 'signal').abortController.signal; }
            error(e = undefined) {
              const c = C(this, 'writable', 'WritableStreamDefaultController', 'error');
              if (c.stream.state !== 'writable') return;
              writableControllerError(c, e);
            }
          }
          function setUpWritableController(stream, start, write, close, abort, hwm, size) {
            const api = Object.create(WritableStreamDefaultController.prototype);
            const c = { kind: 'controller', type: 'writable', api, stream, queue: [], queueTotalSize: 0, started: false,
              abortController: AbortControllerClass ? new AbortControllerClass() : { signal: undefined, abort() {} },
              strategySizeAlgorithm: size, strategyHWM: hwm, writeAlgorithm: write, closeAlgorithm: close, abortAlgorithm: abort };
            $.set(api, c);
            c.abortSteps = (reason) => { const result = c.abortAlgorithm(reason); writableControllerClearAlgorithms(c); return result; };
            c.errorSteps = () => resetQueue(c);
            stream.controller = c;
            writableStreamUpdateBackpressure(stream, writableControllerGetBackpressure(c));
            const startResult = start(api);
            resolved(startResult).then(() => { c.started = true; writableControllerAdvanceQueueIfNeeded(c); },
              (r) => { c.started = true; writableStreamDealWithRejection(stream, r); });
          }
          function writableControllerAdvanceQueueIfNeeded(c) {
            const stream = c.stream;
            if (!c.started) return;
            if (stream.inFlightWriteRequest !== undefined) return;
            const state = stream.state;
            if (state === 'erroring') { writableStreamFinishErroring(stream); return; }
            if (c.queue.length === 0) return;
            const value = c.queue[0].value;
            if (value === closeSentinel) writableControllerProcessClose(c);
            else writableControllerProcessWrite(c, value);
          }
          function writableControllerClearAlgorithms(c) {
            c.writeAlgorithm = undefined; c.closeAlgorithm = undefined; c.abortAlgorithm = undefined; c.strategySizeAlgorithm = undefined;
          }
          function writableControllerClose(c) { enqueueValueWithSize(c, closeSentinel, 0); writableControllerAdvanceQueueIfNeeded(c); }
          function writableControllerError(c, error) { writableControllerClearAlgorithms(c); writableStreamStartErroring(c.stream, error); }
          function writableControllerErrorIfNeeded(c, error) { if (c.stream.state === 'writable') writableControllerError(c, error); }
          function writableControllerGetBackpressure(c) { return writableControllerGetDesiredSize(c) <= 0; }
          function writableControllerGetChunkSize(c, chunk) {
            if (c.strategySizeAlgorithm === undefined) return 1;
            try { return c.strategySizeAlgorithm(chunk); } catch (e) { writableControllerErrorIfNeeded(c, e); return 1; }
          }
          function writableControllerGetDesiredSize(c) { return c.strategyHWM - c.queueTotalSize; }
          function writableControllerProcessClose(c) {
            const stream = c.stream;
            stream.inFlightCloseRequest = stream.closeRequest;
            stream.closeRequest = undefined;
            dequeueValue(c);
            const sinkClosePromise = c.closeAlgorithm();
            writableControllerClearAlgorithms(c);
            sinkClosePromise.then(() => writableStreamFinishInFlightClose(stream), (reason) => writableStreamFinishInFlightCloseWithError(stream, reason));
          }
          function writableControllerProcessWrite(c, chunk) {
            const stream = c.stream;
            stream.inFlightWriteRequest = stream.writeRequests.shift();
            c.writeAlgorithm(chunk).then(() => {
              writableStreamFinishInFlightWrite(stream);
              const state = stream.state;
              dequeueValue(c);
              if (!writableStreamCloseQueuedOrInFlight(stream) && state === 'writable') writableStreamUpdateBackpressure(stream, writableControllerGetBackpressure(c));
              writableControllerAdvanceQueueIfNeeded(c);
            }, (reason) => {
              if (stream.state === 'writable') writableControllerClearAlgorithms(c);
              writableStreamFinishInFlightWriteWithError(stream, reason);
            });
          }
          function writableControllerWrite(c, chunk, chunkSize) {
            try { enqueueValueWithSize(c, chunk, chunkSize); } catch (e) { writableControllerErrorIfNeeded(c, e); return; }
            const stream = c.stream;
            if (!writableStreamCloseQueuedOrInFlight(stream) && stream.state === 'writable') writableStreamUpdateBackpressure(stream, writableControllerGetBackpressure(c));
            writableControllerAdvanceQueueIfNeeded(c);
          }

          // ---- TransformStream ------------------------------------------------------------------------------------------------
          class TransformStream {
            constructor(transformer = undefined, writableStrategy = undefined, readableStrategy = undefined) {
              const ws = readStrategy(writableStrategy);
              const rs = readStrategy(readableStrategy);
              if (transformer === undefined) transformer = null;
              const transformerObject = transformer;
              const t = dict(transformer, 'TransformStream');
              const cancel = callback(t.cancel, 'cancel');
              const flush = callback(t.flush, 'flush');
              const readableType = t.readableType;
              const start = callback(t.start, 'start');
              const transform = callback(t.transform, 'transform');
              const writableType = t.writableType;
              if (readableType !== undefined) throw new RangeError("Failed to construct 'TransformStream': Invalid readableType specified");
              if (writableType !== undefined) throw new RangeError("Failed to construct 'TransformStream': Invalid writableType specified");
              const readableHWM = extractHighWaterMark(rs, 0);
              const readableSize = extractSizeAlgorithm(rs);
              const writableHWM = extractHighWaterMark(ws, 1);
              const writableSize = extractSizeAlgorithm(ws);
              const startPromise = deferred();
              const stream = initTransform(this, startPromise.promise, writableHWM, writableSize, readableHWM, readableSize);
              const o = transformerObject;
              setUpTransformController(stream,
                transform ? (chunk) => promiseCall(transform, o, [chunk, stream.controller.api]) : undefined,
                flush ? () => promiseCall(flush, o, [stream.controller.api]) : () => resolved(undefined),
                cancel ? (reason) => promiseCall(cancel, o, [reason]) : () => resolved(undefined));
              if (start) {
                try { startPromise.resolve(Reflect.apply(start, o, [stream.controller.api])); } catch (e) { startPromise.reject(e); throw e; }
              } else startPromise.resolve(undefined);
            }
            get readable() { return T(this, 'readable').readable.api; }
            get writable() { return T(this, 'writable').writable.api; }
          }
          function T(api, what) {
            const r = $.get(api);
            if (!r || r.kind !== 'transform') throw new TypeError(`Failed to read the '${what}' property from 'TransformStream': Illegal invocation`);
            return r;
          }
          function initTransform(api, startPromise, writableHWM, writableSize, readableHWM, readableSize) {
            const stream = { kind: 'transform', api, readable: undefined, writable: undefined, backpressure: undefined,
              backpressureChangePromise: undefined, controller: undefined };
            $.set(api, stream);
            const start = () => startPromise;
            stream.writable = createWritableStream(start, (chunk) => transformSinkWrite(stream, chunk), () => transformSinkClose(stream),
              (reason) => transformSinkAbort(stream, reason), writableHWM, writableSize);
            stream.readable = createReadableStream(start, () => transformSourcePull(stream), (reason) => transformSourceCancel(stream, reason),
              readableHWM, readableSize);
            transformSetBackpressure(stream, true);
            return stream;
          }
          function transformError(stream, e) {
            defaultControllerError(stream.readable.controller, e);
            transformErrorWritableAndUnblockWrite(stream, e);
          }
          function transformErrorWritableAndUnblockWrite(stream, e) {
            transformControllerClearAlgorithms(stream.controller);
            writableControllerErrorIfNeeded(stream.writable.controller, e);
            transformUnblockWrite(stream);
          }
          function transformUnblockWrite(stream) { if (stream.backpressure) transformSetBackpressure(stream, false); }
          function transformSetBackpressure(stream, backpressure) {
            if (stream.backpressureChangePromise !== undefined) stream.backpressureChangePromise.resolve(undefined);
            stream.backpressureChangePromise = deferred();
            stream.backpressure = backpressure;
          }
          class TransformStreamDefaultController {
            constructor() { illegal(); }
            get desiredSize() {
              const c = C(this, 'transform', 'TransformStreamDefaultController', 'desiredSize');
              return defaultControllerGetDesiredSize(c.stream.readable.controller);
            }
            enqueue(chunk = undefined) { transformControllerEnqueue(C(this, 'transform', 'TransformStreamDefaultController', 'enqueue'), chunk); }
            error(reason = undefined) { transformError(C(this, 'transform', 'TransformStreamDefaultController', 'error').stream, reason); }
            terminate() { transformControllerTerminate(C(this, 'transform', 'TransformStreamDefaultController', 'terminate')); }
          }
          function setUpTransformController(stream, transform, flush, cancel) {
            const api = Object.create(TransformStreamDefaultController.prototype);
            const c = { kind: 'controller', type: 'transform', api, stream, transformAlgorithm: undefined, flushAlgorithm: flush,
              cancelAlgorithm: cancel, finishPromise: undefined };
            c.transformAlgorithm = transform || ((chunk) => {
              try { transformControllerEnqueue(c, chunk); return resolved(undefined); } catch (e) { return rejected(e); }
            });
            $.set(api, c);
            stream.controller = c;
          }
          function transformControllerClearAlgorithms(c) { c.transformAlgorithm = undefined; c.flushAlgorithm = undefined; c.cancelAlgorithm = undefined; }
          function transformControllerEnqueue(c, chunk) {
            const stream = c.stream;
            const rc = stream.readable.controller;
            if (!defaultControllerCanCloseOrEnqueue(rc)) throw new TypeError('Readable side is not in a state that permits enqueue');
            try { defaultControllerEnqueue(rc, chunk); } catch (e) { transformErrorWritableAndUnblockWrite(stream, e); throw stream.readable.storedError; }
            const backpressure = defaultControllerHasBackpressure(rc);
            if (backpressure !== stream.backpressure) transformSetBackpressure(stream, true);
          }
          function transformControllerPerformTransform(c, chunk) {
            return c.transformAlgorithm(chunk).then(undefined, (r) => { transformError(c.stream, r); throw r; });
          }
          function transformControllerTerminate(c) {
            const stream = c.stream;
            defaultControllerClose(stream.readable.controller);
            transformErrorWritableAndUnblockWrite(stream, new TypeError('TransformStream terminated'));
          }
          function transformSinkWrite(stream, chunk) {
            const c = stream.controller;
            if (stream.backpressure) {
              return stream.backpressureChangePromise.promise.then(() => {
                const writable = stream.writable;
                if (writable.state === 'erroring') throw writable.storedError;
                return transformControllerPerformTransform(c, chunk);
              });
            }
            return transformControllerPerformTransform(c, chunk);
          }
          function transformSinkAbort(stream, reason) {
            const c = stream.controller;
            if (c.finishPromise !== undefined) return c.finishPromise.promise;
            const readable = stream.readable;
            c.finishPromise = deferred();
            const cancelPromise = c.cancelAlgorithm(reason);
            transformControllerClearAlgorithms(c);
            cancelPromise.then(() => {
              if (readable.state === 'errored') c.finishPromise.reject(readable.storedError);
              else { defaultControllerError(readable.controller, reason); c.finishPromise.resolve(undefined); }
            }, (r) => { defaultControllerError(readable.controller, r); c.finishPromise.reject(r); });
            return c.finishPromise.promise;
          }
          function transformSinkClose(stream) {
            const c = stream.controller;
            if (c.finishPromise !== undefined) return c.finishPromise.promise;
            const readable = stream.readable;
            c.finishPromise = deferred();
            const flushPromise = c.flushAlgorithm();
            transformControllerClearAlgorithms(c);
            flushPromise.then(() => {
              if (readable.state === 'errored') c.finishPromise.reject(readable.storedError);
              else { defaultControllerClose(readable.controller); c.finishPromise.resolve(undefined); }
            }, (r) => { defaultControllerError(readable.controller, r); c.finishPromise.reject(r); });
            return c.finishPromise.promise;
          }
          function transformSourceCancel(stream, reason) {
            const c = stream.controller;
            if (c.finishPromise !== undefined) return c.finishPromise.promise;
            const writable = stream.writable;
            c.finishPromise = deferred();
            const cancelPromise = c.cancelAlgorithm(reason);
            transformControllerClearAlgorithms(c);
            cancelPromise.then(() => {
              if (writable.state === 'errored') c.finishPromise.reject(writable.storedError);
              else {
                writableControllerErrorIfNeeded(writable.controller, reason);
                transformUnblockWrite(stream);
                c.finishPromise.resolve(undefined);
              }
            }, (r) => {
              writableControllerErrorIfNeeded(writable.controller, r);
              transformUnblockWrite(stream);
              c.finishPromise.reject(r);
            });
            return c.finishPromise.promise;
          }
          function transformSourcePull(stream) {
            transformSetBackpressure(stream, false);
            return stream.backpressureChangePromise.promise;
          }
          // A TransformStream from algorithms, for the streams the platform makes (text and compression streams).
          function createTransformStream(proto, transform, flush) {
            const api = Object.create(proto);
            const startPromise = resolved(undefined);
            const stream = initTransform(api, startPromise, 1, () => 1, 0, () => 1);
            setUpTransformController(stream, (chunk) => {
              try { transform(chunk, (out) => transformControllerEnqueue(stream.controller, out)); return resolved(undefined); } catch (e) { return rejected(e); }
            }, () => {
              try { flush((out) => transformControllerEnqueue(stream.controller, out)); return resolved(undefined); } catch (e) { return rejected(e); }
            }, () => resolved(undefined));
            return stream;
          }

          // ---- Queuing strategies ---------------------------------------------------------------------------------------------
          const byteLengthSize = function size(chunk) { return chunk.byteLength; };
          const countSize = function size() { return 1; };
          function strategyInit(init, name) {
            if (!isObject(init)) throw new TypeError(`Failed to construct '${name}': 1 argument required, but only 0 present.`);
            if (init.highWaterMark === undefined) throw new TypeError(`Failed to construct '${name}': required member highWaterMark is undefined.`);
            return Number(init.highWaterMark);
          }
          class ByteLengthQueuingStrategy {
            constructor(init) { $.set(this, { kind: 'bytelength', highWaterMark: strategyInit(init, 'ByteLengthQueuingStrategy') }); }
            get highWaterMark() {
              const r = $.get(this);
              if (!r || r.kind !== 'bytelength') throw new TypeError('Illegal invocation');
              return r.highWaterMark;
            }
            get size() {
              const r = $.get(this);
              if (!r || r.kind !== 'bytelength') throw new TypeError('Illegal invocation');
              return byteLengthSize;
            }
          }
          class CountQueuingStrategy {
            constructor(init) { $.set(this, { kind: 'count', highWaterMark: strategyInit(init, 'CountQueuingStrategy') }); }
            get highWaterMark() {
              const r = $.get(this);
              if (!r || r.kind !== 'count') throw new TypeError('Illegal invocation');
              return r.highWaterMark;
            }
            get size() {
              const r = $.get(this);
              if (!r || r.kind !== 'count') throw new TypeError('Illegal invocation');
              return countSize;
            }
          }

          // ---- Compression Streams --------------------------------------------------------------------------------------------
          function compressionFormat(format, name) {
            format = String(format);
            if (format !== 'gzip' && format !== 'deflate' && format !== 'deflate-raw') throw new TypeError(`Failed to construct '${name}': Unsupported compression format: '${format}'`);
            return format;
          }
          function compressionChunk(chunk) {
            if (chunk instanceof ArrayBuffer) return new Uint8Array(chunk);
            if (typeof SharedArrayBuffer === 'function' && chunk instanceof SharedArrayBuffer) throw new TypeError('The chunk must not be a SharedArrayBuffer.');
            if (isView(chunk)) {
              if (typeof SharedArrayBuffer === 'function' && chunk.buffer instanceof SharedArrayBuffer) throw new TypeError('The chunk must not be a SharedArrayBuffer.');
              return new Uint8Array(chunk.buffer, chunk.byteOffset, chunk.byteLength);
            }
            throw new TypeError('The provided value is not of type \'(ArrayBuffer or ArrayBufferView)\'.');
          }
          function compressionTransform(proto, codec) {
            // A codec step gives [bytes, error]: the bytes are enqueued first, then the error (a TypeError) errors the stream.
            const out = (enqueue, [buffer, error]) => {
              if (buffer.byteLength > 0) enqueue(new Uint8Array(buffer));
              if (error !== undefined) throw new TypeError(error);
            };
            return createTransformStream(proto, (chunk, enqueue) => out(enqueue, codec.write(compressionChunk(chunk).slice())), (enqueue) => out(enqueue, codec.end()));
          }
          class CompressionStream {
            constructor(format) {
              const f = compressionFormat(format, 'CompressionStream');
              return compressionTransform(CompressionStream.prototype, native.compressor(f)).api;
            }
            get readable() { return T(this, 'readable').readable.api; }
            get writable() { return T(this, 'writable').writable.api; }
          }
          class DecompressionStream {
            constructor(format) {
              const f = compressionFormat(format, 'DecompressionStream');
              return compressionTransform(DecompressionStream.prototype, native.decompressor(f)).api;
            }
            get readable() { return T(this, 'readable').readable.api; }
            get writable() { return T(this, 'writable').writable.api; }
          }

          // ---- Transferable streams (cross-realm transform) -------------------------------------------------------------------
          let MessageChannelClass;
          function crossRealmError(port, error) {
            try { port.postMessage({ type: 'error', value: error }); }
            catch (e) { try { port.postMessage({ type: 'error', value: new DOMException(String(error), 'DataCloneError') }); } catch (e2) { } }
          }
          function packAndPostMessageHandlingError(port, type, value) {
            try { port.postMessage({ type, value }); return undefined; } catch (e) { crossRealmError(port, e); throw e; }
          }
          function setUpCrossRealmTransformReadable(port) {
            let stream;
            port.onmessage = (event) => {
              const data = event.data;
              if (!isObject(data)) return;
              const c = stream.controller;
              if (data.type === 'chunk') defaultControllerEnqueue(c, data.value);
              else if (data.type === 'close') { defaultControllerClose(c); port.close(); }
              else if (data.type === 'error') { defaultControllerError(c, data.value); port.close(); }
            };
            port.onmessageerror = (event) => {
              const error = new DOMException('The message could not be deserialized.', 'DataCloneError');
              crossRealmError(port, error);
              defaultControllerError(stream.controller, error);
              port.close();
            };
            const pull = () => { port.postMessage({ type: 'pull', value: undefined }); return resolved(undefined); };
            // The spec closes the port right after the last message; here the receiving end closes it once that message
            // arrived, since closing one end of a channel drops what is still on its way to the other.
            const cancel = (reason) => {
              try { packAndPostMessageHandlingError(port, 'error', reason); } catch (e) { port.close(); return rejected(e); }
              return resolved(undefined);
            };
            stream = createReadableStream(() => undefined, pull, cancel, 0);
            return stream;
          }
          function setUpCrossRealmTransformWritable(port) {
            let stream;
            let backpressurePromise = deferred();
            port.onmessage = (event) => {
              const data = event.data;
              if (!isObject(data)) return;
              if (data.type === 'pull') { if (backpressurePromise !== undefined) { backpressurePromise.resolve(undefined); backpressurePromise = undefined; } }
              else if (data.type === 'error') {
                writableControllerErrorIfNeeded(stream.controller, data.value);
                if (backpressurePromise !== undefined) { backpressurePromise.resolve(undefined); backpressurePromise = undefined; }
                port.close();
              }
            };
            port.onmessageerror = () => {
              const error = new DOMException('The message could not be deserialized.', 'DataCloneError');
              crossRealmError(port, error);
              writableControllerErrorIfNeeded(stream.controller, error);
              port.close();
            };
            const write = (chunk) => {
              if (backpressurePromise === undefined) backpressurePromise = resolvedDeferred(undefined);
              return backpressurePromise.promise.then(() => {
                backpressurePromise = deferred();
                try { packAndPostMessageHandlingError(port, 'chunk', chunk); } catch (e) { port.close(); throw e; }
              });
            };
            // The receiving end closes the port once the last message arrived (see the readable side).
            const close = () => { port.postMessage({ type: 'close', value: undefined }); return resolved(undefined); };
            const abort = (reason) => {
              try { packAndPostMessageHandlingError(port, 'error', reason); } catch (e) { port.close(); return rejected(e); }
              return resolved(undefined);
            };
            stream = createWritableStream(() => undefined, write, close, abort, 1, () => 1);
            return stream;
          }
          function transferReadable(stream) {
            if (isLocked(stream)) throw new DOMException('A ReadableStream could not be cloned because it was locked', 'DataCloneError');
            const channel = new MessageChannelClass();
            const writable = setUpCrossRealmTransformWritable(channel.port1);
            handled(readableStreamPipeTo(stream, writable, false, false, false, undefined));
            return channel.port2;
          }
          function transferWritable(stream) {
            if (stream.writer !== undefined) throw new DOMException('A WritableStream could not be cloned because it was locked', 'DataCloneError');
            const channel = new MessageChannelClass();
            const readable = setUpCrossRealmTransformReadable(channel.port1);
            handled(readableStreamPipeTo(readable, stream, false, false, false, undefined));
            return channel.port2;
          }

          for (const [K, name] of [[ReadableStream, 'ReadableStream'], [ReadableStreamDefaultReader, 'ReadableStreamDefaultReader'],
            [ReadableStreamBYOBReader, 'ReadableStreamBYOBReader'], [ReadableStreamDefaultController, 'ReadableStreamDefaultController'],
            [ReadableByteStreamController, 'ReadableByteStreamController'], [ReadableStreamBYOBRequest, 'ReadableStreamBYOBRequest'],
            [WritableStream, 'WritableStream'], [WritableStreamDefaultWriter, 'WritableStreamDefaultWriter'],
            [WritableStreamDefaultController, 'WritableStreamDefaultController'], [TransformStream, 'TransformStream'],
            [TransformStreamDefaultController, 'TransformStreamDefaultController'], [ByteLengthQueuingStrategy, 'ByteLengthQueuingStrategy'],
            [CountQueuingStrategy, 'CountQueuingStrategy'], [CompressionStream, 'CompressionStream'], [DecompressionStream, 'DecompressionStream']]) {
            tag(K, name);
            define(name, K);
          }

          // The operations the other bindings use.
          const record = (api, kind) => { const r = $.get(api); return r && r.kind === kind ? r : undefined; };
          return {
            isReadable: (x) => record(x, 'readable') !== undefined,
            isStreamObject: (x) => $.has(x),
            locked: (x) => isLocked(record(x, 'readable')),
            disturbed: (x) => record(x, 'readable').disturbed,
            // A byte stream over bytes the engine holds; pull runs once, on the first read.
            byteStream: (pull) => {
              let stream;
              stream = createReadableByteStream(() => undefined, () => promiseCall(pull, undefined, [stream.controller.api]), () => resolved(undefined));
              return stream.api;
            },
            tee: (x) => readableStreamTee(record(x, 'readable')).map((b) => b.api),
            // A stream's bytes, read to the end with a reader of its own; rejects on a chunk that is not a BufferSource.
            // onCancel, if given, receives a function that cancels the stream (an aborted fetch cancels its body).
            readAllBytes: (x, onCancel = undefined) => {
              const reader = acquireDefaultReader(record(x, 'readable'));
              if (onCancel) onCancel((reason) => { handled(readerGenericCancel(reader, reason)); });
              const chunks = [];
              return new Promise((resolve, reject) => {
                const step = () => defaultReaderRead(reader, {
                  chunk: (chunk) => {
                    if (!(chunk instanceof Uint8Array)) { reject(new TypeError('The stream chunk is not a Uint8Array.')); readerGenericCancel(reader, undefined); return; }
                    chunks.push(chunk.slice());
                    step();
                  },
                  close: () => resolve(chunks),
                  error: reject,
                });
                step();
              });
            },
            transformStream: (proto, transform, flush) => createTransformStream(proto, transform, flush).api,
            readableOf: (api, what) => T(api, what).readable.api,
            writableOf: (api, what) => T(api, what).writable.api,
            useMessageChannel: (MC) => { MessageChannelClass = MC; },
            // The kind of a stream that can be transferred (null for anything else); a DataCloneError when it is locked.
            transferKind: (x) => {
              const r = $.get(x);
              if (!r || !MessageChannelClass) return null;
              const locked = (what) => new DOMException(`A ${what} could not be cloned because it was locked`, 'DataCloneError');
              if (r.kind === 'readable') { if (isLocked(r)) throw locked('ReadableStream'); return 'readable'; }
              if (r.kind === 'writable') { if (r.writer !== undefined) throw locked('WritableStream'); return 'writable'; }
              if (r.kind === 'transform') {
                if (isLocked(r.readable) || r.writable.writer !== undefined) throw locked('TransformStream');
                return 'transform';
              }
              return null;
            },
            // Transfers a stream transferKind accepted; a TransformStream travels as its readable and its writable side.
            transfer: (x) => {
              const r = $.get(x);
              if (r.kind === 'readable') return { port: transferReadable(r) };
              if (r.kind === 'writable') return { port: transferWritable(r) };
              return { port: transferReadable(r.readable), writablePort: transferWritable(r.writable) };
            },
            receive: (kind, port, writablePort) => {
              port.start && port.start();
              if (kind === 'readable') return setUpCrossRealmTransformReadable(port).api;
              if (kind === 'transform') {
                writablePort.start && writablePort.start();
                const api = Object.create(TransformStream.prototype);
                $.set(api, { kind: 'transform', api, readable: setUpCrossRealmTransformReadable(port), writable: setUpCrossRealmTransformWritable(writablePort) });
                return api;
              }
              return setUpCrossRealmTransformWritable(port).api;
            },
          };
        })
        """;
}
