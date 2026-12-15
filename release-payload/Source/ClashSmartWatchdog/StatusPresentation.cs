namespace ClashSmartWatchdog;

// UI-only translation of engine snapshots. It never influences routing.
internal enum TraySignalKind { Healthy, Working, Warning, Offline, Paused, Error }

internal readonly record struct StatusSignal(
    TraySignalKind Kind, string Title, string Detail, Color Color, string Symbol);

internal static class StatusPresentation
{
    private static readonly Color Good = Color.FromArgb(87, 210, 131);
    private static readonly Color Busy = Color.FromArgb(243, 194, 102);
    private static readonly Color Warn = Color.FromArgb(250, 164, 99);
    private static readonly Color Offline = Color.FromArgb(146, 173, 206);
    private static readonly Color Neutral = Color.FromArgb(174, 185, 201);
    private static readonly Color Bad = Color.FromArgb(248, 111, 116);
    private static readonly Color Switched = Color.FromArgb(193, 154, 255);
    private static readonly Color Cooldown = Color.FromArgb(94, 209, 211);

    internal static StatusSignal Describe(EngineSnapshot s)
    {
        // A previously healthy snapshot must not stay green when Mihomo
        // disconnects. Checking API availability takes visual precedence.
        if (s.Status == EngineStatus.Error)
            return new(TraySignalKind.Error, "Требуется внимание",
                "Watchdog сообщил об ошибке. Подробности в журнале и диагностике.",
                Bad, "×");
        if (!s.ApiOnline)
            return new(TraySignalKind.Offline, "Нет связи с Mihomo",
                "Локальный API Mihomo недоступен. Watchdog проверяет подключение.",
                Offline, "○");
        if (string.IsNullOrEmpty(s.CurrentNode) && s.Status == EngineStatus.Degraded && s.Nodes.Count == 0)
            return new(TraySignalKind.Warning, "Группа пуста", s.DecisionText, Warn, "!");
        if (string.IsNullOrEmpty(s.CurrentNode) && s.Status == EngineStatus.Verifying)
            return new(TraySignalKind.Working, "Жду выбора ноды", s.DecisionText, Busy, "◌");
        if (s.Status == EngineStatus.Verifying && s.PresetCheck != PresetCheckPhase.None)
        {
            var title = s.PresetCheck switch
            {
                PresetCheckPhase.MeasuringSpeed => "Замеряю скорость",
                PresetCheckPhase.WaitingForTraffic => "Жду снижения нагрузки",
                _ => "Проверяю профиль"
            };
            return new(TraySignalKind.Working, title, s.DecisionText, Busy, "↻");
        }
        if (s.Status == EngineStatus.Healthy)
        {
            var node = s.Nodes.FirstOrDefault(n => n.Name == s.CurrentNode);
            if (node is null || node.TotalSuccess + node.TotalFail == 0)
                return new(TraySignalKind.Working, "Собираю данные",
                    "Mihomo доступен. Ожидаю измерений текущей ноды.", Offline, "◌");
            if (!node.Alive || node.FailStreak > 0)
                return new(TraySignalKind.Warning, "Нода нестабильна",
                    "Есть ошибки проверки текущей ноды. Watchdog следит за качеством.",
                    Warn, "!");
            if (s.ManualNodePinned)
                return new(TraySignalKind.Paused, "Нода закреплена",
                    "Watchdog показывает качество соединения. Автоматическая смена ноды приостановлена.",
                    Neutral, "Ⅱ");
            return new(TraySignalKind.Healthy, "Соединение стабильно",
                "Mihomo доступен. Текущая нода проходит проверки.", Good, "✓");
        }
        return s.Status switch
        {
            EngineStatus.Paused => new(TraySignalKind.Paused, "Автовыбор приостановлен",
                "Watchdog наблюдает, но не переключает серверы автоматически.", Neutral, "Ⅱ"),
            EngineStatus.Degraded => new(TraySignalKind.Warning, "Качество ухудшилось",
                "Обнаружена деградация соединения; подробности в диагностике.", Warn, "!"),
            EngineStatus.Suspect => new(TraySignalKind.Working, "Наблюдаю кандидата",
                s.DecisionText, Busy, "↻"),
            EngineStatus.Switching => new(TraySignalKind.Working, "Меняю сервер",
                "Watchdog выполняет переключение ноды.", Switched, "↻"),
            EngineStatus.Cooldown => new(TraySignalKind.Working, "Стабилизирую связь",
                "После переключения действует период стабилизации.", Cooldown, "↻"),
            EngineStatus.Verifying => new(TraySignalKind.Working, "Проверяю соединение",
                "Подтверждается качество ноды.", Busy, "↻"),
            EngineStatus.Calibrating => new(TraySignalKind.Working, "Выбираю сервер",
                "Сравниваю кандидатов и их характеристики.", Busy, "↻"),
            _ => new(TraySignalKind.Working, "Ожидаю данных",
                "Mihomo доступен. Watchdog готовится к работе.", Offline, "◌")
        };
    }

    // Short enough to fit a 20pt heading within a 880px app window.
    // Keep the complete title/detail in accessible text and tooltips.
    internal static string NarrowTitle(StatusSignal signal) => signal.Kind switch
    {
        TraySignalKind.Healthy => "Связь стабильна",
        TraySignalKind.Error => "Ошибка Watchdog",
        TraySignalKind.Warning => signal.Title == "Группа пуста" ? signal.Title : "Связь нестабильна",
        TraySignalKind.Paused => signal.Title == "Нода закреплена" ? signal.Title : "Автовыбор: пауза",
        TraySignalKind.Offline => "Нет связи с Mihomo",
        _ => signal.Title switch
        {
            "Жду выбора ноды" => signal.Title,
            "Меняю сервер" => "Смена сервера",
            "Стабилизирую связь" => "Стабилизация",
            "Выбираю сервер" => "Выбор сервера",
            "Собираю данные" => "Сбор данных",
            "Проверяю профиль" => "Проверка профиля",
            "Замеряю скорость" => "Замер скорости",
            "Жду снижения нагрузки" => "Жду спада нагрузки",
            "Наблюдаю кандидата" => "Проверка кандидата",
            _ => "Проверка связи"
        }
    };

    internal static string NetworkBadgeShort(string text) => text switch
    {
        "Сеть: неизвестно" => "Нет данных",
        "Сеть: собираю данные" => "Измеряю",
        "Сеть: нестабильно" => "Сеть: сбой",
        "Сеть: отлично" => "Отлично",
        "Сеть: хорошо" => "Хорошо",
        "Сеть: средне" => "Средне",
        _ => text
    };

    internal static string BadgeText(StatusSignal signal) => signal.Kind switch
    {
        TraySignalKind.Healthy => "Стабильно",
        TraySignalKind.Error => "Ошибка",
        TraySignalKind.Warning => "Нестабильно",
        TraySignalKind.Paused => signal.Title == "Нода закреплена" ? "Ручной выбор" : "Пауза",
        TraySignalKind.Offline => "Нет связи",
        _ => signal.Title switch
        {
            "Замеряю скорость" => "Замер скорости",
            "Жду снижения нагрузки" => "Жду спада нагрузки",
            "Проверяю профиль" => "Проверка профиля",
            _ => "Проверка"
        }
    };

    internal static bool RunSelfTest()
    {
        var offline = Describe(new EngineSnapshot { Status = EngineStatus.Healthy, ApiOnline = false });
        var healthy = Describe(new EngineSnapshot {
            Status = EngineStatus.Healthy, ApiOnline = true,
            CurrentNode = "A", Nodes = new[] { new NodeStats { Name = "A", Alive = true, TotalSuccess = 10 } }
        });
        var unstable = Describe(new EngineSnapshot {
            Status = EngineStatus.Healthy, ApiOnline = true,
            CurrentNode = "A", Nodes = new[] { new NodeStats { Name = "A", Alive = false, TotalSuccess = 1, TotalFail = 2, FailStreak = 1 } }
        });
        var failure = Describe(new EngineSnapshot { Status = EngineStatus.Error, ApiOnline = false });
        var measuring = new EngineSnapshot
        {
            Status = EngineStatus.Verifying, ApiOnline = true, CurrentNode = "A",
            PresetCheck = PresetCheckPhase.MeasuringSpeed,
            Nodes = [new NodeStats { Name = "A", Alive = true, TotalSuccess = 50, EwmaLatency = 30,
                Reliability10m = 1, Reliability1h = 1, Reliability24h = 1 }]
        };
        if (Describe(measuring).Title != "Замеряю скорость" ||
            UiText.NetworkBadge(measuring).Text != "Сеть: отлично" ||
            !UiText.ConfidenceBadge(measuring).Text.Contains("замеряю скорость", StringComparison.Ordinal))
            return false;
        measuring.PresetCheck = PresetCheckPhase.WaitingForTraffic;
        if (Describe(measuring).Title != "Жду снижения нагрузки") return false;
        var staleBadge = UiText.ProgramBadge(
            new EngineSnapshot { Status = EngineStatus.Healthy, ApiOnline = false });
        var liveBadge = UiText.ProgramBadge(
            new EngineSnapshot { Status = EngineStatus.Healthy, ApiOnline = true });
        var failureBadge = UiText.ProgramBadge(
            new EngineSnapshot { Status = EngineStatus.Error, ApiOnline = false });
        if (staleBadge.Text != "Watchdog: нет связи" ||
            staleBadge.Color == liveBadge.Color ||
            failureBadge.Text != "Watchdog: ошибка")
            return false;
        if (offline.Kind != TraySignalKind.Offline || healthy.Kind != TraySignalKind.Healthy ||
            unstable.Kind != TraySignalKind.Warning ||
            failure.Kind != TraySignalKind.Error || failure.Color == offline.Color ||
            offline.Color == healthy.Color || healthy.Color == unstable.Color ||
            BadgeText(healthy) != "Стабильно" || BadgeText(offline) != "Нет связи" ||
            NarrowTitle(Describe(new EngineSnapshot { Status = EngineStatus.Paused, ApiOnline = true })) != "Автовыбор: пауза" ||
            NetworkBadgeShort("Сеть: собираю данные") != "Измеряю")
            return false;
        foreach (var status in Enum.GetValues<EngineStatus>())
        {
            var signal = Describe(new EngineSnapshot { Status = status, ApiOnline = true });
            if (string.IsNullOrWhiteSpace(signal.Title) || string.IsNullOrWhiteSpace(signal.Symbol))
                return false;
            using var icon = IconFactory.Make(signal, 1, 3);
            using var bitmap = icon.ToBitmap();
            if (bitmap.Width < 16 || bitmap.Height < 16) return false;
        }
        return true;
    }
}
