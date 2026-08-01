using System;
using System.Runtime.InteropServices;

namespace Ryujinx.Graphics.Metal
{
    class FormatConverter
    {
        public static void ConvertD24S8ToD32FS8(Span<byte> output, ReadOnlySpan<byte> input)
        {
            const float UnormToFloat = 1f / 0xffffff;

            Span<uint> outputUint = MemoryMarshal.Cast<byte, uint>(output);
            ReadOnlySpan<uint> inputUint = MemoryMarshal.Cast<byte, uint>(input);

            int i = 0;

            for (; i < inputUint.Length; i++)
            {
                uint depthStencil = inputUint[i];
                uint depth = depthStencil >> 8;
                uint stencil = depthStencil & 0xff;

                int j = i * 2;

                outputUint[j] = (uint)BitConverter.SingleToInt32Bits(depth * UnormToFloat);
                outputUint[j + 1] = stencil;
            }
        }

        public static void ConvertD32FS8ToD24S8(Span<byte> output, ReadOnlySpan<byte> input)
        {
            Span<uint> outputUint = MemoryMarshal.Cast<byte, uint>(output);
            ReadOnlySpan<uint> inputUint = MemoryMarshal.Cast<byte, uint>(input);

            int i = 0;

            for (; i < inputUint.Length; i += 2)
            {
                float depth = BitConverter.Int32BitsToSingle((int)inputUint[i]);
                uint stencil = inputUint[i + 1];
                uint depthStencil = (Math.Clamp((uint)(depth * 0xffffff), 0, 0xffffff) << 8) | (stencil & 0xff);

                int j = i >> 1;

                outputUint[j] = depthStencil;
            }
        }

        // Splits interleaved D32FloatS8 (8 bytes/texel: [depth float][stencil][3 pad])
        // rows (padded to inputRowStride) into a contiguous float32 depth plane and a
        // contiguous uint8 stencil plane. Required because Metal only allows blitting
        // a single component of a combined depth-stencil texture at a time.
        public static void SplitD32S8(Span<byte> depthPlane, Span<byte> stencilPlane, ReadOnlySpan<byte> input, int width, int height, int inputRowStride)
        {
            int depthRowStride = width * 4;
            int stencilRowStride = width;
            const int TexelSize = 8;

            for (int y = 0; y < height; y++)
            {
                ReadOnlySpan<byte> srcRow = input.Slice(y * inputRowStride, width * TexelSize);
                Span<byte> dstDepthRow = depthPlane.Slice(y * depthRowStride, width * 4);
                Span<byte> dstStencilRow = stencilPlane.Slice(y * stencilRowStride, width);

                for (int x = 0; x < width; x++)
                {
                    srcRow.Slice(x * TexelSize, 4).CopyTo(dstDepthRow.Slice(x * 4));
                    dstStencilRow[x] = srcRow[x * TexelSize + 4];
                }
            }
        }

        // Same as SplitD32S8 for D24UnormS8 (4 bytes/texel: [24-bit depth][stencil]).
        public static void SplitD24S8(Span<byte> depthPlane, Span<byte> stencilPlane, ReadOnlySpan<byte> input, int width, int height, int inputRowStride)
        {
            int depthRowStride = width * 3;
            int stencilRowStride = width;
            const int TexelSize = 4;

            for (int y = 0; y < height; y++)
            {
                ReadOnlySpan<byte> srcRow = input.Slice(y * inputRowStride, width * TexelSize);
                Span<byte> dstDepthRow = depthPlane.Slice(y * depthRowStride, width * 3);
                Span<byte> dstStencilRow = stencilPlane.Slice(y * stencilRowStride, width);

                for (int x = 0; x < width; x++)
                {
                    srcRow.Slice(x * TexelSize, 3).CopyTo(dstDepthRow.Slice(x * 3));
                    dstStencilRow[x] = srcRow[x * TexelSize + 3];
                }
            }
        }

        // Reverses SplitD32S8: contiguous planes back to interleaved D32FloatS8 rows
        // (padded to outputRowStride). Padding bytes of each texel are zeroed.
        public static void InterleaveD32S8(Span<byte> output, ReadOnlySpan<byte> depthPlane, ReadOnlySpan<byte> stencilPlane, int width, int height, int outputRowStride)
        {
            int depthRowStride = width * 4;
            int stencilRowStride = width;
            const int TexelSize = 8;

            for (int y = 0; y < height; y++)
            {
                Span<byte> dstRow = output.Slice(y * outputRowStride, width * TexelSize);
                ReadOnlySpan<byte> srcDepthRow = depthPlane.Slice(y * depthRowStride, width * 4);
                ReadOnlySpan<byte> srcStencilRow = stencilPlane.Slice(y * stencilRowStride, width);

                for (int x = 0; x < width; x++)
                {
                    srcDepthRow.Slice(x * 4, 4).CopyTo(dstRow.Slice(x * TexelSize));
                    dstRow[x * TexelSize + 4] = srcStencilRow[x];
                    dstRow[x * TexelSize + 5] = 0;
                    dstRow[x * TexelSize + 6] = 0;
                    dstRow[x * TexelSize + 7] = 0;
                }
            }
        }

        // Reverses SplitD24S8: planes back to interleaved D24UnormS8 rows.
        public static void InterleaveD24S8(Span<byte> output, ReadOnlySpan<byte> depthPlane, ReadOnlySpan<byte> stencilPlane, int width, int height, int outputRowStride)
        {
            int depthRowStride = width * 3;
            int stencilRowStride = width;
            const int TexelSize = 4;

            for (int y = 0; y < height; y++)
            {
                Span<byte> dstRow = output.Slice(y * outputRowStride, width * TexelSize);
                ReadOnlySpan<byte> srcDepthRow = depthPlane.Slice(y * depthRowStride, width * 3);
                ReadOnlySpan<byte> srcStencilRow = stencilPlane.Slice(y * stencilRowStride, width);

                for (int x = 0; x < width; x++)
                {
                    srcDepthRow.Slice(x * 3, 3).CopyTo(dstRow.Slice(x * TexelSize));
                    dstRow[x * TexelSize + 3] = srcStencilRow[x];
                }
            }
        }
    }
}
