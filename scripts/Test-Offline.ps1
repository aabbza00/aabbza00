param([string]$ReportPath)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$sources = @(
    (Join-Path $projectRoot 'src/XauDemoBot/TradingCore.cs'),
    (Join-Path $projectRoot 'src/XauDemoBot/XauDemoBot.cs'),
    (Join-Path $projectRoot 'tests/XauDemoBot.Tests/CTraderContractFixture.cs'),
    (Join-Path $projectRoot 'tests/XauDemoBot.Tests/Runner.cs')
)
# PowerShell 7 ships a C# compiler. Run in a fresh pwsh process after source changes.
Add-Type -Path $sources
$results = @([XauDemo.Tests.Runner]::RunAll())
$failed = @($results | Where-Object { -not $_.Passed })
$report = [ordered]@{
    kind = 'offline C# tests with an explicit cTrader test double'
    nativeCTraderBuild = $false
    marketBacktest = $false
    passed = $results.Count - $failed.Count
    failed = $failed.Count
    results = $results
}
if ($ReportPath) {
    $report | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $ReportPath -Encoding utf8
}
$results | Format-Table Name,Passed,Detail -AutoSize
Write-Output ("Passed {0}/{1}; native cTrader build and market backtest NOT performed by this script." -f ($results.Count - $failed.Count), $results.Count)
if ($failed.Count -gt 0) { exit 1 }
