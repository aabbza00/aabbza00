[CmdletBinding(SupportsShouldProcess)]
param([Parameter(Mandatory)][string]$ConfigPath, [string]$TaskName = 'XAU-Demo-Backtest', [pscredential]$TaskCredential)
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'XauVps.psm1') -Force
if (-not $IsWindows) { throw 'Run task installation on the Windows VPS.' }
$configuration = Read-XauConfig -Path $ConfigPath -RequireFiles
$currentUser = [Security.Principal.WindowsIdentity]::GetCurrent().Name
$runner = Join-Path $PSScriptRoot 'Invoke-BacktestQueue.ps1'
$configAbsolute = [IO.Path]::GetFullPath($ConfigPath)
$xml = New-XauTaskXml -User $currentUser -PowerShellPath (Join-Path $PSHOME 'pwsh.exe') -RunnerPath $runner -ConfigPath $configAbsolute
if ($TaskName -notmatch '^[a-zA-Z0-9][a-zA-Z0-9-]{0,63}$') { throw 'Invalid task name.' }
if (-not $PSCmdlet.ShouldProcess($TaskName, 'Register Demo backtest queue at startup and every 15 minutes')) { return }
if (Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue) { throw 'Task already exists. Inspect/update it explicitly instead of replacing it silently.' }
if (-not (Test-Path -LiteralPath (Join-Path $configuration.dataRoot 'secrets/ctid.dpapi'))) { throw 'Initialize the VPS credential first.' }
if ($null -eq $TaskCredential) { $TaskCredential = Get-Credential -UserName $currentUser -Message 'Windows task-user password, entered locally on this VPS' }
if ($TaskCredential.UserName -ne $currentUser) { throw 'Use the same Windows user that encrypted the cTrader credential.' }
$plain = $null
try {
    $plain = $TaskCredential.GetNetworkCredential().Password
    Register-ScheduledTask -TaskName $TaskName -Xml $xml -User $currentUser -Password $plain | Out-Null
} finally { $plain = $null }
Write-Output 'Registered the task. It runs independently of this chat and RDP. Validate one smoke run and a reboot before leaving it unattended.'
