# Isolated portable .NET environment for this repo.
# Source from workflow scripts after setting ROOT.
# Redirects CLI home, NuGet caches, and temp files into ./dotnet and ./test/tmp
# so the SDK never writes to $HOME, /tmp, or system prefixes.

: "${ROOT:?ROOT must be set before sourcing dotnet-env.sh}"

DOTNET_HOME="$ROOT/dotnet"
DOTNET_ROOT="$DOTNET_HOME/dotnet"
DOTNET="$DOTNET_ROOT/dotnet"

if [[ ! -x "$DOTNET" ]]; then
    echo "error: portable SDK not found at $DOTNET" >&2
    exit 1
fi

export DOTNET_HOME
export DOTNET_ROOT
export DOTNET_ROOT_X64="$DOTNET_ROOT"
export DOTNET_HOST_PATH="$DOTNET"
export PATH="$DOTNET_ROOT:${PATH}"

# CLI profile (.dotnet, tools, first-run sentinels, template engine)
export DOTNET_CLI_HOME="$DOTNET_HOME"

# NuGet: do not use ~/.nuget or ~/.local/share/NuGet
export NUGET_PACKAGES="$DOTNET_HOME/.nuget/packages"
export NUGET_HTTP_CACHE_PATH="$DOTNET_HOME/.local/share/nuget/http-cache"
export NUGET_PLUGINS_CACHE_PATH="$DOTNET_HOME/.local/share/nuget/plugin-cache"

# Temp / scratch: do not use /tmp or /var/folders
export TMPDIR="$ROOT/test/tmp"
export TMP="$TMPDIR"
export TEMP="$TMPDIR"
export NUGET_SCRATCH="$TMPDIR/NuGetScratch"
export DOTNET_BUNDLE_EXTRACT_BASE_DIR="$TMPDIR/dotnet-bundle"

# First-run / telemetry / cert / PATH pollution
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1
export DOTNET_GENERATE_ASPNET_CERTIFICATE=false
export DOTNET_ADD_GLOBAL_TOOLS_TO_PATH=false
export DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=1
export DOTNET_SDK_VULNERABILITY_CHECK_DISABLE=1
export DOTNET_SKIP_WORKLOAD_INTEGRITY_CHECK=1

# Do not export HOME here. That would also redirect git/ssh and the emulator.
# Wrap the portable host so leftover $HOME-relative writes still land in ./dotnet.
dotnet() {
    HOME="$DOTNET_HOME" "$DOTNET" "$@"
}

mkdir -p \
    "$NUGET_PACKAGES" \
    "$NUGET_HTTP_CACHE_PATH" \
    "$NUGET_PLUGINS_CACHE_PATH" \
    "$NUGET_SCRATCH" \
    "$DOTNET_BUNDLE_EXTRACT_BASE_DIR" \
    "$DOTNET_CLI_HOME/.dotnet"
