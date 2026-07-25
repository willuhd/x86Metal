#!/bin/bash
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
BUILD="$ROOT/test/build"
PUBLISH="$BUILD/publish_x64"

echo "=== Restoring packages ==="
dotnet restore

echo "=== Publishing x64 binary ==="
dotnet publish "$ROOT/src/Ryujinx" \
    -c Release \
    -r osx-x64 \
    -o "$PUBLISH" \
    --self-contained true \
    -p:DebugType=embedded \
    -p:Version=1.0.0-dev \
    -p:SourceRevisionId=local

echo "=== Removing ARM64-only JIT dylib ==="
rm -rf "$PUBLISH/libarmeilleure-jitsupport.dylib"

echo "=== Handling libspirv-cross.dylib (headerpad workaround) ==="
# Silk.NET.SPIRV.Cross.Native ships libspirv-cross.dylib without enough headerpad
# for install_name_tool. Move it out, bundle, then copy back.
# The rpath @executable_path/../Frameworks/ handles resolution at runtime.
TMPDIR="$(mktemp -d)"
cp "$PUBLISH/libspirv-cross.dylib" "$TMPDIR/"
rm "$PUBLISH/libspirv-cross.dylib"

echo "=== Bundling into .app ==="
rm -rf "$BUILD/Ryujinx.app"
cd "$ROOT/distribution/macos"
./create_app_bundle.sh \
    "$PUBLISH" \
    "$BUILD" \
    "$ROOT/distribution/macos/entitlements.xml"

echo "=== Restoring libspirv-cross.dylib to Frameworks ==="
cp "$TMPDIR/libspirv-cross.dylib" "$BUILD/Ryujinx.app/Contents/Frameworks/"
rm -rf "$TMPDIR"

echo "=== Done: $BUILD/Ryujinx.app ==="
