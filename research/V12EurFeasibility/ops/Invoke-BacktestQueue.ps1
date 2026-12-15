[CmdletBinding()]
param([Parameter(Mandatory)][string]$ConfigPath, [switch]$PlanOnly)
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'XauVps.psm1') -Force
$configuration = Read-XauConfig -Path $ConfigPath -RequireFiles:(-not $PlanOnly)
$jobs = @(Read-XauQueue -Path $configuration.queuePath)
if ($PlanOnly) {
    $jobs | Select-Object id,startUtc,endUtc,balance | ConvertTo-Json -Depth 4
    return
}
if (-not $IsWindows) { throw 'The unattended worker requires Windows/DPAPI.' }
if (-not $configuration.enabled -or -not $configuration.demoAccountConfirmed) {
    throw 'Enable this reviewed queue only after confirming the exact account is Demo on the VPS.'
}
$dataRoot = $configuration.dataRoot
$markerPath = Join-Path $dataRoot '.xau-vps-root.json'
$marker = Get-Content -LiteralPath $markerPath -Raw | ConvertFrom-Json
if ($marker.ownerSid -ne [Security.Principal.WindowsIdentity]::GetCurrent().User.Value -or
    $marker.path -ne [IO.Path]::GetFullPath($dataRoot).TrimEnd([IO.Path]::DirectorySeparatorChar)) { throw 'Wrong Windows user/data root; DPAPI state must stay with the task owner.' }
$stateRoot = Join-Path $dataRoot 'state'
$runRoot = Join-Path $dataRoot 'runs'
$secretRoot = Join-Path $dataRoot 'secrets'
$heartbeatPath = Join-Path $stateRoot 'heartbeat.json'
$stopPath = Join-Path $dataRoot 'PAUSE'
$lockPath = Join-Path $stateRoot 'worker.lock'
$lock = $null
try { $lock = [IO.File]::Open($lockPath, 'OpenOrCreate','ReadWrite','None') }
catch [IO.IOException] {
    if (($_.Exception.HResult -band 0xffff) -in @(32,33)) { Write-Output 'Another worker holds the exclusive lock; skipped.'; return }
    throw
}
$passwordFile = $null
$failure = $null
try {
    # A hard reboot may bypass finally. Clean only this task's session-password files,
    # after obtaining its exclusive lock; no recursive or unrelated deletion is used.
    foreach ($stale in @(Get-ChildItem -LiteralPath $secretRoot -File -Filter 'session-*.pwd')) {
        Remove-XauPasswordFile -Path $stale.FullName -SecretDirectory $secretRoot
    }
    if (Test-Path -LiteralPath $stopPath) {
        Write-XauJson $heartbeatPath @{ utc = [datetime]::UtcNow.ToString('o'); phase = 'paused' }
        return
    }
    $cliHash = (Get-FileHash -LiteralPath $configuration.cliPath -Algorithm SHA256).Hash.ToLowerInvariant()
    $selected = $null
    foreach ($job in $jobs) {
        $fingerprint = Get-XauJobFingerprint $configuration $job $cliHash
        $statePath = Join-Path $stateRoot ($job.id + '-' + $fingerprint + '.json')
        $state = if (Test-Path -LiteralPath $statePath) { Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json -AsHashtable } else { @{ attempts = 0; status = 'pending' } }
        if ($state.status -eq 'completed' -or $state.attempts -ge $configuration.maxAttempts) { continue }
        $selected = @{ job = $job; fingerprint = $fingerprint; path = $statePath; state = $state }
        break
    }
    if ($null -eq $selected) {
        Write-XauJson $heartbeatPath @{ utc = [datetime]::UtcNow.ToString('o'); phase = 'idle'; note = 'No eligible work. Completed and exhausted jobs are not repeated.' }
        return
    }
    $job = $selected.job
    $attempt = [int]$selected.state.attempts + 1
    $attemptDirectory = Join-Path $runRoot ($job.id + '-' + $selected.fingerprint.Substring(0,12) + '-attempt-' + $attempt)
    [IO.Directory]::CreateDirectory($attemptDirectory) | Out-Null
    if (@(Get-ChildItem -LiteralPath $attemptDirectory -Force).Count -gt 0) { throw 'Attempt directory already has evidence; refusing to overwrite it.' }
    $record = [ordered]@{ schemaVersion = 1; job = $job.id; fingerprint = $selected.fingerprint;
        attempts = $attempt; status = 'running'; startedUtc = [datetime]::UtcNow.ToString('o');
        algoSha256 = $configuration.algoSha256; cliSha256 = $cliHash; directory = $attemptDirectory;
        researchVerdict = 'not-evaluated'; endUtc = $null; error = $null }
    Write-XauJson $selected.path $record
    Write-XauJson (Join-Path $attemptDirectory 'attempt.json') $record
    try {
        $passwordFile = New-XauPasswordFile -SecretDirectory $secretRoot
        $arguments = New-XauBacktestArguments $configuration $job $passwordFile $attemptDirectory
        $pulse = {
            Write-XauJson $heartbeatPath @{ utc = [datetime]::UtcNow.ToString('o'); phase = 'running'; job = $job.id; attempt = $attempt }
            if (Test-Path -LiteralPath $stopPath) { throw 'Pause requested. The backtest attempt will be interrupted and may resume later.' }
        }
        Write-XauJson (Join-Path $attemptDirectory 'expected-job.json') $job
        & $pulse
        $completionMode = 'native-exit'

        $code = Invoke-XauProcess -FilePath $configuration.cliPath -Arguments $arguments -RunDirectory $attemptDirectory -TimeoutSeconds $configuration.jobTimeoutSeconds -Pulse $pulse -CompletionMode ([ref]$completionMode)

        $record['completionMode'] = $completionMode
        $record['cliExitCode'] = $code

        if ($completionMode -eq 'native-exit') {
            if ($code -ne 0) {
                throw "CLI exited with code $code."
            }
        }
        elseif ($completionMode -eq 'validated-report-after-stopping-lingering-child') {
            if (-not (Get-XauCompletionSignature -RunDirectory $attemptDirectory)) {
                throw 'Recovered report verification failed.'
            }
        }
        else {
            throw 'Unknown completion mode.'
        }
        Test-XauReports -RunDirectory $attemptDirectory
        if (-not (Get-XauCompletionSignature -RunDirectory $attemptDirectory)) { throw 'V12 final validation failed.' }
        $record.status = 'completed'
        $hashes = foreach ($name in @('report.html','report.json','stdout.log','stderr.log')) {
            $file = Join-Path $attemptDirectory $name
            @{ name = $name; sha256 = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant() }
        }
        Write-XauJson (Join-Path $attemptDirectory 'evidence.json') @{ job = $job; algoSha256 = $record.algoSha256; cliSha256 = $cliHash; reports = @($hashes); researchVerdict = 'not-evaluated' }
    } catch {
        $record.status = 'failed'
        $record.error = $_.Exception.Message
        $failure = $_
    } finally {
        $record.endUtc = [datetime]::UtcNow.ToString('o')
        Write-XauJson $selected.path $record
        Write-XauJson (Join-Path $attemptDirectory 'attempt.json') $record
        Write-XauJson $heartbeatPath @{ utc = [datetime]::UtcNow.ToString('o'); phase = $record.status; job = $job.id; attempt = $attempt }
    }
} finally {
    try { Remove-XauPasswordFile -Path $passwordFile -SecretDirectory $secretRoot }
    finally { if ($lock) { $lock.Dispose() } }
}
if ($failure) { throw $failure }
