#include <metal_stdlib>

using namespace metal;

struct IndexBufferPattern {
    int pattern[8];
    int primitiveVertices;
    int primitiveVerticesOut;
    int indexSize;
    int indexSizeOut;
    int baseIndex;
    int indexStride;
    int srcOffset;
    int totalPrimitives;
};

kernel void kernelMain(device uint8_t *in_data [[buffer(CONSTANT_BUFFERS_INDEX)]],
                       device uint8_t *out_data [[buffer(STORAGE_BUFFERS_INDEX)]],
                       constant IndexBufferPattern &ibp [[buffer(STORAGE_BUFFERS_INDEX + 1)]],
                       uint3 thread_position_in_grid [[thread_position_in_grid]])
{
    int primitiveIndex = int(thread_position_in_grid.x);
    if (primitiveIndex >= ibp.totalPrimitives)
    {
        return;
    }

    int inOffset = primitiveIndex * ibp.indexStride;
    int outOffset = primitiveIndex * ibp.primitiveVerticesOut;

    for (int i = 0; i < ibp.primitiveVerticesOut; i++)
    {
        int j;
        int io = max(0, inOffset + ibp.baseIndex + ibp.pattern[i]) * ibp.indexSize;
        int oo = (outOffset + i) * ibp.indexSizeOut;

        for (j = 0; j < ibp.indexSize; j++)
        {
            out_data[oo + j] = in_data[ibp.srcOffset + io + j];
        }

        for(; j < ibp.indexSizeOut; j++)
        {
            out_data[oo + j] = uint8_t(0);
        }
    }
}