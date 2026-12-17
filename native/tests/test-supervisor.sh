#!/bin/bash
# oses-supervisor tests in a sandbox (OSES_DATA_DIR / OSES_RUN_DIR under /tmp).
# Usage: test-supervisor.sh [build-dir] [test-name...]
[ -n "$1" ] && [ -d "$1" ] && { BUILD=$(cd "$1" && pwd); shift; }
. "$(dirname "$0")/lib.sh"

std_system() { mk_system 1.0 good; link "$T/data/system" current 1.0; }
std_game() { mk_game demo 1.0 fake; use_game demo 1.0; }
le() { json_get "$T/run/last-exit" "$1"; }

t_launch() {
    begin "launch: environment, cwd, setsid, last-exit"
    std_system; std_game
    echo "exit 7" > "$T/game-mode"
    echo "launch demo" > "$T/shell-actions"
    start_supervisor
    wait_for 10 '[ "$(shell_starts)" -ge 2 ]' && ok "shell -> game -> shell" || bad "shell not restarted after the game"
    local g="$T/game.log"
    grep -qx "OSES_SAVE_DIR=$T/data/saves/demo" "$g" && [ -d "$T/data/saves/demo" ] \
        && ok "OSES_SAVE_DIR set and created" || bad "OSES_SAVE_DIR"
    grep -qx "OSES_STATUS_SOCKET=$T/run/status.sock" "$g" && ok "OSES_STATUS_SOCKET" || bad "OSES_STATUS_SOCKET"
    grep -qx "OSES_GAME_ID=demo" "$g" && grep -qx "OSES_DATA_DIR=$T/data" "$g" \
        && ok "OSES_GAME_ID, OSES_DATA_DIR" || bad "OSES_GAME_ID/OSES_DATA_DIR"
    grep -qx "pwd=$(cd "$T/data/games/demo/versions/1.0" && pwd -P)" "$g" && ok "cwd is current/" || bad "cwd"
    grep -Eq 'pid=([0-9]+) pgid=\1 ' "$g" && ok "game is a process group leader (setsid)" || bad "pgid != pid"
    grep -q "sock=$T/run/status.sock data=$T/data run=$T/run" "$T/shell.log" && ok "shell environment" || bad "shell env"
    say "  last-exit: $(cat "$T/run/last-exit")"
    [ "$(le 'd["id"], d["version"], d["code"], d["signal"], d["home"], type(d["seconds"]).__name__')" = "('demo', '1.0', 7, None, False, 'float')" ] \
        && ok "last-exit fields" || bad "last-exit fields"
    [ ! -e "$T/run/game.pid" ] && [ ! -e "$T/run/launch" ] && ok "game.pid and launch removed" || bad "stale run files"
    end
}

t_home_kill() {
    begin "home: game ignores SIGTERM -> SIGKILL after 5 s"
    std_system; std_game
    echo "ignore-term" > "$T/game-mode"
    echo "launch demo" > "$T/shell-actions"
    start_supervisor
    wait_for 10 '[ -s "$T/run/game.pid" ]' || bad "no game.pid"
    local pid t0 t1 d
    pid=$(cat "$T/run/game.pid")
    sleep 0.5
    # exactly what oses-statusd does on Start+Select
    t0=$(now)
    echo "$pid" > "$T/run/home"
    kill -TERM -- "-$pid"
    wait_for 12 '[ -f "$T/run/last-exit" ]'
    t1=$(now); d=$(fsub "$t1" "$t0")
    grep -q "ignored TERM" "$T/game.log" && ok "game got SIGTERM and ignored it" || bad "no SIGTERM seen"
    fbetween "$d" 4.8 6.5 && ok "game gone ${d} s after SIGTERM" || bad "game gone after ${d} s"
    say "  last-exit: $(cat "$T/run/last-exit")"
    [ "$(le 'd["signal"], d["code"], d["home"]')" = "(9, None, True)" ] && ok "last-exit: signal 9, home true" || bad "last-exit"
    wait_for 3 '[ "$(shell_starts)" -ge 2 ]' && ok "back to the shell" || bad "shell not restarted"
    [ ! -e "$T/run/home" ] && ok "home flag cleared" || bad "home flag left"
    end
}

t_home_graceful() {
    begin "home: well-behaved game exits on SIGTERM"
    std_system; std_game
    echo "trap-term" > "$T/game-mode"
    echo "launch demo" > "$T/shell-actions"
    start_supervisor
    wait_for 10 '[ -s "$T/run/game.pid" ]' || bad "no game.pid"
    sleep 0.5
    local pid; pid=$(cat "$T/run/game.pid")
    echo "$pid" > "$T/run/home"; kill -TERM -- "-$pid"
    wait_for 3 '[ -f "$T/run/last-exit" ]' && ok "game exited within 3 s" || bad "game did not exit"
    [ "$(le 'd["code"], d["home"]')" = "(0, True)" ] && ok "last-exit: code 0, home true" || bad "last-exit $(cat "$T/run/last-exit")"
    end
}

t_backoff() {
    begin "shell crash backoff (1, 2, 5 s), no rollback without pending"
    std_system
    printf 'exit 3\nexit 3\nexit 3\nwait\n' > "$T/shell-actions"
    start_supervisor
    wait_for 15 '[ "$(shell_starts)" -ge 4 ]' || bad "shell not restarted 3 times"
    local gaps
    gaps=$(awk '/^start/ { if (p) printf "%.2f ", $3 - p; p = $3 }' "$T/shell.log")
    say "  gaps between shell starts: $gaps"
    set -- $gaps
    fbetween "$1" 1.0 1.6 && fbetween "$2" 2.0 2.6 && fbetween "$3" 5.0 5.6 && ok "backoff 1/2/5 s" || bad "backoff $gaps"
    [ "$(readlink "$T/data/system/current")" = versions/1.0 ] && ok "current untouched" || bad "current changed"
    end
}

t_sys_rollback() {
    begin "system rollback: new shell crashes 3 times -> previous, exit 10"
    mk_system 1.0 good; mk_system 2.0 bad
    link "$T/data/system" current 2.0; link "$T/data/system" previous 1.0
    echo 2.0 > "$T/data/system/pending"
    start_supervisor
    wait_for 20 '! kill -0 $SUP 2>/dev/null'
    wait "$SUP"; local code=$?
    [ "$code" = 10 ] && ok "supervisor exited with 10" || bad "exit code $code"
    [ "$(grep -c '^start 2.0' "$T/shell.log")" = 3 ] && ok "bad shell started 3 times" || bad "bad shell starts: $(grep -c '^start 2.0' "$T/shell.log")"
    [ "$(readlink "$T/data/system/current")" = versions/1.0 ] && ok "current -> versions/1.0" || bad "current -> $(readlink "$T/data/system/current")"
    [ ! -e "$T/data/system/pending" ] && [ ! -L "$T/data/system/previous" ] && ok "pending and previous removed" || bad "pending/previous left"
    say "  rollback.log: $(cat "$T/data/system/rollback.log")"
    grep -q "system: shell failed 3 times.*rolled back from versions/2.0 to versions/1.0" "$T/data/system/rollback.log" \
        && ok "rollback.log" || bad "rollback.log"
    # systemd would now restart the supervisor
    start_supervisor
    wait_for 5 'grep -q "^start 1.0" "$T/shell.log"' && ok "old shell runs after restart" || bad "old shell not started"
    end
}

t_sys_confirm() {
    begin "system pending confirmed after the shell ran 20 s"
    mk_system 1.0 good; mk_system 2.0 good
    link "$T/data/system" current 2.0; link "$T/data/system" previous 1.0
    echo 2.0 > "$T/data/system/pending"
    start_supervisor
    sleep 18
    [ -e "$T/data/system/pending" ] && ok "still pending at 18 s" || bad "confirmed too early"
    wait_for 5 '[ ! -e "$T/data/system/pending" ]' && ok "pending removed after 20 s" || bad "pending not removed"
    [ "$(readlink "$T/data/system/current")" = versions/2.0 ] && [ -L "$T/data/system/previous" ] \
        && ok "current and previous kept" || bad "links changed"
    end
}

t_game_rollback() {
    begin "game rollback: new version fails within 20 s -> previous + game.json"
    std_system
    mk_game demo 1.0 fake
    mk_game demo 2.0 'echo "start v2 $(date +%s.%N)" >> "$OSES_TEST_DIR/game.log"; exit 1'
    use_game demo 2.0; link "$T/data/games/demo" previous 1.0
    echo 2.0 > "$T/data/games/demo/pending"
    echo "exit 0" > "$T/game-mode"
    printf 'launch demo\nlaunch demo\n' > "$T/shell-actions"
    start_supervisor
    wait_for 15 '[ "$(shell_starts)" -ge 3 ]' || bad "shell not restarted twice"
    local g="$T/data/games/demo"
    [ "$(readlink "$g/current")" = versions/1.0 ] && ok "current -> versions/1.0" || bad "current -> $(readlink "$g/current")"
    [ "$(json_get "$g/game.json" 'd["version"]')" = 1.0 ] && ok "game.json restored (version 1.0)" || bad "game.json not restored"
    [ ! -e "$g/pending" ] && [ ! -L "$g/previous" ] && ok "pending and previous removed" || bad "pending/previous left"
    say "  rollback.log: $(cat "$T/data/system/rollback.log")"
    grep -q "game demo: game failed after .* (exit code 1); rolled back from versions/2.0 to versions/1.0" "$T/data/system/rollback.log" \
        && ok "rollback.log" || bad "rollback.log"
    grep -q "^start v2" "$T/game.log" && grep -q "mode=exit 0" "$T/game.log" && ok "second launch ran 1.0" || bad "launches"
    [ "$(le 'd["version"], d["code"]')" = "('1.0', 0)" ] && ok "last-exit of 1.0" || bad "last-exit $(cat "$T/run/last-exit")"
    end
}

t_game_confirm() {
    begin "game pending confirmed by exit 0"
    std_system
    mk_game demo 1.0 fake; mk_game demo 2.0 fake
    use_game demo 2.0; link "$T/data/games/demo" previous 1.0
    echo 2.0 > "$T/data/games/demo/pending"
    echo "exit 0" > "$T/game-mode"
    echo "launch demo" > "$T/shell-actions"
    start_supervisor
    wait_for 10 '[ "$(shell_starts)" -ge 2 ]'
    [ ! -e "$T/data/games/demo/pending" ] && [ "$(readlink "$T/data/games/demo/current")" = versions/2.0 ] \
        && ok "pending removed, still on 2.0" || bad "not confirmed"
    end
}

t_game_home_no_rollback() {
    begin "game pending: killed by home within 20 s is not a failure"
    std_system
    mk_game demo 1.0 fake; mk_game demo 2.0 fake
    use_game demo 2.0; link "$T/data/games/demo" previous 1.0
    echo 2.0 > "$T/data/games/demo/pending"
    echo "ignore-term" > "$T/game-mode"
    echo "launch demo" > "$T/shell-actions"
    start_supervisor
    wait_for 10 '[ -s "$T/run/game.pid" ]'
    sleep 0.5
    local pid; pid=$(cat "$T/run/game.pid")
    echo "$pid" > "$T/run/home"; kill -TERM -- "-$pid"
    wait_for 12 '[ -f "$T/run/last-exit" ]'
    [ -e "$T/data/games/demo/pending" ] && [ "$(readlink "$T/data/games/demo/current")" = versions/2.0 ] \
        && ok "no rollback, still pending" || bad "rolled back on home"
    end
}

t_exit_codes() {
    begin "shell exit 10 -> supervisor exits 10; exit 11 -> waits for stop"
    std_system
    echo "exit 10" > "$T/shell-actions"
    start_supervisor
    wait_for 5 '! kill -0 $SUP 2>/dev/null'
    wait "$SUP"; local code=$?
    [ "$code" = 10 ] && ok "exit 10 -> supervisor exit 10" || bad "exit code $code"
    echo "exit 11" > "$T/shell-actions"
    start_supervisor
    sleep 3
    kill -0 "$SUP" 2>/dev/null && [ "$(shell_starts)" = 2 ] && ok "exit 11 -> waiting, shell not restarted" || bad "exit 11 handling"
    kill -TERM "$SUP"
    wait_for 3 '! kill -0 $SUP 2>/dev/null'
    wait "$SUP"; code=$?
    [ "$code" = 0 ] && ok "SIGTERM while waiting -> exit 0" || bad "exit code $code"
    end
}

t_stop_during_game() {
    begin "SIGTERM to the supervisor while a stubborn game runs"
    std_system; std_game
    echo "ignore-term" > "$T/game-mode"
    echo "launch demo" > "$T/shell-actions"
    start_supervisor
    wait_for 10 '[ -s "$T/run/game.pid" ]'
    sleep 0.5
    local t0 d code
    t0=$(now)
    kill -TERM "$SUP"
    wait_for 10 '! kill -0 $SUP 2>/dev/null'
    d=$(fsub "$(now)" "$t0")
    wait "$SUP"; code=$?
    fbetween "$d" 4.8 6.5 && [ "$code" = 0 ] && ok "game killed, supervisor exited 0 after ${d} s" || bad "took ${d} s, code $code"
    [ "$(le 'd["signal"], d["home"]')" = "(9, True)" ] && ok "last-exit written" || bad "last-exit"
    [ "$(shell_starts)" = 1 ] && ok "shell not started again" || bad "shell restarted"
    end
}

t_stop_during_shell() {
    begin "SIGTERM to the supervisor while the shell ignores SIGTERM"
    std_system
    echo "ignore-term" > "$T/shell-actions"
    start_supervisor
    wait_for 5 '[ "$(shell_starts)" = 1 ]'
    sleep 0.5
    local t0 d code
    t0=$(now)
    kill -TERM "$SUP"
    wait_for 10 '! kill -0 $SUP 2>/dev/null'
    d=$(fsub "$(now)" "$t0")
    wait "$SUP"; code=$?
    fbetween "$d" 4.8 6.5 && [ "$code" = 0 ] && ok "shell killed, exit 0 after ${d} s" || bad "took ${d} s, code $code"
    pgrep -f "$T/data/system" > /dev/null && bad "shell processes left" || ok "no shell processes left"
    end
}

t_bad_launch() {
    begin "invalid id and missing game"
    std_system
    printf 'launch ../evil\nlaunch nogame\n' > "$T/shell-actions"
    start_supervisor
    wait_for 5 '[ "$(shell_starts)" -ge 2 ]'
    grep -q 'launch: invalid game id "../evil"' "$T/sup.log" && ok "invalid id rejected" || bad "invalid id not rejected"
    wait_for 5 '[ "$(shell_starts)" -ge 3 ]'
    say "  last-exit: $(cat "$T/run/last-exit")"
    [ "$(le 'd["id"], d["code"], d["error"]')" = "('nogame', 127, 'game.json not found')" ] && ok "missing game reported" || bad "missing game"
    end
}

t_orphan() {
    begin "leftover process in the game's group is killed before the shell"
    std_system; std_game
    echo "orphan" > "$T/game-mode"
    echo "launch demo" > "$T/shell-actions"
    start_supervisor
    wait_for 5 'grep -q "^orphan=" "$T/game.log" 2>/dev/null'
    local opid t0 d
    opid=$(sed -n 's/^orphan=//p' "$T/game.log")
    t0=$(now)
    wait_for 10 '[ "$(shell_starts)" -ge 2 ]'
    d=$(fsub "$(now)" "$t0")
    ! kill -0 "$opid" 2>/dev/null && fbetween "$d" 4.5 6.5 && ok "orphan $opid killed, shell back after ${d} s" || bad "orphan alive or timing ${d}"
    end
}

t_rollback_script() {
    begin "system/oses-rollback (OnFailure= of the services)"
    local script=${OSES_ROLLBACK_SCRIPT:-$TESTS_DIR/../../system/oses-rollback}
    if [ ! -f "$script" ]; then
        say "  skipped: $script not found (set OSES_ROLLBACK_SCRIPT)"
        end; return
    fi
    mk_system 1.0 good; mk_system 2.0 bad
    link "$T/data/system" current 2.0; link "$T/data/system" previous 1.0
    echo 2.0 > "$T/data/system/pending"
    OSES_SYSTEMCTL="echo systemctl" OSES_ROLLBACK_RETRY=0 sh "$script" > "$T/rb.out" 2>&1
    sed 's/^/  /' "$T/rb.out"
    [ "$(readlink "$T/data/system/current")" = versions/1.0 ] && [ ! -e "$T/data/system/pending" ] \
        && [ ! -L "$T/data/system/previous" ] && ok "pending: switched to versions/1.0" || bad "no switch"
    grep -q "^systemctl restart --no-block oses-statusd.service oses-supervisor.service" "$T/rb.out" \
        && ok "restarts both services" || bad "no restart"
    grep -q "rolled back from versions/2.0 to versions/1.0" "$T/data/system/rollback.log" && ok "rollback.log" || bad "rollback.log"
    # No pending: nothing to switch, just retry the services.
    OSES_SYSTEMCTL="echo systemctl" OSES_ROLLBACK_RETRY=0 sh "$script" > "$T/rb2.out" 2>&1
    [ "$(readlink "$T/data/system/current")" = versions/1.0 ] && grep -q "^systemctl start --no-block" "$T/rb2.out" \
        && ok "no pending: no switch, services started again" || bad "no-pending case"
    end
}

ALL="t_launch t_home_kill t_home_graceful t_backoff t_sys_rollback t_sys_confirm t_game_rollback
     t_game_confirm t_game_home_no_rollback t_exit_codes t_stop_during_game t_stop_during_shell
     t_bad_launch t_orphan t_rollback_script"
for t in ${*:-$ALL}; do "$t"; done
summary
