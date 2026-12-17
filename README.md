# The Grabber for Windows

Paste a video or playlist link, choose the quality and format, and save the result. The Grabber can also extract audio, trim clips, fetch subtitles and follow playlists.

**[Download the signed Windows x64 installer](https://github.com/BradChadley/the-grabber/releases/latest/download/TheGrabber-Setup.exe)** · [Release notes](releases/0.10.0.md)

## Updating from 0.8

Finish active downloads before updating. The installed app can update directly to 0.9.0. The first launch imports your history and preferences into `%LOCALAPPDATA%\TheGrabber\rust` and leaves your 0.8 library intact. Unfinished transfers restart from the beginning.

Set up the browser extension again in Settings → Browser → Extension. Browser sessions do not migrate. For players with separate audio tracks or restricted cross-origin streams, send the page to the desktop app and follow its sign-in prompts.

## Development

The Windows release uses Rust, Slint and the existing yt-dlp, FFmpeg and Deno tools. The C# version is archived under [legacy/0.8](legacy/0.8). The [setup guide](Setup.txt) describes the separate Rust test build. The official build uses the Windows channel and the library path above.

## Desktop structure

The controller routes actions, preview changes, queue rendering, preferences and background events through modules in src/controller. Slint controls and guided sign-in live under src/ui. The instance holding the library lock receives browser links through src/inbox.rs. Each sender commits a separate file. The original incoming.url is still accepted.

Use a disposable GRAB_RUST_DATA directory for each preview. Launch with --preview-test and one of --small, --panels or --wide to capture example screens. The settings test checks invalid entries alongside valid edits. For every Settings control by mouse and keyboard, build with --features drive and run python checks/settings.py PATH_TO_EXE SCRATCH_FOLDER. It runs on a hidden desktop and never opens dialogs, browsers or the registry. Run --queue-test --stress with an empty scratch library to exercise 10,000 rows. The queue test checks clip reset and playlist destination independence from sign-in choices.

## Build

Use Rust stable for x86_64-pc-windows-msvc, the Visual Studio C++ build tools and Windows SDK. Run the following in this folder.

    cargo build --release --locked --features stable-channel
    cargo test --release --locked

Omit `--features stable-channel` for a side-by-side development build. Copy target/release/the-grabber.exe, the x64 Visual Studio Redistributable vcruntime140.dll and Setup.txt together. The executable embeds icon.ico. Keep the notices with the binary. The source is based on the original MIT project. Slint's license is included separately. Its About widget appears in Settings.

## Reproduce the local checks

Run ./check.ps1 in PowerShell 7 with Python 3, FFmpeg and yt-dlp available. The script creates a three-second test video, serves it over loopback, exercises the downloader and runs the desktop callbacks for a throttled download, pause, resume, clear and undo. The Settings test also sends pointer events to the gear, Downloads tab, At once selector, close icon and backdrop, sends Escape and reads back the stored preferences. The check uses isolated temporary data. It leaves the test media in the reported temporary directory for inspection.

## Implementation

- src/ui.rs contains the Slint window and controls.
- src/app.rs wires up callbacks and the optional isolated test modes.
- src/controller.rs manages scheduling, event dispatch, subscription checks and undo.
- src/engine.rs supervises process trees with Windows job objects and parses metadata and progress.
- src/state.rs handles library storage, validation and the one-way 0.8 import.

- src/queue.rs handles common link aliases, drag ordering and combined progress.
- src/browser.rs handles browser opening, per-origin consent for yt-dlp and the browser link protocol.
- extension/ contains the Chromium extension. Run node extension-check.cjs to test its browser API handlers with mocks.
- src/updates.rs checks the selected release channel and maintains verified tools in versioned directories.

## Package a local build

Use release.ps1 with -Config pointing at the existing untracked local.ps1, -Binary pointing at the release executable, and -Destination pointing at a fresh staging folder. Use -Trial for the unsigned beta 0 test fixture. For a production package, use -Stable and omit -Binary. This builds the Windows channel from source. The signed package uses the configured signing service and checks signatures. This script has no publication step.

## Update testing

Set GRAB_RUST_DATA to a new scratch directory, GRAB_TEST_APP to the extracted beta 0 lib/app folder and GRAB_TEST_FEED to the signed side-by-side feed folder. Run cargo test --locked --release updates::staged_update -- --ignored --nocapture. The test downloads the local package through Velopack and checks its identity, SHA-256 and pending version. It does not install anything.

For opt-in public site testing set GRAB_RUST_DATA to another fresh scratch directory and run cargo test --locked --release live::websites -- --ignored --nocapture. A failed site fails the test even when the other downloads succeed. No connection is granted in this test.

## Browser and playlist checks

The session fixture uses loopback only. If Firefox is installed, check.ps1 also opens a new disposable profile for the synthetic login and verifies download and disconnect, including a protected HLS playlist, a public playlist with protected segments and a deliberately missing segment. The desktop subscription check exercises cancellation and a failed request followed by two baseline checks. Existing profiles are never passed to the test.

For the Chromium integration test run fixture.py from a scratch folder containing the generated sample.mp4, stream.m3u8 and part0.ts through part2.ts from check.ps1. Run node chromium-check.cjs with Playwright and a Chromium test build available. Run node bridge-check.cjs PATH_TO_EXE PATH_TO_SAMPLE_MP4 to exercise the length-prefixed native host and confirm that the app records the file. No registry edits are required for these checks.

src/playlists.rs handles per-list downloads, original list-folder hashes and selection recovery. The side-by-side beta reads the original state and lists folder on explicit import. The Windows channel also imports them at first launch when no Rust library exists. A saved list is matched by extractor and ID. Position-only requests require manual selection. A test fixture covers changes in order, missing items and previously delivered videos.

## Differences from 0.8

The browser extension can save direct media and finite HLS that the page may read, including credentialed CORS and byte ranges. Its isolated tab script uses normal browser fetch on request. Chromium testing grants loopback access to a disposable test copy to simulate the activeTab gesture. Production has no host permissions. The native messaging host accepts completed file paths and byte counts. It rejects unexpected fields and never receives browser sign-in credentials. A grant in the desktop app authorizes a retry through yt-dlp for a specific HTTPS origin. More than one site can be authorized until exit. The engine can access the chosen browser cookie store. The extension itself has no cookies permission.

Playlists use a row per video with a common folder. Old partial files and browser sessions are not migrated. Uninstall targets the installed Rust library, managed tools and marked private profiles. Unmarked folders, profiles containing detected media and 0.8 data stay intact. See Setup.txt for details.

The installed beta checks for releases on the rust channel, separate from the original win channel. Portable copies only update helpers. Publishing a matching release is a separate step.

## Existing 0.8 installations

Use release.ps1 with -Stable, -Config and a new -Destination to compile the stable-channel feature and create a signed TheGrabberApp package on the win channel. Add -Trial for an unsigned local test only. The switch builds from source and retains TheGrabber.exe as the entry point. Keep the beta and Windows staging directories separate. Publishing requires a separate release decision.

Test with GRAB_RUST_DATA set to an empty scratch directory and a synthetic legacy-fixture/state.json under it. A scratch launch reads legacy state only there. The installed Windows build keeps Rust state in %LOCALAPPDATA%\TheGrabber\rust. It imports completed and failed jobs, pauses interrupted work, and preserves the old files. Browser grants require fresh consent.


## Playlist and queue checks

The desktop suite includes a 1,000-row queue test. For the playlist states set GRAB_RUST_DATA to a new scratch directory and run TheGrabber-Rust.exe --preview-test --panels. This exercises the selection and format callbacks and saves screenshots. Run --preview-test --wide in a separate scratch folder for the large window. The preview modes use synthetic rows.
