using Jint;
using Jint.Native;
using Jint.Runtime;
using Jint.Runtime.Interop;
using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>
/// HTMLMediaElement, HTMLVideoElement and HTMLAudioElement of a realm with a document (#1202): the attributes, methods and
/// constants of the standard on the host's media state (<see cref="IScriptHost.GetMediaState"/>,
/// <see cref="IScriptHost.MediaCommand"/>), with MediaError and TimeRanges. The interfaces are written in JavaScript
/// (<see cref="Source"/>); the events come from the host as tasks.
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
        })
        """;

    // Parsed once per process: every realm with a document evaluates the same script.
    private static readonly Prepared<Acornima.Ast.Script> Prepared = Engine.PrepareScript(Source, SourceUrl);

    public MediaBindings(Engine engine, IScriptHost host)
    {
        var native = new JsObject(engine);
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
        var install = engine.Evaluate(Prepared);
        engine.Call(install, native);
    }
}
