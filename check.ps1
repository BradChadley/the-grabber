# Run in PowerShell 7 on Windows. Uses a fresh temporary library on every run.
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
$oldSession = $env:GRAB_SESSION_FIXTURE
$oldData = $env:GRAB_RUST_DATA
$oldFixture = $env:GRAB_FIXTURE
$server = $null
try {
    $root = Join-Path ([IO.Path]::GetTempPath()) ("GrabberChecks-" + [guid]::NewGuid())
    $fixture = Join-Path $root 'fixture'
    New-Item -ItemType Directory $fixture | Out-Null
    $env:GRAB_RUST_DATA = Join-Path $root 'engine'
    $env:GRAB_SESSION_FIXTURE = 'http://127.0.0.1:19487/members.mp4'
    $env:GRAB_FIXTURE = 'http://127.0.0.1:19487/sample.mp4'
    ffmpeg -loglevel error -f lavfi -i testsrc2=size=320x180:rate=24 -f lavfi -i sine=frequency=500 -t 3 -c:v libx264 -c:a aac "$fixture/sample.mp4"
    if ($LASTEXITCODE) { throw 'Could not generate fixture' }
    ffmpeg -loglevel error -i "$fixture/sample.mp4" -c:v libx264 -g 24 -sc_threshold 0 -c:a aac -f hls -hls_time 1 -hls_playlist_type vod -hls_segment_filename "$fixture/part%d.ts" "$fixture/stream.m3u8"
    if ($LASTEXITCODE -or !(Test-Path "$fixture/part2.ts")) { throw 'Could not generate segmented video' }
    cargo build --locked --release
    if ($LASTEXITCODE) { throw 'Build failed' }
    $server = Start-Process python -ArgumentList "`"$PSScriptRoot/fixture.py`"" -WorkingDirectory $fixture -WindowStyle Hidden -PassThru
    Start-Sleep -Milliseconds 650
    if ($server.HasExited) { throw 'Could not start fixture server on port 19487' }
    cargo test --locked --release -- --include-ignored --test-threads=1 --skip live:: --skip updates::tests::helpers --skip updates::staged_update --skip browser::disposable_firefox
    if ($LASTEXITCODE) { throw 'Tests failed' }
    if (Test-Path "$env:ProgramFiles/Mozilla Firefox/firefox.exe") {
        cargo test --locked --release browser::disposable_firefox -- --ignored
        if ($LASTEXITCODE) { throw 'Disposable Firefox test failed' }
    }
    $env:GRAB_RUST_DATA = Join-Path $root 'interface' 
    $target = (cargo metadata --locked --no-deps --format-version 1 | ConvertFrom-Json).target_directory
    $ui = Start-Process (Join-Path $target 'release/the-grabber.exe') -ArgumentList '--fixture-test' -PassThru -WindowStyle Hidden
    if (!$ui.WaitForExit(45000)) { throw 'Desktop check timed out' }
    $result = Get-Content "$env:GRAB_RUST_DATA/result.txt" -Raw
    if ($result -ne 'PASS') { throw "Desktop check failed. $result" }
    $env:GRAB_RUST_DATA = Join-Path $root 'subscriptions'
    $series = Start-Process (Join-Path $target 'release/the-grabber.exe') -ArgumentList '--subscriptions-test' -PassThru -WindowStyle Hidden
    if (!$series.WaitForExit(45000)) { throw 'Series check timed out' }
    $result = Get-Content "$env:GRAB_RUST_DATA/result.txt" -Raw
    if ($result -ne 'PASS') { throw "Series check failed. $result" }
    $env:GRAB_RUST_DATA = Join-Path $root 'settings'
    $settings = Start-Process (Join-Path $target 'release/the-grabber.exe') -ArgumentList '--settings-test' -PassThru -WindowStyle Hidden
    if (!$settings.WaitForExit(15000)) { throw 'Settings check timed out' }
    $result = Get-Content "$env:GRAB_RUST_DATA/result.txt" -Raw
    if ($result -ne 'PASS') { throw $result }
    $env:GRAB_RUST_DATA = Join-Path $root 'queue'
    $queue = Start-Process (Join-Path $target 'release/the-grabber.exe') -ArgumentList '--queue-test' -PassThru -WindowStyle Hidden
    if (!$queue.WaitForExit(15000) -or $queue.ExitCode -ne 0 -or (Get-Content "$env:GRAB_RUST_DATA/result.txt" -Raw) -ne 'PASS') { throw 'Queue check failed' }
    Write-Output "PASS. Fixture outputs and test history are in $root"
} finally {
    if ($server -and !$server.HasExited) { Stop-Process -Id $server.Id }
    $env:GRAB_SESSION_FIXTURE = $oldSession
    $env:GRAB_RUST_DATA = $oldData
    $env:GRAB_FIXTURE = $oldFixture
    Pop-Location
}

