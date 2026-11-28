# The Grabber

Paste a link, get the video. A small Windows app that puts a plain, fast screen on top of [yt-dlp](https://github.com/yt-dlp/yt-dlp).

- One screen: the link box, the choices for that link, and the downloads list.
- Sizes as plain tiles (Best, 1080p, 720p, Audio only), always with sound.
- Playlists (pick which videos), several links at once, a cut-out part, subtitles, skip sponsors.
- Sign-in from a browser or a cookies file, used only when a site asks for one.
- Opens in about 0.2 s and holds about 23 MB.

Built with C# and Avalonia 12 on .NET 10, compiled to one native exe.

## Where things live

| What | Where |
|---|---|
| The installed app | `%LOCALAPPDATA%\Programs\The Grabber` |
| The engine (yt-dlp, deno; ffmpeg if fetched) | `%LOCALAPPDATA%\TheGrabber\bin` |
| The list and settings | `%LOCALAPPDATA%\TheGrabber\state.json` |

## Scripts

| Script | What it does |
|---|---|
| `build.ps1` | Debug build. `-Publish` makes the native exe in `out\`. |
| `install.ps1` | Copies `out\` to the installed place and adds the Start menu entry. |
| `shots.ps1` | Draws made-up states of the app to `work\shots` for checking its look. |
| `check.ps1` | Runs the real app on a real link end to end, on scratch data, silently. |
| `measure.ps1` | Start time and memory. |

Building needs the .NET 10 SDK and, for the native exe, the Visual Studio C++ build tools. An optional `local.ps1` beside the scripts (not in the repo) can set `$GrabberSdk` to a .NET SDK folder and `$GrabberPackages` to a folder of NuGet packages already on the PC; without it, `dotnet` on PATH and nuget.org are used.

## How downloads are kept safe

Each download works in its own hidden folder (`.grabbing-<id>`) inside the folder its file will end up in. Only that folder is ever cleaned, and only after it is proven to be the download's own. A finished file moves out under a free name ("Title (2).mp4" when "Title.mp4" is taken), so nothing already there is touched.

`sketch.html` is the first sketch the app was built from.

## License

MIT. See [LICENSE](LICENSE).
