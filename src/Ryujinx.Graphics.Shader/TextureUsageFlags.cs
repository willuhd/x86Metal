using System;

namespace Ryujinx.Graphics.Shader
{
    /// <summary>
    /// Flags that indicate how a texture will be used in a shader.
    /// </summary>
    [Flags]
    public enum TextureUsageFlags
    {
        None = 0,

        // Integer sampled textures must be noted for resolution scaling.
        ResScaleUnsupported = 1 << 0,
        NeedsScaleValue = 1 << 1,
        ImageStore = 1 << 2,
        ImageCoherent = 1 << 3,

        // Sampled as an integer-typed texture. The SPIR-V image is declared with
        // a U32 component type and OpImageFetch results are converted back to
        // float, so the IR semantics stay unchanged. Used by the vertex-as-
        // compute index/topology-remap buffer textures (ib_data/trb_data), whose
        // host texel buffers are R16Uint/R32Uint - Metal rejects float reads of
        // integer formats, GL/Vulkan read garbage for uint16 data.
        IntegerFormat = 1 << 4,
    }
}
