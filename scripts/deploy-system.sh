#!/usr/bin/env bash
# Ставит пакет системы на консоль так же, как OTA, и ставит юниты/sudoers из этого пакета.
#
#   scripts/deploy-system.sh pi@<ip> out/oses-system-<версия>-linux-arm64.tar.gz [--start]
#
#   1. копирует архив в /data/system/versions/.download-<v>.tar.gz, распаковывает в versions/<v>.partial
#      (без папки верхнего уровня), переименовывает в versions/<v>;
#   2. previous -> старый current, current -> versions/<v> (атомарно, относительные ссылки);
#      pending создаётся, только если есть previous (иначе откатываться некуда);
#      остальные версии удаляются, как после OTA;
#   3. запускает на консоли sudo sh versions/<v>/scripts/install-system.sh versions/<v>/system
#      (юниты, sudoers, oses-rollback, службы хаба; включает службы);
#   4. если в пакете есть share/gamecontrollerdb.txt, а /data/config/gamecontrollerdb.txt нет — копирует его;
#   5. с --start перезапускает oses-statusd и oses-supervisor (иначе новая версия заработает после перезагрузки
#      или перезапуска служб).
# Переустановка той же версии заменяет её файлы и не трогает previous/pending.
set -euo pipefail

TARGET="${1:-}"
PKG="${2:-}"
START="${3:-}"
if [[ -z "$TARGET" || -z "$PKG" ]]; then
    echo "usage: $0 pi@<ip> <oses-system-<v>-linux-arm64.tar.gz> [--start]" >&2
    exit 2
fi
[[ -f "$PKG" ]] || { echo "нет файла $PKG" >&2; exit 1; }
base=$(basename "$PKG")
VERSION=${base#oses-system-}
VERSION=${VERSION%-linux-arm64.tar.gz}
if [[ "$VERSION" == "$base" ]] || ! [[ "$VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+([-+][0-9A-Za-z.+-]+)?$ ]]; then
    echo "не понял версию из имени $base (ожидалось oses-system-<v>-linux-arm64.tar.gz)" >&2
    exit 2
fi

SSH=(ssh -o BatchMode=yes -o ConnectTimeout=10 "$TARGET")
echo "== $TARGET: установка $VERSION"
"${SSH[@]}" "mkdir -p /data/system/versions && cat > /data/system/versions/.download-$VERSION.tar.gz" < "$PKG"

"${SSH[@]}" "V='$VERSION' START='$START' bash -s" <<'REMOTE'
set -euo pipefail
SYS=/data/system
VERS=$SYS/versions
DL=$VERS/.download-$V.tar.gz
trap 'rm -rf "$VERS/$V.partial" "$DL"' EXIT

rm -rf "$VERS/$V.partial"
mkdir -p "$VERS/$V.partial"
tar -C "$VERS/$V.partial" --strip-components=1 --no-same-owner -xzf "$DL"
[[ -x "$VERS/$V.partial/bin/oses-supervisor" && -x "$VERS/$V.partial/shell/Oses.Shell" ]] || { echo "в пакете нет bin/oses-supervisor или shell/Oses.Shell" >&2; exit 1; }
inner=$(cat "$VERS/$V.partial/version" 2>/dev/null || true)
[[ "$inner" == "$V" ]] || { echo "версия внутри пакета ($inner) не совпадает с именем ($V)" >&2; exit 1; }
sync -f "$VERS/$V.partial" 2>/dev/null || sync

old=$(readlink "$SYS/current" 2>/dev/null || true)
old=${old#versions/}
if [[ "$old" == "$V" ]]; then
    # Та же версия: заменить файлы. Супервизор в этот момент может держать старые бинарники — они открыты, не удалены.
    rm -rf "$VERS/$V.old"
    mv -T "$VERS/$V" "$VERS/$V.old"
    mv -T "$VERS/$V.partial" "$VERS/$V"
    rm -rf "$VERS/$V.old"
    echo "переустановлена $V"
else
    rm -rf "$VERS/$V"
    mv -T "$VERS/$V.partial" "$VERS/$V"
    if [[ -n "$old" && -d "$VERS/$old" ]]; then
        ln -sfn "versions/$old" "$SYS/previous.new" && mv -T "$SYS/previous.new" "$SYS/previous"
    fi
    ln -sfn "versions/$V" "$SYS/current.new" && mv -T "$SYS/current.new" "$SYS/current"
    if [[ -L "$SYS/previous" && -d "$SYS/previous/" ]]; then
        printf '%s\n' "$V" > "$SYS/pending.new" && mv -f "$SYS/pending.new" "$SYS/pending"
    fi
    echo "current: $old -> $V"
fi
# Оставить только current и previous (как PackageSwitcher.Prune).
cur=$(readlink "$SYS/current"); cur=${cur#versions/}
prev=$(readlink "$SYS/previous" 2>/dev/null || true); prev=${prev#versions/}
for d in "$VERS"/* "$VERS"/.download-*; do
    [[ -e "$d" ]] || continue
    n=$(basename "$d")
    [[ "$n" == "$cur" || "$n" == "$prev" || "$d" == "$DL" ]] && continue
    rm -rf "$d"
done
sync

P=$VERS/$V
sudo -n sh "$P/scripts/install-system.sh" "$P/system"

if [[ -f "$P/share/gamecontrollerdb.txt" && ! -e /data/config/gamecontrollerdb.txt ]]; then
    mkdir -p /data/config
    cp "$P/share/gamecontrollerdb.txt" /data/config/gamecontrollerdb.txt.new
    mv -f /data/config/gamecontrollerdb.txt.new /data/config/gamecontrollerdb.txt
    echo "скопирован /data/config/gamecontrollerdb.txt"
fi

if [[ "$START" == --start ]]; then
    sudo -n systemctl restart oses-statusd.service oses-supervisor.service
    echo "службы перезапущены"
fi
echo "versions: $(ls "$VERS" | tr '\n' ' ')"
echo "current -> $(readlink "$SYS/current"), previous -> $(readlink "$SYS/previous" 2>/dev/null || echo нет), pending: $([[ -e "$SYS/pending" ]] && echo да || echo нет)"
REMOTE
