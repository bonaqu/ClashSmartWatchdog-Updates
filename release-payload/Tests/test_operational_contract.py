#!/usr/bin/env python3
"""Static regression contracts; Windows CI also runs an actual SQLite-failure fixture."""
from pathlib import Path

root = Path(__file__).resolve().parents[1]
paths = (root / "Source/ClashSmartWatchdog/Paths.cs").read_text(encoding="utf-8")
diagnostics = (root / "Source/ClashSmartWatchdog/Diagnostics.cs").read_text(encoding="utf-8")
log = (root / "Source/ClashSmartWatchdog/AppLog.cs").read_text(encoding="utf-8")
ci = (root / ".github/scripts/Verify-Windows.ps1").read_text(encoding="utf-8")

assert "Path.TrimEndingDirectorySeparator(full)" in paths
assert "full.TrimEnd(Path.DirectorySeparatorChar" not in paths
atomic = paths.split("public static void AtomicWriteJson<T>", 1)[1].split("public static void MakeWritable", 1)[0]
assert "File.Replace(tmp, path, null, true)" in atomic
assert "File.Move(tmp, path, true)" in atomic
assert "File.WriteAllText(tmp, json" in atomic
assert "File.WriteAllText(path, json" not in atomic, "Never truncate destination JSON on rename failure"
assert "throw new IOException" in atomic and "File.Delete(tmp)" in atomic

assert 'successIfEquals: "ok"' in diagnostics
assert "optional: true, successIfEquals" in diagnostics
assert 'WatchdogAutostart.Access()' in diagnostics

assert "SingleLine(kind, 128)" in log and "SingleLine(message, 8192)" in log
assert "Replace('\\r', ' ')" in log and "Replace('\\n', ' ')" in log and "Replace('\\0', ' ')" in log
assert "File.AppendAllText(Paths.Log, FormatForDisk(ev)" in log
assert "[{ev.Level}] [{ev.Kind}] {ev.Message}" in log
assert "new string('M', 25000)" in log
assert "ev.Kind" in log and "ev.Message" in log, "Emergency fallback must use sanitized event"

assert "EmergencyGate" in paths and 'EmergencyLog + ".1"' in paths
assert "bounded.Replace('\\r', ' ')" in paths and "bounded.Length > 8192" in paths

ui = (root / "Source/ClashSmartWatchdog/MainForm.cs").read_text(encoding="utf-8")
assert "AppLog.RunSelfTest()" in ui and "MihomoLiveLog.RunSelfTest()" in ui
telemetry = (root / "Source/ClashSmartWatchdog/TelemetryPump.cs").read_text(encoding="utf-8")
bounded = (root / "Source/ClashSmartWatchdog/MihomoLiveLog.cs").read_text(encoding="utf-8")
assert "MihomoLiveLog.Append(level, message)" in telemetry
assert "var token = _cts.Token;" in telemetry
assert "TrafficIdleTimeout = TimeSpan.FromSeconds(15)" in telemetry
assert "ConnectTimeout = TimeSpan.FromSeconds(10)" in telemetry
assert "ConnectWithTimeout(ws" in telemetry
assert "retry.NextFailure()" in telemetry and "retry.MarkHealthy(sessionDuration.Elapsed)" in telemetry
assert "Stopwatch.StartNew()" in telemetry
ws_retry = (root / "Source/ClashSmartWatchdog/WebSocketReconnectPolicy.cs").read_text(encoding="utf-8")
assert "Math.Min(60, 1 << Math.Min(_failures, 6))" in ws_retry
assert "(_failures & (_failures - 1)) == 0" in ws_retry
assert "if (connectedFor < TimeSpan.FromSeconds(10)) return false;" in ws_retry
assert "WebSocketReconnectPolicy.RunSelfTest()" in ui
assert "if (!online) { _upMbps = 0; _downMbps = 0; }" in telemetry
speed_client = (root / "Source/ClashSmartWatchdog/MihomoClient.cs").read_text(encoding="utf-8")
transfer = (root / "Source/ClashSmartWatchdog/SpeedProbeTransfer.cs").read_text(encoding="utf-8")
assert "Math.Clamp(_cfg.SpeedTestTimeoutSec, 3," in speed_client
assert "manualSample || shortSample ? 8 : 120" in speed_client
assert "budget.CancelAfter(limit)" in speed_client
assert "GetProxyAsync(group, budget.Token)" in speed_client
assert "ResponseHeadersRead, token" in speed_client
assert "ReadAsStreamAsync(token)" in speed_client
assert "ReadMeasurementAsync(stream, sampleBytes, count =>" in speed_client
assert "received += count" in speed_client and "consume(count)" in speed_client
assert "if (!canReduce || terminalTls.Count == endpoints.Length) throw;" in speed_client
assert "activeEndpoints = endpoints.Where(e => !terminalTls.Contains(e.Name))" in speed_client
assert "Math.Min(requested, 262144) : requested" in speed_client
assert "count => remainingBytes -= count" in speed_client
assert "MaxResponseDrainSize = 0" in speed_client
curl_probe = (root / "Source/ClashSmartWatchdog/CurlSpeedProbe.cs").read_text(encoding="utf-8")
assert 'ProductInfoHeaderValue("ClashSmartWatchdog", BuildInfo.Version)' in speed_client
assert 'MediaTypeWithQualityHeaderValue("*/*")' in speed_client
assert 'recover: useFallback ? Recover : null' in speed_client
assert speed_client.index("await Pass(initialBytes, primaryTime)") < speed_client.index("await recover!(remainingBytes, available, budget.Token)")
assert speed_client.index("var selected = await GetProxyAsync(group, token)") < speed_client.index("CurlSpeedProbe.ResolveAsync(token)")
assert "var left = available - started.Elapsed;" in speed_client
assert "contentRange.Length is not long fileSize || fileSize < sampleBytes" in speed_client
assert "if (maxBytes < Small)" in curl_probe and 'attempts < maxAttempts' in curl_probe
assert "CurlSpeedProbe.MeasureAsync(curl, port" in speed_client
assert 'Path.Combine(Environment.SystemDirectory, "curl.exe")' in curl_probe
assert "version >= new Version(8, 4, 0)" in curl_probe
assert 'UseShellExecute = false' in curl_probe
assert '"-q", "--proxy"' in curl_probe
assert '"--max-time", limit, "--max-filesize"' in curl_probe
assert '"--output", "NUL"' in curl_probe
assert '"--insecure"' not in curl_probe and '"--location"' not in curl_probe
assert "if (!process.HasExited) process.Kill()" in curl_probe
assert "m.Verify != 0" in curl_probe and "m.Bytes != expected" in curl_probe
assert "finally { charge(charged); }" in curl_probe
assert "SpeedProbeTransfer.IsRankingSample(m.Bytes, body)" in curl_probe
assert '"RunSelfTestAsync"' in (root / "Tests/ManualSpeedTest/Program.cs").read_text(encoding="utf-8")
assert "Math.Min(1048576, remainingBytes)" in speed_client
assert "shortSample && !refine ? 1048576 : 4194304" in speed_client
assert "stream.ReadAsync(buffer.AsMemory(0, limit), ct).ConfigureAwait(false)" in transfer
assert "consume(read)" in transfer and "while (total < expectedBytes)" in transfer
assert "Timeout = Timeout.InfiniteTimeSpan" in speed_client
assert "new NeverEndingStream()" in transfer and "WaitForCancel" in transfer
assert "stream.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false)" in transfer
assert "Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false)" in transfer
assert "total > maxBytes" in transfer and "SpeedProbeTransfer.RunSelfTest()" in ui
engine = (root / "Source/ClashSmartWatchdog/WatchdogEngine.cs").read_text(encoding="utf-8")
assert "await _manualSpeedWake.WaitAsync(wait, ct)" in engine and "await Task.WhenAny(Task.Delay(wait, ct), sample)" in engine
assert "WatchdogEngine.RunConnectionScopeSelfTest()" in ui
assert "WatchdogEngine.RunVerifiedSwitchSelfTest()" in ui
assert "private async Task<bool> Switch(" in engine
assert "IsSwitchStillAuthorized(_cfg.ManualNodeEnabled, group, root.Now" in engine
assert "var confirmed = await _api.GetProxyAsync(group, ct);" in engine
assert "if (!string.Equals(confirmed.Now, to, StringComparison.Ordinal))" in engine
assert "cleanupDeadline.CancelAfter(TimeSpan.FromSeconds(3))" in engine
assert "const int maxDeletes = 24;" in engine
assert "if (NetworkBusy() || !await Switch(group, current, best.Name, reason" in engine
assert "candidate.Endpoint != reading.Endpoint" in engine
assert "SpeedVerificationIntervalSec(_cfg, current)" in engine
assert "node.SpeedBadBaselineMbps" in engine
assert "RecordSpeedVerification(cur, reading, _cfg" in engine
assert "SpeedVerificationIntervalSec(cfg, degradation) != 15" in engine
dynamic_profiles = (root / "Tests/ManualSpeedTest/SmartProfileScenarios.cs").read_text(encoding="utf-8")
assert "await SmartProfileScenarios.RunAsync(asm)" in (root / "Tests/ManualSpeedTest/Program.cs").read_text(encoding="utf-8")
assert 'GetMethod("Tick", Instance)' in dynamic_profiles
assert 'WithEngine(asm, "Balanced", 400' in dynamic_profiles
assert 's.AgeSpeed(16)' in dynamic_profiles and 's.AgeSpeed(5)' in dynamic_profiles
assert "validationReading.Reliable && validationReading.Endpoint == reading.Endpoint" in engine
assert "if (await Switch(managed, current, target.Name, \"confirmed health failure\"" in engine
assert "info.ChainNodes = item.EnumerateArray()" in speed_client
assert "BelongsToOldManagedRoute(x, oldNode, group)" in engine
assert "item.ChainNodes.Contains(oldNode, StringComparer.Ordinal)" in engine
assert "item.ChainNodes.Contains(group, StringComparer.Ordinal)" in engine
assert "Server 10" in engine and "wrong-group" in engine
assert "SwitchEventArgs" not in engine and "RaiseSwitched(" not in engine
assert "SwitchEventArgs" not in (root / "Source/ClashSmartWatchdog/Models.cs").read_text(encoding="utf-8")
assert "MaxFileBytes = 4L * 1024 * 1024" in bounded and "RetainedArchives = 3" in bounded
assert "File.Move(older, path + \".\" + (i + 1), true)" in bounded
assert "new string('X', 700)" in bounded and "new string('A', 50_000)" in bounded
assert "TrimLegacyOversize(path, maxBytes)" in bounded
assert "source.CopyTo(target)" in bounded and "File.Move(tmp, path, true)" in bounded
assert "legacyLines" in bounded and "File.Exists(oldPath + \".1\")" in bounded
assert "protected override bool ProcessCmdKey(ref Message msg, Keys keyData)" in ui
assert 'KeyboardShortcutPages[index]' in ui and 'IsPageAllowed(page)' in ui
assert "User32Api.IsCurrentProcessForeground()" in ui
assert "GetWindowThreadProcessId(IntPtr hWnd, out uint processId)" in ui
assert 'if (CanShowPassiveDialog()) WatchdogDialog.Show(this, "Не удалось сохранить профиль поведения:' in ui
assert "var screen = Screen.FromRectangle(r);" in ui
assert "scale175.Size == new Size(1575, 1050)" in (root / "Source/ClashSmartWatchdog/UiWindowPlacement.cs").read_text(encoding="utf-8")
assert "Keys.F1" in ui and "UiMode.Compact) SetUiMode(UiMode.Basic)" in ui
assert "Keys.D1 or Keys.NumPad1 => 0" in ui and "Keys.D8 or Keys.NumPad8 => 7" in ui
assert 'AccessibleName = $"Раздел: {text}"' in ui
assert "b.AccessibleDescription = help + shortcutHint" in ui
assert 'AccessibleName = $"Режим интерфейса: {text}"' in ui

assert "test_operational_contract.py" in ci
assert "Verify-Engine-Failover.ps1" in ci
assert "FAILOVER_SWITCHES.open('a'" in (root / "Tests/mock_mihomo.py").read_text(encoding='utf-8')
assert "CI fast A->CI stable B" in (root / "Tests/Verify-Engine-Failover.ps1").read_text(encoding='ascii')
assert "ignoredPutRejected" in (root / "Tests/Verify-Engine-Failover.ps1").read_text(encoding='ascii')
assert "HTTP 200 without node change" in (root / "Tests/Verify-Engine-Failover.ps1").read_text(encoding='ascii')
assert "FAILOVER_IGNORE_PUT.exists()" in (root / "Tests/mock_mihomo.py").read_text(encoding='utf-8')
assert "engine-failover/failover-results.json" in (root / ".github/workflows/windows-ci.yml").read_text(encoding='utf-8')
cfg = (root / "Source/ClashSmartWatchdog/AppConfig.cs").read_text(encoding="utf-8")
assert "public int LatencyScanIntervalSec { get; set; } = 8;" in cfg
assert "if (loadedCurrent) ApplyLegacyFastFailoverDefaults(cfg);" in cfg
assert "FastFailoverPolicyVersion >= 1" in cfg
assert "cfg.LatencyScanIntervalSec == 15" in cfg and "cfg.LatencyTimeoutMs == 4000" in cfg
assert "AppConfig.RunFastFailoverMigrationSelfTest()" in ui
assert "public int LatencyTimeoutMs { get; set; } = 2500;" in cfg
calibration = engine.split("private async Task InitialCalibration(", 1)[1].split("private async Task LatencyScan(", 1)[0]
assert calibration.index("initial calibration emergency failover") < calibration.index("foreach (var n in shortlist)")
assert "await Switch(group, current, rescue.Name" in calibration
assert "if (currentStats.FailStreak >= _cfg.FailScansToSwitch)" in engine
assert "hardFailure: true" in engine
assert "var token = _cts.Token;" in engine and "Task.Run(() => Loop(token))" in engine
assert "Task.Run(() => Loop(_cts.Token))" not in engine
assert " : .25;" in engine, "Untested speed must not outscore measured low speed"
assert "var candidateScore = ScoreNode(n, _cfg.CurrentPreset);" in engine
assert 'if (v >= required && (profile == "Speed" ? v > bestSpeed : candidateScore > bestScore))' in engine
assert "ExerciseBalancedRankingForSelfTest()" in ui
assert 'winnerScore > ScoreNode(ultraFastButUnreliable, p, "fixture")' in engine
assert "SpeedProbeTransfer.IsRankingSample(body.TimedBytes, body.Seconds)" in speed_client
assert "timedBytes >= 983040 ? .020 : .050" in transfer
assert "dwell >= preset.MinDwellSec" in engine
assert "data-sqlite-unavailable" in ci and "Status -ne 'WARN'" in ci
env = (root / ".github/scripts/Verify-Game-DPI.ps1").read_text(encoding="utf-8")
game = (root / "Tests/Simulated-BorderlessGame.ps1").read_text(encoding="utf-8")
mock = (root / "Tests/mock_mihomo.py").read_text(encoding="utf-8")
assert "CountVisibleTopLevelWindows" in env and "ForegroundPid" in env
assert "SendSyntheticDpi" in env and "0x02E0" in env
assert "SendNativeMinimize" in env and "0xF020" in env
assert "protected override void WndProc(ref Message m)" in ui
assert "(m.WParam.ToInt64() & 0xFFF0L) == scMinimize" in ui
assert "HideToTray();" in ui.split("protected override void WndProc(ref Message m)", 1)[1].split("protected override void OnHandleCreated", 1)[0]
assert "environment-results.json" in env and "WM_DPICHANGED" in env
assert "Simulated-BorderlessGame.ps1" in env and "WindowState]::Maximized" in game
assert "OUTAGE_FILE.exists()" in mock and "status=503" in mock
assert "OUTAGE_HITS.open('a'" in mock
assert "websocket_log_burst" in mock and "Sec-WebSocket-Accept" in mock
assert "WS-BURST-" in mock and "FORGED-DISK-EVENT" in mock
assert "websocketLogBurstPassed" in env and "mihomo-live.log" in env
assert "websocket_traffic_stall" in mock
assert "TRAFFIC_STALL_HITS.open('a'" in mock
assert "time.sleep(23)" in mock and "bytes([0x81, len(raw)])" in mock
assert "trafficIdleTimeoutPassed" in env and "Traffic WebSocket produced no data for 15 seconds." in env
assert "outageRequests" in env and "gameFramesContinued" in env
assert "backgroundWindowGameSafe" in env and "background-game.stderr.log" in env
installer_source = (root / "Scripts/Install-V13.ps1").read_text(encoding="ascii")
controller_source = (root / "Scripts/Ensure-Controller.ps1").read_text(encoding="ascii")
assert "foreach ($candidate in @($CurrentConfig, $LastGoodConfig, $LegacyConfig))" in controller_source
assert "Existing Watchdog settings found, but configured local Mihomo API is unavailable" in controller_source
assert "if (-not $currentPresent -and -not $lastGoodPresent)" in controller_source
assert "No previously installed Watchdog available to restore" in installer_source
assert "$script:InstallFilesTouched = $false" in installer_source
assert "$script:InstallFilesTouched = $true" in installer_source
assert "elseif (-not $script:InstallFilesTouched)" in installer_source
assert "Commit interrupted BEFORE installed files were touched" in installer_source
assert "V13-quiesced" in installer_source
assert "Get-ChildItem -LiteralPath $AppDir -Force -ErrorAction Stop" in installer_source
assert "Remove-Item -Recurse -Force -ErrorAction Stop" in installer_source
assert "Get-ChildItem $AppDir -Force -ErrorAction SilentlyContinue" not in installer_source
assert "try { Copy-Item -Recurse -Force $StageData" not in installer_source
assert "'config.json','config.lastgood.json'))" not in installer_source.split("function Archive-StartupDiagnostics(", 1)[1].split("function ",1)[0]
assert "No copied config/state JSON or SQLite history" in installer_source
assert "Post-stop consistent Watchdog and SQLite WAL snapshot: PASS" in installer_source
commit = installer_source.split("$script:InstallPhase = 'commit'", 1)[1]
assert commit.index("Stop-V13\n") < commit.index("$quiesced = Join-Path") < commit.index("Write-Step 'Install files'")
assert "Copy-WatchdogLiveSnapshot" not in installer_source
assert "Installed files were modified; transactional rollback is starting now." in installer_source
assert installer_source.index("$script:InstallFilesTouched = $true") < installer_source.index("Get-ChildItem -LiteralPath $AppDir -Force -ErrorAction Stop")
assert "Inspect-Install-Scenario.ps1" in installer_source
assert "no Clash YAML was modified" in controller_source
assert "Set-YamlTop" not in controller_source and "Read-Host" not in controller_source
assert "Start-ClashVerge" not in controller_source and "Copy-Item $VergePath" not in controller_source
assert "if ($candidate -eq $LastGoodConfig -and $currentReadable)" in controller_source
assert "$RootGroup = [string]$saved.RootGroup" in controller_source
assert "$ProbeGroup = [string]$saved.ProbeGroup" in controller_source
assert "$SmartGroupRegex = [string]$saved.SmartGroupRegex" in controller_source
assert "[TimeSpan]::FromMilliseconds(500)" in controller_source
assert "'/proxies/CI-Root-Selector'" in (root / "Tests/mock_mihomo.py").read_text(encoding="utf-8")
live_fixture = (root / "Tests/Verify-Live-Controller-Scenarios.ps1").read_text(encoding="ascii")
assert "SmartGroupRegex=" in live_fixture and "CI-Alternate-Smart" in live_fixture
assert "if ($candidate -eq $LegacyConfig -and ($currentPresent -or $lastGoodPresent))" in controller_source
assert "Verify-Installer-Scenarios.ps1" in ci
assert "Verify-Live-Controller-Scenarios.ps1" in ci
assert ci.rstrip().endswith("exit 0"), "Successful Windows CI must not leak expected native failure codes"
assert "$global:LASTEXITCODE = 0" in (root / "Tests/Verify-Live-Controller-Scenarios.ps1").read_text(encoding="ascii")
assert "controller-scenarios/controller-results.json" in (root / ".github/workflows/windows-ci.yml").read_text(encoding="utf-8")
for scenario in ("fresh-ready", "upgrade-current", "upgrade-broken-current", "fresh-no-secret", "fresh-without-smart-groups"):
    assert scenario in live_fixture
scope = (root / "Scripts/Watchdog-ProcessScope.ps1").read_text(encoding="ascii")
assert "Test-WatchdogOwnedProcessPath" in scope
assert "[StringComparison]::OrdinalIgnoreCase" in scope
assert "Stop-WatchdogOwnedProcesses -InstalledExecutable $expected" in installer_source
assert "Get-Process -Name 'ClashSmartWatchdog' -ErrorAction SilentlyContinue | Stop-Process" not in installer_source
assert "Installed Watchdog process is still running after" in scope
for script_name in ("Uninstall-V13.ps1",):
    script = (root / "Scripts" / script_name).read_text(encoding="ascii")
    assert "Stop-WatchdogOwnedProcesses -InstalledExecutable" in script
    assert "Get-Process -Name 'ClashSmartWatchdog' -ErrorAction SilentlyContinue | Stop-Process" not in script
assert "$needsFreshSetup = $scenario.scenario -eq 'FRESH_NEEDS_CLASH_SETUP'" in installer_source
assert "if ($needsFreshSetup)" in installer_source
assert "--clash-setup-plan" in installer_source and "--prepare-clash" in installer_source
assert "--rollback-clash-setup" in installer_source
assert "[Console]::IsInputRedirected" in installer_source
assert "Read-Host 'Prepare this profile and restart Clash Verge? [Y/N]'" in installer_source
assert installer_source.index("--clash-setup-plan") < installer_source.index("--prepare-clash")
assert "$prebuilt = $false" in installer_source and "SourceBuild is authoritative" in installer_source
inspector_source = (root / "Scripts/Inspect-Install-Scenario.ps1").read_text(encoding='ascii')
assert "$controller=$on -and $local -and $hasSecret" in inspector_source

assert "installing bundled V11.3 rollback" not in installer_source
host = (root / "Source/ClashSmartWatchdog/AppHost.cs").read_text(encoding="utf-8")
supervisor = (root / "Source/ClashSmartWatchdog/EngineHeartbeatSupervisor.cs").read_text(encoding="utf-8")
assert "EngineHeartbeatSupervisor.ShouldRestart(_startedUtc, lastPublish, now)" in host
assert "EngineHeartbeatSupervisor.RecordBestEffort(Paths.CrashLog, line, Paths.EmergencyWrite);" in host
supervisor_block = host.split("EngineHeartbeatSupervisor.RecordBestEffort(Paths.CrashLog, line, Paths.EmergencyWrite);", 1)[1]
assert "Environment.Exit(42);" in supervisor_block.split("},null,30000,30000);", 1)[0]
assert "EngineHeartbeatSupervisor.RunSelfTest()" in ui
assert "Directory.CreateDirectory(unwritable)" in supervisor and "failedFallback" in supervisor
assert "if (!_cmd.StartHidden)" in host and 'Path.Combine(Paths.Root, "SHOW_UI")' in host
assert "duplicateTraySilent" in env and "Duplicate --tray launch" in env
program = (root / "Source/ClashSmartWatchdog/Program.cs").read_text(encoding="utf-8")
assert "if (!options.StartHidden && !options.SelfTest" in program
assert "hiddenStartupFailureSilent" in env and 'invalid*root' in env
assert program.count("SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException)") == 1
assert program.index("SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException)") < program.index("Application.SetColorMode(SystemColorMode.Dark)")
assert "Verify-Game-DPI.ps1" in (root / ".github/scripts/Verify-Windows.ps1").read_text(encoding="utf-8")
release_notes = (root / "Docs/RELEASE_NOTES_14_3_25_RU.md").read_text(encoding="utf-8")
assert "V14.3.25" in release_notes and "Server 1" in release_notes
assert "Windows CI" in release_notes and "PowerShell" in release_notes
print("PASS: atomic storage, UI foreground, borderless game and synthetic DPI test contracts")


# 14.8.0: candidate-first decisions are in-memory (no new network scans);
# game session protection only suppresses optional switches.
assert "Func<NodeStats, bool>? additionalRequirement = null" in engine
assert "FindProfileCandidate(plannedPreset, plannedSettings, currentStats, candidates)" in engine
assert "n => LatencyImprovementEnough(currentStats, n)" in engine
assert "private bool IsProtectedGameActive()" in engine
assert "if (IsProtectedGameActive()) return true;" in engine
assert "currentStats.FailStreak >= _cfg.FailScansToSwitch" in engine
cfg = (root / "Source/ClashSmartWatchdog/AppConfig.cs").read_text(encoding="utf-8")
assert 'public string ProtectedGameProcesses { get; set; } = "";' in cfg
print("PASS: 14.8.0 passive opt-in game protection and candidate-first policy")


# 14.8.1 manual Gemini diagnosis must not run background Internet probes or
# change live routes. The existing --self-test verifies pure HTTP/DNS decisions.
gemini = (root / "Source/ClashSmartWatchdog/GeminiRuntimeProbe.cs").read_text(encoding="utf-8")
ui = (root / "Source/ClashSmartWatchdog/MainForm.cs").read_text(encoding="utf-8")
host = (root / "Source/ClashSmartWatchdog/AppHost.cs").read_text(encoding="utf-8")
assert 'GeminiRuntimeProbe.RunClassificationSelfTest()' in host
assert 'GeminiRuntimeProbe.ClassifyDnsAnswer' in diagnostics
service_center = (root / "Source/ClashSmartWatchdog/DnsCenterForm.cs").read_text(encoding="utf-8")
assert "GeminiRuntimeProbe.RunAsync(_engine.Api, _cancel.Token)" in service_center
assert "RunGeminiDiagnostics()" not in ui
assert 'Text = "Проверить пинг"' in ui and "MeasureNodeLatencyAsync(node, timeout.Token)" in ui
assert 'HttpCompletionOption.ResponseHeadersRead' in gemini
assert 'AllowAutoRedirect = false' in gemini and 'UseCookies = false' in gemini
assert 'new WebProxy("http://127.0.0.1:" + port)' in gemini
assert 'TimeSpan.FromSeconds(12)' in gemini and 'TimeSpan.FromSeconds(7)' in gemini
assert 'GetConfigsAsync(token)' in gemini and 'GetProxyAsync("Gemini", token)' in gemini
assert 'ClassifyHttpsStatus(403).Status == "WARN"' in gemini
assert '198.18.0.0/16' in gemini and 'Name = "Gemini · HTTPS"' in gemini
assert 'SetProxyAsync' not in gemini and 'PatchConfigsAsync' not in gemini and 'FlushDnsCacheAsync' not in gemini
print("PASS: manual Gemini DNS/HTTPS diagnostic is bounded, noninvasive and pure-classification tested")

# 14.8.2: Gemini can only be manually redirected, never by automatic Watchdog.
profile = (root / "Clash_Profile/02_SCRIPT_FINAL_V14_WATCHDOG.txt").read_text(encoding="utf-8")
assert 'name: "Gemini", type: "select", proxies: ["🔓 Без VPN", "Relay-сервера"]' in profile
assert '"default-selected": "🔓 Без VPN"' in profile
assert 'SetGeminiRouteFromUiAsync("Relay-сервера")' in ui
assert 'SetGeminiRouteFromUiAsync("🔓 Без VPN")' in ui
assert 'var confirmed = await _engine.Api.GetProxyAsync("Gemini", CancellationToken.None);' in ui
assert 'SetProxyAsync("Gemini", target, CancellationToken.None)' in ui
assert 'if (!group.All.Contains(target, StringComparer.Ordinal))' in ui
assert 'string.Equals(group.Now, "Relay-сервера"' in gemini
astracat = (root / "Clash_Profile/03_DNS_ASTRACAT_OPTIONAL_V14.yaml").read_text(encoding="utf-8")
assert astracat.count("https://dns.astracat.ru/dns-query") > 20
assert "https://geohide.ru/dns-query" not in astracat
default_dns = (root / "Clash_Profile/03_DNS_FINAL_V14.yaml").read_text(encoding="utf-8")
assert "https://geohide.ru/dns-query" in default_dns
print("PASS: 14.8.2 Gemini-only reversible fallback and isolated optional Astracat SmartDNS")

# A manually requested TCP/443 test must be short-lived, IPv4-only and guard
# against DNS answers that resolve to internal/reserved addresses.
assert 'ProbeDnsTargetsAsync(ipv4, token)' in gemini
assert 'TimeSpan.FromMilliseconds(1800)' in gemini
assert 'new TcpClient(AddressFamily.InterNetwork)' in gemini
assert 'Take(3).ToArray()' in gemini
assert 'b[0] == 198 && b[1] == 18' in gemini
assert 'b[0] == 10' in gemini and 'b[0] == 127' in gemini
print("PASS: 14.8.2 bounded opt-in TCP/443 SmartDNS reachability diagnosis")


# 14.8.2 isolated Gemini VPN-DNS option must not change the default GeoHide.
cloudflare_relay = (root / "Clash_Profile/03_DNS_GEMINI_RELAY_OPTIONAL_V14.yaml").read_text(encoding="utf-8")
assert cloudflare_relay.count("https://1.1.1.1/dns-query#Relay-сервера") == 50
assert "https://geohide.ru/dns-query" not in cloudflare_relay
assert "https://geohide.ru/dns-query" in default_dns
assert 'Status = open.Length > 0 ? "INFO" : "WARN"' in gemini
assert 'не передаёт TLS SNI gemini.google.com' in gemini
assert 'Направить трафик Gemini через Relay VPN? Выбор DNS останется прежним.' in ui
print("PASS: opt-in Cloudflare via Relay DNS alternative and nonmisleading TCP diagnostics")


# 14.8.2: active TUN adapter snapshot and RFC8484 DNS checks are
# read-only/manual-only, independently exercised by Windows --self-test.
tun = (root / "Source/ClashSmartWatchdog/TunIpv6Inspector.cs").read_text(encoding="utf-8")
doh = (root / "Source/ClashSmartWatchdog/DnsEndpointDiagnostics.cs").read_text(encoding="utf-8")
diag = (root / "Source/ClashSmartWatchdog/Diagnostics.cs").read_text(encoding="utf-8")
assert "TunIpv6Inspector.RunClassificationSelfTest()" in host
assert "DnsEndpointDiagnostics.RunClassificationSelfTest()" in host
assert "TunIpv6Inspector.Inspect(root)" in gemini
assert "TunIpv6Inspector.Inspect(live.RootElement)" in diag
assert 'Btn("DNS и доступ к сервисам")' in ui and "RunDnsEndpointDiagnostics()" not in ui
dns_center = (root / "Source/ClashSmartWatchdog/DnsCenterForm.cs").read_text(encoding="utf-8")
assert "DnsEndpointDiagnostics.CheckSelectedAsync" in dns_center
assert "NetworkInterface.GetAllNetworkInterfaces()" in tun
assert "GetIPProperties()" in tun and "ReadRuntimeIpv6" in tun
assert "Disable-NetAdapter" not in tun and "Set-DnsClient" not in tun
assert "PatchConfigsAsync" not in tun and "SetProxyAsync" not in tun
assert "api.DnsQueryAsync(new Uri(service.Url).Host" in doh and "PatchConfigsAsync" not in doh
assert "https://dns.geohide.ru/dns-query" in doh and "https://geohide.ru/dns-query" in doh
assert "https://dns.astracat.network/dns-query" in doh and "https://dns.commonnet.work/dns-query" not in doh
assert "https://dns.quad9.net/dns-query" in doh and "https://freedns.controld.com/p0" in doh
assert 'application/dns-message' in doh
assert 'BuildDnsQuery()' in doh and 'ParseDnsReply' in doh
assert "buffer = new byte[4097]" in doh and "timeout.CancelAfter(TimeSpan.FromSeconds(9))" in doh
assert "AllowAutoRedirect = false" in doh and "UseCookies = false" in doh
print("PASS: read-only TUN IPv6 diagnostics and bounded independent GeoHide/ASTRACAT RFC8484 checks")

# 14.8.2 GitHub source ZIP packaging must never install a stale source payload.
bootstrap = (root / "Scripts/Prepare-Source-Release.ps1").read_text(encoding="ascii")
start_here = (root / "START_HERE.cmd").read_text(encoding="ascii")
setup = (root / "Scripts/Run-Setup.ps1").read_text(encoding="ascii")
assert 'Scripts\\Run-Setup.ps1' in start_here
assert setup.index("Prepare-Source-Release.ps1") < setup.index("Install-V13.ps1")
assert "Preparation failed with exit code" in setup
assert "Installer failed with exit code" in setup
assert "Start-Transcript -Path $logFile" in setup
assert "ClashSmartWatchdogBackups" in setup
assert 'Tests\\critical-mechanics-sha256.json' in bootstrap
assert 'Get-FileHash -LiteralPath $file -Algorithm SHA256' in bootstrap
assert 'Add-Type -AssemblyName System.IO.Compression -ErrorAction Stop' in bootstrap
assert bootstrap.index('Add-Type -AssemblyName System.IO.Compression -ErrorAction Stop') < bootstrap.index('[IO.Compression.ZipArchiveMode]::Create')
assert '$zip.CreateEntry($entryName, [IO.Compression.CompressionLevel]::Optimal)' in bootstrap
assert 'SourceBundle content mismatch:' in bootstrap
assert '$sourceFiles = @(Get-ChildItem -LiteralPath $source -Recurse -File -Force' in bootstrap
assert "SourceBundle.zip" in bootstrap and "SHA256SUMS.txt" in bootstrap
assert 'Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256' in bootstrap
assert "version and release manifest disagree" in bootstrap
assert 'Scripts/Install-V13.ps1' not in bootstrap
print('PASS: branch checkout self-packages fresh sources before strict installer integrity preflight')

# Critical user-reported Windows 5.1 startup failure regression:
# do not evaluate automatic PSScriptRoot in a param default initializer.
assert "param([string]$PackageRoot = '')" in bootstrap
assert "param([string]$PackageRoot = (Split-Path -Parent $PSScriptRoot))" not in bootstrap
assert '$PackageRoot = Split-Path -Parent $PSScriptRoot' in bootstrap
assert "Get-ChildItem -LiteralPath $root -Recurse -File -Force" in bootstrap
assert '$newText = $oldText.Replace(' in bootstrap
print("PASS: PowerShell 5.1 START_HERE bootstrap root, CRLF and hidden files")

# 14.9.58: safe handling of missing DNS policies and a scope-limited rollback.
dns_rules = (root / "Source/ClashSmartWatchdog/RulesService.cs").read_text(encoding="utf-8")
dns_fixture = (root / "Source/ClashSmartWatchdog/RulesTransactionSelfTest.cs").read_text(encoding="utf-8")
assert 'RunDnsPlanningSelfTest()' in host
assert 'NewGeminiPolicyKeys' in dns_rules and 'Policy(globalDns' in dns_rules
scope = dns_rules.split('private static readonly string[] NewGeminiPolicyKeys', 1)[1].split(';', 1)[0]
assert '"+.gemini.google.com"' in scope and '"+.google.com"' not in scope and '"+.googleapis.com"' not in scope
assert 'PreserveResolverRoute(providerUrl, previous, profile.Targets)' in dns_rules
assert 'GoogleDnsRegressionException' in dns_rules and 'googleBefore == GoogleReachability.Reachable' in dns_rules
assert 'RestoreLastDnsAsync' in dns_center and 'OtherSettings(profile.RuntimeText)' in dns_rules
assert '("Google Search", "https://www.google.com/")' in doh
assert 'googleHttpsRegressionRollback' in dns_fixture and 'dnsUndoLastSuccess' in dns_fixture
print('PASS: 14.9.58 DNS ownership, narrow creation, route preservation and rollback contracts (static)')
