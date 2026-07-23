# Build the x86_64 (Intel Mac) Ryujinx .app for development

Builds `test/build/Ryujinx.app` from `src/Ryujinx`, targeting `osx-x64` only. Skips the universal-binary/tar/release flow from `create_macos_build_ava.sh` — that script is for CI/release; this is the fast dev loop.

## Steps

Run from project root: `/Volumes/thinkplus/Code/x86Metal`.

```bash
# 1. Restore packages (NuGet cache is at .nuget/ which is symlinked to ~/.nuget)
dotnet restore

# 2. Publish self-contained x64 binary into test/build/publish_x64
dotnet publish src/Ryujinx \
    -c Release \
    -r osx-x64 \
    -o test/build/publish_x64 \
    --self-contained true \
    -p:DebugType=embedded \
    -p:Version=1.0.0-dev \
    -p:SourceRevisionId=local

# 3. The x64 ARMeilleure JIT-support dylib is ARM64-only; remove it for x64 builds
rm -rf test/build/publish_x64/libarmeilleure-jitsupport.dylib

# 4. Bundle into test/build/Ryujinx.app via the canonical script
rm -rf test/build/Ryujinx.app
cd distribution/macos
./create_app_bundle.sh \
    /Volumes/thinkplus/Code/x86Metal/test/build/publish_x64 \
    /Volumes/thinkplus/Code/x86Metal/test/build \
    /Volumes/thinkplus/Code/x86Metal/distribution/macos/entitlements.xml
cd ../..
```

## Output

- **Binary bundle**: `test/build/Ryujinx.app/Contents/MacOS/Ryujinx`
- **Frameworks**: `test/build/Ryujinx.app/Contents/Frameworks/*.dylib`
- **Portable data**: `test/build/portable/{system,bis,profiles,logs,games}`

## Run

```bash
test/build/Ryujinx.app/Contents/MacOS/Ryujinx \
    --root-data-dir "$(pwd)/test/build/portable" \
    --graphics-backend vulkan
```

## Important conventions

- **Always run from the .app bundle path** (not the raw `test/build/publish_x64/Ryujinx` binary); both this directory's dev and the user's desktop invocation must hit the same code path for parity.
- **The portable folder `test/build/portable`** is the runtime data dir. Do NOT use `/Users/.../Library/Application Support/Ryujinx`.
- **Never touch `/tmp` or `/dev`** during scratch work; use `test/tmp/` and `.agents/`.
