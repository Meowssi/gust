<#
.SYNOPSIS
Judges a pipe-check CSV from the CPU load test (plan Task 14 Step 5) against the default curve.

.DESCRIPTION
C(t) = default curve (50 C -> 50 %, 80 C -> 100 %, linear, rounded up, flat outside) of max(cpuC, gpuC) in the
row at time t (100 when both are empty). For every start row t at least 6 s before the last row, and every
port whose noFan is not true:
  Decision: target in the first row at or after t + 4 s is >= C(t).
  Fan:      reported in the first row at or after t + 6 s is >= C(t) - 2.
Spinning: in any row where target has been 100 for 6 s, rpm >= 90% of that port's highest rpm in the run.
An empty cell is a failure ("controller missing"). Prints PASS and the largest lag in seconds, or one
"FAIL <elapsedMs> <column> <reason>" line per failure.

.EXAMPLE
.\tools\judge-load-test.ps1 -CsvPath docs\load-test.csv
#>
[CmdletBinding()]
param([Parameter(Mandatory)] [string] $CsvPath)

$ErrorActionPreference = 'Stop'
$inv = [System.Globalization.CultureInfo]::InvariantCulture

function Get-Curve([double] $t) {
    if ($t -le 50) { $s = 50 } elseif ($t -ge 80) { $s = 100 } else { $s = 50 + ($t - 50) * 50 / 30 }
    [math]::Min(100, [math]::Max(30, [int][math]::Ceiling($s - 1e-9)))
}
function Get-Num([string] $v) {
    if ([string]::IsNullOrWhiteSpace($v)) { return $null }
    [double]::Parse($v, $inv)
}

$rows = @(Import-Csv -Path $CsvPath)
if ($rows.Count -eq 0) { Write-Output 'FAIL 0 file no rows'; exit 1 }
$ports = @($rows[0].PSObject.Properties.Name | Where-Object { $_ -like '*|target' } | ForEach-Object { $_.Substring(0, $_.Length - '|target'.Length) })
$times = @($rows | ForEach-Object { [double]::Parse($_.elapsedMs, $inv) })
$last = $times[-1]

$c = foreach ($r in $rows) {
    $temps = @((Get-Num $r.cpuC), (Get-Num $r.gpuC) | Where-Object { $null -ne $_ })
    if ($temps.Count -eq 0) { 100 } else { Get-Curve (($temps | Measure-Object -Maximum).Maximum) }
}

function First-At([double] $at) { for ($j = 0; $j -lt $times.Count; $j++) { if ($times[$j] -ge $at) { return $j } }; return -1 }

$fails = New-Object System.Collections.Generic.List[string]
$maxLag = 0.0
foreach ($p in $ports) {
    $maxRpm = ($rows | ForEach-Object { Get-Num $_."$p|rpm" } | Where-Object { $null -ne $_ } | Measure-Object -Maximum).Maximum
    if ($null -eq $maxRpm) { $maxRpm = 0 }
    $since = $null
    for ($i = 0; $i -lt $rows.Count; $i++) {
        $r = $rows[$i]; $t = $times[$i]
        $noFan = "$($r."$p|noFan")" -eq 'True'
        # Spinning
        $tg = Get-Num $r."$p|target"
        if ($tg -eq 100) { if ($null -eq $since) { $since = $t } } else { $since = $null }
        if (-not $noFan -and $null -ne $since -and ($t - $since) -ge 6000) {
            $rpm = Get-Num $r."$p|rpm"
            if ($null -eq $rpm) { $fails.Add("FAIL $t $p|rpm controller missing") }
            elseif ($rpm -lt 0.9 * $maxRpm) { $fails.Add("FAIL $t $p|rpm $rpm below 90% of $maxRpm at target 100 for 6 s") }
        }
        if ($noFan -or $t -gt $last - 6000) { continue }
        $need = $c[$i]
        # Decision
        $j = First-At ($t + 4000)
        $v = Get-Num $rows[$j]."$p|target"
        if ($null -eq $v) { $fails.Add("FAIL $t $p|target controller missing") }
        elseif ($v -lt $need) { $fails.Add("FAIL $t $p|target $v at $($times[$j]) ms, needed $need") }
        # Fan
        $k = First-At ($t + 6000)
        $v = Get-Num $rows[$k]."$p|reported"
        if ($null -eq $v) { $fails.Add("FAIL $t $p|reported controller missing") }
        elseif ($v -lt $need - 2) { $fails.Add("FAIL $t $p|reported $v at $($times[$k]) ms, needed $($need - 2)") }
        # Lag: first row at or after t whose target reaches C(t)
        for ($m = $i; $m -lt $rows.Count; $m++) {
            $tv = Get-Num $rows[$m]."$p|target"
            if ($null -ne $tv -and $tv -ge $need) { $maxLag = [math]::Max($maxLag, ($times[$m] - $t) / 1000); break }
        }
    }
}

if ($fails.Count -eq 0) { Write-Output ("PASS largest lag {0:0.0} s" -f $maxLag); exit 0 }
$fails | Select-Object -First 50 | ForEach-Object { Write-Output $_ }
if ($fails.Count -gt 50) { Write-Output "... $($fails.Count - 50) more" }
exit 1
