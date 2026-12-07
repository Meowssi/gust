<#
Live admin checks, stage 2 (plan Task 14 Steps 1, 4, 5, 6, plus the update with the Quad save and USB restart
changes). Run in an elevated Windows PowerShell; about 25 minutes. Writes everything to -OutPath, and the load
test CSV to docs\load-test.csv. Never sets a speed below 60%. Ends with every fan at 100% (Manual).
The sleep test, the Thermaltake test and the tray window checks need the owner and are not run here.
#>
param([Parameter(Mandatory)] [string] $OutPath)

$ErrorActionPreference = 'Stop'
$wt = Split-Path -Parent $PSScriptRoot
Set-Location $wt
Start-Transcript -Path $OutPath -Force | Out-Null
$probe = "$wt\tools\Gust.Probe\bin\Release\net10.0-windows\Gust.Probe.exe"
$logDir = 'C:\ProgramData\Gust\logs'
$utf8 = New-Object System.Text.UTF8Encoding($false)
$script:failed = @()

function Step([string] $name) { Write-Host ''; Write-Host "===== $name ($(Get-Date -Format HH:mm:ss)) =====" }
function Check([bool] $ok, [string] $what) {
    if ($ok) { Write-Host "CHECK PASS: $what" } else { Write-Host "CHECK FAIL: $what"; $script:failed += $what }
}
function Send-Pipe([string[]] $lines) {
    $pipe = New-Object System.IO.Pipes.NamedPipeClientStream('.', 'Gust', [System.IO.Pipes.PipeDirection]::InOut)
    $pipe.Connect(10000)
    $w = New-Object System.IO.StreamWriter($pipe, $utf8); $w.NewLine = "`n"; $w.AutoFlush = $true
    $w.WriteLine('{"type":"hello","v":1}')
    foreach ($l in $lines) { $w.WriteLine($l); Write-Host "> $l" }
    Start-Sleep -Milliseconds 500
    $w.WriteLine('{"type":"goodbye","v":1}')
    Start-Sleep -Milliseconds 200
    $pipe.Dispose()
}
# One state snapshot: a short pipe-check watch; returns the last CSV row.
function Get-State([int] $seconds = 3) {
    $csv = Join-Path $env:TEMP "gust-state-$([guid]::NewGuid().ToString('N')).csv"
    try { & "$wt\tools\pipe-check.ps1" -WatchSeconds $seconds -CsvPath $csv *> $null } catch { Write-Host "state read failed: $($_.Exception.Message)" }
    $row = if (Test-Path $csv) { Import-Csv $csv | Select-Object -Last 1 } else { $null }
    Remove-Item $csv -ErrorAction SilentlyContinue
    $row
}
function Get-Reported($row) {
    if ($null -eq $row) { return @() }
    @($row.PSObject.Properties | Where-Object { $_.Name -like '*|reported' } | ForEach-Object { $_.Value })
}
function Show-Reported($row, [string] $label) {
    $r = Get-Reported $row
    Write-Host "$label reported: $($r -join ',') cpuC=$($row.cpuC) gpuC=$($row.gpuC)"
}
function Service-Pid { [int](Get-CimInstance Win32_Service -Filter "Name='Gust'").ProcessId }
function LogLines { (Get-Content (Get-ChildItem $logDir -Filter 'gust-*.log' | Sort-Object LastWriteTime -Descending | Select-Object -First 1).FullName) }
function InstallLogLines { (Get-Content (Get-ChildItem $logDir -Filter 'install-*.log' | Sort-Object LastWriteTime -Descending | Select-Object -First 1).FullName) }

try {
    if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'not elevated' }
    if (Get-Process TTRGBPlus,TTRGBPLUSGUI_V3,'Thermaltake Tool' -ErrorAction SilentlyContinue) { throw 'Thermaltake software is running' }

    # ---------------------------------------------------------------- update
    Step 'Update to the new build'
    $before = (InstallLogLines).Count
    $p = Start-Process "$wt\publish\Gust.exe" -ArgumentList '--install' -PassThru
    Check ($p.WaitForExit(180000) -and $p.ExitCode -eq 0) "update exit code 0 (got $($p.ExitCode))"
    $run = InstallLogLines | Select-Object -Skip $before
    $run | Where-Object { $_ -match 'Controller|NOT saved|finished' } | ForEach-Object { Write-Host $_ }
    Check (@($run | Where-Object { $_ -match 'no save sent' }).Count -eq 2) 'both Riing Quads skipped (no save sent)'
    Check (@($run | Where-Object { $_ -match 'NOT saved' }).Count -eq 0) 'no NOT saved line'
    Start-Sleep -Seconds 10
    $s = Get-State; Show-Reported $s 'after update'
    Check ((Get-Reported $s).Count -eq 15 -and -not ((Get-Reported $s) | Where-Object { $_ -eq '' })) 'all 15 ports answering after the update'

    # ---------------------------------------------------------------- kill test
    Step 'Task 14 Step 1: kill test'
    Send-Pipe @('{"type":"setMode","v":1,"mode":"Manual"}', '{"type":"setAllManual","v":1,"percent":60}')
    Start-Sleep -Seconds 6
    $s = Get-State; Show-Reported $s 'before kill'
    $old = Service-Pid
    Write-Host "killing service process $old"
    $killedAt = Get-Date
    Stop-Process -Id $old -Force
    Wait-Process -Id $old -Timeout 10 -ErrorAction SilentlyContinue
    $deadline = (Get-Date).AddSeconds(15)
    while ((Get-Date) -lt $deadline -and ((Service-Pid) -in @(0, $old))) { Start-Sleep -Milliseconds 200 }
    Write-Host "new service process after $([math]::Round(((Get-Date) - $killedAt).TotalSeconds, 1)) s"
    # Watch the restarted service (pipe-check waits up to 5 s for its pipe).
    $csv = Join-Path $env:TEMP "gust-kill-$([guid]::NewGuid().ToString('N')).csv"
    try { & "$wt\tools\pipe-check.ps1" -WatchSeconds 12 -CsvPath $csv *> $null } catch { Write-Host "watch failed: $($_.Exception.Message)" }
    $rows = if (Test-Path $csv) { @(Import-Csv $csv) } else { @() }
    $new = Service-Pid
    Write-Host "service process now: $new"
    $firstAll100 = $rows | Where-Object { $r = Get-Reported $_; $r.Count -eq 15 -and -not ($r | Where-Object { $_ -ne '100' }) } | Select-Object -First 1
    foreach ($r in $rows | Select-Object -First 8) { Show-Reported $r "after kill, row at $($r.elapsedMs) ms of the watch" }
    Check ($new -ne 0 -and $new -ne $old) 'service came back'
    Check ($null -ne $firstAll100) 'every port read 100% after the kill (restarted service starts at 100%)'
    Write-Host "seconds from kill to watch end: $([int]((Get-Date) - $killedAt).TotalSeconds)"
    LogLines | Select-Object -Last 12 | ForEach-Object { Write-Host $_ }
    Start-Sleep -Seconds 15
    $s = Get-State; Show-Reported $s 'after fresh temperatures'
    $rep = Get-Reported $s
    Check (-not ($rep | Where-Object { $_ -ne '60' })) 'back to Manual 60% once temperatures are fresh'

    # ---------------------------------------------------------------- resource test
    Step 'Task 14 Step 4: resource test (5 minutes, Rainbow)'
    Send-Pipe @('{"type":"setAllManual","v":1,"percent":100}')
    $lightJson = '{"type":"setLighting","v":1,"lighting":{"effect":"Rainbow","color":{"r":255,"g":255,"b":255},"brightnessPercent":100,"speed":2}}'
    try { Send-Pipe @($lightJson) } catch { Write-Host "lighting message not sent: $($_.Exception.Message)" }
    $tray = Get-Process Gust -ErrorAction SilentlyContinue | Where-Object { $_.SessionId -ne 0 } | Select-Object -First 1
    $svc = Get-Process -Id (Service-Pid)
    $ids = @($svc.Id) + @($tray | ForEach-Object Id)
    $a = Get-Process -Id $ids | Select-Object Id, CPU, WorkingSet64
    $a | Format-Table | Out-String | Write-Host
    Start-Sleep -Seconds 300
    $b = Get-Process -Id $ids | Select-Object Id, CPU, WorkingSet64
    $b | Format-Table | Out-String | Write-Host
    $dCpu = ($b | Measure-Object CPU -Sum).Sum - ($a | Measure-Object CPU -Sum).Sum
    $pct = $dCpu / (300 * [Environment]::ProcessorCount) * 100
    $ws = ($b | Measure-Object WorkingSet64 -Sum).Sum / 1MB
    Write-Host ("CPU {0:0.000}% of the machine, working set {1:0.0} MB (processes: {2})" -f $pct, $ws, ($ids -join ','))
    Check ($pct -lt 1) 'CPU under 1%'
    Check ($ws -lt 100) 'working set under 100 MB'
    LogLines | Select-Object -Last 5 | ForEach-Object { Write-Host $_ }

    # ---------------------------------------------------------------- load test
    Step 'Task 14 Step 5: CPU load test (10 minutes, Auto)'
    Send-Pipe @('{"type":"setMode","v":1,"mode":"Auto"}')
    $csvPath = "$wt\docs\load-test.csv"
    $watch = Start-Process powershell -PassThru -WindowStyle Minimized -WorkingDirectory $wt -ArgumentList '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "$wt\tools\pipe-check.ps1", '-WatchSeconds', '660', '-CsvPath', $csvPath
    Start-Sleep -Seconds 10
    $jobs = & "$wt\tools\load-cpu.ps1"
    Write-Host "load jobs: $($jobs -join ',')"
    $end = (Get-Date).AddMinutes(10); $hot = 0; $peak = 0
    while ((Get-Date) -lt $end) {
        Start-Sleep -Seconds 10
        $row = if (Test-Path $csvPath) { Get-Content $csvPath -Tail 1 | ConvertFrom-Csv -Header ((Get-Content $csvPath -TotalCount 1) -split ',') } else { $null }
        $cpu = if ($row -and $row.cpuC) { [double]$row.cpuC } else { 0 }
        $peak = [math]::Max($peak, $cpu)
        Write-Host ("{0:HH:mm:ss} cpu {1} C" -f (Get-Date), $cpu)
        if ($cpu -ge 98) { $hot++ } else { $hot = 0 }
        if ($hot -ge 2) { Write-Host 'CPU at 98 C or more for 20 s: load stopped early'; break }
    }
    Stop-Job -Id $jobs; Remove-Job -Id $jobs -Force
    Write-Host "peak CPU $peak C"
    $watch.WaitForExit()
    $judge = & "$wt\tools\judge-load-test.ps1" -CsvPath $csvPath
    $judge | ForEach-Object { Write-Host $_ }
    Check ($judge -match '^PASS') 'load test judge PASS'
    Send-Pipe @('{"type":"setMode","v":1,"mode":"Manual"}', '{"type":"setAllManual","v":1,"percent":100}')

    # ---------------------------------------------------------------- uninstall and reinstall
    Step 'Task 14 Step 6: uninstall and reinstall'
    $p = Start-Process 'C:\Program Files\Gust\Gust.exe' -ArgumentList '--uninstall' -PassThru
    Check ($p.WaitForExit(120000) -and $p.ExitCode -eq 0) "uninstall exit code 0 (got $($p.ExitCode))"
    Start-Sleep -Seconds 10
    $q = sc.exe query Gust 2>&1 | Out-String; Write-Host $q
    Check ($q -match '1060|does not exist') 'service gone'
    $runVal = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name Gust -ErrorAction SilentlyContinue
    Write-Host "Run value (the signed-in user, from this shell's HKCU): $($runVal.Gust)"
    $t = schtasks /Query /TN "TT RGB PLUS" /FO LIST | Out-String; Write-Host $t
    Check ($t -match 'Ready') 'Thermaltake task back to Ready'
    Check (-not (Test-Path 'C:\Program Files\Gust')) 'Program Files\Gust removed'
    foreach ($id in '2260', '2261', '2137') {
        $r = & $probe read $id | Select-String 'port \d'
        $r | ForEach-Object { Write-Host "$id $_" }
        Check (@($r | Where-Object { $_ -notmatch ': 100%' }).Count -eq 0) "0x$id every port 100% after uninstall"
    }
    $before = (InstallLogLines).Count
    $p = Start-Process "$wt\publish\Gust.exe" -ArgumentList '--install' -PassThru
    Check ($p.WaitForExit(300000) -and $p.ExitCode -eq 0) "reinstall exit code 0 (got $($p.ExitCode))"
    $run = InstallLogLines | Select-Object -Skip $before
    $run | Where-Object { $_ -match 'Controller|NOT saved|finished' } | ForEach-Object { Write-Host $_ }
    Check (@($run | Where-Object { $_ -match 'already saved' }).Count -eq 1) 'Trio not saved a second time'
    Check (@($run | Where-Object { $_ -match 'NOT saved' }).Count -eq 0) 'no NOT saved line'
    $q = sc.exe query Gust | Out-String
    Check ($q -match 'RUNNING') 'service RUNNING after reinstall'
    Start-Sleep -Seconds 10
    Send-Pipe @('{"type":"setMode","v":1,"mode":"Manual"}', '{"type":"setAllManual","v":1,"percent":100}')
    Start-Sleep -Seconds 5
    $s = Get-State; Show-Reported $s 'final'
    Check (-not ((Get-Reported $s) | Where-Object { $_ -ne '100' })) 'final: every port 100%'
}
catch { Write-Host "STAGE2 ERROR: $($_ | Out-String)"; $script:failed += 'script error' }
finally {
    try { Send-Pipe @('{"type":"setMode","v":1,"mode":"Manual"}', '{"type":"setAllManual","v":1,"percent":100}') } catch {}
    Write-Host ''
    if ($script:failed.Count -eq 0) { Write-Host 'STAGE2 DONE: all checks passed' }
    else { Write-Host "STAGE2 DONE: $($script:failed.Count) check(s) failed: $($script:failed -join '; ')" }
    try { Stop-Transcript | Out-Null } catch {}
}
