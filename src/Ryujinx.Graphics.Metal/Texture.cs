using Ryujinx.Common.Logging;
using Ryujinx.Common.Memory;
using Ryujinx.Graphics.GAL;
using SharpMetal.Foundation;
using SharpMetal.Metal;
using System;
using System.Runtime.Versioning;

namespace Ryujinx.Graphics.Metal
{
    [SupportedOSPlatform("macos")]
    class Texture : TextureBase, ITexture
    {
        private MTLTexture _identitySwizzleHandle;
        private readonly bool _identityIsDifferent;

        public Texture(MTLDevice device, MetalRenderer renderer, Pipeline pipeline, TextureCreateInfo info) : base(device, renderer, pipeline, info)
        {
            MTLPixelFormat pixelFormat = FormatTable.GetFormat(Info.Format);

            // FIX: Metal validation aborts at dispatch when a compute kernel writes a
            // texture created without MTLTextureUsageShaderWrite, e.g. Monopoly crash
            // "Compute Function(kernelMain): writes texture (cp_i_cb2_48_rg32ui[2])
            // whose usage (0x11) doesn't specify MTLTextureUsageShaderWrite (0x02)" -
            // a bindless image-pool slot used for image load/store. The previous
            // MTLTextureUsage.Unknown left textures un-writable by shaders (it only
            // ever worked because sampling and view creation need no explicit bit).
            // Usage is set conservatively for all formats, mirroring the Vulkan
            // backend's format-driven usage (refs/Ryubing TextureStorage.cs
            // GetImageUsage): ShaderRead|ShaderWrite for everything, RenderTarget for
            // textures used as attachments, and PixelFormatView for the different-
            // format views (e.g. X32Stencil8 view of a D32S8 texture) this backend
            // creates. Extra bits are harmless - a texture is never required to be
            // used for every declared usage.
            MTLTextureDescriptor descriptor = new()
            {
                PixelFormat = pixelFormat,
                Usage = MTLTextureUsage.ShaderRead | MTLTextureUsage.ShaderWrite | MTLTextureUsage.RenderTarget | MTLTextureUsage.PixelFormatView,
                SampleCount = (ulong)Info.Samples,
                TextureType = Info.Target.Convert(),
                Width = (ulong)Info.Width,
                Height = (ulong)Info.Height,
                MipmapLevelCount = (ulong)Info.Levels
            };

            if (Info.Format.IsDepthOrStencil() || Info.Samples > 1)
            {
                descriptor.StorageMode = MTLStorageMode.Private;
            }

            if (info.Target == Target.Texture3D)
            {
                descriptor.Depth = (ulong)Info.Depth;
            }
            else if (info.Target != Target.Cubemap)
            {
                if (info.Target == Target.CubemapArray)
                {
                    descriptor.ArrayLength = (ulong)(Info.Depth / 6);
                }
                else
                {
                    descriptor.ArrayLength = (ulong)Info.Depth;
                }
            }

            MTLTextureSwizzleChannels swizzle = GetSwizzle(info, descriptor.PixelFormat);

            _identitySwizzleHandle = Device.NewTexture(descriptor);

            if (SwizzleIsIdentity(swizzle))
            {
                MtlTexture = _identitySwizzleHandle;
            }
            else
            {
                MtlTexture = CreateDefaultView(_identitySwizzleHandle, swizzle, descriptor);
                _identityIsDifferent = true;
            }

            MtlFormat = pixelFormat;
            descriptor.Dispose();
        }

        public Texture(MTLDevice device, MetalRenderer renderer, Pipeline pipeline, TextureCreateInfo info, MTLTexture sourceTexture, int firstLayer, int firstLevel) : base(device, renderer, pipeline, info)
        {
            MTLPixelFormat pixelFormat = FormatTable.GetFormat(Info.Format);

            if (info.DepthStencilMode == DepthStencilMode.Stencil)
            {
                pixelFormat = pixelFormat switch
                {
                    MTLPixelFormat.Depth32FloatStencil8 => MTLPixelFormat.X32Stencil8,
                    MTLPixelFormat.Depth24UnormStencil8 => MTLPixelFormat.X24Stencil8,
                    _ => pixelFormat
                };
            }

            MTLTextureType textureType = Info.Target.Convert();
            NSRange levels;
            levels.location = (ulong)firstLevel;
            levels.length = (ulong)Info.Levels;
            NSRange slices;
            slices.location = (ulong)firstLayer;
            slices.length = textureType == MTLTextureType.Type3D ? 1 : (ulong)info.GetDepthOrLayers();

            MTLTextureSwizzleChannels swizzle = GetSwizzle(info, pixelFormat);

            _identitySwizzleHandle = sourceTexture.NewTextureView(pixelFormat, textureType, levels, slices);

            if (SwizzleIsIdentity(swizzle))
            {
                MtlTexture = _identitySwizzleHandle;
            }
            else
            {
                MtlTexture = sourceTexture.NewTextureView(pixelFormat, textureType, levels, slices, swizzle);
                _identityIsDifferent = true;
            }

            MtlFormat = pixelFormat;
            FirstLayer = firstLayer;
            FirstLevel = firstLevel;
        }

        public override MTLTexture GetIdentityHandle()
        {
            return _identitySwizzleHandle;
        }

        public void PopulateRenderPassAttachment(MTLRenderPassColorAttachmentDescriptor descriptor)
        {
            descriptor.Texture = _identitySwizzleHandle;
        }

        private MTLTexture CreateDefaultView(MTLTexture texture, MTLTextureSwizzleChannels swizzle, MTLTextureDescriptor descriptor)
        {
            NSRange levels;
            levels.location = 0;
            levels.length = (ulong)Info.Levels;
            NSRange slices;
            slices.location = 0;
            slices.length = Info.Target == Target.Texture3D ? 1 : (ulong)Info.GetDepthOrLayers();

            return texture.NewTextureView(descriptor.PixelFormat, descriptor.TextureType, levels, slices, swizzle);
        }

        private bool SwizzleIsIdentity(MTLTextureSwizzleChannels swizzle)
        {
            return swizzle.red == MTLTextureSwizzle.Red &&
                   swizzle.green == MTLTextureSwizzle.Green &&
                   swizzle.blue == MTLTextureSwizzle.Blue &&
                   swizzle.alpha == MTLTextureSwizzle.Alpha;
        }

        private MTLTextureSwizzleChannels GetSwizzle(TextureCreateInfo info, MTLPixelFormat pixelFormat)
        {
            MTLTextureSwizzle swizzleR = Info.SwizzleR.Convert();
            MTLTextureSwizzle swizzleG = Info.SwizzleG.Convert();
            MTLTextureSwizzle swizzleB = Info.SwizzleB.Convert();
            MTLTextureSwizzle swizzleA = Info.SwizzleA.Convert();

            if (info.Format == Format.R5G5B5A1Unorm ||
                info.Format == Format.R5G5B5X1Unorm ||
                info.Format == Format.R5G6B5Unorm)
            {
                (swizzleB, swizzleR) = (swizzleR, swizzleB);
            }
            else if (pixelFormat == MTLPixelFormat.ABGR4Unorm || info.Format == Format.A1B5G5R5Unorm)
            {
                MTLTextureSwizzle tempB = swizzleB;
                MTLTextureSwizzle tempA = swizzleA;

                swizzleB = swizzleG;
                swizzleA = swizzleR;
                swizzleR = tempA;
                swizzleG = tempB;
            }

            return new MTLTextureSwizzleChannels
            {
                red = swizzleR,
                green = swizzleG,
                blue = swizzleB,
                alpha = swizzleA
            };
        }

        public void CopyTo(ITexture destination, int firstLayer, int firstLevel)
        {
            CommandBufferScoped cbs = Pipeline.Cbs;

            TextureBase src = this;
            TextureBase dst = (TextureBase)destination;

            if (!Valid || !dst.Valid)
            {
                return;
            }

            MTLTexture srcImage = GetHandle();
            MTLTexture dstImage = dst.GetHandle();

            if (!dst.Info.Target.IsMultisample() && Info.Target.IsMultisample())
            {
                // int layers = Math.Min(Info.GetLayers(), dst.Info.GetLayers() - firstLayer);

                // _gd.HelperShader.CopyMSToNonMS(_gd, cbs, src, dst, 0, firstLayer, layers);
            }
            else if (dst.Info.Target.IsMultisample() && !Info.Target.IsMultisample())
            {
                // int layers = Math.Min(Info.GetLayers(), dst.Info.GetLayers() - firstLayer);

                // _gd.HelperShader.CopyNonMSToMS(_gd, cbs, src, dst, 0, firstLayer, layers);
            }
            else if (dst.Info.BytesPerPixel != Info.BytesPerPixel)
            {
                // int layers = Math.Min(Info.GetLayers(), dst.Info.GetLayers() - firstLayer);
                // int levels = Math.Min(Info.Levels, dst.Info.Levels - firstLevel);

                // _gd.HelperShader.CopyIncompatibleFormats(_gd, cbs, src, dst, 0, firstLayer, 0, firstLevel, layers, levels);
            }
            else if (src.Info.Format.IsDepthOrStencil() != dst.Info.Format.IsDepthOrStencil())
            {
                // int layers = Math.Min(Info.GetLayers(), dst.Info.GetLayers() - firstLayer);
                // int levels = Math.Min(Info.Levels, dst.Info.Levels - firstLevel);

                // TODO: depth copy?
                // _gd.HelperShader.CopyColor(_gd, cbs, src, dst, 0, firstLayer, 0, FirstLevel, layers, levels);
            }
            else
            {
                TextureCopy.Copy(
                    cbs,
                    srcImage,
                    dstImage,
                    src.Info,
                    dst.Info,
                    0,
                    firstLayer,
                    0,
                    firstLevel);
            }
        }

        public void CopyTo(ITexture destination, int srcLayer, int dstLayer, int srcLevel, int dstLevel)
        {
            CommandBufferScoped cbs = Pipeline.Cbs;

            TextureBase src = this;
            TextureBase dst = (TextureBase)destination;

            if (!Valid || !dst.Valid)
            {
                return;
            }

            MTLTexture srcImage = GetHandle();
            MTLTexture dstImage = dst.GetHandle();

            if (!dst.Info.Target.IsMultisample() && Info.Target.IsMultisample())
            {
                // _gd.HelperShader.CopyMSToNonMS(_gd, cbs, src, dst, srcLayer, dstLayer, 1);
            }
            else if (dst.Info.Target.IsMultisample() && !Info.Target.IsMultisample())
            {
                // _gd.HelperShader.CopyNonMSToMS(_gd, cbs, src, dst, srcLayer, dstLayer, 1);
            }
            else if (dst.Info.BytesPerPixel != Info.BytesPerPixel)
            {
                // _gd.HelperShader.CopyIncompatibleFormats(_gd, cbs, src, dst, srcLayer, dstLayer, srcLevel, dstLevel, 1, 1);
            }
            else if (src.Info.Format.IsDepthOrStencil() != dst.Info.Format.IsDepthOrStencil())
            {
                // _gd.HelperShader.CopyColor(_gd, cbs, src, dst, srcLayer, dstLayer, srcLevel, dstLevel, 1, 1);
            }
            else
            {
                TextureCopy.Copy(
                    cbs,
                    srcImage,
                    dstImage,
                    src.Info,
                    dst.Info,
                    srcLayer,
                    dstLayer,
                    srcLevel,
                    dstLevel,
                    1,
                    1);
            }
        }

        public void CopyTo(ITexture destination, Extents2D srcRegion, Extents2D dstRegion, bool linearFilter)
        {
            if (!Renderer.CommandBufferPool.OwnedByCurrentThread)
            {
                Logger.Warning?.PrintMsg(LogClass.Gpu, "Metal doesn't currently support scaled blit on background thread.");

                return;
            }

            Texture dst = (Texture)destination;

            bool isDepthOrStencil = dst.Info.Format.IsDepthOrStencil();

            Pipeline.Blit(this, dst, srcRegion, dstRegion, isDepthOrStencil, linearFilter);
        }

        public void CopyTo(BufferRange range, int layer, int level, int stride)
        {
            CommandBufferScoped cbs = Pipeline.Cbs;

            int outSize = Info.GetMipSize(level);
            int hostSize = GetBufferDataLength(outSize);

            int offset = range.Offset;

            Auto<DisposableBuffer> autoBuffer = Renderer.BufferManager.GetBuffer(range.Handle, true);
            MTLBuffer mtlBuffer = autoBuffer.Get(cbs, range.Offset, outSize).Value;

            if (IsCombinedDepthStencil())
            {
                // Combined depth-stencil readback must be split into planes and
                // re-interleaved (see CopyToBufferDepthStencil).
                CopyToBufferDepthStencil(cbs, mtlBuffer, range.Offset, outSize, hostSize, layer, level);
                return;
            }

            if (PrepareOutputBuffer(cbs, hostSize, mtlBuffer, out MTLBuffer copyToBuffer, out BufferHolder tempCopyHolder))
            {
                offset = 0;
            }

            CopyFromOrToBuffer(cbs, copyToBuffer, MtlTexture, hostSize, true, layer, level, 1, 1, singleSlice: true, offset, stride);

            if (tempCopyHolder != null)
            {
                CopyDataToOutputBuffer(cbs, tempCopyHolder, autoBuffer, hostSize, range.Offset);
                tempCopyHolder.Dispose();
            }
        }

        public ITexture CreateView(TextureCreateInfo info, int firstLayer, int firstLevel)
        {
            return new Texture(Device, Renderer, Pipeline, info, _identitySwizzleHandle, firstLayer, firstLevel);
        }

        private void CopyDataToBuffer(Span<byte> storage, ReadOnlySpan<byte> input)
        {
            if (NeedsD24S8Conversion())
            {
                FormatConverter.ConvertD24S8ToD32FS8(storage, input);
                return;
            }

            input.CopyTo(storage);
        }

        private ReadOnlySpan<byte> GetDataFromBuffer(ReadOnlySpan<byte> storage, int size, Span<byte> output)
        {
            if (NeedsD24S8Conversion())
            {
                if (output.IsEmpty)
                {
                    output = new byte[GetBufferDataLength(size)];
                }

                FormatConverter.ConvertD32FS8ToD24S8(output, storage);
                return output;
            }

            return storage;
        }

        private bool PrepareOutputBuffer(CommandBufferScoped cbs, int hostSize, MTLBuffer target, out MTLBuffer copyTarget, out BufferHolder copyTargetHolder)
        {
            if (NeedsD24S8Conversion())
            {
                copyTargetHolder = Renderer.BufferManager.Create(hostSize);
                copyTarget = copyTargetHolder.GetBuffer().Get(cbs, 0, hostSize).Value;

                return true;
            }

            copyTarget = target;
            copyTargetHolder = null;

            return false;
        }

        private void CopyDataToOutputBuffer(CommandBufferScoped cbs, BufferHolder hostData, Auto<DisposableBuffer> copyTarget, int hostSize, int dstOffset)
        {
            if (NeedsD24S8Conversion())
            {
                Renderer.HelperShader.ConvertD32S8ToD24S8(cbs, hostData, copyTarget, hostSize / (2 * sizeof(int)), dstOffset);
            }
        }

        private bool NeedsD24S8Conversion()
        {
            return FormatTable.IsD24S8(Info.Format) && MtlFormat == MTLPixelFormat.Depth32FloatStencil8;
        }

        // FIX: Metal rejects blits with MTLBlitOptionNone (the default) into or out of
        // COMBINED depth-stencil textures - Monopoly crashes with
        // "option (MTLBlitOptionNone) is not a valid MTLBlitOption for destinationTexture
        // with pixel format MTLPixelFormatDepth32Float_Stencil8" on texture upload.
        // Combined formats must be copied one component at a time, so all DS uploads/
        // readbacks are split into a depth plane and a stencil plane, each blitted with
        // its own MTLBlitOption. Vulkan/GL upload interleaved D32S8 in one copy, which
        // is why upstream (Ryujinx.Graphics.Gpu) has no such code. Guest interleaved
        // layout matches host layout (stencil byte at offset 4 for D32S8, byte 3 for
        // D24S8 - see FormatConverter).
        internal bool IsCombinedDepthStencil()
        {
            return MtlFormat is MTLPixelFormat.Depth32FloatStencil8 or MTLPixelFormat.Depth24UnormStencil8;
        }

        private bool IsD24Combined()
        {
            return MtlFormat == MTLPixelFormat.Depth24UnormStencil8;
        }

        private int GetDepthBytesPerTexel()
        {
            return IsD24Combined() ? 3 : 4;
        }

        // Uploads interleaved depth-stencil rows (padded to inputRowStride) by splitting
        // them into a depth plane and a stencil plane and blitting each with the matching
        // MTLBlitOption. Depth-stencil textures are never 3D, so depth is always 1 slice.
        private void CopyDepthStencilToTexture(
            MTLBlitCommandEncoder blit,
            ReadOnlySpan<byte> data,
            int width, int height,
            int layer, int level,
            int inputRowStride,
            MTLOrigin origin)
        {
            int depthBytesPerTexel = GetDepthBytesPerTexel();
            int depthStride = width * depthBytesPerTexel;
            int stencilStride = width;
            int depthSize = depthStride * height;
            int stencilSize = stencilStride * height;

            using BufferHolder depthHolder = Renderer.BufferManager.Create(depthSize);
            using BufferHolder stencilHolder = Renderer.BufferManager.Create(stencilSize);

            if (IsD24Combined())
            {
                FormatConverter.SplitD24S8(depthHolder.GetDataStorage(0, depthSize), stencilHolder.GetDataStorage(0, stencilSize), data, width, height, inputRowStride);
            }
            else
            {
                FormatConverter.SplitD32S8(depthHolder.GetDataStorage(0, depthSize), stencilHolder.GetDataStorage(0, stencilSize), data, width, height, inputRowStride);
            }

            MTLBuffer depthBuffer = depthHolder.GetBuffer().Get(Pipeline.Cbs).Value;
            MTLBuffer stencilBuffer = stencilHolder.GetBuffer().Get(Pipeline.Cbs).Value;

            blit.CopyFromBuffer(
                depthBuffer, 0, (ulong)depthStride, (ulong)depthSize,
                new MTLSize { width = (ulong)width, height = (ulong)height, depth = 1 },
                MtlTexture, (ulong)layer, (ulong)level, origin,
                MTLBlitOption.DepthFromDepthStencil);

            blit.CopyFromBuffer(
                stencilBuffer, 0, (ulong)stencilStride, (ulong)stencilSize,
                new MTLSize { width = (ulong)width, height = (ulong)height, depth = 1 },
                MtlTexture, (ulong)layer, (ulong)level, origin,
                MTLBlitOption.StencilFromDepthStencil);
        }

        // Readback counterpart of CopyDepthStencilToTexture: copies the depth plane and
        // stencil plane of each mip/layer into dstBuffer at split offsets (depth plane
        // first, then the stencil plane after it). The buffer must be interleaved back
        // on the CPU (InterleaveDepthStencil) once the GPU work completes.
        internal void CopyDepthStencilPlanesToBuffer(
            CommandBufferScoped cbs,
            MTLBuffer dstBuffer,
            int dstLayer, int dstLevel, int dstLayers, int dstLevels, bool singleSlice)
        {
            MTLBlitCommandEncoder blit = cbs.Encoders.EnsureBlitEncoder();

            int layers = singleSlice ? 1 : dstLayers;
            int depthBytesPerTexel = GetDepthBytesPerTexel();

            int stencilBase = 0;

            for (int oLevel = 0; oLevel < dstLevels; oLevel++)
            {
                int level = oLevel + dstLevel;
                stencilBase += Math.Max(1, Info.Width >> level) * Math.Max(1, Info.Height >> level) * depthBytesPerTexel * layers;
            }

            int depthOffset = 0;
            int stencilOffset = stencilBase;

            for (int oLevel = 0; oLevel < dstLevels; oLevel++)
            {
                int level = oLevel + dstLevel;
                int width = Math.Max(1, Info.Width >> level);
                int height = Math.Max(1, Info.Height >> level);
                int depthSize = width * height * depthBytesPerTexel;
                int stencilSize = width * height;

                for (int oLayer = 0; oLayer < layers; oLayer++)
                {
                    int layer = dstLayer + oLayer;

                    blit.CopyFromTexture(
                        MtlTexture, (ulong)layer, (ulong)level,
                        new MTLOrigin(), new MTLSize { width = (ulong)width, height = (ulong)height, depth = 1 },
                        dstBuffer, (ulong)depthOffset, (ulong)(width * depthBytesPerTexel), (ulong)depthSize,
                        MTLBlitOption.DepthFromDepthStencil);

                    blit.CopyFromTexture(
                        MtlTexture, (ulong)layer, (ulong)level,
                        new MTLOrigin(), new MTLSize { width = (ulong)width, height = (ulong)height, depth = 1 },
                        dstBuffer, (ulong)stencilOffset, (ulong)width, (ulong)stencilSize,
                        MTLBlitOption.StencilFromDepthStencil);

                    depthOffset += depthSize;
                    stencilOffset += stencilSize;
                }
            }
        }

        // CPU counterpart of CopyDepthStencilPlanesToBuffer: re-interleaves the planes
        // (stored at split offsets in storage) back into the host layout the callers
        // expect. Must only run after the plane-copy GPU work has completed.
        internal void InterleaveDepthStencil(BufferHolder storage, int size, int dstLayer, int dstLevel, int dstLayers, int dstLevels, bool singleSlice)
        {
            int layers = singleSlice ? 1 : dstLayers;
            int depthBytesPerTexel = GetDepthBytesPerTexel();
            bool isD24 = IsD24Combined();

            int stencilBase = 0;

            for (int oLevel = 0; oLevel < dstLevels; oLevel++)
            {
                int level = oLevel + dstLevel;
                stencilBase += Math.Max(1, Info.Width >> level) * Math.Max(1, Info.Height >> level) * depthBytesPerTexel * layers;
            }

            Span<byte> planes = storage.GetDataStorage(0, size);
            Span<byte> depthPlane = planes[..stencilBase];
            Span<byte> stencilPlane = planes.Slice(stencilBase, size - stencilBase);

            byte[] temp = new byte[size];
            Span<byte> output = temp;

            int depthOffset = 0;
            int stencilOffset = 0;
            int outputOffset = 0;

            for (int oLevel = 0; oLevel < dstLevels; oLevel++)
            {
                int level = oLevel + dstLevel;
                int width = Math.Max(1, Info.Width >> level);
                int height = Math.Max(1, Info.Height >> level);
                int mipSize = Info.GetMipSize2D(level);

                for (int oLayer = 0; oLayer < layers; oLayer++)
                {
                    if (isD24)
                    {
                        FormatConverter.InterleaveD24S8(output.Slice(outputOffset, mipSize), depthPlane.Slice(depthOffset, width * height * 3), stencilPlane.Slice(stencilOffset, width * height), width, height, mipSize);
                    }
                    else
                    {
                        FormatConverter.InterleaveD32S8(output.Slice(outputOffset, mipSize), depthPlane.Slice(depthOffset, width * height * 4), stencilPlane.Slice(stencilOffset, width * height), width, height, mipSize);
                    }

                    depthOffset += width * height * depthBytesPerTexel;
                    stencilOffset += width * height;
                    outputOffset += mipSize;
                }
            }

            output.CopyTo(storage.GetDataStorage(0, size));
        }

        // FIX: CopyTo(BufferRange) readback for combined depth-stencil textures. The
        // planes are blitted into a temp staging buffer first, all commands are flushed
        // so they are complete, the planes are re-interleaved on the CPU (the staging
        // buffer is Shared storage) and the result is copied to the target buffer. For
        // D24S8 guest textures stored as D32S8 the interleaved data is additionally
        // converted to the guest D24S8 layout on the CPU (FormatConverter).
        private void CopyToBufferDepthStencil(CommandBufferScoped cbs, MTLBuffer target, int targetOffset, int outSize, int hostSize, int layer, int level)
        {
            int depthBytesPerTexel = GetDepthBytesPerTexel();
            int width = Math.Max(1, Info.Width >> level);
            int height = Math.Max(1, Info.Height >> level);
            int depthSize = width * height * depthBytesPerTexel;
            int stencilSize = width * height;

            using BufferHolder temp = Renderer.BufferManager.Create(depthSize + stencilSize);
            MTLBuffer tempBuffer = temp.GetBuffer().Get(cbs).Value;

            CopyDepthStencilPlanesToBuffer(cbs, tempBuffer, layer, level, 1, 1, singleSlice: true);

            Renderer.FlushAllCommands();

            Span<byte> planes = temp.GetDataStorage(0, depthSize + stencilSize);

            byte[] result = new byte[hostSize];
            Span<byte> output = result;

            if (IsD24Combined())
            {
                FormatConverter.InterleaveD24S8(output, planes[..depthSize], planes.Slice(depthSize, stencilSize), width, height, Info.GetMipStride(level));
            }
            else
            {
                FormatConverter.InterleaveD32S8(output, planes[..depthSize], planes.Slice(depthSize, stencilSize), width, height, Info.GetMipStride(level));
            }

            if (NeedsD24S8Conversion())
            {
                byte[] guestLayout = new byte[outSize];
                FormatConverter.ConvertD32FS8ToD24S8(guestLayout, output);
                result = guestLayout;
            }

            temp.SetDataUnchecked(0, result);

            using (CommandBufferScoped cbs2 = Renderer.CommandBufferPool.Rent())
            {
                cbs2.Encoders.EnsureBlitEncoder().CopyFromBuffer(tempBuffer, 0, target, (ulong)targetOffset, (ulong)result.Length);
            }
        }

        public void CopyFromOrToBuffer(
            CommandBufferScoped cbs,
            MTLBuffer buffer,
            MTLTexture image,
            int size,
            bool to,
            int dstLayer,
            int dstLevel,
            int dstLayers,
            int dstLevels,
            bool singleSlice,
            int offset = 0,
            int stride = 0)
        {
            MTLBlitCommandEncoder blitCommandEncoder = cbs.Encoders.EnsureBlitEncoder();

            bool is3D = Info.Target == Target.Texture3D;
            int width = Math.Max(1, Info.Width >> dstLevel);
            int height = Math.Max(1, Info.Height >> dstLevel);
            int depth = is3D && !singleSlice ? Math.Max(1, Info.Depth >> dstLevel) : 1;
            int layers = dstLayers;
            int levels = dstLevels;

            for (int oLevel = 0; oLevel < levels; oLevel++)
            {
                int level = oLevel + dstLevel;
                int mipSize = Info.GetMipSize2D(level);

                int mipSizeLevel = GetBufferDataLength(is3D && !singleSlice
                    ? Info.GetMipSize(level)
                    : mipSize * dstLayers);

                int endOffset = offset + mipSizeLevel;

                if ((uint)endOffset > (uint)size)
                {
                    break;
                }

                for (int oLayer = 0; oLayer < layers; oLayer++)
                {
                    int layer = !is3D ? dstLayer + oLayer : 0;
                    int z = is3D ? dstLayer + oLayer : 0;

                    if (to)
                    {
                        blitCommandEncoder.CopyFromTexture(
                            image,
                            (ulong)layer,
                            (ulong)level,
                            new MTLOrigin { z = (ulong)z },
                            new MTLSize { width = (ulong)width, height = (ulong)height, depth = 1 },
                            buffer,
                            (ulong)offset,
                            (ulong)Info.GetMipStride(level),
                            (ulong)mipSize
                        );
                    }
                    else
                    {
                        blitCommandEncoder.CopyFromBuffer(
                            buffer,
                            (ulong)offset,
                            (ulong)Info.GetMipStride(level),
                            (ulong)mipSize,
                            new MTLSize { width = (ulong)width, height = (ulong)height, depth = 1 },
                            image,
                            (ulong)(layer + oLayer),
                            (ulong)level,
                            new MTLOrigin { z = (ulong)z }
                        );
                    }

                    offset += mipSize;
                }

                width = Math.Max(1, width >> 1);
                height = Math.Max(1, height >> 1);

                if (Info.Target == Target.Texture3D)
                {
                    depth = Math.Max(1, depth >> 1);
                }
            }
        }

        private ReadOnlySpan<byte> GetData(CommandBufferPool cbp, PersistentFlushBuffer flushBuffer)
        {
            int size = 0;

            for (int level = 0; level < Info.Levels; level++)
            {
                size += Info.GetMipSize(level);
            }

            size = GetBufferDataLength(size);

            Span<byte> result = flushBuffer.GetTextureData(cbp, this, size);

            return GetDataFromBuffer(result, size, result);
        }

        private ReadOnlySpan<byte> GetData(CommandBufferPool cbp, PersistentFlushBuffer flushBuffer, int layer, int level)
        {
            int size = GetBufferDataLength(Info.GetMipSize(level));

            Span<byte> result = flushBuffer.GetTextureData(cbp, this, size, layer, level);

            return GetDataFromBuffer(result, size, result);
        }

        public PinnedSpan<byte> GetData()
        {
            BackgroundResource resources = Renderer.BackgroundResources.Get();

            if (Renderer.CommandBufferPool.OwnedByCurrentThread)
            {
                Renderer.FlushAllCommands();

                return PinnedSpan<byte>.UnsafeFromSpan(GetData(Renderer.CommandBufferPool, resources.GetFlushBuffer()));
            }

            return PinnedSpan<byte>.UnsafeFromSpan(GetData(resources.GetPool(), resources.GetFlushBuffer()));
        }

        public PinnedSpan<byte> GetData(int layer, int level)
        {
            BackgroundResource resources = Renderer.BackgroundResources.Get();

            if (Renderer.CommandBufferPool.OwnedByCurrentThread)
            {
                Renderer.FlushAllCommands();

                return PinnedSpan<byte>.UnsafeFromSpan(GetData(Renderer.CommandBufferPool, resources.GetFlushBuffer(), layer, level));
            }

            return PinnedSpan<byte>.UnsafeFromSpan(GetData(resources.GetPool(), resources.GetFlushBuffer(), layer, level));
        }

        public void SetData(MemoryOwner<byte> data)
        {
            MTLBlitCommandEncoder blitCommandEncoder = Pipeline.GetOrCreateBlitEncoder();

            Span<byte> dataSpan = data.Memory.Span;

            if (IsCombinedDepthStencil())
            {
                // Split into depth/stencil planes per mip/layer - blitting interleaved
                // data into a combined depth-stencil texture is not allowed by Metal.
                if (NeedsD24S8Conversion())
                {
                    // FIX: Guest D24S8 data (4 bpp) is stored as host D32S8 (8 bpp) on
                    // devices without D24S8 support - convert to the host layout before
                    // splitting, otherwise SplitD32S8 reads past the (4 bpp) input and
                    // throws ArgumentOutOfRangeException. Same conversion CopyDataToBuffer
                    // does for the layer/level SetData path.
                    byte[] hostLayout = new byte[GetBufferDataLength(dataSpan.Length)];
                    FormatConverter.ConvertD24S8ToD32FS8(hostLayout, dataSpan);
                    dataSpan = hostLayout;
                }

                int dataOffset = 0;

                for (int level = 0; level < Info.Levels; level++)
                {
                    int mipSize = GetBufferDataLength(Info.GetMipSize2D(level));

                    if ((uint)(dataOffset + mipSize) > (uint)dataSpan.Length)
                    {
                        return;
                    }

                    int mipWidth = Math.Max(1, Info.Width >> level);
                    int mipHeight = Math.Max(1, Info.Height >> level);

                    for (int layer = 0; layer < Info.GetLayers(); layer++)
                    {
                        CopyDepthStencilToTexture(
                            blitCommandEncoder,
                            dataSpan.Slice(dataOffset, mipSize),
                            mipWidth, mipHeight,
                            layer, level,
                            GetBufferDataLength(Info.GetMipStride(level)),
                            new MTLOrigin());

                        dataOffset += mipSize;
                    }
                }

                return;
            }

            BufferHolder buffer = Renderer.BufferManager.Create(dataSpan.Length);
            buffer.SetDataUnchecked(0, dataSpan);
            MTLBuffer mtlBuffer = buffer.GetBuffer(false).Get(Pipeline.Cbs).Value;

            int width = Info.Width;
            int height = Info.Height;
            int depth = Info.Depth;
            int levels = Info.Levels;
            int layers = Info.GetLayers();
            bool is3D = Info.Target == Target.Texture3D;

            int offset = 0;

            for (int level = 0; level < levels; level++)
            {
                int mipSize = Info.GetMipSize2D(level);
                int endOffset = offset + mipSize;

                if ((uint)endOffset > (uint)dataSpan.Length)
                {
                    return;
                }

                for (int layer = 0; layer < layers; layer++)
                {
                    blitCommandEncoder.CopyFromBuffer(
                        mtlBuffer,
                        (ulong)offset,
                        (ulong)Info.GetMipStride(level),
                        (ulong)mipSize,
                        new MTLSize { width = (ulong)width, height = (ulong)height, depth = is3D ? (ulong)depth : 1 },
                        MtlTexture,
                        (ulong)layer,
                        (ulong)level,
                        new MTLOrigin()
                    );

                    offset += mipSize;
                }

                width = Math.Max(1, width >> 1);
                height = Math.Max(1, height >> 1);

                if (is3D)
                {
                    depth = Math.Max(1, depth >> 1);
                }
            }

            // Cleanup
            buffer.Dispose();
        }

        private void SetData(ReadOnlySpan<byte> data, int layer, int level, int layers, int levels, bool singleSlice)
        {
            int bufferDataLength = GetBufferDataLength(data.Length);

            using BufferHolder bufferHolder = Renderer.BufferManager.Create(bufferDataLength);

            // TODO: loadInline logic

            CommandBufferScoped cbs = Pipeline.Cbs;

            CopyDataToBuffer(bufferHolder.GetDataStorage(0, bufferDataLength), data);

            if (IsCombinedDepthStencil())
            {
                // Split into depth/stencil planes - the staging data (already converted
                // to host layout by CopyDataToBuffer) is interleaved, which Metal cannot
                // blit into a combined depth-stencil texture.
                MTLBlitCommandEncoder blit = cbs.Encoders.EnsureBlitEncoder();
                Span<byte> storage = bufferHolder.GetDataStorage(0, bufferDataLength);
                int offset = 0;

                for (int oLevel = 0; oLevel < levels; oLevel++)
                {
                    int dstLevel = oLevel + level;
                    int mipSize = GetBufferDataLength(Info.GetMipSize2D(dstLevel));
                    int mipSizeLevel = mipSize * layers;

                    if ((uint)(offset + mipSizeLevel) > (uint)bufferDataLength)
                    {
                        break;
                    }

                    int mipWidth = Math.Max(1, Info.Width >> dstLevel);
                    int mipHeight = Math.Max(1, Info.Height >> dstLevel);

                    for (int oLayer = 0; oLayer < layers; oLayer++)
                    {
                        CopyDepthStencilToTexture(
                            blit,
                            storage.Slice(offset + oLayer * mipSize, mipSize),
                            mipWidth, mipHeight,
                            layer + oLayer, dstLevel,
                            GetBufferDataLength(Info.GetMipStride(dstLevel)),
                            new MTLOrigin());
                    }

                    offset += mipSizeLevel;
                }

                return;
            }

            MTLBuffer buffer = bufferHolder.GetBuffer().Get(cbs).Value;
            MTLTexture image = GetHandle();

            CopyFromOrToBuffer(cbs, buffer, image, bufferDataLength, false, layer, level, layers, levels, singleSlice);
        }

        public void SetData(MemoryOwner<byte> data, int layer, int level)
        {
            SetData(data.Memory.Span, layer, level, 1, 1, singleSlice: true);

            data.Dispose();
        }

        public void SetData(MemoryOwner<byte> data, int layer, int level, Rectangle<int> region)
        {
            MTLBlitCommandEncoder blitCommandEncoder = Pipeline.GetOrCreateBlitEncoder();

            ulong bytesPerRow = (ulong)Info.GetMipStride(level);
            ulong bytesPerImage = 0;
            if (MtlTexture.TextureType == MTLTextureType.Type3D)
            {
                bytesPerImage = bytesPerRow * (ulong)Info.Height;
            }

            Span<byte> dataSpan = data.Memory.Span;

            if (IsCombinedDepthStencil())
            {
                // Split into depth/stencil planes - blitting interleaved region data
                // into a combined depth-stencil texture is not allowed by Metal.
                Span<byte> regionData = dataSpan;

                if (NeedsD24S8Conversion())
                {
                    // Convert guest D24S8 (4 bpp) region data to host D32S8 (8 bpp)
                    // before splitting, like CopyDataToBuffer does (see SetData).
                    byte[] hostLayout = new byte[GetBufferDataLength(dataSpan.Length)];
                    FormatConverter.ConvertD24S8ToD32FS8(hostLayout, dataSpan);
                    regionData = hostLayout;
                }

                CopyDepthStencilToTexture(
                    blitCommandEncoder,
                    regionData,
                    region.Width, region.Height,
                    layer, level,
                    GetBufferDataLength(Info.GetMipStride(level)),
                    new MTLOrigin { x = (ulong)region.X, y = (ulong)region.Y });

                return;
            }

            BufferHolder buffer = Renderer.BufferManager.Create(dataSpan.Length);
            buffer.SetDataUnchecked(0, dataSpan);
            MTLBuffer mtlBuffer = buffer.GetBuffer(false).Get(Pipeline.Cbs).Value;

            blitCommandEncoder.CopyFromBuffer(
                mtlBuffer,
                0,
                bytesPerRow,
                bytesPerImage,
                new MTLSize { width = (ulong)region.Width, height = (ulong)region.Height, depth = 1 },
                MtlTexture,
                (ulong)layer,
                (ulong)level,
                new MTLOrigin { x = (ulong)region.X, y = (ulong)region.Y }
            );

            // Cleanup
            buffer.Dispose();
        }

        private int GetBufferDataLength(int length)
        {
            if (NeedsD24S8Conversion())
            {
                return length * 2;
            }

            return length;
        }

        public void SetStorage(BufferRange buffer)
        {
            throw new NotImplementedException();
        }

        public override void Release()
        {
            if (_identityIsDifferent)
            {
                _identitySwizzleHandle.Dispose();
            }

            base.Release();
        }
    }
}
