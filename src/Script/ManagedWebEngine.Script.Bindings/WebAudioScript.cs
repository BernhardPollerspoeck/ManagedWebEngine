namespace ManagedWebEngine.Script.Bindings;

/// <summary>
/// Web Audio in JavaScript (#1510), shared by both script engines (contracts.md 9.102): BaseAudioContext, AudioContext,
/// OfflineAudioContext, AudioBuffer, AudioParam, AudioListener, PeriodicWave and the standard nodes with their checks, error
/// messages, promises and events, on top of the realm's EventTarget, Event and DOMException. The engine calls it once per realm
/// with its native operations on the graph the host keeps (context, offline, node, connect, p, render, decode, ...); the graph
/// objects are opaque handles the native functions hand out, never reachable by the page.
/// </summary>
public static class WebAudioScript
{
    /// <summary>The script URL of this JavaScript; never a page position.</summary>
    public const string SourceUrl = "managedwebengine:webaudio-bindings";

    /// <summary>The script: a function expression the engine evaluates once per realm and calls with its native operations.</summary>
    public const string Source = """
        (function (native) {
          'use strict';
          const g = globalThis;
          const KEY = Symbol('internal');
          const H = new WeakMap();
          const define = (name, value) => Object.defineProperty(g, name, { value, writable: true, configurable: true, enumerable: false });
          const handler = (proto, type) => {
            const slot = Symbol(type);
            Object.defineProperty(proto, 'on' + type, {
              get() { return this[slot] ?? null; },
              set(fn) {
                if (this[slot]) this.removeEventListener(type, this[slot]);
                this[slot] = typeof fn === 'function' ? fn : null;
                if (this[slot]) this.addEventListener(type, this[slot]);
              },
              configurable: true, enumerable: true,
            });
          };
          const finite = (v, what) => { const n = Number(v); if (!Number.isFinite(n)) throw new TypeError(`Failed to set the '${what}' property: The provided float value is non-finite.`); return n; };
          // WebIDL float: a value that is non-finite as a float (also one beyond the float range) is a TypeError.
          const floats = (what, values) => values.map((v) => { const n = Math.fround(Number(v)); if (!Number.isFinite(n)) throw new TypeError(`Failed to execute '${what}': The provided float value is non-finite.`); return n; });
          // A view on a SharedArrayBuffer (also a shared WebAssembly memory's in a realm without the global), which a WebIDL
          // argument without [AllowShared] refuses.
          const shared = (view) => Object.prototype.toString.call(view.buffer) === '[object SharedArrayBuffer]';
          const self = (o) => { const h = H.get(o); if (h === undefined) throw new TypeError('Illegal invocation'); return h; };

          class AudioBuffer {
            constructor(options) {
              if (options === undefined || options === null || typeof options !== 'object') throw new TypeError("Failed to construct 'AudioBuffer': 1 argument required, but only 0 present.");
              const channels = options.numberOfChannels === undefined ? 1 : Number(options.numberOfChannels) >>> 0;
              if (options.length === undefined) throw new TypeError("Failed to construct 'AudioBuffer': Failed to read the 'length' property from 'AudioBufferOptions': Required member is undefined.");
              if (options.sampleRate === undefined) throw new TypeError("Failed to construct 'AudioBuffer': Failed to read the 'sampleRate' property from 'AudioBufferOptions': Required member is undefined.");
              const length = Number(options.length) >>> 0;
              const rate = Number(options.sampleRate);
              if (channels < 1 || channels > 32) throw new DOMException(`Failed to construct 'AudioBuffer': The number of channels provided (${channels}) is outside the range [1, 32].`, 'NotSupportedError');
              if (length < 1) throw new DOMException(`Failed to construct 'AudioBuffer': The number of frames provided (${length}) is less than or equal to the minimum bound (0).`, 'NotSupportedError');
              if (!(rate >= 3000 && rate <= 768000)) throw new DOMException(`Failed to construct 'AudioBuffer': The sample rate provided (${rate}) is outside the range [3000, 768000].`, 'NotSupportedError');
              H.set(this, { rate, length, data: Array.from({ length: channels }, () => new Float32Array(length)) });
            }
            static wrap(rate, data) {
              const b = Object.create(AudioBuffer.prototype);
              H.set(b, { rate, length: data.length ? data[0].length : 0, data });
              return b;
            }
            get sampleRate() { return self(this).rate; }
            get length() { return self(this).length; }
            get duration() { const h = self(this); return h.length / h.rate; }
            get numberOfChannels() { return self(this).data.length; }
            getChannelData(channel) {
              const h = self(this);
              channel = Number(channel) >>> 0;
              if (channel >= h.data.length) throw new DOMException(`Failed to execute 'getChannelData' on 'AudioBuffer': channel index (${channel}) exceeds number of channels (${h.data.length})`, 'IndexSizeError');
              return h.data[channel];
            }
            copyFromChannel(destination, channel, start = 0) {
              const h = self(this);
              if (!(destination instanceof Float32Array)) throw new TypeError("Failed to execute 'copyFromChannel' on 'AudioBuffer': parameter 1 is not of type 'Float32Array'.");
              if (shared(destination)) throw new TypeError("Failed to execute 'copyFromChannel' on 'AudioBuffer': The provided ArrayBufferView value must not be shared.");
              channel = Number(channel) >>> 0; start = Number(start) >>> 0;
              if (channel >= h.data.length) throw new DOMException(`Failed to execute 'copyFromChannel' on 'AudioBuffer': The channelNumber provided (${channel}) is outside the range [0, ${h.data.length - 1}].`, 'IndexSizeError');
              if (start < h.length) destination.set(h.data[channel].subarray(start, start + destination.length));
            }
            copyToChannel(source, channel, start = 0) {
              const h = self(this);
              if (!(source instanceof Float32Array)) throw new TypeError("Failed to execute 'copyToChannel' on 'AudioBuffer': parameter 1 is not of type 'Float32Array'.");
              if (shared(source)) throw new TypeError("Failed to execute 'copyToChannel' on 'AudioBuffer': The provided ArrayBufferView value must not be shared.");
              channel = Number(channel) >>> 0; start = Number(start) >>> 0;
              if (channel >= h.data.length) throw new DOMException(`Failed to execute 'copyToChannel' on 'AudioBuffer': The channelNumber provided (${channel}) is outside the range [0, ${h.data.length - 1}].`, 'IndexSizeError');
              if (start < h.length) h.data[channel].set(source.subarray(0, h.length - start), start);
            }
          }

          class PeriodicWave {
            constructor(context, options = {}) {
              if (!(context instanceof BaseAudioContext)) throw new TypeError("Failed to construct 'PeriodicWave': parameter 1 is not of type 'BaseAudioContext'.");
              let real = options.real, imag = options.imag;
              if (real !== undefined && imag !== undefined && real.length !== imag.length) throw new DOMException(`Failed to construct 'PeriodicWave': real and imag lengths must match (${real.length} != ${imag.length}).`, 'IndexSizeError');
              const n = real?.length ?? imag?.length ?? 2;
              if (n < 2) throw new DOMException(`Failed to construct 'PeriodicWave': The length of the coefficient arrays (${n}) must be at least 2.`, 'IndexSizeError');
              real = real === undefined ? new Float32Array(n) : Float32Array.from(floats('createPeriodicWave', Array.from(real)));
              imag = imag === undefined ? (() => { const a = new Float32Array(n); if (options.real === undefined) a[1] = 1; return a; })() : Float32Array.from(floats('createPeriodicWave', Array.from(imag)));
              H.set(this, { real, imag, disableNormalization: !!options.disableNormalization });
            }
          }

          class AudioParam {
            constructor(key, handle) {
              if (key !== KEY) throw new TypeError('Illegal constructor');
              const [d, min, max] = native.p(handle, 'info');
              H.set(this, { handle, d, min, max });
            }
            get value() { return native.p(self(this).handle, 'value'); }
            set value(v) { native.p(self(this).handle, 'setValue', finite(v, 'value')); }
            get defaultValue() { return self(this).d; }
            get minValue() { return self(this).min; }
            get maxValue() { return self(this).max; }
            get automationRate() { return native.p(self(this).handle, 'rate'); }
            set automationRate(v) { if (v === 'a-rate' || v === 'k-rate') native.p(self(this).handle, 'setRate', v); }
            setValueAtTime(v, t) { native.p(self(this).handle, 'setValueAtTime', finite(v, 'value'), t); return this; }
            linearRampToValueAtTime(v, t) { native.p(self(this).handle, 'linearRampToValueAtTime', finite(v, 'value'), t); return this; }
            exponentialRampToValueAtTime(v, t) { native.p(self(this).handle, 'exponentialRampToValueAtTime', finite(v, 'value'), t); return this; }
            setTargetAtTime(v, t, c) { native.p(self(this).handle, 'setTargetAtTime', finite(v, 'target'), t, c); return this; }
            setValueCurveAtTime(values, t, d) {
              const curve = Float32Array.from(values, (x) => { if (!Number.isFinite(x)) throw new TypeError("Failed to execute 'setValueCurveAtTime' on 'AudioParam': The provided float value is non-finite."); return x; });
              native.p(self(this).handle, 'setValueCurveAtTime', curve, t, d);
              return this;
            }
            cancelScheduledValues(t) { native.p(self(this).handle, 'cancelScheduledValues', t); return this; }
            cancelAndHoldAtTime(t) { native.p(self(this).handle, 'cancelAndHoldAtTime', t); return this; }
          }

          class AudioListener {
            constructor(key, graph) {
              if (key !== KEY) throw new TypeError('Illegal constructor');
              for (const name of ['positionX', 'positionY', 'positionZ', 'forwardX', 'forwardY', 'forwardZ', 'upX', 'upY', 'upZ']) {
                Object.defineProperty(this, name, { value: new AudioParam(KEY, native.listener(graph, name)), enumerable: true });
              }
            }
            setPosition(x, y, z) { [x, y, z] = floats('setPosition', [x, y, z]); this.positionX.value = x; this.positionY.value = y; this.positionZ.value = z; }
            setOrientation(x, y, z, ux, uy, uz) {
              [x, y, z, ux, uy, uz] = floats('setOrientation', [x, y, z, ux, uy, uz]);
              this.forwardX.value = x; this.forwardY.value = y; this.forwardZ.value = z; this.upX.value = ux; this.upY.value = uy; this.upZ.value = uz;
            }
          }

          // A node the page holds no more is released, so the graph stops rendering it once it is silent for good.
          const released = new FinalizationRegistry((handle) => native.release(handle));
          class AudioNode extends EventTarget {
            constructor(key, context, handle) {
              if (key !== KEY) throw new TypeError('Illegal constructor');
              super();
              const [id, inputs, outputs] = native.info(handle);
              H.set(this, { handle, context, inputs, outputs, id });
              released.register(this, handle);
            }
            get context() { return self(this).context; }
            get numberOfInputs() { return self(this).inputs; }
            get numberOfOutputs() { return self(this).outputs; }
            get channelCount() { return native.channel(self(this).handle, 'channelCount'); }
            set channelCount(v) { native.channel(self(this).handle, 'channelCount', v); }
            get channelCountMode() { return native.channel(self(this).handle, 'channelCountMode'); }
            set channelCountMode(v) { if (['max', 'clamped-max', 'explicit'].includes(v)) native.channel(self(this).handle, 'channelCountMode', v); }
            get channelInterpretation() { return native.channel(self(this).handle, 'channelInterpretation'); }
            set channelInterpretation(v) { if (v === 'speakers' || v === 'discrete') native.channel(self(this).handle, 'channelInterpretation', v); }
            connect(destination, output = 0, input = 0) {
              const h = self(this);
              if (destination instanceof AudioNode) {
                if (self(destination).context !== h.context) throw new DOMException("Failed to execute 'connect' on 'AudioNode': cannot connect to an AudioNode belonging to a different audio context.", 'InvalidAccessError');
                native.connect(h.handle, self(destination).handle, Number(output) >>> 0, Number(input) >>> 0);
                return destination;
              }
              if (destination instanceof AudioParam) {
                native.connect(h.handle, self(destination).handle, Number(output) >>> 0, 0);
                return undefined;
              }
              throw new TypeError("Failed to execute 'connect' on 'AudioNode': Overload resolution failed.");
            }
            disconnect(destination, output, input) {
              const h = self(this);
              if (typeof destination === 'number') { output = destination; destination = undefined; }
              const target = destination === undefined ? null : self(destination).handle;
              const out = output === undefined ? -1 : Number(output) >>> 0;
              if (out >= 0 && out >= h.outputs) throw new DOMException(`Failed to execute 'disconnect' on 'AudioNode': The output index provided (${out}) is outside the range [0, ${h.outputs - 1}].`, 'IndexSizeError');
              const into = input === undefined ? -1 : Number(input) >>> 0;
              if (into >= 0 && destination instanceof AudioNode && into >= self(destination).inputs) throw new DOMException(`Failed to execute 'disconnect' on 'AudioNode': The input index provided (${into}) is outside the range.`, 'IndexSizeError');
              // Only the forms with a destination throw when nothing was connected (the output form disconnects what is there).
              if (!native.disconnect(h.handle, target, out, into) && target !== null) throw new DOMException("Failed to execute 'disconnect' on 'AudioNode': the given destination is not connected.", 'InvalidAccessError');
            }
          }

          const param = (node, name) => new AudioParam(KEY, native.param(self(node).handle, name));
          const params = (node, names) => { for (const name of names) Object.defineProperty(node, name, { value: param(node, name), enumerable: true }); };
          const number = (proto, name, read = (v) => Number(v)) => Object.defineProperty(proto, name, {
            get() { return native.getN(self(this).handle, name); },
            set(v) { native.setN(self(this).handle, name, read(v)); }, enumerable: true, configurable: true,
          });
          const text = (proto, name, values) => Object.defineProperty(proto, name, {
            get() { return native.getT(self(this).handle, name); },
            set(v) { if (values.includes(v)) native.setT(self(this).handle, name, v); }, enumerable: true, configurable: true,
          });
          const make = (context, kind, extra = []) => {
            if (!(context instanceof BaseAudioContext)) throw new TypeError(`Failed to construct '${kind}Node': parameter 1 is not of type 'BaseAudioContext'.`);
            return native.node(self(context).graph, kind, ...extra);
          };
          const apply = (node, options, names) => {
            if (options === undefined || options === null) return;
            // WebIDL: the options are a dictionary, so a number or a string is a TypeError.
            if (typeof options !== 'object' && typeof options !== 'function') throw new TypeError(`Failed to construct '${node.constructor.name}': The provided value is not of type '${node.constructor.name}Options'.`);
            if (options.channelCount !== undefined) node.channelCount = options.channelCount;
            if (options.channelCountMode !== undefined) node.channelCountMode = options.channelCountMode;
            if (options.channelInterpretation !== undefined) node.channelInterpretation = options.channelInterpretation;
            for (const name of names) {
              if (options[name] === undefined) continue;
              if (node[name] instanceof AudioParam) node[name].value = options[name];
              else node[name] = options[name];
            }
          };

          // The destination has no output for the page (Web Audio 1.6: numberOfOutputs 0); a realtime destination takes 1 to
          // maxChannelCount channels, an offline one only the context's channel count.
          class AudioDestinationNode extends AudioNode {
            get maxChannelCount() { return self(self(this).context).channels; }
            get numberOfOutputs() { self(this); return 0; }
            get channelCount() { return super.channelCount; }
            set channelCount(v) {
              const n = Number(v) >>> 0, max = this.maxChannelCount;
              if (n > max || (n >= 1 && self(this).context instanceof OfflineAudioContext && n !== max)) {
                throw new DOMException(`Failed to set the 'channelCount' property on 'AudioDestinationNode': The channel count provided (${n}) is outside the range [1, ${max}].`, 'IndexSizeError');
              }
              super.channelCount = v;
            }
          }

          // A started source stays alive until its ended event (Web Audio 1.4.1): its context holds it, not only the page.
          const playing = (node) => self(self(node).context).sources.set(self(node).id, node);
          class AudioScheduledSourceNode extends AudioNode {
            start(when = 0, offset, duration) {
              finite(when, 'when');
              native.start(self(this).handle, when, offset ?? 0, duration);
              playing(this);
            }
            stop(when = 0) { finite(when, 'when'); native.stop(self(this).handle, when); }
          }
          handler(AudioScheduledSourceNode.prototype, 'ended');

          class GainNode extends AudioNode {
            constructor(context, options) { super(KEY, context, make(context, 'Gain')); params(this, ['gain']); apply(this, options, ['gain']); }
          }
          class OscillatorNode extends AudioScheduledSourceNode {
            constructor(context, options) {
              super(KEY, context, make(context, 'Oscillator'));
              params(this, ['frequency', 'detune']);
              if (options?.type === 'custom' && !options.periodicWave) throw new DOMException("Failed to construct 'OscillatorNode': A PeriodicWave must be specified if the type is set to \"custom\"", 'InvalidStateError');
              if (options?.periodicWave) this.setPeriodicWave(options.periodicWave);
              else if (options?.type) this.type = options.type;
              apply(this, options, ['frequency', 'detune']);
            }
            get type() { return native.getT(self(this).handle, 'type'); }
            set type(v) { if (['sine', 'square', 'sawtooth', 'triangle', 'custom'].includes(v)) native.setT(self(this).handle, 'type', v); }
            setPeriodicWave(wave) {
              const w = H.get(wave);
              if (!(wave instanceof PeriodicWave) || !w) throw new TypeError("Failed to execute 'setPeriodicWave' on 'OscillatorNode': parameter 1 is not of type 'PeriodicWave'.");
              native.wave(self(this).handle, w.real, w.imag, w.disableNormalization);
            }
          }
          // "Acquire the content" (Web Audio 1.4), as Chrome does it: the node keeps the samples it took, and the buffer's
          // getChannelData hands out copies of them from now on; the page's earlier Float32Arrays stay readable but no longer
          // belong to the buffer.
          const acquire = (b) => { b.data = b.data.map((channel) => channel.slice()); };
          const bufferOf = (node, value, what, acquireNow) => {
            if (value !== null && !(value instanceof AudioBuffer)) throw new TypeError(`Failed to set the 'buffer' property on '${what}': The provided value is not of type 'AudioBuffer'.`);
            const b = value === null ? null : self(value);
            native.buffer(self(node).handle, b === null ? null : b.data, b === null ? 0 : b.rate);
            self(node).buffer = value;
            if (b !== null && acquireNow) acquire(b);
          };
          class AudioBufferSourceNode extends AudioScheduledSourceNode {
            constructor(context, options) {
              super(KEY, context, make(context, 'AudioBufferSource'));
              params(this, ['playbackRate', 'detune']);
              self(this).buffer = null;
              if (options?.buffer !== undefined) this.buffer = options.buffer;
              apply(this, options, ['playbackRate', 'detune', 'loop', 'loopStart', 'loopEnd']);
            }
            get buffer() { return self(this).buffer; }
            set buffer(v) { bufferOf(this, v, 'AudioBufferSourceNode', self(this).started); }
            start(when = 0, offset = 0, duration) {
              finite(when, 'when'); finite(offset, 'offset');
              if (duration !== undefined && !Number.isFinite(Number(duration))) throw new TypeError("Failed to execute 'start' on 'AudioBufferSourceNode': The provided double value is non-finite.");
              if (duration !== undefined && !(Number(duration) >= 0)) throw new RangeError(`Failed to execute 'start' on 'AudioBufferSourceNode': The duration provided (${duration}) is less than the minimum bound (0).`);
              native.start(self(this).handle, when, offset, duration);
              const h = self(this);
              h.started = true;
              if (h.buffer) acquire(self(h.buffer));
              playing(this);
            }
          }
          Object.defineProperty(AudioBufferSourceNode.prototype, 'loop', { get() { return native.getN(self(this).handle, 'loop') !== 0; }, set(v) { native.setN(self(this).handle, 'loop', v ? 1 : 0); }, enumerable: true, configurable: true });
          number(AudioBufferSourceNode.prototype, 'loopStart');
          number(AudioBufferSourceNode.prototype, 'loopEnd');
          class ConstantSourceNode extends AudioScheduledSourceNode {
            constructor(context, options) { super(KEY, context, make(context, 'ConstantSource')); params(this, ['offset']); apply(this, options, ['offset']); }
          }
          class BiquadFilterNode extends AudioNode {
            constructor(context, options) {
              super(KEY, context, make(context, 'BiquadFilter'));
              params(this, ['frequency', 'detune', 'Q', 'gain']);
              apply(this, options, ['type', 'frequency', 'detune', 'Q', 'gain']);
            }
            getFrequencyResponse(frequencies, magnitude, phase) {
              if (magnitude.length < frequencies.length || phase.length < frequencies.length) throw new DOMException("Failed to execute 'getFrequencyResponse' on 'BiquadFilterNode': The arrays must be at least as long as frequencyHz.", 'InvalidAccessError');
              const [m, p] = native.response(self(this).handle, frequencies);
              magnitude.set(m); phase.set(p);
            }
          }
          text(BiquadFilterNode.prototype, 'type', ['lowpass', 'highpass', 'bandpass', 'lowshelf', 'highshelf', 'peaking', 'notch', 'allpass']);
          class IIRFilterNode extends AudioNode {
            constructor(context, options) {
              if (!options || options.feedforward === undefined || options.feedback === undefined) throw new TypeError("Failed to construct 'IIRFilterNode': Required member is undefined.");
              // WebIDL sequence<double>: a non-finite coefficient is a TypeError before the node exists.
              const coefficients = (list, what) => Array.from(list, (v) => { const n = Number(v); if (!Number.isFinite(n)) throw new TypeError(`Failed to construct 'IIRFilterNode': The provided double value in '${what}' is non-finite.`); return n; });
              const feedforward = coefficients(options.feedforward, 'feedforward'), feedback = coefficients(options.feedback, 'feedback');
              super(KEY, context, make(context, 'IIRFilter', [undefined, undefined, feedforward, feedback]));
              apply(this, options, []);
            }
            getFrequencyResponse(frequencies, magnitude, phase) {
              if (magnitude.length < frequencies.length || phase.length < frequencies.length) throw new DOMException("Failed to execute 'getFrequencyResponse' on 'IIRFilterNode': The arrays must be at least as long as frequencyHz.", 'InvalidAccessError');
              const [m, p] = native.response(self(this).handle, frequencies);
              magnitude.set(m); phase.set(p);
            }
          }
          class DelayNode extends AudioNode {
            constructor(context, options) {
              super(KEY, context, make(context, 'Delay', [undefined, options?.maxDelayTime ?? 1]));
              params(this, ['delayTime']);
              apply(this, options, ['delayTime']);
            }
          }
          class DynamicsCompressorNode extends AudioNode {
            constructor(context, options) {
              super(KEY, context, make(context, 'DynamicsCompressor'));
              params(this, ['threshold', 'knee', 'ratio', 'attack', 'release']);
              apply(this, options, ['threshold', 'knee', 'ratio', 'attack', 'release']);
            }
            get reduction() { return native.getN(self(this).handle, 'reduction'); }
          }
          class ConvolverNode extends AudioNode {
            constructor(context, options) {
              super(KEY, context, make(context, 'Convolver'));
              self(this).buffer = null;
              if (options?.disableNormalization) this.normalize = false;
              if (options?.buffer !== undefined && options.buffer !== null) this.buffer = options.buffer;
              apply(this, options, []);
            }
            get buffer() { return self(this).buffer; }
            set buffer(v) { bufferOf(this, v, 'ConvolverNode', true); }
            get normalize() { return native.getN(self(this).handle, 'normalize') !== 0; }
            set normalize(v) { native.setN(self(this).handle, 'normalize', v ? 1 : 0); }
          }
          class WaveShaperNode extends AudioNode {
            constructor(context, options) {
              super(KEY, context, make(context, 'WaveShaper'));
              self(this).curve = null;
              apply(this, options, ['curve', 'oversample']);
            }
            get curve() { return self(this).curve; }
            set curve(v) {
              const curve = v === null ? null : Float32Array.from(v);
              native.curve(self(this).handle, curve);
              self(this).curve = curve;
            }
          }
          text(WaveShaperNode.prototype, 'oversample', ['none', '2x', '4x']);
          class StereoPannerNode extends AudioNode {
            constructor(context, options) { super(KEY, context, make(context, 'StereoPanner')); params(this, ['pan']); apply(this, options, ['pan']); }
          }
          class PannerNode extends AudioNode {
            constructor(context, options) {
              super(KEY, context, make(context, 'Panner'));
              params(this, ['positionX', 'positionY', 'positionZ', 'orientationX', 'orientationY', 'orientationZ']);
              apply(this, options, ['panningModel', 'distanceModel', 'positionX', 'positionY', 'positionZ', 'orientationX', 'orientationY', 'orientationZ',
                'refDistance', 'maxDistance', 'rolloffFactor', 'coneInnerAngle', 'coneOuterAngle', 'coneOuterGain']);
            }
            setPosition(x, y, z) { [x, y, z] = floats('setPosition', [x, y, z]); this.positionX.value = x; this.positionY.value = y; this.positionZ.value = z; }
            setOrientation(x, y, z) { [x, y, z] = floats('setOrientation', [x, y, z]); this.orientationX.value = x; this.orientationY.value = y; this.orientationZ.value = z; }
          }
          text(PannerNode.prototype, 'panningModel', ['equalpower', 'HRTF']);
          text(PannerNode.prototype, 'distanceModel', ['linear', 'inverse', 'exponential']);
          for (const name of ['refDistance', 'maxDistance', 'rolloffFactor', 'coneInnerAngle', 'coneOuterAngle', 'coneOuterGain']) number(PannerNode.prototype, name);
          class AnalyserNode extends AudioNode {
            constructor(context, options) {
              super(KEY, context, make(context, 'Analyser'));
              if (options?.minDecibels !== undefined && options?.maxDecibels !== undefined && Number(options.minDecibels) >= Number(options.maxDecibels)) {
                throw new DOMException("Failed to construct 'AnalyserNode': minDecibels must be less than maxDecibels.", 'IndexSizeError');
              }
              if (options?.maxDecibels !== undefined) { this.maxDecibels = Math.max(options.maxDecibels, this.minDecibels + 1e-9); }
              apply(this, options, ['fftSize', 'minDecibels', 'maxDecibels', 'smoothingTimeConstant']);
            }
            get frequencyBinCount() { return native.getN(self(this).handle, 'frequencyBinCount'); }
            getFloatFrequencyData(array) { array.set(native.analyse(self(this).handle, 'floatFrequency', Math.min(array.length, this.frequencyBinCount))); }
            getByteFrequencyData(array) { array.set(native.analyse(self(this).handle, 'byteFrequency', Math.min(array.length, this.frequencyBinCount))); }
            getFloatTimeDomainData(array) { array.set(native.analyse(self(this).handle, 'floatTime', Math.min(array.length, this.fftSize))); }
            getByteTimeDomainData(array) { array.set(native.analyse(self(this).handle, 'byteTime', Math.min(array.length, this.fftSize))); }
          }
          for (const name of ['fftSize', 'minDecibels', 'maxDecibels', 'smoothingTimeConstant']) number(AnalyserNode.prototype, name);
          class ChannelSplitterNode extends AudioNode {
            constructor(context, options) { super(KEY, context, make(context, 'ChannelSplitter', [options?.numberOfOutputs ?? 6])); apply(this, options, []); }
          }
          class ChannelMergerNode extends AudioNode {
            constructor(context, options) { super(KEY, context, make(context, 'ChannelMerger', [options?.numberOfInputs ?? 6])); apply(this, options, []); }
          }

          const ended = (contextRef) => (id) => {
            const context = contextRef();
            const node = context && self(context).sources.get(id);
            if (!node) return;
            self(context).sources.delete(id);
            node.dispatchEvent(new Event('ended'));
          };

          class BaseAudioContext extends EventTarget {
            constructor(key, graph, channels) {
              if (key !== KEY) throw new TypeError('Illegal constructor');
              super();
              H.set(this, { graph, channels, sources: new Map() });
              const h = self(this);
              h.destination = new AudioDestinationNode(KEY, this, native.destination(graph));
              h.listener = new AudioListener(KEY, graph);
              h.audioWorklet = new AudioWorklet(KEY, this);
            }
            get audioWorklet() { return self(this).audioWorklet; }
            get destination() { return self(this).destination; }
            get listener() { return self(this).listener; }
            get sampleRate() { return native.rate(self(this).graph); }
            get currentTime() { const h = self(this); return h.context ? native.time(h.context) : native.offlineTime(h.graph); }
            get state() { return self(this).state; }
            createGain() { return new GainNode(this); }
            createOscillator() { return new OscillatorNode(this); }
            createBufferSource() { return new AudioBufferSourceNode(this); }
            createConstantSource() { return new ConstantSourceNode(this); }
            createBiquadFilter() { return new BiquadFilterNode(this); }
            createIIRFilter(feedforward, feedback) { return new IIRFilterNode(this, { feedforward, feedback }); }
            createDelay(maxDelayTime = 1) { return new DelayNode(this, { maxDelayTime }); }
            createDynamicsCompressor() { return new DynamicsCompressorNode(this); }
            createConvolver() { return new ConvolverNode(this); }
            createWaveShaper() { return new WaveShaperNode(this); }
            createStereoPanner() { return new StereoPannerNode(this); }
            createPanner() { return new PannerNode(this); }
            createAnalyser() { return new AnalyserNode(this); }
            createChannelSplitter(numberOfOutputs = 6) { return new ChannelSplitterNode(this, { numberOfOutputs }); }
            createChannelMerger(numberOfInputs = 6) { return new ChannelMergerNode(this, { numberOfInputs }); }
            createBuffer(numberOfChannels, length, sampleRate) { return new AudioBuffer({ numberOfChannels, length, sampleRate }); }
            createPeriodicWave(real, imag, constraints = {}) { return new PeriodicWave(this, { real, imag, disableNormalization: constraints.disableNormalization }); }
            decodeAudioData(data, success, failure) {
              const rate = this.sampleRate;
              return new Promise((resolve, reject) => {
                const fail = (error) => { if (typeof failure === 'function') failure(error); reject(error); };
                if (!(data instanceof ArrayBuffer)) { fail(new TypeError("Failed to execute 'decodeAudioData' on 'BaseAudioContext': parameter 1 is not of type 'ArrayBuffer'.")); return; }
                if (data.detached) { fail(new DOMException("Failed to execute 'decodeAudioData' on 'BaseAudioContext': Cannot decode detached ArrayBuffer", 'DataCloneError')); return; }
                const bytes = new Uint8Array(data.slice(0));
                try { structuredClone(data, { transfer: [data] }); } catch (e) { }
                const started = native.decode(bytes, rate, (channels) => {
                  if (channels === null) { fail(new DOMException('Unable to decode audio data', 'EncodingError')); return; }
                  const buffer = AudioBuffer.wrap(rate, channels);
                  if (typeof success === 'function') success(buffer);
                  resolve(buffer);
                });
                if (!started) fail(new DOMException('Unable to decode audio data', 'EncodingError'));
              });
            }
          }
          handler(BaseAudioContext.prototype, 'statechange');

          // AudioWorklet (#1511): the context's AudioWorkletGlobalScope runs on its rendering thread; addModule evaluates a module there.
          class AudioWorklet {
            constructor(key, context) {
              if (key !== KEY) throw new TypeError('Illegal constructor');
              H.set(this, { context });
            }
            addModule(moduleURL) {
              const graph = self(self(this).context).graph;
              let href;
              try { href = new URL(String(moduleURL), document.baseURI).href; } catch (e) {
                return Promise.reject(new DOMException(`Failed to execute 'addModule' on 'Worklet': Failed to resolve module specifier '${moduleURL}'.`, 'SyntaxError'));
              }
              return new Promise((resolve, reject) => {
                const started = native.addModule(graph, href, (error) => error === null ? resolve() : reject(new DOMException(error, 'AbortError')));
                if (!started) reject(new DOMException("Failed to execute 'addModule' on 'Worklet': AudioWorklet is not available.", 'AbortError'));
              });
            }
          }

          class AudioParamMap {
            constructor(key, map) {
              if (key !== KEY) throw new TypeError('Illegal constructor');
              H.set(this, map);
            }
            get size() { return self(this).size; }
            get(name) { return self(this).get(name); }
            has(name) { return self(this).has(name); }
            keys() { return self(this).keys(); }
            values() { return self(this).values(); }
            entries() { return self(this).entries(); }
            forEach(callback, thisArg) { self(this).forEach((value, key) => callback.call(thisArg, value, key, this)); }
            [Symbol.iterator]() { return self(this).entries(); }
          }

          class AudioWorkletNode extends AudioNode {
            constructor(context, name, options) {
              if (!(context instanceof BaseAudioContext)) throw new TypeError("Failed to construct 'AudioWorkletNode': parameter 1 is not of type 'BaseAudioContext'.");
              if (arguments.length < 2) throw new TypeError("Failed to construct 'AudioWorkletNode': 2 arguments required, but only 1 present.");
              if (options !== undefined && options !== null && typeof options !== 'object' && typeof options !== 'function') throw new TypeError("Failed to construct 'AudioWorkletNode': The provided value is not of type 'AudioWorkletNodeOptions'.");
              options = options ?? {};
              name = String(name);
              const graph = self(context).graph;
              const descriptors = native.workletProcessor(graph, name);
              if (descriptors === null) throw new DOMException(`Failed to construct 'AudioWorkletNode': AudioWorkletNode cannot be created: The node name '${name}' is not defined in AudioWorkletGlobalScope.`, 'InvalidStateError');
              const inputs = options.numberOfInputs === undefined ? 1 : Number(options.numberOfInputs) >>> 0;
              const outputs = options.numberOfOutputs === undefined ? 1 : Number(options.numberOfOutputs) >>> 0;
              const counts = options.outputChannelCount === undefined ? [] : Array.from(options.outputChannelCount, (c) => Number(c) >>> 0);
              const processorOptions = { numberOfInputs: inputs, numberOfOutputs: outputs };
              if (options.outputChannelCount !== undefined) processorOptions.outputChannelCount = counts;
              if (options.parameterData !== undefined) processorOptions.parameterData = options.parameterData;
              if (options.processorOptions !== undefined) processorOptions.processorOptions = options.processorOptions;
              const channel = new MessageChannel();
              let target = null;
              const handle = native.workletNode(graph, name, inputs, outputs, counts, { options: processorOptions, port: channel.port2 }, [channel.port2], (message) => {
                if (!target) return;
                target.dispatchEvent(typeof ErrorEvent === 'function' ? new ErrorEvent('processorerror', { message }) : new Event('processorerror'));
              });
              super(KEY, context, handle);
              target = this;
              const map = new Map();
              for (const n of descriptors) map.set(n, new AudioParam(KEY, native.param(handle, n)));
              if (options.parameterData !== undefined && options.parameterData !== null) {
                for (const [n, v] of Object.entries(options.parameterData)) if (map.has(n)) map.get(n).value = v;
              }
              Object.assign(self(this), { port: channel.port1, parameters: new AudioParamMap(KEY, map) });
              apply(this, options, []);
            }
            get port() { return self(this).port; }
            get parameters() { return self(this).parameters; }
          }
          handler(AudioWorkletNode.prototype, 'processorerror');

          // MediaStream sources (#1511): the sound of a getUserMedia track of this document, at the context's rate.
          const trackSource = (context, track, what) => {
            const handle = native.trackSource(self(context).graph, String(track.id));
            if (handle === null) throw new DOMException(`Failed to construct '${what}': The MediaStreamTrack is not a live audio track of this document.`, 'InvalidStateError');
            return handle;
          };
          class MediaStreamAudioSourceNode extends AudioNode {
            constructor(context, options) {
              if (!(context instanceof AudioContext)) throw new TypeError("Failed to construct 'MediaStreamAudioSourceNode': parameter 1 is not of type 'AudioContext'.");
              const stream = options?.mediaStream;
              if (typeof MediaStream !== 'function' || !(stream instanceof MediaStream)) throw new TypeError("Failed to construct 'MediaStreamAudioSourceNode': Failed to read the 'mediaStream' property from 'MediaStreamAudioSourceOptions': Required member is undefined.");
              // Web Audio 1.24.1: the audio track whose id comes first in code unit order.
              const tracks = stream.getAudioTracks().slice().sort((a, b) => (a.id < b.id ? -1 : a.id > b.id ? 1 : 0));
              if (tracks.length === 0) throw new DOMException("Failed to construct 'MediaStreamAudioSourceNode': MediaStream has no audio track", 'InvalidStateError');
              super(KEY, context, trackSource(context, tracks[0], 'MediaStreamAudioSourceNode'));
              self(this).stream = stream;
            }
            get mediaStream() { return self(this).stream; }
          }
          class MediaStreamTrackAudioSourceNode extends AudioNode {
            constructor(context, options) {
              if (!(context instanceof AudioContext)) throw new TypeError("Failed to construct 'MediaStreamTrackAudioSourceNode': parameter 1 is not of type 'AudioContext'.");
              const track = options?.mediaStreamTrack;
              if (typeof MediaStreamTrack !== 'function' || !(track instanceof MediaStreamTrack)) throw new TypeError("Failed to construct 'MediaStreamTrackAudioSourceNode': Failed to read the 'mediaStreamTrack' property from 'MediaStreamTrackAudioSourceOptions': Required member is undefined.");
              if (track.kind !== 'audio') throw new DOMException("Failed to construct 'MediaStreamTrackAudioSourceNode': MediaStreamTrack must be an audio track", 'InvalidStateError');
              super(KEY, context, trackSource(context, track, 'MediaStreamTrackAudioSourceNode'));
            }
          }

          // MediaElementAudioSourceNode (#1511): the element's sound goes into the graph instead of the device; one per element.
          class MediaElementAudioSourceNode extends AudioNode {
            constructor(context, options) {
              if (!(context instanceof AudioContext)) throw new TypeError("Failed to construct 'MediaElementAudioSourceNode': parameter 1 is not of type 'AudioContext'.");
              const element = options?.mediaElement;
              if (typeof HTMLMediaElement !== 'function' || !(element instanceof HTMLMediaElement)) throw new TypeError("Failed to construct 'MediaElementAudioSourceNode': Failed to read the 'mediaElement' property from 'MediaElementAudioSourceOptions': Required member is undefined.");
              const handle = native.elementSource(self(context).graph, element);
              if (handle === null) throw new DOMException("Failed to construct 'MediaElementAudioSourceNode': HTMLMediaElement already connected previously to a different MediaElementSourceNode.", 'InvalidStateError');
              super(KEY, context, handle);
              self(this).element = element;
            }
            get mediaElement() { return self(this).element; }
          }

          // MediaStreamAudioDestinationNode (#1511): what its input renders is the sound of a new live audio track of its stream.
          class MediaStreamAudioDestinationNode extends AudioNode {
            constructor(context, options) {
              if (!(context instanceof AudioContext)) throw new TypeError("Failed to construct 'MediaStreamAudioDestinationNode': parameter 1 is not of type 'AudioContext'.");
              const channels = options?.channelCount === undefined ? 2 : Number(options.channelCount);
              if (!(channels >= 1 && channels <= 32)) throw new DOMException(`Failed to construct 'MediaStreamAudioDestinationNode': The number of channels provided (${options.channelCount}) is outside the range [1, 32].`, 'NotSupportedError');
              const made = native.streamDestination(self(context).graph, channels >>> 0);
              if (made === null) throw new DOMException("Failed to construct 'MediaStreamAudioDestinationNode': Media stream destinations are not available.", 'NotSupportedError');
              super(KEY, context, made[0]);
              self(this).stream = made[1];
            }
            get stream() { return self(this).stream; }
          }

          class AudioContext extends BaseAudioContext {
            constructor(options = {}) {
              // AudioContextOptions is a dictionary; its latencyHint an AudioContextLatencyCategory or a finite double. The
              // engine renders one quantum ahead whatever the hint, so baseLatency stays the same for every hint.
              if (options !== null && typeof options !== 'object' && typeof options !== 'function') throw new TypeError("Failed to construct 'AudioContext': The provided value is not of type 'AudioContextOptions'.");
              // WebIDL's union: a number is the double, anything else (also null and a boolean) becomes the enum's string.
              const hint = options?.latencyHint;
              if (typeof hint === 'number' && !Number.isFinite(hint)) throw new TypeError("Failed to construct 'AudioContext': Failed to read the 'latencyHint' property from 'AudioContextOptions': The provided double value is non-finite.");
              if (hint !== undefined && typeof hint !== 'number' && !['interactive', 'balanced', 'playback'].includes(String(hint))) {
                throw new TypeError(`Failed to construct 'AudioContext': Failed to read the 'latencyHint' property from 'AudioContextOptions': The provided value '${String(hint)}' is not a valid enum value of type AudioContextLatencyCategory.`);
              }
              const rate = options?.sampleRate;
              if (rate !== undefined && !(Number(rate) >= 3000 && Number(rate) <= 768000)) throw new DOMException(`Failed to construct 'AudioContext': The hardware sample rate provided (${rate}) is outside the range [3000, 768000].`, 'NotSupportedError');
              let target = null;
              const context = native.context(rate === undefined ? undefined : Number(rate), (state) => {
                if (!target) return;
                self(target).state = state;
                target.dispatchEvent(new Event('statechange'));
              }, (id) => ended(() => target)(id));
              if (context === null) throw new DOMException("Failed to construct 'AudioContext': Web Audio is not available.", 'NotSupportedError');
              super(KEY, native.graphOf(context), 2);
              target = this;
              self(this).context = context;
              self(this).state = native.state(context);
            }
            get baseLatency() { return native.latency(self(this).context, 'base'); }
            get outputLatency() { return native.latency(self(this).context, 'output'); }
            get sinkId() { return ''; }
            getOutputTimestamp() { return { contextTime: this.currentTime, performanceTime: performance.now() }; }
            change(what) {
              const h = self(this);
              if (h.state === 'closed') {
                return Promise.reject(new DOMException(`Failed to execute '${what}' on 'AudioContext': Cannot ${what} a closed AudioContext.`, 'InvalidStateError'));
              }
              if (what === 'close') h.closing = true;
              return new Promise((resolve, reject) => native.change(h.context, what, (error) => error ? reject(new DOMException(error, 'InvalidStateError')) : resolve()));
            }
            resume() { return self(this).closing ? Promise.reject(new DOMException("Failed to execute 'resume' on 'AudioContext': Cannot resume a context that is being closed or has already been closed.", 'InvalidStateError')) : this.change('resume'); }
            suspend() { return this.change('suspend'); }
            close() { return this.change('close'); }
            createMediaElementSource(mediaElement) { return new MediaElementAudioSourceNode(this, { mediaElement }); }
            createMediaStreamSource(mediaStream) { return new MediaStreamAudioSourceNode(this, { mediaStream }); }
            createMediaStreamTrackSource(mediaStreamTrack) { return new MediaStreamTrackAudioSourceNode(this, { mediaStreamTrack }); }
            createMediaStreamDestination(options) { return new MediaStreamAudioDestinationNode(this, options); }
          }

          class OfflineAudioCompletionEvent extends Event {
            constructor(type, init) {
              super(type, init);
              if (!init || !(init.renderedBuffer instanceof AudioBuffer)) throw new TypeError("Failed to construct 'OfflineAudioCompletionEvent': Required member is undefined.");
              Object.defineProperty(this, 'renderedBuffer', { value: init.renderedBuffer, enumerable: true });
            }
          }

          class OfflineAudioContext extends BaseAudioContext {
            constructor(channels, length, sampleRate) {
              const options = typeof channels === 'object' && channels !== null ? channels : { numberOfChannels: channels, length, sampleRate };
              if (arguments.length === 0) throw new TypeError("Failed to construct 'OfflineAudioContext': 1 argument required, but only 0 present.");
              const n = options.numberOfChannels === undefined ? 1 : Number(options.numberOfChannels) >>> 0;
              const frames = Number(options.length) >>> 0;
              const rate = Number(options.sampleRate);
              if (n < 1 || n > 32) throw new DOMException(`Failed to construct 'OfflineAudioContext': The number of channels provided (${n}) is outside the range [1, 32].`, 'NotSupportedError');
              if (frames < 1) throw new DOMException(`Failed to construct 'OfflineAudioContext': The number of frames provided (${frames}) is less than the minimum bound (1).`, 'NotSupportedError');
              if (!(rate >= 3000 && rate <= 768000)) throw new DOMException(`Failed to construct 'OfflineAudioContext': The sampleRate provided (${rate}) is outside the range [3000, 768000].`, 'NotSupportedError');
              // AudioBufferData.MaxSamples: the engine renders at most 64 Mi samples over all channels.
              if (n * frames > 67108864) throw new DOMException(`Failed to construct 'OfflineAudioContext': ${n} channels of ${frames} frames are more than the engine renders (67108864 samples).`, 'NotSupportedError');
              let target = null;
              const graphHandle = native.offline(n, rate, (id) => ended(() => target)(id));
              if (graphHandle === null) throw new DOMException("Failed to construct 'OfflineAudioContext': Web Audio is not available.", 'NotSupportedError');
              super(KEY, graphHandle, n);
              target = this;
              Object.assign(self(this), { length: frames, state: 'suspended', started: false, suspends: new Map(), pending: null });
            }
            get length() { return self(this).length; }
            startRendering() {
              const h = self(this);
              if (h.started) return Promise.reject(new DOMException("Failed to execute 'startRendering' on 'OfflineAudioContext': cannot call startRendering more than once", 'InvalidStateError'));
              h.started = true;
              h.state = 'running';
              this.dispatchEvent(new Event('statechange'));
              const channels = self(this).channels;
              h.result = Array.from({ length: channels }, () => new Float32Array(h.length));
              h.done = 0;
              return new Promise((resolve, reject) => {
                // Renders up to the next scheduled suspend (Web Audio 1.3.3), or to the end; a suspend waits for resume().
                const next = () => {
                  const frames = [...h.suspends.keys()].filter((f) => f >= h.done);
                  const target = frames.length ? Math.min(...frames) : h.length;
                  const reached = () => {
                    if (target < h.length) {
                      const suspended = h.suspends.get(target);
                      h.suspends.delete(target);
                      h.state = 'suspended';
                      h.pending = next;
                      this.dispatchEvent(new Event('statechange'));
                      suspended();
                      return;
                    }
                    const buffer = AudioBuffer.wrap(this.sampleRate, h.result);
                    h.state = 'closed';
                    this.dispatchEvent(new Event('statechange'));
                    this.dispatchEvent(new OfflineAudioCompletionEvent('complete', { renderedBuffer: buffer }));
                    resolve(buffer);
                  };
                  h.target = target;
                  if (target === h.done) { reached(); return; }
                  const started = native.render(h.graph, target - h.done, (rendered) => {
                    if (rendered === null) { reject(new DOMException('Rendering failed.', 'InvalidStateError')); return; }
                    rendered.forEach((channel, c) => h.result[c].set(channel.subarray(0, target - h.done), h.done));
                    h.done = target;
                    reached();
                  });
                  if (!started) reject(new DOMException('Rendering failed.', 'InvalidStateError'));
                };
                next();
              });
            }
            resume() {
              const h = self(this);
              if (h.state === 'closed') return Promise.reject(new DOMException("Failed to execute 'resume' on 'OfflineAudioContext': cannot resume a closed offline context.", 'InvalidStateError'));
              if (!h.started) return Promise.reject(new DOMException("Failed to execute 'resume' on 'OfflineAudioContext': cannot resume an offline context that has not started.", 'InvalidStateError'));
              if (h.state === 'suspended' && h.pending) {
                const pending = h.pending;
                h.pending = null;
                h.state = 'running';
                this.dispatchEvent(new Event('statechange'));
                pending();
              }
              return Promise.resolve();
            }
            suspend(suspendTime) {
              const h = self(this);
              const time = Number(suspendTime);
              if (arguments.length === 0) return Promise.reject(new TypeError("Failed to execute 'suspend' on 'OfflineAudioContext': 1 argument required, but only 0 present."));
              if (h.state === 'closed') return Promise.reject(new DOMException("Failed to execute 'suspend' on 'OfflineAudioContext': cannot suspend a closed offline context.", 'InvalidStateError'));
              if (!(time >= 0)) return Promise.reject(new DOMException(`Failed to execute 'suspend' on 'OfflineAudioContext': negative suspend time (${suspendTime}) is not allowed.`, 'InvalidStateError'));
              // The frame is quantized up to a render quantum, as Chrome does.
              const frame = Math.ceil(Math.round(time * this.sampleRate * 1e6) / 1e6 / 128) * 128;
              if (frame >= h.length) return Promise.reject(new DOMException(`Failed to execute 'suspend' on 'OfflineAudioContext': cannot schedule a suspend at frame ${frame} (${time} seconds) because it is greater than or equal to the total render duration of ${h.length} frames.`, 'InvalidStateError'));
              // While a stretch renders, its end is the earliest frame a new suspend can stop at.
              const current = !h.started ? 0 : h.state === 'running' ? h.target : h.done;
              if (frame < current) return Promise.reject(new DOMException(`Failed to execute 'suspend' on 'OfflineAudioContext': cannot schedule a suspend at frame ${frame} (${time} seconds) because it is earlier than the current frame of ${current}.`, 'InvalidStateError'));
              if (h.suspends.has(frame)) return Promise.reject(new DOMException(`Failed to execute 'suspend' on 'OfflineAudioContext': cannot schedule more than one suspend at frame ${frame} (${time} seconds).`, 'InvalidStateError'));
              return new Promise((resolve) => h.suspends.set(frame, resolve));
            }
          }
          handler(OfflineAudioContext.prototype, 'complete');

          for (const [name, value] of Object.entries({
            BaseAudioContext, AudioContext, OfflineAudioContext, OfflineAudioCompletionEvent, AudioBuffer, PeriodicWave, AudioParam, AudioListener,
            AudioNode, AudioDestinationNode, AudioScheduledSourceNode, GainNode, OscillatorNode, AudioBufferSourceNode, ConstantSourceNode,
            BiquadFilterNode, IIRFilterNode, DelayNode, DynamicsCompressorNode, ConvolverNode, WaveShaperNode, StereoPannerNode, PannerNode,
            AnalyserNode, ChannelSplitterNode, ChannelMergerNode, AudioWorklet, AudioWorkletNode, AudioParamMap,
            MediaElementAudioSourceNode, MediaStreamAudioSourceNode, MediaStreamTrackAudioSourceNode, MediaStreamAudioDestinationNode,
          })) define(name, value);
        })
        """;
}
