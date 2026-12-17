#!/usr/bin/env bash
# Публикует tools/RaylibProbe под linux-arm64 (self-contained, trimmed, ReadyToRun), кладёт рядом
# libraylib.so (DRM) из .cache/ и копирует в ~/oses-dev/probe на консоли.
#
#   scripts/deploy-probe.sh pi@<ip> [--run "<аргументы пробника>"]
#   например: scripts/deploy-probe.sh pi@<ip-консоли> --run "--frames 300 --screenshot /home/pi/oses-dev/shot.png"
#
# Запуск идёт через ssh -n + setsid (иначе ssh зависает), вывод — в ~/oses-dev/probe.log, он же печатается.
# Экраном (DRM master) должен владеть один процесс: останови игру/оболочку перед запуском.
set -euo pipefail
TARGET="${1:?usage: $0 pi@<ip> [--run \"args\"]}"
RUN_ARGS=""; DO_RUN=0
if [[ "${2:-}" == "--run" ]]; then DO_RUN=1; RUN_ARGS="${3:-}"; fi

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PROJ="$HERE/../tools/RaylibProbe"
LIB="$HERE/../.cache/raylib-6.0-drm-arm64/libraylib.so"
[[ -f "$LIB" ]] || { echo "нет $LIB: сначала scripts/build-raylib.sh $TARGET" >&2; exit 1; }

OUT="$PROJ/bin/publish-r2r"
dotnet publish "$PROJ" -c Release -r linux-arm64 --self-contained \
    -p:PublishTrimmed=true -p:PublishReadyToRun=true -o "$OUT" >/dev/null
cp "$LIB" "$OUT/libraylib.so"

SSH=(ssh -o BatchMode=yes "$TARGET")
"${SSH[@]}" 'rm -rf ~/oses-dev/probe && mkdir -p ~/oses-dev/probe'
tar -C "$OUT" -c . | "${SSH[@]}" 'tar -C ~/oses-dev/probe -x && chmod +x ~/oses-dev/probe/RaylibProbe'
echo "deployed to $TARGET:~/oses-dev/probe ($(du -sh "$OUT" | cut -f1))"

if ((DO_RUN)); then
    ssh -n -o BatchMode=yes "$TARGET" \
        "cd ~/oses-dev/probe && rm -f ~/oses-dev/probe.log && setsid ./RaylibProbe $RUN_ARGS > ~/oses-dev/probe.log 2>&1 < /dev/null & sleep 1; echo started"
    echo "лог: ssh $TARGET cat ~/oses-dev/probe.log"
fi
