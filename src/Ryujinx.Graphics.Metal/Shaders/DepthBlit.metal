#include <metal_stdlib>

using namespace metal;

struct CopyVertexOut {
    float4 position [[position]];
    float2 uv;
};

struct FragmentOut {
    float depth [[depth(any)]];
};

fragment FragmentOut fragmentMain(CopyVertexOut in [[stage_in]],
                                  texture2d<float, access::sample> tex [[texture(0)]],
                                  sampler samp [[sampler(0)]]) {
    FragmentOut out;

    out.depth = tex.sample(samp, in.uv).r;

    return out;
}