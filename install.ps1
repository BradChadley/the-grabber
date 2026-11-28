# Puts the built app (.\out) where programs live for this user and adds it to the Start menu.
# Run ./build.ps1 -Publish first. Close The Grabber before running this, or the copy cannot replace the exe.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$from = Join-Path $root 'out'
$to = Join-Path $env:LOCALAPPDATA 'Programs\The Grabber'
if (-not (Test-Path (Join-Path $from 'TheGrabber.exe'))) { throw 'No build in .\out. Run ./build.ps1 -Publish first.' }
if (Get-Process TheGrabber -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$to*" }) { throw 'The Grabber is open. Close it and run this again.' }
New-Item -ItemType Directory -Force $to | Out-Null
Copy-Item (Join-Path $from '*') $to -Force
$link = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\The Grabber.lnk'
$s = (New-Object -ComObject WScript.Shell).CreateShortcut($link)
$s.TargetPath = Join-Path $to 'TheGrabber.exe'; $s.WorkingDirectory = $to; $s.Description = 'Paste a link, get the video'; $s.Save()
"Installed to $to"
"Start menu entry: $link"
