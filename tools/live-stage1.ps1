<#
Live admin checks, stage 1 (plan Task 10 Step 2, Task 11 Step 3, Task 12 Step 2).
Run in an elevated Windows PowerShell. Writes everything to the transcript at -OutPath.
Stops at the first failed check. Never writes a fan speed below 60%.
#>
param([Parameter(Mandatory)] [string] $OutPath)

$ErrorActionPreference = 'Stop'
$wt = Split-Path -Parent $PSScriptRoot
Set-Location $wt
Start-Transcript -Path $OutPath -Force | Out-Null
$probe = "$wt\tools\Gust.Probe\bin\Release\net10.0-windows\Gust.Probe.exe"
$buildExe = "$wt\src\Gust\bin\Release\net10.0-windows\win-x64\Gust.exe"
$logDir = 'C:\ProgramData\Gust\logs'

function Step([string] $name) { Write-Host ""; Write-Host "===== $name ====="; }
function Fail([string] $why) { Write-Host "STAGE1 FAIL: $why"; Stop-Transcript | Out-Null; exit 1 }
function Run-Exe([string] $exe, [string[]] $argList, [int] $timeoutSec = 300) {
    $p = Start-Process -FilePath $exe -ArgumentList $argList -PassThru
    if (-not $p.WaitForExit($timeoutSec * 1000)) { Fail "$exe $argList did not exit in $timeoutSec s" }
    Write-Host "exit code: $($p.ExitCode)"
    return $p.ExitCode
}
function Show-LogTail([int] $n = 40) {
    $f = Get-ChildItem $logDir -File -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if ($f) { Write-Host "--- $($f.FullName) (last $n lines)"; Get-Content $f.FullName -Tail $n } else { Write-Host "--- no log file in $logDir" }
}

try {
    $isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    if (-not $isAdmin) { Fail 'not elevated' }
    if (Get-Process TTRGBPlus,TTRGBPLUSGUI_V3,'Thermaltake Tool' -ErrorAction SilentlyContinue) { Fail 'Thermaltake software is running' }

    Step 'Task 10 Step 2: PawnIO and temperatures'
    winget install --id namazso.PawnIO --exact --accept-package-agreements --accept-source-agreements
    Write-Host "winget exit: $LASTEXITCODE"
    Get-Service | Where-Object { $_.Name -like '*pawn*' } | Format-Table Name, Status, DisplayName -AutoSize | Out-String | Write-Host
    Get-CimInstance Win32_SystemDriver | Where-Object { $_.Name -like '*pawn*' } | Format-Table Name, State, PathName -AutoSize | Out-String | Write-Host
    $sw = [Diagnostics.Stopwatch]::StartNew()
    & $probe temps
    Write-Host "temps took $($sw.ElapsedMilliseconds) ms"

    Step 'Task 11 Step 3: console run'
    if (Get-Service Gust -ErrorAction SilentlyContinue) { Fail 'Gust service already installed; console run skipped' }
    $console = Start-Process -FilePath $buildExe -ArgumentList '--console' -PassThru
    Start-Sleep -Seconds 6
    if ($console.HasExited) { Fail "console run exited early with $($console.ExitCode)" }
    icacls C:\ProgramData\Gust
    Show-LogTail 30
    Write-Host '--- pipe-check default run (Auto 20 s, Manual 60 for 10 s, then 100)'
    & "$wt\tools\pipe-check.ps1"
    Show-LogTail 30
    Write-Host '--- console-stop'
    $code = Run-Exe $buildExe @('--console-stop') 30
    if ($code -ne 0) { Fail "console-stop exit $code" }
    if (-not $console.WaitForExit(5000)) { Fail 'console run still alive 5 s after console-stop' }
    Show-LogTail 10
    & $probe read 2260 | Select-String 'port \d'
    & $probe read 2261 | Select-String 'port \d'
    & $probe read 2137 | Select-String 'port \d'

    Step 'Task 12 Step 2: install'
    $code = Run-Exe "$wt\publish\Gust.exe" @('--install') 600
    if ($code -ne 0) { Fail "install exit $code" }
    Start-Sleep -Seconds 5
    sc.exe qc Gust
    sc.exe qfailure Gust
    sc.exe qfailureflag Gust
    schtasks /Query /TN "TT RGB PLUS" /FO LIST
    sc.exe query Gust
    icacls C:\ProgramData\Gust
    icacls C:\ProgramData\Gust\logs
    $today = Get-ChildItem $logDir -File | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    icacls $today.FullName
    Get-Content C:\ProgramData\Gust\install-state.json
    Show-LogTail 40
    Write-Host ''
    Write-Host 'STAGE1 DONE'
}
catch { Write-Host "STAGE1 ERROR: $($_ | Out-String)"; exit 1 }
finally { try { Stop-Transcript | Out-Null } catch {} }
