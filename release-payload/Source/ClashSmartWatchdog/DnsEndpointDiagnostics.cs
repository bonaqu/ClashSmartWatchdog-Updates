using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using System.Text;

namespace ClashSmartWatchdog;

internal static class DnsEndpointDiagnostics
{
    internal static readonly (string Name, string Url)[] SelectableProviders =
    {
        ("DNS-AI", "https://dns.dns-ai.ru/dns-query"),
        ("DNS-AI · резерв через Cloudflare", "https://cf.dns-ai.ru/dns-query"),
        ("Без отдельного DoH · DNS Windows", "system"),
        ("Malw DNS (Cloudflare)", "https://5u35p8m9i7.cloudflare-gateway.com/dns-query"),
        ("Zapret DNS", "https://dns.zapret.moe/dns-query"),
        ("Comss", "https://dns.comss.one/dns-query"),
        ("GeoHide", "https://geohide.ru/dns-query"),
        ("AstraCat", "https://dns.astracat.network/dns-query"),
        ("Cloudflare", "https://cloudflare-dns.com/dns-query"),
        ("Google Public DNS", "https://dns.google/dns-query"),
        ("Malw DNS", "https://dns.malw.link/dns-query"),
        ("Без межаў", "https://dns.bezmezhau.com/dns-query"),
        ("Без межаў · РФ (QuickDNS)", "https://sync.bezmezhau.com/dns-query"),
        ("GeoHide · QuickDNS", "https://dns.geohide.ru/dns-query"),
        ("GeoHide · Европа", "https://eu.geohide.ru/dns-query"),
        ("GeoHide · США", "https://us.geohide.ru/dns-query"),
        ("Shecan", "https://free.shecan.ir/dns-query"),
        ("Control D · без фильтра", "https://freedns.controld.com/p0"),
        ("Quad9 · защита", "https://dns.quad9.net/dns-query"),
        ("AdGuard DNS", "https://dns.adguard-dns.com/dns-query")
    };

    internal static async Task<HttpClient> OpenProbeClientAsync(MihomoClient api, CancellationToken ct,
        ConcurrentDictionary<int, byte>? localProbePorts = null)
    {
        using var config = await api.GetConfigsAsync(ct);
        var root = config.RootElement;
        if (root.TryGetProperty("authentication", out var auth) &&
            (auth.ValueKind == JsonValueKind.Array && auth.GetArrayLength() > 0 ||
             auth.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(auth.GetString())))
            throw new InvalidOperationException("Локальный прокси требует авторизацию.");
        var port = Port(root, "mixed-port"); if (port == 0) port = Port(root, "port");
        if (port == 0) throw new InvalidOperationException("Локальный HTTP-порт Mihomo недоступен.");
        var handler = new SocketsHttpHandler
        {
            Proxy = new WebProxy("http://127.0.0.1:" + port), UseProxy = true, UseCookies = false, AllowAutoRedirect = false
        };
        if (localProbePorts != null)
        {
            handler.ConnectCallback = async (context, token) =>
            {
                if (context.DnsEndPoint.Host != "127.0.0.1" || context.DnsEndPoint.Port != port)
                    throw new InvalidOperationException("HTTPS-замер должен идти через локальный прокси Mihomo.");
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(IPAddress.Loopback, port, token);
                    localProbePorts.TryAdd(((IPEndPoint)socket.LocalEndPoint!).Port, 0);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch { socket.Dispose(); throw; }
            };
        }
        return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    internal static async Task<List<DiagnosticResult>> CheckSelectedAsync(HttpClient? client, int index, CancellationToken ct)
    {
        var provider = SelectableProviders[index];
        return (await Task.WhenAll(Queries.Select(t => CheckDomainAsync(provider.Url, t.Name, t.Host, client, ct)))).ToList();
    }

    internal static readonly (string Name, string Url)[] Services =
    [
        ("Gemini", "https://gemini.google.com/"),
        ("Copilot", "https://copilot.com/"),
        ("YouTube", "https://www.youtube.com/generate_204"),
        ("Discord", "https://discord.com/api/v10/gateway"),
        ("Google Search", "https://www.google.com/")
    ];

    internal static readonly (string Name, string Host)[] Queries = Services
        .Where(service => service.Name is "Gemini" or "YouTube" or "Discord")
        .Select(service => (service.Name, new Uri(service.Url).Host)).ToArray();

    internal static Task<DiagnosticResult[]> CheckRouteAsync(HttpClient client, CancellationToken ct) =>
        Task.WhenAll(Services.Select(t => CheckWebAsync(t.Name, t.Url, client, ct)));

    internal static Task<DiagnosticResult[]> CheckActiveDnsAsync(MihomoClient api, CancellationToken ct) =>
        Task.WhenAll(Services.Select(service => ReadActiveAsync(api, service, ct, 6)));

    private static async Task<DiagnosticResult> ReadActiveAsync(MihomoClient api,
        (string Name, string Url) service, CancellationToken ct, int seconds)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
        try
        {
            using var reply = await api.DnsQueryAsync(new Uri(service.Url).Host, timeout.Token);
            return ClassifyActiveReply(service.Name, reply.RootElement);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return TransportIssue(service.Name, ex); }
    }

    private static async Task<DiagnosticResult> CheckWebAsync(string name, string url, HttpClient client,
        CancellationToken ct, int seconds = 9)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
        try
        {
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            var status = (int)response.StatusCode;
            return new DiagnosticResult { Name = name + " · HTTPS", Status = status is >= 200 and < 400 ? "OK" : "WARN",
                WebStatus = status, Details = $"HTTP {status} через действующие DNS и маршрут Mihomo." };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return TransportIssue(name + " · HTTPS", ex); }
    }

    // Only fixed, reviewed destinations. Policy text and custom URLs never
    // become request targets. Never use a direct client if the proxy is offline.
    internal static (string Name, string Url)[] AffectedServices(string[] keys)
    {
        (string Name, string Url)[] candidates =
        [
            .. Services, ("Gemini (gemini.google)", "https://gemini.google/"),
            ("Google AI Studio", "https://aistudio.google.com/"),
            ("Gemini API", "https://generativelanguage.googleapis.com/"),
            ("NotebookLM", "https://notebooklm.google.com/")
        ];
        return candidates.Where(item =>
        {
            var host = new Uri(item.Url).Host;
            return keys.Any(key => key == host || key.StartsWith("+.", StringComparison.Ordinal) &&
                (host.Equals(key[2..], StringComparison.OrdinalIgnoreCase) || host.EndsWith(key[1..], StringComparison.OrdinalIgnoreCase)));
        }).ToArray();
    }

    internal sealed record AccessReading(string Name, DiagnosticResult Dns, DiagnosticResult Web)
    {
        internal string Text => $"DNS {Dns.DnsLabel ?? (Dns.Status == "OK" ? "IPv4" : "нет данных")} · " +
            (Web.WebStatus is int code ? $"HTTPS есть · HTTP {code}" :
                Web.Status == "SKIP" ? "HTTPS не проверен" : $"HTTPS без ответа ({Web.DnsLabel ?? "сбой"})");
        internal bool Worsened(AccessReading previous) =>
            (previous.Web.WebStatus is >= 200 and < 400 && Web.Status != "SKIP" && Web.Status != "OK") ||
            (previous.Dns.Status is "OK" or "INFO" && Dns.Status == "WARN");
    }

    internal static async Task<AccessReading[]> CheckAffectedAsync(MihomoClient api,
        (string Name, string Url)[] services, CancellationToken ct)
    {
        if (services.Length == 0) return [];
        using var setup = CancellationTokenSource.CreateLinkedTokenSource(ct);
        setup.CancelAfter(TimeSpan.FromSeconds(2));
        HttpClient? client;
        try { client = await OpenProbeClientAsync(api, setup.Token); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { client = null; }
        using (client)
        {
            return await Task.WhenAll(services.Select(async service =>
            {
                var dns = ReadActiveAsync(api, service, ct, 4);
                var web = client != null ? CheckWebAsync(service.Name, service.Url, client, ct, 4)
                    : Task.FromResult(Issue(service.Name, "Прокси", "Прокси не ответил.", "SKIP"));
                await Task.WhenAll(dns, web);
                return new AccessReading(service.Name, await dns, await web);
            }));
        }
    }

    internal static (string Text, bool Worsened) CompareAccess(AccessReading[] before, AccessReading[] after)
    {
        var lines = new List<string>();
        bool worse = false;
        foreach (var current in after)
        {
            var previous = before.FirstOrDefault(x => x.Name == current.Name);
            if (previous == null) continue;
            bool issue = current.Worsened(previous);
            worse |= issue;
            lines.Add($"{current.Name}{(issue ? " · проверьте повторно" : "")}\r\nДо — {previous.Text}\r\nПосле — {current.Text}");
        }
        if (worse)
            lines.Insert(0, "Результат изменился. Один сбой или ответ HTTP сами по себе не доказывают проблему DNS. Повторите проверку или нажмите «Отменить DNS».");
        return (string.Join("\r\n\r\n", lines), worse);
    }

    private static DiagnosticResult Issue(string name, string label, string details, string status = "WARN") =>
        new() { Name = name, Status = status, DnsLabel = label, Details = details };

    private static DiagnosticResult ClassifyActiveReply(string name, JsonElement reply)
    {
        if (reply.ValueKind != JsonValueKind.Object || !reply.TryGetProperty("Status", out var status) ||
            status.ValueKind != JsonValueKind.Number || !status.TryGetInt32(out var code))
            return Issue(name, "Формат", "В ответе DNS Mihomo нет кода результата.");
        if (code != 0) return DnsIssue(name, RcodeLabel(code));
        if (!reply.TryGetProperty("Answer", out var answers) || answers.ValueKind != JsonValueKind.Array)
            return DnsIssue(name, "Нет IPv4");
        var addresses = new List<IPAddress>();
        foreach (var answer in answers.EnumerateArray())
        {
            if (answer.ValueKind == JsonValueKind.Object && answer.TryGetProperty("type", out var type) &&
                type.ValueKind == JsonValueKind.Number && type.TryGetInt32(out var record) && record == 1 &&
                answer.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.String &&
                IPAddress.TryParse(data.GetString(), out var address)) addresses.Add(address);
        }
        return ClassifyAddresses(name, addresses, "Mihomo");
    }

    private static DiagnosticResult ClassifyAddresses(string name, IEnumerable<IPAddress> addresses, string source, long? elapsed = null)
    {
        var ipv4 = addresses.Where(a => a.AddressFamily == AddressFamily.InterNetwork).Select(a => a.GetAddressBytes()).ToArray();
        if (ipv4.Any(ip => ip[0] == 198 && ip[1] is 18 or 19))
            return Issue(name, "Через TUN", $"В ответе {source} виртуальный адрес (Fake IP, 198.18.0.0/15).", "INFO");
        if (ipv4.Length == 0) return DnsIssue(name, "Нет IPv4");
        if (!ipv4.Any(ip => IsPublicV4(ip))) return DnsIssue(name, "Локальный");
        if (elapsed is null)
            return new DiagnosticResult { Name = name, Details = "Mihomo вернул внешний IPv4. По нему нельзя узнать, какой сервер DNS ответил." };
        var ms = Math.Max(1, elapsed.Value);
        return new DiagnosticResult { Name = name, ElapsedMilliseconds = ms, Details = $"DNS Windows ответил за {ms} мс. Возможен ответ из кэша." };
    }

    private static async Task<DiagnosticResult> CheckDomainAsync(string url, string name, string host, HttpClient? client, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(9));
        var watch = Stopwatch.StartNew();
        try
        {
            if (url == "system")
            {
                var addresses = await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, timeout.Token);
                return ClassifyAddresses(name, addresses, "Windows", watch.ElapsedMilliseconds);
            }
            if (client is null)
                return Issue(name, "Прокси", "Порт прокси Mihomo недоступен. Проверьте подключение и повторите замер.", "SKIP");

            var query = BuildDnsQuery(host);
            var method = url == "https://dns.comss.one/dns-query" ? HttpMethod.Post : HttpMethod.Get;
            // Keep both attempts under one deadline and use the same resolver and proxy.
            using var first = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
            first.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                var result = await QueryDohAsync(client, url, method, query, name, watch, first.Token, allowRetry: true);
                if (result != null) return result;
            }
            catch (Exception ex) when (!timeout.IsCancellationRequested && CanRetry(ex)) { }
            timeout.Token.ThrowIfCancellationRequested();
            method = method == HttpMethod.Get ? HttpMethod.Post : HttpMethod.Get;
            return (await QueryDohAsync(client, url, method, query, name, watch, timeout.Token))!;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return TransportIssue(name, ex); }
    }

    private static bool CanRetry(Exception error) => error switch
    {
        HttpRequestException { StatusCode: not null } => false,
        _ when error.GetBaseException() is System.Security.Authentication.AuthenticationException => false,
        OperationCanceledException or TimeoutException => true,
        HttpRequestException http => http.HttpRequestError is HttpRequestError.ConnectionError or HttpRequestError.ResponseEnded,
        HttpIOException io => io.HttpRequestError == HttpRequestError.ResponseEnded,
        _ => false
    };

    private static async Task<DiagnosticResult?> QueryDohAsync(HttpClient client, string url, HttpMethod method, byte[] query,
        string name, Stopwatch watch, CancellationToken token, bool allowRetry = false)
    {
        var destination = method == HttpMethod.Post ? url : url + "?dns=" +
            Convert.ToBase64String(query).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        using var req = new HttpRequestMessage(method, destination)
        {
            Version = HttpVersion.Version20, VersionPolicy = HttpVersionPolicy.RequestVersionOrLower
        };
        req.Headers.Accept.ParseAdd("application/dns-message");
        if (method == HttpMethod.Post)
        {
            req.Content = new ByteArrayContent(query);
            req.Content.Headers.ContentType = new("application/dns-message");
        }

        using var response = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, token);
        var code = (int)response.StatusCode;
        if (!response.IsSuccessStatusCode)
        {
            if (allowRetry && response.Headers.RetryAfter == null && code is 405 or 408 or 415 or 500 or 501 or 502 or 503 or 504)
                return null;
            return HttpIssue(name, code);
        }
        if (!string.Equals(response.Content.Headers.ContentType?.MediaType, "application/dns-message", StringComparison.OrdinalIgnoreCase))
            return Issue(name, "Формат", $"HTTP {code}. Сервер вернул данные другого типа вместо DNS-ответа.");

        await using var stream = await response.Content.ReadAsStreamAsync(token);
        var buffer = new byte[4097];
        int total = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, token);
        if (total == buffer.Length) return Issue(name, "Размер", "Ответ DNS превышает предел проверки в 4096 байт.");
        if (total < query.Length || !buffer.AsSpan(12, query.Length - 12).SequenceEqual(query.AsSpan(12)))
            return Issue(name, "Формат", "В ответе DNS не найден исходный запрос к этому сайту.");
        if (!ParseDnsReply(buffer.AsSpan(0, total), out var label))
        {
            if (allowRetry && label == "SERVFAIL") return null;
            return DnsIssue(name, label);
        }
        var ms = Math.Max(1, watch.ElapsedMilliseconds);
        return new DiagnosticResult { Name = name, ElapsedMilliseconds = ms, Details = $"DNS ответил за {ms} мс. Доступ к сервису проверяется отдельно." };
    }

    private static string RcodeLabel(int code) => code switch
    {
        2 => "SERVFAIL", 3 => "NXDOMAIN", 5 => "Отказ DNS", _ => "Ошибка DNS"
    };

    private static DiagnosticResult DnsIssue(string name, string label) => Issue(name, label, label switch
    {
        "NXDOMAIN" => "Сервер DNS сообщает, что такого доменного имени нет.",
        "SERVFAIL" => "Сервер DNS не смог обработать запрос. Повторите проверку позже.",
        "Отказ DNS" => "Сервер DNS отклонил запрос к этому домену.",
        "Нет IPv4" => "Сервер DNS ответил без IPv4-адреса для этого домена.",
        "Локальный" => "Сервер DNS вернул только локальный или служебный адрес. Доступ к сайту не подтверждён.",
        "Ошибка DNS" => "Сервер DNS сообщил об ошибке при обработке запроса.",
        _ => "Сервер вернул неполный или некорректный DNS-ответ."
    });

    private static DiagnosticResult HttpIssue(string name, int code) => Issue(name, $"HTTP {code}", code switch
    {
        401 or 403 => "Сервер ограничил доступ к запросам. Проверьте условия сервиса или выберите другой DNS.",
        404 => "Указанный адрес сервиса не найден.",
        405 or 415 or 501 => "Сервер не поддерживает этот способ или формат запроса.",
        407 => "Прокси требует входа. Проверьте настройки подключения.",
        408 or 504 => "Сервер не дождался ответа. Повторите проверку позже.",
        429 => "Слишком много запросов. Подождите перед повторной проверкой.",
        505 => "Сервер не поддерживает согласованную версию HTTP. Проверьте доступность HTTP/2 через текущий маршрут.",
        >= 300 and < 400 => "Сервер предложил другой адрес. Автоматический переход отключён.",
        >= 500 => "Сбой на стороне сервера или шлюза. Повторите проверку позже.",
        _ => "Сервер не принял запрос. Проверьте доступ к сервису."
    });

    private static DiagnosticResult TransportIssue(string name, Exception ex)
    {
        var http = ex as HttpRequestException;
        var socket = ex.GetBaseException() as SocketException;
        if (ex is OperationCanceledException or TimeoutException || socket?.SocketErrorCode == SocketError.TimedOut)
            return Issue(name, "Таймаут", "За отведённое время ответ не получен. Проверьте этот DNS ещё раз или выберите другой.");
        if (http?.HttpRequestError == HttpRequestError.SecureConnectionError ||
            ex.GetBaseException() is System.Security.Authentication.AuthenticationException)
            return Issue(name, "TLS", "Не удалось установить защищённое соединение с DNS. Проверьте доступность сервера через текущий маршрут.");
        if (http?.HttpRequestError == HttpRequestError.ProxyTunnelError)
            return Issue(name, "Прокси", "Прокси не открыл туннель к серверу. Проверьте подключение Mihomo.");
        if (http?.StatusCode is { } status) return HttpIssue(name, (int)status);
        if (socket?.SocketErrorCode == SocketError.NoData)
            return Issue(name, "Нет IPv4", "Для этого имени не найден IPv4-адрес.");
        if (http?.HttpRequestError == HttpRequestError.NameResolutionError ||
            socket?.SocketErrorCode is SocketError.HostNotFound or SocketError.TryAgain or SocketError.NoRecovery)
            return Issue(name, "Имя", "Не удалось найти адрес по имени. Проверьте действующие настройки DNS.");
        if (ex is JsonException || http?.HttpRequestError == HttpRequestError.InvalidResponse)
            return Issue(name, "Формат", "Не удалось разобрать ответ сервера.");
        return Issue(name, "Связь", "Не удалось получить ответ от сервера. Проверьте подключение и повторите запрос.");
    }

    internal static byte[] BuildDnsQuery() => BuildDnsQuery("example.com");
    internal static byte[] BuildDnsQuery(string host)
    {
        var data = new List<byte> { 0x3a, 0x51, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0 };
        foreach (var label in host.Split('.')) { var bytes = System.Text.Encoding.ASCII.GetBytes(label); if (bytes.Length is < 1 or > 63) throw new ArgumentException("Invalid DNS label."); data.Add((byte)bytes.Length); data.AddRange(bytes); }
        data.AddRange(new byte[] { 0, 0, 1, 0, 1 }); return data.ToArray();
    }

    internal static bool ParseDnsReply(ReadOnlySpan<byte> bytes) => ParseDnsReply(bytes, out _);
    private static bool ParseDnsReply(ReadOnlySpan<byte> bytes, out string label)
    {
        label = "Формат";
        if (bytes.Length < 17) return false;
        if (bytes[0] != 0x3a || bytes[1] != 0x51) return false;
        if ((bytes[2] & 0xFA) != 0x80) return false; // response, not truncated
        var rcode = bytes[3] & 0x0f;
        var questions = (bytes[4] << 8) | bytes[5];
        var answers = (bytes[6] << 8) | bytes[7];
        if (questions != 1 || answers > 80) return false;
        var cursor = 12;
        if (ReadName(bytes, ref cursor) is not { Length: > 0 } requested || cursor + 4 > bytes.Length) return false;
        // Requested A (1), IN (1)
        if (bytes[cursor] != 0 || bytes[cursor + 1] != 1 ||
            bytes[cursor + 2] != 0 || bytes[cursor + 3] != 1) return false;
        cursor += 4;
        if (rcode != 0) { label = RcodeLabel(rcode); return false; }
        var aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var publicOwners = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var localOwners = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < answers; i++)
        {
            if (ReadName(bytes, ref cursor) is not { } owner || cursor + 10 > bytes.Length) return false;
            var recordType = (bytes[cursor] << 8) | bytes[cursor + 1];
            var klass = (bytes[cursor + 2] << 8) | bytes[cursor + 3];
            var dataLength = (bytes[cursor + 8] << 8) | bytes[cursor + 9];
            cursor += 10;
            if (cursor + dataLength > bytes.Length) return false;
            int end = cursor + dataLength;
            if (recordType == 1 && klass == 1)
            {
                if (dataLength != 4) return false;
                (IsPublicV4(bytes.Slice(cursor, 4)) ? publicOwners : localOwners).Add(owner);
            }
            else if (recordType == 5 && klass == 1)
            {
                if (ReadName(bytes, ref cursor) is not { } alias || cursor != end) return false;
                aliases[owner] = alias;
            }
            cursor = end;
        }
        for (int step = 0; step <= aliases.Count; step++)
        {
            if (!aliases.TryGetValue(requested, out var next))
            {
                if (publicOwners.Contains(requested)) return true;
                label = localOwners.Contains(requested) ? "Локальный" : "Нет IPv4";
                return false;
            }
            requested = next;
        }
        return false; // CNAME cycle
    }

    // Only public service probes use this filter. A TUN profile may legitimately use Fake IP.
    private static bool IsPublicV4(ReadOnlySpan<byte> ip) => ip.Length == 4 &&
        ip[0] is not (0 or 10 or 127 or >= 224) &&
        !(ip[0] == 100 && ip[1] is >= 64 and <= 127) &&
        !(ip[0] == 169 && ip[1] == 254) &&
        !(ip[0] == 172 && ip[1] is >= 16 and <= 31) &&
        !(ip[0] == 192 && (ip[1] == 168 || ip[1] == 0 && ip[2] is 0 or 2)) &&
        !(ip[0] == 198 && (ip[1] is 18 or 19 || ip[1] == 51 && ip[2] == 100)) &&
        !(ip[0] == 203 && ip[1] == 0 && ip[2] == 113);

    private static string? ReadName(ReadOnlySpan<byte> data, ref int position)
    {
        var name = new StringBuilder();
        int cursor = position;
        bool compressed = false;
        for (int reads = 0; reads < 128 && cursor < data.Length; reads++)
        {
            int start = cursor;
            int tag = data[cursor++];
            if (tag == 0)
            {
                if (!compressed) position = cursor;
                return name.ToString();
            }
            if ((tag & 192) == 192)
            {
                if (cursor >= data.Length) return null;
                int pointer = ((tag & 63) << 8) | data[cursor++];
                if (pointer < 12 || pointer >= start) return null;
                if (!compressed) position = cursor;
                compressed = true;
                cursor = pointer;
                continue;
            }
            if (tag > 63 || cursor + tag > data.Length || name.Length + tag > 252) return null;
            if (name.Length > 0) name.Append('.');
            name.Append(Encoding.ASCII.GetString(data.Slice(cursor, tag)));
            cursor += tag;
        }
        return null;
    }

    // This handler never opens a socket. Exercise both methods against the
    // actual request builder, including rejection and one bounded retry.
    private sealed class ProbeFixture(HttpStatusCode firstStatus, byte[] answer) : HttpMessageHandler
    {
        internal List<HttpMethod> Methods { get; } = [];
        internal string? Endpoint { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var endpoint = request.RequestUri!.GetLeftPart(UriPartial.Path);
            Endpoint ??= endpoint;
            if (Endpoint != endpoint || request.Version != HttpVersion.Version20 ||
                request.VersionPolicy != HttpVersionPolicy.RequestVersionOrLower ||
                (request.Method == HttpMethod.Post
                    ? request.Content?.Headers.ContentType?.MediaType != "application/dns-message" || request.RequestUri.Query != ""
                    : !request.RequestUri.Query.StartsWith("?dns=", StringComparison.Ordinal)))
                throw new InvalidDataException("Unexpected DoH request.");
            Methods.Add(request.Method);
            var response = new HttpResponseMessage(Methods.Count == 1 ? firstStatus : HttpStatusCode.OK)
                { Content = new ByteArrayContent(answer) };
            response.Content.Headers.ContentType = new("application/dns-message");
            return Task.FromResult(response);
        }
    }

    internal static bool RunClassificationSelfTest()
    {
        var req = BuildDnsQuery();
        var answer = req.Concat(new byte[]
        {
            0xc0, 0x0c, // compressed response name
            0x00, 0x01, 0x00, 0x01, // A / IN
            0x00, 0x00, 0x00, 0x1e, // TTL
            0x00, 0x04, 93, 184, 215, 14
        }).ToArray();
        answer[2] = 0x81; answer[3] = 0x80;
        answer[6] = 0; answer[7] = 1;
        var bad = answer.ToArray(); bad[3] = 0x83;
        var truncated = answer[..^2];
        var noAnswer = answer.ToArray(); noAnswer[6] = 0; noAnswer[7] = 0;
        var zero = answer.ToArray(); Array.Clear(zero, zero.Length - 4, 4);
        var local = answer.ToArray(); local[^4] = 127;
        var fake = answer.ToArray(); fake[^4] = 198; fake[^3] = 18;
        var unrelated = answer.ToArray(); unrelated[req.Length + 1] = 20; // com
        var cycle = answer.ToArray(); cycle[req.Length + 1] = (byte)req.Length;
        byte[] alias = [.. answer[..req.Length], 192, 12, 0, 5, 0, 1, 0, 0, 0, 30, 0, 6,
            3, 99, 100, 110, 192, 12, 192, (byte)(req.Length + 12), .. answer[(req.Length + 2)..]];
        alias[7] = 2;
        using var active = JsonDocument.Parse("""{"Status":0,"Answer":[{"type":1,"data":"198.19.0.2"}]}""");
        static DiagnosticResult Windows(string address) =>
            ClassifyAddresses("test", [IPAddress.Parse(address)], "Windows", 1);
        static string? ErrorLabel(HttpRequestError error)
        {
            var result = TransportIssue("test", new HttpRequestException(error, "DO_NOT_ECHO"));
            return result.Details.Contains("DO_NOT_ECHO") ? null : result.DnsLabel;
        }
        bool VerifyRequest(string provider, HttpStatusCode first, string status, params HttpMethod[] expected)
        {
            var url = SelectableProviders.Single(p => p.Name == provider).Url;
            using var fixture = new ProbeFixture(first, answer);
            using var client = new HttpClient(fixture);
            var result = CheckDomainAsync(url, "test", "example.com", client, CancellationToken.None).GetAwaiter().GetResult();
            return result.Status == status && fixture.Endpoint == url && fixture.Methods.SequenceEqual(expected) &&
                (first != HttpStatusCode.Forbidden || result.DnsLabel == "HTTP 403");
        }
        var affected = AffectedServices(["+.gemini.google.com", "+.example.invalid", "+.gemini.google", "+.notebooklm.google.com"]);
        if (affected.Length != 3 || affected[0].Url != "https://gemini.google.com/" ||
            affected[1].Url != "https://gemini.google/" || affected[2].Name != "NotebookLM") return false;
        var ok = new AccessReading("Gemini", new DiagnosticResult(), new DiagnosticResult { WebStatus = 200 });
        var denied = ok with { Web = new DiagnosticResult { Status = "WARN", WebStatus = 403 } };
        var down = ok with { Web = TransportIssue("Gemini", new TimeoutException()) };
        var google = ok with { Name = "Google Search" };
        var comparison = CompareAccess([google, ok], [google, down]);
        if (!comparison.Worsened || !comparison.Text.Contains("Отменить DNS") ||
            !comparison.Text.Contains("HTTPS без ответа") || !comparison.Text.Contains("Google Search") ||
            !denied.Text.Contains("HTTPS есть · HTTP 403") || CompareAccess([ok], [ok]).Worsened) return false;
        return SelectableProviders.Select(p => p.Url).Distinct().Count() == SelectableProviders.Length &&
               SelectableProviders[2].Url == "system" &&
               SelectableProviders.Count(p => p.Url == "system") == 1 &&
               SelectableProviders.All(p => p.Url == "system" || new Uri(p.Url).Scheme == "https") &&
               Windows("198.18.0.1") is { Status: "INFO", DnsLabel: "Через TUN", ElapsedMilliseconds: null } &&
               Windows("198.19.255.254") is { Status: "INFO", DnsLabel: "Через TUN" } &&
               Windows("198.20.0.1").Status == "OK" && Windows("192.168.1.1").DnsLabel == "Локальный" &&
               Windows("::1").DnsLabel == "Нет IPv4" &&
               ClassifyActiveReply("test", active.RootElement) is { Status: "INFO", DnsLabel: "Через TUN" } &&
               ErrorLabel(HttpRequestError.SecureConnectionError) == "TLS" &&
               ErrorLabel(HttpRequestError.ProxyTunnelError) == "Прокси" &&
               ErrorLabel(HttpRequestError.NameResolutionError) == "Имя" &&
               TransportIssue("test", new OperationCanceledException()).DnsLabel == "Таймаут" &&
               !CanRetry(new HttpRequestException(HttpRequestError.SecureConnectionError)) &&
               !ParseDnsReply(bad, out var rcode) && rcode == "NXDOMAIN" &&
               !ParseDnsReply(noAnswer, out var emptyLabel) && emptyLabel == "Нет IPv4" &&
               VerifyRequest("Comss", HttpStatusCode.OK, "OK", HttpMethod.Post) &&
               VerifyRequest("Comss", HttpStatusCode.MethodNotAllowed, "OK", HttpMethod.Post, HttpMethod.Get) &&
               VerifyRequest("Cloudflare", HttpStatusCode.BadGateway, "OK", HttpMethod.Get, HttpMethod.Post) &&
               VerifyRequest("Cloudflare", HttpStatusCode.Forbidden, "WARN", HttpMethod.Get) &&
               !ParseDnsReply(local) && !ParseDnsReply(fake) && !ParseDnsReply(unrelated) &&
               !ParseDnsReply(cycle) && ParseDnsReply(alias) &&
               req.Length == 29 && !ParseDnsReply(req) &&
               ParseDnsReply(answer) && !ParseDnsReply(truncated) && !ParseDnsReply(zero);
    }

    private static int Port(JsonElement root, string name) =>
        root.TryGetProperty(name, out var p) && p.TryGetInt32(out var n) && n is >= 1 and <= 65535 ? n : 0;

}
