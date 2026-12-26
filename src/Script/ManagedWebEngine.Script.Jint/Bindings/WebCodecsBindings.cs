using System.Runtime.InteropServices;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Interop;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Media;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>
/// WebCodecs (#1512) of a realm with a document: VideoDecoder, VideoEncoder, AudioDecoder and AudioEncoder with
/// <c>isConfigSupported</c>, EncodedVideoChunk, EncodedAudioChunk, VideoFrame and AudioData, written in JavaScript
/// (<see cref="Source"/>) on the host's codecs (<see cref="IScriptHost.IsCodecSupported"/>, <see cref="IScriptHost.CreateCodec"/>).
/// The codec's state machine (configure, decode or encode, flush, reset, close, the queue sizes and the dequeue event) follows
/// the WebCodecs specification; the work runs in the backend, its outputs come back as tasks. Pixels cross as Uint8Arrays:
/// a decoded frame is BGRX, a frame from a buffer keeps its format (I420, RGBA, RGBX, BGRA, BGRX), a frame of a canvas or an
/// image or a video is BGRA. A VideoFrame can be drawn with <c>drawImage</c> (the canvas bindings call the function the
/// install script returns, <see cref="CanvasBindings.VideoFrameRgba"/>) and made from a canvas, an image or a video.
/// Only in a secure context, as WebCodecs' interfaces are <c>[SecureContext]</c>.
/// </summary>
internal sealed class WebCodecsBindings
{
    /// <summary>The script URL of the WebCodecs interfaces' JavaScript; never a page position.</summary>
    public const string SourceUrl = "managedwebengine:webcodecs-bindings";

    private const string Source = """
        (function (native) {
          'use strict';
          const g = globalThis;
          const define = (name, value) => Object.defineProperty(g, name, { value, writable: true, enumerable: false, configurable: true });
          const tag = (C, name) => Object.defineProperty(C.prototype, Symbol.toStringTag, { value: name, configurable: true });
          const priv = new WeakMap();
          const P = (o) => { const s = priv.get(o); if (s === undefined) throw new TypeError('Illegal invocation'); return s; };
          const domError = (name, message) => new DOMException(message, name);
          const fail = (iface, method, message) => `Failed to execute '${method}' on '${iface}': ${message}`;

          // A copy of a BufferSource's bytes; a TypeError for anything else.
          function copyBytes(source, what) {
            if (source instanceof ArrayBuffer) return new Uint8Array(source.slice(0));
            if (ArrayBuffer.isView(source)) return new Uint8Array(source.buffer.slice(source.byteOffset, source.byteOffset + source.byteLength));
            throw new TypeError(`${what} is not of type '(ArrayBuffer or ArrayBufferView)'.`);
          }
          // A byte view on a BufferSource to write into.
          function viewBytes(target, what) {
            if (target instanceof ArrayBuffer) return new Uint8Array(target);
            if (ArrayBuffer.isView(target)) return new Uint8Array(target.buffer, target.byteOffset, target.byteLength);
            throw new TypeError(`${what} is not of type '(ArrayBuffer or ArrayBufferView)'.`);
          }
          const timestampOf = (init, iface) => {
            if (init.timestamp === undefined) throw new TypeError(fail(iface, 'constructor', "required member timestamp is undefined."));
            const t = Number(init.timestamp);
            if (!Number.isFinite(t)) throw new TypeError(fail(iface, 'constructor', 'timestamp is not finite.'));
            return Math.trunc(t);
          };
          const durationOf = (value) => value === undefined || value === null ? null : Math.trunc(Number(value));

          // ---- EncodedVideoChunk, EncodedAudioChunk ----
          function chunkClass(iface) {
            class Chunk {
              constructor(init) {
                if (init === null || typeof init !== 'object') throw new TypeError(fail(iface, 'constructor', 'parameter 1 is not of type init.'));
                if (init.type !== 'key' && init.type !== 'delta') throw new TypeError(fail(iface, 'constructor', `The provided value '${init.type}' is not a valid enum value of type EncodedChunkType.`));
                const timestamp = timestampOf(init, iface);
                if (init.data === undefined) throw new TypeError(fail(iface, 'constructor', 'required member data is undefined.'));
                priv.set(this, { type: init.type, timestamp, duration: durationOf(init.duration), data: copyBytes(init.data, 'data') });
              }
              get type() { return P(this).type; }
              get timestamp() { return P(this).timestamp; }
              get duration() { return P(this).duration; }
              get byteLength() { return P(this).data.byteLength; }
              copyTo(destination) {
                const s = P(this), view = viewBytes(destination, 'destination');
                if (view.byteLength < s.data.byteLength) throw new TypeError(fail(iface, 'copyTo', 'destination is not large enough.'));
                view.set(s.data);
              }
            }
            tag(Chunk, iface);
            return Chunk;
          }
          const EncodedVideoChunk = chunkClass('EncodedVideoChunk');
          const EncodedAudioChunk = chunkClass('EncodedAudioChunk');
          const makeChunk = (C, key, timestamp, duration, data) => {
            const chunk = Object.create(C.prototype);
            priv.set(chunk, { type: key ? 'key' : 'delta', timestamp, duration, data });
            return chunk;
          };

          // ---- VideoFrame ----
          const RGB_FORMATS = ['RGBA', 'RGBX', 'BGRA', 'BGRX'];
          const planesOf = (format, w, h) => format === 'I420'
            ? [[w, w * h], [Math.ceil(w / 2), Math.ceil(w / 2) * Math.ceil(h / 2)], [Math.ceil(w / 2), Math.ceil(w / 2) * Math.ceil(h / 2)]]
            : [[w * 4, w * 4 * h]];
          const sizeOf = (format, w, h) => planesOf(format, w, h).reduce((sum, [, bytes]) => sum + bytes, 0);
          const live = (frame, method) => { const s = P(frame); if (s.closed) throw domError('InvalidStateError', fail('VideoFrame', method, 'VideoFrame is closed.')); return s; };
          class DOMRectReadOnlyLike {
            constructor(x, y, width, height) { Object.assign(this, { x, y, width, height, top: y, left: x, right: x + width, bottom: y + height }); }
          }
          const rectOf = (s) => typeof DOMRectReadOnly === 'function'
            ? new DOMRectReadOnly(0, 0, s.codedWidth, s.codedHeight) : new DOMRectReadOnlyLike(0, 0, s.codedWidth, s.codedHeight);

          class VideoFrame {
            constructor(image, init = {}) {
              if (init === null || typeof init !== 'object') init = {};
              let state;
              if (image instanceof VideoFrame) {
                const s = live(image, 'constructor');
                state = { ...s, timestamp: init.timestamp !== undefined ? Math.trunc(Number(init.timestamp)) : s.timestamp,
                  duration: init.duration !== undefined ? durationOf(init.duration) : s.duration };
              } else if (image instanceof ArrayBuffer || ArrayBuffer.isView(image)) {
                const format = init.format;
                if (format !== 'I420' && !RGB_FORMATS.includes(format)) {
                  if (typeof format === 'string' && ['I420A', 'I422', 'I444', 'NV12'].includes(format)) throw domError('NotSupportedError', fail('VideoFrame', 'constructor', `The format ${format} is not supported.`));
                  throw new TypeError(fail('VideoFrame', 'constructor', `The provided value '${format}' is not a valid enum value of type VideoPixelFormat.`));
                }
                const w = init.codedWidth >>> 0, h = init.codedHeight >>> 0;
                if (w === 0 || h === 0) throw new TypeError(fail('VideoFrame', 'constructor', 'codedWidth and codedHeight must be positive.'));
                const data = copyBytes(image, 'data');
                if (data.byteLength < sizeOf(format, w, h)) throw new TypeError(fail('VideoFrame', 'constructor', 'data is not large enough.'));
                state = { format, codedWidth: w, codedHeight: h, data: data.subarray(0, sizeOf(format, w, h)), timestamp: timestampOf(init, 'VideoFrame'), duration: durationOf(init.duration) };
              } else if ((typeof HTMLCanvasElement === 'function' && image instanceof HTMLCanvasElement)
                  || (typeof HTMLImageElement === 'function' && image instanceof HTMLImageElement)
                  || (typeof HTMLVideoElement === 'function' && image instanceof HTMLVideoElement)) {
                const video = typeof HTMLVideoElement === 'function' && image instanceof HTMLVideoElement;
                const pixels = native.fromImage(image);
                if (pixels === null) throw domError('InvalidStateError', fail('VideoFrame', 'constructor', video ? 'The video has no frame yet.' : 'The image argument is not usable.'));
                // A video's frame takes the element's current position as its timestamp unless init names one.
                if (init.timestamp === undefined && !video) throw new TypeError(fail('VideoFrame', 'constructor', 'required member timestamp is undefined.'));
                const timestamp = init.timestamp === undefined ? Math.trunc(image.currentTime * 1e6) : timestampOf(init, 'VideoFrame');
                state = { format: video ? 'BGRX' : 'BGRA', codedWidth: pixels.width, codedHeight: pixels.height, data: pixels.data, timestamp, duration: durationOf(init.duration) };
              } else {
                throw new TypeError(fail('VideoFrame', 'constructor', "The provided value is not of type '(HTMLCanvasElement or HTMLImageElement or HTMLVideoElement or VideoFrame or BufferSource)'."));
              }
              const displayWidth = init.displayWidth !== undefined ? init.displayWidth >>> 0 : state.codedWidth;
              const displayHeight = init.displayHeight !== undefined ? init.displayHeight >>> 0 : state.codedHeight;
              priv.set(this, { ...state, displayWidth, displayHeight, closed: false });
            }
            get format() { const s = P(this); return s.closed ? null : s.format; }
            get codedWidth() { const s = P(this); return s.closed ? 0 : s.codedWidth; }
            get codedHeight() { const s = P(this); return s.closed ? 0 : s.codedHeight; }
            get displayWidth() { const s = P(this); return s.closed ? 0 : s.displayWidth; }
            get displayHeight() { const s = P(this); return s.closed ? 0 : s.displayHeight; }
            get codedRect() { const s = P(this); return s.closed ? null : rectOf(s); }
            get visibleRect() { const s = P(this); return s.closed ? null : rectOf(s); }
            get timestamp() { return P(this).timestamp; }
            get duration() { return P(this).duration; }
            get colorSpace() { return { primaries: 'bt709', transfer: 'bt709', matrix: P(this).format === 'I420' ? 'bt709' : 'rgb', fullRange: P(this).format !== 'I420' }; }
            allocationSize() { const s = live(this, 'allocationSize'); return sizeOf(s.format, s.codedWidth, s.codedHeight); }
            copyTo(destination, options = {}) {
              let s;
              try { s = live(this, 'copyTo'); } catch (e) { return Promise.reject(e); }
              const view = viewBytes(destination, 'destination');
              if (view.byteLength < s.data.byteLength) return Promise.reject(new TypeError(fail('VideoFrame', 'copyTo', 'destination is not large enough.')));
              view.set(s.data);
              let offset = 0;
              const layout = planesOf(s.format, s.codedWidth, s.codedHeight).map(([stride, bytes]) => { const plane = { offset, stride }; offset += bytes; return plane; });
              return Promise.resolve(layout);
            }
            clone() { live(this, 'clone'); return new VideoFrame(this, {}); }
            close() { const s = P(this); s.closed = true; s.data = null; }
          }
          tag(VideoFrame, 'VideoFrame');
          // The canvas bindings' drawImage (returned by this script, never on the page's globals): a frame's pixels as RGBA,
          // null once closed, undefined for anything else.
          const videoFrameRgba = (frame) => {
            const s = priv.get(frame);
            if (s === undefined || s.codedWidth === undefined) return undefined; // only a VideoFrame's state has codedWidth
            return s.closed ? null : { data: native.toRgba(s.format, s.data, s.codedWidth, s.codedHeight), width: s.codedWidth, height: s.codedHeight };
          };
          const makeFrame = (format, width, height, data, timestamp, duration) => {
            const frame = Object.create(VideoFrame.prototype);
            priv.set(frame, { format, codedWidth: width, codedHeight: height, displayWidth: width, displayHeight: height, data, timestamp, duration, closed: false });
            return frame;
          };

          // ---- AudioData ----
          const SAMPLE_FORMATS = { 'u8': 1, 's16': 2, 's32': 4, 'f32': 4, 'u8-planar': 1, 's16-planar': 2, 's32-planar': 4, 'f32-planar': 4 };
          // The samples of a buffer in a format as interleaved f32.
          function toF32(format, bytes, frames, channels) {
            const out = new Float32Array(frames * channels), planar = format.endsWith('-planar'), base = format.replace('-planar', '');
            const dv = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength), size = SAMPLE_FORMATS[format];
            for (let f = 0; f < frames; f++) for (let c = 0; c < channels; c++) {
              const at = (planar ? c * frames + f : f * channels + c) * size;
              out[f * channels + c] = base === 'f32' ? dv.getFloat32(at, true) : base === 's16' ? dv.getInt16(at, true) / 32768
                : base === 's32' ? dv.getInt32(at, true) / 2147483648 : (dv.getUint8(at) - 128) / 128;
            }
            return out;
          }
          const audioLive = (data, method) => { const s = P(data); if (s.closed) throw domError('InvalidStateError', fail('AudioData', method, 'AudioData is closed.')); return s; };
          function audioCopy(s, options, method) {
            if (options === null || typeof options !== 'object' || options.planeIndex === undefined) throw new TypeError(fail('AudioData', method, 'required member planeIndex is undefined.'));
            const format = options.format ?? s.format;
            if (!(format in SAMPLE_FORMATS)) throw new TypeError(fail('AudioData', method, `The provided value '${format}' is not a valid enum value of type AudioSampleFormat.`));
            const planar = format.endsWith('-planar'), plane = options.planeIndex >>> 0;
            if (plane >= (planar ? s.channels : 1)) throw new RangeError(fail('AudioData', method, 'planeIndex is out of range.'));
            const frameOffset = (options.frameOffset ?? 0) >>> 0;
            if (frameOffset >= s.frames && s.frames > 0) throw new RangeError(fail('AudioData', method, 'frameOffset is out of range.'));
            const frameCount = options.frameCount !== undefined ? options.frameCount >>> 0 : s.frames - frameOffset;
            if (frameOffset + frameCount > s.frames) throw new RangeError(fail('AudioData', method, 'frameCount is out of range.'));
            return { format, planar, plane, frameOffset, frameCount, bytes: frameCount * (planar ? 1 : s.channels) * SAMPLE_FORMATS[format] };
          }
          class AudioData {
            constructor(init) {
              if (init === null || typeof init !== 'object') throw new TypeError(fail('AudioData', 'constructor', 'parameter 1 is not of type AudioDataInit.'));
              if (!(init.format in SAMPLE_FORMATS)) throw new TypeError(fail('AudioData', 'constructor', `The provided value '${init.format}' is not a valid enum value of type AudioSampleFormat.`));
              const sampleRate = Number(init.sampleRate), frames = init.numberOfFrames >>> 0, channels = init.numberOfChannels >>> 0;
              if (!(sampleRate > 0) || frames === 0 || channels === 0) throw new TypeError(fail('AudioData', 'constructor', 'sampleRate, numberOfFrames and numberOfChannels must be positive.'));
              const timestamp = timestampOf(init, 'AudioData');
              const bytes = copyBytes(init.data, 'data');
              if (bytes.byteLength < frames * channels * SAMPLE_FORMATS[init.format]) throw new TypeError(fail('AudioData', 'constructor', 'data is not large enough.'));
              priv.set(this, { format: init.format, sampleRate, frames, channels, timestamp, samples: toF32(init.format, bytes, frames, channels), closed: false });
            }
            get format() { const s = P(this); return s.closed ? null : s.format; }
            get sampleRate() { const s = P(this); return s.closed ? 0 : s.sampleRate; }
            get numberOfFrames() { const s = P(this); return s.closed ? 0 : s.frames; }
            get numberOfChannels() { const s = P(this); return s.closed ? 0 : s.channels; }
            get duration() { const s = P(this); return s.closed ? 0 : Math.trunc(s.frames * 1e6 / s.sampleRate); }
            get timestamp() { return P(this).timestamp; }
            allocationSize(options) { return audioCopy(audioLive(this, 'allocationSize'), options, 'allocationSize').bytes; }
            copyTo(destination, options) {
              const s = audioLive(this, 'copyTo'), c = audioCopy(s, options, 'copyTo'), view = viewBytes(destination, 'destination');
              if (view.byteLength < c.bytes) throw new RangeError(fail('AudioData', 'copyTo', 'destination is not large enough.'));
              const dv = new DataView(view.buffer, view.byteOffset, view.byteLength), size = SAMPLE_FORMATS[c.format], base = c.format.replace('-planar', '');
              let at = 0;
              for (let f = c.frameOffset; f < c.frameOffset + c.frameCount; f++) {
                for (let ch = c.planar ? c.plane : 0; ch < (c.planar ? c.plane + 1 : s.channels); ch++, at += size) {
                  const v = Math.max(-1, Math.min(1, s.samples[f * s.channels + ch]));
                  if (base === 'f32') dv.setFloat32(at, s.samples[f * s.channels + ch], true);
                  else if (base === 's16') dv.setInt16(at, Math.round(v < 0 ? v * 32768 : v * 32767), true);
                  else if (base === 's32') dv.setInt32(at, Math.round(v < 0 ? v * 2147483648 : v * 2147483647), true);
                  else dv.setUint8(at, Math.round(v * 127 + 128));
                }
              }
            }
            clone() { const s = audioLive(this, 'clone'); const copy = Object.create(AudioData.prototype); priv.set(copy, { ...s }); return copy; }
            close() { const s = P(this); s.closed = true; s.samples = null; }
          }
          tag(AudioData, 'AudioData');
          const makeAudio = (sampleRate, channels, frames, samples, timestamp) => {
            const data = Object.create(AudioData.prototype);
            priv.set(data, { format: 'f32', sampleRate, frames, channels, timestamp, samples, closed: false });
            return data;
          };

          // ---- The codecs ----
          const KINDS = {
            VideoDecoder: { video: true, decoder: true, queue: 'decodeQueueSize' },
            AudioDecoder: { video: false, decoder: true, queue: 'decodeQueueSize' },
            VideoEncoder: { video: true, decoder: false, queue: 'encodeQueueSize' },
            AudioEncoder: { video: false, decoder: false, queue: 'encodeQueueSize' },
          };
          // A valid configuration as the host's record, or a TypeError message (WebCodecs' "valid ... config" checks).
          function checkConfig(iface, config) {
            if (config === null || typeof config !== 'object') return 'config is not an object.';
            const k = KINDS[iface];
            if (typeof config.codec !== 'string' && !(config.codec instanceof String)) return 'required member codec is undefined.';
            // Only an empty or blank codec is invalid; the string itself goes on as written (isConfigSupported judges it).
            if (String(config.codec).trim() === '') return 'Invalid codec; codec is required.';
            const out = { codec: String(config.codec) };
            if (k.video && k.decoder) {
              for (const m of ['codedWidth', 'codedHeight', 'displayAspectWidth', 'displayAspectHeight']) if (config[m] !== undefined) {
                out[m] = config[m] >>> 0; if (out[m] === 0) return `Invalid ${m}.`;
              }
              if ((out.codedWidth === undefined) !== (out.codedHeight === undefined)) return 'codedWidth and codedHeight must be set together.';
            }
            if (k.video && !k.decoder) {
              for (const m of ['width', 'height']) { if (config[m] === undefined) return `required member ${m} is undefined.`; out[m] = config[m] >>> 0; if (out[m] === 0) return `Invalid ${m}.`; }
              for (const m of ['displayWidth', 'displayHeight']) if (config[m] !== undefined) { out[m] = config[m] >>> 0; if (out[m] === 0) return `Invalid ${m}.`; }
              if (config.framerate !== undefined) { out.framerate = Number(config.framerate); if (!(out.framerate > 0)) return 'Invalid framerate.'; }
              if (config.avc !== undefined) out.avc = { format: config.avc?.format ?? 'avc' };
              for (const m of ['latencyMode', 'bitrateMode', 'hardwareAcceleration', 'alpha', 'scalabilityMode', 'contentHint']) if (config[m] !== undefined) out[m] = config[m];
            }
            if (!k.video) {
              if (config.sampleRate === undefined) return 'required member sampleRate is undefined.';
              if (config.numberOfChannels === undefined) return 'required member numberOfChannels is undefined.';
              out.sampleRate = config.sampleRate >>> 0; out.numberOfChannels = config.numberOfChannels >>> 0;
              if (out.sampleRate === 0 || out.numberOfChannels === 0) return 'Invalid sampleRate or numberOfChannels.';
            }
            if (!k.decoder && config.bitrate !== undefined) { out.bitrate = Number(config.bitrate); if (!(out.bitrate > 0)) return 'Invalid bitrate.'; }
            if (k.decoder && config.description !== undefined) {
              try { out.description = copyBytes(config.description, 'description'); } catch (e) { return e.message; }
            }
            if (k.decoder && config.hardwareAcceleration !== undefined) out.hardwareAcceleration = config.hardwareAcceleration;
            if (k.decoder && config.optimizeForLatency !== undefined) out.optimizeForLatency = !!config.optimizeForLatency;
            return out;
          }

          function codecClass(iface) {
            const k = KINDS[iface];
            class Codec extends EventTarget {
              constructor(init) {
                super();
                if (init === null || typeof init !== 'object') throw new TypeError(fail(iface, 'constructor', 'parameter 1 is not of type init.'));
                if (typeof init.output !== 'function') throw new TypeError(fail(iface, 'constructor', "required member output is undefined or not a function."));
                if (typeof init.error !== 'function') throw new TypeError(fail(iface, 'constructor', "required member error is undefined or not a function."));
                priv.set(this, { output: init.output, error: init.error, state: 'unconfigured', queue: 0, handle: null, keyRequired: true,
                  flushes: new Map(), nextFlush: 1, config: null, sentConfig: false, sentDescription: '', retiring: [], ondequeue: null, dequeueScheduled: false });
              }
              get state() { return P(this).state; }
              get [k.queue]() { return P(this).queue; }
              get ondequeue() { return P(this).ondequeue; }
              set ondequeue(v) { P(this).ondequeue = typeof v === 'function' ? v : null; }
              configure(config) {
                const s = P(this);
                const checked = checkConfig(iface, config);
                if (typeof checked === 'string') throw new TypeError(fail(iface, 'configure', checked));
                if (s.state === 'closed') throw domError('InvalidStateError', fail(iface, 'configure', 'Cannot call \'configure\' on a closed codec.'));
                if (s.handle !== null && s.state === 'configured') {
                  // configure() queues behind the inputs and flushes before it (WebCodecs' control message queue): the old
                  // backend codec is flushed (id 0) and keeps delivering until then, before any output of the new one.
                  native.flush(s.handle, 0);
                  s.retiring.push({ handle: s.handle, config: s.config, sentConfig: s.sentConfig, sentDescription: s.sentDescription });
                } else if (s.handle !== null) {
                  native.close(s.handle);
                }
                s.handle = null;
                s.state = 'configured'; s.keyRequired = true; s.config = checked; s.sentConfig = false; s.sentDescription = '';
                const handle = native.create(iface, checked, () => drain(this));
                if (handle === null) {
                  // Unsupported: the codec closes with a NotSupportedError, from a task as the specification's control message.
                  setTimeout(() => { if (s.config === checked && s.state === 'configured') closeWith(this, domError('NotSupportedError', `${iface} does not support this configuration on this system: ${checked.codec}`)); }, 0);
                  return;
                }
                s.handle = handle;
              }
              reset() {
                const s = P(this);
                if (s.state === 'closed') throw domError('InvalidStateError', fail(iface, 'reset', 'Cannot call \'reset\' on a closed codec.'));
                resetWith(this, domError('AbortError', 'Aborted due to reset.'));
              }
              close() {
                const s = P(this);
                if (s.state === 'closed') throw domError('InvalidStateError', fail(iface, 'close', 'Cannot call \'close\' on a closed codec.'));
                closeWith(this, domError('AbortError', 'Aborted due to close.'));
              }
              flush() {
                const s = P(this);
                if (s.state !== 'configured') return Promise.reject(domError('InvalidStateError', fail(iface, 'flush', `Cannot call 'flush' on a${s.state === 'closed' ? ' closed' : 'n unconfigured'} codec.`)));
                s.keyRequired = true;
                return new Promise((resolve, reject) => {
                  const id = s.nextFlush++;
                  s.flushes.set(id, { resolve, reject });
                  if (s.handle !== null) native.flush(s.handle, id);
                });
              }
              static isConfigSupported(config) {
                const checked = checkConfig(iface, config);
                if (typeof checked === 'string') return Promise.reject(new TypeError(fail(iface, 'isConfigSupported', checked)));
                return Promise.resolve({ supported: native.supported(iface, checked), config: checked });
              }
            }
            if (k.decoder) {
              Codec.prototype.decode = function decode(chunk) {
                const s = P(this);
                const Chunk = k.video ? EncodedVideoChunk : EncodedAudioChunk;
                if (!(chunk instanceof Chunk)) throw new TypeError(fail(iface, 'decode', `parameter 1 is not of type '${k.video ? 'EncodedVideoChunk' : 'EncodedAudioChunk'}'.`));
                if (s.state !== 'configured') throw domError('InvalidStateError', fail(iface, 'decode', `Cannot call 'decode' on a${s.state === 'closed' ? ' closed' : 'n unconfigured'} codec.`));
                const c = P(chunk);
                if (s.keyRequired && c.type !== 'key') throw domError('DataError', fail(iface, 'decode', 'A key frame is required after configure() or flush().'));
                s.keyRequired = false;
                enqueued(this);
                if (s.handle !== null) native.decode(s.handle, c.type === 'key', c.timestamp, c.duration, c.data);
              };
            } else if (k.video) {
              Codec.prototype.encode = function encode(frame, options = {}) {
                const s = P(this);
                if (!(frame instanceof VideoFrame)) throw new TypeError(fail(iface, 'encode', "parameter 1 is not of type 'VideoFrame'."));
                if (s.state !== 'configured') throw domError('InvalidStateError', fail(iface, 'encode', `Cannot call 'encode' on a${s.state === 'closed' ? ' closed' : 'n unconfigured'} codec.`));
                const f = live(frame, 'encode');
                enqueued(this);
                if (s.handle !== null) native.encodeVideo(s.handle, f.format, f.data, f.codedWidth, f.codedHeight, f.timestamp, f.duration, !!(options && options.keyFrame));
              };
            } else {
              Codec.prototype.encode = function encode(data) {
                const s = P(this);
                if (!(data instanceof AudioData)) throw new TypeError(fail(iface, 'encode', "parameter 1 is not of type 'AudioData'."));
                if (s.state !== 'configured') throw domError('InvalidStateError', fail(iface, 'encode', `Cannot call 'encode' on a${s.state === 'closed' ? ' closed' : 'n unconfigured'} codec.`));
                const a = audioLive(data, 'encode');
                enqueued(this);
                if (s.handle !== null) native.encodeAudio(s.handle, new Uint8Array(a.samples.buffer, a.samples.byteOffset, a.samples.byteLength), a.sampleRate, a.channels, a.frames, a.timestamp);
              };
            }
            tag(Codec, iface);
            return Codec;
          }

          // The queue size grows with every input and shrinks once the codec took it (a microtask later), then "dequeue" fires.
          function enqueued(codec) {
            const s = P(codec);
            s.queue++;
            queueMicrotask(() => {
              if (s.queue === 0) return;
              s.queue--;
              if (s.dequeueScheduled) return;
              s.dequeueScheduled = true;
              setTimeout(() => {
                s.dequeueScheduled = false;
                const event = new Event('dequeue');
                codec.dispatchEvent(event);
                if (s.ondequeue !== null) s.ondequeue.call(codec, event);
              }, 0);
            });
          }
          function resetWith(codec, exception) {
            const s = P(codec);
            s.state = 'unconfigured'; s.queue = 0; s.keyRequired = true; s.config = null;
            if (s.handle !== null) native.reset(s.handle);
            for (const old of s.retiring.splice(0)) native.close(old.handle);
            const pending = [...s.flushes.values()];
            s.flushes.clear();
            for (const { reject } of pending) reject(exception);
          }
          function closeWith(codec, exception) {
            const s = P(codec);
            resetWith(codec, exception);
            if (s.handle !== null) { native.close(s.handle); s.handle = null; }
            s.state = 'closed';
            if (exception.name !== 'AbortError') s.error.call(undefined, exception);
          }
          // The host's outputs of one codec, in order: those of a codec replaced by configure() first, until its flush (id 0)
          // came; meanwhile the new codec's outputs wait in the host.
          function drain(codec) {
            const s = P(codec);
            for (;;) {
              // The source of the next output: the oldest replaced codec, else the current one (its config and sent state).
              const from = s.retiring.length > 0 ? s.retiring[0] : s;
              const out = from.handle === null ? null : native.take(from.handle);
              if (out === null) return;
              if (out.error !== undefined) { closeWith(codec, domError('EncodingError', out.error)); return; }
              if (out.flushed !== undefined) {
                if (out.flushed === 0 && from !== s) { native.close(from.handle); s.retiring.shift(); continue; }
                const pending = s.flushes.get(out.flushed);
                if (pending !== undefined) { s.flushes.delete(out.flushed); pending.resolve(); }
                continue;
              }
              if (out.frame !== undefined) s.output.call(undefined, makeFrame('BGRX', out.width, out.height, out.frame, out.timestamp, out.duration));
              else if (out.audio !== undefined) s.output.call(undefined, makeAudio(out.sampleRate, out.channels, out.frames, new Float32Array(out.audio.buffer), out.timestamp));
              else if (out.chunk !== undefined) {
                const chunk = makeChunk(KINDS[codecName(codec)].video ? EncodedVideoChunk : EncodedAudioChunk, out.key, out.timestamp, out.duration, out.chunk);
                const metadata = {};
                // The decoder configuration with the first chunk and when the description changed (an H.264 encoder in avc
                // format hands its avcC with every chunk).
                const description = out.description === undefined ? '' : Array.prototype.join.call(out.description, ',');
                if (!from.sentConfig || description !== from.sentDescription) {
                  const decoderConfig = { codec: from.config.codec };
                  if (from.config.width !== undefined) { decoderConfig.codedWidth = from.config.width; decoderConfig.codedHeight = from.config.height; }
                  if (from.config.sampleRate !== undefined) { decoderConfig.sampleRate = from.config.sampleRate; decoderConfig.numberOfChannels = from.config.numberOfChannels; }
                  if (out.description !== undefined) decoderConfig.description = out.description;
                  metadata.decoderConfig = decoderConfig;
                  from.sentConfig = true;
                  from.sentDescription = description;
                }
                s.output.call(undefined, chunk, metadata);
              }
            }
          }
          const names = new Map();
          const codecName = (codec) => names.get(Object.getPrototypeOf(codec).constructor) ?? names.get(Object.getPrototypeOf(Object.getPrototypeOf(codec)).constructor);
          for (const iface of Object.keys(KINDS)) {
            const C = codecClass(iface);
            names.set(C, iface);
            define(iface, C);
          }
          define('EncodedVideoChunk', EncodedVideoChunk);
          define('EncodedAudioChunk', EncodedAudioChunk);
          define('VideoFrame', VideoFrame);
          define('AudioData', AudioData);
          return videoFrameRgba;
        })
        """;

    // Parsed once per process: every realm with a document evaluates the same script.
    private static readonly Prepared<Acornima.Ast.Script> Prepared = Engine.PrepareScript(Source, SourceUrl);

    private readonly Engine _engine;
    private readonly IScriptHost _host;
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<ObjectInstance, IScriptCodec> _codecs = new();

    public WebCodecsBindings(Engine engine, IScriptHost host, CanvasBindings canvas)
    {
        _engine = engine;
        _host = host;
        var native = new JsObject(engine);
        Set(native, "supported", args => _host.IsCodecSupported(Config(TypeConverter.ToString(args[0]), args[1])));
        Set(native, "create", args =>
        {
            var codec = _host.CreateCodec(Config(TypeConverter.ToString(args[0]), args[1]), new JintRealm.JintCallback(args[2], [], null));
            if (codec is null)
            {
                return JsValue.Null;
            }

            var handle = new JsObject(_engine);
            _codecs.Add(handle, codec);
            return handle;
        });
        Set(native, "decode", args =>
        {
            Codec(args[0]).Decode(new EncodedMediaChunk(TypeConverter.ToBoolean(args[1]), Long(args[2]), NullableLong(args[3]), args[4].AsUint8Array()));
            return JsValue.Undefined;
        });
        Set(native, "encodeVideo", args =>
        {
            int width = I(args[3]), height = I(args[4]);
            var pixels = ToBgra(TypeConverter.ToString(args[1]), args[2].AsUint8Array(), width, height, premultiply: true);
            Codec(args[0]).Encode(new CodecVideoFrame(width, height, width * 4, pixels, Long(args[5]), NullableLong(args[6])), TypeConverter.ToBoolean(args[7]));
            return JsValue.Undefined;
        });
        Set(native, "encodeAudio", args =>
        {
            var samples = MemoryMarshal.Cast<byte, float>(args[1].AsUint8Array()).ToArray();
            Codec(args[0]).Encode(new CodecAudioData(I(args[2]), I(args[3]), I(args[4]), samples, Long(args[5])));
            return JsValue.Undefined;
        });
        Set(native, "flush", args =>
        {
            Codec(args[0]).Flush(I(args[1]));
            return JsValue.Undefined;
        });
        Set(native, "reset", args =>
        {
            Codec(args[0]).Reset();
            return JsValue.Undefined;
        });
        Set(native, "close", args =>
        {
            Codec(args[0]).Close();
            return JsValue.Undefined;
        });
        Set(native, "take", args => Codec(args[0]).TakeOutput() is { } output ? Output(output) : JsValue.Null);
        Set(native, "fromImage", args =>
        {
            if (args[0] is not NodeWrapper { Node: Element element } || _host.GetCanvasImageSource(element) is not { } bitmap)
            {
                return JsValue.Null;
            }

            // The canvas's premultiplied BGRA, unpremultiplied as VideoFrame's BGRA.
            var pixels = new byte[bitmap.Width * bitmap.Height * 4];
            for (var y = 0; y < bitmap.Height; y++)
            {
                for (var x = 0; x < bitmap.Width; x++)
                {
                    int from = y * bitmap.Stride + x * 4, to = (y * bitmap.Width + x) * 4;
                    var a = bitmap.Pixels.Span[from + 3];
                    for (var c = 0; c < 3; c++)
                    {
                        pixels[to + c] = a == 0 ? (byte)0 : (byte)Math.Min(255, (bitmap.Pixels.Span[from + c] * 255 + a / 2) / a);
                    }

                    pixels[to + 3] = a;
                }
            }

            var result = new JsObject(_engine);
            result.Set("data", _engine.Intrinsics.Uint8Array.Construct(pixels));
            result.Set("width", bitmap.Width);
            result.Set("height", bitmap.Height);
            return result;
        });
        Set(native, "toRgba", args =>
        {
            int width = I(args[2]), height = I(args[3]);
            var bgra = ToBgra(TypeConverter.ToString(args[0]), args[1].AsUint8Array(), width, height, premultiply: false);
            for (var i = 0; i < bgra.Length; i += 4)
            {
                (bgra[i], bgra[i + 2]) = (bgra[i + 2], bgra[i]);
            }

            return _engine.Intrinsics.Uint8ClampedArray.Construct(bgra);
        });
        var install = engine.Evaluate(Prepared);
        canvas.VideoFrameRgba = engine.Call(install, native);
    }

    private void Set(JsObject native, string name, Func<JsValue[], JsValue> body) =>
        native.Set(name, new ClrFunction(_engine, name, (_, args) => body(args)));

    private IScriptCodec Codec(JsValue handle) =>
        handle is ObjectInstance o && _codecs.TryGetValue(o, out var codec) ? codec : throw new JavaScriptException("Illegal invocation");

    private JsValue Output(ScriptCodecOutput output)
    {
        var result = new JsObject(_engine);
        if (output.Error is { } error)
        {
            result.Set("error", error);
        }
        else if (output.Flushed is { } id)
        {
            result.Set("flushed", id);
        }
        else if (output.Frame is { } frame)
        {
            // Packed BGRX rows: VideoFrame's layout has no padding.
            var pixels = new byte[frame.Width * frame.Height * 4];
            for (var y = 0; y < frame.Height; y++)
            {
                frame.Pixels.Span.Slice(y * frame.Stride, frame.Width * 4).CopyTo(pixels.AsSpan(y * frame.Width * 4));
            }

            result.Set("frame", _engine.Intrinsics.Uint8Array.Construct(pixels));
            result.Set("width", frame.Width);
            result.Set("height", frame.Height);
            result.Set("timestamp", frame.Timestamp);
            result.Set("duration", frame.Duration is { } d ? d : JsValue.Null);
        }
        else if (output.Audio is { } audio)
        {
            result.Set("audio", _engine.Intrinsics.Uint8Array.Construct(MemoryMarshal.AsBytes(audio.Samples.Span).ToArray()));
            result.Set("sampleRate", audio.SampleRate);
            result.Set("channels", audio.Channels);
            result.Set("frames", audio.Frames);
            result.Set("timestamp", audio.Timestamp);
        }
        else if (output.Chunk is { } chunk)
        {
            result.Set("chunk", _engine.Intrinsics.Uint8Array.Construct(chunk.Data.ToArray()));
            result.Set("key", chunk.Key);
            result.Set("timestamp", chunk.Timestamp);
            result.Set("duration", chunk.Duration is { } d ? d : JsValue.Null);
            if (!output.Description.IsEmpty)
            {
                result.Set("description", _engine.Intrinsics.Uint8Array.Construct(output.Description.ToArray()));
            }
        }

        return result;
    }

    /// <summary>The host's record of a configuration the script already checked (checkConfig).</summary>
    private static MediaCodecConfig Config(string iface, JsValue config)
    {
        var kind = iface switch
        {
            "VideoDecoder" => MediaCodecKind.VideoDecoder,
            "VideoEncoder" => MediaCodecKind.VideoEncoder,
            "AudioDecoder" => MediaCodecKind.AudioDecoder,
            _ => MediaCodecKind.AudioEncoder,
        };
        var o = config.AsObject();
        int Int(string name) => o.Get(name) is { } v && !v.IsUndefined() ? (int)TypeConverter.ToUint32(v) : 0;
        var avc = o.Get("avc");
        return new MediaCodecConfig(kind, TypeConverter.ToString(o.Get("codec")))
        {
            Width = kind == MediaCodecKind.VideoDecoder ? Int("codedWidth") : Int("width"),
            Height = kind == MediaCodecKind.VideoDecoder ? Int("codedHeight") : Int("height"),
            SampleRate = Int("sampleRate"),
            Channels = Int("numberOfChannels"),
            Bitrate = o.Get("bitrate") is { } bitrate && !bitrate.IsUndefined() ? (long)TypeConverter.ToNumber(bitrate) : 0,
            Framerate = o.Get("framerate") is { } rate && !rate.IsUndefined() ? TypeConverter.ToNumber(rate) : 0,
            Description = o.Get("description") is { } d && !d.IsUndefined() ? d.AsUint8Array() : ReadOnlyMemory<byte>.Empty,
            AnnexB = avc.IsObject() && TypeConverter.ToString(avc.AsObject().Get("format")) == "annexb",
        };
    }

    /// <summary>
    /// The pixels of a VideoFrame's format as packed BGRA (premultiplied for the codecs, straight for the canvas); I420 with
    /// BT.601 limited range, as decoders of the web produce it.
    /// </summary>
    internal static byte[] ToBgra(string format, byte[] data, int width, int height, bool premultiply)
    {
        var bgra = new byte[width * height * 4];
        if (format == "I420")
        {
            int chromaWidth = (width + 1) / 2, chromaHeight = (height + 1) / 2, uStart = width * height, vStart = uStart + chromaWidth * chromaHeight;
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var c = data[y * width + x] - 16;
                    var d = data[uStart + y / 2 * chromaWidth + x / 2] - 128;
                    var e = data[vStart + y / 2 * chromaWidth + x / 2] - 128;
                    var at = (y * width + x) * 4;
                    bgra[at] = Clamp((298 * c + 516 * d + 128) >> 8);
                    bgra[at + 1] = Clamp((298 * c - 100 * d - 208 * e + 128) >> 8);
                    bgra[at + 2] = Clamp((298 * c + 409 * e + 128) >> 8);
                    bgra[at + 3] = 255;
                }
            }

            return bgra;
        }

        var swap = format is "RGBA" or "RGBX";
        var opaque = format is "RGBX" or "BGRX";
        for (var i = 0; i + 3 < bgra.Length && i + 3 < data.Length; i += 4)
        {
            var a = opaque ? (byte)255 : data[i + 3];
            byte b = data[swap ? i + 2 : i], g = data[i + 1], r = data[swap ? i : i + 2];
            bgra[i] = premultiply ? (byte)((b * a + 127) / 255) : b;
            bgra[i + 1] = premultiply ? (byte)((g * a + 127) / 255) : g;
            bgra[i + 2] = premultiply ? (byte)((r * a + 127) / 255) : r;
            bgra[i + 3] = a;
        }

        return bgra;
    }

    private static byte Clamp(int value) => (byte)Math.Clamp(value, 0, 255);

    private static int I(JsValue value) => (int)TypeConverter.ToNumber(value);

    private static long Long(JsValue value) => (long)TypeConverter.ToNumber(value);

    private static long? NullableLong(JsValue value) => value.IsNull() || value.IsUndefined() ? null : (long)TypeConverter.ToNumber(value);
}
