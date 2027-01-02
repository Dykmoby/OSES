namespace Oses.Shell;

/// <summary>
/// Every text the user sees, in one place for review. Texts from libraries (update errors) come from
/// Oses.Update and are shown as is.
/// </summary>
internal static class S
{
    // ── Общее ──
    public const string Ok = "OK";
    public const string Cancel = "Отмена";
    public const string Back = "Назад";
    public const string Select = "Выбрать";
    public const string Yes = "Да";
    public const string No = "Нет";
    public const string Close = "Закрыть";
    public const string Error = "Ошибка";
    public const string Done = "Готово";
    public const string PleaseWait = "Подождите…";
    public const string Unknown = "неизвестно";

    // ── Ошибки системных команд ──
    public const string CmdTimeout = "команда не ответила вовремя";
    public const string CmdNotFound = "команда не найдена";
    public const string CmdNoPermission = "нет прав (sudo не разрешает эту команду)";

    // ── Главный экран ──
    public const string Play = "Играть";
    public const string Updates = "Обновления";
    public const string Settings = "Настройки";
    public const string Open = "Открыть";
    public const string Games = "Игры";
    public const string Apps = "Приложения";
    public const string NoGamesTitle = "Игр пока нет";
    public const string NoGamesText = "Игры ставятся в /data/games/<id>/ — у каждой свой game.json.";
    public const string UpdateBadge = "Обновление";
    public const string Version = "Версия";
    public const string Launching = "Запуск…";
    public static string LaunchFailed(string error) => $"Не удалось запустить: {error}";

    // ── Файлы ──
    public const string Files = "Файлы";
    public const string MyFiles = "Мои файлы";
    public const string FilesSystem = "Система";
    public const string FilesReadOnly = "только просмотр";
    public const string FilesReadOnlyNote = "Менять здесь ничего нельзя";
    public static string FilesFree(string size) => $"Свободно {size}";
    public static string FilesOf(string size) => $"из {size}";
    public const string FilesRest = "Остальное";
    public const string FilesEmpty = "Здесь пока ничего нет";
    public const string FilesFolder = "папка";
    public const string FilesActions = "Действия";
    public const string FilesMark = "Отметить";
    public const string FilesUnmark = "Снять";
    public const string FilesUnmarkAll = "Снять все";
    public const string FilesCopy = "Копировать";
    public const string FilesMove = "Переместить";
    public const string FilesRename = "Переименовать";
    public const string FilesDelete = "Удалить";
    public const string FilesProperties = "Свойства";
    public const string FilesNewFolder = "Новая папка";
    public const string FilesCreate = "Создать";
    public static string FilesCreateIn(string folder) => $"в папке «{folder}»";
    public const string FilesCreateFolder = "Папку";
    public const string FilesCreateText = "Текстовый файл";
    public const string FilesNewFile = "Новый файл";
    public const string FilesNewFileName = $"Имя. «.txt» добавится само, без имени будет «{FilesNote}»";
    public const string FilesNote = "Заметка";
    public const string FilesEdit = "Изменить";
    public const string FilesTooBigToEdit = "Больше 256 КБ, можно только читать";
    public const string FilesMarkAll = "Отметить всё";
    public const string FilesAbort = "Отменить";
    public const string FilesNewName = "Новое имя";
    public static string FilesNewNameKeeps(string extension) => $"Новое имя, «{extension}» останется в конце";
    public const string FilesFolderName = "Имя папки";

    public static string Plural(long n, string one, string few, string many) =>
        n % 100 is >= 11 and <= 14 ? many : (n % 10) switch { 1 => one, >= 2 and <= 4 => few, _ => many };
    public static string FilesCount(long n) => $"{n} {Plural(n, "файл", "файла", "файлов")}";
    public static string FoldersCount(long n) => $"{n} {Plural(n, "папка", "папки", "папок")}";
    /// <summary>«2 папки, 12 файлов», without what there is none of.</summary>
    public static string FilesInside(long folders, long files) =>
        folders > 0 && files > 0 ? $"{FoldersCount(folders)}, {FilesCount(files)}" : folders > 0 ? FoldersCount(folders) : files > 0 ? FilesCount(files) : "пусто";
    /// <summary>What an action is about, in the accusative: «3 файла», «1 папку».</summary>
    public static string FilesObject(long folders, long files) =>
        files == 0 ? $"{folders} {Plural(folders, "папку", "папки", "папок")}"
        : folders == 0 ? FilesCount(files)
        : $"{folders + files} {Plural(folders + files, "объект", "объекта", "объектов")}";

    public static string FilesMarked(int n, string? size) => $"Отмечено {n}" + (size != null ? $", всего {size}" : "");
    public static string FilesPasteTo(bool move, string what, string folder) => $"{(move ? FilesMove : FilesCopy)} {what} в «{folder}»";
    public static string FilesPasteWhere(bool move, string what) => $"{(move ? FilesMove : FilesCopy)} {what}: куда?";
    public static string FilesPasteElsewhere(bool move, string what) => $"{(move ? FilesMove : FilesCopy)} {what}: сюда нельзя";
    public static string FilesPasteHere(bool move) => move ? "Переместить сюда" : "Копировать сюда";
    public static string FilesPasteCancelled(bool move) => move ? "Перемещение отменено." : "Копирование отменено.";
    public const string FilesAlreadyHere = "Файлы и так здесь.";
    public static string FilesProgressTitle(bool move) => move ? "Перемещение" : "Копирование";
    public static string FilesProgressItem(int item, int items) => $"{item} из {items}";
    public static string FilesDone(bool move, string what) => $"{(move ? "Перемещено" : "Скопировано")}: {what}.";
    public static string FilesStopped(bool move, int done, int items) => $"{(move ? "Перемещено" : "Скопировано")} {done} из {items}.";
    public const string FilesNothingDone = "Ничего не изменилось: всё пропущено.";
    public const string FilesNoSpaceTitle = "Не хватает места";
    public static string FilesNoSpace(string needed, string free, bool onCard) =>
        $"Нужно {needed}, свободно {free}." + (onCard ? " Ещё 512 МБ на карте всегда остаются для сохранений игр." : "");
    public static string FilesLinksLeft(int n) => $"Не скопировано: {n} {Plural(n, "ссылка", "ссылки", "ссылок")}. На флешках ссылок не бывает.";

    public const string UsbStick = "Флешка";
    public const string UsbEject = "Извлечь";
    public const string UsbEjecting = "Извлечение…";
    public const string UsbBusy = "Флешка ещё занята. Попробуйте чуть позже.";
    public static string UsbEjected(string name) => name == UsbStick ? "Флешку можно вынимать." : $"Флешку «{name}» можно вынимать.";
    public static string UsbFound(string name) => name == UsbStick ? "Флешка подключена." : $"Флешка «{name}» подключена.";
    public static string UsbGone(string name) => name == UsbStick ? "Флешка отключена." : $"Флешка «{name}» отключена.";
    public const string UsbUnreadable = "не читается";
    public const string UsbPulledTitle = "Флешку вынули";
    public const string UsbPulled = "Действие не закончено. Что не успело перенестись, осталось на прежнем месте.";
    public const string UsbUnknown = "Консоль читает флешки в форматах FAT32, exFAT и NTFS, а эта в другом. Её можно отформатировать на компьютере, но всё, что на ней есть, сотрётся.";
    public const string UsbBad = "Флешка повреждена. Проверьте её на компьютере: там могут предложить исправить ошибки.";

    public const string FileExists = "Такой файл уже есть";
    public const string FolderExists = "Такая папка уже есть";
    public const string FilesThereNow = "В папке сейчас";
    public static string FilesComing(bool move) => move ? "Переносится" : "Копируется";
    public static string FilesSameForRest(bool folders) => folders ? "Так же для остальных папок" : "Так же для остальных файлов";
    public const string FilesSkip = "Пропустить";
    public const string FilesReplace = "Заменить";
    public const string FilesMerge = "Объединить";
    public const string FilesKeepBoth = "Оставить оба";
    public const string FilesKeepBothFolders = "Оставить обе";
    public const string FilesInterrupt = "Прервать";
    public const string FilesForAll = "Для всех";

    public static string FilesDeleteTitle(string what) => $"Удалить {what}?";
    public static string FilesAndMore(string names, int more) => $"{names} и ещё {more}";
    public static string FilesDeleteInside(string inside, string size) => $"Вместе со всем, что внутри: {inside}, {size}.";
    public const string FilesDeleteForever = "Вернуть потом будет нельзя.";
    public const string FilesDeleting = "Удаление…";
    public static string FilesDeleted(string what) => $"Удалено: {what}.";

    public const string PropType = "Тип";
    public const string PropSize = "Размер";
    public const string PropPixels = "Размеры";
    public const string PropInside = "Внутри";
    public const string PropChanged = "Изменён";
    public const string PropWhere = "Где";
    public const string TypeImage = "картинка";
    public const string TypeMusic = "музыка";
    public const string TypeText = "текст";
    public const string TypeArchive = "архив";
    public const string TypeFile = "файл";
    public const string TypeLink = "ссылка";

    public const string ViewFull = "Во весь экран";
    public const string ViewTurn = "Листать";
    public const string ViewScroll = "Прокрутка";
    public const string ViewPage = "Страница";
    public const string ViewCut = "Дальше файл не показан: он больше 256 КБ. Такой можно только читать.";
    public const string ViewEmpty = "Файл пустой";
    public static string ViewNumber(int i, int count) => $"{i} из {count}";
    public const string Music = "Музыка";
    public const string MusicPause = "Пауза";
    public const string MusicPlay = "Играть";
    public const string MusicSeek = "Перемотка, громкость";
    public const string MusicFailed = "Этот файл сыграть не получилось: он испорчен или такой формат консоль не знает";
    /// <summary>«4:05», «1:02:33».</summary>
    public static string Duration(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Floor(seconds));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }
    public const string ViewFailed = "Эту картинку открыть не получилось";
    public const string ViewTooBig = "Картинка слишком большая: для неё не хватит памяти";

    public const string EditSave = "Сохранить";
    public const string EditToText = "К тексту";
    public const string EditType = "Печатать";
    public const string EditUndo = "Отменить";
    public const string EditMoreSymbols = "Ещё знаки";
    public const string EditEmpty = "Файл пустой, можно печатать";
    public const string EditUnsaved = "не сохранено";
    public const string EditSaved = "сохранено";
    public const string EditSaving = "Сохранение…";
    public const string EditAskTitle = "Сохранить правки?";
    public static string EditAsk(string name) => $"Иначе «{name}» останется прежним.";
    public const string EditReturn = "Вернуться";
    public const string EditDiscard = "Не сохранять";
    public const string EditFailedTitle = "Не сохранилось";
    public const string EditPulled = "Флешку вынули, но текст цел. Вставьте её и сохраните ещё раз или положите файл в «Мои файлы».";
    public const string EditNoSpaceUsb = "На флешке не хватает места. Освободите его или положите файл в «Мои файлы».";
    public const string EditNoSpaceCard = "На карте не хватает места. Текст цел, но без сохранения он пропадёт при выключении.";
    public const string EditToMyFiles = "В «Мои файлы»";
    public const string EditFullTitle = "Больше не поместится";
    public const string EditFull = "Здесь можно править файлы до 256 КБ.";
    public const string EditNoLetterTitle = "Этот знак не записать";
    public const string EditNoLetter = "Файл в старой кодировке, в ней такого знака нет.";

    /// <summary>A text of Oses.Update as a sentence.</summary>
    public static string Sentence(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..] + (s[^1] is '.' or '!' or '?' ? "" : ".");

    // ── Итог прошлого запуска (last-exit) ──
    public const string GameFailedTitle = "Игра завершилась с ошибкой";
    public const string AppFailedTitle = "Приложение завершилось с ошибкой";
    public static string GameFailedCode(string name, int code, bool app = false) => $"«{name}» завершил{(app ? "ось" : "ась")} с кодом {code}.";
    public static string GameFailedSignal(string name, int signal, string? signalName, bool app = false) =>
        signal == 9
            ? $"«{name}» {(app ? "было остановлено" : "была остановлена")} принудительно ({signalName ?? "SIGKILL"}): не закрыл{(app ? "ось" : "ась")} вовремя или не хватило памяти."
            : $"«{name}» аварийно остановлен{(app ? "о" : "а")} сигналом {signal}{(signalName != null ? $" ({signalName})" : "")}.";
    public static string GameFailedAfter(double seconds, bool app = false) =>
        $"Проработал{(app ? "о" : "а")} " + (seconds < 60 ? $"{seconds:0} с." : $"{seconds / 60:0} мин.");

    // ── Статус-строка ──
    public const string WifiOff = "нет сети";
    public const string WifiUnavailable = "Wi-Fi недоступен";
    public static readonly string[] WeekdaysShort = ["вс", "пн", "вт", "ср", "чт", "пт", "сб"];
    public static readonly string[] MonthsShort =
        ["янв", "фев", "мар", "апр", "мая", "июн", "июл", "авг", "сен", "окт", "ноя", "дек"];

    // ── Настройки ──
    public const string Wifi = "Wi-Fi";
    public const string Bluetooth = "Bluetooth";
    public const string TimeZone = "Часовой пояс";
    public const string DateTime = "Дата и время";
    public const string Volume = "Громкость";
    public const string About = "О системе";
    public const string PowerOff = "Выключить";
    public const string Gamepad = "Кнопки геймпада";
    public const string Screensaver = "Заставка";
    public const string Palette = "Цвет меню";

    public const string Saves = "Сохранения";

    // ── Сохранения ──
    public static string SavesIntro(string game) => $"{game}. Копия делается сама после каждой игры.";
    public const string SavesNone = "Копий пока нет. Первая появится, когда в игре будет что сохранить.";
    public const string SavesCurrent = "как сейчас";
    public const string SavesRestore = "Вернуть";
    public const string SavesCopyNow = "Сделать копию";
    public static string SavesRestoreTitle(string date) => $"Вернуть сохранения за {date}?";
    public const string SavesRestoreText =
        "Всё, что сыграно позже, из игры пропадёт. Нынешние сохранения останутся в этом списке, к ним можно будет вернуться.";
    public const string SavesCopying = "Копирование…";
    public const string SavesRestoring = "Возвращаю сохранения…";
    public const string SavesCopied = "Копия сделана.";
    public const string SavesNothingNew = "Новая копия не нужна: сохранения не менялись.";
    public const string SavesNothing = "Копировать нечего: в игре ещё нет сохранений.";
    public const string SavesAlreadyCurrent = "Эти сохранения и так сейчас в игре.";
    public static string SavesRestored(string date) => $"Вернул сохранения за {date}.";
    public static string SavesFailed(string error) => $"Не получилось: {error}.";
    public static string SavesAutoFailed(string error) => $"Копия сохранений не сделана: {error}.";

    // ── Цвет меню ──
    public static string PaletteName(string id) => id switch
    {
        "lemon" => "Лимон",
        "mandarin" => "Мандарин",
        "watermelon" => "Арбуз",
        "sakura" => "Сакура",
        "grape" => "Виноград",
        "ocean" => "Океан",
        "mint" => "Мята",
        "retro" => "Ретро",
        "night" => "Ночь",
        _ => id,
    };

    // ── Заставка ──
    public const string SaverIntro = "Включается через минуту без нажатий, через 10 минут консоль засыпает.";
    public const string SaverPreview = "Посмотреть";
    public const string SaverPreviewPc = "Заставки рисует oses-idle, на ПК их нет.";
    public static string SaverName(string id) => id switch
    {
        "stars" => "Звёзды",
        "logo" => "Логотип OSES",
        "clock" => "Часы",
        "rain" => "Матрица",
        "lava" => "Лава-лампа",
        _ => "Случайная каждый раз",
    };
    /// <summary>For the value column of the settings list.</summary>
    public static string SaverNameShort(string id) => id == "random" ? "случайная" : SaverName(id);

    // ── Кнопки геймпада ──
    public const string GamepadIntro = "Слева — кнопка, которую ждёт игра, справа — какую нажимать.";
    public const string GamepadAssign = "Назначить";
    public const string GamepadReset = "Вернуть как было";
    public const string GamepadAsPrinted = "как на корпусе";
    public const string GamepadChangedShort = "переназначены";
    public const string GamepadChanged = "Сохранено. Игры увидят новые кнопки при следующем запуске.";
    public const string GamepadResetDone = "Кнопки снова как на корпусе.";
    public const string GamepadCaptureTitle = "Нажмите кнопку";
    public const string GamepadCaptureText = "Нажмите на геймпаде кнопку, которая будет работать как эта. Кнопка, которая была на ней, займёт старое место.";
    public static string GamepadCaptureCountdown(int seconds) => $"Отмена через {seconds} с или касанием экрана";
    public static string GamepadSaveFailed(string error) => $"Не удалось сохранить: {error}";
    public static string GamepadButtonRole(Oses.Sdk.PadButton b) => b switch
    {
        Oses.Sdk.PadButton.Cross => "подтвердить, основное действие",
        Oses.Sdk.PadButton.Circle => "назад, отмена",
        Oses.Sdk.PadButton.Square => "действие",
        Oses.Sdk.PadButton.Triangle => "действие",
        Oses.Sdk.PadButton.Select => "доп. меню",
        Oses.Sdk.PadButton.Start => "меню, пауза",
        Oses.Sdk.PadButton.L1 or Oses.Sdk.PadButton.R1 => "листать, переключать",
        Oses.Sdk.PadButton.L2 or Oses.Sdk.PadButton.R2 => "курок",
        _ => "нажатие стика",
    };
    public const string VolumeHardware = "ручка на корпусе";
    public const string VolumeHardwareTitle = "Громкость";
    public const string VolumeHardwareText =
        "У звука через HDMI нет программного регулятора. Громкость меняется ручкой на корпусе.";
    public const string Change = "Изменить";
    public const string Loading = "загрузка…";

    // ── Выключение ──
    public const string PowerOffTitle = "Выключить консоль?";
    public const string PowerOffText =
        "Когда экран погаснет, отключите питание: дважды нажмите кнопку питания. " +
        "Если подключена зарядка, отсоедините кабель, иначе консоль останется под питанием.";
    public const string PowerOffConfirm = "Выключить";
    public const string PoweringOff = "Выключение…";
    public static string PowerOffFailed(string error) => $"Не удалось выключить: {error}";

    // ── Wi-Fi ──
    public const string WifiTitle = "Wi-Fi";
    public const string WifiCurrent = "Подключено к";
    public const string WifiNotConnected = "Не подключено";
    public const string WifiScanning = "Поиск сетей…";
    public const string WifiBlankNote = "Экран погаснет на 10 секунд: его сигнал мешает Wi-Fi искать сети.";
    public const string WifiNoNetworks = "Сети не найдены";
    public const string WifiRescan = "Обновить";
    public const string WifiForget = "Забыть";
    public const string WifiConnect = "Подключить";
    public const string WifiConnected = "подключено";
    public const string WifiSaved = "сохранена";
    public const string WifiOpen = "открытая";
    public const string WifiConnecting = "Подключение…";
    public static string WifiPasswordFor(string ssid) => $"Пароль для «{ssid}»";
    public static string WifiConnectedTo(string ssid) => $"Подключено к «{ssid}».";
    public static string WifiConnectFailed(string error) => $"Не удалось подключиться: {error}";
    public static string WifiForgetTitle(string ssid) => $"Забыть «{ssid}»?";
    public const string WifiForgetText = "Пароль будет удалён. Чтобы подключиться снова, его придётся ввести заново.";
    public static string WifiScanFailed(string error) => $"Не удалось получить список сетей: {error}";
    public const string WifiPasswordTooShort = "Пароль WPA — не короче 8 символов.";
    public const string WifiWrongPassword = "неверный пароль или сеть не отвечает";
    public const string WifiNotFound = "сеть не найдена";

    // ── Bluetooth ──
    public const string BtIntro = "Беспроводные геймпады";
    public const string BtOn = "включён";
    public const string BtOff = "выключен";
    public const string BtTurnOn = "Включить";
    public const string BtTurnOff = "Выключить";
    public const string BtTurningOn = "Включаю Bluetooth…";
    public const string BtTurningOff = "Выключаю Bluetooth…";
    public const string BtSearch = "Искать";
    public const string BtSearching = "Поиск…";
    public const string BtConnect = "Подключить";
    public const string BtDisconnect = "Отключить";
    public const string BtFound = "новый";
    public const string BtSaved = "не подключён";
    public static string BtConnectedBattery(int percent) => $"подключён, заряд {percent}%";
    public const string BtOffNote = "Пока Bluetooth выключен, он не тратит заряд. Включайте его, когда нужен беспроводной геймпад.";
    public const string BtPairNote =
        "Новый DualSense или DualShock 4: держите Create (Share) и PS, пока индикатор не замигает часто. " +
        "Другие геймпады переводятся в режим сопряжения по своей инструкции.";
    public const string BtChoose = "Выберите геймпад в списке и подключите его.";
    public const string BtNone = "Геймпады не найдены.";
    public const string BtPressPs =
        "Нажмите на геймпаде кнопку PS, и он подключится сам. Если после консоли его подключали к другому устройству, " +
        "забудьте его здесь и найдите заново.";
    public const string BtForgetText = "Чтобы подключить геймпад снова, его придётся искать заново.";
    public static string BtConnectedTo(string name) => $"{name} подключён.";
    public const string BtChipSilent = "Bluetooth не ответил. Попробуйте ещё раз.";
    public const string BtNoAnswer = "Геймпад не ответил. Поднесите его ближе, снова переведите в режим сопряжения и повторите.";
    public const string BtRefused = "Геймпад отказал в сопряжении. Снова переведите его в режим сопряжения и повторите.";

    // ── Экранная клавиатура ──
    public const string KeySpace = "Пробел";
    public const string KeyDone = "Готово";
    public const string KeyEnter = "Ввод";
    public const string KeyLangRu = "РУС";
    public const string KeyLangEn = "ENG";
    public const string KeySymbols = "!#1";
    public const string KeyLetters = "АБВ";
    public const string KeyLettersEn = "ABC";
    public const string HintErase = "Стереть";
    public const string HintSpace = "Пробел";
    public const string HintLang = "Язык";
    public const string HintShift = "Регистр";

    // ── Часовой пояс ──
    public const string TzTitle = "Часовой пояс";
    public const string TzCurrent = "Сейчас";
    public const string TzRussia = "Россия";
    public const string TzOther = "Прочее";
    public static string TzSetFailed(string error) => $"Не удалось сменить часовой пояс: {error}";
    public static string TzSet(string name) => $"Часовой пояс: {name}.";

    public static readonly (string Prefix, string Name)[] TzRegions =
    [
        ("Europe", "Европа"),
        ("Asia", "Азия"),
        ("America", "Америка"),
        ("Africa", "Африка"),
        ("Australia", "Австралия"),
        ("Pacific", "Тихий океан"),
        ("Atlantic", "Атлантический океан"),
        ("Indian", "Индийский океан"),
        ("Antarctica", "Антарктида"),
        ("Arctic", "Арктика"),
    ];

    /// <summary>Russian time zones with Russian city names, shown first.</summary>
    public static readonly (string Id, string Name)[] TzRussiaZones =
    [
        ("Europe/Kaliningrad", "Калининград"),
        ("Europe/Moscow", "Москва"),
        ("Europe/Samara", "Самара"),
        ("Europe/Volgograd", "Волгоград"),
        ("Asia/Yekaterinburg", "Екатеринбург"),
        ("Asia/Omsk", "Омск"),
        ("Asia/Novosibirsk", "Новосибирск"),
        ("Asia/Barnaul", "Барнаул"),
        ("Asia/Tomsk", "Томск"),
        ("Asia/Novokuznetsk", "Новокузнецк"),
        ("Asia/Krasnoyarsk", "Красноярск"),
        ("Asia/Irkutsk", "Иркутск"),
        ("Asia/Chita", "Чита"),
        ("Asia/Yakutsk", "Якутск"),
        ("Asia/Vladivostok", "Владивосток"),
        ("Asia/Sakhalin", "Сахалин"),
        ("Asia/Magadan", "Магадан"),
        ("Asia/Kamchatka", "Камчатка"),
    ];

    /// <summary>"Europe/Moscow" → "Москва", "America/New_York" → "New York". Null stays null.</summary>
    public static string? TzShortName(string? id)
    {
        if (id == null) return null;
        foreach ((string zone, string name) in TzRussiaZones)
            if (zone == id) return name;
        return id[(id.LastIndexOf('/') + 1)..].Replace('_', ' ');
    }

    // ── Дата и время ──
    public const string DtTitle = "Дата и время";
    public const string DtSyncedText = "Время берётся из сети и часов консоли автоматически, вручную его менять не нужно.";
    public const string DtHint = "Время не синхронизировано по сети. Задайте его вручную:";
    public static readonly string[] DtFields = ["День", "Месяц", "Год", "Часы", "Минуты"];
    public const string DtApply = "Установить";
    public static string DtSetFailed(string error) => $"Не удалось установить время: {error}";
    public const string DtSet = "Время установлено.";
    public const string HintField = "Поле";
    public const string HintValue = "Значение";

    // ── Громкость ──
    public const string HintLouder = "Громче/тише";

    // ── О системе ──
    public const string AboutTitle = "О системе";
    public const string AboutSystem = "Версия системы";
    public const string AboutShell = "Версия оболочки";
    public const string AboutIp = "IP-адрес";
    public const string AboutFree = "Свободно на /data";
    public const string AboutUptime = "Время работы";
    public const string AboutTimeZone = "Часовой пояс";
    public const string AboutPending = " (не подтверждена)";
    public const string AboutNoIp = "нет";
    public const string AboutNotInstalled = "не установлена";
    public static string Uptime(TimeSpan t) =>
        t.TotalDays >= 1 ? $"{(int)t.TotalDays} д {t.Hours} ч {t.Minutes} мин"
        : t.TotalHours >= 1 ? $"{t.Hours} ч {t.Minutes} мин"
        : $"{t.Minutes} мин";
    public static string Size(long bytes) =>
        bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0} ГБ"
        : bytes >= 1L << 20 ? $"{bytes / (double)(1L << 20):0.0} МБ"
        : bytes >= 1024 ? $"{bytes / 1024.0:0} КБ"
        : $"{bytes} Б";

    // ── Обновления ──
    public const string UpdTitle = "Обновления";
    public const string UpdSystemName = "Система OSES";
    public const string UpdCheck = "Проверить";
    public const string UpdInstall = "Установить";
    public const string UpdChecking = "Проверка…";
    public const string UpdUpToDate = "Последняя версия";
    public const string UpdUnavailable = "Обновления недоступны";
    public const string UpdNotChecked = "Не проверено";
    public static string UpdAvailable(string version) => $"Доступна {version}";
    public static string UpdInstallTitle(string name, string version, bool system) =>
        system ? $"Обновить систему до {version}?" : $"Обновить «{name}» до {version}?";
    public const string UpdSystemRestartNote = "После установки система перезапустится.";
    public const string UpdStageDownloading = "Скачивание";
    public const string UpdStageVerifying = "Проверка файла";
    public const string UpdStageExtracting = "Распаковка";
    public const string UpdStageSwitching = "Переключение версии";
    public const string UpdStageDone = "Готово";
    public const string UpdCancelled = "Обновление отменено.";
    public static string UpdFailed(string error) => $"Обновление не установлено: {LowerFirst(error)}";

    /// <summary>"Архив повреждён" → "архив повреждён" after a colon; keeps acronyms ("HTTP …") as they are.</summary>
    public static string LowerFirst(string s) =>
        s.Length > 1 && char.IsUpper(s[0]) && char.IsLower(s[1]) ? char.ToLowerInvariant(s[0]) + s[1..] : s;
    public static string UpdInstalled(string name, string version) => $"«{name}» обновлена до {version}.";
    public const string UpdSystemInstalled = "Система обновлена. Перезапуск…";
    public const string UpdNoNetwork = "Нет подключения к сети.";
    public const string UpdCancelHint = "Отменить";
    public const string UpdPending = "Новая версия ещё не подтверждена";
    public static string UpdProgressBytes(long done, long total) =>
        total > 0 ? $"{Size(done)} из {Size(total)}" : Size(done);
}
