#!/bin/bash
# Tests initramfs-split.sh on a sparse image shaped like the console's card (loop device). Needs root, e2fsprogs, fdisk:
#   docker run --rm --privileged -v /dev:/dev -v <this folder>:/w:ro debian:trixie bash /w/test-split.sh
# With an argument it splits that raw image file instead (a rehearsal on a real copy; the file is changed).
set -u
HERE=$(cd "$(dirname "$0")" && pwd)
W=$(mktemp -d /var/tmp/split.XXXX)
fails=0
ok() { echo "  ok: $*"; }
bad() { echo "  FAIL: $*"; fails=$((fails + 1)); }
cleanup() { umount "$W/m" 2>/dev/null; [ -n "${L:-}" ] && losetup -d "$L" 2>/dev/null; rm -rf "$W"; }
trap cleanup EXIT
mkdir -p "$W/m"

attach() { L=$(losetup -fP --show "$1"); for _ in 1 2 3 4 5 6 7 8 9 10; do [ -b "${L}p2" ] && return; sleep 0.3; done; echo "no ${L}p2"; exit 1; }
detach() { losetup -d "$L"; L=; }
split() { env OSES_SPLIT_DISK="$L" OSES_SPLIT_LOG="$W/log" "$@" sh "$HERE/initramfs-split.sh"; }
sums() { mount -o ro "$1" "$W/m" && (cd "$W/m" && find . -xdev -type f ! -path ./var/swap -print0 | sort -z | xargs -0 sha256sum) > "$2"; (cd "$W/m" && find . -xdev -printf '%p %y %m %U:%G %l\n' | sort) > "$2.meta"; umount "$W/m"; }

make_card() {  # file, sectors of partition 2
    truncate -s $(((1064960 + $2) * 512)) "$1"
    printf 'label: dos\nlabel-id: 0xf690c64a\nunit: sectors\n\nstart=16384, size=1048576, type=c\nstart=1064960, size=%s, type=83\n' "$2" | sfdisk -q "$1"
    attach "$1"
    mkfs.ext4 -q -L rootfs "${L}p2"
    mount "${L}p2" "$W/m"
    mkdir -p "$W/m/data/games" "$W/m/etc"
    # Spread files over the whole partition, so that the shrink has to move them.
    for i in $(seq 1 40); do
        fallocate -l $((($2 / 2048 / 50))) -o 0 "$W/m/fill$i" 2>/dev/null
        fallocate -l "$(($2 * 512 / 50))" "$W/m/fill$i"
        head -c 3000000 /dev/urandom > "$W/m/data/games/f$i"
    done
    rm -f "$W"/m/fill*
    ln -s versions/1 "$W/m/data/current"; echo hello > "$W/m/etc/x"; chown 1000:1000 "$W/m/data"
    umount "$W/m"
}

if [ $# -gt 0 ]; then
    attach "$1"
    sums "${L}p2" "$W/before"
    time split
    sums "${L}p2" "$W/after"
    sfdisk -l "$L"
    cmp "$W/before" "$W/after" && cmp "$W/before.meta" "$W/after.meta" && ok "$(wc -l < "$W/before") files identical" || bad "files differ"
    e2fsck -fn "${L}p2" > /dev/null 2>&1 && e2fsck -fn "${L}p3" > /dev/null 2>&1 && ok "both clean" || bad "e2fsck"
    dumpe2fs -h "${L}p2" 2>/dev/null | grep -E "^Block count|^Free blocks"
    exit "$fails"
fi

echo "1. a normal split"
make_card "$W/a.img" 243318784
sums "${L}p2" "$W/before"
split | sed 's/^/    /'
grep -q "oses-split: DONE" "$W/log" && ok done || { bad "not done"; tail -20 "$W/log"; }
[ "$(sfdisk -d "$L" | grep -c start=)" = 3 ] && [ "$(blockdev --getsz "${L}p2")" = 33554432 ] && ok "partitions" || bad "partitions"
[ "$(sfdisk -d "$L" | grep label-id)" = "label-id: 0xf690c64a" ] && ok "disk id kept (PARTUUID in fstab)" || bad "disk id"
sfdisk -d "$L" | grep -q "p1 : start= *16384, size= *1048576, type=c" && ok "boot partition untouched" || bad "boot partition"
[ "$(blkid -o value -s LABEL "${L}p3")" = oses-data ] && ok label || bad label
e2fsck -fn "${L}p2" > /dev/null 2>&1 && e2fsck -fn "${L}p3" > /dev/null 2>&1 && ok "both clean" || bad "e2fsck"
[ "$(dumpe2fs -h "${L}p2" 2>/dev/null | sed -n 's/^Block count: *//p')" = 4194304 ] && ok "root fills its partition" || bad "root size"
sums "${L}p2" "$W/after"
cmp "$W/before" "$W/after" && cmp "$W/before.meta" "$W/after.meta" && ok "files identical" || bad "files differ"

echo "2. a second run changes nothing"
sfdisk -d "$L" > "$W/t1"; rm "$W/log"
split | sed 's/^/    /'
sfdisk -d "$L" | cmp - "$W/t1" && grep -q "expected exactly two" "$W/log" && ok "no-op" || bad "changed something"
detach; rm "$W/a.img"

echo "3. the data does not fit: nothing changes"
make_card "$W/b.img" 2097152
sums "${L}p2" "$W/before"; sfdisk -d "$L" > "$W/t1"; rm "$W/log"
split OSES_SPLIT_ROOT_MIB=300 | sed 's/^/    /'
sfdisk -d "$L" | cmp - "$W/t1" && grep -q "resize2fs failed" "$W/log" && ok "table unchanged" || bad "table"
sums "${L}p2" "$W/after"
cmp "$W/before" "$W/after" && e2fsck -fn "${L}p2" > /dev/null 2>&1 && ok "files identical, clean" || bad "files or fs"
detach; rm "$W/b.img"

echo "4. a small card: nothing to split"
make_card "$W/c.img" 2097152; rm "$W/log"
split | sed 's/^/    /'
grep -q "nothing to split" "$W/log" && ok refused || bad "not refused"
detach
echo "failed: $fails"
exit "$fails"
