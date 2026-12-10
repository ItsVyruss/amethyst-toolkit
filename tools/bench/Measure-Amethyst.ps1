<#
.SYNOPSIS
  Measures Amethyst Toolkit's startup time, idle memory and CPU, and the cost of opening every page.

.DESCRIPTION
  Runs a portable copy (a folder containing AmethystToolkit.exe and portable.txt) several times, each with a fresh
  Data folder. Read-only: it only opens pages and never presses anything that changes Windows. Meant for CI runners
  (the Test build workflow), not a personal PC.

  Each run records:
    windowMs       launch until the main window exists
    readyMs        launch until the window's message loop is first idle
    idleWsMB       working set 10 s after launch (update checks done)
    idlePrivateMB  private bytes at the same point
    idleCpuMs      CPU time used during the next 30 s of doing nothing
    threads        thread count while idle
    tourMs         time to open every page in turn, waiting for each to settle
    tourWsMB / tourPrivateMB / peakWsMB   memory after visiting every page
    tweakIdleCpuMs / playbooksIdleCpuMs   CPU used in 20 s with that page open and nothing happening
    exitMs         close request until the process has exited
#>
param(
    [Parameter(Mandatory)] [string] $Folder,
    [Parameter(Mandatory)] [string] $Label,
    [int] $Runs = 5,
    [string] $OutJson,
    [string] $ScreenshotDir
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing

$exe = Join-Path $Folder 'AmethystToolkit.exe'
if (-not (Test-Path $exe)) { throw "Not found: $exe" }
if (-not (Test-Path (Join-Path $Folder 'portable.txt'))) { throw "$Folder is not a portable copy (portable.txt missing)" }

function MB($bytes) { [math]::Round($bytes / 1MB, 1) }

function Save-Screenshot($process, $path) {
    Add-Type -Namespace Bench -Name Win -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool GetWindowRect(System.IntPtr h, out RECT r);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
'@ -ErrorAction SilentlyContinue
    # Window coordinates and the screen copy must both be in physical pixels, or a scaled display crops the shot.
    [void][Bench.Win]::SetProcessDPIAware()
    $r = New-Object Bench.Win+RECT
    [void][Bench.Win]::GetWindowRect($process.MainWindowHandle, [ref]$r)
    $w = $r.R - $r.L; $h = $r.B - $r.T
    if ($w -le 0 -or $h -le 0) { return }
    $bmp = New-Object System.Drawing.Bitmap $w, $h
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($r.L, $r.T, 0, 0, $bmp.Size)
    $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
}

$results = @()
for ($i = 1; $i -le $Runs; $i++) {
    $data = Join-Path $Folder 'Data'
    if (Test-Path $data) { Remove-Item $data -Recurse -Force }

    $sw = [Diagnostics.Stopwatch]::StartNew()
    $p = Start-Process -FilePath $exe -PassThru
    while ($p.MainWindowHandle -eq 0 -and $sw.ElapsedMilliseconds -lt 60000) { Start-Sleep -Milliseconds 5; $p.Refresh() }
    $windowMs = $sw.ElapsedMilliseconds
    [void]$p.WaitForInputIdle(60000)
    $readyMs = $sw.ElapsedMilliseconds

    Start-Sleep -Seconds 10
    $p.Refresh()
    $idleWs = $p.WorkingSet64; $idlePrivate = $p.PrivateMemorySize64; $threads = $p.Threads.Count
    $cpu0 = $p.TotalProcessorTime
    Start-Sleep -Seconds 30
    $p.Refresh()
    $idleCpuMs = [math]::Round(($p.TotalProcessorTime - $cpu0).TotalMilliseconds)

    # Open every page in the sidebar, in order.
    $root = [Windows.Automation.AutomationElement]::FromHandle($p.MainWindowHandle)
    $cond = New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::ControlTypeProperty), ([Windows.Automation.ControlType]::RadioButton)
    $navs = $root.FindAll([Windows.Automation.TreeScope]::Descendants, $cond)
    $tour = [Diagnostics.Stopwatch]::StartNew()
    $pages = 0
    foreach ($nav in $navs) {
        try {
            $sel = $nav.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern)
            $sel.Select()
            $pages++
            Start-Sleep -Milliseconds 1500
            if ($ScreenshotDir -and $i -eq 1) {
                New-Item -ItemType Directory -Force $ScreenshotDir | Out-Null
                $name = ($nav.Current.Name -replace '[^\w\-]+', '_')
                Save-Screenshot $p (Join-Path $ScreenshotDir ("{0:D2}-{1}.png" -f $pages, $name))
            }
        } catch { Write-Warning "Page '$($nav.Current.Name)': $($_.Exception.Message)" }
    }
    $tourMs = $tour.ElapsedMilliseconds - $pages * 1500
    Start-Sleep -Seconds 5
    $p.Refresh()
    $tourWs = $p.WorkingSet64; $tourPrivate = $p.PrivateMemorySize64; $peakWs = $p.PeakWorkingSet64

    # Idle CPU while a page is open: the first tweak page, then Playbooks. Both hold a hidden busy bar.
    function PageIdleCpu([string[]]$match) {
        $nav = $null
        foreach ($m in $match) { if (-not $nav) { $nav = $navs | Where-Object { $_.Current.Name -like $m } | Select-Object -First 1 } }
        if (-not $nav) { return -1 }
        $nav.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Start-Sleep -Seconds 4
        $p.Refresh(); $c0 = $p.TotalProcessorTime
        Start-Sleep -Seconds 20
        $p.Refresh()
        return [math]::Round(($p.TotalProcessorTime - $c0).TotalMilliseconds)
    }
    $tweakIdleCpuMs = PageIdleCpu 'Windows Optimization*','Privacy*'
    $playbooksIdleCpuMs = PageIdleCpu 'Playbooks*'

    # Newer builds: open global search, type a query and screenshot it, then the collapsed sidebar. First run only;
    # the app logs how long the index build and the first query took.
    if ($ScreenshotDir -and $i -eq 1) {
        function ById($id) {
            $c = New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::AutomationIdProperty), $id
            $root.FindFirst([Windows.Automation.TreeScope]::Descendants, $c)
        }
        try {
            $search = ById 'SearchButton'
            if ($search) {
                Add-Type -AssemblyName System.Windows.Forms
                $search.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
                Start-Sleep -Milliseconds 1500
                [System.Windows.Forms.SendKeys]::SendWait('game')
                Start-Sleep -Milliseconds 1000
                Save-Screenshot $p (Join-Path $ScreenshotDir 'search-game.png')
                [System.Windows.Forms.SendKeys]::SendWait('{ESC}')
                Start-Sleep -Milliseconds 500
            }
            $collapse = ById 'CollapseButton'
            if ($collapse) {
                $collapse.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
                Start-Sleep -Milliseconds 800
                Save-Screenshot $p (Join-Path $ScreenshotDir 'sidebar-collapsed.png')
                $collapse.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
            }
        } catch { Write-Warning "Search and sidebar screenshots: $($_.Exception.Message)" }
    }

    # The app logs its own first-frame time (newer builds only).
    $firstFrameMs = -1
    $logLine = Get-ChildItem (Join-Path $data 'logs') -Filter *.log -ErrorAction SilentlyContinue | Get-Content | Select-String 'Startup: first frame (\d+) ms' | Select-Object -First 1
    if ($logLine) { $firstFrameMs = [int]$logLine.Matches[0].Groups[1].Value }
    # Keep the app's own log of the first run, for diagnosis (window bounds, memory trims).
    if ($ScreenshotDir -and $i -eq 1) {
        Get-ChildItem (Join-Path $data 'logs') -Filter *.log -ErrorAction SilentlyContinue | Get-Content | Set-Content (Join-Path $ScreenshotDir 'app-log.txt')
    }

    $exit = [Diagnostics.Stopwatch]::StartNew()
    [void]$p.CloseMainWindow()
    if (-not $p.WaitForExit(20000)) { $p.Kill(); $exitMs = -1 } else { $exitMs = $exit.ElapsedMilliseconds }

    $row = [pscustomobject]@{
        label = $Label; run = $i; windowMs = $windowMs; readyMs = $readyMs; firstFrameMs = $firstFrameMs
        idleWsMB = MB $idleWs; idlePrivateMB = MB $idlePrivate; idleCpuMs = $idleCpuMs; threads = $threads
        pages = $pages; tourMs = $tourMs; tourWsMB = MB $tourWs; tourPrivateMB = MB $tourPrivate; peakWsMB = MB $peakWs
        tweakIdleCpuMs = $tweakIdleCpuMs; playbooksIdleCpuMs = $playbooksIdleCpuMs; exitMs = $exitMs
    }
    $row | Format-List | Out-String | Write-Host
    $results += $row
}

if ($OutJson) { $results | ConvertTo-Json | Set-Content $OutJson }
$results
