#include <metal_stdlib>

using namespace metal;

struct StrideArguments {
    int pixelCount;
    int dstStartOffset;
};

// Compute helper buffer indices match MslBindingMap (cBuf starts at 0).
kernel void kernelMain(constant StrideArguments &stride_args [[buffer(0)]],
                       device uint *in_data [[buffer(1)]],
                       device uint *out_data [[buffer(2)]],
                       uint3 thread_position_in_grid [[thread_position_in_grid]],
                       uint3 threads_per_threadgroup [[threads_per_threadgroup]],
                       uint3 threadgroups_per_grid [[threadgroups_per_grid]])
{
    int invocations = int(threads_per_threadgroup.x * threadgroups_per_grid.x);

    int copiesRequired = stride_args.pixelCount;

    int allInvocationCopies = copiesRequired / invocations;

    int index = int(thread_position_in_grid.x);
    int extra = (index < (copiesRequired % invocations)) ? 1 : 0;

    int copyCount = allInvocationCopies + extra;

    int startCopy = allInvocationCopies * index + min(copiesRequired % invocations, index);

    int srcOffset = startCopy * 2;
    int dstOffset = stride_args.dstStartOffset + startCopy;

    for (int i = 0; i < copyCount; i++)
    {
        float depth = as_type<float>(in_data[srcOffset++]);
        uint stencil = in_data[srcOffset++];

        uint rescaledDepth = uint(clamp(depth, 0.0, 1.0) * 16777215.0);

        out_data[dstOffset++] = (rescaledDepth << 8) | (stencil & 0xff);
    }
}