using Ryujinx.Common.Logging;
using Ryujinx.Graphics.GAL;
using Ryujinx.Graphics.Shader;
using SharpMetal.Foundation;
using SharpMetal.Metal;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;

namespace Ryujinx.Graphics.Metal
{
    [SupportedOSPlatform("macos")]
    class Program : IProgram
    {
        private ProgramLinkStatus _status;
        private readonly ShaderSource[] _shaders;
        private readonly GCHandle[] _handles;
        private int _successCount;

        private readonly MetalRenderer _renderer;

        public MTLFunction VertexFunction;
        public MTLFunction FragmentFunction;
        public MTLFunction ComputeFunction;
        public ComputeSize ComputeLocalSize { get; }

        public MslBindingMap BindingMap { get; }

        // FIX: Metal debug validation hard-asserts that every texture bound to a
        // shader slot has the exact MTLTextureType declared in the MSL, e.g.
        // "incorrect type of texture (MTLTextureType3D) bound at texture binding
        // at index 2 (expect MTLTextureType2D) for fp_t_tcb_C[0]". GL/Vulkan
        // tolerate a texture2d slot receiving a 3D texture (bindless pool slots
        // legitimately hold mixed types), so Metal-only backends must filter at
        // bind time. These maps record the declared type per MSL [[texture(N)]]
        // index (N as assigned by MslBindingMap), parsed from the SPIRV-Cross
        // MSL output we own.
        public readonly Dictionary<uint, MTLTextureType> VertexTextureTypes;
        public readonly Dictionary<uint, MTLTextureType> FragmentTextureTypes;
        public readonly Dictionary<uint, MTLTextureType> ComputeTextureTypes;

        // FIX: Metal debug validation also hard-asserts that the MSL texture
        // element type matches the bound texture's pixel format, e.g. Cars 3
        // crash "The pixel format (MTLPixelFormatX32_Stencil8) of the texture
        // bound at index 2 is incompatible with the data type (MTLDataTypeFloat)
        // of the texture parameter (fp_t_tcb_14 [[texture(0)]]).
        // MTLPixelFormatX32_Stencil8 is compatible with the data type(s)
        // (uint, ushort)". The guest legally samples a stencil-only view of a
        // D32S8 depth-stencil buffer as a regular float texture, but Metal only
        // allows reading stencil-only formats as uint/ushort - there is no
        // float-typed view of a stencil plane (Apple: the X32_Stencil8 view
        // "operates as a R8Uint texture"). GL/Vulkan tolerate this (undefined
        // data, no crash); Metal must filter at bind time. These maps record
        // whether each MSL [[texture(N)]] slot (N as assigned by MslBindingMap)
        // is declared float/half-typed, parsed from the same SPIRV-Cross MSL
        // output as *TextureTypes. Combined with the bound texture's pixel
        // format, EncoderStateManager.MatchTextureType substitutes the float
        // dummy when any integer-only format (Uint/Sint color formats and the
        // stencil-only formats) is bound to a float-typed slot - see the FIX in
        // EncoderStateManager.IsIntegerPixelFormat for the generalized case.
        public readonly Dictionary<uint, bool> VertexTextureIsFloat;
        public readonly Dictionary<uint, bool> FragmentTextureIsFloat;
        public readonly Dictionary<uint, bool> ComputeTextureIsFloat;

        private HashTableSlim<PipelineUid, MTLRenderPipelineState> _graphicsPipelineCache;
        private MTLComputePipelineState? _computePipelineCache;
        private bool _firstBackgroundUse;

        public ResourceBindingSegment[][] BindingSegments { get; }
        // Argument buffer sizes for Vertex or Compute stages
        public int[] ArgumentBufferSizes { get; }
        // Argument buffer sizes for Fragment stage
        public int[] FragArgumentBufferSizes { get; }

        public Program(
            MetalRenderer renderer,
            MTLDevice device,
            ShaderSource[] shaders,
            ResourceLayout resourceLayout,
            MslBindingMap bindingMap = null,
            ComputeSize computeLocalSize = default)
        {
            _renderer = renderer;
            renderer.Programs.Add(this);

            ComputeLocalSize = computeLocalSize;
            BindingMap = bindingMap ?? MslBindingMap.Build(resourceLayout.SetUsages);
            _shaders = shaders;
            _handles = new GCHandle[_shaders.Length];

            _status = ProgramLinkStatus.Incomplete;

            for (int i = 0; i < _shaders.Length; i++)
            {
                ShaderSource shader = _shaders[i];

                switch (shader.Stage)
                {
                    case ShaderStage.Vertex:
                        VertexTextureTypes = BuildTextureTypeMap(shader.Code);
                        VertexTextureIsFloat = BuildTextureIsFloatMap(shader.Code);
                        break;
                    case ShaderStage.Fragment:
                        FragmentTextureTypes = BuildTextureTypeMap(shader.Code);
                        FragmentTextureIsFloat = BuildTextureIsFloatMap(shader.Code);
                        break;
                    case ShaderStage.Compute:
                        ComputeTextureTypes = BuildTextureTypeMap(shader.Code);
                        ComputeTextureIsFloat = BuildTextureIsFloatMap(shader.Code);
                        break;
                }

                using MTLCompileOptions compileOptions = new()
                {
                    PreserveInvariance = true,
                    LanguageVersion = MTLLanguageVersion.Version31,
                };
                int index = i;

                _handles[i] = device.NewLibrary(StringHelper.NSString(shader.Code), compileOptions, (library, error) => CompilationResultHandler(library, error, index));
            }

            (BindingSegments, ArgumentBufferSizes, FragArgumentBufferSizes) = BuildBindingSegments(resourceLayout.SetUsages);
        }

        public void CompilationResultHandler(MTLLibrary library, NSError error, int index)
        {
            ShaderSource shader = _shaders[index];

            if (_handles[index].IsAllocated)
            {
                _handles[index].Free();
            }

            if (error != IntPtr.Zero)
            {
                Logger.Warning?.PrintMsg(LogClass.Gpu, shader.Code);
                Logger.Warning?.Print(LogClass.Gpu, $"{shader.Stage} shader linking failed: \n{StringHelper.String(error.LocalizedDescription)}");
                _status = ProgramLinkStatus.Failure;
                return;
            }

            switch (shader.Stage)
            {
                case ShaderStage.Compute:
                    ComputeFunction = library.NewFunction(StringHelper.NSString("kernelMain"));
                    break;
                case ShaderStage.Vertex:
                    VertexFunction = library.NewFunction(StringHelper.NSString("vertexMain"));
                    break;
                case ShaderStage.Fragment:
                    FragmentFunction = library.NewFunction(StringHelper.NSString("fragmentMain"));
                    break;
                default:
                    Logger.Warning?.Print(LogClass.Gpu, $"Cannot handle stage {shader.Stage}!");
                    break;
            }

            _successCount++;

            if (_successCount >= _shaders.Length && _status != ProgramLinkStatus.Failure)
            {
                _status = ProgramLinkStatus.Success;
            }
        }

        private static (ResourceBindingSegment[][], int[], int[]) BuildBindingSegments(ReadOnlyCollection<ResourceUsageCollection> setUsages)
        {
            ResourceBindingSegment[][] segments = new ResourceBindingSegment[setUsages.Count][];
            int[] argBufferSizes = new int[setUsages.Count];
            int[] fragArgBufferSizes = new int[setUsages.Count];

            for (int setIndex = 0; setIndex < setUsages.Count; setIndex++)
            {
                List<ResourceBindingSegment> currentSegments = [];

                ResourceUsage currentUsage = default;
                int currentCount = 0;

                for (int index = 0; index < setUsages[setIndex].Usages.Count; index++)
                {
                    ResourceUsage usage = setUsages[setIndex].Usages[index];

                    if (currentUsage.Binding + currentCount != usage.Binding ||
                        currentUsage.Type != usage.Type ||
                        currentUsage.Stages != usage.Stages ||
                        currentUsage.ArrayLength > 1 ||
                        usage.ArrayLength > 1)
                    {
                        if (currentCount != 0)
                        {
                            currentSegments.Add(new ResourceBindingSegment(
                                currentUsage.Binding,
                                currentCount,
                                currentUsage.Type,
                                currentUsage.Stages,
                                currentUsage.ArrayLength > 1));

                            int size = currentCount * ResourcePointerSize(currentUsage.Type);
                            if (currentUsage.Stages.HasFlag(ResourceStages.Fragment))
                            {
                                fragArgBufferSizes[setIndex] += size;
                            }

                            if (currentUsage.Stages.HasFlag(ResourceStages.Vertex) ||
                                currentUsage.Stages.HasFlag(ResourceStages.Compute))
                            {
                                argBufferSizes[setIndex] += size;
                            }
                        }

                        currentUsage = usage;
                        currentCount = usage.ArrayLength;
                    }
                    else
                    {
                        currentCount++;
                    }
                }

                if (currentCount != 0)
                {
                    currentSegments.Add(new ResourceBindingSegment(
                        currentUsage.Binding,
                        currentCount,
                        currentUsage.Type,
                        currentUsage.Stages,
                        currentUsage.ArrayLength > 1));

                    int size = currentCount * ResourcePointerSize(currentUsage.Type);
                    if (currentUsage.Stages.HasFlag(ResourceStages.Fragment))
                    {
                        fragArgBufferSizes[setIndex] += size;
                    }

                    if (currentUsage.Stages.HasFlag(ResourceStages.Vertex) ||
                        currentUsage.Stages.HasFlag(ResourceStages.Compute))
                    {
                        argBufferSizes[setIndex] += size;
                    }
                }

                segments[setIndex] = currentSegments.ToArray();
            }

            return (segments, argBufferSizes, fragArgBufferSizes);
        }

        private static int ResourcePointerSize(ResourceType type)
        {
            return (type == ResourceType.TextureAndSampler ? 2 : 1);
        }

        // Matches a single MSL texture argument declaration, e.g.
        //   texture2d<float> fp_t_tcb_C [[texture(2)]]
        //   texture2d_array<float> tex [[texture(4)]]
        //   texture3d<float, access::read_write> img [[texture(6)]]
        // SPIRV-Cross emits one [[texture(N)]] attribute per MSL binding; when an
        // array of textures shares one declaration (name[N]), the suffix fills N
        // consecutive indices.
        //
        // ALT: Deriving the declared types from the resource layout (setUsages)
        // instead of parsing MSL was considered first - it is the same info
        // SPIRV-Cross consumes, so no regex. Rejected because ResourceUsage in
        // this GAL only carries ResourceType (Texture vs StorageBuffer etc.), not
        // the SamplerType (texture2d vs texture3d vs cube), so the MSL is the
        // only place the declared per-binding texture type exists in this
        // backend. If SamplerType is ever added to ResourceUsage, the maps could
        // be built from setUsages in MslBindingMap.Build and the regex removed.
        // FIX: the native texel-buffer form SPIRV-Cross emits with
        // OptMslTextureBufferNative is `texture_buffer<T>` - note the underscore.
        // The earlier kind alternative `buffer` never matched `_buffer`, so texel-
        // buffer slots were absent from *TextureTypes/*TextureIsFloat and the
        // format/data-type substitution could not fire (Cars 3 cp_t_tcb_A R32Uint
        // crash - the map miss left the integer texel buffer bound to the float slot).
        private static readonly Regex MslTextureDeclarationRegex = new(
            @"texture(?<kind>2d_array|1d_array|2d_ms|cube_array|3d|2d|cube|1d|_buffer)<(?<args>[^>]*)>\s*[A-Za-z_]\w*(?<array>\[\s*\d+\s*\])?\s*\[\[\s*texture\s*\(\s*(?<index>\d+)\s*\)\s*\]\]",
            RegexOptions.Compiled);

        private static Dictionary<uint, MTLTextureType> BuildTextureTypeMap(string msl)
        {
            Dictionary<uint, MTLTextureType> map = new();

            foreach (Match match in MslTextureDeclarationRegex.Matches(msl))
            {
                // Texel buffers declare as texture2d<T, access::read, texture_buffer>
                // (non-native) or texture_buffer<T> (native, OptMslTextureBufferNative,
                // see SpirvCompiler.cs) - either the template argument or the kind
                // identifies them.
                MTLTextureType type = match.Groups["args"].Value.Contains("texture_buffer", StringComparison.Ordinal)
                    ? MTLTextureType.TextureBuffer
                    : match.Groups["kind"].Value switch
                    {
                        "_buffer" => MTLTextureType.TextureBuffer,
                        "1d" => MTLTextureType.Type1D,
                        "1d_array" => MTLTextureType.Type1DArray,
                        "2d" => MTLTextureType.Type2D,
                        "2d_array" => MTLTextureType.Type2DArray,
                        "2d_ms" => MTLTextureType.Type2DMultisample,
                        "3d" => MTLTextureType.Type3D,
                        "cube" => MTLTextureType.Cube,
                        "cube_array" => MTLTextureType.CubeArray,
                        _ => MTLTextureType.Type2D,
                    };

                uint index = uint.Parse(match.Groups["index"].Value);
                int count = match.Groups["array"].Success
                    ? int.Parse(match.Groups["array"].Value.Trim('[', ']', ' '))
                    : 1;

                for (int i = 0; i < count; i++)
                {
                    map[index + (uint)i] = type;
                }
            }

            return map;
        }

        // Parses whether each MSL [[texture(N)]] slot is declared with a
        // float/half element type (true) or an integer type (false). The element
        // type is the first template argument of the texture declaration, e.g.
        // "texture2d<float>" -> float, "texture2d<uint, access::sample>" -> uint.
        // Mirrors BuildTextureTypeMap's index/array expansion.
        private static Dictionary<uint, bool> BuildTextureIsFloatMap(string msl)
        {
            Dictionary<uint, bool> map = new();

            foreach (Match match in MslTextureDeclarationRegex.Matches(msl))
            {
                string args = match.Groups["args"].Value;
                int comma = args.IndexOf(',');
                string dataType = (comma < 0 ? args : args[..comma]).Trim();
                bool isFloat = dataType is "float" or "half";

                uint index = uint.Parse(match.Groups["index"].Value);
                int count = match.Groups["array"].Success
                    ? int.Parse(match.Groups["array"].Value.Trim('[', ']', ' '))
                    : 1;

                for (int i = 0; i < count; i++)
                {
                    map[index + (uint)i] = isFloat;
                }
            }

            return map;
        }

        public ProgramLinkStatus CheckProgramLink(bool blocking)
        {
            if (blocking)
            {
                while (_status == ProgramLinkStatus.Incomplete)
                { }

                return _status;
            }

            return _status;
        }

        public byte[] GetBinary()
        {
            return [];
        }

        public void AddGraphicsPipeline(ref PipelineUid key, MTLRenderPipelineState pipeline)
        {
            (_graphicsPipelineCache ??= new()).Add(ref key, pipeline);
        }

        public void AddComputePipeline(MTLComputePipelineState pipeline)
        {
            _computePipelineCache = pipeline;
        }

        public bool TryGetGraphicsPipeline(ref PipelineUid key, out MTLRenderPipelineState pipeline)
        {
            if (_graphicsPipelineCache == null)
            {
                pipeline = default;
                return false;
            }

            if (!_graphicsPipelineCache.TryGetValue(ref key, out pipeline))
            {
                if (_firstBackgroundUse)
                {
                    Logger.Warning?.Print(LogClass.Gpu, "Background pipeline compile missed on draw - incorrect pipeline state?");
                    _firstBackgroundUse = false;
                }

                return false;
            }

            _firstBackgroundUse = false;

            return true;
        }

        public bool TryGetComputePipeline(out MTLComputePipelineState pipeline)
        {
            if (_computePipelineCache.HasValue)
            {
                pipeline = _computePipelineCache.Value;
                return true;
            }

            pipeline = default;
            return false;
        }

        public void Dispose()
        {
            if (!_renderer.Programs.Remove(this))
            {
                return;
            }

            if (_graphicsPipelineCache != null)
            {
                foreach (MTLRenderPipelineState pipeline in _graphicsPipelineCache.Values)
                {
                    pipeline.Dispose();
                }
            }

            _computePipelineCache?.Dispose();

            VertexFunction.Dispose();
            FragmentFunction.Dispose();
            ComputeFunction.Dispose();
        }
    }
}
