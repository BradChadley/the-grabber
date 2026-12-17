# Local packaging only. Supply the path to the original, untracked signing configuration.
param([Parameter(Mandatory)][string]$Config,[string]$Binary,
 [Parameter(Mandatory)][string]$Destination,[switch]$Trial,[switch]$Stable)
$ErrorActionPreference='Stop'
$base=$PSScriptRoot
. $Config
if (!(Test-Path $GrabberVpk)) {throw 'Velopack is not configured'}
if (!$Trial -and (!(Test-Path $GrabberSignFile) -or !$GrabberSigner)) {throw 'Signing is not configured'}
$id='TheGrabberRustApp'
$version=if ($Trial) {'0.9.0-beta.0'} else {'0.10.0-preview.1'}
$channel='rust'
$exe='TheGrabber-Rust.exe'
$title='The Grabber Rust'
if ($Stable) {
 if ($Binary) {throw 'Stable builds compile from source. Omit -Binary.'}
 $id='TheGrabberApp'
 $version='0.10.0'
 $channel='win'
 $exe='TheGrabber.exe'
 $title='The Grabber'
 cargo build --release --locked --features stable-channel --manifest-path "$base/Cargo.toml"
 if ($LASTEXITCODE) {throw 'Stable build failed'}
 $target=(cargo metadata --no-deps --locked --format-version 1 --manifest-path "$base/Cargo.toml" | ConvertFrom-Json).target_directory
 $Binary=Join-Path $target 'release/the-grabber.exe'
} elseif (!$Binary) {throw 'Supply -Binary for the beta build'}
if(Test-Path $Destination){throw 'Use a new staging directory'}
$staging=New-Item -ItemType Directory "$Destination/payload" -Force
$output=New-Item -ItemType Directory "$Destination/release" -Force
# Only use the redistributable from the Visual Studio x64 release CRT.
$crt=Get-ChildItem "C:/Program Files*/Microsoft Visual Studio/*/*/VC/Redist/MSVC/*/x64/Microsoft.VC*.CRT/vcruntime140.dll" | Sort-Object { [version]$_.VersionInfo.FileVersionRaw } -Descending | Select-Object -First 1
if(!$crt){throw 'Install the Visual Studio x64 VC redistributable files'}
$sig=Get-AuthenticodeSignature $crt.FullName
if($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation,'){throw 'Unexpected Visual C++ runtime'}
Copy-Item -LiteralPath $crt.FullName -Destination $staging.FullName
Copy-Item -LiteralPath $Binary -Destination "$staging/$exe"
Copy-Item "$base/Setup.txt","$base/LICENSE","$base/Slint-License.md" -Destination $staging
if ($Stable) {
 $guide=Get-Content "$base/Setup.txt" -Raw
 $guide=$guide.Replace('0.10.0 Preview','0.10.0').Replace('TheGrabber-Rust.exe',$exe).Replace('TheGrabberRust\library.json','TheGrabber\rust\library.json').Replace('separate Rust channel','Windows channel').Replace('The 0.8 installer and update channel remain separate.','The first launch imports 0.8 automatically when there is no Rust library.')
 Set-Content "$staging/Setup.txt" $guide
}
$pack=@('pack','--packId',$id,'--packVersion',$version,'--packDir',$staging.FullName,'--outputDir',$output.FullName,
 '--runtime','win-x64','--channel',$channel,'--mainExe',$exe,'--packTitle',$title,'--packAuthors','BradChadley','--icon',"$base/icon.ico")
if(!$Trial){
 $pack+=@('--signTemplate',('"' + (Get-Process -Id $PID).Path + '" -NoProfile -File "' + $GrabberSignFile + '" {{file}}'))
}
& $GrabberVpk @pack
if ($LASTEXITCODE){throw 'Velopack packaging failed'}
$feed=Get-Content "$output/releases.$channel.json" -Raw | ConvertFrom-Json
$asset=@($feed.Assets)
if ($asset.Count -ne 1 -or $asset[0].PackageId -ne $id -or $asset[0].Version -ne $version) {throw 'Invalid feed identity'}
$package=Get-Item "$output/$($asset[0].FileName)"
if ($package.Length -ne $asset[0].Size -or (Get-FileHash -LiteralPath $package).Hash -ne $asset[0].SHA256){throw 'Package hash or size did not match'}
$opened=Join-Path $Destination 'verified'
[IO.Compression.ZipFile]::ExtractToDirectory($package,$opened)
if((Get-FileHash "$opened/lib/app/vcruntime140.dll").Hash -ne (Get-FileHash $crt.FullName).Hash){throw 'VC runtime changed in package'}
$setup=Get-Item "$output/*-Setup.exe"
$payload=Get-Item "$opened/lib/app/$exe"
if(!$Trial){
 foreach($file in @($setup) + @(Get-ChildItem "$opened/lib/app" -Recurse -Include '*.exe','*.dll')){
  $sig=Get-AuthenticodeSignature -LiteralPath $file.FullName
  if($sig.Status -ne 'Valid'){throw "Invalid signature on $($file.Name)"}
  if ($file.Name -in @($setup.Name,$payload.Name) -and $sig.SignerCertificate.Subject -notlike "*$GrabberSigner*"){throw "Unexpected signer on $($file.Name)"}
  "$($file.Name)  $($sig.Status)"
 }
}
Get-ChildItem $output | Select-Object Name,Length
