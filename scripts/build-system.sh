#!/usr/bin/env bash
# Собирает пакет системы OSES: out/oses-system-<версия>-linux-arm64.tar.gz и out/manifest.json.
#
#   scripts/build-system.sh <версия> pi@<ip>
#   например: scripts/build-system.sh 0.1.0 pi@<ip-консоли>
#
# Запускать с ПК (Git Bash на Windows или Linux). Что делает:
#   1. dotnet publish оболочки под linux-arm64 (self-contained, trimmed, ReadyToRun) с libraylib.so (DRM) из .cache/;
#   2. отправляет оболочку, юниты и скрипты на консоль в ~/oses-dev/pkg/, там собирает C-части
#      (native/Makefile, gcc консоли) и запускает scripts/pack-system.sh (раскладка пакета, права, tar.gz, манифест);
#   3. забирает архив и manifest.json в out/ (url относительный, sha256, size).
# Консоль нужна только как сборщик C и упаковщик: на ней ничего не устанавливается (для этого deploy-system.sh).
# Раскладка пакета описана в scripts/pack-system.sh, его же использует .github/workflows/release.yml.
#
# Переменные: OSES_NOTES — текст notes в манифесте.
set -euo pipefail

VERSION="${1:-}"
TARGET="${2:-}"
if [[ -z "$VERSION" || -z "$TARGET" ]]; then
    echo "usage: $0 <version> pi@<ip>" >&2
    exit 2
fi
# Как FileTree.IsValidVersionName + SemVer: цифры.цифры.цифры[-пре][+сборка]
if ! [[ "$VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+([-+][0-9A-Za-z.+-]+)?$ ]]; then
    echo "bad version '$VERSION' (expected SemVer like 0.1.0)" >&2
    exit 2
fi

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT="$(cd "$HERE/.." && pwd)"
LIB="$ROOT/.cache/raylib-6.0-drm-arm64/libraylib.so"
[[ -f "$LIB" ]] || { echo "нет $LIB: сначала scripts/build-raylib.sh $TARGET" >&2; exit 1; }

NAME="oses-system-$VERSION"
TARBALL="$NAME-linux-arm64.tar.gz"
OUT="$ROOT/out"
PUB="$OUT/shell-publish"
mkdir -p "$OUT"
rm -rf "$PUB"

native_path() { if command -v cygpath >/dev/null 2>&1; then cygpath -w "$1"; else echo "$1"; fi; }

echo "== dotnet publish Oses.Shell $VERSION"
dotnet publish "$(native_path "$ROOT/src/Oses.Shell/Oses.Shell.csproj")" -c Release -r linux-arm64 --self-contained \
    -p:PublishTrimmed=true -p:PublishReadyToRun=true -p:Version="$VERSION" \
    -o "$(native_path "$PUB")" -nologo -v:q
[[ -f "$PUB/Oses.Shell" && -f "$PUB/libraylib.so" ]] || { echo "publish: нет Oses.Shell или libraylib.so" >&2; exit 1; }

echo "== консоль $TARGET: сборка C и упаковка"
SSH=(ssh -o BatchMode=yes -o ConnectTimeout=10 "$TARGET")
REMOTE_BASE="oses-dev/pkg"
"${SSH[@]}" "rm -rf ~/$REMOTE_BASE && mkdir -p ~/$REMOTE_BASE/root"
# Что нужно pack-system.sh: оболочка, BUILD-INFO raylib и «корень» с native/, system/, scripts/.
tar -C "$OUT" -cf - shell-publish | "${SSH[@]}" "tar -C ~/$REMOTE_BASE -xf -"
"${SSH[@]}" "cat > ~/$REMOTE_BASE/raylib-BUILD-INFO.txt" < "$ROOT/.cache/raylib-6.0-drm-arm64/BUILD-INFO.txt"
tar -C "$ROOT" -cf - native/Makefile native/common native/statusd native/supervisor native/idle native/tests system \
    scripts/pack-system.sh scripts/install-system.sh | "${SSH[@]}" "tar -C ~/$REMOTE_BASE/root -xf -"

NOTES_Q=$(printf '%q' "${OSES_NOTES:-OSES $VERSION}")
"${SSH[@]}" "OSES_NOTES=$NOTES_Q VERSION='$VERSION' BASE=\"\$HOME/$REMOTE_BASE\" bash -s" <<'REMOTE'
set -euo pipefail
cd "$BASE/root/native"
make -s -j4 BUILD="$BASE/native-build" >/dev/null
bash "$BASE/root/scripts/pack-system.sh" --version "$VERSION" --root "$BASE/root" --shell-dir "$BASE/shell-publish" \
    --bin-dir "$BASE/native-build" --raylib-info "$BASE/raylib-BUILD-INFO.txt" --out "$BASE/out"
REMOTE

"${SSH[@]}" "cat ~/$REMOTE_BASE/out/$TARBALL" > "$OUT/$TARBALL.part"
mv "$OUT/$TARBALL.part" "$OUT/$TARBALL"
"${SSH[@]}" "cat ~/$REMOTE_BASE/out/manifest.json" > "$OUT/manifest.json"
SHA=$(sha256sum "$OUT/$TARBALL" | cut -d' ' -f1)
SIZE=$(wc -c < "$OUT/$TARBALL" | tr -d ' ')
grep -q "\"sha256\": \"$SHA\"" "$OUT/manifest.json" || { echo "sha256 после копирования не совпал с манифестом" >&2; exit 1; }
"${SSH[@]}" "rm -rf ~/$REMOTE_BASE"
rm -rf "$PUB"
echo "== готово: out/$TARBALL ($SIZE байт), out/manifest.json"
echo "sha256 $SHA"
