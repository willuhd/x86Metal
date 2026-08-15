#!/bin/zsh
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
source "$ROOT/.agents/workflows/dotnet-env.sh"

# Default all Metal validation flags ON
export METAL_DEVICE_WRAPPER_TYPE=1
export MTL_DEBUG_LAYER=1
export MTL_SHADER_VALIDATION=1
export MTL_ERROR_CHECK_EXTENDED_MODE=1

game_path=""
flags_to_disable=()

while [[ $# -gt 0 ]]; do
  case $1 in
    --game)
      shift
      if [[ -n ${1:-} ]]; then
        # If just a basename, resolve under test/games
        if [[ $1 == */* ]]; then
          game_path="$1"
        else
          game_path="$ROOT/test/games/$1"
        fi
      fi
      ;;
    --flags)
      shift
      while [[ -n ${1:-} && $1 != --* ]]; do
        flags_to_disable+=("$1")
        shift
      done
      # If the loop consumed the next arg that wasn't a flag, put it back
      continue
      ;;
    *)
      # Unknown argument; if it's a file path, treat as game
      if [[ -n ${1:-} && $1 != --* ]]; then
        game_path="$1"
      fi
      ;;
  esac
  shift
done

# Apply disabled flags
for flag in $flags_to_disable; do
  case $flag in
    MTL_SHADER_VALIDATION)
      export MTL_SHADER_VALIDATION=0
      ;;
    MTL_ERROR_CHECK_EXTENDED_MODE)
      export MTL_ERROR_CHECK_EXTENDED_MODE=0
      ;;
    MTL_DEBUG_LAYER)
      export MTL_DEBUG_LAYER=0
      ;;
    MTL_DEBUG_LAYER_BREAK_ON_ERROR)
      export MTL_DEBUG_LAYER_BREAK_ON_ERROR=0
      ;;
    MTL_DEBUG_LAYER_BREAK_ON_WARNING)
      export MTL_DEBUG_LAYER_BREAK_ON_WARNING=0
      ;;
    MTL_DEBUG_LAYER_VALIDATE_CMD_ENCODER_LIFETIMES)
      export MTL_DEBUG_LAYER_VALIDATE_CMD_ENCODER_LIFETIMES=0
      ;;
    MTL_DEBUG_LAYER_VALIDATE_SHARED_EVENTS)
      export MTL_DEBUG_LAYER_VALIDATE_SHARED_EVENTS=0
      ;;
    METAL_FORCE_INDIRECT_COMMAND_BUFFER_VALIDATION)
      export METAL_FORCE_INDIRECT_COMMAND_BUFFER_VALIDATION=0
      ;;
    METAL_DEVICE_WRAPPER_TYPE)
      export METAL_DEVICE_WRAPPER_TYPE=0
      ;;
    *)
      # For any unknown flag, try to unset or set to 0
      export $flag=0
      ;;
  esac
done

APP="$ROOT/test/build/Ryujinx.app/Contents/MacOS/Ryujinx"
PORTABLE="$ROOT/test/build/portable"

if [[ ! -x "$APP" ]]; then
  echo "error: $APP not found. Run .agents/workflows/build.sh first." >&2
  exit 1
fi

# Keep emulator data in-repo (same location AppDataManager already detects
# when a portable/ folder sits next to the .app).
mkdir -p "$PORTABLE"

args=("--root-data-dir" "$PORTABLE")
if [[ -n $game_path ]]; then
  args+=("--game" "$game_path")
fi

"$APP" "${args[@]}"
