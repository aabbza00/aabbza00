# Run locally ON THE VPS as the same Windows user that will own the scheduled task.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$ConfigPath, [Security.SecureString]$CtidPassword)
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'XauVps.psm1') -Force
if (-not $IsWindows -or $PSVersionTable.PSVersion.Major -lt 7) { throw 'Use PowerShell 7 on the intended Windows VPS.' }
$configuration = Read-XauConfig -Path $ConfigPath -RequireFiles
$null = Read-XauQueue -Path $configuration.queuePath
$dataRoot = [IO.Path]::GetFullPath($configuration.dataRoot).TrimEnd([IO.Path]::DirectorySeparatorChar)
$markerPath = Join-Path $dataRoot '.xau-vps-root.json'
$ownerSid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
if (Test-Path -LiteralPath $dataRoot) {
    if (-not (Test-Path -LiteralPath $markerPath) -and @(Get-ChildItem -LiteralPath $dataRoot -Force).Count -gt 0) {
        throw 'Choose a new empty data directory; existing unrelated data will not be modified.'
    }
    if (Test-Path -LiteralPath $markerPath) {
        $marker = Get-Content -LiteralPath $markerPath -Raw | ConvertFrom-Json
        if ($marker.schemaVersion -ne 1 -or $marker.ownerSid -ne $ownerSid -or $marker.path -ne $dataRoot) {
            throw 'This data directory belongs to a different task user/location.'
        }
    }
}
[IO.Directory]::CreateDirectory($dataRoot) | Out-Null
Write-XauJson -Path $markerPath -Value @{ schemaVersion = 1; ownerSid = $ownerSid; path = $dataRoot }
Protect-XauDirectory -Path $dataRoot
foreach ($directory in @('secrets','state','runs')) { [IO.Directory]::CreateDirectory((Join-Path $dataRoot $directory)) | Out-Null }
$secret = Join-Path $dataRoot 'secrets/ctid.dpapi'
if (Test-Path -LiteralPath $secret) { throw 'A credential already exists. Retain it or rotate it deliberately on this VPS; it is not overwritten.' }
if ($null -eq $CtidPassword) { $CtidPassword = Read-Host 'cTrader ID password (entered only on this VPS)' -AsSecureString }
try {
    $encrypted = ConvertFrom-SecureString -SecureString $CtidPassword
    [IO.File]::WriteAllText($secret, $encrypted, [Text.UTF8Encoding]::new($false))
} finally { $CtidPassword.Dispose() }
Write-Output 'Initialized private task data and a Windows-user-bound encrypted credential. No task or cBot has started.'
