#!/usr/bin/env bash
# Copy the built plugin into the game's BepInEx/plugins folder.
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
GAME_DIR="${GAME_DIR:-$HOME/.local/share/Steam/steamapps/common/CRACK}"
DLL="$ROOT/src/CrackToolRack/bin/Release/CrackToolRack.dll"

if [[ ! -f "$DLL" ]]; then
  echo "Plugin DLL not found at $DLL. Run ./build.sh first." >&2
  exit 1
fi

DEST="$GAME_DIR/BepInEx/plugins/CrackToolRack"
mkdir -p "$DEST"
cp -f "$DLL" "$DEST/"
echo "Installed: $DEST/CrackToolRack.dll"
