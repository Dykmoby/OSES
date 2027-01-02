#!/bin/bash
# oses-persist and oses-root tests in a sandbox: mount, mountpoint, timedatectl and netplan are fakes.
# Usage: test-root.sh [build-dir]
[ -n "$1" ] && [ -d "$1" ] && { BUILD=$(cd "$1" && pwd); shift; }
. "$(dirname "$0")/lib.sh"
SYSTEM=$(cd "$TESTS_DIR/../../system" && pwd)

setup() {
    mkdir -p "$T/bin" "$T/root/etc/netplan" "$T/root/etc/NetworkManager/system-connections" "$T/root/var/lib/NetworkManager" "$T/root/var/lib/bluetooth/AA" "$T/boot"
    echo home > "$T/root/etc/netplan/90-NM-1.yaml"; chmod 600 "$T/root/etc/netplan/90-NM-1.yaml"
    echo pad > "$T/root/var/lib/bluetooth/AA/info"
    # A bind mount becomes a symlink.
    cat > "$T/bin/mount" <<'EOF2'
#!/bin/sh
echo "mount $*" >> "$OSES_TEST_DIR/calls"
[ "$1" = --bind ] && { rm -rf "$3"; ln -s "$2" "$3"; }
exit 0
EOF2
    cat > "$T/bin/mountpoint" <<'EOF2'
#!/bin/sh
[ "$2" = "$OSES_DATA_DIR" ] && { [ ! -e "$OSES_TEST_DIR/no-data" ]; exit; }
[ -L "$2" ]
EOF2
    for n in timedatectl netplan; do printf '#!/bin/sh\necho "%s $*" >> "$OSES_TEST_DIR/calls"\n' "$n" > "$T/bin/$n"; done
    chmod +x "$T/bin/"*
    export OSES_PERSIST_ROOT=$T/root OSES_MOUNT=$T/bin/mount OSES_MOUNTPOINT=$T/bin/mountpoint \
        OSES_TIMEDATECTL=$T/bin/timedatectl OSES_NETPLAN=$T/bin/netplan OSES_BOOT_DIR=$T/boot OSES_PROC_MOUNTS=$T/mounts
    : > "$T/calls"; echo "overlayroot / overlay rw 0 0" > "$T/mounts"
}
persist() { sh "$SYSTEM/oses-persist" "$@" >> "$T/out" 2>&1; }
# power_cut: / is the card's again, /data stays
power_cut() { rm -rf "$T/root"; cp -a "$T/card" "$T/root"; : > "$T/calls"; }

t_persist() {
    begin "oses-persist: networks, gamepads and the time zone outlive a power cut"
    setup; cp -a "$T/root" "$T/card"
    persist boot && ok "exit 0" || bad "$(cat "$T/out")"
    [ "$(stat -c %a "$T/data/persist")" = 700 ] && [ "$(stat -c %a "$T/data/persist/netplan/90-NM-1.yaml")" = 600 ] && ok "0700, file modes kept" || bad "modes"
    cmp -s "$T/data/persist/netplan/90-NM-1.yaml" "$T/card/etc/netplan/90-NM-1.yaml" && ok "the card's network copied" || bad "no copy"
    [ "$(tail -n 1 "$T/calls")" = "netplan " ] && ok "netplan read again after the mounts" || bad "$(cat "$T/calls")"
    echo cafe > "$T/root/etc/netplan/90-NM-2.yaml"; rm "$T/root/etc/netplan/90-NM-1.yaml"
    echo pad2 > "$T/root/var/lib/bluetooth/AA/info"
    persist timezone Europe/Moscow && grep -qx "timedatectl set-timezone Europe/Moscow" "$T/calls" && ok "zone set" || bad "zone"
    power_cut; persist boot
    [ "$(ls "$T/root/etc/netplan/")" = 90-NM-2.yaml ] && ok "the added network is there, the forgotten one is not" || bad "$(ls "$T/root/etc/netplan/")"
    [ "$(cat "$T/root/var/lib/bluetooth/AA/info")" = pad2 ] && ok "gamepad" || bad "gamepad"
    [ "$(readlink "$T/root/etc/localtime")" = /usr/share/zoneinfo/Europe/Moscow ] && ok "time zone" || bad "time zone: $(readlink "$T/root/etc/localtime")"
    : > "$T/calls"; persist boot; grep -q "^mount" "$T/calls" && bad "mounted twice" || ok "a second run mounts nothing"
    echo "/dev/mmcblk0p2 / ext4 rw 0 0" > "$T/mounts"; persist boot; grep -qx "mount -o remount,rw /boot/firmware" "$T/calls" && ok "writable root: the boot partition too" || bad "$(cat "$T/calls")"
    persist timezone ../../etc/passwd && bad "bad zone accepted" || ok "bad zone refused"
    persist timezone Nowhere/City && bad "unknown zone accepted" || ok "unknown zone refused"
    end
}

t_persist_cut() {
    begin "oses-persist: a cut first copy is redone; without /data nothing changes"
    setup; cp -a "$T/root" "$T/card"
    mkdir -p "$T/data/persist/.netplan.new"; echo half > "$T/data/persist/.netplan.new/x"
    persist boot
    [ "$(ls "$T/data/persist/netplan")" = 90-NM-1.yaml ] && ok "redone from the card" || bad "$(ls "$T/data/persist/netplan")"
    power_cut; touch "$T/no-data"; persist boot && ok "exit 0" || bad "exit"
    grep -q mount "$T/calls" && bad "mounted" || ok "no mounts"
    [ "$(cat "$T/root/etc/netplan/90-NM-1.yaml")" = home ] && ok "the card's own network is used" || bad "network"
    end
}

t_root() {
    begin "oses-root: the switch in cmdline.txt"
    setup
    local line="console=tty1 root=PARTUUID=f690c64a-02 rootfstype=ext4 rootwait"
    echo "$line" > "$T/boot/cmdline.txt"
    printf '/dev/mmcblk0p2 / ext4 rw 0 0\n/dev/mmcblk0p1 %s vfat rw,relatime 0 0\n' "$T/boot" > "$T/mounts"
    local out; out=$(sh "$SYSTEM/oses-root" ro)
    [ "$(cat "$T/boot/cmdline.txt")" = "overlayroot=tmpfs:recurse=0 $line" ] && ok ro || bad "$(cat "$T/boot/cmdline.txt")"
    [ "$out" = "now: writable, after a reboot: read-only" ] && ok "says so" || bad "$out"
    sh "$SYSTEM/oses-root" ro > /dev/null; [ "$(grep -o overlayroot= "$T/boot/cmdline.txt" | wc -l)" = 1 ] && ok "twice: one word" || bad "$(cat "$T/boot/cmdline.txt")"
    printf 'overlayroot / overlay rw 0 0\n/dev/mmcblk0p1 %s vfat ro,relatime 0 0\n' "$T/boot" > "$T/mounts"
    out=$(sh "$SYSTEM/oses-root" rw)
    [ "$(cat "$T/boot/cmdline.txt")" = "$line" ] && [ "$out" = "now: read-only, after a reboot: writable" ] && ok rw || bad "$out / $(cat "$T/boot/cmdline.txt")"
    [ "$(cat "$T/calls")" = "$(printf 'mount -o remount,rw %s\nmount -o remount,ro %s' "$T/boot" "$T/boot")" ] && ok "boot partition writable only meanwhile" || bad "$(cat "$T/calls")"
    touch "$T/no-data"; sh "$SYSTEM/oses-root" ro > /dev/null 2>&1 && bad "ro without /data" || ok "refused without a /data partition"
    [ "$(cat "$T/boot/cmdline.txt")" = "$line" ] && ok "file untouched" || bad "file changed"
    rm "$T/no-data"; : > "$T/boot/cmdline.txt"; sh "$SYSTEM/oses-root" ro > /dev/null 2>&1 && bad "wrote a line without root=" || ok "refuses an empty command line"
    end
}

for t in ${*:-t_persist t_persist_cut t_root}; do $t; done
summary
