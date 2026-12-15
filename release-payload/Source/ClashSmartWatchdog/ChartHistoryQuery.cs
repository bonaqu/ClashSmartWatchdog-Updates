using System.Globalization;
using System.Text;

namespace ClashSmartWatchdog;

internal sealed record HistoryTarget(string Group, string Node)
{
    public override string ToString() => $"{Node}  ·  {Group}";
}

internal sealed record HistorySwitch(DateTime Time, string Detail);

internal sealed class HistorySeries(DateTime start, DateTime end)
{
    internal DateTime Start { get; } = start;
    internal DateTime End { get; } = end;
    internal List<ChartPoint> Latency { get; } = [];
    internal List<ChartPoint> Score { get; } = [];
    internal List<ChartPoint> Speed { get; } = [];
    internal List<ChartPoint> Archive { get; } = [];
    internal List<HistorySwitch> Switches { get; } = [];
    internal double? MeanLatency, MeanScore, MeanSpeed;
    internal long Reliable, Approximate;
}

internal static class ChartHistoryQuery
{
    private const int TargetBuckets = 1200;
    private const int MaximumResults = TargetBuckets + 2;
    private const int MaximumDots = 4000;

    internal static int BucketSeconds(TimeSpan range) =>
        (int)Math.Clamp(Math.Ceiling(Math.Max(1.0, range.TotalSeconds) / TargetBuckets), 1, int.MaxValue);

    private static string Encode(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value));
    private static string Decode(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        try { return Encoding.UTF8.GetString(Convert.FromBase64String(value)); }
        catch (FormatException) { return ""; }
    }

    private static double? Number(Dictionary<string, string> row, string column) =>
        double.TryParse(row.GetValueOrDefault(column), NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
            && double.IsFinite(n) ? n : null;

    private static long Integer(Dictionary<string, string> row, string column) =>
        long.TryParse(row.GetValueOrDefault(column), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;

    // Run the cross-group catalogue scan only upon explicit archive access.
    internal static HistoryTarget[] ArchiveTargets(SqliteStore store) =>
        store.Query("SELECT group_b64,node_b64 FROM samples UNION SELECT group_b64,node_b64 FROM speed_tests;")
            .Select(r => new HistoryTarget(Decode(r["group_b64"]), Decode(r["node_b64"])))
            .Where(t => !string.IsNullOrWhiteSpace(t.Node) && !string.IsNullOrWhiteSpace(t.Group))
            .OrderBy(t => t.Group).ThenBy(t => t.Node).ToArray();

    internal static HistorySeries GetSeries(SqliteStore store, HistoryTarget target, TimeSpan range,
        DateTimeOffset now, bool includeArchive, bool dashboard = false)
    {
        var since = now.Subtract(range).ToUnixTimeSeconds();
        var until = now.ToUnixTimeSeconds();
        var firstMs = now.Subtract(range).ToUnixTimeMilliseconds();
        var lastMs = now.ToUnixTimeMilliseconds();
        var series = new HistorySeries(DateTimeOffset.FromUnixTimeSeconds(since).UtcDateTime, now.UtcDateTime);
        if (!store.Available) throw new IOException("Хранилище истории недоступно.");
        var group = Encode(target.Group);
        var node = Encode(target.Node);
        var bucket = BucketSeconds(range);
        var filter = $"group_b64='{group}' AND node_b64='{node}'";
        // One scan over snapshots. SUM and COUNT preserve the weight of uneven
        // buckets. Legacy speeds stay in a separate, explicitly labelled view.
        var archiveColumn = includeArchive ? ", AVG(NULLIF(speed,0)) AS archive" : "";
        var rows = store.Query(
            "SELECT MAX(ts) AS ts, MIN(ts) AS first_ts, MAX(CASE WHEN state='fleet' THEN 1 ELSE 0 END) AS fleet," +
            " SUM(NULLIF(latency,0)) AS latency_sum, COUNT(NULLIF(latency,0)) AS latency_n, SUM(score) AS score_sum, COUNT(score) AS score_n" +
            $"{archiveColumn} FROM samples WHERE {filter} AND ts>={since} AND ts<={until} " +
            $"GROUP BY CAST((ts - {since}) / {bucket} AS INTEGER) " +
            $"ORDER BY ts ASC LIMIT {MaximumResults};");
        double latencySum = 0, scoreSum = 0;
        long latencyCount = 0, scoreCount = 0;
        foreach (var row in rows)
        {
            var ts = Integer(row, "ts");
            if (ts < since || ts > until || ts < DateTimeOffset.MinValue.ToUnixTimeSeconds() ||
                ts > DateTimeOffset.MaxValue.ToUnixTimeSeconds()) continue;
            var at = DateTimeOffset.FromUnixTimeSeconds(ts).UtcDateTime;
            var first = DateTimeOffset.FromUnixTimeSeconds(Math.Clamp(Integer(row, "first_ts"), since, ts)).UtcDateTime;
            var fleet = Integer(row, "fleet") > 0;
            var latencyN = Integer(row, "latency_n");
            var scoreN = Integer(row, "score_n");
            if (latencyN > 0 && Number(row, "latency_sum") is double latency)
            {
                latencyCount += latencyN;
                latencySum += latency;
                series.Latency.Add(new(at, latency / latencyN, first, fleet));
            }
            if (scoreN > 0 && Number(row, "score_sum") is double score)
            {
                scoreCount += scoreN;
                scoreSum += score;
                series.Score.Add(new(at, score / scoreN, first, fleet));
            }
            if (includeArchive && Number(row, "archive") is double speed && speed > 0)
                series.Archive.Add(new(at, speed, first, fleet));
        }
        if (latencyCount > 0) series.MeanLatency = latencySum / latencyCount;
        if (scoreCount > 0) series.MeanScore = scoreSum / scoreCount;

        // A separate event per accepted test, including same-time and equal-valued
        // observations. The cap applies only to painting, never to the summary.
        var scope = $"FROM speed_tests WHERE {filter} AND ts_ms>={firstMs} AND ts_ms<={lastMs} AND mbps>0";
        var cap = dashboard ? 400 : MaximumDots;
        var tests = store.Query($"SELECT ts_ms,mbps,reliable,server_b64,transport,bytes {scope} ORDER BY ts_ms DESC,rowid DESC LIMIT {cap};");
        for (var i = tests.Count - 1; i >= 0; --i)
        {
            var row = tests[i];
            if (Number(row, "mbps") is not double mbps) continue;
            var at = DateTimeOffset.FromUnixTimeMilliseconds(Integer(row, "ts_ms")).UtcDateTime;
            var detail = $"{Decode(row["server_b64"])} · {row["transport"]} · {Integer(row, "bytes"):N0} Б";
            series.Speed.Add(new(at, mbps, Approximate: row["reliable"] != "1", Detail: detail));
        }
        if (!dashboard)
        {
            var summary = store.Query("SELECT COUNT(*) AS n, SUM(reliable) AS valid_n," +
                 $" AVG(CASE WHEN reliable=1 THEN mbps END) AS mean_speed {scope};").Single();
            series.Reliable = Integer(summary, "valid_n");
            series.Approximate = Integer(summary, "n") - series.Reliable;
            series.MeanSpeed = Number(summary, "mean_speed");
        }

        var changes = store.Query("SELECT ts,from_b64,to_b64,reason_b64 FROM switches " +
            $"WHERE group_b64='{group}' AND ts>={since} AND ts<={until} AND (from_b64='{node}' OR to_b64='{node}') " +
            $"ORDER BY ts DESC LIMIT {MaximumResults};");
        foreach (var row in changes)
        {
            var at = DateTimeOffset.FromUnixTimeSeconds(Integer(row, "ts")).UtcDateTime;
            series.Switches.Add(new(at, $"{Decode(row["from_b64"])} → {Decode(row["to_b64"])} · {Decode(row["reason_b64"])}"));
        }
        return series;
    }

    // Hosted, isolated Windows CI only. No live network, subscription, or user DB.
    // Time the old three scans and the new query separately from STA delivery.
    internal static async Task<string> ExerciseLoadAsync(Control owner, WatchdogEngine engine)
    {
        if (Paths.IsDefaultRoot || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
            throw new InvalidOperationException("History load test requires an isolated CI root.");
        var store = engine.Store;
        var testGroup = "chart-load-" + Guid.NewGuid().ToString("N");
        var group = Encode(testGroup);
        var target = new HistoryTarget(testGroup, "fixture");
        var node = Encode(target.Node);
        var now = DateTimeOffset.UtcNow;
        var until = now.ToUnixTimeSeconds();
        var since = until - 30 * 86400L;
        var range = TimeSpan.FromDays(30);
        try
        {
            store.Exec($@"WITH RECURSIVE seq(i) AS (SELECT 0 UNION ALL SELECT i+1 FROM seq WHERE i<8639)
                INSERT INTO samples(ts,group_b64,node_b64,latency,speed,score,state)
                SELECT {since}+i*300,'{group}','{node}', 20+i%30,50+i%100,80+i%10,'fleet' FROM seq;");
            using var reader = SqliteStore.OpenHistoryReader(CancellationToken.None);
            void Legacy(string metric, List<ChartPoint> output)
            {
                var values = reader.Query(
                    $"SELECT MAX(ts) AS ts, AVG({metric}) AS value FROM samples " +
                    $"WHERE node_b64='{node}' AND group_b64='{group}' AND ts>={since} AND ts<={until} " +
                    $"GROUP BY CAST((ts - {since}) / {BucketSeconds(range)} AS INTEGER) ORDER BY ts ASC LIMIT {MaximumResults};");
                output.EnsureCapacity(values.Count);
                foreach (var r in values)
                    output.Add(new ChartPoint(DateTimeOffset.FromUnixTimeSeconds(Integer(r, "ts")).UtcDateTime,
                        Number(r, "value") ?? double.NaN));
            }
            // sqlite3_exec formats REAL values as decimal strings. The old
            // AVG and a managed SUM/COUNT can differ by the last few digits.
            static bool Same(ChartPoint[] before, List<ChartPoint> after) =>
                before.Length == after.Count && before.Zip(after).All(pair =>
                    pair.First.Time == pair.Second.Time && Math.Abs(pair.First.Value - pair.Second.Value) < 1e-10);
            HistorySeries Read() => GetSeries(reader, target, range, now, true);
            HistorySeries ThreeScans()
            {
                var before = new HistorySeries(DateTimeOffset.FromUnixTimeSeconds(since).UtcDateTime, now.UtcDateTime);
                Legacy("latency", before.Latency);
                Legacy("speed", before.Archive);
                Legacy("score", before.Score);
                return before;
            }
            // Warm both paths and check the same snapshot before timing.
            var baseline = ThreeScans();
            var chart = Read();
            if (chart.Latency.Count != TargetBuckets || !Same(baseline.Latency.ToArray(), chart.Latency) ||
                !Same(baseline.Archive.ToArray(), chart.Archive) || !Same(baseline.Score.ToArray(), chart.Score))
                throw new InvalidDataException("Combined history projection changed chart data.");

            static double Median(List<double> values)
            {
                var ordered = values.Order().ToArray();
                return (ordered[(ordered.Length - 1) / 2] + ordered[ordered.Length / 2]) / 2;
            }
            static double Measure(Func<HistorySeries> query)
            {
                var timer = System.Diagnostics.Stopwatch.StartNew();
                var result = query();
                var elapsed = timer.Elapsed.TotalMilliseconds;
                if (result.Latency.Count != TargetBuckets) throw new InvalidDataException("Missing history points.");
                return elapsed;
            }
            var oldTimes = new List<double>();
            var newTimes = new List<double>();
            for (int i = 0; i < 12; ++i)
            {
                if (i % 2 == 0) oldTimes.Add(Measure(ThreeScans));
                newTimes.Add(Measure(Read));
                if (i % 2 != 0) oldTimes.Add(Measure(ThreeScans));
            }

            // Compare responsiveness using the same UI renderer, writer and
            // isolated queue fixture. Include a warm-up for first-use font and
            // GDI costs, recorded separately from steady-state measurements.
            async Task<(double Render, double Wait)> Loaded(Func<HistorySeries> query)
            {
                var write = Task.Run(() =>
                {
                    for (int i = 0; i < 400; ++i)
                        store.AddSample(testGroup, new NodeStats { Name = $"fixture-{i}" }, 0, 0, "fleet");
                });
                var manual = Task.Run(() => engine.ExerciseManualSpeedForSelfTestAsync());
                var reload = Task.Run(query);
                var paint = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
                owner.BeginInvoke((Action)(() =>
                {
                    try
                    {
                        using var panel = new TimeSeriesPanel { Size = new Size(920, 260) };
                        using var bitmap = new Bitmap(panel.Width, panel.Height);
                        var draw = System.Diagnostics.Stopwatch.StartNew();
                        panel.SetPoints(chart.Latency, chart);
                        panel.DrawToBitmap(bitmap, new Rectangle(Point.Empty, panel.Size));
                        paint.TrySetResult(draw.Elapsed.TotalMilliseconds);
                    }
                    catch (Exception ex) { paint.TrySetException(ex); }
                }));
                var worst = 0d;
                do
                {
                    var response = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
                    var posted = System.Diagnostics.Stopwatch.GetTimestamp();
                    owner.BeginInvoke((Action)(() => response.TrySetResult(
                        System.Diagnostics.Stopwatch.GetElapsedTime(posted).TotalMilliseconds)));
                    worst = Math.Max(worst, await response.Task.WaitAsync(TimeSpan.FromSeconds(4)));
                    await Task.Delay(5);
                } while (!write.IsCompleted || !manual.IsCompleted || !reload.IsCompleted);
                await write;
                var drawMs = await paint.Task;
                if (!await manual || (await reload).Latency.Count != TargetBuckets)
                    throw new InvalidDataException("History load interfered with a manual probe.");
                return (drawMs, worst);
            }
            var cold = await Loaded(Read);
            var prior = new List<double>();
            var updated = new List<double>();
            for (int i = 0; i < 4; ++i)
            {
                if (i % 2 == 0) prior.Add((await Loaded(ThreeScans)).Wait);
                updated.Add((await Loaded(Read)).Wait);
                if (i % 2 != 0) prior.Add((await Loaded(ThreeScans)).Wait);
            }
            return $"30d/8640 rows, {TargetBuckets} chart points equal; median of 12 pairs: three scans {Median(oldTimes):F2} ms, combined + events {Median(newTimes):F2} ms; " +
                $"400 fleet writes + manual queue fixture + chart read per round; first paint {cold.Render:F2} ms, first UI wait {cold.Wait:F2} ms; " +
                $"median peak UI wait (4 pairs): three scans {Median(prior):F2} ms, combined {Median(updated):F2} ms; max {prior.Max():F2}/{updated.Max():F2} ms";
        }
        finally { store.Exec($"DELETE FROM samples WHERE group_b64='{group}';"); }
    }

    // Isolated UI test. All data below stays on the transaction's own connection.
    internal static bool ExerciseHistoryQueryForSelfTest(SqliteStore store)
    {
        if (!store.Available) return false;
        var node = "__watchdog_chart_regression_" + Guid.NewGuid().ToString("N");
        var b64 = Encode(node);
        var clock = DateTimeOffset.UtcNow;
        var now = clock.ToUnixTimeSeconds();
        var start = now - (29 * 86400L);
        const int count = 7600;
        store.Exec("SAVEPOINT chart_history_regression;");
        try
        {
            store.Exec($@"WITH RECURSIVE seq(i) AS (
                SELECT 0 UNION ALL SELECT i+1 FROM seq WHERE i<{count}
            )
            INSERT INTO samples(ts,group_b64,node_b64,latency)
            SELECT {start} + i*300, 'Y2k=', '{b64}', 20.0 + (i % 30)
            FROM seq;");
            store.Exec($"INSERT INTO samples(ts,group_b64,node_b64,latency) VALUES " +
                $"({now + 172800L},'Y2k=','{b64}',9999)," +
                $"(253402300800,'Y2k=','{b64}',9999);");
            var series = GetSeries(store, new("ci", node), TimeSpan.FromDays(30), clock, false).Latency;
            if (series.Count < 1000 || series.Count > MaximumResults ||
                series.Any(x => x.Time > clock.UtcDateTime || !double.IsFinite(x.Value)) ||
                !series.Zip(series.Skip(1)).All(pair => pair.First.Time <= pair.Second.Time) ||
                series[0].Time >= clock.UtcDateTime.AddDays(-27) ||
                series[^1].Time <= clock.UtcDateTime.AddDays(-4)) return false;

            // Uneven buckets. Seven readings belong to one bucket, the last to another.
            var target = new HistoryTarget("ci", node);
            for (int i = 0; i < 8; ++i)
            {
                var value = i == 7 ? 20 : 100;
                store.Exec($"INSERT INTO samples(ts,group_b64,node_b64,latency,score,speed) VALUES " +
                    $"({now - (i == 7 ? 10 : 130 - i)},'Y2k=','{b64}',{value},{value},777);");
            }
            store.Exec($"INSERT INTO samples(ts,group_b64,node_b64,latency,score) VALUES ({now - 11},'Y2k=','{b64}',0,NULL);");
            var empty = GetSeries(store, target, TimeSpan.FromDays(1), clock, true);
            if (empty.MeanSpeed != null || empty.Speed.Count != 0 || empty.Archive.Count != 2 ||
                empty.MeanLatency != 90 || empty.MeanScore != 90 || empty.Latency.Count != 2) return false;
            var id = Guid.NewGuid();
            var at = clock.UtcDateTime.AddSeconds(-1);
            store.AddSpeedTest(id, at, "ci", node, SpeedProbeReading.Fixture(100));
            store.AddSpeedTest(id, at, "ci", node, SpeedProbeReading.Fixture(100));
            store.AddSpeedTest(Guid.NewGuid(), at, "ci", node, SpeedProbeReading.Fixture(20));
            store.AddSpeedTest(Guid.NewGuid(), at, "B", node, SpeedProbeReading.Fixture(100));
            store.AddSpeedTest(Guid.NewGuid(), at, "B", node, SpeedProbeReading.Fixture(100));
            var a = GetSeries(store, target, TimeSpan.FromMinutes(5), clock, false);
            var b = GetSeries(store, new("B", node), TimeSpan.FromDays(1), clock, false);
            if (a.Speed.Count != 2 || a.MeanSpeed != 60 || a.MeanLatency != 90 || a.MeanScore != 90 ||
                b.Speed.Count != 2 || b.MeanSpeed != 100 || b.MeanScore != null) return false;
            store.AddSpeedTest(Guid.NewGuid(), at, "ci", node, new(333, "DE (curl HTTP)", false, 262144, .1));
            store.Exec($"INSERT INTO switches VALUES({now},'Y2k=','{b64}','Qg==','dGVzdA==');");
            var withShort = GetSeries(store, target, TimeSpan.FromMinutes(5), clock, false);
            return withShort.MeanSpeed == 60 && withShort.Approximate == 1 && withShort.Reliable == 2 &&
                   withShort.Speed[^1].Approximate && withShort.Speed[^1].Detail!.Contains("DE · curl HTTP") &&
                   withShort.Switches.Single().Detail.Contains("test");
        }
        finally
        {
            store.Exec("ROLLBACK TO SAVEPOINT chart_history_regression;");
            store.Exec("RELEASE SAVEPOINT chart_history_regression;");
        }
    }
}
