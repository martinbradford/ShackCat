#!/usr/bin/env bash
# Tests the Windows client's CAT bridge on the Pi, with a pseudo-terminal for the COM port and a
# stand-in for the Pi's raw CAT port. Needs gcc, python3 and .NET 10. Touches no radio.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
BRIDGE_DOTNET="$(command -v dotnet || echo "$HOME/.dotnet/dotnet")"
BRIDGE_FOLDER="$(mktemp -d)"
export BRIDGE_DOTNET BRIDGE_FOLDER
trap 'rm -rf "$BRIDGE_FOLDER"' EXIT
DOTNET_CLI_TELEMETRY_OPTOUT=1 "$BRIDGE_DOTNET" build "$here/BridgeTest.csproj" -o "$BRIDGE_FOLDER/bridge" -v quiet -clp:ErrorsOnly
gcc -shared -fPIC -o "$BRIDGE_FOLDER/shim.so" "$here/../transmit/shim.c"
timeout 120 python3 "$here/test_bridge.py"
