#!/usr/bin/env bash
# The project was called SCU-LAN101 until 2026-12-25. tools/install-server.sh runs this to
# stop the server of that name for good and give its settings to the new one: the settings in
# tools/env.local.sh, the dashboard's password and the Tapo account. It does nothing where
# the old server isn't installed. Nothing of the old version is deleted.
#   tools/from-old-name.sh --undo       go back to the old server, with its own settings
set -euo pipefail
tools="$(cd "$(dirname "$0")" && pwd)"
settings="$tools/env.local.sh"
units="$HOME/.config/systemd/user"
old_data="$HOME/.local/share/sculan101"
new_data="$HOME/.local/share/shackcat"
old_config="$HOME/.config/sculan101"
new_config="$HOME/.config/shackcat"
kept="$new_data/old-name"

if [ "${1:-}" = --undo ]; then
    [ -f "$kept/sculan101.service" ] || { echo "There is no old version to go back to." >&2; exit 1; }
    if [ -f "$units/shackcat.service" ]; then
        systemctl --user disable --now shackcat.service
        rm -f "$units/shackcat.service"
    fi
    # Settings changed since then are kept beside it.
    cp -p "$settings" "$settings.shackcat"
    cp -p "$kept/env.local.sh" "$settings"
    mv "$kept/sculan101.service" "$units/sculan101.service"
    systemctl --user daemon-reload
    systemctl --user enable --now sculan101.service
    echo "The old server is running again, as sculan101."
    exit 0
fi
[ $# = 0 ] || { echo "Usage: $0 [--undo]" >&2; exit 1; }
[ -f "$units/sculan101.service" ] || exit 0

echo "Bringing the settings over from sculan101..."
umask 077
mkdir -p "$kept" "$new_config"
if [ -f "$old_config/tapo.env" ] && [ ! -f "$new_config/tapo.env" ]; then
    sed -E 's/^( *(export +)?)SCULAN101_/\1SHACKCAT_/' "$old_config/tapo.env" > "$new_config/tapo.env"
fi
if [ -f "$old_data/users.json" ] && [ ! -f "$new_data/users.json" ]; then
    cp -p "$old_data/users.json" "$new_data/users.json"
fi

# The old server needs its settings until it has stopped, to make sure the radio isn't transmitting.
systemctl --user disable --now sculan101.service
cp -p "$settings" "$kept/env.local.sh"
sed -i 's/SCULAN101_/SHACKCAT_/g' "$settings"
# Out of systemd's reach, so that the two can't run together.
mv "$units/sculan101.service" "$kept/sculan101.service"
systemctl --user daemon-reload
echo "The old server is stopped. To go back to it:  tools/from-old-name.sh --undo"
