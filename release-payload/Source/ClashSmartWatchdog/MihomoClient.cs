using System.Net;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.Json;
using YamlDotNet.RepresentationModel;

namespace ClashSmartWatchdog;

internal sealed class MihomoClient : IDisposable
{
    private static readonly TimeSpan ApiTimeout = TimeSpan.FromSeconds(10);
    private readonly AppConfig _cfg;
    private readonly HttpClient _http;
    private string _preferredSpeedEndpoint = "";
    private long _preferredSpeedEndpointUntil;

    public MihomoClient(AppConfig cfg)
    {
        _cfg = cfg;
        var handler = new HttpClientHandler { UseProxy = false, AutomaticDecompression = DecompressionMethods.All };
        _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    private Uri ApiUri(string path) => new(_cfg.ApiBase.TrimEnd('/') + "/" + path.TrimStart('/'));

    private HttpRequestMessage CreateRequest(HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, ApiUri(path));
        if (!string.IsNullOrWhiteSpace(_cfg.Secret))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _cfg.Secret);
        return request;
    }

    private CancellationTokenSource CreateApiTimeout(CancellationToken ct, TimeSpan? limit = null)
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(limit ?? ApiTimeout);
        return timeout;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, HttpContent? content, CancellationToken ct,
        TimeSpan? limit = null)
    {
        using var timeout = CreateApiTimeout(ct, limit);
        using var request = CreateRequest(method, path);
        request.Content = content;
        return await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeout.Token);
    }

    public Uri MakeWebSocketUri(string path)
    {
        var uri = ApiUri(path);
        var builder = new UriBuilder(uri) { Scheme = uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) ? "wss" : "ws" };
        return builder.Uri;
    }

    public string Secret => _cfg.Secret;

    public async Task<string> GetVersionAsync(CancellationToken ct)
    {
        using var doc = await GetJsonAsync("version", ct);
        return doc.RootElement.TryGetProperty("version", out var v) ? v.GetString() ?? "unknown" : "unknown";
    }

    public async Task<JsonDocument> GetJsonAsync(string path, CancellationToken ct)
    {
        using var timeout = CreateApiTimeout(ct);
        using var request = CreateRequest(HttpMethod.Get, path);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        return await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token);
    }

    public async Task<ProxyInfo> GetProxyAsync(string name, CancellationToken ct)
    {
        using var doc = await GetJsonAsync("proxies/" + Uri.EscapeDataString(name), ct);
        return ProxyInfo.FromJson(doc.RootElement);
    }

    public async Task<(int?[] Delays, Exception? Error)> ProbeNodeDelaysAsync(string[] nodes, CancellationToken ct)
    {
        var query = $"?url={Uri.EscapeDataString(_cfg.HealthUrl)}&timeout={_cfg.LatencyTimeoutMs}&expected={Uri.EscapeDataString(_cfg.HealthExpectedStatus)}";
        var results = new int?[nodes.Length];
        var missingFromProxyApi = new bool[nodes.Length];
        Exception? error = null;
        var options = new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = 32 };
        async Task TryProbe(int index, string path, bool lookUpProvider, CancellationToken token)
        {
            try
            {
                results[index] = await ProbeDelayAsync(path + query, token);
                missingFromProxyApi[index] = lookUpProvider && results[index] == null;
            }
            catch (Exception ex) when (!token.IsCancellationRequested &&
                ex is HttpRequestException or IOException or InvalidDataException or JsonException or InvalidOperationException or OperationCanceledException)
            {
                Interlocked.CompareExchange(ref error, ex, null);
            }
        }

        await Parallel.ForEachAsync(Enumerable.Range(0, nodes.Length), options, async (i, token) =>
        {
            await TryProbe(i, $"proxies/{Uri.EscapeDataString(nodes[i])}/delay", true, token);
        });

        // Entries loaded via proxy-providers also appear in group membership,
        // but have a separate per-proxy API route in Mihomo.
        var missing = Enumerable.Range(0, nodes.Length).Where(i => missingFromProxyApi[i]).ToArray();
        if (missing.Length > 0)
        {
            var providers = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                using var doc = await GetProvidersAsync(ct);
                if (doc.RootElement.TryGetProperty("providers", out var entries))
                    foreach (var provider in entries.EnumerateObject())
                        if (provider.Value.TryGetProperty("proxies", out var proxies))
                            foreach (var proxy in proxies.EnumerateArray())
                                if (proxy.TryGetProperty("name", out var name) && name.GetString() is { } node)
                                    providers.TryAdd(node, provider.Name);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested &&
                ex is HttpRequestException or IOException or InvalidDataException or JsonException or InvalidOperationException or OperationCanceledException)
            {
                error ??= ex;
            }

            await Parallel.ForEachAsync(missing, options, async (i, token) =>
            {
                if (providers.TryGetValue(nodes[i], out var provider))
                    await TryProbe(i, $"providers/proxies/{Uri.EscapeDataString(provider)}/{Uri.EscapeDataString(nodes[i])}/healthcheck",
                        false, token);
            });
        }
        return (results, error);
    }

    private async Task<int?> ProbeDelayAsync(string path, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromMilliseconds(_cfg.LatencyTimeoutMs + 3000));
        using var request = CreateRequest(HttpMethod.Get, path);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, deadline.Token);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        if (response.StatusCode is HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout) return 0;
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
        using var result = await JsonDocument.ParseAsync(stream, cancellationToken: deadline.Token);
        if (!result.RootElement.TryGetProperty("delay", out var d) || !d.TryGetInt32(out var ms) || ms <= 0)
            throw new InvalidDataException("Mihomo не вернул корректную задержку выбранной ноды.");
        return ms;
    }

    public async Task SetProxyAsync(string group, string node, CancellationToken ct)
    {
        using var content = new StringContent(JsonSerializer.Serialize(new { name = node }), Encoding.UTF8, "application/json");
        using var response = await SendAsync(HttpMethod.Put, "proxies/" + Uri.EscapeDataString(group), content, ct);
        response.EnsureSuccessStatusCode();
    }

    public async Task<ConnectionsSnapshot> GetConnectionsAsync(CancellationToken ct)
    {
        using var doc = await GetJsonAsync("connections", ct);
        return ConnectionsSnapshot.FromJson(doc.RootElement);
    }

    public async Task DeleteConnectionAsync(string id, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Delete, "connections/" + Uri.EscapeDataString(id), null, ct);
        if ((int)response.StatusCode != 204 && !response.IsSuccessStatusCode) response.EnsureSuccessStatusCode();
    }

    // Official Mihomo controller endpoint: DELETE /connections returns 204.
    // One request is safer and faster than iterating hundreds of IDs.
    public async Task DeleteAllConnectionsAsync(CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Delete, "connections", null, ct);
        response.EnsureSuccessStatusCode();
    }

    public Task<JsonDocument> GetRulesAsync(CancellationToken ct) => GetJsonAsync("rules", ct);
    public Task<JsonDocument> GetProvidersAsync(CancellationToken ct) => GetJsonAsync("providers/proxies", ct);

    public async Task UpdateProviderAsync(string name, CancellationToken ct)
    {
        using var content = new StringContent("{}", Encoding.UTF8, "application/json");
        using var response = await SendAsync(HttpMethod.Put, "providers/proxies/" + Uri.EscapeDataString(name), content, ct);
        if ((int)response.StatusCode != 204 && !response.IsSuccessStatusCode) response.EnsureSuccessStatusCode();
    }

    public async Task HealthcheckProviderAsync(string name, CancellationToken ct, TimeSpan? limit = null)
    {
        using var response = await SendAsync(HttpMethod.Get, "providers/proxies/" + Uri.EscapeDataString(name) + "/healthcheck", null, ct, limit);
        response.EnsureSuccessStatusCode();
    }

    internal async Task<string?[]> CheckUpdatedProvidersAsync(IReadOnlyList<string> names, CancellationToken ct)
    {
        // Mihomo replies after it finishes checking the provider's nodes.
        // Limit concurrency since each request may start many checks in the core.
        var failures = new string?[names.Count];
        var options = new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = ct };
        await Parallel.ForEachAsync(Enumerable.Range(0, names.Count), options, async (index, token) =>
        {
            try { await HealthcheckProviderAsync(names[index], token, TimeSpan.FromSeconds(35)); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (OperationCanceledException) { failures[index] = "Mihomo не завершил проверку за 35 секунд."; }
            catch (Exception ex) { failures[index] = ex.Message; }
        });
        return failures;
    }

    public Task<JsonDocument> GetConfigsAsync(CancellationToken ct) => GetJsonAsync("configs", ct);

    public async Task PatchConfigsAsync(object body, CancellationToken ct)
    {
        using var content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var response = await SendAsync(HttpMethod.Patch, "configs", content, ct);
        response.EnsureSuccessStatusCode();
    }

    // Both cache operations are deliberate manual actions only; never run on a timer.
    public async Task FlushDnsCacheAsync(CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Post, "cache/dns/flush", null, ct);
        response.EnsureSuccessStatusCode();
    }

    public async Task<int> MeasureNodeLatencyAsync(string node, CancellationToken ct)
    {
        var (delays, error) = await ProbeNodeDelaysAsync([node], ct);
        if (error != null) throw new InvalidOperationException("Mihomo не завершил проверку выбранной ноды.", error);
        return delays[0] is > 0 and int ms ? ms : throw new InvalidOperationException("Выбранная нода не ответила на проверку.");
    }

    public Task<JsonDocument> DnsQueryAsync(string host, CancellationToken ct) =>
        GetJsonAsync("dns/query?name=" + Uri.EscapeDataString(host) + "&type=A", ct);

    private sealed class ProbeConfigurationException(string reason) : IOException(reason) { }
    private sealed record ProbeWarning(string Reason, long Until);
    private volatile ProbeWarning? _probeWarning;
    internal string? ProbeWarningText => _probeWarning is { } warning && Environment.TickCount64 < warning.Until
        ? warning.Reason : null;

    // A reachable TCP port alone does not establish which selector the proxy uses.
    // Prefer a live listener declaration. Controllers that return only general
    // settings require the generated profile of the same local controller.
    private static void CheckProbeListener(YamlMappingNode config, string group, int port)
    {
        if (YamlTextDocument.Get(config, "listeners") is not YamlSequenceNode listeners)
            throw new ProbeConfigurationException("В активном профиле нет списка тестовых портов.");
        var matching = listeners.Children.OfType<YamlMappingNode>()
            .Where(item => int.TryParse(YamlTextDocument.Scalar(item, "port"), out var p) && p == port).ToArray();
        if (matching.Length != 1)
            throw new ProbeConfigurationException(matching.Length == 0
                ? $"Тестовый порт {port} отсутствует в активном профиле."
                : $"Порт {port} назначен нескольким слушателям.");
        var listener = matching[0];
        if (YamlTextDocument.Scalar(listener, "type") is not ("mixed" or "http") ||
            YamlTextDocument.Scalar(listener, "listen") != "127.0.0.1")
            throw new ProbeConfigurationException($"Для теста нужен отдельный HTTP или mixed на 127.0.0.1:{port}.");
        if (YamlTextDocument.Scalar(listener, "proxy") != group)
            throw new ProbeConfigurationException($"Порт {port} не связан с выбранной тестовой группой.");
    }

    private static async Task CheckRuntimeProbeAsync(Uri api, string group, int port, CancellationToken ct)
    {
        var directory = Paths.IsDefaultRoot ? ClashSetup.DefaultDirectory : Paths.Root;
        async Task<YamlMappingNode> ReadAsync(string name)
        {
            var path = Path.Combine(directory, name);
            if (!File.Exists(path) || new FileInfo(path).Length > 16 * 1024 * 1024)
                throw new ProbeConfigurationException($"Не удалось подтвердить тестовый порт по {name}. Проверьте активный профиль.");
            var text = await File.ReadAllTextAsync(path, ct);
            return await Task.Run(() => new YamlTextDocument(text).Root, ct).WaitAsync(ct);
        }
        try
        {
            var profile = await ReadAsync("clash-verge.yaml");
            var controller = YamlTextDocument.Scalar(profile, "external-controller");
            if (string.IsNullOrWhiteSpace(controller) || controller == "null")
                controller = YamlTextDocument.Scalar(await ReadAsync("config.yaml"), "external-controller");
            if (!Uri.TryCreate("http://" + controller, UriKind.Absolute, out var owner) ||
                !owner.IsLoopback || owner.Port != api.Port)
                throw new ProbeConfigurationException("Профиль Clash Verge не соответствует подключённому контроллеру.");
            CheckProbeListener(profile, group, port);
        }
        catch (ProbeConfigurationException) { throw; }
        catch (Exception ex) when (!ct.IsCancellationRequested &&
            ex is IOException or UnauthorizedAccessException or YamlDotNet.Core.YamlException or InvalidDataException)
        {
            // YAML parser errors can contain credentials. Do not copy their text.
            throw new ProbeConfigurationException("Не удалось прочитать привязку тестового порта в профиле Clash Verge.");
        }
    }

    private async Task CheckProbeRouteAsync(string group, int port, string node, string? expectedRoute, CancellationToken ct)
    {
        const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
        if (string.IsNullOrWhiteSpace(group) || group != group.Trim() || group is "." or "..")
            throw new ProbeConfigurationException("Укажите отдельную тестовую группу.");
        if (string.Equals(group, _cfg.RootGroup, comparison))
            throw new ProbeConfigurationException("Тестовая группа совпадает с главной группой.");
        if (string.Equals(group, _cfg.AllElseGroup, comparison))
            throw new ProbeConfigurationException("Тестовая группа совпадает с группой основного трафика.");
        if (string.Equals(group, expectedRoute, comparison))
            throw new ProbeConfigurationException("Тестовая группа совпадает с активным маршрутом.");
        var api = ApiUri("configs");
        if (!api.IsLoopback || api.Port == port)
            throw new ProbeConfigurationException("Нужны разные локальные порты контроллера и тестового прокси.");

        var root = await GetProxyAsync(_cfg.RootGroup, ct);
        if (string.Equals(root.Now, group, comparison) || root.All.Contains(group, StringComparer.OrdinalIgnoreCase))
            throw new ProbeConfigurationException("Тестовая группа используется как рабочий маршрут.");
        if (string.IsNullOrWhiteSpace(root.Now) || expectedRoute != null && !string.Equals(root.Now, expectedRoute, StringComparison.Ordinal))
            throw new ProbeConfigurationException("Активный маршрут изменился или не подтверждён.");
        var selector = await GetProxyAsync(group, ct);
        if (!selector.All.Contains(node, StringComparer.Ordinal))
            throw new ProbeConfigurationException("Выбранной ноды нет в тестовой группе.");

        using var config = await GetConfigsAsync(ct);
        foreach (var key in new[] { "port", "mixed-port", "socks-port", "redir-port", "tproxy-port" })
            if (config.RootElement.TryGetProperty(key, out var value) && int.TryParse(value.ToString(), out var used) && used == port)
                throw new ProbeConfigurationException($"Порт {port} занят основным прокси Mihomo.");
        if (config.RootElement.TryGetProperty("listeners", out var listeners) && listeners.ValueKind != JsonValueKind.Null)
        {
            if (listeners.ValueKind != JsonValueKind.Array)
                throw new ProbeConfigurationException("Mihomo вернул неверный список тестовых портов.");
            CheckProbeListener(new YamlTextDocument("listeners: " + listeners.GetRawText()).Root, group, port);
        }
        else await CheckRuntimeProbeAsync(api, group, port, ct);
        if (!IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners()
            .Any(ep => ep.Port == port && ep.Address.Equals(IPAddress.Loopback)))
            throw new ProbeConfigurationException($"Тестовый порт 127.0.0.1:{port} не открыт.");
    }

    // All callers share the isolated selector, payload cap and four HTTPS endpoints.
    public async Task<double> MeasureSpeedAsync(string node, CancellationToken ct, bool shortSample = false)
        => (await MeasureSpeedReadingAsync(node, ct, shortSample)).Mbps;

    internal async Task<double> MeasureManualSpeedAsync(string node, CancellationToken ct)
        => (await MeasureSpeedReadingAsync(node, ct, shortSample: false, manualSample: true)).Mbps;

    internal async Task<SpeedProbeReading> MeasureSpeedReadingAsync(string node, CancellationToken ct,
        bool shortSample = false, bool manualSample = false, bool refine = false, string? preferredEndpoint = null,
        string? expectedRoute = null, Action<string>? stage = null, Func<bool>? stillCurrent = null)
    {
        string group = _cfg.ProbeGroup, template = _cfg.SpeedUrlTemplate;
        int port = _cfg.ProbePort, configuredBytes = _cfg.SpeedTestBytes;
        var binding = (_cfg.ApiBase, _cfg.Secret, _cfg.RootGroup, _cfg.AllElseGroup);
        void RequireSameProbe()
        {
            if (_cfg.ProbeGroup != group || _cfg.ProbePort != port || _cfg.SpeedUrlTemplate != template ||
                _cfg.SpeedTestBytes != configuredBytes || binding != (_cfg.ApiBase, _cfg.Secret, _cfg.RootGroup, _cfg.AllElseGroup) ||
                stillCurrent?.Invoke() == false)
                throw new InvalidDataException("Настройки замера изменились. Повторите проверку.");
        }
        var limit = TimeSpan.FromSeconds(Math.Clamp(_cfg.SpeedTestTimeoutSec, 3,
            manualSample || shortSample ? 8 : 120));
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(limit);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            budget.Token.ThrowIfCancellationRequested();
            stage?.Invoke("Проверяю тестовый порт");
            try
            {
                await CheckProbeRouteAsync(group, port, node, expectedRoute, budget.Token);
                _probeWarning = null;
            }
            catch (Exception ex) when (!budget.IsCancellationRequested)
            {
                var reason = ex is ProbeConfigurationException ? ex.Message :
                    "Не удалось подтвердить тестовую группу и порт. " + SpeedFailureReason(ex);
                _probeWarning = new ProbeWarning(reason, Environment.TickCount64 + 30_000);
                throw new InvalidDataException(reason);
            }
            stage?.Invoke("Подтверждаю выбор");
            RequireSameProbe();
            budget.Token.ThrowIfCancellationRequested();
            await SetProxyAsync(group, node, budget.Token);
            var confirmed = await GetProxyAsync(group, budget.Token);
            if (!string.Equals(confirmed.Now, node, StringComparison.Ordinal))
                throw new InvalidDataException("Mihomo не подтвердил выбор ноды в тестовой группе");
            RequireSameProbe();
            var maxBytes = Math.Min(configuredBytes,
                shortSample && !refine ? 1048576 : 4194304);
            var useFallback = string.Equals(template, AppConfig.DefaultSpeedUrlTemplate, StringComparison.Ordinal);
            using var http = new HttpClient(new SocketsHttpHandler
            {
                Proxy = new WebProxy($"http://127.0.0.1:{port}"),
                UseProxy = true, UseCookies = false, AllowAutoRedirect = !useFallback,
                AutomaticDecompression = DecompressionMethods.None, MaxResponseDrainSize = 0
            }) { Timeout = Timeout.InfiniteTimeSpan };
            // Leave a small portion of the same deadline for the post-check.
            var remaining = limit - clock.Elapsed - TimeSpan.FromMilliseconds(150);
            if (remaining <= TimeSpan.Zero) throw new OperationCanceledException(budget.Token);
            var preferred = preferredEndpoint ?? (Environment.TickCount64 < _preferredSpeedEndpointUntil
                ? _preferredSpeedEndpoint : "");
            // Resolve curl lazily. Even the version check starts a process.
            // Recheck the isolated selector before handing off and debit the time
            // spent confirming it and discovering curl from the same deadline.
            async Task<SpeedProbeReading> Recover(int bytes, TimeSpan available, CancellationToken token)
            {
                var started = System.Diagnostics.Stopwatch.StartNew();
                RequireSameProbe();
                var selected = await GetProxyAsync(group, token);
                if (!string.Equals(selected.Now, node, StringComparison.Ordinal))
                    throw new InvalidDataException("Тестовая нода изменилась перед резервным замером");
                token.ThrowIfCancellationRequested();
                if (available - started.Elapsed < TimeSpan.FromMilliseconds(500)) return default;
                var curl = await CurlSpeedProbe.ResolveAsync(token);
                var left = available - started.Elapsed;
                token.ThrowIfCancellationRequested();
                if (curl == null || left < TimeSpan.FromMilliseconds(400)) return default;
                RequireSameProbe();
                stage?.Invoke("Загружаю через curl");
                return await CurlSpeedProbe.MeasureAsync(curl, port, template,
                    bytes, left, preferred, token);
            }

            stage?.Invoke("Загружаю через .NET");
            var result = await DownloadSpeedReadingAsync(http, template, maxBytes, remaining,
                budget.Token, useFallback, preferred, allowSmallRetry: useFallback, allowRefine: true,
                recover: useFallback ? Recover : null);
            budget.Token.ThrowIfCancellationRequested();
            stage?.Invoke("Проверяю результат");
            var after = await GetProxyAsync(group, budget.Token);
            if (!string.Equals(after.Now, node, StringComparison.Ordinal))
                throw new InvalidDataException("Тестовая нода изменилась во время замера");
            budget.Token.ThrowIfCancellationRequested();
            RequireSameProbe();
            if (useFallback)
            {
                _preferredSpeedEndpoint = result.Endpoint;
                _preferredSpeedEndpointUntil = Environment.TickCount64 + 300_000;
            }
            return result;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested &&
            (budget.IsCancellationRequested || ex is OperationCanceledException))
        {
            if (manualSample) throw new InvalidDataException($"Истекло время проверки скорости ({limit.TotalSeconds:0} сек.).", ex);
            throw new SpeedEndpointTimeoutException("Истекло время проверки скорости.", ex, budget.Token);
        }
    }

    internal static async Task<double> DownloadManualSpeedSampleAsync(HttpClient http, string template,
        int sampleBytes, TimeSpan timeout, CancellationToken ct)
        => (await DownloadSpeedReadingAsync(http, template, sampleBytes,
            TimeSpan.FromTicks(Math.Min(timeout.Ticks, TimeSpan.FromSeconds(8).Ticks)), ct,
            string.Equals(template, AppConfig.DefaultSpeedUrlTemplate, StringComparison.Ordinal), "",
            allowSmallRetry: true, allowRefine: true)).Mbps;

    internal static async Task<SpeedProbeReading> DownloadSpeedReadingAsync(HttpClient http, string template,
        int maxBytes, TimeSpan timeout, CancellationToken ct, bool useFallback, string preferred,
        bool allowSmallRetry, bool allowRefine,
        Func<int, TimeSpan, CancellationToken, Task<SpeedProbeReading>>? recover = null)
    {
        if (timeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(timeout));
        int remainingBytes = Math.Clamp(maxBytes, 262144, 4194304);
        var initialBytes = allowRefine ? Math.Min(1048576, remainingBytes) : remainingBytes;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(timeout);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        (string Name, string Url, bool Range)[] endpoints = useFallback ?
        [
            ("Hetzner DE", "https://fsn1-speed.hetzner.com/100MB.bin", true),
            ("Hetzner FI", "https://hel1-speed.hetzner.com/100MB.bin", true),
            ("Cloudflare", template, false),
            ("OVH", "https://lil1-rbx.speedtest.network.ovh.net/files/100Mb.dat", true)
        ] : [("Custom", template, false)];
        // Carry over a working server from 14.9.64 without pinning its transport.
        // Statistics keep the original separate identities for the two estimators.
        if (useFallback)
        {
            string server = preferred.Split(" (curl ", 2, StringSplitOptions.None)[0];
            endpoints = endpoints.OrderByDescending(e => e.Name == server).ToArray();
        }

        // A TLS failure is independent of the requested byte count. Avoid
        // repeating it within this measurement, not across unrelated nodes.
        var terminalTls = new HashSet<string>(StringComparer.Ordinal);

        async Task<SpeedProbeReading> Attempt((string Name, string Url, bool Range) endpoint,
            int bytes, TimeSpan available)
        {
            budget.Token.ThrowIfCancellationRequested();
            if (bytes < 262144 || available <= TimeSpan.Zero)
                throw new InvalidDataException("Исчерпан лимит тестового трафика или времени");
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(budget.Token);
            attempt.CancelAfter(available);
            var url = endpoint.Url.Replace("{bytes}", bytes.ToString())
                .Replace("{stamp}", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString());
            return await DownloadSpeedEndpointAsync(http, url, bytes, useFallback, endpoint.Range,
                attempt.Token, endpoint.Name, count => remainingBytes -= count);
        }

        async Task<SpeedProbeReading> Pass(int requested, TimeSpan passTime)
        {
            var end = clock.Elapsed + passTime;
            var activeEndpoints = endpoints.Where(e => !terminalTls.Contains(e.Name)).ToArray();
            var failures = new List<string>(activeEndpoints.Length);
            bool timedOut = false;
            for (int i = 0; i < activeEndpoints.Length; i++)
            {
                budget.Token.ThrowIfCancellationRequested();
                var left = end - clock.Elapsed;
                if (left <= TimeSpan.Zero || remainingBytes < 262144) break;
                var endpoint = activeEndpoints[i];
                try
                {
                    // Reserve real time for the first two servers even on a
                    // slow link. A stall also warrants a smaller next sample.
                    var requestBytes = allowSmallRetry && (timedOut || terminalTls.Count > 0) &&
                        (endpoint.Name is "Hetzner DE" or "Hetzner FI")
                        ? Math.Min(requested, 262144) : requested;
                    var share = activeEndpoints.Length - i;
                    var slice = share switch { 4 => left * .45, 3 => left * .53, _ => left / share };
                    return await Attempt(endpoint, Math.Min(requestBytes, remainingBytes), slice);
                }
                catch (Exception ex) when (!budget.IsCancellationRequested &&
                    ex is HttpRequestException or IOException or InvalidDataException or OperationCanceledException)
                {
                    if (!useFallback) throw;
                    timedOut |= ex is OperationCanceledException;
                    if (ex is HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError })
                        terminalTls.Add(endpoint.Name);
                    failures.Add(endpoint.Name + ": " + SpeedFailureReason(ex));
                }
            }
            budget.Token.ThrowIfCancellationRequested();
            var detail = string.Join("; ", failures);
            if (timedOut || clock.Elapsed >= end)
                throw new SpeedEndpointTimeoutException("Истекло время проверки скорости. " + detail,
                    new OperationCanceledException(budget.Token), budget.Token);
            throw new InvalidDataException(detail.Length > 0 ? detail : "Исчерпан лимит тестового трафика");
        }

        SpeedProbeReading reading;
        bool canReduce = useFallback && allowSmallRetry && initialBytes > 262144;
        try
        {
            // Keep at most three seconds for the alternate transport. Failed
            // partial reads reduce the cap passed to it. Never run both at once.
            var canRecover = useFallback && recover != null;
            var primaryTime = canRecover
                ? timeout - TimeSpan.FromSeconds(Math.Min(3, timeout.TotalSeconds * .40))
                : canReduce ? timeout * .75 : timeout;
            try { reading = await Pass(initialBytes, primaryTime); }
            catch (Exception first) when (!budget.IsCancellationRequested && remainingBytes >= 262144 &&
                first is HttpRequestException or IOException or InvalidDataException or OperationCanceledException)
            {
                var available = timeout - clock.Elapsed;
                if (canRecover && available >= TimeSpan.FromMilliseconds(500))
                {
                    budget.Token.ThrowIfCancellationRequested();
                    // A non-empty recovery result has already been refined and
                    // validated by curl. Never refine it with a different client.
                    try
                    {
                        var fallback = await recover!(remainingBytes, available, budget.Token);
                        budget.Token.ThrowIfCancellationRequested();
                        if (fallback.Measured) return fallback;
                    }
                    catch (InvalidDataException ex) when (!budget.IsCancellationRequested)
                    {
                        throw new InvalidDataException($"Основной замер (.NET) — {SpeedFailureReason(first)} " +
                            $"Резервный замер — {SpeedFailureReason(ex)}", ex);
                    }
                }
                // A missing/unsupported system curl still permits the small .NET pass.
                if (!canReduce || terminalTls.Count == endpoints.Length) throw;
                try { reading = await Pass(262144, timeout - clock.Elapsed); }
                catch (Exception second) when (!ct.IsCancellationRequested &&
                    second is HttpRequestException or IOException or InvalidDataException or OperationCanceledException)
                {
                    var detail = $"Основной замер: {SpeedFailureReason(first)} Повторный малый замер: {SpeedFailureReason(second)}";
                    if (second is OperationCanceledException || budget.IsCancellationRequested)
                        throw new SpeedEndpointTimeoutException("Истекло время проверки скорости. " + detail, second, budget.Token);
                    throw new InvalidDataException(detail, second);
                }
            }

            // Refine a completed but too-short measurement on the SAME server.
            // Count all consumed body bytes, even from interrupted attempts.
            var left = timeout - clock.Elapsed - TimeSpan.FromMilliseconds(150);
            if (allowRefine && initialBytes < maxBytes && !reading.Reliable && remainingBytes >= 262144 &&
                left >= TimeSpan.FromMilliseconds(300))
            {
                var endpoint = endpoints.First(e => e.Name == reading.Endpoint);
                try
                {
                    var improved = await Attempt(endpoint, remainingBytes, left);
                    if (improved.Reliable || improved.Bytes > reading.Bytes) reading = improved;
                }
                catch (Exception ex) when (!budget.IsCancellationRequested &&
                    ex is HttpRequestException or IOException or InvalidDataException or OperationCanceledException)
                {
                    // The first complete result remains available as an estimate.
                }
            }
            budget.Token.ThrowIfCancellationRequested();
            return reading;
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new InvalidDataException(ex is SpeedEndpointTimeoutException
                ? ex.Message : "Истекло время проверки скорости. " + SpeedFailureReason(ex), ex);
        }
    }

    private sealed class SpeedEndpointTimeoutException(string message, Exception inner, CancellationToken token)
        : OperationCanceledException(message, inner, token) { }

    internal static async Task<(double Speed, bool UsedOvh)> DownloadSpeedSampleAsync(HttpClient http, string url, int sampleBytes,
        bool useFallback, bool preferOvh, TimeSpan timeout, CancellationToken ct)
    {
        var reading = await DownloadSpeedReadingAsync(http, url, sampleBytes, timeout, ct,
            useFallback, preferOvh ? "OVH" : "", allowSmallRetry: false, allowRefine: false);
        return (reading.Mbps, reading.Endpoint == "OVH");
    }

    private static async Task<SpeedProbeReading> DownloadSpeedEndpointAsync(HttpClient http, string endpoint,
        int sampleBytes, bool useFallback, bool range, CancellationToken token, string name, Action<int> consume)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
        if (useFallback)
        {
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("ClashSmartWatchdog", BuildInfo.Version));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));
        }
        if (range) request.Headers.Range = new RangeHeaderValue(0, sampleBytes - 1);
        request.Headers.AcceptEncoding.ParseAdd("identity");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var stage = "соединение и заголовки";
        long received = 0;
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();
            var contentType = response.Content.Headers.ContentType?.MediaType;
            if (useFallback && (string.Equals(contentType, "text/html", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(contentType, "application/json", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("сервер вернул страницу или JSON вместо тестовых данных");
            if (response.Content.Headers.ContentEncoding.Any(e => !e.Equals("identity", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("сервер вернул сжатые тестовые данные");
            if (useFallback && !range && response.StatusCode != HttpStatusCode.OK)
                throw new InvalidDataException("сервер не подтвердил обычную загрузку файла");
            if (range && (response.StatusCode != HttpStatusCode.PartialContent ||
                response.Content.Headers.ContentRange is not { From: 0 } contentRange ||
                !contentRange.Unit.Equals("bytes", StringComparison.OrdinalIgnoreCase) ||
                contentRange.Length is not long fileSize || fileSize < sampleBytes ||
                contentRange.To != sampleBytes - 1))
                throw new InvalidDataException("сервер не подтвердил запрошенный диапазон файла");
            if (response.Content.Headers.ContentLength is long length && length != sampleBytes)
                throw new InvalidDataException("сервер вернул неверный размер тестового файла");
            stage = "передача данных";
            await using var stream = await response.Content.ReadAsStreamAsync(token);
            var body = await SpeedProbeTransfer.ReadMeasurementAsync(stream, sampleBytes, count =>
            {
                received += count;
                consume(count);
            }, token);
            token.ThrowIfCancellationRequested();
            // Prebuffered or very short reads do not establish sustained throughput.
            var reliable = SpeedProbeTransfer.IsRankingSample(body.TimedBytes, body.Seconds);
            var seconds = reliable ? body.Seconds : sw.Elapsed.TotalSeconds;
            var bytes = reliable ? body.TimedBytes : body.Bytes;
            if (seconds <= 0) throw new InvalidDataException("Недостаточно данных для измерения скорости");
            var speed = bytes * 8.0 / seconds / 1_000_000.0;
            if (!double.IsFinite(speed) || speed <= 0)
                throw new InvalidDataException("Недостаточно данных для измерения скорости");
            return new SpeedProbeReading(speed, name, reliable, body.Bytes, body.Seconds);
        }
        catch (OperationCanceledException ex) when (token.IsCancellationRequested)
        {
            throw new SpeedEndpointTimeoutException(
                $"истекло время ожидания ({stage}; получено {received}/{sampleBytes} байт)", ex, token);
        }
    }

    internal static string SpeedFailureReason(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: { } status } => $"HTTP {(int)status}",
        HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError } => "ошибка TLS",
        HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError } => "не удалось разрешить имя сервера",
        HttpRequestException => "ошибка HTTP-соединения",
        InvalidDataException => ex.Message,
        SpeedEndpointTimeoutException => ex.Message,
        OperationCanceledException => "истекло время ожидания",
        IOException => "передача файла прервалась",
        _ => ex.GetType().Name
    };

    public void Dispose() => _http.Dispose();
}

internal sealed class ProxyInfo
{
    public string Now { get; set; } = "";
    public List<string> All { get; set; } = new();

    public static ProxyInfo FromJson(JsonElement element)
    {
        var proxy = new ProxyInfo();
        if (element.TryGetProperty("now", out var value)) proxy.Now = value.GetString() ?? "";
        if (element.TryGetProperty("all", out value) && value.ValueKind == JsonValueKind.Array)
            foreach (var node in value.EnumerateArray())
                if (node.ValueKind == JsonValueKind.String) proxy.All.Add(node.GetString() ?? "");
        return proxy;
    }
}

internal sealed class ConnectionsSnapshot
{
    public long DownloadTotal { get; set; }
    public long UploadTotal { get; set; }
    public List<ConnectionInfo> Connections { get; set; } = new();

    public static ConnectionsSnapshot FromJson(JsonElement element)
    {
        var snapshot = new ConnectionsSnapshot();
        if (element.TryGetProperty("downloadTotal", out var value) && value.TryGetInt64(out var number)) snapshot.DownloadTotal = number;
        if (element.TryGetProperty("uploadTotal", out value) && value.TryGetInt64(out number)) snapshot.UploadTotal = number;
        if (!element.TryGetProperty("connections", out value) ||
            value.ValueKind is not (JsonValueKind.Array or JsonValueKind.Null))
            throw new InvalidDataException("Mihomo не вернул список соединений.");
        // Mihomo also serializes an empty connection slice as JSON null.
        if (value.ValueKind == JsonValueKind.Null) return snapshot;
        foreach (var connection in value.EnumerateArray())
        {
            var info = new ConnectionInfo();
            if (connection.TryGetProperty("id", out var item)) info.Id = item.GetString() ?? "";
            if (connection.TryGetProperty("upload", out item) && item.TryGetInt64(out number)) info.Upload = number;
            if (connection.TryGetProperty("download", out item) && item.TryGetInt64(out number)) info.Download = number;
            if (connection.TryGetProperty("start", out item) && item.ValueKind == JsonValueKind.String && DateTime.TryParse(item.GetString(), out var dt)) info.Start = dt;
            if (connection.TryGetProperty("rule", out item)) info.Rule = item.GetString() ?? "";
            if (connection.TryGetProperty("rulePayload", out item)) info.RulePayload = item.GetString() ?? "";
            if (connection.TryGetProperty("chains", out item) && item.ValueKind == JsonValueKind.Array)
            {
                // Original Mihomo array controls destructive operations.
                // The joined Chain string is for display purposes only.
                info.ChainNodes = item.EnumerateArray()
                    .Where(x => x.ValueKind == JsonValueKind.String)
                    .Select(x => x.GetString() ?? "")
                    .Where(x => x.Length > 0).ToArray();
                info.Chain = string.Join(" → ", info.ChainNodes);
            }
            if (connection.TryGetProperty("metadata", out item) && item.ValueKind == JsonValueKind.Object)
            {
                if (item.TryGetProperty("process", out var meta)) info.Process = meta.GetString() ?? "";
                if (string.IsNullOrWhiteSpace(info.Process) && item.TryGetProperty("processPath", out meta)) info.Process = Path.GetFileName(meta.GetString() ?? "");
                var host = item.TryGetProperty("host", out meta) ? meta.GetString() ?? "" : "";
                var destination = item.TryGetProperty("destinationIP", out meta) ? meta.GetString() ?? "" : "";
                var port = item.TryGetProperty("destinationPort", out meta) ? meta.ToString() : "";
                info.Destination = (!string.IsNullOrWhiteSpace(host) ? host : destination) + (string.IsNullOrWhiteSpace(port) ? "" : ":" + port);
                if (item.TryGetProperty("sourceIP", out meta) && meta.ValueKind == JsonValueKind.String &&
                    meta.GetString() is "127.0.0.1" or "::ffff:127.0.0.1" or "::1" &&
                    item.TryGetProperty("sourcePort", out meta) && int.TryParse(meta.ToString(), out var sourcePort))
                    info.LocalSourcePort = sourcePort;
                if (item.TryGetProperty("network", out meta)) info.Network = meta.GetString() ?? "";
            }
            snapshot.Connections.Add(info);
        }
        return snapshot;
    }
}
