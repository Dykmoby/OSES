# OSES

Система для портативной консоли OSES (Raspberry Pi Zero 2 W): оболочка, демон статуса, супервизор и SDK для игр.
Общий контекст проекта — в `../CLAUDE.md`, контракты между частями — в `docs/stage2-spec.md`.

## Состав

| Путь | Что это | Статус |
|---|---|---|
| `src/Oses.Shell` | Оболочка на Raylib-cs: список игр, настройки (Wi-Fi, часовой пояс, время, о системе, выключение), обновления | работает на консоли |
| `src/Oses.Update` | OTA без Raylib: проверка манифеста, загрузка, sha256, распаковка, переключение `current`/`previous`/`pending` | работает, есть тесты |
| `src/Oses.Sdk` | Необязательная библиотека для игр на C#: папка сохранений, SIGTERM, клиент демона статуса, пути | есть, есть тесты |
| `native/statusd` | Демон статуса на C: время, Wi-Fi, заряд (MAX17048, если есть), комбинация «домой» (Start+Select 1,5 с) | работает на консоли, RSS ~1,4 МБ |
| `native/supervisor` | Супервизор на C: «оболочка → игра → оболочка», откат после неудачного обновления, владеет tty1 | работает на консоли, RSS ~1,3 МБ |
| `native/tests` | Тесты C-частей (`make test` на консоли), виртуальный геймпад `uinput-pad` и `pad-fifo.sh` | 18 из 18 проходят |
| `system/` | Юниты systemd, sudoers, `oses-rollback`, `oses-supervisor-post`, раскладка SDL по умолчанию | стоят на консоли |
| `system/oses-usb-hub-check`, `-watch` | Сброс внутреннего USB-хаба, если тач или геймпад не определились или пропали | стоят на консоли |
| `system/oses-wifi-ht-fix` | При загрузке заставляет драйвер Wi-Fi объявить 802.11n. Без этого ядро 6.18 рвёт связь каждые ~61 с (см. комментарий в скрипте) | стоит на консоли |
| `scripts/` | Сборка raylib, пакета системы, установка на консоль, запуск оболочки на ПК | есть |
| `.github/workflows/release.yml` | Выпуск в GitHub Releases по тегу `v*` | написан, ещё не запускался |

На консоли сейчас стоит 0.1.4. От включения до меню ~31 с после старта ядра (оболочка запускается через 24 с,
первый кадр ещё через 6,5 с). Выход из игры в меню по «домой» — ~4 с.

## Сборка и установка

Нужны .NET 10 SDK на ПК, Git Bash и доступ к консоли по ssh (`ssh pi@<ip>`, IP искать по MAC в `arp -a`).

```sh
scripts/build-raylib.sh pi@<ip>              # один раз: libraylib.so (DRM) в .cache/
scripts/build-system.sh 0.1.5 pi@<ip>        # out/oses-system-0.1.5-linux-arm64.tar.gz и out/manifest.json
scripts/deploy-system.sh pi@<ip> out/oses-system-0.1.5-linux-arm64.tar.gz --start
```

`build-system.sh` публикует оболочку на ПК, а C-части собирает и пакет упаковывает на консоли (там gcc).
`deploy-system.sh` ставит пакет так же, как OTA (`/data/system/versions/<v>`, `current`, `previous`, `pending`),
и запускает из пакета `install-system.sh`: юниты, sudoers, i2c-dev. Без `--start` новая версия заработает после
перезагрузки.

OTA меняет только `/data/system/current`. Если поменялись юниты или sudoers, нужен `deploy-system.sh`.

## Проверка на консоли

- Снимок экрана оболочки без перезапуска: `echo > /run/oses/screenshot-request`, через полсекунды появится
  `/run/oses/screen.png` (или впишите в файл свой путь).
- Виртуальный геймпад: `sh native/tests/pad-fifo.sh start`, потом `pad-fifo.sh press cross`, `press dpdown`,
  «домой» — `down start`, `down select`, пауза 1,8 с, `up select`, `up start`. Оболочка сама перезапускается, когда
  появляется новое устройство ввода. Настоящий геймпад не трогать в обход ядра (pyusb, libusb, EVIOCGRAB).
- OTA с ПК: положить пакет и `manifest.json` в папку, `python -m http.server 8765 --bind <IP ПК>`, в
  `/data/config/system.json` указать `"updateUrl": "http://<IP ПК>:8765/manifest.json"`, в оболочке △ → систему → ✕.
- Журнал: `journalctl -u oses-supervisor -u oses-statusd`. Откаты пишутся в `/data/system/rollback.log`.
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
