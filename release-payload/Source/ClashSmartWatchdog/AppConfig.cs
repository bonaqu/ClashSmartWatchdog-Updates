using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.ComponentModel;
using System.Net;

namespace ClashSmartWatchdog;

internal sealed class AppConfig
{
    private const string DefaultApiBase = "http://127.0.0.1:9097";
    private const string DefaultSmartGroupRegex = "^Relay-(AWG2|AWG3|HY2|WG|VLESS-Xray|Trojan|VMess|TUIC|Shadowsocks|WARP|Other)-Smart$";
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(500);
    // A pin, preset or update preference can be changed independently of the
    // Settings page. Serialize the complete read/change/persist operation.
    internal readonly object PersistenceGate = new();
    private readonly object _regexGate = new();
    private Regex? _smartRegex;
    private string _smartRegexPattern = string.Empty;

    public static string LastLoadWarning { get; private set; } = string.Empty;
    [Category("Подключение к Mihomo"), DisplayName("Локальный API"), Description("Адрес локального External Controller Mihomo. Для безопасности должен указывать на localhost.")]
    public string ApiBase { get; set; } = DefaultApiBase;
    [Category("Подключение к Mihomo"), DisplayName("Секрет API"), Description("Секрет External Controller. Не показывай его посторонним.")]
    [PasswordPropertyText(true)]
    public string Secret { get; set; } = "";
    [Category("Маршрутизация"), DisplayName("Главная группа"), Description("Selector, через который выбирается Smart-семейство. Обычно это Relay-сервера.")]
    public string RootGroup { get; set; } = "Relay-сервера";
    [Category("Проверка скорости"), DisplayName("Probe-группа"), Description("Скрытая группа для тестирования отдельных нод без переключения рабочего маршрута.")]
    public string ProbeGroup { get; set; } = "Watchdog-Probe";
    [Category("Проверка скорости"), DisplayName("Probe-порт"), Description("Локальный порт listener, через который выполняется отдельный throughput-тест.")]
    public int ProbePort { get; set; } = 17897;
    public string SmartGroupRegex { get; set; } = DefaultSmartGroupRegex;
    public string HealthUrl { get; set; } = "https://cp.cloudflare.com/generate_204";
    public string HealthExpectedStatus { get; set; } = "204";
    public string SpeedUrlTemplate { get; set; } = DefaultSpeedUrlTemplate;
    internal const string DefaultSpeedUrlTemplate = "https://speed.cloudflare.com/__down?bytes={bytes}&r={stamp}";
    [Category("Поведение"), DisplayName("Профиль поведения"), Description("Смена профиля применяется и сохраняется сразу. Черновик остальных параметров остаётся отдельно.")]
    public string Preset { get; set; } = "Balanced";

    // Opt-in protection: exact executable basenames, separated by semicolons.
    // Deliberately no automatic guesses based on game launchers or window titles.
    [Category("Игровые сессии"), DisplayName("Защищаемые процессы"), Description("Точные имена EXE через ; (например, Game-Win64-Shipping.exe). При активном соединении такого процесса отменяется только необязательная оптимизация; аварийный failover сохраняется.")]
    public string ProtectedGameProcesses { get; set; } = "";

    // Manual pin is opt-in. Hidden from the generic settings grid: changes must be
    // validated against the live Mihomo group membership before persisting.
    [Browsable(false)]
    public bool ManualNodeEnabled { get; set; }
    [Browsable(false)]
    public string ManualNodeGroup { get; set; } = "";
    [Browsable(false)]
    public string ManualNodeName { get; set; } = "";

    public int LoopIntervalMs { get; set; } = 2000;
    [Category("Health-check"), DisplayName("Интервал проверки задержки, сек"), Description("Как часто Watchdog обновляет доступность и задержку нод текущей Smart-группы.")]
    public int LatencyScanIntervalSec { get; set; } = 8;
    [Browsable(false)]
    public int FastFailoverPolicyVersion { get; set; }
    [Category("Health-check"), DisplayName("Timeout проверки, мс"), Description("Через сколько миллисекунд health-check считается неудачным.")]
    public int LatencyTimeoutMs { get; set; } = 2500;
    [Category("Failover"), DisplayName("Ошибок подряд до failover"), Description("Сколько неудачных health-check подряд нужно, чтобы считать текущую ноду реально недоступной.")]
    public int FailScansToSwitch { get; set; } = 2;
    public int CandidateSuccessStreak { get; set; } = 2;
    [Category("Failover"), DisplayName("Карантин после отказа, сек"), Description("Сколько времени проблемная нода не рассматривается для возврата после подтверждённого отказа.")]
    public int FailureQuarantineSec { get; set; } = 600;
    public int SpeedQuarantineSec { get; set; } = 900;
    [Category("Гистерезис"), DisplayName("Удержание после ухода, сек"), Description("Минимальная пауза перед возвратом на недавно покинутую ноду. Защищает от флаппинга.")]
    public int ReentryHoldSec { get; set; } = 900;
    [Category("Гистерезис"), DisplayName("Успешных проверок для возврата"), Description("Сколько успешных health-check нужно после удержания, чтобы нода снова считалась надёжным кандидатом.")]
    public int ReentrySuccessScans { get; set; } = 4;
    [Category("Задержка"), DisplayName("Порог высокой задержки, мс"), Description("Задержка выше этого значения считается потенциальной деградацией, но сама по себе не вызывает мгновенный switch.")]
    public int HighLatencyMs { get; set; } = 300;
    [Category("Задержка"), DisplayName("Подтверждений высокой задержки"), Description("Сколько проверок подряд нужна высокая задержка до рассмотрения переключения.")]
    public int HighLatencyScansToSwitch { get; set; } = 4;
    public int LatencyImproveMinMs { get; set; } = 80;
    public double LatencyImproveRatio { get; set; } = 0.65;
    [Category("Оптимизация"), DisplayName("Интервал оптимизатора, сек"), Description("Как часто сравнивается долгосрочная оценка текущей ноды с кандидатами.")]
    public int OptimizerIntervalSec { get; set; } = 60;

    [Category("Проверка скорости"), DisplayName("Включить speed-test"), Description("Разрешает реальный throughput-тест через отдельную probe-группу.")]
    public bool SpeedTestEnabled { get; set; } = true;
    public bool SpeedTestOnlyWhenActive { get; set; } = true;
    [Category("Проверка скорости"), DisplayName("Объём speed-test, байт"), Description("Сколько данных загружается для одного throughput-теста.")]
    public int SpeedTestBytes { get; set; } = 4194304;
    [Category("Проверка скорости"), DisplayName("Общий предел замера, с")]
    public int SpeedTestTimeoutSec { get; set; } = 20;
    [Category("Проверка скорости"), DisplayName("Доля от прежней скорости")]
    public double SpeedBadRelative { get; set; } = 0.5;
    [Category("Проверка скорости"), DisplayName("Минимальная скорость, Мбит/с")]
    public double SpeedAbsoluteMinMbps { get; set; } = 15;
    [Category("Проверка скорости"), DisplayName("Подтверждений снижения")]
    public int SpeedBadRoundsToSwitch { get; set; } = 2;
    public int SpeedCandidateTests { get; set; } = 3;
    [Category("Проверка скорости"), DisplayName("Требуемый прирост у замены, раз")]
    public double SpeedCandidateMinGainRatio { get; set; } = 1.5;
    [Category("Проверка скорости"), DisplayName("Минимум для замены, Мбит/с")]
    public double SpeedRecoveryMinMbps { get; set; } = 15;
    public int PostSwitchValidationDelaySec { get; set; } = 2;
    public double PostSwitchMinExpectedFraction { get; set; } = 0.65;
    [Category("Проверка скорости"), DisplayName("Не тестировать при трафике выше, Mbps"), Description("Если линия уже занята сильнее этого порога, активный speed-test откладывается.")]
    public double SpeedTestSkipIfTrafficMbps { get; set; } = 8;

    [Category("Стартовая калибровка"), DisplayName("Калибровка при смене группы"), Description("После выбора новой Smart-группы Watchdog сравнивает несколько лучших кандидатов перед окончательным выбором.")]
    public bool InitialBenchmark { get; set; } = true;
    [Category("Стартовая калибровка"), DisplayName("Кандидатов в калибровке"), Description("Сколько лучших живых нод максимум тестировать при стартовой калибровке.")]
    public int InitialBenchmarkCandidates { get; set; } = 5;
    public double InitialBenchmarkSpeedFraction { get; set; } = 0.70;
    [Category("Переключение"), DisplayName("Закрывать старые соединения"), Description("После switch закрываются только управляемые соединения, которые продолжают сидеть на старой физической ноде.")]
    public bool CloseOldConnectionsOnSwitch { get; set; } = true;
    public int StateSaveIntervalSec { get; set; } = 15;
    public int SampleIntervalSec { get; set; } = 10;
    public int FleetSampleIntervalSec { get; set; } = 300;
    [Category("История и интерфейс"), DisplayName("Хранить историю, дней"), Description("Сколько дней хранить latency/speed/score/traffic в локальной SQLite-базе.")]
    public int HistoryRetentionDays { get; set; } = 30;
    public int ProviderPollSec { get; set; } = 300;
    public bool AutoHealthcheckProviders { get; set; } = false;
    [Category("Телеметрия"), DisplayName("Пассивный /traffic WebSocket"), Description("Получать текущую загрузку/отдачу напрямую из Mihomo без активного speed-test.")]
    public bool TrafficWebSocketEnabled { get; set; } = true;
    [Category("Телеметрия"), DisplayName("Логи Mihomo WebSocket"), Description("Подключаться к live-логам Mihomo для дополнительной диагностики.")]
    public bool MihomoLogWebSocketEnabled { get; set; } = true;
    [Category("История и интерфейс"), DisplayName("Обновление UI, мс"), Description("Как часто интерфейс обновляет отображаемые значения.")]
    public int UiRefreshMs { get; set; } = 1000;
    internal const string UpdateCheckHelp = "Watchdog проверяет GitHub через минуту после запуска и затем раз в 12 часов. При временной ошибке повторяет с растущими паузами. Загрузку запускаете вы.";
    [Category("Обновления"), DisplayName("Автоматически проверять обновления"), Description(UpdateCheckHelp)]
    public bool AutoCheckUpdates { get; set; } = false;
    [Category("Уведомления"), DisplayName("Уведомления о переключениях"), Description("Показывать Windows-уведомление после автоматической смены ноды.")]
    public bool ShowSwitchNotifications { get; set; } = true;
    [Category("Уведомления"), DisplayName("Уведомления об изменении подписки"), Description("Показывать уведомление, если изменился состав proxy-provider.")]
    public bool ShowProviderNotifications { get; set; } = true;
    public string AllElseGroup { get; set; } = "Все остальное";
    public string DirectChoice { get; set; } = "🔓 Без VPN";
    public string VpnChoice { get; set; } = "Relay-сервера";
    [Category("Маршрутизация"), DisplayName("Разрешить кнопку настоящего GLOBAL"), Description("Устаревший параметр. Режим GLOBAL меняется в Clash Verge.")]
    public bool EnableTrueGlobalModeButton { get; set; } = true;

    [Browsable(false)]
    public Dictionary<string, PresetConfig> Presets { get; set; } = PresetConfig.CreateDefaults();

    [Browsable(false), JsonIgnore]
    public PresetConfig CurrentPreset => Presets.TryGetValue(Preset, out var p) ? p : Presets["Balanced"];

    [Browsable(false), JsonIgnore]
    public Regex SmartRegex
    {
        get
        {
            lock (_regexGate)
            {
                if (_smartRegex == null || !_smartRegexPattern.Equals(SmartGroupRegex, StringComparison.Ordinal))
                {
                    _smartRegex = new Regex(
                        SmartGroupRegex,
                        RegexOptions.Compiled | RegexOptions.CultureInvariant,
                        RegexTimeout);
                    _smartRegexPattern = SmartGroupRegex;
                }
                return _smartRegex;
            }
        }
    }

    public static AppConfig Load()
    {
        AppConfig cfg = new();
        var loadedCurrent = false;
        var hasCurrentConfigFiles = File.Exists(Paths.Config) || File.Exists(Paths.ConfigLastGood);

        static bool TryLoad(string path, out AppConfig loaded)
        {
            loaded = new AppConfig();
            if (!File.Exists(path)) return false;
            try
            {
                var parsed = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(path), JsonOptions.Pretty);
                if (parsed == null) return false;
                loaded = parsed;
                return true;
            }
            catch
            {
                return false;
            }
        }

        if (TryLoad(Paths.Config, out var primary))
        {
            cfg = primary;
            loadedCurrent = true;
        }
        else if (TryLoad(Paths.ConfigLastGood, out var lastGood))
        {
            cfg = lastGood;
            loadedCurrent = true;
        }

        // Upgrade only the untouched original 14.3.22 health-check pair.
        // A deliberate user override (even one changed value) is authoritative.
        if (loadedCurrent) ApplyLegacyFastFailoverDefaults(cfg);

        // Legacy V11 data is a one-time migration source. If current-generation config files
        // already exist (even if damaged), never resurrect stale legacy values over them.
        if (!loadedCurrent && !hasCurrentConfigFiles) cfg.ImportLegacyIfAvailable();

        var defaults = PresetConfig.CreateDefaults();
        var normalizedPresets = new Dictionary<string, PresetConfig>(StringComparer.OrdinalIgnoreCase);
        if (cfg.Presets != null)
        {
            foreach (var kv in cfg.Presets)
                if (!string.IsNullOrWhiteSpace(kv.Key) && kv.Value != null) normalizedPresets[kv.Key] = kv.Value;
        }
        foreach (var kv in defaults)
            if (!normalizedPresets.ContainsKey(kv.Key)) normalizedPresets[kv.Key] = kv.Value;
        cfg.Presets = normalizedPresets;

        cfg.Normalize();
        LastLoadWarning = string.Empty;
        try
        {
            cfg.Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A transient read-only/AV lock must not prevent the tray from starting.
            // Manual Save still reports the error to the user; startup continues with
            // the normalized in-memory configuration and logs the persistence warning.
            LastLoadWarning = ex.Message;
        }
        return cfg;
    }

    private static bool ApplyLegacyFastFailoverDefaults(AppConfig cfg)
    {
        if (cfg.FastFailoverPolicyVersion >= 1) return false;
        var untouched = cfg.LatencyScanIntervalSec == 15 &&
            cfg.LatencyTimeoutMs == 4000 && cfg.FailScansToSwitch == 2;
        if (untouched)
        {
            cfg.LatencyScanIntervalSec = 8;
            cfg.LatencyTimeoutMs = 2500;
        }
        cfg.FastFailoverPolicyVersion = 1;
        return untouched;
    }

    internal static bool RunFastFailoverMigrationSelfTest()
    {
        var old = new AppConfig { LatencyScanIntervalSec = 15, LatencyTimeoutMs = 4000, FailScansToSwitch = 2 };
        if (!ApplyLegacyFastFailoverDefaults(old) || old.LatencyScanIntervalSec != 8 ||
            old.LatencyTimeoutMs != 2500 || old.FastFailoverPolicyVersion != 1 ||
            ApplyLegacyFastFailoverDefaults(old)) return false;
        var custom = new AppConfig { LatencyScanIntervalSec = 10, LatencyTimeoutMs = 4000, FailScansToSwitch = 2 };
        if (ApplyLegacyFastFailoverDefaults(custom) || custom.LatencyScanIntervalSec != 10 ||
            custom.LatencyTimeoutMs != 4000 || custom.FastFailoverPolicyVersion != 1) return false;
        var migrated = new AppConfig { FastFailoverPolicyVersion = 1, LatencyScanIntervalSec = 15, LatencyTimeoutMs = 4000 };
        return !ApplyLegacyFastFailoverDefaults(migrated) && migrated.LatencyScanIntervalSec == 15;
    }

    public void Save()
    {
        Normalize();
        Paths.AtomicWriteJson(Paths.Config, this);
        try { Paths.AtomicWriteJson(Paths.ConfigLastGood, this); } catch { }
    }

    public void Normalize()
    {
        ManualNodeGroup ??= "";
        ManualNodeName ??= "";
        if (ManualNodeGroup.Length > 256 || ManualNodeName.Length > 512 ||
            string.IsNullOrWhiteSpace(ManualNodeGroup) || string.IsNullOrWhiteSpace(ManualNodeName))
        {
            ManualNodeEnabled = false;
            ManualNodeGroup = "";
            ManualNodeName = "";
        }

        if (!Uri.TryCreate(ApiBase, UriKind.Absolute, out var apiUri) ||
            !(apiUri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) || apiUri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)) ||
            !(IPAddress.TryParse(apiUri.Host, out var ip) && IPAddress.IsLoopback(ip)) &&
            !apiUri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            ApiBase = DefaultApiBase;

        ProbePort = Math.Clamp(ProbePort, 1024, 65535);
        LoopIntervalMs = Math.Clamp(LoopIntervalMs, 250, 60000);
        LatencyScanIntervalSec = Math.Clamp(LatencyScanIntervalSec, 3, 3600);
        LatencyTimeoutMs = Math.Clamp(LatencyTimeoutMs, 500, 30000);
        FailScansToSwitch = Math.Clamp(FailScansToSwitch, 1, 20);
        CandidateSuccessStreak = Math.Clamp(CandidateSuccessStreak, 1, 20);
        FailureQuarantineSec = Math.Clamp(FailureQuarantineSec, 30, 86400);
        SpeedQuarantineSec = Math.Clamp(SpeedQuarantineSec, 30, 86400);
        ReentryHoldSec = Math.Clamp(ReentryHoldSec, 0, 86400);
        ReentrySuccessScans = Math.Clamp(ReentrySuccessScans, 1, 100);
        HighLatencyMs = Math.Clamp(HighLatencyMs, 50, 5000);
        HighLatencyScansToSwitch = Math.Clamp(HighLatencyScansToSwitch, 1, 50);
        OptimizerIntervalSec = Math.Clamp(OptimizerIntervalSec, 15, 3600);
        SpeedTestBytes = Math.Clamp(SpeedTestBytes, 262144, 67108864);
        SpeedTestTimeoutSec = Math.Clamp(SpeedTestTimeoutSec, 3, 120);
        SpeedBadRelative = Math.Clamp(SpeedBadRelative, .05, .95);
        SpeedBadRoundsToSwitch = Math.Clamp(SpeedBadRoundsToSwitch, 1, 10);
        SpeedCandidateTests = Math.Clamp(SpeedCandidateTests, 1, 10);
        SpeedCandidateMinGainRatio = Math.Clamp(SpeedCandidateMinGainRatio, 1.05, 10);
        PostSwitchValidationDelaySec = Math.Clamp(PostSwitchValidationDelaySec, 0, 30);
        PostSwitchMinExpectedFraction = Math.Clamp(PostSwitchMinExpectedFraction, .25, 1.0);
        InitialBenchmarkCandidates = Math.Clamp(InitialBenchmarkCandidates, 1, 12);
        InitialBenchmarkSpeedFraction = Math.Clamp(InitialBenchmarkSpeedFraction, .30, 1.0);
        StateSaveIntervalSec = Math.Clamp(StateSaveIntervalSec, 5, 3600);
        SampleIntervalSec = Math.Clamp(SampleIntervalSec, 5, 3600);
        FleetSampleIntervalSec = Math.Clamp(FleetSampleIntervalSec, 30, 86400);
        HistoryRetentionDays = Math.Clamp(HistoryRetentionDays, 3, 365);
        ProviderPollSec = Math.Clamp(ProviderPollSec, 30, 86400);
        UiRefreshMs = Math.Clamp(UiRefreshMs, 250, 10000);

        if (SmartGroupRegex == "^Relay-(AWG3|HY2|WG|VLESS-Xray|Other)-Smart$") SmartGroupRegex = DefaultSmartGroupRegex;
        try { _ = new Regex(SmartGroupRegex, RegexOptions.CultureInvariant, RegexTimeout); }
        catch (ArgumentException) { SmartGroupRegex = DefaultSmartGroupRegex; }
        lock (_regexGate)
        {
            if (!_smartRegexPattern.Equals(SmartGroupRegex, StringComparison.Ordinal))
            {
                _smartRegex = null;
                _smartRegexPattern = string.Empty;
            }
        }
        if (!Presets.ContainsKey(Preset)) Preset = "Balanced";
        foreach (var p in Presets.Values) p.Normalize();
    }

    private void ImportLegacyIfAvailable()
    {
        var legacy = Path.Combine(Paths.LegacyRoot, "watchdog.config.json");
        if (!File.Exists(legacy)) return;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(legacy));
            var r = doc.RootElement;
            if (r.TryGetProperty("ApiBase", out var a)) ApiBase = a.GetString() ?? ApiBase;
            if (r.TryGetProperty("Secret", out var s)) Secret = s.GetString() ?? Secret;
            if (r.TryGetProperty("RootGroup", out var g)) RootGroup = g.GetString() ?? RootGroup;
            if (r.TryGetProperty("ProbeGroup", out var pg)) ProbeGroup = pg.GetString() ?? ProbeGroup;
            if (r.TryGetProperty("ProbePort", out var pp) && pp.TryGetInt32(out var port)) ProbePort = port;
        }
        catch { }
    }
}

// Only explicitly edited scalar fields belong to this UI-owned draft. Never
// save an old copy of the complete config over a newer preset or a manual pin.
internal sealed class SettingsDraft
{
    private readonly Dictionary<string, (PropertyDescriptor Field, object? Value)> _edits = new();
    internal int Count => _edits.Count;
    internal bool Contains(string key) => _edits.ContainsKey(key);
    internal void Clear() => _edits.Clear();
    internal void Discard(string name) => _edits.Remove(name);
    internal object? Read(AppConfig active, PropertyDescriptor field) =>
        _edits.TryGetValue(field.Name, out var edit) ? edit.Value : field.GetValue(active);
    internal IEnumerable<(PropertyDescriptor Field, object? Value)> Changes => _edits.Values;

    internal AppConfig Preview(AppConfig active)
    {
        // Normalize also touches nested presets and regex caches. Deep-copy
        // them rather than allowing edits to leak via a shallow clone.
        var next = JsonSerializer.Deserialize<AppConfig>(JsonSerializer.SerializeToUtf8Bytes(active))!;
        next.Presets = new(next.Presets, StringComparer.OrdinalIgnoreCase);
        foreach (var (field, value) in _edits.Values) field.SetValue(next, value);
        return next;
    }

    internal void Set(AppConfig active, PropertyDescriptor field, object? value)
    {
        if (!field.IsBrowsable || field.IsReadOnly || field.Name is "Preset" or "Secret")
            throw new InvalidOperationException("Параметр недоступен для обычного редактирования.");
        if (value is double number && !double.IsFinite(number))
            throw new ArgumentException("Введите конечное число.");
        var preview = Preview(active);
        field.SetValue(preview, value);
        preview.Normalize();
        var normalized = field.GetValue(preview);
        if (!Equals(value, normalized))
            throw new ArgumentException($"Значение вне допустимого диапазона или неверного формата. Допустимый вариант — {normalized}.");
        if (Equals(normalized, field.GetValue(active))) _edits.Remove(field.Name);
        else _edits[field.Name] = (field, normalized);
    }

    internal void Apply(AppConfig active, Action<AppConfig> write)
    {
        lock (active.PersistenceGate)
        {
            var next = Preview(active);
            next.Normalize();
            write(next);
            foreach (var (field, _) in _edits.Values) field.SetValue(active, field.GetValue(next));
            Clear();
        }
    }

    internal static bool RunSelfTest()
    {
        var active = new AppConfig { SpeedAbsoluteMinMbps = 15 };
        var threshold = TypeDescriptor.GetProperties(active)[nameof(AppConfig.SpeedAbsoluteMinMbps)]!;
        var draft = new SettingsDraft();
        draft.Set(active, threshold, 1d);
        active.Preset = "Gaming";
        active.ManualNodeEnabled = true;
        active.ManualNodeGroup = "fixture";
        active.ManualNodeName = "B";
        var restart = JsonSerializer.Deserialize<AppConfig>(JsonSerializer.SerializeToUtf8Bytes(active))!;
        if (restart.Preset != "Gaming" || restart.SpeedAbsoluteMinMbps != 15 || draft.Count != 1) return false;
        try { draft.Apply(active, _ => throw new IOException("fixture")); return false; }
        catch (IOException) { if (draft.Count != 1 || active.SpeedAbsoluteMinMbps != 15) return false; }
        draft.Apply(active, saved =>
            restart = JsonSerializer.Deserialize<AppConfig>(JsonSerializer.SerializeToUtf8Bytes(saved))!);
        draft.Set(active, threshold, 12d);
        draft.Clear();
        return active.SpeedAbsoluteMinMbps == 1 && restart.SpeedAbsoluteMinMbps == 1 &&
            restart.Preset == "Gaming" && restart.ManualNodeEnabled && restart.ManualNodeName == "B" && draft.Count == 0;
    }
}

internal sealed class PresetConfig
{
    public double ReliabilityWeight { get; set; }
    public double LatencyWeight { get; set; }
    public double JitterWeight { get; set; }
    public double SpeedWeight { get; set; }
    public double StabilityWeight { get; set; }
    public double HistoryWeight { get; set; }
    public int MinDwellSec { get; set; }
    public double ScoreImproveMin { get; set; }
    public int ChallengerWinsNeeded { get; set; }
    public int TargetLatencyMs { get; set; }
    public int JitterBadMs { get; set; }
    public double SpeedReferenceMbps { get; set; }
    public double GamingMinMbps { get; set; }
    public int SpeedTestIntervalSec { get; set; }

    public void Normalize()
    {
        ReliabilityWeight=Math.Clamp(ReliabilityWeight,0,1); LatencyWeight=Math.Clamp(LatencyWeight,0,1);
        JitterWeight=Math.Clamp(JitterWeight,0,1); SpeedWeight=Math.Clamp(SpeedWeight,0,1);
        StabilityWeight=Math.Clamp(StabilityWeight,0,1); HistoryWeight=Math.Clamp(HistoryWeight,0,1);
        MinDwellSec=Math.Clamp(MinDwellSec,0,86400); ScoreImproveMin=Math.Clamp(ScoreImproveMin,0,50);
        ChallengerWinsNeeded=Math.Clamp(ChallengerWinsNeeded,1,20); TargetLatencyMs=Math.Clamp(TargetLatencyMs,20,2000);
        JitterBadMs=Math.Clamp(JitterBadMs,5,1000); SpeedReferenceMbps=Math.Clamp(SpeedReferenceMbps,10,5000);
        GamingMinMbps=Math.Clamp(GamingMinMbps,1,1000); SpeedTestIntervalSec=Math.Clamp(SpeedTestIntervalSec,60,86400);
    }

    public static Dictionary<string, PresetConfig> CreateDefaults() => new(StringComparer.OrdinalIgnoreCase)
    {
        ["Stability"] = new() { ReliabilityWeight=.40, LatencyWeight=.17, JitterWeight=.13, SpeedWeight=.08, StabilityWeight=.17, HistoryWeight=.05, MinDwellSec=900, ScoreImproveMin=14, ChallengerWinsNeeded=5, TargetLatencyMs=90, JitterBadMs=60, SpeedReferenceMbps=120, GamingMinMbps=10, SpeedTestIntervalSec=600 },
        ["Balanced"]  = new() { ReliabilityWeight=.30, LatencyWeight=.23, JitterWeight=.10, SpeedWeight=.18, StabilityWeight=.14, HistoryWeight=.05, MinDwellSec=300, ScoreImproveMin=8, ChallengerWinsNeeded=3, TargetLatencyMs=80, JitterBadMs=55, SpeedReferenceMbps=150, GamingMinMbps=12, SpeedTestIntervalSec=300 },
        ["Latency"]   = new() { ReliabilityWeight=.25, LatencyWeight=.42, JitterWeight=.16, SpeedWeight=.05, StabilityWeight=.08, HistoryWeight=.04, MinDwellSec=240, ScoreImproveMin=7, ChallengerWinsNeeded=3, TargetLatencyMs=55, JitterBadMs=40, SpeedReferenceMbps=100, GamingMinMbps=10, SpeedTestIntervalSec=600 },
        ["Speed"]     = new() { ReliabilityWeight=.20, LatencyWeight=.12, JitterWeight=.05, SpeedWeight=.47, StabilityWeight=.10, HistoryWeight=.06, MinDwellSec=240, ScoreImproveMin=7, ChallengerWinsNeeded=3, TargetLatencyMs=100, JitterBadMs=80, SpeedReferenceMbps=250, GamingMinMbps=15, SpeedTestIntervalSec=180 },
        ["Gaming"]    = new() { ReliabilityWeight=.30, LatencyWeight=.36, JitterWeight=.22, SpeedWeight=.03, StabilityWeight=.06, HistoryWeight=.03, MinDwellSec=600, ScoreImproveMin=10, ChallengerWinsNeeded=4, TargetLatencyMs=50, JitterBadMs=30, SpeedReferenceMbps=80, GamingMinMbps=20, SpeedTestIntervalSec=900 }
    };
}
