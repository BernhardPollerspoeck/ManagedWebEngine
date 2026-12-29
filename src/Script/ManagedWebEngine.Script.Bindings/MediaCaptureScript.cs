namespace ManagedWebEngine.Script.Bindings;

/// <summary>
/// Media Capture and Streams in JavaScript, shared by both script engines (#1506, #1578): <c>navigator.mediaDevices</c>
/// (getUserMedia, getDisplayMedia of #1515, enumerateDevices, getSupportedConstraints, devicechange), MediaStream, MediaStreamTrack (stop, enabled,
/// muted, onended, getSettings, getConstraints, getCapabilities, applyConstraints, clone), MediaDeviceInfo, InputDeviceInfo,
/// OverconstrainedError and <c>HTMLMediaElement.srcObject</c>, on top of the realm's Navigator, HTMLMediaElement,
/// EventTarget, Event and DOMException. The engine passes the native operations over the host's capture (the <c>native</c>
/// argument): getUserMedia(constraintsJson, done) (false when the host has no media devices; done gets the answer's JSON),
/// getDisplayMedia(optionsJson, done) (the same, for a screen or window the person chose, with the system's sound where allowed, #1516),
/// devices() (the device list's JSON), command(trackId, command, argumentJson), listen(onEvent) (onEvent(type, trackId)) and
/// setSource(element, trackIds) (comma-separated live track ids, or null for no stream). Constraints and answers pass as JSON.
/// It returns a function that makes the MediaStream of one live track from the track's JSON (#1511: a
/// MediaStreamAudioDestinationNode's stream).
/// </summary>
public static class MediaCaptureScript
{
    /// <summary>The script URL of this JavaScript; never a page position.</summary>
    public const string SourceUrl = "managedwebengine:media-capture-bindings";

    /// <summary>The JavaScript: a function expression the engine calls with its native operations.</summary>
    public const string Source = """
        (function (native) {
          'use strict';
          const g = globalThis;
          const define = (name, value) => Object.defineProperty(g, name, { value, writable: true, enumerable: false, configurable: true });
          const tag = (C, name) => Object.defineProperty(C.prototype, Symbol.toStringTag, { value: name, configurable: true });
          const handler = (proto, type) => {
            const slot = new WeakMap();
            Object.defineProperty(proto, 'on' + type, {
              get() { return slot.get(this) ?? null; },
              set(value) {
                const old = slot.get(this);
                if (old) this.removeEventListener(type, old);
                if (typeof value === 'function') { slot.set(this, value); this.addEventListener(type, value); }
                else slot.delete(this);
              },
              enumerable: true, configurable: true,
            });
          };
          const KEY = {};
          const plain = (o) => JSON.parse(JSON.stringify(o ?? {}));
          const uuid = () => 'xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx'.replace(/[xy]/g, (c) => {
            const r = Math.random() * 16 | 0;
            return (c === 'x' ? r : (r & 3 | 8)).toString(16);
          });
          const live = new Map();       // track id -> the realm's live MediaStreamTrack of it
          const viewers = new WeakMap(); // MediaStream -> the media elements whose srcObject it is

          class OverconstrainedError extends DOMException {
            #constraint;
            constructor(constraint, message) {
              super(message === undefined ? '' : String(message), 'OverconstrainedError');
              this.#constraint = String(constraint);
            }
            get constraint() { return this.#constraint; }
          }

          class MediaStreamTrack extends EventTarget {
            #id; #kind; #label; #state; #enabled = true; #info;
            constructor(key, info, ended) {
              if (key !== KEY) throw new TypeError('Illegal constructor');
              super();
              this.#id = info.id; this.#kind = info.kind; this.#label = info.label; this.#info = info;
              this.#state = ended ? 'ended' : 'live';
              if (!ended) live.set(info.id, this);
            }
            get id() { return this.#id; }
            get kind() { return this.#kind; }
            get label() { return this.#label; }
            get readyState() { return this.#state; }
            get muted() { return false; }
            get contentHint() { return ''; }
            set contentHint(value) { }
            get enabled() { return this.#enabled; }
            set enabled(value) {
              value = !!value;
              if (value === this.#enabled) return;
              this.#enabled = value;
              if (this.#state === 'live') native.command(this.#id, value ? 'enable' : 'disable', '');
            }
            #refresh() {
              if (this.#state === 'live') {
                const info = JSON.parse(native.command(this.#id, 'describe', ''));
                if (!info.ended) this.#info = info;
              }
              return this.#info;
            }
            getSettings() { return plain(this.#refresh().settings); }
            getCapabilities() { return plain(this.#refresh().capabilities); }
            getConstraints() { return plain(this.#refresh().constraints); }
            applyConstraints(constraints) {
              return new Promise((resolve, reject) => {
                if (constraints !== undefined && constraints !== null && typeof constraints !== 'object') {
                  reject(new TypeError("Failed to execute 'applyConstraints' on 'MediaStreamTrack': parameter 1 is not of type 'MediaTrackConstraints'."));
                  return;
                }
                if (this.#state === 'ended') { resolve(); return; }
                const answer = JSON.parse(native.command(this.#id, 'apply', JSON.stringify(constraints ?? {})));
                if (answer.error === 'OverconstrainedError') reject(new OverconstrainedError(answer.constraint, 'Cannot satisfy constraints'));
                else if (answer.error) reject(new DOMException(answer.message ?? '', answer.error));
                else if (answer.ended) resolve();
                else { this.#info = answer; resolve(); }
              });
            }
            clone() {
              if (this.#state === 'ended') return new MediaStreamTrack(KEY, { ...this.#info, id: uuid() }, true);
              const copy = new MediaStreamTrack(KEY, JSON.parse(native.command(this.#id, 'clone', '')), false);
              copy.#enabled = this.#enabled;
              return copy;
            }
            stop() {
              if (this.#state === 'ended') return;
              this.#refresh();
              this.#state = 'ended';
              live.delete(this.#id);
              native.command(this.#id, 'stop', '');
            }
            _end() {
              if (this.#state === 'ended') return;
              this.#refresh();
              this.#state = 'ended';
              live.delete(this.#id);
              this.dispatchEvent(new Event('ended'));
            }
          }
          const end = MediaStreamTrack.prototype._end;
          delete MediaStreamTrack.prototype._end;
          handler(MediaStreamTrack.prototype, 'ended');
          handler(MediaStreamTrack.prototype, 'mute');
          handler(MediaStreamTrack.prototype, 'unmute');
          tag(MediaStreamTrack, 'MediaStreamTrack');

          const trackIds = (stream) => stream.getTracks().filter((t) => t.readyState === 'live').map((t) => t.id).join(',');
          const show = (stream) => { for (const element of viewers.get(stream) ?? []) native.setSource(element, trackIds(stream)); };

          class MediaStream extends EventTarget {
            #id = uuid(); #tracks = [];
            constructor(init) {
              super();
              if (init instanceof MediaStream) this.#tracks = init.getTracks();
              else if (init !== undefined) {
                if (init === null || typeof init[Symbol.iterator] !== 'function') throw new TypeError("Failed to construct 'MediaStream': The provided value cannot be converted to a sequence.");
                for (const track of init) {
                  if (!(track instanceof MediaStreamTrack)) throw new TypeError("Failed to construct 'MediaStream': Failed to convert value to 'MediaStreamTrack'.");
                  if (!this.#tracks.includes(track)) this.#tracks.push(track);
                }
              }
            }
            get id() { return this.#id; }
            get active() { return this.#tracks.some((t) => t.readyState === 'live'); }
            getTracks() { return [...this.#tracks]; }
            getAudioTracks() { return this.#tracks.filter((t) => t.kind === 'audio'); }
            getVideoTracks() { return this.#tracks.filter((t) => t.kind === 'video'); }
            getTrackById(id) { return this.#tracks.find((t) => t.id === String(id)) ?? null; }
            addTrack(track) {
              if (!(track instanceof MediaStreamTrack)) throw new TypeError("Failed to execute 'addTrack' on 'MediaStream': parameter 1 is not of type 'MediaStreamTrack'.");
              if (this.#tracks.includes(track)) return;
              this.#tracks.push(track);
              show(this);
            }
            removeTrack(track) {
              if (!(track instanceof MediaStreamTrack)) throw new TypeError("Failed to execute 'removeTrack' on 'MediaStream': parameter 1 is not of type 'MediaStreamTrack'.");
              const at = this.#tracks.indexOf(track);
              if (at < 0) return;
              this.#tracks.splice(at, 1);
              show(this);
            }
            clone() { return new MediaStream(this.#tracks.map((t) => t.clone())); }
          }
          handler(MediaStream.prototype, 'addtrack');
          handler(MediaStream.prototype, 'removetrack');
          tag(MediaStream, 'MediaStream');

          class MediaDeviceInfo {
            #info;
            constructor(key, info) {
              if (key !== KEY) throw new TypeError('Illegal constructor');
              this.#info = info;
            }
            get deviceId() { return this.#info.deviceId; }
            get kind() { return this.#info.kind; }
            get label() { return this.#info.label; }
            get groupId() { return this.#info.groupId; }
            toJSON() { return { deviceId: this.deviceId, kind: this.kind, label: this.label, groupId: this.groupId }; }
          }
          tag(MediaDeviceInfo, 'MediaDeviceInfo');
          class InputDeviceInfo extends MediaDeviceInfo {
            getCapabilities() { return this.deviceId === '' ? {} : { deviceId: this.deviceId, groupId: this.groupId }; }
          }
          tag(InputDeviceInfo, 'InputDeviceInfo');

          // getUserMedia's and getDisplayMedia's request: the host's answer becomes a MediaStream or the error it names.
          const ask = (request, options, resolve, reject, fail) => {
            const started = request(JSON.stringify(options), (json) => {
              const answer = JSON.parse(json);
              if (answer.error === 'OverconstrainedError') reject(new OverconstrainedError(answer.constraint, answer.message));
              else if (answer.error === 'TypeError') fail(answer.message);
              else if (answer.error) reject(new DOMException(answer.message, answer.error));
              else resolve(new MediaStream(answer.tracks.map((info) => new MediaStreamTrack(KEY, info, false))));
            });
            if (!started) reject(new DOMException('Permission denied', 'NotAllowedError'));
          };

          class MediaDevices extends EventTarget {
            constructor(key) {
              if (key !== KEY) throw new TypeError('Illegal constructor');
              super();
            }
            enumerateDevices() {
              return Promise.resolve().then(() => JSON.parse(native.devices()).map((d) => new InputDeviceInfo(KEY, d)));
            }
            getSupportedConstraints() {
              return {
                aspectRatio: true, autoGainControl: true, channelCount: true, deviceId: true, echoCancellation: true, facingMode: true,
                displaySurface: true, frameRate: true, groupId: true, height: true, noiseSuppression: true, resizeMode: true, sampleRate: true, sampleSize: true,
                suppressLocalAudioPlayback: true, width: true,
              };
            }
            getUserMedia(constraints) {
              return new Promise((resolve, reject) => {
                const fail = (message) => reject(new TypeError(`Failed to execute 'getUserMedia' on 'MediaDevices': ${message}`));
                if (constraints === undefined) constraints = {};
                if (constraints === null || typeof constraints !== 'object') { fail("parameter 1 is not of type 'MediaStreamConstraints'."); return; }
                const pick = (value) => value !== null && typeof value === 'object' ? plain(value) : !!value;
                const audio = pick(constraints.audio), video = pick(constraints.video);
                if (!audio && !video) { fail('At least one of audio and video must be requested'); return; }
                ask(native.getUserMedia, { audio, video }, resolve, reject, fail);
              });
            }
            getDisplayMedia(options) {
              return new Promise((resolve, reject) => {
                const fail = (message) => reject(new TypeError(`Failed to execute 'getDisplayMedia' on 'MediaDevices': ${message}`));
                if (options === undefined) options = {};
                if (options === null || typeof options !== 'object') { fail("parameter 1 is not of type 'DisplayMediaStreamOptions'."); return; }
                const pick = (value, fallback) => value === undefined ? fallback : value !== null && typeof value === 'object' ? plain(value) : !!value;
                // systemAudio (#1516, as Chrome): 'exclude' leaves the system's sound out of the choice.
                const request = { video: pick(options.video, true), audio: pick(options.audio, false) };
                if (options.systemAudio !== undefined) {
                  const systemAudio = String(options.systemAudio);
                  if (systemAudio !== 'include' && systemAudio !== 'exclude') { fail(`The provided value '${systemAudio}' is not a valid enum value of type SystemAudioPreferenceEnum.`); return; }
                  request.systemAudio = systemAudio;
                }
                ask(native.getDisplayMedia, request, resolve, reject, fail);
              });
            }
          }
          handler(MediaDevices.prototype, 'devicechange');
          tag(MediaDevices, 'MediaDevices');
          const mediaDevices = new MediaDevices(KEY);

          native.listen((type, id) => {
            if (type === 'devicechange') mediaDevices.dispatchEvent(new Event('devicechange'));
            else if (live.get(id)) end.call(live.get(id));
          });

          const sources = new WeakMap();
          Object.defineProperty(HTMLMediaElement.prototype, 'srcObject', {
            get() { return sources.get(this) ?? null; },
            set(value) {
              if (value !== null && value !== undefined && !(value instanceof MediaStream)) {
                throw new TypeError("Failed to set the 'srcObject' property on 'HTMLMediaElement': The provided value is not of type 'MediaStream'.");
              }
              const old = sources.get(this);
              if (old) viewers.get(old)?.delete(this);
              if (value) {
                sources.set(this, value);
                let set = viewers.get(value);
                if (!set) viewers.set(value, set = new Set());
                set.add(this);
                native.setSource(this, trackIds(value));
              } else {
                sources.delete(this);
                native.setSource(this, null);
              }
            },
            enumerable: true, configurable: true,
          });

          define('MediaStream', MediaStream);
          define('MediaStreamTrack', MediaStreamTrack);
          define('MediaDevices', MediaDevices);
          define('MediaDeviceInfo', MediaDeviceInfo);
          define('InputDeviceInfo', InputDeviceInfo);
          define('OverconstrainedError', OverconstrainedError);
          Object.defineProperty(Navigator.prototype, 'mediaDevices', { get() { return mediaDevices; }, enumerable: true, configurable: true });
          // A MediaStreamAudioDestinationNode's stream (#1511): its one live track, which the host made (JSON as getUserMedia's).
          return (json) => new MediaStream([new MediaStreamTrack(KEY, JSON.parse(json), false)]);
        })
        """;
}
