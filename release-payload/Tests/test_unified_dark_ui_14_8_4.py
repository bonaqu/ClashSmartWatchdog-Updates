#!/usr/bin/env python3
"""14.9.65 unified WinForms UI controls and designer/source safety contracts.

These assertions protect source-level integration; a real Windows UI-loop
self-test is still required to prove runtime HWND colors and layout.
"""
from pathlib import Path
import json

root = Path(__file__).resolve().parents[1]
main = (root / "Source/ClashSmartWatchdog/MainForm.cs").read_text("utf-8")
editor = (root / "Source/ClashSmartWatchdog/DarkGridEditorTheme.cs").read_text("utf-8")
palette = (root / "Source/ClashSmartWatchdog/DarkUiControls.cs").read_text("utf-8")
visual = (root / "Tests/test_visual_contract.py").read_text("utf-8")
manifest = json.loads((root / "manifest.json").read_text("utf-8"))
host = (root / "Source/ClashSmartWatchdog/AppHost.cs").read_text("utf-8")
installer = (root / "Scripts/Install-V13.ps1").read_text("ascii")

settings = main.split("private void BuildSettings()", 1)[1].split("private void BuildLogs()", 1)[0]
history = main.split("private void BuildHistory()", 1)[1].split("private void BuildDiagnostics()", 1)[0]
connections = main.split("private void BuildConnections()", 1)[1].split("private void SelectConnectionView(", 1)[0]
logs = main.split("private void BuildLogs()", 1)[1].split("private void BuildHelp()", 1)[0]
help_page = main.split("private void BuildHelp()", 1)[1].split("private void BuildSidebarQuickTiles()", 1)[0]
grid = main.split("private void ConfigureSettingsGrid(DataGridView grid, bool simpleMode)", 1)[1].split("private void FitSettingsColumns(", 1)[0]
assert manifest["version"] == "14.9.65"

# Settings have content first, a compact footer, a dark inline editor and
# accessible filter that does not collapse to the bottom of a tall container.
assert 'var intro = PageIntro(' not in settings
assert 'root.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));' in settings
assert 'root.Controls.Add(settingsWorkspace, 0, 1);' in settings
assert 'tabs.SetToolbar(settingsToolbar, LogicalToDeviceUnits(72));' in settings
assert 'settingsWorkspace.Controls.Add(tabs, 0, 0);' in settings
assert 'settingsWorkspace.Controls.Add(filters, 0, 0);' not in settings
assert 'public void SetToolbar(Control toolbar, int logicalHeight)' in palette
assert 'root.Controls.Add(actions, 0, 2);' in settings
assert '_settingsSearch.AutoSize = false;' in settings
assert '_settingsCategory.Margin = new Padding(0, 1, 8, 1);' in settings
assert 'StyleGridEditors(grid);' in grid
assert 'grid.ReadOnly = false;' in grid
assert 'DataGridViewComboBoxCell' in main
assert 'FlatStyle = FlatStyle.Flat' in main
assert 'Editor' not in manifest.keys()

# An actual reused ComboBox editor MUST be recolored/owner-drawn at runtime.
assert 'grid.EditingControlShowing +=' in editor
assert 'combo.DrawMode = DrawMode.OwnerDrawFixed;' in editor
assert 'combo.DrawItem -= DrawComboItem;' in editor
assert 'combo.DrawItem += DrawComboItem;' in editor
assert 'editor.BackColor = DarkUiPalette.Surface2;' in editor
assert 'editor.ForeColor = DarkUiPalette.Text;' in editor
assert 'args.CellStyle.BackColor = DarkUiPalette.Surface2;' in editor
assert 'args.CellStyle.ForeColor = DarkUiPalette.Text;' in editor
assert 'args.CellStyle.SelectionBackColor = DarkUiPalette.Hover;' in editor
assert 'args.CellStyle.SelectionForeColor = DarkUiPalette.Text;' in editor
assert 'text.BorderStyle = BorderStyle.None;' in editor
assert 'using (var brush = new SolidBrush(fill))' in editor
assert 'presetEditor.DrawMode == DrawMode.OwnerDrawFixed' in main
assert 'numericEditor.BackColor.ToArgb() == DarkUiPalette.Surface2.ToArgb()' in main
assert 'settingsInlinePassed = form.ExerciseQuickSettingsInlineForSelfTest()' in host
assert '[bool]$uiLoopResult.settingsInlinePassed' in installer

# Structural bars use an explicit search-flex region and fixed action widths.
assert 'actionBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));' in connections
assert '_connectionsSearch.AutoSize = false;' in connections
assert 'tools.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));' in logs
assert '_logSearch.AutoSize = false;' in logs
assert '_logCollapseWs.BackColor = DarkUiPalette.Hover;' in logs
assert 'root.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));' in history
assert '_historyNode.Margin = new Padding(0, 1, 14, 1);' in history
assert '_historyRange.Margin = new Padding(0, 1, 6, 1);' in history
assert 'var actions = new BufferedUiPanel' in help_page
assert 'var actions = CardPanel();' not in help_page
assert 'root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));' in help_page
assert 'root.RowStyles.Add(new RowStyle(SizeType.Absolute, LogicalToDeviceUnits(150)));' in help_page
assert 'Проверить обновления' in help_page
assert 'label.BorderStyle = BorderStyle.None;' in main
assert 'var sidebarWidth = Px(w >= Px(1200) ? 224 : 184);' in main
assert '_settingsLayout.RowStyles[2].Height = Px(pageWidth < Px(620) ? 82 : 56);' in main
assert '_settingsLayout.RowStyles[2].Height < LogicalToDeviceUnits(56)' in main

# The existing source-based visual contracts must be updated too.
assert "var sidebarWidth = Px(w >= Px(1200) ? 224 : 184);" in visual
assert "var sidebarWidth = Px(w >= Px(1280) ? 254 : 196);" not in visual
assert "14.9.65" in (root / "Tests/test_compact_sidebar_inline_settings.py").read_text("utf-8")
assert "DarkNativeTheme" in palette
print("PASS: unified 14.9.65 dark controls, compact bars, native edit lifecycle and version")
