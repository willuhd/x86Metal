using Ryujinx.Graphics.GAL;

namespace Ryujinx.Graphics.Metal
{
    static class FormatExtensions
    {
        public static bool IsMultisample(this Target target)
        {
            return target == Target.Texture2DMultisample ||
                   target == Target.Texture2DMultisampleArray;
        }

        public static bool IsDepthOrStencil(this Format format)
        {
            switch (format)
            {
                case Format.D16Unorm:
                case Format.D24UnormS8Uint:
                case Format.D32Float:
                case Format.D32FloatS8Uint:
                case Format.S8Uint:
                    return true;
                default:
                    return false;
            }
        }

        public static bool IsSint(this Format format)
        {
            switch (format)
            {
                case Format.R8Sint:
                case Format.R8G8Sint:
                case Format.R8G8B8Sint:
                case Format.R8G8B8A8Sint:
                case Format.R16Sint:
                case Format.R16G16Sint:
                case Format.R16G16B16Sint:
                case Format.R16G16B16A16Sint:
                case Format.R32Sint:
                case Format.R32G32Sint:
                case Format.R32G32B32Sint:
                case Format.R32G32B32A32Sint:
                case Format.R10G10B10A2Sint:
                    return true;
                default:
                    return false;
            }
        }

        public static bool IsUint(this Format format)
        {
            switch (format)
            {
                case Format.R8Uint:
                case Format.R8G8Uint:
                case Format.R8G8B8Uint:
                case Format.R8G8B8A8Uint:
                case Format.R16Uint:
                case Format.R16G16Uint:
                case Format.R16G16B16Uint:
                case Format.R16G16B16A16Uint:
                case Format.R32Uint:
                case Format.R32G32Uint:
                case Format.R32G32B32Uint:
                case Format.R32G32B32A32Uint:
                case Format.R10G10B10A2Uint:
                case Format.S8Uint:
                    return true;
                default:
                    return false;
            }
        }
    }
}