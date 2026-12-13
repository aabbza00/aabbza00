param([string]$ReportPath)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$ops = Join-Path $repo 'ops/windows-vps'
Import-Module (Join-Path $ops 'XauVps.psm1') -Force
if (-not $IsWindows) { throw 'These integration tests need Windows DPAPI and the .NET Framework fixture compiler.' }
$testRoot = Join-Path $repo ('work/vps test & paths-' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($testRoot) | Out-Null
$fakeExe = Join-Path $testRoot 'fixture cli.exe'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
& $compiler /nologo /target:exe /r:System.Web.Extensions.dll "/out:$fakeExe" (Join-Path $PSScriptRoot 'FakeCli.cs')
if ($LASTEXITCODE -ne 0) { throw 'Cannot compile the explicit offline CLI fixture.' }
$results = [Collections.Generic.List[object]]::new()
function Assert($Condition, [string]$Message = 'Assertion failed') { if (-not $Condition) { throw $Message } }
function Throws([scriptblock]$Action, [string]$Pattern = '.') {
    $didThrow = $false
    try { & $Action | Out-Null } catch { $didThrow = $true; Assert ($_.Exception.Message -match $Pattern) $_.Exception.Message }
    Assert $didThrow 'Expected rejection did not occur.'
}
function Case([string]$Name, [scriptblock]$Action) {
    try { & $Action | Out-Null; $results.Add(@{ name = $Name; passed = $true; detail = 'OK' }) }
    catch { $results.Add(@{ name = $Name; passed = $false; detail = $_.Exception.Message }) }
}
function Fixture([string]$Id = 'ok') {
    $folder = Join-Path $testRoot ([guid]::NewGuid().ToString('N'))
    [IO.Directory]::CreateDirectory($folder) | Out-Null
    $algo = Join-Path $folder 'fixture bot.algo'; [IO.File]::WriteAllText($algo, 'OFFLINE FIXTURE ALGORITHM')
    $queuePath = Join-Path $folder 'queue.json'
    $job = [ordered]@{ id = $Id; startUtc = '2024-01-01T00:00:00Z'; endUtc = '2024-02-01T00:00:00Z'; balance = 500 }
    Write-XauJson $queuePath @{ schemaVersion = 1; jobs = @($job) }
    $configPath = Join-Path $folder 'config.local.json'
    $config = [ordered]@{ schemaVersion = 1; enabled = $true; demoAccountConfirmed = $true;
        ctid = 'fixture user+$(never-execute)'; demoAccount = '234567'; cliPath = $fakeExe; algoPath = $algo;
        algoSha256 = (Get-FileHash -LiteralPath $algo).Hash; dataRoot = (Join-Path $folder 'data');
        queuePath = $queuePath; maxAttempts = 3; jobTimeoutSeconds = 5 }
    Write-XauJson $configPath $config
    return @{ config = $config; path = $configPath; job = $job; folder = $folder }
}
function Initialize-Fixture($Fixture) {
    & (Join-Path $ops 'Initialize-Vps.ps1') -ConfigPath $Fixture.path -CtidPassword (ConvertTo-SecureString 'fixture-secret' -AsPlainText -Force) | Out-Null
}
function Run-Fixture($Fixture) { & (Join-Path $ops 'Invoke-BacktestQueue.ps1') -ConfigPath $Fixture.path | Out-Null }
function States($Fixture) {
    return ,@(Get-ChildItem -LiteralPath (Join-Path $Fixture.config.dataRoot 'state') -Filter '*.json' | Where-Object Name -ne 'heartbeat.json' | ForEach-Object { Get-Content -LiteralPath $_.FullName -Raw | ConvertFrom-Json -AsHashtable })
}

Case 'config rejects placeholder template' { Throws { Read-XauConfig (Join-Path $ops 'config.example.json') } 'Demo account' }
Case 'config rejects non-boolean approval' { $f = Fixture; $f.config.demoAccountConfirmed = 'true'; Write-XauJson $f.path $f.config; Throws { Read-XauConfig $f.path } 'boolean' }
Case 'config rejects mismatched pinned algorithm' { $f = Fixture; $f.config.algoSha256 = '0' * 64; Write-XauJson $f.path $f.config; Throws { Read-XauConfig $f.path -RequireFiles } 'hash mismatch' }
Case 'config caps attempts and timeouts' { $f = Fixture; $f.config.maxAttempts = 99; Write-XauJson $f.path $f.config; Throws { Read-XauConfig $f.path } 'retry/timeout' }
Case 'queue rejects duplicate IDs' { $f = Fixture; Write-XauJson $f.config.queuePath @{ schemaVersion = 1; jobs = @($f.job,$f.job) }; Throws { Read-XauQueue $f.config.queuePath } 'duplicate' }
Case 'queue rejects traversal IDs' { $f = Fixture '../other'; Throws { Read-XauQueue $f.config.queuePath } 'job ID' }
Case 'queue rejects reversed/future dates' { $f = Fixture; $f.job.endUtc = '2023-01-01T00:00:00Z'; Write-XauJson $f.config.queuePath @{ schemaVersion = 1; jobs = @($f.job) }; Throws { Read-XauQueue $f.config.queuePath } 'date range' }
Case 'queue rejects unsupported capital' { $f = Fixture; $f.job.balance = 100000; Write-XauJson $f.config.queuePath @{ schemaVersion = 1; jobs = @($f.job) }; Throws { Read-XauQueue $f.config.queuePath } 'balance' }
Case 'CLI arguments are backtest ticks M15 only' {
    $f = Fixture; $argsList = @(New-XauBacktestArguments $f.config $f.job 'C:\private\session.pwd' 'C:\reports with spaces')
    Assert ($argsList[0] -eq 'backtest'); Assert ($argsList -contains '--period=m15'); Assert ($argsList -contains '--data-mode=ticks')
    Assert (-not ($argsList | Where-Object { $_ -match '^--password(?:=|$)|^--full-access(?:=|$)|^-q$|^(run|order)$' }))
    Assert ($argsList -contains '--start=01/01/2024 00:00'); Assert ($argsList -contains '--commission-type=UsdPerMillionUsdVolume')
}
Case 'fingerprint changes for release/job/CLI' {
    $f = Fixture; $a = Get-XauJobFingerprint $f.config $f.job 'aaa'; $b = Get-XauJobFingerprint $f.config $f.job 'bbb'; Assert ($a -ne $b)
    $f.job.balance = 1000; Assert ($a -ne (Get-XauJobFingerprint $f.config $f.job 'aaa'))
}
Case 'fingerprint ignores JSON property ordering' {
    $f = Fixture; $reordered = [ordered]@{ balance = $f.job.balance; endUtc = $f.job.endUtc; id = $f.job.id; startUtc = $f.job.startUtc }
    Assert ((Get-XauJobFingerprint $f.config $f.job 'aaa') -eq (Get-XauJobFingerprint $f.config $reordered 'aaa'))
}
Case 'directory permission guard rejects an unmarked folder' { $f = Fixture; Throws { Protect-XauDirectory $f.folder } 'Refusing' }
Case 'config generator pins the inspected release and stays disabled' {
    $f = Fixture; $layout = Join-Path $f.folder 'layout'; $copyOps = Join-Path $layout 'ops/windows-vps'; $copyPackage = Join-Path $layout 'package/cli'
    [IO.Directory]::CreateDirectory($copyOps) | Out-Null; [IO.Directory]::CreateDirectory($copyPackage) | Out-Null
    foreach ($name in @('New-VpsConfig.ps1','XauVps.psm1','queue.example.json')) { Copy-Item -LiteralPath (Join-Path $ops $name) -Destination (Join-Path $copyOps $name) }
    Copy-Item -LiteralPath $f.config.algoPath -Destination (Join-Path $copyPackage 'XauDemoBot.algo')
    Write-XauJson (Join-Path $copyPackage 'build-manifest.json') @{ targetFramework = 'net6.0'; algoFile = 'XauDemoBot.algo'; sha256 = $f.config.algoSha256; cliMetadataInspected = $true }
    & (Join-Path $copyOps 'New-VpsConfig.ps1') -CliPath $fakeExe -DataRoot (Join-Path $f.folder 'future-data') -Ctid 'fixture-id' -DemoAccount '234567' | Out-Null
    $generated = Read-XauConfig (Join-Path $copyOps 'config.local.json') -RequireFiles
    Assert (-not $generated.enabled -and -not $generated.demoAccountConfirmed -and $generated.algoSha256 -eq $f.config.algoSha256)
}
Case 'initializer refuses unrelated nonempty directory' {
    $f = Fixture; [IO.Directory]::CreateDirectory($f.config.dataRoot) | Out-Null; [IO.File]::WriteAllText((Join-Path $f.config.dataRoot 'unrelated.txt'),'retain')
    Throws { Initialize-Fixture $f } 'unrelated'; Assert (Test-Path -LiteralPath (Join-Path $f.config.dataRoot 'unrelated.txt'))
}
Case 'DPAPI at rest and temporary plaintext cleanup' {
    $f = Fixture; Initialize-Fixture $f; $secretRoot = Join-Path $f.config.dataRoot 'secrets'
    Assert ((Get-Content -LiteralPath (Join-Path $secretRoot 'ctid.dpapi') -Raw) -notmatch 'fixture-secret')
    $temporary = New-XauPasswordFile $secretRoot; Assert ([IO.File]::ReadAllText($temporary) -eq 'fixture-secret')
    Remove-XauPasswordFile $temporary $secretRoot; Assert (-not (Test-Path -LiteralPath $temporary))
}
Case 'password cleanup rejects unrelated paths' { $f = Fixture; Throws { Remove-XauPasswordFile $f.config.algoPath $f.folder } 'Refusing'; Assert (Test-Path -LiteralPath $f.config.algoPath) }
Case 'initializer never overwrites existing credentials' { $f = Fixture; Initialize-Fixture $f; Throws { Initialize-Fixture $f } 'already exists' }
Case 'worker refuses disabled and unconfirmed accounts' {
    $f = Fixture; $f.config.enabled = $false; Write-XauJson $f.path $f.config; Throws { Run-Fixture $f } 'confirming'
    $f.config.enabled = $true; $f.config.demoAccountConfirmed = $false; Write-XauJson $f.path $f.config; Throws { Run-Fixture $f } 'confirming'
}
Case 'end to end with explicit fake CLI; zero trades is not a pass verdict' {
    $f = Fixture; Initialize-Fixture $f; Run-Fixture $f; $state = (States $f)[0]
    Assert ($state.status -eq 'completed' -and $state.researchVerdict -eq 'not-evaluated')
    $argsSeen = Get-Content -LiteralPath (Join-Path $state.directory 'fixture-arguments.json') -Raw | ConvertFrom-Json
    Assert ($argsSeen -contains ('--ctid=' + $f.config.ctid)) 'ArgumentList did not preserve literal characters/spaces.'
    Assert ((Get-ChildItem -LiteralPath (Join-Path $f.config.dataRoot 'secrets') -Filter '*.pwd').Count -eq 0)
    $evidence = Get-Content -LiteralPath (Join-Path $state.directory 'evidence.json') -Raw | ConvertFrom-Json
    Assert ($evidence.reports.Count -eq 4 -and $evidence.researchVerdict -eq 'not-evaluated')
}
Case 'completed jobs are not repeated' {
    $f = Fixture; Initialize-Fixture $f; Run-Fixture $f; Run-Fixture $f
    Assert ((States $f)[0].attempts -eq 1); Assert ((Get-ChildItem -LiteralPath (Join-Path $f.config.dataRoot 'runs') -Directory).Count -eq 1)
}
Case 'exclusive file lock prevents a second worker' {
    $f = Fixture; Initialize-Fixture $f; $handle = [IO.File]::Open((Join-Path $f.config.dataRoot 'state/worker.lock'),'OpenOrCreate','ReadWrite','None')
    try { Run-Fixture $f; Assert ((States $f).Count -eq 0) } finally { $handle.Dispose() }
}
Case 'restart resumes an interrupted attempt without overwriting evidence' {
    $f = Fixture; Initialize-Fixture $f; Run-Fixture $f
    $file = Get-ChildItem -LiteralPath (Join-Path $f.config.dataRoot 'state') -Filter 'ok-*.json'
    $old = Get-Content -LiteralPath $file.FullName -Raw | ConvertFrom-Json -AsHashtable; $old.status = 'running'; Write-XauJson $file.FullName $old
    Run-Fixture $f; Assert ((States $f)[0].attempts -eq 2); Assert ((Get-ChildItem -LiteralPath (Join-Path $f.config.dataRoot 'runs') -Directory).Count -eq 2)
}
foreach ($caseName in @('cli-fail','missing-report','bad-json','guard-block')) {
    $scenario = $caseName
    Case "worker records $scenario and removes plaintext credential" {
        $f = Fixture $scenario; Initialize-Fixture $f; Throws { Run-Fixture $f }
        Assert ((States $f)[0].status -eq 'failed'); Assert ((Get-ChildItem -LiteralPath (Join-Path $f.config.dataRoot 'secrets') -Filter '*.pwd').Count -eq 0)
    }
}
Case 'failed jobs exhaust at three attempts' {
    $f = Fixture 'cli-fail'; Initialize-Fixture $f
    1..3 | ForEach-Object { Throws { Run-Fixture $f } }; Run-Fixture $f
    Assert ((States $f)[0].attempts -eq 3); Assert ((Get-ChildItem -LiteralPath (Join-Path $f.config.dataRoot 'runs') -Directory).Count -eq 3)
}
Case 'pause prevents work and cleans a stale session password' {
    $f = Fixture; Initialize-Fixture $f
    $stale = Join-Path $f.config.dataRoot ('secrets/session-' + ('a' * 32) + '.pwd'); [IO.File]::WriteAllText($stale,'fixture-secret')
    [IO.File]::WriteAllText((Join-Path $f.config.dataRoot 'PAUSE'),''); Run-Fixture $f
    Assert (-not (Test-Path -LiteralPath $stale)); Assert ((States $f).Count -eq 0)
}
Case 'native process timeout kills the fixture process' {
    $folder = Join-Path $testRoot 'timeout'; [IO.Directory]::CreateDirectory($folder) | Out-Null; $pidPath = Join-Path $folder 'pid.txt'
    Throws { Invoke-XauProcess $fakeExe @('hang',$pidPath) $folder 1 } 'timeout'
    $fixturePid = [int](Get-Content -LiteralPath $pidPath); Assert ($null -eq (Get-Process -Id $fixturePid -ErrorAction SilentlyContinue))
}
Case 'native start errors retain their original failure' {
    $folder = Join-Path $testRoot 'start-failure'; [IO.Directory]::CreateDirectory($folder) | Out-Null
    Throws { Invoke-XauProcess (Join-Path $folder 'missing.exe') @() $folder 1 } 'missing.exe'
}
Case 'task XML runs without interactive login and forbids overlap' {
    $f = Fixture; $xmlText = New-XauTaskXml 'fixture\taskuser' (Join-Path $PSHOME 'pwsh.exe') (Join-Path $ops 'Invoke-BacktestQueue.ps1') $f.path
    [xml]$xml = $xmlText
    Assert ($xml.GetElementsByTagName('LogonType')[0].InnerText -eq 'Password')
    Assert ($xml.GetElementsByTagName('MultipleInstancesPolicy')[0].InnerText -eq 'IgnoreNew')
    Assert ($xml.GetElementsByTagName('Interval')[0].InnerText -eq 'PT15M')
    Assert ($xml.GetElementsByTagName('BootTrigger').Count -eq 1)
    Assert ($xmlText -notmatch 'ExecutionPolicy|Bypass|fixture-secret')
}
Case 'status distinguishes operational completion from research verdict' {
    $f = Fixture; Initialize-Fixture $f; Run-Fixture $f
    $status = & (Join-Path $ops 'Get-VpsStatus.ps1') -ConfigPath $f.path
    Assert ($status.completedBacktests -eq 1 -and $status.researchVerdict -match 'not-evaluated' -and -not $status.staleHeartbeat)
}

$failed = @($results | Where-Object { -not $_.passed })
$summary = [ordered]@{ kind = 'Windows integration tests with explicitly fake CLI, dummy account and dummy password'; actualCTraderExecution = $false;
    scheduledTaskInstalled = $false; passed = $results.Count - $failed.Count; failed = $failed.Count; results = @($results.ToArray()) }
if ($ReportPath) { Write-XauJson -Path $ReportPath -Value $summary }
$results | ForEach-Object { $prefix = if ($_.passed) { 'PASS ' } else { 'FAIL ' }; Write-Output ($prefix + $_.name + ': ' + $_.detail) }
Write-Output ("{0}/{1} Windows VPS fixture tests passed. No broker backtest/task installation performed." -f ($results.Count - $failed.Count), $results.Count)
if ($failed.Count) { exit 1 }
