using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using YamlDotNet.RepresentationModel;

namespace ClashSmartWatchdog;

internal sealed record RulesApplyPlan(VergeRulesProfile Profile, string OverlayText, string RuntimeText, List<string> EffectiveRules,
    string? OverlayPath = null, string? OriginalOverlayHash = null, string[]? DnsChanges = null, bool UsesProfileMerge = false, bool CreatesDnsPolicies = false,
    string? DnsProvider = null);
internal sealed record RulesApplyResult(string BackupDirectory, int EffectiveRules, string? DnsVerification = null);

// Keep any user rule text out of exception messages and application logs.
internal sealed class RulesRestoreConflictException(string changes, byte[] current) :
    IOException("После последнего применения файл правил изменился. Откат остановлен.")
{
    internal string Changes { get; } = changes;
    internal byte[] Current { get; } = current;
}

// Short-lived and deliberately kept out of the profile, logs and backup receipts.
internal sealed record DnsTestStamp(string Provider, string Context, DateTime CheckedUtc)
{
    internal bool IsFreshFor(string provider, DateTime nowUtc) => Provider == provider && Context.Length != 0 &&
        nowUtc >= CheckedUtc && nowUtc - CheckedUtc < TimeSpan.FromMinutes(5);

    internal bool IsCurrent(string provider, string context, DateTime nowUtc) =>
        IsFreshFor(provider, nowUtc) && Context == context;
}

internal sealed class RulesService : IDisposable
{
    private readonly HttpClient _http;
    private readonly WatchdogEngine _engine;
    private readonly string _apiBase, _secret;
    private readonly string _directory;
    private readonly string _backupRoot;
    private readonly bool _dnsMode;
    private readonly SemaphoreSlim _apply = new(1, 1);
    private readonly Func<string, CancellationToken, Task>? _reloadOverride;
    private readonly Func<CancellationToken, Task<bool?>>? _googleProbeOverride;
    private string JournalPath => Path.Combine(_backupRoot, "pending.json");
    internal bool HasPending => File.Exists(JournalPath);
    internal static bool HasPendingDns => File.Exists(Path.Combine(Paths.Root, "backups", "dns", "pending.json"));
    internal static bool HasLastDns => File.Exists(Path.Combine(Paths.Root, "backups", "dns", "last-success.json"));

    internal RulesService(WatchdogEngine engine, AppConfig config, string? directory = null, Func<string, CancellationToken, Task>? reloadOverride = null, bool dnsMode = false, Func<CancellationToken, Task<bool?>>? googleProbeOverride = null)
    {
        _engine = engine;
        _apiBase = config.ApiBase.TrimEnd('/'); _secret = config.Secret;
        _reloadOverride = reloadOverride; _googleProbeOverride = googleProbeOverride;
        _directory = directory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "io.github.clash-verge-rev.clash-verge-rev");
        _dnsMode = dnsMode;
        _backupRoot = Path.Combine(Paths.Root, "backups", dnsMode ? "dns" : "rules");
        var uri = new Uri(config.ApiBase.TrimEnd('/') + "/");
        if (!uri.IsLoopback || uri.Scheme is not ("http" or "https")) throw new InvalidOperationException("Редактор правил работает только с локальным Mihomo.");
        _http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
        { BaseAddress = uri, Timeout = TimeSpan.FromSeconds(15) };
        if (!string.IsNullOrEmpty(config.Secret)) _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", config.Secret);
    }

    internal bool IsProfileFile(string path) => Path.GetFullPath(path).StartsWith(
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(_directory)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    internal bool Matches(AppConfig config) => _apiBase == config.ApiBase.TrimEnd('/') && _secret == config.Secret;

    internal Task<VergeRulesProfile> LoadAsync(CancellationToken cancellationToken) =>
        Task.Run(() => new VergeRulesProfile(_directory), cancellationToken);

    // Refresh volatile Verge metadata while retaining the draft only when its
    // actual rules file and active profile have not changed externally.
    internal static RulesApplyPlan PlanForCurrentProfile(VergeRulesProfile original, RulesDocument edited)
    {
        var current = new VergeRulesProfile(original.DirectoryPath);
        if (!string.Equals(original.ProfileUid, current.ProfileUid, StringComparison.Ordinal) ||
            !string.Equals(original.RulesPath, current.RulesPath, StringComparison.OrdinalIgnoreCase) ||
            original.Fingerprints[original.RulesPath] != current.Fingerprints[current.RulesPath])
            throw new IOException("Файл правил или активный профиль изменился в Clash Verge. Черновик сохранён в редакторе: экспортируй его через «Файл», затем перечитай профиль.");
        return Plan(current, edited);
    }

    internal static RulesApplyPlan Plan(VergeRulesProfile profile, RulesDocument edited)
    {
        profile.AssertUnchanged();
        profile.AssertBaseline();
        if (edited.Rules.Count > RulesDocument.MaximumRules) throw new InvalidDataException("Допустимо не более 20 000 пользовательских правил.");
        foreach (var rule in edited.Rules)
            if (rule.Validate(profile.Targets) is string error) throw new InvalidDataException(error + " (" + rule.Type + ")");
        var rules = profile.CompileRules(edited);
        return new RulesApplyPlan(profile, profile.PreserveBom(profile.RulesPath, edited.Serialize()),
            profile.PreserveBom(profile.RuntimePath, new YamlTextDocument(profile.RuntimeText).ReplaceSequence("rules", rules)), rules);
    }

    private static string DnsOverlayPath(VergeRulesProfile profile, out bool usesMerge)
    {
        var verge = new YamlTextDocument(File.ReadAllText(Path.Combine(profile.DirectoryPath, "verge.yaml"))).ToJson();
        var setting = verge["profile_dns_settings"]?[profile.ProfileUid];
        var enabled = setting is null ? verge["enable_dns_settings"] : setting["enabled"];
        usesMerge = enabled?.ToJsonString() switch
        {
            "true" => false,
            "false" => true,
            null when setting is null => true,
            _ => throw new InvalidDataException("Не удалось определить источник настроек DNS в Clash Verge.")
        };
        if (usesMerge) return profile.PrivateMergePath();
        var globalPath = Path.Combine(profile.DirectoryPath, "dns_config.yaml");
        // CVR 2.5.8 ignores an empty nameserver-policy even when DNS Override
        // is enabled. In this case a private Merge is the preferred owner;
        // modifying the global file would affect other subscriptions.
        if (File.Exists(globalPath))
        {
            var global = new YamlTextDocument(File.ReadAllText(globalPath)).ToJson();
            if (global["dns"] is not null and not JsonObject)
                throw new InvalidDataException("Неверный формат общего DNS-переопределения.");
            var globalDns = global["dns"] as JsonObject ?? global;
            if ((Policy(globalDns, "Общее DNS-переопределение")?.Count ?? 0) > 0) return globalPath;
        }
        string? mergePath = null;
        try { mergePath = profile.PrivateMergePath(); }
        catch (InvalidDataException) { /* A shared or missing Merge must not be changed. */ }
        if (mergePath is not null)
        {
            usesMerge = true;
            return mergePath;
        }
        return globalPath;
    }

    // A missing/null map and an empty map have the same meaning for CVR 2.5.8.
    // Do not mistake a malformed scalar/list for an empty policy.
    private static JsonObject? Policy(JsonObject? dns, string location)
    {
        if (dns?["nameserver-policy"] is not JsonNode node) return null;
        return node as JsonObject ?? throw new InvalidDataException($"{location}: неверный формат nameserver-policy. Файлы не изменены.");
    }

    private static string[] DnsValues(JsonNode? value)
    {
        static string Server(JsonNode? node) =>
            node is JsonValue scalar && scalar.TryGetValue<string>(out var url) && !string.IsNullOrWhiteSpace(url)
                ? url : throw new InvalidDataException("Проверьте адрес сервера в правилах DNS. Файлы не изменены.");
        var values = value is JsonArray list ? list.Select(Server).ToArray() : new[] { Server(value) };
        if (values.Length == 0) throw new InvalidDataException("Пустой список DNS-серверов. Файлы не изменены.");
        return values;
    }

    // New policies must never introduce shared Google endpoints. Existing rules
    // remain opt-in, are shown individually and only known template keys change.
    private static readonly string[] NewGeminiPolicyKeys =
        ["+.gemini.google.com", "+.gemini.google", "+.aistudio.google.com", "+.generativelanguage.googleapis.com"];

    // Replace only the policy node if it exists. For a missing key, add the
    // policy in the DNS section and verify the whole YAML semantically. Never
    // replace DNS settings with a bundled template.
    private static string CreateDnsPolicies(YamlTextDocument doc, JsonObject expected, string[] keys, string url)
    {
        if (expected["dns"] is not JsonObject dns)
        {
            if (expected["dns"] is not null) throw new InvalidDataException("Неверный формат раздела DNS.");
            expected["dns"] = dns = new JsonObject();
        }
        var policies = new JsonObject();
        foreach (var key in keys) policies[key] = new JsonArray(JsonValue.Create(url));
        dns["nameserver-policy"] = policies;
        var text = doc.Text;
        if (YamlTextDocument.Get(doc.Root, "dns") is YamlMappingNode dnsNode)
        {
            var policyKey = dnsNode.Children.Keys.OfType<YamlScalarNode>().FirstOrDefault(key => key.Value == "nameserver-policy");
            // YamlDotNet mapping marks describe the opening event, not always the
            // complete empty flow map. Match the simple empty value from its
            // actual key position so that inline comments and whitespace survive.
            if (policyKey is not null)
            {
                var start = checked((int)policyKey.Start.Index);
                var empty = System.Text.RegularExpressions.Regex.Match(text[start..],
                    @"\A(?:nameserver-policy|'nameserver-policy'|""nameserver-policy"")[ \t]*:[ \t]*(?<value>\{[ \t]*\}|null|~)(?=[ \t]*(?:#|[,}]|\r?\n|\z))");
                if (empty.Success)
                {
                    var value = empty.Groups["value"];
                    text = text[..(start + value.Index)] + policies.ToJsonString() + text[(start + value.Index + value.Length)..];
                }
                else text = doc.ReplaceValue("dns", dns.ToJsonString(JsonOptions.Pretty));
            }
            else if (dnsNode.Style == YamlDotNet.Core.Events.MappingStyle.Block && dnsNode.Children.Keys.OfType<YamlScalarNode>().OrderBy(key => key.Start.Index).FirstOrDefault() is YamlScalarNode first)
            {
                var start = checked((int)first.Start.Index);
                var lineStart = start == 0 ? 0 : text.LastIndexOf('\n', start - 1) + 1;
                var indent = text[lineStart..start];
                if (indent.Length > 0 && indent.All(c => c == ' '))
                {
                    var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
                    text = text[..lineStart] + indent + "nameserver-policy: " + policies.ToJsonString() + newline + text[lineStart..];
                }
                else text = doc.ReplaceValue("dns", dns.ToJsonString(JsonOptions.Pretty));
            }
            else text = doc.ReplaceValue("dns", dns.ToJsonString(JsonOptions.Pretty));
        }
        else text = doc.ReplaceValue("dns", dns.ToJsonString(JsonOptions.Pretty));
        if (!JsonNode.DeepEquals(new YamlTextDocument(text).ToJson(), expected))
            throw new InvalidDataException("Не удалось создать правила DNS без изменения других настроек. Файлы не изменены.");
        return text;
    }

    // Keep comments, flow/block style and unrelated values intact. Refuse aliases
    // and other ambiguous replacements if the re-parsed document differs.
    private static string ReplaceDnsServers(YamlTextDocument doc, JsonObject expected, IReadOnlyDictionary<string, string> changes)
    {
        var dns = (YamlMappingNode)YamlTextDocument.Get(doc.Root, "dns")!;
        var policies = (YamlMappingNode)YamlTextDocument.Get(dns, "nameserver-policy")!;
        var ranges = new List<(int Start, int Length, string Value)>();
        foreach (var (key, url) in changes)
        {
            var node = YamlTextDocument.Get(policies, key);
            if (node is YamlSequenceNode { Children.Count: > 0 } list && list.Children.All(item => item is YamlScalarNode))
            {
                ranges.Add((checked((int)list.Children[0].Start.Index), checked((int)(list.Children[^1].End.Index - list.Children[0].Start.Index)), url));
                expected["dns"]!["nameserver-policy"]![key] = new JsonArray(JsonValue.Create(url));
            }
            else if (node is YamlScalarNode scalar)
            {
                ranges.Add((checked((int)scalar.Start.Index), checked((int)(scalar.End.Index - scalar.Start.Index)), url));
                expected["dns"]!["nameserver-policy"]![key] = url;
            }
            else throw new InvalidDataException("Неизвестный формат DNS-правила. Файлы не изменены.");
        }
        var text = new StringBuilder(doc.Text);
        foreach (var (start, length, url) in ranges.OrderByDescending(r => r.Start))
            text.Remove(start, length).Insert(start, JsonSerializer.Serialize(url));
        var result = text.ToString();
        if (!JsonNode.DeepEquals(new YamlTextDocument(result).ToJson(), expected))
            throw new InvalidDataException("Нельзя заменить DNS без изменения других настроек. Файлы не изменены.");
        return result;
    }

    private static string PreserveResolverRoute(string providerUrl, string[] previous, IReadOnlySet<string> targets)
    {
        var suffixes = previous.Select(server => server.Contains('#') ? server.Split('#', 2)[1] : "").Distinct(StringComparer.Ordinal).ToArray();
        if (suffixes.Length != 1)
            throw new InvalidDataException("У DNS-правила разные маршруты резолверов. Выберите сервер вручную в Clash Verge; файлы не изменены.");
        var route = suffixes[0];
        if (route.Length == 0) return providerUrl;
        // Never silently remove or transfer arbitrary provider-specific flags.
        if (providerUrl == "system" || route.Contains('&') || route.Contains('=') ||
            (route != "RULES" && !targets.Contains(route)))
            throw new InvalidDataException("У DNS-правила задан особый маршрут или параметры. Измените его вручную в Clash Verge; файлы не изменены.");
        return providerUrl + "#" + route;
    }

    internal static RulesApplyPlan PlanDns(VergeRulesProfile profile, string providerUrl, string templatePath)
    {
        if (!DnsEndpointDiagnostics.SelectableProviders.Any(p => p.Url == providerUrl))
            throw new InvalidOperationException("Неизвестный DNS-провайдер.");
        profile.AssertUnchanged();
        var path = DnsOverlayPath(profile, out var usesMerge);
        var originalBytes = File.ReadAllBytes(path);
        var original = Encoding.UTF8.GetString(originalBytes).TrimStart('\uFEFF');
        var doc = new YamlTextDocument(original);
        var overlayRoot = doc.ToJson();
        if (!usesMerge && overlayRoot["dns"] is not JsonObject)
            throw new InvalidDataException("Общее DNS-переопределение использует старый формат. Откройте и сохраните его в Clash Verge; файлы не изменены.");
        if (overlayRoot["dns"] is not null and not JsonObject)
            throw new InvalidDataException("В источнике DNS не является словарём. Файлы не изменены.");
        var policy = Policy(overlayRoot["dns"] as JsonObject, "Источник DNS");
        var runtimeDoc = new YamlTextDocument(profile.RuntimeText);
        var runtimeRoot = runtimeDoc.ToJson();
        var runtimeDns = runtimeRoot["dns"] as JsonObject ?? throw new InvalidDataException("В активной конфигурации нет раздела dns. Включите DNS в Clash Verge.");
        if (runtimeDns["enable"]?.ToJsonString() != "true")
            throw new InvalidOperationException("DNS в Mihomo выключен. Включите его в Clash Verge и повторите попытку.");
        var livePolicy = Policy(runtimeDns, "Активный DNS");
        var template = new YamlTextDocument(File.ReadAllText(templatePath)).ToJson()["dns"]?["nameserver-policy"] as JsonObject
            ?? throw new InvalidDataException("Шаблон DNS-политик отсутствует.");
        string[] changes;
        string overlay, runtime;
        var creates = (policy?.Count ?? 0) == 0 && (livePolicy?.Count ?? 0) == 0;
        if (creates)
        {
            // CVR ignores empty override maps. Both sources must be empty; we
            // never copy an inherited subscription map into a global override.
            changes = providerUrl == "system" ? [] : NewGeminiPolicyKeys.Where(template.ContainsKey).ToArray();
            if (providerUrl != "system" && !changes.Contains("+.gemini.google.com", StringComparer.Ordinal))
                throw new InvalidDataException("В комплекте нет безопасного шаблона Gemini. Файлы не изменены.");
            overlay = changes.Length == 0 ? original : CreateDnsPolicies(doc, overlayRoot, changes, providerUrl);
            runtime = changes.Length == 0 ? profile.RuntimeText : CreateDnsPolicies(runtimeDoc, runtimeRoot, changes, providerUrl);
        }
        else
        {
            if (policy is null || livePolicy is null || policy.Count == 0 || livePolicy.Count == 0)
                throw new IOException("DNS-политики источника и активного профиля отличаются (пустые или наследуемые). Повторно активируйте профиль в Clash Verge; чужие правила не перезаписаны.");
            // CVR replaces the whole nonempty global map. For a private Merge,
            // reject unknown origin/overrides instead of overwriting inherited entries.
            if (!usesMerge && (policy.Count != livePolicy.Count || policy.Any(pair =>
                    !livePolicy.ContainsKey(pair.Key) || !DnsValues(pair.Value).SequenceEqual(DnsValues(livePolicy[pair.Key])))))
                throw new IOException("Общая DNS-политика отличается от активной: повторно активируйте профиль в Clash Verge. Файлы не изменены.");
            var keys = template.Select(p => p.Key).Where(policy.ContainsKey).ToArray();
            if (!keys.Contains("+.gemini.google.com", StringComparer.Ordinal))
                throw new InvalidDataException("В выбранном источнике нет отдельного правила Gemini. Чужие DNS-политики не изменены.");
            var replacements = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var key in keys)
            {
                var previous = DnsValues(policy[key]);
                if (!livePolicy.ContainsKey(key) || !previous.SequenceEqual(DnsValues(livePolicy[key])))
                    throw new IOException("DNS-политика отличается от действующей конфигурации. Повторно активируйте профиль в Clash Verge.");
                var address = previous.Length == 1 ? previous[0].Split('#', 2)[0] : null;
                if (address != providerUrl && !(providerUrl == "system" && address == "system://"))
                    replacements[key] = PreserveResolverRoute(providerUrl, previous, profile.Targets);
            }
            changes = replacements.Keys.ToArray();
            overlay = changes.Length == 0 ? original : ReplaceDnsServers(doc, overlayRoot, replacements);
            runtime = changes.Length == 0 ? profile.RuntimeText : ReplaceDnsServers(runtimeDoc, runtimeRoot, replacements);
        }
        if (originalBytes.AsSpan().StartsWith(new byte[] { 239, 187, 191 })) overlay = "\uFEFF" + overlay;
        return new RulesApplyPlan(profile, overlay, profile.PreserveBom(profile.RuntimePath, runtime),
            runtimeDoc.Sequence("rules"), path, Convert.ToHexString(SHA256.HashData(originalBytes)), changes, usesMerge, creates, providerUrl);
    }

    internal async Task<RulesApplyResult> ApplyAsync(RulesApplyPlan plan, CancellationToken cancellationToken,
        DnsTestStamp? testedDns = null)
    {
        await _apply.WaitAsync(cancellationToken);
        try
        {
            if (HasPending) throw new InvalidOperationException("Сначала восстанови незавершённое применение из резервной копии.");
            var otherJournal = Path.Combine(Paths.Root, "backups", _dnsMode ? "rules" : "dns", "pending.json");
            if (File.Exists(otherJournal)) throw new InvalidOperationException("Есть незавершённое изменение другой конфигурации. Сначала восстанови его.");
            var targetOverlay = plan.OverlayPath ?? plan.Profile.RulesPath;
            if (_dnsMode != (plan.OverlayPath != null) || (_dnsMode &&
                (plan.DnsChanges is not { Length: > 0 } ||
                 !string.Equals(plan.Profile.DirectoryPath, Path.GetFullPath(_directory), StringComparison.OrdinalIgnoreCase) ||
                 !string.Equals(Path.GetFullPath(targetOverlay), DnsOverlayPath(plan.Profile, out _), StringComparison.OrdinalIgnoreCase))))
                throw new InvalidOperationException("Неверный файл для транзакции.");
            if (plan.OriginalOverlayHash is not null) AssertFileHash(targetOverlay, plan.OriginalOverlayHash);
            var runtime = new YamlTextDocument(plan.Profile.RuntimeText);
            if (!Uri.TryCreate("http://" + YamlTextDocument.Scalar(runtime.Root, "external-controller"), UriKind.Absolute, out var controller) ||
                controller.Port != _http.BaseAddress!.Port || YamlTextDocument.Scalar(runtime.Root, "secret") != _secret || !Matches(_engine.Config))
                throw new InvalidOperationException("Параметры API изменились или относятся к другому ядру. Перечитай активный профиль.");
            await ValidateCandidateAsync(plan.Profile.DirectoryPath, plan.RuntimeText, cancellationToken);
            return await _engine.WithConfigurationLockAsync(async token =>
            {
                if (HasPending || File.Exists(otherJournal))
                    throw new InvalidOperationException("Есть незавершённое изменение конфигурации. Сначала восстанови его.");
                using var transaction = CancellationTokenSource.CreateLinkedTokenSource(token);
                transaction.CancelAfter(TimeSpan.FromSeconds(_dnsMode ? 30 : 12));
                token = transaction.Token;
                var selections = await ReadSelectionsAsync(token);
                await VerifyRulesAsync(new YamlTextDocument(plan.Profile.RuntimeText).Sequence("rules"), token);
                var googleBefore = _dnsMode ? await ProbeGoogleAsync(token) : GoogleReachability.Unavailable;
                // The user can leave a confirmation window open while Verge changes
                // route. Recheck under the switch lock before even writing a backup.
                if (testedDns != null)
                {
                    var current = await DnsContextAsync(plan.Profile, token);
                    if (!_dnsMode || !testedDns.IsCurrent(plan.DnsProvider ?? "", current, DateTime.UtcNow))
                        throw new IOException("Результат устарел или маршрут изменился. Повторите проверку DNS. Файлы не изменены.");
                }
                plan.Profile.AssertUnchanged();
                if (plan.OriginalOverlayHash is not null) AssertFileHash(targetOverlay, plan.OriginalOverlayHash);
                Directory.CreateDirectory(_backupRoot);
                var backup = Path.Combine(_backupRoot, DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..8]);
                Directory.CreateDirectory(backup);
                File.Copy(targetOverlay, Path.Combine(backup, "overlay.yaml"));
                File.Copy(plan.Profile.RuntimePath, Path.Combine(backup, "runtime.yaml"));
                // Verify both copies against the exact profile snapshot before creating
                // the journal. A raced or partial backup must never authorize writes.
                var oldOverlayHash = plan.Profile.Fingerprints[targetOverlay];
                var oldRuntimeHash = plan.Profile.Fingerprints[plan.Profile.RuntimePath];
                AssertFileHash(Path.Combine(backup, "overlay.yaml"), oldOverlayHash);
                AssertFileHash(Path.Combine(backup, "runtime.yaml"), oldRuntimeHash);
                // Save the applied overlay too. A later conflict can be compared
                // to the actual last write instead of guessing from a stale draft.
                if (!_dnsMode) AtomicWrite(Path.Combine(backup, "applied-rules.yaml"), plan.OverlayText);
                var pending = new PendingRulesChange
                {
                    ProfileUid = plan.Profile.ProfileUid,
                    OverlayPath = targetOverlay, RuntimePath = plan.Profile.RuntimePath,
                    BackupDirectory = backup, OverlayHash = HashText(plan.OverlayText), RuntimeHash = HashText(plan.RuntimeText),
                    BackupOverlayHash = oldOverlayHash, BackupRuntimeHash = oldRuntimeHash,
                    Selections = selections,
                    SourceHashes = plan.Profile.Fingerprints.Where(p => !string.Equals(p.Key, targetOverlay, StringComparison.OrdinalIgnoreCase) && p.Key != plan.Profile.RuntimePath).ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase),
                    ProfilesHash = plan.Profile.Fingerprints[Path.Combine(plan.Profile.DirectoryPath, "profiles.yaml")]
                };
                AtomicWrite(JournalPath, JsonSerializer.Serialize(pending, JsonOptions.Pretty));
                try
                {
                    plan.Profile.AssertUnchanged();
                    if (plan.OriginalOverlayHash is not null) AssertFileHash(targetOverlay, plan.OriginalOverlayHash);
                    AtomicWrite(pending.OverlayPath, plan.OverlayText);
                    AtomicWrite(pending.RuntimePath, plan.RuntimeText);
                    AssertOtherSourcesUnchanged(plan.Profile, targetOverlay);
                    await ReloadAsync(plan.RuntimeText, token);
                    await RestoreSelectionsAsync(selections, token);
                    await VerifyRulesAsync(plan.EffectiveRules, token);
                    string? dnsVerification = null;
                    if (_dnsMode)
                    {
                        await FlushDnsBestEffortAsync(token);
                        var googleAfter = await ProbeGoogleAsync(token);
                        if (googleBefore == GoogleReachability.Reachable && googleAfter == GoogleReachability.TransportFailed)
                        {
                            await Task.Delay(350, token);
                            googleAfter = await ProbeGoogleAsync(token);
                            if (googleAfter == GoogleReachability.TransportFailed)
                                throw new GoogleDnsRegressionException();
                        }
                        dnsVerification = googleAfter == GoogleReachability.Reachable
                            ? "Google Search ответил по HTTPS через Mihomo."
                            : "Доступ к Google Search не подтверждён; проверьте вкладку «Доступ к сервисам».";
                    }
                    AssertFileHash(pending.OverlayPath, pending.OverlayHash);
                    AssertFileHash(pending.RuntimePath, pending.RuntimeHash);
                    AssertOtherSourcesUnchanged(plan.Profile, targetOverlay);
                    AtomicWrite(Path.Combine(_backupRoot, "last-success.json"), JsonSerializer.Serialize(pending, JsonOptions.Pretty));
                    File.Delete(JournalPath);
                    return new RulesApplyResult(backup, plan.EffectiveRules.Count, dnsVerification);
                }
                catch (Exception applyError)
                {
                    using var rollbackDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    try
                    {
                        AssertOtherSourcesUnchanged(plan.Profile, targetOverlay);
                        var previous = ReadVerifiedBackup(pending);
                        AssertRestoreOwned(pending.OverlayPath, pending.OverlayHash, previous.Overlay);
                        AssertRestoreOwned(pending.RuntimePath, pending.RuntimeHash, previous.Runtime);
                        RestoreFileIfOwned(pending.OverlayPath, pending.OverlayHash, previous.Overlay);
                        RestoreFileIfOwned(pending.RuntimePath, pending.RuntimeHash, previous.Runtime);
                        await ReloadAsync(Encoding.UTF8.GetString(previous.Runtime).TrimStart('\uFEFF'), rollbackDeadline.Token);
                        await RestoreSelectionsAsync(selections, rollbackDeadline.Token);
                        if (_dnsMode) await FlushDnsBestEffortAsync(rollbackDeadline.Token);
                        File.Delete(JournalPath);
                    }
                    catch (Exception)
                    {
                        throw new IOException("Применение не завершено. Резервная копия сохранена; автоматический откат не подтверждён. Используй «Восстановить» после проверки активного профиля.", applyError);
                    }
                    throw new IOException((applyError is GoogleDnsRegressionException ? "Google перестал отвечать после смены DNS. " : "Mihomo не подтвердил изменения. ") + "Файлы и выбранные маршруты восстановлены из резервной копии.", applyError);
                }
            }, cancellationToken);
        }
        finally { _apply.Release(); }
    }

    internal async Task RestorePendingAsync(CancellationToken cancellationToken)
    {
        await _apply.WaitAsync(cancellationToken);
        try
        {
            if (!HasPending) throw new InvalidOperationException("Незавершённых изменений нет.");
            var pending = JsonSerializer.Deserialize<PendingRulesChange>(File.ReadAllText(JournalPath)) ?? throw new InvalidDataException("Повреждён журнал применения.");
            AssertFileHash(Path.Combine(_directory, "profiles.yaml"), pending.ProfilesHash);
            foreach (var source in pending.SourceHashes) AssertFileHash(source.Key, source.Value);
            var expectedDns = Path.Combine(Path.GetFullPath(_directory), "dns_config.yaml");
            var validOverlay = _dnsMode ?
                string.Equals(Path.GetFullPath(pending.OverlayPath), expectedDns, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Path.GetFullPath(pending.OverlayPath), new VergeRulesProfile(_directory).PrivateMergePath(), StringComparison.OrdinalIgnoreCase) :
                Path.GetFullPath(pending.OverlayPath).StartsWith(Path.Combine(Path.GetFullPath(_directory), "profiles") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            if (!string.Equals(Path.GetFullPath(pending.RuntimePath), Path.GetFullPath(Path.Combine(_directory, "clash-verge.yaml")), StringComparison.OrdinalIgnoreCase) || !validOverlay ||
                !Path.GetFullPath(pending.BackupDirectory).StartsWith(Path.GetFullPath(_backupRoot) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Пути в журнале не относятся к этому профилю.");
            await _engine.WithConfigurationLockAsync(async token =>
            {
                var previous = ReadVerifiedBackup(pending);
                AssertRestoreOwned(pending.OverlayPath, pending.OverlayHash, previous.Overlay);
                AssertRestoreOwned(pending.RuntimePath, pending.RuntimeHash, previous.Runtime);
                RestoreFileIfOwned(pending.OverlayPath, pending.OverlayHash, previous.Overlay);
                RestoreFileIfOwned(pending.RuntimePath, pending.RuntimeHash, previous.Runtime);
                await ReloadAsync(Encoding.UTF8.GetString(previous.Runtime).TrimStart('\uFEFF'), token);
                await RestoreSelectionsAsync(pending.Selections, token);
                if (_dnsMode) await FlushDnsBestEffortAsync(token);
                File.Delete(JournalPath);
                return true;
            }, cancellationToken);
        }
        finally { _apply.Release(); }
    }

    internal async Task<RulesApplyResult> RestoreLastAsync(CancellationToken cancellationToken)
    {
        if (_dnsMode || HasPending) throw new InvalidOperationException("Сначала завершите восстановление прерванной операции с правилами.");
        var receipt = Path.Combine(_backupRoot, "last-success.json");
        if (!File.Exists(receipt)) throw new InvalidOperationException("Применённых изменений для отката ещё нет.");
        var last = JsonSerializer.Deserialize<PendingRulesChange>(await File.ReadAllTextAsync(receipt, cancellationToken))
            ?? throw new InvalidDataException("Повреждена запись резервной копии.");
        var profile = await LoadAsync(cancellationToken);
        if (!string.Equals(profile.RulesPath, last.OverlayPath, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(profile.RuntimePath, last.RuntimePath, StringComparison.OrdinalIgnoreCase) ||
            (string.IsNullOrEmpty(last.ProfileUid)
                ? profile.Fingerprints[Path.Combine(profile.DirectoryPath, "profiles.yaml")] != last.ProfilesHash
                : profile.ProfileUid != last.ProfileUid) ||
            !Path.GetFullPath(last.BackupDirectory).StartsWith(Path.GetFullPath(_backupRoot) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Эта копия относится к другому профилю или его прежней конфигурации.");
        var previous = ReadVerifiedBackup(last);
        var old = new RulesDocument(Encoding.UTF8.GetString(previous.Overlay).TrimStart('\uFEFF'));
        if (profile.Fingerprints[profile.RulesPath] != last.OverlayHash)
        {
            var current = await File.ReadAllBytesAsync(profile.RulesPath, cancellationToken);
            if (Convert.ToHexString(SHA256.HashData(current)) != profile.Fingerprints[profile.RulesPath])
                throw new IOException("Правила продолжают меняться. Перечитайте профиль после сохранения в Clash Verge.");
            var appliedPath = Path.Combine(last.BackupDirectory, "applied-rules.yaml");
            // Older versions only kept the undo target. Label that comparison
            // explicitly and never allow a mismatch to authorize restoration.
            var applied = File.Exists(appliedPath) ? await File.ReadAllBytesAsync(appliedPath, cancellationToken) : null;
            var changes = applied != null && Convert.ToHexString(SHA256.HashData(applied)) == last.OverlayHash
                ? "Изменения после последнего применения\r\n" +
                    new RulesDocument(Encoding.UTF8.GetString(applied).TrimStart('\uFEFF')).ChangesTo(profile.Document)
                : "Отличия текущего файла от резервной копии\r\n" + old.ChangesTo(profile.Document);
            throw new RulesRestoreConflictException(changes, current);
        }
        var plan = await Task.Run(() => Plan(profile, old), cancellationToken);
        // Apply rechecks the fingerprint inside the configuration lock and
        // immediately before writing, including changes during validation.
        return await ApplyAsync(plan with { OriginalOverlayHash = last.OverlayHash,
            OverlayText = Encoding.UTF8.GetString(previous.Overlay) }, cancellationToken);
    }

    internal async Task<RulesApplyResult> RestoreLastDnsAsync(CancellationToken cancellationToken)
    {
        if (!_dnsMode || HasPending) throw new InvalidOperationException("Сначала завершите восстановление прерванной операции.");
        var receipt = Path.Combine(_backupRoot, "last-success.json");
        if (!File.Exists(receipt)) throw new InvalidOperationException("Нет резервной копии последней смены DNS.");
        var last = JsonSerializer.Deserialize<PendingRulesChange>(await File.ReadAllTextAsync(receipt, cancellationToken))
            ?? throw new InvalidDataException("Повреждена запись резервной копии.");
        var profile = await LoadAsync(cancellationToken);
        var owner = DnsOverlayPath(profile, out var usesMerge);
        if (!string.Equals(Path.GetFullPath(owner), Path.GetFullPath(last.OverlayPath), StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetFullPath(profile.RuntimePath), Path.GetFullPath(last.RuntimePath), StringComparison.OrdinalIgnoreCase) ||
            !Path.GetFullPath(last.BackupDirectory).StartsWith(Path.GetFullPath(_backupRoot) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Копия относится к другому источнику DNS. Автоматический откат остановлен.");
        AssertFileHash(Path.Combine(_directory, "profiles.yaml"), last.ProfilesHash);
        foreach (var source in last.SourceHashes) AssertFileHash(source.Key, source.Value);
        AssertFileHash(owner, last.OverlayHash);
        AssertFileHash(profile.RuntimePath, last.RuntimeHash);
        var previous = ReadVerifiedBackup(last);
        var oldOverlay = Encoding.UTF8.GetString(previous.Overlay);
        var oldRuntime = Encoding.UTF8.GetString(previous.Runtime);
        var currentOverlay = File.ReadAllText(owner);
        static JsonObject OtherSettings(string text)
        {
            var root = new YamlTextDocument(text.TrimStart('\uFEFF')).ToJson();
            if (root["dns"] is JsonObject dns)
            {
                dns.Remove("nameserver-policy");
                if (dns.Count == 0) root.Remove("dns");
            }
            return root;
        }
        if (!JsonNode.DeepEquals(OtherSettings(currentOverlay), OtherSettings(oldOverlay)) ||
            !JsonNode.DeepEquals(OtherSettings(profile.RuntimeText), OtherSettings(oldRuntime)))
            throw new InvalidDataException("Копия содержит другие изменения, кроме DNS-политик. Автоматический откат остановлен.");
        var plan = new RulesApplyPlan(profile, oldOverlay, oldRuntime,
            new YamlTextDocument(profile.RuntimeText).Sequence("rules"), owner, last.OverlayHash, ["rollback"], usesMerge);
        return await ApplyAsync(plan, cancellationToken);
    }

    private static void AssertOtherSourcesUnchanged(VergeRulesProfile profile, string ownedOverlay)
    {
        foreach (var pair in profile.Fingerprints)
            if (!string.Equals(pair.Key, ownedOverlay, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(pair.Key, profile.RuntimePath, StringComparison.OrdinalIgnoreCase)) AssertFileHash(pair.Key, pair.Value);
    }
    private static void AssertFileHash(string path, string expected)
    {
        if (!File.Exists(path) || Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))) != expected)
            throw new IOException("Файл профиля изменился извне. Перезапись остановлена.");
    }
    private static (byte[] Overlay, byte[] Runtime) ReadVerifiedBackup(PendingRulesChange change)
    {
        var overlay = File.ReadAllBytes(Path.Combine(change.BackupDirectory, "overlay.yaml"));
        var runtime = File.ReadAllBytes(Path.Combine(change.BackupDirectory, "runtime.yaml"));
        // Compatibility: journals written before 14.9.59 have neither hash.
        // Keep their existing strict profile/ownership checks; never treat
        // a partial new checksum record as a valid legacy backup.
        var legacy = string.IsNullOrEmpty(change.BackupOverlayHash) && string.IsNullOrEmpty(change.BackupRuntimeHash);
        if (!legacy && (Convert.ToHexString(SHA256.HashData(overlay)) != change.BackupOverlayHash ||
                        Convert.ToHexString(SHA256.HashData(runtime)) != change.BackupRuntimeHash))
            throw new IOException("Резервная копия повреждена или изменена. Восстановление остановлено; рабочие файлы не перезаписаны.");
        return (overlay, runtime);
    }
    private static void AssertRestoreOwned(string path, string newHash, byte[] old)
    {
        var actual = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
        if (actual == Convert.ToHexString(SHA256.HashData(old))) return;
        if (actual != newHash) throw new IOException("Файл изменён другим приложением; автоматический откат остановлен.");
    }
    private static void RestoreFileIfOwned(string path, string newHash, byte[] backup)
    {
        AssertRestoreOwned(path, newHash, backup);
        AtomicWriteBytes(path, backup);
    }
    private static string HashText(string value) => Convert.ToHexString(SHA256.HashData(new UTF8Encoding(false).GetBytes(value)));
    internal static void AtomicWrite(string path, string value)
        => AtomicWriteBytes(path, new UTF8Encoding(false).GetBytes(value));

    internal static void AtomicWriteBytes(string path, byte[] bytes)
    {
        var temporary = path + ".watchdog-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                stream.Write(bytes); stream.Flush(true);
            }
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private async Task ReloadAsync(string yaml, CancellationToken token)
    {
        if (_reloadOverride is not null) { await _reloadOverride(yaml, token); return; }
        using var content = new StringContent(JsonSerializer.Serialize(new { payload = yaml }), Encoding.UTF8, "application/json");
        using var response = await _http.PutAsync("configs?force=true", content, token);
        response.EnsureSuccessStatusCode();
    }
    private enum GoogleReachability { Unavailable, Reachable, TransportFailed }
    private sealed class GoogleDnsRegressionException : IOException { }

    // Read-only, cookie-free request through Mihomo's advertised loopback proxy.
    // HTTP errors still prove a transport connection; only repeatable transport
    // failures after a previously successful connection trigger rollback.
    private async Task<GoogleReachability> ProbeGoogleAsync(CancellationToken token)
    {
        if (_googleProbeOverride is not null)
            return (await _googleProbeOverride(token)) switch
            {
                true => GoogleReachability.Reachable,
                false => GoogleReachability.TransportFailed,
                null => GoogleReachability.Unavailable
            };
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(3));
        HttpClient client;
        try { client = await DnsEndpointDiagnostics.OpenProbeClientAsync(_engine.Api, limit.Token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { return GoogleReachability.Unavailable; }
        using (client)
        {
            try
            {
                using var response = await client.GetAsync("https://www.google.com/", HttpCompletionOption.ResponseHeadersRead, limit.Token);
                return GoogleReachability.Reachable;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
            { return GoogleReachability.TransportFailed; }
        }
    }

    private async Task FlushDnsBestEffortAsync(CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(2));
        try { using var response = await _http.PostAsync("cache/dns/flush", null, limit.Token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { }
    }

    internal async Task<string> DnsContextAsync(VergeRulesProfile profile, CancellationToken ct)
    {
        if (!_dnsMode || !Matches(_engine.Config)) throw new InvalidOperationException("Изменилось подключение к Mihomo.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(3));
        var selections = await ReadSelectionsAsync(limit.Token);
        using var config = await _engine.Api.GetConfigsAsync(limit.Token);
        var root = config.RootElement;
        string Field(string key) => root.TryGetProperty(key, out var value) ? value.GetRawText() : "";
        // A rotating speed-test selector is unrelated to production DNS/HTTPS.
        var routes = selections.Where(pair => pair.Key != _engine.Config.ProbeGroup)
            .OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray();
        if (routes.Length == 0 || !root.TryGetProperty("mode", out var mode) ||
            mode.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(mode.GetString()))
            throw new InvalidDataException("Не удалось подтвердить действующий маршрут Mihomo.");
        return HashText(JsonSerializer.Serialize(new
        {
            profile.ProfileUid, Runtime = profile.Fingerprints[profile.RuntimePath], Controller = _apiBase, Routes = routes,
            Mode = Field("mode"), Tun = Field("tun"), Http = Field("port"), Mixed = Field("mixed-port")
        }));
    }

    private async Task<Dictionary<string, string>> ReadSelectionsAsync(CancellationToken token)
    {
        using var response = await _http.GetAsync("proxies", token);
        response.EnsureSuccessStatusCode();
        var json = JsonNode.Parse(await response.Content.ReadAsStringAsync(token));
        return (json?["proxies"] as JsonObject ?? throw new InvalidDataException("Нет списка прокси."))
            .Where(kv => (kv.Value?["type"]?.GetValue<string>() is "Selector" or "select") && kv.Value?["now"] is not null)
            .ToDictionary(kv => kv.Key, kv => kv.Value!["now"]!.GetValue<string>(), StringComparer.Ordinal);
    }
    private async Task RestoreSelectionsAsync(Dictionary<string, string> selections, CancellationToken token)
    {
        var before = await ReadSelectionsAsync(token);
        foreach (var pair in selections)
        {
            if (before.TryGetValue(pair.Key, out var already) && already == pair.Value) continue;
            using var content = new StringContent(JsonSerializer.Serialize(new { name = pair.Value }), Encoding.UTF8, "application/json");
            using var response = await _http.PutAsync("proxies/" + Uri.EscapeDataString(pair.Key), content, token);
            response.EnsureSuccessStatusCode();
        }
        var actual = await ReadSelectionsAsync(token);
        if (selections.Any(p => !actual.TryGetValue(p.Key, out var current) || current != p.Value))
            throw new IOException("Mihomo не подтвердил восстановление выбранных маршрутов.");
    }
    private async Task VerifyRulesAsync(List<string> rules, CancellationToken token)
    {
        using var response = await _http.GetAsync("rules", token);
        response.EnsureSuccessStatusCode();
        var json = JsonNode.Parse(await response.Content.ReadAsStringAsync(token));
        if (json?["rules"] is not JsonArray actual || actual.Count != rules.Count)
            throw new IOException("Mihomo вернул другой список правил.");
        // Core names normalize (DOMAIN-SUFFIX => DomainSuffix); preserve exact
        // payload/target checks for simple rules, count covers the whole list.
        for (var i = 0; i < rules.Count; i++)
        {
            var rule = new EditableRule("prepend", rules[i]);
            static string NormalizeType(string value) => new(value.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
            if (NormalizeType(actual[i]?["type"]?.GetValue<string>() ?? "") != NormalizeType(rule.Type))
                throw new IOException("Типы правил в Mihomo не совпадают с подготовленным списком.");
            if (actual[i]?["proxy"]?.GetValue<string>() != rule.Target) throw new IOException("Порядок маршрутов в Mihomo не совпадает с подготовленным списком.");
            if (rule.Type is "DOMAIN" or "DOMAIN-SUFFIX" or "DOMAIN-KEYWORD" or "PROCESS-NAME")
                if (!string.Equals(actual[i]?["payload"]?.GetValue<string>(), rule.Match, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Условие правила в Mihomo не совпадает с подготовленным списком.");
        }
    }

    internal static async Task ValidateCandidateAsync(string directory, string text, CancellationToken token)
    {
        // A running core is preferred, but Verge can have its service-mode core
        // temporarily stopped even while the GUI is open. Validation needs an
        // installed Mihomo executable, not an already-running Mihomo process.
        var executable = FindMihomoExecutable() ?? throw new FileNotFoundException(
            "Не найден исполняемый файл Mihomo. Запусти Clash Verge Rev и проверь, что verge-mihomo.exe " +
            "установлен рядом с clash-verge.exe. Не изменяя VPN-профиль, повтори установку.");
        var candidate = Path.Combine(directory, "watchdog-check-" + Guid.NewGuid().ToString("N") + ".yaml");
        try
        {
            AtomicWrite(candidate, text);
            var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in new[] { "-t", "-d", directory, "-f", candidate }) start.ArgumentList.Add(arg);
            using var process = Process.Start(start) ?? throw new IOException("Не запущена проверка Mihomo.");
            var stdout = process.StandardOutput.ReadToEndAsync(token);
            var stderr = process.StandardError.ReadToEndAsync(token);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(15));
            try { await process.WaitForExitAsync(deadline.Token); }
            catch { if (!process.HasExited) process.Kill(); throw; }
            await Task.WhenAll(stdout, stderr);
            if (process.ExitCode != 0)
            {
                // Preserve Mihomo's actual validation error. The candidate is still deleted in finally,
                // and no active Clash files are modified when validation fails.
                var output = string.Join("\n", new[] { stderr.Result, stdout.Result }
                    .Where(value => !string.IsNullOrWhiteSpace(value)));
                var lines = output.Replace("\r\n", "\n", StringComparison.Ordinal)
                    .Replace('\r', '\n')
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                var relevant = lines.Where(line =>
                    line.Contains("error", StringComparison.OrdinalIgnoreCase) ||
                    line.Contains("fatal", StringComparison.OrdinalIgnoreCase) ||
                    line.Contains("fail", StringComparison.OrdinalIgnoreCase) ||
                    line.Contains("invalid", StringComparison.OrdinalIgnoreCase) ||
                    line.Contains("unsupported", StringComparison.OrdinalIgnoreCase) ||
                    line.Contains("not found", StringComparison.OrdinalIgnoreCase) ||
                    line.Contains("unknown", StringComparison.OrdinalIgnoreCase) ||
                    line.Contains("panic", StringComparison.OrdinalIgnoreCase))
                    .TakeLast(8).ToArray();
                if (relevant.Length == 0) relevant = lines.TakeLast(8).ToArray();
                var details = string.Join(" | ", relevant);
                // Minimize accidental disclosure when the install log is shared for troubleshooting.
                details = System.Text.RegularExpressions.Regex.Replace(details,
                    @"(?i)\b(?:https?|socks5|ss|vmess|vless|trojan)://[^\s|]+", "[URL REDACTED]");
                details = System.Text.RegularExpressions.Regex.Replace(details,
                    @"(?i)\b(secret|password|token|authorization|private[-_]?key)\s*[:=]\s*[^\s,|]+", "$1=[REDACTED]");
                if (details.Length > 2000) details = details[..2000] + "...";
                if (details.Length == 0) details = "Mihomo did not return a diagnostic message.";
                throw new InvalidDataException(
                    $"Mihomo rejected the candidate (exit code {process.ExitCode}): {details} " +
                    "Active Clash files were not modified. Review diagnostics for sensitive data before sharing.");
            }
        }
        finally { if (File.Exists(candidate)) File.Delete(candidate); }
    }
    internal static string? FindMihomoExecutable()
    {
        // Prefer the executable belonging to a running core, as before.
        // Service mode can stop the core transiently, and reading MainModule
        // may fail across privilege boundaries. Neither means it is absent.
        foreach (var process in Process.GetProcesses())
            using (process)
                try
                {
                    if (process.ProcessName.Contains("mihomo", StringComparison.OrdinalIgnoreCase) ||
                        process.ProcessName.Contains("clash-meta", StringComparison.OrdinalIgnoreCase))
                        if (process.MainModule?.FileName is string path && File.Exists(path)) return path;
                }
                catch { }

        // Clash Verge Rev's installer places verge-mihomo.exe alongside
        // clash-verge.exe. Resolve that directory from the running GUI first;
        // do not attempt to start or terminate the user's active core.
        var installDirectories = new List<string>();
        foreach (var process in Process.GetProcessesByName("clash-verge"))
            using (process)
                try
                {
                    if (process.MainModule?.FileName is string path &&
                        Path.GetFileName(path).Equals("clash-verge.exe", StringComparison.OrdinalIgnoreCase) &&
                        Path.GetDirectoryName(path) is string directory)
                        installDirectories.Add(directory);
                }
                catch { }

        // Fallback for a GUI that is running with inaccessible module data,
        // or a core installed as a Windows service. Only known CVR install
        // locations and exact core filenames are considered.
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        foreach (var baseDirectory in new[] { programFiles, programFilesX86 })
        {
            if (string.IsNullOrWhiteSpace(baseDirectory)) continue;
            installDirectories.Add(Path.Combine(baseDirectory, "Clash Verge"));
            installDirectories.Add(Path.Combine(baseDirectory, "Clash Verge Rev"));
        }
        if (!string.IsNullOrWhiteSpace(local))
        {
            installDirectories.Add(Path.Combine(local, "Programs", "Clash Verge"));
            installDirectories.Add(Path.Combine(local, "Programs", "Clash Verge Rev"));
            installDirectories.Add(Path.Combine(local, "Clash Verge"));
        }
        if (!string.IsNullOrWhiteSpace(common))
            installDirectories.Add(Path.Combine(common, "clash-verge-service", "cores"));

        foreach (var directory in installDirectories.Distinct(StringComparer.OrdinalIgnoreCase))
            if (FindInstalledMihomoInDirectory(directory) is string executable) return executable;
        return null;
    }

    // Exact names only: never execute an arbitrary file found via a recursive
    // filesystem scan. The caller still runs Mihomo -t before any profile write.
    internal static string? FindInstalledMihomoInDirectory(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return null;
        foreach (var name in new[] { "verge-mihomo.exe", "verge-mihomo-alpha.exe", "clash-meta.exe", "clash-meta-alpha.exe" })
        {
            var candidate = Path.Combine(directory, name);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }
    public void Dispose() { _http.Dispose(); _apply.Dispose(); }
    private sealed class PendingRulesChange
    {
        public string ProfileUid { get; set; } = "";
        public string OverlayPath { get; set; } = "";
        public string RuntimePath { get; set; } = "";
        public string BackupDirectory { get; set; } = "";
        public string OverlayHash { get; set; } = "";
        public string RuntimeHash { get; set; } = "";
        public string BackupOverlayHash { get; set; } = "";
        public string BackupRuntimeHash { get; set; } = "";
        public string ProfilesHash { get; set; } = "";
        public Dictionary<string, string> SourceHashes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> Selections { get; set; } = new(StringComparer.Ordinal);
    }
}
