#!/bin/sh
# Runs all native tests. Usage: run-tests.sh [--no-uinput] [build-dir]  (from native/: make test)
# --no-uinput (or OSES_TEST_NO_UINPUT=1): skip the tests that need sudo -n and /dev/uinput (CI runners).
if [ "$1" = "--no-uinput" ]; then OSES_TEST_NO_UINPUT=1; export OSES_TEST_NO_UINPUT; shift; fi
dir=$(dirname "$0")
build=${1:-$dir/../build}
rc=0
echo "=== oses-statusd"
bash "$dir/test-statusd.sh" "$build" || rc=1
echo
echo "=== oses-supervisor"
bash "$dir/test-supervisor.sh" "$build" || rc=1
echo
echo "=== oses-system-apply"
bash "$dir/test-system-apply.sh" "$build" || rc=1
echo
echo "=== oses-persist, oses-root"
bash "$dir/test-root.sh" "$build" || rc=1
exit $rc
