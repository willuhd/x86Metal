using Ryujinx.Common.Logging;
using Ryujinx.Graphics.GAL;
using SharpMetal.Foundation;
using SharpMetal.Metal;
using System;
using System.Runtime.Versioning;

namespace Ryujinx.Graphics.Metal
{
    [SupportedOSPlatform("macos")]
    struct PipelineState
    {
        public PipelineUid Internal;

        public uint StagesCount
        {
            readonly get => (byte)((Internal.Id0 >> 0) & 0xFF);
            set => Internal.Id0 = (Internal.Id0 & 0xFFFFFFFFFFFFFF00) | ((ulong)value << 0);
        }

        public uint VertexAttributeDescriptionsCount
        {
            readonly get => (byte)((Internal.Id0 >> 8) & 0xFF);
            set => Internal.Id0 = (Internal.Id0 & 0xFFFFFFFFFFFF00FF) | ((ulong)value << 8);
        }

        public uint VertexBindingDescriptionsCount
        {
            readonly get => (byte)((Internal.Id0 >> 16) & 0xFF);
            set => Internal.Id0 = (Internal.Id0 & 0xFFFFFFFFFF00FFFF) | ((ulong)value << 16);
        }

        public uint ColorBlendAttachmentStateCount
        {
            readonly get => (byte)((Internal.Id0 >> 24) & 0xFF);
            set => Internal.Id0 = (Internal.Id0 & 0xFFFFFFFF00FFFFFF) | ((ulong)value << 24);
        }

        public MTLLogicOperation LogicOp
        {
            readonly get => (MTLLogicOperation)((Internal.Id0 >> 32) & 0xF);
            set => Internal.Id0 = (Internal.Id0 & 0xFFFFFFF0FFFFFFFF) | ((ulong)value << 32);
        }

        public bool PrimitiveRestartEnable
        {
            readonly get => ((Internal.Id0 >> 36) & 0x1) != 0UL;
            set => Internal.Id0 = (Internal.Id0 & 0xFFFFFFEFFFFFFFFF) | ((value ? 1UL : 0UL) << 36);
        }

        public bool RasterizerDiscardEnable
        {
            readonly get => ((Internal.Id0 >> 37) & 0x1) != 0UL;
            set => Internal.Id0 = (Internal.Id0 & 0xFFFFFFDFFFFFFFFF) | ((value ? 1UL : 0UL) << 37);
        }

        public bool LogicOpEnable
        {
            readonly get => ((Internal.Id0 >> 38) & 0x1) != 0UL;
            set => Internal.Id0 = (Internal.Id0 & 0xFFFFFFBFFFFFFFFF) | ((value ? 1UL : 0UL) << 38);
        }

        public bool AlphaToCoverageEnable
        {
            readonly get => ((Internal.Id0 >> 40) & 0x1) != 0UL;
            set => Internal.Id0 = (Internal.Id0 & 0xFFFFFEFFFFFFFFFF) | ((value ? 1UL : 0UL) << 40);
        }

        public bool AlphaToOneEnable
        {
            readonly get => ((Internal.Id0 >> 41) & 0x1) != 0UL;
            set => Internal.Id0 = (Internal.Id0 & 0xFFFFFDFFFFFFFFFF) | ((value ? 1UL : 0UL) << 41);
        }

        public MTLPixelFormat DepthStencilFormat
        {
            readonly get => (MTLPixelFormat)(Internal.Id0 >> 48);
            set => Internal.Id0 = (Internal.Id0 & 0x0000FFFFFFFFFFFF) | ((ulong)value << 48);
        }

        public uint PatchControlPoints
        {
            readonly get => (uint)((Internal.Id1 >> 0) & 0xFFFFFFFF);
            set => Internal.Id1 = (Internal.Id1 & 0xFFFFFFFF00000000) | ((ulong)value << 0);
        }

        public uint SamplesCount
        {
            readonly get => (uint)((Internal.Id1 >> 32) & 0xFFFFFFFF);
            set => Internal.Id1 = (Internal.Id1 & 0xFFFFFFFF) | ((ulong)value << 32);
        }

        private readonly void BuildColorAttachment(MTLRenderPipelineColorAttachmentDescriptor descriptor, ColorBlendStateUid blendState)
        {
            descriptor.PixelFormat = blendState.PixelFormat;
            descriptor.IsBlendingEnabled = blendState.Enable;
            descriptor.AlphaBlendOperation = blendState.AlphaBlendOperation;
            descriptor.RgbBlendOperation = blendState.RgbBlendOperation;
            descriptor.SourceAlphaBlendFactor = blendState.SourceAlphaBlendFactor;
            descriptor.DestinationAlphaBlendFactor = blendState.DestinationAlphaBlendFactor;
            descriptor.SourceRGBBlendFactor = blendState.SourceRGBBlendFactor;
            descriptor.DestinationRGBBlendFactor = blendState.DestinationRGBBlendFactor;
            descriptor.WriteMask = blendState.WriteMask;
        }

        private readonly MTLVertexDescriptor BuildVertexDescriptor()
        {
            MTLVertexDescriptor vertexDescriptor = new();

            for (int i = 0; i < VertexAttributeDescriptionsCount; i++)
            {
                VertexInputAttributeUid uid = Internal.VertexAttributes[i];

                MTLVertexAttributeDescriptor attrib = vertexDescriptor.Attributes.Object((ulong)i);
                attrib.Format = uid.Format;
                attrib.Offset = uid.Offset;
                attrib.BufferIndex = uid.BufferIndex;
            }

            for (int i = 0; i < VertexBindingDescriptionsCount; i++)
            {
                VertexInputLayoutUid uid = Internal.VertexBindings[i];

                MTLVertexBufferLayoutDescriptor layout = vertexDescriptor.Layouts.Object((ulong)i);

                layout.StepFunction = uid.StepFunction;
                layout.StepRate = uid.StepRate;
                layout.Stride = uid.Stride;
            }

            return vertexDescriptor;
        }

        private MTLRenderPipelineDescriptor CreateRenderDescriptor(Program program)
        {
            MTLRenderPipelineDescriptor renderPipelineDescriptor = new();

            for (int i = 0; i < Constants.MaxColorAttachments; i++)
            {
                ColorBlendStateUid blendState = Internal.ColorBlendState[i];

                if (blendState.PixelFormat != MTLPixelFormat.Invalid)
                {
                    MTLRenderPipelineColorAttachmentDescriptor pipelineAttachment = renderPipelineDescriptor.ColorAttachments.Object((ulong)i);

                    BuildColorAttachment(pipelineAttachment, blendState);
                }
            }

            MTLPixelFormat dsFormat = DepthStencilFormat;
            if (dsFormat != MTLPixelFormat.Invalid)
            {
                switch (dsFormat)
                {
                    // Depth Only Attachment
                    case MTLPixelFormat.Depth16Unorm:
                    case MTLPixelFormat.Depth32Float:
                        renderPipelineDescriptor.DepthAttachmentPixelFormat = dsFormat;
                        break;

                    // Stencil Only Attachment
                    case MTLPixelFormat.Stencil8:
                        renderPipelineDescriptor.StencilAttachmentPixelFormat = dsFormat;
                        break;

                    // Combined Attachment
                    case MTLPixelFormat.Depth24UnormStencil8:
                    case MTLPixelFormat.Depth32FloatStencil8:
                        renderPipelineDescriptor.DepthAttachmentPixelFormat = dsFormat;
                        renderPipelineDescriptor.StencilAttachmentPixelFormat = dsFormat;
                        break;
                    default:
                        Logger.Error?.PrintMsg(LogClass.Gpu, $"Unsupported Depth/Stencil Format: {dsFormat}!");
                        break;
                }
            }

            renderPipelineDescriptor.LogicOperationEnabled = LogicOpEnable;
            renderPipelineDescriptor.LogicOperation = LogicOp;
            renderPipelineDescriptor.IsAlphaToCoverageEnabled = AlphaToCoverageEnable;
            renderPipelineDescriptor.IsAlphaToOneEnabled = AlphaToOneEnable;
            renderPipelineDescriptor.IsRasterizationEnabled = !RasterizerDiscardEnable;
            renderPipelineDescriptor.SampleCount = Math.Max(1, SamplesCount);

            MTLVertexDescriptor vertexDescriptor = BuildVertexDescriptor();
            renderPipelineDescriptor.VertexDescriptor = vertexDescriptor;

            renderPipelineDescriptor.VertexFunction = program.VertexFunction;

            if (program.FragmentFunction.NativePtr != 0)
            {
                renderPipelineDescriptor.FragmentFunction = program.FragmentFunction;
            }

            return renderPipelineDescriptor;
        }

        public MTLRenderPipelineState CreateRenderPipeline(MTLDevice device, Program program)
        {
            if (program.TryGetGraphicsPipeline(ref Internal, out MTLRenderPipelineState pipelineState))
            {
                return pipelineState;
            }

            using MTLRenderPipelineDescriptor descriptor = CreateRenderDescriptor(program);

            NSError error = new(IntPtr.Zero);
            pipelineState = device.NewRenderPipelineState(descriptor, ref error);
            if (error != IntPtr.Zero)
            {
                Logger.Error?.PrintMsg(LogClass.Gpu, $"Failed to create Render Pipeline State: {StringHelper.String(error.LocalizedDescription)}");
            }

            program.AddGraphicsPipeline(ref Internal, pipelineState);

            return pipelineState;
        }

        public static MTLComputePipelineDescriptor CreateComputeDescriptor(Program program)
        {
            ComputeSize localSize = program.ComputeLocalSize;

            uint maxThreads = (uint)(localSize.X * localSize.Y * localSize.Z);

            if (maxThreads == 0)
            {
                Logger.Warning?.Print(LogClass.Gpu, "Compute shader has zero local thread size, defaulting to (1,1,1).");
                localSize = new ComputeSize(1, 1, 1);
                maxThreads = 1;
            }

            MTLComputePipelineDescriptor descriptor = new()
            {
                ComputeFunction = program.ComputeFunction,
                MaxTotalThreadsPerThreadgroup = maxThreads,
                ThreadGroupSizeIsMultipleOfThreadExecutionWidth = true,
            };

            return descriptor;
        }

        public static MTLComputePipelineState CreateComputePipeline(MTLDevice device, Program program)
        {
            if (program.TryGetComputePipeline(out MTLComputePipelineState pipelineState))
            {
                return pipelineState;
            }

            using MTLComputePipelineDescriptor descriptor = CreateComputeDescriptor(program);

            NSError error = new(IntPtr.Zero);
            pipelineState = device.NewComputePipelineState(descriptor, MTLPipelineOption.None, 0, ref error);
            if (error != IntPtr.Zero)
            {
                Logger.Error?.PrintMsg(LogClass.Gpu, $"Failed to create Compute Pipeline State: {StringHelper.String(error.LocalizedDescription)}");
            }

            program.AddComputePipeline(pipelineState);

            return pipelineState;
        }

        public void Initialize()
        {
            SamplesCount = 1;

            Internal.ResetColorState();
        }
    }
}