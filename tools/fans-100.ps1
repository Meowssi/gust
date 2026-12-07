<#
Sets every Thermaltake fan to 100% through the running Gust service: Manual mode, all fans 100.
The setting is kept (it stays after a restart) until changed in the tray or by Auto.
No admin needed.
#>
$ErrorActionPreference = 'Stop'
$pipe = New-Object System.IO.Pipes.NamedPipeClientStream('.', 'Gust', [System.IO.Pipes.PipeDirection]::InOut)
$pipe.Connect(5000)
$w = New-Object System.IO.StreamWriter($pipe, (New-Object System.Text.UTF8Encoding($false)))
$w.NewLine = "`n"; $w.AutoFlush = $true
$w.WriteLine('{"type":"hello","v":1}')
$w.WriteLine('{"type":"setMode","v":1,"mode":"Manual"}')
$w.WriteLine('{"type":"setAllManual","v":1,"percent":100}')
Start-Sleep -Milliseconds 500
$w.WriteLine('{"type":"goodbye","v":1}')
Start-Sleep -Milliseconds 200
$pipe.Dispose()
Write-Host 'Sent: all Thermaltake fans 100% (Manual).'
