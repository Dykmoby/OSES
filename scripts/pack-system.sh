#!/usr/bin/env bash
# Упаковывает пакет системы OSES из уже собранных частей. Раскладка пакета описана ТОЛЬКО здесь; её используют
# scripts/build-system.sh (на консоли) и .github/workflows/release.yml (на раннере). Запускать на Linux (GNU tar, readelf).
#
#   pack-system.sh --version V --shell-dir DIR --bin-dir DIR --raylib-info FILE --out DIR [--root DIR]
#
#   --version V        SemVer без «v»: 0.1.0, 0.2.0-rc.1
#   --shell-dir DIR    результат `dotnet publish` оболочки (Oses.Shell, libraylib.so, assets/fonts, ...); не меняется
#   --bin-dir DIR      результат `make` в native/: oses-supervisor, oses-statusd, oses-idle (aarch64)
#   --raylib-info FILE BUILD-INFO.txt от raylib-build-local.sh
#   --out DIR          сюда пишутся oses-system-<V>-linux-arm64.tar.gz и manifest.json
#   --root DIR         корень с system/ и scripts/install-system.sh (по умолчанию — репозиторий этого скрипта)
# Переменные: OSES_NOTES — текст notes в манифесте (по умолчанию "OSES <V>").
#
# Раскладка пакета (docs/stage2-spec.md):
#   bin/oses-supervisor, bin/oses-statusd, bin/oses-idle   C, aarch64
#   shell/Oses.Shell (+ libraylib.so, .NET-часть, если не NativeAOT)
#   share/fonts/*.ttf, OFL.txt              шрифты оболочки и их лицензия
#   share/raylib-BUILD-INFO.txt             откуда libraylib.so (raylib 6.0 с заплаткой, zlib-лицензия требует пометки)
#   share/gamecontrollerdb.txt              раскладка SDL по умолчанию, если есть system/gamecontrollerdb.txt
#   system/, scripts/install-system.sh      юниты, помощники, sudoers, modules-load и установщик; на консоли их ставит
#                                           system/oses-system-apply (при загрузке, после OTA и отката, из deploy-system.sh)
#   version
# Архив: одна папка верхнего уровня oses-system-<V>, владелец root, права 0755/0644.
set -euo pipefail

VERSION="" SHELL_DIR="" BIN_DIR="" RAYLIB_INFO="" OUT="" ROOT=""
while (($#)); do
    case "$1" in
        --version) VERSION="${2:?}"; shift 2 ;;
        --shell-dir) SHELL_DIR="${2:?}"; shift 2 ;;
        --bin-dir) BIN_DIR="${2:?}"; shift 2 ;;
        --raylib-info) RAYLIB_INFO="${2:?}"; shift 2 ;;
        --out) OUT="${2:?}"; shift 2 ;;
        --root) ROOT="${2:?}"; shift 2 ;;
        *) echo "usage: pack-system.sh --version V --shell-dir DIR --bin-dir DIR --raylib-info FILE --out DIR [--root DIR]" >&2; exit 2 ;;
    esac
done
if [[ -z "$VERSION" || -z "$SHELL_DIR" || -z "$BIN_DIR" || -z "$RAYLIB_INFO" || -z "$OUT" ]]; then
    echo "pack-system.sh: нужны --version --shell-dir --bin-dir --raylib-info --out" >&2
    exit 2
fi
# Как FileTree.IsValidVersionName + SemVer: цифры.цифры.цифры[-пре][+сборка]
if ! [[ "$VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+([-+][0-9A-Za-z.+-]+)?$ ]]; then
    echo "bad version '$VERSION' (expected SemVer like 0.1.0)" >&2
    exit 2
fi
[[ -n "$ROOT" ]] || ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

[[ -f "$SHELL_DIR/Oses.Shell" && -f "$SHELL_DIR/libraylib.so" ]] || { echo "в $SHELL_DIR нет Oses.Shell или libraylib.so" >&2; exit 1; }
for b in oses-supervisor oses-statusd oses-idle; do
    [[ -f "$BIN_DIR/$b" ]] || { echo "в $BIN_DIR нет $b" >&2; exit 1; }
done
[[ -f "$RAYLIB_INFO" ]] || { echo "нет $RAYLIB_INFO" >&2; exit 1; }
[[ -d "$ROOT/system" && -f "$ROOT/scripts/install-system.sh" ]] || { echo "в $ROOT нет system/ или scripts/install-system.sh" >&2; exit 1; }

NAME="oses-system-$VERSION"
TARBALL="$NAME-linux-arm64.tar.gz"
mkdir -p "$OUT"
OUT="$(cd "$OUT" && pwd)"
STAGE="$OUT/stage/$NAME"
rm -rf "$OUT/stage"
mkdir -p "$STAGE/share/fonts" "$STAGE/scripts" "$STAGE/bin"

cp -r "$SHELL_DIR" "$STAGE/shell"
# Шрифты — в share/fonts (оболочка ищет их в <exe>/assets/fonts, потом в ../share/fonts).
mv "$STAGE/shell/assets/fonts/"* "$STAGE/share/fonts/"
rm -rf "$STAGE/shell/assets"
# *.dbg — символы NativeAOT (~14 МБ), на консоли не нужны; workflow выкладывает их отдельным артефактом.
rm -f "$STAGE/shell/"*.pdb "$STAGE/shell/"*.dbg
cp "$RAYLIB_INFO" "$STAGE/share/raylib-BUILD-INFO.txt"
[[ -f "$ROOT/system/gamecontrollerdb.txt" ]] && cp "$ROOT/system/gamecontrollerdb.txt" "$STAGE/share/gamecontrollerdb.txt"
cp -r "$ROOT/system" "$STAGE/system"
rm -f "$STAGE/system/gamecontrollerdb.txt"
cp "$ROOT/scripts/install-system.sh" "$STAGE/scripts/"
install -m 0755 "$BIN_DIR/oses-supervisor" "$BIN_DIR/oses-statusd" "$BIN_DIR/oses-idle" "$STAGE/bin/"
printf '%s\n' "$VERSION" > "$STAGE/version"

# Права: всё читаемое, исполняемые — только нужные. Исходные биты случайны (файлы могли прийти с Windows).
find "$STAGE" -type d -exec chmod 0755 {} +
find "$STAGE" -type f -exec chmod 0644 {} +
chmod 0755 "$STAGE/bin/"* "$STAGE/shell/Oses.Shell" "$STAGE/scripts/install-system.sh"
# Помощники — system/oses-* без точки в имени (то же правило у oses-system-apply, он ставит их в /usr/local/sbin).
for f in "$STAGE/system/"oses-*; do
    case "${f##*/}" in *.*) ;; *) chmod 0755 "$f" ;; esac
done
# Скрипты, юниты, sudoers и modules-load не должны нести CRLF.
for f in "$STAGE/scripts/install-system.sh" "$STAGE/system/"oses-* "$STAGE/system/sudoers.d/"* "$STAGE/system/modules-load.d/"* "$STAGE/system/sysctl.d/"*; do
    if [[ -f "$f" ]]; then sed -i 's/\r$//' "$f"; fi
done
readelf -h "$STAGE/bin/oses-supervisor" | grep -q AArch64 || { echo "bin/oses-supervisor не aarch64" >&2; exit 1; }

rm -f "$OUT/$TARBALL"
tar --owner=0 --group=0 --numeric-owner --sort=name -C "$OUT/stage" -czf "$OUT/$TARBALL" "$NAME"
SHA=$(sha256sum "$OUT/$TARBALL" | cut -d' ' -f1)
SIZE=$(wc -c < "$OUT/$TARBALL" | tr -d ' ')

NOTES="${OSES_NOTES:-OSES $VERSION}"
NOTES_JSON=$(printf '%s' "$NOTES" | sed 's/\\/\\\\/g; s/"/\\"/g')
cat > "$OUT/manifest.json" <<MANIFEST
{
  "id": "oses-system",
  "version": "$VERSION",
  "url": "$TARBALL",
  "sha256": "$SHA",
  "size": $SIZE,
  "minSystem": null,
  "notes": "$NOTES_JSON"
}
MANIFEST
rm -rf "$OUT/stage"
echo "== готово: $OUT/$TARBALL ($SIZE байт), $OUT/manifest.json"
echo "sha256 $SHA"
