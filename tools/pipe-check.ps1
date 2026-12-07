<#
.SYNOPSIS
Talks to the Gust service over \\.\pipe\Gust on one connection, kept open (Windows PowerShell 5.1 or later).

.DESCRIPTION
Default run: sends hello and setMode Auto, prints heartbeats and states for 20 s, sends setMode Manual and
setAllManual 60, prints for 10 s, sends setAllManual 100, then goodbye.
(setAllManual changes only the manual speed, so the run switches to Manual first or 60 would not apply.)

With -WatchSeconds <n> -CsvPath <file>: sends hello, then for n seconds writes one CSV row per state
received, then goodbye. Columns are fixed by the first state: elapsedMs,cpuC,gpuC, then for every
controller port <key>|<port>|reported, <key>|<port>|target, <key>|<port>|rpm, <key>|<port>|noFan.
A later row whose controller is missing leaves its cells empty; columns never shift.

.EXAMPLE
.\tools\pipe-check.ps1

.EXAMPLE
.\tools\pipe-check.ps1 -WatchSeconds 60 -CsvPath .\fans.csv
#>
[CmdletBinding()]
param(
    [int] $WatchSeconds = 0,
    [string] $CsvPath
)

$ErrorActionPreference = 'Stop'
$inv = [System.Globalization.CultureInfo]::InvariantCulture
$utf8 = New-Object System.Text.UTF8Encoding($false)

if (($WatchSeconds -gt 0) -xor [bool]$CsvPath) {
    throw 'Give -WatchSeconds and -CsvPath together (WatchSeconds above 0), or neither.'
}

$pipe = New-Object System.IO.Pipes.NamedPipeClientStream('.', 'Gust', [System.IO.Pipes.PipeDirection]::InOut, [System.IO.Pipes.PipeOptions]::Asynchronous)
try {
    $pipe.Connect(5000)
} catch {
    $pipe.Dispose()
    [Console]::Error.WriteLine("Could not connect to \\.\pipe\Gust (is Gust running?): $($_.Exception.Message)")
    exit 1
}

$reader = New-Object System.IO.StreamReader($pipe, $utf8, $false, 4096, $true)
$writer = New-Object System.IO.StreamWriter($pipe, $utf8, 4096, $true)
$writer.NewLine = "`n"
$writer.AutoFlush = $true
$script:pending = $null
$script:saidHello = $false
$script:saidGoodbye = $false

function Send-Line([string] $json) {
    $writer.WriteLine($json)
    Write-Host "> $json"
}

# Calls $OnLine for every line received until the deadline. One read is kept pending across calls.
function Receive-Until([datetime] $deadline, [scriptblock] $OnLine) {
    while ([datetime]::UtcNow -lt $deadline) {
        if ($null -eq $script:pending) { $script:pending = $reader.ReadLineAsync() }
        $ms = [int][Math]::Max(0, ($deadline - [datetime]::UtcNow).TotalMilliseconds)
        if (-not $script:pending.Wait($ms)) { return }
        $line = $script:pending.Result
        $script:pending = $null
        if ($null -eq $line) { throw 'The service closed the pipe.' }
        & $OnLine $line
    }
}

function Format-Value($v) {
    if ($null -eq $v) { return '' }
    if ($v -is [bool]) { if ($v) { return 'true' } else { return 'false' } }
    if ($v -is [double] -or $v -is [decimal] -or $v -is [single]) { return $v.ToString('0.0', $inv) }
    return [Convert]::ToString($v, $inv)
}

function Format-Csv([string] $field) {
    if ($field -match '[",\r\n]') { return '"' + $field.Replace('"', '""') + '"' }
    return $field
}

$printLine = {
    param([string] $line)
    $m = $line | ConvertFrom-Json
    if ($m.type -eq 'state') {
        $ports = foreach ($c in $m.controllers) {
            foreach ($p in $c.ports) {
                "$($c.key) port $($p.port): reportedPercent=$(Format-Value $p.reportedPercent) targetPercent=$($p.targetPercent) rpm=$(Format-Value $p.rpm)"
            }
        }
        Write-Host ("state mode=$($m.mode) maxNow=$(Format-Value $m.maxNow) cpuC=$(Format-Value $m.cpuC) gpuC=$(Format-Value $m.gpuC) alarms=[$($m.alarms -join '; ')]")
        foreach ($p in $ports) { Write-Host "    $p" }
    } else {
        Write-Host "< $line"
    }
}

try {
    Send-Line '{"type":"hello","v":1}'
    $script:saidHello = $true

    if ($WatchSeconds -gt 0) {
        $path = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($CsvPath)
        $csv = New-Object System.IO.StreamWriter($path, $false, $utf8)
        try {
            $script:columns = $null   # list of @{ Key; Port } fixed by the first state
            $clock = [System.Diagnostics.Stopwatch]::StartNew()
            $script:rows = 0
            $deadline = [datetime]::UtcNow.AddSeconds($WatchSeconds)
            Receive-Until $deadline {
                param([string] $line)
                $m = $line | ConvertFrom-Json
                if ($m.type -ne 'state') { return }
                if ($null -eq $script:columns) {
                    $script:columns = New-Object System.Collections.ArrayList
                    $header = New-Object System.Collections.ArrayList
                    [void]$header.AddRange(@('elapsedMs', 'cpuC', 'gpuC'))
                    foreach ($c in $m.controllers) {
                        foreach ($p in $c.ports) {
                            [void]$script:columns.Add(@{ Key = [string]$c.key; Port = [int]$p.port })
                            foreach ($suffix in 'reported', 'target', 'rpm', 'noFan') {
                                [void]$header.Add((Format-Csv "$($c.key)|$($p.port)|$suffix"))
                            }
                        }
                    }
                    $csv.WriteLine(($header -join ','))
                }
                $cells = New-Object System.Collections.ArrayList
                [void]$cells.Add([string]$clock.ElapsedMilliseconds)
                [void]$cells.Add((Format-Value $m.cpuC))
                [void]$cells.Add((Format-Value $m.gpuC))
                foreach ($col in $script:columns) {
                    $port = $null
                    foreach ($c in $m.controllers) {
                        if ([string]$c.key -ne $col.Key) { continue }
                        foreach ($p in $c.ports) { if ([int]$p.port -eq $col.Port) { $port = $p } }
                    }
                    if ($null -eq $port) {
                        [void]$cells.AddRange(@('', '', '', ''))
                    } else {
                        [void]$cells.Add((Format-Value $port.reportedPercent))
                        [void]$cells.Add((Format-Value $port.targetPercent))
                        [void]$cells.Add((Format-Value $port.rpm))
                        [void]$cells.Add((Format-Value $port.noFan))
                    }
                }
                $csv.WriteLine(($cells -join ','))
                $script:rows++
            }
            Write-Host "Wrote $($script:rows) state rows to $path"
        } finally {
            $csv.Dispose()
        }
    } else {
        Send-Line '{"type":"setMode","v":1,"mode":"Auto"}'
        Receive-Until ([datetime]::UtcNow.AddSeconds(20)) $printLine
        Send-Line '{"type":"setMode","v":1,"mode":"Manual"}'
        Send-Line '{"type":"setAllManual","v":1,"percent":60}'
        Receive-Until ([datetime]::UtcNow.AddSeconds(10)) $printLine
        Send-Line '{"type":"setAllManual","v":1,"percent":100}'
    }

    Send-Line '{"type":"goodbye","v":1}'
    $script:saidGoodbye = $true
} finally {
    if ($script:saidHello -and -not $script:saidGoodbye) {
        try { Send-Line '{"type":"goodbye","v":1}' } catch { Write-Warning "Could not send goodbye: $($_.Exception.Message)" }
    }
    $writer.Dispose()
    $reader.Dispose()
    $pipe.Dispose()
}
