namespace ManagedWebEngine.Script.Bindings;

/// <summary>
/// The JavaScript API of WebAssembly in JavaScript, shared by both script engines (#1253, #1496): the <c>WebAssembly</c>
/// namespace, its interfaces (Module, Instance, Memory, Table, Global, Tag, Exception, CompileError, LinkError, RuntimeError),
/// the import object's reading and the promises of compile, instantiate and their streaming forms. The engine passes the
/// native operations over the host's WebAssembly engine (the <c>native</c> argument): it compiles, instantiates and converts
/// values (JS API, ToWebAssemblyValue and ToJSValue); contract objects cross as opaque handle objects. The script returns
/// { Module, Exception, Memory }, each wrapping a handle, for the structured clone and thrown exceptions.
/// </summary>
public static class WasmScript
{
    /// <summary>The script URL of this JavaScript; never a page position.</summary>
    public const string SourceUrl = "managedwebengine:wasm-bindings";

    /// <summary>The JavaScript: a function expression the engine calls with its native operations.</summary>
    public const string Source = """
        (function (native) {
          'use strict';
          const H = new WeakMap();        // wrapper -> native handle
          const W = new WeakMap();        // native handle -> wrapper (one wrapper per object)
          const B = new WeakMap();        // Memory -> its current ArrayBuffer
          const freeze = Object.freeze;
          const VALUE_TYPES = ['i32', 'i64', 'f32', 'f64', 'v128', 'externref', 'funcref', 'anyfunc', 'exnref'];
          const REF_TYPES = { anyfunc: 'funcref', funcref: 'funcref', externref: 'externref' };
          const REF_VALUE_TYPES = { ...REF_TYPES, exnref: 'exnref' };
          function hidden(target, name, value) {
            Object.defineProperty(target, name, { value, writable: true, configurable: true, enumerable: false });
          }
          function tag(Interface, name) {
            Object.defineProperty(Interface.prototype, Symbol.toStringTag, { value: name, configurable: true });
          }
          function handle(object, Interface) {
            const h = object !== null && typeof object === 'object' ? H.get(object) : undefined;
            if (h === undefined || !(object instanceof Interface)) throw new TypeError(`The argument is not a WebAssembly.${Interface.name}.`);
            return h;
          }
          // A wrapper and its handle: here for the interfaces, in C# for the structured clone and thrown exceptions.
          function bind(object, h) {
            H.set(object, h);
            native.bind(object, h);
          }
          function wrap(Interface, h) {
            let object = W.get(h);
            if (object === undefined) {
              object = Object.create(Interface.prototype);
              bind(object, h);
              W.set(h, object);
            }
            return object;
          }
          function constructing(target, name) {
            if (target === undefined) throw new TypeError(`Failed to construct 'WebAssembly.${name}': Please use the 'new' operator.`);
          }
          // A BufferSource as module bytes: a copy, so later changes of the buffer do not reach the compilation.
          function bytes(source) {
            if (source instanceof ArrayBuffer || (typeof SharedArrayBuffer === 'function' && source instanceof SharedArrayBuffer)) {
              return new Uint8Array(source.slice(0));
            }
            if (ArrayBuffer.isView(source)) {
              return new Uint8Array(source.buffer.slice(source.byteOffset, source.byteOffset + source.byteLength));
            }
            throw new TypeError('The argument must be an ArrayBuffer or an ArrayBuffer view (the module\'s bytes).');
          }
          // [EnforceRange] unsigned long.
          function u32(value, what) {
            const number = Number(value);
            if (!Number.isFinite(number)) throw new TypeError(`${what} must be a finite number.`);
            const integer = Math.trunc(number);
            if (integer < 0 || integer > 0xFFFFFFFF) throw new TypeError(`${what} is outside the range of an unsigned 32-bit integer.`);
            return integer;
          }
          function limits(descriptor, what) {
            if (descriptor === null || typeof descriptor !== 'object') throw new TypeError(`The ${what} descriptor must be an object.`);
            const initialValue = descriptor.initial, maximumValue = descriptor.maximum, minimumValue = descriptor.minimum;
            if (initialValue !== undefined && minimumValue !== undefined) throw new TypeError('Only one of initial and minimum may be given.');
            if (initialValue === undefined && minimumValue === undefined) throw new TypeError('The descriptor needs an initial size.');
            const initial = u32(initialValue !== undefined ? initialValue : minimumValue, 'initial');
            const maximum = maximumValue === undefined ? undefined : u32(maximumValue, 'maximum');
            if (maximum !== undefined && maximum < initial) throw new RangeError('The maximum is below the initial size.');
            return [initial, maximum];
          }
          function valueType(value) {
            const type = String(value);
            if (!VALUE_TYPES.includes(type)) throw new TypeError(`'${type}' is not a WebAssembly value type.`);
            return REF_VALUE_TYPES[type] || type;
          }

          class CompileError extends Error { constructor(message, options) { super(message, options); } }
          class LinkError extends Error { constructor(message, options) { super(message, options); } }
          class RuntimeError extends Error { constructor(message, options) { super(message, options); } }
          for (const [Interface, name] of [[CompileError, 'CompileError'], [LinkError, 'LinkError'], [RuntimeError, 'RuntimeError']]) {
            hidden(Interface.prototype, 'name', name);
          }
          native.errors(CompileError, LinkError, RuntimeError);

          class Module {
            constructor(source) {
              constructing(new.target, 'Module');
              const h = native.compile(bytes(source));
              bind(this, h);
              W.set(h, this);
            }
            static exports(module) {
              return native.moduleExports(handle(module, Module)).map(([name, kind]) => ({ name, kind }));
            }
            static imports(module) {
              return native.moduleImports(handle(module, Module)).map(([module_, name, kind]) => ({ module: module_, name, kind }));
            }
            static customSections(module, sectionName) {
              const h = handle(module, Module);
              if (sectionName === undefined) throw new TypeError('customSections needs a section name.');
              return native.customSections(h, String(sectionName));
            }
          }
          tag(Module, 'WebAssembly.Module');

          // The import object read in the module's import order (JS API, "read the imports"); LinkError for a value of the
          // wrong kind, TypeError for a missing module object.
          function readImports(h, importObject) {
            const imports = native.moduleImports(h);
            if (imports.length > 0 && (importObject === null || typeof importObject !== 'object')) {
              throw new TypeError('The module has imports, but no import object was given.');
            }
            return imports.map(([moduleName, name, kind]) => {
              const o = importObject[moduleName];
              if (o === null || (typeof o !== 'object' && typeof o !== 'function')) {
                throw new TypeError(`The import module '${moduleName}' is not an object.`);
              }
              const v = o[name];
              const what = `the import '${moduleName}.${name}'`;
              switch (kind) {
                case 'function':
                  if (typeof v !== 'function') throw new LinkError(`${what} must be a function.`);
                  return v;
                case 'global':
                  if (v instanceof Global) return H.get(v);
                  if (typeof v === 'number' || typeof v === 'bigint') return v;
                  throw new LinkError(`${what} must be a number, a BigInt or a WebAssembly.Global.`);
                case 'memory':
                  if (v instanceof Memory) return H.get(v);
                  throw new LinkError(`${what} must be a WebAssembly.Memory.`);
                case 'table':
                  if (v instanceof Table) return H.get(v);
                  throw new LinkError(`${what} must be a WebAssembly.Table.`);
                default:
                  if (v instanceof Tag) return H.get(v);
                  throw new LinkError(`${what} must be a WebAssembly.Tag.`);
              }
            });
          }
          function exportsObject(entries) {
            const exports = Object.create(null);
            for (const [name, kind, value] of entries) {
              exports[name] = kind === 'function' ? value
                : kind === 'memory' ? wrap(Memory, value)
                : kind === 'table' ? wrap(Table, value)
                : kind === 'global' ? wrap(Global, value)
                : wrap(Tag, value);
            }
            return Object.freeze(exports);
          }
          const E = new WeakMap();        // Instance -> its exports object
          function instantiate(module, resolved) {
            const h = native.instantiate(H.get(module), resolved);
            const instance = Object.create(Instance.prototype);
            native.bind(instance, h);
            E.set(instance, exportsObject(native.instanceExports(h)));
            return instance;
          }
          class Instance {
            constructor(module, importObject) {
              constructing(new.target, 'Instance');
              const h = native.instantiate(handle(module, Module), readImports(handle(module, Module), importObject));
              native.bind(this, h);
              E.set(this, exportsObject(native.instanceExports(h)));
            }
            get exports() {
              if (!E.has(this)) throw new TypeError('Illegal invocation');
              return E.get(this);
            }
          }
          tag(Instance, 'WebAssembly.Instance');

          function refresh(memory, always) {
            const h = handle(memory, Memory);
            const current = B.get(memory);
            const buffer = native.memoryBuffer(h, always ? undefined : current);
            if (buffer !== current) {
              // Detaching takes the old buffer's bytes away from it; the memory's own array stays as it is. A shared memory's
              // old SharedArrayBuffer stays as it is, and the new one is frozen (JS API, "refresh the memory buffer").
              if (native.memoryShared(h)) freeze(buffer);
              else if (current !== undefined && !current.detached) current.transfer(0);
              B.set(memory, buffer);
            }
            return buffer;
          }
          class Memory {
            constructor(descriptor) {
              constructing(new.target, 'Memory');
              const [initial, maximum] = limits(descriptor, 'memory');
              const shared = Boolean(descriptor.shared);
              if (shared && maximum === undefined) throw new TypeError('A shared memory needs a maximum.');
              const h = native.createMemory(initial, maximum, shared);
              bind(this, h);
              W.set(h, this);
            }
            // The ArrayBuffer over the memory's bytes; after the memory grew (here or in WebAssembly) the old one is detached.
            get buffer() { return refresh(this, false); }
            // Every grow, also by 0 pages, detaches the old buffer and gives a new one (JS API, "refresh the memory buffer").
            grow(delta) {
              const h = handle(this, Memory);
              const old = native.memoryGrow(h, u32(delta, 'delta'));
              refresh(this, true);
              return old;
            }
          }
          tag(Memory, 'WebAssembly.Memory');

          class Table {
            constructor(descriptor, value) {
              constructing(new.target, 'Table');
              if (descriptor === null || typeof descriptor !== 'object') throw new TypeError('The table descriptor must be an object.');
              const element = String(descriptor.element);
              if (!(element in REF_TYPES)) throw new TypeError(`'${element}' is not a table element type.`);
              const [initial, maximum] = limits(descriptor, 'table');
              const h = native.createTable(REF_TYPES[element], initial, maximum, value, arguments.length > 1);
              bind(this, h);
              W.set(h, this);
            }
            get length() { return native.tableLength(handle(this, Table)); }
            get(index) { return native.tableGet(handle(this, Table), u32(index, 'index')); }
            set(index, value) { native.tableSet(handle(this, Table), u32(index, 'index'), value, arguments.length > 1); }
            grow(delta, value) { return native.tableGrow(handle(this, Table), u32(delta, 'delta'), value, arguments.length > 1); }
          }
          tag(Table, 'WebAssembly.Table');

          class Global {
            constructor(descriptor, value) {
              constructing(new.target, 'Global');
              if (descriptor === null || typeof descriptor !== 'object') throw new TypeError('The global descriptor must be an object.');
              const mutable = Boolean(descriptor.mutable);
              const type = valueType(descriptor.value);
              const h = native.createGlobal(type, mutable, value, value !== undefined);
              bind(this, h);
              W.set(h, this);
            }
            get value() { return native.globalGet(handle(this, Global)); }
            set value(value) {
              if (arguments.length === 0) throw new TypeError('The setter needs a value.');
              native.globalSet(handle(this, Global), value);
            }
            valueOf() { return native.globalGet(handle(this, Global)); }
          }
          tag(Global, 'WebAssembly.Global');

          // Tags and exceptions are the engine's (exception handling): a Tag wraps an engine tag, an Exception the exception
          // WebAssembly code throws and catches, so both pass between JavaScript and WebAssembly as the same objects.
          class Tag {
            constructor(type) {
              constructing(new.target, 'Tag');
              if (type === null || typeof type !== 'object') throw new TypeError('The tag type must be an object.');
              const parameters = type.parameters;
              if (parameters === null || typeof parameters !== 'object' || typeof parameters[Symbol.iterator] !== 'function') {
                throw new TypeError('The tag type needs a sequence of parameters.');
              }
              const h = native.createTag(Array.from(parameters, valueType));
              bind(this, h);
              W.set(h, this);
            }
          }
          tag(Tag, 'WebAssembly.Tag');

          class Exception {
            constructor(exceptionTag, payload, options) {
              constructing(new.target, 'Exception');
              const t = handle(exceptionTag, Tag);
              if (payload === null || typeof payload !== 'object' || typeof payload[Symbol.iterator] !== 'function') {
                throw new TypeError('The payload must be a sequence.');
              }
              const h = native.createException(t, Array.from(payload));
              bind(this, h);
              W.set(h, this);
              if (options !== undefined && options !== null && Boolean(options.traceStack)) {
                hidden(this, 'stack', new Error().stack.replace(/^Error\n?/, ''));
              }
            }
            is(otherTag) {
              return native.exceptionTag(handle(this, Exception)) === handle(otherTag, Tag);
            }
            getArg(exceptionTag, index) {
              const h = handle(this, Exception);
              if (native.exceptionTag(h) !== handle(exceptionTag, Tag)) throw new TypeError('The exception does not have this tag.');
              const i = u32(index, 'index');
              if (i >= native.exceptionLength(h)) throw new RangeError('The index is outside the payload.');
              return native.exceptionArg(h, i);
            }
          }
          tag(Exception, 'WebAssembly.Exception');

          function compile(source) {
            return new Promise((resolve, reject) => {
              native.compileAsync(bytes(source), h => resolve(wrap(Module, h)), reject);
            });
          }
          // The module's imports are read at once; the instance is created in a task of its own (JS API).
          function instantiateLater(module, importObject) {
            const resolved = readImports(H.get(module), importObject);
            return new Promise((resolve, reject) => {
              setTimeout(() => {
                try { resolve(instantiate(module, resolved)); } catch (e) { reject(e); }
              }, 0);
            });
          }
          // compileStreaming's checks of the response (Wasm Web API): a Response, the application/wasm MIME type, an ok status.
          function responseBytes(source) {
            return Promise.resolve(source).then(response => {
              if (typeof Response !== 'function' || !(response instanceof Response)) {
                throw new TypeError('The argument is not a Response or a promise of one.');
              }
              const type = (response.headers.get('Content-Type') || '').split(';')[0].trim().toLowerCase();
              if (type !== 'application/wasm') {
                throw new TypeError(`Incorrect response MIME type '${type}'. Expected 'application/wasm'.`);
              }
              if (!response.ok) throw new TypeError(`The response status ${response.status} is not ok.`);
              if (response.bodyUsed) throw new TypeError('The response body was already used.');
              return response.arrayBuffer();
            });
          }

          const WebAssembly = {};
          Object.defineProperty(WebAssembly, Symbol.toStringTag, { value: 'WebAssembly', configurable: true });
          for (const [name, value] of Object.entries({
            validate(source) { return native.validate(bytes(source)); },
            compile(source) {
              try { return compile(source); } catch (e) { return Promise.reject(e); }
            },
            instantiate(source, importObject) {
              try {
                if (source instanceof Module) return instantiateLater(source, importObject);
                return compile(source).then(module => instantiateLater(module, importObject).then(instance => ({ module, instance })));
              } catch (e) {
                return Promise.reject(e);
              }
            },
            compileStreaming(source) { return responseBytes(source).then(compile); },
            instantiateStreaming(source, importObject) {
              return responseBytes(source).then(buffer => WebAssembly.instantiate(buffer, importObject));
            },
            Module, Instance, Memory, Table, Global, Tag, Exception, CompileError, LinkError, RuntimeError,
          })) hidden(WebAssembly, name, value);
          hidden(globalThis, 'WebAssembly', WebAssembly);
          return { Module: h => wrap(Module, h), Exception: h => wrap(Exception, h), Memory: h => wrap(Memory, h) };
        })
        """;
}
