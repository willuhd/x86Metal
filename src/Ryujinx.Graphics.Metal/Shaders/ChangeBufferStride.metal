#include <metal_stdlib>

using namespace metal;

struct StrideArguments {
    int4 data;
};

kernel void kernelMain(constant StrideArguments &stride_args [[buffer(CONSTANT_BUFFERS_INDEX)]],
                       device uint8_t *in_data [[buffer(STORAGE_BUFFERS_INDEX)]],
                       device uint8_t *out_data [[buffer(STORAGE_BUFFERS_INDEX + 1)]],
                       uint3 thread_position_in_grid [[thread_position_in_grid]],
                       uint3 threads_per_threadgroup [[threads_per_threadgroup]],
                       uint3 threadgroups_per_grid [[threadgroups_per_grid]])
{
    int sourceStride = stride_args.data.x;
    int targetStride = stride_args.data.y;
    int bufferSize = stride_args.data.z;
    int sourceOffset = stride_args.data.w;

    int strideRemainder = targetStride - sourceStride;
    int invocations = int(threads_per_threadgroup.x * threadgroups_per_grid.x);

    int copiesRequired = bufferSize / sourceStride;

    int allInvocationCopies = copiesRequired / invocations;

    int index = int(thread_position_in_grid.x);
    int extra = (index < (copiesRequired % invocations)) ? 1 : 0;

    int copyCount = allInvocationCopies + extra;

    int startCopy = allInvocationCopies * index + min(copiesRequired % invocations, index);

    int srcOffset = sourceOffset + startCopy * sourceStride;
    int dstOffset = startCopy * targetStride;

    for (int i = 0; i < copyCount; i++) {
        for (int j = 0; j < sourceStride; j++) {
            out_data[dstOffset++] = in_data[srcOffset++];
        }

        for (int j = 0; j < strideRemainder; j++) {
            out_data[dstOffset++] = uint8_t(0);
        }
    }
}