#!/usr/bin/env bash
# Builds libraylib.so (raylib 6.0, PLATFORM_DRM, GLES2) on THIS machine, which must be arm64 Debian/Ubuntu.
# The one place where the raylib recipe lives: scripts/build-raylib.sh (on the console, over ssh) and
# .github/workflows/release.yml (on the ubuntu-24.04-arm runner) both call it.
#
#   raylib-build-local.sh --out DIR [--work DIR] [--jobs N] [--install-deps]
#
#   --out DIR         result: libraylib.so, libraylib.so.600, libraylib.so.6.0.0 (real files, not symlinks),
#                     SHA256SUMS, BUILD-INFO.txt
#   --work DIR        where to download and build (default: a temp dir, removed on exit)
#   --jobs N          make -j (default 2: the console has 512 MB of RAM)
#   --install-deps    apt-get install the -dev packages first (sudo -n when not root)
#
set -euo pipefail

RAYLIB_VERSION=6.0
RAYLIB_URL="https://github.com/raysan5/raylib/archive/refs/tags/${RAYLIB_VERSION}.tar.gz"
# sha256 of https://github.com/raysan5/raylib/archive/refs/tags/6.0.tar.gz (computed 2026-12-17)
RAYLIB_SHA256=2b3ee1e2120c7a0796b33062c7e9a694dd8a8caa56a96319ac8c8ecf54a90d0b

OUT="" WORK="" JOBS=2 DEPS=0
while (($#)); do
    case "$1" in
        --out) OUT="${2:?}"; shift 2 ;;
        --work) WORK="${2:?}"; shift 2 ;;
        --jobs) JOBS="${2:?}"; shift 2 ;;
        --install-deps) DEPS=1; shift ;;
        *) echo "usage: raylib-build-local.sh --out DIR [--work DIR] [--jobs N] [--install-deps]" >&2; exit 2 ;;
    esac
done
[[ -n "$OUT" ]] || { echo "need --out DIR" >&2; exit 2; }
[[ "$(uname -m)" == aarch64 ]] || { echo "ожидался aarch64, а тут $(uname -m)" >&2; exit 1; }

if ((DEPS)); then
    echo "== apt: зависимости"
    need=()
    for p in build-essential curl ca-certificates libdrm-dev libgbm-dev libegl-dev libgles-dev; do
        dpkg -s "$p" >/dev/null 2>&1 || need+=("$p")
    done
    if ((${#need[@]})); then
        SUDO=(); [[ "$(id -u)" == 0 ]] || SUDO=(sudo -n)
        "${SUDO[@]}" apt-get update -qq
        "${SUDO[@]}" env DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends "${need[@]}"
    else
        echo "всё уже стоит"
    fi
fi

if [[ -z "$WORK" ]]; then
    WORK="$(mktemp -d)"
    trap 'rm -rf "$WORK"' EXIT
fi
mkdir -p "$WORK" "$OUT"
WORK="$(cd "$WORK" && pwd)"
OUT="$(cd "$OUT" && pwd)"
cd "$WORK"
TARBALL="raylib-$RAYLIB_VERSION.tar.gz"

verify() { echo "$RAYLIB_SHA256  $TARBALL" | sha256sum -c - >/dev/null 2>&1; }
if [[ ! -f "$TARBALL" ]] || ! verify; then
    echo "== скачиваю $RAYLIB_URL"
    curl -fL --retry 3 -o "$TARBALL.part" "$RAYLIB_URL"
    mv "$TARBALL.part" "$TARBALL"
fi
verify || { echo "sha256 тарболла не совпал: $(sha256sum "$TARBALL")" >&2; exit 1; }
echo "sha256 тарболла совпал"

rm -rf "raylib-$RAYLIB_VERSION"
tar xzf "$TARBALL"
cd "raylib-$RAYLIB_VERSION/src"

# Заплатка (исходники изменены, это отмечено в BUILD-INFO.txt, как требует zlib-лицензия raylib).
# raylib 6.0 InitPlatform() узнаёт число EGL-конфигов через eglChooseConfig(dpy, NULL, NULL, 0, &n).
# С пустым списком атрибутов EGL подставляет EGL_RENDERABLE_TYPE=EGL_OPENGL_ES_BIT (GLES 1.x), а Mesa 26.x
# GLES 1 больше не поддерживает (renderable=0xc = ES2|GL), поэтому n=0 и InitWindow падает с
# "Failed to find a suitable EGL config". eglGetConfigs() даёт все конфиги без этого фильтра.
PATCH_FROM='eglChooseConfig(platform.device, NULL, NULL, 0, &numConfigs)'
PATCH_TO='eglGetConfigs(platform.device, NULL, 0, &numConfigs)'
grep -qF "$PATCH_FROM" platforms/rcore_drm.c || { echo "заплатка egl: строка не найдена в rcore_drm.c" >&2; exit 1; }
sed -i "s/eglChooseConfig(platform.device, NULL, NULL, 0, &numConfigs)/eglGetConfigs(platform.device, NULL, 0, \&numConfigs)/" platforms/rcore_drm.c
grep -qF "$PATCH_TO" platforms/rcore_drm.c || { echo "заплатка egl не применилась" >&2; exit 1; }

# SUPPORT_SSH_KEYBOARD_RPI=0: не лезть в stdin/tty (termios, KDSKBMODE, O_NONBLOCK на stdin).
# Клавиатура всё равно читается из evdev, а без tty игра запускается из супервизора/по ssh -n.
echo "== make -j$JOBS (PLATFORM_DRM, GLES2, shared)"
make -j"$JOBS" PLATFORM=PLATFORM_DRM GRAPHICS=GRAPHICS_API_OPENGL_ES2 RAYLIB_LIBTYPE=SHARED \
     CUSTOM_CFLAGS="-O2 -DSUPPORT_SSH_KEYBOARD_RPI=0"

ls -l libraylib.so*
rm -f "$OUT"/libraylib.so* "$OUT"/SHA256SUMS "$OUT"/BUILD-INFO.txt
# настоящие копии вместо симлинков (удобно для Windows)
cp -L libraylib.so.6.0.0 "$OUT/libraylib.so.6.0.0"
strip --strip-unneeded "$OUT/libraylib.so.6.0.0"
cp "$OUT/libraylib.so.6.0.0" "$OUT/libraylib.so.600"
cp "$OUT/libraylib.so.6.0.0" "$OUT/libraylib.so"
{
    echo "raylib $RAYLIB_VERSION (src/Makefile RAYLIB_VERSION=$(sed -n 's/^RAYLIB_VERSION *= *//p' Makefile))"
    echo "tarball sha256 $RAYLIB_SHA256"
    echo "flags PLATFORM=PLATFORM_DRM GRAPHICS=GRAPHICS_API_OPENGL_ES2 RAYLIB_LIBTYPE=SHARED CUSTOM_CFLAGS='-O2 -DSUPPORT_SSH_KEYBOARD_RPI=0'"
    echo "PATCHED (source modified): rcore_drm.c eglChooseConfig(NULL attribs, count) -> eglGetConfigs, see scripts/raylib-build-local.sh"
    echo "built $(date -u +%FT%TZ) on $(uname -srm), $(gcc --version | head -1)"
    echo "NEEDED:"; readelf -d "$OUT/libraylib.so" | grep -E 'NEEDED|SONAME'
} > "$OUT/BUILD-INFO.txt"
( cd "$OUT" && sha256sum libraylib.so* > SHA256SUMS )
cat "$OUT/BUILD-INFO.txt"
