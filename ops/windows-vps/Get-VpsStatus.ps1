param([Parameter(Mandatory)][string]$ConfigPath)
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'XauVps.psm1') -Force
$configuration = Read-XauConfig -Path $ConfigPath
$root = Join-Path $configuration.dataRoot 'state'
$beatPath = Join-Path $root 'heartbeat.json'
$beat = if (Test-Path -LiteralPath $beatPath) { Get-Content -LiteralPath $beatPath -Raw | ConvertFrom-Json } else { $null }
$records = @(Get-ChildItem -LiteralPath $root -Filter '*.json' -File -ErrorAction SilentlyContinue | Where-Object Name -ne 'heartbeat.json' | ForEach-Object { Get-Content -LiteralPath $_.FullName -Raw | ConvertFrom-Json })
[pscustomobject]@{
    lastHeartbeatUtc = if ($beat) { $beat.utc } else { $null }
    staleHeartbeat = if ($beat) { ([datetime]::UtcNow - [datetime]$beat.utc).TotalMinutes -gt 20 } else { $true }
    phase = if ($beat) { $beat.phase } else { 'not-started' }
    completedBacktests = @($records | Where-Object status -eq 'completed').Count
    failedJobs = @($records | Where-Object status -eq 'failed').Count
    exhaustedJobs = @($records | Where-Object { $_.status -eq 'failed' -and $_.attempts -ge $configuration.maxAttempts }).Count
    researchVerdict = 'not-evaluated; operational completion is not a profitability pass'
    reports = Join-Path $configuration.dataRoot 'runs'
}
