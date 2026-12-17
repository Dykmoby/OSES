#!/bin/sh
# Fake Oses.Shell for the supervisor tests. Each run takes the first line of
# $OSES_TEST_DIR/shell-actions (and removes it):
#   launch <id>     write $OSES_RUN_DIR/launch, exit 0
#   exit <code>     exit with code
#   sleep <s> <code>
#   ignore-term     ignore SIGTERM, run forever
#   (empty)/wait    run until SIGTERM, then exit 0
log() { echo "$*" >> "$OSES_TEST_DIR/shell.log"; }
action=$(head -n 1 "$OSES_TEST_DIR/shell-actions" 2>/dev/null)
[ -n "$action" ] && sed -i '1d' "$OSES_TEST_DIR/shell-actions"
log "start $(cat ../version 2>/dev/null) $(date +%s.%N) ${action:-wait} sock=$OSES_STATUS_SOCKET data=$OSES_DATA_DIR run=$OSES_RUN_DIR"
set -- $action
case $1 in
    launch)
        printf '%s\n' "$2" > "$OSES_RUN_DIR/launch.tmp" && mv "$OSES_RUN_DIR/launch.tmp" "$OSES_RUN_DIR/launch"
        exit 0 ;;
    exit) exit "$2" ;;
    sleep) sleep "$2"; exit "$3" ;;
    ignore-term) trap 'log "ignored TERM"' TERM; while :; do sleep 0.2; done ;;
    *) trap 'log "term $(date +%s.%N)"; exit 0' TERM; while :; do sleep 0.2; done ;;
esac
