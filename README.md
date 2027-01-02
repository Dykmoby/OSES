# OSES

Система для портативной консоли OSES (Raspberry Pi Zero 2 W): оболочка, демон статуса, супервизор и SDK для игр.
Общий контекст проекта — в `../CLAUDE.md`, контракты между частями — в `docs/stage2-spec.md`.

## Состав

| Путь | Что это | Статус |
|---|---|---|
| `src/Oses.Shell` | Оболочка на Raylib-cs: игры-картриджи и приложения, «Файлы» (`/data/files` и USB-флешки, просмотр картинок, просмотр и правка текста, музыка), настройки (Wi-Fi, Bluetooth для геймпадов, часовой пояс, время, цвет меню, заставка, кнопки, копии сохранений, о системе, выключение), обновления. Иконки рисует `tools/UiAtlas/build.mjs`, звуки синтезирует `tools/Sounds/build.py` | работает на консоли |
| `src/Oses.Update` | OTA без Raylib: проверка манифеста, загрузка, sha256, распаковка, переключение `current`/`previous`/`pending`; копии сохранений (`SaveBackups`) | работает, есть тесты |
| `src/Oses.Sdk` | Необязательная библиотека для игр на C#: папка сохранений, SIGTERM, клиент демона статуса, пути | есть, есть тесты |
| `native/statusd` | Демон статуса на C: время, Wi-Fi, заряд (MAX17048, если есть), комбинация «домой» (Start+Select 1,5 с) | работает на консоли, RSS ~1,4 МБ |
| `native/supervisor` | Супервизор на C: «оболочка → игра → оболочка», откат после неудачного обновления, владеет tty1 | работает на консоли, RSS ~1,3 МБ |
| `native/idle` | Заставка и сон на C: 5 заставок через минуту без нажатий, через 10 минут гаснет экран; работает над оболочкой и играми | работает на консоли, RSS ~3,2 МБ |
| `native/tests` | Тесты C-частей и `oses-system-apply` (`make test` на консоли, `make test-nohw` в CI), виртуальный геймпад `uinput-pad` и `pad-fifo.sh` | проходят |
| `system/` | Юниты systemd, sudoers, `oses-rollback`, `oses-supervisor-post`, раскладка SDL по умолчанию | стоят на консоли |
| `system/oses-system-apply` | Ставит юниты, помощники, sudoers, modules-load и sysctl из версии `current` (при загрузке, после OTA и отката), проверяет sudoers через `visudo` | стоит на консоли |
| `system/oses-usb-hub-check`, `-watch` | Сброс внутреннего USB-хаба, если тач или геймпад не определились или пропали | стоят на консоли |
| `system/oses-bluetooth` | Включает и выключает Bluetooth (по умолчанию выключен, чип без питания) | стоит на консоли |
| `system/oses-usb` | Подключает USB-флешки (FAT32, exFAT, NTFS) для «Файлов» | стоит на консоли |
| `system/oses-persist` | Сети Wi-Fi, сопряжённые геймпады и часовой пояс хранит в `/data/persist`: корень только для чтения | стоит на консоли |
| `system/oses-root` | Переключает корень: только чтение или запись | стоит на консоли |
| `system/oses-wifi-ht-fix` | При загрузке заставляет драйвер Wi-Fi объявить 802.11n. Без этого ядро 6.18 рвёт связь каждые ~61 с (см. комментарий в скрипте) | стоит на консоли |
| `scripts/` | Сборка raylib, пакета системы, установка на консоль, запуск оболочки на ПК | есть |
| `.github/workflows/release.yml` | Выпуск в GitHub Releases по тегу `v*` | работает |

От включения до меню ~25 с после старта ядра (оболочка запускается через 18 с,
первый кадр ещё через 7 с). Выход из игры в меню по «домой» — ~4 с.

## Сборка и установка

Нужны .NET 10 SDK на ПК, Git Bash и доступ к консоли по ssh (`ssh pi@<ip>`, IP искать по MAC в `arp -a`).

```sh
scripts/build-raylib.sh pi@<ip>              # один раз: libraylib.so (DRM) в .cache/
scripts/build-system.sh 0.1.5 pi@<ip>        # out/oses-system-0.1.5-linux-arm64.tar.gz и out/manifest.json
scripts/deploy-system.sh pi@<ip> out/oses-system-0.1.5-linux-arm64.tar.gz --start
```

`build-system.sh` публикует оболочку на ПК, а C-части собирает и пакет упаковывает на консоли (там gcc).
`deploy-system.sh` ставит пакет так же, как OTA (`/data/system/versions/<v>`, `current`, `previous`, `pending`),
и запускает из пакета `install-system.sh`, то есть `oses-system-apply`: юниты, помощники, sudoers, i2c-dev. Без
`--start` новая версия заработает после перезагрузки.

Юниты, помощники и sudoers доходят до консоли и через OTA: `oses-system-apply.service` ставит их из версии `current`
при загрузке и при каждом перезапуске супервизора и демона (после обновления и после отката). Подробно — в
`docs/stage2-spec.md`, раздел «Системные файлы».

Память консоли (512 МБ на всё):
- `vm.min_free_kbytes=4096` ставится вместе с системой (`system/sysctl.d/99-oses-memory.conf`). С 16384 из Raspberry Pi OS ядро
  держит пустыми 60–75 МиБ CMA;
- `gpu_mem=16` в секции `[all]` файла `/boot/firmware/config.txt` нужно вписать руками: пакет системы этот файл не меняет.
  Системе достаётся 463 МиБ вместо 415, а камера и видеокодек прошивки не работают.

Система на карте только для чтения, пишется один раздел `/data`, поэтому питание можно обрывать в любой момент. Пакет или
правка в `/etc` сохранятся, только если сначала выполнить `sudo oses-root rw` и перезагрузиться, а в конце —
`sudo oses-root ro` и снова перезагрузиться. Новую карту размечает `scripts/sd/convert-card.sh`. Подробно —
`docs/stage2-spec.md`, раздел «Карта памяти».

## Проверка на консоли

- Снимок экрана оболочки без перезапуска: `echo > /run/oses/screenshot-request`, через полсекунды появится
  `/run/oses/screen.png` (или впишите в файл свой путь).
- Виртуальный геймпад: `sh native/tests/pad-fifo.sh start`, потом `pad-fifo.sh press cross`, `press dpdown`,
  «домой» — `down start`, `down select`, пауза 1,8 с, `up select`, `up start`. Оболочка сама перезапускается, когда
  появляется новое устройство ввода. Настоящий геймпад не трогать в обход ядра (pyusb, libusb, EVIOCGRAB).
- OTA с ПК: положить пакет и `manifest.json` в папку, `python -m http.server 8765 --bind <IP ПК>`, в
  `/data/config/system.json` указать `"updateUrl": "http://<IP ПК>:8765/manifest.json"`, в оболочке △ → систему → ✕.
  Без `updateUrl` система обновляется из GitHub Releases этого репозитория.
- Журнал: `journalctl -u oses-supervisor -u oses-statusd -u oses-system-apply` (в ОЗУ, только с последнего включения). Откаты пишутся в
  `/data/system/rollback.log`, установка системных файлов — в `/data/system/apply.log`.
- Если остановить супервизор (`sudo systemctl stop oses-supervisor`), на tty1 вернётся приглашение входа.

На ПК оболочка запускается в окне: `scripts/run-shell-pc.ps1`.

## Контракт с игрой

Игрой может быть любая программа под Linux. Супервизор:
- запускает `/data/games/<id>/current/<exec>` из `game.json`;
- передаёт переменные окружения `OSES_SAVE_DIR` (папка сохранений), `OSES_STATUS_SOCKET` (сокет демона),
  `OSES_GAME_ID`, `OSES_DATA_DIR`, `OSES_RUN_DIR`;
- на комбинацию «домой» шлёт игре SIGTERM и ждёт 5 с, потом SIGKILL;
- после выхода пишет `/run/oses/last-exit` (код, сигнал, время, `home`).

SDL-игры получают раскладку геймпада из `/data/config/gamecontrollerdb.txt`.
