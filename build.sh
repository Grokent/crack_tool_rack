#!/usr/bin/env bash
# Build the Tool Rack plugin with the project-local .NET SDK.
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

DOTNET="$ROOT/tools/dotnet"
if [[ ! -x "$DOTNET/dotnet" ]]; then
  echo "No project-local dotnet SDK found. Run ./setup.sh first." >&2
  exit 1
fi

export DOTNET_ROOT="$DOTNET"
export PATH="$DOTNET:$PATH"
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1

dotnet build "$ROOT/src/CrackToolRack/CrackToolRack.csproj" -c Release "$@"
