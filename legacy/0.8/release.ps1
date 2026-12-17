# Makes a release of The Grabber: the native exe, packed by Velopack into an installer (Setup) and an update package,
# signed, checked, with checksums. Nothing leaves this PC unless -Publish is given.
#
#   ./release.ps1 -Scan                       check the whole repo history for private words (run before every push)
#   ./release.ps1 -Version 0.2.0              prepare everything in out\release, from a clean commit
#   ./release.ps1 -Version 0.2.0 -Publish     upload what was prepared as a GitHub release (run it only on the owner's word)
#   ./release.ps1 -Version 0.2.0 -Unsigned -PackId TheGrabberTest     a trial package, never for publishing
#
# This PC's own settings come from the untracked local.ps1:
#   $GrabberVpk       vpk.exe (Velopack 1.2.161). Without it, the tool is installed into work\velopack.
#   $GrabberSignFile  a script that signs the one file it is given (and leaves an already signed file alone)
#   $GrabberSigner    text the signing certificate's subject must contain
#   $GrabberPrivate   a pattern of words that must never be in the public repo (this PC's user name and the like)
param(
    [string]$Version = '',
    [switch]$Publish,
    [switch]$Unsigned,
    [switch]$Scan,
    [string]$PackId = 'TheGrabberApp',
    [string]$Title = 'The Grabber',
    [string]$Repository = 'BradChadley/the-grabber'
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$realId = 'TheGrabberApp'                                                # the name the app itself answers to (Updates.PackId)
$payload = 'TheGrabber.exe', 'libHarfBuzzSharp.dll', 'libSkiaSharp.dll'  # the whole program, and nothing else ships
$local = Join-Path $root 'local.ps1'; if (Test-Path $local) { . $local }

function Test-Private {
    # Nothing of this PC may be in the public repo: not in what is tracked now, and not in any commit's message, author
    # or contents, on any branch. (A word that was committed and later removed is still public once pushed.)
    if (-not $GrabberPrivate) { throw 'local.ps1 does not set $GrabberPrivate, so the repo cannot be checked for private words.' }
    $found = @(git -C $root grep -nIiE $GrabberPrivate)
    $found += @(git -C $root log --all -p --format='commit %h %an <%ae> %s %b' | Select-String -Pattern $GrabberPrivate | Select-Object -First 20)
    if ($found) { throw "Private words are in the repo or its history. Remove them before any push or upload:`n  $($found -join "`n  ")" }
}
if ($Scan) { Test-Private; 'No private words in the repo or its history.'; return }

if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw 'Use a three-part version, for example -Version 0.2.0.' }
if ($PackId -notmatch '^[A-Za-z][A-Za-z0-9.]*$') { throw 'The package id may hold only letters, digits and dots.' }
$output = Join-Path $root 'out\release'
$setup = Join-Path $output "$PackId-win-Setup.exe"
$friendly = Join-Path $output 'TheGrabber-Setup.exe'    # the name a person downloads
$package = Join-Path $output "$PackId-$Version-full.nupkg"
$feed = Join-Path $output 'releases.win.json'
$sums = Join-Path $output 'SHA256SUMS.txt'
$madeFrom = Join-Path $output 'COMMIT.txt'              # the commit the files were built from; stays on this PC
$notes = Join-Path $root "releases\$Version.md"
$uploads = $friendly, $package, $feed

function Test-Signed([string]$file, [switch]$Ours) {
    $signature = Get-AuthenticodeSignature -LiteralPath $file
    if ($signature.Status -ne 'Valid') { throw "$file is not signed ($($signature.Status))." }
    if ($Ours -and (-not $GrabberSigner -or $signature.SignerCertificate.Subject -notlike "*$GrabberSigner*")) { throw "$file is signed by someone unexpected: $($signature.SignerCertificate.Subject)" }
}
function Get-Hash([string]$file) { (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash }

# What is inside the update package: exactly the program plus Velopack's own pieces, every one of them signed.
function Test-Package {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $open = Join-Path $root ('work\opened-' + [guid]::NewGuid().ToString('N'))
    try {
        [IO.Compression.ZipFile]::ExtractToDirectory($package, $open)
        $inside = @(Get-ChildItem -LiteralPath (Join-Path $open 'lib\app') -File -Recurse)
        $stub = @($inside | Where-Object Name -like '*_ExecutionStub.exe')
        $extra = @($inside | Where-Object { $_.Name -notin ($payload + 'sq.version' + 'Squirrel.exe') -and $_.Name -notlike '*_ExecutionStub.exe' })
        if ($extra) { throw "The package holds files that were not meant to ship: $($extra.Name -join ', ')" }
        foreach ($name in $payload + 'Squirrel.exe') { if ($name -notin $inside.Name) { throw "The package does not hold $name." } }
        if ($stub.Count -ne 1) { throw 'The package does not hold exactly one starter.' }
        if (-not $Unsigned) {
            foreach ($file in $inside | Where-Object { $_.Extension -in '.exe', '.dll' }) { Test-Signed $file.FullName -Ours:($file.Name -eq 'TheGrabber.exe') }
        }
    } finally { Remove-Item -LiteralPath $open -Recurse -Force -ErrorAction SilentlyContinue }
}

# The list the app reads must name this version's package alone, with its true size and hash.
function Test-Feed {
    $assets = @((Get-Content -LiteralPath $feed -Raw | ConvertFrom-Json).Assets)
    if ($assets.Count -ne 1 -or $assets[0].PackageId -ne $PackId -or $assets[0].Version -ne $Version -or $assets[0].FileName -ne (Split-Path $package -Leaf)) { throw 'releases.win.json does not name this version''s package alone.' }
    if ($assets[0].SHA256 -ne (Get-Hash $package) -or $assets[0].Size -ne (Get-Item -LiteralPath $package).Length) { throw 'releases.win.json does not match the package beside it.' }
}

if ($Publish) {
    # Upload only what a prepare made, checked again: this version, signed, unchanged, built from the commit GitHub has.
    if ($Unsigned) { throw 'An unsigned package is a trial. It is never published.' }
    if ($PackId -ne $realId) { throw "Only the real package ($realId) is published. A trial under another name would be offered to everyone as an update." }
    foreach ($file in $uploads + $sums + $madeFrom) { if (-not (Test-Path -LiteralPath $file)) { throw "Nothing prepared for $Version ($file is missing). Run ./release.ps1 -Version $Version first." } }
    $listed = @{}; foreach ($line in Get-Content -LiteralPath $sums) { $hash, $name = $line -split '\s+', 2; $listed[$name] = $hash }
    foreach ($file in $uploads) {
        $name = Split-Path $file -Leaf
        if (-not $listed.ContainsKey($name)) { throw "$name is not in the checksums." }
        if ((Get-Hash $file) -ne $listed[$name]) { throw "$name has changed since it was prepared." }
    }
    if ($listed.Count -ne $uploads.Count) { throw 'The checksums list something that is not being uploaded.' }
    Test-Signed $friendly -Ours; Test-Package; Test-Feed
    Test-Private
    if (git -C $root status --porcelain) { throw 'There are changes that are not committed. A release is made from a commit.' }
    $head = git -C $root rev-parse HEAD
    if ((Get-Content -LiteralPath $madeFrom -Raw).Trim() -ne $head) { throw 'The prepared files were built from another commit than the one checked out. Prepare again.' }
    git -C $root fetch -q origin; if ($LASTEXITCODE -ne 0) { throw 'Could not reach GitHub to compare commits.' }
    if ($head -ne (git -C $root rev-parse origin/main)) { throw 'This commit is not what GitHub has on main. Push first, so the release and the source match.' }
    $tag = git -C $root ls-remote --tags origin "refs/tags/v$Version"; if ($LASTEXITCODE -ne 0) { throw 'Could not ask GitHub about the tag.' }
    if ($tag) { throw "GitHub already has a tag v$Version. A version is released once." }
    $say = @('release', 'create', "v$Version") + $uploads + $sums + @('--repo', $Repository, '--title', "$Title $Version", '--target', $head)
    if (Test-Path -LiteralPath $notes) { $say += @('--notes-file', $notes) } else { $say += @('--notes', "$Title $Version") }
    & gh @say
    if ($LASTEXITCODE -ne 0) { throw 'The upload failed.' }
    "Published: https://github.com/$Repository/releases/tag/v$Version"
    "The link for friends: https://github.com/$Repository/releases/latest"
    return
}

# ---- prepare ----------------------------------------------------------------------------------------------------
if (-not $Unsigned) {
    if ($PackId -ne $realId) { throw "A signed package is the real one ($realId). Use -Unsigned for a trial under another name." }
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
if ($new -ne $text) {
    [IO.File]::WriteAllText($proj, $new)
    if (-not $Unsigned) { "Version set to $Version in src\TheGrabber.csproj. Commit that, then run this again: a release is built from a commit."; return }
}
# A real release is built from a commit, as it stands, so the files can be tied to the source they came from.
if (-not $Unsigned -and (git -C $root status --porcelain)) { throw 'There are changes that are not committed. Commit them first: a release is built from a commit.' }
$commit = git -C $root rev-parse HEAD

# The native compile needs about 2.5 GB of free memory; on a busy PC it waits for it instead of failing half-way.
$waited = 0
while ((Get-CimInstance Win32_OperatingSystem).FreeVirtualMemory -lt 2.5MB -and $waited -lt 900) { if ($waited -eq 0) { 'Waiting for 2.5 GB of free memory' }; Start-Sleep -Seconds 15; $waited += 15 }
# Everything is built anew: a build that ran out of memory leaves stale pieces the next one trusts, and an old file left
# in out\ would otherwise ride along.
Remove-Item (Join-Path $root 'src\obj\Release'), (Join-Path $root 'src\bin\Release'), (Join-Path $root 'out') -Recurse -Force -ErrorAction SilentlyContinue
& (Join-Path $root 'build.ps1') -Publish
$exe = Join-Path $root 'out\TheGrabber.exe'
if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $exe)) { throw 'The build failed.' }
if ((Get-Item -LiteralPath $exe).VersionInfo.ProductVersion -notlike "$Version*") { throw "The built exe says version $((Get-Item -LiteralPath $exe).VersionInfo.ProductVersion), not $Version." }
$built = @(Get-ChildItem -LiteralPath (Join-Path $root 'out') -File | ForEach-Object Name)
if (Compare-Object $built $payload) { throw "The build made other files than the program's three: $($built -join ', ')" }

$staging = Join-Path $root ('work\package-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $staging -Force | Out-Null
try {
    foreach ($name in $payload) { Copy-Item -LiteralPath (Join-Path $root "out\$name") -Destination $staging }
    $pack = @('pack', '--packId', $PackId, '--packVersion', $Version, '--packDir', $staging, '--outputDir', $output,
        '--runtime', 'win-x64', '--channel', 'win', '--mainExe', 'TheGrabber.exe', '--packTitle', $Title, '--packAuthors', 'BradChadley',
        '--icon', (Join-Path $root 'src\Assets\icon.ico'))
    if (Test-Path -LiteralPath $notes) { $pack += @('--releaseNotes', $notes) }
    # Every file is signed by the same PowerShell that runs this script (Windows PowerShell started from PowerShell 7
    # cannot load its own modules): the exe, the two libraries, Velopack's Update.exe and the Setup.
    # The file's place is left bare in the template: vpk puts its own quotes round a path with a space in it ("The
    # Grabber_ExecutionStub.exe" has one), and a second pair would split the path in two.
    if (-not $Unsigned) { $pack += @('--signTemplate', ('"' + (Get-Process -Id $PID).Path + '" -NoProfile -ExecutionPolicy Bypass -File "' + $GrabberSignFile + '" {{file}}')) }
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

Test-Package; Test-Feed
Copy-Item -LiteralPath $setup -Destination $friendly -Force
if (-not $Unsigned) { Test-Signed $setup -Ours; Test-Signed $friendly -Ours }
$uploads | ForEach-Object { "$(Get-Hash $_)  $(Split-Path $_ -Leaf)" } | Set-Content -LiteralPath $sums -Encoding utf8
$commit | Set-Content -LiteralPath $madeFrom -Encoding ascii

"Prepared in $output from commit $($commit.Substring(0, 7))"
Get-ChildItem -LiteralPath $output -File | ForEach-Object { '  {0,-40} {1,6:N1} MB' -f $_.Name, ($_.Length / 1MB) }
if ($Unsigned) { 'UNSIGNED: a trial package. Do not publish it.' }
else { "Signed by: $((Get-AuthenticodeSignature -LiteralPath $friendly).SignerCertificate.Subject)" }
"Nothing has been uploaded. ./release.ps1 -Version $Version -Publish uploads it, on the owner's word."
