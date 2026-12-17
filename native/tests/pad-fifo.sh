#!/bin/sh
# Virtual gamepad on the console for end-to-end tests of the shell, driven from
# separate ssh calls through a FIFO (uinput-pad, needs sudo -n and /dev/uinput).
#
#   pad-fifo.sh start                 create the pad (the shell restarts itself
#                                     ~2 s later: raylib DRM scans input only at start)
#   pad-fifo.sh press cross           any uinput-pad command: press/down/up/sleep
#   pad-fifo.sh down start; pad-fifo.sh down select; sleep 1.8; ...   "home" combo
#   pad-fifo.sh stop                  remove the pad
#
# Buttons: cross circle triangle square, dpup dpdown dpleft dpright, start select,
# tl tr tl2 tr2, mode, thumbl thumbr (see uinput-pad.c).
# Env: OSES_PAD_BIN (default ../build/uinput-pad next to this script),
#      OSES_PAD_DIR (default ~/oses-dev/padctl).
D=${OSES_PAD_DIR:-$HOME/oses-dev/padctl}
BIN=${OSES_PAD_BIN:-$(cd "$(dirname "$0")/.." && pwd)/build/uinput-pad}
case "$1" in
start)
    [ -x "$BIN" ] || { echo "no $BIN (make in native/ first)" >&2; exit 1; }
    mkdir -p "$D"; rm -f "$D/fifo"; mkfifo "$D/fifo"
    # A writer that never closes keeps uinput-pad from seeing EOF between commands.
    setsid sh -c "exec sleep infinity > '$D/fifo'" < /dev/null > /dev/null 2>&1 &
    echo $! > "$D/holder.pid"
    setsid sudo -n "$BIN" < "$D/fifo" > "$D/pad.log" 2>&1 &
    sleep 1; cat "$D/pad.log";;
stop)
    [ -p "$D/fifo" ] && echo quit > "$D/fifo"
    sleep 0.5
    [ -f "$D/holder.pid" ] && kill "$(cat "$D/holder.pid")" 2>/dev/null
    rm -rf "$D";;
*)
    [ -p "$D/fifo" ] || { echo "pad not started" >&2; exit 1; }
    printf '%s\n' "$*" > "$D/fifo";;
esac
