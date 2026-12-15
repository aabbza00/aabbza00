# Requires PowerShell 7. Backtesting only: this module never constructs a real-time run command.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Write-XauJson {
    param([Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)]$Value)
    $temporary = $Path + '.' + [guid]::NewGuid().ToString('N') + '.tmp'
    try {
        [IO.File]::WriteAllText($temporary, ($Value | ConvertTo-Json -Depth 12), [Text.UTF8Encoding]::new($false))
        [IO.File]::Move($temporary, $Path, $true)
    } finally { if (Test-Path -LiteralPath $temporary) { Remove-Item -LiteralPath $temporary } }
}

function Get-XauHash {
    param([Parameter(Mandatory)][string]$Text)
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return [Convert]::ToHexString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($Text))).ToLowerInvariant() }
    finally { $sha.Dispose() }
}

function Read-XauConfig {
    param([Parameter(Mandatory)][string]$Path, [switch]$RequireFiles)
    $configuration = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json -AsHashtable
    $required = @('schemaVersion','enabled','demoAccountConfirmed','ctid','demoAccount','cliPath','algoPath',
        'algoSha256','dataRoot','queuePath','maxAttempts','jobTimeoutSeconds')
    foreach ($key in $required) { if (-not $configuration.ContainsKey($key)) { throw "Missing config field: $key" } }
    if ($configuration.schemaVersion -ne 1 -or $configuration.enabled -isnot [bool] -or
        $configuration.demoAccountConfirmed -isnot [bool]) { throw 'Invalid config schema/boolean values.' }
    if ($configuration.demoAccount -notmatch '^[1-9][0-9]{2,15}$' -or
        [string]::IsNullOrWhiteSpace($configuration.ctid) -or $configuration.ctid -match '[\r\n\x00]') {
        throw 'Set the exact confirmed Demo account and cTrader ID locally.'
    }
    if ($configuration.algoSha256 -notmatch '^[a-fA-F0-9]{64}$') { throw 'Pin the actual CLI .algo SHA-256 from the verified build manifest.' }
    foreach ($key in @('cliPath','algoPath','dataRoot','queuePath')) {
        $value = [string]$configuration[$key]
        if (-not [IO.Path]::IsPathFullyQualified($value) -or $value -match '[\r\n\x00"]') { throw "Use an absolute local path for $key." }
    }
    if ($configuration.maxAttempts -isnot [long] -and $configuration.maxAttempts -isnot [int]) { throw 'maxAttempts must be an integer.' }
    if ($configuration.maxAttempts -lt 1 -or $configuration.maxAttempts -gt 3 -or
        $configuration.jobTimeoutSeconds -lt 5 -or $configuration.jobTimeoutSeconds -gt 21600) { throw 'Invalid retry/timeout bounds.' }
    if ($RequireFiles) {
        foreach ($key in @('cliPath','algoPath','queuePath')) { if (-not (Test-Path -LiteralPath $configuration[$key] -PathType Leaf)) { throw "Missing $key file." } }
        if ((Get-FileHash -LiteralPath $configuration.algoPath -Algorithm SHA256).Hash -ne $configuration.algoSha256) { throw 'Algorithm hash mismatch. Do not replace an active release automatically.' }
    }
    return $configuration
}

function Read-XauQueue {
    param([Parameter(Mandatory)][string]$Path)
    $raw = Get-Content -LiteralPath $Path -Raw
    $plan = $raw | ConvertFrom-Json -AsHashtable
    if ($plan.schemaVersion -ne 1 -or $plan.jobs.Count -lt 1 -or $plan.jobs.Count -gt 20) { throw 'Invalid/oversized backtest queue.' }
    # PowerShell versions differ in automatic ISO-date conversion. Preserve the exact
    # JSON strings so UTC validation and job fingerprints do not depend on host culture.
    $document = [Text.Json.JsonDocument]::Parse([string]$raw)
    try {
        $index = 0
        foreach ($job in $plan.jobs) {
            $element = $document.RootElement.GetProperty('jobs')[$index]
            $job.startUtc = $element.GetProperty('startUtc').GetString()
            $job.endUtc = $element.GetProperty('endUtc').GetString()
            $index++
        }
    } finally { $document.Dispose() }
    $ids = @{}
    foreach ($job in $plan.jobs) {
        foreach ($key in @('id','startUtc','endUtc','balance')) { if (-not $job.ContainsKey($key)) { throw "Missing job field: $key" } }
        if ($job.id -notmatch '^[a-z0-9][a-z0-9-]{0,63}$' -or $ids.ContainsKey($job.id)) { throw 'Invalid/duplicate queue job ID.' }
        $ids[$job.id] = $true
        $start = [datetime]::ParseExact($job.startUtc, "yyyy-MM-dd'T'HH:mm:ss'Z'", [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::AssumeUniversal -bor [Globalization.DateTimeStyles]::AdjustToUniversal)
        $end = [datetime]::ParseExact($job.endUtc, "yyyy-MM-dd'T'HH:mm:ss'Z'", [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::AssumeUniversal -bor [Globalization.DateTimeStyles]::AdjustToUniversal)
        if ($start -ge $end -or $end -gt [datetime]::UtcNow -or $start.Second -ne 0 -or $end.Second -ne 0 -or
            $job.balance -notin @(500,1000)) { throw 'Invalid date range or research balance; allowed balances are 500/1000.' }
    }
    return $plan.jobs
}

function New-XauBacktestArguments {
    param($Config, $Job, [string]$PasswordFile, [string]$RunDirectory)
    $culture = [Globalization.CultureInfo]::InvariantCulture
    $dateStyle = [Globalization.DateTimeStyles]::AssumeUniversal -bor [Globalization.DateTimeStyles]::AdjustToUniversal
    $start = [datetime]::ParseExact($Job.startUtc, "yyyy-MM-dd'T'HH:mm:ss'Z'", $culture, $dateStyle)
    $end = [datetime]::ParseExact($Job.endUtc, "yyyy-MM-dd'T'HH:mm:ss'Z'", $culture, $dateStyle)
    # No -q/--password: those select a different CLI mode with different date semantics.
    # No arbitrary extra flags, .cbotset overrides, run/order commands, or --full-access.
    return @('backtest', [string]$Config.algoPath,
        "--ctid=$($Config.ctid)", "--pwd-file=$PasswordFile", "--account=$($Config.demoAccount)",
        '--symbol=EURUSD', '--period=m5', '--data-mode=ticks',
        "--start=$($start.ToString('dd/MM/yyyy HH:mm',$culture))", "--end=$($end.ToString('dd/MM/yyyy HH:mm',$culture))",
        "--balance=$($Job.balance)", '--commission=30', '--commission-type=UsdPerMillionUsdVolume',
        '--BacktestOnly=true', '--RiskPercent=0.5', '--DailyLossPercent=2', '--MaximumDrawdownPercent=10',
        "--report=$(Join-Path $RunDirectory 'report.html')", "--report-json=$(Join-Path $RunDirectory 'report.json')")
}

function Get-XauJobFingerprint {
    param($Config, $Job, [string]$CliHash)
    $jobIdentity = [ordered]@{ id = $Job.id; startUtc = $Job.startUtc; endUtc = $Job.endUtc; balance = $Job.balance }
    $identity = [ordered]@{ runnerSchema = 1; algo = $Config.algoSha256.ToLowerInvariant(); cli = $CliHash;
        account = [string]$Config.demoAccount; job = $jobIdentity; symbol = 'EURUSD'; period = 'm5'; dataMode = 'ticks';
        commission = 30; commissionType = 'UsdPerMillionUsdVolume'; parameters = 'pinned-algo-defaults' }
    return Get-XauHash ($identity | ConvertTo-Json -Depth 8 -Compress)
}

function Protect-XauDirectory {
    param([Parameter(Mandatory)][string]$Path)
    if (-not $IsWindows) { throw 'Windows is required for DPAPI and the VPS task.' }
    $absolute = [IO.Path]::GetFullPath($Path).TrimEnd([IO.Path]::DirectorySeparatorChar)
    if ($absolute -eq [IO.Path]::GetPathRoot($absolute).TrimEnd([IO.Path]::DirectorySeparatorChar) -or
        $absolute -eq [Environment]::GetFolderPath('UserProfile') -or
        -not (Test-Path -LiteralPath (Join-Path $absolute '.xau-vps-root.json') -PathType Leaf)) {
        throw 'Refusing to change permissions outside a dedicated, marked task data directory.'
    }
    [IO.Directory]::CreateDirectory($Path) | Out-Null
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent().User
    $acl = [Security.AccessControl.DirectorySecurity]::new()
    $acl.SetOwner($identity)
    $acl.SetAccessRuleProtection($true, $false)
    $rule = [Security.AccessControl.FileSystemAccessRule]::new($identity, 'FullControl', 'ContainerInherit,ObjectInherit', 'None', 'Allow')
    $acl.AddAccessRule($rule)
    Set-Acl -LiteralPath $Path -AclObject $acl
}

function New-XauPasswordFile {
    param([Parameter(Mandatory)][string]$SecretDirectory)
    $encrypted = Join-Path $SecretDirectory 'ctid.dpapi'
    $secure = (Get-Content -LiteralPath $encrypted -Raw).Trim() | ConvertTo-SecureString
    $bstr = [IntPtr]::Zero
    $temporary = Join-Path $SecretDirectory ('session-' + [guid]::NewGuid().ToString('N') + '.pwd')
    try {
        $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
        $plain = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr)
        if ([string]::IsNullOrEmpty($plain) -or $plain -match '[\r\n\x00]') { throw 'Credentials must contain one non-empty line.' }
        $stream = [IO.File]::Open($temporary, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
        try { $bytes = [Text.Encoding]::UTF8.GetBytes($plain); $stream.Write($bytes,0,$bytes.Length); [Array]::Clear($bytes,0,$bytes.Length) }
        finally { $stream.Dispose() }
        return $temporary
    } finally {
        $plain = $null
        if ($bstr -ne [IntPtr]::Zero) { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
        $secure.Dispose()
    }
}

function Remove-XauPasswordFile {
    param([string]$Path, [string]$SecretDirectory)
    if (-not $Path) { return }
    $absolute = [IO.Path]::GetFullPath($Path)
    $parent = [IO.Path]::GetFullPath($SecretDirectory).TrimEnd([IO.Path]::DirectorySeparatorChar)
    if ([IO.Path]::GetDirectoryName($absolute) -ne $parent -or [IO.Path]::GetFileName($absolute) -notmatch '^session-[a-f0-9]{32}\.pwd$') { throw 'Refusing to remove a path outside this task secret directory.' }
    if (Test-Path -LiteralPath $absolute) { Remove-Item -LiteralPath $absolute }
}

function Invoke-XauProcess {
    param(
        [string]$FilePath,
        [string[]]$Arguments,
        [string]$RunDirectory,
        [int]$TimeoutSeconds,
        [scriptblock]$Pulse,
        [ref]$CompletionMode
    )

    if ($null -ne $CompletionMode) {
        $CompletionMode.Value = 'native-exit'
    }

    $info = [Diagnostics.ProcessStartInfo]::new()
    $info.FileName = $FilePath
    $info.WorkingDirectory = $RunDirectory
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true

    foreach ($argument in $Arguments) {
        $info.ArgumentList.Add($argument)
    }

    $process = [Diagnostics.Process]::new()
    $process.StartInfo = $info

    $started = $false
    $outStream = $null
    $errStream = $null
    $outCopy = $null
    $errCopy = $null

    $cancel = [Threading.CancellationTokenSource]::new()

    try {
        $outStream = [IO.FileStream]::new(
            (Join-Path $RunDirectory 'stdout.log'),
            [IO.FileMode]::CreateNew,
            [IO.FileAccess]::Write,
            [IO.FileShare]::Read,
            1
        )

        $errStream = [IO.FileStream]::new(
            (Join-Path $RunDirectory 'stderr.log'),
            [IO.FileMode]::CreateNew,
            [IO.FileAccess]::Write,
            [IO.FileShare]::Read,
            1
        )

        if (-not $process.Start()) {
            throw 'CLI did not start.'
        }

        $started = $true

        $outCopy = $process.StandardOutput.BaseStream.CopyToAsync(
            $outStream, 81920, $cancel.Token
        )

        $errCopy = $process.StandardError.BaseStream.CopyToAsync(
            $errStream, 81920, $cancel.Token
        )

        $watch = [Diagnostics.Stopwatch]::StartNew()

        $signature = $null
        $stableSince = 0.0
        $lastCheck = -3.0
        $recovered = $false

        while (-not $process.WaitForExit(1000)) {

            if ($Pulse) {
                & $Pulse
            }

            $elapsed = $watch.Elapsed.TotalSeconds

            if ($elapsed -ge $TimeoutSeconds) {
                throw 'CLI timeout without validated completion.'
            }

            if ($null -eq $CompletionMode) {
                continue
            }

            if (($elapsed - $lastCheck) -lt 3) {
                continue
            }

            $lastCheck = $elapsed

            $current = Get-XauCompletionSignature `
                -RunDirectory $RunDirectory

            if (-not $current) {
                $signature = $null
                $stableSince = 0.0
                continue
            }

            if ($current -ne $signature) {
                $signature = $current
                $stableSince = $elapsed
                continue
            }

            if (($elapsed - $stableSince) -lt 10) {
                continue
            }

            if ($process.HasExited) {
                break
            }

            try {
                $process.Kill($true)
            }
            catch {
                if ($process.HasExited) {
                    break
                }
                throw
            }

            if (-not $process.WaitForExit(5000)) {
                throw 'CLI process did not terminate.'
            }

            $recovered = $true
            break
        }

        if (-not $outCopy.Wait(5000) -or
            -not $errCopy.Wait(5000)) {
            throw 'CLI output streams did not close.'
        }

        if ($recovered) {
            $final = Get-XauCompletionSignature `
                -RunDirectory $RunDirectory

            if (-not $final -or $final -ne $signature) {
                throw 'Final report validation failed.'
            }

            $CompletionMode.Value =
                'validated-report-after-stopping-lingering-child'
        }

        return $process.ExitCode
    }
    finally {
        if ($started -and -not $process.HasExited) {
            $process.Kill($true)
            $null = $process.WaitForExit(5000)
        }

        $cancel.Cancel()

        foreach ($task in @($outCopy, $errCopy)) {
            if ($null -ne $task) {
                try {
                    $null = $task.Wait(2000)
                }
                catch {}
            }
        }

        if ($outStream) { $outStream.Dispose() }
        if ($errStream) { $errStream.Dispose() }

        $cancel.Dispose()
        $process.Dispose()
    }
}

function Test-XauReports {
    param([string]$RunDirectory)
    foreach ($name in @('report.html','report.json')) {
        $path = Join-Path $RunDirectory $name
        if (-not (Test-Path -LiteralPath $path -PathType Leaf) -or (Get-Item -LiteralPath $path).Length -lt 2) { throw "Missing/empty native $name; this is not a completed backtest." }
    }
    $report = Get-Content -LiteralPath (Join-Path $RunDirectory 'report.json') -Raw | ConvertFrom-Json -AsHashtable
    if ($null -eq $report -or $report -isnot [Collections.IDictionary] -or $report.Count -eq 0) { throw 'Native report must be a non-empty JSON object.' }
    foreach ($log in @('stdout.log','stderr.log')) {
        if (Select-String -LiteralPath (Join-Path $RunDirectory $log) -Pattern 'BLOCKED:|HALT: unhandled exception|HALT: cannot restore risk state' -Quiet) {
            throw 'Bot guard/initialization failure in CLI logs. Inspect the private logs.'
        }
    }
    # Producing a report is operational completion, not a profitability/research pass.
}

function New-XauTaskXml {
    param([string]$User, [string]$PowerShellPath, [string]$RunnerPath, [string]$ConfigPath, [datetimeoffset]$Start = [datetimeoffset]::Now)
    foreach ($path in @($PowerShellPath,$RunnerPath,$ConfigPath)) {
        if (-not [IO.Path]::IsPathFullyQualified($path) -or $path -match '[\r\n\x00"]') { throw 'Invalid task path.' }
    }
    $escape = { param($value) [Security.SecurityElement]::Escape([string]$value) }
    $arguments = '-NoProfile -NonInteractive -File "' + $RunnerPath + '" -ConfigPath "' + $ConfigPath + '"'
    $boundary = $Start.ToString('yyyy-MM-ddT00:00:00zzz', [Globalization.CultureInfo]::InvariantCulture)
    return @"
<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.4" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo><Description>Demo-only XAU backtest queue; no real-time trading command.</Description></RegistrationInfo>
  <Triggers>
    <BootTrigger><Enabled>true</Enabled><Delay>PT2M</Delay></BootTrigger>
    <CalendarTrigger><Repetition><Interval>PT15M</Interval><Duration>P1D</Duration><StopAtDurationEnd>false</StopAtDurationEnd></Repetition><StartBoundary>$boundary</StartBoundary><Enabled>true</Enabled><ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay></CalendarTrigger>
  </Triggers>
  <Principals><Principal id="Worker"><UserId>$(& $escape $User)</UserId><LogonType>Password</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
  <Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><StartWhenAvailable>true</StartWhenAvailable><Enabled>true</Enabled><ExecutionTimeLimit>PT8H</ExecutionTimeLimit><RestartOnFailure><Interval>PT5M</Interval><Count>3</Count></RestartOnFailure></Settings>
  <Actions Context="Worker"><Exec><Command>$(& $escape $PowerShellPath)</Command><Arguments>$(& $escape $arguments)</Arguments><WorkingDirectory>$(& $escape ([IO.Path]::GetDirectoryName($RunnerPath)))</WorkingDirectory></Exec></Actions>
</Task>
"@
}

function Get-XauCompletionSignature {
    param([string]$RunDirectory)

    try {
        foreach ($name in @(
            'report.json',
            'report.html',
            'stdout.log',
            'stderr.log'
        )) {
            if (-not (Test-Path -LiteralPath (
                Join-Path $RunDirectory $name
            ) -PathType Leaf)) {
                return $null
            }
        }

        $stdout = [string](Get-Content -LiteralPath (
            Join-Path $RunDirectory 'stdout.log'
        ) -Raw)

        $stderr = [string](Get-Content -LiteralPath (
            Join-Path $RunDirectory 'stderr.log'
        ) -Raw)

        if (-not (Test-XauV12EndEvidence -RunDirectory $RunDirectory -Stdout $stdout)) {
            return $null
        }

        if ($stdout -notmatch 'START: Demo only; mode=SilentBacktesting; currency=USD;') {
            return $null
        }

        $stop = [regex]::Match(
            $stdout,
            'CBot instance\s+\[[^\r\n]*,\s*EURUSD,\s*m5\]\s+stopped\.'
        )

        if (-not $stop.Success) {
            return $null
        }

        if (($stdout + $stderr) -match
            'BLOCKED:|HALT:|Unhandled exception|algo host stopped unexpectedly') {
            return $null
        }

        Test-XauReports -RunDirectory $RunDirectory

        $r = Get-Content -LiteralPath (
            Join-Path $RunDirectory 'report.json'
        ) -Raw | ConvertFrom-Json

        $tail = $stdout.Substring(
            $stop.Index + $stop.Length
        )

        $fields = @{
            Equity = $r.main.endingEquity
            NetProfit = $r.main.netProfit
            TotalTrades = $r.tradeStatistics.totalTrades.all
        }

        foreach ($key in $fields.Keys) {

            if ($null -eq $fields[$key]) {
                return $null
            }

            $pattern = '"' + $key +
                '"\s*:\s*(-?\d+(?:\.\d+)?(?:[eE][+-]?\d+)?)'

            $m = [regex]::Match($tail, $pattern)

            if (-not $m.Success) {
                return $null
            }

            $actual = [double]::Parse(
                $m.Groups[1].Value,
                [Globalization.CultureInfo]::InvariantCulture
            )

            $expected = [double]$fields[$key]

            if (-not [double]::IsFinite($actual) -or
                -not [double]::IsFinite($expected) -or
                [math]::Abs($actual - $expected) -gt 0.011) {
                return $null
            }
        }

        $hashes = foreach ($name in @(
            'report.json',
            'report.html'
        )) {
            (Get-FileHash -LiteralPath (
                Join-Path $RunDirectory $name
            ) -Algorithm SHA256).Hash
        }

        return Get-XauHash (
            ($hashes -join '|') + '|' + $stdout + '|' + $stderr
        )
    }
    catch {
        return $null
    }
}

function Test-XauV11EndEvidence {
    param([string]$RunDirectory, [string]$Stdout)

    try {
        $plan = Get-Content -LiteralPath (
            Join-Path $RunDirectory 'expected-job.json'
        ) -Raw | ConvertFrom-Json

        $r = Get-Content -LiteralPath (
            Join-Path $RunDirectory 'report.json'
        ) -Raw | ConvertFrom-Json

        if ($plan.id -notlike 'v11-*') {
            return $false
        }

        $start = [datetimeoffset]$plan.startUtc
        $end = [datetimeoffset]$plan.endUtc

        if ($r.main.testingPeriod.startDate -ne
            $start.ToUnixTimeMilliseconds() -or
            $r.main.testingPeriod.endDate -ne
            $end.ToUnixTimeMilliseconds()) {
            return $false
        }

        if ($r.main.symbol -ne 'XAUUSD' -or
            $r.main.period -ne 'm15' -or
            $r.main.cBotName -ne 'research' -or
            $r.main.data.type -ne 'tickDataFromServer' -or
            $plan.balance -ne 500 -or
            $r.main.startingCapital -ne 500 -or
            $r.main.endingEquity -ne 500 -or
            $null -eq $r.main.netProfit -or
            $r.main.netProfit -ne 0 -or
            $null -eq $r.tradeStatistics.totalTrades.all -or
            $r.tradeStatistics.totalTrades.all -ne 0) {
            return $false
        }

        $progress = [regex]::Matches(
            $Stdout,
            'Backtesting\s*\|\s*(\d+(?:\.\d+)?)\s*%'
        )

        if ($progress.Count -eq 0) {
            return $false
        }

        $last = [double]::Parse(
            $progress[$progress.Count - 1].Groups[1].Value,
            [Globalization.CultureInfo]::InvariantCulture
        )

        if ($last -lt 99 -or $last -gt 100) {
            return $false
        }

        $day = $end.UtcDateTime
        $gregorian = $day.ToString(
            'dd/MM/yyyy',
            [Globalization.CultureInfo]::InvariantCulture
        )

        $thai = '{0:00}/{1:00}/{2}' -f `
            $day.Day, $day.Month, ($day.Year + 543)

        $completionLines = @(
            $Stdout -split '\r?\n' |
            Where-Object {
                $_ -match 'V11 COMPLETE: no order operations\.'
            }
        )

        if ($completionLines.Count -ne 1 -or
            (-not $completionLines[0].StartsWith($gregorian) -and
             -not $completionLines[0].StartsWith($thai))) {
            return $false
        }

        $summary = [regex]::Matches(
            $Stdout,
            'V11 SUMMARY: samples=(\d+); riskPass=(\d+);[^\r\n]*missing=(\d+); censored=(\d+)'
        )

        if ($summary.Count -ne 1) {
            return $false
        }

        $samples = [int]$summary[0].Groups[1].Value
        $riskPass = [int]$summary[0].Groups[2].Value
        $missing = [int]$summary[0].Groups[3].Value
        $censored = [int]$summary[0].Groups[4].Value

        if ($samples -le 0 -or $riskPass -gt $samples) {
            return $false
        }

        $total = 0

        foreach ($group in @('all','riskPass')) {
            foreach ($minutes in @(15,30,60)) {

                $pattern = "V11 MARKOUT: group=$group; minutes=$minutes; count=(\d+);"
                $rows = [regex]::Matches($Stdout, $pattern)

                if ($rows.Count -ne 1) {
                    return $false
                }

                $count = [int]$rows[0].Groups[1].Value

                if ($group -eq 'all') {
                    if ($count -gt $samples) { return $false }
                    $total += $count
                }
                elseif ($count -gt $riskPass) {
                    return $false
                }
            }
        }

        if (($total + $missing + $censored) -ne
            (3 * $samples)) {
            return $false
        }

        $err = Get-Content -LiteralPath (
            Join-Path $RunDirectory 'stderr.log'
        ) -Raw

        return [string]::IsNullOrWhiteSpace($err)
    }
    catch {
        return $false
    }
}

function Test-XauV12EndEvidence {
    param([string]$RunDirectory,[string]$Stdout)
    try {
        $p = Get-Content -LiteralPath (Join-Path $RunDirectory 'expected-job.json') -Raw | ConvertFrom-Json
        $r = Get-Content -LiteralPath (Join-Path $RunDirectory 'report.json') -Raw | ConvertFrom-Json
        if ($p.id -notlike 'v12-*' -or $p.balance -ne 500) { return $false }
        $start = [datetimeoffset]$p.startUtc; $end = [datetimeoffset]$p.endUtc
        if ($r.main.testingPeriod.startDate -ne $start.ToUnixTimeMilliseconds() -or
            $r.main.testingPeriod.endDate -ne $end.ToUnixTimeMilliseconds() -or
            $r.main.symbol -ne 'EURUSD' -or $r.main.period -ne 'm5' -or
            $r.main.cBotName -ne $p.expectedAlgoName -or $r.main.data.type -ne 'tickDataFromServer' -or
            $r.main.startingCapital -ne 500 -or $r.main.endingEquity -ne 500 -or
            $null -eq $r.main.netProfit -or $r.main.netProfit -ne 0 -or
            $null -eq $r.tradeStatistics.totalTrades.all -or $r.tradeStatistics.totalTrades.all -ne 0) { return $false }
        $progress = [regex]::Matches($Stdout,'Backtesting\s*\|\s*(\d+(?:\.\d+)?)\s*%')
        if ($progress.Count -eq 0) { return $false }
        $last = [double]::Parse($progress[$progress.Count-1].Groups[1].Value,[Globalization.CultureInfo]::InvariantCulture)
        if ($last -lt 99 -or $last -gt 100) { return $false }
        $summary = [regex]::Matches($Stdout,'V12 SUMMARY: samples=(\d+); warmup=(\d+); stale=(\d+); invalid=(\d+)')
        if ($summary.Count -ne 1) { return $false }
        $n = [int]$summary[0].Groups[1].Value
        if ($n -le 0) { return $false }
        foreach ($name in @('atr1','atr15','structure_buy','structure_sell')) {
            $rows = [regex]::Matches($Stdout,('V12 ROW: model=' + $name + '; n=(\d+); pass2=(\d+); pass5=(\d+); pass10=(\d+);'))
            if ($rows.Count -ne 1) { return $false }
            $m = $rows[0]
            $p2 = [int]$m.Groups[2].Value; $p5 = [int]$m.Groups[3].Value; $p10 = [int]$m.Groups[4].Value
            if ([int]$m.Groups[1].Value -ne $n -or $p2 -gt $n -or $p5 -gt $p2 -or $p10 -gt $p5) { return $false }
        }
        $done = [regex]::Matches($Stdout,'V12 COMPLETE: no order operations; utc=([0-9T:Z-]+)')
        if ($done.Count -ne 1) { return $false }
        $stopTime = [datetimeoffset]::ParseExact($done[0].Groups[1].Value,"yyyy-MM-dd'T'HH:mm:ss'Z'",[Globalization.CultureInfo]::InvariantCulture,[Globalization.DateTimeStyles]::AssumeUniversal)
        # CLI can include the end calendar day. Require final callback on that day,
        # or within 5 minutes before its start. This is not proof of tick completeness.
        if ($stopTime -lt $end.AddMinutes(-5) -or $stopTime -ge $end.AddDays(1)) { return $false }
        $err = Get-Content -LiteralPath (Join-Path $RunDirectory 'stderr.log') -Raw
        return [string]::IsNullOrWhiteSpace($err)
    } catch { return $false }
}

Export-ModuleMember -Function *-Xau*
