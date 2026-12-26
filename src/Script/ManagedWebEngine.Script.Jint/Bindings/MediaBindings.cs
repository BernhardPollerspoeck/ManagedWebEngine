using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Interop;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Script.Bindings;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>
/// HTMLMediaElement, HTMLVideoElement and HTMLAudioElement of a realm with a document (#1202): the attributes, methods and
/// constants of the standard on the host's media state (<see cref="IScriptHost.GetMediaState"/>,
/// <see cref="IScriptHost.MediaCommand"/>), with MediaError and TimeRanges. The interfaces are written in JavaScript
/// (<see cref="Source"/>); the events come from the host as tasks. Media Source Extensions (#1205): MediaSource, SourceBuffer,
/// SourceBufferList and <c>URL.createObjectURL(mediaSource)</c> over the host's media source
/// (<see cref="IScriptHost.CreateMediaSource"/>, <see cref="IScriptHost.CreateObjectUrl"/>); bytes cross as binary strings.
/// </summary>
internal sealed class MediaBindings
{
    /// <summary>The script URL of the media interfaces' JavaScript; never a page position.</summary>
    public const string SourceUrl = "managedwebengine:media-bindings";

    private const string Source = """
        (function (native) {
          'use strict';
          const g = globalThis;
          const define = (name, value) => Object.defineProperty(g, name, { value, writable: true, enumerable: false, configurable: true });
          const tag = (C, name) => Object.defineProperty(C.prototype, Symbol.toStringTag, { value: name, configurable: true });
          const priv = new WeakMap();
          let internal = false;
          const make = (C, state) => { internal = true; try { const o = new C(); priv.set(o, state); return o; } finally { internal = false; } };
          const P = (o) => { const s = priv.get(o); if (s === undefined) throw new TypeError('Illegal invocation'); return s; };
          const media = (o) => { if (!(o instanceof HTMLMediaElement)) throw new TypeError('Illegal invocation'); return o; };
          const constants = (C, entries) => {
            for (const [name, value] of entries) {
              Object.defineProperty(C, name, { value, enumerable: true });
              Object.defineProperty(C.prototype, name, { value, enumerable: true });
            }
          };

          class MediaError {
            constructor() { if (!internal) throw new TypeError('Illegal constructor'); }
            get code() { return P(this).code; }
            get message() { return P(this).message; }
          }
          constants(MediaError, [['MEDIA_ERR_ABORTED', 1], ['MEDIA_ERR_NETWORK', 2], ['MEDIA_ERR_DECODE', 3], ['MEDIA_ERR_SRC_NOT_SUPPORTED', 4]]);
          tag(MediaError, 'MediaError');
          define('MediaError', MediaError);

          class TimeRanges {
            constructor() { if (!internal) throw new TypeError('Illegal constructor'); }
            get length() { return P(this).length / 2; }
            start(index) { return range(this, index, 0, 'start'); }
            end(index) { return range(this, index, 1, 'end'); }
          }
          function range(ranges, index, which, method) {
            const r = P(ranges);
            index = index >>> 0;
            if (index >= r.length / 2) throw new DOMException(`Failed to execute '${method}' on 'TimeRanges': The index provided (${index}) is greater than or equal to the maximum bound (${r.length / 2}).`, 'IndexSizeError');
            return r[index * 2 + which];
          }
          tag(TimeRanges, 'TimeRanges');
          define('TimeRanges', TimeRanges);

          const INITIAL = { networkState: 0, readyState: 0, paused: true, ended: false, seeking: false, currentSrc: '', currentTime: 0,
            duration: NaN, playbackRate: 1, defaultPlaybackRate: 1, volume: 1, muted: false, errorCode: 0, errorMessage: '',
            videoWidth: 0, videoHeight: 0, buffered: [] };
          const state = (el) => native.state(media(el)) || INITIAL;
          const errors = new WeakMap();

          const proto = HTMLMediaElement.prototype;
          constants(HTMLMediaElement, [['NETWORK_EMPTY', 0], ['NETWORK_IDLE', 1], ['NETWORK_LOADING', 2], ['NETWORK_NO_SOURCE', 3],
            ['HAVE_NOTHING', 0], ['HAVE_METADATA', 1], ['HAVE_CURRENT_DATA', 2], ['HAVE_FUTURE_DATA', 3], ['HAVE_ENOUGH_DATA', 4]]);
          const getters = {
            error() {
              const s = state(this);
              if (s.errorCode === 0) return null;
              let e = errors.get(this);
              if (e === undefined || e.code !== s.errorCode) { e = make(MediaError, { code: s.errorCode, message: s.errorMessage }); errors.set(this, e); }
              return e;
            },
            currentSrc() { return state(this).currentSrc; },
            networkState() { return state(this).networkState; },
            buffered() { return make(TimeRanges, state(this).buffered); },
            readyState() { return state(this).readyState; },
            seeking() { return state(this).seeking; },
            duration() { return state(this).duration; },
            paused() { return state(this).paused; },
            played() { return make(TimeRanges, []); },
            seekable() { const d = state(this).duration; return make(TimeRanges, d > 0 ? [0, d] : []); },
            ended() { return state(this).ended; },
          };
          for (const [name, get] of Object.entries(getters)) Object.defineProperty(proto, name, { get, enumerable: true, configurable: true });

          const finite = (value, what) => {
            value = +value;
            if (!Number.isFinite(value)) throw new TypeError(`Failed to set the '${what}' property on 'HTMLMediaElement': The provided double value is non-finite.`);
            return value;
          };
          Object.defineProperties(proto, {
            currentTime: { get() { return state(this).currentTime; }, set(v) { native.command(media(this), 3, finite(v, 'currentTime')); }, enumerable: true, configurable: true },
            defaultPlaybackRate: { get() { return state(this).defaultPlaybackRate; }, set(v) { native.command(media(this), 7, finite(v, 'defaultPlaybackRate')); }, enumerable: true, configurable: true },
            playbackRate: { get() { return state(this).playbackRate; }, set(v) { native.command(media(this), 6, finite(v, 'playbackRate')); }, enumerable: true, configurable: true },
            volume: {
              get() { return state(this).volume; },
              set(v) {
                v = finite(v, 'volume');
                if (v < 0 || v > 1) throw new DOMException(`Failed to set the 'volume' property on 'HTMLMediaElement': The volume provided (${v}) is outside the range [0, 1].`, 'IndexSizeError');
                native.command(media(this), 4, v);
              },
              enumerable: true, configurable: true,
            },
            muted: { get() { return state(this).muted; }, set(v) { native.command(media(this), 5, v ? 1 : 0); }, enumerable: true, configurable: true },
            defaultMuted: {
              get() { return media(this).hasAttribute('muted'); },
              set(v) { if (v) this.setAttribute('muted', ''); else this.removeAttribute('muted'); },
              enumerable: true, configurable: true,
            },
            crossOrigin: {
              get() { const v = media(this).getAttribute('crossorigin'); return v === null ? null : (v.toLowerCase() === 'use-credentials' ? 'use-credentials' : 'anonymous'); },
              set(v) { if (v === null) this.removeAttribute('crossorigin'); else this.setAttribute('crossorigin', String(v)); },
              enumerable: true, configurable: true,
            },
            preload: {
              get() { const v = (media(this).getAttribute('preload') || '').toLowerCase(); return v === 'none' || v === 'metadata' ? v : 'auto'; },
              set(v) { this.setAttribute('preload', String(v)); },
              enumerable: true, configurable: true,
            },
          });
          for (const name of ['autoplay', 'loop', 'controls']) {
            Object.defineProperty(proto, name, {
              get() { return media(this).hasAttribute(name); },
              set(v) { if (v) this.setAttribute(name, ''); else this.removeAttribute(name); },
              enumerable: true, configurable: true,
            });
          }
          Object.assign(proto, {
            load() { native.command(media(this), 0, 0); },
            canPlayType(type) { media(this); return native.canPlayType(String(type)); },
            play() {
              native.command(media(this), 1, 0);
              const s = state(this);
              if (s.errorCode === 4) return Promise.reject(new DOMException('The element has no supported sources.', 'NotSupportedError'));
              return Promise.resolve();
            },
            pause() { native.command(media(this), 2, 0); },
            fastSeek(time) { native.command(media(this), 3, finite(time, 'fastSeek')); },
          });
          for (const name of ['load', 'canPlayType', 'play', 'pause', 'fastSeek']) {
            Object.defineProperty(proto, name, { enumerable: true, writable: true, configurable: true });
          }

          const video = HTMLVideoElement.prototype;
          Object.defineProperty(video, 'videoWidth', { get() { return state(this).videoWidth; }, enumerable: true, configurable: true });
          Object.defineProperty(video, 'videoHeight', { get() { return state(this).videoHeight; }, enumerable: true, configurable: true });
          Object.defineProperty(video, 'poster', {
            get() { const v = this.getAttribute('poster'); if (v === null) return ''; try { return new URL(v, document.baseURI).href; } catch { return v; } },
            set(v) { this.setAttribute('poster', String(v)); },
            enumerable: true, configurable: true,
          });

          // Picture-in-Picture (#1508): the video in the host's always-on-top window. native.requestPictureInPicture answers
          // with the PictureInPictureWindow or [name, message] of the DOMException; enterpictureinpicture has fired by then.
          Object.defineProperty(video, 'disablePictureInPicture', {
            get() { return media(this).hasAttribute('disablepictureinpicture'); },
            set(v) { if (v) this.setAttribute('disablepictureinpicture', ''); else this.removeAttribute('disablepictureinpicture'); },
            enumerable: true, configurable: true,
          });
          Object.defineProperty(video, 'requestPictureInPicture', {
            value: function requestPictureInPicture() {
              if (!(this instanceof HTMLVideoElement)) return Promise.reject(new TypeError('Illegal invocation'));
              const answer = native.requestPictureInPicture(this);
              return Array.isArray(answer)
                ? Promise.reject(new DOMException(`Failed to execute 'requestPictureInPicture' on 'HTMLVideoElement': ${answer[1]}`, answer[0]))
                : Promise.resolve(answer);
            },
            writable: true, enumerable: true, configurable: true,
          });
          const documentProto = Document.prototype;
          Object.defineProperty(documentProto, 'pictureInPictureEnabled', {
            get() { return native.pictureInPictureEnabled(this); }, enumerable: true, configurable: true,
          });
          Object.defineProperty(documentProto, 'pictureInPictureElement', {
            get() { return native.pictureInPictureElement(this); }, enumerable: true, configurable: true,
          });
          Object.defineProperty(documentProto, 'exitPictureInPicture', {
            value: function exitPictureInPicture() {
              return native.exitPictureInPicture(this)
                ? Promise.resolve()
                : Promise.reject(new DOMException("Failed to execute 'exitPictureInPicture' on 'Document': There is no Picture-in-Picture element in this document.", 'InvalidStateError'));
            },
            writable: true, enumerable: true, configurable: true,
          });

          // new Audio(src): an audio element with preload auto and the src, as the named constructor makes it.
          const Audio = function Audio(src) {
            if (new.target === undefined) throw new TypeError("Failed to construct 'Audio': Please use the 'new' operator.");
            const audio = document.createElement('audio');
            audio.setAttribute('preload', 'auto');
            if (src !== undefined) audio.setAttribute('src', String(src));
            return audio;
          };
          Audio.prototype = HTMLAudioElement.prototype;
          define('Audio', Audio);

          // new Image(width, height) (#1450): an img element with the width and height given, as the named constructor makes
          // it (Microsoft's sign-in page preloads its background with it).
          const Image = function Image(width, height) {
            if (new.target === undefined) throw new TypeError("Failed to construct 'Image': Please use the 'new' operator.");
            const image = document.createElement('img');
            if (width !== undefined) image.width = width;
            if (height !== undefined) image.height = height;
            return image;
          };
          Image.prototype = HTMLImageElement.prototype;
          define('Image', Image);

          // Media Source Extensions (#1205): MediaSource, SourceBuffer and SourceBufferList over the host's media source.
          const secret = {};
          const handlers = (C, names) => {
            for (const name of names) {
              const slot = Symbol(name);
              Object.defineProperty(C.prototype, 'on' + name, {
                get() { return this[slot] ? this[slot].handler : null; },
                set(value) {
                  if (this[slot]) this.removeEventListener(name, this[slot].listener);
                  if (typeof value !== 'function') { this[slot] = null; return; }
                  const listener = function (e) { if (value.call(this, e) === false) e.preventDefault(); };
                  this[slot] = { handler: value, listener };
                  this.addEventListener(name, listener);
                },
                enumerable: true, configurable: true,
              });
            }
          };
          const fire = (target, type) => target.dispatchEvent(new Event(type));
          const later = (action) => setTimeout(action, 0);
          const invalid = (iface, what, why) => new DOMException(`Failed to ${what} on '${iface}': ${why}`, 'InvalidStateError');

          const lists = new WeakMap();
          class SourceBufferList extends EventTarget {
            constructor(token) { if (token !== secret) throw new TypeError('Illegal constructor'); super(); lists.set(this, []); }
            get length() { return L(this).length; }
            [Symbol.iterator]() { return L(this).slice()[Symbol.iterator](); }
          }
          const L = (list) => { const l = lists.get(list); if (l === undefined) throw new TypeError('Illegal invocation'); return l; };
          const relist = (list, items) => {
            const old = L(list).length;
            lists.set(list, items);
            for (let i = 0; i < Math.max(old, items.length); i++) {
              if (i < items.length) Object.defineProperty(list, i, { value: items[i], enumerable: true, configurable: true });
              else delete list[i];
            }
          };
          tag(SourceBufferList, 'SourceBufferList');
          handlers(SourceBufferList, ['addsourcebuffer', 'removesourcebuffer']);
          define('SourceBufferList', SourceBufferList);

          const sources = new WeakMap();
          const M = (o) => { const s = sources.get(o); if (s === undefined) throw new TypeError('Illegal invocation'); return s; };
          const anyUpdating = (s) => L(s.list).some((b) => B(b).h.updating());
          class MediaSource extends EventTarget {
            constructor() {
              super();
              const s = { h: null, list: new SourceBufferList(secret), active: new SourceBufferList(secret) };
              sources.set(this, s);
              s.h = native.createMediaSource((type) => {
                if (type === 'sourceclose') {
                  for (const b of L(s.list)) B(b).removed = true;
                  relist(s.list, []);
                  relist(s.active, []);
                }
                fire(this, type);
              });
            }
            static isTypeSupported(type) { return native.isTypeSupported(String(type)); }
            get sourceBuffers() { return M(this).list; }
            get activeSourceBuffers() { return M(this).active; }
            get readyState() { const h = M(this).h; return h ? h.readyState() : 'closed'; }
            get duration() { const h = M(this).h; return h ? h.duration() : NaN; }
            set duration(value) {
              const s = M(this);
              value = +value;
              if (Number.isNaN(value) || value < 0) throw new TypeError(`Failed to set the 'duration' property on 'MediaSource': The value provided (${value}) is negative or NaN.`);
              if (this.readyState !== 'open') throw invalid('MediaSource', "set the 'duration' property", "The MediaSource's readyState is not 'open'.");
              if (anyUpdating(s)) throw invalid('MediaSource', "set the 'duration' property", 'The \'updating\' attribute is true on one or more of this MediaSource\'s SourceBuffers.');
              s.h.setDuration(value);
            }
            addSourceBuffer(type) {
              const s = M(this);
              type = String(type);
              if (type === '') throw new TypeError("Failed to execute 'addSourceBuffer' on 'MediaSource': The type provided is empty.");
              if (!native.isTypeSupported(type)) throw new DOMException(`Failed to execute 'addSourceBuffer' on 'MediaSource': The type provided ('${type}') is unsupported.`, 'NotSupportedError');
              if (this.readyState !== 'open') throw invalid('MediaSource', "execute 'addSourceBuffer'", "The MediaSource's readyState is not 'open'.");
              const buffer = make(SourceBuffer, null);
              const h = s.h.addSourceBuffer(type, (eventType) => fire(buffer, eventType));
              if (typeof h === 'string') throw new DOMException(`Failed to execute 'addSourceBuffer' on 'MediaSource': ${type}`, h);
              buffers.set(buffer, { h, source: this, removed: false, mode: 'segments' });
              relist(s.list, [...L(s.list), buffer]);
              relist(s.active, [...L(s.active), buffer]);
              later(() => { fire(s.list, 'addsourcebuffer'); fire(s.active, 'addsourcebuffer'); });
              return buffer;
            }
            removeSourceBuffer(buffer) {
              const s = M(this);
              if (!(buffer instanceof SourceBuffer)) throw new TypeError("Failed to execute 'removeSourceBuffer' on 'MediaSource': parameter 1 is not of type 'SourceBuffer'.");
              if (!L(s.list).includes(buffer)) throw new DOMException("Failed to execute 'removeSourceBuffer' on 'MediaSource': The SourceBuffer provided is not contained in this MediaSource.", 'NotFoundError');
              const b = B(buffer);
              const wasUpdating = b.h.updating();
              s.h.removeSourceBuffer(b.h);
              b.removed = true;
              if (wasUpdating) { fire(buffer, 'abort'); fire(buffer, 'updateend'); }
              relist(s.list, L(s.list).filter((x) => x !== buffer));
              relist(s.active, L(s.active).filter((x) => x !== buffer));
              later(() => { fire(s.list, 'removesourcebuffer'); fire(s.active, 'removesourcebuffer'); });
            }
            endOfStream(error = undefined) {
              const s = M(this);
              if (error !== undefined && error !== 'network' && error !== 'decode') throw new TypeError(`Failed to execute 'endOfStream' on 'MediaSource': The provided value '${error}' is not a valid enum value of type EndOfStreamError.`);
              if (this.readyState !== 'open') throw invalid('MediaSource', "execute 'endOfStream'", "The MediaSource's readyState is not 'open'.");
              if (anyUpdating(s)) throw invalid('MediaSource', "execute 'endOfStream'", 'The \'updating\' attribute is true on one or more of this MediaSource\'s SourceBuffers.');
              s.h.endOfStream(error === undefined ? null : error);
            }
          }
          tag(MediaSource, 'MediaSource');
          handlers(MediaSource, ['sourceopen', 'sourceended', 'sourceclose']);
          define('MediaSource', MediaSource);

          const buffers = new WeakMap();
          const B = (o) => { const b = buffers.get(o); if (b === undefined) throw new TypeError('Illegal invocation'); return b; };
          const usable = (buffer, what) => {
            const b = B(buffer);
            if (b.removed) throw invalid('SourceBuffer', what, 'This SourceBuffer has been removed from the parent media source.');
            if (b.h.updating()) throw invalid('SourceBuffer', what, 'This SourceBuffer is still processing an \'appendBuffer\' or \'remove\' operation.');
            return b;
          };
          const toBinary = (data) => {
            let bytes;
            if (data instanceof ArrayBuffer) bytes = new Uint8Array(data);
            else if (ArrayBuffer.isView(data)) bytes = new Uint8Array(data.buffer, data.byteOffset, data.byteLength);
            else throw new TypeError("Failed to execute 'appendBuffer' on 'SourceBuffer': No function was found that matched the signature provided.");
            let text = '';
            for (let i = 0; i < bytes.length; i += 8192) text += String.fromCharCode.apply(null, bytes.subarray(i, i + 8192));
            return text;
          };
          class SourceBuffer extends EventTarget {
            constructor() { if (!internal) throw new TypeError('Illegal constructor'); super(); }
            get mode() { return B(this).mode; }
            set mode(value) {
              value = String(value);
              if (value !== 'segments' && value !== 'sequence') return;
              const b = usable(this, "set the 'mode' property");
              b.mode = value;
            }
            get updating() { const b = B(this); return !b.removed && b.h.updating(); }
            get buffered() {
              const b = B(this);
              if (b.removed) throw invalid('SourceBuffer', "read the 'buffered' property", 'This SourceBuffer has been removed from the parent media source.');
              return make(TimeRanges, b.h.buffered());
            }
            get timestampOffset() { return B(this).h.timestampOffset(); }
            set timestampOffset(value) {
              value = +value;
              if (!Number.isFinite(value)) throw new TypeError("Failed to set the 'timestampOffset' property on 'SourceBuffer': The provided double value is non-finite.");
              const b = usable(this, "set the 'timestampOffset' property");
              b.h.setTimestampOffset(value);
            }
            appendBuffer(data) {
              const b = usable(this, "execute 'appendBuffer'");
              b.h.append(toBinary(data));
            }
            remove(start, end) {
              const b = usable(this, "execute 'remove'");
              start = +start;
              end = +end;
              const duration = b.source.duration;
              if (Number.isNaN(duration) || !(start >= 0) || start > duration) throw new TypeError(`Failed to execute 'remove' on 'SourceBuffer': The start provided (${start}) is outside the range (0, ${duration}).`);
              if (!(end > start) || Number.isNaN(end)) throw new TypeError(`Failed to execute 'remove' on 'SourceBuffer': The end value provided (${end}) must be greater than the start value provided (${start}).`);
              b.h.remove(start, end);
            }
            abort() {
              const b = B(this);
              if (b.removed) throw invalid('SourceBuffer', "execute 'abort'", 'This SourceBuffer has been removed from the parent media source.');
              if (b.source.readyState !== 'open') throw invalid('SourceBuffer', "execute 'abort'", "The parent media source's readyState is not 'open'.");
              // Reset parser state always; abort and updateend only for a running append.
              const updating = b.h.updating();
              b.h.abort();
              if (updating) { fire(this, 'abort'); fire(this, 'updateend'); }
            }
          }
          tag(SourceBuffer, 'SourceBuffer');
          handlers(SourceBuffer, ['updatestart', 'update', 'updateend', 'error', 'abort']);
          define('SourceBuffer', SourceBuffer);

          // URL.createObjectURL(mediaSource) and URL.revokeObjectURL(url); a Blob goes on to the network bindings' (#1272).
          if (typeof g.URL === 'function') {
            const blobUrl = g.URL.createObjectURL;
            Object.defineProperty(g.URL, 'createObjectURL', {
              value: function createObjectURL(obj) {
                if (!(obj instanceof MediaSource)) {
                  if (typeof blobUrl === 'function') return blobUrl.apply(this, arguments);
                  throw new TypeError("Failed to execute 'createObjectURL' on 'URL': Overload resolution failed.");
                }
                const url = native.createObjectURL(M(obj).h);
                if (url === null) throw new DOMException("Failed to execute 'createObjectURL' on 'URL': Object URLs are not available.", 'NotSupportedError');
                return url;
              },
              writable: true, enumerable: true, configurable: true,
            });
            Object.defineProperty(g.URL, 'revokeObjectURL', {
              value: function revokeObjectURL(url) { native.revokeObjectURL(String(url)); },
              writable: true, enumerable: true, configurable: true,
            });
          }
          // Encrypted Media Extensions (#1206): requestMediaKeySystemAccess, MediaKeys, MediaKeySession and setMediaKeys over the
          // host's key systems; bytes cross as binary strings, configurations as JSON.
          const binaryOf = (data, iface, method) => {
            let bytes;
            if (data instanceof ArrayBuffer) bytes = new Uint8Array(data);
            else if (ArrayBuffer.isView(data)) bytes = new Uint8Array(data.buffer, data.byteOffset, data.byteLength);
            else throw new TypeError(`Failed to execute '${method}' on '${iface}': The provided value is not of type '(ArrayBuffer or ArrayBufferView)'.`);
            let text = '';
            for (let i = 0; i < bytes.length; i += 8192) text += String.fromCharCode.apply(null, bytes.subarray(i, i + 8192));
            return text;
          };
          const bufferOf = (text) => { const b = new Uint8Array(text.length); for (let i = 0; i < text.length; i++) b[i] = text.charCodeAt(i); return b.buffer; };
          const failure = (error) => error[0] === 'TypeError' ? new TypeError(error[1]) : new DOMException(error[1], error[0]);
          const attempt = (action) => { try { return action(); } catch (e) { return Promise.reject(e); } };

          const messages = new WeakMap();
          class MediaKeyMessageEvent extends Event {
            constructor(type, init) {
              if (arguments.length < 2) throw new TypeError(`Failed to construct 'MediaKeyMessageEvent': 2 arguments required, but only ${arguments.length} present.`);
              if (init === null || typeof init !== 'object') throw new TypeError("Failed to construct 'MediaKeyMessageEvent': The provided value is not of type 'MediaKeyMessageEventInit'.");
              if (init.messageType === undefined) throw new TypeError("Failed to construct 'MediaKeyMessageEvent': required member messageType is undefined.");
              if (!(init.message instanceof ArrayBuffer)) throw new TypeError("Failed to construct 'MediaKeyMessageEvent': required member message is not an ArrayBuffer.");
              const messageType = String(init.messageType);
              if (!['license-request', 'license-renewal', 'license-release', 'individualization-request'].includes(messageType)) {
                throw new TypeError(`Failed to construct 'MediaKeyMessageEvent': The provided value '${messageType}' is not a valid enum value of type MediaKeyMessageType.`);
              }
              super(type, init);
              if (Object.getPrototypeOf(this) !== new.target.prototype) Object.setPrototypeOf(this, new.target.prototype);
              messages.set(this, { messageType, message: init.message });
            }
            get messageType() { return E(this).messageType; }
            get message() { return E(this).message; }
          }
          const E = (o) => { const m = messages.get(o); if (m === undefined) throw new TypeError('Illegal invocation'); return m; };
          tag(MediaKeyMessageEvent, 'MediaKeyMessageEvent');
          define('MediaKeyMessageEvent', MediaKeyMessageEvent);

          class MediaKeyStatusMap {
            constructor() { if (!internal) throw new TypeError('Illegal constructor'); }
            get size() { return P(this).entries.length; }
            has(keyId) { return lookup(this, keyId) !== undefined; }
            get(keyId) { const entry = lookup(this, keyId); return entry === undefined ? undefined : entry[1]; }
            forEach(callback, thisArg) { for (const [id, status] of P(this).entries) callback.call(thisArg, status, bufferOf(id), this); }
            *entries() { for (const [id, status] of P(this).entries.slice()) yield [bufferOf(id), status]; }
            *keys() { for (const [id] of P(this).entries.slice()) yield bufferOf(id); }
            *values() { for (const [, status] of P(this).entries.slice()) yield status; }
            [Symbol.iterator]() { return this.entries(); }
          }
          const lookup = (map, keyId) => { const id = binaryOf(keyId, 'MediaKeyStatusMap', 'get'); return P(map).entries.find((e) => e[0] === id); };
          tag(MediaKeyStatusMap, 'MediaKeyStatusMap');
          define('MediaKeyStatusMap', MediaKeyStatusMap);

          const sessions = new WeakMap();
          const S = (o) => { const s = sessions.get(o); if (s === undefined) throw new TypeError('Illegal invocation'); return s; };
          const restatus = (s) => {
            const flat = s.h.statuses();
            const entries = [];
            for (let i = 0; i < flat.length; i += 2) entries.push([flat[i], flat[i + 1]]);
            P(s.statuses).entries = entries;
          };
          class MediaKeySession extends EventTarget {
            constructor(token) { if (token !== secret) throw new TypeError('Illegal constructor'); super(); }
            get sessionId() { return S(this).id; }
            get expiration() { S(this); return NaN; }
            get closed() { return S(this).closed; }
            get keyStatuses() { return S(this).statuses; }
            generateRequest(initDataType, initData) {
              return attempt(() => {
                const s = S(this);
                if (s.isClosed) throw new DOMException("Failed to execute 'generateRequest' on 'MediaKeySession': The session is already closed.", 'InvalidStateError');
                if (s.callable) throw new DOMException("Failed to execute 'generateRequest' on 'MediaKeySession': The session is already initialized.", 'InvalidStateError');
                initDataType = String(initDataType);
                if (initDataType === '') throw new TypeError("Failed to execute 'generateRequest' on 'MediaKeySession': The initDataType parameter is empty.");
                const data = binaryOf(initData, 'MediaKeySession', 'generateRequest');
                if (data === '') throw new TypeError("Failed to execute 'generateRequest' on 'MediaKeySession': The initData parameter is empty.");
                const error = s.h.generateRequest(initDataType, data);
                if (error !== null) throw failure(error);
                s.callable = true;
                s.id = s.h.id();
                return Promise.resolve();
              });
            }
            load(sessionId) {
              return attempt(() => {
                const s = S(this);
                if (s.type !== 'persistent-license') throw new TypeError("Failed to execute 'load' on 'MediaKeySession': The session type is not persistent-license.");
                throw new DOMException("Failed to execute 'load' on 'MediaKeySession': Persistent sessions are not supported.", 'NotSupportedError');
              });
            }
            update(response) {
              return attempt(() => {
                const s = S(this);
                if (s.isClosed) throw new DOMException("Failed to execute 'update' on 'MediaKeySession': The session is already closed.", 'InvalidStateError');
                if (!s.callable) throw new DOMException("Failed to execute 'update' on 'MediaKeySession': The session is not yet initialized.", 'InvalidStateError');
                const data = binaryOf(response, 'MediaKeySession', 'update');
                if (data === '') throw new TypeError("Failed to execute 'update' on 'MediaKeySession': The response parameter is empty.");
                const error = s.h.update(data);
                if (error !== null) throw failure(error);
                return Promise.resolve();
              });
            }
            close() {
              return attempt(() => {
                const s = S(this);
                if (s.isClosed) return Promise.resolve();
                if (!s.callable) throw new DOMException("Failed to execute 'close' on 'MediaKeySession': The session is not yet initialized.", 'InvalidStateError');
                s.h.close();
                s.isClosed = true;
                const changed = P(s.statuses).entries.length > 0;
                P(s.statuses).entries = [];
                if (changed) later(() => fire(this, 'keystatuseschange'));
                s.resolveClosed('closed-by-application');
                return Promise.resolve();
              });
            }
            remove() {
              return attempt(() => {
                const s = S(this);
                if (s.isClosed) throw new DOMException("Failed to execute 'remove' on 'MediaKeySession': The session is already closed.", 'InvalidStateError');
                if (!s.callable) throw new DOMException("Failed to execute 'remove' on 'MediaKeySession': The session is not yet initialized.", 'InvalidStateError');
                s.h.remove();
                return Promise.resolve();
              });
            }
          }
          tag(MediaKeySession, 'MediaKeySession');
          handlers(MediaKeySession, ['keystatuseschange', 'message']);
          define('MediaKeySession', MediaKeySession);

          class MediaKeys {
            constructor() { if (!internal) throw new TypeError('Illegal constructor'); }
            createSession(sessionType = 'temporary') {
              const k = P(this);
              sessionType = String(sessionType);
              if (sessionType !== 'temporary' && sessionType !== 'persistent-license') {
                throw new TypeError(`Failed to execute 'createSession' on 'MediaKeys': The provided value '${sessionType}' is not a valid enum value of type MediaKeySessionType.`);
              }
              if (!k.sessionTypes.includes(sessionType)) throw new DOMException(`Failed to execute 'createSession' on 'MediaKeys': The session type '${sessionType}' is not supported.`, 'NotSupportedError');
              const session = new MediaKeySession(secret);
              const s = { h: null, type: sessionType, id: '', callable: false, isClosed: false, statuses: make(MediaKeyStatusMap, { entries: [] }) };
              s.closed = new Promise((resolve) => { s.resolveClosed = resolve; });
              sessions.set(session, s);
              const h = k.h.createSession(sessionType, (type, messageType, message) => {
                if (s.isClosed) return;
                if (type === 'message') {
                  session.dispatchEvent(new MediaKeyMessageEvent('message', { messageType, message: bufferOf(message) }));
                } else {
                  restatus(s);
                  fire(session, type);
                }
              });
              if (typeof h === 'string') throw new DOMException(`Failed to execute 'createSession' on 'MediaKeys': ${h}`, 'NotSupportedError');
              s.h = h;
              return session;
            }
            setServerCertificate(serverCertificate) {
              return attempt(() => {
                const k = P(this);
                const data = binaryOf(serverCertificate, 'MediaKeys', 'setServerCertificate');
                if (data === '') throw new TypeError("Failed to execute 'setServerCertificate' on 'MediaKeys': The serverCertificate parameter is empty.");
                return Promise.resolve(k.h.setServerCertificate(data));
              });
            }
          }
          tag(MediaKeys, 'MediaKeys');
          define('MediaKeys', MediaKeys);

          class MediaKeySystemAccess {
            constructor() { if (!internal) throw new TypeError('Illegal constructor'); }
            get keySystem() { return P(this).keySystem; }
            getConfiguration() { return JSON.parse(P(this).configuration); }
            createMediaKeys() {
              return attempt(() => {
                const a = P(this);
                const h = native.createMediaKeys(a.keySystem);
                if (h === null) throw new DOMException("Failed to execute 'createMediaKeys' on 'MediaKeySystemAccess': The key system is not available.", 'NotSupportedError');
                return Promise.resolve(make(MediaKeys, { h, sessionTypes: JSON.parse(a.configuration).sessionTypes }));
              });
            }
          }
          tag(MediaKeySystemAccess, 'MediaKeySystemAccess');
          define('MediaKeySystemAccess', MediaKeySystemAccess);

          const list = (value, what) => {
            if (value === undefined) return [];
            if (value === null || typeof value !== 'object' || typeof value[Symbol.iterator] !== 'function') throw new TypeError(`Failed to execute 'requestMediaKeySystemAccess' on 'Navigator': The ${what} member is not a sequence.`);
            return Array.from(value);
          };
          const capabilities = (value, what) => list(value, what).map((c) => ({
            contentType: c === null || c === undefined || c.contentType === undefined ? '' : String(c.contentType),
            robustness: c === null || c === undefined || c.robustness === undefined ? '' : String(c.robustness),
          }));
          const configurationOf = (c) => {
            if (c === undefined || c === null) c = {};
            if (typeof c !== 'object') throw new TypeError("Failed to execute 'requestMediaKeySystemAccess' on 'Navigator': A configuration is not an object.");
            return {
              label: c.label === undefined ? '' : String(c.label),
              initDataTypes: list(c.initDataTypes, 'initDataTypes').map(String),
              audioCapabilities: capabilities(c.audioCapabilities, 'audioCapabilities'),
              videoCapabilities: capabilities(c.videoCapabilities, 'videoCapabilities'),
              distinctiveIdentifier: c.distinctiveIdentifier === undefined ? 'optional' : String(c.distinctiveIdentifier),
              persistentState: c.persistentState === undefined ? 'optional' : String(c.persistentState),
              sessionTypes: c.sessionTypes === undefined ? null : list(c.sessionTypes, 'sessionTypes').map(String),
            };
          };
          if (typeof g.Navigator === 'function') {
            Object.defineProperty(g.Navigator.prototype, 'requestMediaKeySystemAccess', {
              value: function requestMediaKeySystemAccess(keySystem, supportedConfigurations) {
                return attempt(() => {
                  if (arguments.length < 2) throw new TypeError(`Failed to execute 'requestMediaKeySystemAccess' on 'Navigator': 2 arguments required, but only ${arguments.length} present.`);
                  keySystem = String(keySystem);
                  if (keySystem === '') throw new TypeError("Failed to execute 'requestMediaKeySystemAccess' on 'Navigator': The keySystem parameter is empty.");
                  if (supportedConfigurations === null || typeof supportedConfigurations !== 'object' || typeof supportedConfigurations[Symbol.iterator] !== 'function') {
                    throw new TypeError("Failed to execute 'requestMediaKeySystemAccess' on 'Navigator': The provided value cannot be converted to a sequence.");
                  }
                  const configurations = Array.from(supportedConfigurations).map(configurationOf);
                  if (configurations.length === 0) throw new TypeError("Failed to execute 'requestMediaKeySystemAccess' on 'Navigator': The supportedConfigurations parameter is empty.");
                  return new Promise((resolve, reject) => later(() => {
                    const accepted = native.requestKeySystemAccess(keySystem, JSON.stringify(configurations));
                    if (accepted === null) reject(new DOMException("Failed to execute 'requestMediaKeySystemAccess' on 'Navigator': Unsupported keySystem or supportedConfigurations.", 'NotSupportedError'));
                    else resolve(make(MediaKeySystemAccess, { keySystem, configuration: accepted }));
                  }));
                });
              },
              writable: true, enumerable: true, configurable: true,
            });
          }

          const keysOf = new WeakMap();
          Object.defineProperty(proto, 'mediaKeys', { get() { return keysOf.get(media(this)) ?? null; }, enumerable: true, configurable: true });
          Object.defineProperty(proto, 'setMediaKeys', {
            value: function setMediaKeys(mediaKeys) {
              return attempt(() => {
                media(this);
                if (mediaKeys !== null && !(mediaKeys instanceof MediaKeys)) throw new TypeError("Failed to execute 'setMediaKeys' on 'HTMLMediaElement': The provided value is not of type 'MediaKeys'.");
                if ((keysOf.get(this) ?? null) === mediaKeys) return Promise.resolve();
                const error = native.setMediaKeys(this, mediaKeys === null ? null : P(mediaKeys).h);
                if (error !== null) throw new DOMException(`Failed to execute 'setMediaKeys' on 'HTMLMediaElement': ${error}`, 'QuotaExceededError');
                keysOf.set(this, mediaKeys);
                return Promise.resolve();
              });
            },
            writable: true, enumerable: true, configurable: true,
          });
          handlers(HTMLMediaElement, ['encrypted', 'waitingforkey']);
          handlers(HTMLVideoElement, ['enterpictureinpicture', 'leavepictureinpicture']);
        })
        """;

    // Parsed once per process: every realm with a document evaluates the same script.
    private static readonly Prepared<Acornima.Ast.Script> Prepared = Engine.PrepareScript(Source, SourceUrl);

    public MediaBindings(Engine engine, IScriptHost host, DomBindings bindings)
    {
        var native = new JsObject(engine);
        native.Set("requestPictureInPicture", new ClrFunction(engine, "requestPictureInPicture", (_, args) =>
        {
            if (args[0] is not NodeWrapper { Node: Element element })
            {
                return JsValue.Null;
            }

            var state = host.GetMediaState(element);
            if (PictureInPictureSteps.Check(host.PictureInPictureSupported, host.PictureInPictureAllowed(element.NodeDocument), state?.ReadyState ?? 0,
                state is { VideoWidth: > 0, VideoHeight: > 0 }, element.HasAttribute("disablepictureinpicture")) is { } error)
            {
                return new JsArray(engine, [error.Name, error.Message]);
            }

            return host.RequestPictureInPicture(element) is { } window
                ? bindings.WrapTarget(window)
                : new JsArray(engine, ["NotAllowedError", "Must be handling a user gesture if there isn't already an element in Picture-in-Picture."]);
        }));
        native.Set("pictureInPictureEnabled", new ClrFunction(engine, "pictureInPictureEnabled", (_, args) =>
            args[0] is NodeWrapper { Node: Document document } && host.PictureInPictureSupported && host.PictureInPictureAllowed(document)));
        native.Set("pictureInPictureElement", new ClrFunction(engine, "pictureInPictureElement", (_, args) =>
            args[0] is NodeWrapper { Node: Document document } ? bindings.Wrap(host.PictureInPictureElement(document)) : JsValue.Null));
        native.Set("exitPictureInPicture", new ClrFunction(engine, "exitPictureInPicture", (_, args) =>
            args[0] is NodeWrapper { Node: Document document } && host.ExitPictureInPicture(document)));
        native.Set("state", new ClrFunction(engine, "state", (_, args) =>
        {
            if (args[0] is not NodeWrapper { Node: Element element } || host.GetMediaState(element) is not { } s)
            {
                return JsValue.Null;
            }

            var state = new JsObject(engine);
            state.Set("networkState", s.NetworkState);
            state.Set("readyState", s.ReadyState);
            state.Set("paused", s.Paused);
            state.Set("ended", s.Ended);
            state.Set("seeking", s.Seeking);
            state.Set("currentSrc", s.CurrentSrc);
            state.Set("currentTime", s.CurrentTime);
            state.Set("duration", s.Duration);
            state.Set("playbackRate", s.PlaybackRate);
            state.Set("defaultPlaybackRate", s.DefaultPlaybackRate);
            state.Set("volume", s.Volume);
            state.Set("muted", s.Muted);
            state.Set("errorCode", s.ErrorCode);
            state.Set("errorMessage", s.ErrorMessage);
            state.Set("videoWidth", s.VideoWidth);
            state.Set("videoHeight", s.VideoHeight);
            state.Set("buffered", new JsArray(engine, [.. s.Buffered.Select(value => (JsValue)value)]));
            return state;
        }));
        native.Set("command", new ClrFunction(engine, "command", (_, args) =>
        {
            if (args[0] is NodeWrapper { Node: Element element })
            {
                host.MediaCommand(element, (ScriptMediaCommand)(int)TypeConverter.ToNumber(args[1]), TypeConverter.ToNumber(args[2]));
            }

            return JsValue.Undefined;
        }));
        native.Set("canPlayType", new ClrFunction(engine, "canPlayType", (_, args) => host.CanPlayMediaType(TypeConverter.ToString(args[0]))));
        native.Set("isTypeSupported", new ClrFunction(engine, "isTypeSupported", (_, args) => host.IsMediaSourceTypeSupported(TypeConverter.ToString(args[0]))));
        native.Set("requestKeySystemAccess", new ClrFunction(engine, "requestKeySystemAccess", (_, args) =>
        {
            var configurations = System.Text.Json.JsonSerializer.Deserialize(TypeConverter.ToString(args[1]), KeySystemJson.Default.ListScriptKeySystemConfiguration) ?? [];
            return host.RequestMediaKeySystemAccess(TypeConverter.ToString(args[0]), configurations) is { } accepted
                ? System.Text.Json.JsonSerializer.Serialize(accepted, KeySystemJson.Default.ScriptKeySystemConfiguration)
                : JsValue.Null;
        }));
        native.Set("createMediaKeys", new ClrFunction(engine, "createMediaKeys", (_, args) =>
            host.CreateMediaKeys(TypeConverter.ToString(args[0])) is { } keys ? MediaKeysHandle(engine, keys) : JsValue.Null));
        native.Set("setMediaKeys", new ClrFunction(engine, "setMediaKeys", (_, args) =>
        {
            if (args[0] is not NodeWrapper { Node: Element element })
            {
                return JsValue.Null;
            }

            IScriptMediaKeys? keys = null;
            if (args[1] is ObjectInstance handle && !Keys.TryGetValue(handle, out keys))
            {
                return "The MediaKeys object is not usable.";
            }

            try
            {
                host.SetMediaKeys(element, keys);
                return JsValue.Null;
            }
            catch (InvalidOperationException e)
            {
                return e.Message;
            }
        }));
        native.Set("createMediaSource", new ClrFunction(engine, "createMediaSource", (_, args) =>
            host.CreateMediaSource(new JintRealm.JintCallback(args[0], [], null)) is { } source ? MediaSourceHandle(engine, source) : JsValue.Null));
        native.Set("createObjectURL", new ClrFunction(engine, "createObjectURL", (_, args) =>
        {
            if (args[0] is not ObjectInstance handle || !Sources.TryGetValue(handle, out var source))
            {
                return JsValue.Null;
            }

            try
            {
                return host.CreateObjectUrl(source);
            }
            catch (NotSupportedException)
            {
                return JsValue.Null;
            }
        }));
        native.Set("revokeObjectURL", new ClrFunction(engine, "revokeObjectURL", (_, args) =>
        {
            host.RevokeObjectUrl(TypeConverter.ToString(args[0]));
            return JsValue.Undefined;
        }));
        var install = engine.Evaluate(Prepared);
        engine.Call(install, native);
    }

    // The host's media sources by their handles (a handle is a plain object of functions, so createObjectURL finds its source).
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ObjectInstance, IScriptMediaSource> Sources = new();

    /// <summary>{ readyState(), duration(), setDuration(v), addSourceBuffer(type, onEvent), removeSourceBuffer(h), endOfStream(error) }.</summary>
    private static JsObject MediaSourceHandle(Engine engine, IScriptMediaSource source)
    {
        var handle = new JsObject(engine);
        var buffers = new System.Runtime.CompilerServices.ConditionalWeakTable<ObjectInstance, IScriptSourceBuffer>();
        handle.Set("readyState", new ClrFunction(engine, "readyState", (_, _) => source.ReadyState));
        handle.Set("duration", new ClrFunction(engine, "duration", (_, _) => source.Duration));
        handle.Set("setDuration", new ClrFunction(engine, "setDuration", (_, args) =>
        {
            source.Duration = TypeConverter.ToNumber(args[0]);
            return JsValue.Undefined;
        }));
        handle.Set("addSourceBuffer", new ClrFunction(engine, "addSourceBuffer", (_, args) =>
        {
            IScriptSourceBuffer buffer;
            try
            {
                buffer = source.AddSourceBuffer(TypeConverter.ToString(args[0]), new JintRealm.JintCallback(args[1], [], null));
            }
            catch (NotSupportedException)
            {
                return "NotSupportedError";
            }
            catch (InvalidOperationException)
            {
                return "InvalidStateError";
            }

            var bufferHandle = SourceBufferHandle(engine, buffer);
            buffers.Add(bufferHandle, buffer);
            return bufferHandle;
        }));
        handle.Set("removeSourceBuffer", new ClrFunction(engine, "removeSourceBuffer", (_, args) =>
        {
            if (args[0] is ObjectInstance bufferHandle && buffers.TryGetValue(bufferHandle, out var buffer))
            {
                source.RemoveSourceBuffer(buffer);
            }

            return JsValue.Undefined;
        }));
        handle.Set("endOfStream", new ClrFunction(engine, "endOfStream", (_, args) =>
        {
            source.EndOfStream(args[0].IsNull() || args[0].IsUndefined() ? null : TypeConverter.ToString(args[0]));
            return JsValue.Undefined;
        }));
        Sources.Add(handle, source);
        return handle;
    }

    /// <summary>{ updating(), buffered(), timestampOffset(), setTimestampOffset(v), append(binary), remove(start, end), abort() }.</summary>
    private static JsObject SourceBufferHandle(Engine engine, IScriptSourceBuffer buffer)
    {
        var handle = new JsObject(engine);
        handle.Set("updating", new ClrFunction(engine, "updating", (_, _) => buffer.Updating));
        handle.Set("buffered", new ClrFunction(engine, "buffered", (_, _) => new JsArray(engine, [.. buffer.Buffered.Select(value => (JsValue)value)])));
        handle.Set("timestampOffset", new ClrFunction(engine, "timestampOffset", (_, _) => buffer.TimestampOffset));
        handle.Set("setTimestampOffset", new ClrFunction(engine, "setTimestampOffset", (_, args) =>
        {
            buffer.TimestampOffset = TypeConverter.ToNumber(args[0]);
            return JsValue.Undefined;
        }));
        handle.Set("append", new ClrFunction(engine, "append", (_, args) =>
        {
            buffer.AppendBuffer(System.Text.Encoding.Latin1.GetBytes(TypeConverter.ToString(args[0])));
            return JsValue.Undefined;
        }));
        handle.Set("remove", new ClrFunction(engine, "remove", (_, args) =>
        {
            buffer.Remove(TypeConverter.ToNumber(args[0]), TypeConverter.ToNumber(args[1]));
            return JsValue.Undefined;
        }));
        handle.Set("abort", new ClrFunction(engine, "abort", (_, _) =>
        {
            buffer.Abort();
            return JsValue.Undefined;
        }));
        return handle;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ObjectInstance, IScriptMediaKeys> Keys = new();

    /// <summary>{ createSession(type, onEvent), setServerCertificate(bytes) }.</summary>
    private static JsObject MediaKeysHandle(Engine engine, IScriptMediaKeys keys)
    {
        var handle = new JsObject(engine);
        Keys.AddOrUpdate(handle, keys);
        handle.Set("createSession", new ClrFunction(engine, "createSession", (_, args) =>
        {
            try
            {
                return KeySessionHandle(engine, keys.CreateSession(TypeConverter.ToString(args[0]), new JintRealm.JintCallback(args[1], [], null)));
            }
            catch (NotSupportedException e)
            {
                return e.Message;
            }
        }));
        handle.Set("setServerCertificate", new ClrFunction(engine, "setServerCertificate", (_, args) =>
            keys.SetServerCertificate(System.Text.Encoding.Latin1.GetBytes(TypeConverter.ToString(args[0])))));
        return handle;
    }

    /// <summary>{ id(), statuses() (key id, status, ...), generateRequest(type, data), update(data), close(), remove() }; errors as [name, message].</summary>
    private static JsObject KeySessionHandle(Engine engine, IScriptKeySession session)
    {
        var handle = new JsObject(engine);
        handle.Set("id", new ClrFunction(engine, "id", (_, _) => session.SessionId));
        handle.Set("statuses", new ClrFunction(engine, "statuses", (_, _) => new JsArray(engine,
            [.. session.KeyStatuses.SelectMany(k => (JsValue[])[System.Text.Encoding.Latin1.GetString(k.KeyId), k.Status])])));
        handle.Set("generateRequest", new ClrFunction(engine, "generateRequest", (_, args) => Attempt(engine, () =>
            session.GenerateRequest(TypeConverter.ToString(args[0]), System.Text.Encoding.Latin1.GetBytes(TypeConverter.ToString(args[1]))))));
        handle.Set("update", new ClrFunction(engine, "update", (_, args) => Attempt(engine, () =>
            session.Update(System.Text.Encoding.Latin1.GetBytes(TypeConverter.ToString(args[0]))))));
        handle.Set("close", new ClrFunction(engine, "close", (_, _) =>
        {
            session.Close();
            return JsValue.Undefined;
        }));
        handle.Set("remove", new ClrFunction(engine, "remove", (_, _) =>
        {
            session.Remove();
            return JsValue.Undefined;
        }));
        return handle;
    }

    // Null, or the error name and message the realm rejects with: TypeError for data that does not parse.
    private static JsValue Attempt(Engine engine, Action action)
    {
        try
        {
            action();
            return JsValue.Null;
        }
        catch (ArgumentException e)
        {
            return new JsArray(engine, ["TypeError", e.Message]);
        }
        catch (NotSupportedException e)
        {
            return new JsArray(engine, ["NotSupportedError", e.Message]);
        }
        catch (InvalidOperationException e)
        {
            return new JsArray(engine, ["InvalidStateError", e.Message]);
        }
    }
}

/// <summary>The key system configurations as JSON between the realm's script and the host (source generated).</summary>
[System.Text.Json.Serialization.JsonSourceGenerationOptions(PropertyNamingPolicy = System.Text.Json.Serialization.JsonKnownNamingPolicy.CamelCase)]
[System.Text.Json.Serialization.JsonSerializable(typeof(List<ScriptKeySystemConfiguration>))]
[System.Text.Json.Serialization.JsonSerializable(typeof(ScriptKeySystemConfiguration))]
internal sealed partial class KeySystemJson : System.Text.Json.Serialization.JsonSerializerContext;
