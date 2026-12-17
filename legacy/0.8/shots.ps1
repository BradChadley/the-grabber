# Draws the app's made-up states into work\shots\*.png for checking its look. Reads nothing from the web or the real list.
# ./shots.ps1            the debug build        ./shots.ps1 -Exe out\TheGrabber.exe   the native build
param([string]$Exe = 'src\bin\Debug\net10.0\win-x64\TheGrabber.exe', [string[]]$States = @('empty', 'link', 'more', 'going', 'undo', 'list', 'settings'))
$root = $PSScriptRoot
$local = Join-Path $PSScriptRoot 'local.ps1'; if (Test-Path $local) { . $local }   # this PC's own paths, not in the repo
if ($GrabberSdk) { $env:DOTNET_ROOT = $GrabberSdk }   # only the debug build needs a .NET runtime; the native exe does not
$out = Join-Path $root 'work\shots'; New-Item -ItemType Directory -Force $out | Out-Null
$env:GRAB_DATA = Join-Path $root 'work\demo-data'
foreach ($state in $States) {
    $env:GRAB_DEMO = $state; $env:GRAB_SHOT = Join-Path $out "$state.png"
    Remove-Item $env:GRAB_SHOT -ErrorAction SilentlyContinue
    $p = Start-Process (Join-Path $root $Exe) -PassThru
    if (-not $p.WaitForExit(20000)) { $p.Kill(); "${state}: timed out" } elseif (Test-Path $env:GRAB_SHOT) { "${state}: ok" } else { "${state}: no picture (exit $($p.ExitCode))" }
}
Remove-Item Env:GRAB_DEMO, Env:GRAB_SHOT, Env:GRAB_DATA
