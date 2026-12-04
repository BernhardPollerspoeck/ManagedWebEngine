using ManagedWebEngine.Gpu;

namespace ManagedWebEngine.Ipc;

// The WebGPU commands of a connection (see GpuProxies.cs for their arguments).
public static partial class GpuServer
{
    private sealed partial class Connection
    {
        private void ExecuteWebGpu(GpuOp op, BinaryReader r, BinaryWriter w)
        {
            switch (op)
            {
                case GpuOp.PreferredCanvasFormat:
                    w.Write(gpu?.PreferredCanvasFormat ?? "bgra8unorm");
                    break;
                case GpuOp.RequestAdapter:
                {
                    var id = r.ReadInt32();
                    var options = new GpuRequestAdapterOptions(r.ReadNullable(), r.ReadBoolean());
                    var adapter = gpu?.RequestAdapter(options);
                    w.Write(adapter is not null);
                    if (adapter is not null)
                    {
                        Put(id, adapter);
                        w.Write(adapter.Info.Vendor);
                        w.Write(adapter.Info.Architecture);
                        w.Write(adapter.Info.Device);
                        w.Write(adapter.Info.Description);
                        w.Write(adapter.IsFallbackAdapter);
                        w.WriteLimits(adapter.Limits);
                    }

                    break;
                }
                case GpuOp.CreateCanvasContext:
                {
                    var id = r.ReadInt32();
                    var (width, height) = (r.ReadInt32(), r.ReadInt32());
                    Put(id, (gpu ?? throw new InvalidOperationException("No WebGPU in the GPU process.")).CreateCanvasContext(width, height));
                    break;
                }
                case GpuOp.RequestDevice:
                {
                    var adapter = Get<IGpuAdapter>(r.ReadInt32());
                    var id = r.ReadInt32();
                    var device = adapter.RequestDevice(r.ReadNullable());
                    Put(id, device);
                    device.UncapturedError += error => AddEvent(GpuEventKind.UncapturedError, id, error.Type, error.Message);
                    device.Lost += (reason, message) => AddEvent(GpuEventKind.DeviceLost, id, reason, message);
                    w.WriteLimits(device.Limits);
                    break;
                }
                case GpuOp.CreateBuffer:
                {
                    var device = Get<IGpuDevice>(r.ReadInt32());
                    var id = r.ReadInt32();
                    Put(id, device.CreateBuffer(new GpuBufferDescriptor(r.ReadUInt64(), r.ReadUInt32(), r.ReadBoolean(), r.ReadNullable())));
                    break;
                }
                case GpuOp.CreateTexture:
                {
                    var device = Get<IGpuDevice>(r.ReadInt32());
                    var id = r.ReadInt32();
                    Put(id, device.CreateTexture(new GpuTextureDescriptor(r.ReadExtent(), r.ReadString(), r.ReadUInt32(), r.ReadString(),
                        r.ReadUInt32(), r.ReadUInt32(), r.ReadNullable())));
                    break;
                }
                case GpuOp.CreateSampler:
                {
                    var device = Get<IGpuDevice>(r.ReadInt32());
                    var id = r.ReadInt32();
                    Put(id, device.CreateSampler(new GpuSamplerDescriptor(r.ReadString(), r.ReadString(), r.ReadString(), r.ReadString(),
                        r.ReadString(), r.ReadString(), r.ReadSingle(), r.ReadSingle(), r.ReadNullable(), r.ReadUInt16(), r.ReadNullable())));
                    break;
                }
                case GpuOp.CreateShaderModule:
                {
                    var device = Get<IGpuDevice>(r.ReadInt32());
                    var id = r.ReadInt32();
                    Put(id, device.CreateShaderModule(r.ReadString(), r.ReadNullable()));
                    break;
                }
                case GpuOp.CreateBindGroupLayout:
                {
                    var device = Get<IGpuDevice>(r.ReadInt32());
                    var id = r.ReadInt32();
                    var entries = new GpuBindGroupLayoutEntry[r.ReadInt32()];
                    for (var i = 0; i < entries.Length; i++)
                    {
                        entries[i] = new GpuBindGroupLayoutEntry(r.ReadUInt32(), r.ReadUInt32())
                        {
                            BufferType = r.ReadNullable(), HasDynamicOffset = r.ReadBoolean(), MinBindingSize = r.ReadUInt64(),
                            SamplerType = r.ReadNullable(), TextureSampleType = r.ReadNullable(), ViewDimension = r.ReadString(),
                            Multisampled = r.ReadBoolean(), StorageTextureAccess = r.ReadNullable(), StorageTextureFormat = r.ReadNullable(),
                        };
                    }

                    Put(id, device.CreateBindGroupLayout(entries, r.ReadNullable()));
                    break;
                }
                case GpuOp.CreatePipelineLayout:
                {
                    var device = Get<IGpuDevice>(r.ReadInt32());
                    var id = r.ReadInt32();
                    var layouts = new IGpuBindGroupLayout[r.ReadInt32()];
                    for (var i = 0; i < layouts.Length; i++)
                    {
                        layouts[i] = Get<IGpuBindGroupLayout>(r.ReadInt32());
                    }

                    Put(id, device.CreatePipelineLayout(layouts, r.ReadNullable()));
                    break;
                }
                case GpuOp.CreateBindGroup:
                {
                    var device = Get<IGpuDevice>(r.ReadInt32());
                    var id = r.ReadInt32();
                    var layout = Get<IGpuBindGroupLayout>(r.ReadInt32());
                    var entries = new GpuBindGroupEntry[r.ReadInt32()];
                    for (var i = 0; i < entries.Length; i++)
                    {
                        entries[i] = new GpuBindGroupEntry(r.ReadUInt32())
                        {
                            Buffer = GetOrNull<IGpuBuffer>(r.ReadInt32()), Offset = r.ReadUInt64(), Size = r.ReadNullableULong(),
                            Sampler = GetOrNull<IGpuSampler>(r.ReadInt32()), TextureView = GetOrNull<IGpuTextureView>(r.ReadInt32()),
                        };
                    }

                    Put(id, device.CreateBindGroup(layout, entries, r.ReadNullable()));
                    break;
                }
                case GpuOp.CreateRenderPipeline:
                {
                    var device = Get<IGpuDevice>(r.ReadInt32());
                    var id = r.ReadInt32();
                    Put(id, device.CreateRenderPipeline(ReadRenderPipeline(r)));
                    break;
                }
                case GpuOp.CreateComputePipeline:
                {
                    var device = Get<IGpuDevice>(r.ReadInt32());
                    var id = r.ReadInt32();
                    Put(id, device.CreateComputePipeline(new GpuComputePipelineDescriptor(GetOrNull<IGpuPipelineLayout>(r.ReadInt32()),
                        Get<IGpuShaderModule>(r.ReadInt32()), r.ReadNullable(), r.ReadNullable())));
                    break;
                }
                case GpuOp.CreateCommandEncoder:
                {
                    var device = Get<IGpuDevice>(r.ReadInt32());
                    var id = r.ReadInt32();
                    Put(id, device.CreateCommandEncoder(r.ReadNullable()));
                    break;
                }
                case GpuOp.PushErrorScope:
                    Get<IGpuDevice>(r.ReadInt32()).PushErrorScope(r.ReadString());
                    break;
                case GpuOp.PopErrorScope:
                {
                    var error = Get<IGpuDevice>(r.ReadInt32()).PopErrorScope();
                    w.Write(error is not null);
                    if (error is not null)
                    {
                        w.Write(error.Type);
                        w.Write(error.Message);
                    }

                    break;
                }
                case GpuOp.DeviceDestroy:
                    Get<IGpuDevice>(r.ReadInt32()).Destroy();
                    break;
                case GpuOp.Submit:
                {
                    var device = Get<IGpuDevice>(r.ReadInt32());
                    var buffers = new IGpuCommandBuffer[r.ReadInt32()];
                    for (var i = 0; i < buffers.Length; i++)
                    {
                        buffers[i] = Get<IGpuCommandBuffer>(r.ReadInt32());
                    }

                    device.Queue.Submit(buffers);
                    break;
                }
                case GpuOp.WriteBuffer:
                {
                    var device = Get<IGpuDevice>(r.ReadInt32());
                    var buffer = Get<IGpuBuffer>(r.ReadInt32());
                    var offset = r.ReadUInt64();
                    device.Queue.WriteBuffer(buffer, offset, r.ReadData(_shared));
                    break;
                }
                case GpuOp.WriteTexture:
                {
                    var device = Get<IGpuDevice>(r.ReadInt32());
                    var destination = ReadImageCopyTexture(r);
                    var layout = r.ReadLayout();
                    var size = r.ReadExtent();
                    device.Queue.WriteTexture(destination, r.ReadData(_shared), layout, size);
                    break;
                }
                case GpuOp.WaitIdle:
                    Get<IGpuDevice>(r.ReadInt32()).Queue.WaitIdle();
                    break;
                case GpuOp.BufferMap:
                    w.Write(Get<IGpuBuffer>(r.ReadInt32()).Map(r.ReadUInt32(), r.ReadUInt64(), r.ReadUInt64()));
                    break;
                case GpuOp.BufferReadMapped:
                    w.WriteData(Get<IGpuBuffer>(r.ReadInt32()).ReadMapped(r.ReadUInt64(), r.ReadUInt64()), _shared);
                    break;
                case GpuOp.BufferWriteMapped:
                {
                    var buffer = Get<IGpuBuffer>(r.ReadInt32());
                    var offset = r.ReadUInt64();
                    buffer.WriteMapped(offset, r.ReadData(_shared));
                    break;
                }
                case GpuOp.BufferUnmap:
                    Get<IGpuBuffer>(r.ReadInt32()).Unmap();
                    break;
                case GpuOp.BufferDestroy:
                    Get<IGpuBuffer>(r.ReadInt32()).Destroy();
                    break;
                case GpuOp.CreateView:
                {
                    var texture = Get<IGpuTexture>(r.ReadInt32());
                    var id = r.ReadInt32();
                    var descriptor = r.ReadBoolean()
                        ? new GpuTextureViewDescriptor(r.ReadNullable(), r.ReadNullable(), r.ReadUInt32(), r.ReadNullableUInt(), r.ReadUInt32(),
                            r.ReadNullableUInt(), r.ReadString(), r.ReadNullable())
                        : null;
                    Put(id, texture.CreateView(descriptor));
                    break;
                }
                case GpuOp.TextureDestroy:
                    Get<IGpuTexture>(r.ReadInt32()).Destroy();
                    break;
                case GpuOp.GetBindGroupLayout:
                {
                    var pipeline = Get<object>(r.ReadInt32());
                    var id = r.ReadInt32();
                    var index = r.ReadUInt32();
                    Put(id, pipeline is IGpuRenderPipeline render ? render.GetBindGroupLayout(index) : ((IGpuComputePipeline)pipeline).GetBindGroupLayout(index));
                    break;
                }
                case GpuOp.BeginRenderPass:
                {
                    var encoder = Get<IGpuCommandEncoder>(r.ReadInt32());
                    var id = r.ReadInt32();
                    var colors = new GpuRenderPassColorAttachment?[r.ReadInt32()];
                    for (var i = 0; i < colors.Length; i++)
                    {
                        colors[i] = r.ReadBoolean()
                            ? new GpuRenderPassColorAttachment(Get<IGpuTextureView>(r.ReadInt32()), r.ReadColor(), r.ReadString(), r.ReadString())
                            {
                                ResolveTarget = GetOrNull<IGpuTextureView>(r.ReadInt32()),
                            }
                            : null;
                    }

                    var depth = r.ReadBoolean()
                        ? new GpuRenderPassDepthStencilAttachment(Get<IGpuTextureView>(r.ReadInt32()), r.ReadSingle(), r.ReadNullable(), r.ReadNullable(),
                            r.ReadBoolean())
                        : null;
                    Put(id, encoder.BeginRenderPass(new GpuRenderPassDescriptor(colors, depth, r.ReadNullable())));
                    break;
                }
                case GpuOp.BeginComputePass:
                {
                    var encoder = Get<IGpuCommandEncoder>(r.ReadInt32());
                    var id = r.ReadInt32();
                    Put(id, encoder.BeginComputePass(r.ReadNullable()));
                    break;
                }
                case GpuOp.CopyBufferToBuffer:
                    Get<IGpuCommandEncoder>(r.ReadInt32()).CopyBufferToBuffer(Get<IGpuBuffer>(r.ReadInt32()), r.ReadUInt64(),
                        Get<IGpuBuffer>(r.ReadInt32()), r.ReadUInt64(), r.ReadUInt64());
                    break;
                case GpuOp.CopyBufferToTexture:
                    Get<IGpuCommandEncoder>(r.ReadInt32()).CopyBufferToTexture(ReadImageCopyBuffer(r), ReadImageCopyTexture(r), r.ReadExtent());
                    break;
                case GpuOp.CopyTextureToBuffer:
                    Get<IGpuCommandEncoder>(r.ReadInt32()).CopyTextureToBuffer(ReadImageCopyTexture(r), ReadImageCopyBuffer(r), r.ReadExtent());
                    break;
                case GpuOp.CopyTextureToTexture:
                    Get<IGpuCommandEncoder>(r.ReadInt32()).CopyTextureToTexture(ReadImageCopyTexture(r), ReadImageCopyTexture(r), r.ReadExtent());
                    break;
                case GpuOp.Finish:
                {
                    var encoder = Get<IGpuCommandEncoder>(r.ReadInt32());
                    var id = r.ReadInt32();
                    Put(id, encoder.Finish(r.ReadNullable()));
                    break;
                }
                case GpuOp.RenderSetPipeline:
                    Get<IGpuRenderPassEncoder>(r.ReadInt32()).SetPipeline(Get<IGpuRenderPipeline>(r.ReadInt32()));
                    break;
                case GpuOp.RenderSetBindGroup:
                    Get<IGpuRenderPassEncoder>(r.ReadInt32()).SetBindGroup(r.ReadUInt32(), GetOrNull<IGpuBindGroup>(r.ReadInt32()), ReadOffsets(r));
                    break;
                case GpuOp.RenderSetVertexBuffer:
                    Get<IGpuRenderPassEncoder>(r.ReadInt32()).SetVertexBuffer(r.ReadUInt32(), GetOrNull<IGpuBuffer>(r.ReadInt32()), r.ReadUInt64(),
                        r.ReadNullableULong());
                    break;
                case GpuOp.RenderSetIndexBuffer:
                    Get<IGpuRenderPassEncoder>(r.ReadInt32()).SetIndexBuffer(Get<IGpuBuffer>(r.ReadInt32()), r.ReadString(), r.ReadUInt64(),
                        r.ReadNullableULong());
                    break;
                case GpuOp.RenderSetViewport:
                    Get<IGpuRenderPassEncoder>(r.ReadInt32()).SetViewport(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle(),
                        r.ReadSingle(), r.ReadSingle());
                    break;
                case GpuOp.RenderSetScissorRect:
                    Get<IGpuRenderPassEncoder>(r.ReadInt32()).SetScissorRect(r.ReadUInt32(), r.ReadUInt32(), r.ReadUInt32(), r.ReadUInt32());
                    break;
                case GpuOp.RenderSetBlendConstant:
                    Get<IGpuRenderPassEncoder>(r.ReadInt32()).SetBlendConstant(r.ReadColor());
                    break;
                case GpuOp.RenderDraw:
                    Get<IGpuRenderPassEncoder>(r.ReadInt32()).Draw(r.ReadUInt32(), r.ReadUInt32(), r.ReadUInt32(), r.ReadUInt32());
                    break;
                case GpuOp.RenderDrawIndexed:
                    Get<IGpuRenderPassEncoder>(r.ReadInt32()).DrawIndexed(r.ReadUInt32(), r.ReadUInt32(), r.ReadUInt32(), r.ReadInt32(),
                        r.ReadUInt32());
                    break;
                case GpuOp.RenderEnd:
                {
                    var id = r.ReadInt32();
                    var pass = Get<IGpuRenderPassEncoder>(id);
                    _objects.Remove(id);
                    pass.End();
                    break;
                }
                case GpuOp.ComputeSetPipeline:
                    Get<IGpuComputePassEncoder>(r.ReadInt32()).SetPipeline(Get<IGpuComputePipeline>(r.ReadInt32()));
                    break;
                case GpuOp.ComputeSetBindGroup:
                    Get<IGpuComputePassEncoder>(r.ReadInt32()).SetBindGroup(r.ReadUInt32(), GetOrNull<IGpuBindGroup>(r.ReadInt32()), ReadOffsets(r));
                    break;
                case GpuOp.ComputeDispatch:
                    Get<IGpuComputePassEncoder>(r.ReadInt32()).DispatchWorkgroups(r.ReadUInt32(), r.ReadUInt32(), r.ReadUInt32());
                    break;
                case GpuOp.ComputeEnd:
                {
                    var id = r.ReadInt32();
                    var pass = Get<IGpuComputePassEncoder>(id);
                    _objects.Remove(id);
                    pass.End();
                    break;
                }
                case GpuOp.CanvasResize:
                    Get<IGpuCanvasContext>(r.ReadInt32()).Resize(r.ReadInt32(), r.ReadInt32());
                    break;
                case GpuOp.CanvasConfigure:
                    Get<IGpuCanvasContext>(r.ReadInt32()).Configure(Get<IGpuDevice>(r.ReadInt32()), r.ReadString(), r.ReadUInt32(), r.ReadString());
                    break;
                case GpuOp.CanvasUnconfigure:
                    Get<IGpuCanvasContext>(r.ReadInt32()).Unconfigure();
                    break;
                case GpuOp.CanvasGetCurrentTexture:
                {
                    var context = Get<IGpuCanvasContext>(r.ReadInt32());
                    // Not owned by the handle: the context destroys it on present.
                    var id = r.ReadInt32();
                    Put(id, context.GetCurrentTexture());
                    _borrowed.Add(id);
                    break;
                }
                case GpuOp.CanvasPresent:
                    w.WriteBitmap(Get<IGpuCanvasContext>(r.ReadInt32()).Present(), _shared);
                    break;
                default:
                    throw new InvalidDataException($"Unknown GPU command {(ushort)op}.");
            }
        }

        private static uint[]? ReadOffsets(BinaryReader r)
        {
            var count = r.ReadInt32();
            if (count < 0)
            {
                return null;
            }

            var offsets = new uint[count];
            for (var i = 0; i < count; i++)
            {
                offsets[i] = r.ReadUInt32();
            }

            return offsets;
        }

        private GpuImageCopyTexture ReadImageCopyTexture(BinaryReader r) =>
            new(Get<IGpuTexture>(r.ReadInt32()), r.ReadUInt32(), r.ReadUInt32(), r.ReadUInt32(), r.ReadUInt32(), r.ReadString());

        private GpuImageCopyBuffer ReadImageCopyBuffer(BinaryReader r) => new(Get<IGpuBuffer>(r.ReadInt32()), r.ReadLayout());

        private GpuRenderPipelineDescriptor ReadRenderPipeline(BinaryReader r)
        {
            var layout = GetOrNull<IGpuPipelineLayout>(r.ReadInt32());
            var vertexModule = Get<IGpuShaderModule>(r.ReadInt32());
            var vertexEntry = r.ReadNullable();
            var buffers = new GpuVertexBufferLayout?[r.ReadInt32()];
            for (var i = 0; i < buffers.Length; i++)
            {
                if (r.ReadBoolean())
                {
                    var stride = r.ReadUInt64();
                    var stepMode = r.ReadString();
                    var attributes = new GpuVertexAttribute[r.ReadInt32()];
                    for (var a = 0; a < attributes.Length; a++)
                    {
                        attributes[a] = new GpuVertexAttribute(r.ReadString(), r.ReadUInt64(), r.ReadUInt32());
                    }

                    buffers[i] = new GpuVertexBufferLayout(stride, stepMode, attributes);
                }
            }

            GpuFragmentState? fragment = null;
            if (r.ReadBoolean())
            {
                var module = Get<IGpuShaderModule>(r.ReadInt32());
                var entry = r.ReadNullable();
                var targets = new GpuColorTargetState?[r.ReadInt32()];
                for (var i = 0; i < targets.Length; i++)
                {
                    if (r.ReadBoolean())
                    {
                        var format = r.ReadString();
                        var blend = r.ReadBoolean()
                            ? new GpuBlendState(new GpuBlendComponent(r.ReadString(), r.ReadString(), r.ReadString()),
                                new GpuBlendComponent(r.ReadString(), r.ReadString(), r.ReadString()))
                            : null;
                        targets[i] = new GpuColorTargetState(format, blend, r.ReadUInt32());
                    }
                }

                fragment = new GpuFragmentState(module, entry, targets);
            }

            var primitive = new GpuPrimitiveState(r.ReadString(), r.ReadNullable(), r.ReadString(), r.ReadString());
            var depth = r.ReadBoolean() ? new GpuDepthStencilState(r.ReadString(), r.ReadBoolean(), r.ReadString()) : null;
            var multisample = new GpuMultisampleState(r.ReadUInt32(), r.ReadUInt32(), r.ReadBoolean());
            return new GpuRenderPipelineDescriptor(layout, new GpuVertexState(vertexModule, vertexEntry, buffers))
            {
                Fragment = fragment, Primitive = primitive, DepthStencil = depth, Multisample = multisample, Label = r.ReadNullable(),
            };
        }
    }
}
