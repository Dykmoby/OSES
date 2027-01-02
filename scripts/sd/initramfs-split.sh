#!/bin/sh
# OSES, one-off: shrink the root partition and create the /data partition.
#
# Installed by convert-card.sh as /etc/initramfs-tools/scripts/local-premount/oses-split and runs in the initramfs, the
# only moment when nothing on the card is mounted (ext4 cannot shrink while mounted). Does nothing when the card already
# has a third partition or when root is not the last partition of a DOS table. Never stops the boot: on any error it
# logs the reason and lets the system start. Log: /run/initramfs/oses-split.log.
#
# Order, chosen so that a failure leaves a bootable card at every step except during resize2fs itself (an interrupted
# resize2fs may damage the file system: keep the power on, have an image):
#   1. e2fsck the root file system;
#   2. shrink it to ROOT_MIB minus a margin;
#   3. cut partition 2 to ROOT_MIB and add partition 3 (one sfdisk write);
#   4. grow the file system to the whole new partition 2, e2fsck again;
#   5. mkfs partition 3, label oses-data. It stays empty: convert-card.sh copies /data in the running system.
#
# Test overrides: OSES_SPLIT_DISK, OSES_SPLIT_P2, OSES_SPLIT_P3, OSES_SPLIT_LOG, OSES_SPLIT_ROOT_MIB.

case "${1:-}" in prereqs) echo ""; exit 0 ;; esac

PATH=/usr/sbin:/usr/bin:/sbin:/bin
DISK=${OSES_SPLIT_DISK:-/dev/mmcblk0}
P2=${OSES_SPLIT_P2:-${DISK}p2}
P3=${OSES_SPLIT_P3:-${DISK}p3}
ROOT_MIB=${OSES_SPLIT_ROOT_MIB:-16384}
MARGIN_MIB=256
LOG=${OSES_SPLIT_LOG:-/run/initramfs/oses-split.log}

mkdir -p "${LOG%/*}"
MKE2FS=oses-mke2fs
command -v $MKE2FS > /dev/null || MKE2FS=mke2fs   # the loop-device test
say() { echo "oses-split: $*" | tee -a "$LOG"; }
give_up() { say "STOPPED: $*"; exit 0; }
run() {
    say "+ $*"
    "$@" >> "$LOG" 2>&1
    _rc=$?
    [ "$_rc" = 0 ] || say "  exit code $_rc"
    return "$_rc"
}
# 0 clean, 1 errors fixed, 2 fixed and a reboot is advised (not needed: nothing is mounted).
check() { run e2fsck -f -y "$P2"; [ "$_rc" -le 2 ]; }

# The card may appear a moment later than this script.
i=0
while [ ! -b "$P2" ] && [ "$i" -lt 30 ]; do sleep 1; i=$((i + 1)); done
[ -b "$P2" ] || give_up "no $P2"

table=$(sfdisk -d "$DISK" 2>> "$LOG") || give_up "cannot read the partition table"
echo "$table" >> "$LOG"
echo "$table" | grep -q '^label: dos' || give_up "not a DOS partition table"
[ "$(echo "$table" | grep -c '^/dev/.*start=')" = 2 ] || give_up "expected exactly two partitions"
start=$(echo "$table" | sed -n "s|^$P2 : start= *\([0-9]*\),.*|\1|p")
old=$(echo "$table" | sed -n "s|^$P2 : .*size= *\([0-9]*\),.*|\1|p")
[ -n "$start" ] && [ -n "$old" ] || give_up "cannot find $P2 in the partition table"
size=$((ROOT_MIB * 2048))
# At least as much again must be left for /data, otherwise the split makes no sense.
[ "$old" -gt $((size * 2)) ] || give_up "$P2 has only $old sectors, nothing to split"

# The clock may still be at 1970 here (the DS3231 driver comes up at about the same time). e2fsck would then record a
# check older than the last mount, and resize2fs would refuse. s_mtime and s_wtime are at 1024+0x2c of the partition.
last=$(dd if="$P2" bs=4 skip=267 count=2 2> /dev/null | od -An -tu4 | tr -s ' ' '\n' | sort -n | tail -n 1)
if [ -n "$last" ] && [ "$(date +%s)" -lt "$last" ]; then
    run date -s "@$((last + 60))"
fi

say "root $((old / 2048)) MiB -> $ROOT_MIB MiB, the rest becomes /data. KEEP THE POWER ON, this takes minutes"
check || give_up "e2fsck found errors it could not fix, nothing changed"
run resize2fs "$P2" "$((ROOT_MIB - MARGIN_MIB))M" || { check; give_up "resize2fs failed, the partition table is unchanged"; }
check || give_up "e2fsck after the shrink failed, the partition table is unchanged"

say "writing the partition table"
new="label: dos
$(echo "$table" | grep '^label-id:')
unit: sectors

$(echo "$table" | grep "^/dev/" | sed "s|^\($P2 : start= *$start, size= *\)$old,|\1$size,|")
$P3 : start=$((start + size)), type=83"
echo "$new" >> "$LOG"
echo "$new" | sfdisk --no-tell-kernel --no-reread "$DISK" >> "$LOG" 2>&1 || {
    echo "$table" | sfdisk --no-tell-kernel --no-reread "$DISK" >> "$LOG" 2>&1
    run resize2fs "$P2"
    give_up "sfdisk failed, restored the old table"
}
sync
if [ -z "${OSES_SPLIT_TEST_RELOAD:-}" ]; then
    run blockdev --rereadpt "$DISK"
else
    run $OSES_SPLIT_TEST_RELOAD
fi
i=0
while { [ ! -b "$P3" ] || [ "$(blockdev --getsz "$P2")" != "$size" ]; } && [ "$i" -lt 20 ]; do sleep 1; i=$((i + 1)); done
[ -b "$P3" ] && [ "$(blockdev --getsz "$P2")" = "$size" ] ||
    give_up "the kernel does not see the new table yet; the next boot will, "convert-card.sh data" then finishes"

run resize2fs "$P2"
check || say "e2fsck after the grow failed"
run "$MKE2FS" -t ext4 -q -F -E nodiscard -i 65536 -L oses-data -m 1 "$P3" || give_up "mkfs on $P3 failed"
sync
say "DONE"
exit 0
