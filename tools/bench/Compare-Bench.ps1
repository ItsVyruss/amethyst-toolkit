<#
.SYNOPSIS
  Turns two Measure-Amethyst.ps1 result files into a markdown table of medians (before → after).
#>
param(
    [Parameter(Mandatory)] [string] $Before,
    [Parameter(Mandatory)] [string] $After
)

$a = Get-Content $Before -Raw | ConvertFrom-Json
$b = Get-Content $After -Raw | ConvertFrom-Json

function Median($rows, $field) {
    $v = @($rows | ForEach-Object { [double]$_.$field } | Sort-Object)
    if ($v.Count -eq 0) { return 0 }
    if ($v.Count % 2) { return $v[[int][math]::Floor($v.Count / 2)] }
    return ($v[$v.Count / 2 - 1] + $v[$v.Count / 2]) / 2
}

$metrics = [ordered]@{
    windowMs      = 'Launch to window (ms)'
    readyMs       = 'Launch to first idle (ms)'
    firstFrameMs  = 'First frame, as logged by the app (ms)'
    idleWsMB      = 'Idle working set (MB)'
    idlePrivateMB = 'Idle private memory (MB)'
    idleCpuMs     = 'CPU used in 30 s idle (ms)'
    threads       = 'Threads while idle'
    tourMs        = 'Open every page (ms, excl. waits)'
    tourWsMB      = 'Working set after all pages (MB)'
    tourPrivateMB = 'Private memory after all pages (MB)'
    peakWsMB      = 'Peak working set (MB)'
    tweakIdleCpuMs = 'CPU used in 20 s idle on a tweak page (ms)'
    playbooksIdleCpuMs = 'CPU used in 20 s idle on Playbooks (ms)'
    exitMs        = 'Close to exit (ms)'
}

$lines = @("| Metric (median of $(@($b).Count) runs) | $($a[0].label) | $($b[0].label) | Change |", '|---|---:|---:|---:|')
foreach ($k in $metrics.Keys) {
    $x = Median $a $k; $y = Median $b $k
    $pct = if ($x -ne 0) { '{0:+0;-0;0}%' -f (($y - $x) / $x * 100) } else { 'n/a' }
    $lines += "| $($metrics[$k]) | $x | $y | $pct |"
}
$lines -join "`n"
