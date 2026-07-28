using Ryujinx.Graphics.GAL;
using SharpMetal.Metal;
using System;
using System.Runtime.Versioning;

namespace Ryujinx.Graphics.Metal
{
    [SupportedOSPlatform("macos")]
    readonly internal struct VertexBufferState
    {
        // Metal Feature Set Tables: min buffer-layout stride alignment is 4 B on Intel.
        public const int MetalVertexStrideAlignment = 4;

        public static VertexBufferState Null => new(BufferHandle.Null, 0, 0, 0);

        private readonly BufferHandle _handle;
        private readonly int _offset;
        private readonly int _size;

        public readonly int Stride;
        public readonly int Divisor;

        public VertexBufferState(BufferHandle handle, int offset, int size, int divisor, int stride = 0)
        {
            _handle = handle;
            _offset = offset;
            _size = size;

            Stride = stride;
            Divisor = divisor;
        }

        /// <summary>
        /// Stride to use in the Metal vertex descriptor after any required re-packing.
        /// </summary>
        public int MetalStride
        {
            get
            {
                if (Stride <= 0)
                {
                    return Stride;
                }

                if ((Stride % MetalVertexStrideAlignment) != 0)
                {
                    return (Stride + (MetalVertexStrideAlignment - 1)) & -MetalVertexStrideAlignment;
                }

                return Stride;
            }
        }

        public bool NeedsRestride => Stride > 0 && (Stride % MetalVertexStrideAlignment) != 0;

        public (MTLBuffer, int) GetVertexBuffer(BufferManager bufferManager, CommandBufferScoped cbs)
        {
            Auto<DisposableBuffer> autoBuffer = null;
            int offset = _offset;

            if (_handle != BufferHandle.Null)
            {
                if (NeedsRestride)
                {
                    // Re-pack into an aligned-stride temporary (offset becomes 0).
                    autoBuffer = bufferManager.GetAlignedVertexBuffer(
                        cbs,
                        _handle,
                        _offset,
                        _size,
                        Stride,
                        MetalVertexStrideAlignment);

                    offset = 0;
                }
                else
                {
                    autoBuffer = bufferManager.GetBuffer(_handle, false, out int size);

                    if (_offset >= size)
                    {
                        autoBuffer = null;
                    }
                }
            }

            if (autoBuffer != null)
            {
                int bindSize = NeedsRestride
                    ? (_size / Stride) * MetalStride
                    : _size;

                MTLBuffer buffer = autoBuffer.Get(cbs, offset, Math.Max(bindSize, 1)).Value;

                return (buffer, offset);
            }

            return (new MTLBuffer(IntPtr.Zero), 0);
        }
    }
}
