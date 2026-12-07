<#
Starts one busy-loop job per logical processor and returns the job ids. Stop them with
Stop-Job -Id <ids>; Remove-Job -Id <ids>.
#>
$ids = foreach ($i in 1..[Environment]::ProcessorCount) { (Start-Job -ScriptBlock { while ($true) {} }).Id }
$ids
