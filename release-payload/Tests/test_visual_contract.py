#!/usr/bin/env python3
"""Independent structural regression tests for the actual 14.3.22 WinForms UI.
Not a substitute for .NET compilation, Windows layout, or human interaction.
"""
from pathlib import Path
import re
root = Path(__file__).resolve().parents[1]
form = (root / 'Source/ClashSmartWatchdog/MainForm.cs').read_text(encoding='utf-8')
preflight = (root / 'Scripts/Preflight-V13.ps1').read_text('ascii')

checks = {
    'sidebar spans full height': r'_fullView\.SetRowSpan\(_sidebar,\s*2\)',
    'header on content side': r'_fullView\.Controls\.Add\(_header,\s*1,\s*0\)',
    'pages on content side': r'_fullView\.Controls\.Add\(_body,\s*1,\s*1\)',
    'scrollable overview': r'p\.AutoScroll\s*=\s*true;',
    'overview quick controls': r'_dashboardRoot\.Controls\.Add\(BuildDashboardQuickSettings\(\),\s*0,\s*3\)',
    'five stable metric columns': r'cards\.ColumnCount\s*=\s*5|ColumnCount\s*=\s*5,',
    'quick preset applies': r'_engine\.ChangePreset\(key\)',
    'quick node pins through engine': r'_engine\.SetManualNodeAsync\(snapshot\.ManagedGroup, option\.Key, CancellationToken\.None\)',
    'quick node checks membership': r'snapshot\.Nodes\.Any\(x\s*=>\s*x\.Name\s*==\s*option\.Key\)',
    'quick traffic uses existing controller': r'ApplyUnmatchedSelectionAsync\(_dashboardTrafficCombo\.SelectedIndex\s*==\s*1\)',
    'mode cards clickable': r'WireModeCardClick\(_autoModeCard',
    'mode change not fake': r'WireModeCardClick\(_manualModeCard',
    'manual mode shows proper status': r'SetNodeModeCardSelected\(_manualModeCard, manualActive\)',
    'manual choice requires confirmation': r'MessageBoxButtons\.YesNo',
    'manual pin engine unchanged': r'_engine\.SetManualNodeAsync\(group, node, CancellationToken\.None\)',
    'safe settings editor': r'OpenSettingEditor\(grid, rowIndex, valueIndex, valueIndex\)',
    'settings grid no native edit': r'grid\.EditMode\s*=\s*DataGridViewEditMode\.EditProgrammatically;',
    'dark owner-drawn event header': r'_events\.DrawColumnHeader\s*\+=',
    'dark owner-drawn event body': r'_events\.DrawSubItem\s*\+=',
    'DPI scale rerender': r'DpiChanged\s*\+=',
    'window timer driven by UI': r'ArmUiTimersFromMessageLoop\(',
}
missing = [name for name, pattern in checks.items() if not re.search(pattern, form)]
assert not missing, 'Missing visual/functional contracts: ' + ', '.join(missing)
assert '_fullView\\.Controls\\.Add\\(_header,\\s*1,\\s*0\\)' in preflight
assert '_fullView\\.SetRowSpan\\(_sidebar,\\s*2\\)' in preflight
for contract in ('BuildDashboardQuickSettings', 'PinDashboardNodeAsync', 'WireModeCardClick'):
    assert contract in preflight, f'Preflight missing required UI action: {contract}'

# Deliberately corrupt each key contract and ensure the independent check fails.
mutations = [
    ('_fullView.SetRowSpan(_sidebar, 2)', '_fullView.SetRowSpan(_sidebar, 1)', 'sidebar spans full height'),
    ('_engine.ChangePreset(key)', '/* no action */', 'quick preset applies'),
    ('WireModeCardClick(_manualModeCard', '/* disconnected mode */ ( _manualModeCard', 'mode change not fake'),
    ('_events.DrawColumnHeader +=', '/* no native dark header */', 'dark owner-drawn event header'),
]
for original, replacement, target in mutations:
    assert original in form, original
    damaged = form.replace(original, replacement, 1)
    assert not re.search(checks[target], damaged), 'Mutation escaped visual guard: ' + target
print('PASS: 14.3.21 visual shell, live quick actions, dark events, manual modes, mutation guards')

# V14.3.22: compile-scope and narrow-window regressions that slipped through
# the lexical audit in V14.3.21. These source checks complement Windows UI tests.
hardening = {
    'settings tabs held on form': r'private\s+DarkTabHost\?\s+_settingsTabs\s*;',
    'settings editor reads form field': r'_settingsTabs\s+is\s+null\s*\|\|\s*_settingsTabs\.SelectedIndex',
    'settings tabs field assigned': r'_settingsTabs\s*=\s*tabs;',
    'proxy scroll host': r'_proxyScrollHost\s*=\s*scrollHost;',
    'proxy minimum content': r'Math\.Max\(LogicalToDeviceUnits\(690\)',
    'proxy root docks to top for scrolling': r'Dock\s*=\s*DockStyle\.Top,\s*ColumnCount\s*=\s*1,\s*RowCount\s*=\s*6',
    'settings command bar has no native white scrollbar': r'WrapContents\s*=\s*true,[\s\S]{0,240}?AutoScroll\s*=\s*false',
    'metric captions narrow enough': r'"speed"\s*=>\s*compactMetrics\s*\?\s*"Скорость"',
    'metric font small on narrow layouts': r'compactMetrics\s*\?\s*_metricFontCompact\s*:\s*_metricFontNormal',
    'error handling for route UI': r'RunUiActionSafelyAsync\("Smart route"',
    'Windows stage exercises proxy layout': r'if\s*\(key\s*==\s*"nodes"\s*&&',
    'Windows stage exercises settings layout': r'if\s*\(key\s*==\s*"settings"\s*&&',
}
for name, pattern in hardening.items():
    assert re.search(pattern, form), f'Missing V14.3.22 guard: {name}'
assert not re.search(r'\bDarkTabHost\?\s+settingsTabs\s*=', form), 'Legacy local settingsTabs reintroduced'
nodes_block = form.split('private void BuildNodes()', 1)[1].split('private static void WireModeCardClick', 1)[0]
assert 'scrollHost.Controls.Add(root);' in nodes_block
assert 'p.Controls.Add(root);' not in nodes_block, 'WinForms reparented proxy root out of scroll host'
assert 'AutoEllipsis = false' in nodes_block, 'Mode cards still truncate explanation'
assert 'bannerLayout.RowStyles.Add' in nodes_block, 'Proxy status rows must have explicit height'
assert 'ReferenceEquals(_proxyLayout.Parent, _proxyScrollHost)' in form
assert 'grid.CellMouseEnter += (_, e) =>' in form
# Previously, 880x580 inspected only the shell. All pages must now be
# visited inside each viewport iteration, and both manual action buttons
# must be brought physically into view by the real scroll host.
responsive = form.split('internal bool ExerciseResponsiveLayoutForSelfTest()', 1)[1].split('internal int ConstructionPageCount', 1)[0]
assert responsive.index('foreach (var logical') < responsive.index('foreach (var key in') < responsive.index('if (key == "nodes")')
assert 'viewport.IntersectsWith(pinRect)' in responsive
assert 'viewport.IntersectsWith(autoRect)' in responsive
assert '_proxyScrollHost.AutoScrollPosition = new Point(0, _proxyLayout.Height);' in responsive
# The settings root must also stay inside the dark scroll container.
settingsBuild = form.split('private void BuildSettings()', 1)[1].split('private void BuildLogs()', 1)[0]
assert 'scrollHost.Controls.Add(root);' in settingsBuild
assert 'p.Controls.Add(root);' not in settingsBuild, 'Settings root escaped scroll container'
assert 'DarkNativeTheme.Apply(scrollHost);' in settingsBuild
assert 'settingsViewport.IntersectsWith(gridRect)' in responsive
assert '_settingsScrollHost.AutoScrollPosition = new Point(0, _settingsLayout.Height);' in responsive
# Settings dialogs must remain resizable at high DPI and wrap explanations.
editor = form.split('private void OpenSettingEditor(', 1)[1].split('private bool TryConvertSettingValue(', 1)[0]
assert 'FormBorderStyle = FormBorderStyle.Sizable' in editor
assert 'AutoEllipsis = false' in editor
assert 'layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100))' in editor
assert 'Tip(description, description.Text)' in editor and 'Text = SettingDescription(pd)' in editor
# Opening the settings editor must be a REAL staged modal UI-loop test,
# never a static check for the presence of a method name.
apphost = (root / 'Source/ClashSmartWatchdog/AppHost.cs').read_text(encoding='utf-8')
assert 'ExerciseSettingsEditorCancelForSelfTest()' in apphost
assert 'settingsEditorCancelPassed &&' in apphost and 'chartHistoryPassed;' in apphost
assert 'result["settingsEditorCancelPassed"] = settingsEditorCancelPassed' in apphost
assert 'internal bool ExerciseSettingsEditorCancelForSelfTest()' in form
modal_test = form.split('internal bool ExerciseSettingsEditorCancelForSelfTest()', 1)[1].split('internal int ConstructionPageCount', 1)[0]
assert 'OpenSettingEditor(_settingsSummary, rowIndex, 1, 1, modal =>' in modal_test
assert 'DialogResult.Cancel' in modal_test
assert 'dialog.Shown += (_, _) => onDialogShownForSelfTest(dialog)' in form
assert 'originalPreset, _engine.Config.Preset' in modal_test
assert 'originalDirty == _settingsDirty' in modal_test
assert '"Editor action failed: " + ex' in form
# All responsive breakpoints are authored in logical 96-DPI units,
# never compared raw against the physical pixel width at 125%-200%.
responsiveTables = form.split('private void AdjustResponsiveTables(int pageWidth)', 1)[1].split('private void BuildTray(', 1)[0]
assert 'pageWidth < Px(760)' in responsiveTables and 'pageWidth < Px(940)' in responsiveTables
assert 'FitSettingsColumns(_settingsSummary, simpleMode: true);' in responsiveTables
assert 'FitSettingsColumns(_settingsAll, simpleMode: false);' in responsiveTables
assert 'var showGroup = available >= Px(690);' in form
assert 'var showHelp = available >= Px(780);' in form
assert 'MinimumWidth = Px(170)' in responsiveTables
assert 'Math.Max(Px(420), w - sidebarWidth - Px(28))' in form
# Navigating back to Proxy must show the page header rather than retaining
# the previous bottom-scroll position and hiding all mode-card headings.
showPage = form.split('private void ShowPage(string key)', 1)[1].split('private void RefreshUi()', 1)[0]
assert 'if (key == "nodes" && previousKey != "nodes")' in showPage
assert '_proxyScrollHost.AutoScrollPosition = Point.Empty;' in showPage
assert 'var narrowPage = pageWidth < 760;' not in responsiveTables

for original, broken, name in [
    ('_settingsTabs = tabs;', '// lost tab reference', 'settings tabs field assigned'),
    ('_proxyScrollHost = scrollHost;', '// no scroll', 'proxy scroll host'),
    ('Math.Max(LogicalToDeviceUnits(690)', 'Math.Min(LogicalToDeviceUnits(690)', 'proxy minimum content'),
    ('"speed" => compactMetrics ? "Скорость"', '"speed" => compactMetrics ? "Последняя скорость"', 'metric captions narrow enough'),
]:
    assert original in form, original
    assert not re.search(hardening[name], form.replace(original, broken, 1)), f'Negative guard missed: {name}'
print('PASS: V14.3.22 scope, scroll, metrics, exception safety, and negative mutation checks')

# Experimental WinApp UIA must never report green when proxy/settings navigation
# failed. The screenshot matrix must not count a capture of the previous page.
winapp_gate = (root / '.github/scripts/Verify-WinApp-UI.ps1').read_text(encoding='utf-8')
matrix_gate = (root / '.github/scripts/Capture-WindowMatrix.ps1').read_text(encoding='utf-8')
assert '$report.passed = [bool]($report.search -and $report.onboardingSkipped -and' in winapp_gate
assert '$report.advancedMode -and $report.compactMode -and' in winapp_gate
assert '$report.expandedAfterCompact -and $report.proxyPage -and $report.settingsPage)' in winapp_gate
assert 'if (-not $report.passed)' in winapp_gate and '$report.failure = [string]$_' in winapp_gate
assert 'Invoke-MatrixPage $label' in matrix_gate
assert 'if (-not $invoked)' in matrix_gate and 'continue' in matrix_gate
assert '$entry.proxyCapture -and $entry.settingsCapture' in matrix_gate
assert 'GetDpiForWindow($handle)' in matrix_gate
print('PASS: WinApp UIA navigation failures cannot masquerade as valid screenshot gates')

# Dark native window chrome must cover onboarding and settings modal dialogs,
# not only the main application. Prevent a regression to white title bars.
onboarding = (root / 'Source/ClashSmartWatchdog/OnboardingForm.cs').read_text(encoding='utf-8')
dark_controls = (root / 'Source/ClashSmartWatchdog/DarkUiControls.cs').read_text(encoding='utf-8')
assert 'DarkTitleBar.Apply(this);' in onboarding
assert 'DarkTitleBar.Apply(dialog);' in form
assert 'form.HandleCreated += (_, _) => ApplyCaption(form);' in dark_controls
assert 'DarkTitleBar.ApplyCaption(this);' in form
assert 'DwmApi.DwmSetWindowAttribute(form.Handle, 35' in dark_controls
assert 'DwmApi.DwmSetWindowAttribute(form.Handle, 20' in dark_controls
assert 'DwmApi.DwmSetWindowAttribute(form.Handle, 19' in dark_controls
print('PASS: dark DWM title bar covers onboarding and settings editor modal')

# .NET 10 WinForms native dark mode must be active before constructing any UI.
# This fixes OS-painted white ComboBox arrows and scrollbars without replacing
# keyboard-accessible Win32 controls with fragile hand-painted surrogates.
entry = (root / 'Source/ClashSmartWatchdog/Program.cs').read_text(encoding='utf-8')
assert 'Application.SetColorMode(SystemColorMode.Dark);' in entry
assert entry.index('Application.SetColorMode(SystemColorMode.Dark);') < entry.index('using var app = new AppHost(options);')
assert 'Application.SetColorMode(SystemColorMode.Dark);' not in entry.replace(
    'Application.SetColorMode(SystemColorMode.Dark);', '/* dark mode disabled */', 1)
print('PASS: native dark .NET 10 UI mode configured before creating WinForms')

# After enabling native WinForms dark mode, stock FlatStyle.Flat buttons may
# acquire bright system strokes. Watchdog controls must preserve its subdued
# border while keeping Button semantics for accessibility and automation.
darkbuttons = (root / 'Source/ClashSmartWatchdog/DarkUiControls.cs').read_text(encoding='utf-8')
assert 'internal class DarkFlatButton : Button' in darkbuttons
assert 'appearance.BorderColor.IsEmpty ? DarkUiPalette.Border : appearance.BorderColor;' in darkbuttons
assert 'UiCorners.Draw(e.Graphics, ClientRectangle, LogicalToDeviceUnits(6), fill, border, appearance.BorderSize);' in darkbuttons
assert 'base.OnMouseDown(e);' in darkbuttons and 'base.OnMouseUp(e);' in darkbuttons
assert 'var button = new DarkFlatButton' in darkbuttons
assert form.count('var b = new DarkFlatButton') == 3
assert form.count('var b = new Button') == 0
print('PASS: stable dark nav/mode/action button borders retain WinForms Button semantics')

# Passive status presentation replaces routine status balloons. The optional
# GitHub update check may notify about a new release when the tray is visible.
status = (root / 'Source/ClashSmartWatchdog/StatusPresentation.cs').read_text(encoding='utf-8')
assert form.count('ShowBalloonTip(') == 1
assert 'if (_tray.Visible) _tray.ShowBalloonTip(' in form
assert 'ShowBalloonIfAllowed(' not in form
assert 'WindowsNotificationPolicy' not in form
assert 'OnSwitched(' not in form and 'OnLogEventAdded(' not in form
assert 'StatusPresentation.RunSelfTest()' in form
assert 'StatusPresentation.Describe(s)' in form
assert 'new ToolStripLabel("○ Watchdog: запуск...")' in form
assert '_trayStatusHeader.ForeColor = signal.Color;' in form
assert '_trayNetworkHeader.ForeColor = network.Color;' in form
assert '_tray.Icon = newIcon;' in form
assert 'IconFactory.Make(signal, done, total)' in form
assert 'internal static StatusSignal Describe(EngineSnapshot s)' in status
assert 'if (!s.ApiOnline)' in status
assert 'TraySignalKind.Healthy, "Соединение стабильно"' in status
assert 'TraySignalKind.Warning, "Нода нестабильна"' in status
assert 'using var icon = IconFactory.Make(signal, 1, 3);' in status
assert '"ShowSwitchNotifications"' in form  # legacy fields hidden from settings
assert 'p.Name is not ("ShowSwitchNotifications" or "ShowProviderNotifications" or "EnableTrueGlobalModeButton")' in form
assert 'private readonly DarkFlatButton _back = new();' in onboarding
assert 'private readonly DarkFlatButton _next = new();' in onboarding
assert 'private readonly DarkFlatButton _skip = new();' in onboarding
print('PASS: accessible tray/window status iconography and optional update notification')

# Multi-week history must not truncate to the oldest LIMIT 5000 records.
# Chart queries must use an independent reader and preserve raw observation counts.
history = (root / 'Source/ClashSmartWatchdog/ChartHistoryQuery.cs').read_text(encoding='utf-8')
chart = (root / 'Source/ClashSmartWatchdog/TimeSeriesPanel.cs').read_text(encoding='utf-8')
assert 'GROUP BY CAST((ts - {since}) / {bucket} AS INTEGER)' in history
assert 'SELECT MAX(ts) AS ts, MIN(ts) AS first_ts' in history
assert 'SUM(NULLIF(latency,0)) AS latency_sum, COUNT(NULLIF(latency,0)) AS latency_n' in history
assert 'SUM(score) AS score_sum, COUNT(score) AS score_n' in history
assert 'FROM speed_tests WHERE {filter}' in history
assert 'AVG(CASE WHEN reliable=1 THEN mbps END)' in history
assert "group_b64='{group}' AND node_b64='{node}'" in history
assert 'a.MeanSpeed != 60' in history and 'b.MeanSpeed != 100' in history
assert 'empty.MeanLatency != 90' in history and 'empty.MeanScore != 90' in history
assert 'HistoryTarget Target' in form and 'differentGroup' in form
assert 'BreakBefore(i)' in chart and 'if (_dots)' in chart and 'marker.Time.Ticks' in chart
assert 'ORDER BY ts ASC LIMIT {MaximumResults}' in history
assert 'ROLLBACK TO SAVEPOINT chart_history_regression' in history
assert 'SqliteStore.OpenHistoryReader(request.Token)' in form and 'ChartHistoryQuery.GetSeries(reader, target' in form
assert '_engine.Store.GetSeries(' not in form
assert 'durationTicks' in chart and 'fraction = durationTicks <= 0' in chart
assert 'if (rect.Height >= 38)' in chart and 'axisLabelWidth' in chart
assert 'chartHistoryPassed = ChartHistoryQuery.ExerciseHistoryQueryForSelfTest(_engine!.Store);' in apphost
assert '&&\n                    chartHistoryPassed' in apphost
ci_script = (root / '.github/scripts/Verify-Windows.ps1').read_text(encoding='utf-8')
assert "'chartHistoryPassed'" in ci_script
print('PASS: bounded multi-week charts, chronological x-axis and live SQLite rollback test')

# Long-range history aggregation must not block the STA UI message loop.
# Cancellation and exclusive gating discard obsolete requests when users
# quickly change the node, range or page.
assert 'private readonly SemaphoreSlim _chartQueryGate = new(1, 1);' in form
assert 'await _chartQueryGate.WaitAsync(request.Token);' in form
assert 'var series = await Task.Run(() =>' in form
assert 'request.Token.ThrowIfCancellationRequested();' in form
assert '!ReferenceEquals(_chartQueryCancellation, request)' in form
assert '_chartQueryCancellation?.Cancel();' in form
assert '_chartQueryCancellation = null;' in form
assert '_chartQueryCancellation?.Cancel();' in form.split('protected override void Dispose(bool disposing)', 1)[1]
assert 'History load failed; UI remains responsive:' in form
assert 'ResetHistoryView("ошибка истории", "ошибка истории");' in form
assert 'catch { }\n    }\n\n    private async Task RunDiagnostics()' not in form
print('PASS: asynchronous cancellable history loading and logged chart errors')

# Settings must expose the editable grid in 880x580 without a 2-row action
# bar consuming the entire viewport. Full labels remain in attached tooltips.
settings_compact = form.split('private void BuildSettings()', 1)[1].split('private void BuildLogs()', 1)[0]
assert 'root.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));' in settings_compact
assert 'root.RowStyles.Add(new RowStyle(SizeType.Absolute, LogicalToDeviceUnits(56)));' in settings_compact
assert 'var intro = PageIntro(' not in settings_compact
assert 'root.Controls.Add(settingsWorkspace, 0, 1);' in settings_compact
assert 'root.Controls.Add(actions, 0, 2);' in settings_compact
assert '_settingsLayout.RowStyles[0].Height = 0;' in form
assert 'var save = Btn("Сохранить");' in settings_compact
assert 'var editSelected = Btn("Изменить");' in settings_compact
assert 'var open = Btn("config.json");' in settings_compact
assert '_settingsLayout.RowStyles[2].Height = Px(pageWidth < Px(620) ? 82 : 56);' in form
assert '_settingsLayout.RowStyles[2].Height < LogicalToDeviceUnits(56)' in form
print('PASS: settings action bar leaves an editable viewport in narrow windows')

# First-run tutorial must fit laptop screens and 125%-200% DPI without
# clipping long text; smoke-test geometry without triggering the dialog.
assert 'private readonly RichTextBox _body = new();' in onboarding
assert 'AutoScaleMode = AutoScaleMode.Dpi;' in onboarding
assert 'var safeWidth = Math.Max(320, work.Width - LogicalToDeviceUnits(24));' in onboarding
assert 'private void LayoutOnboarding()' in onboarding
assert 'internal bool ExerciseResponsiveLayoutForSelfTest()' in onboarding
assert 'onboardingLayoutPassed = tutorial.ExerciseResponsiveLayoutForSelfTest();' in apphost
assert 'chartHistoryPassed && chartRenderingPassed && onboardingLayoutPassed;' in apphost
assert "'onboardingLayoutPassed'" in ci_script
print('PASS: first-run tutorial scales to laptop screen and checks button/text geometry')

# Diagnostics is launched both by first navigation and by the explicit
# diagnostic buttons: overlapping Mihomo probes used to corrupt the report.
diagnostics = form.split('private async Task RunDiagnostics()', 1)[1].split('private void CopyDiagnosticReport()', 1)[0]
assert 'if (_diagnosticsBusy || IsDisposed || Disposing) return;' in diagnostics
assert '_diagnosticsBusy = true;' in diagnostics
assert '_diagnosticsCancellation = cancellation;' in diagnostics
assert 'Diagnostics.RunAllAsync(_engine, cancellation.Token, progress: progress)' in diagnostics
assert 'if (cancellation.IsCancellationRequested || IsDisposed || Disposing) return;' in diagnostics
assert 'catch (OperationCanceledException) when (cancellation.IsCancellationRequested)' in diagnostics
assert '_log.Error("DIAGNOSTICS-UI"' in diagnostics
assert '_diagnosticsBusy = false;' in diagnostics
assert '_diagnosticsCancellation?.Cancel();' in form
assert 'Diagnostics.RunAllAsync(_engine, CancellationToken.None)' not in form
print('PASS: diagnostic scans single-flight, cancellable and safe after UI disposal')

# Provider refresh used to repeat on double click and swallow healthcheck
# errors, then announce success even after partial failures.
providers = form.split('private async Task UpdateProviders()', 1)[1].split('private void RunInstalledTool(', 1)[0]
assert 'if (_providerUpdateBusy || IsDisposed || Disposing) return;' in providers
assert 'await _engine.Api.GetProvidersAsync(cancellation.Token)' in providers
assert 'await _engine.Api.UpdateProviderAsync(name, cancellation.Token)' in providers
assert 'await _engine.Api.CheckUpdatedProvidersAsync(updated, cancellation.Token)' in providers
assert 'healthWarnings++;' in providers and 'failures++;' in providers
assert '_providerUpdateCancellation = null;' in providers
assert '_providerUpdateCancellation?.Cancel();' in form
assert 'ShowProviderResult(summary,' in providers
assert 'if (CanShowPassiveDialog())' in providers
# Windows clipboard contention and .cmd start failures are nonfatal.
report_ui = (root / "Source/ClashSmartWatchdog/DiagnosticReport.cs").read_text(encoding="utf-8")
assert 'catch (System.Runtime.InteropServices.ExternalException)' in report_ui
assert '_log.Error("UI-TOOLS", "Cannot start " + name' in form
print('PASS: provider batches single-flight, cancellation, partial-failure reporting and safe service actions')

# The UI must not offer accidental Mihomo GLOBAL/rule mode toggles.
assert 'private async void GlobalModeClick(' not in form
assert '_globalButton' not in form
assert 'actions.Controls.Add(_globalButton)' not in form
assert 'EnableTrueGlobalModeButton")' in form  # hidden legacy config only
print('PASS: no accidental GLOBAL/rule mode action in Watchdog UI')

# Busy actions must communicate their state instead of silently ignoring
# second clicks. One selected connection may only be DELETEd once at a time.
diagnostics_ui = form.split('private async Task RunDiagnostics()', 1)[1].split('private void CopyDiagnosticReport()', 1)[0]
assert '_diagnosticsQuick.Enabled = false;' in diagnostics_ui
assert 'diagButtonAtStart.Text = "Остановить";' in diagnostics_ui
assert 'running.Cancel();' in form and 'new Progress<string>' in diagnostics_ui
assert '_completedDiagnosticReport = DiagnosticPresentation.CompletedReport(result' in diagnostics_ui
share = form.split('private void CopyDiagnosticReport()', 1)[1].split('private void ShowNodeDecision()', 1)[0]
assert 'DiagnosticPresentation.ShareReport' in share and '_diagnostics.Rows' not in share
assert 'diagButtonAtEnd.Text = "Проверить всё";' in diagnostics_ui
providers_ui = form.split('private async Task UpdateProviders()', 1)[1].split('private void ShowProviderResult(', 1)[0]
assert 'menuItemAtStart.Enabled = false;' in providers_ui
assert 'menuItemAtStart.Text = "Обновление providers…";' in providers_ui
assert 'menuItemAtEnd.Text = "Обновить источники нод и проверить доступность";' in providers_ui
connections_ui = form.split('private async Task CloseSelectedConnection()', 1)[1].split('private void TryShowFirstRunTutorial()', 1)[0]
assert 'if (_connectionCloseBusy || IsDisposed || Disposing ||' in connections_ui
assert 'await _engine.Api.DeleteConnectionAsync(id, cancellation.Token);' in connections_ui
assert 'closeButtonAtStart.Enabled = false;' in connections_ui
assert 'closeButtonAtEnd.Enabled = true;' in connections_ui
assert '_log.Error("CONNECTION-UI"' in connections_ui
assert '_connectionCloseCancellation?.Cancel();' in form
print('PASS: busy-state indicators and single-flight connection deletion')

# Connection cell values come from a VIRTUAL DataGridView. Reading a hidden
# cell.Value in the DELETE handler is not a reliable way to obtain an ID.
# Long-lived connection age also must not roll over after 24 or 48 hours.
connection_ui = (root / 'Source/ClashSmartWatchdog/ConnectionDisplay.cs').read_text(encoding='utf-8')
assert 'internal static class ConnectionDisplay' in connection_ui
assert 'public static string Age(' in connection_ui
assert 'public static string? SelectedId(' in connection_ui
assert 'internal static bool RunSelfTest()' in connection_ui
assert 'ConnectionDisplay.Age(c.Start, DateTime.UtcNow)' in form
assert 'ConnectionDisplay.SelectedId(_visibleConnections,' in form
assert 'Cells[8].Value?.ToString()' not in form
assert 'ConnectionDisplay.RunSelfTest()' in form
print('PASS: long-running connection ages and stable virtual-grid IDs')

# The virtual Connections grid no longer needs an invisible ID column. IDs
# are resolved by the bounded in-memory view, not by a painting artifact.
connection_markup = form.split('private void BuildConnections()', 1)[1].split('private void BuildHistory()', 1)[0]
assert '"Возраст", "ID"' not in connection_markup
assert '8 => c.Id' not in connection_markup
assert '_connections.Columns[8].Visible = false;' not in connection_markup
# The real WinForms chart painter is now exercised at several dimensions
# inside the same Windows STA UI loop as other automated layout gates.
assert 'internal static bool ExerciseRenderingForSelfTest()' in (
    root / 'Source/ClashSmartWatchdog/TimeSeriesPanel.cs').read_text(encoding='utf-8')
assert 'panel.DrawToBitmap(bitmap, new Rectangle(Point.Empty, size));' in (
    root / 'Source/ClashSmartWatchdog/TimeSeriesPanel.cs').read_text(encoding='utf-8')
assert 'chartRenderingPassed = TimeSeriesPanel.ExerciseRenderingForSelfTest();' in apphost
assert 'chartHistoryPassed && chartRenderingPassed && onboardingLayoutPassed;' in apphost
assert "'chartRenderingPassed'" in ci_script
print('PASS: dead hidden connection column removed and real chart paint gate')

# GitHub has ended Node.js 20 support for hosted actions. Pin all standard
# actions to verified Node24/ESM majors, including Microsoft's WinApp setup.
windows_workflow = (root / '.github/workflows/windows-ci.yml').read_text(encoding='utf-8')
winapp_workflow = (root / '.github/workflows/winapp-ui-preview.yml').read_text(encoding='utf-8')
for action in ('actions/checkout@v7', 'actions/setup-dotnet@v6', 'actions/setup-python@v7'):
    assert action in windows_workflow, action
    assert action in winapp_workflow, action
assert 'actions/upload-artifact@v7' in windows_workflow
assert 'actions/upload-artifact@v7' in winapp_workflow
assert 'microsoft/setup-WinAppCli@v0.2' in winapp_workflow
for deprecated in ('actions/checkout@v4', 'actions/setup-dotnet@v4',
                   'actions/setup-python@v5', 'actions/upload-artifact@v4',
                   'microsoft/setup-WinAppCli@v0.1'):
    assert deprecated not in windows_workflow + winapp_workflow, deprecated
print('PASS: Windows and WinApp GitHub workflows use maintained Node24 actions')

# All three viewport sizes now capture Overview (including metric cards and
# charts), Proxy and Settings, not just the latter two pages.
assert "@('Обзор', 'overview')" in matrix_gate
assert '$entry.overviewCapture' in matrix_gate
assert '$entry.overview -and $entry.proxy -and $entry.settings' in matrix_gate
# Compact header label fits alongside the real route status on 880px windows.
header = form.split('private void BuildHeader()', 1)[1].split('private Control HeaderField(', 1)[0]
assert '_unmatchedCombo.Items.AddRange(new object[] { "Напрямую", "Через VPN" });' in header
assert 'Tip(_unmatchedCombo, "Основной трафик:' in header
print('PASS: narrow traffic choices and three-page WinApp viewport matrix')

# Empty chart state is minimal, centered, and does not draw distracting
# grid lines beneath the "Нет данных" text on narrow panels.
chart_view = (root / 'Source/ClashSmartWatchdog/TimeSeriesPanel.cs').read_text(encoding='utf-8')
paint_code = chart_view.split('protected override void OnPaint(', 1)[1]
assert 'rect.Width < 225 ? "Нет данных" : "Пока недостаточно истории"' in paint_code
assert paint_code.index('if (_points.Count == 0)') < paint_code.index('g.DrawLine(_gridPen,')
assert 'TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter' in paint_code
assert 'panel.SetPoints(Array.Empty<ChartPoint>());' in chart_view
print('PASS: uncluttered, centered empty charts at narrow viewport widths')

# Chart history must exclude bad clocks and dates beyond DateTimeOffset.
history = (root / 'Source/ClashSmartWatchdog/ChartHistoryQuery.cs').read_text(encoding='utf-8')
assert "AND ts<={until}" in history
assert "ts < since || ts > until" in history
assert "ts > DateTimeOffset.MaxValue.ToUnixTimeSeconds()" in history
assert "253402300800" in history
print('PASS: chart history excludes future and out-of-range SQLite timestamps')

# UX: settings retain dark DarkGridHost scrolling and fit the viewport at 880x580.
settings_code = form.split('private void ConfigureSettingsGrid(', 1)[1].split('private void PopulateSimpleSettings()', 1)[0]
assert 'grid.ScrollBars = ScrollBars.None;' in settings_code
assert '_settingsSummary.Parent is not DarkGridHost' in form
assert '_settingsAll.Parent is not DarkGridHost' in form
assert '_grid.ScrollBars = ScrollBars.None;' in darkbuttons
assert 'grid.SizeChanged += (_, _) => FitSettingsColumns(grid, simpleMode);' in settings_code
assert 'var available = grid.ClientSize.Width - SystemInformation.VerticalScrollBarWidth;' in settings_code
assert 'grid.Columns[2].Visible = showHelp;' in settings_code
assert 'column.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;' in settings_code
assert 'grid.KeyDown += (_, e) =>' in settings_code
assert 'Keys.Enter or Keys.F2' in settings_code
assert 'grid.AccessibleName = simpleMode ?' in settings_code
assert 'FitSettingsColumns(_settingsSummary, simpleMode: true);' in form
assert '_settingsSummary.ScrollBars != ScrollBars.None' in form
print('PASS: settings responsive fill columns, dark host scrolling, F2/Enter accessibility')

# Compact mode must be entered and exited through real UIA buttons on Windows.
assert "$report.compactMode = Invoke-UiaButton 'Компактный'" in winapp_gate
assert "$report.expandedAfterCompact = Invoke-UiaButton 'Развернуть'" in winapp_gate
assert "'compact.png'" in winapp_gate
print('PASS: WinApp tests compact view, restores expanded view and captures screenshot')

# The compact window must actually be compact: avoid huge action buttons
# from surplus percentage-row height; UIA captures compact.png for review.
compact_mode = form.split('private void ApplyUiMode(UiMode mode, bool resizeWindow)', 1)[1].split('private void SetNodeColumnVisibility(', 1)[0]
assert 'ApplyWindowSizeConstraints(mode);' in compact_mode
assert 'MinimumSize = new Size(560, 360);' in form
assert 'Bounds = new Rectangle(x, y, 700, 370);' in compact_mode
assert "compact.png" in winapp_gate
print('PASS: tighter compact window and WinApp screenshot verification')

# Adaptive layout: make secondary pages usable on 880px-wide windows
# without hiding Smart-route controls from Overview or Proxy.
assert 'var collapseQuick = _currentPage is' in form
assert 'var quickHeight = collapseQuick ? 0 : Px(112);' in form
assert '_headerQuick.Visible = !collapseQuick;' in form
assert 'ApplyPageHeaderLayout();' in form
assert 'private void ApplyPageHeaderLayout()' in form
assert 'logical.Width == 880 && _headerQuick.Visible' in form
print('PASS: narrow secondary pages reclaim 110px without hiding main routing controls')

# Window title bar and tray share the same icon; no green status after a
# Mihomo disconnect. Readable badges and accessible text announce state.
assert 'Icon = newIcon;' in form
assert '"Watchdog: " + StatusPresentation.BadgeText(signal)' in form
assert '_status.AccessibleName = signal.Title;' in form
assert '_compactStatus.AccessibleDescription = signal.Detail;' in form
assert '_globalButton' not in form
assert 'TraySignalKind.Error => "Ошибка"' in status
assert 'failure.Kind != TraySignalKind.Error' in status
print('PASS: synchronized tray/taskbar indicators, screen-reader status and GLOBAL warning')

# On 880px windows the full "Автовыбор приостановлен" was cut to the
# misleading "Автовыбор"; narrow headers and both badges use brief, complete
# descriptions, while tooltips and accessibility preserve full detail.
assert 'var narrowStatus = ClientSize.Width < LogicalToDeviceUnits(1100);' in form
assert 'StatusPresentation.NarrowTitle(signal)' in form
assert 'StatusPresentation.NetworkBadgeShort(network.Text)' in form
assert 'signal.Symbol + " " + displayedTitle' in form
assert 'label.AccessibleName = badge.Text;' in form
assert 'label.AccessibleDescription = badge.Details;' in form
assert 'signal.Title == "Нода закреплена" ? signal.Title : "Автовыбор: пауза"' in status
assert '"Сеть: собираю данные" => "Измеряю"' in status
print('PASS: small-window status text no longer truncates away essential meaning')

# The Overview charts must fill their TableLayoutPanel columns instead of
# retaining WinForms Panel DefaultSize (200x100) with huge empty gutters.
assert '_latChart.Dock = DockStyle.Fill;' in form
assert '_speedChart.Dock = DockStyle.Fill;' in form
assert 'var widths = charts.GetColumnWidths();' in form
assert '_latChart.Width < widths[0] - LogicalToDeviceUnits(24)' in form
assert '_speedChart.Width < widths[1] - LogicalToDeviceUnits(24)' in form
assert '_latChart.Bounds.IntersectsWith(_speedChart.Bounds)' in form
print('PASS: both Overview charts fill their columns on all tested Windows viewport sizes')

# An advanced dashboard prioritizes actionable numbers and visible charts,
# rather than repeating the already-visible top-bar status above the fold.
assert 'var dataFirst = _appliedMode == UiMode.Advanced;' in form
assert 'var summaryRow = dataFirst ? 2 : 0;' in form
assert 'var metricRow = dataFirst ? 0 : 1;' in form
assert 'var chartRow = dataFirst ? 1 : 2;' in form
assert '_dashboardRoot.GetRow(_dashboardMetrics) != 0' in form
assert '_dashboardRoot.GetRow(_dashboardLower) != 1' in form
assert '_dashboardRoot.GetRow(_dashboardSummary) != 2' in form
print('PASS: real advanced Overview shows metrics/charts before duplicate narrative')

# Event panel owner-draw must paint WARN/ERROR using actual severity colors.
# Consecutive WebSocket reconnect floods collapse ONLY for display, not logs.
event_source = (root / 'Source/ClashSmartWatchdog/DashboardEventDisplay.cs').read_text(encoding='utf-8')
assert 'var eventColor = selected ? Color.White : e.Item?.ForeColor ?? TextColor;' in form
assert 'DashboardEventDisplay.GroupRecent(recent)' in form
assert 'item.ForeColor = ev.Level.Equals("ERROR"' in form
assert 'entry.Count > 1 ? message + $"  ×{entry.Count}"' in form
assert 'DashboardEventDisplay.RunSelfTest()' in form
assert 'internal static IReadOnlyList<DashboardEventRow> GroupRecent(' in event_source
assert 'rows.Sum(row => row.Count) == original.Length' in event_source
print('PASS: real red/amber event text, compact retry summaries, complete underlying journal')

# Human-facing Overview translates common WebSocket retry text without
# modifying the original diagnostic event/log or hiding raw row tooltips.
uiux = (root / 'Source/ClashSmartWatchdog/UiUx.cs').read_text(encoding='utf-8')
assert '"WS" => "Телеметрия"' in uiux
assert 'message.Contains("Unable to connect to the remote server"' in uiux
assert 'return source + ": " + reason + ". Повторная попытка подключения.";' in uiux
assert 'UiText.FriendlyEventMessage(ws)' in event_source
assert 'item.ToolTipText = entry.Count > 1' in form
print('PASS: dashboard WebSocket errors localized while original journal diagnostics survive')

# Latest UX polish: the summary row now fits actual translated state
# messages; narrow metric cards split download/upload onto separate lines.
assert 'private void FitDashboardSummaryHeight(int pageWidth)' in form
assert 'TextRenderer.MeasureText(label.Text, label.Font,' in form
assert 'WrappedHeight(_whatHappening, explanationWidth) / .62' in form
assert 'WrappedHeight(_actionAdvice, explanationWidth) / .38' in form
assert 'FitDashboardSummaryHeight(pageWidth);' in form
assert 'FitDashboardSummaryHeight(Math.Max(LogicalToDeviceUnits(420)' in form
assert '_dashboardRoot.RowStyles[2].Height < LogicalToDeviceUnits(186)' in form
assert 'var compactTraffic = _dashboardRoot.ClientSize.Width' in form
assert 's.DownMbps:0.#}\\n↑ {s.UpMbps:0.#}' in form
assert 'SetTipIfChanged(_cards["traffic"]' in form
print('PASS: dynamic dashboard narrative height and compact traffic readout')

# The top-bar program badge matches the status in the tray when Mihomo
# disconnects, even if the last engine snapshot was Healthy.
status_source = (root / 'Source/ClashSmartWatchdog/StatusPresentation.cs').read_text(encoding='utf-8')
assert 'if (!s.ApiOnline)' in uiux.split('public static UiBadge ProgramBadge(', 1)[1].split('public static UiBadge NetworkBadge(', 1)[0]
assert 'staleBadge.Text != "Watchdog: нет связи"' in status_source
assert 'failureBadge.Text != "Watchdog: ошибка"' in status_source
print('PASS: offline and error semantics agree across tray and header')

# Retry collapse affects only the visual WebSocket noise. Identical
# switch events and other errors stay separate and all raw logs survive.
assert 'ev.Message.Contains("WebSocket reconnect"' in event_source
assert 'duplicateSwitches.Count == 2 && duplicateOtherWs.Count == 2' in event_source
print('PASS: retry-only grouping preserves actionable events')

# Chart y-axis labels must be measured from padded min/max values, including
# extra digits after rounding, and tiny ranges must not overlap timestamps.
chart_source = (root / 'Source/ClashSmartWatchdog/TimeSeriesPanel.cs').read_text(encoding='utf-8')
assert 'TextRenderer.MeasureText(max.ToString("0.#") + Unit' in chart_source
assert 'TextRenderer.MeasureText(min.ToString("0.#") + Unit' in chart_source
assert 'if (rect.Width >= 120)' in chart_source
assert chart_source.index('var min = _points.Count > 0') < chart_source.index('var axisLabelWidth =')
print('PASS: graph axes and time labels preserve readability at narrow widths')

# The real 1040px proxy screenshot exposed a contradictory green
# "Автовыбор активен" banner under a paused engine headline.
proxy_status = form.split('private void UpdateManualNodeStatus()',1)[1].split('private void SetNodeModeCardSelected(',1)[0]
assert '_snap.Status == EngineStatus.Paused' in proxy_status
assert 'autoUnavailable ? Color.FromArgb(241, 187, 101)' in proxy_status
assert 'autoUnavailable ? Color.FromArgb(57, 42, 27)' in proxy_status
assert '"Автовыбор на паузе · выберите Smart-маршрут"' in proxy_status
assert '"Mihomo недоступен · автовыбор ожидает подключения"' in proxy_status
print('PASS: proxy pause/offline banners agree with engine rather than configuration alone')

# The 880x580 screenshots previously cut off the final sidebar destinations.
# Use tight native WinForms navigation rows for short windows and retain
# scrolling as a fallback when larger fonts or DPI consume the spare room.
layout_code = form.split('private void ApplyResponsiveLayout()',1)[1].split('private void UpdateSettingsScrollableHeight()',1)[0]
assert 'var shortSidebar = h < Px(660);' in layout_code
assert 'var navItemHeight = shortSidebar ? 22 : 28;' in layout_code
assert 'var navItemGap = shortSidebar ? 4 : 6;' in layout_code
assert 'button.Height = Px(navItemHeight);' in layout_code
assert 'requiredNavHeight = visibleNav * Px(navItemHeight + navItemGap)' in layout_code
print('PASS: compact sidebar preserves access to all eight navigation destinations')

# Screenshots at 880x580 showed History charts squeezed into a thin line,
# and Help silently clipped the fifth/sixth steps and glossary. Keep their
# full native WinForms content in scrollable page containers.
history_ui = form.split('private void BuildHistory()', 1)[1].split('private void BuildDiagnostics()', 1)[0]
help_ui = form.split('private void BuildHelp()', 1)[1].split('private Panel Page(', 1)[0]
for section in (history_ui, help_ui):
    assert 'p.AutoScroll = true;' in section
    assert 'DarkNativeTheme.Apply(p);' in section
    assert 'Dock = DockStyle.Top' in section
    assert 'p.Resize += (_, _) =>' in section
    assert 'p.ClientSize.Height - LogicalToDeviceUnits(2)' in section
assert 'root.Height = LogicalToDeviceUnits(620);' in history_ui
assert 'Height = LogicalToDeviceUnits(590)' in help_ui
assert 'content.RowStyles.Add(new RowStyle(SizeType.Absolute, 68));' in history_ui
print('PASS: history and help preserve full scrollable content at minimum viewport')

# Audit every top-level section, and verify separate scroll snapshots exist
# for the Help/History content that previously could not fit on screen.
capture_matrix = (root / '.github/scripts/Capture-WindowMatrix.ps1').read_text(encoding='utf-8')
for slug in ("connections", "history", "diagnostics", "journal", "help"):
    assert "@('" + {"connections": "Соединения", "history": "История",
                     "diagnostics": "Диагностика", "journal": "Журнал",
                     "help": "Помощь"}[slug] + "', '" + slug + "')" in capture_matrix
assert "if ($slug -in @('history', 'help'))" in capture_matrix
assert 'allSectionsCaptured' in capture_matrix
print('PASS: WinApp matrix captures all sections and scrollable details')

# A paused proxy banner must tint nested TableLayoutPanels and icon, not
# just the outer panel (which left a misleading green inset in real captures).
assert 'var pending = new Queue<Control>();' in proxy_status
assert 'pending.Enqueue(_manualStatusBanner);' in proxy_status
assert 'control.BackColor = bannerColor;' in proxy_status
assert 'symbol.ForeColor = color;' in proxy_status
assert 'pending.Enqueue(child);' in proxy_status
assert 'Text = "Как работает автовыбор"' in form
assert 'BuildSidebarQuickTiles();' in form
print('PASS: proxy banner nested colors and short mode label agree with current state')

# Verified WinApp screenshots: the common routing control band can remain
# on Overview/Proxy, but should never squander viewport height on read-only
# pages. Keep selector and status heights readable without shrinking fonts.
assert 'var headerTop = Px(narrow ? 100 : 98);' in form
assert '_headerQuick.RowStyles[0].Height = Px(58);' in form
# In atomic navigation the quick bar collapses on all secondary pages.
assert '"nodes" or "settings" or "connections" or "history" or "diag" or "logs" or "help" or "rules";' in form
assert 'ApplyPageHeaderLayout();' in form
print('PASS: workspace-first responsive header without losing route controls')

# Search and category filtering must work on the actual settings property
# descriptors; no changes to config or the modal edit semantics.
settings_block = form.split('private void BuildSettings()', 1)[1].split('private void BuildLogs()', 1)[0]
settings_filter = form.split('private bool MatchesSettingFilter(', 1)[1].split('private void ConfigureSettingsGrid(', 1)[0]
assert '_settingsSearch.TextChanged += (_, _) =>' in settings_block
assert '_settingsFilterTimer.Stop();' in settings_block
assert '_settingsFilterTimer.Start();' in settings_block
assert '_settingsCategory.SelectedIndexChanged += (_, _) =>' in settings_block
assert '_settingsFilterTimer.Stop();' in settings_block
assert 'ConfigureOptionCombo(_settingsCategory, 170);' in settings_block
assert 'settingsWorkspace.Controls.Add(tabs, 0, 0);' in settings_block
assert 'tabs.SetToolbar(settingsToolbar, LogicalToDeviceUnits(72));' in settings_block
assert 'pd.Name, pd.DisplayName, pd.Category, pd.Description' in settings_filter
assert 'MatchesSettingFilter(pd, simpleMode: true)' in form
assert 'MatchesSettingFilter(pd, simpleMode: false)' in form
assert '_settingsFilterCount.Text' in form
assert 'OpenSettingEditor(grid, rowIndex, valueIndex, valueIndex)' in form
print('PASS: reversible settings search, category filtering and full edit access')

# The latest 300 raw log lines remain on disk; only the on-screen WinForms
# RichTextBox filters duplicate reconnect entries by opt-in toggle.
log_formatter = (root / 'Source/ClashSmartWatchdog/LogViewFormatter.cs').read_text(encoding='utf-8')
logs_block = form.split('private void BuildLogs()', 1)[1].split('private void BuildHelp()', 1)[0]
refresh_logs = form.split('private void ApplyLogView()', 1)[1].split('private static string ReadLogTail(', 1)[0]
assert 'LogViewFormatter.RunSelfTest()' in form
assert 'ReadLogTail(Paths.Log, 300, 512 * 1024)' in refresh_logs
assert 'LogViewFormatter.Format(_lastRawLogTail, _logSearch.Text, _logCollapseWs.Checked)' in refresh_logs
assert 'ApplyLogView();' in refresh_logs
assert '_logCollapseWs.Checked = true;' in logs_block
assert '_logCollapseWs.Appearance = Appearance.Button;' in logs_block
assert 'incidents.Remove(source)' in log_formatter and 'incidents.TryGetValue(key' in log_formatter
assert 'incidents.Shown == 2' in log_formatter and 'deep.Shown == 1' in log_formatter
assert 'LogViewFormatter.Archives(Paths.Log' in refresh_logs and 'search.IsCancellationRequested' in refresh_logs
assert 'line.Contains("WebSocket reconnect:"' in log_formatter
assert 'grouped.Suppressed == 2' in log_formatter
assert 'File.Write' not in log_formatter
print('PASS: journal search and WS compression are lossless presentation-only')

# The WinForms STA layout smoke also changes search/category controls.
assert 'internal bool ExerciseSettingsFiltersForSelfTest()' in form
assert 'logical.Width == 880 && !ExerciseSettingsFiltersForSelfTest()' in form
assert '"__watchdog_no_such_setting_9D5F__"' in form
assert '_settingsSearch.Text = "FailScansToSwitch";' in form
assert '_settingsCategory.SelectedIndex = 1;' in form
assert 'return _settingsDirty == originalDirty;' in form
print('PASS: live settings filters preserve config and actually filter rows')

# Protect the single-frame header and real STA selector viewport test.
assert 'Margin = new Padding(4, 0, 4, 4),' in form
assert 'card.RowStyles.Add(new RowStyle(SizeType.Absolute, 20));' in form
assert 'HeaderField("ОСНОВНОЙ ТРАФИК", _unmatchedCombo, trafficState)' in form
assert 'foreach (var combo in new[] { _routeCombo, _preset, _unmatchedCombo })' in form
assert 'combo.Bottom > holder.ClientSize.Height + LogicalToDeviceUnits(2)' in form
assert 'return LayoutFailure(16);' in form
assert 'return LayoutFailure(39);' in form
print('PASS: native selectors cannot be vertically clipped by compact header')

# A real 880x580 screenshot had NO node rows visible because a redundant
# route command band, tutorial, tall mode cards and status banner filled the
# viewport. Keep routing accessible via the in-page combobox and require the
# actual node grid to be visible at the minimum native WinForms size.
proxy_ui = form.split('private void BuildNodes()', 1)[1].split('private static void WireModeCardClick', 1)[0]
assert '_proxyIntro = top;' in proxy_ui
assert 'root.RowStyles.Add(new RowStyle(SizeType.Absolute, 102));' in proxy_ui
assert 'root.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));' in proxy_ui
assert 'RowCount = 1, BackColor = statusBanner.BackColor' in proxy_ui
assert 'ConfigureOptionCombo(_proxyRouteCombo, 160);' in proxy_ui
assert '_proxyRouteCombo.SelectionChangeCommitted += async (_, _) =>' in proxy_ui
assert 'SetSmartGroupFromUiAsync(option.Key)' in proxy_ui
assert 'SelectRouteOption(_proxyRouteCombo, s.ManagedGroup);' in form
responsive = form.split('private void ApplyResponsiveLayout()', 1)[1].split('private void UpdateSettingsScrollableHeight()', 1)[0]
assert 'var smallestProxy = h < Px(660);' in responsive
assert '_proxyLayout.RowStyles[0].Height = Px(smallestProxy ? 0 : 72);' in responsive
assert '_proxyLayout.RowStyles[1].Height = Px(smallestProxy ? 82 : 102);' in responsive
assert '_proxyIntro.Visible = !smallestProxy;' in responsive
assert 'nodeArea.Top >= _proxyScrollHost.ClientSize.Height - LogicalToDeviceUnits(84)' in form
assert 'logical.Width == 880' in form and 'LayoutFailure(18)' in form
print('PASS: proxy node rows and local Smart-route picker stay visible at 880px')

# Real WinApp captures from the first proxy redesign showed a blank toolbar
# and a clipped introduction. Control placement must be deterministic.
assert 'root.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));' in proxy_ui
assert 'top.Padding = new Padding(14, 6, 14, 6);' in proxy_ui
assert 'tools.RowStyles.Add(new RowStyle(SizeType.Percent, 100));' in proxy_ui
assert 'Margin = new Padding(0, 3, 0, 3)' in proxy_ui
assert 'tools.Controls.Add(refresh, 2, 0);' in proxy_ui
assert 'tools.Controls.Add(routeHolder, 1, 0);' in proxy_ui
assert 'tools.Controls.SetChildIndex(refresh' not in proxy_ui
assert '_proxyLayout.RowStyles[3].Height = Px(52);' in form
assert 'var choice = string.IsNullOrEmpty(_selectedNodeName)' in form
print('PASS: proxy toolbar cells remain distinct with enough text painting height')

# Last 880px real screenshot exposed a wrapped Smart-route label and
# truncated native DataGridView column headers. Keep all title text legible.
assert 'routeHolder.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 82));' in form
assert '_nodes.Columns[2].HeaderText = compactNodeHeaders ? "Дост." : "Доступна";' in form
assert '_nodes.Columns[7].HeaderText = narrowPage ? "Надёжн." : "Надёжность";' in form
assert '_nodes.Columns[12].HeaderText = compactNodeHeaders ? "Карант." : "Карантин";' in form
print('PASS: native proxy selector caption and narrow grid headers remain legible')

# Native WinForms connections: field filtering applies BEFORE the safe 350-row
# virtual-grid cap, and destructive controls require a valid selected ID.
connection_helper = (root / 'Source/ClashSmartWatchdog/ConnectionDisplay.cs').read_text(encoding='utf-8')
connections_page = form.split('private void BuildConnections()', 1)[1].split('private void BuildHistory()', 1)[0]
connections_refresh = form.split('private void RefreshConnections(', 1)[1].split('internal bool ExerciseConnectionsStressForSelfTest()', 1)[0]
connections_stress = form.split('internal bool ExerciseConnectionsStressForSelfTest()', 1)[1].split('private void RefreshEvents(', 1)[0]
assert 'public static bool SearchMatches(ConnectionInfo c, string? query)' in connection_helper
assert 'Contains(c.Destination, term)' in connection_helper
assert 'Contains(c.RulePayload, term)' in connection_helper
assert 'SearchMatches(searchItem, "example.test")' in connection_helper
assert '_connectionsSearch.PlaceholderText = "Поиск процесса / адреса…";' in connections_page
assert '"Процессы, адреса, правила Clash и фактические цепочки трафика."' in connections_page
assert '_connectionsSearch.TextChanged += (_, _) =>' in connections_page
assert '_connectionsSearch.AccessibleName = "Поиск активных соединений";' in connections_page
assert '_connections.SelectionChanged += (_, _) => UpdateConnectionActionState();' in connections_page
assert 'private void UpdateConnectionActionState()' in connections_page
assert 'ConnectionDisplay.SelectedId(_visibleConnections, index) is not null' in connections_page
assert 'source.Where(c => ConnectionDisplay.SearchMatches(c, query)).ToArray();' in connections_refresh
assert '.Take(MaxVisibleConnections)).ToArray();' in connections_refresh
assert 'UpdateConnectionActionState();' in connections_refresh
assert 'Destination = i == 0 ? "needle.only.test:443"' in connections_stress
assert '_connectionsSearch.Text = "NEEDLE.ONLY.TEST";' in connections_stress
assert '_visibleConnections[0].Id == "staged-0"' in connections_stress
assert '_connectionsSearch.Text = "__no_matching_connection__";' in connections_stress
assert '_connectionCloseButton is { Enabled: false }' in connections_stress
assert '_connections.Columns[2].Visible = !mediumPage;' in form
assert '_connections.Columns[5].Visible = !narrowPage;' in form
print('PASS: connections search, responsive columns and selection-safe close verified in 5000-row Windows STA test')

# Interaction regressions reported after v14.4.0: timer must not take over
# hover in an OPEN ComboBox; selection commits, not hover, may change routing.
assert 'if (combo.DroppedDown) return;' in form
assert 'SetComboIndexUnlessOpen(_unmatchedCombo' in form
assert '_routeCombo.SelectionChangeCommitted +=' in form
assert '_preset.SelectionChangeCommitted +=' in form
assert '_proxyRouteCombo.SelectionChangeCommitted +=' in form
assert '_dashboardPresetCombo.SelectionChangeCommitted +=' in form
option_combo = darkbuttons.split('internal sealed class DarkOptionComboBox : ComboBox', 1)[1].split(
    'internal sealed class DarkTabHost', 1)[0]
assert 'base.OnDropDownClosed(e); Invalidate();' in option_combo
assert 'base.OnLostFocus(e); Invalidate();' in option_combo
assert 'Focused && ShowFocusCues' in option_combo
assert 'combo.ItemHeight = 29;' in form
assert 'internal sealed class DarkOptionComboBox : ComboBox' in darkbuttons
assert 'GetItemText(SelectedItem)' in darkbuttons
assert 'private void BuildSidebarQuickTiles()' in form
# No eight-page hide/show storm or full layout pass on each sidebar click.
page_switch = form.split('private void ShowPage(string key)', 1)[1].split('protected override bool ProcessCmdKey', 1)[0]
assert '_pageHost.SuspendLayout();' in page_switch
assert '_pageHost.ResumeLayout(true);' in page_switch
assert '_fullView.SuspendLayout();' in page_switch
assert 'previous.Visible = false;' in page_switch
assert 'target.BringToFront();' in page_switch
assert 'foreach (var p in _pages.Values) p.Visible = false;' not in page_switch
assert 'ApplyResponsiveLayout();' not in page_switch
assert 'new BufferedUiPanel' in form
assert 'key == "nodes" && previousKey != "nodes"' in page_switch
assert 'UpdateProxyScrollableHeight();' in page_switch
assert 'UpdateSettingsScrollableHeight();' in page_switch
print('PASS: atomic WinForms page switch and no redundant full responsive layout')
assert '_settingsTabs.SelectTab(0);' in form
assert '_settingsTabs.SelectTab(previousTab);' in form
assert 'var propertyNameAtClick = grid.Rows[rowIndex].Tag as string;' in form
assert 'propertyNameAtClick, StringComparison.Ordinal)) return;' in form
assert 'private async Task CloseAllConnections()' in form
assert 'TrackRecentlyClosedConnections(s);' in form
assert 'private void SelectConnectionView(bool closed)' in form
assert 'MaximumSize = new Size(800, 114)' in form
assert 'root.RowStyles.Add(new RowStyle(SizeType.Absolute, 108));' in form
client = (root / 'Source/ClashSmartWatchdog/MihomoClient.cs').read_text(encoding='utf-8')
assert 'public async Task DeleteAllConnectionsAsync(CancellationToken ct)' in client
assert 'SendAsync(HttpMethod.Delete, "connections", null, ct)' in client
menu_controls = (root / 'Source/ClashSmartWatchdog/DarkUiControls.cs').read_text(encoding='utf-8')
assert 'class DelayedMenuTips' in menu_controls and 'Interval = 750' in menu_controls and 'strip.ShowItemToolTips = false;' in menu_controls
print('PASS: 14.4.1 interaction, compact, quick-menu and connection contracts')



# Per-monitor placement: window states now remember the source DPI and scale
# dimensions on the actual destination monitor. Legacy states remain usable.
placement = (root / 'Source/ClashSmartWatchdog/UiWindowPlacement.cs').read_text(encoding='utf-8')
dark_controls = (root / 'Source/ClashSmartWatchdog/DarkUiControls.cs').read_text(encoding='utf-8')
assert 'SavedDpi = DeviceDpi' in form
assert 'TryGetProperty("SavedDpi"' in form
assert 'UiWindowPlacement.GetDpiForRectangle(r, DeviceDpi)' in form
assert 'UiWindowPlacement.Restore(r, savedDpi, destinationDpi, work, MinimumSize)' in form
assert 'UiWindowPlacement.RunSelfTest()' in form
assert 'scale150.Size == new Size(1350, 900)' in placement
assert 'scale200.Size == new Size(1800, 1200)' in placement
assert 'legacy.Size == original.Size' in placement
assert 'fit == smallWork' in placement
assert 'GetDpiForMonitor(monitor, 0, out var x, out _)' in placement
assert 'private int BarWidth => LogicalToDeviceUnits(12);' in dark_controls
assert 'Math.Max(LogicalToDeviceUnits(28)' in dark_controls
assert 'var barWidth = Math.Min(width, BarWidth);' in dark_controls
assert 'var edge = LogicalToDeviceUnits(4);' in dark_controls
assert 'ClientSize.Width - 12' not in dark_controls
print('PASS: saved DPI and native dark scrollbars adapt to monitor scaling')

# No unowned error popup can be spawned after clicking a tray route while a
# full-screen app owns focus. All failures are persisted in the journal.
action_code = form.split('private bool CanShowPassiveDialog()', 1)[1].split('private void BuildHeader()', 1)[0]
traffic_code = form.split('private async Task ApplyUnmatchedSelectionAsync(', 1)[1].split('private void UpdateUnmatchedState(', 1)[0]
assert 'WindowState != FormWindowState.Minimized && ContainsFocus' in action_code
assert 'if (CanShowPassiveDialog())' in action_code
assert '_log.Error("UI-ACTION", operation + ": " + ex);' in action_code
assert 'try' in traffic_code and '_engine.SetUnmatchedVpnAsync(desiredVpn, cancellation.Token)' in traffic_code
assert 'catch (Exception ex)' in traffic_code and '_log.Error("TRAFFIC-UI"' in traffic_code
assert 'if (IsDisposed || Disposing) return;' in traffic_code
assert '_log.Warn("TRAFFIC-UI", message);' in traffic_code
assert 'if (CanShowPassiveDialog())' in traffic_code
assert 'WatchdogDialog.Show(this, message, "Основной трафик"' in traffic_code
assert 'WatchdogDialog.Show(\n                "Mihomo не подтвердил' not in traffic_code
assert 'if (CanShowPassiveDialog())\n            WatchdogDialog.Show(this, message, "Providers"' in form
print('PASS: tray actions and async errors cannot raise unfocused modal dialogs')

# Live game/tray regression: async operations can finish AFTER Watchdog has
# lost focus. The routing action is still logged, but only an actively focused
# window may show a nonessential modal dialog.
manual_code = form.split('private async Task ApplyManualNodeFromGridAsync()',1)[1].split('private async Task ResumeAutomaticSelectionAsync()',1)[0]
resume_code = form.split('private async Task ResumeAutomaticSelectionAsync()',1)[1].split('private void BuildConnections()',1)[0]
quick_node = form.split('private async Task PinDashboardNodeAsync()',1)[1].split('private void BuildNodes()',1)[0]
host = (root / 'Source/ClashSmartWatchdog/AppHost.cs').read_text(encoding='utf-8')
assert 'internal bool ExerciseHiddenDialogSafetyForSelfTest() =>' in form
assert '!Visible && !_hidingToTray && !CanShowPassiveDialog() && !_tips.Active' in form
assert 'hiddenDialogSafetyPassed = form.ExerciseHiddenDialogSafetyForSelfTest();' in host
assert 'hiddenDialogSafetyPassed &&' in host
assert 'result["hiddenDialogSafetyPassed"] = hiddenDialogSafetyPassed;' in host
assert 'if (CanShowPassiveDialog())' in manual_code
assert '_log.Warn("UI-MANUAL", "Mihomo rejected manual node pin' in manual_code
assert 'if (CanShowPassiveDialog())' in resume_code
assert 'if (CanShowPassiveDialog())' in quick_node
assert '_log.Warn("QUICK-NODE", "Mihomo rejected manual node pin' in quick_node
assert 'GlobalModeClick(' not in form
assert 'await _engine.Api.DeleteAllConnectionsAsync(cancellation.Token);' in form
print('PASS: tray hide disables tooltips and delayed Mihomo errors cannot steal game focus')

# A first-run walkthrough should appear on explicit foreground activation,
# not just because the Windows Shown event happened while a fullscreen game
# took focus. Restore compact sizes after a genuine WM_DPICHANGED event.
assert '_firstRunTutorialPending = true;' in form
assert 'Shown += (_, _) => BeginInvoke((Action)TryShowFirstRunTutorial);' in form
assert 'private void TryShowFirstRunTutorial()' in form
assert '!CanShowPassiveDialog()) return;' in form.split('private void TryShowFirstRunTutorial()',1)[1].split('private void ShowOnboarding()',1)[0]
assert '_firstRunTutorialShowing = true;' in form
assert 'private void ShowOnboarding()\n    {\n        // Explicit opening from Help supersedes any queued first-run dialog.\n        _firstRunTutorialPending = false;' in form
assert 'if (_firstRunTutorialPending && IsHandleCreated)' in form
assert 'BeginInvoke((Action)TryShowFirstRunTutorial);' in form
assert 'DpiChanged += (_, e) =>' in form
assert 'e.DeviceDpiOld, e.DeviceDpiNew, destination' in form
assert 'Screen.FromRectangle(e.SuggestedRectangle).WorkingArea' in form
assert '_normalBounds = UiWindowPlacement.Restore(_normalBounds' in form
assert '_compactView.PerformLayout();' in form
assert 'scale125.Size == new Size(1125, 750)' in placement
assert 'compactRestore.Size == scale200.Size' in placement
print('PASS: first-run tutorial respects foreground games; compact restore survives DPI switches')

# Long-running dashboard sessions: refreshing a live Mihomo snapshot must
# preserve the reader's context instead of resetting every grid or the log.
connection_source = (root / 'Source/ClashSmartWatchdog/ConnectionDisplay.cs').read_text(encoding='utf-8')
log_viewport = (root / 'Source/ClashSmartWatchdog/LogTextViewport.cs').read_text(encoding='utf-8')
nodes_refresh = form.split('private void RefreshNodes(', 1)[1].split('internal bool ExerciseManualNodeSelectionForSelfTest()', 1)[0]
diagnostics_refresh = form.split('private void RefreshDiagnosticNodes(', 1)[1].split('private void RefreshSettingsEditors()', 1)[0]
refresh_connections = form.split('private void RefreshConnections(', 1)[1].split('internal bool ExerciseConnectionsStressForSelfTest()', 1)[0]
stress = form.split('internal bool ExerciseConnectionsStressForSelfTest()', 1)[1].split('private void RefreshEvents(', 1)[0]
log_render = form.split('private void ApplyLogView()', 1)[1].split('private void RefreshLogs()', 1)[0]
assert 'public static int RestoreViewportIndex(' in connection_source
assert 'RestoreViewportIndex(reordered, "alpha", 0) != 2' in connection_source
assert 'var firstNodeIndex = _nodes.FirstDisplayedScrollingRowIndex;' in nodes_refresh
assert 'rows.FindIndex(row => Equals(row.Tag, anchor))' in nodes_refresh
assert 'if (!Equals(row.Cells[i].Value, values[i])) row.Cells[i].Value = values[i];' in nodes_refresh
assert 'var firstId = ' in diagnostics_refresh
assert 'row.Tag = n.Name;' in diagnostics_refresh and '_diagNodes.Rows.AddRange(rows)' in diagnostics_refresh
assert '_diagNodes.ClearSelection();' in diagnostics_refresh
assert 'var oldFirstId = ConnectionDisplay.SelectedId(_visibleConnections, oldFirstIndex);' in refresh_connections
assert '_connectionsRebinding = true;' in refresh_connections
assert 'if (_connections.RowCount != visible.Length)' in refresh_connections
assert 'ConnectionDisplay.RestoreViewportIndex(visible, oldFirstId, oldFirstIndex)' in refresh_connections
assert '_connectionsRebinding = false;' in refresh_connections
assert '!_connectionsRebinding' in form
assert 'target.Download = long.MaxValue / 4;' in stress
assert 'unchangedRanking && stableSelection && searchPassed' in stress
assert 'missingPassed && offlineSafe && ConnectionDisplay.RunSelfTest();' in stress
assert 'private const uint EmGetScrollPos = 0x04DD;' in log_viewport
assert 'private const uint EmSetScrollPos = 0x04DE;' in log_viewport
assert 'internal static State Capture(RichTextBox box)' in log_viewport
assert 'internal static void Restore(RichTextBox box, State state)' in log_viewport
assert 'MatchSelection("prefix\\nimportant error\\nlast", 2, 15, "important error")' in log_viewport
assert 'LogTextViewport.RunSelfTest()' in form
assert 'var viewport = LogTextViewport.Capture(_logs);' in log_render
assert 'LogTextViewport.Restore(_logs, viewport);' in log_render
assert '_logs.SelectionStart = _logs.TextLength;' not in log_render
print('PASS: live nodes, diagnostics, connections and log retain reading/selection state')

# A slow SQLite history scan must not be cancelled/restarted by every
# ten-second timer tick for identical page/node/range. User changes still
# cancel the obsolete request; repopulating the node list does not fire
# duplicate SelectedIndexChanged queries.
history_selection = form.split('private void RefreshHistoryNodeList(', 1)[1].split('private static bool IsSameInFlightChartQuery(', 1)[0]
history_guard = form.split('private static bool IsSameInFlightChartQuery(', 1)[1].split('private async Task RefreshChartsAsync(', 1)[0]
history_async = form.split('private async Task RefreshChartsAsync(', 1)[1].split('private async Task RunDiagnostics()', 1)[0]
assert '_updatingHistoryNodeList' in form
assert 'if (!_updatingHistoryNodeList) RefreshCharts();' in form
assert '_historyNode.BeginUpdate();' in history_selection
assert '_historyNode.EndUpdate();' in history_selection
assert 'if (wanted != selected)' in history_selection and 'HistoryTarget' in history_selection
assert 'ChartCoalescingRunSelfTest()' in form
assert 'differentNode' in history_guard and 'differentPage' in history_guard and 'differentRange' in history_guard
assert 'pending.Cancel();' in history_guard
assert 'IsSameInFlightChartQuery(_chartQueryCancellation, _activeChartRequest, key)' in history_guard
assert '_chartQueryCancellation?.Cancel();' in history_guard
assert '_activeChartRequest = key;' in history_guard
assert '_activeChartRequest = null;' in history_async
assert 'ReferenceEquals(_chartQueryCancellation, request)' in history_async
assert 'if (key == "history" || (key == "dash" && _appliedMode == UiMode.Advanced))' in form
print('PASS: long-running history loads are coalesced and cancelled only on relevant changes')

# Tray-resident Watchdog should never perform SQLite chart presentation
# work while hidden. Reopening the monitor refreshes charts immediately,
# rather than displaying an old/empty graph until the next timer tick.
main_hide = form.split('private void HideToTray()', 1)[1].split('private void OnSnapshotChanged(', 1)[0]
charts = form.split('private void RefreshCharts()', 1)[1].split('private async Task RefreshChartsAsync(', 1)[0]
monitor = form.split('private void ShowMonitor()', 1)[1].split('private void RestartSelf()', 1)[0]
assert '_chartQueryCancellation?.Cancel();' in main_hide
assert 'if (IsDisposed || Disposing || !Visible ||' in charts
assert 'WindowState == FormWindowState.Minimized' in charts
assert '_chartQueryCancellation?.Cancel();' in charts
# Deferred tray refresh lets WM_PAINT run before any potentially heavy grid work.
restore_tick = form.split('_trayRestoreRefreshTimer.Tick +=', 1)[1].split('if (!resetUi)', 1)[0]
assert 'RefreshUi();\n                RefreshCharts();' in restore_tick
assert '_trayRestoreRefreshTimer.Start();' in monitor
assert '_trayRestoreRefreshTimer.Stop();' in main_hide
assert 'OpenMonitorFromTray("left-click")' in form
assert 'OpenMonitorFromTray("double-click")' in form
assert 'internal bool ExerciseHiddenChartSafetyForSelfTest()' in form
hidden_chart_test = form.split('internal bool ExerciseHiddenChartSafetyForSelfTest()', 1)[1].split('internal',1)[0]
assert 'if (Visible || _hidingToTray) return false;' in hidden_chart_test
assert 'RefreshCharts();' in hidden_chart_test
assert '_chartQueryCancellation.IsCancellationRequested' in hidden_chart_test
assert 'hiddenChartSafetyPassed = form.ExerciseHiddenChartSafetyForSelfTest();' in apphost
assert 'result["hiddenChartSafetyPassed"] = hiddenChartSafetyPassed;' in apphost
assert 'hiddenDialogSafetyPassed && hiddenChartSafetyPassed &&' in apphost
print('PASS: tray hide cancels chart work and reopening refreshes visible charts')

# Tab switches must invalidate the old chart request on the same UI message,
# not 10 seconds later. Returning to advanced mode should refresh immediately.
navigate = form.split('private void ShowPage(string key)', 1)[1].split('private void SetUiMode(',1)[0]
mode_switch = form.split('private void ApplyUiMode(UiMode mode, bool resizeWindow)', 1)[1].split('private void SetNodeColumnVisibility(', 1)[0]
assert 'if (key == "history" || (key == "dash" && _appliedMode == UiMode.Advanced))' in navigate
assert 'RefreshCharts();\n        else\n            _chartQueryCancellation?.Cancel();' in navigate
assert 'if (_currentPage == "dash")\n            RefreshCharts();' in mode_switch
print('PASS: entering advanced Overview and switching History pages refreshes charts immediately')

# 14.5.0: eliminate needless native control reflows and guarantee that
# destructive connection actions are unavailable while Mihomo is offline.
assert 'private int _responsiveLayoutPassCount;' in form
assert 'if (_lastResponsiveLayout == layoutKey) return;' in form
assert 'if (ResponsiveLayoutPassCount != layoutPasses)' in form
assert 'private void QueuePageRefresh()' in form
assert 'if (_pageRefreshQueued || !_uiTimer.Enabled' in form
assert 'QueuePageRefresh();' in form
assert 'if (_currentPage == "dash" && _appliedMode != UiMode.Compact)' in form
assert 'private static string NodeGridSignature(EngineSnapshot snapshot, DateTime? clockUtc = null)' in form
assert 'NodeGridSignatureSelfTest()' in form
assert 'signature == _lastNodesSignature && _proxyLayoutGroup == s.ManagedGroup) return;' in nodes_refresh
assert 'if (signature == _lastDiagnosticNodesSignature) return;' in form
assert '_lastNodesPaintUtc' not in form
assert '_lastDiagNodesPaintUtc' not in form
assert 'ConnectionDisplay.SameConnectionOrder(_visibleConnections, visible)' in form
assert '_connectionsRebindCount++' in form
assert 'beforeRebinds == _connectionsRebindCount' in form
assert 'var offlineSafe = _connectionCloseButton is { Enabled: false };' in form
assert 'using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));' in form
assert 'SetTipIfChanged(_manualNodeStatus, mode + choice)' in form
assert 'SetTipIfChanged(_unmatchedStateDot, tip)' in form
assert '_lastEventsSignature = string.Empty;' in form
assert 'finally { _events.EndUpdate(); }' in form
conn = (root / 'Source/ClashSmartWatchdog/ConnectionDisplay.cs').read_text(encoding='utf-8')
assert 'public static bool SameConnectionOrder(' in conn
assert 'SameConnectionOrder(visible, reordered)' in conn
print('PASS: 14.5.0 gated paint, responsive idempotence, virtual-grid identity and safety')

# 14.6.0 end-to-end UI hardening: expensive synchronous log reads
# and unsynchronized route operations must never regress.
log_async = form.split('private async Task LoadLogTailAsync(', 1)[1].split('private static string ReadLogTail(', 1)[0]
assert 'private bool _logReadInFlight;' in form
assert 'if (_logReadInFlight) return;' in form
assert 'await Task.Run(() => ReadLogTail(Paths.Log, 300, 512 * 1024))' in log_async
assert 'latest.Length != expectedLength' in log_async
assert 'latest.LastWriteTimeUtc != expectedWriteUtc' in log_async
assert '_logViewDirty = true;' in log_async
assert '_logReadInFlight = false;' in log_async
assert 'private readonly System.Windows.Forms.Timer _settingsFilterTimer = new() { Interval = 160 };' in form
assert 'private readonly System.Windows.Forms.Timer _logFilterTimer = new() { Interval = 150 };' in form
assert '_logFilterTimer.Start();' in form
assert '_logFilterTimer.Dispose();' in form
assert '_settingsFilterTimer.Dispose();' in form
assert 'private static void SetMenuChecked(ToolStripMenuItem item, bool checkedValue)' in form
assert 'if (item.Checked != checkedValue) item.Checked = checkedValue;' in form
assert 'if (!string.Equals(_tray.Text, trayCaption, StringComparison.Ordinal))' in form
assert 'if (grid.IsDisposed || IsDisposed || Disposing ||\n                        _currentPage != "settings"' in form
assert 'var tabAtClick = _settingsTabs?.SelectedIndex ?? 0;' in form
assert '_settingsTabs?.SelectedIndex != tabAtClick' in form
assert 'private bool _smartRouteCommandBusy;' in form
assert 'private bool _unmatchedCommandBusy;' in form
assert 'if (_smartRouteCommandBusy || IsDisposed || Disposing) return;' in form
assert 'if (_unmatchedCommandBusy) return;' in form
assert '_engine.SetSmartGroupAsync(group, cancellation.Token)' in form
assert '_engine.SetUnmatchedVpnAsync(desiredVpn, cancellation.Token)' in form
assert '_engine.SetSmartGroupAsync(option.Key, CancellationToken.None)' not in form
assert 'Restore queue failed:' in form
assert 'Unable to show main window:' in form
assert 'Deferred restore refresh failed:' in form
assert 'Tray activation failed:' in form
print('PASS: 14.6.0 journal offload, stable tray, debounced filters and single-flight UI routing')

# 14.7.0 pinned sidebar tile/pages and reactive but safe preset changes.
sidebar_tiles = form.split('private void BuildSidebarQuickTiles()', 1)[1].split('private Button ModeBtn(', 1)[0]
assert 'sideLayout.RowCount = 4;' in form
assert 'sideLayout.Controls.Add(_sidebarQuickHost, 0, 2);' in form
assert 'sideLayout.Controls.Add(modePanel, 0, 3);' in form
assert 'var quickTilesHeight = shortSidebar ? 208 : w >= Px(1280) ? 290 : 238;' in form
assert '80 + quickTilesHeight + sidebarModeHeight' in form
assert 'ShowSidebarQuickPage(0);' in sidebar_tiles
assert 'new[] { false, true }' in sidebar_tiles
assert 'foreach (var option in UiText.RouteOptions)' in sidebar_tiles
assert 'UiText.PresetOptions(_engine.Config.Presets.Keys.OrderBy(x => x))' in sidebar_tiles
assert 'ApplyBehaviorPresetFromUi(key)' in sidebar_tiles
assert 'ApplyUnmatchedSelectionAsync(value)' in sidebar_tiles
assert 'SetSmartGroupFromUiAsync(key)' in sidebar_tiles
assert 'FlowDirection = FlowDirection.LeftToRight' in sidebar_tiles
assert 'WrapContents = true, AutoScroll = false' in sidebar_tiles
assert 'SidebarRouteTileText(key)' in sidebar_tiles
assert 'SidebarPresetTileText(key)' in sidebar_tiles
assert 'UiText.RouteOptions.Length != 11' in form
assert 'tilePage.ClientRectangle.Contains(tile.Bounds)' in form
assert 'new("Relay-Other-Smart", "Other Smart"' in (root / 'Source/ClashSmartWatchdog/UiUx.cs').read_text(encoding='utf-8')
assert 'UpdateSidebarQuickTiles(s);' in form
assert '_proxyRouteCombo.ItemHeight = 26;' in proxy_ui
assert 'refresh.Height = _proxyRouteCombo.Height;' in proxy_ui
assert 'refresh.MinimumSize = new Size(84, 0);' in proxy_ui
assert '_proxyRouteCombo.SizeChanged += (_, _) =>' in proxy_ui
assert 'refresh.Dock = DockStyle.None;' in proxy_ui
assert '_proxyRouteCombo.Dock = DockStyle.None;' in proxy_ui
engine = (root / 'Source/ClashSmartWatchdog/WatchdogEngine.cs').read_text(encoding='utf-8')
assert 'Interlocked.Exchange(ref _presetReviewPending, 1);' in engine
assert 'TakePresetReview(ref _presetReviewPending, reviewAllowed)' in engine
assert 'allowed && Interlocked.Exchange(ref pending, 0) != 0;' in engine
assert 'var target = BestEligible(candidates, current, hardFailure: false,' in engine
assert 'target != null && plan.Enough && !NetworkBusy()' in engine
assert 'if (_cfg.ManualNodeEnabled) return false;' in engine
assert 'if (NetworkBusy())' in engine
assert 'if (await Switch(managed, current, target.Name,' in engine
assert 'Mihomo подтвердил смену' in engine
print('PASS: 14.7.0 sidebar tiles, profile reaction and proxy control geometry')

# 14.7.1: the 14.7.0 green UI gate covered only 4/8 pages in Advanced.
# The published EXE must exercise every allowed page in both full modes,
# the separate Compact control tree, every quick-tile page, and native Proxy
# route/refresh alignment at each size. Only tests suppress automatic probes.
layout = form.split('internal bool ExerciseResponsiveLayoutForSelfTest()', 1)[1].split(
    'internal bool ExerciseSettingsEditorCancelForSelfTest()', 1)[0]
assert '"history", "diag", "logs", "help"' in layout
assert 'foreach (var key in new[] { "dash", "nodes", "diag", "help" })' in layout
assert 'foreach (var quickPage in new[] { 0, 1, 2, 3 })' in layout
assert '_sideLayout.GetRow(_sidebarQuickHost) != 2' in layout
assert '_sidebarQuickPages.Count(page => page.Visible) != 1' in layout
assert '_proxyRouteCombo.Height - _proxyRefreshButton.Height' in layout
assert 'ApplyUiMode(UiMode.Compact, resizeWindow: true);' in layout
assert 'ApplyUiMode(UiMode.Advanced, resizeWindow: false);' in layout
assert 'finally\n        {\n            _layoutSelfTestActive = false;' in layout
assert '&& !_layoutSelfTestActive' in form
assert '_proxyRefreshButton = refresh;' in form
# An offline controller must not be presented as a green "applied" route.
assert 'else if (!s.ApiOnline)' in form
assert 'text = "нет связи";' in form
assert '0 or 1 when !snapshot.ApiOnline =>' in form
assert '_ when !snapshot.ApiOnline =>' in form
assert 'Маршрут подтверждён Mihomo' in form
assert 'Не применено · Mihomo не подтвердил маршрут' in form
assert 'confirmed = await _engine.SetSmartGroupAsync(group, cancellation.Token)' in form
engine = (root / 'Source/ClashSmartWatchdog/WatchdogEngine.cs').read_text(encoding='utf-8')
assert 'await _routeChange.WaitAsync(ct);' in engine
assert 'root.All.Contains(group, StringComparer.Ordinal)' in engine
assert 'var confirmed = await _api.GetProxyAsync(_cfg.RootGroup, ct);' in engine
assert 'group.All.Contains(choice, StringComparer.Ordinal)' in engine
assert 'var confirmed = await _api.GetProxyAsync(_cfg.AllElseGroup, ct);' in engine
assert 'string? expectedPreset = null' in engine
assert 'Preset changed during Mihomo validation; stale profile switch cancelled.' in engine
assert '0, ct, presetAtReview' in engine
print('PASS: 14.7.1 all-mode navigation, triple quick tiles and acknowledged routing states')

assert 'private static void SelectRouteOption(ComboBox combo, string key)' in form
assert 'Вне Smart: ' in form
assert 'SelectRouteOption(combo, "CI-Manual-Route");' in form
assert 'combo.Items.RemoveAt(i);' in form
assert 'SyncSelectors(_snap);' in layout
print('PASS: external/manual route no longer leaves stale or blank Smart selectors')

# 14.7.2: detect accidental regressions that hide route/preset choices
# behind a clipped or invisible WinForms scrollbar at minimum resolution.
assert 'UiText.RouteOptions.Length != 11' in form
assert 'tilePage.ClientRectangle.Contains(tile.Bounds)' in form
assert 'FlowDirection = FlowDirection.LeftToRight' in sidebar_tiles
assert 'WrapContents = true, AutoScroll = false' in sidebar_tiles
assert 'SystemInformation.VerticalScrollBarWidth' not in sidebar_tiles
print('PASS: 14.7.2 all route and behavior tiles visible without scrolling')


# 14.8.0: genuinely separated, centered tiles with anti-aliased rounded corners.
assert 'var button = new DarkTileButton' in sidebar_tiles
assert 'TextAlign = ContentAlignment.MiddleCenter' in sidebar_tiles
assert 'new Padding(LogicalToDeviceUnits(3))' in sidebar_tiles
assert 'var gap = LogicalToDeviceUnits(3);' in sidebar_tiles
tile_art = (root / "Source/ClashSmartWatchdog/DarkTileButton.cs").read_text(encoding="utf-8")
assert 'SmoothingMode.AntiAlias' in tile_art and 'FillPath(brush, path)' in tile_art
assert 'var sidebarWidth = Px(w >= Px(1200) ? 224 : 184);' in form
assert 'Math.Min(LogicalToDeviceUnits(116)' in sidebar_tiles
assert 'Math.Min(LogicalToDeviceUnits(66)' in sidebar_tiles
assert 'TileSelected != selected' in sidebar_tiles
assert 'var spacious = Height >= LogicalToDeviceUnits(52)' in tile_art
assert 'TileCategory == "route"' in tile_art and 'TileCategory == "preset"' in tile_art
print("PASS: 14.8.2 wide-desktop quick-setting cards use two-level vector tile geometry")
