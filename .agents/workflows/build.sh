#!/bin/zsh
set -euo pipefail

echo "x86Metal build pipeline by willuhd"

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
source "$ROOT/.agents/workflows/dotnet-env.sh"

BUILD="$ROOT/test/build"
PUBLISH="$BUILD/publish_x64"

cd "$ROOT"

echo "\n\n1. Restoring packages"
echo "=====================\n"
dotnet restore

echo "\n\n2. Publishing x64 binary"
echo "========================\n"
dotnet publish "$ROOT/src/Ryujinx" \
    -c Release \
    -r osx-x64 \
    -o "$PUBLISH" \
    --self-contained true \
    -p:DebugType=embedded \
    -p:Version=0.1-willuhd \
    -p:SourceRevisionId=x86Metal

echo "\n\n3. Removing aarch64-only JIT dylib..."
rm -rf "$PUBLISH/libarmeilleure-jitsupport.dylib"

echo "4. Headerpad workaround for libspirv-cross.dylib..."
# Silk.NET.SPIRV.Cross.Native ships libspirv-cross.dylib without enough headerpad
# for install_name_tool. Move it out, bundle, then copy back.
# The rpath @executable_path/../Frameworks/ handles resolution at runtime.
SPIRV_STASH="$(mktemp -d "${TMPDIR}/spirv-cross.XXXXXX")"
cp "$PUBLISH/libspirv-cross.dylib" "$SPIRV_STASH/"
rm "$PUBLISH/libspirv-cross.dylib"

echo "\n\n5. Forming the .app bundle"
echo "==========================\n"
rm -rf "$BUILD/Ryujinx.app"
cd "$ROOT/distribution/macos"
./create_app_bundle.sh \
    "$PUBLISH" \
    "$BUILD" \
    "$ROOT/distribution/macos/entitlements.xml"

echo "\n\n6. Restoring libspirv-cross.dylib to Frameworks..."
cp "$SPIRV_STASH/libspirv-cross.dylib" "$BUILD/Ryujinx.app/Contents/Frameworks/"
rm -rf "$SPIRV_STASH"

echo "Done: $BUILD/Ryujinx.app\n\n"
