# Open Nest Co-op - run every in-game selftest scenario (local dual-instance) and summarize.
# Usage:
#   .\scripts\selftest-all.ps1                      # all scenarios (mission .. reenter)
#   .\scripts\selftest-all.ps1 -Scenarios mission,token
#   .\scripts\selftest-all.ps1 -Deploy              # build + deploy both sides first (games must be closed)
#   .\scripts\selftest-all.ps1 -NoVerify            # launch only (no log assertions)
# Each scenario launches both game copies through scripts\dualtest.ps1 -Local -SelfTest <name> -Verify,
# waits for verify-dualtest.ps1 to print VERIFY PASS/FAIL, closes both game processes, then runs the next.
# Exit code: 0 if every scenario passed, 1 otherwise.
# NOTE: Keep this file PURE ASCII (PowerShell 5.1 compatibility).
param(
    [string[]]$Scenarios = @("mission", "counterbattery", "elevation", "token", "teleprinter", "shell", "authority", "snapshot", "reenter"),
    [switch]$Deploy,
    [switch]$NoVerify
)

$ErrorActionPreference = "Stop"
$envFile = Join-Path $PSScriptRoot "env.ps1"
if (Test-Path $envFile) { . $envFile }

function Stop-Games {
    $procs = Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -match 'Iron Nest' }
    foreach ($p in $procs) {
        try { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue } catch { }
    }
    if ($procs) { Start-Sleep -Seconds 3 }
}

if ($Deploy) {
    Stop-Games
    Write-Host "== Deploying both sides ==" -ForegroundColor Cyan
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot "deploy.ps1")
    if ($LASTEXITCODE -ne 0) {
        Write-Host "Deploy failed (exit $LASTEXITCODE)" -ForegroundColor Red
        exit 1
    }
}

$results = @()
foreach ($s in $Scenarios) {
    Stop-Games
    Write-Host ""
    Write-Host ("==== selftest scenario: {0} ====" -f $s) -ForegroundColor Magenta
    $argv = @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", (Join-Path $PSScriptRoot "dualtest.ps1"), "-Local", "-SelfTest", $s)
    if (-not $NoVerify) { $argv += "-Verify" }
    & powershell.exe @argv
    $code = $LASTEXITCODE
    $results += [pscustomobject]@{ Scenario = $s; ExitCode = $code; Passed = ($code -eq 0) }
    Write-Host ("---- {0}: {1} (exit {2}) ----" -f $s, $(if ($code -eq 0) { "PASS" } else { "FAIL" }), $code) -ForegroundColor $(if ($code -eq 0) { "Green" } else { "Red" })
}

Stop-Games

Write-Host ""
Write-Host "==== selftest summary ====" -ForegroundColor Cyan
$failed = 0
foreach ($r in $results) {
    Write-Host ("  {0,-16} {1}" -f $r.Scenario, $(if ($r.Passed) { "PASS" } else { "FAIL" })) -ForegroundColor $(if ($r.Passed) { "Green" } else { "Red" })
    if (-not $r.Passed) { $failed++ }
}
if ($failed -gt 0) {
    Write-Host ("{0} scenario(s) failed" -f $failed) -ForegroundColor Red
    exit 1
}
Write-Host "all scenarios passed" -ForegroundColor Green
exit 0
