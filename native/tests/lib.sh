# Shared helpers for the OSES native tests (bash). Sourced by test-*.sh.
# Every test runs in its own sandbox: $T/data is OSES_DATA_DIR, $T/run is
# OSES_RUN_DIR. Nothing outside $T is written, real services are not touched.

BUILD=${BUILD:-$(cd "$(dirname "$0")/.." && pwd)/build}
TESTS_DIR=$(cd "$(dirname "$0")" && pwd)
PASS=0
FAIL=0
FAILED_NAMES=""
CURRENT=""
BG_PIDS=""

say() { printf '%s\n' "$*"; }

# have_uinput: the virtual-gamepad tests need sudo -n and /dev/uinput. OSES_TEST_NO_UINPUT=1 (CI, run-tests.sh
# --no-uinput) skips them even where both happen to exist.
have_uinput() {
    [ -z "$OSES_TEST_NO_UINPUT" ] && sudo -n true 2> /dev/null && [ -e /dev/uinput ]
}

begin() {
    CURRENT=$1
    T=$(mktemp -d /tmp/oses-test.XXXXXX)
    mkdir -p "$T/data/system/versions" "$T/data/games" "$T/data/saves" "$T/run"
    export OSES_TEST_DIR=$T OSES_DATA_DIR=$T/data OSES_RUN_DIR=$T/run
    : > "$T/shell-actions"
    say "--- $CURRENT"
}

ok() { say "  ok: $*"; }

bad() {
    say "  FAIL: $*"
    CASE_FAILED=1
}

end() {
    stop_bg
    if [ -n "$CASE_FAILED" ]; then
        FAIL=$((FAIL + 1))
        FAILED_NAMES="$FAILED_NAMES $CURRENT"
        say "  logs kept in $T"
        for f in "$T"/*.log; do [ -f "$f" ] && { say "  == $f"; sed 's/^/    /' "$f" | tail -n 40; }; done
    else
        PASS=$((PASS + 1))
        rm -rf "$T"
    fi
    CASE_FAILED=""
}

# Starts a command in its own session in the background, remembers its pid.
bg() {
    setsid "$@" &
    BG_LAST=$!
    BG_PIDS="$BG_PIDS $BG_LAST"
}

stop_bg() {
    for p in $BG_PIDS; do
        kill -TERM "$p" 2>/dev/null
    done
    for p in $BG_PIDS; do
        for _ in $(seq 1 60); do kill -0 "$p" 2>/dev/null || break; sleep 0.2; done
        kill -KILL -- "-$p" 2>/dev/null
        kill -KILL "$p" 2>/dev/null
        wait "$p" 2>/dev/null
    done
    BG_PIDS=""
}

# wait_for <seconds> <shell condition>
wait_for() {
    local limit=$1
    shift
    local end_t
    end_t=$(( $(date +%s%N) + limit * 1000000000 ))
    while [ "$(date +%s%N)" -lt "$end_t" ]; do
        eval "$@" && return 0
        sleep 0.1
    done
    eval "$@"
}

now() { date +%s.%N; }

# float helpers via awk
fsub() { awk -v a="$1" -v b="$2" 'BEGIN { printf "%.2f", a - b }'; }
fbetween() { awk -v x="$1" -v lo="$2" -v hi="$3" 'BEGIN { exit !(x >= lo && x <= hi) }'; }

# json_get <file> <python expression on d>
json_get() { python3 -c 'import json,sys; d=json.load(open(sys.argv[1])); print(eval(sys.argv[2]))' "$1" "$2"; }

# ---------------------------------------------------------------- fixtures

# mk_system <version> good|bad   - a system package with a fake shell
mk_system() {
    local v=$1 kind=$2 d="$T/data/system/versions/$1"
    mkdir -p "$d/shell" "$d/bin"
    echo "$v" > "$d/version"
    if [ "$kind" = bad ]; then
        cat > "$d/shell/Oses.Shell" <<'EOF'
#!/bin/sh
echo "start $(cat ../version) $(date +%s.%N) crash" >> "$OSES_TEST_DIR/shell.log"
exit 1
EOF
    else
        cp "$TESTS_DIR/fake-shell.sh" "$d/shell/Oses.Shell"
    fi
    chmod +x "$d/shell/Oses.Shell"
}

# link <dir> <name> <version>   - dir/name -> versions/<version>
link() { ln -sfn "versions/$3" "$1/$2"; }

# mk_game <id> <version> fake|<script body>
mk_game() {
    local id=$1 v=$2 kind=$3 g="$T/data/games/$1"
    local d="$g/versions/$v"
    mkdir -p "$d"
    if [ "$kind" = fake ]; then
        cp "$TESTS_DIR/fake-game.sh" "$d/run.sh"
    else
        printf '#!/bin/sh\n%s\n' "$kind" > "$d/run.sh"
    fi
    chmod +x "$d/run.sh"
    cat > "$d/game.json" <<EOF
{ "id": "$id", "name": "Test \"$id\" \u0418\u0433\u0440\u0430", "version": "$v",
  "extra": {"nested": [1, 2, {"exec": "wrong"}], "s": "\\"exec\\": \\"x\\""},
  "exec": "run.sh", "icon": null, "updateUrl": null }
EOF
}

# use_game <id> <version>   - make version current and copy its game.json
use_game() {
    link "$T/data/games/$1" current "$2"
    cp "$T/data/games/$1/versions/$2/game.json" "$T/data/games/$1/game.json"
}

# stdin is /dev/null, so the supervisor never touches a VT here.
start_supervisor() {
    setsid "$BUILD/oses-supervisor" >> "$T/sup.log" 2>&1 < /dev/null &
    SUP=$!
    BG_PIDS="$BG_PIDS $SUP"
}

start_statusd() {
    setsid "$BUILD/oses-statusd" >> "$T/statusd.log" 2>&1 < /dev/null &
    SD=$!
    BG_PIDS="$BG_PIDS $SD"
    wait_for 5 '[ -S "$T/run/status.sock" ]'
}

shell_starts() { awk '/^start/ { n++ } END { print n + 0 }' "$T/shell.log" 2>/dev/null || echo 0; }

summary() {
    say ""
    say "passed: $PASS, failed: $FAIL${FAILED_NAMES:+ ($FAILED_NAMES )}"
    [ "$FAIL" -eq 0 ]
}
