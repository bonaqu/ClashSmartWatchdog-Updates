#!/usr/bin/env python3
"""14.9.65 compact sidebar and inline quick-setting regression contracts.

Source-only cross-platform checks. Actual WinForms geometry and editing must
also pass the Windows STA ui-loop self-test during staged installation.
"""
from pathlib import Path
import json

root = Path(__file__).resolve().parents[1]
form = (root / "Source/ClashSmartWatchdog/MainForm.cs").read_text("utf-8")
brand = (root / "Source/ClashSmartWatchdog/WatchdogBrandMark.cs").read_text("utf-8")
tile = (root / "Source/ClashSmartWatchdog/DarkTileButton.cs").read_text("utf-8")
host = (root / "Source/ClashSmartWatchdog/AppHost.cs").read_text("utf-8")
installer = (root / "Scripts/Install-V13.ps1").read_text("ascii")
manifest = json.loads((root / "manifest.json").read_text("utf-8"))
build = (root / "Source/ClashSmartWatchdog/BuildInfo.cs").read_text("utf-8")
project = (root / "Source/ClashSmartWatchdog/ClashSmartWatchdog.csproj").read_text("utf-8")
app_manifest = (root / "Source/ClashSmartWatchdog/app.manifest").read_text("utf-8")

assert manifest["version"] == "14.9.65"
assert 'Version = "14.9.65"' in build
assert 'version="14.9.65.0"' in app_manifest
assert "<Version>14.9.65</Version>" in project

quick = form.split("private void BuildSidebarQuickTiles()", 1)[1].split(
    "private Button ModeBtn(", 1
)[0]
responsive = form.split("private void ApplyResponsiveLayout()", 1)[1].split(
    "private void UpdateSettingsScrollableHeight()", 1
)[0]
settings = form.split("private void BuildSettings()", 1)[1].split(
    "private void BuildLogs()", 1
)[0]
grid = form.split("private void ConfigureSettingsGrid(DataGridView grid, bool simpleMode)", 1)[1].split(
    "private void FitSettingsColumns(", 1
)[0]
edit = form.split("private void BeginInlineSettingEdit(", 1)[1].split(
    "private void OpenSettingEditor(", 1
)[0]

# Two-line CLASH / SMART WATCHDOG brand; eight sidebar destinations fit.
assert 'new WatchdogBrandMark' in form
assert 'Title = "CLASH", Subtitle = "SMART WATCHDOG"' in brand
assert "умный failover для Clash" not in form
assert "navItemHeight = shortSidebar ? 22 : 28" in responsive
assert "navItemGap = shortSidebar ? 4 : 6" in responsive
assert "var sidebarWidth = Px(w >= Px(1200) ? 224 : 184)" in responsive
assert "var quickTilesHeight = shortSidebar ? 208 : w >= Px(1280) ? 290 : 238" in responsive
assert "var availableNavHeight = Math.Max(0" in responsive
assert "visibleNav * Px(navItemHeight + navItemGap)" in responsive

# Three full pages always pinned, with back-title-forward in a single row.
assert "RowCount = 3" in quick
assert 'Pager("‹", "Предыдущая страница' in quick
assert 'Pager("›", "Следующая страница' in quick
assert "navigator.Controls.Add(previous, 0, 0)" in quick
assert "navigator.Controls.Add(_sidebarQuickPageTitle, 1, 0)" in quick
assert "navigator.Controls.Add(next, 2, 0)" in quick
assert "shell.Controls.Add(_sidebarQuickStatus" not in quick
assert "AccessibleDescription = fullStatus" in quick
assert "UiText.RouteOptions" in quick
assert "UiText.PresetOptions" in quick
assert "ApplyUnmatchedSelectionAsync(value)" in quick
assert "new DarkTileButton" in quick
assert "horizontalIcon" in tile and 'TileCategory == "route"' in tile
assert "Width - LogicalToDeviceUnits(33)" in tile

# Rename BOTH settings tabs and eliminate modal requirement in Quick.
assert 'tabs.AddTab("Быстрые настройки", simple)' in settings
assert 'tabs.AddTab("Все настройки", all)' in settings
assert "grid.ReadOnly = false" in grid
assert "BeginInlineSettingEdit(grid, rowIndex, valueColumn)" in grid
assert "grid.CellEndEdit += (_, e) => CommitInlineSettingEdit" in grid
assert "grid.CurrentCellDirtyStateChanged" in grid
assert 'grid.CellDoubleClick' in grid and "if (!simpleMode" in grid
assert "DataGridViewComboBoxCell" in form
assert "var isSecret = pd.Name.Equals(" in form
assert "editor.ReadOnly = isSecret || (!simpleMode && editor is not DataGridViewComboBoxCell)" in form
assert "TryConvertSettingValue(pd, raw, out var value, out var error)" in edit
assert "pd.SetValue(_engine.Config, value)" not in edit
assert "EditSetting(pd, value)" in edit
assert "_settingsDraft.Set(_engine.Config, pd, value)" in form
assert "_settingsDraft.Apply(_engine.Config, next => next.Save())" in form
assert "_settingsRestartRequired |= restart" in form
assert "SettingsDraft.RunSelfTest()" in form
assert "SpeedExplanationSelfTest()" in form
assert "QueueSettingsGridRefresh()" in edit

# Live Windows stage must validate the real dropdown AND cancel behavior.
assert "ExerciseQuickSettingsInlineForSelfTest()" in form
# A previous package built the entire UI, but its construction gate still
# required both tables ReadOnly, incompatible with in-cell Quick Settings.
# Keep the gate and editor policy sourced from the same named checks.
assert '["quickSettingsEditable"] = !_settingsSummary.ReadOnly' in form
assert '["allSettingsSelectiveEditing"] = !_settingsAll.ReadOnly' in form
assert 'ConstructionReady => ConstructionChecks.Values.All' in form
assert 'var constructionChecks = form.ConstructionChecks;' in host
assert 'result["constructionChecks"] = constructionChecks;' in host
assert 'result["failedConstructionChecks"] = constructionChecks' in host
assert '_settingsSummary.ReadOnly && _settingsAll.ReadOnly' not in form
assert '["quickSettingsEditable"] = _settingsSummary.ReadOnly' not in form

assert "settingsInlinePassed = form.ExerciseQuickSettingsInlineForSelfTest()" in host
assert "settingsInlinePassed &&" in host
assert 'result["settingsInlinePassed"] = settingsInlinePassed' in host
assert "[bool]$uiLoopResult.settingsInlinePassed" in installer
print("PASS: 14.9.65 sidebar, full quick tiles and native one-click settings guards")
