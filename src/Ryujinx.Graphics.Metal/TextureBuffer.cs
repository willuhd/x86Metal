using Ryujinx.Common.Memory;
using Ryujinx.Graphics.GAL;
using SharpMetal.Metal;
using System;
using System.Runtime.Versioning;

namespace Ryujinx.Graphics.Metal
{
    [SupportedOSPlatform("macos")]
    class TextureBuffer : TextureBase, ITexture
    {
        private MTLTextureDescriptor _descriptor;
        private BufferHandle _bufferHandle;
        private int _offset;
        private int _size;

        private int _bufferCount;
        private Auto<DisposableBuffer> _buffer;
        private bool _storageDirty = true;

        public TextureBuffer(MTLDevice device, MetalRenderer renderer, Pipeline pipeline, TextureCreateInfo info) : base(device, renderer, pipeline, info)
        {
            MTLPixelFormat pixelFormat = FormatTable.GetFormat(Info.Format);

            // FIX: Crash "MTLTextureDescriptor has invalid pixelFormat (40)" at texture
            // creation (Monopoly gameplay) - the Intel driver rejects descriptors whose
            // pixel format is not in Metal's texel-buffer-capable set. MTLTextureType-
            // TextureBuffer only accepts the 24 integer/float RG formats; packed RGB
            // formats like B5G6R5Unorm (= 40) map 1:1 from the guest format through
            // FormatTable and are invalid here (Vulkan accepts packed formats for
            // buffer views, so this is Metal-only). Translated shaders read texel
            // buffers as texture_buffer<float> regardless of guest format, so R32Float
            // is a safe fallback that keeps creation valid.
            if (!IsTexelBufferFormat(pixelFormat))
            {
                pixelFormat = MTLPixelFormat.R32Float;
            }

            // FIX: Crash "resourceOptions (0x10) must match backing buffer resource options (0x0)"
            // from newTextureWithDescriptor:offset:bytesPerRow: (MTLDebugBuffer assert, MiiEdit).
            // A fresh MTLTextureDescriptor defaults to StorageMode.Managed (0x10) on macOS, but
            // BufferManager always allocates buffers Shared (0x0). The texel-buffer view must
            // match the backing buffer's storage mode, so pin it to Shared explicitly.
            _descriptor = new MTLTextureDescriptor
            {
                PixelFormat = pixelFormat,
                Usage = MTLTextureUsage.ShaderRead | MTLTextureUsage.ShaderWrite,
                TextureType = MTLTextureType.TextureBuffer,
                Width = (ulong)Info.Width,
                Height = 1,
                StorageMode = MTLStorageMode.Shared,
            };

            MtlFormat = pixelFormat;
        }

        // FIX: Formats Metal accepts for MTLTextureTypeTextureBuffer (integer and float
        // RG formats only - no packed/compressed/depth formats). Anything else must be
        // replaced with a fallback before creation, see the ctor.
        private static bool IsTexelBufferFormat(MTLPixelFormat format)
        {
            return format is
                MTLPixelFormat.R8Uint or MTLPixelFormat.R8Sint or
                MTLPixelFormat.R16Uint or MTLPixelFormat.R16Sint or MTLPixelFormat.R16Float or
                MTLPixelFormat.R32Uint or MTLPixelFormat.R32Sint or MTLPixelFormat.R32Float or
                MTLPixelFormat.RG8Uint or MTLPixelFormat.RG8Sint or
                MTLPixelFormat.RG16Uint or MTLPixelFormat.RG16Sint or MTLPixelFormat.RG16Float or
                MTLPixelFormat.RG32Uint or MTLPixelFormat.RG32Sint or MTLPixelFormat.RG32Float or
                MTLPixelFormat.RGBA8Uint or MTLPixelFormat.RGBA8Sint or
                MTLPixelFormat.RGBA16Uint or MTLPixelFormat.RGBA16Sint or MTLPixelFormat.RGBA16Float or
                MTLPixelFormat.RGBA32Uint or MTLPixelFormat.RGBA32Sint or MTLPixelFormat.RGBA32Float;
        }

        public void RebuildStorage(bool write)
        {
            if (!_storageDirty && MtlTexture != IntPtr.Zero)
            {
                return;
            }

            if (MtlTexture != IntPtr.Zero)
            {
                MtlTexture.Dispose();
            }

            if (_buffer == null)
            {
                MtlTexture = default;
            }
            else
            {
                DisposableBuffer buffer = _buffer.Get(Pipeline.Cbs, _offset, _size, write);

                // FIX: Crash at texture creation with no log message - the Intel KBL
                // driver rejects buffer-texture views with width 0:
                // "MTLTextureDescriptor has width of zero" (validateTextureDescriptor
                // at newTextureWithDescriptor:offset:bytesPerRow:). The GPU layer can
                // create buffer textures over ranges smaller than one texel (e.g. a
                // 4-byte range for an 8-byte format), making _size / BytesPerPixel
                // zero. Clamp to a 1-texel view - reads stay in bounds of the backing
                // buffer and the view is never accessed beyond the real range anyway.
                _descriptor.Width = (uint)Math.Max(1, _size / Info.BytesPerPixel);
                MtlTexture = buffer.Value.NewTexture(_descriptor, (ulong)_offset, (ulong)((_size + 255) & ~255));
            }

            _storageDirty = false;
        }

        public void CopyTo(ITexture destination, int firstLayer, int firstLevel)
        {
            throw new NotSupportedException();
        }

        public void CopyTo(ITexture destination, int srcLayer, int dstLayer, int srcLevel, int dstLevel)
        {
            throw new NotSupportedException();
        }

        public void CopyTo(ITexture destination, Extents2D srcRegion, Extents2D dstRegion, bool linearFilter)
        {
            throw new NotSupportedException();
        }

        public ITexture CreateView(TextureCreateInfo info, int firstLayer, int firstLevel)
        {
            throw new NotSupportedException();
        }

        public PinnedSpan<byte> GetData()
        {
            return Renderer.GetBufferData(_bufferHandle, _offset, _size);
        }

        public PinnedSpan<byte> GetData(int layer, int level)
        {
            return GetData();
        }

        public void CopyTo(BufferRange range, int layer, int level, int stride)
        {
            throw new NotImplementedException();
        }

        public void SetData(MemoryOwner<byte> data)
        {
            Renderer.SetBufferData(_bufferHandle, _offset, data.Memory.Span);
            data.Dispose();
        }

        public void SetData(MemoryOwner<byte> data, int layer, int level)
        {
            throw new NotSupportedException();
        }

        public void SetData(MemoryOwner<byte> data, int layer, int level, Rectangle<int> region)
        {
            throw new NotSupportedException();
        }

        public void SetStorage(BufferRange buffer)
        {
            if (_bufferHandle == buffer.Handle &&
                _offset == buffer.Offset &&
                _size == buffer.Size &&
                _bufferCount == Renderer.BufferManager.BufferCount)
            {
                return;
            }

            _bufferHandle = buffer.Handle;
            _offset = buffer.Offset;
            _size = buffer.Size;
            _bufferCount = Renderer.BufferManager.BufferCount;

            _buffer = Renderer.BufferManager.GetBuffer(_bufferHandle, false);
            _storageDirty = true;
        }

        public override void Release()
        {
            _descriptor.Dispose();

            base.Release();
        }
    }
}
