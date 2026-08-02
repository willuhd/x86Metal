using Ryujinx.Common.Configuration;
using Ryujinx.Graphics.GAL;
using Ryujinx.Graphics.Shader;
using Ryujinx.Graphics.Shader.Translation;
using SharpMetal.Metal;
using SharpMetal.QuartzCore;
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Ryujinx.Graphics.Metal
{
    [SupportedOSPlatform("macos")]
    public sealed class MetalRenderer : IRenderer
    {
        // System frameworks (CoreFoundation, Foundation) are not in the dyld shared cache on
        // modern macOS, so .NET's DllImport can't resolve the bare library name. Map them to the
        // real framework paths.
        static MetalRenderer()
        {
            NativeLibrary.SetDllImportResolver(typeof(MetalRenderer).Assembly, ResolveSystemFramework);
        }

        private static IntPtr ResolveSystemFramework(string name, Assembly assembly, DllImportSearchPath? searchPath)
        {
            if (name is "CoreFoundation" or "Foundation" or "Security" or "CoreGraphics")
            {
                string path = $"/System/Library/Frameworks/{name}.framework/{name}";
                if (File.Exists(path))
                {
                    return NativeLibrary.Load(path);
                }
            }

            return IntPtr.Zero;
        }

        public const int TotalSets = 4;

        private readonly MTLDevice _device;
        private readonly MTLCommandQueue _queue;
        private readonly Func<CAMetalLayer> _getMetalLayer;

        private Pipeline _pipeline;
        private Window _window;
        
        public uint ProgramCount { get; set; }

#pragma warning disable CS0067 // The event is never used
        public event EventHandler<ScreenCaptureImageInfo> ScreenCaptured;
#pragma warning restore CS0067
        
        public bool PreferThreading => true;
        public IPipeline Pipeline => _pipeline;
        public IWindow Window => _window;

        internal MTLCommandQueue BackgroundQueue { get; private set; }
        internal HelperShader HelperShader { get; private set; }
        internal BufferManager BufferManager { get; private set; }
        internal CommandBufferPool CommandBufferPool { get; private set; }
        internal BackgroundResources BackgroundResources { get; private set; }
        internal Action<Action> InterruptAction { get; private set; }
        internal SyncManager SyncManager { get; private set; }

        internal HashSet<Program> Programs { get; }
        internal HashSet<SamplerHolder> Samplers { get; }

        public MetalRenderer(Func<CAMetalLayer> metalLayer)
        {
            _device = MTLDevice.CreateSystemDefaultDevice();
            Programs = [];
            Samplers = [];

            // Ideally Tier 2 (needed for large argument buffers). Intel Iris on x64 macOS only
            // exposes Tier 1, so we no longer hard-fail — the backend may still work for the
            // common cases. Log a warning instead of throwing.
            if (_device.ArgumentBuffersSupport != MTLArgumentBuffersTier.Tier2)
            {
                Console.WriteLine($"Warning: Metal device reports {_device.ArgumentBuffersSupport} argument buffers; Tier 2 expected. Rendering may be incomplete.");
            }

            _queue = _device.NewCommandQueue(CommandBufferPool.MaxCommandBuffers + 1);
            BackgroundQueue = _device.NewCommandQueue(CommandBufferPool.MaxCommandBuffers);

            _getMetalLayer = metalLayer;
        }

        public void Initialize(GraphicsDebugLevel logLevel)
        {
            CAMetalLayer layer = _getMetalLayer();
            layer.Device = _device;
            layer.FramebufferOnly = false;

            CommandBufferPool = new CommandBufferPool(_queue);
            _window = new Window(this, layer);
            _pipeline = new Pipeline(_device, this);
            BufferManager = new BufferManager(_device, this, _pipeline);

            _pipeline.InitEncoderStateManager(BufferManager);

            BackgroundResources = new BackgroundResources(this);
            HelperShader = new HelperShader(_device, this, _pipeline);
            SyncManager = new SyncManager(this);
        }

        public void BackgroundContextAction(Action action, bool alwaysBackground = false)
        {
            // GetData methods should be thread safe, so we can call this directly.
            // Texture copy (scaled) may also happen in here, so that should also be thread safe.

            action();
        }

        public BufferHandle CreateBuffer(int size, BufferAccess access)
        {
            return BufferManager.CreateWithHandle(size);
        }

        public BufferHandle CreateBuffer(IntPtr pointer, int size)
        {
            return BufferManager.Create(pointer, size);
        }

        public BufferHandle CreateBufferSparse(ReadOnlySpan<BufferRange> storageBuffers)
        {
            throw new NotImplementedException();
        }

        public IImageArray CreateImageArray(int size, bool isBuffer)
        {
            return new ImageArray(size, isBuffer, _pipeline);
        }

        public IProgram CreateProgram(ShaderSource[] shaders, ShaderInfo info)
        {
            ProgramCount++;
            MslBindingMap bindingMap = MslBindingMap.Build(info.ResourceLayout.SetUsages);
            ShaderSource[] mslShaders = new ShaderSource[shaders.Length];
            ComputeSize computeLocalSize = default;
            for (int i = 0; i < shaders.Length; i++)
            {
                ShaderSource shader = shaders[i];
                if (shader.BinaryCode != null && shader.BinaryCode.Length > 0)
                {
                    string msl = SpirvCompiler.CompileToMsl(shader.BinaryCode, shader.Stage, bindingMap, out ComputeSize localSize);
                    if (shader.Stage == ShaderStage.Compute)
                    {
                        computeLocalSize = localSize;
                    }
                    mslShaders[i] = new ShaderSource(msl, shader.Stage, TargetLanguage.Msl);
                }
                else if (shader.Code != null && shader.Language == TargetLanguage.Msl)
                {
                    mslShaders[i] = shader;
                }
                else if (shader.Code != null)
                {
                    mslShaders[i] = shader;
                }
                else
                {
                    mslShaders[i] = shader;
                }
            }
            return new Program(this, _device, mslShaders, info.ResourceLayout, bindingMap, computeLocalSize: computeLocalSize);
        }

        public ISampler CreateSampler(SamplerCreateInfo info)
        {
            return new SamplerHolder(this, _device, info);
        }

        public ITexture CreateTexture(TextureCreateInfo info)
        {
            if (info.Target == Target.TextureBuffer)
            {
                return new TextureBuffer(_device, this, _pipeline, info);
            }

            return new Texture(_device, this, _pipeline, info);
        }

        public ITextureArray CreateTextureArray(int size, bool isBuffer)
        {
            return new TextureArray(size, isBuffer, _pipeline);
        }

        public bool PrepareHostMapping(IntPtr address, ulong size)
        {
            // TODO: Metal Host Mapping
            return false;
        }

        public void CreateSync(ulong id, bool strict)
        {
            SyncManager.Create(id, strict);
        }

        public void DeleteBuffer(BufferHandle buffer)
        {
            BufferManager.Delete(buffer);
        }

        public PinnedSpan<byte> GetBufferData(BufferHandle buffer, int offset, int size)
        {
            return BufferManager.GetData(buffer, offset, size);
        }

        public Capabilities GetCapabilities()
        {
            return new Capabilities(
                api: TargetApi.Vulkan,
                vendorName: HardwareInfoTools.GetVendor(),
                SystemMemoryType.UnifiedMemory,
                hasFrontFacingBug: false,
                hasVectorIndexingBug: false,
                needsFragmentOutputSpecialization: true,
                reduceShaderPrecision: true,
                // macOS Metal does not support ASTC / ETC2 / BC compressed formats (those are
                // iOS/tvOS-only). Report them unsupported so the texture layer decodes them to
                // RGBA8 on upload (same path MoltenVK uses on macOS).
                supportsAstcCompression: false,
                supportsBc123Compression: false,
                supportsBc45Compression: false,
                supportsBc67Compression: false,
                supportsEtc2Compression: false,
                supports3DTextureCompression: true,
                supportsBgraFormat: true,
                supportsR4G4Format: false,
                // FIX: Crash "MTLTextureDescriptor has invalid pixelFormat (40)" at texture
                // creation (Monopoly gameplay) - this Intel KBL driver rejects ALL 16-bit
                // packed formats (probed: B5G6R5Unorm is invalid even read-only), but these
                // flags were reported true, so the GPU layer skipped its 565/5551/4444 to
                // RGBA8 conversion (PixelConverter) and the backend received MTL format 40.
                // Reporting them unsupported routes the guest data + format through the
                // existing host-compatible conversion (same mechanism as ASTC/BC above).
                supportsR4G4B4A4Format: false,
                supportsScaledVertexFormats: false,
                supportsSnormBufferTextureFormat: true,
                supportsSparseBuffer: false,
                supports5BitComponentFormat: false,
                supportsBlendEquationAdvanced: false,
                supportsFragmentShaderInterlock: true,
                supportsFragmentShaderOrderingIntel: false,
                supportsGeometryShader: false,
                supportsGeometryShaderPassthrough: false,
                supportsTransformFeedback: false,
                supportsImageLoadFormatted: false,
                supportsLayerVertexTessellation: false,
                supportsMismatchingViewFormat: true,
                supportsCubemapView: true,
                supportsNonConstantTextureOffset: false,
                supportsQuads: false,
                supportsSeparateSampler: true,
                supportsShaderBallot: false,
                supportsShaderBarrierDivergence: false,
                supportsShaderFloat64: false,
                supportsShaderNonUniformIndexing: false,
                supportsTextureGatherOffsets: false,
                supportsTextureShadowLod: false,
                supportsVertexStoreAndAtomics: false,
                supportsViewportIndexVertexTessellation: false,
                supportsViewportMask: false,
                supportsViewportSwizzle: false,
                supportsIndirectParameters: true,
                supportsDepthClipControl: false,
                uniformBufferSetIndex: (int)Constants.ConstantBuffersSetIndex,
                storageBufferSetIndex: (int)Constants.StorageBuffersSetIndex,
                textureSetIndex: (int)Constants.TexturesSetIndex,
                imageSetIndex: (int)Constants.ImagesSetIndex,
                extraSetBaseIndex: TotalSets,
                maximumExtraSets: (int)Constants.MaximumExtraSets,
                maximumUniformBuffersPerStage: Constants.MaxUniformBuffersPerStage,
                maximumStorageBuffersPerStage: Constants.MaxStorageBuffersPerStage,
                maximumTexturesPerStage: Constants.MaxTexturesPerStage,
                maximumImagesPerStage: Constants.MaxImagesPerStage,
                maximumComputeSharedMemorySize: (int)_device.MaxThreadgroupMemoryLength,
                maximumSupportedAnisotropy: 16,
                shaderSubgroupSize: 256,
                storageBufferOffsetAlignment: 16,
                textureBufferOffsetAlignment: 16,
                gatherBiasPrecision: 0,
                maximumGpuMemory: 0
            );
        }

        public ulong GetCurrentSync()
        {
            return SyncManager.GetCurrent();
        }

        public HardwareInfo GetHardwareInfo()
        {
            return new HardwareInfo(HardwareInfoTools.GetVendor(), HardwareInfoTools.GetModel(), "Apple");
        }

        public IProgram LoadProgramBinary(byte[] programBinary, bool hasFragmentShader, ShaderInfo info)
        {
            throw new NotImplementedException();
        }

        public void SetBufferData(BufferHandle buffer, int offset, ReadOnlySpan<byte> data)
        {
            BufferManager.SetData(buffer, offset, data, _pipeline.Cbs);
        }

        public void UpdateCounters()
        {
            // https://developer.apple.com/documentation/metal/gpu_counters_and_counter_sample_buffers/creating_a_counter_sample_buffer_to_store_a_gpu_s_counter_data_during_a_pass?language=objc
        }

        public void PreFrame()
        {
            SyncManager.Cleanup();
        }

        public ICounterEvent ReportCounter(CounterType type, EventHandler<ulong> resultHandler, float divisor, bool hostReserved)
        {
            // https://developer.apple.com/documentation/metal/gpu_counters_and_counter_sample_buffers/creating_a_counter_sample_buffer_to_store_a_gpu_s_counter_data_during_a_pass?language=objc
            CounterEvent counterEvent = new();
            resultHandler?.Invoke(counterEvent, type == CounterType.SamplesPassed ? (ulong)1 : 0);
            return counterEvent;
        }

        public void ResetCounter(CounterType type)
        {
            // https://developer.apple.com/documentation/metal/gpu_counters_and_counter_sample_buffers/creating_a_counter_sample_buffer_to_store_a_gpu_s_counter_data_during_a_pass?language=objc
        }

        public void WaitSync(ulong id)
        {
            SyncManager.Wait(id);
        }

        public void FlushAllCommands()
        {
            _pipeline.FlushCommandsImpl();
        }

        public void RegisterFlush()
        {
            SyncManager.RegisterFlush();

            // Periodically free unused regions of the staging buffer to avoid doing it all at once.
            BufferManager.StagingBuffer.FreeCompleted();
        }

        public void SetInterruptAction(Action<Action> interruptAction)
        {
            InterruptAction = interruptAction;
        }

        public void Screenshot()
        {
            // TODO: Screenshots
        }

        public void Dispose()
        {
            BackgroundResources.Dispose();

            foreach (Program program in Programs)
            {
                program.Dispose();
            }

            foreach (SamplerHolder sampler in Samplers)
            {
                sampler.Dispose();
            }

            _pipeline.Dispose();
            _window.Dispose();
        }
    }
}