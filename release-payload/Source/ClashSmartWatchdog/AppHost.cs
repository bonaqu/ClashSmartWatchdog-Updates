using System.Text.Json;

namespace ClashSmartWatchdog;

internal sealed class AppHost : IDisposable
{
    private readonly CommandLine _cmd;
    private readonly Mutex _mutex;
    private readonly bool _ownsMutex;
    private AppConfig? _cfg;
    private AppLog? _log;
    private MihomoClient? _api;
    private SqliteStore? _store;
    private WatchdogEngine? _engine;
    private System.Threading.Timer? _supervisor;
    private readonly DateTime _startedUtc=DateTime.UtcNow;

    public AppHost(CommandLine cmd)
    {
        _cmd=cmd;
        _mutex=new Mutex(true,Paths.InstanceMutexName,out _ownsMutex);
    }

    public int Run()
    {
        if(!_ownsMutex && !_cmd.SelfTest && !_cmd.UiSelfTest && !_cmd.UiLoopSelfTest)
        {
            // The transactional installer launches --tray with a unique token.
            // A duplicate instance must FAIL explicitly, not exit 0 silently
            // and cause an unexplained 45-second UI readiness timeout.
            if (!string.IsNullOrWhiteSpace(_cmd.StartupToken))
            {
                WriteStartup("UI_FAILED", false,
                    "Installed startup probe could not acquire Watchdog mutex; another instance is still running.");
                return 13;
            }
            // A second scheduled/tray launch is background maintenance, NOT
            // a user asking to open the monitor. Raising SHOW_UI here stole
            // focus from fullscreen games whenever Scheduler retried startup.
            if (!_cmd.StartHidden)
            {
                try { File.WriteAllText(Path.Combine(Paths.Root, "SHOW_UI"), "show"); }
                catch { }
            }
            return 0;
        }

        _cfg=AppConfig.Load();
        _log=new AppLog();
        _log.Info("STARTUP",$"V{BuildInfo.Version} process starting; pid={Environment.ProcessId}; token={StartupToken()}");
        if (!string.IsNullOrWhiteSpace(AppConfig.LastLoadWarning))
            _log.Warn("CONFIG", "Startup continued even though normalized config could not be persisted: " + AppConfig.LastLoadWarning);
        WriteStartup("PROCESS_START", false, "Process created; UI not ready yet.");

        _api=new MihomoClient(_cfg);
        _store=new SqliteStore(_log);
        _engine=new WatchdogEngine(_cfg,_log,_api,_store);

        if(_cmd.SelfTest) return RunSelfTest();
        if(_cmd.UiSelfTest) return RunUiSelfTest();
        if(_cmd.UiLoopSelfTest) return RunUiLoopSelfTest();

        // A tray-resident application must NOT tie its message pump to Form visibility.
        // The Form overload implicitly shows a window; minimizing/hiding it in its
        // creation callbacks made initial message dispatch and WM_TIMER unreliable.
        // The unowned ApplicationContext keeps the message pump running until an
        // explicitly authorized form close or shutdown ends the context.
        using var context = new ApplicationContext();
        using var form=new MainForm(_engine,_log,_cmd.ResetUi,_cmd.StartHidden);
        form.FormClosed += (_, _) => context.ExitThread();
        _log.Info("STARTUP", $"MainForm constructed; handleCreated={form.IsHandleCreated}; trayReady={form.TrayReady}; startHidden={_cmd.StartHidden}");

        var uiReadySignaled = 0;
        void SignalUiReadyFromMessageLoop()
        {
            if (Interlocked.Exchange(ref uiReadySignaled, 1) != 0) return;

            var handleReady = form.IsHandleCreated && !form.IsDisposed;
            var trayReady = form.TrayReady;
            var ready = handleReady && trayReady;
            if (ready)
            {
                // Also works when the minimized hidden form never raises Shown.
                form.ArmUiTimersFromMessageLoop();
                ready = form.UiHeartbeatArmed;
            }
            _log.Info("STARTUP", $"UI message loop ready; handleReady={handleReady}; trayReady={trayReady}; heartbeatTimerArmed={form.UiHeartbeatArmed}; pid={Environment.ProcessId}; token={StartupToken()}");
            WriteStartup(ready ? "UI_READY" : "UI_FAILED", trayReady,
                ready ? "MainForm message loop, window handle and tray are ready." : "MainForm message loop started but UI/tray readiness check failed.");

            if (!ready)
            {
                Environment.Exit(12);
                return;
            }

            // ApplicationContext does not implicitly show the main form. For a normal
            // user launch, explicitly open the monitor after the first live UI callback;
            // for --tray, keep it entirely hidden until the user asks to open it.
            if (_cmd.UpdateReturn is { } updateReturn)
                _ = form.ReturnToUpdatesAsync(updateReturn, _cmd.StartupToken);
            else if (!_cmd.StartHidden)
                form.OpenFromStartup();
        }

        void QueueUiReadyProbe()
        {
            try { form.BeginInvoke((Action)SignalUiReadyFromMessageLoop); }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            {
                _log.Error("STARTUP", "Could not queue UI readiness probe: " + ex.Message);
                WriteStartup("UI_FAILED", false, "Could not queue a readiness callback on the MainForm message loop.");
                Environment.Exit(12);
            }
        }

        form.HandleCreated += (_, _) => QueueUiReadyProbe();
        form.Shown += (_, _) => _log.Info("STARTUP", $"UI Shown event observed; visible={form.Visible}; trayReady={form.TrayReady}");
        // The constructor can create the HWND *before* HandleCreated is
        // subscribed (for example when initializing tray/native controls).
        // In that case, waiting only for HandleCreated leaves startup.json at
        // PROCESS_START indefinitely while the engine heartbeat is READY.
        // Queue the probe unconditionally after ensuring the HWND exists;
        // any later HandleCreated event may queue a duplicate, but the
        // Interlocked uiReadySignaled gate makes the callback idempotent.
        var handleCreatedBeforeProbe = form.IsHandleCreated;
        _ = form.Handle;
        if (!form.IsHandleCreated)
            throw new InvalidOperationException("MainForm handle was not created for the tray message pump.");
        _log.Info("STARTUP", "Scheduling UI readiness callback; handleCreatedBeforeProbe=" + handleCreatedBeforeProbe);
        QueueUiReadyProbe();

        _engine.Start();
        _log.Info("STARTUP", "Engine start dispatched; entering WinForms message loop.");

        _supervisor=new System.Threading.Timer(_=>
        {
            try
            {
                var now = DateTime.UtcNow;
                var lastPublish = _engine?.LastPublishUtc ?? _startedUtc;
                if (!EngineHeartbeatSupervisor.ShouldRestart(_startedUtc, lastPublish, now)) return;
                var age = now - lastPublish;
                var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} SELF-HEAL stalled engine heartbeat {age.TotalSeconds:0}s\r\n";
                // Disk failures must NEVER suppress self-healing. Previously a
                // denied crash.log threw before Environment.Exit(42).
                EngineHeartbeatSupervisor.RecordBestEffort(Paths.CrashLog, line, Paths.EmergencyWrite);
                Environment.Exit(42);
            }
            catch (Exception ex)
            {
                Paths.EmergencyWrite("ENGINE-SUPERVISOR-FAIL " + ex.Message);
            }
        },null,30000,30000);
        _log.Info("UI-LOOP", $"Entering form-independent ApplicationContext message loop; hidden={_cmd.StartHidden}.");
        Application.Run(context);
        _log.Info("UI-LOOP", "Application.Run(context) returned; the UI message loop has stopped.");
        WriteStartup("UI_STOPPED", false, "Main window loop exited.");
        return 0;
    }

    private string StartupToken() =>
        string.IsNullOrWhiteSpace(_cmd.StartupToken) ? "normal-start" : _cmd.StartupToken;

    private void WriteStartup(string phase, bool trayReady, string detail)
    {
        try
        {
            Paths.AtomicWriteJson(Paths.Startup, new
            {
                pid = Environment.ProcessId,
                version = BuildInfo.Version,
                token = StartupToken(),
                phase,
                trayReady,
                timeUtc = DateTime.UtcNow,
                detail
            });
        }
        catch { }
    }

    private int RunUiLoopSelfTest()
    {
        var result = new Dictionary<string, object?>();
        var ready = false;
        try
        {
            using var context = new ApplicationContext();
            using var form = new MainForm(_engine!, _log!, resetUi: true, startHidden: true, suppressTray: false);
            form.FormClosed += (_, _) => context.ExitThread();
            using var timeout = new System.Windows.Forms.Timer { Interval = 15000 };
            using var sustainedProbe = new System.Windows.Forms.Timer { Interval = 700 };
            var finished = 0;
            var returnedFromMessageLoop = 0;
            var initialLoopSeen = false;
            var initialProbeCompleted = 0;
            var probeTicks = 0;
            var connectionsStressPassed = false;
            var responsiveLayoutPassed = false;
            var nodeSelectionPersistencePassed = false;
            var settingsEditorCancelPassed = false;
            var settingsInlinePassed = false;
            var uiPolishPassed = false;
            var hiddenDialogSafetyPassed = false;
            var hiddenChartSafetyPassed = false;
            var chartHistoryPassed = false;
            Task<string>? historyLoad = null;
            var chartRenderingPassed = false;
            var onboardingLayoutPassed = false;
            var trayOpenCommandWorks = false;

            // An independent watchdog is essential: if the STA message loop stalls,
            // WinForms.Timer itself cannot diagnose or terminate its own failure.
            // This timer is ONLY used by the isolated staged self-test process.
            using var hardTimeout = new System.Threading.Timer(_ =>
            {
                if (Volatile.Read(ref returnedFromMessageLoop) != 0) return;
                try
                {
                    // Do not read UI controls from the worker thread.
                    var diagnostic = new Dictionary<string, object?>
                    {
                        ["version"] = BuildInfo.Version,
                        ["timeUtc"] = DateTime.UtcNow,
                        ["dataRoot"] = Paths.Root,
                        ["phase"] = Volatile.Read(ref finished) == 0 ? "ui-message-loop-stalled" : "ui-loop-clean-exit-stalled",
                        ["sustainedUiPulses"] = form.UiPulseCount,
                        ["savedUiHeartbeats"] = form.UiHeartbeatSavedCount,
                        ["ok"] = false,
                        ["error"] = "Independent staged UI watchdog expired before the WinForms loop completed. Inspect staged data/watchdog.log and crash.log."
                    };
                    WriteSelfTestResult(diagnostic);
                }
                catch (Exception ex)
                {
                    Paths.EmergencyWrite("UI-LOOP-SELFTEST independent watchdog: " + ex);
                }
                // The installer must receive a definitive FAIL and preserve its logs.
                Environment.Exit(124);
            }, null, 22000, Timeout.Infinite);

            void Finish(bool ok, string detail)
            {
                if (Interlocked.Exchange(ref finished, 1) != 0) return;
                ready = ok;
                timeout.Stop();
                sustainedProbe.Stop();
                result["version"] = BuildInfo.Version;
                result["timeUtc"] = DateTime.UtcNow;
                result["dataRoot"] = Paths.Root;
                result["uiLoopReady"] = initialLoopSeen;
                result["sustainedUiPulses"] = form.UiPulseCount;
                result["savedUiHeartbeats"] = form.UiHeartbeatSavedCount;
                result["heartbeatTimerArmed"] = form.UiHeartbeatArmed;
                result["uiHeartbeatPersisted"] = form.UiHeartbeatSavedCount > 0 && File.Exists(Paths.UiRuntime);
                result["trayOpenCommandWorks"] = trayOpenCommandWorks;
                result["connectionsStressPassed"] = connectionsStressPassed;
                result["responsiveLayoutPassed"] = responsiveLayoutPassed;
                result["nodeSelectionPersistencePassed"] = nodeSelectionPersistencePassed;
                result["settingsEditorCancelPassed"] = settingsEditorCancelPassed;
                result["settingsInlinePassed"] = settingsInlinePassed;
                result["uiPolishPassed"] = uiPolishPassed;
                result["hiddenDialogSafetyPassed"] = hiddenDialogSafetyPassed;
                result["hiddenChartSafetyPassed"] = hiddenChartSafetyPassed;
                result["chartHistoryPassed"] = chartHistoryPassed;
                result["chartRenderingPassed"] = chartRenderingPassed;
                result["onboardingLayoutPassed"] = onboardingLayoutPassed;
                result["handleCreated"] = form.IsHandleCreated;
                result["trayConfigured"] = form.TrayReady;
                result["contextOwnedLoop"] = true;
                result["startHidden"] = true;
                result["detail"] = detail;
                result["ok"] = ok;
                _log!.Info("UI-LOOP-SELFTEST", $"Final gates: pulses={form.UiPulseCount}; saved={form.UiHeartbeatSavedCount > 0 && File.Exists(Paths.UiRuntime)}; connections={connectionsStressPassed}; responsive={responsiveLayoutPassed}; nodeSelection={nodeSelectionPersistencePassed}; settingsModal={settingsEditorCancelPassed}; inlineSettings={settingsInlinePassed}; pass={ok}");
                WriteSelfTestResult(result);
                form.RequestSelfTestExit();
            }

            void InitialProbe()
            {
                // HWND can exist before HandleCreated event registration. Also
                // keep the staged self-test callback idempotent if re-created.
                if (Interlocked.Exchange(ref initialProbeCompleted, 1) != 0) return;
                initialLoopSeen = form.IsHandleCreated && !form.IsDisposed && form.TrayReady;
                if (initialLoopSeen)
                {
                    form.ArmUiTimersFromMessageLoop();
                    initialLoopSeen = form.UiHeartbeatArmed;
                }
                if (!initialLoopSeen)
                {
                    Finish(false, "The first UI callback ran, but the MainForm handle or tray configuration was not ready.");
                    return;
                }
                if (!Paths.IsDefaultRoot && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true")
                    historyLoad = Task.Run(() => ChartHistoryQuery.ExerciseLoadAsync(form, _engine!));
                sustainedProbe.Start();
            }

            void QueueProbe()
            {
                try { form.BeginInvoke((Action)InitialProbe); }
                catch (Exception ex) { Finish(false, "Could not queue UI-loop probe: " + ex.Message); }
            }

            // Regression fixture: deliberately create the HWND *before*
            // subscribing, matching the real 14.8.2 installation failure.
            // Unlike older tests, this must pass without HandleCreated firing
            // again after the handler has been registered.
            _ = form.Handle;
            form.HandleCreated += (_, _) => QueueProbe();
            if (!form.IsHandleCreated)
                throw new InvalidOperationException("Staged MainForm handle creation failed.");
            // Exercise the same unconditional message-loop scheduling used
            // by installed --tray startup. No dependency on HandleCreated firing
            // after its handler was registered.
            QueueProbe();
            sustainedProbe.Tick += (_, _) =>
            {
                if (!initialLoopSeen) return;
                probeTicks++;
                if (probeTicks < 3) return;
                if (historyLoad != null)
                {
                    if (!historyLoad.IsCompleted) return;
                    if (!historyLoad.IsCompletedSuccessfully)
                    {
                        Finish(false, "History load fixture failed: " + historyLoad.Exception);
                        return;
                    }
                    result["historyLoad"] = historyLoad.Result;
                }

                // Wait for independent UI pulse AND disk persistence. On slow disks, wait
                // several probe intervals rather than producing another avoidable false fail.
                var pulses = form.UiPulseCount;
                var saved = form.UiHeartbeatSavedCount > 0 && File.Exists(Paths.UiRuntime);
                if (probeTicks == 1 || probeTicks == 4)
                    _log!.Info("UI-LOOP-SELFTEST", $"Sustained probe #{probeTicks}; pulses={pulses}; persisted={saved}; hidden={!form.Visible}.");
                if ((pulses < 2 || !saved) && probeTicks < 11) return;

                // Exercise the real hidden -> visible MainForm code path, then hide again.
                var opened = form.ExerciseTrayOpenForSelfTest();
                trayOpenCommandWorks = opened;
                if (opened)
                {
                    try
                    {
                        chartHistoryPassed = ChartHistoryQuery.ExerciseHistoryQueryForSelfTest(_engine!.Store);
                        chartRenderingPassed = TimeSeriesPanel.ExerciseRenderingForSelfTest();
                        using (var tutorial = new OnboardingForm(() => { }))
                            onboardingLayoutPassed = tutorial.ExerciseResponsiveLayoutForSelfTest();
                        responsiveLayoutPassed = form.ExerciseResponsiveLayoutForSelfTest();
                        connectionsStressPassed = form.ExerciseConnectionsStressForSelfTest();
                        nodeSelectionPersistencePassed = form.ExerciseManualNodeSelectionForSelfTest();
                        settingsEditorCancelPassed = form.ExerciseSettingsEditorCancelForSelfTest();
                        settingsInlinePassed = form.ExerciseQuickSettingsInlineForSelfTest();
                        uiPolishPassed = form.ExerciseUiPolishForSelfTest();
                    }
                    catch (Exception ex) { _log!.Error("UI-LOOP-SELFTEST", "Connections stress test failed: " + ex); }
                    finally { form.HideAfterSelfTestOpen(); }
                    // This is the actual production tray-hide path. Tooltips
                    // must be disabled, and passive modal alerts forbidden.
                    hiddenDialogSafetyPassed = form.ExerciseHiddenDialogSafetyForSelfTest();
                    hiddenChartSafetyPassed = form.ExerciseHiddenChartSafetyForSelfTest();
                }
                var ok = pulses >= 2 && saved && opened && connectionsStressPassed &&
                    responsiveLayoutPassed && nodeSelectionPersistencePassed && settingsEditorCancelPassed && settingsInlinePassed && uiPolishPassed &&
                    hiddenDialogSafetyPassed && hiddenChartSafetyPassed &&
                    chartHistoryPassed && chartRenderingPassed && onboardingLayoutPassed;
                Finish(ok, ok
                    ? "UI heartbeat, tray, responsive layout, 5000 connections, stable proxy selection and settings modal cancel passed."
                    : $"Sustained UI failure: pulses={pulses}, persisted={saved}, trayOpen={opened}, connectionsStress={connectionsStressPassed}, responsiveLayout={responsiveLayoutPassed}, nodeSelection={nodeSelectionPersistencePassed}, settingsModal={settingsEditorCancelPassed}, settingsInline={settingsInlinePassed}, hiddenDialogs={hiddenDialogSafetyPassed}, hiddenCharts={hiddenChartSafetyPassed}, layoutDetail={form.LastResponsiveLayoutFailure}.");
            };
            timeout.Tick += (_, _) => Finish(false, "Timed out waiting for sustained hidden WinForms responsiveness.");
            timeout.Start();
            _log!.Info("UI-LOOP-SELFTEST", "Entering Application.Run(context) with a never-shown MainForm.");
            Application.Run(context);
            Volatile.Write(ref returnedFromMessageLoop, 1);
            if (!ready && !File.Exists(_cmd.JsonOut))
            {
                // Only create an early-exit report if Finish() never saved one.
                // Do not overwrite the original failing gate details with a generic
                // message when Finish(false) deliberately closed the MainForm.
                WriteSelfTestResult(new Dictionary<string, object?>
                {
                    ["version"] = BuildInfo.Version,
                    ["timeUtc"] = DateTime.UtcNow,
                    ["dataRoot"] = Paths.Root,
                    ["phase"] = "ui-loop-ended-early",
                    ["sustainedUiPulses"] = form.UiPulseCount,
                    ["savedUiHeartbeats"] = form.UiHeartbeatSavedCount,
                    ["ok"] = false,
                    ["error"] = "The staged MainForm message loop exited before UI responsiveness and tray-open verification completed."
                });
            }
            return ready ? 0 : 8;
        }
        catch (Exception ex)
        {
            result["version"] = BuildInfo.Version;
            result["timeUtc"] = DateTime.UtcNow;
            result["dataRoot"] = Paths.Root;
            result["uiLoopReady"] = false;
            result["trayConfigured"] = false;
            result["startHidden"] = true;
            result["ok"] = false;
            result["error"] = ex.ToString();
            WriteSelfTestResult(result);
            try { _log?.Error("UI-LOOP-SELFTEST", ex.ToString()); } catch { }
            return 9;
        }
    }

    private int RunUiSelfTest()
    {
        var result = new Dictionary<string, object?>();
        try
        {
            using var form = new MainForm(_engine!, _log!, resetUi: true, startHidden: true, suppressTray: true);
            form.CreateControl();
            _ = form.Handle;
            form.PerformLayout();
            using var dnsCenter = new DnsCenterForm(_engine!, _log!);
            var updateActionsPassed = UpdateCenterForm.ExerciseActionsForSelfTest(_cfg!, _log!);
            var processRulesPassed = form.ExerciseProcessRuleForSelfTest();
            dnsCenter.CreateControl(); _ = dnsCenter.Handle; dnsCenter.PerformLayout();
            result["updateAndDnsScreensConstructed"] = true;

            // Preserve per-gate evidence in the installer logs; never reduce
            // another failed UI construction to a context-free "ok:false".
            var constructionChecks = form.ConstructionChecks;
            var speedTimestampPassed = MainForm.NodeGridSignatureSelfTest();
            var dnsComparisonPassed = dnsCenter.ExerciseComparisonForSelfTest();
            var manualSpeedPassed = _engine!.ExerciseManualSpeedForSelfTestAsync().GetAwaiter().GetResult();
            var gridTipSchedulingPassed = form.ExerciseGridTipSchedulingForSelfTest();
            var menuTipSchedulingPassed = DelayedMenuTips.RunSelfTest();
            var ready = constructionChecks.Values.All(passed => passed) && speedTimestampPassed && dnsComparisonPassed && manualSpeedPassed && gridTipSchedulingPassed && menuTipSchedulingPassed && updateActionsPassed && processRulesPassed;
            result["updateActionsPassed"] = updateActionsPassed;
            result["processRulesPassed"] = processRulesPassed;
            result["speedTimestampPassed"] = speedTimestampPassed;
            result["dnsComparisonPassed"] = dnsComparisonPassed;
            result["manualSpeedPassed"] = manualSpeedPassed;
            result["gridTipSchedulingPassed"] = gridTipSchedulingPassed;
            result["menuTipSchedulingPassed"] = menuTipSchedulingPassed;
            result["constructionChecks"] = constructionChecks;
            result["failedConstructionChecks"] = constructionChecks
                .Where(check => !check.Value).Select(check => check.Key).ToArray();
            result["version"] = BuildInfo.Version;
            result["timeUtc"] = DateTime.UtcNow;
            result["dataRoot"] = Paths.Root;
            result["uiConstructed"] = true;
            result["trayConfigured"] = form.TrayReady;
            result["pageCount"] = form.ConstructionPageCount;
            result["simpleSettingsRows"] = form.ConstructionSimpleSettingsRows;
            result["allSettingsRows"] = form.ConstructionAllSettingsRows;
            result["ok"] = ready;
            WriteSelfTestResult(result);
            return ready ? 0 : 6;
        }
        catch (Exception ex)
        {
            result["version"] = BuildInfo.Version;
            result["timeUtc"] = DateTime.UtcNow;
            result["dataRoot"] = Paths.Root;
            result["uiConstructed"] = false;
            result["trayConfigured"] = false;
            result["ok"] = false;
            result["error"] = ex.ToString();
            WriteSelfTestResult(result);
            try { _log?.Error("UI-SELFTEST", ex.ToString()); } catch { }
            return 7;
        }
    }

    private void WriteSelfTestResult(Dictionary<string, object?> result)
    {
        var json = JsonSerializer.Serialize(result, JsonOptions.Pretty);
        if (!string.IsNullOrWhiteSpace(_cmd.JsonOut))
        {
            var parent = Path.GetDirectoryName(_cmd.JsonOut);
            if (!string.IsNullOrWhiteSpace(parent)) Directory.CreateDirectory(parent);
            File.WriteAllText(_cmd.JsonOut, json, new System.Text.UTF8Encoding(false));
        }
        else
        {
            Console.WriteLine(json);
        }
    }

    private int RunSelfTest()
    {
        var result=new Dictionary<string,object?>();
        try
        {
            var tests=Diagnostics.RunAllAsync(_engine!,CancellationToken.None,false).GetAwaiter().GetResult();
            result["version"] = BuildInfo.Version;
            result["timeUtc"] = DateTime.UtcNow;
            result["dataRoot"] = Paths.Root;
            result["tests"] = tests;
            // Pure fixture: no Google request and no real controller mutation.
            // Guard the Fake-IP vs real-answer interpretation and HTTP statuses.
            var geminiClassification = GeminiRuntimeProbe.RunClassificationSelfTest();
            var tunIpv6Classification = TunIpv6Inspector.RunClassificationSelfTest();
            var dohClassification = DnsEndpointDiagnostics.RunClassificationSelfTest();
            var dnsPlanning = RulesTransactionSelfTest.RunDnsPlanningSelfTest();
            result["geminiClassification"] = geminiClassification;
            result["tunIpv6Classification"] = tunIpv6Classification;
            result["dohClassification"] = dohClassification;
            result["dnsPlanning"] = dnsPlanning;
            result["ok"] = tests.All(x => x.Status != "FAIL") &&
                           geminiClassification && tunIpv6Classification && dohClassification && dnsPlanning;
            WriteSelfTestResult(result);
            return tests.Any(x => x.Status == "FAIL") ||
                   !geminiClassification || !tunIpv6Classification || !dohClassification || !dnsPlanning ? 4 : 0;
        }
        catch(Exception ex)
        {
            result["version"] = BuildInfo.Version;
            result["timeUtc"] = DateTime.UtcNow;
            result["dataRoot"] = Paths.Root;
            result["ok"] = false;
            result["error"] = ex.ToString();
            WriteSelfTestResult(result);
            return 5;
        }
    }

    public void Dispose()
    {
        try{_supervisor?.Dispose();}catch{}
        try{_engine?.Dispose();}catch{}
        try{_store?.Dispose();}catch{}
        try{_api?.Dispose();}catch{}
        if(_ownsMutex){try{_mutex.ReleaseMutex();}catch{}}
        _mutex.Dispose();
    }
}
