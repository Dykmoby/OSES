#!/bin/sh
# Install the OSES systemd units, sudoers rules and helper scripts on the console.
#
#   sudo sh install-system.sh [--start] [<system-dir>]
#
# <system-dir> is a copy of the repository's system/ folder (default: the one
# next to this script). Installs:
#   *.service                  -> /etc/systemd/system/   (enabled, not started)
#   oses-rollback, oses-supervisor-post, oses-usb-hub-*, oses-wifi-ht-fix -> /usr/local/sbin/
#   sudoers.d/oses             -> /etc/sudoers.d/oses     (checked with visudo first)
#   i2c-dev                    -> /etc/modules-load.d/oses.conf (and loaded now)
# The OSES binaries themselves come with the system package in
# /data/system/current (deploy-system.sh / OTA), not from here.
#
# --start  also (re)start oses-statusd and oses-supervisor now (the supervisor
#          takes tty1 from getty@tty1; stopping it gives tty1 back to getty).
set -eu

START=0
if [ "${1:-}" = --start ]; then
    START=1
    shift
fi
SRC=${1:-$(cd "$(dirname "$0")/../system" && pwd)}
UNITS="oses-statusd.service oses-supervisor.service oses-rollback.service
       oses-usb-hub-check.service oses-usb-hub-watch.service oses-wifi-ht-fix.service"
SCRIPTS="oses-rollback oses-supervisor-post oses-usb-hub-check oses-usb-hub-watch oses-wifi-ht-fix"
ENABLE="oses-statusd.service oses-supervisor.service
        oses-usb-hub-check.service oses-usb-hub-watch.service oses-wifi-ht-fix.service"

die() { echo "install-system: $*" >&2; exit 1; }
log() { echo "install-system: $*"; }

[ "$(id -u)" = 0 ] || die "run as root (sudo)"
for f in $UNITS $SCRIPTS sudoers.d/oses; do
    [ -f "$SRC/$f" ] || die "missing $SRC/$f"
done

# sudoers: validate the file on its own, install under a name sudo ignores
# (contains a dot), validate the whole configuration, then rename into place.
visudo -cf "$SRC/sudoers.d/oses" >/dev/null || die "sudoers.d/oses does not pass visudo -c"
tmp=/etc/sudoers.d/.oses.new
install -m 0440 -o root -g root "$SRC/sudoers.d/oses" "$tmp"
visudo -cf "$tmp" >/dev/null || { rm -f "$tmp"; die "installed copy fails visudo -c"; }
backup=""
if [ -f /etc/sudoers.d/oses ]; then
    backup=/etc/sudoers.d/.oses.old
    cp -p /etc/sudoers.d/oses "$backup"
fi
mv -f "$tmp" /etc/sudoers.d/oses
if ! visudo -c >/dev/null; then
    if [ -n "$backup" ]; then mv -f "$backup" /etc/sudoers.d/oses; else rm -f /etc/sudoers.d/oses; fi
    die "sudo configuration invalid with the new file; restored the old state"
fi
rm -f "$backup"
log "installed /etc/sudoers.d/oses"

for f in $SCRIPTS; do
    install -m 0755 -o root -g root "$SRC/$f" "/usr/local/sbin/$f"
done
for f in $UNITS; do
    install -m 0644 -o root -g root "$SRC/$f" "/etc/systemd/system/$f"
done
log "installed units and scripts"

# oses-statusd probes the MAX17048 fuel gauge on /dev/i2c-1 at start; the
# i2c-dev module that creates it is not loaded at boot by default.
printf '# OSES: /dev/i2c-1 for oses-statusd (battery gauge)\ni2c-dev\n' > /etc/modules-load.d/oses.conf
modprobe i2c-dev || log "warning: modprobe i2c-dev failed"

mkdir -p /data/system
chown pi:pi /data /data/system

systemctl daemon-reload
# shellcheck disable=SC2086
systemctl enable $ENABLE
log "enabled: $(echo $ENABLE)"

if [ ! -x /data/system/current/bin/oses-supervisor ]; then
    log "warning: /data/system/current/bin/oses-supervisor is missing: deploy a system package before starting"
fi

if [ "$START" = 1 ]; then
    systemctl restart oses-statusd.service
    systemctl restart oses-supervisor.service
    log "started oses-statusd and oses-supervisor"
else
    log "not started; reboot or run: sudo systemctl start oses-statusd oses-supervisor"
fi
