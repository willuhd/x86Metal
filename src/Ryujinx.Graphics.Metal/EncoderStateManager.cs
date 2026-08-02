using Ryujinx.Common.Logging;
using Ryujinx.Common.Memory;
using Ryujinx.Graphics.GAL;
using Ryujinx.Graphics.Metal.State;
using Ryujinx.Graphics.Shader;
using SharpMetal.Metal;
using SharpMetal.ObjectiveCCore;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using BufferAssignment = Ryujinx.Graphics.GAL.BufferAssignment;

namespace Ryujinx.Graphics.Metal
{
    [SupportedOSPlatform("macos")]
    struct EncoderStateManager : IDisposable
    {
        private const int ArrayGrowthSize = 16;

        private readonly MTLDevice _device;
        private readonly Pipeline _pipeline;
        private readonly BufferManager _bufferManager;

        private readonly DepthStencilCache _depthStencilCache;
        private readonly MTLDepthStencilState _defaultState;

        private readonly EncoderState _mainState = new();
        private EncoderState _currentState;

        public readonly IndexBufferState IndexBuffer => _currentState.IndexBuffer;
        public readonly PrimitiveTopology Topology => _currentState.Topology;
        public readonly Texture[] RenderTargets => _currentState.RenderTargets;
        public readonly Texture DepthStencil => _currentState.DepthStencil;
        public readonly ComputeSize ComputeLocalSize => _currentState.ComputeProgram.ComputeLocalSize;

        // RGBA32F is the biggest format
        private const int ZeroBufferSize = 4 * 4;
        // Zeroed dummy for null uniform/storage buffer bindings. 64KB covers any
        // declared guest buffer size (same size as the Vulkan backend's dummy).
        private const int ZeroBufferDummySize = 0x10000;
        private readonly BufferHandle _zeroBuffer;

        public unsafe EncoderStateManager(MTLDevice device, BufferManager bufferManager, Pipeline pipeline)
        {
            _device = device;
            _pipeline = pipeline;
            _bufferManager = bufferManager;

            _depthStencilCache = new(device);
            _currentState = _mainState;

            _defaultState = _depthStencilCache.GetOrCreate(_currentState.DepthStencilUid);

            // Zero buffer
            byte[] zeros = new byte[ZeroBufferDummySize];
            fixed (byte* ptr = zeros)
            {
                _zeroBuffer = _bufferManager.Create((IntPtr)ptr, ZeroBufferDummySize);
            }
        }

        public readonly void Dispose()
        {
            _depthStencilCache.Dispose();
        }

        private readonly void SignalDirty(DirtyFlags flags)
        {
            _currentState.Dirty |= flags;
        }

        public readonly void SignalRenderDirty()
        {
            SignalDirty(DirtyFlags.RenderAll);
        }

        public readonly void SignalComputeDirty()
        {
            SignalDirty(DirtyFlags.ComputeAll);
        }

        public EncoderState SwapState(EncoderState state, DirtyFlags flags = DirtyFlags.All)
        {
            _currentState = state ?? _mainState;

            SignalDirty(flags);

            return _mainState;
        }

        public PredrawState SavePredrawState()
        {
            return new PredrawState
            {
                CullMode = _currentState.CullMode,
                DepthStencilUid = _currentState.DepthStencilUid,
                Topology = _currentState.Topology,
                Viewports = _currentState.Viewports.ToArray(),
            };
        }

        public readonly void RestorePredrawState(PredrawState state)
        {
            _currentState.CullMode = state.CullMode;
            _currentState.DepthStencilUid = state.DepthStencilUid;
            _currentState.Topology = state.Topology;
            _currentState.Viewports = state.Viewports;

            SignalDirty(DirtyFlags.CullMode | DirtyFlags.DepthStencil | DirtyFlags.Viewports);
        }

        public readonly void SetClearLoadAction(bool clear)
        {
            _currentState.ClearLoadAction = clear;
        }

        public readonly void DirtyTextures()
        {
            SignalDirty(DirtyFlags.Textures);
        }

        public readonly void DirtyImages()
        {
            SignalDirty(DirtyFlags.Images);
        }

        public readonly MTLRenderCommandEncoder CreateRenderCommandEncoder()
        {
            // Initialise Pass & State
            using MTLRenderPassDescriptor renderPassDescriptor = new();

            for (int i = 0; i < Constants.MaxColorAttachments; i++)
            {
                if (_currentState.RenderTargets[i] is Texture tex)
                {
                    MTLRenderPassColorAttachmentDescriptor passAttachment = renderPassDescriptor.ColorAttachments.Object((ulong)i);
                    tex.PopulateRenderPassAttachment(passAttachment);
                    passAttachment.LoadAction = _currentState.ClearLoadAction ? MTLLoadAction.Clear : MTLLoadAction.Load;
                    passAttachment.StoreAction = MTLStoreAction.Store;
                }
            }

            MTLRenderPassDepthAttachmentDescriptor depthAttachment = renderPassDescriptor.DepthAttachment;
            MTLRenderPassStencilAttachmentDescriptor stencilAttachment = renderPassDescriptor.StencilAttachment;

            if (_currentState.DepthStencil != null)
            {
                // FIX: Metal validation aborts at renderCommandEncoderWithDescriptor:
                // "Texture at depthAttachment has usage (0x11) which doesn't specify
                // MTLTextureUsageRenderTarget (0x04)". Depth-stencil textures get a
                // forced non-identity swizzle in the GPU layer (TexturePool forces
                // R=G=B=Red, A=One/Red for IsDepthOrStencil formats), so the Metal
                // backend's Texture holds a SWIZZLE VIEW (usage 0x11 =
                // ShaderRead|PixelFormatView). Apple docs: a swizzled texture view
                // cannot be used as a render target, and Metal's debug layer asserts
                // it here. Color attachments already bind the identity handle
                // (_identitySwizzleHandle via PopulateRenderPassAttachment); the
                // depth/stencil path must do the same. The identity handle is the
                // full-usage texture (ShaderRead|ShaderWrite|RenderTarget|
                // PixelFormatView), so binding it as depth/stencil attachment
                // validates. The swizzle view is still used for shader sampling via
                // GetHandle() elsewhere, which is its intended (read-only) role.
                switch (_currentState.DepthStencil.GetIdentityHandle().PixelFormat)
                {
                    // Depth Only Attachment
                    case MTLPixelFormat.Depth16Unorm:
                    case MTLPixelFormat.Depth32Float:
                        depthAttachment.Texture = _currentState.DepthStencil.GetIdentityHandle();
                        depthAttachment.LoadAction = MTLLoadAction.Load;
                        depthAttachment.StoreAction = MTLStoreAction.Store;
                        break;

                    // Stencil Only Attachment
                    case MTLPixelFormat.Stencil8:
                        stencilAttachment.Texture = _currentState.DepthStencil.GetIdentityHandle();
                        stencilAttachment.LoadAction = MTLLoadAction.Load;
                        stencilAttachment.StoreAction = MTLStoreAction.Store;
                        break;

                    // Combined Attachment
                    case MTLPixelFormat.Depth24UnormStencil8:
                    case MTLPixelFormat.Depth32FloatStencil8:
                        depthAttachment.Texture = _currentState.DepthStencil.GetIdentityHandle();
                        depthAttachment.LoadAction = MTLLoadAction.Load;
                        depthAttachment.StoreAction = MTLStoreAction.Store;

                        stencilAttachment.Texture = _currentState.DepthStencil.GetIdentityHandle();
                        stencilAttachment.LoadAction = MTLLoadAction.Load;
                        stencilAttachment.StoreAction = MTLStoreAction.Store;
                        break;
                    default:
                        Logger.Error?.PrintMsg(LogClass.Gpu, $"Unsupported Depth/Stencil Format: {_currentState.DepthStencil.GetIdentityHandle().PixelFormat}!");
                        break;
                }
            }

            // Initialise Encoder
            MTLRenderCommandEncoder renderCommandEncoder = _pipeline.CommandBuffer.RenderCommandEncoder(renderPassDescriptor);

            return renderCommandEncoder;
        }

        public readonly MTLComputeCommandEncoder CreateComputeCommandEncoder()
        {
            using MTLComputePassDescriptor descriptor = new();
            MTLComputeCommandEncoder computeCommandEncoder = _pipeline.CommandBuffer.ComputeCommandEncoder(descriptor);

            return computeCommandEncoder;
        }

        public readonly void RenderResourcesPrepass()
        {
            _currentState.RenderEncoderBindings.Clear();

            if ((_currentState.Dirty & DirtyFlags.RenderPipeline) != 0)
            {
                SetVertexBuffers(_currentState.VertexBuffers, ref _currentState.RenderEncoderBindings);
            }

            if ((_currentState.Dirty & DirtyFlags.Uniforms) != 0)
            {
                UpdateAndBind(_currentState.RenderProgram, Constants.ConstantBuffersSetIndex, ref _currentState.RenderEncoderBindings);
            }

            if ((_currentState.Dirty & DirtyFlags.Storages) != 0)
            {
                UpdateAndBind(_currentState.RenderProgram, Constants.StorageBuffersSetIndex, ref _currentState.RenderEncoderBindings);
            }

            if ((_currentState.Dirty & DirtyFlags.Textures) != 0)
            {
                UpdateAndBind(_currentState.RenderProgram, Constants.TexturesSetIndex, ref _currentState.RenderEncoderBindings);
            }

            if ((_currentState.Dirty & DirtyFlags.Images) != 0)
            {
                UpdateAndBind(_currentState.RenderProgram, Constants.ImagesSetIndex, ref _currentState.RenderEncoderBindings);
            }
        }

        public readonly void ComputeResourcesPrepass()
        {
            _currentState.ComputeEncoderBindings.Clear();

            if ((_currentState.Dirty & DirtyFlags.Uniforms) != 0)
            {
                UpdateAndBind(_currentState.ComputeProgram, Constants.ConstantBuffersSetIndex, ref _currentState.ComputeEncoderBindings);
            }

            if ((_currentState.Dirty & DirtyFlags.Storages) != 0)
            {
                UpdateAndBind(_currentState.ComputeProgram, Constants.StorageBuffersSetIndex, ref _currentState.ComputeEncoderBindings);
            }

            if ((_currentState.Dirty & DirtyFlags.Textures) != 0)
            {
                UpdateAndBind(_currentState.ComputeProgram, Constants.TexturesSetIndex, ref _currentState.ComputeEncoderBindings);
            }

            if ((_currentState.Dirty & DirtyFlags.Images) != 0)
            {
                UpdateAndBind(_currentState.ComputeProgram, Constants.ImagesSetIndex, ref _currentState.ComputeEncoderBindings);
            }
        }

        public void RebindRenderState(MTLRenderCommandEncoder renderCommandEncoder)
        {
            if ((_currentState.Dirty & DirtyFlags.RenderPipeline) != 0)
            {
                SetRenderPipelineState(renderCommandEncoder);
            }

            if ((_currentState.Dirty & DirtyFlags.DepthStencil) != 0)
            {
                SetDepthStencilState(renderCommandEncoder);
            }

            if ((_currentState.Dirty & DirtyFlags.DepthClamp) != 0)
            {
                SetDepthClamp(renderCommandEncoder);
            }

            if ((_currentState.Dirty & DirtyFlags.DepthBias) != 0)
            {
                SetDepthBias(renderCommandEncoder);
            }

            if ((_currentState.Dirty & DirtyFlags.CullMode) != 0)
            {
                SetCullMode(renderCommandEncoder);
            }

            if ((_currentState.Dirty & DirtyFlags.FrontFace) != 0)
            {
                SetFrontFace(renderCommandEncoder);
            }

            if ((_currentState.Dirty & DirtyFlags.StencilRef) != 0)
            {
                SetStencilRefValue(renderCommandEncoder);
            }

            if ((_currentState.Dirty & DirtyFlags.Viewports) != 0)
            {
                SetViewports(renderCommandEncoder);
            }

            if ((_currentState.Dirty & DirtyFlags.Scissors) != 0)
            {
                SetScissors(renderCommandEncoder);
            }

            foreach (Resource resource in _currentState.RenderEncoderBindings.Resources)
            {
                renderCommandEncoder.UseResource(resource.MtlResource, resource.ResourceUsage, resource.Stages);
            }

            foreach (BufferResource buffer in _currentState.RenderEncoderBindings.VertexBuffers)
            {
                renderCommandEncoder.SetVertexBuffer(buffer.Buffer, buffer.Offset, buffer.Binding);
            }

            foreach (BufferResource buffer in _currentState.RenderEncoderBindings.FragmentBuffers)
            {
                renderCommandEncoder.SetFragmentBuffer(buffer.Buffer, buffer.Offset, buffer.Binding);
            }

            foreach (TextureResource tex in _currentState.RenderEncoderBindings.VertexTextures)
            {
                renderCommandEncoder.SetVertexTexture(tex.Texture, tex.Binding);
            }

            foreach (TextureResource tex in _currentState.RenderEncoderBindings.FragmentTextures)
            {
                renderCommandEncoder.SetFragmentTexture(tex.Texture, tex.Binding);
            }

            foreach (SamplerResource sampler in _currentState.RenderEncoderBindings.VertexSamplers)
            {
                renderCommandEncoder.SetVertexSamplerState(sampler.Sampler, sampler.Binding);
            }

            foreach (SamplerResource sampler in _currentState.RenderEncoderBindings.FragmentSamplers)
            {
                renderCommandEncoder.SetFragmentSamplerState(sampler.Sampler, sampler.Binding);
            }

            _currentState.Dirty &= ~DirtyFlags.RenderAll;
        }

        public readonly void RebindComputeState(MTLComputeCommandEncoder computeCommandEncoder)
        {
            if ((_currentState.Dirty & DirtyFlags.ComputePipeline) != 0)
            {
                SetComputePipelineState(computeCommandEncoder);
            }

            foreach (Resource resource in _currentState.ComputeEncoderBindings.Resources)
            {
                computeCommandEncoder.UseResource(resource.MtlResource, resource.ResourceUsage);
            }

            foreach (BufferResource buffer in _currentState.ComputeEncoderBindings.Buffers)
            {
                computeCommandEncoder.SetBuffer(buffer.Buffer, buffer.Offset, buffer.Binding);
            }

            foreach (TextureResource tex in _currentState.ComputeEncoderBindings.Textures)
            {
                computeCommandEncoder.SetTexture(tex.Texture, tex.Binding);
            }

            foreach (SamplerResource sampler in _currentState.ComputeEncoderBindings.Samplers)
            {
                computeCommandEncoder.SetSamplerState(sampler.Sampler, sampler.Binding);
            }

            _currentState.Dirty &= ~DirtyFlags.ComputeAll;
        }

        private readonly void SetRenderPipelineState(MTLRenderCommandEncoder renderCommandEncoder)
        {
            MTLRenderPipelineState pipelineState = _currentState.Pipeline.CreateRenderPipeline(_device, _currentState.RenderProgram);

            renderCommandEncoder.SetRenderPipelineState(pipelineState);

            renderCommandEncoder.SetBlendColor(
                _currentState.BlendColor.Red,
                _currentState.BlendColor.Green,
                _currentState.BlendColor.Blue,
                _currentState.BlendColor.Alpha);
        }

        private readonly void SetComputePipelineState(MTLComputeCommandEncoder computeCommandEncoder)
        {
            if (_currentState.ComputeProgram == null)
            {
                return;
            }

            MTLComputePipelineState pipelineState = PipelineState.CreateComputePipeline(_device, _currentState.ComputeProgram);

            computeCommandEncoder.SetComputePipelineState(pipelineState);
        }

        public readonly void UpdateIndexBuffer(BufferRange buffer, IndexType type)
        {
            if (buffer.Handle != BufferHandle.Null)
            {
                _currentState.IndexBuffer = new IndexBufferState(buffer.Handle, buffer.Offset, buffer.Size, type);
            }
            else
            {
                _currentState.IndexBuffer = IndexBufferState.Null;
            }
        }

        public readonly void UpdatePrimitiveTopology(PrimitiveTopology topology)
        {
            _currentState.Topology = topology;
        }

        public readonly void UpdateProgram(IProgram program)
        {
            Program prg = (Program)program;

            if (prg.VertexFunction == IntPtr.Zero && prg.ComputeFunction == IntPtr.Zero)
            {
                if (prg.FragmentFunction == IntPtr.Zero)
                {
                    Logger.Error?.PrintMsg(LogClass.Gpu, "No compute function");
                }
                else
                {
                    Logger.Error?.PrintMsg(LogClass.Gpu, "No vertex function");
                }
                return;
            }

            if (prg.VertexFunction != IntPtr.Zero)
            {
                _currentState.RenderProgram = prg;

                SignalDirty(DirtyFlags.RenderPipeline | DirtyFlags.ArgBuffers);
            }
            else if (prg.ComputeFunction != IntPtr.Zero)
            {
                _currentState.ComputeProgram = prg;

                SignalDirty(DirtyFlags.ComputePipeline | DirtyFlags.ArgBuffers);
            }
        }

        public readonly void UpdateRasterizerDiscard(bool discard)
        {
            _currentState.Pipeline.RasterizerDiscardEnable = discard;

            SignalDirty(DirtyFlags.RenderPipeline);
        }

        public readonly void UpdateRenderTargets(ITexture[] colors, ITexture depthStencil)
        {
            _currentState.FramebufferUsingColorWriteMask = false;
            UpdateRenderTargetsInternal(colors, depthStencil);
        }

        public readonly void UpdateRenderTargetColorMasks(ReadOnlySpan<uint> componentMask)
        {
            ref Array8<ColorBlendStateUid> blendState = ref _currentState.Pipeline.Internal.ColorBlendState;

            for (int i = 0; i < componentMask.Length; i++)
            {
                bool red = (componentMask[i] & (0x1 << 0)) != 0;
                bool green = (componentMask[i] & (0x1 << 1)) != 0;
                bool blue = (componentMask[i] & (0x1 << 2)) != 0;
                bool alpha = (componentMask[i] & (0x1 << 3)) != 0;

                MTLColorWriteMask mask = MTLColorWriteMask.None;

                mask |= red ? MTLColorWriteMask.Red : 0;
                mask |= green ? MTLColorWriteMask.Green : 0;
                mask |= blue ? MTLColorWriteMask.Blue : 0;
                mask |= alpha ? MTLColorWriteMask.Alpha : 0;

                ref ColorBlendStateUid mtlBlend = ref blendState[i];

                // When color write mask is 0, remove all blend state to help the pipeline cache.
                // Restore it when the mask becomes non-zero.
                if (mtlBlend.WriteMask != mask)
                {
                    if (mask == 0)
                    {
                        _currentState.StoredBlend[i] = mtlBlend;

                        mtlBlend.Swap(new ColorBlendStateUid());
                    }
                    else if (mtlBlend.WriteMask == 0)
                    {
                        mtlBlend.Swap(_currentState.StoredBlend[i]);
                    }
                }

                blendState[i].WriteMask = mask;
            }

            if (_currentState.FramebufferUsingColorWriteMask)
            {
                UpdateRenderTargetsInternal(_currentState.PreMaskRenderTargets, _currentState.PreMaskDepthStencil);
            }
            else
            {
                // Requires recreating pipeline
                if (_pipeline.CurrentEncoderType == EncoderType.Render)
                {
                    _pipeline.EndCurrentPass();
                }
            }
        }

        private readonly void UpdateRenderTargetsInternal(ITexture[] colors, ITexture depthStencil)
        {
            // TBDR GPUs don't work properly if the same attachment is bound to multiple targets,
            // due to each attachment being a copy of the real attachment, rather than a direct write.
            //
            // Just try to remove duplicate attachments.
            // Save a copy of the array to rebind when mask changes.

            // Look for textures that are masked out.

            ref PipelineState pipeline = ref _currentState.Pipeline;
            ref Array8<ColorBlendStateUid> blendState = ref pipeline.Internal.ColorBlendState;

            pipeline.ColorBlendAttachmentStateCount = (uint)colors.Length;

            for (int i = 0; i < colors.Length; i++)
            {
                if (colors[i] == null)
                {
                    continue;
                }

                MTLColorWriteMask mtlMask = blendState[i].WriteMask;

                for (int j = 0; j < i; j++)
                {
                    // Check each binding for a duplicate binding before it.

                    if (colors[i] == colors[j])
                    {
                        // Prefer the binding with no write mask.

                        MTLColorWriteMask mtlMask2 = blendState[j].WriteMask;

                        if (mtlMask == 0)
                        {
                            colors[i] = null;
                            MaskOut(colors, depthStencil);
                        }
                        else if (mtlMask2 == 0)
                        {
                            colors[j] = null;
                            MaskOut(colors, depthStencil);
                        }
                    }
                }
            }

            _currentState.RenderTargets = new Texture[Constants.MaxColorAttachments];

            for (int i = 0; i < colors.Length; i++)
            {
                if (colors[i] is not Texture tex)
                {
                    blendState[i].PixelFormat = MTLPixelFormat.Invalid;

                    continue;
                }

                blendState[i].PixelFormat = tex.GetHandle().PixelFormat; // TODO: cache this
                _currentState.RenderTargets[i] = tex;
            }

            if (depthStencil is Texture depthTexture)
            {
                pipeline.DepthStencilFormat = depthTexture.GetHandle().PixelFormat; // TODO: cache this
                _currentState.DepthStencil = depthTexture;
            }
            else if (depthStencil == null)
            {
                pipeline.DepthStencilFormat = MTLPixelFormat.Invalid;
                _currentState.DepthStencil = null;
            }

            // Requires recreating pipeline
            if (_pipeline.CurrentEncoderType == EncoderType.Render)
            {
                _pipeline.EndCurrentPass();
            }
        }

        private readonly void MaskOut(ITexture[] colors, ITexture depthStencil)
        {
            if (!_currentState.FramebufferUsingColorWriteMask)
            {
                _currentState.PreMaskRenderTargets = colors;
                _currentState.PreMaskDepthStencil = depthStencil;
            }

            // If true, then the framebuffer must be recreated when the mask changes.
            _currentState.FramebufferUsingColorWriteMask = true;
        }

        public readonly void UpdateVertexAttribs(ReadOnlySpan<VertexAttribDescriptor> vertexAttribs)
        {
            vertexAttribs.CopyTo(_currentState.VertexAttribs);

            // Update the buffers on the pipeline
            UpdatePipelineVertexState(_currentState.VertexBuffers, _currentState.VertexAttribs);

            SignalDirty(DirtyFlags.RenderPipeline);
        }

        public readonly void UpdateBlendDescriptors(int index, BlendDescriptor blend)
        {
            ref ColorBlendStateUid blendState = ref _currentState.Pipeline.Internal.ColorBlendState[index];

            blendState.Enable = blend.Enable;
            blendState.AlphaBlendOperation = blend.AlphaOp.Convert();
            blendState.RgbBlendOperation = blend.ColorOp.Convert();
            blendState.SourceAlphaBlendFactor = blend.AlphaSrcFactor.Convert();
            blendState.DestinationAlphaBlendFactor = blend.AlphaDstFactor.Convert();
            blendState.SourceRGBBlendFactor = blend.ColorSrcFactor.Convert();
            blendState.DestinationRGBBlendFactor = blend.ColorDstFactor.Convert();

            if (blendState.WriteMask == 0)
            {
                _currentState.StoredBlend[index] = blendState;

                blendState.Swap(new ColorBlendStateUid());
            }

            _currentState.BlendColor = blend.BlendConstant;

            SignalDirty(DirtyFlags.RenderPipeline);
        }

        public void UpdateStencilState(StencilTestDescriptor stencilTest)
        {
            ref DepthStencilUid uid = ref _currentState.DepthStencilUid;

            uid.FrontFace = new StencilUid
            {
                StencilFailureOperation = stencilTest.FrontSFail.Convert(),
                DepthFailureOperation = stencilTest.FrontDpFail.Convert(),
                DepthStencilPassOperation = stencilTest.FrontDpPass.Convert(),
                StencilCompareFunction = stencilTest.FrontFunc.Convert(),
                ReadMask = (uint)stencilTest.FrontFuncMask,
                WriteMask = (uint)stencilTest.FrontMask
            };

            uid.BackFace = new StencilUid
            {
                StencilFailureOperation = stencilTest.BackSFail.Convert(),
                DepthFailureOperation = stencilTest.BackDpFail.Convert(),
                DepthStencilPassOperation = stencilTest.BackDpPass.Convert(),
                StencilCompareFunction = stencilTest.BackFunc.Convert(),
                ReadMask = (uint)stencilTest.BackFuncMask,
                WriteMask = (uint)stencilTest.BackMask
            };

            uid.StencilTestEnabled = stencilTest.TestEnable;

            UpdateStencilRefValue(stencilTest.FrontFuncRef, stencilTest.BackFuncRef);

            SignalDirty(DirtyFlags.DepthStencil);
        }

        public readonly void UpdateDepthState(DepthTestDescriptor depthTest)
        {
            ref DepthStencilUid uid = ref _currentState.DepthStencilUid;

            uid.DepthCompareFunction = depthTest.TestEnable ? depthTest.Func.Convert() : MTLCompareFunction.Always;
            uid.DepthWriteEnabled = depthTest.TestEnable && depthTest.WriteEnable;

            SignalDirty(DirtyFlags.DepthStencil);
        }

        public readonly void UpdateDepthClamp(bool clamp)
        {
            _currentState.DepthClipMode = clamp ? MTLDepthClipMode.Clamp : MTLDepthClipMode.Clip;

            // Inline update
            if (_pipeline.Encoders.TryGetRenderEncoder(out MTLRenderCommandEncoder renderCommandEncoder))
            {
                SetDepthClamp(renderCommandEncoder);
                return;
            }

            SignalDirty(DirtyFlags.DepthClamp);
        }

        public readonly void UpdateDepthBias(float depthBias, float slopeScale, float clamp)
        {
            _currentState.DepthBias = depthBias;
            _currentState.SlopeScale = slopeScale;
            _currentState.Clamp = clamp;

            // Inline update
            if (_pipeline.Encoders.TryGetRenderEncoder(out MTLRenderCommandEncoder renderCommandEncoder))
            {
                SetDepthBias(renderCommandEncoder);
                return;
            }

            SignalDirty(DirtyFlags.DepthBias);
        }

        public readonly void UpdateLogicOpState(bool enable, LogicalOp op)
        {
            _currentState.Pipeline.LogicOpEnable = enable;
            _currentState.Pipeline.LogicOp = op.Convert();

            SignalDirty(DirtyFlags.RenderPipeline);
        }

        public readonly void UpdateMultisampleState(MultisampleDescriptor multisample)
        {
            _currentState.Pipeline.AlphaToCoverageEnable = multisample.AlphaToCoverageEnable;
            _currentState.Pipeline.AlphaToOneEnable = multisample.AlphaToOneEnable;

            SignalDirty(DirtyFlags.RenderPipeline);
        }

        public void UpdateScissors(ReadOnlySpan<Rectangle<int>> regions)
        {
            for (int i = 0; i < regions.Length; i++)
            {
                Rectangle<int> region = regions[i];

                // Guest / Maxwell scissors use signed extents and may include the
                // "disabled" sentinel (0, 0, 0xffff, 0xffff). Normalize to a
                // non-negative rectangle before storing; Metal clamp happens at
                // apply time against the current render-pass size.
                long left = region.X;
                long top = region.Y;
                long right = (long)region.X + region.Width;
                long bottom = (long)region.Y + region.Height;

                if (right < left)
                {
                    (left, right) = (right, left);
                }

                if (bottom < top)
                {
                    (top, bottom) = (bottom, top);
                }

                left = Math.Max(0, left);
                top = Math.Max(0, top);
                right = Math.Max(left, right);
                bottom = Math.Max(top, bottom);

                _currentState.Scissors[i] = new MTLScissorRect
                {
                    x = (ulong)left,
                    y = (ulong)top,
                    width = (ulong)(right - left),
                    height = (ulong)(bottom - top)
                };
            }

            // Inline update
            if (_pipeline.Encoders.TryGetRenderEncoder(out MTLRenderCommandEncoder renderCommandEncoder))
            {
                SetScissors(renderCommandEncoder);
                return;
            }

            SignalDirty(DirtyFlags.Scissors);
        }

        public void UpdateViewports(ReadOnlySpan<Viewport> viewports)
        {
            static float Clamp(float value)
            {
                return Math.Clamp(value, 0f, 1f);
            }

            for (int i = 0; i < viewports.Length; i++)
            {
                Viewport viewport = viewports[i];
                // Y coordinate is inverted
                _currentState.Viewports[i] = new MTLViewport
                {
                    originX = viewport.Region.X,
                    originY = viewport.Region.Y + viewport.Region.Height,
                    width = viewport.Region.Width,
                    height = -viewport.Region.Height,
                    znear = Clamp(viewport.DepthNear),
                    zfar = Clamp(viewport.DepthFar)
                };
            }

            // Inline update
            if (_pipeline.Encoders.TryGetRenderEncoder(out MTLRenderCommandEncoder renderCommandEncoder))
            {
                SetViewports(renderCommandEncoder);
                return;
            }

            SignalDirty(DirtyFlags.Viewports);
        }

        public readonly void UpdateVertexBuffers(ReadOnlySpan<VertexBufferDescriptor> vertexBuffers)
        {
            for (int i = 0; i < Constants.MaxVertexBuffers; i++)
            {
                if (i < vertexBuffers.Length)
                {
                    VertexBufferDescriptor vertexBuffer = vertexBuffers[i];

                    _currentState.VertexBuffers[i] = new VertexBufferState(
                        vertexBuffer.Buffer.Handle,
                        vertexBuffer.Buffer.Offset,
                        vertexBuffer.Buffer.Size,
                        vertexBuffer.Divisor,
                        vertexBuffer.Stride);
                }
                else
                {
                    _currentState.VertexBuffers[i] = VertexBufferState.Null;
                }
            }

            // Update the buffers on the pipeline
            UpdatePipelineVertexState(_currentState.VertexBuffers, _currentState.VertexAttribs);

            SignalDirty(DirtyFlags.RenderPipeline);
        }

        public readonly void UpdateUniformBuffers(ReadOnlySpan<BufferAssignment> buffers)
        {
            foreach (BufferAssignment assignment in buffers)
            {
                BufferRange buffer = assignment.Range;
                int index = assignment.Binding;

                Auto<DisposableBuffer> mtlBuffer = buffer.Handle == BufferHandle.Null
                    ? null
                    : _bufferManager.GetBuffer(buffer.Handle, buffer.Write);

                _currentState.UniformBufferRefs[index] = new BufferRef(mtlBuffer, ref buffer);
            }

            SignalDirty(DirtyFlags.Uniforms);
        }

        public readonly void UpdateStorageBuffers(ReadOnlySpan<BufferAssignment> buffers)
        {
            foreach (BufferAssignment assignment in buffers)
            {
                BufferRange buffer = assignment.Range;
                int index = assignment.Binding;

                Auto<DisposableBuffer> mtlBuffer = buffer.Handle == BufferHandle.Null
                    ? null
                    : _bufferManager.GetBuffer(buffer.Handle, buffer.Write);

                _currentState.StorageBufferRefs[index] = new BufferRef(mtlBuffer, ref buffer);
            }

            SignalDirty(DirtyFlags.Storages);
        }

        public readonly void UpdateStorageBuffers(int first, ReadOnlySpan<Auto<DisposableBuffer>> buffers)
        {
            for (int i = 0; i < buffers.Length; i++)
            {
                Auto<DisposableBuffer> mtlBuffer = buffers[i];
                int index = first + i;

                _currentState.StorageBufferRefs[index] = new BufferRef(mtlBuffer);
            }

            SignalDirty(DirtyFlags.Storages);
        }

        public void UpdateCullMode(bool enable, Face face)
        {
            bool dirtyScissor = (face == Face.FrontAndBack) != _currentState.CullBoth;

            _currentState.CullMode = enable ? face.Convert() : MTLCullMode.None;
            _currentState.CullBoth = face == Face.FrontAndBack;

            // Inline update
            if (_pipeline.Encoders.TryGetRenderEncoder(out MTLRenderCommandEncoder renderCommandEncoder))
            {
                SetCullMode(renderCommandEncoder);
                SetScissors(renderCommandEncoder);
                return;
            }

            // Mark dirty
            SignalDirty(DirtyFlags.CullMode);

            if (dirtyScissor)
            {
                SignalDirty(DirtyFlags.Scissors);
            }
        }

        public readonly void UpdateFrontFace(FrontFace frontFace)
        {
            _currentState.Winding = frontFace.Convert();

            // Inline update
            if (_pipeline.Encoders.TryGetRenderEncoder(out MTLRenderCommandEncoder renderCommandEncoder))
            {
                SetFrontFace(renderCommandEncoder);
                return;
            }

            SignalDirty(DirtyFlags.FrontFace);
        }

        private readonly void UpdateStencilRefValue(int frontRef, int backRef)
        {
            _currentState.FrontRefValue = frontRef;
            _currentState.BackRefValue = backRef;

            // Inline update
            if (_pipeline.Encoders.TryGetRenderEncoder(out MTLRenderCommandEncoder renderCommandEncoder))
            {
                SetStencilRefValue(renderCommandEncoder);
            }

            SignalDirty(DirtyFlags.StencilRef);
        }

        public readonly void UpdateTextureAndSampler(ShaderStage stage, int binding, TextureBase texture, SamplerHolder samplerHolder)
        {
            if (texture != null)
            {
                _currentState.TextureRefs[binding] = new(stage, texture, samplerHolder?.GetSampler());
            }
            else
            {
                _currentState.TextureRefs[binding] = default;
            }

            SignalDirty(DirtyFlags.Textures);
        }

        public readonly void UpdateImage(ShaderStage stage, int binding, TextureBase image)
        {
            if (image is Texture view)
            {
                _currentState.ImageRefs[binding] = new(stage, view);
            }
            else
            {
                _currentState.ImageRefs[binding] = default;
            }

            SignalDirty(DirtyFlags.Images);
        }

        public readonly void UpdateTextureArray(ShaderStage stage, int binding, TextureArray array)
        {
            ref EncoderState.ArrayRef<TextureArray> arrayRef = ref GetArrayRef(ref _currentState.TextureArrayRefs, binding, ArrayGrowthSize);

            if (arrayRef.Stage != stage || arrayRef.Array != array)
            {
                arrayRef = new EncoderState.ArrayRef<TextureArray>(stage, array);

                SignalDirty(DirtyFlags.Textures);
            }
        }

        public readonly void UpdateTextureArraySeparate(ShaderStage stage, int setIndex, TextureArray array)
        {
            ref EncoderState.ArrayRef<TextureArray> arrayRef = ref GetArrayRef(ref _currentState.TextureArrayExtraRefs, setIndex - MetalRenderer.TotalSets);

            if (arrayRef.Stage != stage || arrayRef.Array != array)
            {
                arrayRef = new EncoderState.ArrayRef<TextureArray>(stage, array);

                SignalDirty(DirtyFlags.Textures);
            }
        }

        public readonly void UpdateImageArray(ShaderStage stage, int binding, ImageArray array)
        {
            ref EncoderState.ArrayRef<ImageArray> arrayRef = ref GetArrayRef(ref _currentState.ImageArrayRefs, binding, ArrayGrowthSize);

            if (arrayRef.Stage != stage || arrayRef.Array != array)
            {
                arrayRef = new EncoderState.ArrayRef<ImageArray>(stage, array);

                SignalDirty(DirtyFlags.Images);
            }
        }

        public readonly void UpdateImageArraySeparate(ShaderStage stage, int setIndex, ImageArray array)
        {
            ref EncoderState.ArrayRef<ImageArray> arrayRef = ref GetArrayRef(ref _currentState.ImageArrayExtraRefs, setIndex - MetalRenderer.TotalSets);

            if (arrayRef.Stage != stage || arrayRef.Array != array)
            {
                arrayRef = new EncoderState.ArrayRef<ImageArray>(stage, array);

                SignalDirty(DirtyFlags.Images);
            }
        }

        private static bool HasStencil(MTLPixelFormat format)
        {
            return format is MTLPixelFormat.Stencil8
                or MTLPixelFormat.Depth24UnormStencil8
                or MTLPixelFormat.Depth32FloatStencil8;
        }

        private static ref EncoderState.ArrayRef<T> GetArrayRef<T>(ref EncoderState.ArrayRef<T>[] array, int index, int growthSize = 1)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(index);

            if (array.Length <= index)
            {
                Array.Resize(ref array, index + growthSize);
            }

            return ref array[index];
        }

        private readonly void SetDepthStencilState(MTLRenderCommandEncoder renderCommandEncoder)
        {
            if (DepthStencil != null)
            {
                DepthStencilUid uid = _currentState.DepthStencilUid;

                // FIX: Crash "MTLDepthStencilDescriptor uses frontFaceStencil but MTLRenderPassDescriptor
                // has a nil stencilAttachment texture" (validated on draw, fatal MTLReportFailure assert).
                // Guests legally enable the stencil test while binding a depth-only attachment (D32F/D16);
                // GL/Vulkan treat this as "stencil always passes, no writes". Strip stencil from the state
                // when the attachment lacks a stencil component so behavior matches those backends. The
                // stripped variant is cached under its own UID hash.
                if (uid.StencilTestEnabled && !HasStencil(_currentState.DepthStencil.GetHandle().PixelFormat))
                {
                    uid.StencilTestEnabled = false;
                }

                MTLDepthStencilState state = _depthStencilCache.GetOrCreate(uid);

                renderCommandEncoder.SetDepthStencilState(state);
            }
            else
            {
                renderCommandEncoder.SetDepthStencilState(_defaultState);
            }
        }

        private readonly void SetDepthClamp(MTLRenderCommandEncoder renderCommandEncoder)
        {
            renderCommandEncoder.SetDepthClipMode(_currentState.DepthClipMode);
        }

        private readonly void SetDepthBias(MTLRenderCommandEncoder renderCommandEncoder)
        {
            renderCommandEncoder.SetDepthBias(_currentState.DepthBias, _currentState.SlopeScale, _currentState.Clamp);
        }

        /// <summary>
        /// Metal requires every scissor rect to lie completely within the current
        /// render attachment (see MTLRenderCommandEncoder.setScissorRect). Maxwell /
        /// NVN and Vulkan allow larger scissors (the GPU layer uses 0xffff×0xffff as
        /// "scissor disabled"). Clamp like Dolphin's Metal backend (ClampUL to
        /// framebuffer size) so validation and the driver stay happy without
        /// changing guest-visible scissor semantics.
        /// </summary>
        private void GetRenderPassSize(out ulong width, out ulong height)
        {
            for (int i = 0; i < Constants.MaxColorAttachments; i++)
            {
                if (_currentState.RenderTargets[i] is Texture color)
                {
                    width = (ulong)Math.Max(1, color.Width);
                    height = (ulong)Math.Max(1, color.Height);
                    return;
                }
            }

            if (_currentState.DepthStencil is Texture depth)
            {
                width = (ulong)Math.Max(1, depth.Width);
                height = (ulong)Math.Max(1, depth.Height);
                return;
            }

            // No attachments yet — avoid setting an unbounded scissor.
            width = 1;
            height = 1;
        }

        private static MTLScissorRect ClampScissorToRenderPass(MTLScissorRect scissor, ulong passWidth, ulong passHeight)
        {
            // Origin outside the pass → empty (fully culled) scissor.
            if (scissor.x >= passWidth || scissor.y >= passHeight)
            {
                return new MTLScissorRect { x = 0, y = 0, width = 0, height = 0 };
            }

            ulong width = scissor.width;
            ulong height = scissor.height;

            // Metal validation: (x + width) <= passWidth and (y + height) <= passHeight.
            if (scissor.x + width > passWidth)
            {
                width = passWidth - scissor.x;
            }

            if (scissor.y + height > passHeight)
            {
                height = passHeight - scissor.y;
            }

            return new MTLScissorRect
            {
                x = scissor.x,
                y = scissor.y,
                width = width,
                height = height
            };
        }

        private unsafe void SetScissors(MTLRenderCommandEncoder renderCommandEncoder)
        {
            bool isTriangles = (_currentState.Topology == PrimitiveTopology.Triangles) ||
                               (_currentState.Topology == PrimitiveTopology.TriangleStrip);

            if (_currentState.CullBoth && isTriangles)
            {
                MTLScissorRect[] zero = new[] { new MTLScissorRect { x = 0, y = 0, width = 0, height = 0 } };
                fixed (MTLScissorRect* pZero = zero)
                {
                    ObjCNative.SetScissorRects(renderCommandEncoder.NativePtr, new Selector("setScissorRects:count:").SelPtr, (IntPtr)pZero, 1);
                }
            }
            else
            {
                int count = _currentState.Scissors.Length;
                if (count > 0)
                {
                    GetRenderPassSize(out ulong passWidth, out ulong passHeight);

                    // Stackalloc avoids a heap alloc on the hot draw path while still
                    // leaving the stored guest scissors unclamped for later rebinds
                    // against a different render-target size.
                    Span<MTLScissorRect> clamped = stackalloc MTLScissorRect[count];
                    for (int i = 0; i < count; i++)
                    {
                        clamped[i] = ClampScissorToRenderPass(_currentState.Scissors[i], passWidth, passHeight);
                    }

                    fixed (MTLScissorRect* pMtlScissors = clamped)
                    {
                        ObjCNative.SetScissorRects(renderCommandEncoder.NativePtr, new Selector("setScissorRects:count:").SelPtr, (IntPtr)pMtlScissors, (ulong)count);
                    }
                }
            }
        }

        private readonly unsafe void SetViewports(MTLRenderCommandEncoder renderCommandEncoder)
        {
            if (_currentState.Viewports.Length > 0)
            {
                fixed (MTLViewport* pMtlViewports = _currentState.Viewports)
                {
                    ObjCNative.SetViewports(renderCommandEncoder.NativePtr, new Selector("setViewports:count:").SelPtr, (IntPtr)pMtlViewports, (ulong)_currentState.Viewports.Length);
                }
            }
        }

        private readonly void UpdatePipelineVertexState(VertexBufferState[] bufferDescriptors, VertexAttribDescriptor[] attribDescriptors)
        {
            ref PipelineState pipeline = ref _currentState.Pipeline;
            uint indexMask = 0;

            for (int i = 0; i < attribDescriptors.Length; i++)
            {
                ref VertexInputAttributeUid attrib = ref pipeline.Internal.VertexAttributes[i];

                if (attribDescriptors[i].IsZero)
                {
                    attrib.Format = attribDescriptors[i].Format.Convert();
                    indexMask |= 1u << (int)Constants.ZeroBufferIndex;
                    attrib.BufferIndex = Constants.ZeroBufferIndex;
                    attrib.Offset = 0;
                }
                else
                {
                    attrib.Format = attribDescriptors[i].Format.Convert();
                    indexMask |= 1u << attribDescriptors[i].BufferIndex;
                    attrib.BufferIndex = (ulong)attribDescriptors[i].BufferIndex;
                    attrib.Offset = (ulong)attribDescriptors[i].Offset;
                }
            }

            for (int i = 0; i < bufferDescriptors.Length; i++)
            {
                ref VertexInputLayoutUid layout = ref pipeline.Internal.VertexBindings[i];

                if ((indexMask & (1u << i)) != 0)
                {
                    layout.Stride = (uint)bufferDescriptors[i].Stride;

                    if (layout.Stride == 0)
                    {
                        // Constant (per-draw) attribute fetch. Metal still requires a
                        // valid layout stride: Intel GPUs demand a multiple of 4 bytes
                        // (Metal Feature Set Tables — min buffer-layout stride alignment),
                        // and the stride must cover the largest attribute that reads this
                        // buffer. ZeroBufferSize (16) matches the largest scalar vertex
                        // format we support (RGBA32F) and is 4-byte aligned. StepFunction
                        // Constant means only one element is read, so a larger stride
                        // does not change fetch semantics the way a per-vertex stride would.
                        layout.Stride = (uint)ZeroBufferSize;
                        layout.StepFunction = MTLVertexStepFunction.Constant;
                        layout.StepRate = 0;
                    }
                    else
                    {
                        // Guest strides that are not a multiple of 4 are re-packed into an
                        // aligned buffer at bind time (VertexBufferState.GetVertexBuffer).
                        // The descriptor must report the post-conversion stride.
                        layout.Stride = (uint)bufferDescriptors[i].MetalStride;

                        if (bufferDescriptors[i].Divisor > 0)
                        {
                            layout.StepFunction = MTLVertexStepFunction.PerInstance;
                            layout.StepRate = (uint)bufferDescriptors[i].Divisor;
                        }
                        else
                        {
                            layout.StepFunction = MTLVertexStepFunction.PerVertex;
                            layout.StepRate = 1;
                        }
                    }
                }
                else
                {
                    layout = new();
                }
            }

            ref VertexInputLayoutUid zeroBufLayout = ref pipeline.Internal.VertexBindings[(int)Constants.ZeroBufferIndex];

            // Zero buffer: provides zeros for disabled/IsZero attributes. Same constant
            // stride rules as above — never use stride 1 on Intel Metal.
            if ((indexMask & (1u << (int)Constants.ZeroBufferIndex)) != 0)
            {
                zeroBufLayout.Stride = (uint)ZeroBufferSize;
                zeroBufLayout.StepFunction = MTLVertexStepFunction.Constant;
                zeroBufLayout.StepRate = 0;
            }
            else
            {
                zeroBufLayout = new();
            }

            pipeline.VertexAttributeDescriptionsCount = (uint)attribDescriptors.Length;
            pipeline.VertexBindingDescriptionsCount = Constants.ZeroBufferIndex + 1; // TODO: move this out?
        }

        private readonly void SetVertexBuffers(VertexBufferState[] bufferStates, ref readonly RenderEncoderBindings bindings)
        {
            for (int i = 0; i < bufferStates.Length; i++)
            {
                (MTLBuffer mtlBuffer, int offset) = bufferStates[i].GetVertexBuffer(_bufferManager, _pipeline.Cbs);

                if (mtlBuffer.NativePtr != IntPtr.Zero)
                {
                    bindings.VertexBuffers.Add(new BufferResource(mtlBuffer, (ulong)offset, (ulong)i));
                }
            }

            Auto<DisposableBuffer> autoZeroBuffer = _zeroBuffer == BufferHandle.Null
                ? null
                : _bufferManager.GetBuffer(_zeroBuffer, false);

            if (autoZeroBuffer == null)
            {
                return;
            }

            MTLBuffer zeroMtlBuffer = autoZeroBuffer.Get(_pipeline.Cbs).Value;
            bindings.VertexBuffers.Add(new BufferResource(zeroMtlBuffer, 0, Constants.ZeroBufferIndex));
        }

        // FIX: Crash "missing buffer binding at index 20 for vp_c4[0]" (fatal MTLReportFailure
        // assert on draw, MiiEdit). Guests legally draw with shaders reading uniform/storage
        // buffers they never bound — on Maxwell/GL/Vulkan the read just gets stale memory.
        // Metal requires every buffer a shader reads to be bound to something, so bind the
        // zeroed dummy (sized like the Vulkan backend's 64KB dummy) at the mapped MSL index
        // when the guest binding is null instead of leaving the slot unbound.
        private readonly MTLBuffer GetZeroBuffer()
        {
            Auto<DisposableBuffer> autoZeroBuffer = _zeroBuffer == BufferHandle.Null
                ? null
                : _bufferManager.GetBuffer(_zeroBuffer, false);

            if (autoZeroBuffer == null)
            {
                return default;
            }

            return autoZeroBuffer.Get(_pipeline.Cbs).Value;
        }

        private readonly void BindZeroBuffer(RenderEncoderBindings bindings, Program program, ResourceStages stages, uint setIndex, int binding)
        {
            MTLBuffer zeroMtlBuffer = GetZeroBuffer();
            if (zeroMtlBuffer.NativePtr == IntPtr.Zero)
            {
                return;
            }

            if ((stages & ResourceStages.Vertex) != 0 &&
                program.BindingMap.Vertex.TryGetValue(((int)setIndex, binding), out MslIndex vIdx) && vIdx.Buffer != 0)
            {
                bindings.VertexBuffers.Add(new BufferResource(zeroMtlBuffer, 0, vIdx.Buffer));
            }

            if ((stages & ResourceStages.Fragment) != 0 &&
                program.BindingMap.Fragment.TryGetValue(((int)setIndex, binding), out MslIndex fIdx) && fIdx.Buffer != 0)
            {
                bindings.FragmentBuffers.Add(new BufferResource(zeroMtlBuffer, 0, fIdx.Buffer));
            }
        }

        private readonly void BindZeroBuffer(ComputeEncoderBindings bindings, Program program, uint setIndex, int binding)
        {
            MTLBuffer zeroMtlBuffer = GetZeroBuffer();
            if (zeroMtlBuffer.NativePtr == IntPtr.Zero)
            {
                return;
            }

            if (program.BindingMap.Compute.TryGetValue(((int)setIndex, binding), out MslIndex mIdx))
            {
                bindings.Buffers.Add(new BufferResource(zeroMtlBuffer, 0, mIdx.Buffer));
            }
        }

        // FIX: Metal validation hard-asserts the bound texture's MTLTextureType
        // matches the shader's declaration for that MSL binding, e.g. ACNH crash
        // "incorrect type of texture (MTLTextureType3D) bound at texture binding
        // at index 2 (expect MTLTextureType2D) for fp_t_tcb_C[0]". Bindless pool
        // slots legally hold mixed types (GL/Vulkan accept texture2d receiving a
        // 3D texture), so on mismatch substitute the 1x1 dummy of the declared
        // type - same approach as Dolphin's MTLStateTracker swapping null slots
        // for a dummy texture. The declared type comes from parsing the MSL
        // (Program.*TextureTypes). Only substituted when a matching dummy exists
        // (not for TextureBuffer/multisample), otherwise the original is kept.
        //
        // ALT: Upstream Ryujinx instead binds a view of the REAL texture with the
        // desired target type (GPU-layer Texture.GetTargetTexture, e.g. refs/
        // Ryubing Texture.cs:1326, applied per pool slot in TextureBindingsArray-
        // Cache.cs:695/890). Rejected here: (1) Metal cannot view-retype Type3D
        // to Type2D, so upstream falls back to a blit copy per mismatched slot
        // per frame - expensive for a 16+ element bindless pool, and the copy's
        // content goes stale when the pool is rewritten (needs invalidation);
        // (2) the blit needs a blit encoder, and EnsureBlitEncoder ends the
        // active render pass (CommandBufferEncoder.cs), so a copy fired mid-
        // binding-commit would tear down the pass at an arbitrary point; (3) it
        // requires plumbing a backpointer from the Metal-side TextureRef
        // (TextureBase) to the GPU-layer Texture, since GetTargetTexture is a
        // GPU-layer API. To adopt later: call GetTargetTexture per pool slot in
        // the GPU-layer bind manager (only for non-3D targets where native views
        // exist, e.g. 2D<->2DArray, cube<->cubeArray) and keep the dummy for the
        // 3D->2D family, where the view path is unrepresentable on Metal.
        // FIX: Metal validation hard-asserts the bound texture's pixel format is
        // compatible with the shader's declared MSL data type for that binding,
        // e.g. Cars 3 crash "The pixel format (MTLPixelFormatX32_Stencil8) of
        // the texture bound at index 2 is incompatible with the data type
        // (MTLDataTypeFloat) of the texture parameter (fp_t_tcb_14
        // [[texture(0)]]). MTLPixelFormatX32_Stencil8 is compatible with the
        // data type(s) (uint, ushort)." The guest legally samples a stencil-only
        // view of a D32S8 depth-stencil buffer as a regular float texture, but
        // Metal only allows reading stencil-only formats (X32_Stencil8 /
        // X24_Stencil8 / Stencil8) as uint/ushort - Apple docs: the stencil view
        // "operates as a R8Uint texture". GL/Vulkan tolerate this (undefined
        // data, no crash), so on mismatch substitute the 1x1 dummy of the
        // declared type - same approach as the MTLTextureType check above and
        // Blender's MTLContext "bind a dummy texture to ensure correct API
        // usage". The declared data type comes from parsing the MSL
        // (Program.*TextureIsFloat). Only substituted when the shader expects a
        // float texture and a matching dummy exists, otherwise the original is
        // kept.
        //
        // FIX: The stencil-only formats above are just the first members of the
        // broader Metal rule that an integer-typed pixel format may only be
        // sampled with an integer MSL element type, e.g. the later Cars 3 crash
        // "The pixel format (MTLPixelFormatR32Uint) of the texture bound at
        // index 0 is incompatible with the data type (MTLDataTypeFloat) of the
        // texture parameter (cp_t_tcb_A [[texture(0)]]). MTLPixelFormatR32Uint
        // is compatible with the data type(s) (uint, ushort)." Bindless pool
        // slots legally hold integer-format textures (guest TIC R32_UINT) while
        // the translated shader fetches them as float - GL/Vulkan tolerate this
        // (black/undefined data, no crash), Metal aborts at dispatch. So the
        // substitution below is generalized from the three stencil-only formats
        // to every integer-only format (Uint/Sint color formats + stencil).
        // Depth formats are float-compatible and deliberately NOT substituted.
        //
        // ALT: WebGPU (gpuweb#1198) resolves stencil sampling by binding the
        // stencil aspect as a "uint" binding and sampling texture2d<u32> in the
        // shader - i.e. the fully-correct fix is upstream (shader typed uint +
        // in-shader conversion). Rejected here: (1) for bindless textures the
        // format is unknown at shader compile time, so the shared translator
        // cannot know a slot holds stencil; (2) a stencil->float color copy kept
        // in sync would need a blit encoder and cache invalidation, same
        // drawbacks as the GetTargetTexture ALT above, plus cross-backend
        // plumbing. To adopt later: emit texture2d<uint> for stencil bindings
        // from the GPU layer and convert in-shader, or maintain a float copy of
        // the stencil plane on the host.
        private readonly MTLTexture MatchTextureType(MTLTexture mtlTexture, ulong mslIndex, Dictionary<uint, MTLTextureType> expectedTypes, Dictionary<uint, bool> expectedIsFloat)
        {
            if (expectedTypes != null &&
                expectedTypes.TryGetValue((uint)mslIndex, out MTLTextureType expected) &&
                mtlTexture.TextureType != expected)
            {
                MTLTexture? dummy = _pipeline.DummyForType(expected);
                if (dummy != null)
                {
                    return dummy.Value;
                }
            }

            if (expectedIsFloat != null &&
                expectedIsFloat.TryGetValue((uint)mslIndex, out bool isFloat) &&
                isFloat &&
                IsIntegerPixelFormat(mtlTexture.PixelFormat))
            {
                MTLTexture? dummy = _pipeline.DummyForType(mtlTexture.TextureType);
                if (dummy != null)
                {
                    return dummy.Value;
                }
            }

            return mtlTexture;
        }

        // FIX: Metal validation hard-asserts texel-buffer pixel format vs declared
        // MSL element type, e.g. Cars 3 crash "The pixel format
        // (MTLPixelFormatR32Uint) of the texture bound at index 0 is incompatible
        // with the data type (MTLDataTypeFloat) of the texture parameter
        // (cp_t_tcb_A [[texture(0)]]). MTLPixelFormatR32Uint is compatible with
        // the data type(s) (uint, ushort)." Slot 0 is a texture_buffer<float>
        // texel buffer receiving an R32Uint texel buffer - bindless pool slots
        // legally hold texel buffers of mixed formats (Metal aborts at dispatch; the
        // guest data is actually float bits in a R32_UINT-typed buffer). The
        // BufferTexture bind paths previously skipped MatchTextureType entirely
        // because a 2D dummy would itself assert the MTLTextureType; on mismatch we
        // bind a same-width bit-reinterpreted view of the SAME backing buffer
        // (TextureBuffer.GetReinterpretedView - e.g. R32Float view of an R32Uint
        // texel buffer), which passes validation AND reads the data as the guest's
        // float sampler expects. The 1-texel dummy is only a fallback when no
        // same-width view exists (Pipeline.DummyBufferFloat/Uint).
        private readonly MTLTexture MatchBufferTextureType(MTLTexture mtlTexture, TextureBuffer source, ulong mslIndex, Dictionary<uint, bool> expectedIsFloat)
        {
            if (expectedIsFloat != null &&
                expectedIsFloat.TryGetValue((uint)mslIndex, out bool isFloat))
            {
                bool intFormat = IsIntegerPixelFormat(mtlTexture.PixelFormat);
                if (isFloat && intFormat)
                {
                    MTLPixelFormat? viewFormat = GetFloatViewFormat(mtlTexture.PixelFormat);
                    if (source != null && viewFormat.HasValue)
                    {
                        MTLTexture floatView = source.GetReinterpretedView(viewFormat.Value);
                        if (floatView != IntPtr.Zero)
                        {
                            return floatView;
                        }
                    }

                    return _pipeline.DummyBufferFloat;
                }

                if (!isFloat && !intFormat)
                {
                    // Reverse direction: float-format texel buffer on an integer-declared slot.
                    MTLPixelFormat? viewFormat = GetIntegerViewFormat(mtlTexture.PixelFormat);
                    if (source != null && viewFormat.HasValue)
                    {
                        MTLTexture uintView = source.GetReinterpretedView(viewFormat.Value);
                        if (uintView != IntPtr.Zero)
                        {
                            return uintView;
                        }
                    }

                    return _pipeline.DummyBufferUint;
                }
            }

            return mtlTexture;
        }

        // Maps an integer pixel format to the same-width float-family format for the
        // reinterpreted view (R32Uint/R32Sint -> R32Float, R16Uint/R16Sint -> R16Float,
        // R8Uint/R8Sint -> R8Unorm, and the RG/RGBA variants). null when no same-width
        // float-family format exists.
        private static MTLPixelFormat? GetFloatViewFormat(MTLPixelFormat format)
        {
            return format switch
            {
                MTLPixelFormat.R8Uint or MTLPixelFormat.R8Sint => MTLPixelFormat.R8Unorm,
                MTLPixelFormat.R16Uint or MTLPixelFormat.R16Sint => MTLPixelFormat.R16Float,
                MTLPixelFormat.R32Uint or MTLPixelFormat.R32Sint => MTLPixelFormat.R32Float,
                MTLPixelFormat.RG8Uint or MTLPixelFormat.RG8Sint => MTLPixelFormat.RG8Unorm,
                MTLPixelFormat.RG16Uint or MTLPixelFormat.RG16Sint => MTLPixelFormat.RG16Float,
                MTLPixelFormat.RG32Uint or MTLPixelFormat.RG32Sint => MTLPixelFormat.RG32Float,
                MTLPixelFormat.RGBA8Uint or MTLPixelFormat.RGBA8Sint => MTLPixelFormat.RGBA8Unorm,
                MTLPixelFormat.RGBA16Uint or MTLPixelFormat.RGBA16Sint => MTLPixelFormat.RGBA16Float,
                MTLPixelFormat.RGBA32Uint or MTLPixelFormat.RGBA32Sint => MTLPixelFormat.RGBA32Float,
                _ => null,
            };
        }

        // Reverse of GetFloatViewFormat: float-family format to the same-width integer
        // format for a uint-declared slot (R32Float -> R32Uint, etc.).
        private static MTLPixelFormat? GetIntegerViewFormat(MTLPixelFormat format)
        {
            return format switch
            {
                MTLPixelFormat.R8Unorm => MTLPixelFormat.R8Uint,
                MTLPixelFormat.R16Float => MTLPixelFormat.R16Uint,
                MTLPixelFormat.R32Float => MTLPixelFormat.R32Uint,
                MTLPixelFormat.RG8Unorm => MTLPixelFormat.RG8Uint,
                MTLPixelFormat.RG16Float => MTLPixelFormat.RG16Uint,
                MTLPixelFormat.RG32Float => MTLPixelFormat.RG32Uint,
                MTLPixelFormat.RGBA8Unorm => MTLPixelFormat.RGBA8Uint,
                MTLPixelFormat.RGBA16Float => MTLPixelFormat.RGBA16Uint,
                MTLPixelFormat.RGBA32Float => MTLPixelFormat.RGBA32Uint,
                _ => null,
            };
        }

        // FIX: True when the pixel format is integer-only, i.e. Metal only lets
        // it be sampled with integer MSL element types (uint/ushort for Uint and
        // stencil formats, int/short for Sint formats). When such a format is
        // bound to a float-typed [[texture(N)]] slot, MatchTextureType must
        // substitute the float dummy - see the FIX above for the crash and
        // reasoning. Everything else (Unorm/Snorm/Float/depth/sRGB/packed/
        // compressed) is float-compatible and kept as-is.
        private static bool IsIntegerPixelFormat(MTLPixelFormat format)
        {
            return format is MTLPixelFormat.R8Uint or MTLPixelFormat.R8Sint
                or MTLPixelFormat.R16Uint or MTLPixelFormat.R16Sint
                or MTLPixelFormat.R32Uint or MTLPixelFormat.R32Sint
                or MTLPixelFormat.RG8Uint or MTLPixelFormat.RG8Sint
                or MTLPixelFormat.RG16Uint or MTLPixelFormat.RG16Sint
                or MTLPixelFormat.RG32Uint or MTLPixelFormat.RG32Sint
                or MTLPixelFormat.RGBA8Uint or MTLPixelFormat.RGBA8Sint
                or MTLPixelFormat.RGBA16Uint or MTLPixelFormat.RGBA16Sint
                or MTLPixelFormat.RGBA32Uint or MTLPixelFormat.RGBA32Sint
                or MTLPixelFormat.RGB10A2Uint
                or MTLPixelFormat.Stencil8 or MTLPixelFormat.X24Stencil8 or MTLPixelFormat.X32Stencil8;
        }

        private readonly (IntPtr nativePtr, int offset) AddressForBuffer(ref BufferRef buffer)
        {
            BufferRange? range = buffer.Range;
            Auto<DisposableBuffer> autoBuffer = buffer.Buffer;

            if (autoBuffer != null)
            {
                int offset = 0;
                MTLBuffer mtlBuffer;

                if (range.HasValue)
                {
                    offset = range.Value.Offset;
                    mtlBuffer = autoBuffer.Get(_pipeline.Cbs, offset, range.Value.Size, range.Value.Write).Value;
                }
                else
                {
                    mtlBuffer = autoBuffer.Get(_pipeline.Cbs).Value;
                }

                return (mtlBuffer.NativePtr, offset);
            }

            return (IntPtr.Zero, 0);
        }

        private readonly IntPtr AddressForTexture(ref TextureRef texture)
        {
            TextureBase storage = texture.Storage;

            if (storage != null)
            {
                if (storage is TextureBuffer textureBuffer)
                {
                    textureBuffer.RebuildStorage(false);
                }

                MTLTexture mtlTexture = storage.GetHandle();
                return mtlTexture.NativePtr;
            }

            return IntPtr.Zero;
        }

        private readonly IntPtr AddressForImage(ref ImageRef image)
        {
            Texture storage = image.Storage;

            if (storage != null)
            {
                // Use the identity handle: swizzle views cannot be shader-written
                // (see TextureBase.GetIdentityHandle) and image access ignores swizzle.
                MTLTexture mtlTexture = storage.GetIdentityHandle();
                return mtlTexture.NativePtr;
            }

            return IntPtr.Zero;
        }

        private readonly IntPtr AddressForImage(ref TextureRef image)
        {
            TextureBase storage = image.Storage;

            if (storage != null)
            {
                if (storage is TextureBuffer textureBuffer)
                {
                    textureBuffer.RebuildStorage(false);
                    return textureBuffer.GetHandle().NativePtr;
                }

                // Identity handle: swizzle views cannot be shader-written (see
                // TextureBase.GetIdentityHandle) and image access ignores swizzle.
                return storage.GetIdentityHandle().NativePtr;
            }

            return IntPtr.Zero;
        }

        private readonly IntPtr AddressForTextureBuffer(ref TextureBuffer bufferTexture)
        {
            if (bufferTexture != null)
            {
                bufferTexture.RebuildStorage(false);

                MTLTexture mtlTexture = bufferTexture.GetHandle();
                return mtlTexture.NativePtr;
            }

            return IntPtr.Zero;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void AddResource(IntPtr resourcePointer, MTLResourceUsage usage, MTLRenderStages stages, ref readonly RenderEncoderBindings bindings)
        {
            if (resourcePointer != IntPtr.Zero)
            {
                bindings.Resources.Add(new Resource(new MTLResource(resourcePointer), usage, stages));
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void AddResource(IntPtr resourcePointer, MTLResourceUsage usage, ref readonly ComputeEncoderBindings bindings)
        {
            if (resourcePointer != IntPtr.Zero)
            {
                bindings.Resources.Add(new Resource(new MTLResource(resourcePointer), usage, 0));
            }
        }

        private readonly void UpdateAndBind(Program program, uint setIndex, ref readonly RenderEncoderBindings bindings)
        {
            ResourceBindingSegment[] bindingSegments = program.BindingSegments[setIndex];

            if (bindingSegments.Length == 0)
            {
                return;
            }

            foreach (ResourceBindingSegment segment in bindingSegments)
            {
                int binding = segment.Binding;
                int count = segment.Count;

                switch (setIndex)
                {
                    case Constants.ConstantBuffersSetIndex:
                        for (int i = 0; i < count; i++)
                        {
                            int index = binding + i;

                            ref BufferRef buf = ref _currentState.UniformBufferRefs[index];
                            (IntPtr nativePtr, int offset) = AddressForBuffer(ref buf);
                            if (nativePtr == IntPtr.Zero)
                            {
                                BindZeroBuffer(bindings, program, segment.Stages, setIndex, index);
                                continue;
                            }

                            MTLBuffer mtlBuffer = new MTLBuffer(nativePtr);
                            MTLRenderStages renderStages = 0;

                            if ((segment.Stages & ResourceStages.Vertex) != 0)
                            {
                                if (program.BindingMap.Vertex.TryGetValue(((int)setIndex, index), out MslIndex mIdx) && mIdx.Buffer != 0)
                                {
                                    bindings.VertexBuffers.Add(new BufferResource(mtlBuffer, (ulong)offset, mIdx.Buffer));
                                }
                                renderStages |= MTLRenderStages.RenderStageVertex;
                            }

                            if ((segment.Stages & ResourceStages.Fragment) != 0)
                            {
                                if (program.BindingMap.Fragment.TryGetValue(((int)setIndex, index), out MslIndex mIdx) && mIdx.Buffer != 0)
                                {
                                    bindings.FragmentBuffers.Add(new BufferResource(mtlBuffer, (ulong)offset, mIdx.Buffer));
                                }
                                renderStages |= MTLRenderStages.RenderStageFragment;
                            }

                            AddResource(nativePtr, MTLResourceUsage.Read, renderStages, in bindings);
                        }
                        break;
                    case Constants.StorageBuffersSetIndex:
                        for (int i = 0; i < count; i++)
                        {
                            int index = binding + i;

                            ref BufferRef buf = ref _currentState.StorageBufferRefs[index];
                            (IntPtr nativePtr, int offset) = AddressForBuffer(ref buf);
                            if (nativePtr == IntPtr.Zero)
                            {
                                BindZeroBuffer(bindings, program, segment.Stages, setIndex, index);
                                continue;
                            }

                            MTLBuffer mtlBuffer = new MTLBuffer(nativePtr);
                            MTLRenderStages renderStages = 0;
                            MTLResourceUsage usage = MTLResourceUsage.Read | MTLResourceUsage.Write;

                            if ((segment.Stages & ResourceStages.Vertex) != 0)
                            {
                                if (program.BindingMap.Vertex.TryGetValue(((int)setIndex, index), out MslIndex mIdx) && mIdx.Buffer != 0)
                                {
                                    bindings.VertexBuffers.Add(new BufferResource(mtlBuffer, (ulong)offset, mIdx.Buffer));
                                }
                                renderStages |= MTLRenderStages.RenderStageVertex;
                            }

                            if ((segment.Stages & ResourceStages.Fragment) != 0)
                            {
                                if (program.BindingMap.Fragment.TryGetValue(((int)setIndex, index), out MslIndex mIdx) && mIdx.Buffer != 0)
                                {
                                    bindings.FragmentBuffers.Add(new BufferResource(mtlBuffer, (ulong)offset, mIdx.Buffer));
                                }
                                renderStages |= MTLRenderStages.RenderStageFragment;
                            }

                            AddResource(nativePtr, usage, renderStages, in bindings);
                        }
                        break;
                    case Constants.TexturesSetIndex:
                        if (!segment.IsArray)
                        {
                            for (int i = 0; i < count; i++)
                            {
                                int index = binding + i;

                                ref TextureRef tex = ref _currentState.TextureRefs[index];
                                IntPtr nativePtr = AddressForTexture(ref tex);
                                MslIndex vIdx = default;
                                MslIndex fIdx = default;
                                bool inVertex = (segment.Stages & ResourceStages.Vertex) != 0 &&
                                    program.BindingMap.Vertex.TryGetValue(((int)setIndex, index), out vIdx);
                                bool inFragment = (segment.Stages & ResourceStages.Fragment) != 0 &&
                                    program.BindingMap.Fragment.TryGetValue(((int)setIndex, index), out fIdx);

                                // Metal requires every sampler/texture the shader declares to be
                                // bound. Null guest bindings get the 1x1 dummy (same as compute).
                                MTLTexture mtlTexture = nativePtr != IntPtr.Zero
                                    ? new MTLTexture(nativePtr)
                                    : (segment.Type == ResourceType.BufferTexture ? _pipeline.DummyBufferFloat : _pipeline.DummyTexture);
                                MTLRenderStages renderStages = 0;

                                // Texel buffers need their own type-matched dummy (a 2D dummy
                                // would assert the MTLTextureType), see MatchBufferTextureType.
                                bool isBufferTexture = segment.Type == ResourceType.BufferTexture;

                                    if (inVertex)
                                    {
                                        MTLTexture matched = isBufferTexture
                                            ? MatchBufferTextureType(mtlTexture, tex.Storage as TextureBuffer, vIdx.Texture, program.VertexTextureIsFloat)
                                            : MatchTextureType(mtlTexture, vIdx.Texture, program.VertexTextureTypes, program.VertexTextureIsFloat);
                                        bindings.VertexTextures.Add(new TextureResource(matched, vIdx.Texture));
                                        renderStages |= MTLRenderStages.RenderStageVertex;
                                    }

                                    if (inFragment)
                                    {
                                        MTLTexture matched = isBufferTexture
                                            ? MatchBufferTextureType(mtlTexture, tex.Storage as TextureBuffer, fIdx.Texture, program.FragmentTextureIsFloat)
                                            : MatchTextureType(mtlTexture, fIdx.Texture, program.FragmentTextureTypes, program.FragmentTextureIsFloat);
                                        bindings.FragmentTextures.Add(new TextureResource(matched, fIdx.Texture));
                                        renderStages |= MTLRenderStages.RenderStageFragment;
                                    }

                                if (nativePtr != IntPtr.Zero)
                                {
                                    AddResource(nativePtr, MTLResourceUsage.Read, renderStages, in bindings);
                                }

                                // Combined image-samplers always need a sampler state. Texture-only
                                // (texelFetch) bindings leave Sampler unassigned in the MSL map.
                                bool needsSampler = segment.Type == ResourceType.TextureAndSampler;
                                if (needsSampler && (inVertex || inFragment))
                                {
                                    MTLSamplerState samplerState = tex.Sampler != null
                                        ? tex.Sampler.Get(_pipeline.Cbs).Value
                                        : _pipeline.DummySampler;

                                    if (inVertex)
                                    {
                                        bindings.VertexSamplers.Add(new SamplerResource(samplerState, vIdx.Sampler));
                                    }

                                    if (inFragment)
                                    {
                                        bindings.FragmentSamplers.Add(new SamplerResource(samplerState, fIdx.Sampler));
                                    }
                                }
                            }
                        }
                        else
                        {
                            TextureArray textureArray = _currentState.TextureArrayRefs[binding].Array;

                            if (segment.Type != ResourceType.BufferTexture)
                            {
                                TextureRef[] textures = textureArray.GetTextureRefs();

                                MslIndex vIdx = default;
                                MslIndex fIdx = default;
                                bool inVertex = (segment.Stages & ResourceStages.Vertex) != 0 &&
                                    program.BindingMap.Vertex.TryGetValue(((int)setIndex, segment.Binding), out vIdx);
                                bool inFragment = (segment.Stages & ResourceStages.Fragment) != 0 &&
                                    program.BindingMap.Fragment.TryGetValue(((int)setIndex, segment.Binding), out fIdx);

                                for (int i = 0; i < textures.Length; i++)
                                {
                                    TextureRef tex = textures[i];
                                    IntPtr nativePtr = AddressForTexture(ref tex);

                                    MTLTexture mtlTexture = nativePtr != IntPtr.Zero
                                        ? new MTLTexture(nativePtr)
                                        : _pipeline.DummyTexture;
                                    MTLRenderStages renderStages = 0;

                                    if (inVertex)
                                    {
                                        MTLTexture matched = MatchTextureType(mtlTexture, vIdx.Texture + (ulong)i, program.VertexTextureTypes, program.VertexTextureIsFloat);
                                        bindings.VertexTextures.Add(new TextureResource(matched, vIdx.Texture + (ulong)i));
                                        renderStages |= MTLRenderStages.RenderStageVertex;
                                    }

                                    if (inFragment)
                                    {
                                        MTLTexture matched = MatchTextureType(mtlTexture, fIdx.Texture + (ulong)i, program.FragmentTextureTypes, program.FragmentTextureIsFloat);
                                        bindings.FragmentTextures.Add(new TextureResource(matched, fIdx.Texture + (ulong)i));
                                        renderStages |= MTLRenderStages.RenderStageFragment;
                                    }

                                    if (nativePtr != IntPtr.Zero)
                                    {
                                        AddResource(nativePtr, MTLResourceUsage.Read, renderStages, in bindings);
                                    }

                                    // Per-element sampler indices — previously all array elements
                                    // were incorrectly written to mIdx.Sampler (base only).
                                    if (segment.Type == ResourceType.TextureAndSampler && (inVertex || inFragment))
                                    {
                                        MTLSamplerState samplerState = tex.Sampler != null
                                            ? tex.Sampler.Get(_pipeline.Cbs).Value
                                            : _pipeline.DummySampler;

                                        if (inVertex)
                                        {
                                            bindings.VertexSamplers.Add(new SamplerResource(samplerState, vIdx.Sampler + (ulong)i));
                                        }

                                        if (inFragment)
                                        {
                                            bindings.FragmentSamplers.Add(new SamplerResource(samplerState, fIdx.Sampler + (ulong)i));
                                        }
                                    }
                                }
                            }
                            else
                            {
                                TextureBuffer[] bufferTextures = textureArray.GetBufferTextureRefs();

                                MslIndex vIdx = default;
                                MslIndex fIdx = default;
                                bool inVertex = (segment.Stages & ResourceStages.Vertex) != 0 &&
                                    program.BindingMap.Vertex.TryGetValue(((int)setIndex, segment.Binding), out vIdx);
                                bool inFragment = (segment.Stages & ResourceStages.Fragment) != 0 &&
                                    program.BindingMap.Fragment.TryGetValue(((int)setIndex, segment.Binding), out fIdx);

                                for (int i = 0; i < bufferTextures.Length; i++)
                                {
                                    TextureBuffer bufferTexture = bufferTextures[i];
                                    IntPtr nativePtr = AddressForTextureBuffer(ref bufferTexture);

                                    MTLTexture mtlTexture = nativePtr != IntPtr.Zero
                                        ? new MTLTexture(nativePtr)
                                        : _pipeline.DummyBufferFloat;
                                    MTLRenderStages renderStages = 0;

                                    if (inVertex)
                                    {
                                        bindings.VertexTextures.Add(new TextureResource(MatchBufferTextureType(mtlTexture, bufferTexture, vIdx.Texture + (ulong)i, program.VertexTextureIsFloat), vIdx.Texture + (ulong)i));
                                        renderStages |= MTLRenderStages.RenderStageVertex;
                                    }

                                    if (inFragment)
                                    {
                                        bindings.FragmentTextures.Add(new TextureResource(MatchBufferTextureType(mtlTexture, bufferTexture, fIdx.Texture + (ulong)i, program.FragmentTextureIsFloat), fIdx.Texture + (ulong)i));
                                        renderStages |= MTLRenderStages.RenderStageFragment;
                                    }

                                    if (nativePtr != IntPtr.Zero)
                                    {
                                        AddResource(nativePtr, MTLResourceUsage.Read, renderStages, in bindings);
                                    }
                                }
                            }
                        }
                        break;
                    case Constants.ImagesSetIndex:
                        if (!segment.IsArray)
                        {
                            for (int i = 0; i < count; i++)
                            {
                                int index = binding + i;

                                ref ImageRef img = ref _currentState.ImageRefs[index];
                                IntPtr nativePtr = AddressForImage(ref img);
                                if (nativePtr == IntPtr.Zero) continue;

                                MTLTexture mtlTexture = new MTLTexture(nativePtr);
                                MTLRenderStages renderStages = 0;
                                MTLResourceUsage usage = MTLResourceUsage.Read | MTLResourceUsage.Write;

                                if ((segment.Stages & ResourceStages.Vertex) != 0)
                                {
                                    if (program.BindingMap.Vertex.TryGetValue(((int)setIndex, index), out MslIndex mIdx))
                                    {
                                        bindings.VertexTextures.Add(new TextureResource(mtlTexture, mIdx.Texture));
                                    }
                                    renderStages |= MTLRenderStages.RenderStageVertex;
                                }

                                if ((segment.Stages & ResourceStages.Fragment) != 0)
                                {
                                    if (program.BindingMap.Fragment.TryGetValue(((int)setIndex, index), out MslIndex mIdx))
                                    {
                                        bindings.FragmentTextures.Add(new TextureResource(mtlTexture, mIdx.Texture));
                                    }
                                    renderStages |= MTLRenderStages.RenderStageFragment;
                                }

                                AddResource(nativePtr, usage, renderStages, in bindings);
                            }
                        }
                        else
                        {
                            ImageArray imageArray = _currentState.ImageArrayRefs[binding].Array;

                            if (segment.Type != ResourceType.BufferImage)
                            {
                                TextureRef[] images = imageArray.GetTextureRefs();

                                for (int i = 0; i < images.Length; i++)
                                {
                                    TextureRef img = images[i];
                                    IntPtr nativePtr = AddressForImage(ref img);
                                    if (nativePtr == IntPtr.Zero) continue;

                                    MTLTexture mtlTexture = new MTLTexture(nativePtr);
                                    MTLRenderStages renderStages = 0;
                                    MTLResourceUsage usage = MTLResourceUsage.Read | MTLResourceUsage.Write;

                                    if ((segment.Stages & ResourceStages.Vertex) != 0)
                                    {
                                        if (program.BindingMap.Vertex.TryGetValue(((int)setIndex, segment.Binding), out MslIndex mIdx))
                                        {
                                            bindings.VertexTextures.Add(new TextureResource(mtlTexture, mIdx.Texture + (ulong)i));
                                        }
                                        renderStages |= MTLRenderStages.RenderStageVertex;
                                    }

                                    if ((segment.Stages & ResourceStages.Fragment) != 0)
                                    {
                                        if (program.BindingMap.Fragment.TryGetValue(((int)setIndex, segment.Binding), out MslIndex mIdx))
                                        {
                                            bindings.FragmentTextures.Add(new TextureResource(mtlTexture, mIdx.Texture + (ulong)i));
                                        }
                                        renderStages |= MTLRenderStages.RenderStageFragment;
                                    }

                                    AddResource(nativePtr, usage, renderStages, in bindings);
                                }
                            }
                            else
                            {
                                TextureBuffer[] bufferImages = imageArray.GetBufferTextureRefs();

                                for (int i = 0; i < bufferImages.Length; i++)
                                {
                                    TextureBuffer bufferImage = bufferImages[i];
                                    IntPtr nativePtr = AddressForTextureBuffer(ref bufferImage);
                                    if (nativePtr == IntPtr.Zero) continue;

                                    MTLTexture mtlTexture = new MTLTexture(nativePtr);
                                    MTLRenderStages renderStages = 0;
                                    MTLResourceUsage usage = MTLResourceUsage.Read | MTLResourceUsage.Write;

                                    if ((segment.Stages & ResourceStages.Vertex) != 0)
                                    {
                                        if (program.BindingMap.Vertex.TryGetValue(((int)setIndex, segment.Binding), out MslIndex mIdx))
                                        {
                                            bindings.VertexTextures.Add(new TextureResource(mtlTexture, mIdx.Texture + (ulong)i));
                                        }
                                        renderStages |= MTLRenderStages.RenderStageVertex;
                                    }

                                    if ((segment.Stages & ResourceStages.Fragment) != 0)
                                    {
                                        if (program.BindingMap.Fragment.TryGetValue(((int)setIndex, segment.Binding), out MslIndex mIdx))
                                        {
                                            bindings.FragmentTextures.Add(new TextureResource(mtlTexture, mIdx.Texture + (ulong)i));
                                        }
                                        renderStages |= MTLRenderStages.RenderStageFragment;
                                    }

                                    AddResource(nativePtr, usage, renderStages, in bindings);
                                }
                            }
                        }
                        break;
                }
            }
        }

        private readonly void UpdateAndBind(Program program, uint setIndex, ref readonly ComputeEncoderBindings bindings)
        {
            ResourceBindingSegment[] bindingSegments = program.BindingSegments[setIndex];

            if (bindingSegments.Length == 0)
            {
                return;
            }

            foreach (ResourceBindingSegment segment in bindingSegments)
            {
                int binding = segment.Binding;
                int count = segment.Count;

                switch (setIndex)
                {
                    case Constants.ConstantBuffersSetIndex:
                        for (int i = 0; i < count; i++)
                        {
                            int index = binding + i;

                            ref BufferRef buf = ref _currentState.UniformBufferRefs[index];
                            (IntPtr nativePtr, int offset) = AddressForBuffer(ref buf);
                            if (nativePtr == IntPtr.Zero)
                            {
                                BindZeroBuffer(bindings, program, setIndex, index);
                                continue;
                            }

                            MTLBuffer mtlBuffer = new MTLBuffer(nativePtr);
                            if (program.BindingMap.Compute.TryGetValue(((int)setIndex, index), out MslIndex mIdx))
                            {
                                bindings.Buffers.Add(new BufferResource(mtlBuffer, (ulong)offset, mIdx.Buffer));
                            }
                            AddResource(nativePtr, MTLResourceUsage.Read, in bindings);
                        }
                        break;
                    case Constants.StorageBuffersSetIndex:
                        for (int i = 0; i < count; i++)
                        {
                            int index = binding + i;

                            ref BufferRef buf = ref _currentState.StorageBufferRefs[index];
                            (IntPtr nativePtr, int offset) = AddressForBuffer(ref buf);
                            if (nativePtr == IntPtr.Zero)
                            {
                                BindZeroBuffer(bindings, program, setIndex, index);
                                continue;
                            }

                            MTLBuffer mtlBuffer = new MTLBuffer(nativePtr);
                            if (program.BindingMap.Compute.TryGetValue(((int)setIndex, index), out MslIndex mIdx))
                            {
                                bindings.Buffers.Add(new BufferResource(mtlBuffer, (ulong)offset, mIdx.Buffer));
                            }
                            AddResource(nativePtr, MTLResourceUsage.Read | MTLResourceUsage.Write, in bindings);
                        }
                        break;
                    case Constants.TexturesSetIndex:
                        if (!segment.IsArray)
                        {
                            for (int i = 0; i < count; i++)
                            {
                                int index = binding + i;

                                ref TextureRef tex = ref _currentState.TextureRefs[index];
                                IntPtr nativePtr = AddressForTexture(ref tex);
                                bool inMap = program.BindingMap.Compute.TryGetValue(((int)setIndex, index), out MslIndex mIdx);

                                // Texel buffers need their own type-matched dummy (a 2D dummy
                                // would assert the MTLTextureType), see MatchBufferTextureType.
                                bool isBufferTexture = segment.Type == ResourceType.BufferTexture;

                                if (nativePtr != IntPtr.Zero)
                                {
                                    MTLTexture mtlTexture = new MTLTexture(nativePtr);
                                    if (inMap)
                                    {
                                        MTLTexture matched = isBufferTexture
                                            ? MatchBufferTextureType(mtlTexture, tex.Storage as TextureBuffer, mIdx.Texture, program.ComputeTextureIsFloat)
                                            : MatchTextureType(mtlTexture, mIdx.Texture, program.ComputeTextureTypes, program.ComputeTextureIsFloat);
                                        bindings.Textures.Add(new TextureResource(matched, mIdx.Texture));
                                    }
                                    AddResource(nativePtr, MTLResourceUsage.Read, in bindings);

                                    if (inMap && segment.Type == ResourceType.TextureAndSampler)
                                    {
                                        MTLSamplerState samplerState = tex.Sampler != null
                                            ? tex.Sampler.Get(_pipeline.Cbs).Value
                                            : _pipeline.DummySampler;
                                        bindings.Samplers.Add(new SamplerResource(samplerState, mIdx.Sampler));
                                    }
                                }
                                else if (inMap)
                                {
                                    MTLTexture matched = isBufferTexture
                                        ? MatchBufferTextureType(_pipeline.DummyBufferFloat, null, mIdx.Texture, program.ComputeTextureIsFloat)
                                        : MatchTextureType(_pipeline.DummyTexture, mIdx.Texture, program.ComputeTextureTypes, program.ComputeTextureIsFloat);
                                    bindings.Textures.Add(new TextureResource(matched, mIdx.Texture));
                                    if (segment.Type == ResourceType.TextureAndSampler)
                                    {
                                        bindings.Samplers.Add(new SamplerResource(_pipeline.DummySampler, mIdx.Sampler));
                                    }
                                }
                            }
                        }
                        else
                        {
                            TextureArray textureArray = _currentState.TextureArrayRefs[binding].Array;

                            if (segment.Type != ResourceType.BufferTexture)
                            {
                                TextureRef[] textures = textureArray.GetTextureRefs();
                                Auto<DisposableSampler>[] samplers = new Auto<DisposableSampler>[textures.Length];

                                bool inMap = program.BindingMap.Compute.TryGetValue(((int)setIndex, segment.Binding), out MslIndex mIdx);

                                for (int i = 0; i < textures.Length; i++)
                                {
                                    TextureRef tex = textures[i];
                                    IntPtr nativePtr = AddressForTexture(ref tex);

                                    samplers[i] = tex.Sampler;

                                    if (nativePtr != IntPtr.Zero)
                                    {
                                        MTLTexture mtlTexture = new MTLTexture(nativePtr);
                                        if (inMap)
                                        {
                                            MTLTexture matched = MatchTextureType(mtlTexture, mIdx.Texture + (ulong)i, program.ComputeTextureTypes, program.ComputeTextureIsFloat);
                                            bindings.Textures.Add(new TextureResource(matched, mIdx.Texture + (ulong)i));
                                        }
                                        AddResource(nativePtr, MTLResourceUsage.Read, in bindings);
                                    }
                                    else if (inMap)
                                    {
                                        MTLTexture matched = MatchTextureType(_pipeline.DummyTexture, mIdx.Texture + (ulong)i, program.ComputeTextureTypes, program.ComputeTextureIsFloat);
                                        bindings.Textures.Add(new TextureResource(matched, mIdx.Texture + (ulong)i));
                                    }
                                }

                                if (inMap)
                                {
                                    // Bind each array element to mIdx.Sampler + i (not all to base).
                                    for (int i = 0; i < samplers.Length; i++)
                                    {
                                        MTLSamplerState samplerState = samplers[i] != null
                                            ? samplers[i].Get(_pipeline.Cbs).Value
                                            : _pipeline.DummySampler;
                                        bindings.Samplers.Add(new SamplerResource(samplerState, mIdx.Sampler + (ulong)i));
                                    }
                                }
                            }
                            else
                            {
                                TextureBuffer[] bufferTextures = textureArray.GetBufferTextureRefs();

                                bool inMap = program.BindingMap.Compute.TryGetValue(((int)setIndex, segment.Binding), out MslIndex mIdx);

                                for (int i = 0; i < bufferTextures.Length; i++)
                                {
                                    TextureBuffer bufferTexture = bufferTextures[i];
                                    IntPtr nativePtr = AddressForTextureBuffer(ref bufferTexture);

                                    if (nativePtr != IntPtr.Zero)
                                    {
                                        MTLTexture mtlTexture = new MTLTexture(nativePtr);
                                        if (inMap)
                                        {
                                            bindings.Textures.Add(new TextureResource(MatchBufferTextureType(mtlTexture, bufferTexture, mIdx.Texture + (ulong)i, program.ComputeTextureIsFloat), mIdx.Texture + (ulong)i));
                                        }
                                        AddResource(nativePtr, MTLResourceUsage.Read, in bindings);
                                    }
                                    else if (inMap)
                                    {
                                        bindings.Textures.Add(new TextureResource(MatchBufferTextureType(_pipeline.DummyBufferFloat, null, mIdx.Texture + (ulong)i, program.ComputeTextureIsFloat), mIdx.Texture + (ulong)i));
                                    }
                                }
                            }
                        }
                        break;
                    case Constants.ImagesSetIndex:
                        if (!segment.IsArray)
                        {
                            for (int i = 0; i < count; i++)
                            {
                                int index = binding + i;

                                ref ImageRef img = ref _currentState.ImageRefs[index];
                                IntPtr nativePtr = AddressForImage(ref img);
                                bool inMap = program.BindingMap.Compute.TryGetValue(((int)setIndex, index), out MslIndex mIdx);

                                if (nativePtr != IntPtr.Zero)
                                {
                                    MTLTexture mtlTexture = new MTLTexture(nativePtr);
                                    if (inMap)
                                    {
                                        bindings.Textures.Add(new TextureResource(mtlTexture, mIdx.Texture));
                                    }
                                    AddResource(nativePtr, MTLResourceUsage.Read | MTLResourceUsage.Write, in bindings);
                                }
                                else if (inMap)
                                {
                                    bindings.Textures.Add(new TextureResource(_pipeline.DummyTexture, mIdx.Texture));
                                }
                            }
                        }
                        else
                        {
                            ImageArray imageArray = _currentState.ImageArrayRefs[binding].Array;

                            if (segment.Type != ResourceType.BufferImage)
                            {
                                TextureRef[] images = imageArray.GetTextureRefs();

                                bool inMap = program.BindingMap.Compute.TryGetValue(((int)setIndex, segment.Binding), out MslIndex mIdx);

                                for (int i = 0; i < images.Length; i++)
                                {
                                    TextureRef img = images[i];
                                    IntPtr nativePtr = AddressForImage(ref img);

                                    if (nativePtr != IntPtr.Zero)
                                    {
                                        MTLTexture mtlTexture = new MTLTexture(nativePtr);
                                        if (inMap)
                                        {
                                            bindings.Textures.Add(new TextureResource(mtlTexture, mIdx.Texture + (ulong)i));
                                        }
                                        AddResource(nativePtr, MTLResourceUsage.Read | MTLResourceUsage.Write, in bindings);
                                    }
                                    else if (inMap)
                                    {
                                        bindings.Textures.Add(new TextureResource(_pipeline.DummyTexture, mIdx.Texture + (ulong)i));
                                    }
                                }
                            }
                            else
                            {
                                TextureBuffer[] bufferImages = imageArray.GetBufferTextureRefs();

                                bool inMap = program.BindingMap.Compute.TryGetValue(((int)setIndex, segment.Binding), out MslIndex mIdx);

                                for (int i = 0; i < bufferImages.Length; i++)
                                {
                                    TextureBuffer bufferImage = bufferImages[i];
                                    IntPtr nativePtr = AddressForTextureBuffer(ref bufferImage);

                                    if (nativePtr != IntPtr.Zero)
                                    {
                                        MTLTexture mtlTexture = new MTLTexture(nativePtr);
                                        if (inMap)
                                        {
                                            bindings.Textures.Add(new TextureResource(mtlTexture, mIdx.Texture + (ulong)i));
                                        }
                                        AddResource(nativePtr, MTLResourceUsage.Read | MTLResourceUsage.Write, in bindings);
                                    }
                                    else if (inMap)
                                    {
                                        bindings.Textures.Add(new TextureResource(_pipeline.DummyTexture, mIdx.Texture + (ulong)i));
                                    }
                                }
                            }
                        }
                        break;
                }
            }
        }

        private readonly void SetCullMode(MTLRenderCommandEncoder renderCommandEncoder)
        {
            renderCommandEncoder.SetCullMode(_currentState.CullMode);
        }

        private readonly void SetFrontFace(MTLRenderCommandEncoder renderCommandEncoder)
        {
            renderCommandEncoder.SetFrontFacingWinding(_currentState.Winding);
        }

        private readonly void SetStencilRefValue(MTLRenderCommandEncoder renderCommandEncoder)
        {
            renderCommandEncoder.SetStencilReferenceValues((uint)_currentState.FrontRefValue, (uint)_currentState.BackRefValue);
        }
    }
}
