#!/usr/bin/env bash
# Copies this running Pi onto another memory card in a USB reader, ready to swap over.
# Everything on that card is erased. The Pi's own card is only read, and the server keeps running.
# Run it with:  sudo tools/copy-card.sh
set -euo pipefail
export LC_ALL=C PATH="/usr/sbin:/usr/bin:/sbin:/bin"
fail() { echo; echo "Stopped: $*" >&2; exit 1; }
[ "$(id -u)" = 0 ] || fail "run it with sudo:  sudo $0"

own_root="$(findmnt -no SOURCE /)"
own_disk="/dev/$(lsblk -no PKNAME "$own_root")"
own_id="$(blkid -s PARTUUID -o value "$own_root")"
own_id="${own_id%-*}"
[ -b "$own_disk" ] && [ "${#own_id}" = 8 ] || fail "couldn't work out which card the Pi is running from."

# Exactly one USB disk must be there, so there is never a choice to get wrong.
mapfile -t found < <(lsblk -dnpbo NAME,TRAN,TYPE,SIZE | awk '$2 == "usb" && $3 == "disk" && $4 > 0 { print $1 }')
[ "${#found[@]}" = 1 ] || fail "expected one card in a USB reader, but found ${#found[@]}."
card="${found[0]}"
[ "$card" != "$own_disk" ] || fail "the only USB disk is the one the Pi is running from."
[ "$(lsblk -dno RO "$card" | tr -d ' ')" = 0 ] || fail "the new card is write-protected. Check the switch on its side."
size="$(blockdev --getsize64 "$card")"
used="$(df --output=used -B1 / | tail -1)"
[ "$size" -gt $((used + 4000000000)) ] || fail "the new card is too small."

echo "From: $own_disk, the card this Pi is running from. It is only read."
echo "To:   $card, $((size / 1000000000)) GB, $(lsblk -dno VENDOR,MODEL "$card" | xargs)"
lsblk -o NAME,SIZE,FSTYPE,LABEL "$card"
echo
read -r -p "Everything on $card will be erased. Type yes to go on: " answer
[ "$answer" = yes ] || fail "nothing was changed."

# Also kept in memory, so that the result can be read afterwards.
exec > >(tee /run/copy-card.log) 2>&1

work="$(mktemp -d)"
cleanup() {
    for place in new/boot/firmware new old-boot old; do
        ! mountpoint -q "$work/$place" || umount "$work/$place"
    done
    rmdir "$work/new" "$work/old-boot" "$work/old" "$work" 2>/dev/null || true
}
trap cleanup EXIT

echo "Preparing the new card..."
for part in $(lsblk -nrpo NAME,MOUNTPOINT "$card" | awk '$2 != "" { print $1 }'); do umount "$part"; done
wipefs -qa "$card"
# A number of its own, so the Pi can tell the two cards apart while both are plugged in.
new_id="$(od -An -N4 -tx4 /dev/urandom | tr -d ' ')"
sfdisk -q "$card" <<TABLE
label: dos
label-id: 0x$new_id
start=8192, size=1048576, type=c
start=1056768, type=83
TABLE
partprobe "$card" || true
udevadm settle
case "$card" in *[0-9]) p=p ;; *) p= ;; esac
boot="$card${p}1" root="$card${p}2"
[ -b "$boot" ] && [ -b "$root" ] || fail "the new card's partitions didn't appear."
mkfs.vfat -F 32 -n bootfs "$boot" > /dev/null
mkfs.ext4 -qF -L rootfs "$root"

mkdir "$work/old" "$work/old-boot" "$work/new"
mount --bind / "$work/old"
mount --bind /boot/firmware "$work/old-boot"
mount -o noatime "$root" "$work/new"
mkdir -p "$work/new/boot/firmware"
mount "$boot" "$work/new/boot/firmware"

# The swap file is left out: the Pi makes a new one.
copy() {
    rsync "$@" -aHAXx --numeric-ids --delete --exclude=/var/swap --exclude=/boot/firmware/ --exclude=/lost+found "$work/old/" "$work/new/"
}
copy_boot() { rsync "$@" -rt --modify-window=2 "$work/old-boot/" "$work/new/boot/firmware/"; }
echo "Copying. This takes several minutes..."
copy --info=progress2
copy_boot
echo "Catching up with anything that changed meanwhile..."
copy
sync

echo "Reading both cards back to compare them. This takes several minutes too..."
echo 3 > /proc/sys/vm/drop_caches
different="$(copy -nc --out-format='%n' | grep -vE '/$' || true)
$(copy_boot -nc --out-format='%n' | grep -vE '/$' || true)"
different="$(grep . <<< "$different" || true)"

for file in etc/fstab boot/firmware/cmdline.txt; do
    sed -i "s/$own_id/$new_id/g" "$work/new/$file"
    grep -q "PARTUUID=$new_id-02" "$work/new/$file" || fail "couldn't point $file at the new card."
done
sync
cleanup
trap - EXIT
e2fsck -fn "$root" > /dev/null 2>&1 || fail "the new card's main file system has errors."
fsck.vfat -n "$boot" > /dev/null || fail "the new card's start-up file system has errors."

echo
if [ -n "$different" ]; then
    echo "These files differ. A few in use, such as logs and Claude's notes, are normal:"
    head -20 <<< "$different"
    echo "($(wc -l <<< "$different") in all)"
else
    echo "Every file is the same on both cards."
fi
echo "Finished. The new card is ready to swap in."
