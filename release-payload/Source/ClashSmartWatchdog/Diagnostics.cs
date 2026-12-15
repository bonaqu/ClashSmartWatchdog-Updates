using System.Net.Sockets;
using System.Text.Json;

namespace ClashSmartWatchdog;

internal sealed class DiagnosticResult
{
    public string Name { get; set; } = "";
    public string Status { get; set; } = "OK";
    public string Details { get; set; } = "";
    [System.Text.Json.Serialization.JsonIgnore]
    public string? DnsLabel { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    internal string? ErrorCode { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    internal int? WebStatus { get; init; }
    public long? ElapsedMilliseconds { get; init; }
}

// Guidance must describe the evidence, not turn a failed request into a
// guessed root cause or suggest modifying the user's Clash profile.
internal static class DiagnosticPresentation
{
    public static string StatusLabel(string status) => status switch
    {
        "OK" => "Готово",
        "WARN" => "Важно",
        "FAIL" => "Ошибка",
        "SKIP" => "Пропуск",
        "INFO" => "Сведения",
        _ => status
    };

    public static string Summary(IReadOnlyList<DiagnosticResult> results)
    {
        var errors = results.Count(x => x.Status == "FAIL");
        var warnings = results.Count(x => x.Status == "WARN");
        var skipped = results.Count(x => x.Status == "SKIP");
        return $"Ошибок: {errors}  ·  Предупреждений: {warnings}  ·  Не проверено: {skipped}";
    }

    // Freeze only safe values at completion. Neither the live status nor editable
    // names, URLs, paths, exceptions or raw details belong in a shared report.
    internal static string CompletedReport(IReadOnlyList<DiagnosticResult> results, DateTime completedUtc)
    {
        int Count(string status) => results.Count(x => x.Status == status);
        var lines = new List<string>
        {
            $"Завершённая проверка · {completedUtc.ToLocalTime():dd.MM.yyyy HH:mm:ss}",
            $"Успешно {Count("OK")} · предупреждения {Count("WARN")} · ошибки {Count("FAIL")} · пропуски {Count("SKIP")} · сведения {Count("INFO")}"
        };
        foreach (var item in results.Where(x => x.Status is "FAIL" or "WARN" or "SKIP" or "INFO"))
        {
            var reason = item.Name switch
            {
                "Mihomo API" => "Нет подтверждения от API Mihomo",
                "Главная группа" => "Проверка главной группы",
                "Probe-группа" => "Проверка тестовой группы",
                "Probe-listener" => "Проверка локального порта",
                "Правила Clash" => "Проверка активных правил",
                "Gemini DNS" => "Проверка DNS для Gemini",
                "TUN · IPv6 / DNS" => "Проверка TUN и IPv6",
                "SQLite-история" => "Целостность базы не подтверждена",
                "Телеметрия /traffic" => item.Status == "SKIP" ? "Телеметрия отключена или ещё не запускалась" : "Нет потока трафика",
                "Heartbeat приложения" => "Задержка обновления состояния",
                "Автозапуск Task Scheduler" => item.Status == "INFO" ? "Автозапуск выключен" : "Автозапуск не подтверждён",
                "Proxy-provider API" => "Проверка источников нод",
                "Диагностика" => "Не удалось завершить диагностику",
                _ => "Проверка Smart-группы"
            };
            var code = item.ErrorCode switch
            {
                "API_OFFLINE" => "зависит от API Mihomo",
                "TIMEOUT" => "нет ответа вовремя",
                "HTTP" => "ошибка HTTP",
                "NETWORK" => "нет соединения",
                "DATA" => "неожиданный ответ",
                _ => ""
            };
            lines.Add($"{StatusLabel(item.Status)} · {reason}" + (code.Length == 0 ? "" : $" · {code}"));
        }
        return string.Join(Environment.NewLine, lines);
    }

    internal static string ShareReport(string? completed, bool running, bool cancelled, bool failed = false)
    {
        var phase = running ? "Новая проверка ещё выполняется." : cancelled ? "Последняя попытка отменена."
            : failed ? "Последняя попытка прервана из-за ошибки." : "";
        return string.Join(Environment.NewLine, new[] {
            $"Clash Smart Watchdog {BuildInfo.Version}", phase,
            completed ?? (running || cancelled || failed ? "Завершённых проверок пока нет." : "Проверка системы ещё не запускалась.")
        }.Where(line => line.Length != 0));
    }

    public static string NextStep(DiagnosticResult item, bool apiUnavailable)
    {
        if (item.Status is not ("FAIL" or "WARN" or "SKIP")) return "";
        if (item.ErrorCode == "API_OFFLINE") return "Повторите диагностику, когда Mihomo API снова станет доступен.";
        if (item.Status == "SKIP") return item.Name == "Телеметрия /traffic" && item.Details.Contains("выключен", StringComparison.OrdinalIgnoreCase)
            ? "Проверьте настройки телеметрии, если нужны данные через WebSocket."
            : "Проверка не выполнялась; посмотрите подробности перед выводами.";
        if (item.Name == "Mihomo API")
            return "Проверьте, запущен ли Clash Verge и доступен ли его локальный API; затем повторите проверку.";
        if (apiUnavailable && (item.Name is "Главная группа" or "Probe-группа" or "Правила Clash" or "Gemini DNS" or "Proxy-provider API" || item.Name.StartsWith("Relay-", StringComparison.Ordinal)))
            return "Эта проверка зависит от Mihomo API. Сначала проверьте его доступность и повторите диагностику.";
        if (item.Name.StartsWith("Relay-", StringComparison.Ordinal))
            return "Проверьте наличие группы в активном профиле Clash Verge; для некоторых подписок она необязательна.";
        return item.Name switch
        {
            "Главная группа" or "Probe-группа" => "Проверьте имя группы в настройках Watchdog и активном профиле Clash Verge.",
            "Probe-listener" => "Проверьте локальный порт проверки в настройках Watchdog и активной конфигурации Mihomo.",
            "Правила Clash" => "Проверьте активные правила и профиль Clash Verge, затем повторите проверку.",
            "SQLite-история" => "Сохраните резервную копию папки данных и посмотрите журнал Watchdog; не удаляйте историю.",
            "Автозапуск Task Scheduler" => "Проверьте доступность задачи автозапуска Watchdog в планировщике Windows.",
            "Телеметрия /traffic" => "Проверьте доступность API и повторите проверку; данные могут поступать через резервный опрос.",
            "Heartbeat приложения" => "Повторите проверку и посмотрите журнал Watchdog, если состояние сохраняется.",
            "Gemini DNS" or "TUN · IPv6 / DNS" => "Проверьте подробности DNS и текущую конфигурацию Clash Verge; повторите проверку.",
            _ => "Посмотрите подробности и повторите проверку; при повторении откройте журнал Watchdog."
        };
    }
}

internal static class Diagnostics
{
    public static async Task<List<DiagnosticResult>> RunAllAsync(WatchdogEngine engine, CancellationToken ct, bool includeRuntime = true, IProgress<string>? progress = null)
    {
        var list = new List<DiagnosticResult>();
        var api = engine.Api;
        var cfg = engine.Config;

        bool apiUnavailable = false;
        await Add("Mihomo API", async () =>
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            return "версия " + await api.GetVersionAsync(timeout.Token);
        });
        apiUnavailable = list[0].Status == "FAIL";
        // Only a failed controller check blocks dependents. A DNS-only or
        // group-specific failure must not invalidate unrelated API requests.
        bool SkipDependent(string name)
        {
            if (!apiUnavailable) return false;
            list.Add(new DiagnosticResult { Name = name, Status = "SKIP", ErrorCode = "API_OFFLINE",
                Details = "Нет подтверждения от API Mihomo. Зависимый запрос пропущен." });
            return true;
        }
        void Step(string name)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report($"Готово шагов — {list.Count} · {name}");
        }
        static string Cause(Exception ex) => ex switch
        {
            OperationCanceledException or TimeoutException => "TIMEOUT",
            HttpRequestException { StatusCode: not null } => "HTTP",
            HttpRequestException or SocketException => "NETWORK",
            _ => "DATA"
        };
        IReadOnlyCollection<string> available = Array.Empty<string>();
        await Add("Главная группа", async () => { var p=await api.GetProxyAsync(cfg.RootGroup,ct); available = p.All; return cfg.RootGroup+" → "+p.Now+"; вариантов="+p.All.Count; });
        foreach (var g in available.Where(name => cfg.SmartRegex.IsMatch(name)))
            await Add(g, async () => { var p=await api.GetProxyAsync(g,ct); return "нод="+p.All.Count+"; текущая="+p.Now; }, optional:true);
        await Add("Probe-группа", async () => { var p=await api.GetProxyAsync(cfg.ProbeGroup,ct); return "нод="+p.All.Count+"; текущая="+p.Now; });
        await Add("Probe-listener", async () =>
        {
            using var tcp=new TcpClient();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            await tcp.ConnectAsync("127.0.0.1",cfg.ProbePort,timeout.Token);
            return "127.0.0.1:"+cfg.ProbePort+" доступен";
        }, local: true);
        await Add("Правила Clash", async () =>
        {
            using var d=await api.GetRulesAsync(ct);
            if(!d.RootElement.TryGetProperty("rules",out var rs)||rs.ValueKind!=JsonValueKind.Array) throw new Exception("rules array missing");
            var foundMatch=false; var foundGemini=false; var foundTorrent=false;
            foreach(var r in rs.EnumerateArray())
            {
                var proxy=r.TryGetProperty("proxy",out var p)?p.GetString()??"":"";
                var type=r.TryGetProperty("type",out p)?p.GetString()??"":"";
                var payload=r.TryGetProperty("payload",out p)?p.GetString()??"":"";
                if(type.Equals("MATCH",StringComparison.OrdinalIgnoreCase)&&proxy==cfg.AllElseGroup) foundMatch=true;
                if(proxy=="Gemini") foundGemini=true;
                if(proxy=="Torrent") foundTorrent=true;
            }
            if(!foundMatch) throw new Exception("MATCH -> "+cfg.AllElseGroup+" not found");
            if (!foundGemini) throw new InvalidDataException("В активном Mihomo не обнаружены правила Gemini. Проверьте применение Script.");
            return $"MATCH найден; Gemini={foundGemini}; Torrent={foundTorrent}";
        });
        // Mihomo DNS may return HTTP 5xx because an upstream resolver is temporarily
        // unavailable. Report this faithfully but do not reject a new Watchdog binary
        // when its mandatory local controller/proxy/probe checks have succeeded.
        if (!SkipDependent("Gemini DNS"))
        {
            try
            {
                Step("Gemini DNS");
                using var d = await api.DnsQueryAsync("gemini.google.com", ct);
                var dns = GeminiRuntimeProbe.ClassifyDnsAnswer(d.RootElement);
                // Fake-IP means the domain was recognized by Mihomo, NOT that
                // GeoHide's final mapped IP or the website is usable.
                list.Add(new DiagnosticResult
                {
                    Name = "Gemini DNS", Status = dns.Status, Details = dns.Details
                });
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                list.Add(new DiagnosticResult
                {
                    Name = "Gemini DNS", Status = "WARN", ErrorCode = Cause(ex),
                    Details = "DNS API не ответил: " + ex.Message +
                              ". Это не блокирует установку, но требует проверки GeoHide."
                });
            }
        }
        if (includeRuntime && !SkipDependent("TUN · IPv6 / DNS"))
        {
            try
            {
                Step("TUN · IPv6 / DNS");
                using var live = await api.GetConfigsAsync(ct);
                list.Add(TunIpv6Inspector.Inspect(live.RootElement));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                list.Add(new DiagnosticResult {
                    Name = "TUN · IPv6 / DNS", Status = "WARN", ErrorCode = Cause(ex),
                    Details = "Не удалось прочесть рабочую конфигурацию IPv6: " + ex.GetType().Name
                });
            }
        }
        // SQLite history is optional for failover, but disabled/corrupt history is
        // not OK. Keep failures WARN so staged updates are not blocked by old data.
        await Add("SQLite-история", () => Task.FromResult(engine.Store.IntegrityCheck(ct)),
            optional: true, successIfEquals: "ok", local: true);
        if (!includeRuntime)
        {
            // The staged binary test intentionally does not start TelemetryPump.
            // An offline socket here is not evidence that production WebSocket failed.
            list.Add(new DiagnosticResult
            {
                Name = "Телеметрия /traffic", Status = "SKIP",
                Details = "Изолированный self-test: WebSocket ещё не запускался; runtime-проверка будет доступна после старта."
            });
        }
        else if (!cfg.TrafficWebSocketEnabled)
        {
            list.Add(new DiagnosticResult
            {
                Name = "Телеметрия /traffic", Status = "SKIP",
                Details = "WebSocket выключен в настройках; polling fallback доступен."
            });
        }
        else
        {
            await Add("Телеметрия /traffic", () => Task.FromResult(
                engine.Snapshot.TrafficWebSocketOnline
                    ? "WebSocket подключён"
                    : "WebSocket не подключён; polling fallback доступен"),
                warningIfContains: "не подключён", local: true);
        }
        if (includeRuntime)
        {
            Step("Heartbeat приложения");
            var lastPublish = engine.LastPublishUtc;
            var now = DateTime.UtcNow;
            var runtime = new FileInfo(Paths.Runtime);
            list.Add(DescribeHeartbeat(now, lastPublish, runtime.Exists ? runtime.LastWriteTimeUtc : null));
        }
        if (Paths.IsDefaultRoot)
        {
            try
            {
                Step("Автозапуск Task Scheduler");
                var autostart = WatchdogAutostart.Access();
                list.Add(new DiagnosticResult
                {
                    Name = "Автозапуск Task Scheduler",
                    Status = autostart switch { AutostartState.Enabled => "OK", AutostartState.Disabled => "INFO", _ => "WARN" },
                    Details = autostart switch
                    {
                        AutostartState.Enabled => "Включён для текущего пользователя. Watchdog запустится при входе в Windows.",
                        AutostartState.Disabled => "Выключен. Его можно включить в разделе «Настройки».",
                        AutostartState.Missing => "Задача автозапуска не зарегистрирована.",
                        _ => "Задача планировщика не соответствует текущей установке."
                    }
                });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                list.Add(new DiagnosticResult { Name = "Автозапуск Task Scheduler", Status = "WARN",
                    ErrorCode = Cause(ex), Details = "Не удалось проверить задачу Windows: " + ex.Message });
            }
        }
        await Add("Proxy-provider API", async () =>
        {
            using var d=await api.GetProvidersAsync(ct);
            var count=d.RootElement.TryGetProperty("providers",out var p)&&p.ValueKind==JsonValueKind.Object?p.EnumerateObject().Count():0;
            return "providers="+count;
        }, optional:true);

        ct.ThrowIfCancellationRequested();
        return list;

        async Task Add(string name, Func<Task<string>> fn, bool optional=false, string? warningIfContains=null, string? successIfEquals=null, bool local=false)
        {
            Step(name);
            if (!local && SkipDependent(name)) return;
            try
            {
                var detail=await fn();
                var warning = (warningIfContains != null && detail.Contains(warningIfContains, StringComparison.OrdinalIgnoreCase)) ||
                    (successIfEquals != null && !string.Equals(detail.Trim(), successIfEquals, StringComparison.OrdinalIgnoreCase));
                var status = warning ? "WARN" : "OK";
                list.Add(new DiagnosticResult{Name=name,Status=status,Details=detail});
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch(Exception ex)
            {
                list.Add(new DiagnosticResult{Name=name,Status=optional?"WARN":"FAIL",Details=ex.Message,ErrorCode=Cause(ex)});
            }
        }
    }

    internal static DiagnosticResult DescribeHeartbeat(DateTime now, DateTime lastPublish, DateTime? runtimeWrite)
    {
        var seconds = Math.Max(0, (now - lastPublish).TotalSeconds);
        var engineAge = $"Последнее состояние движка получено {seconds:0.0} с назад.";
        if (now - lastPublish > EngineHeartbeatSupervisor.StallThreshold)
            return new DiagnosticResult { Name = "Heartbeat приложения", Status = "FAIL", Details = engineAge + " Движок не обновляет состояние дольше 90 секунд." };
        if (runtimeWrite == null || lastPublish - runtimeWrite.Value > TimeSpan.FromSeconds(15))
            return new DiagnosticResult { Name = "Heartbeat приложения", Status = "WARN", Details = engineAge + " Файл runtime.json отсутствует или его запись отстаёт. Проверьте журнал и доступ к папке данных." };
        return new DiagnosticResult { Name = "Heartbeat приложения", Status = "OK", Details = engineAge };
    }

}
