#!/bin/sh
# Install the OSES system files on the console by hand (deploy-system.sh, or
# the first installation of the mechanism on a console that had none).
#
#   sudo sh /data/system/current/scripts/install-system.sh [--start]
#
# Runs system/oses-system-apply of the package this script belongs to: the
# same code that OTA and every boot run (oses-system-apply.service). It brings
# the systemd units, helpers in /usr/local/sbin, /etc/sudoers.d/oses and
# /etc/modules-load.d/oses.conf in line with the version /data/system/current
# points to, enables the units with an [Install] section and removes what an
# earlier version installed and this one lacks. Run it from the current
# version's package, after switching current. Installs itself too, so from now
# on the OTA path keeps everything up to date.
#
# --start  also (re)start oses-statusd and oses-supervisor now (the supervisor
#          takes tty1 from getty@tty1; stopping it gives tty1 back to getty).
set -eu

START=0
case "${1:-}" in
    --start) START=1 ;;
    "") ;;
    *) echo "usage: sudo sh install-system.sh [--start]" >&2; exit 2 ;;
esac
HERE=$(cd "$(dirname "$0")/.." && pwd)

die() { echo "install-system: $*" >&2; exit 1; }
log() { echo "install-system: $*"; }

[ "$(id -u)" = 0 ] || die "run as root (sudo)"
[ -f "$HERE/system/oses-system-apply" ] || die "missing $HERE/system/oses-system-apply"

mkdir -p /data/system
chown pi:pi /data /data/system

rc=0
sh "$HERE/system/oses-system-apply" || rc=$?
if [ "$rc" != 0 ]; then
    log "oses-system-apply failed (exit $rc): see the messages above and /data/system/apply.log"
fi

if [ ! -x /data/system/current/bin/oses-supervisor ]; then
    log "warning: /data/system/current/bin/oses-supervisor is missing: deploy a system package before starting"
fi

if [ "$START" = 1 ]; then
    systemctl restart oses-statusd.service oses-supervisor.service
    log "started oses-statusd and oses-supervisor"
else
    log "services not restarted; reboot or run: sudo systemctl restart oses-statusd oses-supervisor"
fi
exit "$rc"
