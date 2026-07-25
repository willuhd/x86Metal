using SharpMetal.Foundation;
using SharpMetal.ObjectiveCCore;
using System;
using System.Runtime.Versioning;
using System.Runtime.InteropServices;

namespace Ryujinx.Graphics.Metal
{
    [SupportedOSPlatform("macos")]
    static class StringHelper
    {
        // CoreFoundation imports for creating CFString (toll-free bridged to NSString)
        [DllImport("CoreFoundation", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr CFStringCreateWithCString(IntPtr allocator, byte[] cStr, uint encoding);

        [DllImport("CoreFoundation", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr CFStringCreateWithBytes(IntPtr allocator, byte[] bytes, nuint numBytes, uint encoding, bool isExternalRepresentation);

        // NSString class pointer
        private static readonly IntPtr NSStringClass = new ObjectiveCClass("NSString").NativePtr;

        // Selectors
        private static readonly Selector SelAlloc = "alloc";
        private static readonly Selector SelInitWithBytes = "initWithBytes:length:encoding:";
        // CoreFoundation encoding for UTF-8 (kCFStringEncodingUTF8). NOTE: this is NOT the same
        // value as Foundation's NSUTF8StringEncoding (4); using the wrong constant corrupts the
        // decoded string (injects bidirectional control characters).
        private const uint kCFStringEncodingUTF8 = 0x08000100;

        public static NSString NSString(string source)
        {
            if (source == null)
            {
                source = "";
            }

            // Convert to UTF-8 bytes
            byte[] utf8Bytes = System.Text.Encoding.UTF8.GetBytes(source);

            // Use CoreFoundation to create CFString (toll-free bridged to NSString)
            IntPtr cfString = CFStringCreateWithBytes(IntPtr.Zero, utf8Bytes, (nuint)utf8Bytes.Length, kCFStringEncodingUTF8, false);

            // CFString is toll-free bridged to NSString - we can use it directly
            return new(cfString);
        }

        public static unsafe string String(NSString source)
        {
            char[] sourceBuffer = new char[source.Length];
            fixed (char* pSourceBuffer = sourceBuffer)
            {
                ObjectiveC.bool_objc_msgSend(source,
                    "getCString:maxLength:encoding:",
                    pSourceBuffer,
                    source.MaximumLengthOfBytes(NSStringEncoding.UTF16) + 1,
                    (ulong)NSStringEncoding.UTF16);
            }

            return new string(sourceBuffer);
        }
    }
}