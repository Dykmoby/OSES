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

# Заплатка miniaudio (ALSA). Пока скринсейвер держит оболочку в SIGSTOP, поток HDMI идёт дальше: miniaudio ставит
# stop_threshold = boundary. После SIGCONT она писала всё пропущенное со скоростью процессора, и каждый звук
# превращался в щелчок (после 48 минут заставки - около минуты). Теперь отставание больше буфера отбрасывается.
# Перезапускать поток нельзя: экран после этого несколько секунд молчит. snd_pcm_reset его не останавливает, а ставит
# запись на текущее место. snd_pcm_forward не годится: в alsa-lib 1.2.14 snd_pcm_iec958_forward (наш HDMI) зовёт rewind,
# слои расходятся, и следующая запись падает на assert.
cat > "$WORK/alsa-skip.c" <<'PATCH'

        /* OSES patch: after a long stall (SIGSTOP) skip what was missed instead of writing it at full speed. */
        {
            ma_snd_pcm_t* pPCM = (ma_snd_pcm_t*)pDevice->alsa.pPCMPlayback;
            ma_snd_pcm_sframes_t bufferSize = (ma_snd_pcm_sframes_t)pDevice->playback.internalPeriodSizeInFrames * pDevice->playback.internalPeriods;
            ma_snd_pcm_sframes_t avail = ((ma_snd_pcm_avail_update_proc)pDevice->pContext->alsa.snd_pcm_avail_update)(pPCM);
            if (avail > bufferSize) {
                typedef int (* ma_snd_pcm_reset_proc)(ma_snd_pcm_t* pcm);
                ma_snd_pcm_reset_proc reset = (ma_snd_pcm_reset_proc)ma_dlsym(ma_device_get_log(pDevice), pDevice->pContext->alsa.asoundSO, "snd_pcm_reset");
                if (reset != NULL) {
                    reset(pPCM);
                }
            }
        }
PATCH
MA=external/miniaudio.h
line=$(awk '/^static ma_result ma_device_write__alsa\(/ {f=1} f && /ma_device_wait_write__alsa\(pDevice\)/ {w=1} f && w && /^        }/ {print NR; exit}' "$MA")
[[ -n "$line" ]] || { echo "заплатка alsa: место не найдено в miniaudio.h" >&2; exit 1; }
sed -i "${line}r $WORK/alsa-skip.c" "$MA"
[[ "$(grep -c 'OSES patch' "$MA")" == 1 ]] || { echo "заплатка alsa не применилась" >&2; exit 1; }
sed -n "$((line - 6)),$((line + 18))p" "$MA"

# Заплатка ввода (второй геймпад по Bluetooth или USB).
# 1. Тачпад DualSense raylib принимал за сенсорный экран (последний найденный побеждает), и настоящий сенсор пропадал.
#    Тачпады и датчики движения теперь пропускаются.
# 2. Крестовина у большинства геймпадов приходит осями ABS_HAT0X/Y, а не кнопками: переводим в кнопки крестовины.
# 3. raylib ищет устройства только в InitWindow. OsesRescanInput() закрывает их и ищет заново, оболочка зовёт её, когда
#    меняется /dev/input.
python3 - platforms/rcore_drm.c <<'PATCH'
import sys
path = sys.argv[1]
text = open(path).read()
def insert(after, new):
    global text
    if text.count(after) != 1:
        sys.exit("заплатка ввода: место не найдено: " + after)
    text = text.replace(after, after + new)
insert("""    ioctl(fd, EVIOCGBIT(EV_KEY, sizeof(keyBits)), keyBits);
""", """
    /* OSES patch: a gamepad's touchpad is not the touchscreen, and its motion sensors are not a gamepad. */
    unsigned long osesProps[NBITS(INPUT_PROP_CNT)] = { 0 };
    ioctl(fd, EVIOCGPROP(sizeof(osesProps)), osesProps);
    if (TEST_BIT(evBits, EV_ABS) && (TEST_BIT(osesProps, INPUT_PROP_POINTER) || TEST_BIT(osesProps, INPUT_PROP_ACCELEROMETER)))
    {
        close(fd);
        return;
    }
""")
insert("""                        CORE.Input.Gamepad.lastButtonPressed = (event.value == 1)? keycode : GAMEPAD_BUTTON_UNKNOWN;
                    }
                }
            }
""", """            /* OSES patch: the D-pad as a pair of axes. */
            else if ((event.type == EV_ABS) && ((event.code == ABS_HAT0X) || (event.code == ABS_HAT0Y)))
            {
                bool osesX = (event.code == ABS_HAT0X);
                CORE.Input.Gamepad.currentButtonState[i][osesX? GAMEPAD_BUTTON_LEFT_FACE_LEFT : GAMEPAD_BUTTON_LEFT_FACE_UP] = (event.value < 0);
                CORE.Input.Gamepad.currentButtonState[i][osesX? GAMEPAD_BUTTON_LEFT_FACE_RIGHT : GAMEPAD_BUTTON_LEFT_FACE_DOWN] = (event.value > 0);
            }
""")
text += """
/* OSES patch: look for input devices again, as InitWindow() does. Whatever was held counts as released. */
RLAPI void OsesRescanInput(void)
{
    if (platform.keyboardFd != -1) close(platform.keyboardFd);
    if (platform.mouseFd != -1) close(platform.mouseFd);
    for (int i = 0; i < platform.gamepadCount; i++) close(platform.gamepadStreamFd[i]);
    platform.gamepadCount = 0;
    platform.mouseIsTouch = false;
    memset(platform.currentButtonStateEvdev, 0, sizeof(platform.currentButtonStateEvdev));
    for (int i = 0; i < MAX_GAMEPADS; i++)
    {
        platform.gamepadStreamFd[i] = -1;
        CORE.Input.Gamepad.ready[i] = false;
        memset(CORE.Input.Gamepad.name[i], 0, sizeof(CORE.Input.Gamepad.name[i]));
        memset(CORE.Input.Gamepad.currentButtonState[i], 0, sizeof(CORE.Input.Gamepad.currentButtonState[i]));
        memset(CORE.Input.Gamepad.axisState[i], 0, sizeof(CORE.Input.Gamepad.axisState[i]));
    }
    InitEvdevInput();
}
"""
open(path, "w").write(text)
PATCH

# Дополнение для проигрывателя музыки: OsesMusic* отдаёт отсчёты s16 из файла, а играет их поток оболочки через AudioStream.
# Свой поток raylib (UpdateMusicStream) не подходит:
# - читает файл и декодирует под замком микшера, и на медленном чтении с карты звук рвётся;
# - если файл перестал читаться (вынули флешку), крутится в нём вечно;
# - MP3 перематывает, декодируя всё подряд от начала: час музыки - около минуты.
cat >> raudio.c <<'PATCH'

/* OSES patch: decoders for the music player of the shell. One handle is used by one thread at a time. */
typedef struct OsesMusic { int type; void *ctx; int channels; drmp3_uint64 (*marks)[2]; int markCount, markSpace; } OsesMusic;
enum { OSES_MP3 = 1, OSES_OGG, OSES_FLAC, OSES_WAV };

/* By the contents: extensions lie. Everything unknown is tried as MP3 if it is called so. */
static int OsesMusicType(const char *path)
{
    unsigned char h[10] = { 0 };
    FILE *f = fopen(path, "rb");
    if (f == NULL) return 0;
    size_t n = fread(h, 1, 10, f);
    if ((n == 10) && (memcmp(h, "ID3", 3) == 0))
    {
        long size = ((h[6] & 0x7F) << 21) | ((h[7] & 0x7F) << 14) | ((h[8] & 0x7F) << 7) | (h[9] & 0x7F);
        memset(h, 0, 4);
        if (fseek(f, 10 + size, SEEK_SET) == 0) n = fread(h, 1, 4, f);
    }
    fclose(f);
    if (n < 4) return 0;
    if (memcmp(h, "fLaC", 4) == 0) return OSES_FLAC;
    if (memcmp(h, "OggS", 4) == 0) return OSES_OGG;
    if ((memcmp(h, "RIFF", 4) == 0) || (memcmp(h, "RF64", 4) == 0) || (memcmp(h, "FORM", 4) == 0)) return OSES_WAV;
    return IsFileExtension(path, ".mp3")? OSES_MP3 : 0;
}

RLAPI void OsesMusicClose(OsesMusic *m)
{
    if (m == NULL) return;
    if (m->type == OSES_MP3) { drmp3_uninit((drmp3 *)m->ctx); RL_FREE(m->ctx); }
    else if (m->type == OSES_OGG) stb_vorbis_close((stb_vorbis *)m->ctx);
    else if (m->type == OSES_FLAC) drflac_close((drflac *)m->ctx);
    else if (m->type == OSES_WAV) { drwav_uninit((drwav *)m->ctx); RL_FREE(m->ctx); }
    RL_FREE(m->marks);
    RL_FREE(m);
}

/* NULL if it is not music we can play. frames: 0 if unknown. */
RLAPI OsesMusic *OsesMusicOpen(const char *path, int *rate, int *channels, long long *frames)
{
    OsesMusic *m = (OsesMusic *)RL_CALLOC(1, sizeof(OsesMusic));
    m->type = OsesMusicType(path);
    *rate = *channels = 0;
    *frames = 0;
    if (m->type == OSES_MP3)
    {
        drmp3 *mp3 = (drmp3 *)RL_CALLOC(1, sizeof(drmp3));
        if (drmp3_init_file(mp3, path, NULL))
        {
            m->ctx = mp3;
            *rate = mp3->sampleRate;
            *channels = mp3->channels;
            int kbps = drmp3_hdr_bitrate_kbps(mp3->decoder.header);
            /* Without the frame count in the file all of it must be read: for a long one an estimate will do. */
            if ((mp3->totalPCMFrameCount == DRMP3_UINT64_MAX) && (mp3->streamLength > 32*1024*1024) && (kbps > 0))
                *frames = (long long)((double)mp3->streamLength*8/(kbps*1000.0)*mp3->sampleRate);
            else *frames = (long long)drmp3_get_pcm_frame_count(mp3);
        }
        else RL_FREE(mp3);
    }
    else if (m->type == OSES_OGG)
    {
        stb_vorbis *ogg = stb_vorbis_open_filename(path, NULL, NULL);
        if (ogg != NULL)
        {
            m->ctx = ogg;
            stb_vorbis_info info = stb_vorbis_get_info(ogg);
            *rate = info.sample_rate;
            *channels = info.channels;
            *frames = stb_vorbis_stream_length_in_samples(ogg);
        }
        else m->type = OSES_FLAC; /* FLAC in an Ogg file */
    }
    if (m->type == OSES_FLAC)
    {
        drflac *flac = drflac_open_file(path, NULL);
        if (flac != NULL)
        {
            m->ctx = flac;
            *rate = flac->sampleRate;
            *channels = flac->channels;
            *frames = (long long)flac->totalPCMFrameCount;
        }
    }
    else if (m->type == OSES_WAV)
    {
        drwav *wav = (drwav *)RL_CALLOC(1, sizeof(drwav));
        if (drwav_init_file(wav, path, NULL))
        {
            m->ctx = wav;
            *rate = wav->sampleRate;
            *channels = wav->channels;
            *frames = (long long)wav->totalPCMFrameCount;
        }
        else RL_FREE(wav);
    }
    m->channels = *channels;
    if ((m->ctx != NULL) && (*rate > 0) && (*channels > 0)) return m;
    if (m->ctx != NULL) OsesMusicClose(m);
    else RL_FREE(m);
    return NULL;
}

/* Where MP3 frames start, one in 10 seconds of what has been passed, so that a seek back does not go from the start of the file. */
static void OsesMusicMark(OsesMusic *m)
{
    drmp3 *mp3 = (drmp3 *)m->ctx;
    drmp3_uint64 next = mp3->currentPCMFrame + mp3->pcmFramesRemainingInMP3Frame;
    if (next < (drmp3_uint64)m->markCount*mp3->sampleRate*10) return;
    if (m->markCount == m->markSpace)
    {
        m->markSpace += 256;
        m->marks = RL_REALLOC(m->marks, m->markSpace*sizeof(*m->marks));
    }
    m->marks[m->markCount][0] = next;
    m->marks[m->markCount++][1] = mp3->streamCursor - mp3->dataSize;
}

/* Fewer frames than asked for: the end, or the file cannot be read any more. */
RLAPI int OsesMusicRead(OsesMusic *m, short *out, int frames)
{
    int done = 0;
    while (done < frames)
    {
        short *to = out + done*m->channels;
        int n = 0;
        if (m->type == OSES_MP3) n = (int)drmp3_read_pcm_frames_s16((drmp3 *)m->ctx, frames - done, to);
        else if (m->type == OSES_OGG) n = stb_vorbis_get_samples_short_interleaved((stb_vorbis *)m->ctx, m->channels, to, (frames - done)*m->channels);
        else if (m->type == OSES_FLAC) n = (int)drflac_read_pcm_frames_s16((drflac *)m->ctx, frames - done, to);
        else if (m->type == OSES_WAV) n = (int)drwav_read_pcm_frames_s16((drwav *)m->ctx, frames - done, to);
        if (n <= 0) break;
        done += n;
        if (m->type == OSES_MP3) OsesMusicMark(m);
    }
    return done;
}

RLAPI void OsesMusicSeek(OsesMusic *m, long long frame)
{
    if (m->type == OSES_OGG) stb_vorbis_seek((stb_vorbis *)m->ctx, (unsigned int)frame);
    else if (m->type == OSES_FLAC) drflac_seek_to_pcm_frame((drflac *)m->ctx, frame);
    else if (m->type == OSES_WAV) drwav_seek_to_pcm_frame((drwav *)m->ctx, frame);
    else if (m->type == OSES_MP3)
    {
        /* Only the headers of the frames on the way are read; the last ones are decoded, the next ones depend on them. */
        const drmp3_uint64 run = 12*1152;
        drmp3 *mp3 = (drmp3 *)m->ctx;
        drmp3_uint64 target = (drmp3_uint64)frame + mp3->delayInPCMFrames;
        int mark = m->markCount - 1;
        while ((mark >= 0) && (m->marks[mark][0] + run > target)) mark--;
        if ((target < mp3->currentPCMFrame) || ((mark >= 0) && (m->marks[mark][0] > mp3->currentPCMFrame + mp3->pcmFramesRemainingInMP3Frame)))
        {
            if (!drmp3_seek_to_start_of_stream(mp3)) return;
            if (mark >= 0)
            {
                if (!drmp3__on_seek_64(mp3, m->marks[mark][1], DRMP3_SEEK_SET)) return;
                mp3->currentPCMFrame = m->marks[mark][0];
            }
        }
        if (mp3->currentPCMFrame + run < target)
        {
            mp3->currentPCMFrame += mp3->pcmFramesRemainingInMP3Frame;
            mp3->pcmFramesRemainingInMP3Frame = 0;
        }
        while (mp3->currentPCMFrame + run < target)
        {
            drmp3_uint32 n = drmp3_decode_next_frame_ex(mp3, NULL, NULL, NULL);
            mp3->pcmFramesRemainingInMP3Frame = 0;
            if (n == 0) return;
            mp3->currentPCMFrame += n;
            OsesMusicMark(m);
        }
        /* The delay at the start is skipped by the decoder itself and is not counted as read. */
        drmp3_uint64 from = (mp3->currentPCMFrame > mp3->delayInPCMFrames)? mp3->currentPCMFrame : mp3->delayInPCMFrames;
        if (target > from) drmp3_read_pcm_frames_s16(mp3, target - from, NULL);
    }
}
PATCH

# SUPPORT_SSH_KEYBOARD_RPI=0: не лезть в stdin/tty (termios, KDSKBMODE, O_NONBLOCK на stdin).
# Клавиатура всё равно читается из evdev, а без tty игра запускается из супервизора/по ssh -n.
# SUPPORT_FILEFORMAT_JPG=1, _FLAC=1: в raylib 6.0 по умолчанию выключены, а «Файлы» показывают фотографии и играют музыку.
echo "== make -j$JOBS (PLATFORM_DRM, GLES2, shared)"
make -j"$JOBS" PLATFORM=PLATFORM_DRM GRAPHICS=GRAPHICS_API_OPENGL_ES2 RAYLIB_LIBTYPE=SHARED \
     CUSTOM_CFLAGS="-O2 -DSUPPORT_SSH_KEYBOARD_RPI=0 -DSUPPORT_FILEFORMAT_JPG=1 -DSUPPORT_FILEFORMAT_FLAC=1"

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
    echo "flags PLATFORM=PLATFORM_DRM GRAPHICS=GRAPHICS_API_OPENGL_ES2 RAYLIB_LIBTYPE=SHARED CUSTOM_CFLAGS='-O2 -DSUPPORT_SSH_KEYBOARD_RPI=0 -DSUPPORT_FILEFORMAT_JPG=1 -DSUPPORT_FILEFORMAT_FLAC=1'"
    echo "PATCHED (source modified): rcore_drm.c eglChooseConfig(NULL attribs, count) -> eglGetConfigs; miniaudio.h ma_device_write__alsa skips the backlog after a stall; rcore_drm.c input: touchpads and motion sensors skipped, D-pad axes, OsesRescanInput(); raudio.c OsesMusic*(); see scripts/raylib-build-local.sh"
    echo "built $(date -u +%FT%TZ) on $(uname -srm), $(gcc --version | head -1)"
    echo "NEEDED:"; readelf -d "$OUT/libraylib.so" | grep -E 'NEEDED|SONAME'
} > "$OUT/BUILD-INFO.txt"
( cd "$OUT" && sha256sum libraylib.so* > SHA256SUMS )
cat "$OUT/BUILD-INFO.txt"
