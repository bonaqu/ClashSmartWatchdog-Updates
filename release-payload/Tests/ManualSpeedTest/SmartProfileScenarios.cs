using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;

// Drive the actual production Tick, ranking, health updates, speed probe,
// selector PUT/GET and persistence against loopback-only fake Mihomo.
// Age scheduler timestamps rather than wait many real minutes. Network
// requests, streamed payloads and wall-clock tick durations remain real.
internal static class SmartProfileScenarios
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private const string Group = "Fixture-Smart";

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("Smart profile regression: " + message);
    }

    private static T Get<T>(object target, string name) =>
        (T)target.GetType().GetProperty(name, Instance)!.GetValue(target)!;
    private static void Set(object target, string name, object value) =>
        target.GetType().GetProperty(name, Instance)!.SetValue(target, value);
    private static object? Field(object target, string name) =>
        target.GetType().GetField(name, Instance)!.GetValue(target);
    private static void SetField(object target, string name, object value) =>
        target.GetType().GetField(name, Instance)!.SetValue(target, value);
    private static Type TypeOf(Assembly asm, string name) =>
        asm.GetType("ClashSmartWatchdog." + name, throwOnError: true)!;
    private static object Create(Assembly asm, string name, params object[] args) =>
        Activator.CreateInstance(TypeOf(asm, name), Instance, null, args, null)!;

    internal static async Task RunAsync(Assembly asm)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(150));
        var ct = limit.Token;
        await WithEngine(asm, "Balanced", 3, ct, async s =>
        {
            s.Core.ActiveGame = true;
            await s.PrimeAsync();
            object Snap() => Get<object>(s.Engine, "Snapshot");
            var good = Snap();
            Check(Get<bool>(good, "ConnectionsFresh") && Get<IList>(good, "Connections").Count == 1, "missing connection baseline");
            var stamp = Get<DateTime>(good, "ConnectionsUtc");
            s.Core.ConnectionsFail = true;
            SetField(s.Engine, "_lastConnectionPollUtc", DateTime.MinValue);
            await s.TickAsync();
            var stale = Snap();
            Check(Get<bool>(stale, "ApiOnline") && !Get<bool>(stale, "ConnectionsFresh") &&
                Get<DateTime>(stale, "ConnectionsUtc") == stamp && Get<IList>(stale, "Connections").Count == 1 &&
                Get<long>(stale, "ConnectionsEpoch") != Get<long>(good, "ConnectionsEpoch"),
                "an isolated failure must preserve but invalidate the previous connections");
            s.Core.ActiveGame = false;
            s.Core.ConnectionsFail = false;
            SetField(s.Engine, "_lastConnectionPollUtc", DateTime.MinValue);
            await s.TickAsync();
            Check(Get<bool>(Snap(), "ConnectionsFresh") && Get<IList>(Snap(), "Connections").Count == 0,
                "fresh empty response did not recover from /connections error");
            Console.WriteLine("PASS: failed /connections is distinct from a fresh empty response");

            var root = (string)TypeOf(asm, "Paths").GetProperty("Root", Static)!.GetValue(null)!;
            var journal = Path.Combine(root, "fixture-journal.log");
            File.WriteAllText(journal + ".1", "2026-01-01 09:00:00 [WARN] [CORE] archive-hit\n");
            File.WriteAllLines(journal, Enumerable.Repeat("2026-01-02 12:00:01 [INFO] [CORE] sample", 360));
            var search = TypeOf(asm, "LogViewFormatter").GetMethod("Archives", Static)!;
            var found = search.Invoke(null, [journal, Create(asm, "AppLog"), "archive-hit", true, "[WARN]", DateTime.MinValue, ct])!;
            Check(Get<int>(found, "Files") == 2 && Get<int>(found, "Shown") == 1 && Get<int>(found, "Total") == 361 &&
                Get<string>(found, "Text").Contains("archive-hit"), "archived event lost beyond the 300-line tail");
            Console.WriteLine("PASS: archive search and visible event time range");
        });

        foreach (var conflict in new[] { Group, "fixture-root", "fixture-other" })
        {
            await WithEngine(asm, "Speed", 3, ct, async s =>
            {
                Set(s.Config, "ProbeGroup", conflict);
                Set(s.Config, "InitialBenchmark", true);
                Set(s.Config, "SpeedTestEnabled", true);
                await s.TickAsync();
                Check(s.Core.Probes.IsEmpty && s.Core.Switches.IsEmpty && s.Core.Selected == "A" && s.Core.MaxRequestedBytes == 0,
                    "initial calibration changed production or transferred data on a selector conflict");
            });
        }
        Console.WriteLine("PASS: real engine calibration refuses conflicting probe groups before PUT");

        await WithEngine(asm, "Balanced", 400, ct, async s =>
        {
            await s.PrimeAsync();
            Check(s.Nodes.Count == 400 && s.Core.LatencyHits >= 800, "400-node health inventory incomplete");
            s.Speed("A", 50, "primary");
            s.Speed("B", 80, "primary");
            s.Speed("C", 100, "other");
            s.Speed("extra-0", 200, "primary");
            Set(s.Node("extra-0"), "TrustedSpeedUtc", DateTime.UtcNow.AddHours(-2));
            Set(s.Node("extra-1"), "LastSpeedMbps", 500.0); // estimate only
            await s.TickAsync();
            var coverage = Get<object>(s.Snapshot, "SpeedCoverage");
            Check(Get<int>(coverage, "Total") == 400 && Get<int>(coverage, "Available") == 400 &&
                Get<int>(coverage, "Fresh") == 3 && Get<int>(coverage, "Comparable") == 2 &&
                Get<int>(coverage, "Eligible") == 2 && Get<int>(coverage, "Approximate") == 1 &&
                Get<int>(coverage, "Expired") == 1 && Get<int>(coverage, "Unmeasured") == 395,
                "inaccurate coverage of 400 nodes");
            var pool = Get<object>(s.Snapshot, "Nodes");
            string Next() => Get<string>(s.Engine.GetType().GetMethod("NextSpeedCandidate", Instance)!
                .Invoke(s.Engine, [pool, "A", DateTime.UtcNow])!, "Name");
            var first = Next();
            var attempts = (IDictionary)Field(s.Engine, "_backgroundSpeedAttempts")!;
            attempts[first] = DateTime.UtcNow;
            Check(first != Next(), "unmeasured rotation starved the next node");
            Check(s.Core.Probes.IsEmpty, "coverage launched extra downloads");
            s.Core.Delays["B"] = 12;
            s.Core.Delays["A"] = 80;
            s.ChangePreset("Latency");
            await s.TickAsync();
            Check(s.Core.Selected == "B" && s.Core.Switches.Count == 1, "quick Latency review missed the fresh low-ping node");
            Check(s.Core.Probes.IsEmpty, "Latency quick review downloaded test payloads");
            Console.WriteLine($"PASS: 400-node inventory, immediate Latency review; maximum real fixture tick {s.MaxTickMs:F0} ms");
        });

        await WithEngine(asm, "Latency", 3, ct, async s =>
        {
            await s.PrimeAsync();
            s.Core.Delays["A"] = 100;
            s.Core.Delays["B"] = 10;
            await s.WarmAsync(6);
            s.AgeDwell(0);
            await s.VoteAsync();
            Check(s.Core.Switches.IsEmpty, "Latency ignored minimum dwell");
            s.AgeDwell(3600);
            await s.VoteAsync();
            Check(s.Core.Switches.IsEmpty, "Latency switched on a single vote");
            // Advantage disappears; old vote must not survive.
            s.Core.Delays["A"] = 20;
            s.Core.Delays["B"] = 180;
            await s.WarmAsync(8);
            Check(Field(s.Engine, "_challenger") == null, "lost advantage retained a challenger vote");
            s.Core.Delays["A"] = 100;
            s.Core.Delays["B"] = 10;
            await s.WarmAsync(8);
            await s.ConfirmAsync(3, "B");
            Console.WriteLine("PASS: dynamic Latency, dwell, loss of advantage, three fresh optimizer votes");
        });

        await WithEngine(asm, "Balanced", 3, ct, async s =>
        {
            await s.PrimeAsync();
            s.Core.Delays["A"] = 75;
            s.Core.Delays["B"] = 25;
            for (int i = 0; i < 10; i++)
            {
                s.Core.Delays["C"] = i % 2 == 0 ? 160 : 10;
                await s.WarmAsync(1);
            }
            s.ChangePreset("Gaming");
            await s.TickAsync();
            Check(s.Core.Selected == "B", "Gaming selected jittery low-ping C over steady B");
            Check(s.Core.Probes.IsEmpty, "Gaming quick review downloaded payloads");
            // Actual connection polling supplies the protected game process.
            Set(s.Config, "ProtectedGameProcesses", "fixture-game.exe");
            s.Core.ActiveGame = true;
            SetField(s.Engine, "_lastConnectionPollUtc", DateTime.MinValue);
            await s.TickAsync();
            s.Core.Delays["C"] = 5;
            s.Core.Delays["B"] = 110;
            s.ChangePreset("Latency");
            await s.WarmAsync(3);
            Check(s.Core.Selected == "B" && s.Core.Switches.Count == 1, "optional switch interrupted protected game");
            // Hard failure is still allowed even when protection is active.
            s.Core.Delays["B"] = 0;
            await s.WarmAsync(1);
            Check(s.Core.Selected == "B", "one health failure caused a switch");
            await s.WarmAsync(1);
            Check(s.Core.Selected != "B" && s.Core.Switches.Count == 2, "game protection blocked confirmed emergency recovery");
            Console.WriteLine("PASS: Gaming jitter ranking, protected game, two-scan emergency recovery");
        });

        await WithEngine(asm, "Stability", 3, ct, async s =>
        {
            await s.PrimeAsync();
            s.History("A", .73, 100, 25);
            s.History("B", .99, 500, 1);
            s.History("C", .61, 100, 40);
            s.AgeDwell(3600);
            await s.ConfirmAsync(5, "B");
            Console.WriteLine("PASS: Stability requires five confirmations and prefers reliability over ping");
        });

        await WithEngine(asm, "Balanced", 3, ct, async s =>
        {
            await s.PrimeAsync();
            s.Core.Delays["A"] = 85;
            s.Core.Delays["B"] = 30;
            s.Core.Delays["C"] = 10;
            await s.WarmAsync(8);
            s.History("A", .82, 100, 15);
            s.History("B", .99, 500, 1);
            s.History("C", .40, 100, 100);
            s.Speed("A", 40, "Custom");
            s.Speed("B", 150, "Custom");
            s.Speed("C", 250, "Custom");
            s.AgeDwell(3600);
            await s.ConfirmAsync(3, "B");
            Console.WriteLine("PASS: Balanced rejects unreliable fastest node; selects the healthier fast candidate");
        });

        await WithEngine(asm, "Speed", 3, ct, async s =>
        {
            await s.PrimeAsync();
            s.Speed("A", 40, "Custom");
            s.Speed("B", 100, "Custom");
            s.Speed("C", 300, "Different endpoint");
            s.AgeDwell(3600);
            Set(s.Node("A"), "TrustedSpeedUtc", DateTime.UtcNow.AddHours(-2));
            await s.VoteAsync();
            Check(s.Core.Switches.IsEmpty, "Speed used stale current baseline");
            Set(s.Node("A"), "TrustedSpeedUtc", DateTime.UtcNow);
            await s.ConfirmAsync(3, "B");
            Console.WriteLine("PASS: Speed rejects stale/cross-server comparisons and requires three optimizer votes");
        });

        await WithEngine(asm, "Speed", 3, ct, async s =>
        {
            await s.PrimeAsync();
            s.Speed("A", 100, "Custom");
            s.Core.BodyDelayMs["A"] = 160;
            s.Core.BodyDelayMs["B"] = 22;
            s.Core.BodyDelayMs["C"] = 130;
            Set(s.Config, "SpeedTestEnabled", true);
            Set(s.Config, "SpeedTestOnlyWhenActive", false);
            Set(s.Config, "PostSwitchValidationDelaySec", 0);
            // Real HTTP payload through the selected loopback probe port.
            s.AgeSpeed(181);
            await s.WarmAsync(1);
            Check(s.Core.Selected == "A" && s.Core.Probes.Count == 1 &&
                  Get<int>(s.Node("A"), "SpeedBadStreak") == 1,
                  "first reliable speed drop must only request confirmation");
            s.AgeSpeed(5);
            await s.WarmAsync(1);
            Check(s.Core.Probes.Count == 1, "speed confirmation ignored its 15-second cooldown");
            // Traffic protection must delay even a due confirmation.
            s.AgeSpeed(16);
            SetField(s.Engine, "_fallbackDownMbps", 10.0);
            await s.WarmAsync(1);
            Check(s.Core.Probes.Count == 1 && s.Core.Selected == "A", "confirmation ran during busy network");
            SetField(s.Engine, "_fallbackDownMbps", 0.0);
            s.AgeSpeed(16);
            await s.WarmAsync(1);
            Check(s.Core.Selected == "B" && s.Core.Switches.Count == 1,
                  "second speed drop did not switch to the fastest validated candidate");
            Check(s.Core.Probes.Count >= 4 && s.Core.Probes.Last() == "B", "post-switch speed validation missing");
            Check(s.Core.MaxRequestedBytes <= 1048576, "configured 1 MiB cap exceeded");
            Console.WriteLine($"PASS: real paced throughput, 15-second confirmation, traffic protection and validated recovery ({s.Core.Probes.Count} probe selections)");
        });

        await WithEngine(asm, "Balanced", 3, ct, async s =>
        {
            await s.PrimeAsync();
            Set(s.Config, "ManualNodeEnabled", true);
            Set(s.Config, "ManualNodeGroup", Group);
            Set(s.Config, "ManualNodeName", "A");
            s.Core.Delays["B"] = 5;
            s.ChangePreset("Latency");
            s.AgeDwell(3600);
            for (int i = 0; i < 5; i++) await s.VoteAsync();
            Check(s.Core.Selected == "A" && s.Core.Switches.IsEmpty, "profile review overrode manual pin");
            Console.WriteLine("PASS: manual pin overrides all optional profile changes");
        });
        await WithEngine(asm, "Balanced", 3, ct, async s =>
        {
            await s.PrimeAsync();
            Set(s.Config, "SmartGroupRegex", "^Fixture-(Smart|Empty)$");
            int SampleCount()
            {
                var store = Get<object>(s.Engine, "Store");
                var rows = (IList)store.GetType().GetMethod("Query", Instance)!.Invoke(store,
                    ["SELECT COUNT(*) AS n FROM samples"])!;
                return int.Parse((string)((IDictionary)rows[0]!)["n"]!);
            }
            int before = SampleCount();
            Check(before > 0, "valid route did not save history");
            async Task ExpectNoRoute(string status)
            {
                SetField(s.Engine, "_lastSampleUtc", DateTime.MinValue);
                SetField(s.Engine, "_lastFleetSampleUtc", DateTime.MinValue);
                await s.TickAsync();
                Check(Get<object>(s.Snapshot, "Status").ToString() == status &&
                    Get<string>(s.Snapshot, "CurrentNode") == "" &&
                    Get<IList>(s.Snapshot, "Nodes").Count == 0 && SampleCount() == before,
                    $"stale node leaked into {status} snapshot/history");
            }
            s.Core.RootSelection = "DIRECT";
            await ExpectNoRoute("Paused");
            s.Core.RootSelection = "Fixture-Empty";
            await ExpectNoRoute("Degraded");
            s.Core.RootSelection = Group;
            s.Core.HideSelection = true;
            await ExpectNoRoute("Verifying");
            s.Core.HideSelection = false;
            await s.TickAsync();
            Check(Get<string>(s.Snapshot, "CurrentNode") == "A" && SampleCount() > before,
                "history did not resume after confirmation");
            Console.WriteLine("PASS: Smart to DIRECT to empty group to unconfirmed and restored route");
            s.Speed("A", 99, "legacy");
            s.Speed("B", 88, "other");
            Set(s.Node("A"), "ObservedGroup", "");
            Set(s.Node("B"), "ObservedGroup", "Another-Smart");
            int hits = s.Core.LatencyHits;
            await s.TickAsync();
            Check(s.Core.LatencyHits > hits && Get<double>(s.Node("A"), "LastSpeedMbps") == 0 &&
                  Get<double>(s.Node("B"), "LastSpeedMbps") == 0 && Get<string>(s.Node("A"), "ObservedGroup") == Group &&
                  SampleCount() >= before, "unattributed speed was inherited on upgrade or a group change");
            Console.WriteLine("PASS: legacy unbound measurements stay archived and do not enter live selection");
        });

        await WithEngine(asm, "Balanced", 3, ct, async s =>
        {
            await s.PrimeAsync();
            async Task<object> Pin(string method)
            {
                var task = (Task)s.Engine.GetType().GetMethod(method, Instance)!.Invoke(s.Engine, [Group, "B", ct])!;
                await task;
                return Get<object>(task, "Result");
            }
            s.Core.IgnoreSelection = true;
            var ignored = await Pin("SetManualNodeAsync");
            Check(!Get<bool>(ignored, "Saved") && !Get<bool>(s.Config, "ManualNodeEnabled") &&
                s.Core.Selected == "A", "HTTP success without actual selection treated as a pin");
            s.Core.IgnoreSelection = false;

            // Force a real filesystem error within the isolated fixture.
            var path = (string)TypeOf(asm, "Paths").GetProperty("Config", Static)!.GetValue(null)!;
            Directory.CreateDirectory(path);
            var failed = await Pin("SetManualNodeAsync");
            Check(!Get<bool>(failed, "Saved") && Get<bool>(failed, "CanRetry") && !Get<bool>(s.Config, "ManualNodeEnabled") &&
                s.Core.Selected == "B" && Get<string>(failed, "Message").Contains("«B»"), "pin persistence failure misreported");
            Directory.Delete(path);
            var puts = s.Core.Switches.Count;
            s.Core.RootSelection = "DIRECT";
            Check(!Get<bool>(await Pin("RetryManualNodeSaveAsync"), "Saved") && !File.Exists(path),
                "save-only retry changed route or wrote a stale pin");
            s.Core.RootSelection = Group;
            var retry = await Pin("RetryManualNodeSaveAsync");
            Check(Get<bool>(retry, "Saved") && s.Core.Switches.Count == puts && File.Exists(path) &&
                Get<bool>(s.Config, "ManualNodeEnabled") && Get<string>(s.Config, "ManualNodeName") == "B",
                "retry duplicated selector change or lost saved pin");
            var db = Get<object>(s.Engine, "Store");
            var switches = (IList)db.GetType().GetMethod("Query", Instance)!.Invoke(db, ["SELECT ts FROM switches"])!;
            Check(switches.Count == 1, "failed pin or save retry duplicated a confirmed history marker");
            Console.WriteLine("PASS: ignored manual PUT, disk rollback, revalidated save-only retry and one history marker");
        });

        await WithEngine(asm, "Latency", 3, ct, async s =>
        {
            await s.PrimeAsync();
            s.Core.Delays["B"] = 5;
            await s.WarmAsync(10);
            s.AgeDwell(3600);
            Set(s.Node("B"), "LastSuccessUtc", DateTime.UtcNow.AddHours(-1));
            s.Core.Delays.TryRemove("B", out _); // missing even from providers -> unknown
            int hits = s.Core.LatencyHits;
            await s.VoteAsync();
            var candidate = Get<IList>(s.Snapshot, "Nodes").Cast<object>().Single(n => Get<string>(n, "Name") == "B");
            Check(s.Core.LatencyHits >= hits + 4 && Field(s.Engine, "_challenger") == null &&
                Get<bool>(candidate, "PingStale") && !Get<bool>(candidate, "Quarantined") &&
                Get<int>(candidate, "FailStreak") == 0 && s.Core.Switches.IsEmpty,
                "old ping bypassed targeted recheck or inconclusive result punished the node");
            s.Core.Delays["B"] = 5;
            await s.ConfirmAsync(3, "B");
            Console.WriteLine("PASS: expired leader needs a confirmed ping and fresh votes");
        });
        Console.WriteLine("PASS: dynamic Smart profile engine scenarios (accelerated scheduler, real loopback API and paced payload)");
    }

    private static async Task WithEngine(Assembly asm, string profile, int count,
        CancellationToken ct, Func<Session, Task> test)
    {
        await using var core = new Fixture(count, ct);
        var paths = TypeOf(asm, "Paths");
        var oldRoot = (string)paths.GetProperty("Root", Static)!.GetValue(null)!;
        var root = Path.Combine(Path.GetTempPath(), "Watchdog-ProfileFixture-" + Guid.NewGuid().ToString("N"));
        paths.GetMethod("ConfigureRoot", Static)!.Invoke(null, [root]);
        paths.GetMethod("EnsureDirectories", Static)!.Invoke(null, null);
        try
        {
            var cfg = Create(asm, "AppConfig");
            Set(cfg, "ApiBase", $"http://127.0.0.1:{core.ApiPort}");
            Set(cfg, "RootGroup", "fixture-root");
            Set(cfg, "SmartGroupRegex", "^Fixture-Smart$");
            Set(cfg, "AllElseGroup", "fixture-other");
            Set(cfg, "ProbeGroup", "fixture-probe");
            Set(cfg, "ProbePort", core.ProbePort);
            Set(cfg, "SpeedUrlTemplate", "http://fixture-speed.invalid/?bytes={bytes}");
            Set(cfg, "SpeedTestBytes", 1048576);
            Set(cfg, "SpeedTestTimeoutSec", 8);
            Set(cfg, "Preset", profile);
            Set(cfg, "InitialBenchmark", false);
            Set(cfg, "SpeedTestEnabled", false);
            Set(cfg, "TrafficWebSocketEnabled", false);
            Set(cfg, "MihomoLogWebSocketEnabled", false);
            Set(cfg, "CloseOldConnectionsOnSwitch", false);
            Set(cfg, "LatencyTimeoutMs", 2500);
            Set(cfg, "ReentryHoldSec", 0);
            Set(cfg, "ReentrySuccessScans", 2);
            var log = Create(asm, "AppLog");
            using var api = (IDisposable)Create(asm, "MihomoClient", cfg);
            using var db = (IDisposable)Create(asm, "SqliteStore", log);
            using var engine = (IDisposable)Create(asm, "WatchdogEngine", cfg, log, api, db);
            var session = new Session(engine, cfg, core, ct);
            await test(session);
            core.CheckErrors();
        }
        finally
        {
            paths.GetMethod("ConfigureRoot", Static)!.Invoke(null, [oldRoot]);
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    private sealed class Session(object engine, object config, Fixture core, CancellationToken ct)
    {
        internal object Engine => engine;
        internal object Config => config;
        internal Fixture Core => core;
        internal object State => Field(engine, "_state")!;
        internal object Snapshot => Get<object>(engine, "Snapshot");
        internal IDictionary Nodes => Get<IDictionary>(State, "Nodes");
        internal object Node(string name) => Nodes[name]!;
        internal double MaxTickMs { get; private set; }

        internal async Task TickAsync()
        {
            ct.ThrowIfCancellationRequested();
            var timer = Stopwatch.StartNew();
            await (Task)engine.GetType().GetMethod("Tick", Instance)!.Invoke(engine, [ct])!;
            MaxTickMs = Math.Max(MaxTickMs, timer.Elapsed.TotalMilliseconds);
            core.CheckErrors();
        }

        internal async Task PrimeAsync()
        {
            await WarmAsync(2);
            Check(core.Selected == "A" && core.Switches.IsEmpty, "initial route changed unexpectedly");
            Check(Get<int>(Node("A"), "SuccessStreak") >= 2, "initial health checks did not complete");
        }

        internal async Task WarmAsync(int rounds)
        {
            for (int i = 0; i < rounds; i++)
            {
                SetField(engine, "_lastOptimizerUtc", DateTime.UtcNow);
                Set(State, "LastLatencyScanUtc", DateTime.UtcNow.AddSeconds(-10));
                await TickAsync();
            }
        }

        internal async Task VoteAsync()
        {
            SetField(engine, "_lastOptimizerUtc", DateTime.UtcNow.AddSeconds(-61));
            Set(State, "LastLatencyScanUtc", DateTime.UtcNow.AddSeconds(-10));
            await TickAsync();
        }

        internal async Task ConfirmAsync(int required, string expected)
        {
            var before = core.Switches.Count;
            for (int i = 1; i <= required; i++)
            {
                await VoteAsync();
                if (i < required)
                    Check(core.Switches.Count == before, $"switched after {i}/{required} votes");
            }
            Check(core.Selected == expected && core.Switches.Count == before + 1,
                  $"expected {expected} after {required} votes, observed {core.Selected}");
            await VoteAsync();
            Check(core.Selected == expected && core.Switches.Count == before + 1,
                  "immediate flapping after confirmed switch");
        }

        internal void ChangePreset(string name) =>
            engine.GetType().GetMethod("ChangePreset", Instance)!.Invoke(engine, [name]);
        internal void AgeDwell(int seconds) => Set(Node(core.Selected), "StableSinceUtc", DateTime.UtcNow.AddSeconds(-seconds));
        internal void AgeSpeed(int seconds) => Set(State, "LastSpeedTestUtc", DateTime.UtcNow.AddSeconds(-seconds));
        internal void History(string name, double reliability, long successes, long failures)
        {
            var n = Node(name);
            foreach (var key in new[] { "Reliability10m", "Reliability1h", "Reliability24h" }) Set(n, key, reliability);
            Set(n, "TotalSuccess", successes);
            Set(n, "TotalFail", failures);
            Set(n, "StableSinceUtc", DateTime.UtcNow.AddHours(-1));
        }
        internal void Speed(string name, double mbps, string endpoint)
        {
            var n = Node(name);
            Set(n, "LastSpeedMbps", mbps);
            Set(n, "SpeedEwmaMbps", mbps);
            Set(n, "LastSpeedMeasurementUtc", DateTime.UtcNow);
            Set(n, "TrustedSpeedUtc", DateTime.UtcNow);
            Set(n, "LastSpeedReliable", true);
            Set(n, "TrustedSpeedEndpoint", endpoint);
            Set(n, "LastSpeedEndpoint", endpoint);
            Set(n, "SpeedHistory", new List<double> { mbps });
        }
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly HttpListener _api = new();
        private readonly TcpListener _proxy = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop;
        private readonly Task _apiLoop, _proxyLoop;
        private readonly ConcurrentQueue<Exception> _errors = new();
        private readonly ConcurrentBag<Task> _requests = new();
        private readonly string[] _nodes;
        private string _selected = "A", _probe = "A";
        internal volatile string RootSelection = Group;
        internal volatile bool HideSelection, IgnoreSelection;
        private int _latencyHits, _maxRequestedBytes;
        internal volatile bool ConnectionsFail;
        internal bool ActiveGame;
        internal int ApiPort { get; }
        internal int ProbePort { get; }
        internal string Selected => Volatile.Read(ref _selected);
        internal int LatencyHits => Volatile.Read(ref _latencyHits);
        internal int MaxRequestedBytes => Volatile.Read(ref _maxRequestedBytes);
        internal ConcurrentQueue<string> Switches { get; } = new();
        internal ConcurrentQueue<string> Probes { get; } = new();
        internal ConcurrentDictionary<string, int> Delays { get; } = new();
        internal ConcurrentDictionary<string, int> BodyDelayMs { get; } = new();

        internal Fixture(int count, CancellationToken ct)
        {
            _nodes = new[] { "A", "B", "C" }.Concat(Enumerable.Range(0, count - 3).Select(i => "extra-" + i)).ToArray();
            foreach (var node in _nodes) Delays[node] = node switch { "A" => 40, "B" => 100, "C" => 180, _ => 220 };
            _stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            using var reservation = new TcpListener(IPAddress.Loopback, 0);
            reservation.Start();
            ApiPort = ((IPEndPoint)reservation.LocalEndpoint).Port;
            reservation.Stop();
            _api.Prefixes.Add($"http://127.0.0.1:{ApiPort}/");
            _api.Start();
            _proxy.Start();
            ProbePort = ((IPEndPoint)_proxy.LocalEndpoint).Port;
            _apiLoop = ServeApiAsync();
            _proxyLoop = ServeProxyAsync();
        }

        private async Task ServeApiAsync()
        {
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    var ctx = await _api.GetContextAsync().WaitAsync(_stop.Token);
                    _requests.Add(HandleApiAsync(ctx));
                }
            }
            catch (Exception ex) when (_stop.IsCancellationRequested && ex is OperationCanceledException or HttpListenerException or ObjectDisposedException) { }
            catch (Exception ex) { _errors.Enqueue(ex); }
        }

        private async Task HandleApiAsync(HttpListenerContext ctx)
        {
            try
            {
                var path = Uri.UnescapeDataString(ctx.Request.Url!.AbsolutePath);
                object body;
                if (ctx.Request.HttpMethod == "PUT")
                {
                    using var doc = await JsonDocument.ParseAsync(ctx.Request.InputStream, cancellationToken: _stop.Token);
                    var node = doc.RootElement.GetProperty("name").GetString()!;
                    Check(Delays.ContainsKey(node), "selector received unknown node");
                    if (path == "/proxies/" + Group)
                    {
                        Switches.Enqueue(Selected + "->" + node);
                        if (!IgnoreSelection) Volatile.Write(ref _selected, node);
                    }
                    else if (path == "/proxies/fixture-probe")
                    {
                        Probes.Enqueue(node);
                        Volatile.Write(ref _probe, node);
                    }
                    else throw new Exception("Unexpected production PUT " + path);
                    body = new { ok = true };
                }
                else if (path == "/version") body = new { version = "fixture" };
                else if (path == "/proxies/fixture-root") body = new { now = RootSelection, all = new[] { Group, "DIRECT", "Fixture-Empty" } };
                else if (path == "/proxies/Fixture-Empty") body = new { now = "", all = Array.Empty<string>() };
                else if (path == "/proxies/" + Group) body = new { now = HideSelection ? "" : Selected, all = _nodes };
                else if (path == "/proxies/fixture-probe") body = new { now = Volatile.Read(ref _probe), all = _nodes };
                else if (path == "/proxies/fixture-other") body = new { now = "DIRECT", all = new[] { "DIRECT" } };
                else if (path.StartsWith("/proxies/") && path.EndsWith("/delay"))
                {
                    var node = path[9..^6];
                    Interlocked.Increment(ref _latencyHits);
                    if (!Delays.TryGetValue(node, out var delay)) { ctx.Response.StatusCode = 404; body = new { }; }
                    else if (delay == 0) { ctx.Response.StatusCode = 504; body = new { }; }
                    else body = new { delay };
                }
                else if (path == "/configs") body = new
                {
                    mode = "rule",
                    listeners = new[] { new { port = ProbePort, proxy = "fixture-probe", type = "mixed", listen = "127.0.0.1" } }
                };
                else if (path == "/providers/proxies") body = new { providers = new Dictionary<string, object>() };
                else if (path == "/connections" && ConnectionsFail)
                {
                    ctx.Response.StatusCode = 503;
                    body = new { };
                }
                else if (path == "/connections") body = new
                {
                    downloadTotal = 0L, uploadTotal = 0L,
                    connections = ActiveGame ? new object[] { new { id = "game", chains = new[] { Selected, Group },
                        metadata = new { process = "fixture-game.exe" } } } : Array.Empty<object>()
                };
                else { ctx.Response.StatusCode = 404; body = new { }; }
                var bytes = JsonSerializer.SerializeToUtf8Bytes(body);
                ctx.Response.ContentType = "application/json";
                ctx.Response.ContentLength64 = bytes.Length;
                await ctx.Response.OutputStream.WriteAsync(bytes, _stop.Token);
            }
            catch (Exception ex) when (_stop.IsCancellationRequested && ex is OperationCanceledException or HttpListenerException or ObjectDisposedException or IOException) { }
            catch (Exception ex) { _errors.Enqueue(ex); }
            finally { ctx.Response.Close(); }
        }

        private async Task ServeProxyAsync()
        {
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    var socket = await _proxy.AcceptTcpClientAsync(_stop.Token);
                    _requests.Add(HandleProxyAsync(socket));
                }
            }
            catch (Exception ex) when (_stop.IsCancellationRequested && ex is OperationCanceledException or SocketException or ObjectDisposedException) { }
            catch (Exception ex) { _errors.Enqueue(ex); }
        }

        private async Task HandleProxyAsync(TcpClient socket)
        {
            using (socket)
            {
                try
                {
                    await using var stream = socket.GetStream();
                    using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                    var request = await reader.ReadLineAsync(_stop.Token);
                    var line = request?.Split(' ');
                    Check(line is { Length: 3 } && line[0] == "GET" && line[1].StartsWith("http://fixture-speed.invalid/"),
                          "unexpected proxy request");
                    var url = new Uri(line![1]);
                    Check(url.Query.StartsWith("?bytes=") && int.TryParse(url.Query[7..], out _), "missing speed byte count");
                    var count = int.Parse(url.Query[7..]);
                    Check(count > 0 && count <= 1048576, "fixture requested more than configured 1 MiB");
                    Interlocked.Exchange(ref _maxRequestedBytes, Math.Max(MaxRequestedBytes, count));
                    while (!string.IsNullOrEmpty(await reader.ReadLineAsync(_stop.Token))) { }
                    var node = Volatile.Read(ref _probe);
                    var pause = BodyDelayMs.TryGetValue(node, out var ms) ? ms : 100;
                    await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {count}\r\nConnection: close\r\n\r\n"), _stop.Token);
                    var chunk = new byte[131072];
                    for (int sent = 0; sent < count;)
                    {
                        if (sent > 0) await Task.Delay(pause, _stop.Token);
                        int n = Math.Min(chunk.Length, count - sent);
                        await stream.WriteAsync(chunk.AsMemory(0, n), _stop.Token);
                        sent += n;
                    }
                }
                catch (Exception ex) when (_stop.IsCancellationRequested && ex is OperationCanceledException or IOException or ObjectDisposedException) { }
                catch (Exception ex) { _errors.Enqueue(ex); }
            }
        }

        internal void CheckErrors()
        {
            if (_errors.TryPeek(out var error)) throw new Exception("Loopback profile fixture failed", error);
        }

        public async ValueTask DisposeAsync()
        {
            _stop.Cancel();
            _api.Close();
            _proxy.Stop();
            try { await Task.WhenAll(_apiLoop, _proxyLoop, Task.WhenAll(_requests.ToArray())).WaitAsync(TimeSpan.FromSeconds(3)); }
            catch (Exception) when (_stop.IsCancellationRequested) { }
            _stop.Dispose();
        }
    }
}
