namespace ManagedWebEngine.Script.Bindings;

/// <summary>
/// The AudioWorkletGlobalScope in JavaScript (#1511), shared by both script engines (contracts.md 9.102):
/// <c>registerProcessor</c> with the checks of Web Audio 1.32.1, <c>AudioWorkletProcessor</c> with its <c>port</c>,
/// <c>sampleRate</c>, <c>currentFrame</c> and <c>currentTime</c>. The engine calls it once per worklet realm with its native
/// operations (register, frame, rate, bind); bind hands the engine the two functions it calls on the rendering thread: one
/// that constructs a registered processor, one that runs its process().
/// </summary>
public static class AudioWorkletScript
{
    /// <summary>The script URL of this JavaScript; never a page position.</summary>
    public const string SourceUrl = "managedwebengine:audioworklet-bindings";

    /// <summary>
    /// The ports' MessageEvent in a worklet scope, which has no network interfaces (they define it elsewhere): a script the
    /// engine evaluates before the messaging bindings, which take the realm's MessageEvent when they are installed.
    /// </summary>
    public const string MessageEventSource = """
        (function (g) {
          'use strict';
          if (typeof g.MessageEvent === 'function') return;
          class MessageEvent extends Event {
            constructor(type, init = {}) {
              super(type, init);
              const fields = { data: init.data ?? null, origin: String(init.origin ?? ''), lastEventId: String(init.lastEventId ?? ''),
                source: init.source ?? null, ports: Object.freeze([...(init.ports ?? [])]) };
              for (const [key, value] of Object.entries(fields)) Object.defineProperty(this, key, { value, enumerable: true });
            }
          }
          Object.defineProperty(g, 'MessageEvent', { value: MessageEvent, writable: true, configurable: true, enumerable: false });
        })(globalThis)
        """;

    /// <summary>The script: a function expression the engine evaluates once per realm and calls with its native operations.</summary>
    public const string Source = """
        (function (native) {
          'use strict';
          const g = globalThis;
          const define = (name, value) => Object.defineProperty(g, name, { value, writable: true, configurable: true, enumerable: false });
          const processors = new Map();
          let pendingPort = null;

          class AudioWorkletProcessor {
            constructor() {
              if (pendingPort === null) throw new TypeError("Failed to construct 'AudioWorkletProcessor': Illegal invocation");
              Object.defineProperty(this, 'port', { value: pendingPort, enumerable: true, configurable: true });
              pendingPort = null;
            }
          }

          const MAX = 3.4028234663852886e38;
          function registerProcessor(name, processorCtor) {
            if (arguments.length < 2) throw new TypeError(`Failed to execute 'registerProcessor' on 'AudioWorkletGlobalScope': 2 arguments required, but only ${arguments.length} present.`);
            name = String(name);
            if (name === '') throw new DOMException("Failed to execute 'registerProcessor' on 'AudioWorkletGlobalScope': The processor name cannot be empty.", 'NotSupportedError');
            if (processors.has(name)) throw new DOMException(`Failed to execute 'registerProcessor' on 'AudioWorkletGlobalScope': An AudioWorkletProcessor with name:"${name}" is already registered.`, 'NotSupportedError');
            if (typeof processorCtor !== 'function' || !('prototype' in processorCtor)) throw new TypeError("Failed to execute 'registerProcessor' on 'AudioWorkletGlobalScope': The provided callback is not a constructor.");
            const proto = processorCtor.prototype;
            if (proto === null || typeof proto !== 'object') throw new TypeError("Failed to execute 'registerProcessor' on 'AudioWorkletGlobalScope': The 'prototype' object is not an object.");
            if (typeof proto.process !== 'function') throw new TypeError("Failed to execute 'registerProcessor' on 'AudioWorkletGlobalScope': The 'process' property on the prototype is not a function.");
            const list = processorCtor.parameterDescriptors;
            const names = new Set();
            const descriptors = list === undefined ? [] : Array.from(list, (d) => {
              const pname = String(d?.name);
              if (d?.name === undefined) throw new TypeError("Failed to execute 'registerProcessor' on 'AudioWorkletGlobalScope': Failed to read the 'name' property from 'AudioParamDescriptor': Required member is undefined.");
              if (names.has(pname)) throw new DOMException(`Failed to execute 'registerProcessor' on 'AudioWorkletGlobalScope': Found duplicate parameter name: ${pname}`, 'NotSupportedError');
              names.add(pname);
              const def = d.defaultValue === undefined ? 0 : Number(d.defaultValue);
              const min = d.minValue === undefined ? -MAX : Number(d.minValue);
              const max = d.maxValue === undefined ? MAX : Number(d.maxValue);
              if (![def, min, max].every(Number.isFinite)) throw new TypeError("Failed to execute 'registerProcessor' on 'AudioWorkletGlobalScope': The provided float value is non-finite.");
              const rate = d.automationRate === undefined ? 'a-rate' : String(d.automationRate);
              if (rate !== 'a-rate' && rate !== 'k-rate') throw new TypeError(`Failed to execute 'registerProcessor' on 'AudioWorkletGlobalScope': The provided value '${rate}' is not a valid enum value of type AutomationRate.`);
              if (!(min <= def && def <= max)) throw new DOMException(`Failed to execute 'registerProcessor' on 'AudioWorkletGlobalScope': The default value ${def} of '${pname}' is outside the range [${min}, ${max}].`, 'InvalidStateError');
              return [pname, def, min, max, rate === 'a-rate'];
            });
            native.register(name, descriptors);
            processors.set(name, processorCtor);
          }

          const make = (name, options, port) => {
            const ctor = processors.get(name);
            pendingPort = port;
            try { return new ctor(options); } finally { pendingPort = null; }
          };
          const process = (processor, inputs, outputs, parameters) => {
            const fn = processor.process;
            if (typeof fn !== 'function') throw new TypeError("The 'process' property of the AudioWorkletProcessor is not a function.");
            return !!fn.call(processor, inputs, outputs, parameters);
          };
          native.bind(make, process);

          define('AudioWorkletProcessor', AudioWorkletProcessor);
          define('registerProcessor', registerProcessor);
          Object.defineProperty(g, 'sampleRate', { get: () => native.rate(), enumerable: true, configurable: true });
          Object.defineProperty(g, 'currentFrame', { get: () => native.frame(), enumerable: true, configurable: true });
          Object.defineProperty(g, 'currentTime', { get: () => native.frame() / native.rate(), enumerable: true, configurable: true });
        })
        """;
}
