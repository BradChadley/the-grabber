# Runs the real app on a real link the way a person would: paste, wait for the read, Download, wait for the file.
# Uses its own scratch list and folder (work\check), never the real ones, and never plays anything.
#   ./check.ps1 -Link https://...  [-Pick "Audio only"] [-Trim] [-Exe out\TheGrabber.exe]
param([Parameter(Mandatory)][string]$Link, [string]$Pick = '', [switch]$Trim, [switch]$Keep, [switch]$Notice, [switch]$Get, [string]$Items = '', [string]$Act = '', [string]$Exe = 'out\TheGrabber.exe', [string]$Name = 'run')
$root = $PSScriptRoot
$work = Join-Path $root "work\check\$Name"
if (-not $Keep) { Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue }
New-Item -ItemType Directory -Force "$work\files" | Out-Null
$local = Join-Path $PSScriptRoot 'local.ps1'; if (Test-Path $local) { . $local }   # this PC's own paths, not in the repo
if ($GrabberSdk) { $env:DOTNET_ROOT = $GrabberSdk }   # only the debug build needs a .NET runtime; the native exe does not
$env:GRAB_DATA = "$work\data"; $env:GRAB_DIR = "$work\files"; $env:GRAB_LOG = "$work\log.txt"; $env:GRAB_SHOT = "$work\shot.png"
$env:GRAB_AUTO = $Link; $env:GRAB_PICK = $Pick; $env:GRAB_TRIM = if ($Trim) { '1' } else { '' }; $env:GRAB_ACT = $Act; $env:GRAB_ITEMS = $Items; $env:GRAB_NOTICE = if ($Notice) { '1' } else { '' }; $env:GRAB_GET = if ($Get) { '1' } else { '' }
$p = Start-Process (Join-Path $root $Exe) -PassThru
if (-not $p.WaitForExit(720000)) { $p.Kill(); 'timed out' }
Remove-Item Env:GRAB_DATA, Env:GRAB_DIR, Env:GRAB_LOG, Env:GRAB_SHOT, Env:GRAB_AUTO, Env:GRAB_PICK, Env:GRAB_TRIM, Env:GRAB_ACT, Env:GRAB_ITEMS, Env:GRAB_NOTICE, Env:GRAB_GET
Get-Content "$work\log.txt" -ErrorAction SilentlyContinue
$base = (Resolve-Path "$work\files").Path
Get-ChildItem $base -Recurse -File -Force | ForEach-Object { "file: $($_.FullName.Substring($base.Length + 1))  $([math]::Round($_.Length/1MB,2)) MB" }
Get-ChildItem $base -Directory -Force | Where-Object Name -like '.grabbing-*' | ForEach-Object { "LEFTOVER working folder: $($_.Name)" }
