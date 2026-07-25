using Ryujinx.Graphics.GAL;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace Ryujinx.Graphics.Metal
{
    public readonly struct MslIndex
    {
        public readonly uint Buffer;
        public readonly uint Texture;
        public readonly uint Sampler;
        public MslIndex(uint buffer, uint texture, uint sampler)
        {
            Buffer = buffer;
            Texture = texture;
            Sampler = sampler;
        }
    }

    sealed class MslBindingMap
    {
        public Dictionary<(int, int), MslIndex> Vertex = new();
        public Dictionary<(int, int), MslIndex> Fragment = new();
        public Dictionary<(int, int), MslIndex> Compute = new();

        public static MslBindingMap Build(ReadOnlyCollection<ResourceUsageCollection> setUsages)
        {
            var map = new MslBindingMap();
            uint vBuf = Constants.BaseSetIndex, fBuf = Constants.BaseSetIndex, cBuf = 0;
            uint vTex = 0, fTex = 0, cTex = 0, vSamp = 0, fSamp = 0, cSamp = 0;

            for (int set = 0; set < setUsages.Count; set++)
            {
                foreach (ResourceUsage usage in setUsages[set].Usages)
                {
                    int count = Math.Max(1, usage.ArrayLength);
                    bool isBuf = usage.Type == ResourceType.UniformBuffer || usage.Type == ResourceType.StorageBuffer;
                    bool isTex = usage.Type == ResourceType.Texture || usage.Type == ResourceType.TextureAndSampler || usage.Type == ResourceType.BufferTexture || usage.Type == ResourceType.Image || usage.Type == ResourceType.BufferImage;
                    bool isSamp = usage.Type == ResourceType.TextureAndSampler;

                    void Assign(Dictionary<(int, int), MslIndex> dict, ref uint buf, ref uint tex, ref uint samp)
                    {
                        (int, int) key = (set, usage.Binding);
                        MslIndex existing = default;
                        if (!dict.TryGetValue(key, out existing))
                        {
                            existing = new MslIndex(0, 0, 0);
                        }
                        uint b = isBuf ? buf : existing.Buffer;
                        uint t = isTex ? tex : existing.Texture;
                        uint s = isSamp ? samp : existing.Sampler;
                        dict[key] = new MslIndex(b, t, s);
                        if (isBuf) buf += (uint)count;
                        if (isTex) tex += (uint)count;
                        if (isSamp) samp += (uint)count;
                    }

                    if ((usage.Stages & ResourceStages.Vertex) != 0) Assign(map.Vertex, ref vBuf, ref vTex, ref vSamp);
                    if ((usage.Stages & ResourceStages.Fragment) != 0) Assign(map.Fragment, ref fBuf, ref fTex, ref fSamp);
                    if ((usage.Stages & ResourceStages.Compute) != 0) Assign(map.Compute, ref cBuf, ref cTex, ref cSamp);
                }
            }
            return map;
        }
    }
}