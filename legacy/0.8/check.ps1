# Runs the real app on a real link the way a person would: paste, wait for the read, Download, wait for the file.
# Uses its own scratch list and folder (work\check), never the real ones, and never plays anything.
#   ./check.ps1 -Link https://...  [-Pick "Audio only"] [-Trim | -Part 0.4,0.45] [-NewOnly] [-Exe out\TheGrabber.exe]
param([Parameter(Mandatory)][string]$Link, [string]$Pick = '', [switch]$Trim, [string]$Part = '', [switch]$NewOnly, [string]$AtOnce = '', [string]$Rate = '', [switch]$Sponsors, [switch]$Keep, [switch]$Notice, [switch]$Get, [string]$Items = '', [string]$Act = '', [string]$Type = '', [string]$Subs = '', [string]$Quality = '', [string]$Names = '', [string]$SoundDir = '', [switch]$Fresh, [string]$Exe = 'out\TheGrabber.exe', [string]$Name = 'run')
$root = $PSScriptRoot
$work = Join-Path $root "work\check\$Name"
if (-not $Keep) { Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue }
New-Item -ItemType Directory -Force "$work\files" | Out-Null
$local = Join-Path $PSScriptRoot 'local.ps1'; if (Test-Path $local) { . $local }   # this PC's own paths, not in the repo
if ($GrabberSdk) { $env:DOTNET_ROOT = $GrabberSdk }   # only the debug build needs a .NET runtime; the native exe does not
$env:GRAB_DATA = "$work\data"; $env:GRAB_DIR = "$work\files"; $env:GRAB_LOG = "$work\log.txt"; $env:GRAB_SHOT = "$work\shot.png"
$env:GRAB_AUTO = $Link; $env:GRAB_PICK = $Pick; $env:GRAB_TRIM = if ($Part) { $Part } elseif ($Trim) { '1' } else { '' }; $env:GRAB_NEWONLY = if ($NewOnly) { '1' } else { '' }; $env:GRAB_ATONCE = $AtOnce; $env:GRAB_RATE = $Rate; $env:GRAB_SPONSORS = if ($Sponsors) { '1' } else { '' }; $env:GRAB_ACT = $Act; $env:GRAB_ITEMS = $Items; $env:GRAB_NOTICE = if ($Notice) { '1' } else { '' }; $env:GRAB_GET = if ($Get) { '1' } else { '' }; $env:GRAB_TYPE = $Type; $env:GRAB_SUBS = $Subs; $env:GRAB_QUALITY = $Quality; $env:GRAB_NAMES = $Names; $env:GRAB_SOUNDDIR = if ($SoundDir) { "$work\$SoundDir" } else { '' }
# -Fresh: a PC that has nothing. The engine gets an empty folder of its own and the app cannot see yt-dlp, ffmpeg or
# deno anywhere else, so with -Get it has to fetch all three, as it would for someone who just installed it.
$path = $env:PATH
if ($Fresh) { $env:GRAB_BIN = "$work\bin"; $env:PATH = "$env:SystemRoot\System32;$env:SystemRoot" }
$p = Start-Process (Join-Path $root $Exe) -PassThru
if (-not $p.WaitForExit(720000)) { $p.Kill(); 'timed out' }
Remove-Item Env:GRAB_DATA, Env:GRAB_DIR, Env:GRAB_LOG, Env:GRAB_SHOT, Env:GRAB_AUTO, Env:GRAB_PICK, Env:GRAB_TRIM, Env:GRAB_ACT, Env:GRAB_ITEMS, Env:GRAB_NOTICE, Env:GRAB_GET, Env:GRAB_TYPE, Env:GRAB_NEWONLY, Env:GRAB_ATONCE, Env:GRAB_RATE, Env:GRAB_SPONSORS, Env:GRAB_SUBS, Env:GRAB_QUALITY, Env:GRAB_NAMES, Env:GRAB_SOUNDDIR -ErrorAction SilentlyContinue
$env:PATH = $path; if ($Fresh) { Remove-Item Env:GRAB_BIN; Get-ChildItem "$work\bin" -Recurse -File | Where-Object Length -gt 1MB | ForEach-Object { "engine: $($_.Name)  $([math]::Round($_.Length/1MB)) MB" } }
Get-Content "$work\log.txt" -ErrorAction SilentlyContinue
$base = (Resolve-Path $work).Path
$where = @("$work\files"); if ($SoundDir) { $where += "$work\$SoundDir" }
Get-ChildItem $where -Recurse -File -Force -ErrorAction SilentlyContinue | ForEach-Object { "file: $($_.FullName.Substring($base.Length + 1))  $([math]::Round($_.Length/1MB,2)) MB" }
Get-ChildItem "$work\files" -Directory -Force | Where-Object Name -like '.grabbing-*' | ForEach-Object { "LEFTOVER working folder: $($_.Name)" }
