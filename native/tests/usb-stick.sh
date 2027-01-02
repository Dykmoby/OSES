#!/bin/bash
# A USB stick made of kernel modules, to check the shell and oses-usb on the console without a real one: a mass-storage
# gadget (g_mass_storage on usbip-vudc) plugged into a virtual USB host (vhci-hcd). The system sees a real USB disk.
#
#   usb-stick.sh make <file> vfat|exfat|ntfs|ext4|raw [MB]   a stick's contents (sparse; /tmp is RAM)
#   usb-stick.sh plug <file>                                 put it in
#   usb-stick.sh yank                                        pull it out without ejecting
set -eu
VUDC=/sys/devices/platform/usbip-vudc.0
VHCI=/sys/devices/platform/vhci_hcd.0

make_image() {
    local file=$1 type=$2 mb=${3:-200} loop
    rm -f "$file"; truncate -s "${mb}M" "$file"
    [ "$type" = raw ] && return
    echo 'start=2048, type=c' | sudo sfdisk -q "$file"
    loop=$(sudo losetup --show -Pf "$file")
    case $type in
        vfat) sudo mkfs.vfat -F 32 -n FLESHKA "${loop}p1" ;;
        exfat) sudo mkfs.exfat -q -L "Флешка" "${loop}p1" ;;
        ntfs) sudo mkfs.ntfs -q -Q -L "Мой диск" "${loop}p1" ;;
        ext4) sudo mkfs.ext4 -q -L linux "${loop}p1" ;;
    esac
    sudo losetup -d "$loop"
}

plug() {
    sudo modprobe -a usbip-vudc vhci-hcd
    sudo modprobe -r g_mass_storage 2> /dev/null || true
    sudo modprobe g_mass_storage file="$(realpath "$1")" removable=1 stall=0
    sudo python3 - "$VUDC" "$VHCI" <<'EOF'
import socket, sys
vudc, vhci = sys.argv[1:]
server = socket.create_server(("127.0.0.1", 0))
host = socket.create_connection(server.getsockname())
device, _ = server.accept()
for s in (host, device):
    s.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
def put(path, text):
    with open(path, "w") as f:
        f.write(text)
put(vudc + "/usbip_sockfd", f"{device.fileno()}\n")
put(vhci + "/attach", f"0 {host.fileno()} 0 3\n")  # port, socket, device id, high speed
EOF
    # usbip-vudc wants a whole transfer in one piece of memory: on 463 MB it may not find 128 KB, and hangs up.
    for _ in $(seq 50); do
        for d in /sys/block/sd*/queue/max_sectors_kb; do
            [ -e "$d" ] && echo 16 | sudo tee "$d" > /dev/null && return
        done
        sleep 0.1
    done
}

yank() { echo 0 | sudo tee $VHCI/detach > /dev/null; }

case ${1:-} in
    make) make_image "${@:2}" ;;
    plug) plug "$2" ;;
    yank) yank ;;
    *) sed -n '2,8p' "$0"; exit 2 ;;
esac
