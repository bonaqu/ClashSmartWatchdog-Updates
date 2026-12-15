using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;

// Isolated loopback-only fixture: the real speed client must select only the
// dedicated probe group and download a real response through the probe port.
var asm = Assembly.LoadFrom(Path.GetFullPath(args[0]));
const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
var configType = asm.GetType("ClashSmartWatchdog.AppConfig", true)!;
var config = Activator.CreateInstance(configType, nonPublic: true)!;
void Set(string name, object value) => configType.GetProperty(name)!.SetValue(config, value);
using var portReservation = new TcpListener(IPAddress.Loopback, 0);
portReservation.Start(); var apiPort = ((IPEndPoint)portReservation.LocalEndpoint).Port; portReservation.Stop();
using var proxy = new TcpListener(IPAddress.Loopback, 0);
proxy.Start(); var proxyPort = ((IPEndPoint)proxy.LocalEndpoint).Port;
using var api = new HttpListener(); api.Prefixes.Add($"http://127.0.0.1:{apiPort}/"); api.Start();
Set("ApiBase", $"http://127.0.0.1:{apiPort}"); Set("ProbePort", proxyPort);
Set("ProbeGroup", "Watchdog-Probe"); Set("SpeedTestBytes", 1048576);
Set("SpeedUrlTemplate", "http://speed.invalid/?bytes={bytes}&r={stamp}");
Set("SpeedTestTimeoutSec", 20); // The manual cap must still be 8 seconds.
Set("RootGroup", "fixture-root"); Set("AllElseGroup", "fixture-other");
async Task ProbeRead(string path, object payload, CancellationToken token)
{
    var ctx = await api.GetContextAsync().WaitAsync(token);
    if (ctx.Request.HttpMethod != "GET" || ctx.Request.Url?.AbsolutePath != path)
        throw new Exception($"Expected read-only {path}, got {ctx.Request.HttpMethod} {ctx.Request.Url?.AbsolutePath}.");
    var bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
    ctx.Response.ContentLength64 = bytes.Length;
    ctx.Response.ContentType = "application/json";
    await ctx.Response.OutputStream.WriteAsync(bytes, token);
    ctx.Response.Close();
}
async Task Preflight(CancellationToken token, string? listenerGroup = "Watchdog-Probe", string listen = "127.0.0.1")
{
    await ProbeRead("/proxies/fixture-root", new { now = "fixture-smart", all = new[] { "fixture-smart" } }, token);
    await ProbeRead("/proxies/Watchdog-Probe", new { now = "Other Node", all = new[] { "Test Node", "Other Node" } }, token);
    object settings = listenerGroup == null ? new { mode = "rule" } :
        new { mode = "rule", listeners = new[] { new { port = proxyPort, proxy = listenerGroup, type = "mixed", listen } } };
    await ProbeRead("/configs", settings, token);
}
var pathsType = asm.GetType("ClashSmartWatchdog.Paths", true)!;
var configureRoot = pathsType.GetMethod("ConfigureRoot", BindingFlags.Static | BindingFlags.Public)!;
var fixtureDir = Directory.CreateTempSubdirectory("Watchdog-ProbeBinding-").FullName;
configureRoot.Invoke(null, [fixtureDir]);
var runtimeFile = Path.Combine(fixtureDir, "clash-verge.yaml");
var controllerSetting = $"external-controller: 127.0.0.1:{apiPort}\n";
var runtimeListener = $"listeners:\n  - name: clash-watchdog-probe\n    type: mixed\n    listen: 127.0.0.1\n    port: {proxyPort}\n    proxy: Watchdog-Probe\n";
File.WriteAllText(runtimeFile, controllerSetting + runtimeListener);
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
var apiTask = Task.Run(async () =>
{
    await Preflight(deadline.Token, null);
    var context = await api.GetContextAsync().WaitAsync(deadline.Token);
    if (context.Request.HttpMethod != "PUT" || context.Request.Url?.AbsolutePath != "/proxies/Watchdog-Probe")
        throw new Exception("Speed measurement changed a non-probe group.");
    using var doc = await JsonDocument.ParseAsync(context.Request.InputStream, cancellationToken: deadline.Token);
    if (doc.RootElement.GetProperty("name").GetString() != "Test Node") throw new Exception("Wrong node selected.");
    context.Response.StatusCode = 204; context.Response.Close();
    var confirmation = await api.GetContextAsync().WaitAsync(deadline.Token);
    if (confirmation.Request.HttpMethod != "GET" || confirmation.Request.Url?.AbsolutePath != "/proxies/Watchdog-Probe")
        throw new Exception("Manual measurement did not confirm the selected probe route.");
    await confirmation.Response.OutputStream.WriteAsync("{\"now\":\"Test Node\"}"u8.ToArray(), deadline.Token);
    confirmation.Response.Close();
    var after = await api.GetContextAsync().WaitAsync(deadline.Token);
    if (after.Request.HttpMethod != "GET" || after.Request.Url?.AbsolutePath != "/proxies/Watchdog-Probe")
        throw new Exception("Probe route was not rechecked after transfer.");
    await after.Response.OutputStream.WriteAsync("{\"now\":\"Test Node\"}"u8.ToArray(), deadline.Token);
    after.Response.Close();
});
var proxyTask = Task.Run(async () =>
{
    using var conn = await proxy.AcceptTcpClientAsync(deadline.Token);
    await using var stream = conn.GetStream();
    var header = new byte[8192]; var used = 0;
    while (used < header.Length && !Encoding.ASCII.GetString(header, 0, used).Contains("\r\n\r\n", StringComparison.Ordinal))
    {
        var count = await stream.ReadAsync(header.AsMemory(used), deadline.Token);
        if (count == 0) throw new Exception("Proxy request ended early."); used += count;
    }
    if (!Encoding.ASCII.GetString(header, 0, used).StartsWith("GET http://speed.invalid/", StringComparison.Ordinal))
        throw new Exception("Speed traffic did not use the probe proxy.");
    var response = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 1048576\r\nConnection: close\r\n\r\n");
    await stream.WriteAsync(response, deadline.Token);
    var bytes = new byte[524288];
    await stream.WriteAsync(bytes, deadline.Token); await Task.Delay(100, deadline.Token);
    await stream.WriteAsync(bytes, deadline.Token);
});
var clientType = asm.GetType("ClashSmartWatchdog.MihomoClient", true)!;
using var client = (IDisposable)Activator.CreateInstance(clientType, flags, null, [config], null)!;
var phases = new List<string>();
var readProbe = clientType.GetMethod("MeasureSpeedReadingAsync", flags)!;
var speed = (Task)readProbe.Invoke(client, ["Test Node", deadline.Token, false, true, false, null,
    "fixture-smart", (Action<string>)phases.Add, null])!;
await Task.WhenAll(speed, apiTask, proxyTask);
var result = Field<double>(speed.GetType().GetProperty("Result")!.GetValue(speed)!, "Mbps");
if (!phases.SequenceEqual(new[] { "Проверяю тестовый порт", "Подтверждаю выбор", "Загружаю через .NET", "Проверяю результат" }))
    throw new Exception("Manual speed phases were not reported in order.");
if (!double.IsFinite(result) || result <= 0) throw new Exception("Speed sample missing.");
Console.WriteLine("PASS: manual speed download used only the confirmed probe selector; no production selector changed");
// Drive every speed mode through the same gate. Any extra selector mutation
// either fails the expected GET sequence or times out the test.
using (var guards = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
{
    var token = guards.Token;
    foreach (var mode in new[] { "manual", "background", "calibration" })
    {
        async Task Reject(string group, string expected, Task reads)
        {
            Set("ProbeGroup", group);
            try
            {
                if (mode == "manual")
                    await (Task<double>)clientType.GetMethod("MeasureManualSpeedAsync", flags)!.Invoke(client, ["Test Node", token])!;
                else
                    await (Task<double>)clientType.GetMethod("MeasureSpeedAsync", flags)!.Invoke(client,
                        ["Test Node", token, mode == "background"])!;
                throw new Exception($"{mode} bypassed probe isolation");
            }
            catch (InvalidDataException ex) when (ex.Message.Contains(expected, StringComparison.Ordinal)) { }
            await reads;
            if (proxy.Pending()) throw new Exception($"{mode} opened an unverified port");
        }
        await Reject("fixture-root", "главной группой", Task.CompletedTask);
        await Reject("fixture-other", "основного трафика", Task.CompletedTask);
        await Reject("fixture-smart", "рабочий маршрут",
            ProbeRead("/proxies/fixture-root", new { now = "fixture-smart", all = new[] { "fixture-smart" } }, token));
        await Reject("Watchdog-Probe", "не связан", Preflight(token, "fixture-smart"));
        await Reject("Watchdog-Probe", "отдельный HTTP", Preflight(token, "Watchdog-Probe", "0.0.0.0"));
        File.WriteAllText(runtimeFile, controllerSetting + runtimeListener.Replace("Watchdog-Probe", "fixture-smart"));
        await Reject("Watchdog-Probe", "не связан", Preflight(token, null));
        File.WriteAllText(runtimeFile, $"external-controller: 127.0.0.1:{proxyPort}\n" + runtimeListener);
        await Reject("Watchdog-Probe", "контроллеру", Preflight(token, null));
        File.WriteAllText(runtimeFile, controllerSetting + "listeners: []\n");
        await Reject("Watchdog-Probe", "отсутствует", Preflight(token, null));
    }
}
Console.WriteLine("PASS: manual, background and calibration reject active/root/all-else selectors, wrong port mapping, nonlocal listeners and unrelated YAML before PUT");
using (var changed = new CancellationTokenSource(TimeSpan.FromSeconds(4)))
{
    var read = Preflight(changed.Token);
    try
    {
        await (Task)readProbe.Invoke(client, ["Test Node", changed.Token, false, true, false, null,
            "fixture-smart", null, (Func<bool>)(() => false)])!;
        throw new Exception("Configuration change was ignored");
    }
    catch (InvalidDataException ex) when (ex.Message.Contains("изменились")) { }
    await read;
    if (proxy.Pending()) throw new Exception("Stale measurement started a transfer");
}
File.WriteAllText(runtimeFile, runtimeListener);
File.WriteAllText(Path.Combine(fixtureDir, "config.yaml"), controllerSetting);
using var refusedDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(4));
var wrongSelection = Task.Run(async () =>
{
    await Preflight(refusedDeadline.Token, null);
    var put = await api.GetContextAsync().WaitAsync(refusedDeadline.Token);
    if (put.Request.HttpMethod != "PUT" || put.Request.Url?.AbsolutePath != "/proxies/Watchdog-Probe")
        throw new Exception("Unexpected selector change.");
    put.Response.StatusCode = 204; put.Response.Close();
    var get = await api.GetContextAsync().WaitAsync(refusedDeadline.Token);
    if (get.Request.HttpMethod != "GET" || get.Request.Url?.AbsolutePath != "/proxies/Watchdog-Probe")
        throw new Exception("Wrong selector confirmation.");
    await get.Response.OutputStream.WriteAsync("{\"now\":\"Other Node\"}"u8.ToArray(), refusedDeadline.Token);
    get.Response.Close();
});
try
{
    await (Task<double>)clientType.GetMethod("MeasureManualSpeedAsync", flags)!.Invoke(client, ["Test Node", refusedDeadline.Token])!;
    throw new Exception("Unconfirmed selection produced a sample.");
}
catch (InvalidDataException ex) when (ex.Message.Contains("Mihomo не подтвердил выбор ноды")) { }
await wrongSelection;
if (proxy.Pending()) throw new Exception("Unconfirmed selection downloaded data.");
Console.WriteLine("PASS: unconfirmed probe selector refused to measure a different node");

configureRoot.Invoke(null, [null]);
Directory.Delete(fixtureDir, recursive: true);

const int sampleBytes = 262144;
var transfer = clientType.GetMethod("DownloadSpeedSampleAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
using var handler = new FallbackHandler(sampleBytes);
using var http = new HttpClient(handler);
Task<(double Speed, bool UsedOvh)> Download(bool useFallback, bool preferOvh = false) => (Task<(double, bool)>)transfer.Invoke(null,
    [http, "https://speed.cloudflare.com/__down", sampleBytes, useFallback, preferOvh, TimeSpan.FromSeconds(3), CancellationToken.None])!;
if ((await Download(true)) is not { Speed: > 0, UsedOvh: true } || handler.FallbackCalls != 1)
    throw new Exception("TLS fallback did not measure speed.");
try
{
    await Download(false);
    throw new Exception("Custom endpoint failure was not propagated.");
}
catch (HttpRequestException) when (handler.FallbackCalls == 1) { }
handler.ValidRange = false;
try
{
    await Download(true);
    throw new Exception("An invalid range was counted as speed.");
}
catch (InvalidDataException ex) when (ex.Message.Contains("Cloudflare: ошибка TLS") &&
    ex.Message.Contains("OVH: сервер не подтвердил запрошенный диапазон")) { }
handler.ValidRange = true;
var cloudflareCalls = handler.CloudflareCalls;
if ((await Download(true, preferOvh: true)) is not { Speed: > 0, UsedOvh: true } || handler.CloudflareCalls != cloudflareCalls)
    throw new Exception("A working preferred endpoint did not avoid the failing endpoint.");
Console.WriteLine("PASS: TLS fallback measured a valid range; custom endpoints and invalid ranges were respected");

using var retryHandler = new ReducedSampleHandler();
using var retryHttp = new HttpClient(retryHandler);
var manualDownload = clientType.GetMethod("DownloadManualSpeedSampleAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
const string defaultTemplate = "https://speed.cloudflare.com/__down?bytes={bytes}&r={stamp}";
Task<double> ManualDownload(CancellationToken ct) => (Task<double>)manualDownload.Invoke(null,
    [retryHttp, defaultTemplate, 1048576, TimeSpan.FromSeconds(3), ct])!;
if (await ManualDownload(CancellationToken.None) <= 0 || retryHandler.Attempts != 7)
    throw new Exception("Manual fallback did not recover with a small sample.");
retryHandler.RejectSmall = true;
try
{
    await ManualDownload(CancellationToken.None);
    throw new Exception("All failing endpoints were incorrectly accepted.");
}
catch (InvalidDataException ex) when (ex.Message.Contains("Основной замер:") && ex.Message.Contains("Повторный малый замер:") &&
    ex.Message.Contains("Cloudflare: HTTP 503") && ex.Message.Contains("OVH: HTTP 503") &&
    ex.Message.Contains("Hetzner DE: HTTP 503") && ex.Message.Contains("Hetzner FI: HTTP 503")) { }
using (var stopped = new CancellationTokenSource())
{
    stopped.Cancel();
    var calls = retryHandler.Attempts;
    try { await ManualDownload(stopped.Token); throw new Exception("Cancelled measurement succeeded."); }
    catch (OperationCanceledException) { }
    if (retryHandler.Attempts != calls) throw new Exception("Cancellation started another download.");
}
Console.WriteLine("PASS: smaller manual sample recovered; dual endpoint failure and cancellation stayed truthful");

// Prefer the working Hetzner servers from the diagnostic. Reject any
// invalid Content-Range before attempting the alternative.
using (var alternateHandler = new HetznerFallbackHandler())
using (var alternateHttp = new HttpClient(alternateHandler))
{
    Task<double> Alternate() => (Task<double>)manualDownload.Invoke(null,
        [alternateHttp, defaultTemplate, 1048576, TimeSpan.FromSeconds(8), CancellationToken.None])!;
    if (await Alternate() <= 0 || !alternateHandler.Hosts.SequenceEqual(new[]
        { "fsn1-speed.hetzner.com" }))
        throw new Exception("Hetzner DE was not tried first.");
    alternateHandler.Hosts.Clear();
    alternateHandler.InvalidGermanyRange = true;
    if (await Alternate() <= 0 || !alternateHandler.Hosts.SequenceEqual(new[]
        { "fsn1-speed.hetzner.com", "hel1-speed.hetzner.com" }))
        throw new Exception("Invalid German range was accepted or Finnish fallback was skipped.");
    alternateHandler.Hosts.Clear();
    alternateHandler.RejectFinland = true;
    try
    {
        await Alternate();
        throw new Exception("Invalid or failed endpoints produced a speed result.");
    }
    catch (InvalidDataException ex) when (ex.Message.Contains("Hetzner DE: сервер не подтвердил") &&
        ex.Message.Contains("Hetzner FI: ошибка TLS")) { }
    alternateHandler.Hosts.Clear();
    try
    {
        await (Task<double>)manualDownload.Invoke(null,
            [alternateHttp, "https://custom-speed.test/?bytes={bytes}", 262144, TimeSpan.FromSeconds(3), CancellationToken.None])!;
        throw new Exception("Custom URL unexpectedly succeeded.");
    }
    catch (HttpRequestException) when (alternateHandler.Hosts.SequenceEqual(new[] { "custom-speed.test" })) { }
}
Console.WriteLine("PASS: managed probe prefers verified Hetzner ranges; custom URLs remain isolated");

// Reproduce the reported failure pattern: the old endpoints reject TLS,
// a large Hetzner range stalls, but the small range responds after 1.4s.
// A reduced pass with only a fraction of the remaining budget could miss it.
using (var early = new EarlySmallHetznerHandler())
using (var earlyHttp = new HttpClient(early))
{
    var timer = System.Diagnostics.Stopwatch.StartNew();
    var reading = await (Task<double>)manualDownload.Invoke(null,
        [earlyHttp, defaultTemplate, 1048576, TimeSpan.FromSeconds(8), CancellationToken.None])!;
    if (reading <= 0 || early.Hosts.Count != 2 || early.RequestedRange != "bytes=0-262143" ||
        timer.Elapsed > TimeSpan.FromSeconds(5))
        throw new Exception("Small Hetzner fallback was not attempted early enough.");
    early.Hosts.Clear();
    early.RejectAll = true;
    try
    {
        await (Task<double>)manualDownload.Invoke(null,
            [earlyHttp, defaultTemplate, 1048576, TimeSpan.FromSeconds(8), CancellationToken.None])!;
        throw new Exception("TLS failure became a speed result.");
    }
    catch (InvalidDataException ex) when (ex.Message.Contains("Cloudflare: ошибка TLS") &&
        ex.Message.Contains("Hetzner FI: ошибка TLS")) { }
    if (early.Hosts.Count != 4 || early.Hosts.Distinct().Count() != 4)
        throw new Exception("The same TLS failure was retried with a smaller body.");
}
Console.WriteLine("PASS: delayed 256 KiB Hetzner fallback starts in main budget; no duplicate TLS attempts");

// The same production reader powers all probe modes. A deliberately paced
// body must exclude the header wait and initial warmup bytes.
var detailed = clientType.GetMethod("DownloadSpeedReadingAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
async Task<object> ReadDetailed(HttpClient client, string template, int cap, bool fallback, bool refine)
{
    var pending = (Task)detailed.Invoke(null, [client, template, cap, TimeSpan.FromSeconds(4),
        CancellationToken.None, fallback, "Cloudflare", false, refine, null])!;
    await pending;
    return pending.GetType().GetProperty("Result")!.GetValue(pending)!;
}
T Field<T>(object reading, string name) => (T)reading.GetType().GetProperty(name)!.GetValue(reading)!;
using (var paced = new HttpClient(new PacedBodyHandler()))
{
    var wall = System.Diagnostics.Stopwatch.StartNew();
    var reading = await ReadDetailed(paced, "https://fixture.invalid/?bytes={bytes}", 1048576, false, false);
    var bodySeconds = Field<double>(reading, "BodySeconds");
    var mbps = Field<double>(reading, "Mbps");
    if (!Field<bool>(reading, "Reliable") || Field<long>(reading, "Bytes") != 1048576 ||
        Math.Abs(mbps - (1048576 - 65536) * 8.0 / bodySeconds / 1_000_000.0) > .0001 ||
        wall.Elapsed.TotalSeconds - bodySeconds < .15)
        throw new Exception("Payload timing included connection/header wait or lost warmup accounting.");
}
using (var adaptive = new AdaptiveBodyHandler())
using (var adaptiveHttp = new HttpClient(adaptive))
{
    var reading = await ReadDetailed(adaptiveHttp, defaultTemplate, 4194304, true, true);
    if (adaptive.Requested.Count is < 1 or > 2 || adaptive.Requested[0] != 1048576 ||
        adaptive.Requested.Sum() > 4194304 ||
        (adaptive.Requested.Count == 2 && adaptive.Requested[1] != 3145728))
        throw new Exception("Adaptive sample exceeded its aggregate 4 MiB cap.");
}
using (var partialHandler = new PartialBudgetHandler())
using (var partialHttp = new HttpClient(partialHandler))
{
    var reading = await ReadDetailed(partialHttp, defaultTemplate, 1048576, true, false);
    if (Field<long>(reading, "Bytes") != 262144 || Field<string>(reading, "Endpoint") != "Hetzner DE" ||
        partialHandler.Attempts != 2)
        throw new Exception("A failed partial body did not consume the shared byte budget.");
}
// Exercise the real transport decision with a recording recovery delegate.
// The tested assembly is loaded from the CI distribution, hence reflection.
var readingType = detailed.ReturnType.GenericTypeArguments.Single();
async Task<object> Hybrid(HttpMessageHandler inner, BackupRecorder backup, string preferred = "",
    int cap = 1048576, CancellationToken token = default, bool builtIn = true)
{
    using var h = new HttpClient(inner, disposeHandler: false);
    var recover = typeof(BackupRecorder).GetMethod(nameof(BackupRecorder.Record))!.MakeGenericMethod(readingType)
        .CreateDelegate(detailed.GetParameters().Last().ParameterType, backup);
    var task = (Task)detailed.Invoke(null, [h, builtIn ? defaultTemplate : "https://custom-speed.test/",
        cap, TimeSpan.FromSeconds(3), token, builtIn, preferred, true, true, recover])!;
    await task;
    return task.GetType().GetProperty("Result")!.GetValue(task)!;
}
using (var good = new HetznerFallbackHandler())
{
    var backup = new BackupRecorder();
    var managed = await Hybrid(good, backup, "Hetzner FI (curl SOCKS5)");
    if (backup.Calls != 0 || Field<string>(managed, "Endpoint") != "Hetzner FI" ||
        !good.Hosts.SequenceEqual(new[] { "hel1-speed.hetzner.com" }))
        throw new Exception("A working managed transfer started curl or lost the preferred server.");
    try { await Hybrid(good, backup, builtIn: false); throw new Exception("Custom URL leaked to curl."); }
    catch (HttpRequestException) when (backup.Calls == 0) { }
}
using (var stuck = new StalledSpeedHandler())
{
    var backup = new BackupRecorder();
    var recovered = await Hybrid(stuck, backup);
    if (backup.Calls != 1 || backup.Bytes != 1048576 || backup.Left.TotalSeconds is <= 0 or >= 2 ||
        Field<string>(recovered, "Endpoint") != "Hetzner DE (curl HTTP)" || stuck.Attempts < 2)
        throw new Exception("Recovery did not share the existing clock or switched estimators.");
    using var stop = new CancellationTokenSource(100);
    try { await Hybrid(stuck, backup, token: stop.Token); throw new Exception("Cancelled probe recovered."); }
    catch (OperationCanceledException) when (stop.IsCancellationRequested && backup.Calls == 1) { }
}
using (var brokenPartial = new BrokenManagedHandler(786432))
{
    var backup = new BackupRecorder();
    await Hybrid(brokenPartial, backup);
    if (backup.Calls != 1 || backup.Bytes != 262144)
        throw new Exception("Partial .NET traffic was charged again to curl.");
}
using (var exhausted = new BrokenManagedHandler(786433))
{
    var backup = new BackupRecorder();
    try { await Hybrid(exhausted, backup); throw new Exception("Insufficient bytes were rounded up."); }
    catch (InvalidDataException) when (backup.Calls == 0) { }
}
using (var wrongRange = new BrokenManagedHandler(0))
{
    var backup = new BackupRecorder();
    await Hybrid(wrongRange, backup);
    if (backup.Bytes != 1048576 || backup.Calls != 1)
        throw new Exception("Malformed range or unexpected response status ranked.");
}
using (var reduced = new ReducedSampleHandler())
{
    var backup = new BackupRecorder { Unavailable = true };
    var recovered = await Hybrid(reduced, backup);
    if (backup.Calls != 1 || Field<long>(recovered, "Bytes") != 262144 ||
        Field<string>(recovered, "Endpoint") != "Cloudflare")
        throw new Exception("Missing curl prevented the smaller managed retry.");
}
Console.WriteLine("PASS: honest .NET headers, zero recovery calls on success, shared timeout and partial byte cap, cancellation, strict ranges and unavailable curl");

// Deterministic threshold checks are independent of runner scheduling and
// ensure a configured 1 MiB cap does not exclude normal 200–300 Mbps nodes.
var transferType = asm.GetType("ClashSmartWatchdog.SpeedProbeTransfer", true)!;
var usable = transferType.GetMethod("IsRankingSample", BindingFlags.Static | BindingFlags.NonPublic)!;
bool CanRank(long bytes, double seconds) => (bool)usable.Invoke(null, [bytes, seconds])!;
foreach (var mbps in new[] { 100.0, 200.0, 300.0 })
    if (!CanRank(983040, 983040 * 8.0 / (mbps * 1_000_000.0)))
        throw new Exception($"Full 1 MiB sample incorrectly excluded {mbps} Mbps.");
if (CanRank(983040, .001) || CanRank(196608, .02) || !CanRank(196608, .05))
    throw new Exception("Confidence guard accepted a buffered/tiny sample or rejected a paced one.");
Console.WriteLine("PASS: body timing, adaptive cap, interrupted-body accounting and 1 MiB high-speed confidence");

// Even when the caller supplies a much larger timeout, all primary and
// fallback requests together must stop within the original eight-second cap.
using var stalledHandler = new StalledSpeedHandler();
using var stalledHttp = new HttpClient(stalledHandler);
var duration = System.Diagnostics.Stopwatch.StartNew();
try
{
    await (Task<double>)manualDownload.Invoke(null,
        [stalledHttp, defaultTemplate, 1048576, TimeSpan.FromSeconds(120), CancellationToken.None])!;
    throw new Exception("Stalled download produced a speed result.");
}
catch (InvalidDataException ex) when (ex.Message.Contains("Истекло время проверки скорости")) { }
if (duration.Elapsed < TimeSpan.FromSeconds(6.5) || duration.Elapsed > TimeSpan.FromSeconds(9.5) ||
    stalledHandler.Attempts < 3)
    throw new Exception($"Manual speed deadline or fallback regressed: {duration.Elapsed}, attempts={stalledHandler.Attempts}");
Console.WriteLine($"PASS: primary and reduced samples share a single eight-second deadline ({duration.Elapsed.TotalSeconds:F2}s, {stalledHandler.Attempts} attempts)");

// A slow selector must consume the same overall budget, never start a late
// transfer. Use the supported three-second lower configuration to keep CI fast.
Set("SpeedTestTimeoutSec", 3);
using var slowSelectorDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(6));
var slowSelector = Task.Run(async () =>
{
    await Preflight(slowSelectorDeadline.Token);
    var ctx = await api.GetContextAsync().WaitAsync(slowSelectorDeadline.Token);
    if (ctx.Request.HttpMethod != "PUT" || ctx.Request.Url?.AbsolutePath != "/proxies/Watchdog-Probe")
        throw new Exception("Unexpected API request during slow selector test.");
    await Task.Delay(4000, slowSelectorDeadline.Token);
    ctx.Response.Close();
});
duration.Restart();
try
{
    await (Task<double>)clientType.GetMethod("MeasureManualSpeedAsync", flags)!.Invoke(client,
        ["Test Node", slowSelectorDeadline.Token])!;
    throw new Exception("Slow selector was not cancelled.");
}
catch (InvalidDataException ex) when (ex.Message.Contains("Истекло время проверки скорости")) { }
if (duration.Elapsed > TimeSpan.FromSeconds(4.5) || proxy.Pending())
    throw new Exception("Slow selector extended the manual measurement budget.");
await slowSelector;
Set("SpeedTestTimeoutSec", 20);
Console.WriteLine("PASS: selector confirmation shares the same configured manual deadline");

var providers = clientType.GetMethod("CheckUpdatedProvidersAsync", flags)!;
using var providerDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(17));
var firstTwo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var aThirdStartedEarly = false;
var providerServer = Task.Run(async () =>
{
    var slow = api.GetContextAsync().WaitAsync(providerDeadline.Token);
    var second = api.GetContextAsync().WaitAsync(providerDeadline.Token);
    var initial = await Task.WhenAll(slow, second);
    if (initial.Any(context => !context.Request.Url!.AbsolutePath.EndsWith("/healthcheck")))
        throw new Exception("Wrong provider request.");
    var third = api.GetContextAsync().WaitAsync(providerDeadline.Token);
    await Task.Delay(100, providerDeadline.Token);
    aThirdStartedEarly = third.IsCompleted;
    var failed = initial.Single(context => context.Request.Url!.AbsolutePath.Contains("/error/"));
    failed.Response.StatusCode = 503;
    failed.Response.Close();
    var last = await third;
    last.Response.StatusCode = 204;
    last.Response.Close();
    firstTwo.SetResult();
    await Task.Delay(TimeSpan.FromSeconds(11), providerDeadline.Token);
    var good = initial.Single(context => context.Request.Url!.AbsolutePath.Contains("/slow/"));
    good.Response.StatusCode = 204;
    good.Response.Close();
});
var providersResult = (Task<string?[]>)providers.Invoke(client,
    [new[] { "slow", "error", "last" }, providerDeadline.Token])!;
await firstTwo.Task.WaitAsync(providerDeadline.Token);
var checks = await providersResult;
await providerServer;
if (aThirdStartedEarly || checks[0] != null || checks[1]?.Contains("503") != true || checks[2] != null)
    throw new Exception("Provider checks exceeded concurrency or lost a slow success or a partial failure.");
Console.WriteLine("PASS: provider health checks allowed a slow response, continued after an error, and used at most two concurrent requests");

Set("LatencyTimeoutMs", 100);
using var latencyDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
var latencyServer = Task.Run(async () =>
{
    var requests = new List<Task>();
    for (int i = 0; i < 7; i++)
    {
        var context = await api.GetContextAsync().WaitAsync(latencyDeadline.Token);
        requests.Add(Reply(context));
    }
    await Task.WhenAll(requests);

    async Task Reply(HttpListenerContext context)
    {
        using var response = context.Response;
        var path = context.Request.Url!.AbsolutePath;
        if (path == "/proxies/timeout/delay")
        {
            await Task.Delay(3300, latencyDeadline.Token);
            return;
        }
        var (status, json) = path switch
        {
            "/proxies/live/delay" => (200, """{"delay":31}"""),
            "/proxies/broken/delay" => (200, """{"delay":"oops"}"""),
            "/proxies/dead/delay" => (504, "{}"),
            "/proxies/remote/delay" => (404, "{}"),
            "/providers/proxies" => (200, """{"providers":{"fixture":{"proxies":[{"name":"remote"}]}}}"""),
            "/providers/proxies/fixture/remote/healthcheck" => (200, """{"delay":51}"""),
            _ => throw new InvalidOperationException(path)
        };
        response.StatusCode = status;
        var body = Encoding.UTF8.GetBytes(json);
        await response.OutputStream.WriteAsync(body, latencyDeadline.Token);
    }
});
var latency = (Task<(int?[] Delays, Exception? Error)>)clientType.GetMethod("ProbeNodeDelaysAsync", flags)!
    .Invoke(client, [new[] { "live", "broken", "dead", "remote", "timeout" }, latencyDeadline.Token])!;
var partial = await latency;
await latencyServer;
if (partial.Error == null || !partial.Delays.SequenceEqual(new int?[] { 31, null, 0, 51, null }))
    throw new Exception("An inconclusive request discarded good samples or marked an untested node unavailable.");
Console.WriteLine("PASS: partial proxy and provider latency samples survive malformed responses and a client timeout");

var sourcePorts = new ConcurrentDictionary<int, byte>();
using var routeDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(6));
var configReply = Task.Run(async () =>
{
    var ctx = await api.GetContextAsync().WaitAsync(routeDeadline.Token);
    if (ctx.Request.Url?.AbsolutePath != "/configs") throw new InvalidOperationException("Wrong config endpoint.");
    using var response = ctx.Response;
    await response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes($"{{\"mixed-port\":{proxyPort}}}"), routeDeadline.Token);
});
var endpointType = asm.GetType("ClashSmartWatchdog.DnsEndpointDiagnostics", true)!;
var openProbe = endpointType.GetMethod("OpenProbeClientAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
using var routeClient = await (Task<HttpClient>)openProbe.Invoke(null, [client, routeDeadline.Token, sourcePorts])!;
await configReply;
var check = routeClient.GetAsync("http://route-test.invalid/", routeDeadline.Token);
using (var connection = await proxy.AcceptTcpClientAsync(routeDeadline.Token))
{
    var remote = ((IPEndPoint)connection.Client.RemoteEndPoint!).Port;
    await using var stream = connection.GetStream();
    using var reader = new StreamReader(stream, leaveOpen: true);
    if (await reader.ReadLineAsync(routeDeadline.Token) != "GET http://route-test.invalid/ HTTP/1.1")
        throw new InvalidOperationException("Probe bypassed the expected proxy.");
    while (!string.IsNullOrEmpty(await reader.ReadLineAsync(routeDeadline.Token))) { }
    await stream.WriteAsync("HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n"u8.ToArray(), routeDeadline.Token);
    using var reply = await check;
    if (!sourcePorts.ContainsKey(remote) || reply.StatusCode != HttpStatusCode.NoContent)
        throw new InvalidOperationException("Probe connection could not be identified by its local TCP port.");
}
Console.WriteLine("PASS: service diagnostic tracks the actual local proxy connection");

// Exercise all Smart profiles through the actual engine and isolated local API.
var curlSelfTest = asm.GetType("ClashSmartWatchdog.CurlSpeedProbe", true)!
    .GetMethod("RunSelfTestAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
await (Task)curlSelfTest.Invoke(null, null)!;
await SmartProfileScenarios.RunAsync(asm);

sealed class FallbackHandler(int bytes) : HttpMessageHandler
{
    public int FallbackCalls { get; private set; }
    public int CloudflareCalls { get; private set; }
    public bool ValidRange { get; set; } = true;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri?.Host == "speed.cloudflare.com")
        {
            CloudflareCalls++;
            throw new HttpRequestException(HttpRequestError.SecureConnectionError, "Synthetic TLS failure");
        }
        if (request.RequestUri?.Host is "fsn1-speed.hetzner.com" or "hel1-speed.hetzner.com")
            throw new HttpRequestException(HttpRequestError.SecureConnectionError, "Synthetic alternate TLS failure");
        if (request.RequestUri?.Host != "lil1-rbx.speedtest.network.ovh.net" ||
            request.Headers.Range?.ToString() != $"bytes=0-{bytes - 1}")
            throw new InvalidOperationException("Wrong fallback endpoint or range.");
        FallbackCalls++;
        await Task.Delay(100, cancellationToken);
        var content = new ByteArrayContent(new byte[bytes]);
        content.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(0, ValidRange ? bytes - 1 : bytes - 2, 104857600);
        return new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = content };
    }
}

sealed class ReducedSampleHandler : HttpMessageHandler
{
    public int Attempts { get; private set; }
    public bool RejectSmall { get; set; }
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Attempts++;
        bool small = request.RequestUri?.Host == "speed.cloudflare.com" &&
            request.RequestUri.Query.Contains("bytes=262144", StringComparison.Ordinal);
        var response = new HttpResponseMessage(small && !RejectSmall ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable);
        if (small && !RejectSmall) response.Content = new ByteArrayContent(new byte[262144]);
        return Task.FromResult(response);
    }
}

sealed class EarlySmallHetznerHandler : HttpMessageHandler
{
    public List<string> Hosts { get; } = new();
    public string? RequestedRange { get; private set; }
    public bool RejectAll { get; set; }
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var host = request.RequestUri!.Host;
        Hosts.Add(host);
        if (RejectAll || host is "speed.cloudflare.com" or "lil1-rbx.speedtest.network.ovh.net")
            throw new HttpRequestException(HttpRequestError.SecureConnectionError, "Synthetic TLS failure");
        RequestedRange = request.Headers.Range?.ToString();
        if (host != "hel1-speed.hetzner.com" || RequestedRange != "bytes=0-262143")
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            throw new InvalidOperationException("Large fixture unexpectedly completed.");
        }
        await Task.Delay(1400, ct);
        var content = new ByteArrayContent(new byte[262144]);
        content.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(0, 262143, 104857600);
        return new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = content };
    }
}

sealed class StalledSpeedHandler : HttpMessageHandler
{
    public int Attempts { get; private set; }
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Attempts++;
        await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        throw new InvalidOperationException("Stalled fixture unexpectedly completed.");
    }
}

sealed class HetznerFallbackHandler : HttpMessageHandler
{
    public List<string> Hosts { get; } = new();
    public bool InvalidGermanyRange { get; set; }
    public bool RejectFinland { get; set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var host = request.RequestUri!.Host;
        Hosts.Add(host);
        if (host == "custom-speed.test")
        {
            if (request.Headers.UserAgent.Count != 0 || request.Headers.Accept.Count != 0)
                throw new Exception("Custom URL received built-in headers.");
        }
        else if (!request.Headers.UserAgent.ToString().StartsWith("ClashSmartWatchdog/", StringComparison.Ordinal) ||
                 request.Headers.Accept.ToString() != "*/*" || request.Headers.AcceptEncoding.ToString() != "identity")
            throw new Exception("Built-in endpoint lost its honest product ID, Accept or identity encoding.");
        if (host is not ("fsn1-speed.hetzner.com" or "hel1-speed.hetzner.com") ||
            (host == "hel1-speed.hetzner.com" && RejectFinland))
            throw new HttpRequestException(HttpRequestError.SecureConnectionError, "Synthetic TLS failure");
        var range = request.Headers.Range?.Ranges.Single() ?? throw new Exception("Missing range");
        if (request.RequestUri.Scheme != "https" || request.RequestUri.AbsolutePath != "/100MB.bin" ||
            range.From != 0 || range.To is not long last || last is not (1048575 or 262143))
            throw new Exception("Unexpected Hetzner sample request");
        int bytes = checked((int)(last + 1));
        var content = new ByteArrayContent(new byte[bytes]);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        content.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(0,
            host == "fsn1-speed.hetzner.com" && InvalidGermanyRange ? last - 1 : last, 104857600);
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = content });
    }
}

sealed class PacedBodyHandler : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        await Task.Delay(240, ct);
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new PacedStream(new byte[1048576]))
        };
    }

    private sealed class PacedStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (Position >= 65536) await Task.Delay(12, ct);
            return await base.ReadAsync(buffer, ct);
        }
    }
}

sealed class AdaptiveBodyHandler : HttpMessageHandler
{
    public List<int> Requested { get; } = new();
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (request.RequestUri?.Host != "speed.cloudflare.com") throw new Exception("Refinement changed endpoint.");
        var value = request.RequestUri.Query.Split('&')[0].Split('=')[1];
        int bytes = int.Parse(value);
        Requested.Add(bytes);
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[bytes]) });
    }
}

sealed class PartialBudgetHandler : HttpMessageHandler
{
    public int Attempts { get; private set; }
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Attempts++;
        if (request.RequestUri?.Host == "speed.cloudflare.com")
        {
            var partial = new ByteArrayContent(new byte[786432]);
            partial.Headers.ContentLength = 1048576;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = partial });
        }
        if (request.RequestUri?.Host != "fsn1-speed.hetzner.com" ||
            request.Headers.Range?.ToString() != "bytes=0-262143")
            throw new Exception("Retry did not subtract the already consumed body bytes.");
        var content = new ByteArrayContent(new byte[262144]);
        content.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(0, 262143, 104857600);
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = content });
    }
}

sealed class BackupRecorder
{
    public int Calls, Bytes;
    public TimeSpan Left;
    public bool Unavailable;
    public Task<T> Record<T>(int bytes, TimeSpan left, CancellationToken ct) where T : struct
    {
        ct.ThrowIfCancellationRequested();
        Calls++;
        Bytes = bytes;
        Left = left;
        return Task.FromResult(Unavailable ? default(T) : (T)Activator.CreateInstance(typeof(T),
            42.0, "Hetzner DE (curl HTTP)", true, (long)bytes, .2)!);
    }
}

sealed class BrokenManagedHandler(int partial) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (request.RequestUri!.Host == "fsn1-speed.hetzner.com" && partial != 0)
        {
            var broken = new ByteArrayContent(new byte[partial]);
            broken.Headers.ContentLength = 1048576;
            broken.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(0, 1048575, 104857600);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = broken });
        }
        var length = (int)(request.Headers.Range?.Ranges.Single().To + 1 ?? 1048576);
        var content = new ByteArrayContent(new byte[length]);
        // Even a full body is invalid with a wrong unit, unknown range length,
        // or a 206 in response to a non-range request.
        if (request.Headers.Range != null)
            content.Headers.ContentRange = request.RequestUri.Host == "hel1-speed.hetzner.com"
                ? new System.Net.Http.Headers.ContentRangeHeaderValue(0, length - 1)
                : new System.Net.Http.Headers.ContentRangeHeaderValue(0, length - 1, 104857600) { Unit = "items" };
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = content });
    }
}
