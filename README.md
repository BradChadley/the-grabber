# The Grabber

Paste a link, get the video. A small Windows app that puts a plain, fast screen on top of [yt-dlp](https://github.com/yt-dlp/yt-dlp).

**Get it:** download `TheGrabber-Setup.exe` from the [latest release](https://github.com/BradChadley/the-grabber/releases/latest) and run it. The app keeps itself up to date from then on.

- One screen: the link box, the choices for that link, and the downloads list.
- Sizes as plain tiles (Best, 1080p, 720p, Audio only), always with sound.
- Playlists and channels (pick which videos, or only the ones not downloaded before), several links at once, subtitles, skip sponsors.
- A cut-out part, with progress. From YouTube, when it is quicker, the whole video is downloaded and the part cut on the PC (measured: 48 s instead of nearly three minutes for five minutes of 720p).
- File types: MP4 that plays everywhere, the smallest file (WebM, with the AV1 or VP9 picture), or as the site has it. Video files carry their title, channel, date and chapters, and an MP4 its cover picture.
- Pause, resume and cancel on each row, "Try all again" when several did not work, how many at once and a speed limit in Settings.
- Uses the sign-ins you already have in Chrome, Edge or Brave: connect your browser once, with a small extension, and it hands over one site's sign-in when that site asks for one. (After uninstalling, remove the extension in the browser's own list.) Firefox works with nothing to connect. A separate sign-in window or a cookies file work too.
- Undo (Ctrl+Z) for a cleared link, a row removed from the list, or a canceled download.
- On a PC that has none of them, it fetches yt-dlp, ffmpeg and deno itself, and keeps its own copies current (yt-dlp and deno daily, ffmpeg monthly). A download or read that fails in a way a newer yt-dlp might fix updates it and tries once more by itself.
- Opens in about 0.2 s and holds about 16 to 26 MB.

Built with C# and Avalonia 12 on .NET 10, compiled to one native exe.

## Where things live

| What | Where |
|---|---|
| The installed app | `%LOCALAPPDATA%\TheGrabberApp` |
| The engine (yt-dlp, deno, ffmpeg) | `%LOCALAPPDATA%\TheGrabber\bin` |
| The list and settings | `%LOCALAPPDATA%\TheGrabber\state.json` |
| Sites signed in to, a browser profile each | `%LOCALAPPDATA%\TheGrabber\signin` |
| The browser extension and its bridge | `%LOCALAPPDATA%\TheGrabber\browser` |
| Which videos of each list were taken | `%LOCALAPPDATA%\TheGrabber\lists` |

Uninstalling (Windows Settings, Apps) removes all of them. What was downloaded stays where it was saved.

## Scripts

| Script | What it does |
|---|---|
| `build.ps1` | Debug build. `-Publish` makes the native exe in `out\`. |
| `release.ps1` | Packs the native exe into an installer and an update package with [Velopack](https://velopack.io), signed. Uploads only with `-Publish`. |
| `shots.ps1` | Draws made-up states of the app to `work\shots` for checking its look. |
| `check.ps1` | Runs the real app on a real link end to end, on scratch data, silently. |
| `measure.ps1` | Start time and memory. |

Building needs the .NET 10 SDK and, for the native exe, the Visual Studio C++ build tools. An optional `local.ps1` beside the scripts (not in the repo) can set `$GrabberSdk` to a .NET SDK folder and `$GrabberPackages` to a folder of NuGet packages already on the PC; without it, `dotnet` on PATH and nuget.org are used. `release.ps1` reads its signing script and checks from the same file (see the top of the script).

## Updates

An installed copy looks at this repository's releases a few seconds after it starts, at most once a day, and downloads a newer version quietly. The new version goes in when the app closes. Settings shows the version and has the words Check and Restart now.

## How downloads are kept safe

Each download works in its own hidden folder (`.grabbing-<id>`) inside the folder its file will end up in. Only that folder is ever cleaned, and only after it is proven to be the download's own. A finished file moves out under a free name ("Title (2).mp4" when "Title.mp4" is taken), so nothing already there is touched.

`sketch.html` is the first sketch the app was built from.

## License

MIT. See [LICENSE](LICENSE).
