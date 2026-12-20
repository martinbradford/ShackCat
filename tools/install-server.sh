#!/usr/bin/env bash
# Builds the Pi server and installs it as a service of the current user, which starts with
# the Pi and restarts after a crash. Run it again to install a newer version.
# Needs .NET 10 and tools/env.local.sh (copy tools/env.example.sh). See docs/pi-setup.md.
set -euo pipefail
tools="$(cd "$(dirname "$0")" && pwd)"
repo="$(dirname "$tools")"
settings="$tools/env.local.sh"
target="$HOME/.local/share/sculan101"
units="$HOME/.config/systemd/user"
dotnet="$(command -v dotnet || true)"
dotnet="${dotnet:-$HOME/.dotnet/dotnet}"

[ -f "$settings" ] || { echo "$settings is missing: copy tools/env.example.sh and edit it." >&2; exit 1; }
[ -x "$dotnet" ] || { echo ".NET was not found." >&2; exit 1; }

# TapoCSharp, for the PSU's smart socket, is a git submodule.
if [ ! -f "$repo/third_party/tapo-csharp/TapoCSharp/TapoCSharp.csproj" ]; then
    git -C "$repo" submodule update --init third_party/tapo-csharp
fi

echo "Building..."
rm -rf "$target/server.new"
mkdir -p "$target" "$units"
DOTNET_CLI_TELEMETRY_OPTOUT=1 "$dotnet" publish "$repo/host/src/ScuLan101.Server" -c Release -o "$target/server.new" -v quiet -clp:ErrorsOnly

# Stopping the server ends a transmission safely, but don't interrupt one by surprise.
port="$(. "$settings"; echo "${SCULAN101_WEB_PORT:-8080}")"
if curl -s -m 3 "http://127.0.0.1:$port/status" | grep -q '"keyed":true'; then
    echo "The radio is transmitting. Try again when it has finished." >&2
    exit 1
fi

cat > "$units/sculan101.service" <<UNIT
[Unit]
Description=SCU-LAN101 server for the FTdx101D
StartLimitIntervalSec=0

[Service]
Environment="DOTNET_ROOT=$(dirname "$(readlink -f "$dotnet")")"
# The Tapo account for PSU control, if any: kept out of the repository. See docs/psu-power-control.md.
EnvironmentFile=-%h/.config/sculan101/tapo.env
ExecStart=/bin/bash -c '. "$settings"; exec "$dotnet" "$target/server/ScuLan101.Server.dll"'
# Makes sure the radio isn't left transmitting, however the server ended.
ExecStopPost=/bin/bash -c '. "$settings"; exec "$target/release-transmit.sh"'
Restart=always
RestartSec=2

[Install]
WantedBy=default.target
UNIT

systemctl --user daemon-reload
systemctl --user stop sculan101.service
install -m 755 "$tools/release-transmit.sh" "$target/release-transmit.sh"
rm -rf "$target/server.previous"
[ -d "$target/server" ] && mv "$target/server" "$target/server.previous"
mv "$target/server.new" "$target/server"
systemctl --user enable --now sculan101.service

if [ "$(loginctl show-user "$USER" -p Linger --value)" != yes ]; then
    echo "To start with the Pi, before anyone logs in, also run:  sudo loginctl enable-linger $USER"
fi
echo "Installed. Follow the log with:  journalctl _SYSTEMD_USER_UNIT=sculan101.service -f"
