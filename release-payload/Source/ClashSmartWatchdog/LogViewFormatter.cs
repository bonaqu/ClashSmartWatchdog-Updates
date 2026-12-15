using System.Globalization;
using System.Text;

namespace ClashSmartWatchdog;

internal readonly record struct LogViewResult(string Text, int Shown, int Total, int Suppressed,
    int Matches, string Range, int Files = 0, bool Partial = false);

internal static class LogViewFormatter
{
    private sealed class Row(string line)
    {
        public readonly string Text = line;
        public int Count = 1;
        public string Last = "";
        public override string ToString() => Count == 1 ? Text : $"{Text}  ·  ×{Count} · до {Last}";
    }

    internal static LogViewResult Format(string raw, string search, bool collapseWebSocketRetries) =>
        Format(raw.Split('\n', StringSplitOptions.RemoveEmptyEntries), search, collapseWebSocketRetries,
            "", DateTime.MinValue, CancellationToken.None);

    private static bool Timestamp(string line, out DateTime value) =>
        DateTime.TryParseExact(line.AsSpan(0, Math.Min(19, line.Length)), "yyyy-MM-dd HH:mm:ss",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out value);

    private static LogViewResult Format(IEnumerable<string> lines, string search, bool collapse,
        string level, DateTime since, CancellationToken cancel)
    {
        var visible = new Queue<Row>();
        var incidents = new Dictionary<string, Row>(StringComparer.Ordinal);
        int total = 0, matches = 0, suppressed = 0, size = 0;
        DateTime last = default;
        search = search.Trim();
        foreach (var original in lines)
        {
            cancel.ThrowIfCancellationRequested();
            var line = original.TrimEnd('\r');
            if (line.Length == 0) continue;
            total++;
            Timestamp(line, out var time);
            // Observe recovery even if a level/text filter hides the INFO line.
            string? key = null;
            var marker = collapse ? line.IndexOf(" [WS] ", StringComparison.Ordinal) : -1;
            if (marker >= 0)
            {
                var message = line[(marker + 6)..];
                var ws = message.IndexOf(" WebSocket ", StringComparison.Ordinal);
                if (ws > 0 && ws < 48)
                {
                    var source = message[..ws];
                    if (message[(ws + 11)..].StartsWith("recovered", StringComparison.Ordinal))
                        incidents.Remove(source);
                    else if (line.Contains("WebSocket reconnect:", StringComparison.Ordinal) &&
                        message[(ws + 11)..].StartsWith("reconnect:", StringComparison.Ordinal))
                        key = source;
                }
            }
            if (time < since || (level.Length > 0 && (line.Length < 20 ||
                !line.AsSpan(20).StartsWith(level, StringComparison.Ordinal))) ||
                (search.Length > 0 && !line.Contains(search, StringComparison.CurrentCultureIgnoreCase))) continue;
            matches++;
            last = time;
            if (key != null && incidents.TryGetValue(key, out var existing))
            {
                existing.Count++;
                existing.Last = time == default ? line.Split(' ', 2)[0] : time.ToString("dd.MM HH:mm:ss");
                suppressed++;
                continue;
            }
            var row = new Row(line);
            if (key != null) incidents[key] = row;
            visible.Enqueue(row);
            size += line.Length;
            while (visible.Count > 1000 || (visible.Count > 1 && size > 512 * 1024))
            {
                var removed = visible.Dequeue();
                size -= removed.Text.Length;
                if (incidents.ContainsValue(removed))
                    incidents.Remove(incidents.First(pair => pair.Value == removed).Key);
            }
        }
        var range = !visible.TryPeek(out var oldest) || !Timestamp(oldest.Text, out var first) || last == default ? "" : $"{first:dd.MM HH:mm:ss} – {last:dd.MM HH:mm:ss}";
        return new LogViewResult(string.Join(Environment.NewLine, visible), visible.Count, total, suppressed, matches, range);
    }

    // Read a point-in-time selection of files without blocking AppLog rotation.
    // The text box receives only a bounded tail of the matching rows.
    internal static LogViewResult Archives(string path, AppLog log, string search, bool collapse,
        string level, DateTime since, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var (streams, partial) = log.OpenLogSegments(path);
        IEnumerable<string> Lines()
        {
            foreach (var stream in streams)
            {
                using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
                while (reader.ReadLine() is { } line) yield return line;
            }
        }
        try
        {
            var result = Format(Lines(), search, collapse, level, since, cancel);
            return result with { Files = streams.Count, Partial = partial };
        }
        finally { foreach (var stream in streams) stream.Dispose(); }
    }

    internal static bool RunSelfTest()
    {
        const string raw =
            "2026-01-01 [WARN] [WS] Traffic WebSocket reconnect: connection refused\n" +
            "2026-01-02 [INFO] [SWITCH] changed node\n" +
            "2026-01-03 [WARN] [WS] Traffic WebSocket reconnect: connection refused\n" +
            "2026-01-04 [WARN] [WS] Mihomo log WebSocket reconnect: connection refused\n" +
            "2026-01-05 [WARN] [WS] Traffic WebSocket reconnect: connection refused";
        var grouped = Format(raw, "", true);
        var rawView = Format(raw, "", false);
        var filtered = Format(raw, "SWITCH", true);
        string[] recovery = [
            "2026-01-01 10:00:00 [WARN] [WS] Traffic WebSocket reconnect: refused",
            "2026-01-01 10:00:01 [WARN] [WS] Traffic WebSocket reconnect: refused",
            "2026-01-01 10:00:02 [INFO] [WS] Traffic WebSocket recovered after reconnect.",
            "2026-01-01 10:00:03 [WARN] [WS] Traffic WebSocket reconnect: refused"
        ];
        var incidents = Format(recovery, "refused", true, "[WARN]", DateTime.MinValue, CancellationToken.None);
        var deep = Format(recovery.Concat(Enumerable.Repeat("2026-01-01 10:00:06 [INFO] event", 350)),
            "refused", false, "[WARN]", new DateTime(2026,1,1,10,0,2), CancellationToken.None);
        return incidents.Shown == 2 && incidents.Suppressed == 1 && incidents.Text.Contains("×2") &&
               incidents.Text.Contains("10:00:03") && deep.Shown == 1 && deep.Text.Contains("10:00:03") &&
               grouped.Total == 5 && grouped.Shown == 3 &&
               grouped.Suppressed == 2 && grouped.Text.Contains("[SWITCH]") &&
               grouped.Text.Contains("Mihomo log WebSocket") &&
               rawView.Shown == 5 && rawView.Suppressed == 0 &&
               filtered.Shown == 1 && filtered.Suppressed == 0 &&
               filtered.Text.Contains("changed node");
    }
}
