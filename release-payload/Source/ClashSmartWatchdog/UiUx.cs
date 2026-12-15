using System.Text.Json;
using System.Text.RegularExpressions;

namespace ClashSmartWatchdog;

internal enum UiMode
{
    Basic,
    Advanced,
    Compact
}

internal sealed class UiPreferences
{
    public string Mode { get; set; } = nameof(UiMode.Basic);
    public string LastFullMode { get; set; } = nameof(UiMode.Basic);
    public string LastPage { get; set; } = "dash";
    public bool OnboardingCompleted { get; set; }
    public DateTime? LastUpdateCheckSucceededUtc { get; set; }

    public UiMode CurrentMode
    {
        get
        {
            return Enum.TryParse<UiMode>(Mode, true, out var mode) ? mode : UiMode.Basic;
        }
        set
        {
            Mode = value.ToString();
            if (value != UiMode.Compact) LastFullMode = value.ToString();
        }
    }

    public UiMode FullMode
    {
        get
        {
            if (Enum.TryParse<UiMode>(LastFullMode, true, out var mode) && mode != UiMode.Compact)
                return mode;
            return UiMode.Basic;
        }
    }

    public static UiPreferences Load()
    {
        try
        {
            if (File.Exists(Paths.UiPreferences))
                return JsonSerializer.Deserialize<UiPreferences>(File.ReadAllText(Paths.UiPreferences), JsonOptions.Pretty) ?? new UiPreferences();
        }
        catch { }
        return new UiPreferences();
    }

    public void Save()
    {
        try { Paths.AtomicWriteJson(Paths.UiPreferences, this); } catch { }
    }
}

internal sealed class UiOption
{
    public string Key { get; }
    public string Label { get; }
    public string Help { get; }

    public UiOption(string key, string label, string help)
    {
        Key = key;
        Label = label;
        Help = help;
    }

    public override string ToString() => Label;
}

internal readonly record struct UiBadge(string Text, Color Color, string Details);

internal static class UiText
{
    public static readonly UiOption[] RouteOptions =
    {
        new("Relay-AWG2-Smart", "AWG2 Smart", "Автовыбор среди нод AmneziaWG 2."),
        new("Relay-AWG3-Smart", "AWG3 Smart", "Автоматический выбор среди AWG3-нод. Хороший основной вариант, если AWG3 у провайдера стабилен."),
        new("Relay-VLESS-Xray-Smart", "VLESS/Xray Smart", "Автоматический выбор среди VLESS/Xray-нод. Полезно, если этот тип у провайдера быстрее или стабильнее."),
        new("Relay-HY2-Smart", "HY2 Smart", "Автоматический выбор среди Hysteria2-нод. Часто даёт хорошую скорость на нестабильных линиях."),
        new("Relay-WG-Smart", "WireGuard Smart", "Автоматический выбор среди обычных WireGuard-нод."),
        new("Relay-Other-Smart", "Other Smart", "Автоматический выбор среди других совместимых типов прокси, если провайдер создал группу Other."),
        new("Relay-Trojan-Smart", "Trojan Smart", "Автовыбор среди нод Trojan, доступных в подписке."),
        new("Relay-VMess-Smart", "VMess Smart", "Автовыбор среди нод VMess, доступных в подписке."),
        new("Relay-TUIC-Smart", "TUIC Smart", "Автовыбор среди нод TUIC, доступных в подписке."),
        new("Relay-Shadowsocks-Smart", "Shadowsocks Smart", "Автовыбор среди нод Shadowsocks, доступных в подписке."),
        new("Relay-WARP-Smart", "WARP Smart", "Автовыбор среди нод WARP, доступных в подписке.")
    };

    public static UiOption[] PresetOptions(IEnumerable<string> available)
    {
        var map = available.Select(x => new UiOption(x, FriendlyPreset(x), PresetHelp(x))).ToArray();
        return map;
    }

    public static string FriendlyPreset(string key) => key switch
    {
        "Stability" => "Максимальная стабильность",
        "Balanced" => "Сбалансированный",
        "Latency" => "Минимальная задержка",
        "Speed" => "Максимальная скорость",
        "Gaming" => "Игры",
        _ => key
    };

    public static string PresetHelp(string key) => key switch
    {
        "Stability" => "Реже переключается, сильнее ценит надёжность и длительную стабильность.",
        "Balanced" => "Баланс стабильности, задержки и реальной скорости. Рекомендуемый режим на каждый день.",
        "Latency" => "Сильнее ценит низкий ping и jitter. Полезно для звонков и чувствительных к задержке задач.",
        "Speed" => "Сильнее ценит пропускную способность и чаще проверяет реальную скорость.",
        "Gaming" => "Приоритет низкой задержки, jitter и устойчивости. Скорость важна только до разумного минимума.",
        _ => "Набор весов, который определяет, что Watchdog считает хорошей нодой."
    };

    public static string FriendlyGroup(string group) => group switch
    {
        "Relay-AWG3-Smart" => "AWG3 Smart",
        "Relay-VLESS-Xray-Smart" => "VLESS/Xray Smart",
        "Relay-HY2-Smart" => "HY2 Smart",
        "Relay-WG-Smart" => "WireGuard Smart",
        "Relay-Other-Smart" => "Other Smart",
        _ when string.IsNullOrWhiteSpace(group) => "не выбран",
        _ => group.Replace("Relay-", "", StringComparison.Ordinal).Replace("-Smart", " Smart", StringComparison.Ordinal)
    };

    public static string FriendlyMihomoMode(string mode) =>
        mode.Equals("global", StringComparison.OrdinalIgnoreCase) ? "GLOBAL" : "По правилам Clash";

    public static string StatusTitle(EngineStatus status) => status switch
    {
        EngineStatus.Healthy => "Всё работает",
        EngineStatus.Calibrating => "Ищу лучший сервер",
        EngineStatus.Suspect => "Проверяю кандидата",
        EngineStatus.Verifying => "Подтверждаю качество",
        EngineStatus.Switching => "Переключаю сервер",
        EngineStatus.Cooldown => "Стабилизирую соединение",
        EngineStatus.Degraded => "Есть признаки деградации",
        EngineStatus.Paused => "Автоматика на паузе",
        EngineStatus.Error => "Нужна проверка",
        _ => "Жду Clash/Mihomo"
    };

    public static UiBadge ProgramBadge(EngineSnapshot s)
    {
        // The top-bar indicator must agree with the tray: a stale Healthy
        // engine snapshot is not evidence of a reachable Mihomo API.
        if (s.Status == EngineStatus.Error)
            return new("Watchdog: ошибка", Color.FromArgb(224, 92, 92),
                "Ядро Watchdog столкнулось с ошибкой. Открой диагностику.");
        if (!s.ApiOnline)
            return new("Watchdog: нет связи", Color.FromArgb(146, 173, 206),
                "Локальный API Mihomo недоступен. Watchdog ожидает восстановления соединения.");
        return s.Status switch
        {
            EngineStatus.Waiting => new("Watchdog: ожидание", Color.FromArgb(74, 144, 226),
                "Mihomo отвечает, Watchdog ожидает данные о Smart-группе."),
            EngineStatus.Paused => new("Watchdog: ручной режим", Color.FromArgb(132, 138, 148),
                "В Relay-сервера выбран не Smart-маршрут. Watchdog наблюдает, но не меняет физическую ноду."),
            _ => new("Watchdog: работает", Color.FromArgb(71, 198, 113),
                "Ядро Watchdog активно и управляет выбранной Smart-группой.")
        };
    }

    public static UiBadge NetworkBadge(EngineSnapshot s)
    {
        var n = s.Nodes.FirstOrDefault(x => x.Name == s.CurrentNode);
        if (!s.ApiOnline)
            return new("Сеть: неизвестно", Color.FromArgb(74, 144, 226), "Mihomo API недоступен, поэтому качество текущей ноды определить нельзя.");
        if (n == null || n.TotalSuccess + n.TotalFail == 0)
            return new("Сеть: собираю данные", Color.FromArgb(74, 144, 226), "По текущей ноде пока недостаточно измерений.");
        if (!n.Alive || n.FailStreak > 0 || s.Status == EngineStatus.Degraded ||
            s.Status == EngineStatus.Verifying && s.PresetCheck == PresetCheckPhase.None)
            return new("Сеть: нестабильно", Color.FromArgb(232, 141, 64), "Есть подтверждаемые ошибки, высокая задержка или падение скорости. Watchdog проверяет ситуацию.");
        if (n.Reliability >= .96 && n.EwmaLatency is > 0 and <= 90)
            return new("Сеть: отлично", Color.FromArgb(71, 198, 113), "Текущая нода показывает высокую надёжность и хорошую задержку.");
        if (n.Reliability >= .86)
            return new("Сеть: хорошо", Color.FromArgb(102, 190, 118), "Текущая нода выглядит достаточно стабильной для обычного использования.");
        return new("Сеть: средне", Color.FromArgb(218, 180, 73), "Нода работает, но накопленная статистика пока не выглядит идеально.");
    }

    public static UiBadge ConfidenceBadge(EngineSnapshot s)
    {
        var n = s.Nodes.FirstOrDefault(x => x.Name == s.CurrentNode);
        if (!s.ApiOnline)
            return new("Решение: нет данных", DarkUiPalette.Muted, "Watchdog ждёт подключения к Mihomo.");
        if (s.ManualNodePinned)
            return new("Решение: ручной выбор", DarkUiPalette.Muted, "Текущая нода закреплена вручную.");
        if (s.Status == EngineStatus.Verifying && s.PresetCheck != PresetCheckPhase.None)
        {
            var phase = StatusPresentation.Describe(s);
            return new($"Решение: {phase.Title.ToLowerInvariant()}", phase.Color, phase.Detail);
        }
        return s.Status switch
        {
            EngineStatus.Calibrating => new("Решение: собираю данные", Color.FromArgb(218, 180, 73), "Сейчас сравниваются кандидаты. Итоговый выбор ещё не подтверждён."),
            EngineStatus.Suspect => new("Решение: проверяю", Color.FromArgb(218, 180, 73), s.DecisionText),
            EngineStatus.Verifying => new("Решение: перепроверяю", Color.FromArgb(232, 141, 64), "Перед переключением Watchdog подтверждает, что проблема не кратковременная."),
            EngineStatus.Switching => new("Решение: переключаю", Color.FromArgb(145, 103, 214), "Выбран подтверждённый кандидат, выполняется смена ноды."),
            EngineStatus.Cooldown => new("Решение: стабилизирую", Color.FromArgb(51, 169, 170), "После недавнего переключения обычная оптимизация временно удерживается."),
            EngineStatus.Healthy when n == null || n.TotalSuccess + n.TotalFail == 0 =>
                new("Решение: собираю данные", Color.FromArgb(218, 180, 73), "Жду результатов проверки текущей ноды."),
            EngineStatus.Healthy when !n!.Alive || n.FailStreak > 0 =>
                new("Решение: проверяю", Color.FromArgb(232, 141, 64), "Текущая нода ответила с ошибкой."),
            EngineStatus.Healthy when n!.Reliability >= .92 => new("Решение: высокая уверенность", Color.FromArgb(71, 198, 113), "Текущая нода проходит проверки. Условия автоматической смены не выполнены."),
            EngineStatus.Healthy => new("Решение: нормальная уверенность", Color.FromArgb(102, 190, 118), "Текущий сервер работает нормально; статистика продолжает накапливаться."),
            _ => new("Решение: ожидание", Color.FromArgb(132, 138, 148), "Сейчас Watchdog не принимает автоматическое решение по Smart-ноде.")
        };
    }

    public static string WhatHappening(EngineSnapshot s, NodeStats? n)
    {
        if (s.ApiOnline && string.IsNullOrEmpty(s.CurrentNode) &&
            s.Status is EngineStatus.Degraded or EngineStatus.Verifying)
            return s.DecisionText;
        if (s.Status == EngineStatus.Verifying && s.PresetCheck != PresetCheckPhase.None && s.ApiOnline)
            return s.DecisionText;
        return s.Status switch
        {
            EngineStatus.Healthy => "Текущая нода работает нормально. Watchdog продолжает фоново следить за доступностью, задержкой и накопленной статистикой.",
            EngineStatus.Calibrating => $"Сравниваю доступные ноды в {FriendlyGroup(s.ManagedGroup)}. Кратковременные результаты сами по себе не вызывают постоянных переключений.",
            EngineStatus.Suspect => s.DecisionText,
            EngineStatus.Verifying => "Обнаружен возможный сбой, высокая задержка или падение скорости. Перед сменой сервера Watchdog делает повторную проверку.",
            EngineStatus.Switching => "Проверка завершена. Меняю физическую ноду и закрываю только старые управляемые соединения, чтобы приложения быстро переподключились.",
            EngineStatus.Cooldown => "Новая нода недавно выбрана. Обычная оптимизация временно удерживается, чтобы избежать прыжков туда-сюда; аварийный failover остаётся активным.",
            EngineStatus.Degraded => "Качество текущей ноды хуже нормы, но подтверждённой существенно лучшей замены пока нет либо ещё не выполнены условия переключения.",
            EngineStatus.Paused => "В Relay-сервера выбран ручной или Stable-маршрут. Smart-алгоритм не меняет физическую ноду.",
            EngineStatus.Error => "Watchdog столкнулся с ошибкой. Точная причина есть во вкладке «Диагностика» и в журнале.",
            _ => "Watchdog запущен и ждёт доступный локальный API Clash/Mihomo."
        };
    }

    public static string ActionAdvice(EngineSnapshot s) => s.Status switch
    {
        EngineStatus.Healthy => "Ничего делать не нужно.",
        EngineStatus.Calibrating => "Просто подожди завершения проверки.",
        EngineStatus.Suspect => "Ничего не переключай вручную — дай Watchdog подтвердить кандидата.",
        EngineStatus.Verifying when s.PresetCheck != PresetCheckPhase.None => "Дождитесь проверки по выбранному профилю.",
        EngineStatus.Verifying when s.CurrentNode.Length == 0 => "Дождитесь подтверждения маршрута в Mihomo.",
        EngineStatus.Degraded when s.CurrentNode.Length == 0 => "Обновите подписку или выберите другую Smart-группу.",
        EngineStatus.Verifying => "Подожди несколько проверок. Если проблема реальная, Watchdog сменит ноду сам.",
        EngineStatus.Switching => "Подожди несколько секунд, приложения переподключатся автоматически.",
        EngineStatus.Cooldown => "Ничего делать не нужно. Нода проходит период стабилизации.",
        EngineStatus.Degraded => "Обычно лучше подождать. Если проблема длится долго — открой диагностику или попробуй другую Smart-группу.",
        EngineStatus.Paused => "Если нужна автоматика, выбери любую группу с названием Smart.",
        EngineStatus.Error => "Открой «Диагностика» → «Проверить всё».",
        _ => "Проверь, что Clash Verge запущен и активен нужный профиль."
    };

    public static string HumanSwitchReason(string reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) return "Переключений ещё не было.";
        var r = reason.Trim();
        if (r.Equals("initial balanced benchmark", StringComparison.OrdinalIgnoreCase))
            return "Стартовая проверка выбрала лучший подтверждённый баланс задержки и скорости.";
        if (r.Equals("confirmed health failure", StringComparison.OrdinalIgnoreCase))
            return "Текущая нода несколько проверок подряд не отвечала.";
        if (r.Equals("sustained latency degradation", StringComparison.OrdinalIgnoreCase))
            return "Высокая задержка сохранялась достаточно долго, а другой кандидат был заметно лучше.";
        if (r.Equals("persistent score advantage", StringComparison.OrdinalIgnoreCase))
            return "Другой кандидат несколько циклов подряд выигрывал по совокупной оценке.";
        if (r.Equals("persistent profile advantage", StringComparison.OrdinalIgnoreCase))
            return "Преимущество по выбранному профилю подтвердилось в нескольких проверках.";
        if (r.StartsWith("sustained throughput drop", StringComparison.OrdinalIgnoreCase))
        {
            var tail = r["sustained throughput drop".Length..].Trim();
            return string.IsNullOrWhiteSpace(tail)
                ? "Подтверждено длительное падение реальной скорости."
                : "Подтверждено длительное падение скорости: " + tail + ".";
        }
        if (r.StartsWith("rollback:", StringComparison.OrdinalIgnoreCase))
            return "Откат: новая нода не подтвердила ожидаемое качество после реального переключения.";
        return r;
    }

    public static string FriendlyEventKind(string kind) => kind.ToUpperInvariant() switch
    {
        "SWITCH" => "Смена сервера",
        "CAL" => "Калибровка",
        "BENCH" => "Тест",
        "SPEED" => "Скорость",
        "GROUP" => "Smart-группа",
        "PROVIDER" => "Подписка",
        "CONNECTIONS" => "Соединения",
        "CORE" => "Watchdog",
        "UI" => "Интерфейс",
        "WS" => "Телеметрия",
        _ => kind
    };

    public static string FriendlyEventMessage(AppEvent e)
    {
        var message = e.Message;
        if (e.Kind.Equals("WS", StringComparison.OrdinalIgnoreCase) &&
            message.Contains("WebSocket reconnect:", StringComparison.OrdinalIgnoreCase))
        {
            var source = message.StartsWith("Traffic", StringComparison.OrdinalIgnoreCase)
                ? "Трафик"
                : message.StartsWith("Mihomo log", StringComparison.OrdinalIgnoreCase)
                    ? "Журнал Mihomo" : "WebSocket";
            var reason = message.Contains("Unable to connect to the remote server",
                    StringComparison.OrdinalIgnoreCase)
                ? "сервер недоступен"
                : message.Contains("The remote party closed", StringComparison.OrdinalIgnoreCase)
                    ? "удалённый сервер закрыл соединение"
                    : "выполняется повторное подключение";
            return source + ": " + reason + ". Повторная попытка подключения.";
        }
        if (e.Kind.Equals("SWITCH", StringComparison.OrdinalIgnoreCase))
        {
            var idx = message.IndexOf("; reason=", StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                var route = message[..idx];
                var reason = message[(idx + "; reason=".Length)..];
                return route + " — " + HumanSwitchReason(reason);
            }
        }
        if (message.StartsWith("Calibration winner ", StringComparison.OrdinalIgnoreCase))
            return "Выбран победитель стартовой проверки: " + message["Calibration winner ".Length..];
        if (message.StartsWith("Initial calibration ", StringComparison.OrdinalIgnoreCase))
            return "Начата стартовая проверка: " + message["Initial calibration ".Length..];
        if (message.StartsWith("Closed ", StringComparison.OrdinalIgnoreCase))
            return "Закрыты старые управляемые соединения: " + message;
        return message;
    }

    public static string DisplayNode(string node)
    {
        if (string.IsNullOrWhiteSpace(node)) return "—";
        return Regex.Replace(node, @"\s+", " ").Trim();
    }
}
