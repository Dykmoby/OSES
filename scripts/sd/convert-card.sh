#!/bin/bash
# OSES, one-off: a card with one root partition -> a read-only root and a writable /data partition.
# Runs on the console as root from a folder with initramfs-split.sh and initramfs-split-hook.sh. Take an image of the
# card first. Every step checks the state, can be repeated after a failure and does nothing when it is already done.
#
#   1. convert-card.sh split   installs the initramfs script; then reboot (on the charger, minutes, do not cut the power)
#   2. convert-card.sh data    after the reboot: copies /data to the new partition and mounts it
#   3. convert-card.sh root    swap in zram only, journal to RAM, no background jobs, overlayroot; then reboot
#   4. convert-card.sh clean   when all is checked: deletes the old copy of /data (needs oses-root rw)
set -euo pipefail

HERE=$(cd "$(dirname "$0")" && pwd)
DISK=/dev/mmcblk0
NEW=${DISK}p3
ITOOLS=/etc/initramfs-tools
FSTAB=${OSES_FSTAB:-/etc/fstab}
SERVICES="oses-idle oses-supervisor oses-statusd"

say() { echo "convert-card: $*"; }
die() { echo "convert-card: $*" >&2; exit 1; }
[ "$(id -u)" = 0 ] || die "run as root"

# put <file> <mode>: stdin to the file, atomically.
put() {
    mkdir -p "$(dirname "$1")"
    cat > "$1.oses-new" && chmod "$2" "$1.oses-new" && sync "$1.oses-new" && mv -f "$1.oses-new" "$1" && sync "$(dirname "$1")"
}
# Not through a pipe: grep -q closes it early and pipefail takes that for an error.
initramfs_has() { grep -q "$1" <<< "$(lsinitramfs /boot/firmware/initramfs8)"; }
writable_root() { ! grep -q '^overlayroot / ' /proc/mounts || die "/ is read-only now: oses-root rw, reboot, try again"; }

step_split() {
    [ ! -b "$NEW" ] || { say "$NEW exists already, nothing to split"; return; }
    put $ITOOLS/scripts/local-premount/oses-split 755 < "$HERE/initramfs-split.sh"
    put $ITOOLS/hooks/oses-split 755 < "$HERE/initramfs-split-hook.sh"
    [ -e /boot/firmware/initramfs8.before-split ] || cp /boot/firmware/initramfs8 /boot/firmware/initramfs8.before-split
    update-initramfs -u -k "$(uname -r)"
    for f in scripts/local-premount/oses-split sbin/resize2fs sbin/sfdisk sbin/e2fsck sbin/oses-mke2fs sbin/blockdev etc/mke2fs.conf bin/od bin/date bin/sort; do
        initramfs_has "$f" || die "the initramfs has no $f: do not reboot, restore initramfs8.before-split"
    done
    sync
    say "ready: reboot on the charger and wait"
}

step_data() {
    writable_root
    [ -b "$NEW" ] || { cat /run/initramfs/oses-split.log 2>/dev/null; die "no $NEW: the split did not happen"; }
    [ "$(blkid -o value -s LABEL "$NEW")" = oses-data ] || {
        # The split was cut after the table was written. Nothing can be on the partition yet.
        [ -z "$(blkid -o value -s TYPE "$NEW")" ] || die "$NEW holds an unexpected file system"
        resize2fs "${DISK}p2"
        mkfs.ext4 -q -E nodiscard -i 65536 -L oses-data -m 1 "$NEW"
    }
    if [ -e $ITOOLS/scripts/local-premount/oses-split ]; then
        rm -f $ITOOLS/scripts/local-premount/oses-split $ITOOLS/hooks/oses-split
        update-initramfs -u -k "$(uname -r)"
    fi
    mountpoint -q /data && { say "/data is a partition already"; return; }

    # shellcheck disable=SC2086
    systemctl stop $SERVICES
    local m=/mnt/oses-data
    mkdir -p $m
    mountpoint -q $m || mount -o noatime "$NEW" $m
    say "copying /data"
    rsync -aHAX --delete --exclude=/lost+found /data/ $m/
    sync -f $m
    echo 1 > /proc/sys/vm/drop_caches
    say "comparing by content"
    local diff
    diff=$(rsync -aHAXnci --delete --exclude=/lost+found /data/ $m/)
    [ -z "$diff" ] || { echo "$diff" | head; die "the copy differs, /data stays where it was"; }
    umount $m && rmdir $m

    grep -q '[[:space:]]/data[[:space:]]' "$FSTAB" || {
        cp "$FSTAB" "$FSTAB.before-split"
        # nofail: without /data the console must still start and answer ssh. nofail drops the order, x-systemd.before
        # brings it back.
        { cat "$FSTAB"; echo "PARTUUID=$(blkid -o value -s PARTUUID "$NEW")  /data  ext4  defaults,noatime,nofail,x-systemd.device-timeout=15s,x-systemd.before=local-fs.target  0  2"; } | put "$FSTAB" 644
    }
    mv /data /data.old
    mkdir /data && chown pi:pi /data
    systemctl daemon-reload
    mount /data
    # shellcheck disable=SC2086
    systemctl start $SERVICES
    say "/data is on $NEW now, the old copy is in /data.old"
}

step_root() {
    writable_root
    mountpoint -q /data || die "/data is not a partition yet: convert-card.sh data"
    [ -x /usr/local/sbin/oses-persist ] && [ -x /usr/local/sbin/oses-root ] || die "install a system package with oses-persist and oses-root first"

    # Development files of user pi would fill the RAM: a link to /data.
    local d
    for d in oses-dev runs; do
        if [ -d "/home/pi/$d" ] && [ ! -L "/home/pi/$d" ]; then
            install -d -o pi -g pi /data/dev
            rsync -a --delete "/home/pi/$d/" "/data/dev/$d/" && sync -f /data && rm -rf "/home/pi/$d"
            ln -s "/data/dev/$d" "/home/pi/$d" && chown -h pi:pi "/home/pi/$d"
        fi
    done

    # Swap stays in compressed RAM only. The default also keeps a file on the root file system for idle pages; on the
    # overlay that file would be RAM itself.
    printf '[Main]\nMechanism=zram\n' | put /etc/rpi/swap.conf.d/50-oses.conf 644
    printf '[Journal]\n# The root file system is read-only.\nStorage=volatile\nRuntimeMaxUse=8M\n' | put /etc/systemd/journald.conf.d/oses.conf 644
    rm -f /etc/systemd/journald.conf.d/oses-persistent.conf
    # Under the overlay this service has nothing to remount and always fails.
    printf '[Unit]\nConditionKernelCommandLine=!overlayroot=tmpfs:recurse=0\n' | put /etc/systemd/system/systemd-remount-fs.service.d/oses.conf 644
    # Nothing may fill the RAM behind a read-only root.
    systemctl disable apt-daily.timer apt-daily-upgrade.timer man-db.timer dpkg-db-backup.timer logrotate.timer e2scrub_all.timer e2scrub_reap.service
    # The first setup was done long ago; at every boot it costs seconds and writes.
    touch /etc/cloud/cloud-init.disabled

    dpkg -s overlayroot > /dev/null 2>&1 || { apt-get update -q; DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends overlayroot; }
    apt-get clean
    update-initramfs -u -k "$(uname -r)"
    initramfs_has scripts/init-bottom/overlayroot && initramfs_has overlayfs/overlay.ko || die "the initramfs has no overlayroot, / stays writable"

    grep -q '/boot/firmware.*defaults,ro' "$FSTAB" || sed 's#\(/boot/firmware[[:space:]]\+vfat[[:space:]]\+\)defaults#\1defaults,ro#' "$FSTAB" | put "$FSTAB" 644
    systemctl restart systemd-journald   # lets go of the folder: an old journal there would be copied to RAM at every boot
    rm -rf /var/log/journal
    systemctl restart oses-persist.service
    /usr/local/sbin/oses-root ro
    sync
    say "ready: reboot"
}

step_clean() {
    writable_root
    mountpoint -q /data || die "/data is not mounted, keeping /data.old"
    rm -rf /data.old /var/swap /var/log/journal
    rm -f /boot/firmware/initramfs8.before-split 2>/dev/null || true
    fstrim -v / || true
    df -h / /data
}

case "${1:-}" in
    split | data | root | clean) "step_$1" ;;
    *) sed -n '2,11s/^# \{0,1\}//p' "$0"; exit 2 ;;
esac
