using Ryujinx.Graphics.GAL;
using Ryujinx.Graphics.Shader;
using Silk.NET.SPIRV.Cross;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.IO;
using System.Threading;

namespace Ryujinx.Graphics.Metal
{
    [SupportedOSPlatform("macos")]
    static class SpirvCompiler
    {
        private static readonly Cross _cross = Cross.GetApi();

        // SPIRV-Cross MSL compiler options (stable SPIRV-Cross C-API values).
        private const CompilerOption OptMslVersion = (CompilerOption)0x8000011;
        private const CompilerOption OptMslPlatform = (CompilerOption)0x800001F;
        private const CompilerOption OptMslArgumentBuffers = (CompilerOption)0x8000020;
        private const CompilerOption OptMslTextureBufferNative = (CompilerOption)0x8000022;
        private const CompilerOption OptMslForceActiveArgumentBufferResources = (CompilerOption)0x8000032;

        // Shader compilation (SPIRV-Cross + Apple's metal compiler P/Invoke) is not safe to run
        // concurrently from multiple threads — it deadlocked the upstream attempt. Serialize it.
        private static readonly object _compileLock = new();

        private static readonly Silk.NET.SPIRV.ExecutionModel[] _modelForStage = new Silk.NET.SPIRV.ExecutionModel[(int)ShaderStage.Count];

        static SpirvCompiler()
        {
            _modelForStage[(int)ShaderStage.Vertex] = Silk.NET.SPIRV.ExecutionModel.Vertex;
            _modelForStage[(int)ShaderStage.TessellationControl] = Silk.NET.SPIRV.ExecutionModel.TessellationControl;
            _modelForStage[(int)ShaderStage.TessellationEvaluation] = Silk.NET.SPIRV.ExecutionModel.TessellationEvaluation;
            _modelForStage[(int)ShaderStage.Geometry] = Silk.NET.SPIRV.ExecutionModel.Geometry;
            _modelForStage[(int)ShaderStage.Fragment] = Silk.NET.SPIRV.ExecutionModel.Fragment;
            _modelForStage[(int)ShaderStage.Compute] = Silk.NET.SPIRV.ExecutionModel.GLCompute;
        }

        public static unsafe string CompileToMsl(byte[] spirv, ShaderStage stage, MslBindingMap map = null)
        {
            return CompileToMsl(spirv, stage, map, out _);
        }

        public static unsafe string CompileToMsl(byte[] spirv, ShaderStage stage, MslBindingMap map, out ComputeSize computeLocalSize)
        {
            computeLocalSize = default;

            lock (_compileLock)
            {
                Context* context = null;
                ParsedIr* parsedIr = null;
                Compiler* compiler = null;
                CompilerOptions* options = null;

                try
                {
                    Result result = _cross.ContextCreate(&context);
                    if (result != Result.Success)
                    {
                        throw new InvalidOperationException($"Failed to create SPIRV-Cross context: {result}");
                    }

                    fixed (byte* pSpirv = spirv)
                    {
                        uint* words = (uint*)pSpirv;
                        nuint wordCount = (nuint)(spirv.Length / 4);

                        result = _cross.ContextParseSpirv(context, words, wordCount, &parsedIr);
                        if (result != Result.Success)
                        {
                            throw new InvalidOperationException($"Failed to parse SPIR-V: {result}");
                        }
                    }

                    result = _cross.ContextCreateCompiler(context, Backend.Msl, parsedIr, CaptureMode.TakeOwnership, &compiler);
                    if (result != Result.Success)
                    {
                        throw new InvalidOperationException($"Failed to create MSL compiler: {result}");
                    }

                    result = _cross.CompilerCreateCompilerOptions(compiler, ref options);
                    if (result != Result.Success)
                    {
                        throw new InvalidOperationException($"Failed to create MSL compiler options: {result}");
                    }

                    // Metal 3.1, macOS target.
                    _cross.CompilerOptionsSetUint(options, OptMslVersion, 30100);
                    _cross.CompilerOptionsSetUint(options, OptMslPlatform, 1); // MslPlatform.Macos = 1
                    // IMPORTANT: Do NOT use Metal argument buffers. The Ryujinx Metal backend binds
                    // resources DIRECTLY (SetVertexBuffer/SetFragmentBuffer/UseResource at the fixed
                    // indices 17/18/19/20 + vertex buffers 0-16) — it never populates argument buffers.
                    // Enabling argument buffers makes SPIRV-Cross emit `[[buffer(17)]]` as an
                    // argument-buffer struct, which the backend's direct bindings then fill with raw
                    // resources -> garbage -> Intel iGPU GuC fault/hang/kernel panic.
                    // Dolphin's Metal backend also uses direct bindings (no argument buffers) and is
                    // stable on this exact Intel hardware, so match that.
                    _cross.CompilerOptionsSetBool(options, OptMslArgumentBuffers, 0);
                    _cross.CompilerOptionsSetBool(options, OptMslForceActiveArgumentBufferResources, 0);
                    // FIX: Without this option SPIRV-Cross EMULATES texel buffers
                    // (Dim::Buffer images, e.g. vertex-as-compute ib_data/vb_data)
                    // as plain `texture2d` + a 4096-wide spvTexelBufferCoord 2D
                    // mapping. The Metal backend binds native texel-buffer
                    // textures (MTLTextureTypeTextureBuffer) at those slots, and
                    // Metal validation aborts on dispatch:
                    // "Compute Function(kernelMain): incorrect type of texture
                    // (MTLTextureTypeTextureBuffer) bound at texture binding at
                    // index 0 (expect MTLTextureType2D) for ib_data[0]."
                    // Native mode makes SPIRV-Cross emit `texture_buffer<T>`,
                    // which Metal validates as MTLTextureTypeTextureBuffer - what
                    // the backend binds - so content is preserved and the 4096
                    // texel emulation limit disappears. Verified with the
                    // test/tmp/msltest harness against the same C-API values.
                    _cross.CompilerOptionsSetBool(options, OptMslTextureBufferNative, 1);
                    _cross.CompilerInstallCompilerOptions(compiler, options);

                    // The Metal backend looks up entry points named vertexMain/fragmentMain/kernelMain.
                    // SPIRV-Cross renames "main" -> "main0" by default, so rename explicitly.
                    string newName = stage switch
                    {
                        ShaderStage.Vertex => "vertexMain",
                        ShaderStage.Fragment => "fragmentMain",
                        ShaderStage.Compute => "kernelMain",
                        _ => "main"
                    };

                    Silk.NET.SPIRV.ExecutionModel model = stage switch
                    {
                        ShaderStage.Vertex => Silk.NET.SPIRV.ExecutionModel.Vertex,
                        ShaderStage.Fragment => Silk.NET.SPIRV.ExecutionModel.Fragment,
                        ShaderStage.Compute => Silk.NET.SPIRV.ExecutionModel.GLCompute,
                        _ => Silk.NET.SPIRV.ExecutionModel.Vertex
                    };

                    result = _cross.CompilerRenameEntryPoint(compiler, "main", newName, model);
                    if (result != Result.Success)
                    {
                        throw new InvalidOperationException($"Failed to rename MSL entry point: {result}");
                    }

                    // Emit explicit resource binding maps from MslBindingMap.
                    if (map != null)
                    {
                        Dictionary<(int, int), MslIndex> stageBindings = model switch
                        {
                            Silk.NET.SPIRV.ExecutionModel.Vertex => map.Vertex,
                            Silk.NET.SPIRV.ExecutionModel.Fragment => map.Fragment,
                            Silk.NET.SPIRV.ExecutionModel.GLCompute => map.Compute,
                            _ => null
                        };

                        if (stageBindings != null)
                        {
                            EmitStageBindings(compiler, model, stageBindings);
                        }
                    }

                    if (stage == ShaderStage.Compute)
                    {
                        uint localSizeX = _cross.CompilerGetExecutionModeArgumentByIndex(compiler, Silk.NET.SPIRV.ExecutionMode.LocalSize, 0);
                        uint localSizeY = _cross.CompilerGetExecutionModeArgumentByIndex(compiler, Silk.NET.SPIRV.ExecutionMode.LocalSize, 1);
                        uint localSizeZ = _cross.CompilerGetExecutionModeArgumentByIndex(compiler, Silk.NET.SPIRV.ExecutionMode.LocalSize, 2);
                        computeLocalSize = new ComputeSize((int)localSizeX, (int)localSizeY, (int)localSizeZ);
                    }

                    byte* compiledPtr;
                    result = _cross.CompilerCompile(compiler, &compiledPtr);
                    if (result != Result.Success)
                    {
                        throw new InvalidOperationException($"Failed to compile MSL: {result}");
                    }

                    string msl = Marshal.PtrToStringAnsi((IntPtr)compiledPtr);

                    return msl;
                }
                finally
                {
                    // The context owns the compiler/options/parsed IR; destroying it frees everything.
                    if (context != null)
                    {
                        _cross.ContextDestroy(context);
                    }
                }
            }
        }

        private static unsafe void EmitStageBindings(Compiler* compiler, Silk.NET.SPIRV.ExecutionModel model, Dictionary<(int, int), MslIndex> bindings)
        {
            foreach (KeyValuePair<(int set, int binding), MslIndex> kv in bindings)
            {
                (int set, int binding) = kv.Key;
                MslIndex idx = kv.Value;

                MslResourceBinding b = new()
                {
                    Stage = model,
                    DescSet = (uint)set,
                    Binding = (uint)binding,
                    MslBuffer = idx.Buffer,
                    MslTexture = idx.Texture,
                    MslSampler = idx.Sampler
                };

                _cross.CompilerMslAddResourceBinding(compiler, &b);
            }
        }
    }
}