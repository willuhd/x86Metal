#!/bin/zsh
set -euo pipefail

echo "x86Metal build pipeline by willuhd"

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
BUILD="$ROOT/test/build"
PUBLISH="$BUILD/publish_x64"

echo "\n1. Restoring packages"
echo "=====================\n\n"
dotnet restore

echo "\n2. Publishing x64 binary"
echo "========================\n\n"
dotnet publish "$ROOT/src/Ryujinx" \
    -c Release \
    -r osx-x64 \
    -o "$PUBLISH" \
    --self-contained true \
    -p:DebugType=embedded \
    -p:Version=1.0.0-dev \
    -p:SourceRevisionId=local

echo "\n3. Removing aarch64-only JIT dylib"
echo "===================================\n\n"
rm -rf "$PUBLISH/libarmeilleure-jitsupport.dylib"

echo "\n4. Headerpad workaround for libspirv-cross.dylib"
echo "================================================\n\n"
# Silk.NET.SPIRV.Cross.Native ships libspirv-cross.dylib without enough headerpad
# for install_name_tool. Move it out, bundle, then copy back.
# The rpath @executable_path/../Frameworks/ handles resolution at runtime.
TMPDIR="$(mktemp -d)"
cp "$PUBLISH/libspirv-cross.dylib" "$TMPDIR/"
rm "$PUBLISH/libspirv-cross.dylib"

echo "\n5. Forming the .app bundle"
echo "==========================\n\n"
rm -rf "$BUILD/Ryujinx.app"
cd "$ROOT/distribution/macos"
./create_app_bundle.sh \
    "$PUBLISH" \
    "$BUILD" \
    "$ROOT/distribution/macos/entitlements.xml"

echo "\n6. Restoring libspirv-cross.dylib to Frameworks"
echo "===============================================\n\n"
cp "$TMPDIR/libspirv-cross.dylib" "$BUILD/Ryujinx.app/Contents/Frameworks/"
rm -rf "$TMPDIR"

echo "\n\nDone: $BUILD/Ryujinx.app"
