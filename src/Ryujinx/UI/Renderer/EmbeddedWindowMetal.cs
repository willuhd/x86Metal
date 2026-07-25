using System.Runtime.Versioning;

namespace Ryujinx.Ava.UI.Renderer
{
    [SupportedOSPlatform("macos")]
    public class EmbeddedWindowMetal : EmbeddedWindow
    {
        public nint GetMetalLayer => MetalLayer;
    }
}