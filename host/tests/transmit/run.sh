#!/usr/bin/env bash
# Runs the transmit safety tests on the Pi, against a simulated radio and a separate server.
# The real radio and the installed server aren't touched. Needs gcc, python3 and .NET 10.
# Usage: run.sh [test ...]      for example: run.sh transmit power
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
TEST_DOTNET="$(command -v dotnet || echo "$HOME/.dotnet/dotnet")"
TEST_FOLDER="$(mktemp -d)"
TEST_SERVER="$TEST_FOLDER/server"
export TEST_DOTNET TEST_FOLDER TEST_SERVER
trap 'rm -rf "$TEST_FOLDER"' EXIT

DOTNET_CLI_TELEMETRY_OPTOUT=1 "$TEST_DOTNET" publish "$here/../../src/ShackCat.Server" -c Release -o "$TEST_SERVER" -v quiet -clp:ErrorsOnly
gcc -shared -fPIC -o "$TEST_FOLDER/shim.so" "$here/shim.c"

# The test server's audio goes to a file, timed by the Pi's headphone socket.
cat > "$TEST_FOLDER/asound.conf" <<CONF
</usr/share/alsa/alsa.conf>
pcm.txfile { type file slave.pcm "${TEST_SOUND_DEVICE:-hw:CARD=Headphones,DEV=0}" file "$TEST_FOLDER/out.raw" format "raw" }
CONF

failed=0
run() {
    echo "== $1 ($2)"
    TEST_LINK="$2" timeout 300 python3 "$here/test_$1.py" || { failed=1; tail -20 "$TEST_FOLDER/server.log"; }
}

[ $# -gt 0 ] || set -- transmit radio formats crash unplug release power dashboard cat busy quiet
for test in "$@"; do
    run "$test" tcp
    if [ "$test" = cat ]; then
        TEST_POLLING=1 run "$test" "tcp, polling"
    fi
    if [ "$test" = transmit ]; then
        run "$test" udp
        run "$test" tcp-narrow
        run "$test" udp-narrow
    fi
done
exit $failed
