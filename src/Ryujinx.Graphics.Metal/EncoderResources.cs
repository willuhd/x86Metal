using SharpMetal.Metal;
using System.Collections.Generic;

namespace Ryujinx.Graphics.Metal
{
    public struct RenderEncoderBindings
    {
        public List<Resource> Resources = [];
        public List<BufferResource> VertexBuffers = [];
        public List<BufferResource> FragmentBuffers = [];
        public List<TextureResource> VertexTextures = [];
        public List<TextureResource> FragmentTextures = [];
        public List<SamplerResource> VertexSamplers = [];
        public List<SamplerResource> FragmentSamplers = [];

        public RenderEncoderBindings() { }

        public readonly void Clear()
        {
            Resources.Clear();
            VertexBuffers.Clear();
            FragmentBuffers.Clear();
            VertexTextures.Clear();
            FragmentTextures.Clear();
            VertexSamplers.Clear();
            FragmentSamplers.Clear();
        }
    }

    public struct ComputeEncoderBindings
    {
        public List<Resource> Resources = [];
        public List<BufferResource> Buffers = [];
        public List<TextureResource> Textures = [];
        public List<SamplerResource> Samplers = [];

        public ComputeEncoderBindings() { }

        public readonly void Clear()
        {
            Resources.Clear();
            Buffers.Clear();
            Textures.Clear();
            Samplers.Clear();
        }
    }

    public struct BufferResource
    {
        public MTLBuffer Buffer;
        public ulong Offset;
        public ulong Binding;

        public BufferResource(MTLBuffer buffer, ulong offset, ulong binding)
        {
            Buffer = buffer;
            Offset = offset;
            Binding = binding;
        }
    }

    public struct TextureResource
    {
        public MTLTexture Texture;
        public ulong Binding;

        public TextureResource(MTLTexture texture, ulong binding)
        {
            Texture = texture;
            Binding = binding;
        }
    }

    public struct SamplerResource
    {
        public MTLSamplerState Sampler;
        public ulong Binding;

        public SamplerResource(MTLSamplerState sampler, ulong binding)
        {
            Sampler = sampler;
            Binding = binding;
        }
    }

    public struct Resource
    {
        public MTLResource MtlResource;
        public MTLResourceUsage ResourceUsage;
        public MTLRenderStages Stages;

        public Resource(MTLResource resource, MTLResourceUsage resourceUsage, MTLRenderStages stages)
        {
            MtlResource = resource;
            ResourceUsage = resourceUsage;
            Stages = stages;
        }
    }
}