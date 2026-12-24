# ArQ: record the main memory and GPU memory of sd-cli / sd-server every second to a CSV
# Usage: powershell -NoProfile -ExecutionPolicy Bypass -File measure.ps1 -Name sd-cli -Out work\output\mem.csv [-Seconds 3600]
# Waits for the process; when it ends or -Seconds is over, prints the peaks in one line and ends.
param(
    [string]$Name = "sd-cli",
    [string]$Out = "mem.csv",
    [int]$Seconds = 3600,
    [int]$IntervalMs = 1000
)
$ErrorActionPreference = "SilentlyContinue"
$deadline = (Get-Date).AddSeconds($Seconds)
$proc = $null
while (-not $proc -and (Get-Date) -lt $deadline) {
    $proc = Get-Process -Name $Name | Select-Object -First 1
    if (-not $proc) { Start-Sleep -Milliseconds 200 }
}
if (-not $proc) { Write-Output "process $Name not found"; exit 1 }
$procId = $proc.Id
"time,sec,working_set_mb,private_mb,gpu_dedicated_mb,gpu_shared_mb" | Set-Content -Encoding UTF8 $Out
$t0 = Get-Date
$peak = @{ ws = 0; priv = 0; ded = 0; shr = 0 }
while ((Get-Date) -lt $deadline) {
    $p = Get-Process -Id $procId
    if (-not $p) { break }
    $ws = [math]::Round($p.WorkingSet64 / 1MB)
    $priv = [math]::Round($p.PrivateMemorySize64 / 1MB)
    $ded = 0; $shr = 0
    $c = Get-Counter "\GPU Process Memory(pid_${procId}_*)\Dedicated Usage", "\GPU Process Memory(pid_${procId}_*)\Shared Usage"
    foreach ($s in $c.CounterSamples) {
        if ($s.Path -like "*dedicated usage") { $ded += $s.CookedValue } else { $shr += $s.CookedValue }
    }
    $ded = [math]::Round($ded / 1MB); $shr = [math]::Round($shr / 1MB)
    $sec = [math]::Round(((Get-Date) - $t0).TotalSeconds, 1)
    "$((Get-Date).ToString('HH:mm:ss')),$sec,$ws,$priv,$ded,$shr" | Add-Content -Encoding UTF8 $Out
    if ($ws -gt $peak.ws) { $peak.ws = $ws }
    if ($priv -gt $peak.priv) { $peak.priv = $priv }
    if ($ded -gt $peak.ded) { $peak.ded = $ded }
    if ($shr -gt $peak.shr) { $peak.shr = $shr }
    Start-Sleep -Milliseconds $IntervalMs
}
Write-Output ("PEAK pid={0} working_set_mb={1} private_mb={2} gpu_dedicated_mb={3} gpu_shared_mb={4} sec={5}" -f $procId, $peak.ws, $peak.priv, $peak.ded, $peak.shr, [math]::Round(((Get-Date) - $t0).TotalSeconds))
