# How fast The Grabber opens and how much memory it holds, on made-up data (no web, not the real list).
#   ./measure.ps1 [-Exe out\TheGrabber.exe] [-State going] [-Render gpu] [-Runs 5]
param([string]$Exe = 'out\TheGrabber.exe', [string]$State = 'going', [string]$Render = '', [int]$Runs = 5)
$root = $PSScriptRoot
$local = Join-Path $PSScriptRoot 'local.ps1'; if (Test-Path $local) { . $local }   # this PC's own paths, not in the repo
if ($GrabberSdk) { $env:DOTNET_ROOT = $GrabberSdk }   # only the debug build needs a .NET runtime; the native exe does not
$env:GRAB_DATA = Join-Path $root 'work\demo-data'; $env:GRAB_DEMO = $State; $env:GRAB_RENDER = $Render
$timing = Join-Path $root 'work\timing.txt'; $env:GRAB_TIMING = $timing
$ready = @(); $private = @(); $working = @()
foreach ($i in 1..$Runs) {
    Remove-Item $timing -ErrorAction SilentlyContinue
    $p = Start-Process (Join-Path $root $Exe) -PassThru
    Start-Sleep -Seconds 4
    $p.Refresh()
    $private += [math]::Round($p.PrivateMemorySize64 / 1MB, 1); $working += [math]::Round($p.WorkingSet64 / 1MB, 1)
    $line = Get-Content $timing -ErrorAction SilentlyContinue | Where-Object { $_ -like 'ready *' }
    if ($line) { $ready += [int]($line -split ' ')[1] }
    $p.CloseMainWindow() | Out-Null
    if (-not $p.WaitForExit(5000)) { $p.Kill() }
}
Remove-Item Env:GRAB_DATA, Env:GRAB_DEMO, Env:GRAB_RENDER, Env:GRAB_TIMING
function Mid($a) { $s = $a | Sort-Object; $s[[int][math]::Floor(($s.Count - 1) / 2)] }
"$Exe  state=$State  render=$(if ($Render) { $Render } else { 'processor' })"
"  on screen, ms after start:  $($ready -join ', ')   middle $(Mid $ready)"
"  private memory, MB:         $($private -join ', ')   middle $(Mid $private)"
"  working set, MB:            $($working -join ', ')   middle $(Mid $working)"
