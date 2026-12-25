#!/usr/bin/env bash
# Lets the dashboard shut down this Pi. Run it once:  sudo tools/allow-shutdown.sh
# It allows the user who ran sudo, and nobody else, to power off without a password.
# To undo it, delete the file named below.
set -euo pipefail
[ "$(id -u)" = 0 ] && [ -n "${SUDO_USER:-}" ] || { echo "Run it with sudo:  sudo $0" >&2; exit 1; }
rules=/etc/polkit-1/rules.d/50-shackcat.rules
cat > "$rules" <<RULES
// Lets the ShackCat dashboard shut down this computer.
polkit.addRule(function(action, subject) {
    if ((action.id == "org.freedesktop.login1.power-off" ||
         action.id == "org.freedesktop.login1.power-off-multiple-sessions") && subject.user == "$SUDO_USER") {
        return polkit.Result.YES;
    }
});
RULES
chmod 644 "$rules"
rm -f /etc/polkit-1/rules.d/50-sculan101.rules  # the same rule under the project's old name
echo "Done: the dashboard can shut down this Pi. (Wrote $rules)"
