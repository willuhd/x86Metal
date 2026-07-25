#include <metal_stdlib>

using namespace metal;

struct CopyVertexOut {
    float4 position [[position]];
    float2 uv;
};

struct TexCoords {
    float data[4];
};

vertex CopyVertexOut vertexMain(uint vid [[vertex_id]],
                                constant TexCoords &tex_coord [[buffer(CONSTANT_BUFFERS_INDEX)]]) {
    CopyVertexOut out;

    int low = vid & 1;
    int high = vid >> 1;
    out.uv.x = tex_coord.data[low];
    out.uv.y = tex_coord.data[2 + high];
    out.position.x = (float(low) - 0.5f) * 2.0f;
    out.position.y = (float(high) - 0.5f) * 2.0f;
    out.position.z = 0.0f;
    out.position.w = 1.0f;

    return out;
}

fragment FORMAT4 fragmentMain(CopyVertexOut in [[stage_in]],
                              texture2d_ms<FORMAT, access::read> tex [[texture(0)]],
                              uint sample_id [[sample_id]]) {
    uint2 tex_size = uint2(tex.get_width(), tex.get_height());
    uint2 tex_coord = uint2(in.uv * float2(tex_size));
    return tex.read(tex_coord, sample_id);
}