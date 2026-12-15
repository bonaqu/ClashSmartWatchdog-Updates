#requires -version 5.1
[CmdletBinding()]
param([switch]$InAppUpdate)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'Update-Progress.ps1')
$psExe = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
$nativeModules = Join-Path (Split-Path -Parent $psExe) 'Modules'
$env:PSModulePath = $nativeModules + ';' + $env:PSModulePath
$logRoot = Join-Path $env:LOCALAPPDATA 'ClashSmartWatchdogBackups\InstallLogs'
$logFile = $null
$transcribing = $false
$failureReceipt = Join-Path ([IO.Path]::GetTempPath()) ('CSW-setup-error-' + [guid]::NewGuid().ToString('N') + '.txt')
try {
    New-Item -ItemType Directory -Force -Path $logRoot | Out-Null
    $logFile = Join-Path $logRoot ('Setup-14.9.64-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + $PID + '.log')
    Start-Transcript -Path $logFile -ErrorAction Stop | Out-Null
    $transcribing = $true
} catch {
    # Transcripts must never prevent installation. Use console output.
    Write-Host ('WARN: Installer logging unavailable: ' + $_.Exception.Message) -ForegroundColor Yellow
}
try {
    Write-Host 'Clash Smart Watchdog 14.9.64 - full package installer' -ForegroundColor Cyan
    Write-Host ('Package: ' + $root)
    if ($logFile) { Write-Host ('Install log: ' + $logFile) }
    Write-Host 'The installed Watchdog is preserved until transactional commit.'
    $required = @(
        'manifest.json',
        'SHA256SUMS.txt',
        'Scripts\Prepare-Source-Release.ps1',
        'Scripts\Install-V13.ps1',
        'Source\ClashSmartWatchdog\ClashSmartWatchdog.csproj',
        'Payload\SourceBundle.zip',
        'Tests\critical-mechanics-sha256.json'
    )
    foreach ($relative in $required) {
        $file = Join-Path $root $relative
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) {
            throw ('INCOMPLETE ZIP: missing ' + $relative + '. Extract the entire package first.')
        }
    }
    if (-not (Test-Path -LiteralPath $psExe -PathType Leaf)) {
        throw ('Windows PowerShell 5.1 is missing: ' + $psExe)
    }
    Write-UpdateProgress 1
    Write-Host '[1/3] Verify existing package checksums and source bundle...' -ForegroundColor Cyan
    & $psExe -NoLogo -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'Scripts\Preflight-V13.ps1') -PackageRoot $root
    if ($LASTEXITCODE -ne 0) { throw 'Package integrity failed before preparation; existing installation was not touched.' }
    Write-UpdateProgress 2
    Write-Host '[2/3] Preparing source and SHA256 manifest...' -ForegroundColor Cyan
    & $psExe -NoLogo -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'Scripts\Prepare-Source-Release.ps1')
    if ($LASTEXITCODE -ne 0) {
        throw ('Preparation failed with exit code ' + $LASTEXITCODE + '. Existing installation untouched.')
    }
    Write-Host '[3/3] Transactional installation and application self-tests...' -ForegroundColor Cyan
    # Keep the child console interactive for first-time profile choices. Its
    # native console output is not captured by this process's transcript.
    $installArgs = @('-FailureReceipt', $failureReceipt)
    if ($InAppUpdate) { $installArgs += '-InAppUpdate' }
    & $psExe -NoLogo -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'Scripts\Install-V13.ps1') @installArgs
    if ($LASTEXITCODE -ne 0) {
        $exitCode = $LASTEXITCODE
        $reason = if ([IO.File]::Exists($failureReceipt)) { [IO.File]::ReadAllText($failureReceipt) } else { 'Inspect the staged diagnostics in ClashSmartWatchdogBackups.' }
        if ($InAppUpdate -and $env:CSW_UPDATE_PROGRESS -match '^[0-9a-f]{32}$' -and
            $reason.StartsWith('Not enough disk space for Watchdog setup and rollback. ')) {
            try {
                $path = Join-Path ([IO.Path]::GetTempPath()) ('csw-progress-' + $env:CSW_UPDATE_PROGRESS + '.txt.space')
                [IO.File]::WriteAllText($path, $reason.Substring('Not enough disk space for Watchdog setup and rollback. '.Length), [Text.Encoding]::UTF8)
            } catch {}
        }
        throw ('Installer failed with exit code ' + $exitCode + '. ' + $reason)
    }
    Write-Host '14.9.64 INSTALLER RETURNED PASS. Verify GUI startup and tray behavior.' -ForegroundColor Green
    if ($transcribing) { Stop-Transcript | Out-Null; $transcribing = $false }
    exit 0
} catch {
    Write-Host 'INSTALLATION FAILED' -ForegroundColor Red
    Write-Host $_.Exception.ToString() -ForegroundColor Red
    if ($logFile) { Write-Host ('Detailed log: ' + $logFile) -ForegroundColor Yellow }
    if ($transcribing) { try { Stop-Transcript | Out-Null } catch {} }
    exit 1
} finally {
    if ($InAppUpdate -and $env:CSW_UPDATE_PROGRESS -match '^[0-9a-f]{32}$') {
        Remove-Item -LiteralPath (Join-Path ([IO.Path]::GetTempPath()) ('csw-progress-' + $env:CSW_UPDATE_PROGRESS + '.txt')) -ErrorAction SilentlyContinue
    }
    if ([IO.File]::Exists($failureReceipt)) { Remove-Item -LiteralPath $failureReceipt -Force -ErrorAction SilentlyContinue }
}
