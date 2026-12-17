# Этап 2: система OSES — спецификация для исполнителей

Общий контекст — `../../CLAUDE.md` (железо, решения, ограничения). Этот файл фиксирует **контракты**
между частями системы, чтобы их можно было писать параллельно. Меняешь контракт — правь этот файл
и скажи оркестратору.

## Состояние консоли на 2026-12-17

- Raspberry Pi OS Lite 64-bit (Debian 13), ядро 6.18, hostname `oses`, пользователь `pi` (sudo без пароля,
  группы video, render, input, audio, i2c, netdev). Доступ: `ssh pi@<ip>`, ключ `~/.ssh/id_ed25519`.
  IP выдаёт DHCP; искать консоль по её полному MAC (`arp -a`), не по префиксу: в сети есть другой Pi
  с похожим MAC, его не трогать. Адрес и MAC — в локальных заметках, не в репозитории.
- Одна корневая ext4 на всю карту, `/data` — пока обычная папка на ней (владелец pi). Отдельный раздел и
  read-only корень — отдельная задача, автор отложил её на потом (2026-12-17). Код пишем так, чтобы он
  работал в обоих вариантах.
- Стоят и включены `oses-usb-hub-check.service` и `oses-usb-hub-watch.service` (см. `system/`).
- С 17.12 стоит система OSES 0.1.4 (`/data/system/current`, previous 0.1.3), включены `oses-statusd` и
  `oses-supervisor`; tty1 занят супервизором (getty@tty1 не запущен, пока он работает). `/etc/modules-load.d/oses.conf`
  грузит i2c-dev (без него `/dev/i2c-1` при загрузке нет и датчик заряда не найти).
- DS3231 работает (`dtoverlay=i2c-rtc,ds3231`), часовой пояс Asia/Novosibirsk, NetworkManager есть.
- Стоит gcc, make, build-essential и dev-пакеты DRM/GLES (поставлены для сборки raylib, при этом Mesa
  обновилась 26.2.2 → 26.2.8); нет cmake, jq, i2c-tools; .NET не установлен.
- Порт Stardew Valley стоит в `/data/games/stardew-valley/` (`game.json`, `current`, `versions/`).
- Геймпад: GP2040-CE в режиме PS3 (USB 054c:0268, драйвер hid-sony). evdev: ✕ BTN_SOUTH, ○ BTN_EAST,
  □ BTN_WEST, △ BTN_NORTH, L1/R1 BTN_TL/TR, L2/R2 BTN_TL2/TR2 (+ ABS_Z/RZ 0..255), BTN_SELECT, BTN_START,
  BTN_THUMBL/R, крестовина BTN_DPAD_UP/DOWN/LEFT/RIGHT, стики 0..255 (центр 128). Start — правая малая
  кнопка корпуса, Select — левая. R2 дребезжит (аппаратная беда).
- raylib 6.0 DRM (по исходникам `rcore_drm.c`): △ приходит как RightFaceLeft, □ как RightFaceUp — поменять
  местами; оси по возрастанию ABS-кода: 0 LX, 1 LY, 2 L2, 3 правый X, 4 правый Y, 5 R2; «Motion Sensors» пада —
  отдельный геймпад, пад выбирать по имени; `SetGamepadMappings` на DRM ничего не делает; горячего подключения
  нет (устройства ищутся один раз в `InitWindow`). Тач приходит и как касания, и как мышь.
- Тач: USB 1a86:e5e3, работает как evdev multitouch.
- **Ограничения при работе на консоли:** не читать USB-устройства в обход ядра (pyusb, libusb) — хаб от этого
  виснет. Не грабить (EVIOCGRAB) геймпад. Экран (DRM master) — только у одного процесса за раз.
  Ничего не трогать в `/boot/firmware/` и не перезагружать консоль без согласования с оркестратором.

## Раскладка `/data`

```
/data/
  system/
    versions/<версия>/        пакет системы: bin/, shell/, share/, system.json (см. ниже)
    current -> versions/<v>   атомарная замена: ln -sfn tmp && mv -T
    previous -> versions/<v>  что было до последнего обновления (для отката)
    pending                   файл-маркер: обновление установлено, но ещё не подтверждено
  games/<id>/
    game.json                 манифест текущей версии (копия из пакета)
    versions/<версия>/
    current, previous, pending  как у системы
  saves/<id>/
  config/
    system.json               настройки системы (см. ниже), пишется атомарно
    gamecontrollerdb.txt      раскладка геймпада в формате SDL (для SDL-игр, например Stardew; raylib DRM её не читает)
/run/oses/                    tmpfs, создаёт systemd (RuntimeDirectory), владелец pi
  status.sock                 сокет демона статуса
  launch                      id игры, которую выбрала оболочка
  game.pid                    PID запущенной игры (пишет супервизор)
  last-exit                   итог последнего запуска игры (пишет супервизор)
  home                        флаг «домой»: PID игры, которой демон послал SIGTERM (пишет демон, убирает супервизор)
  screenshot-request          для разработки: оболочка сохраняет кадр в путь из файла (пусто — screen.png) и удаляет файл
```

Все записи в `/data` — атомарно: временный файл в той же папке → fsync → rename → fsync папки.
Переменная `OSES_DATA_DIR` (по умолчанию `/data`) и `OSES_RUN_DIR` (по умолчанию `/run/oses`) переопределяют
корни — для тестов и для ПК.

## `game.json`

```json
{ "id": "stardew-valley", "name": "Stardew Valley", "version": "1.6.15-oses.0.3.1",
  "exec": "run.sh", "icon": "icon.png", "updateUrl": null }
```

- `id`: `[a-z0-9-]+`. `exec` и `icon` — пути относительно `current/`. `icon` необязателен (PNG, лучше 64×64 или 128×128).
- `updateUrl`: адрес `manifest.json` для OTA или `null` (Stardew — `null`, пакет собран из копии автора).

## Пакет системы (`/data/system/versions/<v>/`)

```
bin/oses-supervisor     C, aarch64
bin/oses-statusd        C, aarch64
shell/Oses.Shell        .NET self-contained linux-arm64 (+ libraylib.so рядом)
share/fonts/            шрифты оболочки и OFL.txt
share/gamecontrollerdb.txt  раскладка SDL по умолчанию (строка PS3 для 054c:0268, как во встроенной базе SDL 2.32)
share/raylib-BUILD-INFO.txt откуда libraylib.so (raylib 6.0 с заплаткой EGL)
system/, scripts/install-system.sh  юниты, sudoers, скрипты и установщик
version                 строка версии
```

systemd-юниты, sudoers и откат лежат в репозитории в `system/` и ставятся скриптом установки
(`scripts/install-system.sh`), они ссылаются на `/data/system/current/bin/...`. **OTA их не обновляет**:
меняется только `/data/system/current`. Изменения юнитов и sudoers пока доходят до консоли только через
`deploy-system.sh` [открыто].

## `/data/config/system.json`

```json
{ "updateUrl": "https://github.com/<owner>/oses/releases/latest/download/manifest.json",
  "language": "ru", "volume": 80 }
```

Неизвестные поля сохранять как есть. Нет файла — значения по умолчанию.

## Демон статуса `oses-statusd` (C)

Причина выбора C: демон висит в памяти, пока идёт игра, а у Stardew память уже на пределе. Цель — RSS < 2 МБ.

- systemd-служба от пользователя `pi`, `RuntimeDirectory=oses`.
- Сокет `$OSES_RUN_DIR/status.sock` (SOCK_STREAM). Протокол — строки. Клиент шлёт `status\n`, демон
  отвечает одной строкой JSON и `\n`; соединение можно держать и спрашивать снова. Неизвестная
  команда → `{"error":"unknown command"}`.
  ```json
  {"time":"2026-12-17T17:53:00+07:00","tz":"Asia/Novosibirsk",
   "wifi":{"state":"connected","ssid":"home","signal":72},
   "battery":null}
  ```
  `wifi.state`: `connected` | `disconnected` | `unavailable`; `ssid`/`signal` — `null`, если не подключено.
  `battery`: `null`, если нет датчика, иначе `{"percent":83,"charging":null}`.
- Wi-Fi опрашивается раз в 10 с, дёшево (без сканирования эфира): только ядро — sysfs (operstate, rfkill),
  `SIOCGIWMODE`/`SIOCGIWESSID` и `/proc/net/wireless`; `signal` в процентах по формуле NetworkManager (совпадает с `nmcli`).
  Смотрятся все Wi-Fi-интерфейсы, берётся первый подключённый в режиме клиента (второй адаптер или точка доступа
  не прячут wlan0).
- Заряд: при старте пробует MAX17048 на `/dev/i2c-1`, адрес 0x36 (регистр SOC 0x04 — старший байт = %).
  Нет ответа — `battery: null` до перезапуска. При < 3 % дважды подряд — `systemctl poweroff` (через sudo).
- **«Домой»**: демон читает все геймпады (`/dev/input/event*` с BTN_START и BTN_SELECT, без EVIOCGRAB,
  с переподключением — устройства пропадают при сбросе хаба). Start+Select удержаны 1,5 с одновременно,
  и `$OSES_RUN_DIR/game.pid` указывает на живой процесс → записать `$OSES_RUN_DIR/home` (PID игры) и послать
  SIGTERM процессу (группе процессов) игры.
  Добивание через 5 с делает супервизор, не демон.

## Супервизор `oses-supervisor` (C)

- systemd-служба от `pi`, `After=oses-usb-hub-check.service oses-statusd.service getty@tty1.service`,
  `Restart=always`, `SuccessExitStatus=10`. Без `systemd-user-sessions.service`: она ждёт NetworkManager, меню
  появлялось на 17 с позже.
- tty1 принадлежит супервизору (`Conflicts=getty@tty1`, `TTYPath=/dev/tty1`, `StandardInput=tty-force`): он чистит
  экран и ставит VT в KD_GRAPHICS. Иначе между оболочкой и игрой ~3 с видно приглашение входа (проверено 17.12 по
  `/dev/fb0`: Stardew открывает DRM через 2,9 с после выхода оболочки). Дети получают stdin `/dev/null`.
  `ExecStopPost=oses-supervisor-post`: при `EXIT_STATUS=10` перезапускает демон; при настоящей остановке
  (`systemctl stop`, `disable --now` — в очереди задание `stop`) запускает getty@tty1. При рестарте, выходе 10 и
  падении getty не трогает (проверено на systemd 257). raylib DRM сам по себе tty не нужен.
- Цикл:
  1. Запустить оболочку `/data/system/current/shell/Oses.Shell` и ждать.
  2. Оболочка вышла с кодом 0 и `launch` есть → прочитать id, удалить `launch`, найти
     `/data/games/<id>/current/game.json` (нет — корневой `game.json`), взять `exec`, запустить `/data/games/<id>/current/<exec>` в новой группе
     процессов (setsid). Окружение: `OSES_SAVE_DIR=/data/saves/<id>` (создать), `OSES_STATUS_SOCKET`,
     `OSES_GAME_ID`, `OSES_DATA_DIR`. Рабочая папка — `current/`. Записать `game.pid`.
  3. Игра завершилась → убрать `game.pid`, записать `last-exit`:
     `{"id":"…","version":"…","code":0,"signal":null,"seconds":123.4,"home":false}` (`signal` — номер сигнала;
     `home: true` — выход по «домой» или по остановке службы; не удалось запустить — `code: 127` и поле `"error"`).
     Если игре был послан SIGTERM
     (демон «домой» — супервизор видит это по флагу `home` от демона или по коду 143/сигналу) и она жива через 5 с —
     SIGKILL группе. Супервизор сам тоже ловит SIGTERM (остановка службы): гасит игру так же, потом оболочку.
  4. Снова оболочка.
- Код выхода оболочки: 0 — см. п.2 (нет `launch` → сразу перезапуск оболочки, без паузы; 0,5 с, только если она прожила < 1 с); **10** — «перезапустить
  систему после OTA»: супервизор завершается с кодом 10, systemd перезапускает его (`Restart=always`), а
  `ExecStopPost` при `EXIT_STATUS=10` перезапускает и демон; **11** — выключение уже запрошено оболочкой, ничего не делать. Другие коды/падение —
  перезапуск оболочки с паузой (1, 2, 5, 10 с…).
- Откат: если у пакета (система или игра) есть `pending` (содержимое не важно) и
  - оболочка падает 3 раза подряд в первые 20 с → супервизор меняет `current` на `previous`, удаляет `pending`,
    пишет `/data/system/rollback.log` и перезапускает;
  - игра выходит не с 0 и не по «домой» в первые 20 с → то же для игры.
  Подтверждение: оболочка проработала 20 с / игра проработала 60 с или вышла с 0 → удалить `pending`.
- Если сам супервизор не стартует (битый пакет системы) — `OnFailure=oses-rollback.service` (sh-скрипт в
  `system/`) откатывает `/data/system/current` на `previous`. Срабатывает только когда systemd исчерпал
  перезапуски (`RestartMode=direct`, 5 за 60 с), и только при `pending`; без `pending` — через 30 с снова
  запускает службы.

## `Oses.Sdk` (C#, необязательная библиотека для игр)

Есть: `OsesEnvironment` (папка сохранений), `ShutdownSignal` (SIGTERM). Добавить:
- `OsesStatusClient`: подключается к `OSES_STATUS_SOCKET`, `GetStatus()` → `OsesStatus` (время, Wi-Fi, заряд),
  таймаут 200 мс. Без сокета (ПК) — локальное время, `wifi.state = unavailable`, `battery = null`.
- `OsesPaths`: `DataDir`, `RunDir`, `ConfigDir`, `GamepadMappingsPath` (`/data/config/gamecontrollerdb.txt`
  или null, если файла нет).
- Без зависимостей кроме BCL, AOT- и trim-совместимо (System.Text.Json только через source generator).

## Оболочка `Oses.Shell` (C# + Raylib-cs 8.1.0)

- Экран 800×480. Внутреннее разрешение для текста — родное 800×480 (лаунчеру с кириллицей так читаемей,
  чем 400×240×2); 60 fps, но в простое не перерисовывать без нужды (экономия батареи — `WaitTime`/событийно).
- Шрифт с кириллицей (лицензия OFL или похожая, лицензия кладётся рядом в `share/`).
- Управление: геймпад (крестовина/левый стик — выбор, ✕ — ОК, ○ — назад, Start — меню), тач, на ПК — клавиатура.
  Свой слой раскладки: учесть, что raylib DRM для hid-sony путает △ и □.
- Экраны:
  1. **Главный**: сверху статус-строка (время, Wi-Fi, заряд если есть), список/сетка игр из
     `/data/games/*/game.json` (иконка, название, версия; есть обновление — значок). Запуск игры: записать
     `launch` атомарно, выйти с кодом 0.
  2. **Настройки**: Wi-Fi (список сетей, подключение с экранной клавиатурой, забыть сеть; через `nmcli`),
     часовой пояс (список, `timedatectl set-timezone`), время и дата вручную (`timedatectl set-time`, только
     если NTP недоступен), громкость (`amixer`/`wpctl` — что есть на консоли), о системе (версии, IP, свободное
     место), **«Выключить»** (`sudo systemctl poweroff`, затем код 11). Привилегированные команды — через
     `sudo -n` по списку в `system/sudoers.d/oses`.
  3. **Обновления**: проверить систему и игры, скачать с прогрессом, установить; результат и ошибки по-русски.
- После `last-exit` с ошибкой показать короткое сообщение («Игра завершилась с ошибкой, код N»). `"home": true` —
  всегда нормальный выход; поле `"error"` — всегда ошибка; неизвестные поля игнорируются.
- Wi-Fi с паролем: пароль не попадает в командную строку. `nmcli connection add … wifi-sec.key-mgmt wpa-psk
  connection.autoconnect no` без ключа, затем `nmcli connection up uuid … ifname <устройство из скана>
  passwd-file <файл 0600 в /run/oses, удаляется сразу>`, после успеха `autoconnect yes`, при ошибке профиль
  удаляется. NM сохраняет ключ в профиле (флаги 0). Проверено 17.12 на виртуальных радио mac80211_hwsim.
- Предупреждения raylib в журнал — только с `--verbose`.
- Старт быстрый: цель — меню на экране < 3 с после запуска процесса на Pi.

## OTA

- `manifest.json` по `updateUrl`:
  ```json
  { "id": "oses-system", "version": "0.2.0", "url": "https://…/oses-system-0.2.0-linux-arm64.tar.gz",
    "sha256": "…", "size": 12345678, "minSystem": null, "notes": "…" }
  ```
  `url` может быть относительным (от адреса манифеста). Версии сравниваются как SemVer.
- Установка: скачать во временный файл в `/data/…/versions/` (не в `/tmp` — там маленький tmpfs), проверить
  размер и sha256, распаковать в `versions/<v>.partial`, fsync, rename в `versions/<v>`, `previous` → старый
  `current`, `current` → новый, создать `pending`. Для игры — ещё обновить `game.json`. Хранить текущую и
  предыдущую версию, остальные удалять.
- Подтверждение и откат — супервизор (см. выше).
- Логика OTA — в отдельной библиотеке `Oses.Update` без Raylib, с тестами (`tests/`), чтобы проверять на ПК.
  Тесты, которым нужны симлинки, гонять на Linux (консоль или WSL/Docker).

## Сборка и выпуск

- Разработка: `scripts/build-system.sh <v> pi@<ip>` (Git Bash) — публикует оболочку с Windows
  (`dotnet publish -r linux-arm64 --self-contained -p:PublishTrimmed=true -p:PublishReadyToRun=true`), C-части собирает
  и пакет упаковывает на консоли (права unix, владелец root); результат — `out/oses-system-<v>-linux-arm64.tar.gz`
  и `out/manifest.json` (url относительный). `scripts/deploy-system.sh pi@<ip> <tar.gz> [--start]` ставит его как
  OTA (versions/current/previous/pending) и запускает `install-system.sh` из пакета.
- `libraylib.so`: raylib 6.0, `PLATFORM_DRM`, GLES2 — собирается на консоли скриптом `scripts/build-raylib.sh`
  (ставит нужные `-dev` пакеты), готовая библиотека хранится в `.cache/` на ПК и кладётся в пакет.
- Раскладка пакета живёт в `scripts/pack-system.sh`, рецепт raylib — в `scripts/raylib-build-local.sh`; оба зовут и
  `build-system.sh`/`build-raylib.sh` (консоль), и workflow.
- Релиз: GitHub Actions (`.github/workflows/release.yml`, тег `v*`) — раннер `ubuntu-24.04-arm` (glibc 2.39 <= 2.41 консоли),
  NativeAOT, публикация в GitHub Releases; теги с `-` — prerelease, не попадают в `releases/latest`. Репозиторий на
  GitHub ещё не создан — workflow только пишется, не запускается.
