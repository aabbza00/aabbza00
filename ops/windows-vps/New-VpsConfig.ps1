param(
    [Parameter(Mandatory)][string]$CliPath,
    [string]$DataRoot = 'C:\XauDemo-data',
    [string]$Ctid,
    [string]$DemoAccount,
    [string]$Destination = (Join-Path $PSScriptRoot 'config.local.json')
)
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'XauVps.psm1') -Force
if (Test-Path -LiteralPath $Destination) { throw 'Local config already exists; inspect it instead of overwriting it.' }
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$algo = Join-Path $repo 'package/cli-net8/XauDemoBot.Cli.algo'
$manifestPath = Join-Path $repo 'package/cli-net8/build-manifest.json'
$manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
if ($manifest.targetFramework -ne 'net8.0' -or $manifest.algoFile -ne 'XauDemoBot.Cli.algo' -or
    $manifest.sha256 -notmatch '^[a-fA-F0-9]{64}$' -or
    (Get-FileHash -LiteralPath $algo -Algorithm SHA256).Hash -ne $manifest.sha256) {
    throw 'Use the verified .NET 8 CLI build and its matching manifest.'
}
if (-not $Ctid) { $Ctid = Read-Host 'cTrader ID (entered locally on this VPS)' }
if (-not $DemoAccount) { $DemoAccount = Read-Host 'Exact trading account number marked Demo in cTrader' }
$configuration = [ordered]@{
    schemaVersion = 1; enabled = $false; demoAccountConfirmed = $false;
    ctid = $Ctid; demoAccount = $DemoAccount; cliPath = [IO.Path]::GetFullPath($CliPath);
    algoPath = [IO.Path]::GetFullPath($algo); algoSha256 = $manifest.sha256;
    dataRoot = [IO.Path]::GetFullPath($DataRoot); queuePath = (Join-Path $PSScriptRoot 'queue.example.json');
    maxAttempts = 3; jobTimeoutSeconds = 21600
}
Write-XauJson -Path ([IO.Path]::GetFullPath($Destination)) -Value $configuration
$null = Read-XauConfig -Path $Destination -RequireFiles
Write-Output 'Created config.local.json with a pinned .NET 8 release. enabled/demoAccountConfirmed remain false pending local Demo verification.'
