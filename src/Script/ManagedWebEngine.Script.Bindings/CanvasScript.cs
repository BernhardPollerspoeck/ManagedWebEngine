namespace ManagedWebEngine.Script.Bindings;

/// <summary>
/// The 2D canvas API in JavaScript, shared by both script engines (#1200, #1577): HTMLCanvasElement's getContext('2d'),
/// toDataURL and toBlob, CanvasRenderingContext2D with its state and save stack, Path2D, ImageData, CanvasGradient,
/// CanvasPattern, TextMetrics, ImageBitmap and createImageBitmap. The engine passes the native operations over the canvas's
/// bitmap (the <c>native</c> argument): drawing (save, restore, reset, fill, stroke, clip, clearRect, text, measure,
/// drawImage, getImageData, putImageData, isPointInPath, isPointInStroke), png, has, the image sources (bitmapOf,
/// videoFrameRgba, bitmapFromData, bitmapSize, bitmapCrop), parseColor and parseFont. Paths cross as flat number arrays
/// [op, args...], the drawing state as a plain object per call, image bitmaps as opaque handle objects.
/// </summary>
public static class CanvasScript
{
    /// <summary>The script URL of this JavaScript; never a page position.</summary>
    public const string SourceUrl = "managedwebengine:canvas-bindings";

    /// <summary>The JavaScript: a function expression the engine calls with its native operations.</summary>
    public const string Source = """
        (function (native) {
          'use strict';
          const g = globalThis;
          const define = (name, value) => Object.defineProperty(g, name, { value, writable: true, enumerable: false, configurable: true });
          const tag = (C, name) => Object.defineProperty(C.prototype, Symbol.toStringTag, { value: name, configurable: true });
          const priv = new WeakMap();
          const P = (o) => { const s = priv.get(o); if (s === undefined) throw new TypeError('Illegal invocation'); return s; };
          const finite = (...values) => values.every((v) => Number.isFinite(v));
          const domError = (name, message) => new DOMException(message, name);
          let internal = false;
          const make = (C, state) => { internal = true; try { const o = new C(); priv.set(o, state); return o; } finally { internal = false; } };
          const IDENTITY = [1, 0, 0, 1, 0, 0];
          const multiply = (m, n) => [
            m[0] * n[0] + m[2] * n[1], m[1] * n[0] + m[3] * n[1],
            m[0] * n[2] + m[2] * n[3], m[1] * n[2] + m[3] * n[3],
            m[0] * n[4] + m[2] * n[5] + m[4], m[1] * n[4] + m[3] * n[5] + m[5]];
          const sameMatrix = (m, n) => m.every((v, i) => v === n[i]);

          const COMPOSITE = ['source-over', 'source-in', 'source-out', 'source-atop', 'destination-over', 'destination-in',
            'destination-out', 'destination-atop', 'lighter', 'copy', 'xor', 'multiply', 'screen', 'overlay', 'darken', 'lighten',
            'color-dodge', 'color-burn', 'hard-light', 'soft-light', 'difference', 'exclusion', 'hue', 'saturation', 'color', 'luminosity'];
          const CAPS = ['butt', 'round', 'square'];
          const JOINS = ['miter', 'round', 'bevel'];
          const ALIGNS = ['start', 'end', 'left', 'right', 'center'];
          const BASELINES = ['alphabetic', 'top', 'hanging', 'middle', 'ideographic', 'bottom'];
          const DIRECTIONS = ['ltr', 'rtl', 'inherit'];

          function serializeColor(c) {
            if (c[3] === 255) return '#' + c.slice(0, 3).map((v) => v.toString(16).padStart(2, '0')).join('');
            let alpha = String(Math.round(c[3] / 255 * 1000) / 1000);
            if (c[3] === 0) alpha = '0';
            return `rgba(${c[0]}, ${c[1]}, ${c[2]}, ${alpha})`;
          }

          // ---- paths: flat arrays [op, args...] (CanvasBindings.cs reads them) ----
          function pathMethods(proto, push) {
            Object.assign(proto, {
              moveTo(x, y) { x = +x; y = +y; if (finite(x, y)) push(this, [0, x, y]); },
              lineTo(x, y) { x = +x; y = +y; if (finite(x, y)) push(this, [1, x, y]); },
              quadraticCurveTo(cx, cy, x, y) { const a = [cx, cy, x, y].map(Number); if (finite(...a)) push(this, [2, ...a]); },
              bezierCurveTo(c1x, c1y, c2x, c2y, x, y) { const a = [c1x, c1y, c2x, c2y, x, y].map(Number); if (finite(...a)) push(this, [3, ...a]); },
              arcTo(x1, y1, x2, y2, r) {
                const a = [x1, y1, x2, y2, r].map(Number);
                if (!finite(...a)) return;
                if (a[4] < 0) throw domError('IndexSizeError', `Failed to execute 'arcTo': The radius provided (${a[4]}) is negative.`);
                push(this, [4, ...a]);
              },
              arc(x, y, r, start, end, ccw = false) { this.ellipse(x, y, r, r, 0, start, end, ccw); },
              ellipse(x, y, rx, ry, rotation, start, end, ccw = false) {
                const a = [x, y, rx, ry, rotation, start, end].map(Number);
                if (!finite(...a)) return;
                if (a[2] < 0 || a[3] < 0) throw domError('IndexSizeError', 'The radius provided is negative.');
                push(this, [5, ...a, ccw ? 1 : 0]);
              },
              rect(x, y, w, h) { const a = [x, y, w, h].map(Number); if (finite(...a)) push(this, [6, ...a]); },
              roundRect(x, y, w, h, radii = 0) {
                const a = [x, y, w, h].map(Number);
                if (!finite(...a)) return;
                const list = Array.isArray(radii) ? radii : [radii];
                if (list.length < 1 || list.length > 4) throw new RangeError(`Failed to execute 'roundRect': ${list.length} radii provided. Between one and four radii are necessary.`);
                const r = list.map((v) => {
                  if (typeof v === 'object' && v !== null) return [+(v.x ?? 0), +(v.y ?? 0)];
                  return [+v, +v];
                });
                if (r.some(([rx, ry]) => !finite(rx, ry))) return;
                if (r.some(([rx, ry]) => rx < 0 || ry < 0)) throw new RangeError("Failed to execute 'roundRect': Radius value is negative.");
                const [tl, tr, br, bl] = r.length === 1 ? [r[0], r[0], r[0], r[0]] : r.length === 2 ? [r[0], r[1], r[0], r[1]]
                  : r.length === 3 ? [r[0], r[1], r[2], r[1]] : r;
                // Radii that do not fit are scaled down together (CSS Backgrounds 3, §5.5).
                const W = Math.abs(a[2]), H = Math.abs(a[3]);
                const f = Math.min(1, W / (tl[0] + tr[0]) || 1, W / (bl[0] + br[0]) || 1, H / (tl[1] + bl[1]) || 1, H / (tr[1] + br[1]) || 1);
                let rx = a[0], ry = a[1], rw = a[2], rh = a[3];
                if (rw < 0) { rx += rw; rw = -rw; }
                if (rh < 0) { ry += rh; rh = -rh; }
                push(this, [7, rx, ry, rw, rh, ...[tl, tr, br, bl].flatMap(([u, v]) => [u * f, v * f])]);
              },
              closePath() { push(this, [8]); },
            });
          }

          // ---- Path2D, with SVG path data ----
          class Path2D {
            constructor(path) {
              const cmds = [];
              priv.set(this, { cmds });
              if (path instanceof Path2D) cmds.push(...P(path).cmds);
              else if (path !== undefined) parseSvgPath(this, String(path));
            }
            addPath(path, transform) {
              if (!(path instanceof Path2D)) throw new TypeError("Failed to execute 'addPath' on 'Path2D': parameter 1 is not of type 'Path2D'.");
              const t = transform ?? {};
              const m = [t.a ?? t.m11 ?? 1, t.b ?? t.m12 ?? 0, t.c ?? t.m21 ?? 0, t.d ?? t.m22 ?? 1, t.e ?? t.m41 ?? 0, t.f ?? t.m42 ?? 0].map(Number);
              if (!finite(...m)) return;
              const other = P(path).cmds;
              P(this).cmds.push(9, ...m, other.length, ...other);
            }
          }
          pathMethods(Path2D.prototype, (self, cmd) => P(self).cmds.push(...cmd));

          function parseSvgPath(path, d) {
            const tokens = d.match(/[a-df-z]|[-+]?(?:\d+\.?\d*|\.\d+)(?:e[-+]?\d+)?/gi) || [];
            let i = 0, cmd = '', x = 0, y = 0, sx = 0, sy = 0, cx = 0, cy = 0, prev = '';
            const num = () => { const v = parseFloat(tokens[i++]); if (!Number.isFinite(v)) throw 0; return v; };
            const isNum = () => i < tokens.length && !/^[a-z]$/i.test(tokens[i]);
            try {
              while (i < tokens.length) {
                if (/^[a-z]$/i.test(tokens[i])) cmd = tokens[i++];
                else if (cmd === '') return;
                const rel = cmd === cmd.toLowerCase(), C = cmd.toUpperCase();
                const ox = rel ? x : 0, oy = rel ? y : 0;
                switch (C) {
                  case 'M': x = ox + num(); y = oy + num(); path.moveTo(x, y); sx = x; sy = y; cmd = rel ? 'l' : 'L'; break;
                  case 'L': x = ox + num(); y = oy + num(); path.lineTo(x, y); break;
                  case 'H': x = ox + num(); path.lineTo(x, y); break;
                  case 'V': y = oy + num(); path.lineTo(x, y); break;
                  case 'C': { const a = [ox + num(), oy + num(), ox + num(), oy + num(), ox + num(), oy + num()];
                    path.bezierCurveTo(...a); cx = a[2]; cy = a[3]; x = a[4]; y = a[5]; break; }
                  case 'S': { const r = /[CS]/.test(prev) ? [2 * x - cx, 2 * y - cy] : [x, y];
                    const a = [ox + num(), oy + num(), ox + num(), oy + num()];
                    path.bezierCurveTo(r[0], r[1], ...a); cx = a[0]; cy = a[1]; x = a[2]; y = a[3]; break; }
                  case 'Q': { const a = [ox + num(), oy + num(), ox + num(), oy + num()];
                    path.quadraticCurveTo(...a); cx = a[0]; cy = a[1]; x = a[2]; y = a[3]; break; }
                  case 'T': { const r = /[QT]/.test(prev) ? [2 * x - cx, 2 * y - cy] : [x, y];
                    const a = [ox + num(), oy + num()];
                    path.quadraticCurveTo(r[0], r[1], ...a); cx = r[0]; cy = r[1]; x = a[0]; y = a[1]; break; }
                  case 'A': {
                    let rx = Math.abs(num()), ry = Math.abs(num()); const phi = num() * Math.PI / 180, large = num() !== 0, sweep = num() !== 0;
                    const x2 = ox + num(), y2 = oy + num();
                    svgArc(path, x, y, rx, ry, phi, large, sweep, x2, y2); x = x2; y = y2; break; }
                  case 'Z': path.closePath(); x = sx; y = sy; break;
                  default: return;
                }
                prev = C;
                if (C === 'Z' && isNum()) return;
              }
            } catch (e) { if (e !== 0) throw e; }
          }

          // SVG 1.1, F.6.5: endpoint to centre parameterization.
          function svgArc(path, x1, y1, rx, ry, phi, large, sweep, x2, y2) {
            if (rx === 0 || ry === 0) { path.lineTo(x2, y2); return; }
            const cos = Math.cos(phi), sin = Math.sin(phi);
            const dx = (x1 - x2) / 2, dy = (y1 - y2) / 2;
            const xp = cos * dx + sin * dy, yp = -sin * dx + cos * dy;
            const lambda = (xp * xp) / (rx * rx) + (yp * yp) / (ry * ry);
            if (lambda > 1) { rx *= Math.sqrt(lambda); ry *= Math.sqrt(lambda); }
            const num = rx * rx * ry * ry - rx * rx * yp * yp - ry * ry * xp * xp;
            let k = Math.sqrt(Math.max(0, num / (rx * rx * yp * yp + ry * ry * xp * xp)));
            if (large === sweep) k = -k;
            const cxp = k * rx * yp / ry, cyp = -k * ry * xp / rx;
            const cx = cos * cxp - sin * cyp + (x1 + x2) / 2, cy = sin * cxp + cos * cyp + (y1 + y2) / 2;
            const angle = (ux, uy, vx, vy) => Math.atan2(ux * vy - uy * vx, ux * vx + uy * vy);
            const start = angle(1, 0, (xp - cxp) / rx, (yp - cyp) / ry);
            let delta = angle((xp - cxp) / rx, (yp - cyp) / ry, (-xp - cxp) / rx, (-yp - cyp) / ry);
            if (!sweep && delta > 0) delta -= 2 * Math.PI;
            if (sweep && delta < 0) delta += 2 * Math.PI;
            path.ellipse(cx, cy, rx, ry, phi, start, start + delta, !sweep);
          }

          // ---- gradients, patterns, image data, metrics, bitmaps ----
          class CanvasGradient {
            constructor() { if (!internal) throw new TypeError('Illegal constructor'); }
            addColorStop(offset, color) {
              offset = +offset;
              if (!Number.isFinite(offset) || offset < 0 || offset > 1) throw domError('IndexSizeError', `Failed to execute 'addColorStop' on 'CanvasGradient': The provided value (${offset}) is outside the range (0.0, 1.0).`);
              const c = native.parseColor(String(color));
              if (c === null) throw domError('SyntaxError', `Failed to execute 'addColorStop' on 'CanvasGradient': The value provided ('${color}') could not be parsed as a color.`);
              P(this).stops.push(offset, ...c);
            }
          }
          class CanvasPattern {
            constructor() { if (!internal) throw new TypeError('Illegal constructor'); }
            setTransform(t = {}) {
              const m = [t.a ?? t.m11 ?? 1, t.b ?? t.m12 ?? 0, t.c ?? t.m21 ?? 0, t.d ?? t.m22 ?? 1, t.e ?? t.m41 ?? 0, t.f ?? t.m42 ?? 0].map(Number);
              if (finite(...m)) P(this).m = m;
            }
          }
          class ImageData {
            constructor(a, b, c, settings) {
              let width, height, data;
              if (a instanceof Uint8ClampedArray) {
                data = a; width = b >>> 0;
                if (data.length === 0 || data.length % 4 !== 0) throw domError('InvalidStateError', "Failed to construct 'ImageData': The input data length is not a multiple of 4.");
                if (width === 0) throw domError('IndexSizeError', "Failed to construct 'ImageData': The source width is zero or not a number.");
                if ((data.length / 4) % width !== 0) throw domError('IndexSizeError', "Failed to construct 'ImageData': The input data length is not a multiple of (4 * width).");
                height = data.length / 4 / width;
                if (c !== undefined && (c >>> 0) !== height) throw domError('IndexSizeError', "Failed to construct 'ImageData': The input data length is not equal to (4 * width * height).");
              } else {
                width = a >>> 0; height = b >>> 0;
                if (width === 0 || height === 0) throw domError('IndexSizeError', "Failed to construct 'ImageData': The source width or height is zero.");
                data = new Uint8ClampedArray(width * height * 4);
              }
              priv.set(this, { width, height, data });
            }
            get width() { return P(this).width; }
            get height() { return P(this).height; }
            get data() { return P(this).data; }
            get colorSpace() { return 'srgb'; }
          }
          const imageData = (width, height, data) => {
            internal = true;
            try { const o = Object.create(ImageData.prototype); priv.set(o, { width, height, data }); return o; } finally { internal = false; }
          };
          class TextMetrics {
            constructor() { if (!internal) throw new TypeError('Illegal constructor'); }
          }
          ['width', 'actualBoundingBoxLeft', 'actualBoundingBoxRight', 'fontBoundingBoxAscent', 'fontBoundingBoxDescent',
            'actualBoundingBoxAscent', 'actualBoundingBoxDescent', 'emHeightAscent', 'emHeightDescent', 'hangingBaseline',
            'alphabeticBaseline', 'ideographicBaseline'].forEach((name, index) =>
            Object.defineProperty(TextMetrics.prototype, name, { get() { return P(this)[index]; }, enumerable: true, configurable: true }));
          class ImageBitmap {
            constructor() { if (!internal) throw new TypeError('Illegal constructor'); }
            get width() { return P(this).handle === null ? 0 : P(this).width; }
            get height() { return P(this).handle === null ? 0 : P(this).height; }
            close() { P(this).handle = null; }
          }
          const bitmap = (handle) => { const [width, height] = native.bitmapSize(handle); return make(ImageBitmap, { handle, width, height }); };

          // The bitmap behind an image source; null when there is nothing to draw (an image still loading).
          function sourceHandle(source, method) {
            if (source instanceof ImageBitmap) {
              const handle = P(source).handle;
              if (handle === null) throw domError('InvalidStateError', `Failed to execute '${method}': The image source is detached.`);
              return handle;
            }
            if (source instanceof HTMLCanvasElement) {
              if (source.width === 0 || source.height === 0) throw domError('InvalidStateError', `Failed to execute '${method}': The image argument is a canvas element with a width or height of 0.`);
              return native.bitmapOf(source);
            }
            if (source instanceof HTMLImageElement) return native.bitmapOf(source);
            // WebCodecs (#1512): a VideoFrame's pixels, from the WebCodecs bindings (undefined for no VideoFrame); a closed frame cannot be drawn.
            const rgba = native.videoFrameRgba(source);
            if (rgba !== undefined) {
              if (rgba === null) throw domError('InvalidStateError', `Failed to execute '${method}': The VideoFrame has been closed.`);
              return native.bitmapFromData(rgba.data, rgba.width, rgba.height);
            }
            throw new TypeError(`Failed to execute '${method}': The provided value is not of type '(HTMLCanvasElement or HTMLImageElement or ImageBitmap or VideoFrame)'.`);
          }

          // ---- CanvasRenderingContext2D ----
          const initialState = () => ({
            m: IDENTITY.slice(), fill: '#000000', fillNative: { c: [0, 0, 0, 255] }, stroke: '#000000', strokeNative: { c: [0, 0, 0, 255] },
            a: 1, op: 0, lw: 1, cap: 0, join: 0, ml: 10, dash: [], doff: 0, shadow: 'rgba(0, 0, 0, 0)', sc: [0, 0, 0, 0], sb: 0, sx: 0, sy: 0,
            font: '10px sans-serif', f: [['sans-serif'], 10, 400, 0], ta: 0, tb: 0, dir: 2, sm: true, smq: 'low',
          });
          const contexts = new WeakMap();

          class CanvasRenderingContext2D {
            constructor() { if (!internal) throw new TypeError('Illegal constructor'); }
            get canvas() { return P(this).canvas; }
            getContextAttributes() { return { alpha: true, colorSpace: 'srgb', desynchronized: false, willReadFrequently: false }; }
            isContextLost() { return false; }

            save() { const p = P(this); p.stack.push({ ...p.s, m: p.s.m.slice(), dash: p.s.dash.slice() }); native.save(p.canvas); }
            restore() { const p = P(this); if (p.stack.length === 0) return; p.s = p.stack.pop(); native.restore(p.canvas); }
            reset() { const p = P(this); p.s = initialState(); p.stack = []; p.path = []; p.pathM = IDENTITY; native.reset(p.canvas); }

            scale(x, y) { x = +x; y = +y; if (finite(x, y)) this.transform(x, 0, 0, y, 0, 0); }
            rotate(angle) { angle = +angle; if (finite(angle)) { const c = Math.cos(angle), s = Math.sin(angle); this.transform(c, s, -s, c, 0, 0); } }
            translate(x, y) { x = +x; y = +y; if (finite(x, y)) this.transform(1, 0, 0, 1, x, y); }
            transform(a, b, c, d, e, f) { const m = [a, b, c, d, e, f].map(Number); if (finite(...m)) { const p = P(this); p.s.m = multiply(p.s.m, m); } }
            setTransform(a, b, c, d, e, f) {
              let m;
              if (arguments.length === 0) m = IDENTITY.slice();
              else if (typeof a === 'object' && a !== null) m = [a.a ?? a.m11 ?? 1, a.b ?? a.m12 ?? 0, a.c ?? a.m21 ?? 0, a.d ?? a.m22 ?? 1, a.e ?? a.m41 ?? 0, a.f ?? a.m42 ?? 0].map(Number);
              else m = [a, b, c, d, e, f].map(Number);
              if (finite(...m)) P(this).s.m = m;
            }
            resetTransform() { P(this).s.m = IDENTITY.slice(); }
            getTransform() {
              const [a, b, c, d, e, f] = P(this).s.m;
              const matrix = { a, b, c, d, e, f, m11: a, m12: b, m21: c, m22: d, m41: e, m42: f, is2D: true, isIdentity: sameMatrix(P(this).s.m, IDENTITY) };
              return typeof DOMMatrix === 'function' ? new DOMMatrix([a, b, c, d, e, f]) : matrix;
            }

            get globalAlpha() { return P(this).s.a; }
            set globalAlpha(v) { v = +v; if (Number.isFinite(v) && v >= 0 && v <= 1) P(this).s.a = v; }
            get globalCompositeOperation() { return COMPOSITE[P(this).s.op]; }
            set globalCompositeOperation(v) { const i = COMPOSITE.indexOf(String(v)); if (i >= 0) P(this).s.op = i; }
            get imageSmoothingEnabled() { return P(this).s.sm; }
            set imageSmoothingEnabled(v) { P(this).s.sm = !!v; }
            get imageSmoothingQuality() { return P(this).s.smq; }
            set imageSmoothingQuality(v) { if (['low', 'medium', 'high'].includes(String(v))) P(this).s.smq = String(v); }

            get fillStyle() { return P(this).s.fill; }
            set fillStyle(v) { setStyle(P(this).s, 'fill', v); }
            get strokeStyle() { return P(this).s.stroke; }
            set strokeStyle(v) { setStyle(P(this).s, 'stroke', v); }
            createLinearGradient(x0, y0, x1, y1) {
              const a = [x0, y0, x1, y1].map(Number);
              if (!finite(...a)) throw new TypeError("Failed to execute 'createLinearGradient': The provided double value is non-finite.");
              return make(CanvasGradient, { k: 'linear', g: a, stops: [] });
            }
            createRadialGradient(x0, y0, r0, x1, y1, r1) {
              const a = [x0, y0, r0, x1, y1, r1].map(Number);
              if (!finite(...a)) throw new TypeError("Failed to execute 'createRadialGradient': The provided double value is non-finite.");
              if (a[2] < 0 || a[5] < 0) throw domError('IndexSizeError', "Failed to execute 'createRadialGradient': The radius provided is negative.");
              return make(CanvasGradient, { k: 'radial', g: a, stops: [] });
            }
            createConicGradient(angle, x, y) {
              const a = [angle, x, y].map(Number);
              if (!finite(...a)) throw new TypeError("Failed to execute 'createConicGradient': The provided double value is non-finite.");
              return make(CanvasGradient, { k: 'conic', g: a, stops: [] });
            }
            createPattern(image, repetition) {
              const rep = repetition === null || repetition === undefined || repetition === '' ? 'repeat' : String(repetition);
              if (!['repeat', 'repeat-x', 'repeat-y', 'no-repeat'].includes(rep)) throw domError('SyntaxError', `Failed to execute 'createPattern': The provided type ('${rep}') is not one of 'repeat', 'no-repeat', 'repeat-x', or 'repeat-y'.`);
              const handle = sourceHandle(image, 'createPattern');
              return handle === null ? null : make(CanvasPattern, { p: handle, r: rep, m: IDENTITY.slice() });
            }

            get shadowOffsetX() { return P(this).s.sx; }
            set shadowOffsetX(v) { v = +v; if (Number.isFinite(v)) P(this).s.sx = v; }
            get shadowOffsetY() { return P(this).s.sy; }
            set shadowOffsetY(v) { v = +v; if (Number.isFinite(v)) P(this).s.sy = v; }
            get shadowBlur() { return P(this).s.sb; }
            set shadowBlur(v) { v = +v; if (Number.isFinite(v) && v >= 0) P(this).s.sb = v; }
            get shadowColor() { return P(this).s.shadow; }
            set shadowColor(v) { const c = native.parseColor(String(v)); if (c !== null) { const s = P(this).s; s.sc = c; s.shadow = serializeColor(c); } }

            get lineWidth() { return P(this).s.lw; }
            set lineWidth(v) { v = +v; if (Number.isFinite(v) && v > 0) P(this).s.lw = v; }
            get lineCap() { return CAPS[P(this).s.cap]; }
            set lineCap(v) { const i = CAPS.indexOf(String(v)); if (i >= 0) P(this).s.cap = i; }
            get lineJoin() { return JOINS[P(this).s.join]; }
            set lineJoin(v) { const i = JOINS.indexOf(String(v)); if (i >= 0) P(this).s.join = i; }
            get miterLimit() { return P(this).s.ml; }
            set miterLimit(v) { v = +v; if (Number.isFinite(v) && v > 0) P(this).s.ml = v; }
            setLineDash(segments) {
              const list = Array.from(segments, Number);
              if (list.some((v) => !Number.isFinite(v) || v < 0)) return;
              P(this).s.dash = list.length % 2 === 1 ? [...list, ...list] : list;
            }
            getLineDash() { return P(this).s.dash.slice(); }
            get lineDashOffset() { return P(this).s.doff; }
            set lineDashOffset(v) { v = +v; if (Number.isFinite(v)) P(this).s.doff = v; }

            get font() { return P(this).s.font; }
            set font(v) { const f = native.parseFont(String(v)); if (f !== null) { const s = P(this).s; s.f = f.slice(0, 4); s.font = f[4]; } }
            get textAlign() { return ALIGNS[P(this).s.ta]; }
            set textAlign(v) { const i = ALIGNS.indexOf(String(v)); if (i >= 0) P(this).s.ta = i; }
            get textBaseline() { return BASELINES[P(this).s.tb]; }
            set textBaseline(v) { const i = BASELINES.indexOf(String(v)); if (i >= 0) P(this).s.tb = i; }
            get direction() { return DIRECTIONS[P(this).s.dir]; }
            set direction(v) { const i = DIRECTIONS.indexOf(String(v)); if (i >= 0) P(this).s.dir = i; }

            clearRect(x, y, w, h) { const a = [x, y, w, h].map(Number); if (finite(...a)) { const p = P(this); native.clearRect(p.canvas, ...a, p.s.m); } }
            fillRect(x, y, w, h) {
              const a = [x, y, w, h].map(Number);
              if (finite(...a) && a[2] !== 0 && a[3] !== 0) { const p = P(this); native.fill(p.canvas, [6, ...a], 'nonzero', drawState(p, 'fill')); }
            }
            strokeRect(x, y, w, h) {
              const a = [x, y, w, h].map(Number);
              if (!finite(...a)) return;
              const p = P(this);
              const path = a[2] === 0 || a[3] === 0 ? [0, a[0], a[1], 1, a[0] + a[2], a[1] + a[3]] : [6, ...a];
              native.stroke(p.canvas, path, drawState(p, 'stroke'));
            }

            beginPath() { const p = P(this); p.path = []; p.pathM = IDENTITY; }
            fill(a, b) { const p = P(this); const [path, rule] = pathAndRule(p, a, b); native.fill(p.canvas, path, rule, drawState(p, 'fill')); }
            stroke(path) { const p = P(this); native.stroke(p.canvas, path instanceof Path2D ? P(path).cmds : currentPath(p), drawState(p, 'stroke')); }
            clip(a, b) { const p = P(this); const [path, rule] = pathAndRule(p, a, b); native.clip(p.canvas, path, rule, p.s.m); }
            isPointInPath(a, b, c, d) {
              const p = P(this);
              const [path, x, y, rule] = a instanceof Path2D ? [P(a).cmds, +b, +c, d] : [currentPath(p), +a, +b, c];
              if (!finite(x, y)) return false;
              return native.isPointInPath(p.canvas, path, x, y, rule === 'evenodd' ? 'evenodd' : 'nonzero', p.s.m);
            }
            isPointInStroke(a, b, c) {
              const p = P(this);
              const [path, x, y] = a instanceof Path2D ? [P(a).cmds, +b, +c] : [currentPath(p), +a, +b];
              if (!finite(x, y)) return false;
              return native.isPointInStroke(p.canvas, path, x, y, drawState(p, 'stroke'));
            }

            fillText(text, x, y, maxWidth) { drawText(this, text, x, y, maxWidth, false); }
            strokeText(text, x, y, maxWidth) { drawText(this, text, x, y, maxWidth, true); }
            measureText(text) { const p = P(this); return make(TextMetrics, native.measure(p.canvas, String(text), drawState(p, 'fill'))); }

            drawImage(image, ...args) {
              const p = P(this);
              const handle = sourceHandle(image, 'drawImage');
              if (handle === null) return;
              const [iw, ih] = native.bitmapSize(handle);
              let sx = 0, sy = 0, sw = iw, sh = ih, dx, dy, dw, dh;
              if (args.length === 2) [dx, dy] = args, dw = iw, dh = ih;
              else if (args.length === 4) [dx, dy, dw, dh] = args;
              else if (args.length === 8) [sx, sy, sw, sh, dx, dy, dw, dh] = args;
              else throw new TypeError(`Failed to execute 'drawImage' on 'CanvasRenderingContext2D': Valid arities are: [3, 5, 9], but ${args.length + 1} arguments provided.`);
              const n = [sx, sy, sw, sh, dx, dy, dw, dh].map(Number);
              if (!finite(...n) || n[2] === 0 || n[3] === 0 || n[6] === 0 || n[7] === 0 || iw === 0 || ih === 0) return;
              // Negative widths and heights flip the rectangles to positive ones (HTML, drawImage step 4).
              if (n[2] < 0) { n[0] += n[2]; n[2] = -n[2]; }
              if (n[3] < 0) { n[1] += n[3]; n[3] = -n[3]; }
              if (n[6] < 0) { n[4] += n[6]; n[6] = -n[6]; }
              if (n[7] < 0) { n[5] += n[7]; n[7] = -n[7]; }
              native.drawImage(p.canvas, handle, ...n, drawState(p, 'fill'));
            }

            createImageData(a, b) {
              if (a instanceof ImageData) return new ImageData(a.width, a.height);
              const w = Math.abs(Math.trunc(+a)), h = Math.abs(Math.trunc(+b));
              if (!(w > 0) || !(h > 0)) throw domError('IndexSizeError', "Failed to execute 'createImageData': The source width or height is 0.");
              return new ImageData(w, h);
            }
            getImageData(sx, sy, sw, sh) {
              let n = [sx, sy, sw, sh].map((v) => Math.trunc(+v));
              if (!finite(...n)) throw new TypeError("Failed to execute 'getImageData': The provided double value is non-finite.");
              if (n[2] === 0 || n[3] === 0) throw domError('IndexSizeError', `Failed to execute 'getImageData': The source ${n[2] === 0 ? 'width' : 'height'} is 0.`);
              if (n[2] < 0) { n[0] += n[2]; n[2] = -n[2]; }
              if (n[3] < 0) { n[1] += n[3]; n[3] = -n[3]; }
              return imageData(n[2], n[3], native.getImageData(P(this).canvas, ...n));
            }
            putImageData(data, dx, dy, dirtyX = 0, dirtyY = 0, dirtyWidth, dirtyHeight) {
              if (!(data instanceof ImageData)) throw new TypeError("Failed to execute 'putImageData': parameter 1 is not of type 'ImageData'.");
              const w = data.width, h = data.height;
              let n = [dx, dy, dirtyX, dirtyY, dirtyWidth ?? w, dirtyHeight ?? h].map((v) => Math.trunc(+v));
              if (!finite(...n)) return;
              if (n[4] < 0) { n[2] += n[4]; n[4] = -n[4]; }
              if (n[5] < 0) { n[3] += n[5]; n[5] = -n[5]; }
              native.putImageData(P(this).canvas, data.data, w, h, n[0], n[1], n[2], n[3], n[4], n[5]);
            }
          }
          pathMethods(CanvasRenderingContext2D.prototype, (self, cmd) => {
            // The points of the current default path are transformed when they are added: a changed transform starts a segment.
            const p = P(self);
            if (!sameMatrix(p.pathM, p.s.m)) { p.pathM = p.s.m.slice(); p.path.push(10, ...p.pathM); }
            p.path.push(...cmd);
          });

          const currentPath = (p) => p.path;
          function pathAndRule(p, a, b) {
            if (a instanceof Path2D) return [P(a).cmds, b === 'evenodd' ? 'evenodd' : 'nonzero'];
            return [currentPath(p), a === 'evenodd' ? 'evenodd' : 'nonzero'];
          }
          function setStyle(s, which, v) {
            if (v instanceof CanvasGradient || v instanceof CanvasPattern) { s[which] = v; s[which + 'Native'] = v; return; }
            const c = native.parseColor(String(v));
            if (c === null) return;
            s[which] = serializeColor(c);
            s[which + 'Native'] = { c };
          }
          function nativeStyle(style) {
            if (style instanceof CanvasGradient) { const g = P(style); return { k: g.k, g: g.g, s: g.stops }; }
            if (style instanceof CanvasPattern) { const t = P(style); return { p: t.p, r: t.r, m: t.m }; }
            return style;
          }
          function drawState(p, which) {
            const s = p.s;
            const dir = s.dir === 2 ? (p.canvas.closest('[dir]')?.getAttribute('dir') === 'rtl' ? 1 : 0) : s.dir;
            return { m: s.m, st: nativeStyle(s[which + 'Native']), a: s.a, op: s.op, lw: s.lw, cap: s.cap, join: s.join, ml: s.ml,
              dash: s.dash, doff: s.doff, sc: s.sc, sb: s.sb, sx: s.sx, sy: s.sy, f: s.f, ta: s.ta, tb: s.tb, dir, sm: s.sm };
          }
          function drawText(self, text, x, y, maxWidth, stroke) {
            const p = P(self);
            x = +x; y = +y;
            if (!finite(x, y)) return;
            let max;
            if (maxWidth !== undefined) { max = +maxWidth; if (!Number.isFinite(max) || max <= 0) return; }
            native.text(p.canvas, String(text), x, y, max, stroke, drawState(p, stroke ? 'stroke' : 'fill'));
          }

          // ---- HTMLCanvasElement ----
          const canvasProto = HTMLCanvasElement.prototype;
          Object.defineProperty(canvasProto, 'getContext', { value: function getContext(contextId) {
            if (!(this instanceof HTMLCanvasElement)) throw new TypeError('Illegal invocation');
            if (String(contextId) !== '2d') return null;
            let context = contexts.get(this);
            if (context === undefined) {
              if (!native.has(this)) return null;
              context = make(CanvasRenderingContext2D, { canvas: this, s: initialState(), stack: [], path: [], pathM: IDENTITY });
              contexts.set(this, context);
            }
            return context;
          }, writable: true, enumerable: true, configurable: true });
          Object.defineProperty(canvasProto, 'toDataURL', { value: function toDataURL() {
            if (!(this instanceof HTMLCanvasElement)) throw new TypeError('Illegal invocation');
            if (this.width === 0 || this.height === 0) return 'data:,';
            return native.png(this, false);
          }, writable: true, enumerable: true, configurable: true });
          Object.defineProperty(canvasProto, 'toBlob', { value: function toBlob(callback) {
            if (!(this instanceof HTMLCanvasElement)) throw new TypeError('Illegal invocation');
            if (typeof callback !== 'function') throw new TypeError("Failed to execute 'toBlob' on 'HTMLCanvasElement': The callback provided as parameter 1 is not a function.");
            const blob = this.width === 0 || this.height === 0 ? null : new Blob([new Uint8Array(native.png(this, true))], { type: 'image/png' });
            setTimeout(() => callback(blob), 0);
          }, writable: true, enumerable: true, configurable: true });
          // Setting width or height (even to the same value) resets the bitmap and the context (HTML, §4.12.5).
          for (const name of ['width', 'height']) {
            const descriptor = Object.getOwnPropertyDescriptor(canvasProto, name);
            Object.defineProperty(canvasProto, name, { ...descriptor, set(value) {
              descriptor.set.call(this, value);
              const context = contexts.get(this);
              if (context !== undefined) context.reset();
            } });
          }

          function createImageBitmap(source, ...args) {
            return new Promise((resolve) => {
              let handle;
              if (source instanceof ImageData) handle = native.bitmapFromData(source.data, source.width, source.height);
              else handle = sourceHandle(source, 'createImageBitmap');
              if (handle === null) throw domError('InvalidStateError', "Failed to execute 'createImageBitmap': The source image could not be decoded.");
              if (args.length >= 4) {
                const n = args.slice(0, 4).map((v) => Math.trunc(+v));
                if (!finite(...n) || n[2] === 0 || n[3] === 0) throw new RangeError("Failed to execute 'createImageBitmap': The crop rect width or height is 0.");
                if (n[2] < 0) { n[0] += n[2]; n[2] = -n[2]; }
                if (n[3] < 0) { n[1] += n[3]; n[3] = -n[3]; }
                handle = native.bitmapCrop(handle, ...n);
              }
              resolve(bitmap(handle));
            });
          }

          for (const [C, name] of [[Path2D, 'Path2D'], [CanvasGradient, 'CanvasGradient'], [CanvasPattern, 'CanvasPattern'],
            [ImageData, 'ImageData'], [TextMetrics, 'TextMetrics'], [ImageBitmap, 'ImageBitmap'],
            [CanvasRenderingContext2D, 'CanvasRenderingContext2D']]) {
            tag(C, name);
            define(name, C);
          }
          define('createImageBitmap', createImageBitmap);
        })
        """;
}
