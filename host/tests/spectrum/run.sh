#!/usr/bin/env bash
# Tests the server's spectrum feed on the Pi, against a simulated Pico and a separate server.
# The real Pico, the radio and the installed server aren't touched. Needs gcc, python3 and .NET 10.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
TEST_DOTNET="$(command -v dotnet || echo "$HOME/.dotnet/dotnet")"
TEST_FOLDER="$(mktemp -d)"
export TEST_DOTNET TEST_FOLDER
trap 'rm -rf "$TEST_FOLDER"' EXIT

DOTNET_CLI_TELEMETRY_OPTOUT=1 "$TEST_DOTNET" publish "$here/../../src/ShackCat.Server" -c Release -o "$TEST_FOLDER/server" -v quiet -clp:ErrorsOnly
gcc -shared -fPIC -o "$TEST_FOLDER/shim.so" "$here/../transmit/shim.c"

# Over USB and over the serial link, both at once.
pids=()
for link in usb serial; do
    mkdir "$TEST_FOLDER/$link"
    ln -s "$TEST_FOLDER/server" "$TEST_FOLDER/shim.so" "$TEST_FOLDER/$link"
    TEST_LINK="$link" TEST_FOLDER="$TEST_FOLDER/$link" timeout 300 python3 "$here/test_spectrum.py" > "$TEST_FOLDER/$link/results" 2>&1 &
    pids+=($!)
done
failed=0
for pid in "${pids[@]}"; do wait "$pid" || failed=1; done
for link in usb serial; do
    echo "== $link"
    cat "$TEST_FOLDER/$link/results"
    [ $failed = 0 ] || tail -20 "$TEST_FOLDER/$link/server.log"
done
exit $failed
