using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Ryujinx.Graphics.Metal
{
    [SupportedOSPlatform("macos")]
    public static class ObjCNative
    {
        // SharpMetal 1.1.0 has no objc_msgSend overload that marshals MTLViewport / MTLScissorRect
        // structs by value, so its SetViewports/SetScissorRects wrappers pass a garbage pointer
        // (the driver dereferences 0x10 and crashes). Call the ObjC selectors directly with a
        // pinned struct-array pointer instead. libobjc is in the dyld shared cache, so the bare
        // name resolves. x64 SysV ABI: pointer args occupy registers, so (self, sel, ptr, count)
        // maps onto the IMP's (self, sel, MTLViewport*, NSUInteger) parameters correctly.
        [DllImport("libobjc", EntryPoint = "objc_msgSend")]
        public static extern void SetViewports(IntPtr receiver, IntPtr selector, IntPtr viewports, ulong count);

        [DllImport("libobjc", EntryPoint = "objc_msgSend")]
        public static extern void SetScissorRects(IntPtr receiver, IntPtr selector, IntPtr rects, ulong count);

        // CAMetalLayer.setDrawableSize: takes a CGSize (2 doubles = 16 bytes)
        // which fits in 2 SSE registers on x64. Pass (self, sel, width, height) directly
        // as the 3rd/4th arguments map to the IMP's (self, sel, CGSize) via register pairs.
        [DllImport("libobjc", EntryPoint = "objc_msgSend")]
        public static extern void SetDrawableSize(IntPtr receiver, IntPtr selector, double width, double height);
    }
}