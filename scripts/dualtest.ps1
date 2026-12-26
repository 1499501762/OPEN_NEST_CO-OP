# Open Nest Co-op - dual-instance test launcher.
# Usage:
#   .\scripts\dualtest.ps1 -Local              # same-machine, NO Steam (TCP loopback)
#   .\scripts\dualtest.ps1 -Lan                 # same-machine LAN mode (TCP 0.0.0.0 bind, --lan)
#   .\scripts\dualtest.ps1 -Lan -LanIp 192.168.1.5   # LAN mode against another machine
#   .\scripts\dualtest.ps1                      # two Steam sessions (--autohost/--autojoin)
#   .\scripts\dualtest.ps1 -HostOnly            # only start host
#   .\scripts\dualtest.ps1 -ClientOnly          # only start client
#   .\scripts\dualtest.ps1 -Local -HostGame <GameDir> -ClientGame <ClientGame>
#   .\scripts\dualtest.ps1 -Local -Lag 100 -LagJitter 30   # override simulated delay
#   .\scripts\dualtest.ps1 -Local -NetCap 0 -NetLoss 0      # disable network cap/loss sim
#   .\scripts\dualtest.ps1 -Local -Verify      # after launch, wait for logs and assert PASS/FAIL
#   .\scripts\dualtest.ps1 -Local -Verify -VerifyTimeoutSec 120
#   .\scripts\dualtest.ps1 -Local -SelfTest mission -Verify      # in-game selftest + VERIFY
#   .\scripts\dualtest.ps1 -Local -SelfTest counterbattery -Verify
#   .\scripts\dualtest.ps1 -Local -SelfTest elevation -Verify
#   .\scripts\dualtest.ps1 -Local -SelfTest token -Verify
#   .\scripts\dualtest.ps1 -Local -SelfTest teleprinter -Verify
#   .\scripts\dualtest.ps1 -Local -SelfTest shell -Verify
#   .\scripts\dualtest.ps1 -Local -SelfTest authority -Verify
#   .\scripts\dualtest.ps1 -Local -SelfTest snapshot -Verify
#   .\scripts\dualtest.ps1 -Local -SelfTest reenter -Verify
#
# -Local: host listens on 127.0.0.1:port, client connects -- no Steam needed.
# Without -Local: requires TWO Steam sessions (two accounts) because Steamworks
# rejects two same-AppID processes on one Steam client.
#
# Constants (port / delay / jitter / cap / loss / packet / lobby file / exe name)
# live in scripts/env.ps1 (LocalTestPort / LocalTestLagMs / LocalTestLagJitterMs /
# LocalTestNetCapKBps / LocalTestNetLossPercent / LocalTestNetPacketCapB / LobbyFile / SteamExe).
# Pass -Lag / -LagJitter / -NetCap / -NetLoss / -NetPacket to override for this run;
# 0 disables the corresponding simulation. Steam P2P 网络限制模拟默认开启（社区安全范围）。
#
# NOTE: Keep this file PURE ASCII (PowerShell 5.1 compatibility).
[CmdletBinding()]
param(
    [string]$HostGame,
    [string]$ClientGame,
    [switch]$HostOnly,
    [switch]$ClientOnly,
    [string]$LobbyFile,
    [switch]$Local,
    [switch]$Lan,
    [string]$LanIp = "127.0.0.1",
    [int]$Port = -1,
    [int]$Lag = -1,
    [int]$LagJitter = -1,
    [int]$NetCap = -1,
    [int]$NetLoss = -1,
    [int]$NetPacket = -1,
    [string]$Sync,
    [string]$SelfTest,
    [switch]$Verify,
    [int]$VerifyTimeoutSec = 120
)

$ErrorActionPreference = "Stop"

# 记录显式传入的 -ClientGame，避免被 env.ps1 覆盖
$clientGameParam = $ClientGame

# Load env.ps1 (optional) for defaults: $GameDir / $ClientGame / $SteamExe /
# $LocalTestPort / $LocalTestLagMs / $LocalTestLagJitterMs / $LobbyFile
$envFile = Join-Path $PSScriptRoot "env.ps1"
if (Test-Path $envFile) { . $envFile }

if (-not $HostGame) { $HostGame = $GameDir }
# 第二个安装（本地双开客户端）：显式 -ClientGame 优先，否则用 env.ps1 的 $ClientGame
if ($clientGameParam) { $ClientGame = $clientGameParam }

if (-not $HostGame -or -not (Test-Path $HostGame)) {
    Write-Host "Host game not found: '$HostGame' (set GameDir in scripts/env.ps1 or pass -HostGame)" -ForegroundColor Yellow
    exit 1
}

# 默认常量（env.ps1 提供，未设置时回退）：
#   SteamExe / LocalTestPort / LocalTestLagMs / LocalTestLagJitterMs /
#   LocalTestNetCapKBps / LocalTestNetLossPercent / LocalTestNetPacketCapB / LobbyFile
if (-not $SteamExe) { $SteamExe = "Iron Nest Heavy Turret Simulator.exe" }
if ($Port -lt 0) { $Port = if ($LocalTestPort) { $LocalTestPort } else { 29507 } }
if ($Lag -lt 0) { $Lag = if ($LocalTestLagMs) { $LocalTestLagMs } else { 0 } }
if ($LagJitter -lt 0) { $LagJitter = if ($LocalTestLagJitterMs) { $LocalTestLagJitterMs } else { 0 } }
# Steam P2P 网络环境限制模拟（默认开启；0 = 关闭对应项）：
#   NetCap=200KB/s（社区安全范围上界）/ NetLoss=5% / NetPacket=1200B（Steam unreliable 硬限制）
if ($NetCap -lt 0) { $NetCap = if ($LocalTestNetCapKBps) { $LocalTestNetCapKBps } else { 200 } }
if ($NetLoss -lt 0) { $NetLoss = if ($LocalTestNetLossPercent) { $LocalTestNetLossPercent } else { 5 } }
if ($NetPacket -lt 0) { $NetPacket = if ($LocalTestNetPacketCapB) { $LocalTestNetPacketCapB } else { 1200 } }

$Exe = $SteamExe
$hostExe = Join-Path $HostGame $Exe
if (-not (Test-Path $hostExe)) { Write-Host "No game exe at $hostExe" -ForegroundColor Yellow; exit 1 }

if (-not $LobbyFile) { $LobbyFile = Join-Path $env:TEMP "open_nest_lobby.txt" }
if (Test-Path $LobbyFile) { Remove-Item $LobbyFile -Force }

# -Verify: snapshot current log sizes BEFORE launching so verification only reads new lines.
$verifyBaseline = $null
if ($Verify) {
    $verifyBaseline = Join-Path $env:TEMP ("open_nest_verify_" + $PID + ".tsv")
    $rows = @()
    foreach ($d in @($HostGame, $ClientGame)) {
        if (-not $d) { continue }
        foreach ($rel in @("BepInEx\LogOutput.log", "MelonLoader\Latest.log", "OpenNestLogs\sync.log", "OpenNestLogs\net.log", "OpenNestLogs\mission.log")) {
            $p = Join-Path $d $rel
            if (-not (Test-Path -LiteralPath $p)) { continue }
            # Store length + hex of the last 64 bytes so verify can detect that a
            # log was truncated/rewritten at game startup (byte offsets reset).
            $len = 0; $hex = ""
            $fs = [System.IO.File]::Open($p, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::ReadWrite)
            try {
                $len = $fs.Length
                $anchor = [int][System.Math]::Min(64, $len)
                if ($anchor -gt 0) {
                    [void]$fs.Seek($len - $anchor, [System.IO.SeekOrigin]::Begin)
                    $buf = New-Object byte[] $anchor
                    $read = 0
                    while ($read -lt $anchor) {
                        $n = $fs.Read($buf, $read, $anchor - $read)
                        if ($n -le 0) { break }
                        $read += $n
                    }
                    $hex = -join ($buf | ForEach-Object { $_.ToString("x2") })
                }
            }
            finally { $fs.Close() }
            $mtimeTicks = (Get-Item -LiteralPath $p).LastWriteTimeUtc.Ticks
            $rows += ("$len`t$hex`t$mtimeTicks`t$p")
        }
    }
    $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
    [System.IO.File]::WriteAllLines($verifyBaseline, [string[]]$rows, $utf8NoBom)
}

# NOTE: -window-mode borderless lets us position each window on a different
# monitor via MoveWindow (a fullscreen window always grabs the primary display).
$WindowArg = "-window-mode borderless"

# 同步方案：-Sync new → 两端都传 --sync new（--sync old|new，默认不传=old）
$syncArg = ""
if ($Sync) { $syncArg = "--sync $Sync" }

# 网络延迟模拟：--lag <ms>（基础单向延迟）+ --lagjitter <ms>（波动 ±）。Lag=0 时不传。
$lagArg = ""
if ($Lag -gt 0) { $lagArg = "--lag $Lag --lagjitter $LagJitter" }
# Steam P2P 网络环境限制模拟（默认开启）：--netcap <KB/s> 带宽 / --netpacket <B> 单包 / --netloss <%> 丢包。0 时不传。
$netArg = ""
if ($NetCap -gt 0) { $netArg = "$netArg --netcap $NetCap" }
if ($NetPacket -gt 0) { $netArg = "$netArg --netpacket $NetPacket" }
if ($NetLoss -gt 0) { $netArg = "$netArg --netloss $NetLoss" }
$selfTestArg = ""
if ($SelfTest) { $selfTestArg = "--coop-selftest=$SelfTest" }

function Start-Game {
    param([string]$ExePath, [string]$Arg)
    $fullArg = "$Arg $syncArg $lagArg $netArg $WindowArg $selfTestArg"
    Write-Host "Launching: $ExePath $fullArg" -ForegroundColor Cyan
    Start-Process -FilePath $ExePath -ArgumentList $fullArg -WorkingDirectory (Split-Path $ExePath)
}

function Invoke-DualVerify {
    param([bool]$HostStarted, [bool]$ClientStarted)
    $verifyScript = Join-Path $PSScriptRoot "verify-dualtest.ps1"
    $verifyWait = $VerifyTimeoutSec
    if ($SelfTest -and $verifyWait -le 120) { $verifyWait = 240 }
    # reenter runs the mission prelude twice (mission -> menu -> mission) and needs a longer window.
    if ($SelfTest -eq "reenter" -and $verifyWait -le 240) { $verifyWait = 420 }
    $argv = @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", $verifyScript,
        "-HostGame", $HostGame, "-TimeoutSec", "$verifyWait", "-BaselineFile", $verifyBaseline)
    if ($ClientGame) { $argv += @("-ClientGame", $ClientGame) }
    if ($HostStarted) { $argv += "-HostLaunched" }
    if ($ClientStarted) { $argv += "-ClientLaunched" }
    if (($Lag -gt 0) -or ($LagJitter -gt 0) -or ($NetCap -gt 0) -or ($NetPacket -gt 0) -or ($NetLoss -gt 0)) { $argv += "-ExpectNetSim" }
    if ($SelfTest) { $argv += @("-ExpectSelfTest", "-SelfTestScenario", $SelfTest) }
    & powershell.exe @argv
    $code = $LASTEXITCODE
    if ($verifyBaseline -and (Test-Path -LiteralPath $verifyBaseline)) {
        Remove-Item -LiteralPath $verifyBaseline -Force -ErrorAction SilentlyContinue
    }
    exit $code
}

# Wait until a TCP port accepts connections (host ready), up to 60s.
function Wait-PortOpen {
    param([int]$WaitPort, [string]$Addr = "127.0.0.1")
    $deadline = (Get-Date).AddSeconds(60)
    while ((Get-Date) -lt $deadline) {
        $c = New-Object System.Net.Sockets.TcpClient
        try { $c.Connect($Addr, $WaitPort); $c.Close(); return $true }
        catch { $c.Close(); Start-Sleep -Milliseconds 500 }
    }
    Write-Host "Timed out waiting for $Addr`:$WaitPort" -ForegroundColor Yellow
    return $false
}

if ($Local) {
    # ---- Local TCP loopback mode (NO Steam) ----
    Write-Host "== LOCAL mode (no Steam), port $Port ==" -ForegroundColor Magenta
    if (-not $ClientOnly) {
        Start-Game $hostExe "--local host --localport $Port"
    }
    if (-not $HostOnly) {
        if (-not $ClientGame) {
            Write-Host "No client game path (-ClientGame). Local mode needs a second install to launch the client." -ForegroundColor Yellow
            exit 1
        }
        $clientExe = Join-Path $ClientGame $Exe
        if (-not (Test-Path $clientExe)) { Write-Host "Client game exe not found: $clientExe" -ForegroundColor Yellow; exit 1 }
        # Wait until host port is open (client retries internally too)
        Write-Host "Waiting for host port $Port to open..." -ForegroundColor Yellow
        $null = Wait-PortOpen $Port
        Start-Game $clientExe "--local join --localport $Port"
    }
    Write-Host ""
    Write-Host "Local dual-instance launched (host + client on this machine, no Steam)." -ForegroundColor Green
    Write-Host "Both game processes can share one Steam session now -- they bypass Steam for P2P." -ForegroundColor Green
    if ($Verify) { Invoke-DualVerify (-not $ClientOnly) (-not $HostOnly) }
    exit 0
}

if ($Lan) {
    # ---- LAN mode (TCP, 0.0.0.0 bind on host; no Steam lobby) ----
    # Same command line the in-game LAN tab uses: --lan host / --lan join --lanip <ip>.
    # Default LanIp=127.0.0.1 -> loopback through the 0.0.0.0 listener (single-machine test).
    Write-Host "== LAN mode (TCP), port $Port, join target $LanIp ==" -ForegroundColor Magenta
    if (-not $ClientOnly) {
        Start-Game $hostExe "--lan host --localport $Port"
    }
    if (-not $HostOnly) {
        if (-not $ClientGame) {
            Write-Host "No client game path (-ClientGame). LAN mode needs a second install to launch the client." -ForegroundColor Yellow
            exit 1
        }
        $clientExe = Join-Path $ClientGame $Exe
        if (-not (Test-Path $clientExe)) { Write-Host "Client game exe not found: $clientExe" -ForegroundColor Yellow; exit 1 }
        Write-Host "Waiting for host port $Port to open..." -ForegroundColor Yellow
        $null = Wait-PortOpen $Port
        Start-Game $clientExe "--lan join --lanip $LanIp --localport $Port"
    }
    Write-Host ""
    Write-Host "LAN dual-instance launched (host binds 0.0.0.0:$Port, client connects to ${LanIp}:$Port)." -ForegroundColor Green
    Write-Host "Windows Firewall may prompt on first run -- allow it (private networks)." -ForegroundColor Yellow
    if ($Verify) { Invoke-DualVerify (-not $ClientOnly) (-not $HostOnly) }
    exit 0
}

# ---- Steam mode (two Steam sessions) ----
Write-Host "== Steam mode (needs two Steam sessions/accounts) ==" -ForegroundColor Cyan

if (-not $ClientOnly) {
    Write-Host "== Host: auto-create lobby ==" -ForegroundColor Green
    Start-Game $hostExe "--autohost --autolobby `"$LobbyFile`""

    if (-not $HostOnly) {
        Write-Host "Waiting for host lobby file: $LobbyFile" -ForegroundColor Yellow
        $deadline = (Get-Date).AddSeconds(45)
        while (-not (Test-Path $LobbyFile) -and (Get-Date) -lt $deadline) {
            Start-Sleep -Milliseconds 500
        }
        if (-not (Test-Path $LobbyFile)) {
            Write-Host "Timed out waiting for host lobby (is Steam logged in?)" -ForegroundColor Red
            exit 1
        }
        Write-Host "Host lobby ready: $(Get-Content $LobbyFile)" -ForegroundColor Green
    }
}

if (-not $HostOnly) {
    if (-not $ClientGame) {
        Write-Host "No client game path (-ClientGame). Auto-joining from THIS install is not possible with same Steam session." -ForegroundColor Yellow
        Write-Host "If you have a second install, pass -ClientGame <path>." -ForegroundColor Yellow
    }
    elseif (-not (Test-Path (Join-Path $ClientGame $Exe))) {
        Write-Host "Client game exe not found: $(Join-Path $ClientGame $Exe)" -ForegroundColor Yellow
    }
    else {
        Write-Host "== Client: auto-join host ==" -ForegroundColor Green
        Start-Game (Join-Path $ClientGame $Exe) "--autojoin --autolobby `"$LobbyFile`""
    }
}

Write-Host ""
Write-Host "Launched. NOTE: each game process needs its OWN Steam session (different account)." -ForegroundColor Magenta
Write-Host "If both games try to use one Steam client, the second SteamAPI_Init will fail." -ForegroundColor Magenta
if ($Verify) { Invoke-DualVerify (-not $ClientOnly) (-not $HostOnly) }
