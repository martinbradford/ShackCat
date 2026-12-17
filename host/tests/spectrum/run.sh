#!/usr/bin/env bash
# Tests the server's spectrum feed on the Pi, against a simulated Pico and a separate server.
# The real Pico, the radio and the installed server aren't touched. Needs gcc, python3 and .NET 10.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
TEST_DOTNET="$(command -v dotnet || echo "$HOME/.dotnet/dotnet")"
TEST_FOLDER="$(mktemp -d)"
export TEST_DOTNET TEST_FOLDER
trap 'rm -rf "$TEST_FOLDER"' EXIT

DOTNET_CLI_TELEMETRY_OPTOUT=1 "$TEST_DOTNET" publish "$here/../../src/ScuLan101.Server" -c Release -o "$TEST_FOLDER/server" -v quiet -clp:ErrorsOnly
gcc -shared -fPIC -o "$TEST_FOLDER/shim.so" "$here/../transmit/shim.c"
timeout 300 python3 "$here/test_spectrum.py" || { tail -20 "$TEST_FOLDER/server.log"; exit 1; }
