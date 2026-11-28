# Makes a release of The Grabber: the native exe, packed by Velopack into an installer (Setup) and an update package,
# signed, checked, with checksums. Nothing leaves this PC unless -Publish is given.
#
#   ./release.ps1 -Version 0.2.0              prepare everything in out\release
#   ./release.ps1 -Version 0.2.0 -Publish     upload what was prepared as a GitHub release (asks nothing; run it only on the owner's word)
#   ./release.ps1 -Version 0.2.0 -Unsigned    a trial package, never for publishing
#
# This PC's own settings come from the untracked local.ps1:
#   $GrabberVpk       vpk.exe (Velopack 1.2.161). Without it, the tool is installed into work\velopack.
#   $GrabberSignFile  a script that signs the one file it is given (and leaves an already signed file alone)
#   $GrabberSigner    text the signing certificate's subject must contain
#   $GrabberPrivate   a pattern of words that must never be in the public repo (this PC's user name and the like)
param(
    [Parameter(Mandatory)][string]$Version,
    [switch]$Publish,
    [switch]$Unsigned,
    [string]$PackId = 'TheGrabberApp',
    [string]$Title = 'The Grabber',
    [string]$Repository = 'BradChadley/the-grabber'
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw 'Use a three-part version, for example 0.2.0.' }
if ($PackId -notmatch '^[A-Za-z][A-Za-z0-9.]*$') { throw 'The package id may hold only letters, digits and dots.' }
$local = Join-Path $root 'local.ps1'; if (Test-Path $local) { . $local }
$output = Join-Path $root 'out\release'
$setup = Join-Path $output "$PackId-win-Setup.exe"
$friendly = Join-Path $output 'TheGrabber-Setup.exe'    # the name a person downloads
$package = Join-Path $output "$PackId-$Version-full.nupkg"
$feed = Join-Path $output 'releases.win.json'
$sums = Join-Path $output 'SHA256SUMS.txt'
$notes = Join-Path $root "releases\$Version.md"

function Test-Private {
    # Nothing of this PC may be in the public repo: not in what is tracked now, and not in a message of any commit.
    if (-not $GrabberPrivate) { throw 'local.ps1 does not set $GrabberPrivate, so the repo cannot be checked for private words.' }
    $found = @(git -C $root grep -nIiE $GrabberPrivate)
    $found += @(git -C $root log --format='%h %an <%ae> %s %b' | Select-String -Pattern $GrabberPrivate)
    if ($found) { throw "Private words are in the repo. Remove them before any push or upload:`n  $($found -join "`n  ")" }
}

function Test-Signed([string]$file) {
    $signature = Get-AuthenticodeSignature -LiteralPath $file
    if ($signature.Status -ne 'Valid') { throw "$file is not signed ($($signature.Status))." }
    if (-not $GrabberSigner -or $signature.SignerCertificate.Subject -notlike "*$GrabberSigner*") { throw "$file is signed by someone unexpected: $($signature.SignerCertificate.Subject)" }
}

if ($Publish) {
    # Upload only what a prepare made, checked again: this version, signed, with the checksums still true.
    foreach ($file in $setup, $friendly, $package, $feed, $sums) { if (-not (Test-Path -LiteralPath $file)) { throw "Nothing prepared for $Version ($file is missing). Run ./release.ps1 -Version $Version first." } }
    Test-Signed $friendly
    foreach ($line in Get-Content -LiteralPath $sums) {
        $hash, $name = $line -split '\s+', 2
        if ((Get-FileHash -LiteralPath (Join-Path $output $name) -Algorithm SHA256).Hash -ne $hash) { throw "$name has changed since it was prepared." }
    }
    Test-Private
    if (git -C $root status --porcelain) { throw 'There are changes that are not committed. A release is made from a commit.' }
    $csproj = Get-Content -LiteralPath (Join-Path $root 'src\TheGrabber.csproj') -Raw
    if ($csproj -notmatch "<Version>$([regex]::Escape($Version))</Version>") { throw "The project file does not say version $Version." }
    git -C $root fetch -q origin
    if ((git -C $root rev-parse HEAD) -ne (git -C $root rev-parse origin/main)) { throw 'This commit is not what GitHub has on main. Push first, so the release and the source match.' }
    $files = @($friendly, $package, $feed, $sums) + @(Get-ChildItem -LiteralPath $output -File -Filter "$PackId-$Version-delta.nupkg" | ForEach-Object FullName)
    $say = @('release', 'create', "v$Version") + $files + @('--repo', $Repository, '--title', "$Title $Version", '--target', (git -C $root rev-parse HEAD))
    if (Test-Path -LiteralPath $notes) { $say += @('--notes-file', $notes) } else { $say += @('--notes', "$Title $Version") }
    & gh @say
    if ($LASTEXITCODE -ne 0) { throw 'The upload failed.' }
    "Published: https://github.com/$Repository/releases/tag/v$Version"
    "The link for friends: https://github.com/$Repository/releases/latest"
    return
}

# ---- prepare ----------------------------------------------------------------------------------------------------
if (-not $Unsigned) {
    if (-not $GrabberSignFile -or -not (Test-Path -LiteralPath $GrabberSignFile)) { throw 'local.ps1 does not name a signing script ($GrabberSignFile). Use -Unsigned for a trial package.' }
    if (-not $GrabberSigner) { throw 'local.ps1 does not say who the signer must be ($GrabberSigner).' }
}
$vpk = $GrabberVpk
if (-not $vpk -or -not (Test-Path -LiteralPath $vpk)) {
    $vpk = Join-Path $root 'work\velopack\vpk.exe'
    if (-not (Test-Path -LiteralPath $vpk)) {
        $dotnet = if ($GrabberSdk -and (Test-Path (Join-Path $GrabberSdk 'dotnet.exe'))) { Join-Path $GrabberSdk 'dotnet.exe' } else { 'dotnet' }
        & $dotnet tool install vpk --version 1.2.161 --tool-path (Join-Path $root 'work\velopack')
        if ($LASTEXITCODE -ne 0) { throw 'Could not install the packaging tool (vpk 1.2.161).' }
    }
}
if ($GrabberSdk) { $env:DOTNET_ROOT = $GrabberSdk }   # vpk is a .NET tool

# The version lives in the project file, so the exe, the package and the Settings row all say the same.
$proj = Join-Path $root 'src\TheGrabber.csproj'
$text = [IO.File]::ReadAllText($proj)
$new = [regex]::Replace($text, '<Version>[^<]*</Version>', "<Version>$Version</Version>")
if ($new -ne $text) { [IO.File]::WriteAllText($proj, $new); "Version set to $Version in src\TheGrabber.csproj (commit this)." }

# The native compile needs about 2.5 GB of free memory; on a busy PC it waits for it instead of failing half-way.
$waited = 0
while ((Get-CimInstance Win32_OperatingSystem).FreeVirtualMemory -lt 2.5MB -and $waited -lt 900) { if ($waited -eq 0) { 'Waiting for 2.5 GB of free memory' }; Start-Sleep -Seconds 15; $waited += 15 }
# A build that ran out of memory leaves stale pieces that the next build trusts. Start clean.
Remove-Item (Join-Path $root 'src\obj\Release'), (Join-Path $root 'src\bin\Release'), (Join-Path $root 'out\TheGrabber.exe') -Recurse -Force -ErrorAction SilentlyContinue
& (Join-Path $root 'build.ps1') -Publish
$exe = Join-Path $root 'out\TheGrabber.exe'
if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $exe)) { throw 'The build failed.' }
if ((Get-Item -LiteralPath $exe).VersionInfo.ProductVersion -notlike "$Version*") { throw "The built exe says version $((Get-Item -LiteralPath $exe).VersionInfo.ProductVersion), not $Version." }

# Only the program goes into the package: a fresh folder with the exe and the two libraries it draws with.
$staging = Join-Path $root ('work\package-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $staging -Force | Out-Null
try {
    $ship = @(Get-ChildItem -LiteralPath (Join-Path $root 'out') -File | Where-Object { $_.Extension -in '.exe', '.dll' })
    $odd = @(Get-ChildItem -LiteralPath (Join-Path $root 'out') -File | Where-Object { $_.Extension -notin '.exe', '.dll' })
    if ($odd) { throw "Unexpected files in out\: $($odd.Name -join ', ')" }
    $ship | Copy-Item -Destination $staging
    Remove-Item -LiteralPath $output -Recurse -Force -ErrorAction SilentlyContinue
    $pack = @('pack', '--packId', $PackId, '--packVersion', $Version, '--packDir', $staging, '--outputDir', $output,
        '--runtime', 'win-x64', '--channel', 'win', '--mainExe', 'TheGrabber.exe', '--packTitle', $Title, '--packAuthors', 'BradChadley',
        '--icon', (Join-Path $root 'src\Assets\icon.ico'))
    if (Test-Path -LiteralPath $notes) { $pack += @('--releaseNotes', $notes) }
    # Every file is signed by the same PowerShell that runs this script (Windows PowerShell started from PowerShell 7
    # cannot load its own modules): the exe, the two libraries, Velopack's Update.exe and the Setup.
    if (-not $Unsigned) { $pack += @('--signTemplate', ('"' + (Get-Process -Id $PID).Path + '" -NoProfile -ExecutionPolicy Bypass -File "' + $GrabberSignFile + '" "{{file}}"')) }
    & $vpk @pack 2>&1 | Tee-Object -Variable said
    if ($LASTEXITCODE -ne 0) {
        $why = @($said | ForEach-Object { "$_" } | Where-Object { $_ -match 'FTL|ERR|Error|failed|Signing' } | Select-Object -Last 6) -join "`n  "
        throw ('Packing failed.' + $(if ($why) { " The packer said:`n  $why" } else { '' }))
    }
}
finally { Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction SilentlyContinue }

# The app reads each GitHub release's own list; a list must name only the files uploaded with it.
$list = Get-Content -LiteralPath $feed -Raw | ConvertFrom-Json
$list.Assets = @($list.Assets | Where-Object { $_.Version -eq $Version })
$list | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $feed -Encoding utf8

# What is in the package: the program and nothing else.
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::OpenRead($package)
try {
    $inside = @($archive.Entries | Where-Object { $_.FullName -like 'lib/app/*' } | ForEach-Object { $_.FullName.Substring(8) })
    # Besides the program, Velopack adds its own small starter and a note of the version.
    $extra = @($inside | Where-Object { $_ -notin (@($ship.Name) + 'sq.version' + 'Squirrel.exe') -and $_ -notlike '*_ExecutionStub.exe' })
    if ($extra) { throw "The package holds files that were not meant to ship: $($extra -join ', ')" }
    if ('TheGrabber.exe' -notin $inside) { throw 'The package does not hold TheGrabber.exe.' }
} finally { $archive.Dispose() }

Copy-Item -LiteralPath $setup -Destination $friendly -Force
if (-not $Unsigned) { Test-Signed $setup; Test-Signed $friendly }
@($friendly, $package, $feed) + @(Get-ChildItem -LiteralPath $output -File -Filter "$PackId-$Version-delta.nupkg" | ForEach-Object FullName) |
    ForEach-Object { "$((Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash)  $([IO.Path]::GetFileName($_))" } | Set-Content -LiteralPath $sums -Encoding utf8

"Prepared in $output"
Get-ChildItem -LiteralPath $output -File | ForEach-Object { '  {0,-40} {1,6:N1} MB' -f $_.Name, ($_.Length / 1MB) }
if ($Unsigned) { 'UNSIGNED: a trial package. Do not publish it.' }
else { "Signed by: $((Get-AuthenticodeSignature -LiteralPath $friendly).SignerCertificate.Subject)" }
'Nothing has been uploaded. ./release.ps1 -Version ' + $Version + ' -Publish uploads it, on the owner''s word.'
