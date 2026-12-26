# Open Nest Co-op - verify a dual-instance test run from the real client logs.
# Invoked by dualtest.ps1 -Verify, or run directly after launching both games.
# Checks (per launched side):
#   - mod loaded: [Registry] flushed N self-registered modules
#   - tier-1 module active: [CounterBatteryClockSync] registered
#   - key Harmony patches applied
#   - host session ready / client received welcome / host saw the member join
#   - [NetLagSim] configured when lag/loss simulation was requested
#   - no mod errors, no Harmony patch failures
# With -ExpectSelfTest (dualtest.ps1 -SelfTest <scenario>):
#   - both sides log [CoopTest] DONE scenario=... pass=N fail=0
#   - no [CoopTest] FAIL lines
#   - VAL key=value pairs from host and client match (numeric tolerance:
#     cb.total +-0.01, cb.remaining +-3, elev.* +-0.5; everything else exact)
# Usage:
#   powershell -NoProfile -ExecutionPolicy Bypass -File scripts\verify-dualtest.ps1 `
#       -HostGame <dir> -ClientGame <dir> -HostLaunched -ClientLaunched -TimeoutSec 120
#   ... -ExpectSelfTest -SelfTestScenario mission
# NOTE: Keep this file PURE ASCII (PowerShell 5.1 compatibility).
param(
    [Parameter(Mandatory=$true)][string]$HostGame,
    [string]$ClientGame,
    [switch]$HostLaunched,
    [switch]$ClientLaunched,
    [string]$BaselineFile,
    [int]$TimeoutSec = 120,
    [switch]$ExpectNetSim,
    [switch]$ExpectSelfTest,
    [string]$SelfTestScenario = ""
)

$ErrorActionPreference = "Stop"

$baseline = @{}
if ($BaselineFile -and (Test-Path -LiteralPath $BaselineFile)) {
    foreach ($line in (Get-Content -LiteralPath $BaselineFile)) {
        if (-not $line) { continue }
        $parts = $line -split "`t"
        if ($parts.Count -ge 4) {
            $len = 0; $mt = 0
            if ([int]::TryParse($parts[0], [ref]$len)) {
                [void][long]::TryParse($parts[2], [ref]$mt)
                $baseline[$parts[3]] = @{ Len = $len; Hex = [string]$parts[1]; MTime = $mt }
            }
        }
        elseif ($parts.Count -eq 3) {
            $len = 0
            if ([int]::TryParse($parts[0], [ref]$len)) {
                $baseline[$parts[2]] = @{ Len = $len; Hex = [string]$parts[1]; MTime = 0 }
            }
        }
        elseif ($parts.Count -eq 2) {
            $len = 0
            if ([int]::TryParse($parts[0], [ref]$len)) {
                $baseline[$parts[1]] = @{ Len = $len; Hex = ""; MTime = 0 }
            }
        }
    }
}

function Read-NewLogText {
    param([string]$Path)
    if (-not $Path -or -not (Test-Path -LiteralPath $Path)) { return "" }
    $base = 0
    $hex = ""
    $baseMTime = 0
    if ($baseline.ContainsKey($Path)) {
        $base = [int]$baseline[$Path].Len
        $hex = [string]$baseline[$Path].Hex
        $baseMTime = [long]$baseline[$Path].MTime
    }
    $stream = $null
    $reader = $null
    try {
        $stream = [System.IO.File]::Open($Path, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::ReadWrite)
        $length = $stream.Length
        if ($base -gt 0) {
            # A log that has not been written since the baseline was taken has no new lines.
            # A log written MORE but no longer than the baseline was rewritten by a game launch
            # (e.g. BepInEx truncates LogOutput.log at startup) -> read the whole file.
            $mtime = 0
            try { $mtime = (Get-Item -LiteralPath $Path).LastWriteTimeUtc.Ticks } catch { }
            if ($baseMTime -gt 0 -and $mtime -le $baseMTime) { return "" }
            if ($length -le $base) {
                $base = 0
            }
            else {
                # If the tail anchor at the baseline offset no longer matches, the log was
                # truncated/rewritten by a new game launch -> read the whole file.
                $anchor = [int]($hex.Length / 2)
                if ($anchor -gt 0 -and $base -ge $anchor) {
                    [void]$stream.Seek($base - $anchor, [System.IO.SeekOrigin]::Begin)
                    $buf = New-Object byte[] $anchor
                    $read = 0
                    while ($read -lt $anchor) {
                        $n = $stream.Read($buf, $read, $anchor - $read)
                        if ($n -le 0) { break }
                        $read += $n
                    }
                    $curHex = -join ($buf | ForEach-Object { $_.ToString("x2") })
                    if ($read -lt $anchor -or $curHex -ne $hex) { $base = 0 }
                }
            }
        }
        if ($length -le $base) { return "" }
        [void]$stream.Seek($base, [System.IO.SeekOrigin]::Begin)
        $reader = New-Object System.IO.StreamReader($stream, [System.Text.Encoding]::UTF8)
        return $reader.ReadToEnd()
    }
    catch { return "" }
    finally {
        if ($reader) { $reader.Dispose() }
        elseif ($stream) { $stream.Close() }
    }
}

function Get-MainLogPath {
    param([string]$Dir, [string]$Preferred)
    if (-not $Dir) { return $null }
    $bep = Join-Path $Dir "BepInEx\LogOutput.log"
    $ml  = Join-Path $Dir "MelonLoader\Latest.log"
    if ($Preferred -eq "melonloader") {
        if (Test-Path -LiteralPath $ml) { return $ml }
        if (Test-Path -LiteralPath $bep) { return $bep }
    } else {
        if (Test-Path -LiteralPath $bep) { return $bep }
        if (Test-Path -LiteralPath $ml) { return $ml }
    }
    return $null
}

function Read-SideLogs {
    param([string]$Dir, [string]$Preferred)
    $mainPath = Get-MainLogPath $Dir $Preferred
    $main = ""
    if ($mainPath) { $main = Read-NewLogText $mainPath }
    $extra = ""
    if ($Dir) {
        $logDir = Join-Path $Dir "OpenNestLogs"
        if (Test-Path -LiteralPath $logDir) {
            foreach ($f in (Get-ChildItem -LiteralPath $logDir -Filter *.log -ErrorAction SilentlyContinue)) {
                $extra += "`n" + (Read-NewLogText $f.FullName)
            }
        }
    }
    return @{ Main = $main; Extra = $extra; Combined = ($main + "`n" + $extra); MainPath = $mainPath }
}

function Get-SelfTestInfo {
    param([hashtable]$Logs)
    $info = @{ Done = $false; DoneLine = ""; Pass = 0; Fail = 0; Fails = @(); Vals = @{} }
    if (-not $Logs.Main) { return $info }
    foreach ($line in ($Logs.Main -split "`r?`n")) {
        if ($line -notmatch '\[CoopTest\]') { continue }
        if ($line -match '\[CoopTest\] DONE scenario=(\S+) pass=(\d+) fail=(\d+)') {
            $info.Done = $true
            $info.DoneLine = $Matches[0]
            $info.Pass = [int]$Matches[2]
            $info.Fail = [int]$Matches[3]
        }
        elseif ($line -match '\[CoopTest\] FAIL (.+)$') {
            $info.Fails += $Matches[1].Trim()
        }
        elseif ($line -match '\[CoopTest\] VAL ([^\s=]+)=(.*)$') {
            $info.Vals[$Matches[1]] = $Matches[2].Trim()
        }
    }
    return $info
}

function Get-ValTolerance {
    param([string]$Key)
    if ($Key -eq "cb.remaining") { return 3.0 }
    if ($Key -eq "cb.total") { return 0.01 }
    if ($Key -like "elev.*") { return 0.5 }
    if ($Key -like "token.*") { return 0.02 }
    return -1.0
}

function Compare-SelfTestVals {
    param([hashtable]$HostVals, [hashtable]$ClientVals)
    $result = @{ Problems = @(); Compared = 0 }
    foreach ($k in @($HostVals.Keys | Sort-Object -Unique)) {
        $hv = [string]$HostVals[$k]
        if (-not $ClientVals.ContainsKey($k)) {
            $result.Problems += "VAL '$k' missing on client (host='$hv')"
            continue
        }
        $cv = [string]$ClientVals[$k]
        $tol = Get-ValTolerance $k
        if ($tol -ge 0) {
            $hd = 0.0; $cd = 0.0
            $okH = [double]::TryParse($hv, [System.Globalization.NumberStyles]::Float, [System.Globalization.CultureInfo]::InvariantCulture, [ref]$hd)
            $okC = [double]::TryParse($cv, [System.Globalization.NumberStyles]::Float, [System.Globalization.CultureInfo]::InvariantCulture, [ref]$cd)
            if ($okH -and $okC) {
                $diff = [System.Math]::Abs($hd - $cd)
                if ($diff -gt $tol) {
                    $result.Problems += "VAL '$k' mismatch host=$hv client=$cv diff=$([System.Math]::Round($diff, 3)) tol=$tol"
                } else { $result.Compared++ }
            } else {
                if ($hv -ne $cv) { $result.Problems += "VAL '$k' mismatch host='$hv' client='$cv'" } else { $result.Compared++ }
            }
        } else {
            if ($hv -ne $cv) { $result.Problems += "VAL '$k' mismatch host='$hv' client='$cv'" } else { $result.Compared++ }
        }
    }
    foreach ($k in @($ClientVals.Keys | Sort-Object -Unique)) {
        if (-not $HostVals.ContainsKey($k)) {
            $result.Problems += "VAL '$k' missing on host (client='$($ClientVals[$k])')"
        }
    }
    return $result
}

$checkHost = $HostLaunched.IsPresent
$checkClient = $ClientLaunched.IsPresent
if (-not $checkHost -and -not $checkClient) {
    $checkHost = [bool]$HostGame
    $checkClient = [bool]$ClientGame
}

$commonPatterns = @(
    '\[Registry\] flushed \d+ self-registered modules',
    '\[CounterBatteryClockSync\] registered',
    'Harmony: patched GunController\.RequestFire',
    'Harmony: patched CounterBatteryCinematicImpactSpawner\.SpawnOne',
    'Harmony: patched MissionManager\.MarkMissionComplete'
)
$hostSessionReadyPattern = 'local host ready|LAN host ready|lobby created:|state=Hosting|auto-host triggered'
$hostClientJoinedPattern = 'new member joined|local host got client connection|LAN peer connected'
$clientJoinedPattern = 'received host welcome|state=Joined'
$netSimPattern = '\[NetLagSim\] configured lag='

function Get-MissingPatterns {
    param([hashtable]$Logs, [bool]$IsHost, [bool]$OtherSideLaunched)
    $missing = @()
    foreach ($p in $commonPatterns) {
        if ($Logs.Combined -notmatch $p) { $missing += $p }
    }
    if ($IsHost) {
        if ($Logs.Combined -notmatch $hostSessionReadyPattern) { $missing += $hostSessionReadyPattern }
        if ($OtherSideLaunched -and ($Logs.Combined -notmatch $hostClientJoinedPattern)) { $missing += $hostClientJoinedPattern }
    } else {
        if ($Logs.Combined -notmatch $clientJoinedPattern) { $missing += $clientJoinedPattern }
    }
    if ($ExpectNetSim -and ($Logs.Combined -notmatch $netSimPattern)) { $missing += $netSimPattern }
    return $missing
}

$deadline = (Get-Date).AddSeconds($TimeoutSec)
$hostLogs = @{ Main = ""; Extra = ""; Combined = ""; MainPath = $null }
$clientLogs = @{ Main = ""; Extra = ""; Combined = ""; MainPath = $null }
$hostMissing = @()
$clientMissing = @()

while ($true) {
    if ($checkHost) { $hostLogs = Read-SideLogs $HostGame "bepinex" }
    if ($checkClient) { $clientLogs = Read-SideLogs $ClientGame "melonloader" }

    $hostMissing = @()
    $clientMissing = @()
    if ($checkHost) { $hostMissing = @(Get-MissingPatterns -Logs $hostLogs -IsHost $true -OtherSideLaunched $checkClient) }
    if ($checkClient) { $clientMissing = @(Get-MissingPatterns -Logs $clientLogs -IsHost $false -OtherSideLaunched $checkHost) }

    $selfTestDone = $true
    if ($ExpectSelfTest) {
        if ($checkHost -and ($hostLogs.Main -notmatch '\[CoopTest\] DONE ')) { $selfTestDone = $false }
        if ($checkClient -and ($clientLogs.Main -notmatch '\[CoopTest\] DONE ')) { $selfTestDone = $false }
        if ($SelfTestScenario -eq "snapshot" -and $checkHost -and ($hostLogs.Combined -notmatch '\[StateSnapshot\] received resend request')) { $selfTestDone = $false }
        if ($SelfTestScenario -eq "authority" -and $checkClient -and ($clientLogs.Combined -notmatch '\[MissionEvent\] guest local navigation')) { $selfTestDone = $false }
        if ($SelfTestScenario -eq "reenter" -and $checkClient -and ($clientLogs.Combined -notmatch '\[CoopTest\] PASS reenter\.synced')) { $selfTestDone = $false }
    }

    if ($hostMissing.Count -eq 0 -and $clientMissing.Count -eq 0 -and $selfTestDone) { break }
    if ((Get-Date) -ge $deadline) { break }
    Start-Sleep -Milliseconds 500
}

$badPatterns = @(
    'Harmony: cannot find',
    'Harmony: [A-Za-z0-9_.]+ not found',
    'patch [A-Za-z0-9_.]+ failed',
    'Ambiguous match',
    '\[Error\s*:\s*Open Nest',
    '\[ERROR[^\]]*\]\s*\[Open Nest',
    'version mismatch'
)

function Find-ProblemLines {
    param([hashtable]$Logs)
    $bad = @()
    $lines = @()
    if ($Logs.Main) {
        $lines += @($Logs.Main -split "`r?`n" | Where-Object { $_ -match 'Open Nest' })
    }
    if ($Logs.Extra) {
        $lines += @($Logs.Extra -split "`r?`n" | Where-Object { $_ -match 'Harmony:|OncMission|patch .* failed|Ambiguous|ERROR|Error|Exception|version mismatch' })
    }
    foreach ($line in $lines) {
        if (-not $line) { continue }
        foreach ($p in $badPatterns) {
            if ($line -match $p) { $bad += $line.Trim(); break }
        }
    }
    return @{ Bad = $bad }
}

$hostProblems = @{ Bad = @() }
$clientProblems = @{ Bad = @() }
if ($checkHost) { $hostProblems = Find-ProblemLines $hostLogs }
if ($checkClient) { $clientProblems = Find-ProblemLines $clientLogs }

$badLines = @($hostProblems.Bad) + @($clientProblems.Bad)

$selfTestProblems = @()
$compareProblems = @()
$compareCount = 0
if ($ExpectSelfTest) {
    if ($checkHost) {
        $hostSt = Get-SelfTestInfo $hostLogs
        if (-not $hostSt.Done) { $selfTestProblems += "host: [CoopTest] DONE missing (scenario='$SelfTestScenario')" }
        foreach ($f in $hostSt.Fails) { $selfTestProblems += "host FAIL: $f" }
        if ($hostSt.Done -and $hostSt.Fail -gt 0 -and $hostSt.Fails.Count -eq 0) { $selfTestProblems += "host: DONE fail=$($hostSt.Fail)" }
    }
    if ($checkClient) {
        $clientSt = Get-SelfTestInfo $clientLogs
        if (-not $clientSt.Done) { $selfTestProblems += "client: [CoopTest] DONE missing (scenario='$SelfTestScenario')" }
        foreach ($f in $clientSt.Fails) { $selfTestProblems += "client FAIL: $f" }
        if ($clientSt.Done -and $clientSt.Fail -gt 0 -and $clientSt.Fails.Count -eq 0) { $selfTestProblems += "client: DONE fail=$($clientSt.Fail)" }
    }
    if ($checkHost -and $checkClient) {
        $cmp = Compare-SelfTestVals -HostVals $hostSt.Vals -ClientVals $clientSt.Vals
        $compareProblems = @($cmp.Problems)
        $compareCount = [int]$cmp.Compared
        # The "authority" scenario has no cross-side VAL pair by design (it asserts guest-side
        # guards and host mission stability; the local transport does not report a guest leave).
        $expectVals = -not (@("authority", "nav", "outcome") -contains $SelfTestScenario)
        if ($expectVals -and $compareCount -eq 0 -and $compareProblems.Count -eq 0) {
            $compareProblems += "no [CoopTest] VAL pairs found on both sides"
        }
    }
    if ($SelfTestScenario -eq "snapshot" -and $checkHost -and ($hostLogs.Combined -notmatch '\[StateSnapshot\] received resend request')) {
        $selfTestProblems += "host: [StateSnapshot] received resend request missing (scenario=snapshot)"
    }
    if ($SelfTestScenario -eq "authority" -and $checkClient -and ($clientLogs.Combined -notmatch '\[MissionEvent\] guest local navigation')) {
        $selfTestProblems += "client: [MissionEvent] guest local navigation missing (scenario=authority)"
    }
    if ($SelfTestScenario -eq "reenter" -and $checkClient -and ($clientLogs.Combined -notmatch '\[CoopTest\] PASS reenter\.synced')) {
        $selfTestProblems += "client: [CoopTest] PASS reenter.synced missing (scenario=reenter)"
    }
}

Write-Host ""
Write-Host ("VERIFY host log: {0}" -f ($(if ($hostLogs.MainPath) { $hostLogs.MainPath } else { "<none>" }))) -ForegroundColor DarkGray
if ($checkClient) {
    Write-Host ("VERIFY client log: {0}" -f ($(if ($clientLogs.MainPath) { $clientLogs.MainPath } else { "<none>" }))) -ForegroundColor DarkGray
}

$allProblems = @($selfTestProblems) + @($compareProblems)
if ($hostMissing.Count -gt 0 -or $clientMissing.Count -gt 0 -or $badLines.Count -gt 0 -or $allProblems.Count -gt 0) {
    Write-Host "VERIFY FAIL" -ForegroundColor Red
    if ($hostMissing.Count -gt 0) { Write-Host ("  host missing markers: " + ($hostMissing -join " ; ")) -ForegroundColor Yellow }
    if ($clientMissing.Count -gt 0) { Write-Host ("  client missing markers: " + ($clientMissing -join " ; ")) -ForegroundColor Yellow }
    foreach ($b in ($badLines | Select-Object -Unique | Select-Object -First 12)) {
        Write-Host ("  bad line: " + $b) -ForegroundColor Red
    }
    foreach ($s in ($selfTestProblems | Select-Object -Unique | Select-Object -First 20)) {
        Write-Host ("  selftest: " + $s) -ForegroundColor Red
    }
    foreach ($c in ($compareProblems | Select-Object -Unique | Select-Object -First 20)) {
        Write-Host ("  compare: " + $c) -ForegroundColor Red
    }
    exit 1
}

$summary = "host=OK"
if ($checkClient) { $summary += " client=OK" }
if ($ExpectNetSim) { $summary += " netSim=OK" }
if ($ExpectSelfTest) { $summary += (" selfTest=OK(" + $compareCount + " vals)") }
Write-Host ("VERIFY PASS: " + $summary) -ForegroundColor Green
exit 0