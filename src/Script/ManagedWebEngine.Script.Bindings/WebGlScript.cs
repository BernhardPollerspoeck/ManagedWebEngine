namespace ManagedWebEngine.Script.Bindings;

/// <summary>
/// WebGL 1 and 2 in JavaScript, shared by both script engines (#1220, #1221, #1577): getContext('webgl',
/// 'experimental-webgl', 'webgl2') beside the 2D context, WebGLRenderingContext and WebGL2RenderingContext with their
/// methods and constants, the WebGL* object wrappers, WebGLActiveInfo, WebGLShaderPrecisionFormat, WebGLContextEvent and
/// the extensions. Typed array arguments become bytes and a kind; each native operation takes the canvas first and calls
/// its context. The function returns the factory of the object wrappers by kind, which the engine calls for each new
/// WebGL object.
/// </summary>
public static class WebGlScript
{
    /// <summary>The script URL of this JavaScript; never a page position.</summary>
    public const string SourceUrl = "managedwebengine:webgl-bindings";

    /// <summary>The JavaScript: a function expression the engine calls with its native operations.</summary>
    public const string Source = """
        (function (native) {
          'use strict';
          const g = globalThis;
          const define = (name, value) => Object.defineProperty(g, name, { value, writable: true, enumerable: false, configurable: true });
          const priv = new WeakMap();
          const P = (o) => { const s = priv.get(o); if (s === undefined) throw new TypeError('Illegal invocation'); return s; };
          let internal = false;
          const make = (C, state) => { internal = true; try { const o = new C(); priv.set(o, state); return o; } finally { internal = false; } };
          const illegal = () => { if (!internal) throw new TypeError('Illegal constructor'); };

          const C = {
            DEPTH_BUFFER_BIT: 0x100, STENCIL_BUFFER_BIT: 0x400, COLOR_BUFFER_BIT: 0x4000, POINTS: 0, LINES: 1, LINE_LOOP: 2,
            LINE_STRIP: 3, TRIANGLES: 4, TRIANGLE_STRIP: 5, TRIANGLE_FAN: 6, ZERO: 0, ONE: 1, SRC_COLOR: 0x300,
            ONE_MINUS_SRC_COLOR: 0x301, SRC_ALPHA: 0x302, ONE_MINUS_SRC_ALPHA: 0x303, DST_ALPHA: 0x304, ONE_MINUS_DST_ALPHA: 0x305,
            DST_COLOR: 0x306, ONE_MINUS_DST_COLOR: 0x307, SRC_ALPHA_SATURATE: 0x308, FUNC_ADD: 0x8006, BLEND_EQUATION: 0x8009,
            BLEND_EQUATION_RGB: 0x8009, BLEND_EQUATION_ALPHA: 0x883D, FUNC_SUBTRACT: 0x800A, FUNC_REVERSE_SUBTRACT: 0x800B,
            BLEND_DST_RGB: 0x80C8, BLEND_SRC_RGB: 0x80C9, BLEND_DST_ALPHA: 0x80CA, BLEND_SRC_ALPHA: 0x80CB, CONSTANT_COLOR: 0x8001,
            ONE_MINUS_CONSTANT_COLOR: 0x8002, CONSTANT_ALPHA: 0x8003, ONE_MINUS_CONSTANT_ALPHA: 0x8004, BLEND_COLOR: 0x8005,
            ARRAY_BUFFER: 0x8892, ELEMENT_ARRAY_BUFFER: 0x8893, ARRAY_BUFFER_BINDING: 0x8894, ELEMENT_ARRAY_BUFFER_BINDING: 0x8895,
            STREAM_DRAW: 0x88E0, STATIC_DRAW: 0x88E4, DYNAMIC_DRAW: 0x88E8, BUFFER_SIZE: 0x8764, BUFFER_USAGE: 0x8765,
            CURRENT_VERTEX_ATTRIB: 0x8626, FRONT: 0x404, BACK: 0x405, FRONT_AND_BACK: 0x408, CULL_FACE: 0xB44, BLEND: 0xBE2,
            DITHER: 0xBD0, STENCIL_TEST: 0xB90, DEPTH_TEST: 0xB71, SCISSOR_TEST: 0xC11, POLYGON_OFFSET_FILL: 0x8037,
            SAMPLE_ALPHA_TO_COVERAGE: 0x809E, SAMPLE_COVERAGE: 0x80A0, NO_ERROR: 0, INVALID_ENUM: 0x500, INVALID_VALUE: 0x501,
            INVALID_OPERATION: 0x502, OUT_OF_MEMORY: 0x505, CW: 0x900, CCW: 0x901, LINE_WIDTH: 0xB21,
            ALIASED_POINT_SIZE_RANGE: 0x846D, ALIASED_LINE_WIDTH_RANGE: 0x846E, CULL_FACE_MODE: 0xB45, FRONT_FACE: 0xB46,
            DEPTH_RANGE: 0xB70, DEPTH_WRITEMASK: 0xB72, DEPTH_CLEAR_VALUE: 0xB73, DEPTH_FUNC: 0xB74, STENCIL_CLEAR_VALUE: 0xB91,
            STENCIL_FUNC: 0xB92, STENCIL_FAIL: 0xB94, STENCIL_PASS_DEPTH_FAIL: 0xB95, STENCIL_PASS_DEPTH_PASS: 0xB96,
            STENCIL_REF: 0xB97, STENCIL_VALUE_MASK: 0xB93, STENCIL_WRITEMASK: 0xB98, STENCIL_BACK_FUNC: 0x8800,
            STENCIL_BACK_FAIL: 0x8801, STENCIL_BACK_PASS_DEPTH_FAIL: 0x8802, STENCIL_BACK_PASS_DEPTH_PASS: 0x8803,
            STENCIL_BACK_REF: 0x8CA3, STENCIL_BACK_VALUE_MASK: 0x8CA4, STENCIL_BACK_WRITEMASK: 0x8CA5, VIEWPORT: 0xBA2,
            SCISSOR_BOX: 0xC10, COLOR_CLEAR_VALUE: 0xC22, COLOR_WRITEMASK: 0xC23, UNPACK_ALIGNMENT: 0xCF5, PACK_ALIGNMENT: 0xD05,
            MAX_TEXTURE_SIZE: 0xD33, MAX_VIEWPORT_DIMS: 0xD3A, SUBPIXEL_BITS: 0xD50, RED_BITS: 0xD52, GREEN_BITS: 0xD53,
            BLUE_BITS: 0xD54, ALPHA_BITS: 0xD55, DEPTH_BITS: 0xD56, STENCIL_BITS: 0xD57, POLYGON_OFFSET_UNITS: 0x2A00,
            POLYGON_OFFSET_FACTOR: 0x8038, TEXTURE_BINDING_2D: 0x8069, SAMPLE_BUFFERS: 0x80A8, SAMPLES: 0x80A9,
            SAMPLE_COVERAGE_VALUE: 0x80AA, SAMPLE_COVERAGE_INVERT: 0x80AB, COMPRESSED_TEXTURE_FORMATS: 0x86A3, DONT_CARE: 0x1100,
            FASTEST: 0x1101, NICEST: 0x1102, GENERATE_MIPMAP_HINT: 0x8192, BYTE: 0x1400, UNSIGNED_BYTE: 0x1401, SHORT: 0x1402,
            UNSIGNED_SHORT: 0x1403, INT: 0x1404, UNSIGNED_INT: 0x1405, FLOAT: 0x1406, DEPTH_COMPONENT: 0x1902, ALPHA: 0x1906,
            RGB: 0x1907, RGBA: 0x1908, LUMINANCE: 0x1909, LUMINANCE_ALPHA: 0x190A, UNSIGNED_SHORT_4_4_4_4: 0x8033,
            UNSIGNED_SHORT_5_5_5_1: 0x8034, UNSIGNED_SHORT_5_6_5: 0x8363, FRAGMENT_SHADER: 0x8B30, VERTEX_SHADER: 0x8B31,
            MAX_VERTEX_ATTRIBS: 0x8869, MAX_VERTEX_UNIFORM_VECTORS: 0x8DFB, MAX_VARYING_VECTORS: 0x8DFC,
            MAX_COMBINED_TEXTURE_IMAGE_UNITS: 0x8B4D, MAX_VERTEX_TEXTURE_IMAGE_UNITS: 0x8B4C, MAX_TEXTURE_IMAGE_UNITS: 0x8872,
            MAX_FRAGMENT_UNIFORM_VECTORS: 0x8DFD, SHADER_TYPE: 0x8B4F, DELETE_STATUS: 0x8B80, LINK_STATUS: 0x8B82,
            VALIDATE_STATUS: 0x8B83, ATTACHED_SHADERS: 0x8B85, ACTIVE_UNIFORMS: 0x8B86, ACTIVE_ATTRIBUTES: 0x8B89,
            SHADING_LANGUAGE_VERSION: 0x8B8C, CURRENT_PROGRAM: 0x8B8D, NEVER: 0x200, LESS: 0x201, EQUAL: 0x202, LEQUAL: 0x203,
            GREATER: 0x204, NOTEQUAL: 0x205, GEQUAL: 0x206, ALWAYS: 0x207, KEEP: 0x1E00, REPLACE: 0x1E01, INCR: 0x1E02,
            DECR: 0x1E03, INVERT: 0x150A, INCR_WRAP: 0x8507, DECR_WRAP: 0x8508, VENDOR: 0x1F00, RENDERER: 0x1F01, VERSION: 0x1F02,
            NEAREST: 0x2600, LINEAR: 0x2601, NEAREST_MIPMAP_NEAREST: 0x2700, LINEAR_MIPMAP_NEAREST: 0x2701,
            NEAREST_MIPMAP_LINEAR: 0x2702, LINEAR_MIPMAP_LINEAR: 0x2703, TEXTURE_MAG_FILTER: 0x2800, TEXTURE_MIN_FILTER: 0x2801,
            TEXTURE_WRAP_S: 0x2802, TEXTURE_WRAP_T: 0x2803, TEXTURE_2D: 0xDE1, TEXTURE: 0x1702, TEXTURE_CUBE_MAP: 0x8513,
            TEXTURE_BINDING_CUBE_MAP: 0x8514, TEXTURE_CUBE_MAP_POSITIVE_X: 0x8515, TEXTURE_CUBE_MAP_NEGATIVE_X: 0x8516,
            TEXTURE_CUBE_MAP_POSITIVE_Y: 0x8517, TEXTURE_CUBE_MAP_NEGATIVE_Y: 0x8518, TEXTURE_CUBE_MAP_POSITIVE_Z: 0x8519,
            TEXTURE_CUBE_MAP_NEGATIVE_Z: 0x851A, MAX_CUBE_MAP_TEXTURE_SIZE: 0x851C, ACTIVE_TEXTURE: 0x84E0, REPEAT: 0x2901,
            CLAMP_TO_EDGE: 0x812F, MIRRORED_REPEAT: 0x8370, FLOAT_VEC2: 0x8B50, FLOAT_VEC3: 0x8B51, FLOAT_VEC4: 0x8B52,
            INT_VEC2: 0x8B53, INT_VEC3: 0x8B54, INT_VEC4: 0x8B55, BOOL: 0x8B56, BOOL_VEC2: 0x8B57, BOOL_VEC3: 0x8B58,
            BOOL_VEC4: 0x8B59, FLOAT_MAT2: 0x8B5A, FLOAT_MAT3: 0x8B5B, FLOAT_MAT4: 0x8B5C, SAMPLER_2D: 0x8B5E, SAMPLER_CUBE: 0x8B60,
            VERTEX_ATTRIB_ARRAY_ENABLED: 0x8622, VERTEX_ATTRIB_ARRAY_SIZE: 0x8623, VERTEX_ATTRIB_ARRAY_STRIDE: 0x8624,
            VERTEX_ATTRIB_ARRAY_TYPE: 0x8625, VERTEX_ATTRIB_ARRAY_NORMALIZED: 0x886A, VERTEX_ATTRIB_ARRAY_POINTER: 0x8645,
            VERTEX_ATTRIB_ARRAY_BUFFER_BINDING: 0x889F, IMPLEMENTATION_COLOR_READ_TYPE: 0x8B9A,
            IMPLEMENTATION_COLOR_READ_FORMAT: 0x8B9B, COMPILE_STATUS: 0x8B81, LOW_FLOAT: 0x8DF0, MEDIUM_FLOAT: 0x8DF1,
            HIGH_FLOAT: 0x8DF2, LOW_INT: 0x8DF3, MEDIUM_INT: 0x8DF4, HIGH_INT: 0x8DF5, FRAMEBUFFER: 0x8D40, RENDERBUFFER: 0x8D41,
            RGBA4: 0x8056, RGB5_A1: 0x8057, RGB565: 0x8D62, DEPTH_COMPONENT16: 0x81A5, STENCIL_INDEX8: 0x8D48,
            DEPTH_STENCIL: 0x84F9, RENDERBUFFER_WIDTH: 0x8D42, RENDERBUFFER_HEIGHT: 0x8D43, RENDERBUFFER_INTERNAL_FORMAT: 0x8D44,
            RENDERBUFFER_RED_SIZE: 0x8D50, RENDERBUFFER_GREEN_SIZE: 0x8D51, RENDERBUFFER_BLUE_SIZE: 0x8D52,
            RENDERBUFFER_ALPHA_SIZE: 0x8D53, RENDERBUFFER_DEPTH_SIZE: 0x8D54, RENDERBUFFER_STENCIL_SIZE: 0x8D55,
            FRAMEBUFFER_ATTACHMENT_OBJECT_TYPE: 0x8CD0, FRAMEBUFFER_ATTACHMENT_OBJECT_NAME: 0x8CD1,
            FRAMEBUFFER_ATTACHMENT_TEXTURE_LEVEL: 0x8CD2, FRAMEBUFFER_ATTACHMENT_TEXTURE_CUBE_MAP_FACE: 0x8CD3,
            COLOR_ATTACHMENT0: 0x8CE0, DEPTH_ATTACHMENT: 0x8D00, STENCIL_ATTACHMENT: 0x8D20, DEPTH_STENCIL_ATTACHMENT: 0x821A,
            NONE: 0, FRAMEBUFFER_COMPLETE: 0x8CD5, FRAMEBUFFER_INCOMPLETE_ATTACHMENT: 0x8CD6,
            FRAMEBUFFER_INCOMPLETE_MISSING_ATTACHMENT: 0x8CD7, FRAMEBUFFER_INCOMPLETE_DIMENSIONS: 0x8CD9,
            FRAMEBUFFER_UNSUPPORTED: 0x8CDD, FRAMEBUFFER_BINDING: 0x8CA6, RENDERBUFFER_BINDING: 0x8CA7,
            MAX_RENDERBUFFER_SIZE: 0x84E8, INVALID_FRAMEBUFFER_OPERATION: 0x506, UNPACK_FLIP_Y_WEBGL: 0x9240,
            UNPACK_PREMULTIPLY_ALPHA_WEBGL: 0x9241, CONTEXT_LOST_WEBGL: 0x9242, UNPACK_COLORSPACE_CONVERSION_WEBGL: 0x9243,
            BROWSER_DEFAULT_WEBGL: 0x9244,
          };
          for (let i = 0; i < 32; i++) C['TEXTURE' + i] = 0x84C0 + i;

          // A typed array argument as its bytes and its kind (the context checks the kind against the type).
          const KINDS = [[Int8Array, 'Int8'], [Uint8Array, 'Uint8'], [Uint8ClampedArray, 'Uint8Clamped'], [Int16Array, 'Int16'],
            [Uint16Array, 'Uint16'], [Int32Array, 'Int32'], [Uint32Array, 'Uint32'], [Float32Array, 'Float32'], [Float64Array, 'Float64'],
            [DataView, 'DataView']];
          const kindOf = (v) => { for (const [T, k] of KINDS) if (v instanceof T) return k; return 'None'; };
          const bytesOf = (v) => {
            if (v instanceof ArrayBuffer) return new Uint8Array(v);
            if (ArrayBuffer.isView(v)) return new Uint8Array(v.buffer, v.byteOffset, v.byteLength);
            throw new TypeError("parameter is not of type 'ArrayBufferView'.");
          };
          const floats = (v) => bytesOf(v instanceof Float32Array ? v : new Float32Array(Array.from(v)));
          const ints = (v) => bytesOf(v instanceof Int32Array ? v : new Int32Array(Array.from(v)));
          const uints = (v) => bytesOf(v instanceof Uint32Array ? v : new Uint32Array(Array.from(v)));
          const span = (v, offset, length) => {
            if (offset === undefined) return v;
            const o = offset >>> 0, n = length === undefined || length === 0 ? v.length - o : length >>> 0;
            return v.subarray(o, o + n);
          };

          function WebGLObject() { illegal(); }
          const objectClass = (name) => { const K = { [name]: function () { illegal(); } }[name]; Object.setPrototypeOf(K.prototype, WebGLObject.prototype); return K; };
          const OBJECTS = {
            Buffer: objectClass('WebGLBuffer'), Framebuffer: objectClass('WebGLFramebuffer'), Program: objectClass('WebGLProgram'),
            Renderbuffer: objectClass('WebGLRenderbuffer'), Shader: objectClass('WebGLShader'), Texture: objectClass('WebGLTexture'),
          };
          function WebGLUniformLocation() { illegal(); }
          OBJECTS.UniformLocation = WebGLUniformLocation;
          // WebGL 2 (#1221).
          OBJECTS.VertexArrayObject = objectClass('WebGLVertexArrayObject');
          OBJECTS.Sampler = objectClass('WebGLSampler');
          OBJECTS.Query = objectClass('WebGLQuery');
          OBJECTS.Sync = objectClass('WebGLSync');
          OBJECTS.TransformFeedback = objectClass('WebGLTransformFeedback');
          class WebGLActiveInfo {
            constructor() { illegal(); }
            get size() { return P(this)[0]; }
            get type() { return P(this)[1]; }
            get name() { return P(this)[2]; }
          }
          class WebGLShaderPrecisionFormat {
            constructor() { illegal(); }
            get rangeMin() { return P(this)[0]; }
            get rangeMax() { return P(this)[1]; }
            get precision() { return P(this)[2]; }
          }
          class WebGLContextEvent extends Event {
            #message;
            constructor(type, init = {}) { super(type, init); this.#message = init.statusMessage === undefined ? '' : String(init.statusMessage); }
            get statusMessage() { return this.#message; }
          }

          const info = (a) => a === null ? null : make(WebGLActiveInfo, a);
          const ATTRIBUTES = ['alpha', 'depth', 'stencil', 'antialias', 'premultipliedAlpha', 'preserveDrawingBuffer'];

          class WebGLRenderingContext {
            constructor() { illegal(); }
            get canvas() { return P(this).canvas; }
            get drawingBufferWidth() { return native.size(P(this).canvas)[0]; }
            get drawingBufferHeight() { return native.size(P(this).canvas)[1]; }
            get drawingBufferColorSpace() { return 'srgb'; }
            getContextAttributes() {
              const p = P(this);
              if (native.isContextLost(p.canvas)) return null;
              const a = native.attributes(p.canvas);
              const result = { powerPreference: 'default', failIfMajorPerformanceCaveat: false, desynchronized: false };
              ATTRIBUTES.forEach((name, i) => { result[name] = a[i]; });
              return result;
            }
            isContextLost() { return native.isContextLost(P(this).canvas); }
            getSupportedExtensions() { const p = P(this); return native.isContextLost(p.canvas) ? null : native.supportedExtensions(p.canvas); }
            getExtension(name) {
              const p = P(this);
              const wanted = String(name).toLowerCase();
              const found = native.supportedExtensions(p.canvas).find((e) => e.toLowerCase() === wanted);
              if (found === undefined) return null;
              let ext = p.extensions.get(found);
              if (ext === undefined) {
                if (!native.enableExtension(p.canvas, found)) return null;
                ext = makeExtension(found, this);
                p.extensions.set(found, ext);
              }
              return ext;
            }
            bufferData(target, data, usage) {
              const c = P(this).canvas;
              if (typeof data === 'number') native.bufferDataSize(c, target, data, usage);
              else if (data === null || data === undefined) native.bufferDataSize(c, target, -1, usage);
              else native.bufferData(c, target, bytesOf(data), usage);
            }
            bufferSubData(target, offset, data) { native.bufferSubData(P(this).canvas, target, offset, bytesOf(data)); }
            texImage2D(target, level, internalformat, ...rest) {
              const c = P(this).canvas;
              if (rest.length >= 6) {
                const [width, height, border, format, type, pixels] = rest;
                const hasPixels = pixels !== null && pixels !== undefined;
                native.texImage2D(c, target, level, internalformat, width, height, border, format, type, hasPixels ? bytesOf(pixels) : null, hasPixels ? kindOf(pixels) : 'None');
                return;
              }
              const [format, type, source] = rest;
              if (source instanceof ImageData) native.texImageData(c, target, level, internalformat, format, type, source.data, source.width, source.height);
              else if (source instanceof HTMLImageElement || source instanceof HTMLCanvasElement) native.texImageElement(c, target, level, internalformat, format, type, source);
              else throw new TypeError("Failed to execute 'texImage2D' on 'WebGLRenderingContext': Overload resolution failed.");
            }
            texSubImage2D(target, level, xoffset, yoffset, ...rest) {
              const c = P(this).canvas;
              if (rest.length >= 5) {
                const [width, height, format, type, pixels] = rest;
                if (pixels === null || pixels === undefined) throw new TypeError("Failed to execute 'texSubImage2D' on 'WebGLRenderingContext': no pixels.");
                native.texSubImage2D(c, target, level, xoffset, yoffset, width, height, format, type, bytesOf(pixels), kindOf(pixels));
                return;
              }
              const [format, type, source] = rest;
              if (source instanceof ImageData) native.texSubImageData(c, target, level, xoffset, yoffset, format, type, source.data, source.width, source.height);
              else if (source instanceof HTMLImageElement || source instanceof HTMLCanvasElement) native.texSubImageElement(c, target, level, xoffset, yoffset, format, type, source);
              else throw new TypeError("Failed to execute 'texSubImage2D' on 'WebGLRenderingContext': Overload resolution failed.");
            }
            compressedTexImage2D(target, level, internalformat, width, height, border, data) {
              native.compressedTexImage2D(P(this).canvas, target, level, internalformat, width, height, border, bytesOf(data));
            }
            compressedTexSubImage2D(target, level, xoffset, yoffset, width, height, format, data) {
              native.compressedTexSubImage2D(P(this).canvas, target, level, xoffset, yoffset, width, height, format, bytesOf(data));
            }
            readPixels(x, y, width, height, format, type, pixels) {
              if (pixels === null || pixels === undefined) throw new TypeError("Failed to execute 'readPixels' on 'WebGLRenderingContext': parameter 7 is not of type 'ArrayBufferView'.");
              const target = bytesOf(pixels);
              const result = native.readPixels(P(this).canvas, x, y, width, height, format, type, target, kindOf(pixels));
              target.set(result.subarray(0, target.length));
            }
            getActiveAttrib(program, index) { return info(native.getActiveAttrib(P(this).canvas, program, index)); }
            getActiveUniform(program, index) { return info(native.getActiveUniform(P(this).canvas, program, index)); }
            getShaderPrecisionFormat(shaderType, precisionType) {
              const r = native.getShaderPrecisionFormat(P(this).canvas, shaderType, precisionType);
              return r === null ? null : make(WebGLShaderPrecisionFormat, r);
            }
            vertexAttrib1f(index, x) { native.vertexAttribf(P(this).canvas, index, floats([x])); }
            vertexAttrib2f(index, x, y) { native.vertexAttribf(P(this).canvas, index, floats([x, y])); }
            vertexAttrib3f(index, x, y, z) { native.vertexAttribf(P(this).canvas, index, floats([x, y, z])); }
            vertexAttrib4f(index, x, y, z, w) { native.vertexAttribf(P(this).canvas, index, floats([x, y, z, w])); }
            vertexAttrib1fv(index, v) { native.vertexAttribf(P(this).canvas, index, floats(Array.from(v).slice(0, 1))); }
            vertexAttrib2fv(index, v) { native.vertexAttribf(P(this).canvas, index, floats(Array.from(v).slice(0, 2))); }
            vertexAttrib3fv(index, v) { native.vertexAttribf(P(this).canvas, index, floats(Array.from(v).slice(0, 3))); }
            vertexAttrib4fv(index, v) { native.vertexAttribf(P(this).canvas, index, floats(Array.from(v).slice(0, 4))); }
          }

          // The methods that take numbers, booleans, strings and WebGL objects as they are.
          for (const name of ['getError', 'getParameter', 'activeTexture', 'blendColor', 'blendEquation', 'blendEquationSeparate',
            'blendFunc', 'blendFuncSeparate', 'clearColor', 'clearDepth', 'clearStencil', 'colorMask', 'cullFace', 'depthFunc',
            'depthMask', 'depthRange', 'disable', 'enable', 'isEnabled', 'frontFace', 'hint', 'lineWidth', 'pixelStorei',
            'polygonOffset', 'sampleCoverage', 'scissor', 'stencilFunc', 'stencilFuncSeparate', 'stencilMask', 'stencilMaskSeparate',
            'stencilOp', 'stencilOpSeparate', 'viewport', 'flush', 'finish', 'clear', 'drawArrays', 'drawElements',
            'createBuffer', 'createFramebuffer', 'createProgram', 'createRenderbuffer', 'createShader', 'createTexture',
            'bindBuffer', 'getBufferParameter', 'bindFramebuffer', 'checkFramebufferStatus', 'framebufferRenderbuffer',
            'framebufferTexture2D', 'getFramebufferAttachmentParameter', 'bindRenderbuffer', 'renderbufferStorage',
            'getRenderbufferParameter', 'bindTexture', 'copyTexImage2D', 'copyTexSubImage2D', 'generateMipmap', 'texParameterf',
            'texParameteri', 'getTexParameter', 'shaderSource', 'compileShader', 'getShaderParameter', 'getShaderInfoLog',
            'getShaderSource', 'attachShader', 'detachShader', 'getAttachedShaders', 'bindAttribLocation', 'linkProgram',
            'validateProgram', 'useProgram', 'getProgramParameter', 'getProgramInfoLog', 'getAttribLocation', 'getUniformLocation',
            'getUniform', 'enableVertexAttribArray', 'disableVertexAttribArray', 'vertexAttribPointer', 'getVertexAttrib',
            'getVertexAttribOffset']) {
            const call = native[name];
            Object.defineProperty(WebGLRenderingContext.prototype, name, {
              value: { [name](...args) { return call(P(this).canvas, ...args); } }[name], writable: true, enumerable: true, configurable: true,
            });
          }
          for (const [kind, names] of [['Buffer', ['deleteBuffer', 'isBuffer']], ['Framebuffer', ['deleteFramebuffer', 'isFramebuffer']],
            ['Program', ['deleteProgram', 'isProgram']], ['Renderbuffer', ['deleteRenderbuffer', 'isRenderbuffer']],
            ['Shader', ['deleteShader', 'isShader']], ['Texture', ['deleteTexture', 'isTexture']]]) {
            const T = OBJECTS[kind];
            const check = (v) => { if (v !== null && v !== undefined && !(v instanceof T)) throw new TypeError(`parameter 1 is not of type '${T.name}'.`); };
            Object.defineProperty(WebGLRenderingContext.prototype, names[0], {
              value: { [names[0]](v) { check(v); native.delete(P(this).canvas, v ?? null); } }[names[0]], writable: true, enumerable: true, configurable: true,
            });
            Object.defineProperty(WebGLRenderingContext.prototype, names[1], {
              value: { [names[1]](v) { check(v); return v === null || v === undefined ? false : native.isObject(P(this).canvas, v); } }[names[1]], writable: true, enumerable: true, configurable: true,
            });
          }
          for (const n of [1, 2, 3, 4]) {
            const set = (name, body) => Object.defineProperty(WebGLRenderingContext.prototype, name, { value: { [name]: body }[name], writable: true, enumerable: true, configurable: true });
            set(`uniform${n}f`, function (location, ...v) { native.uniformf(P(this).canvas, location, n, floats(v.slice(0, n))); });
            set(`uniform${n}i`, function (location, ...v) { native.uniformi(P(this).canvas, location, n, ints(v.slice(0, n))); });
            set(`uniform${n}fv`, function (location, v, offset, length) { native.uniformf(P(this).canvas, location, n, floats(span(v, offset, length))); });
            set(`uniform${n}iv`, function (location, v, offset, length) { native.uniformi(P(this).canvas, location, n, ints(span(v, offset, length))); });
            if (n > 1) set(`uniformMatrix${n}fv`, function (location, transpose, v) { native.uniformMatrix(P(this).canvas, location, n, transpose, floats(v)); });
          }
          for (const [name, value] of Object.entries(C)) {
            const d = { value, writable: false, enumerable: true, configurable: false };
            Object.defineProperty(WebGLRenderingContext, name, d);
            Object.defineProperty(WebGLRenderingContext.prototype, name, d);
          }

          function makeExtension(name, gl) {
            const c = P(gl).canvas;
            const ext = {};
            switch (name) {
              case 'ANGLE_instanced_arrays':
                ext.VERTEX_ATTRIB_ARRAY_DIVISOR_ANGLE = 0x88FE;
                ext.drawArraysInstancedANGLE = (mode, first, count, primcount) => native.drawArraysInstanced(c, mode, first, count, primcount);
                ext.drawElementsInstancedANGLE = (mode, count, type, offset, primcount) => native.drawElementsInstanced(c, mode, count, type, offset, primcount);
                ext.vertexAttribDivisorANGLE = (index, divisor) => native.vertexAttribDivisor(c, index, divisor);
                break;
              case 'OES_standard_derivatives':
                ext.FRAGMENT_SHADER_DERIVATIVE_HINT_OES = 0x8B8B;
                break;
              case 'EXT_texture_filter_anisotropic':
                ext.TEXTURE_MAX_ANISOTROPY_EXT = 0x84FE;
                ext.MAX_TEXTURE_MAX_ANISOTROPY_EXT = 0x84FF;
                break;
              case 'WEBGL_lose_context':
                ext.loseContext = () => {
                  if (native.isContextLost(c)) return;
                  native.loseContext(c);
                  setTimeout(() => c.dispatchEvent(new WebGLContextEvent('webglcontextlost', { cancelable: true, statusMessage: '' })), 0);
                };
                ext.restoreContext = () => {
                  if (!native.isContextLost(c)) return;
                  setTimeout(() => {
                    native.restoreContext(c);
                    P(gl).extensions.clear();
                    c.dispatchEvent(new WebGLContextEvent('webglcontextrestored', { statusMessage: '' }));
                  }, 0);
                };
                break;
            }
            Object.defineProperty(ext, Symbol.toStringTag, { value: name, configurable: true });
            return ext;
          }

          // ---- WebGL2RenderingContext (#1221): every WebGL 1 method, WebGL 2's overloads and additions, and its constants ----
          const C2 = {
            READ_BUFFER: 0xC02, UNPACK_ROW_LENGTH: 0xCF2, UNPACK_SKIP_ROWS: 0xCF3, UNPACK_SKIP_PIXELS: 0xCF4, PACK_ROW_LENGTH: 0xD02,
            PACK_SKIP_ROWS: 0xD03, PACK_SKIP_PIXELS: 0xD04, COLOR: 0x1800, DEPTH: 0x1801, STENCIL: 0x1802, RED: 0x1903, RGB8: 0x8051,
            RGBA8: 0x8058, RGB10_A2: 0x8059, TEXTURE_BINDING_3D: 0x806A, UNPACK_SKIP_IMAGES: 0x806D, UNPACK_IMAGE_HEIGHT: 0x806E,
            TEXTURE_3D: 0x806F, TEXTURE_WRAP_R: 0x8072, MAX_3D_TEXTURE_SIZE: 0x8073, UNSIGNED_INT_2_10_10_10_REV: 0x8368,
            MAX_ELEMENTS_VERTICES: 0x80E8, MAX_ELEMENTS_INDICES: 0x80E9, TEXTURE_MIN_LOD: 0x813A, TEXTURE_MAX_LOD: 0x813B,
            TEXTURE_BASE_LEVEL: 0x813C, TEXTURE_MAX_LEVEL: 0x813D, MIN: 0x8007, MAX: 0x8008, DEPTH_COMPONENT24: 0x81A6,
            MAX_TEXTURE_LOD_BIAS: 0x84FD, TEXTURE_COMPARE_MODE: 0x884C, TEXTURE_COMPARE_FUNC: 0x884D, CURRENT_QUERY: 0x8865,
            QUERY_RESULT: 0x8866, QUERY_RESULT_AVAILABLE: 0x8867, STREAM_READ: 0x88E1, STREAM_COPY: 0x88E2, STATIC_READ: 0x88E5,
            STATIC_COPY: 0x88E6, DYNAMIC_READ: 0x88E9, DYNAMIC_COPY: 0x88EA, MAX_DRAW_BUFFERS: 0x8824,
            MAX_FRAGMENT_UNIFORM_COMPONENTS: 0x8B49, MAX_VERTEX_UNIFORM_COMPONENTS: 0x8B4A, SAMPLER_3D: 0x8B5F,
            SAMPLER_2D_SHADOW: 0x8B62, FRAGMENT_SHADER_DERIVATIVE_HINT: 0x8B8B, PIXEL_PACK_BUFFER: 0x88EB, PIXEL_UNPACK_BUFFER: 0x88EC,
            PIXEL_PACK_BUFFER_BINDING: 0x88ED, PIXEL_UNPACK_BUFFER_BINDING: 0x88EF, FLOAT_MAT2x3: 0x8B65, FLOAT_MAT2x4: 0x8B66,
            FLOAT_MAT3x2: 0x8B67, FLOAT_MAT3x4: 0x8B68, FLOAT_MAT4x2: 0x8B69, FLOAT_MAT4x3: 0x8B6A, SRGB: 0x8C40, SRGB8: 0x8C41,
            SRGB8_ALPHA8: 0x8C43, COMPARE_REF_TO_TEXTURE: 0x884E, RGBA32F: 0x8814, RGB32F: 0x8815, RGBA16F: 0x881A, RGB16F: 0x881B,
            VERTEX_ATTRIB_ARRAY_INTEGER: 0x88FD, MAX_ARRAY_TEXTURE_LAYERS: 0x88FF, MIN_PROGRAM_TEXEL_OFFSET: 0x8904,
            MAX_PROGRAM_TEXEL_OFFSET: 0x8905, MAX_VARYING_COMPONENTS: 0x8B4B, TEXTURE_2D_ARRAY: 0x8C1A, TEXTURE_BINDING_2D_ARRAY: 0x8C1D,
            R11F_G11F_B10F: 0x8C3A, UNSIGNED_INT_10F_11F_11F_REV: 0x8C3B, RGB9_E5: 0x8C3D, UNSIGNED_INT_5_9_9_9_REV: 0x8C3E,
            TRANSFORM_FEEDBACK_BUFFER_MODE: 0x8C7F, MAX_TRANSFORM_FEEDBACK_SEPARATE_COMPONENTS: 0x8C80,
            TRANSFORM_FEEDBACK_VARYINGS: 0x8C83, TRANSFORM_FEEDBACK_BUFFER_START: 0x8C84, TRANSFORM_FEEDBACK_BUFFER_SIZE: 0x8C85,
            TRANSFORM_FEEDBACK_PRIMITIVES_WRITTEN: 0x8C88, RASTERIZER_DISCARD: 0x8C89,
            MAX_TRANSFORM_FEEDBACK_INTERLEAVED_COMPONENTS: 0x8C8A, MAX_TRANSFORM_FEEDBACK_SEPARATE_ATTRIBS: 0x8C8B,
            INTERLEAVED_ATTRIBS: 0x8C8C, SEPARATE_ATTRIBS: 0x8C8D, TRANSFORM_FEEDBACK_BUFFER: 0x8C8E,
            TRANSFORM_FEEDBACK_BUFFER_BINDING: 0x8C8F, RGBA32UI: 0x8D70, RGB32UI: 0x8D71, RGBA16UI: 0x8D76, RGB16UI: 0x8D77,
            RGBA8UI: 0x8D7C, RGB8UI: 0x8D7D, RGBA32I: 0x8D82, RGB32I: 0x8D83, RGBA16I: 0x8D88, RGB16I: 0x8D89, RGBA8I: 0x8D8E,
            RGB8I: 0x8D8F, RED_INTEGER: 0x8D94, RGB_INTEGER: 0x8D98, RGBA_INTEGER: 0x8D99, SAMPLER_2D_ARRAY: 0x8DC1,
            SAMPLER_2D_ARRAY_SHADOW: 0x8DC4, SAMPLER_CUBE_SHADOW: 0x8DC5, UNSIGNED_INT_VEC2: 0x8DC6, UNSIGNED_INT_VEC3: 0x8DC7,
            UNSIGNED_INT_VEC4: 0x8DC8, INT_SAMPLER_2D: 0x8DCA, INT_SAMPLER_3D: 0x8DCB, INT_SAMPLER_CUBE: 0x8DCC,
            INT_SAMPLER_2D_ARRAY: 0x8DCF, UNSIGNED_INT_SAMPLER_2D: 0x8DD2, UNSIGNED_INT_SAMPLER_3D: 0x8DD3,
            UNSIGNED_INT_SAMPLER_CUBE: 0x8DD4, UNSIGNED_INT_SAMPLER_2D_ARRAY: 0x8DD7, DEPTH_COMPONENT32F: 0x8CAC,
            DEPTH32F_STENCIL8: 0x8CAD, FLOAT_32_UNSIGNED_INT_24_8_REV: 0x8DAD, FRAMEBUFFER_ATTACHMENT_COLOR_ENCODING: 0x8210,
            FRAMEBUFFER_ATTACHMENT_COMPONENT_TYPE: 0x8211, FRAMEBUFFER_ATTACHMENT_RED_SIZE: 0x8212,
            FRAMEBUFFER_ATTACHMENT_GREEN_SIZE: 0x8213, FRAMEBUFFER_ATTACHMENT_BLUE_SIZE: 0x8214,
            FRAMEBUFFER_ATTACHMENT_ALPHA_SIZE: 0x8215, FRAMEBUFFER_ATTACHMENT_DEPTH_SIZE: 0x8216,
            FRAMEBUFFER_ATTACHMENT_STENCIL_SIZE: 0x8217, FRAMEBUFFER_DEFAULT: 0x8218, UNSIGNED_INT_24_8: 0x84FA,
            DEPTH24_STENCIL8: 0x88F0, UNSIGNED_NORMALIZED: 0x8C17, DRAW_FRAMEBUFFER_BINDING: 0x8CA6, READ_FRAMEBUFFER: 0x8CA8,
            DRAW_FRAMEBUFFER: 0x8CA9, READ_FRAMEBUFFER_BINDING: 0x8CAA, RENDERBUFFER_SAMPLES: 0x8CAB,
            FRAMEBUFFER_ATTACHMENT_TEXTURE_LAYER: 0x8CD4, MAX_COLOR_ATTACHMENTS: 0x8CDF, FRAMEBUFFER_INCOMPLETE_MULTISAMPLE: 0x8D56,
            MAX_SAMPLES: 0x8D57, HALF_FLOAT: 0x140B, RG: 0x8227, RG_INTEGER: 0x8228, R8: 0x8229, RG8: 0x822B, R16F: 0x822D,
            R32F: 0x822E, RG16F: 0x822F, RG32F: 0x8230, R8I: 0x8231, R8UI: 0x8232, R16I: 0x8233, R16UI: 0x8234, R32I: 0x8235,
            R32UI: 0x8236, RG8I: 0x8237, RG8UI: 0x8238, RG16I: 0x8239, RG16UI: 0x823A, RG32I: 0x823B, RG32UI: 0x823C,
            VERTEX_ARRAY_BINDING: 0x85B5, R8_SNORM: 0x8F94, RG8_SNORM: 0x8F95, RGB8_SNORM: 0x8F96, RGBA8_SNORM: 0x8F97,
            SIGNED_NORMALIZED: 0x8F9C, COPY_READ_BUFFER: 0x8F36, COPY_WRITE_BUFFER: 0x8F37, COPY_READ_BUFFER_BINDING: 0x8F36,
            COPY_WRITE_BUFFER_BINDING: 0x8F37, UNIFORM_BUFFER: 0x8A11, UNIFORM_BUFFER_BINDING: 0x8A28, UNIFORM_BUFFER_START: 0x8A29,
            UNIFORM_BUFFER_SIZE: 0x8A2A, MAX_VERTEX_UNIFORM_BLOCKS: 0x8A2B, MAX_FRAGMENT_UNIFORM_BLOCKS: 0x8A2D,
            MAX_COMBINED_UNIFORM_BLOCKS: 0x8A2E, MAX_UNIFORM_BUFFER_BINDINGS: 0x8A2F, MAX_UNIFORM_BLOCK_SIZE: 0x8A30,
            MAX_COMBINED_VERTEX_UNIFORM_COMPONENTS: 0x8A31, MAX_COMBINED_FRAGMENT_UNIFORM_COMPONENTS: 0x8A33,
            UNIFORM_BUFFER_OFFSET_ALIGNMENT: 0x8A34, ACTIVE_UNIFORM_BLOCKS: 0x8A36, UNIFORM_TYPE: 0x8A37, UNIFORM_SIZE: 0x8A38,
            UNIFORM_BLOCK_INDEX: 0x8A3A, UNIFORM_OFFSET: 0x8A3B, UNIFORM_ARRAY_STRIDE: 0x8A3C, UNIFORM_MATRIX_STRIDE: 0x8A3D,
            UNIFORM_IS_ROW_MAJOR: 0x8A3E, UNIFORM_BLOCK_BINDING: 0x8A3F, UNIFORM_BLOCK_DATA_SIZE: 0x8A40,
            UNIFORM_BLOCK_ACTIVE_UNIFORMS: 0x8A42, UNIFORM_BLOCK_ACTIVE_UNIFORM_INDICES: 0x8A43,
            UNIFORM_BLOCK_REFERENCED_BY_VERTEX_SHADER: 0x8A44, UNIFORM_BLOCK_REFERENCED_BY_FRAGMENT_SHADER: 0x8A46,
            INVALID_INDEX: 0xFFFFFFFF, MAX_VERTEX_OUTPUT_COMPONENTS: 0x9122, MAX_FRAGMENT_INPUT_COMPONENTS: 0x9125,
            MAX_SERVER_WAIT_TIMEOUT: 0x9111, OBJECT_TYPE: 0x9112, SYNC_CONDITION: 0x9113, SYNC_STATUS: 0x9114, SYNC_FLAGS: 0x9115,
            SYNC_FENCE: 0x9116, SYNC_GPU_COMMANDS_COMPLETE: 0x9117, UNSIGNALED: 0x9118, SIGNALED: 0x9119, ALREADY_SIGNALED: 0x911A,
            TIMEOUT_EXPIRED: 0x911B, CONDITION_SATISFIED: 0x911C, WAIT_FAILED: 0x911D, SYNC_FLUSH_COMMANDS_BIT: 0x1,
            VERTEX_ATTRIB_ARRAY_DIVISOR: 0x88FE, ANY_SAMPLES_PASSED: 0x8C2F, ANY_SAMPLES_PASSED_CONSERVATIVE: 0x8D6A,
            SAMPLER_BINDING: 0x8919, RGB10_A2UI: 0x906F, INT_2_10_10_10_REV: 0x8D9F, TRANSFORM_FEEDBACK: 0x8E22,
            TRANSFORM_FEEDBACK_PAUSED: 0x8E23, TRANSFORM_FEEDBACK_ACTIVE: 0x8E24, TRANSFORM_FEEDBACK_BINDING: 0x8E25,
            TEXTURE_IMMUTABLE_FORMAT: 0x912F, MAX_ELEMENT_INDEX: 0x8D6B, TEXTURE_IMMUTABLE_LEVELS: 0x82DF, TIMEOUT_IGNORED: -1,
            MAX_CLIENT_WAIT_TIMEOUT_WEBGL: 0x9247,
          };
          for (let i = 0; i < 16; i++) { C2['DRAW_BUFFER' + i] = 0x8825 + i; C2['COLOR_ATTACHMENT' + i] = 0x8CE0 + i; }

          class WebGL2RenderingContext {
            constructor() { illegal(); }
            bufferData(target, data, usage, srcOffset, length) {
              const c = P(this).canvas;
              if (typeof data === 'number') native.bufferDataSize(c, target, data, usage);
              else if (data === null || data === undefined) native.bufferDataSize(c, target, -1, usage);
              else native.bufferData(c, target, viewBytes(data, srcOffset, length), usage);
            }
            bufferSubData(target, offset, data, srcOffset, length) { native.bufferSubData(P(this).canvas, target, offset, viewBytes(data, srcOffset, length)); }
            texImage2D(target, level, internalformat, ...rest) {
              if (rest.length < 6) { WebGLRenderingContext.prototype.texImage2D.call(this, target, level, internalformat, ...rest); return; }
              const c = P(this).canvas;
              const [width, height, border, format, type, src, srcOffset] = rest;
              if (typeof src === 'number') native.texImage2DOffset(c, target, level, internalformat, width, height, border, format, type, src);
              else if (isSource(src)) native.texImage2DSource(c, target, level, internalformat, width, height, border, format, type, ...sourceArgs(src));
              else {
                const hasPixels = src !== null && src !== undefined;
                native.texImage2D(c, target, level, internalformat, width, height, border, format, type, hasPixels ? viewBytes(src, srcOffset) : null, hasPixels ? kindOf(src) : 'None');
              }
            }
            texSubImage2D(target, level, xoffset, yoffset, ...rest) {
              if (rest.length < 5) { WebGLRenderingContext.prototype.texSubImage2D.call(this, target, level, xoffset, yoffset, ...rest); return; }
              const c = P(this).canvas;
              const [width, height, format, type, src, srcOffset] = rest;
              if (typeof src === 'number') native.texSubImage2DOffset(c, target, level, xoffset, yoffset, width, height, format, type, src);
              else if (isSource(src)) native.texSubImage2DSource(c, target, level, xoffset, yoffset, width, height, format, type, ...sourceArgs(src));
              else if (src === null || src === undefined) throw new TypeError("Failed to execute 'texSubImage2D' on 'WebGL2RenderingContext': no pixels.");
              else native.texSubImage2D(c, target, level, xoffset, yoffset, width, height, format, type, viewBytes(src, srcOffset), kindOf(src));
            }
            getBufferSubData(target, srcByteOffset, dst, dstOffset, length) {
              const view = viewBytes(dst, dstOffset, length);
              view.set(native.getBufferSubData(P(this).canvas, target, srcByteOffset, view.length));
            }
            texImage3D(target, level, internalformat, width, height, depth, border, format, type, pixels, srcOffset) {
              const c = P(this).canvas;
              if (typeof pixels === 'number') { native.texImage3DOffset(c, target, level, internalformat, width, height, depth, border, format, type, pixels); return; }
              if (isSource(pixels)) { native.texImage3DSource(c, target, level, internalformat, width, height, depth, border, format, type, ...sourceArgs(pixels)); return; }
              const hasPixels = pixels !== null && pixels !== undefined;
              native.texImage3D(P(this).canvas, target, level, internalformat, width, height, depth, border, format, type,
                hasPixels ? viewBytes(pixels, srcOffset) : null, hasPixels ? kindOf(pixels) : 'None');
            }
            texSubImage3D(target, level, xoffset, yoffset, zoffset, width, height, depth, format, type, pixels, srcOffset) {
              const c = P(this).canvas;
              if (typeof pixels === 'number') { native.texSubImage3DOffset(c, target, level, xoffset, yoffset, zoffset, width, height, depth, format, type, pixels); return; }
              if (isSource(pixels)) { native.texSubImage3DSource(c, target, level, xoffset, yoffset, zoffset, width, height, depth, format, type, ...sourceArgs(pixels)); return; }
              if (pixels === null || pixels === undefined) throw new TypeError("Failed to execute 'texSubImage3D' on 'WebGL2RenderingContext': no pixels.");
              native.texSubImage3D(P(this).canvas, target, level, xoffset, yoffset, zoffset, width, height, depth, format, type,
                viewBytes(pixels, srcOffset), kindOf(pixels));
            }
            compressedTexImage3D(target, level, internalformat, width, height, depth, border, data) {
              native.compressedTexImage3D(P(this).canvas, target, level, internalformat, width, height, depth, border, bytesOf(data));
            }
            compressedTexSubImage3D(target, level, xoffset, yoffset, zoffset, width, height, depth, format, data) {
              native.compressedTexSubImage3D(P(this).canvas, target, level, xoffset, yoffset, zoffset, width, height, depth, format, bytesOf(data));
            }
            readPixels(x, y, width, height, format, type, pixels, dstOffset) {
              const c = P(this).canvas;
              if (typeof pixels === 'number') { native.readPixelsOffset(c, x, y, width, height, format, type, pixels); return; }
              if (pixels === null || pixels === undefined) throw new TypeError("Failed to execute 'readPixels' on 'WebGL2RenderingContext': parameter 7 is not of type 'ArrayBufferView'.");
              const target = viewBytes(pixels, dstOffset);
              const result = native.readPixels(c, x, y, width, height, format, type, target, kindOf(pixels));
              target.set(result.subarray(0, target.length));
            }
            vertexAttribI4i(index, x, y, z, w) { native.vertexAttribI4i(P(this).canvas, index, ints([x, y, z, w])); }
            vertexAttribI4iv(index, v, srcOffset) { native.vertexAttribI4i(P(this).canvas, index, ints(Array.from(span(v, srcOffset)).slice(0, 4))); }
            vertexAttribI4ui(index, x, y, z, w) { native.vertexAttribI4ui(P(this).canvas, index, uints([x, y, z, w])); }
            vertexAttribI4uiv(index, v, srcOffset) { native.vertexAttribI4ui(P(this).canvas, index, uints(Array.from(span(v, srcOffset)).slice(0, 4))); }
            drawBuffers(buffers) { native.drawBuffers(P(this).canvas, ints(Array.from(buffers))); }
            clearBufferfv(buffer, drawbuffer, values, srcOffset) { native.clearBufferfv(P(this).canvas, buffer, drawbuffer, floats(span(values, srcOffset))); }
            clearBufferiv(buffer, drawbuffer, values, srcOffset) { native.clearBufferiv(P(this).canvas, buffer, drawbuffer, ints(span(values, srcOffset))); }
            clearBufferuiv(buffer, drawbuffer, values, srcOffset) { native.clearBufferuiv(P(this).canvas, buffer, drawbuffer, uints(span(values, srcOffset))); }
            invalidateFramebuffer(target, attachments) { native.invalidateFramebuffer(P(this).canvas, target, ints(Array.from(attachments))); }
            invalidateSubFramebuffer(target, attachments, x, y, width, height) { native.invalidateSubFramebuffer(P(this).canvas, target, ints(Array.from(attachments)), x, y, width, height); }
            getUniformIndices(program, names) { return native.getUniformIndices(P(this).canvas, program, Array.from(names, String)); }
            getActiveUniforms(program, indices, pname) { return native.getActiveUniforms(P(this).canvas, program, Array.from(indices, Number), pname); }
            transformFeedbackVaryings(program, varyings, bufferMode) { native.transformFeedbackVaryings(P(this).canvas, program, Array.from(varyings, String), bufferMode); }
            getTransformFeedbackVarying(program, index) { return info(native.getTransformFeedbackVarying(P(this).canvas, program, index)); }
          }
          // A DOM source (img, canvas, ImageData) and how it reaches the natives: an element, or ImageData's pixels and size.
          const isSource = (v) => v instanceof ImageData || v instanceof HTMLImageElement || v instanceof HTMLCanvasElement;
          const sourceArgs = (v) => v instanceof ImageData ? [null, v.data, v.width, v.height] : [v, null, 0, 0];
          // A view's bytes from element srcOffset on, length elements (all when 0 or missing), as WebGL 2's overloads take them.
          function viewBytes(v, srcOffset, length) {
            if (srcOffset === undefined || !ArrayBuffer.isView(v) || v instanceof DataView) return bytesOf(v);
            const size = v.BYTES_PER_ELEMENT, o = srcOffset >>> 0, n = length === undefined || length === 0 ? v.length - o : length >>> 0;
            if (o + n > v.length) throw new RangeError('srcOffset + length is out of range.');
            return new Uint8Array(v.buffer, v.byteOffset + o * size, n * size);
          }
          // WebGL 1's methods, which WebGL 2 shares, unless WebGL 2 has its own above.
          for (const name of Object.getOwnPropertyNames(WebGLRenderingContext.prototype)) {
            if (name === 'constructor' || Object.prototype.hasOwnProperty.call(WebGL2RenderingContext.prototype, name)) continue;
            Object.defineProperty(WebGL2RenderingContext.prototype, name, Object.getOwnPropertyDescriptor(WebGLRenderingContext.prototype, name));
          }
          for (const name of ['bindBufferBase', 'bindBufferRange', 'copyBufferSubData', 'getIndexedParameter', 'createVertexArray',
            'bindVertexArray', 'vertexAttribIPointer', 'vertexAttribDivisor', 'drawArraysInstanced', 'drawElementsInstanced',
            'drawRangeElements', 'clearBufferfi', 'blitFramebuffer', 'framebufferTextureLayer', 'readBuffer',
            'getInternalformatParameter', 'renderbufferStorageMultisample', 'texStorage2D', 'texStorage3D', 'copyTexSubImage3D',
            'getFragDataLocation', 'getUniformBlockIndex', 'getActiveUniformBlockParameter', 'getActiveUniformBlockName',
            'uniformBlockBinding', 'createSampler', 'bindSampler', 'samplerParameteri', 'samplerParameterf', 'getSamplerParameter',
            'createQuery', 'beginQuery', 'endQuery', 'getQuery', 'getQueryParameter', 'fenceSync', 'clientWaitSync', 'waitSync',
            'getSyncParameter', 'createTransformFeedback', 'bindTransformFeedback', 'beginTransformFeedback', 'endTransformFeedback',
            'pauseTransformFeedback', 'resumeTransformFeedback']) {
            const call = native[name];
            Object.defineProperty(WebGL2RenderingContext.prototype, name, {
              value: { [name](...args) { return call(P(this).canvas, ...args); } }[name], writable: true, enumerable: true, configurable: true,
            });
          }
          for (const [kind, names] of [['VertexArrayObject', ['deleteVertexArray', 'isVertexArray']], ['Sampler', ['deleteSampler', 'isSampler']],
            ['Query', ['deleteQuery', 'isQuery']], ['Sync', ['deleteSync', 'isSync']], ['TransformFeedback', ['deleteTransformFeedback', 'isTransformFeedback']]]) {
            const T = OBJECTS[kind];
            const check = (v) => { if (v !== null && v !== undefined && !(v instanceof T)) throw new TypeError(`parameter 1 is not of type '${T.name}'.`); };
            Object.defineProperty(WebGL2RenderingContext.prototype, names[0], {
              value: { [names[0]](v) { check(v); native.delete(P(this).canvas, v ?? null); } }[names[0]], writable: true, enumerable: true, configurable: true,
            });
            Object.defineProperty(WebGL2RenderingContext.prototype, names[1], {
              value: { [names[1]](v) { check(v); return v === null || v === undefined ? false : native.isObject(P(this).canvas, v); } }[names[1]], writable: true, enumerable: true, configurable: true,
            });
          }
          for (const n of [1, 2, 3, 4]) {
            const set = (name, body) => Object.defineProperty(WebGL2RenderingContext.prototype, name, { value: { [name]: body }[name], writable: true, enumerable: true, configurable: true });
            set(`uniform${n}ui`, function (location, ...v) { native.uniformui(P(this).canvas, location, n, uints(v.slice(0, n))); });
            set(`uniform${n}uiv`, function (location, v, offset, length) { native.uniformui(P(this).canvas, location, n, uints(span(v, offset, length))); });
          }
          for (const [columns, rows] of [[2, 2], [3, 3], [4, 4], [2, 3], [3, 2], [2, 4], [4, 2], [3, 4], [4, 3]]) {
            const name = columns === rows ? `uniformMatrix${columns}fv` : `uniformMatrix${columns}x${rows}fv`;
            Object.defineProperty(WebGL2RenderingContext.prototype, name, {
              value: { [name](location, transpose, v, offset, length) { native.uniformMatrix2(P(this).canvas, location, columns, rows, transpose, floats(span(v, offset, length))); } }[name],
              writable: true, enumerable: true, configurable: true,
            });
          }
          for (const [name, value] of [...Object.entries(C), ...Object.entries(C2)]) {
            const d = { value, writable: false, enumerable: true, configurable: false };
            Object.defineProperty(WebGL2RenderingContext, name, d);
            Object.defineProperty(WebGL2RenderingContext.prototype, name, d);
          }

          // ---- HTMLCanvasElement: 'webgl', 'experimental-webgl' and 'webgl2' beside the 2D context ----
          const contexts = new WeakMap();
          const canvasProto = HTMLCanvasElement.prototype;
          const getContext2d = canvasProto.getContext;
          Object.defineProperty(canvasProto, 'getContext', { value: function getContext(contextId, options) {
            if (!(this instanceof HTMLCanvasElement)) throw new TypeError('Illegal invocation');
            const id = String(contextId);
            if (id === 'webgl' || id === 'experimental-webgl' || id === 'webgl2') {
              const webgl2 = id === 'webgl2';
              let context = contexts.get(this);
              if (context !== undefined) return (context instanceof WebGL2RenderingContext) === webgl2 ? context : null;
              const o = options !== null && typeof options === 'object' ? options : {};
              const flags = ATTRIBUTES.map((name) => o[name] === undefined ? !['stencil', 'preserveDrawingBuffer'].includes(name) : Boolean(o[name]));
              if (!native.create(this, webgl2, ...flags)) return null;
              context = make(webgl2 ? WebGL2RenderingContext : WebGLRenderingContext, { canvas: this, extensions: new Map() });
              contexts.set(this, context);
              // Lost with the GPU process (#1222): webglcontextlost, and a page that prevents its default gets the
              // context back in the restarted process with webglcontextrestored.
              const canvas = this, gl = context;
              native.listenLost(canvas, () => {
                const lost = new WebGLContextEvent('webglcontextlost', { cancelable: true, statusMessage: '' });
                canvas.dispatchEvent(lost);
                if (!lost.defaultPrevented) return;
                setTimeout(() => {
                  native.restoreContext(canvas);
                  if (native.isContextLost(canvas)) return;
                  P(gl).extensions.clear();
                  canvas.dispatchEvent(new WebGLContextEvent('webglcontextrestored', { statusMessage: '' }));
                }, 0);
              });
              return context;
            }
            if (contexts.has(this)) return null;
            return getContext2d.call(this, contextId, options);
          }, writable: true, enumerable: true, configurable: true });

          for (const [K, name] of [[WebGLRenderingContext, 'WebGLRenderingContext'], [WebGLObject, 'WebGLObject'],
            [OBJECTS.Buffer, 'WebGLBuffer'], [OBJECTS.Framebuffer, 'WebGLFramebuffer'], [OBJECTS.Program, 'WebGLProgram'],
            [OBJECTS.Renderbuffer, 'WebGLRenderbuffer'], [OBJECTS.Shader, 'WebGLShader'], [OBJECTS.Texture, 'WebGLTexture'],
            [WebGLUniformLocation, 'WebGLUniformLocation'], [WebGLActiveInfo, 'WebGLActiveInfo'],
            [WebGLShaderPrecisionFormat, 'WebGLShaderPrecisionFormat'], [WebGLContextEvent, 'WebGLContextEvent'],
            [WebGL2RenderingContext, 'WebGL2RenderingContext'], [OBJECTS.VertexArrayObject, 'WebGLVertexArrayObject'],
            [OBJECTS.Sampler, 'WebGLSampler'], [OBJECTS.Query, 'WebGLQuery'], [OBJECTS.Sync, 'WebGLSync'],
            [OBJECTS.TransformFeedback, 'WebGLTransformFeedback']]) {
            Object.defineProperty(K.prototype, Symbol.toStringTag, { value: name, configurable: true });
            if (name !== 'WebGLObject') define(name, K);
          }

          // The factory of the object wrappers, by kind.
          return (kind) => make(OBJECTS[kind], {});
        })
        """;
}
