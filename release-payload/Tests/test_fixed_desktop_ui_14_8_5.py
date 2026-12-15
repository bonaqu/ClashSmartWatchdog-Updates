#!/usr/bin/env python3
"""14.9.65 release guard: fixed desktop window and uncropped WinForms surfaces.

Static checks complement, not replace, the mandatory Windows STA layout and
installer tests. No Mihomo API calls, routing side effects or test fixtures.
"""
from pathlib import Path
import json
import re

root = Path(__file__).resolve().parents[1]
form = (root / "Source/ClashSmartWatchdog/MainForm.cs").read_text(encoding="utf-8")
project = (root / "Source/ClashSmartWatchdog/ClashSmartWatchdog.csproj").read_text(encoding="utf-8")
manifest = json.loads((root / "manifest.json").read_text(encoding="utf-8"))
assert manifest["version"] == "14.9.65"
assert '<Version>14.9.65</Version>' in project
assert 'Size = new Size(1289, 936);' in form
assert 'ApplyUiMode(initialMode, resizeWindow: initialMode == UiMode.Compact);' in form
assert 'internal sealed class OutlinedUiLabel : Label' in form
assert 'UiCorners.PaintSurface(e.Graphics, this, 5, DarkUiPalette.Border);' in form

fixed = form.split("private void ApplyWindowSizeConstraints(UiMode mode)", 1)[1].split(
    "private void SetUiMode(UiMode mode)", 1
)[0]
assert 'var fullSize = new Size(LogicalToDeviceUnits(1289), LogicalToDeviceUnits(936));' in fixed
assert 'MinimumSize = fullSize;' in fixed
assert 'MaximumSize = fullSize;' in fixed
assert 'MaximizeBox = false;' in fixed
assert 'UiWindowPlacement.ClampFixedToWorkArea(Bounds, visible)' in fixed
assert 'if (mode == UiMode.Compact)' in fixed
assert 'MaximumSize = System.Drawing.Size.Empty;' in fixed
assert '_layoutSelfTestActive' in fixed

switch = form.split("private void ApplyUiMode(UiMode mode, bool resizeWindow)", 1)[1].split(
    "private void SetNodeColumnVisibility(", 1
)[0]
assert switch.count("ApplyWindowSizeConstraints(mode);") == 2
assert 'Bounds = new Rectangle(x, y, 700, 370);' in switch
assert 'MinimumSize = new Size(560, 360);' in fixed
assert 'restoringFromCompact = _appliedMode == UiMode.Compact' in switch
assert 'UiWindowPlacement.ClampFixedToWorkArea(candidate, work)' in switch
assert 'new OutlinedUiLabel()' in form
placement = (root / "Source/ClashSmartWatchdog/UiWindowPlacement.cs").read_text(encoding="utf-8")
assert 'internal static Rectangle ClampFixedToWorkArea(' in placement
assert 'fixedClamp == new Rectangle(631, 188, 1289, 892)' in placement
assert 'fixedSmall == new Rectangle(0, 0, 1289, 892)' in placement
assert 'fixedNegative == new Rectangle(-1800, 188, 1289, 892)' in placement
assert 'ApplyWindowSizeConstraints(_appliedMode);' in form

sidebar = form.split("private void BuildBody()", 1)[1].split(
    "private void BuildCompactView()", 1
)[0]
brand = (root / 'Source/ClashSmartWatchdog/WatchdogBrandMark.cs').read_text(encoding='utf-8')
assert 'Title = "CLASH", Subtitle = "SMART WATCHDOG"' in brand
assert 'new WatchdogBrandMark { Dock = DockStyle.Fill' in sidebar
assert 'sideLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 80));' in sidebar
assert 'Text = "WATCHDOG"' not in sidebar

header = form.split("private void BuildHeader()", 1)[1].split(
    "private void BuildBody()", 1
)[0]
assert '_headerQuick.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));' in header
assert 'var quickHeight = collapseQuick ? 0 : Px(112);' in form
assert '_headerQuick.RowStyles[0].Height = Px(58);' in form

modes = form.split("private void ApplyResponsiveLayout()", 1)[1].split(
    "private void FitDashboardSummaryHeight(", 1
)[0]
assert 'var sidebarModeHeight = shortSidebar ? 114 : 128;' in modes
assert '_modePanel.RowStyles[index].Height = Px(shortSidebar ? 29 : 34);' in modes
assert 'button.MinimumSize = System.Drawing.Size.Empty;' in modes
assert 'var availableNavHeight = Math.Max(0, _sidebar.ClientSize.Height - Px(80 +' in modes

quick = form.split("private void BuildSidebarQuickTiles()", 1)[1].split(
    "private Button ModeBtn(", 1
)[0]
assert '(clientHeight - gap * 8 - LogicalToDeviceUnits(6)) / 3' in quick

connection = form.split("private void BuildConnections()", 1)[1].split(
    "private void SelectConnectionView(", 1
)[0]
assert '_connectionsSearch.Margin = new Padding(0, 0, 8, 0);' in connection
assert '_connectionsSearch.Dock = DockStyle.Fill;' in connection
assert '_connectionsSearch.AutoSize = false;' in connection

dashboard = form.split("private Control BuildDashboardQuickSettings()", 1)[1].split(
    "private void BuildNodes()", 1
)[0]
assert 'layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));' in dashboard

smoke = form.split("internal bool ExerciseResponsiveLayoutForSelfTest()", 1)[1].split(
    "internal bool ExerciseSettingsEditorCancelForSelfTest()", 1
)[0]
for check in ("LayoutFailure(33)", "LayoutFailure(34)", "LayoutFailure(35)",
              "LayoutFailure(36)", "LayoutFailure(37)"):
    assert check in smoke, check
assert "ApplyWindowSizeConstraints(previousMode);" in smoke
assert "_normalBounds = previousNormalBounds;" in smoke
assert re.search(r"foreach \(var logical in new\[\] \{ new Size\(880, 580\)", smoke)

print("PASS: 14.9.65 fixed full-size shell, independently compact UI, visible edges, brand and Connections filter")
