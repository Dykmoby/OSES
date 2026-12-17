#!/usr/bin/env bash
# Сборка libraylib.so (raylib 6.0, PLATFORM_DRM, GLES2, linux-arm64) на консоли OSES.
# Сам рецепт (версия, хеш, заплатка, флаги) — в scripts/raylib-build-local.sh.
#
#   scripts/build-raylib.sh pi@<ip> [--force]
#
# Запускать с ПК (Git Bash / WSL). На консоли ставит -dev пакеты, качает исходники raylib 6.0
# (ровно та версия, на которой собран Raylib-cs 8.1.0), собирает и забирает результат в
#   .cache/raylib-6.0-drm-arm64/   libraylib.so, libraylib.so.600, libraylib.so.6.0.0 (настоящие файлы, не симлинки),
#                                  SHA256SUMS, BUILD-INFO.txt
# Если .cache уже заполнен, ничего не делает (--force пересобирает).
# Сборка на консоли идёт в ~/oses-dev/build/raylib-6.0 и занимает несколько минут (-j2, памяти мало).
set -euo pipefail

TARGET="${1:-}"
FORCE="${2:-}"
if [[ -z "$TARGET" || "$TARGET" == -* ]]; then
    echo "usage: $0 pi@<ip> [--force]" >&2
    exit 2
fi

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
OUT="$HERE/../.cache/raylib-6.0-drm-arm64"
mkdir -p "$OUT"
OUT="$(cd "$OUT" && pwd)"

if [[ -f "$OUT/libraylib.so" && -f "$OUT/SHA256SUMS" && "$FORCE" != "--force" ]]; then
    echo "already built: $OUT (use --force to rebuild)"
    exit 0
fi

SSH=(ssh -o BatchMode=yes -o ConnectTimeout=10 "$TARGET")

echo "== консоль: $("${SSH[@]}" 'uname -m; hostname' | tr '\n' ' ')"

# Рецепт сборки живёт в scripts/raylib-build-local.sh (его же зовёт GitHub Actions); тут он идёт на консоли по ssh.
# Сборка в ~/oses-dev/build/raylib-6.0 (-j2: памяти мало), результат в ~/oses-dev/build/out.
"${SSH[@]}" 'mkdir -p "$HOME/oses-dev/build" && cat > "$HOME/oses-dev/build/raylib-build-local.sh"' < "$HERE/raylib-build-local.sh"
"${SSH[@]}" 'bash "$HOME/oses-dev/build/raylib-build-local.sh" --install-deps --jobs 2 --work "$HOME/oses-dev/build" --out "$HOME/oses-dev/build/out"'

echo "== забираю результат в $OUT"
rm -f "$OUT"/libraylib.so* "$OUT"/SHA256SUMS "$OUT"/BUILD-INFO.txt
"${SSH[@]}" 'tar -C "$HOME/oses-dev/build/out" -c .' | tar -C "$OUT" -x
( cd "$OUT" && sha256sum -c SHA256SUMS )
ls -l "$OUT"
echo "готово"
