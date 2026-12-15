using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ClashSmartWatchdog;

internal static class RulesTransactionSelfTest
{
    internal static async Task<int> RunAsync(string output)
    {
        var report = new Dictionary<string, object?> { ["version"] = BuildInfo.Version, ["isolated"] = true };
        Process? core = null;
        try
        {
            Require(!Paths.IsDefaultRoot, "An isolated --data-root is required.");
            var singletonDirectory = Path.Combine(Paths.Root, "singleton-fixture"); Directory.CreateDirectory(singletonDirectory);
            var singletonPort = new TcpListener(IPAddress.Loopback, 0); singletonPort.Start();
            var singletonPortNumber = ((IPEndPoint)singletonPort.LocalEndpoint).Port; singletonPort.Stop();
            var singletonToken = new string('a', 64);
            File.WriteAllText(Path.Combine(singletonDirectory, "singleton-instance.json"), JsonSerializer.Serialize(new { port = singletonPortNumber, token = singletonToken }));
            using (var singleton = new HttpListener())
            {
                singleton.Prefixes.Add($"http://127.0.0.1:{singletonPortNumber}/"); singleton.Start();
                async Task Respond(int status)
                {
                    var context = await singleton.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(5));
                    Require(context.Request.Url?.AbsolutePath == "/commands/visible" && context.Request.Headers["x-instance-token"] == singletonToken, "Singleton request did not authenticate correctly.");
                    context.Response.StatusCode = status; context.Response.Close();
                }
                var accepted = Respond(200);
                Require(await ClashVergeWindow.TryShowAsync(singletonDirectory, CancellationToken.None), "Singleton success was not acknowledged."); await accepted;
                var rejected = Respond(403);
                Require(!await ClashVergeWindow.TryShowAsync(singletonDirectory, CancellationToken.None), "Singleton error was treated as success."); await rejected;
            }
            report["clashSingletonVisibleCommandAndRejection"] = true;
            var executable = RulesService.FindMihomoExecutable() ?? throw new FileNotFoundException("Running Mihomo executable not found.");
            var root = Path.Combine(Paths.Root, "verge-fixture"); Directory.CreateDirectory(Path.Combine(root, "profiles"));
            var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); var port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop();
            var runtimePath = Path.Combine(root, "clash-verge.yaml"); var overlayPath = Path.Combine(root, "profiles", "rules.yaml");
            const string overlay = "prepend:\n  - 'DOMAIN-SUFFIX,example.test,DIRECT'\nappend: []\ndelete: []\n";
            const string baseConfig = "proxies: []\nproxy-groups:\n  - name: VPN\n    type: select\n    proxies: [DIRECT, REJECT]\n  - name: ROOT\n    type: select\n    proxies: [VPN, DIRECT]\nrules:\n  - 'MATCH,VPN'\n";
            const string script = "function main(c){c.rules=['DOMAIN,guard.test,REJECT'].concat(c.rules);return c;}";
            File.WriteAllText(Path.Combine(root, "profiles.yaml"), "current: P\nitems:\n  - uid: P\n    type: local\n    name: Test\n    file: subscription.yaml\n    option: { rules: R, script: S }\n  - { uid: R, type: rules, file: rules.yaml }\n  - { uid: S, type: script, file: script.js }\n");
            File.WriteAllText(Path.Combine(root, "profiles", "subscription.yaml"), baseConfig);
            File.WriteAllText(Path.Combine(root, "profiles", "script.js"), script);
            File.WriteAllText(overlayPath, overlay, new UTF8Encoding(true));
            var control = $"external-controller: 127.0.0.1:{port}\nsecret: rules-isolated-test\nmixed-port: 0\nallow-lan: false\nmode: rule\nlog-level: error\nprofile: {{ store-selected: false }}\n";
            File.WriteAllText(Path.Combine(root, "config.yaml"), control);
            File.WriteAllText(Path.Combine(root, "verge.yaml"), "theme_mode: dark\n");
            File.WriteAllText(runtimePath, new YamlTextDocument(control + baseConfig).ReplaceSequence("rules", ["DOMAIN,guard.test,REJECT", "DOMAIN-SUFFIX,example.test,DIRECT", "MATCH,VPN"]));
            var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in new[] { "-d", root, "-f", runtimePath }) start.ArgumentList.Add(arg);
            core = Process.Start(start) ?? throw new IOException("Core fixture failed to start.");
            var stdout = core.StandardOutput.ReadToEndAsync(); var stderr = core.StandardError.ReadToEndAsync();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90)); var token = deadline.Token;
            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = new Uri($"http://127.0.0.1:{port}/"), Timeout = TimeSpan.FromSeconds(3) };
            http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "rules-isolated-test");
            var ready = false;
            for (var i = 0; i < 60 && !core.HasExited; i++)
            {
                try { using var version = await http.GetAsync("version", token); ready = version.IsSuccessStatusCode; } catch (HttpRequestException) { }
                if (ready) break; await Task.Delay(100, token);
            }
            Require(ready, "Core fixture was not ready.");
            var config = new AppConfig { ApiBase = http.BaseAddress.ToString().TrimEnd('/'), Secret = "rules-isolated-test" };
            var log = new AppLog(); using var api = new MihomoClient(config); using var database = new SqliteStore(log);
            using var engine = new WatchdogEngine(config, log, api, database);
            Require(await engine.ExerciseConfigurationEpochForSelfTest(), "A stale scan cleared the manual pin.");
            report["configurationEpochPreservesPin"] = true;
            using var service = new RulesService(engine, config, root);
            using (var selected = await http.PutAsync("proxies/ROOT", JsonContent(new { name = "DIRECT" }), token)) selected.EnsureSuccessStatusCode();
            var profile = await service.LoadAsync(token); profile.AssertBaseline();
            report["baselineAndScriptOrder"] = true;
            var initialFile = File.ReadAllBytes(overlayPath);
            var initialRuntime = File.ReadAllBytes(runtimePath);
            var originalDraft = profile.Document.Snapshot();
            foreach (var invalid in new[]
            {
                "rules: ['MATCH,DIRECT']", "{}", "prepend: []\nrules: ['MATCH,DIRECT']",
                "prepend: []\nappend: null", "append: ['DOMAIN,missing.test,UNKNOWN']",
                "append: ['DOMAIN,missing-target.test']", "apend: []\nprepend: []"
            })
            {
                var rejected = false;
                try { originalDraft.Import(invalid, profile.Targets); }
                catch (InvalidDataException) { rejected = true; }
                Require(rejected, "Invalid rules import was accepted.");
            }
            const string append = "DOMAIN,guard.test,DIRECT";
            var imported = originalDraft.Import($"append: ['{append}']", profile.Targets);
            var change = originalDraft.ChangesTo(imported);
            Require(change.Contains("Добавлено 1 · Удалено 1") && change.Contains("guard.test") &&
                originalDraft.Rules.SequenceEqual(profile.Document.Rules) &&
                initialFile.SequenceEqual(File.ReadAllBytes(overlayPath)) &&
                initialRuntime.SequenceEqual(File.ReadAllBytes(runtimePath)), "Import altered the draft or profile.");
            var duplicate = imported.Snapshot();
            duplicate.Rules.Add(imported.Rules[0]);
            Require(imported.ChangesTo(duplicate).Contains("Добавлено 1 · Удалено 0"), "Duplicate rule was not counted.");
            report["safeOverlayImport"] = true;
            var order = RulesService.PlanForCurrentProfile(profile, imported).EffectiveRules;
            var preview = imported.Preview("guard.test", order);
            Require(preview.Contains("№1 DOMAIN → REJECT") && preview.Contains("раньше строки append №3"),
                "Merged script order was not used for a shadowed append.");
            var catchAll = imported.Preview("guard.test", ["MATCH,VPN", append]);
            Require(catchAll.Contains("№1 MATCH → VPN") && catchAll.Contains("append №2"), "Catch-all order ignored.");
            foreach (var dynamicRule in new[] { "RULE-SET,custom,VPN", "IP-CIDR,192.0.2.0/24,VPN", "PROCESS-NAME,game.exe,VPN" })
            {
                var uncertain = imported.Preview("guard.test", [dynamicRule, append]);
                Require(uncertain.Contains("Маршрут не подтверждён") && uncertain.Contains("Соединениях"),
                    "A dynamic condition was presented as a definite route.");
            }
            Require(imported.Preview("unguard.test", ["DOMAIN-SUFFIX,guard.test,VPN", "MATCH,DIRECT"]).Contains("№2 MATCH → DIRECT"),
                "Suffix matched without a label boundary.");
            report["mergedOrderAndUncertainPreview"] = true;
            var edited = new RulesDocument(profile.Document.Serialize()); edited.Rules.Insert(0, new EditableRule("prepend", "DOMAIN,live.test,REJECT"));
            edited.Rules.Insert(0, new EditableRule("prepend", "PROCESS-NAME,PandoraRemake.exe,DIRECT"));
            File.WriteAllText(Path.Combine(root, "verge.yaml"), "theme_mode: light\n");
            await service.ApplyAsync(RulesService.PlanForCurrentProfile(profile, edited), token);
            Require(new RulesDocument(File.ReadAllText(overlayPath)).Rules.Any(r => r.Raw == "DOMAIN,live.test,REJECT"), "Saved rule is missing from the active profile file.");
            var reopened = await service.LoadAsync(token);
            Require(reopened.Document.Rules.Any(r => r.Raw == "PROCESS-NAME,PandoraRemake.exe,DIRECT"), "Process rule missing after reopening the profile.");
            report["processRulePersistedAfterProfileReopen"] = true;
            report["metadataChangePreservesDraftAndWritesActiveOverlay"] = true;
            Require(File.ReadAllBytes(overlayPath).AsSpan().StartsWith(new byte[] { 239, 187, 191 }), "UTF-8 BOM was lost.");
            await AssertRuntimeAsync(http, "live.test", true, token); report["liveApplyAndSelectionPreserved"] = true;

            profile = await service.LoadAsync(token); var original = File.ReadAllBytes(overlayPath);
            File.AppendAllText(overlayPath, "# external edit\n");
            var refused = false; try { RulesService.Plan(profile, profile.Document); } catch (IOException) { refused = true; }
            var rebaseRefused = false; try { RulesService.PlanForCurrentProfile(profile, profile.Document); } catch (IOException) { rebaseRefused = true; }
            Require(refused && rebaseRefused, "Concurrent edit was overwritten."); File.WriteAllBytes(overlayPath, original); report["concurrentEditRefused"] = true;
            // Simulate a later Verge save (including a harmless metadata-only
            // change). No rollback may reach the controller or lose file B.
            foreach (var external in new[] { "# external edit\n", "prepend: ['DOMAIN,edited-in-verge.test,VPN']\n" })
            {
                var originalRuntime = File.ReadAllBytes(runtimePath);
                if (external.StartsWith('#')) File.AppendAllText(overlayPath, external);
                else File.WriteAllText(overlayPath, external, new UTF8Encoding(true));
                var current = File.ReadAllBytes(overlayPath);
                var resetBlocked = false;
                try { await service.RestoreLastAsync(token); }
                catch (RulesRestoreConflictException ex)
                {
                    resetBlocked = current.SequenceEqual(ex.Current) &&
                        (external.StartsWith('#') ? ex.Changes.Contains("совпадают") : ex.Changes.Contains("edited-in-verge.test"));
                }
                Require(resetBlocked && !service.HasPending && current.SequenceEqual(File.ReadAllBytes(overlayPath)) &&
                    originalRuntime.SequenceEqual(File.ReadAllBytes(runtimePath)), "External changes were lost on undo.");
                File.WriteAllBytes(overlayPath, original);
                await AssertRuntimeAsync(http, "live.test", true, token);
            }
            report["undoConflictPreservesExternalRules"] = true;

            async Task Reload(string yaml, CancellationToken ct)
            {
                using var response = await http.PutAsync("configs?force=true", JsonContent(new { payload = yaml }), ct); response.EnsureSuccessStatusCode();
            }
            foreach (var afterReload in new[] { false, true })
            {
                var calls = 0;
                using var faulty = new RulesService(engine, config, root, async (yaml, ct) =>
                {
                    calls++;
                    if (calls == 1) { if (afterReload) await Reload(yaml, ct); throw new HttpRequestException("injected response failure"); }
                    await Reload(yaml, ct);
                });
                profile = await faulty.LoadAsync(token); edited = new RulesDocument(profile.Document.Serialize()); edited.Rules.Add(new EditableRule("prepend", "DOMAIN,rollback.test,REJECT"));
                var beforeOverlay = File.ReadAllBytes(overlayPath); var beforeRuntime = File.ReadAllBytes(runtimePath);
                var failed = false; try { await faulty.ApplyAsync(RulesService.Plan(profile, edited), token); } catch (IOException) { failed = true; }
                Require(failed && calls == 2 && File.ReadAllBytes(overlayPath).SequenceEqual(beforeOverlay) && File.ReadAllBytes(runtimePath).SequenceEqual(beforeRuntime), "Rollback did not restore exact files.");
                await AssertRuntimeAsync(http, "rollback.test", false, token);
                report[afterReload ? "lostResponseRollback" : "beforeReloadRollback"] = true;
            }
            report["beforeReloadRollback"] = true;

            using (var disconnected = new RulesService(engine, config, root, (_, _) => throw new HttpRequestException("injected outage")))
            {
                profile = await disconnected.LoadAsync(token); edited = new RulesDocument(profile.Document.Serialize()); edited.Rules.Add(new EditableRule("prepend", "DOMAIN,recover.test,REJECT"));
                try { await disconnected.ApplyAsync(RulesService.Plan(profile, edited), token); } catch (IOException) { }
                Require(disconnected.HasPending, "Failed rollback was not journaled.");
            }
            var blockedByPending = false;
            try { await service.RestoreLastAsync(token); }
            catch (InvalidOperationException) { blockedByPending = true; }
            Require(blockedByPending && service.HasPending, "Ordinary undo consumed a pending recovery.");
            await service.RestorePendingAsync(token); Require(!service.HasPending, "Pending recovery was not cleared.");
            await AssertRuntimeAsync(http, "recover.test", false, token); report["journalRecovery"] = true;
            await service.RestoreLastAsync(token); await AssertRuntimeAsync(http, "live.test", false, token); report["undoLastApplied"] = true;
            Require(initialFile.SequenceEqual(File.ReadAllBytes(overlayPath)), "Undo changed original rule bytes or BOM.");
            profile = await service.LoadAsync(token);
            edited = new RulesDocument(profile.Document.Serialize()); edited.Rules.Add(new EditableRule("prepend", "DOMAIN,external.test,REJECT"));
            var externalPlan = RulesService.Plan(profile, edited);
            using (var externalEdit = new RulesService(engine, config, root, (_, _) =>
            {
                File.AppendAllText(runtimePath, "\n# independently changed during reload\n");
                throw new HttpRequestException("injected external edit");
            }))
            {
                try { await externalEdit.ApplyAsync(externalPlan, token); } catch (IOException) { }
                Require(externalEdit.HasPending && File.ReadAllText(overlayPath).TrimStart('\uFEFF') == externalPlan.OverlayText.TrimStart('\uFEFF') &&
                    File.ReadAllText(runtimePath).Contains("independently changed", StringComparison.Ordinal), "Rollback overwrote an external edit or partially restored files.");
            }
            // The test owns this injected comment; remove it before explicit recovery.
            RulesService.AtomicWrite(runtimePath, externalPlan.RuntimeText);
            await service.RestorePendingAsync(token);
            report["externalEditDuringReloadRefusedWithoutPartialRollback"] = true;

            // Exercise the actual DNS transaction against the isolated Mihomo,
            // including a post-reload fault and an outside edit before commit.
            var dnsPath = Path.Combine(root, "dns_config.yaml");
            var templatePath = Path.Combine(root, "dns-template.yaml");
            const string dnsBlock = """{"enable":true,"ipv6":false,"nameserver":["1.1.1.1"],"nameserver-policy":{"+.gemini.google.com":["https://dns.zapret.moe/dns-query"],"+.notebooklm.google.com":"https://dns.zapret.moe/dns-query","+.private.test":["9.9.9.9"]}}""";
            File.WriteAllText(Path.Combine(root, "verge.yaml"), "enable_dns_settings: true\n");
            File.WriteAllText(dnsPath, "dns: " + dnsBlock + "\nhosts: {custom.test: 1.2.3.4}\n");
            File.WriteAllText(templatePath, "dns: {nameserver-policy: {'+.gemini.google.com': [system], '+.notebooklm.google.com': [system], '+.missing.test': [system]}}\n");
            RulesService.AtomicWrite(runtimePath, new YamlTextDocument(File.ReadAllText(runtimePath)).ReplaceValue("dns", dnsBlock));
            await Reload(File.ReadAllText(runtimePath), token);
            using (var rootSelection = await http.PutAsync("proxies/ROOT", JsonContent(new { name = "DIRECT" }), token)) rootSelection.EnsureSuccessStatusCode();
            using var dnsService = new RulesService(engine, config, root, dnsMode: true);
            var dnsProfile = await dnsService.LoadAsync(token);
            var dnsPlan = RulesService.PlanDns(dnsProfile, "https://dns.dns-ai.ru/dns-query", templatePath);
            Require(!dnsPlan.UsesProfileMerge && dnsPlan.DnsChanges is ["+.gemini.google.com", "+.notebooklm.google.com"], "DNS preview included unrelated or missing rules.");
            var rulesBeforeDns = File.ReadAllBytes(overlayPath);
            var priorDns = File.ReadAllBytes(dnsPath);
            var priorRuntime = File.ReadAllBytes(runtimePath);
            var testedDns = new DnsTestStamp(dnsPlan.DnsProvider!, await dnsService.DnsContextAsync(dnsProfile, token), DateTime.UtcNow);
            using (var changedRoute = await http.PutAsync("proxies/ROOT", JsonContent(new { name = "VPN" }), token))
                changedRoute.EnsureSuccessStatusCode();
            var rejectedRoute = false;
            try { await dnsService.ApplyAsync(dnsPlan, token, testedDns); }
            catch (IOException ex) { rejectedRoute = ex.Message.Contains("маршрут изменился"); }
            Require(rejectedRoute && !dnsService.HasPending && priorDns.SequenceEqual(File.ReadAllBytes(dnsPath)) &&
                priorRuntime.SequenceEqual(File.ReadAllBytes(runtimePath)), "A stale DNS result authorized a change.");
            using (var restoreRoute = await http.PutAsync("proxies/ROOT", JsonContent(new { name = "DIRECT" }), token))
                restoreRoute.EnsureSuccessStatusCode();
            report["dnsStaleRouteRefused"] = true;
            var freshDns = new DnsTestStamp(dnsPlan.DnsProvider!, await dnsService.DnsContextAsync(dnsProfile, token), DateTime.UtcNow);
            await dnsService.ApplyAsync(dnsPlan, token, freshDns);
            Require(File.ReadAllText(dnsPath).Contains("https://dns.dns-ai.ru/dns-query") && File.ReadAllText(dnsPath).Contains("custom.test") &&
                    File.ReadAllBytes(overlayPath).SequenceEqual(rulesBeforeDns), "DNS apply lost unrelated hosts or rules.");
            await AssertRuntimeAsync(http, "live.test", false, token);
            report["dnsTransactionPreservesRulesAndSelection"] = true;
            dnsProfile = await dnsService.LoadAsync(token);
            await dnsService.ApplyAsync(RulesService.PlanDns(dnsProfile, "system", templatePath), token);
            Require(File.ReadAllText(dnsPath).Contains("\"system\"") && File.ReadAllBytes(overlayPath).SequenceEqual(rulesBeforeDns), "System DNS did not preserve rules.");
            foreach (var file in new[] { dnsPath, runtimePath })
            {
                var dns = new YamlTextDocument(File.ReadAllText(file)).ToJson()["dns"]!;
                Require(dns["nameserver"]![0]!.ToString() == "1.1.1.1" &&
                    dns["nameserver-policy"]!["+.gemini.google.com"]![0]!.ToString() == "system" &&
                    dns["nameserver-policy"]!["+.notebooklm.google.com"]!.ToString() == "system" &&
                    dns["nameserver-policy"]!["+.private.test"]![0]!.ToString() == "9.9.9.9" &&
                    dns["nameserver-policy"]!["+.missing.test"] is null, "System DNS changed unrelated values.");
            }
            dnsProfile = await dnsService.LoadAsync(token);
            Require(RulesService.PlanDns(dnsProfile, "system", templatePath).DnsChanges is [], "Repeated DNS choice was not a no-op.");
            report["dnsScopeAndSystemFallback"] = true;
            dnsPlan = RulesService.PlanDns(dnsProfile, "https://dns.zapret.moe/dns-query", templatePath);
            var savedDns = File.ReadAllBytes(dnsPath); var savedRuntime = File.ReadAllBytes(runtimePath); var dnsCalls = 0;
            using (var fault = new RulesService(engine, config, root, async (yaml, ct) =>
            {
                dnsCalls++; await Reload(yaml, ct); if (dnsCalls == 1) throw new IOException("DNS fixture failure");
            }, dnsMode: true))
            {
                var rejected = false; try { await fault.ApplyAsync(dnsPlan, token); } catch (IOException) { rejected = true; }
                Require(rejected && !fault.HasPending && File.ReadAllBytes(dnsPath).SequenceEqual(savedDns) &&
                    File.ReadAllBytes(runtimePath).SequenceEqual(savedRuntime), "DNS rollback failed after reload error.");
            }
            await AssertRuntimeAsync(http, "live.test", false, token);
            dnsProfile = await dnsService.LoadAsync(token);
            dnsPlan = RulesService.PlanDns(dnsProfile, "https://dns.zapret.moe/dns-query", templatePath);
            File.AppendAllText(dnsPath, "# outside edit\n");
            var dnsRefused = false; try { await dnsService.ApplyAsync(dnsPlan, token); } catch (IOException) { dnsRefused = true; }
            Require(dnsRefused && File.ReadAllText(dnsPath).Contains("# outside edit"), "Concurrent DNS edit was overwritten.");
            report["dnsRollbackAndConcurrentEdit"] = true;
            // A bundled setup writes the policies to a private profile Merge
            // and disables the global override for this subscription.
            var profilesFile = Path.Combine(root, "profiles.yaml");
            var profilesWithMerge = File.ReadAllText(profilesFile).Replace("rules: R, script: S", "rules: R, script: S, merge: M") +
                "  - { uid: M, type: merge, file: merge.yaml }\n";
            File.WriteAllText(profilesFile, profilesWithMerge);
            File.WriteAllText(Path.Combine(root, "verge.yaml"), "enable_dns_settings: true\nprofile_dns_settings: {P: {enabled: false}}\n");
            var mergePath = Path.Combine(root, "profiles", "merge.yaml");
            const string mergeConfig = "note: '🔒'\r\ndns:\r\n  nameserver-policy:\r\n    +.gemini.google.com:\r\n    - system # keep\r\n    +.notebooklm.google.com: [system]\r\n    +.private.test: [9.9.9.9]\r\n";
            File.WriteAllText(mergePath, mergeConfig, new UTF8Encoding(true));
            var globalBefore = File.ReadAllBytes(dnsPath);
            dnsPlan = RulesService.PlanDns(await dnsService.LoadAsync(token), "https://dns.zapret.moe/dns-query", templatePath);
            Require(dnsPlan.UsesProfileMerge && dnsPlan.OverlayPath == mergePath && dnsPlan.DnsChanges?.Length == 2, "Wrong DNS source selected.");
            await dnsService.ApplyAsync(dnsPlan, token);
            Require(File.ReadAllBytes(dnsPath).SequenceEqual(globalBefore) && File.ReadAllBytes(mergePath)[0] == 0xEF &&
                File.ReadAllText(mergePath) == mergeConfig.Replace("system", "\"https://dns.zapret.moe/dns-query\""), "Merge changed unrelated DNS, comments, BOM or layout.");
            var savedMerge = File.ReadAllBytes(mergePath);
            savedRuntime = File.ReadAllBytes(runtimePath);
            dnsPlan = RulesService.PlanDns(await dnsService.LoadAsync(token), "system", templatePath);
            using (var fault = new RulesService(engine, config, root, (_, _) => throw new IOException("Fixture unavailable"), dnsMode: true))
            {
                var rejected = false; try { await fault.ApplyAsync(dnsPlan, token); } catch (IOException) { rejected = true; }
                Require(rejected && fault.HasPending, "Merge interruption did not leave a recovery journal.");
            }
            // A corrupted copy (either file) must leave both active files
            // and the recovery journal unchanged. Then restore exact bytes and
            // confirm the original legitimate recovery still succeeds.
            async Task RejectCorruptedBackupAsync(string receipt, Func<Task> restore)
            {
                var journal = JsonNode.Parse(File.ReadAllText(Path.Combine(Paths.Root, "backups", "dns", receipt)))!.AsObject();
                var directory = journal.Single(item => item.Key.Equals("BackupDirectory", StringComparison.OrdinalIgnoreCase)).Value!.GetValue<string>();
                var beforeOverlay = File.ReadAllBytes(mergePath);
                var beforeRuntime = File.ReadAllBytes(runtimePath);
                var wasPending = dnsService.HasPending;
                foreach (var fileName in new[] { "overlay.yaml", "runtime.yaml" })
                {
                    var path = Path.Combine(directory, fileName);
                    var originalBytes = File.ReadAllBytes(path);
                    try
                    {
                        File.AppendAllText(path, "\n# fixture backup corruption\n");
                        var refused = false;
                        try { await restore(); }
                        catch (IOException ex) { refused = ex.Message.Contains("Резервная копия повреждена", StringComparison.Ordinal); }
                        Require(refused && dnsService.HasPending == wasPending &&
                            File.ReadAllBytes(mergePath).SequenceEqual(beforeOverlay) &&
                            File.ReadAllBytes(runtimePath).SequenceEqual(beforeRuntime), "Corrupt backup was not rejected atomically.");
                    }
                    finally { File.WriteAllBytes(path, originalBytes); }
                }
            }
            await RejectCorruptedBackupAsync("pending.json", () => dnsService.RestorePendingAsync(token));
            await dnsService.RestorePendingAsync(token);
            Require(!dnsService.HasPending && File.ReadAllBytes(mergePath).SequenceEqual(savedMerge) &&
                File.ReadAllBytes(runtimePath).SequenceEqual(savedRuntime), "Interrupted DNS change was not restored.");
            await dnsService.ApplyAsync(RulesService.PlanDns(await dnsService.LoadAsync(token), "system", templatePath), token);
            Require(File.ReadAllText(mergePath).Contains("\"system\"") && File.ReadAllBytes(dnsPath).SequenceEqual(globalBefore), "Merge DNS Windows failed.");
            // Simulate ordinary Google working before apply and failing twice
            // afterwards. Do not send any real HTTP requests for this fixture.
            var beforeGoogleMerge = File.ReadAllBytes(mergePath);
            var beforeGoogleRuntime = File.ReadAllBytes(runtimePath);
            var googleProbes = 0;
            using (var googleRegression = new RulesService(engine, config, root, dnsMode: true,
                googleProbeOverride: _ => Task.FromResult<bool?>(++googleProbes == 1)))
            {
                var googlePlan = RulesService.PlanDns(await googleRegression.LoadAsync(token), "https://dns.zapret.moe/dns-query", templatePath);
                var rolledBack = false;
                try { await googleRegression.ApplyAsync(googlePlan, token); }
                catch (IOException ex) { rolledBack = ex.Message.Contains("Google"); }
                Require(rolledBack && googleProbes == 3 && !googleRegression.HasPending &&
                    beforeGoogleMerge.SequenceEqual(File.ReadAllBytes(mergePath)) &&
                    beforeGoogleRuntime.SequenceEqual(File.ReadAllBytes(runtimePath)), "Google regression did not restore the transaction.");
            }
            report["googleHttpsRegressionRollback"] = true;
            await RejectCorruptedBackupAsync("last-success.json", () => dnsService.RestoreLastDnsAsync(token));
            await dnsService.RestoreLastDnsAsync(token);
            report["dnsBackupIntegrity"] = true;
            Require(File.ReadAllBytes(mergePath).SequenceEqual(savedMerge) &&
                File.ReadAllBytes(runtimePath).SequenceEqual(savedRuntime), "Last DNS change could not be undone safely.");
            report["dnsUndoLastSuccess"] = true;
            File.WriteAllText(profilesFile, profilesWithMerge + "  - { uid: Other, type: remote, file: other.yaml, option: {merge: M} }\n");
            var sharedRefused = false;
            try { RulesService.PlanDns(await dnsService.LoadAsync(token), "https://dns.zapret.moe/dns-query", templatePath); }
            catch (InvalidDataException) { sharedRefused = true; }
            Require(sharedRefused, "Shared Merge should not be overwritten.");
            report["dnsPrivateMergeAndPendingRecovery"] = true;
            var noClient = await DnsEndpointDiagnostics.CheckSelectedAsync(null,
                Array.FindIndex(DnsEndpointDiagnostics.SelectableProviders, p => p.Url == "https://dns.zapret.moe/dns-query"), token);
            Require(noClient.Count == 3 && noClient.All(item => item.Status == "SKIP"), "Missing proxy did not skip DoH.");
            report["dnsMissingProxySafeSkip"] = true;
            report["documentSelfTest"] = RulesDocument.RunSelfTest();
            await ClashSetupSelfTest.RunAsync(report, token);
            report["ok"] = true;
            core.Kill(); await core.WaitForExitAsync(CancellationToken.None);
            await File.WriteAllTextAsync(Path.Combine(Paths.Root, "fixture-core.log"), await stdout + await stderr);
        }
        catch (Exception ex) { report["ok"] = false; report["errorType"] = ex.GetType().Name; report["error"] = ex.Message; }
        finally { if (core is not null) { try { if (!core.HasExited) core.Kill(); } finally { core.Dispose(); } } }
        if (string.IsNullOrWhiteSpace(output)) output = Path.Combine(Paths.Root, "rules-transactions.json");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        await File.WriteAllTextAsync(output, JsonSerializer.Serialize(report, JsonOptions.Pretty));
        return report["ok"] is true ? 0 : 1;
    }
    internal static bool RunDnsPlanningSelfTest()
    {
        var root = Path.Combine(Path.GetTempPath(), "watchdog-dns-plan-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "profiles"));
        try
        {
            var profiles = Path.Combine(root, "profiles.yaml");
            var merge = Path.Combine(root, "profiles", "merge.yaml");
            var global = Path.Combine(root, "dns_config.yaml");
            var runtime = Path.Combine(root, "clash-verge.yaml");
            var template = Path.Combine(root, "template.yaml");
            const string provider = "https://dns.zapret.moe/dns-query";
            const string next = "https://dns.dns-ai.ru/dns-query";
            const string profileList = "current: P\nitems:\n  - {uid: P, name: Test, type: local, file: subscription.yaml, option: {rules: R, merge: M}}\n  - {uid: R, type: rules, file: rules.yaml}\n  - {uid: M, type: merge, file: merge.yaml}\n";
            const string minimalMerge = "# personal Merge\nprofile:\n  store-selected: true\n  store-fake-ip: true\n";
            const string baseRuntime = "proxies: []\nproxy-groups: []\nrules: ['MATCH,DIRECT']\n";
            const string baseDns = "dns:\n  enable: true\n  ipv6: true\n  nameserver: [8.8.8.8]\n  fake-ip-range: 198.18.0.1/16\n";
            File.WriteAllText(profiles, profileList);
            File.WriteAllText(Path.Combine(root, "profiles", "subscription.yaml"), baseRuntime);
            File.WriteAllText(Path.Combine(root, "profiles", "rules.yaml"), "prepend: []\nappend: []\ndelete: []\n");
            File.WriteAllText(Path.Combine(root, "verge.yaml"), "enable_dns_settings: true\nprofile_dns_settings: {P: {enabled: true}}\n");
            File.WriteAllText(template, "dns: {nameserver-policy: {'+.gemini.google.com': [system], '+.gemini.google': [system], '+.aistudio.google.com': [system], '+.generativelanguage.googleapis.com': [system], '+.google.com': [system], '+.suggestqueries.google.com': [system]}}\n");
            foreach (var globalPolicy in new[] { "", "  nameserver-policy: {}\n", "  nameserver-policy: null\n" })
            foreach (var livePolicy in new[] { "", "  nameserver-policy: {}\n", "  nameserver-policy: null\n" })
            {
                File.WriteAllText(global, baseDns + globalPolicy);
                File.WriteAllText(merge, minimalMerge);
                File.WriteAllText(runtime, baseRuntime + baseDns + livePolicy);
                var originalGlobal = File.ReadAllBytes(global);
                var originalRuntime = File.ReadAllBytes(runtime);
                var profile = new VergeRulesProfile(root);
                var plan = RulesService.PlanDns(profile, provider, template);
                Require(plan.UsesProfileMerge && plan.CreatesDnsPolicies && plan.OverlayPath == merge && plan.DnsChanges?.Length == 4,
                    "Empty DNS policy did not choose the private Merge or created an unsafe scope.");
                var overlayRoot = new YamlTextDocument(plan.OverlayText).ToJson();
                var liveRoot = new YamlTextDocument(plan.RuntimeText).ToJson();
                var expected = overlayRoot["dns"]!["nameserver-policy"] as JsonObject;
                Require(expected is { Count: 4 } && expected["+.google.com"] is null && expected["+.suggestqueries.google.com"] is null &&
                    JsonNode.DeepEquals(expected, liveRoot["dns"]!["nameserver-policy"]) &&
                    liveRoot["dns"]!["nameserver"]![0]!.ToString() == "8.8.8.8" &&
                    liveRoot["dns"]!["ipv6"]!.ToJsonString() == "true" && overlayRoot["profile"]!["store-fake-ip"]!.ToJsonString() == "true",
                    "DNS creation changed unrelated data or expanded to ordinary Google.");
                Require(File.ReadAllBytes(global).SequenceEqual(originalGlobal) && File.ReadAllBytes(runtime).SequenceEqual(originalRuntime) &&
                    File.ReadAllText(merge) == minimalMerge, "Planning performed a write.");
                Require(RulesService.PlanDns(profile, "system", template).DnsChanges is [], "No policy must not create a system resolver policy.");
            }
            // A profile without a private Merge must still work when the global
            // owner is explicitly enabled and both maps are empty.
            File.WriteAllText(profiles, profileList.Replace(", merge: M", ""));
            File.WriteAllText(global, baseDns + "  nameserver-policy: {} # preserve\n");
            File.WriteAllText(runtime, baseRuntime + baseDns);
            var globalPlan = RulesService.PlanDns(new VergeRulesProfile(root), provider, template);
            Require(!globalPlan.UsesProfileMerge && globalPlan.OverlayPath == global, "Global empty map plan chose the wrong owner.");
            Require(globalPlan.OverlayText.Contains("# preserve"), "Global empty map plan lost its comment.");
            // The empty override cannot take ownership of an inherited map.
            File.WriteAllText(runtime, baseRuntime + baseDns + "  nameserver-policy: {'+.private.test': [9.9.9.9]}\n");
            var refused = false;
            try { RulesService.PlanDns(new VergeRulesProfile(root), provider, template); }
            catch (IOException) { refused = true; }
            Require(refused, "Inherited DNS policy was overwritten.");
            // Preserve explicit resolver routing when changing servers.
            var routed = baseDns + "  nameserver-policy: {'+.gemini.google.com': ['" + provider + "#DIRECT'], '+.private.test': [9.9.9.9]}\n";
            File.WriteAllText(global, routed);
            File.WriteAllText(runtime, baseRuntime + routed);
            var routePlan = RulesService.PlanDns(new VergeRulesProfile(root), next, template);
            Require(routePlan.DnsChanges is ["+.gemini.google.com"] && routePlan.OverlayText.Contains(next + "#DIRECT") &&
                routePlan.RuntimeText.Contains(next + "#DIRECT") && routePlan.OverlayText.Contains("9.9.9.9"), "Resolver route was discarded.");
            File.WriteAllText(global, routed.Replace("#DIRECT", "#DIRECT&skip-cert-verify=true"));
            File.WriteAllText(runtime, baseRuntime + File.ReadAllText(global));
            refused = false;
            try { RulesService.PlanDns(new VergeRulesProfile(root), next, template); }
            catch (InvalidDataException) { refused = true; }
            Require(refused, "Provider-specific flags were silently transferred.");
            File.WriteAllText(global, baseDns + "  nameserver-policy: []\n");
            File.WriteAllText(runtime, baseRuntime + baseDns);
            refused = false;
            try { RulesService.PlanDns(new VergeRulesProfile(root), provider, template); }
            catch (InvalidDataException) { refused = true; }
            Require(refused, "Malformed DNS map was accepted.");
            return true;
        }
        finally { Directory.Delete(root, true); }
    }

    private static StringContent JsonContent(object value) => new(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json");
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static async Task AssertRuntimeAsync(HttpClient http, string domain, bool present, CancellationToken token)
    {
        var rules = JsonNode.Parse(await http.GetStringAsync("rules", token))?["rules"] as JsonArray;
        Require(rules is not null && rules.Any(r => r?["payload"]?.GetValue<string>() == domain) == present, "Runtime rules mismatch.");
        var root = JsonNode.Parse(await http.GetStringAsync("proxies/ROOT", token));
        Require(root?["now"]?.GetValue<string>() == "DIRECT", "Selected route was lost on reload.");
    }
}
