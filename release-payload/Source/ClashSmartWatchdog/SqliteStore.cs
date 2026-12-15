using System.Runtime.InteropServices;
using System.Text;

namespace ClashSmartWatchdog;

internal sealed class SqliteStore : IDisposable
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ExecCallback(IntPtr data, int argc, IntPtr argv, IntPtr colNames);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ProgressCallback(IntPtr data);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_open16")]
    private static extern int sqlite3_open16([MarshalAs(UnmanagedType.LPWStr)] string filename, out IntPtr db);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string filename,
        out IntPtr db, int flags, IntPtr vfs);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern void sqlite3_progress_handler(IntPtr db, int instructions, ProgressCallback callback, IntPtr data);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_close_v2(IntPtr db);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_exec(IntPtr db, byte[] sql, ExecCallback? callback, IntPtr data, out IntPtr errmsg);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern void sqlite3_free(IntPtr p);

    private readonly object _gate = new();
    private IntPtr _db;
    public bool Available => _db != IntPtr.Zero;

    // Each chart read gets its own consistent, cancellable WAL snapshot.
    // In particular a month-long scan must never sit on the engine writer's lock.
    private readonly ProgressCallback? _progress;
    private readonly CancellationToken _readToken;
    private SqliteStore(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        _readToken = token;
        const int readOnly = 1;
        try
        {
            var rc = sqlite3_open_v2(Paths.Database, out _db, readOnly, IntPtr.Zero);
            if (rc != 0 || !Available) throw new IOException("SQLite chart reader open failed: " + rc);
            _progress = _ => token.IsCancellationRequested ? 1 : 0;
            sqlite3_progress_handler(_db, 20000, _progress, IntPtr.Zero);
            Exec("PRAGMA busy_timeout=1000; BEGIN;");
        }
        catch { Dispose(); throw; }
    }

    internal static SqliteStore OpenHistoryReader(CancellationToken token) => new(token);

    public SqliteStore(AppLog log)
    {
        try
        {
            var rc = sqlite3_open16(Paths.Database, out _db);
            if (rc != 0 || _db == IntPtr.Zero) throw new InvalidOperationException("winsqlite3 open failed: " + rc);
            Exec("PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA busy_timeout=3000;");
            Exec(@"
CREATE TABLE IF NOT EXISTS samples(
 ts INTEGER NOT NULL, group_b64 TEXT NOT NULL, node_b64 TEXT NOT NULL,
 latency REAL, jitter REAL, speed REAL, reliability REAL, score REAL,
 up_mbps REAL, down_mbps REAL, state TEXT);
CREATE INDEX IF NOT EXISTS ix_samples_node_ts ON samples(node_b64,ts);
CREATE INDEX IF NOT EXISTS ix_samples_ts ON samples(ts);
CREATE TABLE IF NOT EXISTS speed_tests(
 id TEXT PRIMARY KEY NOT NULL, ts_ms INTEGER NOT NULL,
 group_b64 TEXT NOT NULL, node_b64 TEXT NOT NULL, server_b64 TEXT NOT NULL,
 transport TEXT NOT NULL, reliable INTEGER NOT NULL, mbps REAL NOT NULL, bytes INTEGER NOT NULL);
CREATE INDEX IF NOT EXISTS ix_speed_tests_target ON speed_tests(group_b64,node_b64,ts_ms);
CREATE INDEX IF NOT EXISTS ix_speed_tests_ts ON speed_tests(ts_ms);
CREATE TABLE IF NOT EXISTS switches(
 ts INTEGER NOT NULL, group_b64 TEXT, from_b64 TEXT, to_b64 TEXT, reason_b64 TEXT);
CREATE INDEX IF NOT EXISTS ix_switches_ts ON switches(ts);
CREATE TABLE IF NOT EXISTS events(
 ts INTEGER NOT NULL, level TEXT, kind TEXT, message_b64 TEXT);
CREATE INDEX IF NOT EXISTS ix_events_ts ON events(ts);
CREATE TABLE IF NOT EXISTS providers(
 ts INTEGER NOT NULL, provider_b64 TEXT, signature TEXT, count INTEGER, summary_b64 TEXT);
CREATE INDEX IF NOT EXISTS ix_providers_ts ON providers(ts);
");
        }
        catch (Exception ex)
        {
            log.Warn("SQLITE", "SQLite disabled: " + ex.Message);
            try { if (_db != IntPtr.Zero) sqlite3_close_v2(_db); } catch { }
            _db = IntPtr.Zero;
        }
    }

    public void AddSample(string group, NodeStats n, double up, double down, string state)
    {
        if (!Available) return;
        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        Exec($"INSERT INTO samples VALUES({ts},'{B64(group)}','{B64(n.Name)}',{F(n.EwmaLatency)},{F(n.JitterEwma)},NULL,{F(n.Reliability)},{F(n.Score)},{F(up)},{F(down)},'{Sql(state)}');");
    }

    // Old samples.speed values are preserved verbatim as archive snapshots.
    // A speed test is recorded once at acceptance, never on a sample timer.
    internal void AddSpeedTest(Guid id, DateTime completedUtc, string group, string node, SpeedProbeReading reading)
    {
        if (!Available || !reading.Measured || completedUtc == default ||
            string.IsNullOrWhiteSpace(group) || string.IsNullOrWhiteSpace(node)) return;
        var ts = new DateTimeOffset(completedUtc.ToUniversalTime()).ToUnixTimeMilliseconds();
        var endpoint = reading.Endpoint ?? "";
        var suffix = endpoint.LastIndexOf(" (curl ", StringComparison.Ordinal);
        var server = suffix < 0 ? endpoint : endpoint[..suffix];
        var transport = suffix < 0 ? ".NET" : endpoint[(suffix + 2)..].TrimEnd(')');
        Exec("INSERT OR IGNORE INTO speed_tests(id,ts_ms,group_b64,node_b64,server_b64,transport,reliable,mbps,bytes) " +
             $"VALUES('{id:N}',{ts},'{B64(group)}','{B64(node)}','{B64(server)}','{Sql(transport)}'," +
             $"{(reading.Reliable ? 1 : 0)},{F(reading.Mbps)},{reading.Bytes});");
    }

    public void AddSwitch(string group, string from, string to, string reason)
    {
        if (!Available) return;
        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        Exec($"INSERT INTO switches VALUES({ts},'{B64(group)}','{B64(from)}','{B64(to)}','{B64(reason)}');");
    }

    public void AddEvent(AppEvent ev)
    {
        if (!Available) return;
        var ts = new DateTimeOffset(ev.Time.ToUniversalTime()).ToUnixTimeSeconds();
        Exec($"INSERT INTO events VALUES({ts},'{Sql(ev.Level)}','{Sql(ev.Kind)}','{B64(ev.Message)}');");
    }

    public void AddProviderSnapshot(string name, string sig, int count, string summary)
    {
        if (!Available) return;
        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        Exec($"INSERT INTO providers VALUES({ts},'{B64(name)}','{Sql(sig)}',{count},'{B64(summary)}');");
    }

    public double GetHourlyAffinity(string group, string node, int localHour, int days = 7)
    {
        if (!Available) return .5;
        var since = DateTimeOffset.UtcNow.AddDays(-days).ToUnixTimeSeconds();
        var hour = localHour.ToString("00");
        var rows = Query($"SELECT AVG(score) AS avgscore FROM samples WHERE group_b64='{B64(group)}' AND node_b64='{B64(node)}' AND ts>={since} AND strftime('%H',datetime(ts,'unixepoch','localtime'))='{hour}';");
        if (rows.Count == 0) return .5;
        if (!double.TryParse(rows[0].GetValueOrDefault("avgscore"), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var v)) return .5;
        return Math.Clamp(v / 100.0, 0, 1);
    }

    public string IntegrityCheck(CancellationToken cancellationToken)
    {
        if (!Available) return "SQLite unavailable";
        cancellationToken.ThrowIfCancellationRequested();
        // A long integrity scan must not hold the writer's lock while the
        // engine is updating node samples and publishing its heartbeat.
        const int readOnly = 1;
        var rc = sqlite3_open_v2(Paths.Database, out var reader, readOnly, IntPtr.Zero);
        try
        {
            if (rc != 0) return "SQLite read-only open failed: " + rc;
            var firstResult = "";
            ExecCallback row = (_, count, values, _) =>
            {
                if (count > 0 && firstResult.Length == 0) firstResult = PtrUtf8(Marshal.ReadIntPtr(values));
                return 0;
            };
            ProgressCallback progress = _ => cancellationToken.IsCancellationRequested ? 1 : 0;
            sqlite3_progress_handler(reader, 20_000, progress, IntPtr.Zero);
            rc = sqlite3_exec(reader, "PRAGMA integrity_check;\0"u8.ToArray(), row, IntPtr.Zero, out var error);
            GC.KeepAlive(progress);
            GC.KeepAlive(row);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (rc != 0) return "SQLite " + rc + ": " + PtrUtf8(error);
                return firstResult.Length == 0 ? "no result" : firstResult;
            }
            finally { if (error != IntPtr.Zero) sqlite3_free(error); }
        }
        finally { if (reader != IntPtr.Zero) sqlite3_close_v2(reader); }
    }

    public void Cleanup(int retentionDays)
    {
        if (!Available) return;
        var cutoff = DateTimeOffset.UtcNow.AddDays(-Math.Max(3, retentionDays)).ToUnixTimeSeconds();
        Exec($"DELETE FROM samples WHERE ts<{cutoff}; DELETE FROM speed_tests WHERE ts_ms<{cutoff * 1000}; DELETE FROM switches WHERE ts<{cutoff}; DELETE FROM events WHERE ts<{cutoff}; DELETE FROM providers WHERE ts<{cutoff};");
        Exec("PRAGMA wal_checkpoint(PASSIVE);");
    }

    public void Exec(string sql)
    {
        lock (_gate)
        {
            if (_db == IntPtr.Zero) return;
            var bytes = Encoding.UTF8.GetBytes(sql + "\0");
            var rc = sqlite3_exec(_db, bytes, null, IntPtr.Zero, out var err);
            if (rc != 0)
            {
                var msg = PtrUtf8(err);
                if (err != IntPtr.Zero) sqlite3_free(err);
                throw new InvalidOperationException("SQLite " + rc + ": " + msg);
            }
        }
    }

    public List<Dictionary<string, string>> Query(string sql)
    {
        var rows = new List<Dictionary<string, string>>();
        lock (_gate)
        {
            if (_db == IntPtr.Zero) return rows;
            // For a single SELECT, SQLite repeats identical column names in
            // every row. Decode them once per result and reserve the row size.
            // Keep the original callback behaviour for multi-statement queries.
            bool cacheNames = !sql.TrimEnd().TrimEnd(';').Contains(';');
            string?[]? columns = null;
            ExecCallback cb = (_, argc, argv, colNames) =>
            {
                if (cacheNames && columns?.Length != argc) columns = new string?[argc];
                var row = new Dictionary<string, string>(argc, StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < argc; i++)
                {
                    var key = columns == null ? PtrUtf8(Marshal.ReadIntPtr(colNames, i * IntPtr.Size))
                        : (columns[i] ??= PtrUtf8(Marshal.ReadIntPtr(colNames, i * IntPtr.Size)));
                    var val = PtrUtf8(Marshal.ReadIntPtr(argv, i * IntPtr.Size));
                    row[key] = val;
                }
                rows.Add(row);
                return 0;
            };
            _readToken.ThrowIfCancellationRequested();
            var bytes = Encoding.UTF8.GetBytes(sql + "\0");
            var rc = sqlite3_exec(_db, bytes, cb, IntPtr.Zero, out var err);
            GC.KeepAlive(cb);
            if (rc != 0)
            {
                var msg = PtrUtf8(err);
                if (err != IntPtr.Zero) sqlite3_free(err);
                _readToken.ThrowIfCancellationRequested();
                throw new InvalidOperationException("SQLite " + rc + ": " + msg);
            }
        }
        return rows;
    }

    private static string PtrUtf8(IntPtr p) => p == IntPtr.Zero ? "" : Marshal.PtrToStringUTF8(p) ?? "";

    private static string B64(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s ?? ""));
    private static string Sql(string s) => (s ?? "").Replace("'", "''");
    private static string F(double v) => double.IsFinite(v) ? v.ToString("0.########", System.Globalization.CultureInfo.InvariantCulture) : "0";
    public void Dispose() { lock (_gate) { if (_db != IntPtr.Zero) { sqlite3_close_v2(_db); _db = IntPtr.Zero; GC.KeepAlive(_progress); } } }
}

internal readonly record struct ChartPoint(DateTime Time, double Value, DateTime BucketStart = default,
    bool Fleet = false, bool Approximate = false, string? Detail = null);
