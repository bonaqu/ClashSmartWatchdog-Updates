#!/usr/bin/env python3
"""Byte-for-byte tests for release packaging and unchanged routing/engine logic."""
from pathlib import Path
import hashlib
import io
import json
import re
import zipfile

ROOT = Path(__file__).resolve().parents[1]
sha = lambda blob: hashlib.sha256(blob).hexdigest()
version = json.loads((ROOT / 'manifest.json').read_text(encoding='utf-8'))['version']
assert version == '14.9.60', version
build_info = (ROOT / 'Source/ClashSmartWatchdog/BuildInfo.cs').read_text(encoding='utf-8')
project = (ROOT / 'Source/ClashSmartWatchdog/ClashSmartWatchdog.csproj').read_text(encoding='utf-8')
app_manifest = (ROOT / 'Source/ClashSmartWatchdog/app.manifest').read_text(encoding='utf-8')
launcher = (ROOT / 'START_HERE.cmd').read_text(encoding='ascii')
assert f'Version = "{version}"' in build_info, 'BuildInfo version mismatch'
assert f'<Version>{version}</Version>' in project, 'MSBuild product version mismatch'
assert f'<AssemblyVersion>{version}.0</AssemblyVersion>' in project, 'AssemblyVersion mismatch'
assert f'<FileVersion>{version}.0</FileVersion>' in project, 'FileVersion mismatch'
assert f'version="{version}.0"' in app_manifest, 'Win32 manifest version mismatch'
assert f'V{version} FINAL INSTALL: PASS' in launcher, 'Launcher version mismatch'
for rel, expected in json.loads((ROOT / 'Tests/critical-mechanics-sha256.json').read_text()).items():
    actual = sha((ROOT / rel).read_bytes())
    assert actual == expected, f'CRITICAL MECHANICS CHANGED: {rel}'

with zipfile.ZipFile(ROOT / 'Payload/SourceBundle.zip') as bundle:
    expected_paths = {
        file.relative_to(ROOT / 'Source').as_posix()
        for file in (ROOT / 'Source').rglob('*') if file.is_file()
        and not any(part in {'bin', 'obj', '__pycache__'}
                    for part in file.relative_to(ROOT / 'Source').parts)
    }
    assert set(bundle.namelist()) == expected_paths, 'Source bundle file list mismatch'
    for name in expected_paths:
        assert bundle.read(name) == (ROOT / 'Source' / name).read_bytes(), name

sha_lines = (ROOT / 'SHA256SUMS.txt').read_text('ascii').splitlines()
manifested = set()
for line in sha_lines:
    match = re.fullmatch(r'([a-f0-9]{64})  (.+)',line)
    assert match, f'Bad SHA256 manifest line: {line}'
    rel = match.group(2)
    assert rel not in manifested, f'Duplicate SHA256 line: {rel}'
    manifested.add(rel)
    assert sha((ROOT / rel).read_bytes()) == match.group(1), f'SHA256 mismatch: {rel}'
# GitHub Actions checkout creates .git metadata; Windows CI creates .ci-output
# after checkout, and developer tools may create local build/cache directories.
# None of those belong to the distributable release checksum manifest.
TRANSIENT_COMPONENTS = {'.git', '.ci-output', '.ci-winapp-ui', '.vs', '.vscode', 'outputs', '__pycache__',
                        'bin', 'obj', '.venv', 'TestResults'}
def expected_release_file(path):
    parts = path.relative_to(ROOT).parts
    rel = path.relative_to(ROOT).as_posix()
    historical_root = len(parts) == 1 and (
        re.fullmatch(r'AUDIT_(FINAL|INSTALLER)_.*\.md', rel, re.I) or
        re.fullmatch(r'(INSTALL_14_8_2_README|RELEASE_NOTES_14_8_[34]_RU)\.md', rel, re.I) or
        re.fullmatch(r'(OPEN|SELF_TEST|UNINSTALL|ROLLBACK_PREVIOUS)_V13\.cmd', rel, re.I) or
        rel in {'.gitattributes', '.gitignore'})
    historical_docs = (re.fullmatch(r'Docs/[^/]*_1[34]_\d+.*\.md', rel, re.I) and
                       rel != 'Docs/RELEASE_NOTES_14_3_25_RU.md') or rel == 'Docs/README_HISTORY_RU.md'
    retired = parts[0] in {'Legacy_V11_3', 'Legacy_Archives'} or rel in {
        'ROLLBACK_PREVIOUS_V14.cmd', 'ROLLBACK_TO_V11_3.cmd',
        'Scripts/Rollback-Previous-V13.ps1', 'Scripts/Rollback-To-V11.ps1'}
    return not historical_root and not historical_docs and not retired and path.is_file() and path != ROOT / 'SHA256SUMS.txt' and not any(
        part in TRANSIENT_COMPONENTS for part in parts)
actual_files = {x.relative_to(ROOT).as_posix() for x in ROOT.rglob('*') if expected_release_file(x)}
assert manifested == actual_files, f'Manifest entries mismatch: missing={actual_files-manifested}, extra={manifested-actual_files}'
assert not any(p.startswith(('Legacy_V11_3/', 'Legacy_Archives/')) for p in manifested)
assert not any(p in manifested for p in ('ROLLBACK_PREVIOUS_V14.cmd', 'ROLLBACK_TO_V11_3.cmd', 'Scripts/Rollback-Previous-V13.ps1', 'Scripts/Rollback-To-V11.ps1'))

for file in [*ROOT.glob('*.cmd'), *ROOT.glob('Scripts/*.ps1')]:
    blob = file.read_bytes()
    assert all(byte < 128 for byte in blob), f'Non-ASCII Windows script: {file}'
    assert b'\n' not in blob.replace(b'\r\n',b''), f'Non-CRLF Windows script: {file}'

form = (ROOT/'Source/ClashSmartWatchdog/MainForm.cs').read_text(encoding='utf-8')
preflight = (ROOT/'Scripts/Preflight-V13.ps1').read_text('ascii')
checks = ['UiHangMonitor', 'SetTextIfChanged', 'NodeGridSignature', 'DpiChanged +=',
          'ExerciseResponsiveLayoutForSelfTest', 'ShowPage("connections")']
for check in checks:
    assert check in form, check
assert "'var headerTop\\s*=\\s*Px\\(narrow\\s*\\?'" in preflight, 'Obsolete preflight header check'
# The DNS operational probe must be truthful but non-blocking during installation.
# A missing Mihomo API/root group or probe listener remains FAIL by default.
diag = (ROOT / 'Source/ClashSmartWatchdog/Diagnostics.cs').read_text(encoding='utf-8')
gemini_block = diag.split('using var d = await api.DnsQueryAsync("gemini.google.com"', 1)[1].split('// SQLite history', 1)[0]
assert 'GeminiRuntimeProbe.ClassifyDnsAnswer' in gemini_block
assert 'Name = "Gemini DNS"' in gemini_block and 'Status = "WARN"' in gemini_block, (
    'Gemini DNS must be visible and non-blocking during installation')
assert 'optional: true' not in gemini_block, 'Gemini DNS warning path must not become a FAIL gate'
assert 'Name = "Телеметрия /traffic", Status = "SKIP"' in diag
assert 'if (!includeRuntime)' in diag and 'if (!cfg.TrafficWebSocketEnabled)' in diag
assert 'await Add("Mihomo API"' in diag and 'await Add("Главная группа"' in diag
assert 'await Add("Probe-listener"' in diag
# These must remain installation-blocking; a DNS exception cannot downgrade them.
for required, ending in [
    ('Mihomo API', 'await Add("Главная группа"'),
    ('Probe-listener', 'await Add("Правила Clash"'),
    ('Правила Clash', 'using var d = await api.DnsQueryAsync("gemini.google.com"'),
]:
    section = diag.split('await Add("' + required + '"', 1)[1].split(ending, 1)[0]
    assert 'optional: true' not in section, 'Unexpected downgrade of mandatory check: ' + required
installer = (ROOT / 'Scripts/Install-V13.ps1').read_text(encoding='ascii')
assert '$testWarnings' in installer and 'V14 staged self-test failed' in installer
workflow = (ROOT / '.github/workflows/windows-ci.yml').read_text()
for check in ['runs-on: windows-2025','dotnet-version:', 'Verify-Windows.ps1', 'if: success()']:
    assert check in workflow, check
print('PASS: immutable core & Clash profiles, source bundle, SHA256, ASCII/CRLF, UI/CI contracts')

# CI must execute a controlled HTTP 500 DNS fixture, not depend on a user VPN.
mock = (ROOT / 'Tests/mock_mihomo.py').read_text(encoding='utf-8')
ci = (ROOT / '.github/scripts/Verify-Windows.ps1').read_text(encoding='utf-8')
assert "'/dns/query'" in mock and 'status=500' in mock
assert 'Start-Process' in ci and 'mock_mihomo.py' in ci
assert 'DNS upstream HTTP 500 must be reported as WARN' in ci
print('PASS: DNS warning policy, CI DNS-500 mock regression guard')

# Version-specific regression policy: live membership validation + explicit pin,
# no DataGridView in-cell editing or ephemeral choice menu in CellDoubleClick.
form = (ROOT/'Source/ClashSmartWatchdog/MainForm.cs').read_text(encoding='utf-8')
engine = (ROOT/'Source/ClashSmartWatchdog/WatchdogEngine.cs').read_text(encoding='utf-8')
config = (ROOT/'Source/ClashSmartWatchdog/AppConfig.cs').read_text(encoding='utf-8')
assert 'private bool _settingsEditorOpen;' in form
# Quick settings use in-cell editors; advanced settings retain modal edits.
assert 'grid.ReadOnly = false' in form and 'dialog.ShowDialog(this)' in form
assert 'BeginInlineSettingEdit(grid, rowIndex, valueColumn)' in form
assert 'grid.BeginEdit(true);' in form
assert 'editor.ReadOnly = isSecret || (!simpleMode && editor is not DataGridViewComboBoxCell);' in form
assert 'ShowSettingChoiceMenu(' not in form
assert 'SetManualNodeAsync(' in form and 'ResumeAutomaticSelectionAsync(' in form
assert 'ManualNodeEnabled' in config and '[Browsable(false)]' in config
assert 'await _routeChange.WaitAsync(ct);' in engine
assert 'proxyGroup.All.Contains(node, StringComparer.Ordinal)' in engine
assert 'if (_cfg.ManualNodeEnabled) return false;' in engine
assert 'IsSwitchStillAuthorized(_cfg.ManualNodeEnabled, group, root.Now' in engine
assert 'var confirmed = await _api.GetProxyAsync(group, ct);' in engine
print('PASS: safe settings dialog and manual/auto node-mode structural guards')

# V14.3.21: preserve explicit proxy intent during asynchronous UI updates.
assert '_selectedNodeName' in form and '_rebuildingNodeRows' in form
assert '_nodes.SelectedRows.Count != 1' in form and '_nodes.SelectedRows[0].Tag as string' in form
assert '_nodes.CurrentCell = selection >= 0 ? rows[selection].Cells[0] : null;' in form and '_nodes.ClearSelection();' in form
assert 'if (selection >= 0) rows[selection].Selected = true;' in form and 'UpdateManualNodeStatus();' in form
assert 'c.SelectedItem is UiOption option ? option.Key' in form
assert 'UiText.PresetOptions(_engine.Config.Presets.Keys.OrderBy(x => x))' in form
assert 'OpenSettingEditor(grid, rowIndex, valueColumn, valueColumn)' in form
assert 'grid.CellDoubleClick += (_, e) =>' in form
assert 'grid.BeginInvoke((Action)(() =>' in form
# These deliberately broken replacements must be rejected.
for before, after, guard in [
    ('_nodes.SelectedRows.Count != 1', '_nodes.SelectedRows.Count < 0', '_nodes.SelectedRows.Count != 1'),
    ('_nodes.CurrentCell = selection >= 0 ? rows[selection].Cells[0] : null;', '// no clear',
     '_nodes.CurrentCell = selection >= 0 ? rows[selection].Cells[0] : null;'),
    ('c.SelectedItem is UiOption option ? option.Key', 'c.SelectedItem?.ToString()', 'c.SelectedItem is UiOption option ? option.Key'),
]:
    assert before in form and guard not in form.replace(before, after)
print('PASS: V14.3.21 stable node identity and safe preset-key editor guards')

apphost=(ROOT/'Source/ClashSmartWatchdog/AppHost.cs').read_text(encoding='utf-8')
ci=(ROOT/'.github/scripts/Verify-Windows.ps1').read_text(encoding='utf-8')
assert 'ExerciseManualNodeSelectionForSelfTest()' in form
assert 'UI-TEST-ALPHA' in form and 'UI-TEST-BETA' in form
assert 'nodeSelectionPersistencePassed' in apphost and 'nodeSelectionPersistencePassed' in ci
print('PASS: Windows staged selection-reorder/removal regression gate present')
