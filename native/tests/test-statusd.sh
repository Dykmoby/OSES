#!/bin/bash
# oses-statusd tests in a sandbox OSES_RUN_DIR.
# The combo test creates a virtual gamepad through /dev/uinput (needs sudo -n);
# it is skipped without it. Usage: test-statusd.sh [build-dir] [test-name...]
[ -n "$1" ] && [ -d "$1" ] && { BUILD=$(cd "$1" && pwd); shift; }
. "$(dirname "$0")/lib.sh"

rss_kb() { awk '/^VmRSS/ { print $2 }' "/proc/$1/status"; }

t_protocol() {
    begin "status socket protocol"
    start_statusd || bad "socket not created"
    python3 "$TESTS_DIR/status-proto.py" "$T/run/status.sock" > "$T/proto.out" 2>&1 && ok "protocol checks" || bad "protocol checks"
    sed 's/^/  /' "$T/proto.out"
    local mine nm
    mine=$(python3 -c 'import json,socket,sys; s=socket.socket(socket.AF_UNIX); s.connect(sys.argv[1]); s.sendall(b"status\n"); print(json.loads(s.makefile().readline())["wifi"]["ssid"])' "$T/run/status.sock")
    nm=$(nmcli -t -f ACTIVE,SSID dev wifi list --rescan no 2>/dev/null | sed -n 's/^yes://p' | head -n 1)
    [ "$mine" = "${nm:-None}" ] && ok "SSID matches nmcli (\"$mine\")" || bad "SSID \"$mine\" vs nmcli \"$nm\""
    local stat
    stat=$(ls -l "$T/run/status.sock")
    say "  $stat"
    [ "$(stat -c %a "$T/run/status.sock")" = 660 ] && ok "socket mode 0660" || bad "socket mode"
    say "  VmRSS: $(rss_kb "$SD") kB"
    [ "$(rss_kb "$SD")" -lt 2048 ] && ok "RSS < 2 MB" || bad "RSS too big"
    kill -TERM "$SD"
    wait_for 3 '! kill -0 $SD 2>/dev/null' && [ ! -e "$T/run/status.sock" ] && ok "SIGTERM: exits and removes the socket" || bad "stop"
    end
}

# pad <command>... : feed the virtual pad
pad() { for c in "$@"; do echo "$c" >&3; done; }

fake_game() {
    setsid sh -c 'trap "echo \"TERM \$(date +%s.%N)\" >> \"$OSES_TEST_DIR/game.log\"; exit 0" TERM; while :; do sleep 0.2; done' \
        < /dev/null > /dev/null 2>&1 &
    GP=$!
    BG_PIDS="$BG_PIDS $GP"
    echo "$GP" > "$T/run/game.pid"
}

t_combo() {
    begin "home combo on a virtual gamepad (uinput), hot-plug"
    if ! have_uinput; then
        say "  skipped: needs sudo -n and /dev/uinput (or OSES_TEST_NO_UINPUT is set)"
        end
        return
    fi
    start_statusd
    mkfifo "$T/pad"
    sudo -n "$BUILD/uinput-pad" < "$T/pad" > "$T/pad.log" 2>&1 &
    PADP=$!
    exec 3> "$T/pad"
    wait_for 5 'grep -q "watching .*OSES test pad" "$T/statusd.log"' && ok "new pad picked up via inotify" || bad "pad not seen"

    fake_game
    pad "down start" "down select"; sleep 0.8; pad "up select" "up start"
    sleep 1.2
    kill -0 "$GP" 2> /dev/null && [ ! -e "$T/run/home" ] && ok "0.8 s hold ignored" || bad "short hold triggered"

    local t0 d
    t0=$(now)
    pad "down select" "down start"
    wait_for 4 'grep -q "^TERM" "$T/game.log" 2>/dev/null'
    d=$(fsub "$(awk '/^TERM/ { print $2 }' "$T/game.log")" "$t0")
    fbetween "$d" 1.45 1.8 && ok "game got SIGTERM ${d} s after both buttons went down" || bad "SIGTERM after ${d} s"
    [ "$(cat "$T/run/home" 2>/dev/null)" = "$GP" ] && ok "home flag holds the game pid" || bad "home flag"
    sleep 2
    [ "$(grep -c '^TERM' "$T/game.log")" = 1 ] && ok "held longer: fired once" || bad "fired more than once"
    pad "up start" "up select"

    # Pad drops off (hub reset) and comes back.
    pad "recreate"
    wait_for 8 '[ "$(grep -c "watching .*OSES test pad" "$T/statusd.log")" -ge 2 ]' \
        && grep -q "closed" "$T/statusd.log" && ok "pad removed and re-added" || bad "re-add not seen"
    rm -f "$T/run/home" "$T/game.log"
    fake_game
    pad "down start" "down select"
    wait_for 4 'grep -q "^TERM" "$T/game.log" 2>/dev/null' && ok "combo works after re-plug" || bad "no SIGTERM after re-plug"
    pad "up start" "up select"

    rm -f "$T/run/game.pid"
    pad "down start" "down select"; sleep 1.8; pad "up start" "up select"
    grep -q "no game running" "$T/statusd.log" && ok "no game.pid: nothing to kill" || bad "no-game case"

    say "  VmRSS after the combo tests: $(rss_kb "$SD") kB"
    pad "quit"
    exec 3>&-
    wait "$PADP"
    say "  statusd log:"
    sed 's/^/    /' "$T/statusd.log"
    end
}

t_integration() {
    begin "statusd + supervisor: combo on a virtual pad stops a stubborn game"
    if ! have_uinput; then
        say "  skipped: needs sudo -n and /dev/uinput (or OSES_TEST_NO_UINPUT is set)"
        end
        return
    fi
    mk_system 1.0 good; link "$T/data/system" current 1.0
    mk_game demo 1.0 fake; use_game demo 1.0
    echo ignore-term > "$T/game-mode"
    echo "launch demo" > "$T/shell-actions"
    start_statusd
    start_supervisor
    mkfifo "$T/pad"
    sudo -n "$BUILD/uinput-pad" < "$T/pad" > "$T/pad.log" 2>&1 &
    PADP=$!
    exec 3> "$T/pad"
    wait_for 5 '[ -s "$T/run/game.pid" ] && grep -q "OSES test pad" "$T/statusd.log"' || bad "game or pad not up"
    sleep 0.5
    say "  RSS: oses-statusd $(rss_kb "$SD") kB, oses-supervisor $(rss_kb "$SUP") kB"
    local t0 d
    t0=$(now)
    pad "down start" "down select"
    wait_for 12 '[ -f "$T/run/last-exit" ]'
    d=$(fsub "$(now)" "$t0")
    pad "up start" "up select" "quit"
    exec 3>&-
    wait "$PADP"
    say "  last-exit: $(cat "$T/run/last-exit")"
    fbetween "$d" 6.4 7.5 && ok "game gone ${d} s after pressing (1.5 s hold + 5 s grace)" || bad "took ${d} s"
    [ "$(json_get "$T/run/last-exit" 'd["signal"], d["home"]')" = "(9, True)" ] && ok "last-exit: SIGKILL, home" || bad "last-exit"
    wait_for 3 '[ "$(shell_starts)" -ge 2 ]' && ok "back in the shell" || bad "shell not restarted"
    end
}

ALL="t_protocol t_combo t_integration"
for t in ${*:-$ALL}; do "$t"; done
summary
