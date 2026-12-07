<#
Live check for v2 piece 3, the graphics card fans. Run it in an elevated Windows PowerShell, and only the owner runs it.

The script never sets a fan speed itself. Gust does the writes, after the owner hands "GPU Fan 1" over in the window.

Steps:
  1. Update Gust to the build in publish\.
  2. Wait for the service.
  3. The owner hands over "GPU Fan 1" in the window (Graphics card fans panel).
  4. Kill the service process.
  5. Wait for Windows to restart it.
  6. Print the log lines since the kill: start, card found, GPU Fan 1 at 100% first.

Everything is written to -OutPath.
#>
param([Parameter(Mandatory)] [string] $OutPath)

$ErrorActionPreference = 'Stop'
$wt = Split-Path -Parent $PSScriptRoot
Start-Transcript -Path $OutPath -Force | Out-Null
$logDir = 'C:\ProgramData\Gust\logs'
$script:failed = @()

function Step([string] $name) { Write-Host ''; Write-Host "===== $name ($(Get-Date -Format HH:mm:ss)) =====" }
function Check([bool] $ok, [string] $what) {
    if ($ok) { Write-Host "CHECK PASS: $what" } else { Write-Host "CHECK FAIL: $what"; $script:failed += $what }
}
function Service-Pid { [int](Get-CimInstance Win32_Service -Filter "Name='Gust'").ProcessId }
function Log-File { (Get-ChildItem $logDir -Filter 'gust-*.log' | Sort-Object LastWriteTime -Descending | Select-Object -First 1).FullName }
function Log-Lines { @(Get-Content (Log-File)) }
# Waits for a running service whose process is not -NotPid: right after a kill, Windows still reports the dead process for a moment.
function Wait-Service([int] $seconds, [int] $NotPid = 0) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        $s = Get-CimInstance Win32_Service -Filter "Name='Gust'"
        if ($s -and $s.State -eq 'Running' -and $s.ProcessId -gt 0 -and $s.ProcessId -ne $NotPid) { return [int]$s.ProcessId }
        Start-Sleep -Milliseconds 500
    }
    return 0
}

try {
    if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'not elevated' }
    if (Get-Process TTRGBPlus,TTRGBPLUSGUI_V3,'Thermaltake Tool' -ErrorAction SilentlyContinue) { throw 'Thermaltake software is running' }

    Step 'Update to the new build'
    $p = Start-Process "$wt\publish\Gust.exe" -ArgumentList '--install' -PassThru -Wait
    Check ($p.ExitCode -eq 0) "installer exit code 0 (got $($p.ExitCode))"
    $pid1 = Wait-Service 60
    Check ($pid1 -gt 0) 'service running after update'
    Start-Sleep -Seconds 15
    Write-Host '--- last 40 log lines ---'
    Log-Lines | Select-Object -Last 40 | ForEach-Object { Write-Host $_ }
    Check ([bool](Log-Lines | Select-String -SimpleMatch 'gpu-nvidia' -Quiet)) 'graphics card (gpu-nvidia) found in the log'

    Step 'Hand over GPU Fan 1'
    Read-Host 'In the Gust window, under Graphics card fans, switch "GPU Fan 1" to "Gust controls it", then press Enter'
    Start-Sleep -Seconds 5
    # Only this card fan's line counts: today's log may already hold the pump's hand-over from the piece 2 check.
    Check ([bool](Log-Lines | Where-Object { $_ -match 'Fan gpu\|\S+ handed over to Gust' })) 'GPU fan hand-over logged'

    Step 'Kill the service while GPU Fan 1 is handed over'
    $before = (Log-Lines).Count
    $pid1 = Service-Pid
    Stop-Process -Id $pid1 -Force
    Write-Host "killed service process $pid1"
    $pid2 = Wait-Service 30 -NotPid $pid1
    Check ($pid2 -gt 0 -and $pid2 -ne $pid1) 'Windows restarted the service within 30 s'
    Start-Sleep -Seconds 20
    $after = @(Log-Lines | Select-Object -Skip $before)
    Write-Host '--- log lines since the kill ---'
    $after | ForEach-Object { Write-Host $_ }
    Check ([bool]($after | Select-String -SimpleMatch 'Started' -Quiet)) 'service start logged'
    Check ([bool]($after | Select-String -SimpleMatch 'gpu-nvidia' -Quiet)) 'card found again after the restart'
    # The engine's own lines (GustEngine): either the start lists the card ("Started: ... (..., /gpu-nvidia/0); all fans 100% until
    # temperatures are read") and every start write is acknowledged ("Start: N of N writes at 100% acknowledged"), or the card turned
    # up after the start and its handed-over fan got 100% first ("Controller /gpu-nvidia/0 found with fans Gust controls: N of N
    # writes at 100% acknowledged").
    $startHasCard = [bool]($after | Where-Object { $_ -match 'Started: .*gpu-nvidia.*all fans 100%' })
    $startAllAcked = [bool]($after | Where-Object { $_ -match 'Start: ([1-9]\d*) of \1\b writes at 100% acknowledged' })
    $foundAt100 = [bool]($after | Where-Object { $_ -match 'Controller \S*gpu-nvidia\S* found with fans Gust controls: ([1-9]\d*) of \1\b writes at 100% acknowledged' })
    Check (($startHasCard -and $startAllAcked) -or $foundAt100) 'GPU Fan 1 written 100% first after the restart (start or card-found line)'

    Step 'Still to do by hand'
    Write-Host '- Window: GPU Fan 1 shows "Gust controls it"; its rpm follows the Graphics card group (40% at or below 50 C).'
    Write-Host '- Window: GPU Fan 2 stays "Left alone" and keeps the card''s own speed (about 1100 rpm at idle) the whole time,'
    Write-Host '  including after GPU Fan 1 is given back. If GPU Fan 2 jumps with GPU Fan 1, stop and tell Claude.'
    Write-Host '- Switch GPU Fan 1 back to "Left alone": the warning shows; after Yes the log says it is given back to its own control, and the fan drops to the card''s own speed (about 30%).'
    Write-Host '- If it stays loud after the give-back, restart the PC (known limit after a Gust restart).'
}
catch {
    Write-Host "STOPPED: $($_.Exception.Message)"
    $script:failed += "stopped: $($_.Exception.Message)"
}
finally {
    Write-Host ''
    if ($script:failed.Count -eq 0) { Write-Host 'ALL CHECKS PASSED' } else { Write-Host "FAILED: $($script:failed -join '; ')" }
    Stop-Transcript | Out-Null
}
