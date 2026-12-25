#!/usr/bin/env bash
# Chooses where the Pi keeps its log (the system journal, which holds the server's log too).
#   sudo tools/log-storage.sh disk      keep it on the disk (memory card or SSD), at most 50 MB
#   sudo tools/log-storage.sh memory    back to memory only, Raspberry Pi OS's own setting: lost at each reboot
#   tools/log-storage.sh                show which is in use
# On disk, the journal is written out every 5 minutes, and at once for critical messages; the
# kernel writes everything else within about 30 s anyway. See docs/pi-setup.md, "Keeping the log".
# Neither choice touches the server, which keeps running.
set -euo pipefail
conf=/etc/systemd/journald.conf.d/90-shackcat.conf
old=/etc/systemd/journald.conf.d/90-sculan101.conf  # the same, under the project's old name

show() {
    if [ -f "$conf" ]; then echo "The log is kept on disk, at most 50 MB ($conf)."
    elif [ -f "$old" ]; then echo "The log is kept on disk, at most 50 MB ($old)."
    else echo "The log is kept in memory only, and is lost at each reboot."; fi
    journalctl --disk-usage 2>/dev/null || true
}

case "${1:-}" in
    "") show; exit 0 ;;
    disk|memory) ;;
    *) echo "Usage: sudo $0 disk|memory" >&2; exit 1 ;;
esac
[ "$(id -u)" = 0 ] || { echo "Run it with sudo:  sudo $0 $1" >&2; exit 1; }

if [ "$1" = disk ]; then
    mkdir -p "$(dirname "$conf")" /var/log/journal
    # Sorts after Raspberry Pi OS's 40-rpi-volatile-storage.conf, so it wins.
    cat > "$conf" <<CONF
# Written by ShackCat tools/log-storage.sh. Delete it, or run "sudo tools/log-storage.sh memory", to undo.
[Journal]
Storage=persistent
SystemMaxUse=50M
SyncIntervalSec=5m
CONF
    rm -f "$old"
    systemctl restart systemd-journald
    journalctl --flush
else
    rm -f "$conf" "$old"
    systemctl restart systemd-journald
    # What was kept stays readable with journalctl until it is deleted:  sudo rm -rf /var/log/journal/*
fi
show
