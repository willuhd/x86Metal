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
                                  texture2d_ms<float, access::read> tex [[texture(0)]],
                                  uint sample_id [[sample_id]]) {
    FragmentOut out;

    uint2 tex_size = uint2(tex.get_width(), tex.get_height());
    uint2 tex_coord = uint2(in.uv * float2(tex_size));
    out.depth = tex.read(tex_coord, sample_id).r;

    return out;
}