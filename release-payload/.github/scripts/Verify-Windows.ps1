#requires -Version 7.0
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$out = Join-Path $root '.ci-output'
$publish = Join-Path $out 'publish'
New-Item -ItemType Directory -Force -Path $publish | Out-Null

# Exercise the exact Windows PowerShell 5.1 ZIP generator used by START_HERE.
# A prior source-archive release failed here due to ZIP entry separators.
$windowsPs51 = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
if (-not (Test-Path -LiteralPath $windowsPs51)) { throw 'Missing Windows PowerShell 5.1 in CI.' }
& $windowsPs51 -NoLogo -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'Scripts\Prepare-Source-Release.ps1')
if ($LASTEXITCODE -ne 0) { throw 'Windows PS 5.1 release snapshot creation failed.' }
& python (Join-Path $root 'Tests\verify_package.py')
if ($LASTEXITCODE -ne 0) { throw 'Windows PS 5.1 source ZIP identity verification failed.' }

# Source edits in a PR invalidate the previously bundled release snapshot.
# Assert protected core/Clash hashes first, rebuild the runner-only package, then
# run the original strict byte-for-byte release validation.
& python (Join-Path $root 'Tests\prepare_ci_checkout.py')
if ($LASTEXITCODE -ne 0) { throw 'Protected mechanics or CI checkout preparation failed' }
& python (Join-Path $root 'Tests\verify_package.py')
if ($LASTEXITCODE -ne 0) { throw 'Package and critical-mechanics integrity check failed' }
& python (Join-Path $root 'Tests\test_unified_dark_ui_14_8_4.py')
if ($LASTEXITCODE -ne 0) { throw '14.8.5 dark UI/control contracts failed' }
& python (Join-Path $root 'Tests\test_fixed_desktop_ui_14_8_5.py')
if ($LASTEXITCODE -ne 0) { throw '14.8.5 desktop geometry or toolbar alignment regression' }
& python (Join-Path $root 'Tests\test_compact_sidebar_inline_settings.py')
if ($LASTEXITCODE -ne 0) { throw '14.8.3 quick-settings editor/sidebar regression' }
& python (Join-Path $root 'Tests\test_startup_tooltip_lifecycle.py')
if ($LASTEXITCODE -ne 0) { throw 'Unsafe WinForms tooltip shutdown or startup token/mutex regression' }
& python (Join-Path $root 'Tests\test_winforms_designer_contract.py')
if ($LASTEXITCODE -ne 0) { throw 'Custom WinForms controls violate explicit designer serialization policy' }
& python (Join-Path $root 'Tests\test_preflight_source_patterns.py')
if ($LASTEXITCODE -ne 0) { throw 'Preflight source contracts are stale or inconsistent' }
& python (Join-Path $root 'Tests\test_visual_contract.py')
if ($LASTEXITCODE -ne 0) { throw 'Interactive design controls or sidebar layout regression' }
& python (Join-Path $root 'Tests\test_operational_contract.py')
if ($LASTEXITCODE -ne 0) { throw 'Storage, diagnostics or bounded logging contract regression' }
& (Join-Path $root 'Tests\Verify-Installer-Scenarios.ps1')
if (-not $?) { throw 'Windows installer scenario tests failed' }
& (Join-Path $root 'Tests\Verify-Release-Preparation.ps1')
if (-not $?) { throw 'Real PowerShell source-release regression failed' }
# Use the same production preflight as the transactional local installer.
& (Join-Path $root 'Scripts\Preflight-V13.ps1') -PackageRoot $root
if (-not $?) { throw 'Production preflight failed' }

$project = Join-Path $root 'Source\ClashSmartWatchdog\ClashSmartWatchdog.csproj'
$logPath = Join-Path $out 'publish.log'
& dotnet publish $project -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:PublishTrimmed=false -o $publish *> $logPath
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed (see $logPath)" }
$exe = Join-Path $publish 'ClashSmartWatchdog.exe'
if (-not (Test-Path $exe)) { throw 'Missing published EXE' }
& (Join-Path $root 'Tests\Verify-Isolated-Startup.ps1') -Exe $exe -OutputDir (Join-Path $out 'isolated-startup')
if (-not $?) { throw 'Per-root startup isolation regression failed' }
$version = [string]((Get-Content (Join-Path $root 'manifest.json') -Raw | ConvertFrom-Json).version)

function Invoke-IsolatedProbe {
    param([Parameter(Mandatory)][string]$Name,[Parameter(Mandatory)][string]$Flag,[int]$TimeoutSeconds=40)
    $data = Join-Path $out "data-$Name"
    $json = Join-Path $out "$Name.json"
    New-Item -ItemType Directory -Force -Path $data | Out-Null
    $arguments = @($Flag, '--json-out', ('"' + $json + '"'), '--data-root', ('"' + $data + '"'))
    $process = Start-Process -FilePath $exe -ArgumentList $arguments -WindowStyle Hidden -PassThru
    try {
        if (-not $process.WaitForExit($TimeoutSeconds * 1000)) {
            try { $process.Kill($true) } catch { }
            throw "$Name timeout after $TimeoutSeconds seconds; UI may be deadlocked"
        }
        if ($process.ExitCode -ne 0) {
            $detail = if (Test-Path $json) { Get-Content -Raw -Encoding UTF8 $json } else { 'No test JSON was written' }
            Write-Host "$Name diagnostic: $detail"
            throw "$Name failed: exit=$($process.ExitCode); staged report: $json"
        }
        if (-not (Test-Path $json)) { throw "$Name produced no JSON" }
        $result = Get-Content -Raw -Encoding UTF8 $json | ConvertFrom-Json
        if ($result.ok -ne $true -or [string]$result.version -ne $version) {
            throw "$Name invalid result / version mismatch: $(Get-Content -Raw $json)"
        }
        return $result
    }
    finally { $process.Dispose() }
}

# This GitHub runner has no real Clash/Mihomo instance. Start a localhost-only
# API/probe fixture to validate the binary-to-controller contract deterministically.
# It intentionally returns DNS HTTP 500; all mandatory endpoints must still work.
$mockLog = Join-Path $out 'mock-mihomo.stdout.log'
$mockErrorLog = Join-Path $out 'mock-mihomo.stderr.log'
$mockScript = Join-Path $root 'Tests\mock_mihomo.py'
$mock = Start-Process -FilePath 'python' -ArgumentList @(('"' + $mockScript + '"')) -PassThru -RedirectStandardOutput $mockLog -RedirectStandardError $mockErrorLog
try {
    $fixtureReady = $false
    foreach ($attempt in 1..40) {
        if ($mock.HasExited) { break }
        try {
            $tcp = [System.Net.Sockets.TcpClient]::new()
            try {
                $tcp.Connect('127.0.0.1', 9097)
                $fixtureReady = $true
            } finally { $tcp.Dispose() }
        } catch { }
        if ($fixtureReady) { break }
        Start-Sleep -Milliseconds 250
    }
    if (-not $fixtureReady) { throw 'CI Mihomo mock failed to start; see .ci-output/mock-mihomo.stderr.log' }

# Exercise the real controller validator, including upgrade and failure cases,
# while the CI-only mock Mihomo is listening on loopback.
& (Join-Path $root 'Tests\Verify-Live-Controller-Scenarios.ps1') -RepoRoot $root -OutputDir (Join-Path $out 'controller-scenarios')
if (-not $?) { throw 'Live controller/profile integration scenarios failed' }

$binary = Invoke-IsolatedProbe 'binary' '--self-test'
$dnsResult = @($binary.tests | Where-Object { $_.Name -eq 'Gemini DNS' })
if ($dnsResult.Count -ne 1 -or $dnsResult[0].Status -ne 'WARN') {
    throw 'DNS upstream HTTP 500 must be reported as WARN without failing binary readiness'
}
$providerResult = @($binary.tests | Where-Object { $_.Name -eq 'Proxy-provider API' })
if ($providerResult.Count -ne 1 -or $providerResult[0].Status -ne 'OK') {
    throw 'A DNS-only failure must not suppress the subsequent provider check'
}
$trafficResult = @($binary.tests | Where-Object { $_.Name -eq 'Телеметрия /traffic' })
if ($trafficResult.Count -ne 1 -or $trafficResult[0].Status -ne 'SKIP') {
    throw 'A staged test without TelemetryPump must report /traffic as SKIP, not WARN or OK'
}
$requiredNames = @('Mihomo API', 'Главная группа', 'Probe-группа', 'Probe-listener', 'Правила Clash')
foreach ($testName in $requiredNames) {
    $item = @($binary.tests | Where-Object { $_.Name -eq $testName })
    if ($item.Count -ne 1 -or $item[0].Status -ne 'OK') { throw "Mandatory Mihomo CI gate failed: $testName" }
}

# Simulate a controller that never answers /version before the client deadline.
# This intentionally fails readiness but must still check SQLite and the local port.
$quiet = Join-Path $root 'Tests\.watchdog_mock_silent'
$quietHits = Join-Path $root 'Tests\.watchdog_mock_silent_hits'
$quietData = Join-Path $out 'data-quiet'
$quietJson = Join-Path $out 'quiet.json'
New-Item -ItemType Directory -Force -Path $quietData | Out-Null
Remove-Item -LiteralPath $quietHits,$quietJson -Force -ErrorAction SilentlyContinue
try {
    [IO.File]::WriteAllText($quiet,'silent-version')
    $quietArgs = @('--self-test','--json-out',('"' + $quietJson + '"'),'--data-root',('"' + $quietData + '"'))
    $probe = Start-Process -FilePath $exe -ArgumentList $quietArgs -WindowStyle Hidden -PassThru
    try {
        if (-not $probe.WaitForExit(20000)) { $probe.Kill($true); throw 'Diagnostic timed out on a silent API' }
        if ($probe.ExitCode -ne 4) { throw 'Expected a mandatory API failure' }
    } finally { $probe.Dispose() }
    $checks = (Get-Content -Raw -Encoding UTF8 $quietJson | ConvertFrom-Json).tests
    $expected = @{'Mihomo API'='FAIL';'Главная группа'='SKIP';'Probe-группа'='SKIP';'Probe-listener'='OK';
        'Правила Clash'='SKIP';'Gemini DNS'='SKIP';'SQLite-история'='OK';'Proxy-provider API'='SKIP'}
    foreach ($name in $expected.Keys) {
        $items = @($checks | Where-Object { $_.Name -eq $name })
        if ($items.Count -ne 1 -or $items[0].Status -ne $expected[$name]) { throw "Silent controller regression for $name" }
    }
    if ((Get-Content -Raw -Encoding UTF8 $quietHits).Trim() -ne '/version') { throw 'Dependent requests fired on a silent API' }
    Write-Host 'PASS: one silent API call, local checks completed, dependent requests skipped'
} finally {
    Remove-Item -LiteralPath $quiet,$quietHits -Force -ErrorAction SilentlyContinue
}

# Force SQLite to be unavailable without risking a user's history.db.
# A degraded optional history service must not fail the binary self-test.
$degradedData = Join-Path $out 'data-sqlite-unavailable'
New-Item -ItemType Directory -Force -Path (Join-Path $degradedData 'history.db') | Out-Null
$degraded = Invoke-IsolatedProbe 'sqlite-unavailable' '--self-test'
$sqliteResult = @($degraded.tests | Where-Object { $_.Name -eq 'SQLite-история' })
if ($sqliteResult.Count -ne 1 -or $sqliteResult[0].Status -ne 'WARN') {
    throw 'Unavailable SQLite history must be WARN, never false OK or fatal'
}

$construction = Invoke-IsolatedProbe 'construction' '--ui-self-test'
if ($construction.uiConstructed -ne $true -or $construction.trayConfigured -ne $true) { throw 'UI construction gate failed' }
$loop = Invoke-IsolatedProbe 'loop' '--ui-loop-self-test'
if ($env:GITHUB_ACTIONS -eq 'true') {
    if (-not $loop.historyLoad) { throw 'Missing history load measurement.' }
    Write-Host "History load: $($loop.historyLoad)"
}
foreach ($field in @('uiLoopReady','heartbeatTimerArmed','uiHeartbeatPersisted','trayOpenCommandWorks','connectionsStressPassed','responsiveLayoutPassed','nodeSelectionPersistencePassed','settingsEditorCancelPassed','settingsInlinePassed','uiPolishPassed','chartHistoryPassed','chartRenderingPassed','onboardingLayoutPassed','contextOwnedLoop','startHidden')) {
    if ($loop.$field -ne $true) { throw "UI loop missing required flag: $field" }
}
if ($loop.sustainedUiPulses -lt 2 -or $loop.savedUiHeartbeats -lt 1) { throw 'UI pulses/heartbeats did not advance' }
# Game-like window and synthetic native DPI changes against REAL published EXE.
& (Join-Path $root '.github\scripts\Verify-Game-DPI.ps1') -Exe $exe -OutputDir (Join-Path $out 'environment') -RepoRoot $root
if (-not $?) { throw 'Game foreground / synthetic DPI regression gate failed' }
# Validate the real engine's PUT route selection, not only static score rules.
& (Join-Path $root 'Tests\Verify-Engine-Failover.ps1') -Exe $exe -RepoRoot $root -OutputDir (Join-Path $out 'engine-failover')
if (-not $?) { throw 'Real WatchdogEngine failover / anti-flapping gate failed' }
Write-Host "Windows CI PASS: .NET 10 compiled, construction succeeded, UI remained responsive, 5000-connection stress and layout checks passed." -ForegroundColor Green
} finally {
    if ($mock -and -not $mock.HasExited) {
        try { $mock.Kill($true) } catch { }
    }
    if ($mock) { $mock.Dispose() }
}

# Expected negative-path PowerShell 5.1 subprocess tests may leave a native
# LASTEXITCODE=1 even when every assertion passed. Never leak it into the
# overall GitHub Actions step after the entire verification pipeline succeeded.
exit 0
