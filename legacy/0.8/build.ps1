# Builds The Grabber.  ./build.ps1 = quick debug build.  ./build.ps1 -Publish = the real, native exe in .\out
param([switch]$Publish)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$local = Join-Path $PSScriptRoot 'local.ps1'; if (Test-Path $local) { . $local }   # this PC's own paths, not in the repo
# local.ps1 may name a .NET 10 SDK folder ($GrabberSdk) and a folder of packages already on this PC ($GrabberPackages).
# Without it, the dotnet on PATH is used and packages come from nuget.org.
$dotnet = 'dotnet'
if ($GrabberSdk -and (Test-Path (Join-Path $GrabberSdk 'dotnet.exe'))) { $env:DOTNET_ROOT = $GrabberSdk; $dotnet = Join-Path $GrabberSdk 'dotnet.exe' }
$more = @(); if ($GrabberPackages -and (Test-Path $GrabberPackages)) { $more += "-p:RestoreFallbackFolders=$GrabberPackages" }
$env:DOTNET_CLI_HOME = Join-Path $root 'work\dotnet-home'
$env:NUGET_PACKAGES = Join-Path $root 'work\nuget'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$env:AVALONIA_TELEMETRY_OPTOUT = '1'
# The native build asks vswhere where the C++ linker lives; it is installed but not on PATH.
$env:PATH = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer;$env:PATH"
$proj = Join-Path $root 'src\TheGrabber.csproj'
if ($Publish) {
    & $dotnet publish $proj -c Release -r win-x64 -o (Join-Path $root "out") -v q --nologo -nodeReuse:false -p:UseSharedCompilation=false @more
    # The app draws on the processor (measured: 26 MB against 101 MB, and opens in half the time), so the graphics
    # card bridge and the debug symbols stay out of the finished folder.
    if ($LASTEXITCODE -eq 0) { Remove-Item (Join-Path $root 'out\*.pdb'), (Join-Path $root 'out\av_libglesv2.dll') -ErrorAction SilentlyContinue }
}
else { & $dotnet build $proj -c Debug -v q --nologo -nodeReuse:false -p:UseSharedCompilation=false @more }
exit $LASTEXITCODE
