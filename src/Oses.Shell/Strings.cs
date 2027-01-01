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
    public const string NoGamesTitle = "Игр пока нет";
    public const string NoGamesText = "Игры ставятся в /data/games/<id>/ — у каждой свой game.json.";
    public const string UpdateBadge = "Обновление";
    public const string Version = "Версия";
    public const string Launching = "Запуск…";
    public static string LaunchFailed(string error) => $"Не удалось запустить игру: {error}";

    // ── Итог прошлого запуска (last-exit) ──
    public const string GameFailedTitle = "Игра завершилась с ошибкой";
    public static string GameFailedCode(string name, int code) => $"«{name}» завершилась с кодом {code}.";
    public static string GameFailedSignal(string name, int signal, string? signalName) =>
        signal == 9
            ? $"«{name}» была остановлена принудительно ({signalName ?? "SIGKILL"}): не закрылась вовремя или не хватило памяти."
            : $"«{name}» аварийно остановлена сигналом {signal}{(signalName != null ? $" ({signalName})" : "")}.";
    public static string GameFailedAfter(double seconds) =>
        seconds < 60 ? $"Проработала {seconds:0} с." : $"Проработала {seconds / 60:0} мин.";

    // ── Статус-строка ──
    public const string WifiOff = "нет сети";
    public const string WifiUnavailable = "Wi-Fi недоступен";
    public static readonly string[] WeekdaysShort = ["вс", "пн", "вт", "ср", "чт", "пт", "сб"];
    public static readonly string[] MonthsShort =
        ["янв", "фев", "мар", "апр", "мая", "июн", "июл", "авг", "сен", "окт", "ноя", "дек"];

    // ── Настройки ──
    public const string Wifi = "Wi-Fi";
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

    // ── Экранная клавиатура ──
    public const string KeySpace = "Пробел";
    public const string KeyDone = "Готово";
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
        : $"{bytes / 1024.0:0} КБ";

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
