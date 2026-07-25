#include <metal_stdlib>

using namespace metal;

struct CopyVertexOut {
    float4 position [[position]];
    float2 uv;
};

struct FragmentOut {
    uint stencil [[stencil]];
};

fragment FragmentOut fragmentMain(CopyVertexOut in [[stage_in]],
                                  texture2d<uint, access::sample> tex [[texture(0)]],
                                  sampler samp [[sampler(0)]]) {
    FragmentOut out;

    out.stencil = tex.sample(samp, in.uv).r;

    return out;
}