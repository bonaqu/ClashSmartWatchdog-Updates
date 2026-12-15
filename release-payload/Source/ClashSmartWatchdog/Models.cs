using System.Text.Json.Serialization;

namespace ClashSmartWatchdog;

internal enum EngineStatus { Waiting, Calibrating, Healthy, Suspect, Verifying, Switching, Cooldown, Paused, Degraded, Error }
internal enum PresetCheckPhase { None, MeasuringLatency, MeasuringSpeed, WaitingForTraffic }

internal sealed record ProfileSwitchEvidence(string Group, string Preset, NodeStats From, NodeStats To, bool Fresh, DateTime At);

internal sealed class NodeStats
{
    public string Name { get; set; } = "";
    public string ObservedGroup { get; set; } = "";
    [JsonIgnore] public bool PingStale { get; set; }
    public double LastLatency { get; set; }
    public double EwmaLatency { get; set; }
    public double JitterEwma { get; set; }
    public double LastSpeedMbps { get; set; }
    public DateTime LastSpeedMeasurementUtc { get; set; }
    // Display estimates separately from fresh, comparable ranking evidence.
    public string LastSpeedEndpoint { get; set; } = "";
    public bool LastSpeedReliable { get; set; }
    public string TrustedSpeedEndpoint { get; set; } = "";
    public DateTime TrustedSpeedUtc { get; set; }
    public double SpeedEwmaMbps { get; set; }
    public List<double> SpeedHistory { get; set; } = new();
    public long TotalSuccess { get; set; }
    public long TotalFail { get; set; }
    // Compact rolling reliability estimates. These avoid persisting hundreds of thousands
    // of per-scan booleans while still representing roughly 10 min / 1 h / 24 h horizons.
    public double Reliability10m { get; set; } = .80;
    public double Reliability1h { get; set; } = .80;
    public double Reliability24h { get; set; } = .80;
    public int SuccessStreak { get; set; }
    public int FailStreak { get; set; }
    public int HighLatencyStreak { get; set; }
    public int SpeedBadStreak { get; set; }
    public double SpeedBadBaselineMbps { get; set; }
    public DateTime LastSuccessUtc { get; set; }
    public DateTime LastFailureUtc { get; set; }
    public DateTime QuarantineUntilUtc { get; set; }
    public DateTime LastSwitchAwayUtc { get; set; }
    public DateTime StableSinceUtc { get; set; }
    public double Score { get; set; }
    public double HistoryAffinity { get; set; } = .5;
    public bool Alive { get; set; }

    [JsonIgnore]
    public double BayesianReliability => (TotalSuccess + 8.0) / (TotalSuccess + TotalFail + 10.0);
    [JsonIgnore]
    public double Reliability
    {
        get
        {
            var rolling = .50 * Reliability10m + .30 * Reliability1h + .20 * Reliability24h;
            // Blend rolling behaviour with the lifetime Bayesian prior so a brand-new node
            // cannot look perfect after one lucky response.
            return Math.Clamp(.80 * rolling + .20 * BayesianReliability, 0, 1);
        }
    }
    [JsonIgnore]
    public bool Quarantined => QuarantineUntilUtc > DateTime.UtcNow;

    public NodeStats CloneForSnapshot() => new()
    {
        Name = Name,
        ObservedGroup = ObservedGroup,
        PingStale = PingStale,
        LastLatency = LastLatency,
        EwmaLatency = EwmaLatency,
        JitterEwma = JitterEwma,
        LastSpeedMbps = LastSpeedMbps,
        LastSpeedMeasurementUtc = LastSpeedMeasurementUtc,
        LastSpeedEndpoint = LastSpeedEndpoint,
        LastSpeedReliable = LastSpeedReliable,
        TrustedSpeedEndpoint = TrustedSpeedEndpoint,
        TrustedSpeedUtc = TrustedSpeedUtc,
        SpeedEwmaMbps = SpeedEwmaMbps,
        SpeedHistory = new List<double>(SpeedHistory),
        TotalSuccess = TotalSuccess,
        TotalFail = TotalFail,
        Reliability10m = Reliability10m,
        Reliability1h = Reliability1h,
        Reliability24h = Reliability24h,
        SuccessStreak = SuccessStreak,
        FailStreak = FailStreak,
        HighLatencyStreak = HighLatencyStreak,
        SpeedBadStreak = SpeedBadStreak,
        SpeedBadBaselineMbps = SpeedBadBaselineMbps,
        LastSuccessUtc = LastSuccessUtc,
        LastFailureUtc = LastFailureUtc,
        QuarantineUntilUtc = QuarantineUntilUtc,
        LastSwitchAwayUtc = LastSwitchAwayUtc,
        StableSinceUtc = StableSinceUtc,
        Score = Score,
        HistoryAffinity = HistoryAffinity,
        Alive = Alive
    };
}

internal sealed class PersistentState
{
    public Dictionary<string, NodeStats> Nodes { get; set; } = new(StringComparer.Ordinal);
    public string ManagedGroup { get; set; } = "";
    public string CurrentNode { get; set; } = "";
    public string LastConfirmedGroup { get; set; } = "";
    public string LastConfirmedNode { get; set; } = "";
    public string GroupSignature { get; set; } = "";
    public DateTime LastSwitchUtc { get; set; }
    public string LastSwitchFrom { get; set; } = "";
    public string LastSwitchTo { get; set; } = "";
    public string LastSwitchReason { get; set; } = "";
    public DateTime LastSpeedTestUtc { get; set; }
    public DateTime LastLatencyScanUtc { get; set; }
    public DateTime LastSaveUtc { get; set; }
    public Dictionary<string, string> ProviderSignatures { get; set; } = new(StringComparer.Ordinal);
}

internal enum MainTrafficRoute { Unknown, Direct, Vpn, Other }

internal sealed record TrafficObservation(MainTrafficRoute Route, DateTime ConfirmedUtc)
{
    internal static MainTrafficRoute Classify(string value, string vpn, string direct) =>
        string.IsNullOrWhiteSpace(value) || vpn == direct ? MainTrafficRoute.Unknown :
        value == vpn ? MainTrafficRoute.Vpn : value == direct ? MainTrafficRoute.Direct : MainTrafficRoute.Other;

    internal MainTrafficRoute Current(bool online, int loopMs) =>
        online && ConfirmedUtc != default && DateTime.UtcNow - ConfirmedUtc <= TimeSpan.FromMilliseconds(Math.Max(12000, 3 * loopMs))
            ? Route : MainTrafficRoute.Unknown;
}

// Counts describe the current group, including the baseline. Each rejected node
// belongs to a single bin, in the same order used for the staged comparison.
internal readonly record struct SpeedCoverage(
    int Total, int Available, int Fresh, int Comparable, int Eligible,
    int Unmeasured, int Approximate, int Expired, int StalePing, int Quarantined, bool HasReference);

internal sealed class EngineSnapshot
{
    public string[] AvailableRoutes { get; init; } = [];
    public EngineStatus Status { get; set; } = EngineStatus.Waiting;
    public string StatusText { get; set; } = "Ожидание Mihomo";
    public string ManagedGroup { get; set; } = "";
    public string CurrentNode { get; set; } = "";
    public string DecisionText { get; set; } = "";
    public string SelectionPreset { get; init; } = "";
    public SpeedCoverage SpeedCoverage { get; init; }
    public NodeStats? BestAlternative { get; init; }
    public ProfileSwitchEvidence? ProfileSwitch { get; init; }
    public PresetCheckPhase PresetCheck { get; set; }
    public bool ManualNodePinned { get; init; }
    public string LastSwitchReason { get; set; } = "";
    public DateTime LastSwitchUtc { get; set; }
    public double DownMbps { get; set; }
    public double UpMbps { get; set; }
    public bool TrafficWebSocketOnline { get; set; }
    public bool ApiOnline { get; set; }
    public DateTime ConnectionsUtc { get; init; }
    public DateTime ConnectionsValidUntilUtc { get; set; }
    public long ConnectionsEpoch { get; init; }
    public bool ConnectionsFresh => ApiOnline && ConnectionsUtc != default &&
        DateTime.UtcNow <= ConnectionsValidUntilUtc;
    public string MihomoMode { get; set; } = "rule";
    // General operation progress. Historical property names are kept for compatibility
    // with the tray icon code, but they are also used for throughput verification.
    public int CalibrationDone { get; set; }
    public int CalibrationTotal { get; set; }
    public string ProgressText { get; set; } = "";
    public IReadOnlyList<NodeStats> Nodes { get; set; } = Array.Empty<NodeStats>();
    public IReadOnlyList<ConnectionInfo> Connections { get; set; } = Array.Empty<ConnectionInfo>();
    public IReadOnlyList<AppEvent> RecentEvents { get; set; } = Array.Empty<AppEvent>();
}

internal sealed class ConnectionInfo
{
    public string Id { get; set; } = "";
    public string Process { get; set; } = "";
    public string Destination { get; set; } = "";
    public int LocalSourcePort { get; set; }
    public string Network { get; set; } = "";
    public string Rule { get; set; } = "";
    public string RulePayload { get; set; } = "";
    public string Chain { get; set; } = "";
    public IReadOnlyList<string> ChainNodes { get; set; } = Array.Empty<string>();
    public long Upload { get; set; }
    public long Download { get; set; }
    public DateTime Start { get; set; }
    internal DateTime LastSeenUtc { get; private set; }
    internal DateTime MissingUtc { get; private set; }
    internal ConnectionInfo ClosedBetween(DateTime last, DateTime missing)
    {
        var copy = (ConnectionInfo)MemberwiseClone();
        copy.LastSeenUtc = last;
        copy.MissingUtc = missing;
        return copy;
    }
}

internal sealed class AppEvent
{
    public DateTime Time { get; set; } = DateTime.Now;
    public string Level { get; set; } = "INFO";
    public string Kind { get; set; } = "INFO";
    public string Message { get; set; } = "";
}

