# ArQ: sample the GPU engine use and dedicated memory of every process for $Seconds s and print the busy ones.
# Check before measuring that nothing else (ComfyUI, other apps, other jobs) uses the GPU. Ends with "GPUCHECK max_util=..% procs=..".
# Read-only: it does not touch any process. Usage: powershell -NoProfile -ExecutionPolicy Bypass -File scripts\gpucheck.ps1 [-Seconds 10]
param([int]$Seconds = 10)
$maxu = @{}; $mem = @{}
for ($i = 0; $i -lt $Seconds; $i++) {
  $eng = (Get-Counter '\GPU Engine(*)\Utilization Percentage' -ErrorAction SilentlyContinue).CounterSamples
  foreach ($g in ($eng | Group-Object { if ($_.InstanceName -match '^pid_(\d+)_') { $Matches[1] } else { '0' } })) {
    $s = ($g.Group | Measure-Object CookedValue -Sum).Sum
    if (-not $maxu.ContainsKey($g.Name) -or $s -gt $maxu[$g.Name]) { $maxu[$g.Name] = $s }
  }
  Start-Sleep -Milliseconds 700
}
$dm = (Get-Counter '\GPU Process Memory(*)\Dedicated Usage' -ErrorAction SilentlyContinue).CounterSamples
foreach ($d in $dm) { if ($d.InstanceName -match '^pid_(\d+)_') { $p = $Matches[1]; $mem[$p] = [int]($mem[$p] + $d.CookedValue / 1MB) } }
$top = 0; $n = 0
foreach ($p in ($maxu.Keys + $mem.Keys | Sort-Object -Unique)) {
  $u = [int]$maxu[$p]; $m = [int]$mem[$p]
  if ($u -lt 1 -and $m -lt 300) { continue }
  $name = (Get-Process -Id $p -ErrorAction SilentlyContinue).ProcessName
  "pid=$p name=$name max_util=$u% dedicated_MB=$m"
  if ($u -gt $top) { $top = $u }
  $n++
}
"GPUCHECK max_util=$top% procs=$n"
