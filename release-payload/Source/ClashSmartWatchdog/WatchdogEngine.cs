using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ClashSmartWatchdog;

internal sealed partial class WatchdogEngine : IDisposable
{
    private string[] _availableRoutes = [];
    private readonly AppConfig _cfg;
    private readonly AppLog _log;
    private readonly MihomoClient _api;
    private readonly SqliteStore _db;
    private readonly TelemetryPump _telemetry;
    private readonly Action<AppEvent> _dbLogHandler;
    private readonly object _gate = new();
    // Serializes external manual selections against automatic API switching.
    private readonly SemaphoreSlim _routeChange = new(1, 1);
    private DateTime _lastManualRestoreUtc = DateTime.MinValue;
    private string _lastLiveSmartGroup = "";
    private string _restartRecoveryGroup = "";
    private DateTime _restartOutageUtc = DateTime.MinValue;
    private int _restartRecoveryEpoch;
    private string _bootRecoveryGroup = "";
    private DateTime _bootRecoveryStartedUtc;
    private int _bootRecoveryEpoch;
    private long _handledPairedDisconnectTicks;
    private string _recentDirectSmartGroup = "";
    private DateTime _recentDirectUtc = DateTime.MinValue;
    private int _recentDirectEpoch;
    private readonly CancellationTokenSource _cts = new();
    private Task? _loopTask;
    private PersistentState _state;
    private EngineSnapshot _snapshot = new();
    private DateTime _lastOptimizerUtc = DateTime.MinValue;
    // Set by the UI thread after a saved preset change; consumed by the engine loop.
    private int _presetReviewPending;
    private int _presetRevision;
    private int _presetScanRevision;
    private string _presetScanGroup = "";
    private sealed class SpeedReview(string group, string signature, int revision, int epoch, string[] nodes)
    {
        internal string Group { get; } = group;
        internal string Signature { get; } = signature;
        internal int Revision { get; } = revision;
        internal int Epoch { get; } = epoch;
        internal int Total { get; } = nodes.Length;
        internal Queue<string> Remaining { get; } = new(nodes);
        internal Dictionary<string, double> Samples { get; } = new(StringComparer.Ordinal);
        internal string? ReferenceEndpoint { get; set; }
    }
    private SpeedReview? _speedReview, _backgroundReview;
    private ProfileSwitchEvidence? _lastProfileSwitch;
    private DateTime _lastBackgroundSpeedUtc = DateTime.MinValue;
    private bool _exploreNext = true;
    private readonly Dictionary<string, DateTime> _backgroundSpeedAttempts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTime> _backgroundSpeedGroups = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _backgroundSpeedCancellation;
    private Task<SpeedProbeReading>? _backgroundSpeedTask;
    private long _backgroundSpeedCompletedUtcTicks;
    private string _backgroundSpeedNode = "";
    private string _backgroundSpeedGroup = "";
    private int _backgroundSpeedEpoch;
    private readonly Dictionary<string, (long LastReport, int Repeats)> _speedFailures = new(StringComparer.Ordinal);
    private sealed record ManualSpeedRequest(string Group, string Node, CancellationToken Token, TaskCompletionSource<double> Completion)
    {
        internal volatile string Stage = "Подготовка";
        internal long StartedAt;
    }
    private volatile bool _latencyScanRunning;
    private volatile bool _automaticProbeRunning;
    private readonly object _manualSpeedGate = new();
    private ManualSpeedRequest? _pendingManualSpeed, _runningManualSpeed;
    private readonly SemaphoreSlim _manualSpeedWake = new(0, 1);
    private DateTime _lastSampleUtc = DateTime.MinValue;
    private DateTime _lastFleetSampleUtc = DateTime.MinValue;
    private DateTime _lastProviderPollUtc = DateTime.MinValue;
    private DateTime _lastCleanupUtc = DateTime.MinValue;
    private ConnectionsSnapshot _connections = new();
    private DateTime _lastConnectionTotalsUtc = DateTime.MinValue;
    private long _lastConnectionDownloadTotal;
    private long _lastConnectionUploadTotal;
    private double _fallbackDownMbps;
    private double _fallbackUpMbps;
    private DateTime _lastConnectionPollUtc = DateTime.MinValue;
    private (string Group, string Current, string Candidate, int Epoch, int PresetRevision, int Wins)? _challenger;
    private string _lastProviderDigest = "";
    private HashSet<string> _currentCandidates = new(StringComparer.Ordinal);
    private TrafficObservation _traffic = new(MainTrafficRoute.Unknown, default);
    internal TrafficObservation MainTraffic => Volatile.Read(ref _traffic);
    private long _connectionEpoch;
    internal long ConnectionEpoch => Interlocked.Read(ref _connectionEpoch);
    private bool WaitingForConnectionRetry => _connectionFailureUtc != default &&
        DateTime.UtcNow - _connectionFailureUtc < TimeSpan.FromSeconds(6);
    private DateTime _connectionFailureUtc;
    private TimeSpan ConnectionLifetime => TimeSpan.FromMilliseconds(Math.Max(10000, 3 * _cfg.LoopIntervalMs));
    private bool ConnectionsCurrent => _connectionFailureUtc == default && _lastConnectionTotalsUtc != default &&
        DateTime.UtcNow - _lastConnectionTotalsUtc <= ConnectionLifetime;

    private void InvalidateConnections()
    {
        if (_connectionFailureUtc == default)
        {
            Interlocked.Increment(ref _connectionEpoch);
            _connectionFailureUtc = DateTime.UtcNow;
        }
        _fallbackDownMbps = _fallbackUpMbps = 0;
    }

    private void ObserveTraffic(string value, TrafficObservation? expected = null)
    {
        var route = TrafficObservation.Classify(value, _cfg.VpnChoice, _cfg.DirectChoice);
        var next = new TrafficObservation(route, route == MainTrafficRoute.Unknown ? MainTraffic.ConfirmedUtc : DateTime.UtcNow);
        // A poll that started before the manual command cannot overwrite its readback.
        if (expected is null) Interlocked.Exchange(ref _traffic, next);
        else Interlocked.CompareExchange(ref _traffic, next, expected);
    }
    private string _mihomoMode = "rule";
    private DateTime _lastModePollUtc = DateTime.MinValue;
    private DateTime _lastHistoryAffinityUtc = DateTime.MinValue;
    private int _lastHistoryHour = -1;
    private long _lastPublishUtcTicks = DateTime.UtcNow.Ticks;
    private readonly object _stateWarningGate = new();
    private DateTime _lastStateWarningUtc = DateTime.MinValue;
    private readonly object _sqliteWarningGate = new();
    private DateTime _lastSqliteWarningUtc = DateTime.MinValue;

    public event Action<EngineSnapshot>? SnapshotChanged;

    public WatchdogEngine(AppConfig cfg, AppLog log, MihomoClient api, SqliteStore db)
    {
        _cfg = cfg; _log = log; _api = api; _db = db;
        _state = LoadState();
        var startupUtc = DateTime.UtcNow;
        var uptime = TimeSpan.FromMilliseconds(Environment.TickCount64);
        // Older state files only contain the live pair. During an outage keep
        // recovery information separate from what the UI and history can see.
        if (_state.LastConfirmedGroup.Length == 0 && _state.CurrentNode.Length > 0)
        {
            _state.LastConfirmedGroup = _state.ManagedGroup;
            _state.LastConfirmedNode = _state.CurrentNode;
        }
        var previous = PreviousRoute();
        if (CanRestoreAfterBoot(previous, _state.LastSaveUtc, startupUtc, uptime) &&
            _cfg.SmartRegex.IsMatch(previous))
        {
            _bootRecoveryGroup = previous;
            _bootRecoveryStartedUtc = startupUtc;
            _bootRecoveryEpoch = Volatile.Read(ref _configurationEpoch);
        }
        _telemetry = new TelemetryPump(api, cfg, log);
        _dbLogHandler = StoreLogEvent;
        _log.EventAdded += _dbLogHandler;
    }

    public EngineSnapshot Snapshot
    {
        get { lock (_gate) return _snapshot; }
    }

    public DateTime LastPublishUtc => new(Interlocked.Read(ref _lastPublishUtcTicks), DateTimeKind.Utc);

    private bool NoManualSpeedRequested
    {
        get
        {
            lock (_manualSpeedGate)
                return _runningManualSpeed == null && (_pendingManualSpeed == null || _pendingManualSpeed.Token.IsCancellationRequested);
        }
    }

    internal string ManualSpeedStatus
    {
        get
        {
            lock (_manualSpeedGate)
            {
                if (_runningManualSpeed is { } running)
                {
                    var start = Interlocked.Read(ref running.StartedAt);
                    return start == 0 ? running.Stage : $"{running.Stage} · {(Environment.TickCount64 - start) / 1000} с";
                }
                if (_pendingManualSpeed == null) return "Подготовка";
                if (_automaticProbeRunning) return "В очереди · идёт другой замер";
                if (_latencyScanRunning) return "В очереди · проверка пинга";
                if (Volatile.Read(ref _configurationReloading) != 0) return "В очереди · обновление профиля";
                return "В очереди · ожидаю проверки маршрута";
            }
        }
    }

    public Task<double> MeasureSelectedSpeedAsync(string group, string node, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_loopTask == null || _loopTask.IsCompleted) throw new InvalidOperationException("Watchdog ещё не запущен или уже остановлен.");
        var snapshot = Snapshot;
        if (!snapshot.ApiOnline || snapshot.Status == EngineStatus.Paused ||
            !string.Equals(snapshot.ManagedGroup, group, StringComparison.Ordinal))
            throw new InvalidOperationException("Выберите доступный Smart-маршрут и ноду, затем повторите проверку.");
        if (!snapshot.Nodes.Any(n => n.Alive && string.Equals(n.Name, node, StringComparison.Ordinal)))
            throw new InvalidOperationException("Скорость можно измерить после того, как нода ответит на проверку доступности.");
        var completion = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_manualSpeedGate)
        {
            if (_pendingManualSpeed?.Token.IsCancellationRequested == true) _pendingManualSpeed = null;
            if (_pendingManualSpeed != null || _runningManualSpeed != null)
                throw new InvalidOperationException("Проверка скорости уже выполняется.");
            _pendingManualSpeed = new ManualSpeedRequest(group, node, ct, completion);
            if (_manualSpeedWake.CurrentCount == 0) _manualSpeedWake.Release();
        }
        return completion.Task.WaitAsync(ct);
    }

    public void Start()
    {
        if (_loopTask != null) return;
        // Capture before queuing: shutdown may dispose CTS before worker starts.
        var token = _cts.Token;
        _telemetry.Start(token);
        _loopTask = Task.Run(() => Loop(token));
    }

    public async Task StopAsync()
    {
        _cts.Cancel();
        FailPendingManualSpeed("Watchdog останавливается; замер отменён.");
        if (_loopTask != null)
        {
            try { await _loopTask.WaitAsync(TimeSpan.FromSeconds(5)); } catch { }
        }
        await FinishBackgroundSpeedAsync(cancel: true);
        SaveState();
    }

    private PersistentState LoadState()
    {
        if (File.Exists(Paths.State))
        {
            try
            {
                var state = JsonSerializer.Deserialize<PersistentState>(File.ReadAllText(Paths.State), JsonOptions.Pretty);
                if (state != null) return NormalizeState(state);
                _log.Warn("STATE", "Current state.json is empty or invalid; starting with fresh runtime state.");
            }
            catch (Exception ex)
            {
                _log.Warn("STATE", "Current state.json could not be loaded; starting with fresh runtime state: " + ex.Message);
            }
            return new PersistentState();
        }

        // Legacy state is imported only on a genuine first run. A damaged current state
        // must never resurrect stale V11 routing history.
        var migrated = TryImportLegacyState();
        return migrated ?? new PersistentState();
    }

    private static PersistentState NormalizeState(PersistentState state)
    {
        var nodes = new Dictionary<string, NodeStats>(StringComparer.Ordinal);
        foreach (var pair in state.Nodes ?? new Dictionary<string, NodeStats>())
        {
            if (pair.Value is not { } node) continue;
            var name = string.IsNullOrWhiteSpace(node.Name) ? pair.Key : node.Name;
            if (string.IsNullOrWhiteSpace(name)) continue;
            node.Name = name;
            node.SpeedHistory ??= new List<double>();
            node.SpeedHistory = node.SpeedHistory.Where(double.IsFinite).Where(v => v > 0).TakeLast(12).ToList();
            node.LastLatency = FiniteOrZero(node.LastLatency);
            node.EwmaLatency = FiniteOrZero(node.EwmaLatency);
            node.JitterEwma = FiniteOrZero(node.JitterEwma);
            node.LastSpeedMbps = FiniteOrZero(node.LastSpeedMbps);
            node.SpeedEwmaMbps = FiniteOrZero(node.SpeedEwmaMbps);
            // Legacy end-to-end measurements remain visible, but do not enter
            // the new comparable payload-speed history.
            if (string.IsNullOrEmpty(node.TrustedSpeedEndpoint) || node.TrustedSpeedUtc == default)
            {
                node.SpeedEwmaMbps = 0; node.SpeedHistory.Clear(); ResetSpeedDegradation(node);
            }
            node.SpeedBadBaselineMbps = Math.Max(0, FiniteOrZero(node.SpeedBadBaselineMbps));
            if (node.SpeedBadStreak <= 0) ResetSpeedDegradation(node);
            node.Score = Math.Clamp(FiniteOrZero(node.Score), 0, 100);
            node.Reliability10m = Math.Clamp(FiniteOr(node.Reliability10m, .80), 0, 1);
            node.Reliability1h = Math.Clamp(FiniteOr(node.Reliability1h, .80), 0, 1);
            node.Reliability24h = Math.Clamp(FiniteOr(node.Reliability24h, .80), 0, 1);
            node.HistoryAffinity = Math.Clamp(FiniteOr(node.HistoryAffinity, .50), 0, 1);
            nodes[name] = node;
        }
        state.ManagedGroup ??= "";
        state.CurrentNode ??= "";
        state.LastConfirmedGroup ??= "";
        state.LastConfirmedNode ??= "";
        state.GroupSignature ??= "";
        state.Nodes = nodes;
        state.ProviderSignatures = new Dictionary<string, string>(state.ProviderSignatures ?? new Dictionary<string, string>(), StringComparer.Ordinal);
        return state;

        static double FiniteOrZero(double value) => double.IsFinite(value) ? value : 0;
        static double FiniteOr(double value, double fallback) => double.IsFinite(value) ? value : fallback;
    }

    private PersistentState? TryImportLegacyState()
    {
        var path = Path.Combine(Paths.LegacyRoot, "watchdog.state.json");
        if (!File.Exists(path)) return null;
        try
        {
            using var d = JsonDocument.Parse(File.ReadAllText(path));
            var r = d.RootElement;
            var state = new PersistentState();
            static string Str(JsonElement o, string n) => o.TryGetProperty(n, out var x) && x.ValueKind == JsonValueKind.String ? x.GetString() ?? "" : "";
            static double Num(JsonElement o, string n) => o.TryGetProperty(n, out var x) && x.TryGetDouble(out var v) ? v : 0;
            static long Long(JsonElement o, string n) => o.TryGetProperty(n, out var x) && x.TryGetInt64(out var v) ? v : 0;
            static int Int(JsonElement o, string n) => o.TryGetProperty(n, out var x) && x.TryGetInt32(out var v) ? v : 0;
            static DateTime Dt(JsonElement o, string n) => DateTime.TryParse(Str(o,n), out var v) ? v.ToUniversalTime() : default;

            state.ManagedGroup = Str(r, "ManagedGroup");
            state.CurrentNode = Str(r, "CurrentNode");
            state.LastSwitchUtc = Dt(r, "LastSwitchUtc");
            state.LastSwitchReason = Str(r, "LastSwitchReason");
            state.LastSwitchFrom = Str(r, "LastSwitchFrom");
            state.LastSwitchTo = Str(r, "LastSwitchTo");
            state.LastSpeedTestUtc = Dt(r, "LastSpeedTestUtc");
            state.LastLatencyScanUtc = Dt(r, "LastLatencyScanUtc");

            if (r.TryGetProperty("Nodes", out var nodes) && nodes.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in nodes.EnumerateObject())
                {
                    var x = prop.Value;
                    var n = new NodeStats
                    {
                        Name = prop.Name,
                        EwmaLatency = Num(x,"EwmaLatency"),
                        LastLatency = Num(x,"LastLatency"),
                        TotalSuccess = Long(x,"TotalSuccess"),
                        TotalFail = Long(x,"TotalFail"),
                        SuccessStreak = Int(x,"SuccessStreak"),
                        FailStreak = Int(x,"FailStreak"),
                        LastSuccessUtc = Dt(x,"LastSuccessUtc"),
                        LastFailureUtc = Dt(x,"LastFailureUtc"),
                        QuarantineUntilUtc = Dt(x,"QuarantineUntilUtc"),
                        LastSpeedMbps = Num(x,"LastSpeedMbps"),
                        LastSpeedMeasurementUtc = Dt(x,"LastSpeedMeasurementUtc"),
                        SpeedBadStreak = 0, // old throughput evidence is not comparable
                        StableSinceUtc = DateTime.UtcNow
                    };
                    n.SpeedEwmaMbps = 0; // imported estimates remain display-only
                    var prior = n.BayesianReliability;
                    n.Reliability10m = prior; n.Reliability1h = prior; n.Reliability24h = prior;
                    n.Alive = n.FailStreak == 0 && (n.LastSuccessUtc != default || n.TotalSuccess > 0);
                    state.Nodes[prop.Name] = n;
                }
            }
            // Force one fresh membership/calibration pass in V13; only statistics are migrated.
            state.GroupSignature = "";
            _log.Info("MIGRATE", $"Imported legacy V11 state: nodes={state.Nodes.Count}.");
            return NormalizeState(state);
        }
        catch (Exception ex)
        {
            _log.Warn("MIGRATE", "Legacy state import skipped: " + ex.Message);
            return null;
        }
    }

    private NodeStats Node(string name)
    {
        if (!_state.Nodes.TryGetValue(name, out var n))
        {
            n = new NodeStats { Name = name, StableSinceUtc = DateTime.UtcNow };
            _state.Nodes[name] = n;
        }
        return n;
    }

    // Runtime membership is distinct from the node cache and archived measurements.
    private string PreviousRoute() => _state.ManagedGroup.Length == 0 && _state.GroupSignature.Length > 0
        ? _state.LastConfirmedGroup : _state.ManagedGroup;

    // Unknown, manual and empty routes must never expose an old node as current.
    private void ClearLiveRoute(string group = "")
    {
        _state.ManagedGroup = group;
        _state.CurrentNode = "";
        if (group.Length > 0 && group != _state.LastConfirmedGroup) _state.GroupSignature = "";
        _currentCandidates.Clear();
        _challenger = null;
        _lastProfileSwitch = null;
    }

    private void BindMembers(string group, IEnumerable<string> members)
    {
        foreach (var name in members)
        {
            var n = Node(name);
            if (n.ObservedGroup != group)
            {
                // A new selector can reuse the same display name. Older state files
                // have no per-node attribution. Leave their observations in SQLite
                // and start fresh rather than assigning them to the first group seen.
                n = new NodeStats { Name = name, StableSinceUtc = DateTime.UtcNow };
                _state.Nodes[name] = n;
                _backgroundSpeedAttempts.Remove(name);
            }
            n.ObservedGroup = group;
        }
    }

    private async Task UnconfirmedSelectionAsync(string group, CancellationToken ct)
    {
        ClearLiveRoute(group);
        await CancelSpeedReviewAsync();
        FailPendingManualSpeed("Mihomo ещё не подтвердил текущую ноду.");
        Publish(BuildSnapshot(EngineStatus.Verifying, "Жду выбора ноды",
            "Mihomo пока не сообщил действующую ноду. Проверю выбор повторно."));
        await Maintenance(ct);
    }

    private async Task Loop(CancellationToken ct)
    {
        _log.Info("CORE", "V14 engine started.");
        while (!ct.IsCancellationRequested)
        {
            var started = DateTime.UtcNow;
            try { await Tick(ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                FailPendingManualSpeed("Не удалось начать замер: соединение с Mihomo прервано.");
                ClearLiveRoute();
                _log.Error("CORE", ex.Message);
                Publish(new EngineSnapshot { Status = EngineStatus.Error, StatusText = "Ошибка", DecisionText = ex.Message, RecentEvents = _log.Recent() });
            }

            var spent = DateTime.UtcNow - started;
            var wait = TimeSpan.FromMilliseconds(Math.Max(100, _cfg.LoopIntervalMs - spent.TotalMilliseconds));
            try
            {
                await WaitForNextTickAsync(wait, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
        }
        _log.Info("CORE", "V14 engine stopped.");
    }

    private async Task WaitForNextTickAsync(TimeSpan wait, CancellationToken ct)
    {
        // Only the engine can own the probe. Wake it on enqueue and completion,
        // including when the user is waiting behind an existing transfer.
        bool manual;
        lock (_manualSpeedGate) manual = _pendingManualSpeed != null || _runningManualSpeed != null;
        if (_backgroundSpeedTask is { } sample && (manual || _backgroundReview != null))
        {
            await Task.WhenAny(Task.Delay(wait, ct), sample);
            return;
        }
        await _manualSpeedWake.WaitAsync(wait, ct);
    }

    private async Task Tick(CancellationToken ct)
    {
        await FinishBackgroundSpeedAsync(cancel: false);
        var configurationEpoch = Volatile.Read(ref _configurationEpoch);
        if (_speedReview is { } staleReview && (staleReview.Revision != Volatile.Read(ref _presetRevision) ||
            _cfg.ManualNodeEnabled || !_cfg.SpeedTestEnabled || staleReview.Epoch != configurationEpoch))
            await CancelSpeedReviewAsync();
        if (ConfigurationSnapshotStale(configurationEpoch)) return;
        var disconnected = _telemetry.PairedDisconnectTicks;
        if (disconnected > _handledPairedDisconnectTicks && DateTime.UtcNow.Ticks - disconnected <= TimeSpan.FromSeconds(10).Ticks)
        {
            _handledPairedDisconnectTicks = disconnected;
            if (!string.IsNullOrEmpty(_restartRecoveryGroup) && configurationEpoch == _restartRecoveryEpoch)
                _restartOutageUtc = new DateTime(disconnected, DateTimeKind.Utc);
            RememberControllerOutage(configurationEpoch);
            // The selector can reset just before the two stream closures arrive.
            if (string.IsNullOrEmpty(_restartRecoveryGroup) &&
                configurationEpoch == _recentDirectEpoch &&
                DateTime.UtcNow - _recentDirectUtc <= TimeSpan.FromSeconds(5) &&
                !string.IsNullOrEmpty(_recentDirectSmartGroup))
            {
                _restartRecoveryGroup = _recentDirectSmartGroup;
                _restartOutageUtc = new DateTime(disconnected, DateTimeKind.Utc);
                _restartRecoveryEpoch = configurationEpoch;
            }
        }
        try { _ = await _api.GetVersionAsync(ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch
        {
            _challenger = null;
            await CancelSpeedReviewAsync();
            FailPendingManualSpeed("Mihomo недоступен; повторите замер после подключения.");
            RememberControllerOutage(configurationEpoch);
            ClearLiveRoute();
            Publish(BuildSnapshot(EngineStatus.Waiting, "Ожидание Clash/Mihomo", "API пока недоступен"));
            return;
        }

        var root = await _api.GetProxyAsync(_cfg.RootGroup, ct);
        if (ConfigurationSnapshotStale(configurationEpoch)) return;
        await PollConnectionsAsync(ct);
        if (ConfigurationSnapshotStale(configurationEpoch)) return;
        _availableRoutes = root.All.Where(name => _cfg.SmartRegex.IsMatch(name)).ToArray();
        var managed = root.Now;
        if (!string.IsNullOrEmpty(_bootRecoveryGroup))
        {
            if (configurationEpoch != _bootRecoveryEpoch ||
                DateTime.UtcNow - _bootRecoveryStartedUtc > TimeSpan.FromMinutes(2) ||
                (!string.Equals(managed, _cfg.DirectChoice, StringComparison.Ordinal) &&
                 !string.Equals(managed, _bootRecoveryGroup, StringComparison.Ordinal)))
                _bootRecoveryGroup = "";
            else if (string.Equals(managed, _bootRecoveryGroup, StringComparison.Ordinal))
                _bootRecoveryGroup = "";
            else if (root.All.Contains(_bootRecoveryGroup, StringComparer.Ordinal))
            {
                await _routeChange.WaitAsync(ct);
                try
                {
                    var latest = await _api.GetProxyAsync(_cfg.RootGroup, ct);
                    if (!ConfigurationSnapshotStale(_bootRecoveryEpoch) &&
                        string.Equals(latest.Now, _cfg.DirectChoice, StringComparison.Ordinal) &&
                        latest.All.Contains(_bootRecoveryGroup, StringComparer.Ordinal))
                    {
                        var available = await _api.GetProxyAsync(_bootRecoveryGroup, ct);
                        if (available.All.Count > 0 && !ConfigurationSnapshotStale(_bootRecoveryEpoch))
                        {
                            var restore = _bootRecoveryGroup;
                            // Clash may have changed selection while the group was read.
                            var finalRoot = await _api.GetProxyAsync(_cfg.RootGroup, ct);
                            if (!ConfigurationSnapshotStale(_bootRecoveryEpoch) &&
                                string.Equals(finalRoot.Now, _cfg.DirectChoice, StringComparison.Ordinal) &&
                                finalRoot.All.Contains(restore, StringComparer.Ordinal))
                            {
                                await _api.SetProxyAsync(_cfg.RootGroup, restore, ct);
                                root = await _api.GetProxyAsync(_cfg.RootGroup, ct);
                                managed = root.Now;
                                if (string.Equals(managed, restore, StringComparison.Ordinal))
                                {
                                    _bootRecoveryGroup = "";
                                    _log.Info("RECOVERY", "Restored the previously active Smart route after Windows startup.");
                                }
                            }
                            else { root = finalRoot; managed = finalRoot.Now; }
                        }
                    }
                }
                finally { _routeChange.Release(); }
            }
        }
        if (!string.IsNullOrEmpty(_restartRecoveryGroup))
        {
            if (CanRestoreAfterRestart(_restartRecoveryGroup, managed, _cfg.DirectChoice, root.All,
                    DateTime.UtcNow - _restartOutageUtc, configurationEpoch == _restartRecoveryEpoch))
            {
                await _routeChange.WaitAsync(ct);
                try
                {
                    var latest = await _api.GetProxyAsync(_cfg.RootGroup, ct);
                    var groupToRestore = _restartRecoveryGroup;
                    if (CanRestoreAfterRestart(groupToRestore, latest.Now, _cfg.DirectChoice, latest.All,
                            DateTime.UtcNow - _restartOutageUtc, !ConfigurationSnapshotStale(_restartRecoveryEpoch)))
                    {
                        var available = await _api.GetProxyAsync(groupToRestore, ct);
                        if (available.All.Count > 0 && !ConfigurationSnapshotStale(_restartRecoveryEpoch))
                        {
                            await _api.SetProxyAsync(_cfg.RootGroup, groupToRestore, ct);
                            root = await _api.GetProxyAsync(_cfg.RootGroup, ct);
                            managed = root.Now;
                            if (string.Equals(managed, groupToRestore, StringComparison.Ordinal))
                            {
                                _log.Info("RECOVERY", "Restored the previous Smart route after a brief controller outage.");
                            }
                        }
                    }
                }
                finally { _routeChange.Release(); }
            }
            // A restarting core may briefly serve the previous selection before
            // its profile reload resets the selector. Keep the evidence for a
            // short settling window rather than discarding it on the first OK.
            if (configurationEpoch != _restartRecoveryEpoch ||
                DateTime.UtcNow - _restartOutageUtc > TimeSpan.FromSeconds(12) ||
                (!string.Equals(managed, _restartRecoveryGroup, StringComparison.Ordinal) &&
                 !string.Equals(managed, _cfg.DirectChoice, StringComparison.Ordinal)))
                _restartRecoveryGroup = "";
        }
        if (string.IsNullOrWhiteSpace(managed) || !_cfg.SmartRegex.IsMatch(managed))
        {
            _challenger = null;
            await CancelSpeedReviewAsync();
            FailPendingManualSpeed("Smart-маршрут больше не активен; выберите его снова.");
            if (string.Equals(managed, _cfg.DirectChoice, StringComparison.Ordinal) && !string.IsNullOrEmpty(_lastLiveSmartGroup))
            {
                _recentDirectSmartGroup = _lastLiveSmartGroup;
                _recentDirectUtc = DateTime.UtcNow;
                _recentDirectEpoch = configurationEpoch;
            }
            _lastLiveSmartGroup = "";
            if (string.IsNullOrWhiteSpace(managed))
            {
                await UnconfirmedSelectionAsync("", ct);
                return;
            }
            ClearLiveRoute(managed);
            Publish(BuildSnapshot(EngineStatus.Paused, "Пауза / ручной режим", $"{_cfg.RootGroup} → {managed}"));
            await Maintenance(ct);
            return;
        }

        _lastLiveSmartGroup = managed;

        var group = await _api.GetProxyAsync(managed, ct);
        if (ConfigurationSnapshotStale(configurationEpoch)) return;
        var candidates = group.All.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.Ordinal).ToArray();
        var signature = Hash(string.Join("\n", candidates.OrderBy(x => x, StringComparer.Ordinal)));
        if (_speedReview is { } previousReview && (previousReview.Group != managed || previousReview.Signature != signature))
            await CancelSpeedReviewAsync();
        _currentCandidates = new HashSet<string>(candidates, StringComparer.Ordinal);
        if (candidates.Length == 0)
        {
            _challenger = null;
            FailPendingManualSpeed("В выбранном маршруте больше нет нод.");
            ClearLiveRoute(managed);
            Publish(BuildSnapshot(EngineStatus.Degraded, "Smart-группа пуста", $"{managed} не содержит доступных нод."));
            await Maintenance(ct);
            return;
        }
        var current = group.Now;
        if (!_currentCandidates.Contains(current))
        {
            await UnconfirmedSelectionAsync(managed, ct);
            return;
        }

        var groupChanged = !managed.Equals(PreviousRoute(), StringComparison.Ordinal);
        var membersChanged = !signature.Equals(_state.GroupSignature, StringComparison.Ordinal);
        bool needsBinding = !_state.Nodes.TryGetValue(current, out var cached) || cached.ObservedGroup != managed;
        var latencyBeforeGroupChange = _state.LastLatencyScanUtc;
        if (groupChanged || membersChanged)
        {
            _challenger = null;
            _log.Info("GROUP", $"Managed group: {managed}; nodes={candidates.Length}; current={current}; changed={groupChanged || membersChanged}");
            _state.ManagedGroup = managed;
            _state.GroupSignature = signature;
            _state.CurrentNode = current;
            BindMembers(managed, candidates);
            if (_cfg.InitialBenchmark && candidates.Length > 1 && !_cfg.ManualNodeEnabled && !NetworkBusy())
                await InitialCalibration(managed, candidates, current, ct);

            group = await _api.GetProxyAsync(managed, ct);
            if (ConfigurationSnapshotStale(configurationEpoch)) return;
            if ((await _api.GetProxyAsync(_cfg.RootGroup, ct)).Now != managed)
            {
                await UnconfirmedSelectionAsync("", ct);
                return;
            }
            candidates = group.All.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.Ordinal).ToArray();
            signature = Hash(string.Join("\n", candidates.OrderBy(x => x, StringComparer.Ordinal)));
            _currentCandidates = new HashSet<string>(candidates, StringComparer.Ordinal);
            _state.GroupSignature = signature;
            if (candidates.Length == 0)
            {
                ClearLiveRoute(managed);
                Publish(BuildSnapshot(EngineStatus.Degraded, "Smart-группа пуста", $"{managed} опустела во время калибровки."));
                await Maintenance(ct);
                return;
            }
            current = group.Now;
            if (!_currentCandidates.Contains(current))
            {
                await UnconfirmedSelectionAsync(managed, ct);
                return;
            }
            BindMembers(managed, candidates);
        }
        else if (string.IsNullOrEmpty(_state.CurrentNode) || needsBinding)
            BindMembers(managed, candidates);

        _state.ManagedGroup = managed;
        _state.CurrentNode = current;
        var currentStats = Node(current);
        if (currentStats.StableSinceUtc == default) currentStats.StableSinceUtc = DateTime.UtcNow;

        // Calibration may have scanned the group already. New members otherwise
        // get a first check immediately, even when a periodic scan is not yet due.
        var reviewRevision = Volatile.Read(ref _presetRevision);
        bool refreshForPreset = Volatile.Read(ref _presetReviewPending) != 0 && !_cfg.ManualNodeEnabled && !NetworkBusy();
        bool presetScanDue = refreshForPreset && (_presetScanRevision != reviewRevision || _presetScanGroup != managed);
        if (presetScanDue)
        {
            var scanSnapshot = BuildSnapshot(EngineStatus.Verifying, "Проверяю профиль", "Обновляю задержку и доступность нод перед выбором.");
            scanSnapshot.PresetCheck = PresetCheckPhase.MeasuringLatency;
            Publish(scanSnapshot);
        }
        if (_state.LastLatencyScanUtc == latencyBeforeGroupChange &&
            (presetScanDue || needsBinding || groupChanged || membersChanged || (DateTime.UtcNow - _state.LastLatencyScanUtc).TotalSeconds >= _cfg.LatencyScanIntervalSec))
            await LatencyScan(current, candidates, ct);
        if (presetScanDue) { _presetScanRevision = reviewRevision; _presetScanGroup = managed; }
        if (ConfigurationSnapshotStale(configurationEpoch)) return;
        StartPendingManualSpeed(managed, candidates, configurationEpoch, ct);

        foreach (var n in candidates.Select(Node)) n.Score = n.Alive ? ScoreNode(n, _cfg.CurrentPreset) : 0;
        currentStats = Node(current);
        // Do not consume a user's review request while traffic/game protection
        // prevents acting on it. Retry when the connection is quiet again.
        var reviewAllowed = refreshForPreset && reviewRevision == Volatile.Read(ref _presetRevision) &&
            !_cfg.ManualNodeEnabled && !NetworkBusy() &&
            currentStats.FailStreak < _cfg.FailScansToSwitch &&
            (currentStats.HighLatencyStreak < _cfg.HighLatencyScansToSwitch || IsProtectedGameActive());
        var presetReview = TakePresetReview(ref _presetReviewPending, reviewAllowed);
        if (presetReview && reviewRevision != Volatile.Read(ref _presetRevision))
        {
            Interlocked.Exchange(ref _presetReviewPending, 1);
            presetReview = false;
        }
        if (presetReview)
        {
            await CancelSpeedReviewAsync();
            // The new scoring weights take effect in this tick, not after the
            // old optimizer interval. Never carry challenger votes across presets.
            _lastOptimizerUtc = DateTime.MinValue;
            _challenger = null;
            foreach (var node in candidates.Select(Node)) ResetSpeedDegradation(node);
            _log.Info("PRESET", $"Reviewing {UiText.FriendlyPreset(_cfg.Preset)}: current={current}, score={currentStats.Score:0.0}.");
            if (_cfg.Preset == "Speed" && _cfg.SpeedTestEnabled)
            {
                var live = SelectSpeedReviewNodes(candidates.Select(Node), current,
                    Math.Clamp(_cfg.InitialBenchmarkCandidates, 1, 12), DateTime.UtcNow, _backgroundSpeedAttempts);
                _speedReview = new SpeedReview(managed, signature, reviewRevision, configurationEpoch, live);
            }
        }

        // An explicit manual pin is authoritative for the selected Smart group.
        // Continue telemetry, latency scans and history, but never run automated
        // failover / optimizer / speed-based switches while the pin is active.
        if (ConfigurationSnapshotStale(configurationEpoch)) return;
        if (_cfg.ManualNodeEnabled)
        {
            _challenger = null;
            if (!string.Equals(managed, _cfg.ManualNodeGroup, StringComparison.Ordinal) ||
                !candidates.Contains(_cfg.ManualNodeName, StringComparer.Ordinal))
            {
                await ResumeAutomaticAsync(ct, configurationEpoch);
                if (_cfg.ManualNodeEnabled) return;
                _log.Warn("MANUAL", "Pinned group/node disappeared or route changed; automatic selection resumed.");
            }
            else
            {
                var pinned = _cfg.ManualNodeName;
                if (!string.Equals(current, pinned, StringComparison.Ordinal) &&
                    (DateTime.UtcNow - _lastManualRestoreUtc).TotalSeconds >= 10)
                {
                    _lastManualRestoreUtc = DateTime.UtcNow;
                    await _routeChange.WaitAsync(ct);
                    try
                    {
                        // Recheck under the same semaphore used by automatic Switch().
                        if (ConfigurationSnapshotStale(configurationEpoch) || !_cfg.ManualNodeEnabled ||
                            _cfg.ManualNodeGroup != managed || _cfg.ManualNodeName != pinned) return;
                        var live = await ReadSelectionAsync(managed, ct);
                        if (!live.MatchesGroup || !live.Members.Contains(pinned, StringComparer.Ordinal)) return;
                        if (live.Current != pinned) await _api.SetProxyAsync(managed, pinned, ct);
                        var confirmed = await ReadSelectionAsync(managed, ct);
                        if (!confirmed.MatchesGroup || !_currentCandidates.Contains(confirmed.Current)) return;
                        if (confirmed.Current == pinned && live.Current.Length > 0 && live.Current != pinned)
                            TryStoreHistory(() => _db.AddSwitch(managed, live.Current, pinned, "Восстановление закрепления"), "Manual restore history write");
                        _state.CurrentNode = current = confirmed.Current;
                    }
                    finally { _routeChange.Release(); }
                }
                if (current != pinned)
                {
                    Publish(BuildSnapshot(EngineStatus.Degraded, "Закрепление не подтверждено",
                        $"Сейчас активна «{current}». Сохранён выбор «{pinned}». Проверю закрепление повторно."));
                    await Maintenance(ct);
                    return;
                }
                var manualStats = Node(_state.CurrentNode);
                Publish(BuildSnapshot(manualStats.Alive ? EngineStatus.Healthy : EngineStatus.Degraded,
                    manualStats.Alive ? "Нода выбрана вручную" : "Ручная нода недоступна",
                    presetReview
                        ? $"Профиль «{UiText.FriendlyPreset(_cfg.Preset)}» применён. Нода {pinned} закреплена вручную; автовыбор не переключает сервер."
                        : $"Ручная фиксация: {pinned}. Автопереключение приостановлено; замеры продолжаются."));
                await Maintenance(ct);
                return;
            }
        }

        var status = EngineStatus.Healthy;
        var startingNode = current;
        var plannedPreset = _cfg.Preset;
        var plannedSettings = _cfg.CurrentPreset;
        var optimizerDue = (DateTime.UtcNow - _lastOptimizerUtc).TotalSeconds >= _cfg.OptimizerIntervalSec;
        var mayRecheck = optimizerDue && !presetReview && _speedReview == null && !NetworkBusy() &&
            currentStats.FailStreak < _cfg.FailScansToSwitch &&
            currentStats.HighLatencyStreak < _cfg.HighLatencyScansToSwitch &&
            (DateTime.UtcNow - currentStats.StableSinceUtc).TotalSeconds >= plannedSettings.MinDwellSec;
        var plan = FindProfileCandidate(plannedPreset, plannedSettings, currentStats, candidates, mayRecheck);
        if (plan.Candidate is { } leader && !HasRecentPing(leader, DateTime.UtcNow))
        {
            if (mayRecheck && plan.Enough) await RecheckCandidateAsync(leader, ct);
            if (ConfigurationSnapshotStale(configurationEpoch)) return;
            // Re-rank using updated latency. An unknown probe must never suppress
            // another, recently confirmed contender or count as a failed scan.
            plan = FindProfileCandidate(plannedPreset, plannedSettings, currentStats, candidates);
        }
        // A loss of advantage between optimizer runs breaks the streak as well.
        if (_challenger is { } previous &&
            (!plan.Enough || previous.Candidate != plan.Candidate?.Name || previous.Group != managed ||
             previous.Current != current || previous.Epoch != configurationEpoch || previous.PresetRevision != reviewRevision))
            _challenger = null;
        var presetCheck = PresetCheckPhase.None;
        var decision = presetReview
            ? $"Профиль «{UiText.FriendlyPreset(_cfg.Preset)}» сохранён. Пересчитываю рейтинг нод и проверяю возможность переключения."
            : ExplainCurrent(currentStats, plan, plannedPreset, plannedSettings);

        if (currentStats.FailStreak >= _cfg.FailScansToSwitch)
        {
            _challenger = null;
            await CancelSpeedReviewAsync();
            status = EngineStatus.Verifying;
            var target = BestEligible(candidates, current, hardFailure: true);
            if (target != null)
            {
                decision = $"{current} не отвечает {currentStats.FailStreak} проверки подряд; переход на {target.Name}.";
                if (await Switch(managed, current, target.Name, "confirmed health failure", _cfg.FailureQuarantineSec, ct, emergency: true))
                {
                    status = EngineStatus.Switching;
                    current = target.Name;
                    currentStats = target;
                }
                else
                {
                    status = EngineStatus.Degraded;
                    decision = "Прокси-группа или выбранная нода изменилась во время проверки; автоматическое переключение отменено.";
                }
            }
            else decision = "Текущая нода нестабильна, но подтверждённой живой замены пока нет.";
        }
        else if (currentStats.HighLatencyStreak >= _cfg.HighLatencyScansToSwitch && !IsProtectedGameActive() && !WaitingForConnectionRetry)
        {
            await CancelSpeedReviewAsync();
            status = EngineStatus.Verifying;
            var target = BestEligible(candidates, current, hardFailure: false,
                n => LatencyImprovementEnough(currentStats, n) &&
                     n.Score >= currentStats.Score + _cfg.CurrentPreset.ScoreImproveMin);
            if (target != null)
            {
                decision = $"Высокая задержка держится долго: {currentStats.EwmaLatency:0} → {target.EwmaLatency:0} ms; score {currentStats.Score:0} → {target.Score:0}.";
                if (await Switch(managed, current, target.Name, "sustained latency degradation", _cfg.FailureQuarantineSec / 2, ct, checkLatencyMargin: true))
                {
                    status = EngineStatus.Switching;
                    current = target.Name;
                    currentStats = target;
                }
                else status = EngineStatus.Degraded;
            }
            else status = EngineStatus.Degraded;
        }
        else if (_speedReview is { } speedReview &&
            (speedReview.Remaining.Count > 0 || _backgroundReview != null || NetworkBusy()))
        {
            var busy = NetworkBusy();
            if (!busy) StartNextReviewProbe(speedReview, ct);
            status = EngineStatus.Verifying;
            presetCheck = _backgroundReview != null || !busy
                ? PresetCheckPhase.MeasuringSpeed : PresetCheckPhase.WaitingForTraffic;
            var done = speedReview.Total - speedReview.Remaining.Count - (_backgroundReview != null ? 1 : 0);
            decision = presetCheck == PresetCheckPhase.WaitingForTraffic ? $"Продолжу замеры скорости после снижения нагрузки. Готово {done} из {speedReview.Total}." :
                $"Замеряю скорость отобранных кандидатов: {done} из {speedReview.Total}. Текущая нода остаётся активной.";
        }
        else if (presetReview || _speedReview != null)
        {
            // A deliberate preference change deserves one timely review.
            // Normal hysteresis/dwell stays in force for subsequent periodic
            // optimization; hard failure and sustained bad latency win above.
            _lastOptimizerUtc = DateTime.UtcNow;
            var presetAtReview = _cfg.Preset;
            var finishedSpeedReview = _speedReview;
            _speedReview = null;
            var revision = finishedSpeedReview?.Revision ?? reviewRevision;
            if (finishedSpeedReview != null)
            {
                // A busy network can suspend a review beyond the freshness window.
                var reviewNow = DateTime.UtcNow;
                foreach (var name in finishedSpeedReview.Samples.Keys.ToArray())
                    if (!HasFreshSpeed(Node(name), _cfg.CurrentPreset, reviewNow) ||
                        Node(name).TrustedSpeedEndpoint != finishedSpeedReview.ReferenceEndpoint)
                        finishedSpeedReview.Samples.Remove(name);
            }
            var target = SelectPresetReviewTarget(presetAtReview, candidates.Select(Node).Where(n =>
                    n.Alive && !n.Quarantined && (n.Name == current || n.SuccessStreak >= _cfg.CandidateSuccessStreak)),
                currentStats, _state.LastLatencyScanUtc, finishedSpeedReview?.Samples);
            if (target == null)
                decision = presetAtReview == "Speed" && !_cfg.SpeedTestEnabled
                    ? $"Замеры скорости отключены в настройках. Текущая нода: {current}."
                    : $"Недостаточно свежих замеров для профиля «{UiText.FriendlyPreset(presetAtReview)}». Текущая нода: {current}.";
            else if (NetworkBusy())
            {
                _speedReview = finishedSpeedReview;
                if (finishedSpeedReview == null) Interlocked.Exchange(ref _presetReviewPending, 1);
                status = EngineStatus.Verifying;
                presetCheck = PresetCheckPhase.WaitingForTraffic;
                decision = $"Продолжу проверку профиля, когда снизится нагрузка. Текущая нода: {current}.";
            }
            else if (target.Name != current)
            {
                if (await Switch(managed, current, target.Name,
                    $"profile changed to {presetAtReview}", 0, ct, presetAtReview, revision, freshReview: true))
                {
                    status = EngineStatus.Switching;
                    decision = $"Профиль «{UiText.FriendlyPreset(presetAtReview)}»: {current} → {target.Name}. Mihomo подтвердил смену.";
                    current = target.Name;
                    currentStats = target;
                }
                else
                    decision = !string.Equals(_cfg.Preset, presetAtReview, StringComparison.OrdinalIgnoreCase)
                        ? "Профиль изменён ещё раз во время проверки: старый выбор отменён, выполняется оценка нового профиля."
                        : $"Профиль «{UiText.FriendlyPreset(presetAtReview)}» применён, но Mihomo не подтвердил переход на {target.Name}; оставляю текущую ноду.";
            }
            else
                decision = $"Профиль «{UiText.FriendlyPreset(presetAtReview)}»: текущая нода {current} остаётся лучшей по результатам проверки.";
            if (finishedSpeedReview != null && _speedReview == null)
            {
                if (finishedSpeedReview.Samples.Count > 0) _state.LastSpeedTestUtc = DateTime.UtcNow;
                decision += $" Свежих замеров скорости: {finishedSpeedReview.Samples.Count} из {finishedSpeedReview.Total}.";
            }
            _log.Info("PRESET-REVIEW", decision);
        }
        else if (Volatile.Read(ref _presetReviewPending) != 0 && NetworkBusy())
        {
            status = EngineStatus.Verifying;
            presetCheck = PresetCheckPhase.WaitingForTraffic;
            decision = "Продолжу проверку профиля после снижения нагрузки.";
        }
        else if (optimizerDue)
        {
            _lastOptimizerUtc = DateTime.UtcNow;
            var dwell = (DateTime.UtcNow - currentStats.StableSinceUtc).TotalSeconds;
            var preset = plannedSettings;
            if (dwell >= preset.MinDwellSec)
            {
                var target = plan.Candidate;
                if (target != null && plan.Enough && !NetworkBusy())
                {
                    var wins = (_challenger?.Wins ?? 0) + 1;
                    _challenger = (managed, current, target.Name, configurationEpoch, reviewRevision, wins);
                    decision = $"Кандидат {target.Name} лучше по профилю «{UiText.FriendlyPreset(plannedPreset)}». Подтверждение {wins}/{preset.ChallengerWinsNeeded}.";
                    if (wins >= preset.ChallengerWinsNeeded)
                    {
                        if (await Switch(managed, current, target.Name, "persistent profile advantage", 0, ct,
                                plannedPreset, reviewRevision))
                        {
                            status = EngineStatus.Switching;
                            current = target.Name;
                            currentStats = target;
                            decision = $"Профиль «{UiText.FriendlyPreset(plannedPreset)}»: Mihomo подтвердил переход на {target.Name}.";
                        }
                        else
                        {
                            status = EngineStatus.Suspect;
                            decision = "Смена ноды не подтверждена. Watchdog сверит выбранный маршрут на следующей проверке.";
                        }
                        _challenger = null;
                    }
                    else status = EngineStatus.Suspect;
                }
                else _challenger = null;
            }
        }

        // Do not start an expensive throughput verification in the same tick in which
        // we already switched because of health/latency/score. Let the new route settle first.
        var speedProbed = status != EngineStatus.Switching && presetCheck == PresetCheckPhase.None &&
            !presetReview && _speedReview == null &&
            NoManualSpeedRequested && _cfg.SpeedTestEnabled && ShouldSpeedTest(currentStats) && !NetworkBusy();
        if (speedProbed)
        {
            var switched = await SpeedVerification(managed, candidates, current, ct);
            if (switched)
            {
                status = EngineStatus.Switching;
                current = _state.CurrentNode;
                currentStats = Node(current);
            }
            else if (Node(current).SpeedBadStreak > 0)
            {
                status = EngineStatus.Degraded;
                decision = "Замер показал снижение скорости. Watchdog ждёт подтверждения и подходящей замены.";
            }
        }

        // Fill missing speed values gradually, with a small capped sample and
        // no production selector changes. A failed node is retried later,
        // rather than blocking every other candidate indefinitely.
        if (status != EngineStatus.Switching && !presetReview && _speedReview == null && !speedProbed && _cfg.SpeedTestEnabled &&
            _backgroundSpeedTask == null && NoManualSpeedRequested &&
            ConnectionsCurrent && _connections.Connections.Count > 0 && !NetworkBusy() &&
            (DateTime.UtcNow - _lastBackgroundSpeedUtc).TotalSeconds >= 15)
        {
            var now = DateTime.UtcNow;
            var pending = NextSpeedCandidate(candidates.Select(Node), current, now);
            if (pending != null)
            {
                if (pending.Name != current) _exploreNext = !_exploreNext;
                _lastBackgroundSpeedUtc = now;
                _backgroundSpeedAttempts[pending.Name] = now;
                _backgroundSpeedGroups[SpeedFamily(pending.Name)] = now;
                StartBackgroundSpeed(pending.Name, managed, configurationEpoch, ct);
            }
        }

        // current/currentStats can change during any switch path; evaluate quarantine on
        // the actual production node, not on a stale pre-switch reference.
        current = _state.CurrentNode;
        currentStats = Node(current);
        if (currentStats.Quarantined) status = EngineStatus.Degraded;
        if (status == EngineStatus.Healthy && _state.LastSwitchUtc != default &&
            (DateTime.UtcNow - _state.LastSwitchUtc).TotalSeconds < Math.Min(60, _cfg.CurrentPreset.MinDwellSec))
        {
            status = EngineStatus.Cooldown;
            decision = "Новая нода стабилизируется после переключения. Аварийная смена при отказе остаётся доступной.";
        }
        var snapshot = BuildSnapshot(status, StatusText(status), decision, startingNode == current ? plan.Candidate : null);
        snapshot.PresetCheck = presetCheck;
        if (status == EngineStatus.Verifying && _speedReview is { } activeReview)
        {
            snapshot.StatusText = "Проверяю скорость";
            snapshot.CalibrationTotal = activeReview.Total;
            snapshot.CalibrationDone = activeReview.Total - activeReview.Remaining.Count - (_backgroundReview != null ? 1 : 0);
            snapshot.ProgressText = $"{snapshot.CalibrationDone}/{snapshot.CalibrationTotal}";
        }
        Publish(snapshot);
        await Maintenance(ct);
    }

    private void RememberControllerOutage(int epoch)
    {
        if (string.IsNullOrEmpty(_restartRecoveryGroup) && !string.IsNullOrEmpty(_lastLiveSmartGroup))
        {
            _restartRecoveryGroup = _lastLiveSmartGroup;
            _restartOutageUtc = DateTime.UtcNow;
            _restartRecoveryEpoch = epoch;
        }
    }

    internal static bool CanRestoreAfterRestart(string previous, string current, string defaultDirect,
        IReadOnlyCollection<string> available, TimeSpan outage, bool unchanged) =>
        unchanged && outage >= TimeSpan.Zero && outage <= TimeSpan.FromSeconds(60) &&
        !string.IsNullOrWhiteSpace(previous) && !string.IsNullOrWhiteSpace(defaultDirect) &&
        string.Equals(current, defaultDirect, StringComparison.Ordinal) &&
        available.Contains(previous, StringComparer.Ordinal);

    internal static bool CanRestoreAfterBoot(string previous, DateTime lastSavedUtc, DateTime nowUtc, TimeSpan uptime) =>
        !string.IsNullOrWhiteSpace(previous) && lastSavedUtc != default &&
        uptime >= TimeSpan.Zero && uptime <= TimeSpan.FromMinutes(10) &&
        lastSavedUtc.ToUniversalTime() < nowUtc - uptime - TimeSpan.FromSeconds(2);

    // Spend the existing 15-second slots only. Current baseline comes first.
    // Alternate rotation by family/age and rechecking the strongest unmeasured
    // competitors, so the high scores cannot monopolise all background samples.
    private NodeStats? NextSpeedCandidate(IEnumerable<NodeStats> nodes, string current, DateTime now)
    {
        var pool = nodes.Where(n => IsEligible(n) && HasRecentPing(n, now) &&
            !HasFreshSpeed(n, _cfg.CurrentPreset, now) &&
            (!_backgroundSpeedAttempts.TryGetValue(n.Name, out var stamp) || now - stamp >= TimeSpan.FromMinutes(30)))
            .ToArray();
        if (pool.FirstOrDefault(n => n.Name == current) is { } baseline) return baseline;
        if (!_exploreNext)
            return pool.OrderByDescending(n => n.Score).ThenBy(n => n.LastSpeedMeasurementUtc).FirstOrDefault();
        return pool.OrderBy(n => _backgroundSpeedGroups.TryGetValue(SpeedFamily(n.Name), out var stamp)
                ? stamp : DateTime.MinValue)
            .ThenBy(n => _backgroundSpeedAttempts.TryGetValue(n.Name, out var stamp) ? stamp : DateTime.MinValue)
            .ThenBy(n => n.LastSpeedMeasurementUtc).ThenByDescending(n => n.Score).FirstOrDefault();
    }

    private SpeedCoverage DescribeCoverage(NodeStats[] nodes, string current, PresetConfig preset, DateTime now)
    {
        var root = nodes.FirstOrDefault(n => n.Name == current && n.Alive);
        var source = root != null && HasFreshSpeed(root, preset, now) ? root.TrustedSpeedEndpoint : "";
        int available = 0, fresh = 0, comparable = 0, eligible = 0;
        int missing = 0, approximate = 0, expired = 0, stalePing = 0, quarantined = 0;
        foreach (var n in nodes)
        {
            if (!n.Alive) continue;
            available++;
            if (!HasFreshSpeed(n, preset, now))
            {
                if (n.LastSpeedMbps <= 0) missing++;
                else if (!n.LastSpeedReliable) approximate++;
                else expired++;
                continue;
            }
            fresh++;
            if (n.TrustedSpeedEndpoint != source) continue;
            comparable++;
            if (n.Name != current && n.Quarantined) { quarantined++; continue; }
            if (n.Name != current && n.PingStale) { stalePing++; continue; }
            if (n.Name == current || IsEligible(n)) eligible++;
        }
        return new(nodes.Length, available, fresh, comparable, eligible,
            missing, approximate, expired, stalePing, quarantined, source.Length > 0);
    }

    internal static string[] SelectSpeedReviewNodes(IEnumerable<NodeStats> nodes, string current, int limit,
        DateTime now, IReadOnlyDictionary<string, DateTime> attempts)
    {
        limit = Math.Clamp(limit, 1, 12);
        var live = nodes.Where(n => n.Alive && !n.Quarantined).ToArray();
        var result = new List<string>(limit);
        void Add(IEnumerable<NodeStats> set, int count)
        {
            foreach (var n in set)
            {
                if (result.Count >= limit || count <= 0) break;
                if (!result.Contains(n.Name, StringComparer.Ordinal)) { result.Add(n.Name); count--; }
            }
        }
        Add(live.Where(n => n.Name == current), 1);
        // Keep exploration space for an unmeasured/stale node, and rotate it
        // using actual attempt times so hundreds of nodes remain discoverable.
        int exploration = limit > 2 ? 1 : 0;
        var reference = live.FirstOrDefault(n => n.Name == current)?.TrustedSpeedEndpoint;
        bool Recent(NodeStats n) => n.TrustedSpeedUtc >= now.AddMinutes(-30) && n.SpeedEwmaMbps > 0 &&
            !string.IsNullOrEmpty(n.TrustedSpeedEndpoint);
        Add(live.Where(Recent).OrderByDescending(n => n.TrustedSpeedEndpoint == reference)
            .ThenByDescending(n => n.SpeedEwmaMbps).ThenByDescending(n => n.Score), limit - result.Count - exploration);
        Add(live.Where(n => !Recent(n))
            .OrderBy(n => attempts.TryGetValue(n.Name, out var stamp) ? stamp : DateTime.MinValue)
            .ThenBy(n => n.LastSpeedMeasurementUtc).ThenByDescending(n => n.Score), exploration);
        Add(live.OrderByDescending(n => n.Score), limit - result.Count);
        return result.ToArray();
    }

    private static bool HasFreshSpeed(NodeStats n, PresetConfig p, DateTime now) =>
        double.IsFinite(n.SpeedEwmaMbps) && n.SpeedEwmaMbps > 0 &&
        !string.IsNullOrEmpty(n.TrustedSpeedEndpoint) && n.TrustedSpeedUtc != default &&
        n.TrustedSpeedUtc <= now &&
        n.TrustedSpeedUtc >= now.AddSeconds(-Math.Max(1800, 3L * p.SpeedTestIntervalSec));

    private async Task InitialCalibration(string group, string[] candidates, string current, CancellationToken ct)
    {
        await FinishBackgroundSpeedAsync(cancel: true);
        Publish(BuildSnapshot(EngineStatus.Calibrating, "Калибровка", "Первичный поиск лучшего баланса стабильности, latency и скорости."));
        _log.Info("CAL", $"Initial calibration {group}: {string.Join(", ", candidates)}");
        await LatencyScan(current, candidates, ct);
        var eligible = candidates.Select(Node)
            .Where(n => n.Alive && !n.Quarantined && n.SuccessStreak >= 1)
            .OrderByDescending(n => ScoreNode(n, _cfg.CurrentPreset))
            .ToList();
        var shortlist = eligible.Take(_cfg.InitialBenchmarkCandidates).ToList();

        // Always benchmark the currently selected production node when it is healthy.
        // Otherwise a top-N shortlist could compare only challengers and switch without a
        // fresh throughput baseline for the route the user is actually using.
        var currentStats = eligible.FirstOrDefault(n => n.Name.Equals(current, StringComparison.Ordinal));
        if (currentStats != null && !shortlist.Any(n => n.Name.Equals(current, StringComparison.Ordinal)))
        {
            if (shortlist.Count >= _cfg.InitialBenchmarkCandidates && shortlist.Count > 0)
                shortlist[^1] = currentStats;
            else
                shortlist.Add(currentStats);
        }
        if (shortlist.Count == 0) return;

        // Emergency FIRST, benchmarking SECOND: on a clean install with an
        // already-dead selected node, testing throughput of 5 candidates
        // can take several minutes. Rescue the production route as soon as
        // the initial bulk scan confirms a live replacement. Normal speed
        // benchmarking continues afterwards without blocking connectivity.
        if (!Node(current).Alive)
        {
            var rescue = eligible.OrderByDescending(n => HasRecentPing(n, DateTime.UtcNow))
                .FirstOrDefault(n => !n.Name.Equals(current, StringComparison.Ordinal));
            if (rescue != null)
            {
                _log.Warn("CAL", $"Current route {current} is unavailable at first scan; immediate rescue via {rescue.Name} before benchmarking.");
                if (await Switch(group, current, rescue.Name,
                    "initial calibration emergency failover", _cfg.FailureQuarantineSec, ct, emergency: true))
                    current = rescue.Name;
            }
        }

        var profile = _cfg.Preset;
        var revision = Volatile.Read(ref _presetRevision);
        if (profile is "Latency" or "Gaming" or "Stability")
        {
            var baseline = Node(current);
            var target = SelectPresetReviewTarget(profile, eligible, baseline, _state.LastLatencyScanUtc, null);
            if (target != null && target.Name != current && !NetworkBusy())
                await Switch(group, current, target.Name, "initial profile calibration", 0, ct, profile, revision);
            return;
        }
        if (!_cfg.SpeedTestEnabled) return;
        shortlist = SelectSpeedReviewNodes(eligible, current, _cfg.InitialBenchmarkCandidates,
            DateTime.UtcNow, _backgroundSpeedAttempts).Select(Node).ToList();
        var measured = new List<NodeStats>();
        string? referenceEndpoint = null;
        int done = 0;
        foreach (var n in shortlist)
        {
            ct.ThrowIfCancellationRequested();
            if (!NoManualSpeedRequested || NetworkBusy() || !string.Equals(profile, _cfg.Preset, StringComparison.Ordinal)) break;
            _backgroundSpeedAttempts[n.Name] = DateTime.UtcNow;
            var reading = await SafeSpeed(n.Name, ct, preferredEndpoint: referenceEndpoint);
            if (reading.Measured)
            {
                AcceptSpeed(group, n, reading);
                if (n.Name == current && reading.Reliable) referenceEndpoint = reading.Endpoint;
                if (reading.Reliable && reading.Endpoint == referenceEndpoint) measured.Add(n);
                _log.Info("BENCH", $"{n.Name}: {reading.Mbps:0.##} Mbps; {reading.Endpoint}; reliable={reading.Reliable}");
            }
            done++;
            var s = BuildSnapshot(EngineStatus.Calibrating, "Калибровка", $"Проверено {done}/{shortlist.Count}: {n.Name}");
            s.CalibrationDone = done; s.CalibrationTotal = shortlist.Count; s.ProgressText = $"Тест {done}/{shortlist.Count}: {n.Name}"; Publish(s);
        }
        if (measured.Count == 0 || !measured.Any(n => n.Name == current)) return;

        var max = measured.Max(n => n.LastSpeedMbps);
        var floor = max * _cfg.InitialBenchmarkSpeedFraction;
        var winner = profile == "Speed"
            ? measured.OrderByDescending(n => n.LastSpeedMbps).ThenByDescending(n => n.Score).First()
            : measured.Where(n => n.LastSpeedMbps >= floor)
                .OrderByDescending(n => ScoreNode(n, _cfg.CurrentPreset))
                .ThenBy(n => n.EwmaLatency <= 0 ? 99999 : n.EwmaLatency).First();
        if (profile == "Speed" && winner.LastSpeedMbps < Node(current).LastSpeedMbps * 1.10)
            winner = Node(current);
        _log.Info("CAL", $"Calibration winner {group}: {winner.Name}; speed={winner.LastSpeedMbps:0.##} Mbps; latency~{winner.EwmaLatency:0} ms; floor={floor:0.##} Mbps");
        if (!winner.Name.Equals(current, StringComparison.Ordinal) && !NetworkBusy())
            await Switch(group, current, winner.Name, "initial profile benchmark", 0, ct, profile, revision);
        _state.LastSpeedTestUtc = DateTime.UtcNow;
    }

    private static string[] SelectLatencyScanNodes(IEnumerable<NodeStats> candidates, string current, DateTime now)
    {
        // The current route keeps its normal failover cadence. Previously failed
        // alternatives are retried in small batches, oldest attempt first.
        var (regular, offline) = (new List<string>(), new List<NodeStats>());
        var hasLiveRoute = false;
        foreach (var node in candidates)
        {
            var isCurrent = node.Name.Equals(current, StringComparison.Ordinal);
            hasLiveRoute |= node.Alive && (isCurrent || !node.Quarantined);
            if (isCurrent) regular.Insert(0, node.Name);
            else if (node.Alive || node.TotalFail == 0) regular.Add(node.Name);
            else offline.Add(node);
        }

        regular.AddRange(offline
            .Where(n => !hasLiveRoute || now - n.LastFailureUtc >=
                TimeSpan.FromSeconds(20 << Math.Clamp(n.FailStreak - 1, 0, 3)))
            .OrderBy(n => n.LastFailureUtc)
            .Take(3)
            .Select(n => n.Name));
        return regular.ToArray();
    }

    private async Task LatencyScan(string current, string[] candidates, CancellationToken ct)
    {
        var scanEpoch = Volatile.Read(ref _configurationEpoch);
        var scan = SelectLatencyScanNodes(candidates.Select(Node), current, DateTime.UtcNow);
        int?[] delays;
        try
        {
            _latencyScanRunning = true;
            var batch = await _api.ProbeNodeDelaysAsync(scan, ct);
            delays = batch.Delays;
            if (batch.Error != null)
                _log.Warn("LATENCY", $"Частичный опрос нод: подтверждено {delays.Count(d => d.HasValue)}/{scan.Length}. {batch.Error.GetType().Name}.");
            // A restarting controller can respond 503 before closing the connection.
            if ((batch.Error != null || delays.Any(d => d == 0)) && !delays.Any(d => d > 0))
                _ = await _api.GetVersionAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _log.Warn("LATENCY", "Node delay scan failed: " + ex.Message);
            try { _ = await _api.GetVersionAsync(ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { if (!ConfigurationSnapshotStale(scanEpoch)) RememberControllerOutage(scanEpoch); }
            _state.LastLatencyScanUtc = DateTime.UtcNow;
            return;
        }
        finally { _latencyScanRunning = false; }

        if (ConfigurationSnapshotStale(scanEpoch)) return;
        var now = DateTime.UtcNow;
        _state.LastLatencyScanUtc = now;
        var localHour = DateTime.Now.Hour;
        var refreshAffinity = localHour != _lastHistoryHour || (now - _lastHistoryAffinityUtc).TotalMinutes >= 5;
        for (var i = 0; i < scan.Length; i++)
        {
            if (delays[i] is not int d) continue; // An inconclusive probe is neither success nor failure.
            var name = scan[i];
            var n = Node(name);
            if (d > 0)
            {
                var prev = n.LastLatency;
                var recovering = n.FailStreak > 0 || !n.Alive;
                n.LastLatency = d;
                n.EwmaLatency = n.EwmaLatency <= 0 ? d : .25 * d + .75 * n.EwmaLatency;
                if (prev > 0)
                {
                    var j = Math.Abs(d - prev);
                    n.JitterEwma = n.JitterEwma <= 0 ? j : .25 * j + .75 * n.JitterEwma;
                }
                n.TotalSuccess++; n.SuccessStreak++; n.FailStreak = 0; n.LastSuccessUtc = now; n.Alive = true;
                if (recovering) n.StableSinceUtc = now;
                UpdateRollingReliability(n, true);
                if (n.EwmaLatency >= _cfg.HighLatencyMs) n.HighLatencyStreak++; else n.HighLatencyStreak = 0;
                if (refreshAffinity || recovering) n.HistoryAffinity = TryReadHistoryAffinity(name, localHour, n.HistoryAffinity);
            }
            else
            {
                n.TotalFail++; n.FailStreak++; n.SuccessStreak = 0; n.LastFailureUtc = now; n.Alive = false;
                n.StableSinceUtc = now;
                UpdateRollingReliability(n, false);
                n.HighLatencyStreak = 0;
            }
        }
        if (_backgroundSpeedTask != null && !Node(_backgroundSpeedNode).Alive)
            await FinishBackgroundSpeedAsync(cancel: true);
        if (refreshAffinity)
        {
            _lastHistoryHour = localHour;
            _lastHistoryAffinityUtc = now;
        }
    }


    private double TryReadHistoryAffinity(string node, int localHour, double fallback)
    {
        try { return _db.GetHourlyAffinity(_state.ManagedGroup, node, localHour); }
        catch (Exception ex)
        {
            WarnSqliteThrottled($"History affinity read skipped for {node}: {ex.Message}");
            return fallback;
        }
    }

    private void TryStoreHistory(Action write, string operation)
    {
        try { write(); }
        catch (Exception ex) { WarnSqliteThrottled($"{operation} skipped: {ex.Message}"); }
    }

    private void StoreLogEvent(AppEvent value)
    {
        try { _db.AddEvent(value); }
        catch (Exception ex) { WarnSqliteEmergencyThrottled("Event history write skipped: " + ex.Message); }
    }

    private void WarnSqliteThrottled(string message)
    {
        if (!TakeSqliteWarningSlot()) return;
        _log.Warn("SQLITE", message);
    }

    private void WarnSqliteEmergencyThrottled(string message)
    {
        if (!TakeSqliteWarningSlot()) return;
        Paths.EmergencyWrite("SQLITE " + message);
    }

    private bool TakeSqliteWarningSlot()
    {
        lock (_sqliteWarningGate)
        {
            var now = DateTime.UtcNow;
            if ((now - _lastSqliteWarningUtc).TotalSeconds < 30) return false;
            _lastSqliteWarningUtc = now;
            return true;
        }
    }

    private void UpdateRollingReliability(NodeStats n, bool success)
    {
        var x = success ? 1.0 : 0.0;
        var dt = Math.Max(1.0, _cfg.LatencyScanIntervalSec);
        static double Alpha(double dtSec, double halfLifeSec) => 1.0 - Math.Exp(-Math.Log(2.0) * dtSec / halfLifeSec);
        var a10 = Alpha(dt, 600.0);
        var a1h = Alpha(dt, 3600.0);
        var a24 = Alpha(dt, 86400.0);
        n.Reliability10m += a10 * (x - n.Reliability10m);
        n.Reliability1h += a1h * (x - n.Reliability1h);
        n.Reliability24h += a24 * (x - n.Reliability24h);
    }

    private double ScoreNode(NodeStats n, PresetConfig p, string? referenceEndpoint = null)
    {
        if (n.Quarantined) return -100;
        var reliability = Math.Clamp(n.Reliability, 0, 1);
        var lat = n.EwmaLatency > 0 ? n.EwmaLatency : 999;
        var latency = 1.0 / (1.0 + Math.Pow(lat / Math.Max(20.0, p.TargetLatencyMs), 1.35));
        var jitter = 1.0 / (1.0 + Math.Pow(Math.Max(0, n.JitterEwma) / Math.Max(10.0, p.JitterBadMs), 1.4));
        var now = DateTime.UtcNow;
        referenceEndpoint ??= _state.Nodes.TryGetValue(_state.CurrentNode, out var reference) &&
            HasFreshSpeed(reference, p, now) ? reference.TrustedSpeedEndpoint : "";
        bool comparableSpeed = HasFreshSpeed(n, p, now) && referenceEndpoint == n.TrustedSpeedEndpoint;
        var speed = comparableSpeed ? 1.0 - Math.Exp(-n.SpeedEwmaMbps / Math.Max(20.0, p.SpeedReferenceMbps)) : .25;
        var stableSeconds = n.StableSinceUtc == default ? 0 : (DateTime.UtcNow - n.StableSinceUtc).TotalSeconds;
        var stability = Math.Clamp(stableSeconds / 1800.0, 0, 1);
        var history = Math.Clamp(n.HistoryAffinity, 0, 1);
        var totalWeight = p.ReliabilityWeight + p.LatencyWeight + p.JitterWeight + p.SpeedWeight + p.StabilityWeight + p.HistoryWeight;
        var raw = (reliability*p.ReliabilityWeight + latency*p.LatencyWeight + jitter*p.JitterWeight + speed*p.SpeedWeight + stability*p.StabilityWeight + history*p.HistoryWeight) / Math.Max(.001,totalWeight);
        var penalty = 0.0;
        penalty += Math.Min(.55, n.FailStreak * .22);
        if (n.LastFailureUtc != default)
        {
            var mins = (DateTime.UtcNow - n.LastFailureUtc).TotalMinutes;
            if (mins < 15) penalty += .25 * (1 - mins / 15.0);
        }
        if (_cfg.Preset is "Speed" or "Balanced" && comparableSpeed && n.SpeedBadStreak > 0)
            penalty += Math.Min(.25, n.SpeedBadStreak * .10);
        if (_cfg.Preset.Equals("Gaming", StringComparison.OrdinalIgnoreCase) && comparableSpeed && n.SpeedEwmaMbps < p.GamingMinMbps) penalty += .20;
        return Math.Clamp((raw - penalty) * 100.0, 0, 100);
    }

    // Side-effect-free regression examples against the actual production
    // ScoreNode formula. No Mihomo calls, route changes or state writes.
    internal bool ExerciseBalancedRankingForSelfTest()
    {
        var p = PresetConfig.CreateDefaults()["Balanced"];
        var now = DateTime.UtcNow;
        var stable = new NodeStats
        {
            Name = "stable-balanced", EwmaLatency = 65, JitterEwma = 7,
            SpeedEwmaMbps = 180, LastSpeedMbps = 180,
            Reliability10m = .99, Reliability1h = .98, Reliability24h = .97,
            HistoryAffinity = .70, StableSinceUtc = now.AddHours(-2),
            SuccessStreak = 10, Alive = true, TotalSuccess = 120
        };
        var ultraFastButUnreliable = new NodeStats
        {
            Name = "unstable-speed", EwmaLatency = 12, JitterEwma = 3,
            SpeedEwmaMbps = 500, LastSpeedMbps = 500,
            Reliability10m = .25, Reliability1h = .40, Reliability24h = .50,
            HistoryAffinity = .55, StableSinceUtc = now.AddSeconds(-10),
            FailStreak = 3, LastFailureUtc = now.AddSeconds(-25), TotalFail = 60
        };
        var slowAndLaggy = new NodeStats
        {
            Name = "slow-laggy", EwmaLatency = 350, JitterEwma = 75,
            SpeedEwmaMbps = 15, LastSpeedMbps = 15,
            Reliability10m = .99, Reliability1h = .98, Reliability24h = .97,
            HistoryAffinity = .60, StableSinceUtc = now.AddHours(-2), TotalSuccess = 120
        };
        var unknownSpeed = stable.CloneForSnapshot();
        unknownSpeed.SpeedEwmaMbps = 0;
        unknownSpeed.LastSpeedMbps = 0;
        foreach (var node in new[] { stable, ultraFastButUnreliable, slowAndLaggy })
        { node.TrustedSpeedEndpoint = "fixture"; node.TrustedSpeedUtc = now; }
        var winnerScore = ScoreNode(stable, p, "fixture");
        return double.IsFinite(winnerScore) &&
               winnerScore > ScoreNode(ultraFastButUnreliable, p, "fixture") &&
               winnerScore > ScoreNode(slowAndLaggy, p, "fixture") &&
               winnerScore > ScoreNode(unknownSpeed, p, "fixture") &&
               winnerScore >= 0 && winnerScore <= 100;
    }

    private bool HasRecentPing(NodeStats n, DateTime now) =>
        n.LastSuccessUtc != default && n.LastSuccessUtc <= now &&
        now - n.LastSuccessUtc <= TimeSpan.FromSeconds(Math.Max(15, 2L * _cfg.LatencyScanIntervalSec));

    private async Task<bool> RecheckCandidateAsync(NodeStats candidate, CancellationToken ct)
    {
        var epoch = Volatile.Read(ref _configurationEpoch);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromMilliseconds(Math.Clamp(_cfg.LatencyTimeoutMs, 500, 2500)));
        try
        {
            var delay = await _api.MeasureNodeLatencyAsync(candidate.Name, limit.Token);
            if (ConfigurationSnapshotStale(epoch) || !candidate.Alive || candidate.Quarantined) return false;
            // This targeted recheck validates eligibility only. It must not
            // create extra success votes or reset quarantine/failure counters.
            candidate.LastSuccessUtc = DateTime.UtcNow;
            candidate.LastLatency = candidate.EwmaLatency = delay;
            candidate.Score = ScoreNode(candidate, _cfg.CurrentPreset);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _log.Info("LATENCY", $"Контрольный пинг {candidate.Name} не подтверждён ({ex.GetType().Name}). Плановая смена отложена.");
            return false;
        }
    }

    private bool IsEligible(NodeStats n)
    {
        if (!n.Alive || n.Quarantined || n.SuccessStreak < _cfg.CandidateSuccessStreak) return false;
        if (n.LastSwitchAwayUtc != default)
        {
            if ((DateTime.UtcNow - n.LastSwitchAwayUtc).TotalSeconds < _cfg.ReentryHoldSec) return false;
            if (n.SuccessStreak < _cfg.ReentrySuccessScans) return false;
        }
        return true;
    }

    private NodeStats? BestEligible(string[] candidates, string exclude, bool hardFailure,
        Func<NodeStats, bool>? additionalRequirement = null)
    {
        var list = candidates.Where(n => !n.Equals(exclude, StringComparison.Ordinal)).Select(Node)
            .Where(n => hardFailure ? (n.Alive && !n.Quarantined && n.SuccessStreak >= 1) : IsEligible(n))
            .Where(n => additionalRequirement is null || additionalRequirement(n))
            .OrderByDescending(n => HasRecentPing(n, DateTime.UtcNow))
            .ThenByDescending(n => ScoreNode(n, _cfg.CurrentPreset)).ToList();
        return list.FirstOrDefault();
    }

    private (NodeStats? Candidate, bool Enough, bool HasBaseline) FindProfileCandidate(
        string preset, PresetConfig settings, NodeStats current, string[] candidates, bool includeStale = false)
    {
        var now = DateTime.UtcNow;
        var oldestSpeedSample = now.AddSeconds(-Math.Max(1800, 3L * settings.SpeedTestIntervalSec));
        if (preset == "Speed" && (!current.Alive || !HasFreshSpeed(current, settings, now))) return (null, false, false);
        if (PresetNodeRanking.Rank(preset, current, fresh: false, oldestSpeedSample: oldestSpeedSample) is not { } baseline)
            return (null, false, false);
        NodeStats? best = null;
        (double Primary, double Tie) bestRank = baseline;
        bool enough = false;
        foreach (var name in candidates)
        {
            if (name == current.Name) continue;
            var node = Node(name);
            if (!IsEligible(node) || (!includeStale && !HasRecentPing(node, now)) ||
                (preset == "Speed" && (!HasFreshSpeed(node, settings, now) ||
                    node.TrustedSpeedEndpoint != current.TrustedSpeedEndpoint)) ||
                PresetNodeRanking.Rank(preset, node, fresh: false, oldestSpeedSample: oldestSpeedSample) is not { } rank ||
                rank.CompareTo(baseline) <= 0) continue;
            bool meets = PresetNodeRanking.MeetsMargin(preset, settings, baseline, rank);
            if (best != null && (enough && !meets || enough == meets && rank.CompareTo(bestRank) <= 0)) continue;
            best = node;
            bestRank = rank;
            enough = meets;
        }
        return (best, enough, true);
    }

    private static NodeStats? SelectPresetReviewTarget(string preset, IEnumerable<NodeStats> nodes,
        NodeStats current, DateTime scan, IReadOnlyDictionary<string, double>? speeds)
    {
        if (preset == "Speed" && (speeds == null || !speeds.ContainsKey(current.Name) ||
            string.IsNullOrEmpty(current.TrustedSpeedEndpoint))) return null;
        var winner = nodes.Where(n => preset == "Speed"
                ? n.TrustedSpeedEndpoint == current.TrustedSpeedEndpoint
                : scan != default && n.LastSuccessUtc == scan)
            .Select(n => (Node: n, Rank: PresetNodeRanking.Rank(preset, n, fresh: true, speeds)))
            .Where(entry => entry.Rank.HasValue)
            .OrderByDescending(entry => entry.Rank).ThenByDescending(entry => entry.Node.Name == current.Name)
            .ThenByDescending(entry => entry.Node.Score).Select(entry => entry.Node).FirstOrDefault();
        if (preset == "Speed" && winner != null && speeds != null &&
            speeds[winner.Name] < speeds[current.Name] * 1.10) return current;
        return winner;
    }

    private bool LatencyImprovementEnough(NodeStats current, NodeStats target)
    {
        if (current.EwmaLatency <= 0 || target.EwmaLatency <= 0) return false;
        var absolute = current.EwmaLatency - target.EwmaLatency;
        var ratio = target.EwmaLatency / current.EwmaLatency;
        return absolute >= _cfg.LatencyImproveMinMs || ratio <= _cfg.LatencyImproveRatio;
    }

    private (double up, double down) EffectiveRates()
    {
        var (up, down, online) = _telemetry.Rates();
        if (online) return (up, down);
        return ConnectionsCurrent ? (_fallbackUpMbps, _fallbackDownMbps) : (0d, 0d);
    }

    // Passive game-session detection from the already-polled Mihomo connections.
    // No Windows process enumeration, traffic injection, or expensive extra probes.
    // Failure recovery deliberately bypasses this protection.
    private bool IsProtectedGameActive()
    {
        if (!ConnectionsCurrent || string.IsNullOrWhiteSpace(_cfg.ProtectedGameProcesses)) return false;
        var names = _cfg.ProtectedGameProcesses.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (names.Length == 0) return false;
        return _connections.Connections.Any(c =>
            !string.IsNullOrWhiteSpace(c.Process) &&
            names.Any(name => string.Equals(Path.GetFileName(c.Process), name, StringComparison.OrdinalIgnoreCase)));
    }

    private bool NetworkBusy()
    {
        // Give a failed poll two short retries. Never freeze recovery on stale game/traffic data.
        if (WaitingForConnectionRetry) return true;
        if (IsProtectedGameActive()) return true;
        var (up, down) = EffectiveRates();
        return Math.Max(up, down) >= _cfg.SpeedTestSkipIfTrafficMbps;
    }

    private static bool HasActiveRoute(ConnectionInfo c, string node, string group) =>
        (!string.IsNullOrEmpty(node) && c.ChainNodes.Contains(node, StringComparer.Ordinal)) ||
        (!string.IsNullOrEmpty(group) && c.ChainNodes.Contains(group, StringComparer.Ordinal));

    private bool ShouldSpeedTest(NodeStats current)
    {
        if (!current.Alive) return false;
        var interval = SpeedVerificationIntervalSec(_cfg, current);
        if ((DateTime.UtcNow - _state.LastSpeedTestUtc).TotalSeconds < interval) return false;
        if (_cfg.SpeedTestOnlyWhenActive)
        {
            if (!ConnectionsCurrent || _connections.Connections.Count == 0) return false;
            var active = _connections.Connections.Any(c => HasActiveRoute(c, current.Name, _state.ManagedGroup));
            if (!active) return false;
        }
        return true;
    }

    // A confirmed first drop deserves a short follow-up, not another full
    // 3–5 minute interval. Do not retry endlessly after inconclusive evidence.
    private static int SpeedVerificationIntervalSec(AppConfig config, NodeStats current) =>
        config.Preset is "Speed" or "Balanced" && current.SpeedBadStreak > 0 &&
        current.SpeedBadStreak < config.SpeedBadRoundsToSwitch
            ? 15 : Math.Max(60, config.CurrentPreset.SpeedTestIntervalSec);

    private static void ResetSpeedDegradation(NodeStats node)
    {
        node.SpeedBadStreak = 0;
        node.SpeedBadBaselineMbps = 0;
    }

    private static bool RecordSpeedVerification(NodeStats node, SpeedProbeReading reading,
        AppConfig config, bool allowThroughputSwitch, out double baseline)
    {
        // Keep the pre-drop reference until the sequence finishes. A bad
        // reading still updates displayed/trusted statistics, but must not
        // lower its own threshold for the next confirmation.
        var sameEndpoint = !string.IsNullOrEmpty(node.TrustedSpeedEndpoint) &&
            node.TrustedSpeedEndpoint == reading.Endpoint;
        baseline = sameEndpoint && node.SpeedBadStreak > 0 && node.SpeedBadBaselineMbps > 0
            ? node.SpeedBadBaselineMbps
            : node.SpeedHistory.Count > 0 ? Median(node.SpeedHistory.TakeLast(6).ToArray()) : node.SpeedEwmaMbps;
        if (reading.Measured) AddSpeed(node, reading);
        if (!allowThroughputSwitch || !reading.Measured || !reading.Reliable)
        {
            ResetSpeedDegradation(node);
            return false;
        }
        var bad = reading.Mbps < config.SpeedAbsoluteMinMbps ||
            (sameEndpoint && baseline >= 20 && reading.Mbps < baseline * config.SpeedBadRelative);
        if (!bad) { ResetSpeedDegradation(node); return false; }
        if (node.SpeedBadStreak == 0) node.SpeedBadBaselineMbps = sameEndpoint ? baseline : 0;
        node.SpeedBadStreak++;
        return node.SpeedBadStreak >= config.SpeedBadRoundsToSwitch;
    }

    private async Task<bool> SpeedVerification(string group, string[] candidates, string current, CancellationToken ct)
    {
        await FinishBackgroundSpeedAsync(cancel: true);
        _state.LastSpeedTestUtc = DateTime.UtcNow;
        var cur = Node(current);
        var expectedSteps = Math.Max(2, 2 + _cfg.SpeedCandidateTests);
        PublishProgress(EngineStatus.Verifying, "Проверяю скорость", $"Контроль текущей ноды {current}.", 0, expectedSteps);
        var previousEndpoint = cur.TrustedSpeedEndpoint;
        var profile = _cfg.Preset;
        var revision = Volatile.Read(ref _presetRevision);
        var reading = await SafeSpeed(current, ct, shortSample: profile is not ("Speed" or "Balanced"),
            preferredEndpoint: string.IsNullOrEmpty(previousEndpoint) ? null : previousEndpoint);
        var speed = reading.Mbps;
        PublishProgress(EngineStatus.Verifying, "Проверяю скорость", $"{current}: {speed:0.##} Mbps.", 1, expectedSteps);
        // Measure the confirmation interval from completion of the sample.
        _state.LastSpeedTestUtc = DateTime.UtcNow;
        bool allowThroughputSwitch = (profile is "Speed" or "Balanced") &&
            string.Equals(profile, _cfg.Preset, StringComparison.Ordinal) &&
            revision == Volatile.Read(ref _presetRevision);
        var confirmedDrop = RecordSpeedVerification(cur, reading, _cfg, allowThroughputSwitch, out var baseline);
        if (reading.Measured) StoreAcceptedSpeed(group, cur, reading);
        if (!reading.Measured || !reading.Reliable || !allowThroughputSwitch) return false;
        _log.Info("SPEED", $"{current}: {speed:0.##} Mbps; baseline~{baseline:0.##}; badStreak={cur.SpeedBadStreak}");
        if (!confirmedDrop) return false;

        var challengers = candidates.Where(x => !x.Equals(current, StringComparison.Ordinal)).Select(Node).Where(IsEligible)
            .OrderByDescending(n => n.Score).Take(_cfg.SpeedCandidateTests).ToList();
        // Speed is a qualifying floor, never the ONLY criterion for the
        // final production route. Prefer the best balanced score among all
        // candidates that demonstrably recover throughput.
        var required = Math.Max(_cfg.SpeedRecoveryMinMbps, speed * _cfg.SpeedCandidateMinGainRatio);
        NodeStats? best = null; double bestSpeed = 0; double bestScore = double.NegativeInfinity;
        int checkedCandidates = 0;
        foreach (var n in challengers)
        {
            if (!NoManualSpeedRequested || NetworkBusy()) break;
            var candidate = await SafeSpeed(n.Name, ct, preferredEndpoint: reading.Endpoint);
            var v = candidate.Mbps;
            checkedCandidates++;
            PublishProgress(EngineStatus.Verifying, "Сравниваю скорость кандидатов", $"{n.Name}: {v:0.##} Mbps", 1 + checkedCandidates, expectedSteps);
            if (!candidate.Measured) continue;
            AcceptSpeed(group, n, candidate);
            if (!candidate.Reliable || candidate.Endpoint != reading.Endpoint) continue;
            var candidateScore = ScoreNode(n, _cfg.CurrentPreset);
            n.Score = candidateScore;
            _log.Info("BENCH", $"Candidate {n.Name}: {v:0.##} Mbps; balanced score={candidateScore:0.0}");
            if (v >= required && (profile == "Speed" ? v > bestSpeed : candidateScore > bestScore))
            {
                bestScore = candidateScore; bestSpeed = v; best = n;
            }
        }
        if (best != null)
        {
            var reason = $"sustained throughput drop {speed:0.##}→{bestSpeed:0.##} Mbps";
            if (NetworkBusy() || !await Switch(group, current, best.Name, reason, _cfg.SpeedQuarantineSec, ct, profile, revision))
                return false;

            // Verify the winner after the real selector switch. A probe can occasionally be
            // optimistic due to a transient route/cache condition; rollback prevents replacing
            // a merely slow node with a genuinely worse one.
            if (_cfg.PostSwitchValidationDelaySec > 0)
                await Task.Delay(TimeSpan.FromSeconds(_cfg.PostSwitchValidationDelaySec), ct);
            PublishProgress(EngineStatus.Verifying, "Проверяю переключение", $"Контрольный тест {best.Name} после switch.", expectedSteps - 1, expectedSteps);
            var validationReading = await SafeSpeed(best.Name, ct, preferredEndpoint: reading.Endpoint);
            var validation = validationReading.Mbps;
            PublishProgress(EngineStatus.Verifying, "Проверяю переключение", $"{best.Name}: {validation:0.##} Mbps после switch.", expectedSteps, expectedSteps);
            if (validationReading.Measured) AcceptSpeed(group, best, validationReading);
            if (validationReading.Reliable && validationReading.Endpoint == reading.Endpoint)
            {
                var minExpected = Math.Max(_cfg.SpeedRecoveryMinMbps, bestSpeed * _cfg.PostSwitchMinExpectedFraction);
                if (validation < minExpected && speed >= _cfg.SpeedRecoveryMinMbps)
                {
                    _log.Warn("SPEED", $"Post-switch validation failed for {best.Name}: {validation:0.##} Mbps < {minExpected:0.##}; rolling back to {current}.");
                    cur.QuarantineUntilUtc = DateTime.MinValue;
                    await Switch(group, best.Name, current, $"rollback: candidate validation {validation:0.##} Mbps", Math.Min(300, _cfg.SpeedQuarantineSec), ct);
                    return false;
                }
            }
            ResetSpeedDegradation(cur);
            return true;
        }
        return false;
    }

    private async Task<SpeedProbeReading> SafeSpeed(string node, CancellationToken ct, bool shortSample = false,
        bool refine = false, string? preferredEndpoint = null)
    {
        if (!Node(node).Alive) return default;
        try
        {
            _automaticProbeRunning = true;
            var epoch = Volatile.Read(ref _configurationEpoch);
            var route = _state.ManagedGroup;
            var reading = await _api.MeasureSpeedReadingAsync(node, ct, shortSample, refine: refine,
                preferredEndpoint: preferredEndpoint, expectedRoute: route,
                stillCurrent: () => !ConfigurationSnapshotStale(epoch) && _state.ManagedGroup == route);
            if (!reading.Measured) WarnSpeedFailure(node, "недостаточно данных для замера");
            return reading;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { WarnSpeedFailure(node, MihomoClient.SpeedFailureReason(ex)); return default; }
        finally { _automaticProbeRunning = false; }
    }

    private sealed class ManualSpeedFailureException(string message, Exception inner) : IOException(message, inner) { }

    private async Task<SpeedProbeReading> MeasureManualSpeedAsync(ManualSpeedRequest request, int epoch, CancellationToken ct)
    {
        var node = request.Node;
        try
        {
            if (!Node(node).Alive) throw new InvalidDataException("Нода больше не отвечает на проверку доступности");
            Interlocked.Exchange(ref request.StartedAt, Environment.TickCount64);
            return await _api.MeasureSpeedReadingAsync(node, ct, manualSample: true, expectedRoute: request.Group,
                stage: text => request.Stage = text,
                stillCurrent: () => !ConfigurationSnapshotStale(epoch) && _state.ManagedGroup == request.Group);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            var reason = MihomoClient.SpeedFailureReason(ex);
            WarnSpeedFailure(node, reason);
            throw new ManualSpeedFailureException("Скорость не измерена: " + reason, ex);
        }
        finally
        {
            request.Stage = "Завершаю проверку";
            Interlocked.Exchange(ref request.StartedAt, 0);
        }
    }

    private void WarnSpeedFailure(string node, string reason)
    {
        int repeats = 0;
        lock (_speedFailures)
        {
            long now = Environment.TickCount64;
            if (_speedFailures.TryGetValue(reason, out var entry))
            {
                if (now - entry.LastReport < 120_000)
                {
                    _speedFailures[reason] = (entry.LastReport, entry.Repeats + 1);
                    return;
                }
                repeats = entry.Repeats;
            }
            _speedFailures[reason] = (now, 0);
        }
        var count = repeats > 0 ? $" Повторных предупреждений за этот период: {repeats}." : "";
        _log.Warn("SPEED", $"{node}: {reason}{count}");
    }

    internal static string SpeedFamily(string name) =>
        System.Text.RegularExpressions.Regex.Replace(name, @"\s+\(\d+\)$", "");

    private void FailPendingManualSpeed(string message)
    {
        ManualSpeedRequest? pending;
        lock (_manualSpeedGate) { pending = _pendingManualSpeed; _pendingManualSpeed = null; }
        pending?.Completion.TrySetException(new InvalidOperationException(message));
    }

    private void StartPendingManualSpeed(string group, string[] candidates, int epoch, CancellationToken ct,
        Func<string, CancellationToken, Task<double>>? testProbe = null)
    {
        if (_backgroundSpeedTask != null) return;
        ManualSpeedRequest? request;
        lock (_manualSpeedGate)
        {
            request = _pendingManualSpeed;
            _pendingManualSpeed = null;
            _runningManualSpeed = request;
            if (request != null) _manualSpeedWake.Wait(0);
        }
        if (request == null) return;
        if (request.Token.IsCancellationRequested) { lock (_manualSpeedGate) _runningManualSpeed = null; request.Completion.TrySetCanceled(request.Token); return; }
        if (!string.Equals(group, request.Group, StringComparison.Ordinal) || !candidates.Contains(request.Node, StringComparer.Ordinal))
        {
            lock (_manualSpeedGate) _runningManualSpeed = null;
            request.Completion.TrySetException(new InvalidOperationException("Маршрут или список нод изменился. Выберите ноду заново."));
            return;
        }
        if (!Node(request.Node).Alive)
        {
            lock (_manualSpeedGate) _runningManualSpeed = null;
            request.Completion.TrySetException(new InvalidOperationException("Нода недоступна. Замер можно запустить, когда она снова ответит."));
            return;
        }
        _backgroundSpeedNode = request.Node; _backgroundSpeedGroup = group; _backgroundSpeedEpoch = epoch;
        _backgroundSpeedCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, request.Token);
        var sample = testProbe != null ? FixtureSpeedAsync(testProbe(request.Node, _backgroundSpeedCancellation.Token))
            : MeasureManualSpeedAsync(request, epoch, _backgroundSpeedCancellation.Token);
        _backgroundSpeedTask = TrackBackgroundSpeedAsync(sample);
    }

    private static async Task<SpeedProbeReading> FixtureSpeedAsync(Task<double> sample) =>
        SpeedProbeReading.Fixture(await sample.ConfigureAwait(false));

    private async Task<SpeedProbeReading> TrackBackgroundSpeedAsync(Task<SpeedProbeReading> sample)
    {
        var value = await sample.ConfigureAwait(false);
        Interlocked.Exchange(ref _backgroundSpeedCompletedUtcTicks, DateTime.UtcNow.Ticks);
        return value;
    }

    private void StartBackgroundSpeed(string node, string group, int epoch, CancellationToken ct,
        Func<string, CancellationToken, Task<double>>? testProbe = null, bool refine = false, string? preferredEndpoint = null)
    {
        _backgroundSpeedNode = node;
        _backgroundSpeedGroup = group;
        _backgroundSpeedEpoch = epoch;
        _backgroundSpeedCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = _backgroundSpeedCancellation.Token;
        if (preferredEndpoint == null && _state.Nodes.TryGetValue(_state.CurrentNode, out var current) &&
            HasFreshSpeed(current, _cfg.CurrentPreset, DateTime.UtcNow))
            preferredEndpoint = current.TrustedSpeedEndpoint;
        _backgroundSpeedTask = TrackBackgroundSpeedAsync(testProbe != null
            ? FixtureSpeedAsync(testProbe(node, token)) : SafeSpeed(node, token, shortSample: true,
                refine: refine, preferredEndpoint: preferredEndpoint));
    }

    private void StartNextReviewProbe(SpeedReview review, CancellationToken ct,
        Func<string, CancellationToken, Task<double>>? testProbe = null)
    {
        if (_backgroundSpeedTask != null || !NoManualSpeedRequested) return;
        while (review.Remaining.TryDequeue(out var name))
        {
            var node = Node(name);
            if (!node.Alive || node.Quarantined) continue;
            _backgroundSpeedAttempts[name] = DateTime.UtcNow;
            StartBackgroundSpeed(name, review.Group, review.Epoch, ct, testProbe,
                refine: true, preferredEndpoint: review.ReferenceEndpoint);
            _backgroundReview = review;
            return;
        }
    }

    private async Task CancelSpeedReviewAsync()
    {
        _speedReview = null;
        if (_backgroundReview != null) await FinishBackgroundSpeedAsync(cancel: true);
    }

    // Only the engine loop updates node statistics. The background task touches
    // the dedicated probe selector, never the production selector or state.
    // Foreground probes cancel and join it before using the same listener.
    private async Task FinishBackgroundSpeedAsync(bool cancel, bool persist = true)
    {
        var task = _backgroundSpeedTask;
        if (task == null || (!cancel && !task.IsCompleted)) return;
        if (cancel) _backgroundSpeedCancellation?.Cancel();
        var node = _backgroundSpeedNode;
        var group = _backgroundSpeedGroup;
        var epoch = _backgroundSpeedEpoch;
        var review = _backgroundReview;
        var manual = _runningManualSpeed;
        _backgroundSpeedTask = null;
        try
        {
            var sample = await task;
            if (manual?.Token.IsCancellationRequested == true)
            {
                manual.Completion.TrySetCanceled(manual.Token);
                return;
            }
            if (!cancel && sample.Measured && epoch == Volatile.Read(ref _configurationEpoch) &&
                string.Equals(group, _state.ManagedGroup, StringComparison.Ordinal) && _currentCandidates.Contains(node) && Node(node).Alive)
            {
                var stats = Node(node);
                AddSpeed(stats, sample);
                var completedTicks = Interlocked.Read(ref _backgroundSpeedCompletedUtcTicks);
                if (completedTicks > 0)
                {
                    stats.LastSpeedMeasurementUtc = new DateTime(completedTicks, DateTimeKind.Utc);
                    if (sample.Reliable) stats.TrustedSpeedUtc = stats.LastSpeedMeasurementUtc;
                }
                if (persist) StoreAcceptedSpeed(group, stats, sample);
                if (manual != null && persist) SaveState();
                stats.Score = ScoreNode(stats, _cfg.CurrentPreset);
                if (review != null && ReferenceEquals(review, _speedReview) && sample.Reliable)
                {
                    if (node == _state.CurrentNode) review.ReferenceEndpoint = sample.Endpoint;
                    if (sample.Endpoint == review.ReferenceEndpoint) review.Samples[node] = sample.Mbps;
                }
                else
                    _log.Info("BENCH", $"Sample {node}: {sample.Mbps:0.##} Mbps; {sample.Endpoint}; reliable={sample.Reliable}; {sample.Bytes} bytes.");
                manual?.Completion.TrySetResult(sample.Mbps);
            }
            else if (manual != null) manual.Completion.TrySetException(new InvalidOperationException(
                cancel ? "Замер прерван, чтобы не задерживать переключение маршрута." :
                !sample.Measured ? "Скорость не измерена: нода или тестовый адрес не ответили. Попробуйте позже." :
                "Маршрут или список нод изменился во время замера. Повторите проверку."));
        }
        catch (OperationCanceledException) { manual?.Completion.TrySetCanceled(); }
        catch (ManualSpeedFailureException ex) when (manual != null)
        {
            if (cancel) manual.Completion.TrySetException(new InvalidOperationException("Замер прерван, чтобы не задерживать переключение маршрута."));
            else manual.Completion.TrySetException(ex);
        }
        finally
        {
            lock (_manualSpeedGate) _runningManualSpeed = null;
            Interlocked.Exchange(ref _backgroundSpeedCompletedUtcTicks, 0);
            _backgroundSpeedCancellation?.Dispose();
            _backgroundSpeedCancellation = null;
            _backgroundReview = null;
            _backgroundSpeedNode = "";
            _backgroundSpeedGroup = "";
        }
    }

    internal async Task<bool> ExerciseManualSpeedForSelfTestAsync()
    {
        if (_loopTask != null || _backgroundSpeedTask != null) return false;
        var savedState = _state; var savedCandidates = _currentCandidates;
        try
        {
            _state = new PersistentState { ManagedGroup = "fixture", CurrentNode = "node" };
            _currentCandidates = new HashSet<string>(StringComparer.Ordinal) { "node" };
            var offline = new ManualSpeedRequest("fixture", "node", CancellationToken.None,
                new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously));
            lock (_manualSpeedGate) _pendingManualSpeed = offline;
            StartPendingManualSpeed("fixture", ["node"], Volatile.Read(ref _configurationEpoch), CancellationToken.None,
                (_, _) => throw new InvalidOperationException("An offline node reached the speed probe."));
            if (!offline.Completion.Task.IsFaulted || _backgroundSpeedTask != null) return false;
            _ = offline.Completion.Task.Exception;
            Node("node").Alive = true;
            using var cancel = new CancellationTokenSource();
            var queued = new ManualSpeedRequest("fixture", "node", cancel.Token,
                new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously));
            lock (_manualSpeedGate) _pendingManualSpeed = queued;
            var deferred = new SpeedReview("fixture", "fixture", 0, Volatile.Read(ref _configurationEpoch), ["node"]);
            StartNextReviewProbe(deferred, CancellationToken.None, (_, _) =>
                throw new InvalidOperationException("Automatic test overtook a queued manual measurement."));
            if (deferred.Remaining.Count != 1 || !ManualSpeedStatus.Contains("В очереди")) return false;
            cancel.Cancel();
            StartPendingManualSpeed("fixture", ["node"], deferred.Epoch, CancellationToken.None,
                (_, _) => throw new InvalidOperationException("Cancelled manual test started a transfer."));
            if (!queued.Completion.Task.IsCanceled || _backgroundSpeedTask != null || !NoManualSpeedRequested) return false;
            var request = new ManualSpeedRequest("fixture", "node", CancellationToken.None,
                new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously));
            lock (_manualSpeedGate) _pendingManualSpeed = request;
            StartPendingManualSpeed("fixture", ["node"], Volatile.Read(ref _configurationEpoch), CancellationToken.None,
                (_, _) => Task.FromResult(42.0));
            // A completed manual transfer must beat a long polling interval.
            await WaitForNextTickAsync(TimeSpan.FromSeconds(30), CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(2));
            await FinishBackgroundSpeedAsync(false, persist: false);
            if (await request.Completion.Task != 42.0 || Node("node").LastSpeedMbps != 42.0 ||
                Node("node").LastSpeedMeasurementUtc == default || _state.CurrentNode != "node") return false;
            var failed = new ManualSpeedRequest("fixture", "node", CancellationToken.None,
                new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously));
            lock (_manualSpeedGate) _pendingManualSpeed = failed;
            StartPendingManualSpeed("fixture", ["node"], Volatile.Read(ref _configurationEpoch), CancellationToken.None,
                (_, _) => Task.FromException<double>(new ManualSpeedFailureException("Тестовая группа: HTTP 503", new IOException())));
            await FinishBackgroundSpeedAsync(false, persist: false);
            if (!failed.Completion.Task.IsFaulted ||
                failed.Completion.Task.Exception?.InnerException?.Message != "Тестовая группа: HTTP 503" ||
                Node("node").LastSpeedMbps != 42.0) return false;
            var wrong = new ManualSpeedRequest("other", "node", CancellationToken.None,
                new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously));
            lock (_manualSpeedGate) _pendingManualSpeed = wrong;
            StartPendingManualSpeed("fixture", ["node"], Volatile.Read(ref _configurationEpoch), CancellationToken.None);
            if (!wrong.Completion.Task.IsFaulted || _backgroundSpeedTask != null) return false;
            _ = wrong.Completion.Task.Exception;
            var interrupted = new ManualSpeedRequest("fixture", "node", CancellationToken.None,
                new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously));
            lock (_manualSpeedGate) _pendingManualSpeed = interrupted;
            StartPendingManualSpeed("fixture", ["node"], Volatile.Read(ref _configurationEpoch), CancellationToken.None,
                (_, _) => Task.FromResult(99.0));
            await FinishBackgroundSpeedAsync(true, persist: false);
            if (!interrupted.Completion.Task.IsFaulted || Node("node").LastSpeedMbps != 42.0) return false;
            _ = interrupted.Completion.Task.Exception;
            var stale = new ManualSpeedRequest("fixture", "node", CancellationToken.None,
                new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously));
            lock (_manualSpeedGate) _pendingManualSpeed = stale;
            StartPendingManualSpeed("fixture", ["node"], Volatile.Read(ref _configurationEpoch), CancellationToken.None,
                (_, _) => Task.FromResult(88.0));
            _currentCandidates.Clear();
            await FinishBackgroundSpeedAsync(false, persist: false);
            var refused = stale.Completion.Task.IsFaulted && Node("node").LastSpeedMbps == 42.0;
            _ = stale.Completion.Task.Exception;
            if (!refused) return false;
            _currentCandidates.UnionWith(["node", "slow", "unreachable"]);
            Node("slow").Alive = true;
            var review = new SpeedReview("fixture", "fixture", 1, Volatile.Read(ref _configurationEpoch), ["node", "unreachable", "slow"]);
            _speedReview = review;
            var attempted = new List<string>();
            Task<double> Sample(string name, CancellationToken _)
            {
                attempted.Add(name);
                return Task.FromResult(name == "node" ? 37.0 : 76.0);
            }
            StartNextReviewProbe(review, CancellationToken.None, Sample);
            StartNextReviewProbe(review, CancellationToken.None, Sample);
            if (attempted.Count != 1) return false;
            await FinishBackgroundSpeedAsync(false, persist: false);
            StartNextReviewProbe(review, CancellationToken.None, Sample);
            await FinishBackgroundSpeedAsync(false, persist: false);
            if (!attempted.SequenceEqual(["node", "slow"]) || review.Remaining.Count != 0 ||
                review.Samples["node"] != 37 || review.Samples["slow"] != 76 || _state.CurrentNode != "node") return false;
            _speedReview = new SpeedReview("fixture", "fixture", 2, review.Epoch, ["slow"]);
            StartNextReviewProbe(_speedReview, CancellationToken.None, Sample);
            await CancelSpeedReviewAsync();
            return _speedReview == null && _backgroundSpeedTask == null && Node("slow").LastSpeedMbps == 76;
        }
        finally
        {
            lock (_manualSpeedGate) { _pendingManualSpeed = null; _runningManualSpeed = null; }
            await CancelSpeedReviewAsync();
            _state = savedState; _currentCandidates = savedCandidates;
        }
    }

    private void StoreAcceptedSpeed(string group, NodeStats n, SpeedProbeReading reading)
    {
        var id = Guid.NewGuid();
        TryStoreHistory(() => _db.AddSpeedTest(id, n.LastSpeedMeasurementUtc, group, n.Name, reading), "Speed test history write");
    }

    private void AcceptSpeed(string group, NodeStats n, SpeedProbeReading reading)
    {
        AddSpeed(n, reading);
        StoreAcceptedSpeed(group, n, reading);
    }

    private static void AddSpeed(NodeStats n, SpeedProbeReading reading)
    {
        if (!reading.Measured) return;
        var now = DateTime.UtcNow;
        n.LastSpeedMbps = reading.Mbps;
        n.LastSpeedMeasurementUtc = now;
        n.LastSpeedEndpoint = reading.Endpoint;
        n.LastSpeedReliable = reading.Reliable;
        if (!reading.Reliable) return;
        if (n.TrustedSpeedEndpoint != reading.Endpoint)
        {
            n.SpeedHistory.Clear(); n.SpeedEwmaMbps = 0; ResetSpeedDegradation(n);
        }
        n.TrustedSpeedEndpoint = reading.Endpoint;
        n.TrustedSpeedUtc = now;
        n.SpeedEwmaMbps = n.SpeedEwmaMbps <= 0 ? reading.Mbps : .35*reading.Mbps + .65*n.SpeedEwmaMbps;
        n.SpeedHistory.Add(reading.Mbps);
        while (n.SpeedHistory.Count > 12) n.SpeedHistory.RemoveAt(0);
    }

    private static bool IsSwitchStillAuthorized(
        bool manualPinned, string expectedGroup, string liveRootGroup,
        string from, string liveNode, string to, IEnumerable<string> liveCandidates)
    {
        return !manualPinned &&
               !string.IsNullOrWhiteSpace(to) &&
               !string.Equals(from, to, StringComparison.Ordinal) &&
               string.Equals(expectedGroup, liveRootGroup, StringComparison.Ordinal) &&
               string.Equals(from, liveNode, StringComparison.Ordinal) &&
               liveCandidates.Contains(to, StringComparer.Ordinal);
    }

    private static bool TakePresetReview(ref int pending, bool allowed) =>
        allowed && Interlocked.Exchange(ref pending, 0) != 0;

    internal static bool RunVerifiedSwitchSelfTest()
    {
        var nodes = new[] { "CI fast A", "CI stable B" };
        var pending = 1;
        var now = new DateTime(2026, 11, 16, 10, 0, 0, DateTimeKind.Utc);
        var current = new NodeStats { Name = "current", TotalFail = 5, FailStreak = 2, LastFailureUtc = now };
        var live = new NodeStats { Name = "live", Alive = true };
        var fresh = new NodeStats { Name = "new" };
        var recent = new NodeStats { Name = "recent", TotalFail = 8, FailStreak = 4, LastFailureUtc = now.AddSeconds(-120) };
        var due = Enumerable.Range(1, 4).Select(i => new NodeStats
        {
            Name = "retry" + i, TotalFail = 2, FailStreak = 2, LastFailureUtc = now.AddMinutes(-i)
        }).ToArray();
        if (!SelectLatencyScanNodes([live, recent, .. due, fresh, current], current.Name, now)
                .SequenceEqual(["current", "live", "new", "retry4", "retry3", "retry2"]) ||
            !SelectLatencyScanNodes([current, recent], current.Name, now).SequenceEqual(["current", "recent"])) return false;
        recent.Alive = true;
        if (!SelectLatencyScanNodes([recent, current], current.Name, now).SequenceEqual(["current", "recent"])) return false;
        if (!CanRestoreAfterBoot("Smart", now.AddMinutes(-3), now, TimeSpan.FromMinutes(1)) ||
            CanRestoreAfterBoot("Smart", now.AddSeconds(-20), now, TimeSpan.FromMinutes(1)) ||
            CanRestoreAfterBoot("Smart", now.AddHours(-1), now, TimeSpan.FromMinutes(11)) ||
            CanRestoreAfterBoot("", now.AddHours(-1), now, TimeSpan.FromMinutes(1))) return false;
        if (SpeedFamily("VLESS Plafi (20)") != "VLESS Plafi" ||
            SpeedFamily("VLESS Plafi 20") != "VLESS Plafi 20") return false;
        if (TakePresetReview(ref pending, false) || pending != 1 ||
            !TakePresetReview(ref pending, true) || pending != 0 ||
            TakePresetReview(ref pending, true)) return false;
        var oldNode = new NodeStats { Name = "current", LastLatency = 42, JitterEwma = 2, TotalSuccess = 5, LastSuccessUtc = now, Score = 95 };
        var lowPing = new NodeStats { Name = "low-ping", LastLatency = 15, JitterEwma = 30, TotalSuccess = 5, LastSuccessUtc = now, Score = 50 };
        var steady = new NodeStats { Name = "steady", LastLatency = 35, JitterEwma = 1, TotalSuccess = 5, LastSuccessUtc = now, Score = 60 };
        var stale = new NodeStats { Name = "stale", LastLatency = 1, LastSuccessUtc = now.AddMinutes(-1), Score = 100 };
        NodeStats[] review = [oldNode, lowPing, steady, stale];
        foreach (var node in review) { node.TrustedSpeedEndpoint = "fixture"; node.TrustedSpeedUtc = now; }
        var speeds = new Dictionary<string, double> { [oldNode.Name] = 80, [lowPing.Name] = 150, [steady.Name] = 100 };
        if (SelectPresetReviewTarget("Latency", review, oldNode, now, null) != lowPing ||
            SelectPresetReviewTarget("Gaming", review, oldNode, now, null) != steady ||
            SelectPresetReviewTarget("Balanced", review, oldNode, now, null) != oldNode ||
            SelectPresetReviewTarget("Speed", review, oldNode, now, speeds) != lowPing ||
            SelectPresetReviewTarget("Speed", review, oldNode, now, null) != null) return false;
        oldNode.EwmaLatency = oldNode.LastLatency;
        lowPing.EwmaLatency = lowPing.LastLatency;
        steady.EwmaLatency = steady.LastLatency;
        steady.JitterEwma = 0.5;
        oldNode.JitterEwma = 12;
        oldNode.SpeedEwmaMbps = 80;
        oldNode.LastSpeedMeasurementUtc = now;
        lowPing.SpeedEwmaMbps = 150;
        lowPing.LastSpeedMeasurementUtc = now.AddHours(-4);
        lowPing.TrustedSpeedUtc = lowPing.LastSpeedMeasurementUtc;
        var settings = new AppConfig().CurrentPreset;
        bool Wins(string preset, NodeStats target) => PresetNodeRanking.Rank(preset, oldNode, fresh: false) is { } before &&
            PresetNodeRanking.Rank(preset, target, fresh: false) is { } after &&
            PresetNodeRanking.MeetsMargin(preset, settings, before, after);
        if (!Wins("Latency", lowPing) || Wins("Gaming", lowPing) || !Wins("Gaming", steady) ||
            !Wins("Stability", steady) || Wins("Balanced", steady) ||
            PresetNodeRanking.Rank("Speed", lowPing, fresh: false, oldestSpeedSample: now.AddHours(-1)) != null ||
            !Wins("Speed", lowPing)) return false;
        // A 400-node group must not become a 400-download quick review.
        var fleet = Enumerable.Range(0, 400).Select(i => new NodeStats
        {
            Name = "node" + i, Alive = true, Score = 400-i,
            TrustedSpeedEndpoint = i < 10 ? "fixture" : "",
            TrustedSpeedUtc = i < 10 ? now : default,
            SpeedEwmaMbps = i < 10 ? i + 10 : 0
        }).ToArray();
        var attempted = new Dictionary<string, DateTime>();
        var firstReview = SelectSpeedReviewNodes(fleet, "node0", 5, now, attempted);
        if (firstReview.Length != 5 || firstReview[0] != "node0" ||
            firstReview.Distinct().Count() != 5 || !firstReview.Contains("node10")) return false;
        attempted["node10"] = now;
        if (!SelectSpeedReviewNodes(fleet, "node0", 5, now, attempted).Contains("node11")) return false;
        var evidence = new NodeStats();
        AddSpeed(evidence, new SpeedProbeReading(100, "A", true, 1048576, .08));
        AddSpeed(evidence, new SpeedProbeReading(5, "B", false, 262144, .001));
        if (evidence.LastSpeedMbps != 5 || evidence.LastSpeedReliable ||
            evidence.SpeedEwmaMbps != 100 || evidence.TrustedSpeedEndpoint != "A" || evidence.SpeedHistory.Count != 1) return false;
        AddSpeed(evidence, new SpeedProbeReading(80, "B", true, 1048576, .1));
        if (evidence.SpeedEwmaMbps != 80 || evidence.TrustedSpeedEndpoint != "B" || evidence.SpeedHistory.Count != 1) return false;
        lowPing.TrustedSpeedEndpoint = "other";
        if (SelectPresetReviewTarget("Speed", review, oldNode, now, speeds) != steady) return false;

        // A 100 -> 40 -> 40 Mbps drop used to be hidden by the median
        // changing from 100 to 70 after the first bad measurement.
        var cfg = new AppConfig { Preset = "Speed" };
        var degradation = new NodeStats { Alive = true };
        AddSpeed(degradation, SpeedProbeReading.Fixture(100));
        if (RecordSpeedVerification(degradation, SpeedProbeReading.Fixture(40), cfg, true, out var beforeDrop) ||
            beforeDrop != 100 || degradation.SpeedBadStreak != 1 ||
            SpeedVerificationIntervalSec(cfg, degradation) != 15) return false;
        if (!RecordSpeedVerification(degradation, SpeedProbeReading.Fixture(40), cfg, true, out var repeatedBaseline) ||
            repeatedBaseline != 100 || degradation.SpeedBadStreak != 2 ||
            SpeedVerificationIntervalSec(cfg, degradation) != 180) return false;
        if (RecordSpeedVerification(degradation, SpeedProbeReading.Fixture(95), cfg, true, out _) ||
            degradation.SpeedBadStreak != 0 || degradation.SpeedBadBaselineMbps != 0) return false;
        AddSpeed(degradation, new SpeedProbeReading(100, "other", true, 1048576, .08));
        if (RecordSpeedVerification(degradation, new SpeedProbeReading(40, "other", true, 1048576, .1), cfg, true, out _) ||
            SpeedVerificationIntervalSec(cfg, degradation) != 15) return false;
        if (RecordSpeedVerification(degradation, default, cfg, true, out _) ||
            degradation.SpeedBadStreak != 0 || SpeedVerificationIntervalSec(cfg, degradation) != 180) return false;
        cfg.Preset = "Balanced";
        degradation.SpeedBadStreak = 1;
        if (SpeedVerificationIntervalSec(cfg, degradation) != 15) return false;
        cfg.Preset = "Gaming";
        if (SpeedVerificationIntervalSec(cfg, degradation) != 900 ||
            RecordSpeedVerification(degradation, SpeedProbeReading.Fixture(5), cfg, false, out _) ||
            degradation.SpeedBadStreak != 0) return false;
        return IsSwitchStillAuthorized(false, "Relay-Smart", "Relay-Smart",
                   "CI fast A", "CI fast A", "CI stable B", nodes) &&
               !IsSwitchStillAuthorized(true, "Relay-Smart", "Relay-Smart",
                   "CI fast A", "CI fast A", "CI stable B", nodes) &&
               !IsSwitchStillAuthorized(false, "Relay-Smart", "Manual-Root",
                   "CI fast A", "CI fast A", "CI stable B", nodes) &&
               !IsSwitchStillAuthorized(false, "Relay-Smart", "Relay-Smart",
                   "CI fast A", "CI stable B", "CI stable B", nodes) &&
               !IsSwitchStillAuthorized(false, "Relay-Smart", "Relay-Smart",
                   "CI fast A", "CI fast A", "Deleted-Node", nodes) &&
               !IsSwitchStillAuthorized(false, "Relay-Smart", "Relay-Smart",
                   "CI fast A", "CI fast A", "CI fast A", nodes);
    }

    // A switch counts as successful ONLY when Mihomo reports the requested node.
    // The route semaphore serializes manual pin/unpin and automated changes.
    // Re-check the live root and physical node after acquiring the semaphore:
    // UI selections and third-party Clash Verge actions can race a long scan.
    private async Task<bool> Switch(string group, string from, string to, string reason, int quarantineSec, CancellationToken ct,
        string? expectedPreset = null, int? expectedRevision = null, bool freshReview = false,
        bool emergency = false, bool checkLatencyMargin = false)
    {
        if (string.IsNullOrWhiteSpace(to) || from.Equals(to, StringComparison.Ordinal)) return false;
        if (!emergency && !HasRecentPing(Node(to), DateTime.UtcNow))
        {
            // A benchmark may have outlasted the last health scan. Never hold
            // the route-change lock while waiting for a health check.
            if (!await RecheckCandidateAsync(Node(to), ct)) return false;
            if (checkLatencyMargin &&
                (!LatencyImprovementEnough(Node(from), Node(to)) ||
                 Node(to).Score < Node(from).Score + _cfg.CurrentPreset.ScoreImproveMin)) return false;
        }
        await _routeChange.WaitAsync(ct);
        try
        {
            if (_cfg.ManualNodeEnabled) return false;
            var root = await _api.GetProxyAsync(_cfg.RootGroup, ct);
            if (!string.Equals(root.Now, group, StringComparison.Ordinal))
            {
                _log.Info("SWITCH", "Root Smart group changed externally; stale automatic switch cancelled.");
                return false;
            }
            var live = await _api.GetProxyAsync(group, ct);
            if (!IsSwitchStillAuthorized(_cfg.ManualNodeEnabled, group, root.Now,
                from, live.Now, to, live.All))
            {
                _log.Info("SWITCH", "Current node or candidates changed externally; stale automatic switch cancelled.");
                return false;
            }

            // A slower review must never override a newer user preset.
            if (expectedPreset is not null &&
                (!string.Equals(_cfg.Preset, expectedPreset, StringComparison.OrdinalIgnoreCase) ||
                 expectedRevision is int revision && revision != Volatile.Read(ref _presetRevision)))
            {
                _log.Info("PRESET-REVIEW", "Preset changed during Mihomo validation; stale profile switch cancelled.");
                return false;
            }
            _log.Info("SWITCH-REQUEST", $"{from} → {to}; reason={reason}");
            await _api.SetProxyAsync(group, to, ct);
            var confirmed = await _api.GetProxyAsync(group, ct);
            if (!string.Equals(confirmed.Now, to, StringComparison.Ordinal))
            {
                _log.Warn("SWITCH", $"Mihomo did not confirm new node {to}; observed {confirmed.Now}. Keeping engine state unchanged.");
                return false;
            }

            // Event history and success indicators must describe only an
            // ACKNOWLEDGED selector change, not a requested PUT.
            _log.Info("SWITCH", $"Confirmed {from} → {to}; reason={reason}");
            _challenger = null;
            var switchedUtc = DateTime.UtcNow;
            if (expectedPreset != null)
                _lastProfileSwitch = new(group, expectedPreset, Node(from).CloneForSnapshot(), Node(to).CloneForSnapshot(),
                    freshReview, switchedUtc);
            if (quarantineSec > 0) Node(from).QuarantineUntilUtc = switchedUtc.AddSeconds(quarantineSec);
            Node(from).LastSwitchAwayUtc = switchedUtc;
            Node(to).StableSinceUtc = switchedUtc;
            _state.LastSwitchUtc = switchedUtc;
            _state.LastSwitchFrom = from; _state.LastSwitchTo = to;
            _state.LastSwitchReason = reason; _state.CurrentNode = to;
            TryStoreHistory(() => _db.AddSwitch(group, from, to, reason), "Switch history write");
            if (_cfg.CloseOldConnectionsOnSwitch) await CloseManagedConnections(from, group, ct);
            SaveState();
            return true;
        }
        finally { _routeChange.Release(); }
    }

    private static bool BelongsToOldManagedRoute(ConnectionInfo item, string oldNode, string group) =>
        !string.IsNullOrWhiteSpace(item.Id) &&
        item.ChainNodes.Contains(oldNode, StringComparer.Ordinal) &&
        item.ChainNodes.Contains(group, StringComparer.Ordinal);

    internal static bool RunConnectionScopeSelfTest()
    {
        var response = "{\"connections\":[" +
            "{\"id\":\"other\",\"chains\":[\"Server 10\",\"Relay-Smart\"]}," +
            "{\"id\":\"ours\",\"chains\":[\"Server 1\",\"Relay-Smart\"]}," +
            "{\"id\":\"wrong-group\",\"chains\":[\"Server 1\",\"Relay-Smart-Backup\"]}," +
            "{\"id\":\"\",\"chains\":[\"Server 1\",\"Relay-Smart\"]}" +
            "]}";
        using var json = JsonDocument.Parse(response);
        var items = ConnectionsSnapshot.FromJson(json.RootElement).Connections;
        var similar = new ConnectionInfo { ChainNodes = new[] { "Server 10", "Relay-Smart-Backup" } };
        return items.Count == 4 &&
               !HasActiveRoute(similar, "Server 1", "Relay-Smart") &&
               !HasActiveRoute(new ConnectionInfo(), "Server 1", "Relay-Smart") &&
               HasActiveRoute(items[0], "Server 1", "Relay-Smart") &&
               HasActiveRoute(items[2], "Server 1", "Relay-Smart") &&
               TrafficObservation.Classify("third", "VPN", "DIRECT") == MainTrafficRoute.Other &&
               TrafficObservation.Classify("", "VPN", "DIRECT") == MainTrafficRoute.Unknown &&
               new TrafficObservation(MainTrafficRoute.Direct, DateTime.UtcNow).Current(false, 2000) == MainTrafficRoute.Unknown &&
               !BelongsToOldManagedRoute(items[0], "Server 1", "Relay-Smart") &&
               BelongsToOldManagedRoute(items[1], "Server 1", "Relay-Smart") &&
               !BelongsToOldManagedRoute(items[2], "Server 1", "Relay-Smart") &&
               !BelongsToOldManagedRoute(items[3], "Server 1", "Relay-Smart") &&
               items[0].Chain == "Server 10 → Relay-Smart";
    }

    // Old sessions may number in the thousands. Never hold the engine's
    // route-change semaphore (or stall network health scans) indefinitely.
    // Close only a bounded set of exact old-node sessions; the rest are left
    // for Mihomo to drain naturally rather than disrupting unrelated routes.
    private async Task CloseManagedConnections(string oldNode, string group, CancellationToken ct)
    {
        const int maxDeletes = 24;
        using var cleanupDeadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cleanupDeadline.CancelAfter(TimeSpan.FromSeconds(3));
        int closed = 0;
        try
        {
            var c = await _api.GetConnectionsAsync(cleanupDeadline.Token);
            foreach (var x in c.Connections)
            {
                if (closed >= maxDeletes || cleanupDeadline.IsCancellationRequested) break;
                if (!BelongsToOldManagedRoute(x, oldNode, group)) continue;
                try { await _api.DeleteConnectionAsync(x.Id, cleanupDeadline.Token); closed++; }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (OperationCanceledException) when (cleanupDeadline.IsCancellationRequested) { break; }
                catch { }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) when (cleanupDeadline.IsCancellationRequested) { }
        catch (Exception ex) { _log.Warn("CONNECTIONS", "Old-route drain was skipped: " + ex.Message); }
        if (closed > 0) _log.Info("CONNECTIONS", $"Closed {closed} exact old-route connections (max {maxDeletes}; 3-second budget).");
    }

    private async Task PollConnectionsAsync(CancellationToken ct)
    {
        if ((DateTime.UtcNow - _lastConnectionPollUtc).TotalSeconds >= 2)
        {
            _lastConnectionPollUtc = DateTime.UtcNow;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromMilliseconds(1250));
                var next = await _api.GetConnectionsAsync(timeout.Token);
                var now = DateTime.UtcNow;
                if (ConnectionsCurrent)
                {
                    var sec = (now - _lastConnectionTotalsUtc).TotalSeconds;
                    if (sec > .25 && next.DownloadTotal >= _lastConnectionDownloadTotal && next.UploadTotal >= _lastConnectionUploadTotal)
                    {
                        _fallbackDownMbps = (next.DownloadTotal - _lastConnectionDownloadTotal) * 8.0 / sec / 1_000_000.0;
                        _fallbackUpMbps = (next.UploadTotal - _lastConnectionUploadTotal) * 8.0 / sec / 1_000_000.0;
                    }
                }
                else
                {
                    if (_lastConnectionTotalsUtc != default && _connectionFailureUtc == default) Interlocked.Increment(ref _connectionEpoch);
                    _fallbackDownMbps = _fallbackUpMbps = 0;
                }
                _connectionFailureUtc = default;
                _lastConnectionTotalsUtc = now;
                _lastConnectionDownloadTotal = next.DownloadTotal;
                _lastConnectionUploadTotal = next.UploadTotal;
                _connections = next;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { InvalidateConnections(); }
        }
    }

    private async Task Maintenance(CancellationToken ct)
    {
        if ((DateTime.UtcNow - _lastModePollUtc).TotalSeconds >= 3)
        {
            _lastModePollUtc = DateTime.UtcNow;
            var beforePoll = MainTraffic;
            try
            {
                var allElse = await _api.GetProxyAsync(_cfg.AllElseGroup, ct);
                ObserveTraffic(allElse.Now, beforePoll);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { ObserveTraffic("", beforePoll); }
            try
            {
                using var configs = await _api.GetConfigsAsync(ct);
                if (configs.RootElement.TryGetProperty("mode", out var m) && m.ValueKind == JsonValueKind.String) _mihomoMode = m.GetString() ?? "rule";
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { }
        }
        if ((DateTime.UtcNow - _lastProviderPollUtc).TotalSeconds >= _cfg.ProviderPollSec)
        {
            _lastProviderPollUtc = DateTime.UtcNow;
            await ProviderCheck(ct);
        }
        // Long checks or an external route change may have overtaken the tick.
        // Confirm both selectors before writing a batch, never once per node.
        bool due = (DateTime.UtcNow - _lastSampleUtc).TotalSeconds >= _cfg.SampleIntervalSec ||
            (DateTime.UtcNow - _lastFleetSampleUtc).TotalSeconds >= _cfg.FleetSampleIntervalSec;
        bool canSample = due && await ConfirmSampleRouteAsync(ct);
        if (canSample && (DateTime.UtcNow - _lastSampleUtc).TotalSeconds >= _cfg.SampleIntervalSec)
        {
            _lastSampleUtc = DateTime.UtcNow;
            var (up, down) = EffectiveRates();
            if (!string.IsNullOrWhiteSpace(_state.CurrentNode) && _state.Nodes.TryGetValue(_state.CurrentNode, out var n))
                TryStoreHistory(() => _db.AddSample(_state.ManagedGroup, n, up, down, Snapshot.Status.ToString()), "Current-node sample write");
        }
        if (canSample && (DateTime.UtcNow - _lastFleetSampleUtc).TotalSeconds >= _cfg.FleetSampleIntervalSec)
        {
            _lastFleetSampleUtc = DateTime.UtcNow;
            foreach (var n in _state.Nodes.Values.Where(n => n.Alive && _currentCandidates.Contains(n.Name)))
            {
                if (n.Name.Equals(_state.CurrentNode, StringComparison.Ordinal)) continue;
                TryStoreHistory(() => _db.AddSample(_state.ManagedGroup, n, 0, 0, "fleet"), "Fleet sample write");
            }
        }
        if ((DateTime.UtcNow - _state.LastSaveUtc).TotalSeconds >= _cfg.StateSaveIntervalSec) SaveState();
        if ((DateTime.UtcNow - _lastCleanupUtc).TotalHours >= 6)
        {
            _lastCleanupUtc = DateTime.UtcNow;
            try { _db.Cleanup(_cfg.HistoryRetentionDays); } catch { }
        }
    }

    private async Task<bool> ConfirmSampleRouteAsync(CancellationToken ct)
    {
        var epoch = Volatile.Read(ref _configurationEpoch);
        var group = _state.ManagedGroup;
        if (ConfigurationSnapshotStale(epoch) || !_currentCandidates.Contains(_state.CurrentNode) ||
            string.IsNullOrEmpty(group) || !_cfg.SmartRegex.IsMatch(group)) return false;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(1));
        try
        {
            var membership = await _api.GetProxyAsync(group, limit.Token);
            if (membership.Now != _state.CurrentNode || !_currentCandidates.SetEquals(membership.All)) return false;
            return (await _api.GetProxyAsync(_cfg.RootGroup, limit.Token)).Now == group &&
                !ConfigurationSnapshotStale(epoch);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { return false; } // Leave a gap rather than misattribute measurements.
    }

    private async Task ProviderCheck(CancellationToken ct)
    {
        try
        {
            using var d = await _api.GetProvidersAsync(ct);
            if (!d.RootElement.TryGetProperty("providers", out var providers) || providers.ValueKind != JsonValueKind.Object) return;
            var parts = new List<string>();
            foreach (var p in providers.EnumerateObject())
            {
                var names = new List<string>();
                if (p.Value.TryGetProperty("proxies", out var arr) && arr.ValueKind == JsonValueKind.Array)
                    foreach (var x in arr.EnumerateArray()) if (x.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String) names.Add(n.GetString() ?? "");
                var sig = Hash(string.Join("\n", names.OrderBy(x=>x,StringComparer.Ordinal)));
                parts.Add(p.Name + ":" + sig);
                if (!_state.ProviderSignatures.TryGetValue(p.Name, out var old) || old != sig)
                {
                    if (!string.IsNullOrEmpty(old)) _log.Info("PROVIDER", $"Provider {p.Name} changed: nodes={names.Count}. Smart groups will be re-evaluated after Clash profile refresh.");
                    _state.ProviderSignatures[p.Name] = sig;
                    TryStoreHistory(() => _db.AddProviderSnapshot(p.Name, sig, names.Count, string.Join(", ", names)), "Provider snapshot write");
                    if (_cfg.AutoHealthcheckProviders)
                    {
                        try { await _api.HealthcheckProviderAsync(p.Name, ct); }
                        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                        catch { }
                    }
                }
            }
            var digest = Hash(string.Join("|", parts.OrderBy(x=>x,StringComparer.Ordinal)));
            if (!string.IsNullOrEmpty(_lastProviderDigest) && digest != _lastProviderDigest) _log.Info("PROVIDER", "Provider inventory changed.");
            _lastProviderDigest = digest;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { }
    }

    private EngineSnapshot BuildSnapshot(EngineStatus status, string statusText, string decision, NodeStats? alternative = null)
    {
        var (up, down) = EffectiveRates();
        var (_, _, trafficOnline) = _telemetry.Rates();
        var mode = _mihomoMode;
        var nodes = _state.Nodes.Values.Where(n => _currentCandidates.Contains(n.Name))
            .OrderByDescending(n => n.Name.Equals(_state.CurrentNode,StringComparison.Ordinal)).ThenByDescending(n => n.Score)
            .Select(n => n.CloneForSnapshot()).ToArray();
        var now = DateTime.UtcNow;
        if (_currentCandidates.Contains(_state.CurrentNode))
        {
            _state.LastConfirmedGroup = _state.ManagedGroup;
            _state.LastConfirmedNode = _state.CurrentNode;
        }
        foreach (var n in nodes) n.PingStale = n.Alive && !HasRecentPing(n, now);
        return new EngineSnapshot
        {
            SpeedCoverage = DescribeCoverage(nodes, _state.CurrentNode, _cfg.CurrentPreset, now),
            Status = status,
            StatusText = statusText,
            AvailableRoutes = _availableRoutes,
            ManagedGroup = _state.ManagedGroup,
            CurrentNode = _state.CurrentNode,
            DecisionText = decision,
            SelectionPreset = _cfg.Preset,
            BestAlternative = alternative != null ? nodes.FirstOrDefault(n => n.Name == alternative.Name) : null,
            ManualNodePinned = _cfg.ManualNodeEnabled && _state.ManagedGroup == _cfg.ManualNodeGroup &&
                _state.CurrentNode.Length != 0 && _state.CurrentNode == _cfg.ManualNodeName,
            ProfileSwitch = _lastProfileSwitch is { } profileSwitch && profileSwitch.At == _state.LastSwitchUtc &&
                profileSwitch.Group == _state.ManagedGroup && profileSwitch.To.Name == _state.CurrentNode ? profileSwitch : null,
            LastSwitchReason = _state.LastSwitchReason,
            LastSwitchUtc = _state.LastSwitchUtc,
            DownMbps = down, UpMbps = up,
            TrafficWebSocketOnline = trafficOnline,
            ApiOnline = status != EngineStatus.Waiting && status != EngineStatus.Error,
            ConnectionsEpoch = _connectionEpoch,
            ConnectionsUtc = _lastConnectionTotalsUtc,
            ConnectionsValidUntilUtc = ConnectionsCurrent ? _lastConnectionTotalsUtc + ConnectionLifetime : default,
            MihomoMode = mode,
            Nodes = nodes,
            Connections = _connections.Connections.ToArray(),
            RecentEvents = _log.Recent()
        };
    }

    private void PublishProgress(EngineStatus status, string text, string decision, int done, int total)
    {
        var s = BuildSnapshot(status, text, decision);
        s.PresetCheck = PresetCheckPhase.MeasuringSpeed;
        s.CalibrationDone = Math.Max(0, done);
        s.CalibrationTotal = Math.Max(0, total);
        s.ProgressText = total > 0 ? $"{Math.Clamp(done,0,total)}/{total}" : "";
        Publish(s);
    }

    private void Publish(EngineSnapshot s)
    {
        if (!s.ApiOnline)
        {
            InvalidateConnections();
            ObserveTraffic("");
            _lastModePollUtc = _lastConnectionPollUtc = DateTime.MinValue;
        }
        lock (_gate) _snapshot = s;
        Interlocked.Exchange(ref _lastPublishUtcTicks, DateTime.UtcNow.Ticks);
        try
        {
            var runtime = new
            {
                pid = Environment.ProcessId,
                version = BuildInfo.Version,
                phase = "READY",
                status = s.Status.ToString(),
                heartbeatUtc = DateTime.UtcNow,
                group = s.ManagedGroup,
                node = s.CurrentNode,
                downMbps = s.DownMbps,
                upMbps = s.UpMbps,
                decision = s.DecisionText
            };
            Paths.AtomicWriteJson(Paths.Runtime, runtime);
        }
        catch (Exception ex)
        {
            WarnStatePersistenceThrottled("Runtime heartbeat write failed: " + ex.Message);
        }
        RaiseSnapshotChanged(s);
    }

    private void RaiseSnapshotChanged(EngineSnapshot snapshot)
    {
        var handlers = SnapshotChanged;
        if (handlers == null) return;
        foreach (Action<EngineSnapshot> handler in handlers.GetInvocationList())
        {
            try { handler(snapshot); }
            catch (Exception ex) { Paths.EmergencyWrite("SNAPSHOT-SUBSCRIBER-FAIL " + ex.Message); }
        }
    }

    private string ExplainCurrent(NodeStats n, (NodeStats? Candidate, bool Enough, bool HasBaseline) plan,
        string preset, PresetConfig settings)
    {
        if (string.IsNullOrWhiteSpace(n.Name)) return "Жду выбранную Smart-ноду.";
        if (NetworkBusy()) return "Идёт активный трафик. Обычная смена ноды ждёт завершения нагрузки.";
        if ((DateTime.UtcNow - n.StableSinceUtc).TotalSeconds < settings.MinDwellSec)
            return "Watchdog даёт текущей ноде время стабилизироваться после смены.";
        if (!plan.HasBaseline) return "Для сравнения с текущей нодой нужны свежие замеры.";
        if (plan.Candidate == null) return "Подтверждённой альтернативы для выбранного профиля пока нет.";
        return plan.Enough
            ? "Кандидат лучше по выбранному профилю. Watchdog ждёт подтверждения на последовательных проверках."
            : $"Для плановой смены требуется {PresetNodeRanking.RequiredMargin(preset, settings)}.";
    }

    private static string StatusText(EngineStatus s) => s switch
    {
        EngineStatus.Healthy => "Стабильно",
        EngineStatus.Suspect => "Наблюдаю кандидата",
        EngineStatus.Verifying => "Проверяю деградацию",
        EngineStatus.Switching => "Переключение",
        EngineStatus.Cooldown => "Стабилизация",
        EngineStatus.Degraded => "Нестабильно",
        EngineStatus.Calibrating => "Калибровка",
        EngineStatus.Paused => "Пауза",
        EngineStatus.Error => "Ошибка",
        _ => "Ожидание"
    };

    private void SaveState()
    {
        var previous = _state.LastSaveUtc;
        _state.LastSaveUtc = DateTime.UtcNow;
        try { Paths.AtomicWriteJson(Paths.State, _state); }
        catch (Exception ex)
        {
            _state.LastSaveUtc = previous;
            WarnStatePersistenceThrottled("State write failed: " + ex.Message);
        }
    }

    private void WarnStatePersistenceThrottled(string message)
    {
        lock (_stateWarningGate)
        {
            var now = DateTime.UtcNow;
            if ((now - _lastStateWarningUtc).TotalSeconds < 30) return;
            _lastStateWarningUtc = now;
        }
        _log.Warn("STATE", message);
    }

    private static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
    private static double Median(double[] a)
    {
        if (a.Length == 0) return 0;
        Array.Sort(a);
        var m = a.Length / 2;
        return a.Length % 2 == 1 ? a[m] : (a[m-1] + a[m]) / 2.0;
    }

    public async Task<bool> SetSmartGroupAsync(string group, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(group)) return false;
        // A user command supersedes any pending recovery from a controller outage.
        Interlocked.Increment(ref _configurationEpoch);
        // Serialize the user's root-selector change with automatic switching,
        // and accept only groups actually advertised by the live controller.
        await _routeChange.WaitAsync(ct);
        try
        {
            var root = await _api.GetProxyAsync(_cfg.RootGroup, ct);
            if (!root.All.Contains(group, StringComparer.Ordinal))
            {
                _log.Warn("ROUTE-UI", $"Smart group '{group}' is not present in Mihomo.");
                return false;
            }
            if (!string.Equals(root.Now, group, StringComparison.Ordinal))
                await _api.SetProxyAsync(_cfg.RootGroup, group, ct);
            var confirmed = await _api.GetProxyAsync(_cfg.RootGroup, ct);
            var ok = string.Equals(confirmed.Now, group, StringComparison.Ordinal);
            if (!ok)
                _log.Warn("ROUTE-UI", $"Mihomo did not acknowledge '{group}'; active root route is '{confirmed.Now}'.");
            return ok;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { _log.Error("ROUTE-UI", ex.ToString()); return false; }
        finally { _routeChange.Release(); }
    }

    public async Task<bool> SetUnmatchedVpnAsync(bool on, CancellationToken ct)
    {
        var choice = on ? _cfg.VpnChoice : _cfg.DirectChoice;
        try
        {
            var group = await _api.GetProxyAsync(_cfg.AllElseGroup, ct);
            if (!group.All.Contains(choice, StringComparer.Ordinal))
            {
                _log.Warn("TRAFFIC-UI", $"Main-traffic choice '{choice}' is not present in Mihomo.");
                return false;
            }
            if (!string.Equals(group.Now, choice, StringComparison.Ordinal))
                await _api.SetProxyAsync(_cfg.AllElseGroup, choice, ct);
            var confirmed = await _api.GetProxyAsync(_cfg.AllElseGroup, ct);
            ObserveTraffic(confirmed.Now);
            var ok = string.Equals(confirmed.Now, choice, StringComparison.Ordinal);
            if (!ok)
                _log.Warn("TRAFFIC-UI", $"Mihomo did not acknowledge '{choice}'; observed '{confirmed.Now}'.");
            return ok;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { ObserveTraffic(""); throw; }
        catch (Exception ex) { ObserveTraffic(""); _log.Error("TRAFFIC-UI", ex.ToString()); return false; }
    }

    public async Task<bool> SetMihomoModeAsync(string mode, CancellationToken ct)
    {
        try { await _api.PatchConfigsAsync(new { mode }, ct); return true; }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { _log.Error("UI", ex.Message); return false; }
    }

    internal readonly record struct ManualPinResult(bool Saved, bool CanRetry, string Message);

    // Check the root last. A selector can remain present but become inactive during a PUT.
    private async Task<(bool MatchesGroup, string Current, IReadOnlyList<string> Members)> ReadSelectionAsync(
        string group, CancellationToken ct)
    {
        var live = await _api.GetProxyAsync(group, ct);
        var root = await _api.GetProxyAsync(_cfg.RootGroup, ct);
        bool active = root.Now == group && _cfg.SmartRegex.IsMatch(group);
        var selected = active && live.All.Contains(live.Now, StringComparer.Ordinal) ? live.Now : "";
        return (active, selected, live.All);
    }

    public Task<ManualPinResult> SetManualNodeAsync(string group, string node, CancellationToken ct)
        => PinAsync(group, node, false, ct);

    internal Task<ManualPinResult> RetryManualNodeSaveAsync(string group, string node, CancellationToken ct)
        => PinAsync(group, node, true, ct);

    private async Task<ManualPinResult> PinAsync(string group, string node, bool saveOnly, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(group) || string.IsNullOrWhiteSpace(node) ||
            group.Length > 256 || node.Length > 512)
            return new(false, false, "Имя маршрута или ноды нельзя сохранить. Проверьте выбор.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            return await WithConfigurationLockAsync<ManualPinResult>(async token =>
            {
                var root = await _api.GetProxyAsync(_cfg.RootGroup, token).ConfigureAwait(false);
                if (root.Now != group || !_cfg.SmartRegex.IsMatch(group))
                    return new(false, false, "Выбранная Smart-группа больше не активна.");
                var proxyGroup = await _api.GetProxyAsync(group, token);
                if (!proxyGroup.All.Contains(node, StringComparer.Ordinal))
                    return new(false, false, "Нода отсутствует в активной Smart-группе. Обновите список.");

                if (!saveOnly && proxyGroup.Now != node)
                    await _api.SetProxyAsync(group, node, token);
                var confirmed = await ReadSelectionAsync(group, token);
                if (confirmed.Current != node)
                {
                    string observed = confirmed.Current.Length > 0 ? $"Сейчас активна «{confirmed.Current}»." :
                        "Маршрут изменился или текущая нода неизвестна.";
                    return new(false, false, $"Mihomo не подтвердил выбор «{node}». {observed} Закрепление не записано.");
                }

                if (!saveOnly && proxyGroup.Now.Length > 0 && proxyGroup.Now != node &&
                    proxyGroup.All.Contains(proxyGroup.Now, StringComparer.Ordinal))
                    TryStoreHistory(() => _db.AddSwitch(group, proxyGroup.Now, node, "Ручной выбор"), "Manual pin history write");
                Exception? failure = null;
                string saved;
                lock (_cfg.PersistenceGate)
                {
                    var previous = (_cfg.ManualNodeEnabled, _cfg.ManualNodeGroup, _cfg.ManualNodeName);
                    _cfg.ManualNodeGroup = group;
                    _cfg.ManualNodeName = node;
                    _cfg.ManualNodeEnabled = true;
                    try { _cfg.Save(); }
                    catch (Exception ex)
                    {
                        (_cfg.ManualNodeEnabled, _cfg.ManualNodeGroup, _cfg.ManualNodeName) = previous;
                        failure = ex;
                    }
                    saved = _cfg.ManualNodeEnabled ? $"«{_cfg.ManualNodeGroup} → {_cfg.ManualNodeName}»" : "автовыбор";
                }
                _lastManualRestoreUtc = DateTime.UtcNow;
                if (failure == null)
                {
                    _log.Info("MANUAL", $"Pinned {group} -> {node}; automatic switches paused.");
                    return new(true, false, "");
                }

                // Disk and router are separate systems. Never issue a compensating PUT over
                // a possible third-party edit. Re-read before offering a save-only retry.
                _log.Error("MANUAL", "Manual pin could not be saved: " + failure.Message);
                var active = "";
                try { active = (await ReadSelectionAsync(group, token)).Current; }
                catch (Exception) when (!ct.IsCancellationRequested) { }
                var state = active.Length > 0 ? $"Сейчас активна «{active}»." : "Текущий выбор не подтверждён.";
                return new(false, active == node, $"Не удалось сохранить закрепление. {state} В настройках осталось прежнее значение — {saved}.");
            }, limit.Token);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _log.Error("MANUAL", "Cannot pin node: " + ex.Message);
            return new(false, false, "Не удалось подтвердить текущий маршрут. Закрепление не сохранено. Проверьте соединение с Mihomo.");
        }
    }

    public async Task ResumeAutomaticAsync(CancellationToken ct)
    {
        await ResumeAutomaticAsync(ct, null);
    }

    private async Task ResumeAutomaticAsync(CancellationToken ct, int? snapshotEpoch)
    {
        await _routeChange.WaitAsync(ct);
        try
        {
            if (snapshotEpoch.HasValue && ConfigurationSnapshotStale(snapshotEpoch.Value)) return;
            if (!_cfg.ManualNodeEnabled) return;
            lock (_cfg.PersistenceGate)
            {
                var oldGroup = _cfg.ManualNodeGroup;
                var oldNode = _cfg.ManualNodeName;
                _cfg.ManualNodeEnabled = false;
                _cfg.ManualNodeGroup = "";
                _cfg.ManualNodeName = "";
                try { _cfg.Save(); }
                catch
                {
                    _cfg.ManualNodeEnabled = true;
                    _cfg.ManualNodeGroup = oldGroup;
                    _cfg.ManualNodeName = oldNode;
                    throw;
                }
            }
            _log.Info("MANUAL", "Automatic node selection resumed.");
        }
        finally { _routeChange.Release(); }
    }

    public void ChangePreset(string preset)
    {
        if (!_cfg.Presets.ContainsKey(preset))
            throw new ArgumentException("Unknown behavior preset: " + preset, nameof(preset));
        string previous;
        lock (_cfg.PersistenceGate)
        {
            if (string.Equals(_cfg.Preset, preset, StringComparison.OrdinalIgnoreCase)) return;
            previous = _cfg.Preset;
            _cfg.Preset = preset;
            try { _cfg.Save(); }
            catch { _cfg.Preset = previous; throw; }
        }
        // Only request a review after a successful save. The engine thread
        // owns optimizer timestamps, challenger votes, and live node state.
        Interlocked.Increment(ref _presetRevision);
        Interlocked.Exchange(ref _presetReviewPending, 1);
        _log.Info("PRESET", $"Preset changed: {previous} → {preset}; node review queued.");
    }

    public SqliteStore Store => _db;
    public MihomoClient Api => _api;
    public AppConfig Config => _cfg;

    public void Dispose()
    {
        try { StopAsync().GetAwaiter().GetResult(); } catch { }
        _log.EventAdded -= _dbLogHandler;
        _telemetry.Dispose();
        if (_loopTask == null || _loopTask.IsCompleted) _manualSpeedWake.Dispose();
        _cts.Dispose();
    }
}
