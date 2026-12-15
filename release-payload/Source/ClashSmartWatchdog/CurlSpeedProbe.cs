using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ClashSmartWatchdog;

/// <summary>
/// Backup for built-in endpoints only. Require support for an in-flight
/// size limit and response-header metadata. Never use a PATH executable,
/// user curlrc, shell, direct route, insecure TLS, or raw diagnostic output.
/// </summary>
internal static class CurlSpeedProbe
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static int _supported;
    private const int Small = 262144, Initial = 1048576, Max = 4194304;
    private const string Format = "%{http_code}\n%{http_connect}\n%{size_download}\n%{time_starttransfer}\n%{time_total}\n%{time_appconnect}\n%{ssl_verify_result}\n%{header_json}";
    private sealed record Endpoint(string Name, string Url, bool Range, bool Socks)
    {
        internal string Identity => Name + (Socks ? " (curl SOCKS5)" : " (curl HTTP)");
    }
    private sealed record ProcessResult(int Exit, string Output);
    private sealed record Metrics(int Status, int Connect, int Bytes, double Start, double Total, double Tls,
        int Verify, string Headers);

    internal static async Task<string?> ResolveAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var path = Path.Combine(Environment.SystemDirectory, "curl.exe");
        if (!File.Exists(path) || Volatile.Read(ref _supported) < 0) return null;
        if (Volatile.Read(ref _supported) > 0) return path;
        try
        {
            var psi = StartInfo(path);
            psi.ArgumentList.Add("-q");
            psi.ArgumentList.Add("--version");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMilliseconds(900));
            var r = await RunAsync(psi, timeout.Token).ConfigureAwait(false);
            var supported = r.Exit == 0 && SupportsVersion(r.Output);
            Volatile.Write(ref _supported, supported ? 1 : -1);
            return supported ? path : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // A busy system is not proof of an unsupported installation.
            return null;
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException)
        {
            Volatile.Write(ref _supported, -1);
            return null;
        }
    }

    private static bool SupportsVersion(string output)
    {
        var m = Regex.Match(output, @"\Acurl (\d+\.\d+\.\d+)\b");
        return m.Success && Version.TryParse(m.Groups[1].Value, out var version) &&
            version >= new Version(8, 4, 0);
    }

    private static ProcessStartInfo StartInfo(string executable)
    {
        var psi = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        // Do not inherit settings that can log secrets or alter CA selection.
        foreach (var key in new[] { "SSLKEYLOGFILE", "CURL_CA_BUNDLE", "SSL_CERT_FILE", "SSL_CERT_DIR" })
            psi.Environment.Remove(key);
        return psi;
    }

    private static async Task<ProcessResult> RunAsync(ProcessStartInfo psi, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var process = new Process { StartInfo = psi };
        if (!process.Start()) throw new IOException("Не удалось запустить системный curl");
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(ct);
            var error = process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            var text = await output.ConfigureAwait(false);
            _ = await error.ConfigureAwait(false); // Never export arbitrary remote text.
            ct.ThrowIfCancellationRequested();
            return new(process.ExitCode, text);
        }
        finally
        {
            // The executable is the system curl, without a shell or children.
            // Cancellation must stop the transfer, even if curl's own timer fails.
            try { if (!process.HasExited) process.Kill(); }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { }
        }
    }

    private static Endpoint[] Plan(string template, string preferred)
    {
        Endpoint[] plan =
        [
            new("Hetzner DE", "https://fsn1-speed.hetzner.com/100MB.bin", true, false),
            new("Hetzner FI", "https://hel1-speed.hetzner.com/100MB.bin", true, false),
            new("Hetzner DE", "https://fsn1-speed.hetzner.com/100MB.bin", true, true),
            new("Hetzner FI", "https://hel1-speed.hetzner.com/100MB.bin", true, true),
            new("Cloudflare", template, false, false),
            new("OVH", "https://lil1-rbx.speedtest.network.ovh.net/files/100Mb.dat", true, false)
        ];
        // Only a matching transport is directly comparable; old .NET samples
        // are not treated as identical evidence.
        return plan.OrderByDescending(e => e.Identity == preferred)
            .ThenByDescending(e => e.Name == preferred && !e.Socks).ToArray();
    }

    internal static async Task<SpeedProbeReading> MeasureAsync(string executable, int port, string template,
        int maxBytes, TimeSpan timeout, string preferred, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(timeout);
        if (maxBytes < Small) throw new InvalidDataException("Недостаточно трафика для резервного замера");
        int remaining = Math.Min(maxBytes, Max);
        // The managed pass already checked all four servers. Bound the total
        // number of external downloads, including any optional refinement.
        const int maxAttempts = 3;
        var plan = Plan(template, preferred).Take(maxAttempts).ToArray();
        int attempts = 0;
        var failures = new List<string>();
        SpeedProbeReading reading = default;
        Endpoint? winner = null;

        async Task<SpeedProbeReading> Attempt(Endpoint ep, int size, TimeSpan time)
        {
            budget.Token.ThrowIfCancellationRequested();
            attempts++;
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(budget.Token);
            attempt.CancelAfter(time);
            var url = ep.Url.Replace("{bytes}", size.ToString(Inv), StringComparison.Ordinal)
                .Replace("{stamp}", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(Inv), StringComparison.Ordinal);
            return await RunAttemptAsync(executable, port, url, ep.Identity, ep.Range, ep.Socks, size,
                time, attempt.Token, count => remaining = Math.Max(0, remaining - count)).ConfigureAwait(false);
        }

        // Give the first working candidates useful time, not equal tiny
        // slices. Reserve time for the rest. No retries of an identical
        // failing endpoint/transport and no parallel downloads.
        for (int i = 0; i < plan.Length; i++)
        {
            budget.Token.ThrowIfCancellationRequested();
            var left = timeout - clock.Elapsed;
            if (left < TimeSpan.FromMilliseconds(220) || remaining < Small) break;
            int others = plan.Length - i - 1;
            var reserve = Math.Min(others * 0.45, left.TotalSeconds * 0.55);
            var allocated = others == 0 ? left.TotalSeconds : Math.Min(2.4, left.TotalSeconds - reserve);
            if (allocated < .22) break;
            var ep = plan[i];
            try
            {
                reading = await Attempt(ep, Math.Min(i == 0 ? Initial : Small, remaining), TimeSpan.FromSeconds(allocated)).ConfigureAwait(false);
                winner = ep;
                break;
            }
            catch (Exception ex) when (!budget.IsCancellationRequested &&
                ex is HttpRequestException or IOException or InvalidDataException or OperationCanceledException or Win32Exception)
            {
                failures.Add(ep.Identity + ": " + (ex is OperationCanceledException
                    ? "истекло время ожидания" : ex is InvalidDataException ? ex.Message : "ошибка сетевого клиента"));
            }
        }
        budget.Token.ThrowIfCancellationRequested();
        if (winner == null)
            throw new InvalidDataException(failures.Count > 0 ? string.Join("; ", failures) :
                "Исчерпан лимит тестового трафика или времени");

        // Refine only a short estimate, on the same endpoint AND transport.
        // Leave time for cancellation cleanup and the outer selector check.
        var refineTime = timeout - clock.Elapsed - TimeSpan.FromMilliseconds(150);
        if (attempts < maxAttempts && !reading.Reliable && remaining >= Small && refineTime > TimeSpan.FromMilliseconds(350))
        {
            try
            {
                var improved = await Attempt(winner, remaining, refineTime).ConfigureAwait(false);
                if (improved.Reliable || improved.Bytes > reading.Bytes) reading = improved;
            }
            catch (Exception ex) when (!budget.IsCancellationRequested &&
                ex is HttpRequestException or IOException or InvalidDataException or OperationCanceledException or Win32Exception)
            {
                // A failed refinement cannot erase a complete earlier result.
            }
        }
        budget.Token.ThrowIfCancellationRequested();
        return reading;
    }

    private static async Task<SpeedProbeReading> RunAttemptAsync(string executable, int port, string url, string identity,
        bool range, bool socks, int bytes, TimeSpan time, CancellationToken ct, Action<int> charge,
        bool localFixture = false)
    {
        var uri = new Uri(url);
        bool https = uri.Scheme == "https";
        bool allowedHost = uri.Host is "speed.cloudflare.com" or "lil1-rbx.speedtest.network.ovh.net" or
            "fsn1-speed.hetzner.com" or "hel1-speed.hetzner.com";
        if ((!https || !allowedHost || uri.Port != 443) &&
            !(localFixture && uri.Scheme == "http" && uri.IsLoopback))
            throw new InvalidDataException("Недопустимый тестовый адрес");
        if (uri.UserInfo.Length != 0 || port is < 1024 or > 65535 || bytes is < Small or > Max)
            throw new InvalidDataException("Недопустимые параметры замера");
        var seconds = time.TotalSeconds - .12;
        if (seconds < .08) throw new OperationCanceledException(ct);

        var psi = StartInfo(executable);
        var limit = seconds.ToString("0.000", Inv);
        string[] args =
        [
            "-q", "--proxy", $"{(socks ? "socks5h" : "http")}://127.0.0.1:{port}",
            "--noproxy", "never-match.invalid", "--proto", https ? "=https" : "=http",
            "--globoff", "--http1.1", "--silent", "--fail", "--connect-timeout", limit,
            "--max-time", limit, "--max-filesize", bytes.ToString(Inv),
            "--header", "Accept-Encoding: identity", "--output", "NUL",
            "--write-out", Format
        ];
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        if (range)
        {
            psi.ArgumentList.Add("--range");
            psi.ArgumentList.Add($"0-{(bytes - 1).ToString(Inv)}");
        }
        psi.ArgumentList.Add(uri.AbsoluteUri);

        // A killed process may not have emitted metrics. Debit the entire
        // requested cap in that case, never assume that zero bytes arrived.
        int charged = bytes;
        try
        {
            var r = await RunAsync(psi, ct).ConfigureAwait(false);
            var metrics = ParseMetrics(r.Output);
            if (metrics != null && metrics.Bytes >= 0)
                charged = Math.Min(bytes, metrics.Bytes);
            if (r.Exit != 0)
            {
                var reason = r.Exit switch
                {
                    28 => $"истекло время ожидания ({(metrics?.Status > 0 ? "передача данных" : metrics?.Tls > 0 ? "HTTP-заголовки" : "подключение/TLS")}; получено {metrics?.Bytes ?? 0}/{bytes} байт)",
                    35 or 51 or 60 => "ошибка TLS",
                    63 => "ответ превышает лимит тестового файла",
                    22 when metrics?.Status > 0 => $"HTTP {metrics.Status}",
                    _ => $"ошибка curl ({r.Exit})"
                };
                throw new InvalidDataException(reason);
            }
            if (metrics == null) throw new InvalidDataException("curl не вернул данные замера");
            return Validate(metrics, identity, bytes, range, socks, https);
        }
        finally { charge(charged); }
    }

    private static Metrics? ParseMetrics(string output)
    {
        var lines = output.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n', 8);
        if (lines.Length != 8 || !int.TryParse(lines[0], NumberStyles.None, Inv, out var status) ||
            !int.TryParse(lines[1], NumberStyles.None, Inv, out var connect) ||
            !int.TryParse(lines[2], NumberStyles.None, Inv, out var bytes) ||
            !double.TryParse(lines[3], NumberStyles.Float, Inv, out var start) ||
            !double.TryParse(lines[4], NumberStyles.Float, Inv, out var total) ||
            !double.TryParse(lines[5], NumberStyles.Float, Inv, out var tls) ||
            !int.TryParse(lines[6], NumberStyles.Integer, Inv, out var verify)) return null;
        return new(status, connect, bytes, start, total, tls, verify, lines[7]);
    }

    private static SpeedProbeReading Validate(Metrics m, string identity, int expected, bool range, bool socks, bool https)
    {
        if (m.Status != (range ? 206 : 200) || m.Bytes != expected ||
            (https && (m.Verify != 0 || !double.IsFinite(m.Tls) || m.Tls <= 0 || !socks && m.Connect != 200)))
            throw new InvalidDataException("сервер не подтвердил полный защищённый замер");
        try
        {
            using var document = JsonDocument.Parse(m.Headers);
            var headers = document.RootElement;
            if (headers.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("некорректные HTTP-заголовки");
            string Header(string key)
            {
                if (!headers.TryGetProperty(key, out var values)) return "";
                if (values.ValueKind != JsonValueKind.Array || values.GetArrayLength() != 1 ||
                    values[0].ValueKind != JsonValueKind.String)
                    throw new InvalidDataException("некорректные HTTP-заголовки");
                return values[0].GetString() ?? "";
            }
            var length = Header("content-length");
            if (length.Length > 0 && (!int.TryParse(length, NumberStyles.None, Inv, out var n) || n != expected))
                throw new InvalidDataException("сервер вернул неверный размер тестового файла");
            if (range)
            {
                var match = Regex.Match(Header("content-range"), @"\Abytes 0-(\d+)/(\d+)\z", RegexOptions.IgnoreCase);
                if (!match.Success || !long.TryParse(match.Groups[1].Value, NumberStyles.None, Inv, out var end) ||
                    !long.TryParse(match.Groups[2].Value, NumberStyles.None, Inv, out var total) ||
                    end != expected - 1 || total < expected)
                    throw new InvalidDataException("сервер не подтвердил запрошенный диапазон файла");
            }
            var contentType = Header("content-type").Split(';')[0].Trim();
            var encoding = Header("content-encoding");
            if (contentType.Equals("text/html", StringComparison.OrdinalIgnoreCase) ||
                contentType.Equals("application/json", StringComparison.OrdinalIgnoreCase) ||
                encoding.Length > 0 && !encoding.Equals("identity", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("сервер вернул не тестовые данные");
        }
        catch (JsonException ex) { throw new InvalidDataException("некорректные HTTP-заголовки", ex); }

        if (!double.IsFinite(m.Total) || !double.IsFinite(m.Start) ||
            m.Total <= 0 || m.Start <= 0 || m.Start > m.Total || (https && m.Start < m.Tls))
            throw new InvalidDataException("некорректные интервалы передачи");
        // curl supplies first-response-byte and completion times. This
        // excludes connection/TLS/header wait but not TCP ramp-up; use a
        // different endpoint identity from the old .NET warmup estimator.
        double body = m.Total - m.Start;
        bool reliable = SpeedProbeTransfer.IsRankingSample(m.Bytes, body);
        var speed = m.Bytes * 8.0 / (reliable ? body : m.Total) / 1_000_000.0;
        if (!double.IsFinite(speed) || speed <= 0) throw new InvalidDataException("Недостаточно данных для измерения скорости");
        return new(speed, identity, reliable, m.Bytes, body);
    }

    internal static async Task RunSelfTestAsync()
    {
        if (!SupportsVersion("curl 8.22.0 (Windows)") || SupportsVersion("curl 8.3.0") ||
            SupportsVersion("not curl")) throw new Exception("curl cap capability check");
        const string headers = "{\"content-range\":[\"bytes 0-1048575/104857600\"],\"content-length\":[\"1048576\"],\"content-type\":[\"application/octet-stream\"]}";
        var m = ParseMetrics("206\n200\n1048576\n0.173507\n0.366056\n0.079980\n0\n" + headers)
            ?? throw new Exception("curl metric parser");
        var reading = Validate(m, "Hetzner DE (curl HTTP)", Initial, true, false, true);
        if (!reading.Reliable || Math.Abs(reading.Mbps - 43.5650385) > .05 ||
            reading.Endpoint != "Hetzner DE (curl HTTP)") throw new Exception("curl report calculation");
        void Reject(Metrics bad)
        {
            try { _ = Validate(bad, "fixture", Initial, true, false, true); }
            catch (InvalidDataException) { return; }
            throw new Exception("invalid curl metrics accepted");
        }
        Reject(m with { Bytes = Initial - 1 });
        Reject(m with { Verify = 60 });
        Reject(m with { Connect = 0 });
        Reject(m with { Status = 200 });
        Reject(m with { Headers = headers.Replace("1048575/", "1048574/") });
        Reject(m with { Headers = headers.Replace("application/octet-stream", "text/html") });
        Reject(m with { Total = double.NaN });
        Reject(m with { Headers = "[]" });
        if (Validate(m with { Total = .174 }, "fixture", Initial, true, false, true).Reliable)
            throw new Exception("short curl result ranked");
        if (Plan(AppConfig.DefaultSpeedUrlTemplate, "Hetzner FI (curl SOCKS5)")[0].Identity !=
            "Hetzner FI (curl SOCKS5)") throw new Exception("curl preferred transport lost");
        Console.WriteLine("PASS: curl timing from real diagnostic, strict HTTPS/range metadata and transport identity");

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var exe = await ResolveAsync(cts.Token).ConfigureAwait(false);
        if (exe == null)
        {
            Console.WriteLine("SKIP: system curl absent or older than 8.4; .NET remains available");
            return;
        }
        // Real system curl through an isolated loopback HTTP proxy. The
        // production HTTPS path never enables this local-only fixture mode.
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(async () =>
        {
            using var conn = await listener.AcceptTcpClientAsync(cts.Token);
            await using var stream = conn.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            var request = await reader.ReadLineAsync(cts.Token);
            if (request?.StartsWith("GET http://127.0.0.1:9/file ", StringComparison.Ordinal) != true)
                throw new Exception("system curl bypassed test proxy");
            bool correctRange = false;
            while (await reader.ReadLineAsync(cts.Token) is { Length: > 0 } line)
                correctRange |= line.Equals("Range: bytes=0-1048575", StringComparison.OrdinalIgnoreCase);
            if (!correctRange) throw new Exception("system curl range missing");
            await stream.WriteAsync("HTTP/1.1 206 Partial Content\r\nContent-Length: 1048576\r\nContent-Range: bytes 0-1048575/104857600\r\nContent-Type: application/octet-stream\r\nConnection: close\r\n\r\n"u8.ToArray(), cts.Token);
            var payload = new byte[Initial / 2];
            await stream.WriteAsync(payload, cts.Token);
            await Task.Delay(150, cts.Token);
            await stream.WriteAsync(payload, cts.Token);
        });
        int charged = 0;
        var local = await RunAttemptAsync(exe, port, "http://127.0.0.1:9/file", "fixture", true, false,
            Initial, TimeSpan.FromSeconds(4), cts.Token, n => charged += n, localFixture: true);
        await server;
        if (!local.Reliable || charged != Initial || local.Bytes != Initial)
            throw new Exception("real curl payload accounting");
        Console.WriteLine("PASS: real Windows curl via loopback proxy, exact range, paced bytes and no disk payload");

        // CONNECT to a fixed public hostname but the fixture rejects it
        // locally. No public traffic is emitted by this regression test.
        var rejected = Task.Run(async () =>
        {
            using var conn = await listener.AcceptTcpClientAsync(cts.Token);
            await using var stream = conn.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            if (await reader.ReadLineAsync(cts.Token) is not string line ||
                !line.StartsWith("CONNECT fsn1-speed.hetzner.com:443 ", StringComparison.Ordinal))
                throw new Exception("curl HTTPS CONNECT not isolated");
            while (await reader.ReadLineAsync(cts.Token) is { Length: > 0 }) { }
            await stream.WriteAsync("HTTP/1.1 502 Bad Gateway\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), cts.Token);
        });
        try
        {
            _ = await RunAttemptAsync(exe, port, "https://fsn1-speed.hetzner.com/100MB.bin", "fixture",
                true, false, Small, TimeSpan.FromSeconds(3), cts.Token, _ => { });
            throw new Exception("CONNECT rejection returned speed");
        }
        catch (InvalidDataException) { }
        await rejected;
        Console.WriteLine("PASS: real Windows curl rejected CONNECT cannot enter ranking");
    }
}
