#!/bin/bash
# oses-system-apply tests in a sandbox: OSES_APPLY_ROOT=$T/root stands for /,
# systemctl and visudo are fakes that log their arguments. Uses the repo's
# system/ folder as the package. No root needed, nothing real is touched.
# Usage: test-system-apply.sh [build-dir] [test-name...]
[ -n "$1" ] && [ -d "$1" ] && { BUILD=$(cd "$1" && pwd); shift; }
. "$(dirname "$0")/lib.sh"

REPO_SYSTEM=$(cd "$TESTS_DIR/../../system" && pwd)
APPLY=$REPO_SYSTEM/oses-system-apply

# setup: fake systemctl/visudo, the sandbox root
setup() {
    mkdir -p "$T/bin" "$T/root"
    cat > "$T/bin/systemctl" <<'EOF'
#!/bin/sh
echo "$*" >> "$OSES_TEST_DIR/systemctl.log"
EOF
    # -cf FILE fails if FILE contains INVALID; -c fails while $T/visudo-full-fails exists.
    cat > "$T/bin/visudo" <<'EOF'
#!/bin/sh
echo "$*" >> "$OSES_TEST_DIR/visudo.log"
case $1 in
    -cf) if grep -q INVALID "$2"; then echo "$2:1:1: syntax error"; exit 1; fi; echo "$2: parsed OK" ;;
    -c) if [ -e "$OSES_TEST_DIR/visudo-full-fails" ]; then echo "parse error in oses"; exit 1; fi ;;
esac
exit 0
EOF
    chmod +x "$T/bin/systemctl" "$T/bin/visudo"
    export OSES_APPLY_ROOT=$T/root OSES_SYSTEMCTL=$T/bin/systemctl OSES_VISUDO=$T/bin/visudo
    unset OSES_APPLY_STEP_DELAY OSES_APPLY_REEXEC
}

# pkg <version>  - a system package whose system/ is a copy of the repo's
pkg() {
    local d="$T/data/system/versions/$1"
    mkdir -p "$d"
    echo "$1" > "$d/version"
    cp -r "$REPO_SYSTEM" "$d/system"
    rm -f "$d/system/gamecontrollerdb.txt"
    sed -i 's/\r$//' "$d/system/"oses-* "$d/system/sudoers.d/oses"
}
sysd() { echo "$T/data/system/versions/$1/system"; }
use() { ln -sfn "versions/$1" "$T/data/system/current"; }

# apply [args]: runs the script, output in $T/apply.log, status in $RC
apply() {
    : > "$T/systemctl.log"
    sh "$APPLY" "$@" >> "$T/apply.log" 2>&1
    RC=$?
}

R() { echo "$T/root$1"; }
state() { cat "$(R /var/lib/oses/system-files)"; }
sc() { grep -c -- "$1" "$T/systemctl.log"; }
mode() { stat -c %a "$1"; }

# Every managed file of version $1 is installed with the right content and mode.
matches() {
    local s; s=$(sysd "$1")
    local f n
    for f in "$s"/oses-*; do
        n=${f##*/}
        case $n in
            *.service) cmp -s "$f" "$(R /etc/systemd/system/"$n")" && [ "$(mode "$(R /etc/systemd/system/"$n")")" = 644 ] || return 1 ;;
            *) cmp -s "$f" "$(R /usr/local/sbin/"$n")" && [ "$(mode "$(R /usr/local/sbin/"$n")")" = 755 ] || return 1 ;;
        esac
    done
    cmp -s "$s/sudoers.d/oses" "$(R /etc/sudoers.d/oses)" && [ "$(mode "$(R /etc/sudoers.d/oses)")" = 440 ] || return 1
    cmp -s "$s/modules-load.d/oses.conf" "$(R /etc/modules-load.d/oses.conf)" || return 1
    cmp -s "$s/sysctl.d/99-oses-memory.conf" "$(R /etc/sysctl.d/99-oses-memory.conf)" && [ "$(mode "$(R /etc/sysctl.d/99-oses-memory.conf)")" = 644 ] || return 1
}

t_bootstrap() {
    begin "bootstrap: everything installed, enabled by [Install], second run writes nothing"
    setup; pkg 1.0; use 1.0
    apply
    [ "$RC" = 0 ] && ok "exit 0" || bad "exit $RC"
    matches 1.0 && ok "units 0644, helpers 0755, sudoers 0440, modules-load, sysctl installed" || bad "installed files differ"
    grep -qx "status complete" <<< "$(state)" && grep -qx "version 1.0" <<< "$(state)" && ok "state: complete, 1.0" || bad "state: $(state)"
    [ "$(sc daemon-reload)" = 1 ] && ok "daemon-reload" || bad "daemon-reload count $(sc daemon-reload)"
    local en; en=$(grep '^enable --no-reload ' "$T/systemctl.log")
    for u in oses-supervisor oses-statusd oses-system-apply oses-usb-hub-check oses-usb-hub-watch oses-wifi-ht-fix oses-bluetooth; do
        grep -q " $u.service" <<< "$en" || bad "$u.service not enabled"
    done
    grep -q oses-rollback.service <<< "$en" && bad "oses-rollback.service (no [Install]) enabled" || ok "enabled: units with [Install] only"
    grep -Eq 'start|restart' "$T/systemctl.log" && ! grep -q "supervisor\|statusd\|system-apply" <<< "$(grep -E 'start|restart' "$T/systemctl.log")" \
        && ok "new aux units started, core units left alone" || bad "starts: $(grep -E 'start|restart' "$T/systemctl.log")"
    grep -q "restart --no-block systemd-modules-load.service" "$T/systemctl.log" && ok "modules-load applied" || bad "no modules-load restart"
    grep -q "restart --no-block systemd-sysctl.service" "$T/systemctl.log" && ok "sysctl applied" || bad "no sysctl restart"
    local before; before=$(stat -c %Y.%i "$(R /var/lib/oses/system-files)")
    sleep 1.1
    apply
    [ "$RC" = 0 ] && [ ! -s "$T/systemctl.log" ] && ok "second run: exit 0, no systemctl calls" || bad "second run: exit $RC, $(cat "$T/systemctl.log")"
    [ "$(stat -c %Y.%i "$(R /var/lib/oses/system-files)")" = "$before" ] && ok "state not rewritten" || bad "state rewritten"
    tail -n 1 "$T/apply.log" | grep -q "system files match 1.0" && ok "log: match" || bad "log: $(tail -n 1 "$T/apply.log")"
    end
}

t_update() {
    begin "update: only changed files, restarts of changed aux units, core untouched"
    setup; pkg 1.0; use 1.0; apply
    pkg 1.1
    echo "# 1.1" >> "$(sysd 1.1)/oses-usb-hub-watch.service"
    echo "# 1.1" >> "$(sysd 1.1)/oses-usb-hub-check"
    sed -i 's/^\[Service\]$/[Service]\nEnvironment=OSES_TEST=1.1/' "$(sysd 1.1)/oses-supervisor.service"
    echo "# 1.1" >> "$(sysd 1.1)/sudoers.d/oses"
    use 1.1
    apply
    [ "$RC" = 0 ] && matches 1.1 && ok "1.1 installed" || bad "exit $RC or files differ"
    [ "$(sed -n '/applying 1.1/,$p' "$T/apply.log" | grep "installed" | grep -c -e hub-watch.service -e usb-hub-check$ -e supervisor.service -e sudoers.d/oses)" = 4 ] \
        && ok "installed exactly the 4 changed files" || bad "installed: $(grep installed "$T/apply.log" | tail -n 5)"
    grep -q "^try-restart --no-block.*oses-usb-hub-watch.service" "$T/systemctl.log" && ok "changed unit restarted" || bad "hub-watch not restarted"
    grep -q "^try-restart --no-block.*oses-usb-hub-check.service" "$T/systemctl.log" && ok "unit of a changed helper restarted" || bad "hub-check not restarted"
    grep -q "^try-restart.*\(supervisor\|statusd\)" "$T/systemctl.log" && bad "core unit restarted" || ok "supervisor/statusd not restarted"
    grep -q "^reenable" "$T/systemctl.log" && bad "reenable without [Install] change" || ok "no reenable"
    grep -q "^try-restart.*wifi-ht-fix" "$T/systemctl.log" && bad "unchanged unit restarted" || ok "unchanged units not restarted"
    grep -q -- "-cf $(R /etc/sudoers.d/.oses.new)" "$T/visudo.log" && grep -qx -- "-c" "$T/visudo.log" \
        && ok "sudoers checked as the temp file, then the whole config" || bad "visudo calls: $(cat "$T/visudo.log")"
    [ ! -e "$(R /etc/sudoers.d/.oses.old)" ] && [ ! -e "$(R /etc/sudoers.d/.oses.new)" ] && ok "no sudoers temp files left" || bad "sudoers temp left"
    grep -q "applied system files of 1.1" "$T/data/system/apply.log" && ok "apply.log line" || bad "apply.log: $(cat "$T/data/system/apply.log")"
    end
}

t_remove_and_rollback() {
    begin "removed in the new version: disabled and deleted; rollback brings it back"
    setup; pkg 1.0; use 1.0; apply
    pkg 2.0
    rm "$(sysd 2.0)/oses-wifi-ht-fix" "$(sysd 2.0)/oses-wifi-ht-fix.service"
    use 2.0
    apply
    [ "$RC" = 0 ] && matches 2.0 && ok "2.0 installed" || bad "exit $RC"
    grep -qx "disable --no-reload oses-wifi-ht-fix.service" "$T/systemctl.log" && grep -qx "stop --no-block oses-wifi-ht-fix.service" "$T/systemctl.log" \
        && ok "obsolete unit disabled and stopped" || bad "systemctl: $(cat "$T/systemctl.log")"
    [ ! -e "$(R /etc/systemd/system/oses-wifi-ht-fix.service)" ] && [ ! -e "$(R /usr/local/sbin/oses-wifi-ht-fix)" ] \
        && ok "unit and helper deleted" || bad "obsolete files left"
    grep -q wifi-ht-fix <<< "$(state)" && bad "state still lists wifi-ht-fix" || ok "state forgot them"
    # Rollback: the supervisor or oses-rollback switch current back.
    use 1.0
    apply
    [ "$RC" = 0 ] && matches 1.0 && ok "rollback: 1.0 files back" || bad "rollback exit $RC"
    grep -q "^enable --no-reload .*oses-wifi-ht-fix.service" "$T/systemctl.log" && grep -q "^start --no-block.*oses-wifi-ht-fix.service" "$T/systemctl.log" \
        && ok "restored unit enabled and started" || bad "systemctl: $(cat "$T/systemctl.log")"
    end
}

t_helpers_only() {
    begin "only a helper and sudoers changed: no daemon-reload, the helper's unit restarted; same files, new version: state only"
    setup; pkg 1.0; use 1.0; apply
    pkg 1.1
    echo "# 1.1" >> "$(sysd 1.1)/oses-usb-hub-watch"
    echo "# 1.1" >> "$(sysd 1.1)/sudoers.d/oses"
    use 1.1
    apply
    [ "$RC" = 0 ] && matches 1.1 && ok "1.1 installed" || bad "exit $RC"
    grep -q "daemon-reload\|enable" "$T/systemctl.log" && bad "systemd touched: $(cat "$T/systemctl.log")" || ok "no daemon-reload, no enable"
    grep -qx "try-restart --no-block oses-usb-hub-watch.service" "$T/systemctl.log" && ok "oses-usb-hub-watch.service restarted" || bad "systemctl: $(cat "$T/systemctl.log")"
    pkg 1.2; use 1.2
    cp "$(sysd 1.1)/oses-usb-hub-watch" "$(sysd 1.1)/sudoers.d/oses" "$T/"
    cp "$T/oses-usb-hub-watch" "$(sysd 1.2)/"; cp "$T/oses" "$(sysd 1.2)/sudoers.d/"
    apply
    [ "$RC" = 0 ] && [ ! -s "$T/systemctl.log" ] && grep -qx "version 1.2" <<< "$(state)" && grep -qx "status complete" <<< "$(state)" \
        && ok "nothing to install: no systemctl calls, state says 1.2" || bad "exit $RC, $(cat "$T/systemctl.log")"
    end
}

t_bad_sudoers() {
    begin "invalid sudoers: old file stays, the rest is installed, failure reported every run"
    setup; pkg 1.0; use 1.0; apply
    pkg 1.2
    echo "INVALID line" >> "$(sysd 1.2)/sudoers.d/oses"
    echo "# 1.2" >> "$(sysd 1.2)/oses-usb-hub-watch.service"
    use 1.2
    apply
    [ "$RC" = 1 ] && ok "exit 1" || bad "exit $RC"
    cmp -s "$(sysd 1.0)/sudoers.d/oses" "$(R /etc/sudoers.d/oses)" && ok "old sudoers kept" || bad "sudoers replaced"
    [ "$(mode "$(R /etc/sudoers.d/oses)")" = 440 ] && ok "old sudoers still 0440" || bad "mode changed"
    ls -a "$(R /etc/sudoers.d)" | grep -q '^\.oses' && bad "temp sudoers left" || ok "no temp sudoers left"
    cmp -s "$(sysd 1.2)/oses-usb-hub-watch.service" "$(R /etc/systemd/system/oses-usb-hub-watch.service)" && ok "other files installed" || bad "unit not installed"
    grep -qx "status failed" <<< "$(state)" && ok "state: failed" || bad "state: $(state)"
    grep -q "ERROR: sudoers.d/oses of 1.2 fails visudo -c, kept the old" "$T/data/system/apply.log" && ok "apply.log explains" || bad "apply.log: $(cat "$T/data/system/apply.log")"
    apply
    [ "$RC" = 1 ] && ok "next run: still exit 1" || bad "next run exit $RC"
    pkg 1.3; use 1.3
    apply
    [ "$RC" = 0 ] && matches 1.3 && grep -qx "status complete" <<< "$(state)" && ok "fixed version: complete" || bad "exit $RC"
    end
}

t_sudoers_whole_config() {
    begin "sudoers valid alone but not with the rest: old file restored"
    setup; pkg 1.0; use 1.0; apply
    pkg 1.1; echo "# 1.1" >> "$(sysd 1.1)/sudoers.d/oses"; use 1.1
    touch "$T/visudo-full-fails"
    apply
    [ "$RC" = 1 ] && cmp -s "$(sysd 1.0)/sudoers.d/oses" "$(R /etc/sudoers.d/oses)" && ok "exit 1, old file restored" || bad "exit $RC"
    [ ! -e "$(R /etc/sudoers.d/.oses.old)" ] && ok "backup gone" || bad "backup left"
    # A run cut off between the rename and the whole check leaves .oses.old behind.
    rm -f "$(R /etc/sudoers.d/oses)"; cp "$(sysd 1.1)/sudoers.d/oses" "$(R /etc/sudoers.d/oses)"
    cp "$(sysd 1.0)/sudoers.d/oses" "$(R /etc/sudoers.d/.oses.old)"
    apply
    cmp -s "$(sysd 1.0)/sudoers.d/oses" "$(R /etc/sudoers.d/oses)" && grep -q "restored the previous sudoers.d/oses" "$T/apply.log" \
        && ok "leftover backup restored when the config is invalid" || bad "not restored"
    rm -f "$T/visudo-full-fails"
    apply
    [ "$RC" = 0 ] && matches 1.1 && ok "config fixed: 1.1 sudoers installed" || bad "exit $RC"
    end
}

t_killed() {
    begin "kill -9 midway: next run converges (files, removals, state)"
    setup; pkg 1.0; use 1.0; apply
    pkg 2.0
    rm "$(sysd 2.0)/oses-wifi-ht-fix" "$(sysd 2.0)/oses-wifi-ht-fix.service"
    for f in "$(sysd 2.0)"/oses-*; do echo "# 2.0" >> "$f"; done
    use 2.0
    OSES_APPLY_STEP_DELAY=1 setsid sh "$APPLY" >> "$T/apply.log" 2>&1 < /dev/null &
    local pid=$!
    sleep 3.5
    kill -9 "$pid"; wait "$pid" 2>/dev/null
    local n; n=$(sed -n '/applying 2.0/,$p' "$T/apply.log" | grep -c "installed ")
    say "  killed after $n file(s)"
    [ "$n" -ge 2 ] && [ "$n" -lt 12 ] && ok "killed midway" || bad "killed after $n files"
    grep -qx "status partial" <<< "$(state)" && grep -qx "file unit:oses-wifi-ht-fix.service" <<< "$(state)" \
        && ok "state: partial, still lists the obsolete unit" || bad "state: $(state)"
    matches 2.0 && bad "already complete?" || ok "files half done"
    apply
    [ "$RC" = 0 ] && matches 2.0 && ok "next run: all files match 2.0" || bad "exit $RC"
    [ ! -e "$(R /etc/systemd/system/oses-wifi-ht-fix.service)" ] && grep -qx "disable --no-reload oses-wifi-ht-fix.service" "$T/systemctl.log" \
        && ok "obsolete unit removed by the next run" || bad "obsolete unit left"
    grep -q "^enable --no-reload " "$T/systemctl.log" && grep -q daemon-reload "$T/systemctl.log" && ok "reload and enable redone" || bad "no reload/enable"
    grep -qx "status complete" <<< "$(state)" && ok "state: complete" || bad "state: $(state)"
    ls -a "$(R /etc/systemd/system)" "$(R /usr/local/sbin)" | grep -q '\.new$' && bad "temp files left" || ok "no temp files left"
    end
}

t_refuses() {
    begin "refuses: bad current link, not a system package, symlinks, foreign names"
    setup; pkg 1.0
    ln -sfn "$T/data/system/versions/1.0" "$T/data/system/current"
    apply; [ "$RC" = 2 ] && [ ! -e "$(R /etc)" ] && ok "absolute current link: exit 2, nothing written" || bad "abs link exit $RC"
    mkdir -p "$T/data/system/versions/x;y"; ln -sfn "versions/x;y" "$T/data/system/current"
    apply; [ "$RC" = 2 ] && [ ! -e "$(R /etc)" ] && ok "invalid version name: exit 2" || bad "bad name exit $RC"
    ln -sfn "versions/../versions/1.0" "$T/data/system/current"
    apply; [ "$RC" = 2 ] && ok "versions/../: exit 2" || bad ".. exit $RC"
    mkdir -p "$T/elsewhere"; cp -r "$(sysd 1.0)" "$T/elsewhere/system"
    ln -s "$T/elsewhere" "$T/data/system/versions/9.9"; use 9.9
    apply; [ "$RC" = 2 ] && [ ! -e "$(R /etc)" ] && ok "version dir is a symlink: exit 2" || bad "symlinked version exit $RC"
    pkg 1.1; rm "$(sysd 1.1)/oses-supervisor.service"; use 1.1
    apply; [ "$RC" = 2 ] && [ ! -e "$(R /etc)" ] && ok "no oses-supervisor.service: not a system package, exit 2" || bad "exit $RC"
    use 1.0; apply
    pkg 1.2
    ln -s /etc/passwd "$(sysd 1.2)/oses-evil"
    rm "$(sysd 1.2)/sudoers.d/oses"; ln -s /etc/shadow "$(sysd 1.2)/sudoers.d/oses"
    echo x > "$(sysd 1.2)/notes.txt"; echo x > "$(sysd 1.2)/Oses-Upper"; echo x > "$(sysd 1.2)/oses-x.sh"
    use 1.2
    apply
    [ "$RC" = 1 ] && ok "symlinks in the package: exit 1" || bad "exit $RC"
    [ ! -e "$(R /usr/local/sbin/oses-evil)" ] && ok "symlinked helper not installed" || bad "oses-evil installed"
    cmp -s "$(sysd 1.0)/sudoers.d/oses" "$(R /etc/sudoers.d/oses)" && ok "symlinked sudoers: old file kept (not removed)" || bad "sudoers changed"
    ls "$(R /usr/local/sbin)" "$(R /etc/systemd/system)" | grep -qi -e notes -e upper -e 'oses-x.sh' && bad "foreign file installed" || ok "foreign names ignored"
    end
}

t_reenable() {
    begin "[Install] changes: reenable; dropped [Install]: disable"
    setup; pkg 1.0; use 1.0; apply
    pkg 1.1
    sed -i 's/^WantedBy=multi-user.target/WantedBy=graphical.target/' "$(sysd 1.1)/oses-usb-hub-watch.service"
    sed -i '/^\[Install\]/,$d' "$(sysd 1.1)/oses-wifi-ht-fix.service"
    use 1.1
    apply
    [ "$RC" = 0 ] && ok "exit 0" || bad "exit $RC"
    grep -qx "reenable --no-reload oses-usb-hub-watch.service" "$T/systemctl.log" && ok "WantedBy changed: reenable" || bad "systemctl: $(cat "$T/systemctl.log")"
    grep -qx "disable --no-reload oses-wifi-ht-fix.service" "$T/systemctl.log" && ok "[Install] dropped: disable" || bad "no disable"
    grep -q "^enable --no-reload .*oses-wifi-ht-fix" "$T/systemctl.log" && bad "still enabled" || ok "not enabled again"
    end
}

t_self_update() {
    begin "a new oses-system-apply is installed last and run at once; a broken one is not installed"
    setup; pkg 1.0; use 1.0; apply
    pkg 1.1; printf '\n# 1.1\n' >> "$(sysd 1.1)/oses-system-apply"; use 1.1
    apply
    [ "$RC" = 0 ] && matches 1.1 && ok "1.1 installed" || bad "exit $RC"
    tail -n 3 "$T/apply.log" | grep -q "running the new oses-system-apply" && tail -n 1 "$T/apply.log" | grep -q "system files match 1.1" \
        && ok "re-ran the new script, it found everything in place" || bad "log: $(tail -n 3 "$T/apply.log")"
    pkg 1.2; printf '\nif then fi (\n' >> "$(sysd 1.2)/oses-system-apply"; use 1.2
    apply
    [ "$RC" = 1 ] && cmp -s "$(sysd 1.1)/oses-system-apply" "$(R /usr/local/sbin/oses-system-apply)" \
        && ok "syntax error: exit 1, old script kept" || bad "exit $RC"
    end
}

t_card() {
    begin "read-only root: the card gets the same files, and is writable only while something differs"
    setup; mkdir -p "$T/card/etc"
    cat > "$T/bin/mount" <<'EOF2'
#!/bin/sh
echo "$*" >> "$OSES_TEST_DIR/mount.log"
[ ! -e "$OSES_TEST_DIR/mount-fails" ] || exit 32
EOF2
    chmod +x "$T/bin/mount"
    export OSES_APPLY_CARD=$T/card OSES_MOUNT=$T/bin/mount
    card_matches() { ( T=$T/as-root; rm -rf "$T"; mkdir -p "$T"; ln -s ../card "$T/root"; ln -s ../data "$T/data"; matches "$1" ); }
    local rwro; rwro=$(printf '%s\n' "-o remount,rw $T/card" "-o remount,ro $T/card")
    pkg 1.0; use 1.0; : > "$T/mount.log"; apply
    [ "$RC" = 0 ] && matches 1.0 && card_matches 1.0 && ok "installed on both" || bad "exit $RC or files differ"
    [ "$(cat "$T/mount.log")" = "$rwro" ] && ok "card: writable, then read-only again" || bad "mounts: $(cat "$T/mount.log")"
    grep -q "^--root=$T/card enable --no-reload .*oses-supervisor.service" "$T/systemctl.log" && ok "units enabled on the card" || bad "systemctl: $(cat "$T/systemctl.log")"
    grep "^--root" "$T/systemctl.log" | grep -qv "able --no-reload" && bad "a restart on the card" || ok "nothing started on the card"
    : > "$T/mount.log"; apply
    [ "$RC" = 0 ] && [ ! -s "$T/mount.log" ] && [ ! -s "$T/systemctl.log" ] && ok "second run: card not touched" || bad "second run: $(cat "$T/mount.log" "$T/systemctl.log")"
    reboot_() { rm -rf "$T/root"; cp -a "$T/card" "$T/root"; : > "$T/mount.log"; }
    reboot_; apply
    [ "$RC" = 0 ] && [ ! -s "$T/mount.log" ] && [ ! -s "$T/systemctl.log" ] && ok "after a power cut: nothing to do" || bad "after a power cut: $(cat "$T/mount.log" "$T/systemctl.log")"

    pkg 1.1; rm "$(sysd 1.1)/oses-wifi-ht-fix" "$(sysd 1.1)/oses-wifi-ht-fix.service"
    printf '\n# 1.1\n' >> "$(sysd 1.1)/oses-system-apply"; use 1.1; : > "$T/mount.log"; apply
    [ "$RC" = 0 ] && matches 1.1 && card_matches 1.1 && [ ! -e "$T/card/usr/local/sbin/oses-wifi-ht-fix" ] && ok "update with a new script and a removed unit" || bad "update: exit $RC"
    [ "$(cat "$T/mount.log")" = "$rwro" ] && ok "one pass over the card" || bad "mounts: $(cat "$T/mount.log")"
    grep -q "^--root=$T/card disable --no-reload oses-wifi-ht-fix.service" "$T/systemctl.log" && ok "removed unit disabled on the card" || bad "no disable on the card"

    pkg 1.2; echo "# 1.2" >> "$(sysd 1.2)/oses-idle.service"; use 1.2; touch "$T/mount-fails"; apply
    [ "$RC" = 1 ] && matches 1.2 && card_matches 1.1 && ok "the card cannot be made writable: exit 1, the live system is updated" || bad "exit $RC"
    rm "$T/mount-fails"; apply
    [ "$RC" = 0 ] && card_matches 1.2 && ok "the next run updates the card" || bad "exit $RC"

    # Power cut in the middle of the card pass.
    pkg 1.3; for f in "$(sysd 1.3)"/oses-*.service; do echo "# 1.3" >> "$f"; done; use 1.3
    OSES_APPLY_CARD= apply
    OSES_APPLY_STEP_DELAY=0.3 setsid sh "$APPLY" > "$T/killed.log" 2>&1 & local pid=$!
    sleep 1; kill -9 -- "-$pid" 2>/dev/null; wait "$pid" 2>/dev/null
    grep -q "status partial" "$T/card/var/lib/oses/system-files" && ! card_matches 1.3 && ok "cut in the middle of the card" || bad "not cut: $(tail -n 2 "$T/killed.log")"
    reboot_; apply
    [ "$RC" = 0 ] && matches 1.3 && card_matches 1.3 && grep -q "status complete" "$T/card/var/lib/oses/system-files" && ok "the next boot finishes both" || bad "exit $RC"
    unset OSES_APPLY_CARD OSES_MOUNT
    end
}

t_parallel() {
    begin "two runs at once: the second waits, both succeed"
    setup; pkg 1.0; use 1.0
    OSES_APPLY_STEP_DELAY=0.1 sh "$APPLY" > "$T/first.log" 2>&1 & local pid=$!
    sleep 0.3; apply; local second=$RC
    wait "$pid" && [ "$second" = 0 ] && matches 1.0 && ok "both exit 0" || bad "first: $(tail -n 1 "$T/first.log"), second: $second $(tail -n 1 "$T/apply.log")"
    grep -q installed "$T/apply.log" && bad "the second run installed something" || ok "the second run found everything in place"
    end
}

t_real_visudo() {
    begin "real visudo: the repo's sudoers.d/oses passes, garbage fails"
    local v; v=$(command -v visudo || ls /usr/sbin/visudo 2>/dev/null)
    if [ -z "$v" ]; then
        say "  skipped: no visudo here"
    else
        "$v" -cf "$REPO_SYSTEM/sudoers.d/oses" > "$T/v.log" 2>&1 && ok "system/sudoers.d/oses parsed OK" || bad "$(cat "$T/v.log")"
        printf 'pi ALL=(root NOPASSWD /bin/true\n' > "$T/bad"
        "$v" -cf "$T/bad" > /dev/null 2>&1 && bad "garbage accepted" || ok "garbage rejected"
    fi
    end
}

ALL="t_bootstrap t_update t_helpers_only t_remove_and_rollback t_bad_sudoers t_sudoers_whole_config t_killed t_refuses t_reenable t_self_update t_card t_parallel t_real_visudo"
for t in ${*:-$ALL}; do $t; done
summary
