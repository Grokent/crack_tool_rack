#!/usr/bin/env bash
# One-time project-local toolchain setup. No system installs, no changes to the game.
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
BEPINEX_VERSION="5.4.23.6"

if [[ ! -x "$ROOT/tools/dotnet/dotnet" ]]; then
  echo "Installing portable .NET 9 SDK into tools/dotnet ..."
  mkdir -p "$ROOT/tools"
  if [[ ! -x "$ROOT/tools/dotnet-install.sh" ]]; then
    curl -fsSL -o "$ROOT/tools/dotnet-install.sh" \
      https://dot.net/v1/dotnet-install.sh
    chmod +x "$ROOT/tools/dotnet-install.sh"
  fi
  "$ROOT/tools/dotnet-install.sh" --channel 9.0 --install-dir "$ROOT/tools/dotnet" --no-path
fi

if [[ ! -f "$ROOT/tools/BepInEx/BepInEx/core/BepInEx.dll" ]]; then
  echo "Downloading BepInEx ${BEPINEX_VERSION} for compile references ..."
  mkdir -p "$ROOT/tools/BepInEx"
  zip="$ROOT/tools/BepInEx_linux_x64_${BEPINEX_VERSION}.zip"
  curl -fsSL -o "$zip" \
    "https://github.com/BepInEx/BepInEx/releases/download/v${BEPINEX_VERSION}/BepInEx_linux_x64_${BEPINEX_VERSION}.zip"
  unzip -oq "$zip" -d "$ROOT/tools/BepInEx"
fi

echo
echo "Toolchain ready. Next:"
echo "  ./build.sh"
echo "  ./deploy.sh   # copies the plugin into the local game's BepInEx/plugins"
