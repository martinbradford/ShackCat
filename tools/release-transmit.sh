#!/usr/bin/env bash
# Tells the radio to stop transmitting. systemd runs this whenever the server stops, so a
# crash in the middle of a transmission can't leave the radio keyed.
# Needs SCULAN101_CAT_PORT: the radio's Enhanced (CAT) port, never its Standard port.
set -u
port="${SCULAN101_CAT_PORT:?is not set}"
interface="/sys/class/tty/$(basename "$(readlink -f "$port")")/device/../interface"
if [ -f "$interface" ] && grep -qi standard "$interface"; then
    echo "$port is the Standard port, which can key the radio: not opening it" >&2
    exit 1
fi

# Keep the port open throughout: closing it resets the speed.
exec 3<>"$port" || exit 1
stty -F "$port" "${SCULAN101_CAT_BAUD:-38400}" raw -echo -crtscts cs8 -cstopb -parenb clocal
for attempt in 1 2 3; do
    printf 'TX0;TX;' >&3
    while IFS= read -r -t 0.5 -d ';' -u 3 part; do
        case "$part" in
            *TX0|*TX2) echo "The radio confirms that CAT transmit is off."; exit 0 ;;
        esac
    done
done
echo "The radio did not confirm that transmit is off." >&2
exit 1
