using System.Collections.Concurrent;
using System.Text;

namespace ClashSmartWatchdog;

internal sealed class AppLog
{
    private readonly object _gate = new();
    private readonly ConcurrentQueue<AppEvent> _recent = new();
    public event Action<AppEvent>? EventAdded;

    public void Info(string kind, string message) => Write("INFO", kind, message);
    public void Warn(string kind, string message) => Write("WARN", kind, message);
    public void Error(string kind, string message) => Write("ERROR", kind, message);

    public IReadOnlyList<AppEvent> Recent(int max = 200) => _recent.Reverse().Take(max).Reverse().ToArray();

    private void Write(string level, string kind, string message)
    {
        // Controller messages can contain newlines/NUL and enormous payloads.
        // Keep each log record on one bounded physical line.
        var ev = new AppEvent
        {
            Time = DateTime.Now, Level = level,
            Kind = SingleLine(kind, 128), Message = SingleLine(message, 8192)
        };
        _recent.Enqueue(ev);
        while (_recent.Count > 500 && _recent.TryDequeue(out _)) { }
        try
        {
            lock (_gate)
            {
                RotateIfNeeded();
                // Persist exactly the same normalized event shown in the UI.
                // Never write raw controller strings to disk: they may contain
                // forged log records, CRLF or megabytes of unbounded data.
                File.AppendAllText(Paths.Log, FormatForDisk(ev),
                    new UTF8Encoding(false));
            }
        }
        catch (Exception ex)
        {
            Paths.EmergencyWrite($"LOG-WRITE-FAIL [{level}] [{ev.Kind}] {ev.Message} :: {ex.Message}");
        }
        RaiseEventAdded(ev);
    }

    private void RaiseEventAdded(AppEvent ev)
    {
        var handlers = EventAdded;
        if (handlers == null) return;
        foreach (Action<AppEvent> handler in handlers.GetInvocationList())
        {
            try { handler(ev); }
            catch (Exception ex)
            {
                Paths.EmergencyWrite("LOG-SUBSCRIBER-FAIL " + ex.Message);
            }
        }
    }

    private static string FormatForDisk(AppEvent ev) =>
        $"{ev.Time:yyyy-MM-dd HH:mm:ss} [{ev.Level}] [{ev.Kind}] {ev.Message}\r\n";

    // Executable regression gate: inject multiline and oversized third-party
    // data into the SAME formatting path used for on-disk watchdog.log.
    internal static bool RunSelfTest()
    {
        var raw = new string('M', 25000) + "\r\n[ERROR] [FAKE] forged disk entry\nNEXT";
        var ev = new AppEvent
        {
            Time = new DateTime(2026, 1, 2, 3, 4, 5),
            Level = "WARN",
            Kind = SingleLine("Mihomo\r\nFAKE", 128),
            Message = SingleLine(raw, 8192)
        };
        var physicalLine = FormatForDisk(ev);
        return physicalLine.StartsWith("2026-01-02 03:04:05 [WARN] [Mihomo  FAKE] ", StringComparison.Ordinal) &&
               physicalLine.EndsWith("\r\n", StringComparison.Ordinal) &&
               physicalLine.Count(c => c == '\n') == 1 &&
               physicalLine.Length < 8500 &&
               !physicalLine.Contains("[ERROR] [FAKE]", StringComparison.Ordinal) &&
               physicalLine.Contains("[truncated]", StringComparison.Ordinal);
    }

    private static string SingleLine(string? value, int maxChars)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        var bounded = value.Length > maxChars ? value[..maxChars] + "… [truncated]" : value;
        return bounded.Replace('\r', ' ').Replace('\n', ' ').Replace('\0', ' ');
    }

    // Pin every available segment before rotation can rename any of them.
    // The writer lock protects only the opens, never a scan or UI operation.
    internal (List<FileStream> Streams, bool Partial) OpenLogSegments(string path)
    {
        var streams = new List<FileStream>();
        bool partial = false;
        lock (_gate)
        {
            for (int i = 4; i >= 0; i--)
            {
                var file = i == 0 ? path : path + "." + i;
                try { streams.Add(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)); }
                catch (FileNotFoundException) { }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { partial = true; }
            }
        }
        return (streams, partial);
    }

    private static void RotateIfNeeded()
    {
        try
        {
            var f = new FileInfo(Paths.Log);
            if (!f.Exists || f.Length < 8L * 1024 * 1024) return;
            for (int i = 3; i >= 1; i--)
            {
                var src = Paths.Log + "." + i;
                var dst = Paths.Log + "." + (i + 1);
                if (File.Exists(src)) File.Move(src, dst, true);
            }
            File.Move(Paths.Log, Paths.Log + ".1", true);
        }
        catch { }
    }
}
