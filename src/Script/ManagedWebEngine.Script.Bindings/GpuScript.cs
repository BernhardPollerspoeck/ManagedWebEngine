namespace ManagedWebEngine.Script.Bindings;

/// <summary>
/// WebGPU in JavaScript, shared by both script engines (#1219, #1577): navigator.gpu, GPUAdapter, GPUDevice and the GPU*
/// object interfaces, error scopes, uncapturederror and device.lost, and canvas.getContext('webgpu'), with their promises
/// and descriptor defaults. The engine passes the native operations over the host's WebGPU backend; GPU objects cross as
/// opaque handle objects, descriptors as plain objects with handles in them.
/// </summary>
public static class GpuScript
{
    /// <summary>The script URL of this JavaScript; never a page position.</summary>
    public const string SourceUrl = "managedwebengine:gpu-bindings";

    /// <summary>The JavaScript: a function expression the engine calls with its native operations.</summary>
    public const string Source = """
        (function (native) {
          'use strict';
          const H = new WeakMap();        // wrapper -> native handle
          const W = new WeakMap();        // native handle -> wrapper (one wrapper per object)
          const D = new WeakMap();        // wrapper -> its device's handle
          const KEY = {};                 // only the bindings construct a GPUDevice (an EventTarget needs its constructor)
          function define(name, value) {
            Object.defineProperty(globalThis, name, { value, writable: true, configurable: true, enumerable: false });
          }
          function h(object, what) {
            const handle = object === undefined || object === null ? undefined : H.get(object);
            if (handle === undefined) throw new TypeError(`Failed to execute: the argument is not a ${what}.`);
            return handle;
          }
          function wrap(Interface, handle, device, label) {
            if (handle === null) return null;
            let object = W.get(handle);
            if (object === undefined) {
              object = Interface === GPUDevice ? new GPUDevice(KEY) : Object.create(Interface.prototype);
              H.set(object, handle);
              W.set(handle, object);
              if (device !== undefined) D.set(object, device);
              object.label = label === undefined ? '' : String(label);
            }
            return object;
          }
          function illegal() { throw new TypeError('Illegal constructor'); }
          function bytes(data, dataOffset = 0, size) {
            if (data instanceof ArrayBuffer) {
              const end = size === undefined ? data.byteLength : dataOffset + size;
              return new Uint8Array(data.slice(dataOffset, end));
            }
            if (ArrayBuffer.isView(data)) {
              const unit = data.BYTES_PER_ELEMENT || 1;
              const length = data.byteLength / unit;
              const count = size === undefined ? length - dataOffset : size;
              return new Uint8Array(data.buffer.slice(data.byteOffset + dataOffset * unit, data.byteOffset + (dataOffset + count) * unit));
            }
            throw new TypeError('The data must be an ArrayBuffer or an ArrayBufferView.');
          }
          function guard(fn) {
            return new Promise((resolve, reject) => { try { resolve(fn()); } catch (e) { reject(e); } });
          }

          class GPUSupportedLimits { constructor() { illegal(); } }
          function limits(values) {
            const object = Object.create(GPUSupportedLimits.prototype);
            for (const key of Object.keys(values)) Object.defineProperty(object, key, { value: values[key], enumerable: true });
            return Object.freeze(object);
          }
          class GPUAdapterInfo { constructor() { illegal(); } }

          // ---- errors ----
          class GPUError { constructor(message) { this.message = String(message); } }
          class GPUValidationError extends GPUError {}
          class GPUOutOfMemoryError extends GPUError {}
          class GPUInternalError extends GPUError {}
          function error(type, message) {
            return new ({ validation: GPUValidationError, 'out-of-memory': GPUOutOfMemoryError }[type] ?? GPUInternalError)(message);
          }
          class GPUDeviceLostInfo { constructor() { illegal(); } }

          // ---- GPU ----
          class GPU {
            constructor() { illegal(); }
            requestAdapter(options = {}) {
              return guard(() => wrap(GPUAdapter, native.requestAdapter(options.powerPreference, !!options.forceFallbackAdapter)));
            }
            getPreferredCanvasFormat() { return native.preferredFormat(); }
            get wgslLanguageFeatures() { return new Set(); }
          }
          const gpu = Object.create(GPU.prototype);
          Object.defineProperty(Navigator.prototype, 'gpu', { get() { return gpu; }, enumerable: true, configurable: true });

          class GPUAdapter {
            constructor() { illegal(); }
            get features() { return new Set(); }
            get limits() { return limits(native.adapterLimits(h(this, 'GPUAdapter'))); }
            get info() {
              const [vendor, architecture, device, description] = native.adapterInfo(h(this, 'GPUAdapter'));
              return Object.freeze(Object.assign(Object.create(GPUAdapterInfo.prototype), { vendor, architecture, device, description }));
            }
            get isFallbackAdapter() { return native.adapterInfo(h(this, 'GPUAdapter'))[4]; }
            requestAdapterInfo() { return Promise.resolve(this.info); }
            requestDevice(descriptor = {}) {
              return guard(() => {
                const handle = native.requestDevice(h(this, 'GPUAdapter'), descriptor.label);
                const device = wrap(GPUDevice, handle, undefined, descriptor.label);
                let resolveLost;
                device._lost = new Promise((resolve) => { resolveLost = resolve; });
                device._queue = wrap(GPUQueue, {}, handle);
                D.set(device._queue, handle);
                native.deviceListen(handle,
                  (type, message) => queueMicrotask(() => {
                    const event = new Event('uncapturederror', { cancelable: true });
                    Object.defineProperty(event, 'error', { value: error(type, message), enumerable: true });
                    device.dispatchEvent(event);
                  }),
                  (reason, message) => resolveLost(Object.freeze(Object.assign(Object.create(GPUDeviceLostInfo.prototype), { reason, message }))));
                return device;
              });
            }
          }

          // ---- GPUDevice ----
          class GPUDevice extends EventTarget {
            constructor(key) { super(); if (key !== KEY) illegal(); }
            get features() { return new Set(); }
            get limits() { return limits(native.deviceLimits(h(this, 'GPUDevice'))); }
            get queue() { return this._queue; }
            get lost() { return this._lost; }
            get onuncapturederror() { return this._onerror ?? null; }
            set onuncapturederror(handler) {
              if (this._onerrorListener) this.removeEventListener('uncapturederror', this._onerrorListener);
              this._onerror = typeof handler === 'function' ? handler : null;
              this._onerrorListener = this._onerror ? (event) => this._onerror.call(this, event) : null;
              if (this._onerrorListener) this.addEventListener('uncapturederror', this._onerrorListener);
            }
            destroy() { native.deviceDestroy(h(this, 'GPUDevice')); }
            pushErrorScope(filter) { native.pushErrorScope(h(this, 'GPUDevice'), filter); }
            popErrorScope() {
              return guard(() => {
                let result;
                try { result = native.popErrorScope(h(this, 'GPUDevice')); }
                catch (e) { throw new DOMException(e.message, 'OperationError'); }
                return result === null ? null : error(result[0], result[1]);
              });
            }
            createBuffer(d) {
              const device = h(this, 'GPUDevice');
              const buffer = wrap(GPUBuffer, native.createBuffer(device, d.size, d.usage, !!d.mappedAtCreation, d.label), device, d.label);
              buffer._size = d.size; buffer._usage = d.usage;
              buffer._state = d.mappedAtCreation ? 'mapped' : 'unmapped';
              buffer._write = !!d.mappedAtCreation; buffer._ranges = [];
              return buffer;
            }
            createTexture(d) {
              const device = h(this, 'GPUDevice');
              const texture = wrap(GPUTexture, native.createTexture(device, d), device, d.label);
              texture._d = d;
              return texture;
            }
            createSampler(d = {}) { const device = h(this, 'GPUDevice'); return wrap(GPUSampler, native.createSampler(device, d), device, d.label); }
            createShaderModule(d) {
              const device = h(this, 'GPUDevice');
              return wrap(GPUShaderModule, native.createShaderModule(device, String(d.code), d.label), device, d.label);
            }
            createBindGroupLayout(d) {
              const device = h(this, 'GPUDevice');
              return wrap(GPUBindGroupLayout, native.createBindGroupLayout(device, [...d.entries], d.label), device, d.label);
            }
            createPipelineLayout(d) {
              const device = h(this, 'GPUDevice');
              const layouts = [...d.bindGroupLayouts].map((l) => h(l, 'GPUBindGroupLayout'));
              return wrap(GPUPipelineLayout, native.createPipelineLayout(device, layouts, d.label), device, d.label);
            }
            createBindGroup(d) {
              const device = h(this, 'GPUDevice');
              const entries = [...d.entries].map((e) => {
                const r = e.resource;
                if (r instanceof GPUSampler) return { binding: e.binding, sampler: h(r, 'GPUSampler') };
                if (r instanceof GPUTextureView) return { binding: e.binding, textureView: h(r, 'GPUTextureView') };
                return { binding: e.binding, resource: { buffer: h(r.buffer, 'GPUBuffer'), offset: r.offset, size: r.size } };
              });
              return wrap(GPUBindGroup, native.createBindGroup(device, h(d.layout, 'GPUBindGroupLayout'), entries, d.label), device, d.label);
            }
            createRenderPipeline(d) {
              const device = h(this, 'GPUDevice');
              const stage = (s) => s && { ...s, module: h(s.module, 'GPUShaderModule') };
              const descriptor = {
                ...d,
                layout: d.layout === 'auto' ? null : h(d.layout, 'GPUPipelineLayout'),
                vertex: { ...stage(d.vertex), buffers: d.vertex.buffers ? [...d.vertex.buffers].map((b) => b && { ...b, attributes: [...b.attributes] }) : [] },
                fragment: d.fragment ? { ...stage(d.fragment), targets: [...d.fragment.targets] } : undefined,
              };
              return wrap(GPURenderPipeline, native.createRenderPipeline(device, descriptor), device, d.label);
            }
            createComputePipeline(d) {
              const device = h(this, 'GPUDevice');
              const layout = d.layout === 'auto' ? null : h(d.layout, 'GPUPipelineLayout');
              return wrap(GPUComputePipeline, native.createComputePipeline(device, layout, h(d.compute.module, 'GPUShaderModule'),
                d.compute.entryPoint, d.label), device, d.label);
            }
            createRenderPipelineAsync(d) { return guard(() => this.createRenderPipeline(d)); }
            createComputePipelineAsync(d) { return guard(() => this.createComputePipeline(d)); }
            createCommandEncoder(d = {}) {
              const device = h(this, 'GPUDevice');
              return wrap(GPUCommandEncoder, native.createCommandEncoder(device, d.label), device, d.label);
            }
          }

          // ---- resources ----
          class GPUBuffer {
            constructor() { illegal(); }
            get size() { return this._size; }
            get usage() { return this._usage; }
            get mapState() { return this._state; }
            mapAsync(mode, offset = 0, size) {
              return new Promise((resolve, reject) => {
                if (this._state !== 'unmapped') { reject(new DOMException('The buffer is already mapped or being mapped.', 'OperationError')); return; }
                const length = size === undefined ? this._size - offset : size;
                this._state = 'pending';
                const ok = native.bufferMap(h(this, 'GPUBuffer'), mode, offset, length);
                if (!ok) { this._state = 'unmapped'; reject(new DOMException('The buffer could not be mapped.', 'OperationError')); return; }
                this._state = 'mapped'; this._write = (mode & 2) !== 0; this._ranges = [];
                resolve();
              });
            }
            getMappedRange(offset = 0, size) {
              if (this._state !== 'mapped') throw new DOMException('The buffer is not mapped.', 'OperationError');
              const length = size === undefined ? this._size - offset : size;
              const range = native.bufferRead(h(this, 'GPUBuffer'), offset, length);
              this._ranges.push({ offset, range });
              return range;
            }
            unmap() {
              const handle = h(this, 'GPUBuffer');
              if (this._state === 'mapped' && this._write) {
                for (const { offset, range } of this._ranges) native.bufferWrite(handle, offset, new Uint8Array(range));
              }
              this._ranges = [];
              this._state = 'unmapped';
              native.bufferUnmap(handle);
            }
            destroy() { this._state = 'unmapped'; native.bufferDestroy(h(this, 'GPUBuffer')); }
          }
          class GPUTexture {
            constructor() { illegal(); }
            createView(d) { return wrap(GPUTextureView, native.textureView(h(this, 'GPUTexture'), d), D.get(this), d && d.label); }
            destroy() { native.textureDestroy(h(this, 'GPUTexture')); }
            get width() { const s = this._d.size; return Array.isArray(s) ? s[0] : s.width; }
            get height() { const s = this._d.size; return (Array.isArray(s) ? s[1] : s.height) ?? 1; }
            get depthOrArrayLayers() { const s = this._d.size; return (Array.isArray(s) ? s[2] : s.depthOrArrayLayers) ?? 1; }
            get format() { return this._d.format; }
            get usage() { return this._d.usage; }
            get dimension() { return this._d.dimension ?? '2d'; }
            get mipLevelCount() { return this._d.mipLevelCount ?? 1; }
            get sampleCount() { return this._d.sampleCount ?? 1; }
          }
          class GPUTextureView { constructor() { illegal(); } }
          class GPUSampler { constructor() { illegal(); } }
          class GPUShaderModule { constructor() { illegal(); } getCompilationInfo() { return Promise.resolve({ messages: [] }); } }
          class GPUBindGroupLayout { constructor() { illegal(); } }
          class GPUPipelineLayout { constructor() { illegal(); } }
          class GPUBindGroup { constructor() { illegal(); } }
          class GPURenderPipeline {
            constructor() { illegal(); }
            getBindGroupLayout(index) { return wrap(GPUBindGroupLayout, native.bindGroupLayoutOf(h(this, 'GPURenderPipeline'), index), D.get(this)); }
          }
          class GPUComputePipeline {
            constructor() { illegal(); }
            getBindGroupLayout(index) { return wrap(GPUBindGroupLayout, native.bindGroupLayoutOf(h(this, 'GPUComputePipeline'), index), D.get(this)); }
          }

          // ---- encoders ----
          function copyTexture(c) { return { ...c, texture: h(c.texture, 'GPUTexture') }; }
          function copyBuffer(c) { return { ...c, buffer: h(c.buffer, 'GPUBuffer') }; }
          class GPUCommandBuffer { constructor() { illegal(); } }
          class GPUCommandEncoder {
            constructor() { illegal(); }
            beginRenderPass(d) {
              const descriptor = {
                ...d,
                colorAttachments: [...d.colorAttachments].map((c) => c && {
                  ...c, view: h(c.view, 'GPUTextureView'), resolveTarget: c.resolveTarget ? h(c.resolveTarget, 'GPUTextureView') : undefined,
                }),
                depthStencilAttachment: d.depthStencilAttachment
                  ? { ...d.depthStencilAttachment, view: h(d.depthStencilAttachment.view, 'GPUTextureView') } : undefined,
              };
              return wrap(GPURenderPassEncoder, native.beginRenderPass(h(this, 'GPUCommandEncoder'), descriptor), D.get(this), d.label);
            }
            beginComputePass(d = {}) {
              return wrap(GPUComputePassEncoder, native.beginComputePass(h(this, 'GPUCommandEncoder'), d.label), D.get(this), d.label);
            }
            copyBufferToBuffer(source, sourceOffset, destination, destinationOffset, size) {
              native.copyBufferToBuffer(h(this, 'GPUCommandEncoder'), h(source, 'GPUBuffer'), sourceOffset, h(destination, 'GPUBuffer'), destinationOffset, size);
            }
            copyBufferToTexture(source, destination, size) {
              native.copyBufferToTexture(h(this, 'GPUCommandEncoder'), copyBuffer(source), copyTexture(destination), size);
            }
            copyTextureToBuffer(source, destination, size) {
              native.copyTextureToBuffer(h(this, 'GPUCommandEncoder'), copyTexture(source), copyBuffer(destination), size);
            }
            copyTextureToTexture(source, destination, size) {
              native.copyTextureToTexture(h(this, 'GPUCommandEncoder'), copyTexture(source), copyTexture(destination), size);
            }
            finish(d = {}) { return wrap(GPUCommandBuffer, native.finish(h(this, 'GPUCommandEncoder'), d.label), D.get(this), d.label); }
          }
          function offsets(dynamicOffsets) { return dynamicOffsets ? [...dynamicOffsets] : []; }
          class GPURenderPassEncoder {
            constructor() { illegal(); }
            setPipeline(p) { native.rpSetPipeline(h(this, 'GPURenderPassEncoder'), h(p, 'GPURenderPipeline')); }
            setBindGroup(i, g, o) { native.rpSetBindGroup(h(this, 'GPURenderPassEncoder'), i, g ? h(g, 'GPUBindGroup') : null, offsets(o)); }
            setVertexBuffer(slot, b, offset = 0, size) { native.rpSetVertexBuffer(h(this, 'GPURenderPassEncoder'), slot, b ? h(b, 'GPUBuffer') : null, offset, size); }
            setIndexBuffer(b, format, offset = 0, size) { native.rpSetIndexBuffer(h(this, 'GPURenderPassEncoder'), h(b, 'GPUBuffer'), format, offset, size); }
            setViewport(x, y, w, hh, min, max) { native.rpSetViewport(h(this, 'GPURenderPassEncoder'), x, y, w, hh, min, max); }
            setScissorRect(x, y, w, hh) { native.rpSetScissorRect(h(this, 'GPURenderPassEncoder'), x, y, w, hh); }
            setBlendConstant(c) { native.rpSetBlendConstant(h(this, 'GPURenderPassEncoder'), c); }
            draw(v, i = 1, fv = 0, fi = 0) { native.rpDraw(h(this, 'GPURenderPassEncoder'), v, i, fv, fi); }
            drawIndexed(n, i = 1, fx = 0, bv = 0, fi = 0) { native.rpDrawIndexed(h(this, 'GPURenderPassEncoder'), n, i, fx, bv, fi); }
            end() { native.rpEnd(h(this, 'GPURenderPassEncoder')); }
          }
          class GPUComputePassEncoder {
            constructor() { illegal(); }
            setPipeline(p) { native.cpSetPipeline(h(this, 'GPUComputePassEncoder'), h(p, 'GPUComputePipeline')); }
            setBindGroup(i, g, o) { native.cpSetBindGroup(h(this, 'GPUComputePassEncoder'), i, g ? h(g, 'GPUBindGroup') : null, offsets(o)); }
            dispatchWorkgroups(x, y = 1, z = 1) { native.cpDispatch(h(this, 'GPUComputePassEncoder'), x, y, z); }
            end() { native.cpEnd(h(this, 'GPUComputePassEncoder')); }
          }

          // ---- GPUQueue ----
          class GPUQueue {
            constructor() { illegal(); }
            submit(buffers) { native.queueSubmit(D.get(this), [...buffers].map((b) => h(b, 'GPUCommandBuffer'))); }
            writeBuffer(buffer, offset, data, dataOffset = 0, size) {
              native.queueWriteBuffer(D.get(this), h(buffer, 'GPUBuffer'), offset, bytes(data, dataOffset, size));
            }
            writeTexture(destination, data, layout, size) {
              native.queueWriteTexture(D.get(this), copyTexture(destination), bytes(data), layout, size);
            }
            onSubmittedWorkDone() { return guard(() => { native.queueIdle(D.get(this)); }); }
          }

          // ---- GPUCanvasContext ----
          const contexts = new WeakMap();
          class GPUCanvasContext {
            constructor() { illegal(); }
            get canvas() { return this._canvas; }
            configure(c) {
              this._config = c;
              native.configure(h(this, 'GPUCanvasContext'), h(c.device, 'GPUDevice'), c.format, c.usage ?? 0x10, c.alphaMode ?? 'opaque');
            }
            unconfigure() { this._config = null; native.unconfigure(h(this, 'GPUCanvasContext')); }
            getConfiguration() { return this._config ?? null; }
            getCurrentTexture() {
              if (!this._config) throw new DOMException('The context is not configured.', 'InvalidStateError');
              const handle = native.currentTexture(this._canvas, h(this, 'GPUCanvasContext'));
              const texture = wrap(GPUTexture, handle, H.get(this._config.device));
              texture._d = { size: [this._canvas.width, this._canvas.height, 1], format: this._config.format, usage: this._config.usage ?? 0x10 };
              return texture;
            }
          }
          const canvasProto = HTMLCanvasElement.prototype;
          const getContext2D = canvasProto.getContext;
          Object.defineProperty(canvasProto, 'getContext', { value: function getContext(contextId, ...rest) {
            if (!(this instanceof HTMLCanvasElement)) throw new TypeError('Illegal invocation');
            if (String(contextId) !== 'webgpu') return contexts.has(this) ? null : getContext2D.call(this, contextId, ...rest);
            let context = contexts.get(this);
            if (context === undefined) {
              const handle = native.canvasContext(this);
              if (handle === null) return null;
              context = wrap(GPUCanvasContext, handle);
              context._canvas = this;
              contexts.set(this, context);
            }
            return context;
          }, writable: true, enumerable: true, configurable: true });

          for (const [name, value] of Object.entries({
            GPU, GPUAdapter, GPUAdapterInfo, GPUSupportedLimits, GPUDevice, GPUQueue, GPUBuffer, GPUTexture, GPUTextureView, GPUSampler,
            GPUShaderModule, GPUBindGroupLayout, GPUPipelineLayout, GPUBindGroup, GPURenderPipeline, GPUComputePipeline,
            GPUCommandEncoder, GPUCommandBuffer, GPURenderPassEncoder, GPUComputePassEncoder, GPUCanvasContext, GPUDeviceLostInfo,
            GPUError, GPUValidationError, GPUOutOfMemoryError, GPUInternalError,
          })) define(name, value);
          define('GPUBufferUsage', Object.freeze({ MAP_READ: 0x1, MAP_WRITE: 0x2, COPY_SRC: 0x4, COPY_DST: 0x8, INDEX: 0x10, VERTEX: 0x20,
            UNIFORM: 0x40, STORAGE: 0x80, INDIRECT: 0x100, QUERY_RESOLVE: 0x200 }));
          define('GPUTextureUsage', Object.freeze({ COPY_SRC: 0x1, COPY_DST: 0x2, TEXTURE_BINDING: 0x4, STORAGE_BINDING: 0x8, RENDER_ATTACHMENT: 0x10 }));
          define('GPUShaderStage', Object.freeze({ VERTEX: 0x1, FRAGMENT: 0x2, COMPUTE: 0x4 }));
          define('GPUMapMode', Object.freeze({ READ: 0x1, WRITE: 0x2 }));
          define('GPUColorWrite', Object.freeze({ RED: 0x1, GREEN: 0x2, BLUE: 0x4, ALPHA: 0x8, ALL: 0xF }));
        })
        """;
}
