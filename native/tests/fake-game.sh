#!/bin/sh
# Fake game for the supervisor tests. Behaviour from $OSES_TEST_DIR/game-mode:
#   exit <code>     log the environment and exit
#   trap-term       run until SIGTERM, then exit 0 (a well-behaved game)
#   ignore-term     ignore SIGTERM, run forever (needs SIGKILL)
#   orphan          leave a TERM-ignoring child in the group and exit 0
log() { echo "$*" >> "$OSES_TEST_DIR/game.log"; }
mode=$(cat "$OSES_TEST_DIR/game-mode" 2>/dev/null)
mode=${mode:-exit 0}
log "start $(date +%s.%N) pid=$$ pgid=$(ps -o pgid= -p $$ | tr -d ' ') mode=$mode"
log "pwd=$(pwd -P)"
env | grep '^OSES_' | grep -v OSES_TEST_DIR | sort >> "$OSES_TEST_DIR/game.log"
set -- $mode
case $1 in
    exit) exit "$2" ;;
    trap-term) trap 'log "got TERM $(date +%s.%N)"; exit 0' TERM; while :; do sleep 0.2; done ;;
    ignore-term) trap 'log "ignored TERM $(date +%s.%N)"' TERM; while :; do sleep 0.2; done ;;
    orphan)
        (trap '' TERM; exec sleep 300) &
        log "orphan=$!"
        exit 0 ;;
esac
