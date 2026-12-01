using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Grabber;

/// <summary>What the user asked for, kept with the download so it can be paused, resumed and tried again.</summary>
public sealed class Request
{
    public string Url { get; set; } = "";
    /// <summary>The link's details as yt-dlp read them, so the download does not read the page a second time.</summary>
    public string? InfoFile { get; set; }
    /// <summary>0 = sound only, <see cref="Best"/> = the best there is, otherwise the tallest picture wanted.</summary>
    public int Height { get; set; }
    /// <summary>Video: "mp4", "webm" (the smallest file) or "orig". Sound: "mp3", "m4a" or "orig".</summary>
    public string Type { get; set; } = "mp4";
    public bool Subs { get; set; }
    /// <summary>The subtitles language, by its code ("en" means any kind of English).</summary>
    public string SubLang { get; set; } = "en";
    /// <summary>MP3's quality: "0" for the best variable one, or a bitrate ("320K").</summary>
    public string Quality { get; set; } = "0";
    /// <summary>How the file is named: "title", "channel" or "date".</summary>
    public string Names { get; set; } = "title";
    /// <summary>SubLang is one exact track of this video (read ahead), not a language to look for in each of a list.</summary>
    public bool SubExact { get; set; }
    /// <summary>The video's own id with its site ("Youtube-abc123"), for telling a link taken before.</summary>
    public string? VideoKey { get; set; }
    /// <summary>A followed list's new videos, queued by the app itself.</summary>
    public bool Followed { get; set; }
    /// <summary>Its files carry their video's id in front while in the working folder (rows queued by 0.4.0 do not).</summary>
    public bool Marked { get; set; }
    public bool Sponsors { get; set; }
    public double Start { get; set; }
    /// <summary>0 = to the end.</summary>
    public double End { get; set; }
    public string Dir { get; set; } = "";
    public bool Playlist { get; set; }
    public long ExpectBytes { get; set; }
    /// <summary>Which videos of a list to take, as yt-dlp writes it ("1-3,7"); null = all of them.</summary>
    public string? Items { get; set; }
    /// <summary>The chosen videos' own ids. Places in a list can shift between the read and the download; ids cannot,
    /// so a video that is no longer where it was is skipped instead of another being taken in its place.</summary>
    public string[]? Ids { get; set; }
    /// <summary>The site wanted a sign-in for this one, so the chosen browser's sign-in goes along.</summary>
    public bool SignIn { get; set; }
    /// <summary>A cut-out part is taken by downloading the whole video and cutting it here (see Engine.CutAsync), which
    /// is far faster when the part is a good share of the video: YouTube hands a part out at under twice playback speed.</summary>
    public bool Whole { get; set; }
    /// <summary>The tallest picture the site has at the size asked for, for guessing how long cutting takes.</summary>
    public int Tall { get; set; }
    /// <summary>The list's own id, so the videos taken from it can be remembered (see Lists).</summary>
    public string? ListId { get; set; }
    /// <summary>Only the new videos of a list: they join the list's folder from last time, if it is there, instead of a new one.</summary>
    public bool Adding { get; set; }
    /// <summary>The folder this list's videos went to last time, when they are to join it (see Lists.Folder).</summary>
    public string? AddTo { get; set; }
    /// <summary>The download already failed once, the engine was brought up to date, and this is its one more try.</summary>
    public bool Retried { get; set; }
    /// <summary>
    /// A list of which not every video came: the ids already in its folder, which the next try leaves out. (Empty when
    /// none came; null while no try has ended that way.)
    /// </summary>
    public string[]? Got { get; set; }
    /// <summary>For such a list: how many videos it was to bring (0 when that was never said).</summary>
    public int Total { get; set; }
    /// <summary>Where its videos landed, "id, tab, file", for a list that joins a folder or comes in more than one try.</summary>
    public string[]? Landed { get; set; }
    /// <summary>Videos another row has put in the same folder, as last looked at. Each try looks anew; kept only so the row says the same after a restart.</summary>
    public string[]? Lent { get; set; }
    /// <summary>Whether another request would make the very same files.</summary>
    public bool SameKind(Request o) => Height == o.Height && Type == o.Type && Quality == o.Quality && Names == o.Names && Subs == o.Subs && (!Subs || SubLang == o.SubLang) && Sponsors == o.Sponsors && IsPart == o.IsPart;
    /// <summary>A whole list: how many videos it held when it was read (0 for one read as a list of lists, or not at all).</summary>
    public int Listed { get; set; }
    /// <summary>Not its first try: its working folder was there already, or a try has just failed.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool Again { get; set; }
    public const int Best = 100000;
    /// <summary>The whole video's length in seconds, as read (0 when not known).</summary>
    public double Length { get; set; }
    /// <summary>For a part cut here: the share of the whole wait the cutting is expected to take, so one line can show both.</summary>
    public double CutShare { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public bool IsPart => Start > 0 || End > 0;
    /// <summary>How long the part is, in seconds; 0 when it is the whole video or not known.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public double PartLength => IsPart && (End > 0 || Length > 0) ? Math.Max(0, (End > 0 ? End : Length) - Start) : 0;
}

public sealed class VideoInfo
{
    public string Url = "", Title = "", By = "", ThumbUrl = "", Site = "";
    public double Duration;
    public bool IsPlaylist, HasSubs, SignIn;
    /// <summary>The sign-in it was read with, when it was read signed in.</summary>
    public string SignSource = "";
    /// <summary>The video's own id with its site ("Youtube-abc123").</summary>
    public string? VideoKey;
    /// <summary>The subtitles this video has: the site's own first, then a few of those made by machine (Auto).</summary>
    public readonly List<(string Code, string Name, bool Auto)> SubLangs = [];
    /// <summary>The link is a plain file that is neither video nor sound (a program, a zip, a document).</summary>
    public bool NotMedia;
    /// <summary>The videos of a playlist, in order, for picking some of them.</summary>
    public readonly List<(string Id, string Title, double Duration)> Entries = [];
    public int Count;
    /// <summary>A playlist's or channel's own id.</summary>
    public string? ListId;
    /// <summary>The list's entries are lists themselves (a channel's Videos, Shorts and Live tabs), not videos.</summary>
    public bool Nested;
    /// <summary>The ids of this list's videos taken before, read off the window's thread with the list.</summary>
    public HashSet<string>? Taken;
    public string? InfoFile;
    /// <summary>More than one link pasted at once: nothing is read ahead, each is fetched when its turn comes.</summary>
    public string[]? Batch;
    /// <summary>Kind is how the picture is packed, as one of the numbers in <see cref="Kinds"/>.
    /// Sound is true when the format already carries its sound (one ready-made file), so none is added to it.</summary>
    public readonly List<(int Height, long Bytes, int Kind, bool Exact, double Fps, bool Sound)> Video = [];
    /// <summary>The fullest sound there is, and the fullest of the two kinds the file types ask for by name (0 when the site has none).</summary>
    public long AudioBytes, OpusBytes, AacBytes;
}

/// <summary>
/// How a video's picture is packed, in the order yt-dlp ranks them. The newer the kind, the smaller the file for the
/// same picture, and the fewer old players know it: H.264 plays everywhere, AV1 is the smallest.
/// </summary>
public static class Kinds
{
    public const int Other = 1, Avc = 2, Hevc = 3, Vp9 = 4, Av1 = 5;
    public static int Of(string codec)
    {
        bool Is(string s) => codec.StartsWith(s, StringComparison.OrdinalIgnoreCase);
        return Is("av01") || Is("av1") ? Av1 : Is("vp09") || Is("vp9") ? Vp9 : Is("hev") || Is("hvc") || Is("h265") ? Hevc : Is("avc") || Is("h264") ? Avc : Other;
    }
}

/// <summary>
/// Where the sign-in comes from, seen from outside: when Firefox's sign-in files, or the cookies file, last changed.
/// Nothing in them is read: only their dates and sizes. (Chrome, Edge and Brave are signed in with in windows of the
/// app's own, see OwnBrowser: their own files are never looked at.)
/// </summary>
public static class SignInSource
{
    // A check points these at folders of its own, so the real browser is not touched.
    private static string Root(Environment.SpecialFolder folder) => Environment.GetEnvironmentVariable("GRAB_PROFILES") is { Length: > 0 } standIn ? standIn : Environment.GetFolderPath(folder);

    private static string[] FirefoxHomes()
    {
        string packages = Path.Combine(Root(Environment.SpecialFolder.LocalApplicationData), "Packages");
        return [Path.Combine(Root(Environment.SpecialFolder.ApplicationData), "Mozilla", "Firefox", "Profiles"),
            // Firefox from the Microsoft Store keeps its profiles in a folder of its own.
            .. Directory.Exists(packages) ? Directory.EnumerateDirectories(packages, "Mozilla.Firefox_*").Select(p => Path.Combine(p, "LocalCache", "Roaming", "Mozilla", "Firefox", "Profiles")) : []];
    }
    public static bool HasFirefox { get { try { return FirefoxHomes().Any(Directory.Exists); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; } } }

    private static IEnumerable<string> Files(string source) => source.StartsWith("file:", StringComparison.Ordinal) ? [source[5..]]
        : FirefoxHomes().Where(Directory.Exists).SelectMany(Directory.EnumerateDirectories).SelectMany(p => new[] { Path.Combine(p, "cookies.sqlite"), Path.Combine(p, "cookies.sqlite-wal") });

    /// <summary>
    /// Changes when the sign-in may have. Null when there is nothing to wait for (off, or a browser of the app's own,
    /// whose window closing says so itself), "" when it could not be looked at just now.
    /// </summary>
    public static string? Stamp()
    {
        string source = Engine.SignIn;
        if (source.Length == 0 || OwnBrowser.Is(source) || MyBrowser.Is(source)) return null;
        try
        {
            return source + string.Concat(Files(source).Select(f => new FileInfo(f)).Where(f => f.Exists).Select(f => $"|{f.LastWriteTimeUtc.Ticks}:{f.Length}"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return ""; }
    }
}

/// <summary>The cut made here failed: ffmpeg's trouble, not the engine's, so no newer yt-dlp is fetched for it.</summary>
public sealed class CutException(string message) : Exception(message);

public class EngineException(string message, string? raw = null) : Exception(message)
{
    /// <summary>The engine's own error line, for deciding what to do about it.</summary>
    public string? Raw { get; } = raw;
}

/// <summary>Finds yt-dlp and its helpers, and builds every command line the app runs.</summary>
public static class Engine
{
    /// <summary>Everything the app keeps on the PC besides itself: the engine, the list, the settings. (The installed app is in its own folder, TheGrabberApp.)</summary>
    public static readonly string HomeDir = Environment.GetEnvironmentVariable("GRAB_HOME") is { Length: > 0 } home ? home   // a check's stand-in for all of it
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TheGrabber");
    public static readonly string DataDir = Environment.GetEnvironmentVariable("GRAB_DATA") is { Length: > 0 } custom ? custom : HomeDir;
    // The engine is a program, not the user's data: it stays in the one real place even when a check points the data
    // elsewhere. Only a check of the first run on a PC that has nothing (GRAB_BIN) gives it an empty place of its own.
    public static readonly string BinDir = Environment.GetEnvironmentVariable("GRAB_BIN") is { Length: > 0 } bin ? bin
        : Path.Combine(HomeDir, "bin");
    public static readonly string CacheDir = Path.Combine(DataDir, "cache");
    public static readonly string ThumbDir = Path.Combine(DataDir, "thumbs");
    // The unpacked build: the same yt-dlp, but it does not unpack itself on every start (measured 0.47 s against 1.3 s).
    public const string YtDlpDownload = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp_win.zip";
    public const string YtDlpLatest = "https://github.com/yt-dlp/yt-dlp/releases/latest";
    // The ffmpeg build yt-dlp's own makers publish for it.
    public const string FfmpegDownload = "https://github.com/yt-dlp/FFmpeg-Builds/releases/latest/download/ffmpeg-master-latest-win64-gpl.zip";
    // The program yt-dlp runs YouTube's own page code with; without it YouTube links read poorly or not at all.
    public const string DenoDownload = "https://github.com/denoland/deno/releases/latest/download/deno-x86_64-pc-windows-msvc.zip";
    private static readonly string YtDlpDir = Path.Combine(BinDir, "yt-dlp");

    // ---- signing in ----------------------------------------------------------------------------------------------

    /// <summary>Where a sign-in comes from when a site asks for one: "", a browser's name, or "file:" and a cookies file.</summary>
    public static string SignIn = "";
    public static string SignInName => SignIn.Length == 0 ? "Off" : SignIn.StartsWith("file:", StringComparison.Ordinal) ? Path.GetFileName(SignIn[5..]) : MyBrowser.Is(SignIn) ? "My " + MyBrowser.Named(SignIn) : OwnBrowser.Is(SignIn) ? "A separate " + OwnBrowser.Named(SignIn) + " window" : OwnBrowser.Named(SignIn);
    /// <summary>There is a sign-in to try on this link: one of the user's own, or the site has been signed in to here.</summary>
    public static bool CanSign(string link) => SignIn.Length > 0 && (MyBrowser.Is(SignIn) ? MyBrowser.MaySee(SignIn, MyBrowser.Site(link)) : !OwnBrowser.Is(SignIn) || OwnBrowser.Knows(SignIn, OwnBrowser.Site(link)));
    /// <summary>Before a run that is to be signed in: the site's cookies are read if they have not been yet.</summary>
    public static Task SignInReady(string source, string link, CancellationToken ct = default) => MyBrowser.Is(source) ? MyBrowser.ReadyAsync(source, MyBrowser.Site(link), ct) : OwnBrowser.ReadyAsync(source, OwnBrowser.Site(link), ct);

    /// <summary>
    /// The arguments that carry the sign-in. A cookies file is never handed over itself: yt-dlp writes its cookie jar
    /// back to the file it is given, so each run gets its own copy (returned in <paramref name="copy"/>, to be deleted
    /// when the run ends) and the user's export is only ever read.
    /// </summary>
    /// <summary>The cookies files in use, whose sign-in each holds, and the engine that reads it: forgetting one sees to it that neither is left.</summary>
    private static readonly Dictionary<string, (string Whose, Process? By)> copies = [];
    public static bool AnyCopies { get { try { return Directory.EnumerateFiles(CacheDir, "cookies-*.txt").Any(); } catch (DirectoryNotFoundException) { return false; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; } } }
    /// <summary>The engine that goes with this copy, from its start.</summary>
    public static void Using(string? copy, Process by) { if (copy is not null) lock (copies) { if (copies.TryGetValue(copy, out var c)) copies[copy] = (c.Whose, by); else if (!File.Exists(copy)) Kill(by); } }
    /// <summary>The run a copy was for has ended.</summary>
    public static void Done(string? copy) { TryDelete(copy); if (copy is not null && !File.Exists(copy)) lock (copies) copies.Remove(copy); }
    /// <summary>Stops whatever runs with a site's sign-in, the card's read, a download and a followed list's look alike, and removes its copies.</summary>
    public static async Task<bool> NoCopiesLeft(string browser, string site)
    {
        for (int go = 0; ; go++)
        {
            (string File, Process? By)[] left; lock (copies) left = [.. copies.Where(c => c.Value.Whose == browser + "|" + site).Select(c => (c.Key, c.Value.By))];
            foreach (var (file, by) in left) { Kill(by); Done(file); }
            if (left.Length == 0) return true;
            if (go >= 30) return left.All(f => !File.Exists(f.File));
            await Task.Delay(100);
        }
    }

    private static string[] CookieArgs(string source, string link, out string? copy)
    {
        copy = null;
        if (source.Length == 0) return [];
        string? jar = null;
        bool mine = MyBrowser.Is(source), own = mine || OwnBrowser.Is(source);
        string site = mine ? MyBrowser.Site(link) : OwnBrowser.Site(link);
        if (!own && !source.StartsWith("file:", StringComparison.Ordinal)) return ["--cookies-from-browser", source];
        try
        {
            Directory.CreateDirectory(CacheDir);
            string temp = Path.Combine(CacheDir, "cookies-" + Guid.NewGuid().ToString("N") + ".txt");
            copy = temp;
            if (own)
            {
                // Taken and written down in one step, and looked at again once written: a Forget meanwhile sees the copy, or
                // this sees the Forget. There is no moment in between.
                lock (copies) { if ((jar = mine ? MyBrowser.Jar(source, site) : OwnBrowser.Jar(source, site)) is null) { copy = null; return []; } copies[temp] = (source + "|" + site, null); }
                File.WriteAllText(temp, jar);
                if (!(mine ? MyBrowser.MaySee(source, site) : OwnBrowser.Knows(source, site))) { Done(temp); return []; }
            }
            else
            {
                File.Copy(source[5..], temp, true);
                File.SetAttributes(temp, FileAttributes.Normal);   // a read-only export must not make the copy read-only
            }
            return ["--cookies", temp];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>The reason a try failed belongs to the sign-in it was made with: said of another, it would be untrue.</summary>
    public const string OtherSignIn = "You picked another sign-in in the meantime.";

    /// <summary>The site itself would not serve this without a sign-in (not a proxy asking, not a cookie that would not load).</summary>
    public static bool WantsSignIn(string? error)
    {
        if (SignInTrouble.Is(error)) return true;
        if (error is null || CookieTrouble(error) || error.Contains("proxy", StringComparison.OrdinalIgnoreCase)) return false;
        bool Has(string s) => error.Contains(s, StringComparison.OrdinalIgnoreCase);
        return Has("confirm your age") || Has("Sign in to") || Has("login required") || Has("members-only") || Has("log in to") || Has("need to log in") || Has("only available for registered") || Has("Use --cookies");
    }
    /// <summary>The browser's sign-in could not be read at all (the browser is open, or it locks its cookies away).</summary>
    public static bool CookieTrouble(string? error)
    {
        if (error is null) return false;
        bool Has(string s) => error.Contains(s, StringComparison.OrdinalIgnoreCase);
        return Has("DPAPI") || (Has("cookie") && (Has("database") || Has("decrypt") || Has("could not find") || Has("could not copy") || Has("failed to")));
    }

    // ---- finding and starting the engine --------------------------------------------------------------------------

    private static string? ytDlp, ffmpegDir, deno;
    private static bool looked;
    /// <summary>Held while the engine is started and while its folder is swapped for a newer one, so neither happens in the middle of the other.</summary>
    private static readonly object swap = new();

    private static void Look()
    {
        if (looked) return;
        lock (swap)
        {
            // An update that was cut off between its two moves left the working engine under its old name: put it back.
            try { if (!File.Exists(Path.Combine(YtDlpDir, "yt-dlp.exe")) && File.Exists(Path.Combine(YtDlpDir + ".old", "yt-dlp.exe"))) { if (Directory.Exists(YtDlpDir)) Directory.Delete(YtDlpDir, true); Directory.Move(YtDlpDir + ".old", YtDlpDir); } }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            ytDlp = Find("yt-dlp.exe", null, YtDlpDir, BinDir);
            // ffmpeg is only whole with ffprobe beside it.
            ffmpegDir = Find("ffmpeg.exe", "ffprobe.exe", BinDir) is { } f ? Path.GetDirectoryName(f) : null;
            // deno is only ever the app's own copy: yt-dlp needs a recent one (2.3 or newer), and one found elsewhere on
            // the PC could be any age. Asking it its version here would hold the window up, so it is not used at all.
            deno = File.Exists(Path.Combine(BinDir, "deno.exe")) ? Path.Combine(BinDir, "deno.exe") : null;
            looked = true;
        }
    }
    public static void LookAgain() => looked = false;
    public static string? YtDlp { get { Look(); return ytDlp; } }
    public static bool HasFfmpeg { get { Look(); return ffmpegDir is not null; } }
    public static bool HasDeno { get { Look(); return deno is not null; } }
    /// <summary>YouTube is the one site whose links need deno.</summary>
    public static bool NeedsDeno(string link)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri)) return false;
        string host = uri.Host;
        bool Is(string site) => host.Equals(site, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + site, StringComparison.OrdinalIgnoreCase);
        return Is("youtube.com") || Is("youtu.be") || Is("youtube-nocookie.com");
    }
    /// <summary>True when the engine in use is this app's own copy, not one found elsewhere on the PC.</summary>
    public static bool OwnsYtDlp => YtDlp is { } path && Owns(path);
    /// <summary>deno and ffmpeg are kept current only when they are the app's own; a copy the user put on the PC is theirs to keep.</summary>
    public static bool OwnsDeno { get { Look(); return deno is not null && Owns(deno) && BinIsReal; } }
    public static bool OwnsFfmpeg { get { Look(); return ffmpegDir is not null && Owns(Path.Combine(ffmpegDir, "ffmpeg.exe")) && BinIsReal; } }
    /// <summary>The engine folder is a real folder, not a link to tools somewhere else that only look like the app's own.</summary>
    private static bool BinIsReal
    {
        get
        {
            try { var d = new DirectoryInfo(BinDir); return !d.Exists || (!d.Attributes.HasFlag(FileAttributes.ReparsePoint) && d.LinkTarget is null); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
        }
    }

    // ---- what is running ----------------------------------------------------------------------------------------

    /// <summary>Every engine, helper and cut process this app started. Nothing is swapped for a newer copy while one lives.</summary>
    private static readonly List<Process> live = [];
    /// <summary>True while any process the app started is still running. Held under the swap lock, so nothing starts meanwhile.</summary>
    private static bool AnyRunning()
    {
        lock (swap)
        {
            live.RemoveAll(p => { try { return p.HasExited; } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { return true; } });
            return live.Count > 0;
        }
    }
    /// <summary>
    /// Nothing is ever written into an engine folder that is a link to somewhere else, or that sits in a linked folder
    /// of the app's own: that would reach tools the app does not own. Checked by every install before it touches
    /// anything. Only the app's own folders are looked at (the engine folder up to its home folder): a user profile that
    /// lives on another drive is the user's business.
    /// </summary>
    private static void MustBeOwnFolder()
    {
        try
        {
            static bool Linked(DirectoryInfo d) => d.Exists && (d.Attributes.HasFlag(FileAttributes.ReparsePoint) || d.LinkTarget is not null);
            var bin = new DirectoryInfo(Path.GetFullPath(BinDir));
            if (Linked(bin)) throw new IOException("The download engine’s folder is a link to another place, so nothing was saved in it.");
            // The folders above it too, as long as they are the app's own (inside its home folder, the home included).
            string top = Path.GetFullPath(HomeDir).TrimEnd('\\');
            for (var d = bin.Parent; d is not null; d = d.Parent)
            {
                string at = d.FullName.TrimEnd('\\');
                if (!at.Equals(top, StringComparison.OrdinalIgnoreCase) && !at.StartsWith(top + "\\", StringComparison.OrdinalIgnoreCase)) break;
                if (Linked(d)) throw new IOException("The download engine’s folder is inside a link to another place, so nothing was saved in it.");
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or ArgumentException) { throw new IOException("Couldn’t check the download engine’s folder, so nothing was saved in it."); }
    }
    /// <summary>A working file is made new, never reopened: whatever was left under its name (even a link) goes first.</summary>
    private static void Fresh(string file) { File.Delete(file); if (File.Exists(file)) throw new IOException("Couldn’t remove a temporary file: " + file); }
    private static void MustBeQuiet(string what) { if (AnyRunning()) throw new IOException(what + " is in use, so it wasn’t updated this time."); }
    public static string? DenoPath { get { Look(); return deno; } }
    public static string? FfmpegPath { get { Look(); return ffmpegDir is null ? null : Path.Combine(ffmpegDir, "ffmpeg.exe"); } }
    private static bool Owns(string path) => Path.GetFullPath(path).StartsWith(Path.GetFullPath(BinDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    private static int Major(string? version) => version is not null && int.TryParse(version.TrimStart('v').Split('.')[0], out int major) ? major : 0;

    /// <summary>The first line a helper prints when asked its version, or null. Waits a few seconds at most.</summary>
    public static string? ToolVersion(string exe, string ask)
    {
        try
        {
            var psi = new ProcessStartInfo(exe, ask) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            Process? started;
            lock (swap) { started = Process.Start(psi); if (started is not null) live.Add(started); }
            using var p = started;
            if (p is null) return null;
            var line = p.StandardOutput.ReadLineAsync();
            _ = p.StandardError.ReadToEndAsync();
            if (!line.Wait(5000)) { Kill(p); return null; }
            p.WaitForExit(2000); Kill(p);
            return line.Result?.Trim();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or AggregateException) { return null; }
    }

    private static string? Find(string exe, string? beside, params string[] first)
    {
        foreach (var dir in first.Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)))
        {
            try
            {
                var p = Path.Combine(dir.Trim(), exe);
                // More than a few bytes: a download that was cut short does not count as the program.
                if (File.Exists(p) && (beside is null || File.Exists(Path.Combine(dir.Trim(), beside)))) return p;
            }
            catch (ArgumentException) { }
        }
        return null;
    }

    public static Process Start(IEnumerable<string> args)
    {
        Look();
        lock (swap)
        {
            var psi = new ProcessStartInfo(ytDlp is { } exe && File.Exists(exe) ? exe : throw new EngineException("The download engine (yt-dlp) is missing."))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            };
            psi.Environment["PYTHONUTF8"] = "1";
            psi.Environment["PYTHONIOENCODING"] = "utf-8";
            foreach (var a in (string[])["--ignore-config", "--color", "never", "--no-warnings", "--encoding", "utf-8"]) psi.ArgumentList.Add(a);
            if (ffmpegDir is not null) { psi.ArgumentList.Add("--ffmpeg-location"); psi.ArgumentList.Add(ffmpegDir); }
            if (deno is not null) { psi.ArgumentList.Add("--js-runtimes"); psi.ArgumentList.Add("deno:" + deno); }
            foreach (var a in args) psi.ArgumentList.Add(a);
            var p = Process.Start(psi) ?? throw new EngineException("The download engine couldn’t start.");
            Jobs.Adopt(p);
            live.Add(p);
            return p;
        }
    }

    /// <summary>Starts a program of another kind. Never at the same moment as any other start, so what one is meant to inherit the other does not.</summary>
    public static Process? StartQuiet(Func<Process?> start, Action? after = null) { lock (swap) { try { return start(); } finally { after?.Invoke(); } } }
    public static Process? StartQuiet(ProcessStartInfo psi) => StartQuiet(() => Process.Start(psi));

    public static void Kill(Process? p)
    {
        try { if (p is { HasExited: false }) p.Kill(entireProcessTree: true); }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException or AggregateException) { }
    }

    /// <summary>Runs yt-dlp to the end and hands back what it printed.</summary>
    public static async Task<(int Code, string Out, string Err)> RunAsync(IEnumerable<string> args, CancellationToken ct = default)
    {
        using var p = Start(args);
        try
        {
            var err = p.StandardError.ReadToEndAsync(ct);
            string text = await p.StandardOutput.ReadToEndAsync(ct);
            await p.WaitForExitAsync(ct);
            return (p.ExitCode, text, await err);
        }
        catch (Exception) { Kill(p); throw; }
    }

    // ---- reading a link -------------------------------------------------------------------------------------------

    /// <summary>Reads a link: title, length, picture, and which sizes exist.</summary>
    public static async Task<VideoInfo> ProbeAsync(string url, CancellationToken ct, bool signIn = false, string? with = null)
    {
        Directory.CreateDirectory(CacheDir);
        string file = Path.Combine(CacheDir, Guid.NewGuid().ToString("N") + ".json");
        string? cookies = null;
        string source = with ?? SignIn;
        try
        {
            // One sign-in from start to end: the one chosen when the read began, whatever is chosen meanwhile. Preparing it
            // touches the disk (a cookies file can be on a share that is gone), so not on the window's thread.
            string[] sign = [];
            if (signIn)
            {
                await SignInReady(source, url, ct);
                (sign, cookies) = await Task.Run(() => (CookieArgs(source, url, out string? c), c));
                ct.ThrowIfCancellationRequested();
                if (sign.Length == 0) throw new SignInTrouble(SignInTrouble.Unusable);
            }
            using var p = Start([.. sign, "-J", "--flat-playlist", "--no-playlist", "--", url]);
            Using(cookies, p);
            string errors;
            try
            {
                var err = p.StandardError.ReadToEndAsync(ct);
                await using (var to = File.Create(file)) await p.StandardOutput.BaseStream.CopyToAsync(to, ct);
                await p.WaitForExitAsync(ct);
                errors = await err;
            }
            // Whatever stops the read (a new link, a full drive), the engine is stopped with it and its half-file removed.
            catch (Exception) { Kill(p); TryDelete(file); throw; }
            if (p.ExitCode != 0 || new FileInfo(file).Length < 2) { TryDelete(file); string? raw = FirstThat(errors, WantsSignIn) ?? LastError(errors); if (source != SignIn && (WantsSignIn(raw) || CookieTrouble(raw))) throw new EngineException(OtherSignIn, raw); throw new EngineException(Plain(raw), raw); }
            try
            {
                var info = await Task.Run(() => Parse(file, url), ct);
                if (info.NotMedia) { TryDelete(file); throw new EngineException(NotMediaText); }
                info.SignIn = signIn; info.SignSource = signIn ? source : "";
                // A playlist's details are not reused. Nor are details read while signed in: they can carry the session
                // inside them, and must not outlive the run or a later "Off" in Settings. The download reads the page again.
                if (info.IsPlaylist || signIn) TryDelete(file); else info.InfoFile = file;
                return info;
            }
            catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { TryDelete(file); throw new EngineException("Couldn’t read that link."); }
            catch (OperationCanceledException) { TryDelete(file); throw; }
        }
        finally { Done(cookies); }
    }

    private static VideoInfo Parse(string file, string url)
    {
        using var stream = File.OpenRead(file);
        using var doc = JsonDocument.Parse(stream);
        var root = doc.RootElement;
        var info = new VideoInfo
        {
            Url = url,
            Title = Str(root, "title") ?? "Untitled",
            By = Str(root, "channel") ?? Str(root, "uploader") ?? Str(root, "playlist_uploader") ?? "",
            ThumbUrl = Str(root, "thumbnail") ?? "",
            Site = Str(root, "extractor_key") ?? Str(root, "extractor") ?? "",
            Duration = Num(root, "duration"),
        };
        // A link straight to a file: yt-dlp takes anything, and marks what it cannot name as a kind of video or sound.
        info.NotMedia = root.TryGetProperty("direct", out var direct) && direct.ValueKind == JsonValueKind.True && Str(root, "ext") == NotMediaExt;
        if (Str(root, "_type") == "playlist")
        {
            info.IsPlaylist = true;
            info.ListId = Str(root, "id") is { Length: > 0 } listId ? (Str(root, "extractor_key") ?? "") + "-" + listId : null;
            info.Count = (int)Num(root, "playlist_count");
            if (root.TryGetProperty("entries", out var entries) && entries.ValueKind == JsonValueKind.Array)
            {
                if (info.Count == 0) info.Count = entries.GetArrayLength();
                foreach (var entry in entries.EnumerateArray())
                {
                    info.Entries.Add((Str(entry, "id") ?? "", Str(entry, "title") ?? "Untitled", Num(entry, "duration")));
                    if (Str(entry, "_type") == "playlist" || Str(entry, "ie_key") == "YoutubeTab") info.Nested = true;
                }
                // A playlist has no picture of its own; the first video's small one stands in.
                if (info.ThumbUrl.Length == 0 && entries.GetArrayLength() > 0 && entries[0].TryGetProperty("thumbnails", out var thumbs) && thumbs.ValueKind == JsonValueKind.Array && thumbs.GetArrayLength() > 0)
                    info.ThumbUrl = Str(thumbs[thumbs.GetArrayLength() - 1], "url") ?? "";
            }
            return info;
        }
        // A site's own video id; a plain file link has none worth the name (the engine makes one from the file's name).
        info.VideoKey = Str(root, "id") is { Length: > 0 } vid && Str(root, "extractor_key") is { Length: > 0 } site && site != "Generic" ? site + "-" + vid : null;
        ReadSubs(root, info);
        info.HasSubs = info.SubLangs.Count > 0;
        if (root.TryGetProperty("formats", out var formats) && formats.ValueKind == JsonValueKind.Array)
            foreach (var f in formats.EnumerateArray())
            {
                string v = Str(f, "vcodec") ?? "none", a = Str(f, "acodec") ?? "none";
                long bytes = (long)Num(f, "filesize");
                // A size the site stated outright beats one worked out from a bitrate, which often runs high.
                bool exact = bytes > 0;
                if (bytes == 0) bytes = (long)Num(f, "filesize_approx");
                if (bytes == 0) bytes = (long)(Num(f, "tbr") * 125 * info.Duration);
                int height = (int)Num(f, "height");
                if (v != "none" && height > 0) info.Video.Add((height, bytes, Kinds.Of(v), exact, Num(f, "fps"), a != "none"));
                else if (v == "none" && a != "none")
                {
                    info.AudioBytes = Math.Max(info.AudioBytes, bytes);
                    if (a.StartsWith("opus", StringComparison.OrdinalIgnoreCase)) info.OpusBytes = Math.Max(info.OpusBytes, bytes);
                    else if (a.StartsWith("mp4a", StringComparison.OrdinalIgnoreCase) || a.StartsWith("aac", StringComparison.OrdinalIgnoreCase)) info.AacBytes = Math.Max(info.AacBytes, bytes);
                }
            }
        return info;
    }

    /// <summary>Machine-made subtitles worth offering: YouTube translates into about 150 languages, so only the common ones.</summary>
    private static readonly string[] Common = ["en", "es", "fr", "de", "pt", "it", "nl", "pl", "ru", "tr", "ar", "hi", "ja", "ko", "zh-Hans", "zh-Hant"];

    /// <summary>
    /// The site's own subtitles, every one, then the machine-made track in the video's own language and the common
    /// languages machine-made. Live chat is not subtitles.
    /// </summary>
    private static void ReadSubs(JsonElement root, VideoInfo info)
    {
        // Each kind of file of a track carries its name, though not always the first (YouTube's machine-made ones).
        static string Name(JsonProperty lang)
        {
            if (lang.Value.ValueKind == JsonValueKind.Array)
                foreach (var kind in lang.Value.EnumerateArray()) if (Str(kind, "name") is { Length: > 0 } n) return n;
            return lang.Name;
        }
        var own = new List<(string Code, string Name, bool Auto)>();
        if (root.TryGetProperty("subtitles", out var subs) && subs.ValueKind == JsonValueKind.Object)
            foreach (var lang in subs.EnumerateObject())
                if (!lang.Name.StartsWith("live_chat", StringComparison.Ordinal) && lang.Name.Length > 0) own.Add((lang.Name, Name(lang), false));
        info.SubLangs.AddRange(own.OrderBy(o => o.Name, StringComparer.CurrentCultureIgnoreCase));
        if (!root.TryGetProperty("automatic_captions", out var auto) || auto.ValueKind != JsonValueKind.Object) return;
        var made = new List<(string Code, string Name, bool Auto)>();
        string? orig = null;
        foreach (var lang in auto.EnumerateObject())
        {
            string code = lang.Name;
            bool first = code.EndsWith("-orig", StringComparison.Ordinal);
            if (!first && Array.IndexOf(Common, code) < 0) continue;
            // A language the site has its own subtitles in needs no machine-made one beside it.
            string bare = first ? code[..^5] : code;
            if (own.Any(o => o.Code == bare || o.Code.StartsWith(bare + "-", StringComparison.Ordinal))) continue;
            string name = Name(lang);
            if (first) { orig = bare; name = name.Replace(" (Original)", "", StringComparison.Ordinal); }
            made.Add((code, name, true));
        }
        // The video's own language is the same track as its plain machine-made one: offered once, as the original.
        if (orig is not null) made.RemoveAll(m => m.Code == orig);
        // The video's own language first, then the rest in the order of the common list.
        info.SubLangs.AddRange(made.OrderBy(m => m.Code.EndsWith("-orig", StringComparison.Ordinal) ? -1 : Array.IndexOf(Common, m.Code)));
    }
    private static string? Str(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static double Num(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;

    /// <summary>Reads a name the engine printed as JSON text (so a line break or a bar inside it cannot split the record).</summary>
    public static string? Unquote(string json)
    {
        try { using var doc = JsonDocument.Parse(json); return doc.RootElement.ValueKind == JsonValueKind.String ? doc.RootElement.GetString() : null; }
        catch (JsonException) { return null; }
    }

    // ---- downloading ----------------------------------------------------------------------------------------------

    /// <summary>What yt-dlp calls the kind of a file it does not know as video or sound.</summary>
    private const string NotMediaExt = "unknown_video";
    public const string NotMediaText = "That link is a file, not a video or sound. You can download it in your browser.";

    public const string ProgressMark = "GRAB|", TitleMark = "GRABT|", ListMark = "GRABL|", FileMark = "GRABF|", IdMark = "GRABI|";

    /// <summary>The most a download may take of the line, as yt-dlp writes it ("5M" is 5 MB a second); "" for no limit.</summary>
    public static string RateLimit = "";

    /// <summary>
    /// The file's own name, after a list's place number: the title alone, the channel first, or the day it came out
    /// first. Either is left out, with its dash, when the site does not say it.
    /// </summary>
    /// <summary>How many characters of video ids one download names (Windows allows a command line of 32767).</summary>
    public const int MostIdChars = 18000;
    /// <summary>Ids in batches that each fit one download's command line, in order.</summary>
    public static IEnumerable<string[]> Batches(IEnumerable<string> ids)
    {
        var batch = new List<string>(); int chars = 0;
        foreach (string id in ids)
        {
            int cost = Regex.Escape(id).Length + 4;
            if (batch.Count > 0 && chars + cost > MostIdChars) { yield return [.. batch]; batch.Clear(); chars = 0; }
            batch.Add(id); chars += cost;
        }
        if (batch.Count > 0) yield return [.. batch];
    }

    public static string NameFor(string names) => names switch
    {
        "channel" => "%(channel,uploader,creator&{} - |).80B%(title).160B.%(ext)s",
        "date" => "%(upload_date>%Y-%m-%d&{} - |)s%(title).170B.%(ext)s",
        _ => "%(title).180B.%(ext)s",
    };

    /// <summary>The command line for a download. <paramref name="cookies"/> is a private copy of the cookies file, if one was made; delete it when the run ends.</summary>
    public static List<string> DownloadArgs(Request r, string stage, bool useInfo, string signIn, out string? cookies)
    {
        cookies = null;
        var a = new List<string>
        {
            "--newline", "--progress", "--no-simulate", "--no-playlist", "--concurrent-fragments", "4",
            "--progress-template", "download:" + ProgressMark + "%(progress.status)s|%(progress.downloaded_bytes)s|%(progress.total_bytes)s|%(progress.total_bytes_estimate)s|%(progress.speed)s",
            // Names are printed as JSON text, so a title with a line break or a bar in it stays one record.
            "--print", "before_dl:" + TitleMark + "%(playlist_autonumber|0)s|%(n_entries|0)s|%(title)j",
            "--print", "before_dl:" + ListMark + "%(playlist_title|)j",
            "--print", "after_move:" + FileMark + "%(filepath)j",
            // Each video's own id once it is whole, so a list remembers which of its videos have been taken.
            "--print", "after_move:" + IdMark + "%(id)j",
            "-P", stage,
            // One name for everything: a lone video is "Title.mp4"; inside a list each gets its place in the list first
            // ("3 - Title.mp4"), which keeps the order and keeps two videos with one title apart. Whether a link is a
            // list is not always known ahead (links queued unread), so the name works either way.
            "-o", "%(playlist_index&{} - |)s" + NameFor(r.Names),
        };
        // A followed list's videos carry their own id in front while they are in the working folder (it comes off as they
        // land): two videos with one title and one place in the list can never be taken for each other.
        if (r.Marked) a[^1] = "%(id).40B" + IdEnd + "%(playlist_index&{} - |)s" + NameFor(r.Names).Replace(".180B", ".136B").Replace(".160B", ".116B").Replace(".170B", ".126B");
        if (RateLimit.Length > 0) a.AddRange(["--limit-rate", RateLimit]);
        // A later try goes by the ids alone: the places of a list can have shifted since they were picked.
        if (r.Items is { Length: > 0 } && !((r.Got is { Length: > 0 } || r.Again) && r.Ids is { Length: > 0 } picks && picks.Sum(id => id.Length + 4) <= MostIdChars && picks.All(id => id.Length > 0))) a.AddRange(["--playlist-items", r.Items]);
        // The picked videos by their own ids as well (see Request.Ids). Very long lists skip this to keep the command line sane.
        // A link queued unread can turn out to be a plain file (a program, a zip): that is never fetched as if it were
        // a video. Both conditions go in one filter; two separate filters would mean either one is enough.
        string only = "ext!=" + NotMediaExt;
        if (r.Ids is { Length: > 0 } ids && ids.Sum(id => id.Length + 4) <= MostIdChars && ids.All(id => id.Length > 0))
            only += " & id~='^(" + string.Join('|', ids.Select(Regex.Escape)) + ")$'";
        // "Only the new ones" without its ids would be the whole list: never.
        else if (r.Adding) throw new EngineException("Couldn’t pick out the new videos in this list. Paste the list again to get them.");
        // What already came goes by its ids too. There can be more than a command line holds, so then the filter is in a
        // file. (It is one filter: a second one would mean that either is enough.)
        string[] got = [.. (r.Got ?? []).Union(r.Lent ?? [])];
        // So does what an earlier try finished and is still here: its place in the list, and with it its name, can have changed.
        if (r is { Again: true, Playlist: true, Followed: false, IsPart: false }) got = [.. got.Concat(ReadIds(stage).Where(p => File.Exists(Path.Combine(stage, p.Name))).Select(p => p.Id)).Distinct()];
        if (got.Length > 0)
        {
            static string Plain(string id) => Regex.Escape(id).Replace("&", "\\&").Replace("'", "\\'");
            only += " & id!~='^(" + string.Join('|', got.Select(Plain)) + ")$'";
            string file = Path.Combine(stage, FilterFile);
            File.WriteAllText(file, "# coding: utf-8\n--match-filters \"" + only.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"\n");
            a.AddRange(["--config-locations", file]);
        }
        else a.AddRange(["--match-filters", only]);
        // After everything above that can fail: the private copy of a cookies file must not be left behind.
        if (r.SignIn) a.AddRange(CookieArgs(signIn, r.Url, out cookies));
        if (r.Height == 0)
        {
            a.AddRange(["-x", "-f", r.Type switch { "m4a" => "ba[ext=m4a]/ba/b", "opus" => "ba[acodec^=opus]/ba/b", _ => "ba/b" }]);
            // MP3 at the best variable quality, or at the bitrate asked for. The others are taken as the site has them.
            string quality = r.Type == "mp3" && r.Quality is { Length: > 1 } q && q.EndsWith('K') && int.TryParse(q[..^1], out int kbps) && kbps is >= 32 and <= 320 ? q : "0";
            if (r.Type != "orig") a.AddRange(["--audio-format", r.Type, "--audio-quality", quality, "--embed-thumbnail", "--embed-metadata"]);
        }
        else
        {
            bool best = r.Height >= Request.Best;
            string height = best ? "height" : "height:" + r.Height, cap = $"[height<={r.Height}]";
            // A size is a ceiling, not a wish: nothing taller is taken. Only when the site has nothing that small
            // (possible for links queued unread) does the smallest it has stand in.
            a.AddRange(["-f", best ? "bv*+ba/b" : $"bv*{cap}+ba/b{cap}/wv*+ba/w"]);
            // MP4 that plays everywhere: at the size asked for, prefer the picture and sound kinds every player knows,
            // and put the result in an MP4 even when the site hands over one ready-made file of another kind.
            if (r.Type == "mp4") a.AddRange(["-S", height + ",vcodec:h264,acodec:aac", "--merge-output-format", "mp4", "--remux-video", "mp4"]);
            // The smallest file: at the size asked for, the newest picture kind the site has (AV1, then VP9), which is
            // a third to a half smaller than H.264 for the same picture, with Opus sound, in a WebM. A site that has
            // only the older kinds cannot be put in a WebM; there the file stays an MP4.
            else if (r.Type == "webm") a.AddRange(["-S", height + ",vcodec:av01,acodec:opus", "--merge-output-format", "webm/mp4"]);
            else a.AddRange(["-S", height]);
            // The title, the channel, the date and the chapters go into the file, and in an MP4 the cover picture too.
            // (yt-dlp cannot put a picture into a WebM, and with "as the site has it" the kind of file is not known ahead;
            // asking for one where it cannot go fails the whole download.)
            a.AddRange(["--embed-metadata", "--embed-chapters"]);
            if (r.Type == "mp4") a.Add("--embed-thumbnail");
            // Both kinds are asked for (the site's own and machine-made), and "no-keep-subs" has the engine delete them
            // once they are inside the file; otherwise asking for them by name keeps them as loose files beside it.
            if (r.Subs) a.AddRange(["--embed-subs", "--write-subs", "--write-auto-subs", "--sub-langs", SubPattern(r), "--compat-options", "no-keep-subs"]);
            // A WebM holds only one kind of subtitles (WebVTT); any other kind would be left out without a word.
            if (r.Subs && r.Type == "webm") a.AddRange(["--sub-format", "vtt/best", "--convert-subs", "vtt"]);
        }
        // Sponsors are cut from whole videos only: yt-dlp places them on the whole video's timeline, not a part's.
        if (r.Sponsors && !r.IsPart) a.AddRange(["--sponsorblock-remove", "sponsor"]);
        if (r.IsPart && !r.Whole)
        {
            // The engine quiets ffmpeg in this mode; its own progress line (time= and speed=) is the only measure there is.
            a.AddRange(["--downloader-args", "ffmpeg:-stats"]);
            // yt-dlp's speed limit does not reach ffmpeg here. ffmpeg can only be held to a pace against playback, so
            // the limit becomes that: the limit over the part's own bytes a second (known from the read).
            if (RateLimit is { Length: > 1 } cap && double.TryParse(cap[..^1], System.Globalization.CultureInfo.InvariantCulture, out double mb)
                && r.PartLength > 0 && r.ExpectBytes > 0)
            {
                double pace = Math.Max(0.05, mb * (1 << 20) / (r.ExpectBytes / r.PartLength));
                a.AddRange(["--downloader-args", "ffmpeg_i:-readrate " + pace.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)]);
            }
            a.AddRange(["--download-sections", $"*{r.Start:0.##}-{(r.End > 0 ? r.End.ToString("0.##") : "inf")}"]);
            // A cut at the exact second means making the picture anew around the cut. For the smallest-file kinds that
            // is far too slow (measured on a five-minute part: a quarter of it made in over two minutes, against the
            // whole of it in three when copied), so there the part is copied as it is and starts at the picture's
            // nearest whole frame before the mark, a few seconds early at most.
            if (r.Height == 0 || r.Type != "webm") a.Add("--force-keyframes-at-cuts");
        }
        if (useInfo && r.InfoFile is not null) a.AddRange(["--load-info-json", r.InfoFile]);
        else a.AddRange(["--", r.Url]);
        return a;
    }

    /// <summary>
    /// Which subtitles to take, as yt-dlp's list of patterns. One video read ahead: the very track picked. A list or a
    /// link queued unread: the language in any of its kinds ("es", "es-419", the machine-made one).
    /// </summary>
    public static string SubPattern(Request r)
    {
        // YouTube names some tracks with a tail of its own ("it-_0blXBczMBo"), in which an underscore can stand too.
        string code = r.SubLang is { Length: > 0 } c && c.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_') ? c : "en";
        if (r.SubExact) return code;
        string bare = code.EndsWith("-orig", StringComparison.Ordinal) ? code[..^5] : code.Split('-')[0];
        return bare + ".*," + bare;
    }

    // ---- cutting a part out of a whole download --------------------------------------------------------------------

    private const string CutDir = ".cut";

    /// <summary>
    /// Cuts the part asked for out of a whole download, in the download's working folder, and returns the clip. An
    /// MP4's picture is made anew around the cut so it starts on the exact second (measured: 28 s for five minutes of
    /// 720p at 60 frames, where the engine's own way took 163 s, held back by how fast YouTube hands out a part).
    /// Every other kind is copied as it is: sound cuts cleanly anyway, and a WebM's picture starts at its whole frame
    /// just before the mark. The whole video is never changed: the clip is written under .cut and moved, once whole, to
    /// .cut\clip. A finished clip is used as it is; one cut short (a pause, a crash) is simply made again from the whole.
    /// </summary>
    public static async Task<string> CutAsync(Request r, string stage, string file, Action<Process?> running, Action<double> progress, Func<bool> stopped)
    {
        Look();
        if (ffmpegDir is null) throw new EngineException("ffmpeg is missing, so the part couldn’t be cut out.");
        string dir = Path.Combine(stage, CutDir), name = Path.GetFileName(file), clip = Path.Combine(dir, "clip", name), cut = Path.Combine(dir, name);
        if (File.Exists(clip)) { progress(1); return clip; }
        Directory.CreateDirectory(dir);
        var psi = new ProcessStartInfo(Path.Combine(ffmpegDir, "ffmpeg.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var a = new List<string> { "-hide_banner", "-nostdin", "-nostats", "-v", "error", "-y", "-progress", "pipe:1", "-ss", r.Start.ToString("0.###", inv) };
        if (r.End > 0) a.AddRange(["-to", r.End.ToString("0.###", inv)]);
        a.AddRange(["-i", file, "-map", "0", "-c", "copy"]);
        // "V" is the picture itself, not a cover picture that rides along (that one is copied as it is).
        bool make = r.Height > 0 && r.Type == "mp4" && Path.GetExtension(file).Equals(".mp4", StringComparison.OrdinalIgnoreCase);
        if (make) a.AddRange(["-c:V", "libx264", "-preset", "veryfast", "-crf", "20"]);
        // The length again on the way out: ffmpeg trims the chapters to what is written, not to what was read.
        if (r.End > 0) a.AddRange(["-t", Math.Max(0.001, r.End - r.Start).ToString("0.###", inv)]);
        a.Add(cut);
        foreach (var x in a) psi.ArgumentList.Add(x);
        double length = Math.Max(0.5, r.PartLength);
        Process? started;
        lock (swap) { started = Process.Start(psi); if (started is not null) live.Add(started); }
        using var p = started ?? throw new EngineException("ffmpeg couldn’t start.");
        Jobs.Adopt(p);
        running(p);
        // A pause or cancel that came in just before the cut started stops it at once.
        if (stopped()) Kill(p);
        string? error = null;
        try
        {
            var errors = Task.Run(async () => { while (await p.StandardError.ReadLineAsync() is { } l) if (l.Trim().Length > 0) error ??= l.Trim(); });
            while (await p.StandardOutput.ReadLineAsync() is { } line)
                if (line.StartsWith("out_time_us=", StringComparison.Ordinal) && long.TryParse(line.AsSpan(12), out long us) && us > 0)
                    progress(Math.Clamp(us / 1e6 / length, 0, 1));
            await errors; await p.WaitForExitAsync();
        }
        finally { running(null); Kill(p); }
        if (p.ExitCode != 0 || !File.Exists(cut) || new FileInfo(cut).Length == 0)
        {
            TryDelete(cut);
            throw new CutException("Couldn’t cut out the part" + (error is null ? "." : ": " + (error.Length > 120 ? error[..120] + "…" : error)));
        }
        Directory.CreateDirectory(Path.GetDirectoryName(clip)!);
        File.Move(cut, clip, true);
        progress(1);
        return clip;
    }

    public static string? LastError(string errors)
    {
        string? last = null;
        foreach (var line in errors.Split('\n')) if (line.StartsWith("ERROR", StringComparison.Ordinal)) last = line.Trim();
        return last;
    }
    private static string? FirstThat(string errors, Func<string?, bool> test)
    {
        foreach (var line in errors.Split('\n')) if (line.StartsWith("ERROR", StringComparison.Ordinal) && test(line)) return line.Trim();
        return null;
    }

    /// <summary>
    /// Whether a failure could be the engine's own, the kind a newer yt-dlp fixes when a site has changed. Not when the
    /// reason is plainly the user's or the video's: a sign-in, a private or removed video, a full drive, no connection,
    /// a file that is not a video, a missing helper.
    /// </summary>
    public static bool MaybeEngine(string? error)
    {
        if (string.IsNullOrWhiteSpace(error) || error == NotMediaText || WantsSignIn(error) || CookieTrouble(error)) return false;
        bool Has(string s) => error.Contains(s, StringComparison.OrdinalIgnoreCase);
        return !(Has("Private video") || Has("Video unavailable") || Has("has been removed") || Has("not available") || Has("No space left") || Has("drive is full")
            || Has("getaddrinfo") || Has("timed out") || Has("Temporary failure") || Has("Couldn’t reach") || Has("Couldn’t write") || Has("HTTP Error 404") || Has("HTTP Error 410")
            || Has("HTTP Error 429") || Has("is missing") || Has("couldn’t start") || Has("Canceled") || Has("copyright") || Has("live event will begin") || Has("Premieres in"));
    }

    /// <summary>Whether a failed try that used saved link details is worth one fresh try: only when the details look stale.</summary>
    public static bool LooksStale(string? error) => error is not null && (error.Contains("HTTP Error", StringComparison.OrdinalIgnoreCase)
        || error.Contains("Unable to download", StringComparison.OrdinalIgnoreCase) || error.Contains("fragment", StringComparison.OrdinalIgnoreCase)
        || error.Contains("expired", StringComparison.OrdinalIgnoreCase) || error.Contains("info", StringComparison.OrdinalIgnoreCase));

    /// <summary>Turns yt-dlp's error line into a sentence for a person.</summary>
    public static string Plain(string? error)
    {
        if (string.IsNullOrWhiteSpace(error)) return "Something went wrong, and the download engine didn’t say what.";
        bool Has(string s) => error.Contains(s, StringComparison.OrdinalIgnoreCase);
        if (Has("Unsupported URL") || Has("is not a valid URL")) return "This site or link isn’t supported.";
        if (SignInTrouble.Is(error)) return error;
        if (SignIn.Length > 0 && CookieTrouble(error)) return $"Couldn’t read your sign-in from {SignInName}.";
        if (WantsSignIn(error)) return SignIn.Length == 0 || OwnBrowser.Is(SignIn) ? "You need to be signed in for this one. Paste its link above to sign in."
            : SignIn.StartsWith("file:", StringComparison.Ordinal) ? "The site still wants you signed in. Save a new cookies file over the old one."
            : $"The site still wants you signed in. Sign in to it in {(MyBrowser.Is(SignIn) || OwnBrowser.Is(SignIn) ? MyBrowser.Named(SignIn) : SignInName)}.";
        if (Has("Private video")) return "This video is private.";
        if (Has("Video unavailable") || Has("has been removed") || Has("not available")) return "This video isn’t available.";
        if (Has("HTTP Error 404") || Has("HTTP Error 410")) return "There’s nothing at that link.";
        if (Has("HTTP Error 403")) return "The site refused the request.";
        if (Has("getaddrinfo") || Has("timed out") || Has("Unable to download webpage") || Has("Connection") || Has("Temporary failure")) return "Couldn’t reach the site. Check your connection and try again.";
        if (Has("ffmpeg") && Has("not found")) return "ffmpeg is missing, so the file couldn’t be finished.";
        if (Has("No space left")) return "The drive is full.";
        if (Has("HTTP Error 429")) return "The site is turning requests away right now. Try again in a while.";
        // "ERROR: [youtube] abc123: Some reason" -> "Some reason"
        string text = error.StartsWith("ERROR:", StringComparison.Ordinal) ? error[6..].Trim() : error;
        if (text.StartsWith('[') && text.IndexOf("]: ", StringComparison.Ordinal) is > 0 and var end) text = text[(end + 3)..];
        else if (text.StartsWith('[') && text.IndexOf(": ", StringComparison.Ordinal) is > 0 and var colon) text = text[(colon + 2)..];
        int stop = text.IndexOfAny(['\r', '\n']);
        if (stop > 0) text = text[..stop];
        return text.Length > 160 ? text[..160] + "…" : text;
    }

    // ---- getting and renewing the engine --------------------------------------------------------------------------

    private static Task? installing, installingFfmpeg, installingDeno;
    private static readonly object installs = new();

    /// <summary>
    /// Fetches yt-dlp from its makers, or replaces it with their newest. Everyone who asks while one fetch is under way
    /// shares it. The engine in place stays usable throughout: the new one is downloaded and unpacked beside it, checked,
    /// and only then swapped in, in a moment during which nothing can start the engine. If the swap cannot finish (the
    /// engine is running), the old one is put back.
    /// </summary>
    public static Task InstallAsync()
    {
        lock (installs) return installing is { IsCompleted: false } ? installing : installing = Task.Run(async () =>
        {
            MustBeOwnFolder();
            Directory.CreateDirectory(BinDir);
            string zip = Path.Combine(BinDir, "yt-dlp.zip.part"), fresh = YtDlpDir + ".new", old = YtDlpDir + ".old";
            Fresh(zip);
            using (var limit = new CancellationTokenSource(TimeSpan.FromMinutes(10))) await Fetch(YtDlpDownload, zip, null, limit.Token);
            if (Directory.Exists(fresh)) Directory.Delete(fresh, true);
            ZipFile.ExtractToDirectory(zip, fresh);
            TryDelete(zip);
            string exe = Path.Combine(fresh, "yt-dlp.exe");
            if (!File.Exists(exe) || new FileInfo(exe).Length < 1 << 20) { Directory.Delete(fresh, true); throw new IOException("yt-dlp wasn’t in the download."); }
            lock (swap)
            {
                MustBeQuiet("The engine");
                if (Directory.Exists(old)) Directory.Delete(old, true);
                bool had = Directory.Exists(YtDlpDir);
                // If the engine is running, Windows refuses this move and nothing has changed.
                if (had) Directory.Move(YtDlpDir, old);
                try { Directory.Move(fresh, YtDlpDir); }
                catch (Exception) { if (had && !Directory.Exists(YtDlpDir)) Directory.Move(old, YtDlpDir); throw; }
                looked = false;
            }
            try { if (Directory.Exists(old)) Directory.Delete(old, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            TryDelete(Path.Combine(BinDir, "yt-dlp.exe"));   // the older single-file build, now unused
        });
    }

    /// <summary>
    /// Fetches ffmpeg and ffprobe for a PC that has neither. A big download (well over 100 MB), so it reports how far
    /// along it is. Both are unpacked under other names, checked, and only then given their real names together, so a
    /// download cut short can never leave half a program that looks whole.
    /// </summary>
    public static Task InstallFfmpegAsync(IProgress<double>? progress)
    {
        lock (installs) return installingFfmpeg is { IsCompleted: false } ? installingFfmpeg : installingFfmpeg = Task.Run(async () =>
        {
            MustBeOwnFolder();
            Directory.CreateDirectory(BinDir);
            string zip = Path.Combine(BinDir, "ffmpeg.zip.part");
            string[] names = ["ffmpeg.exe", "ffprobe.exe"];
            Fresh(zip); foreach (string n in names) Fresh(Path.Combine(BinDir, n + ".new"));
            using (var limit = new CancellationTokenSource(TimeSpan.FromMinutes(30))) await Fetch(FfmpegDownload, zip, progress, limit.Token);
            try
            {
                using (var archive = ZipFile.OpenRead(zip))
                    foreach (var entry in archive.Entries)
                        if (names.Contains(entry.Name)) entry.ExtractToFile(Path.Combine(BinDir, entry.Name + ".new"), false);
                if (names.Any(n => !File.Exists(Path.Combine(BinDir, n + ".new")) || new FileInfo(Path.Combine(BinDir, n + ".new")).Length < 1 << 20))
                    throw new IOException("ffmpeg wasn’t in the download.");
                // The two go in together or not at all: an ffmpeg and ffprobe of different builds are never left side by side.
                lock (swap)
                {
                    MustBeQuiet("ffmpeg");
                    try
                    {
                        foreach (string n in names) if (File.Exists(Path.Combine(BinDir, n))) File.Move(Path.Combine(BinDir, n), Path.Combine(BinDir, n + ".old"), true);
                        foreach (string n in names) File.Move(Path.Combine(BinDir, n + ".new"), Path.Combine(BinDir, n), true);
                    }
                    catch (Exception)
                    {
                        foreach (string n in names) if (File.Exists(Path.Combine(BinDir, n + ".old"))) File.Move(Path.Combine(BinDir, n + ".old"), Path.Combine(BinDir, n), true);
                        throw;
                    }
                    looked = false;
                }
            }
            finally
            {
                TryDelete(zip);
                // An old copy is let go only once a working one is in its place.
                foreach (string n in names) { TryDelete(Path.Combine(BinDir, n + ".new")); if (File.Exists(Path.Combine(BinDir, n))) TryDelete(Path.Combine(BinDir, n + ".old")); }
            }
        });
    }

    /// <summary>
    /// Fetches deno for a PC that does not have it, from its makers' own releases. It is checked against the checksum
    /// they publish beside it before it is given its real name, so a damaged download is never run.
    /// </summary>
    public static Task InstallDenoAsync(IProgress<double>? progress)
    {
        lock (installs) return installingDeno is { IsCompleted: false } ? installingDeno : installingDeno = Task.Run(async () =>
        {
            MustBeOwnFolder();
            Directory.CreateDirectory(BinDir);
            string zip = Path.Combine(BinDir, "deno.zip.part"), fresh = Path.Combine(BinDir, "deno.exe.new");
            Fresh(zip); Fresh(fresh);
            try
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(15));
                await Fetch(DenoDownload, zip, progress, limit.Token);
                string stated = await Net.Http.GetStringAsync(DenoDownload + ".sha256sum", limit.Token);
                string have;
                await using (var read = File.OpenRead(zip)) have = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(read, limit.Token));
                if (!stated.Contains(have, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The deno download doesn’t match its makers’ checksum.");
                using (var archive = ZipFile.OpenRead(zip))
                    (archive.GetEntry("deno.exe") ?? throw new InvalidDataException("deno wasn’t in the download.")).ExtractToFile(fresh, false);
                if (new FileInfo(fresh).Length < 10 << 20) throw new InvalidDataException("deno wasn’t in the download.");
                lock (swap) { MustBeQuiet("deno"); File.Move(fresh, Path.Combine(BinDir, "deno.exe"), true); looked = false; }
            }
            finally { TryDelete(zip); TryDelete(fresh); }
        });
    }

    private static async Task Fetch(string url, string file, IProgress<double>? progress, CancellationToken ct)
    {
        using var response = await Net.Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        long total = response.Content.Headers.ContentLength ?? 0, done = 0;
        await using var from = await response.Content.ReadAsStreamAsync(ct);
        await using var to = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);   // new, never an old file reopened
        var buffer = new byte[1 << 16]; int n, last = -1;
        while ((n = await from.ReadAsync(buffer, ct)) > 0)
        {
            await to.WriteAsync(buffer.AsMemory(0, n), ct);
            done += n;
            if (progress is not null && total > 0 && (int)(done * 100 / total) is var percent && percent != last) { last = percent; progress.Report(done / (double)total); }
        }
        if (total > 0 && done != total) throw new IOException("The download was cut short.");
    }

    /// <summary>The newest yt-dlp its makers have published, read from where their "latest" page lands.</summary>
    public static Task<string?> LatestVersionAsync() => LatestTagAsync(YtDlpLatest);
    public const string DenoLatest = "https://github.com/denoland/deno/releases/latest";
    /// <summary>The newest deno, as "2.9.8".</summary>
    public static async Task<string?> LatestDenoAsync() => (await LatestTagAsync(DenoLatest))?.TrimStart('v');
    /// <summary>The app's own deno's version ("2.9.8"), or null.</summary>
    public static Task<string?> DenoVersionAsync() => Task.Run(() => DenoPath is { } exe && ToolVersion(exe, "--version") is { } line && line.Split(' ') is { Length: > 1 } words ? words[1] : null);
    /// <summary>ffmpeg's version in a few words: "9.0.2", or for a daily build the day it was made.</summary>
    public static Task<string?> FfmpegVersionAsync() => Task.Run(() =>
    {
        if (FfmpegPath is not { } exe || ToolVersion(exe, "-version") is not { } line) return null;
        string word = line.Split(' ').ElementAtOrDefault(2) ?? "";
        // A daily build names itself by its place in ffmpeg's history ("N-121580-g1234abcd-20261127"); its date says more.
        if (word.StartsWith("N-", StringComparison.Ordinal) || word.Length == 0) return "build of " + Words.Day(File.GetLastWriteTime(exe));
        int dash = word.IndexOf('-');
        return dash > 0 ? word[..dash] : word;
    });
    /// <summary>The app's own ffmpeg is renewed once it is a month old: its makers rebuild it daily, and it is 170 MB.</summary>
    public static bool FfmpegOld => OwnsFfmpeg && FfmpegPath is { } exe && DateTime.Now - File.GetLastWriteTime(exe) > TimeSpan.FromDays(30);

    private static async Task<string?> LatestTagAsync(string url)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var request = new HttpRequestMessage(HttpMethod.Head, url);
        using var response = await Net.Http.SendAsync(request, limit.Token);
        if (!response.IsSuccessStatusCode) return null;
        string? landed = response.RequestMessage?.RequestUri?.AbsolutePath;
        int at = landed?.LastIndexOf("/tag/", StringComparison.Ordinal) ?? -1;
        return at >= 0 ? landed![(at + 5)..].Trim('/') : null;
    }

    public static async Task<string?> VersionAsync()
    {
        if (YtDlp is null) return null;
        // A deadline: an engine that hangs must not hold up whatever is waiting on its answer.
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var (code, text, _) = await RunAsync(["--version"], limit.Token);
        return code == 0 ? text.Trim() : null;
    }

    // ---- where a download's files live ---------------------------------------------------------------------------

    public const string StagePrefix = ".grabbing-";
    private const string StageMark = ".the-grabber";

    /// <summary>
    /// A download's own working folder: hidden, inside the folder its file will end up in, named with the download's
    /// whole id and holding a small marker file with that id. The path is always worked out from those two, never
    /// taken on trust from the saved list.
    /// </summary>
    public static string StagePath(Request r, string id) => Path.Combine(Path.GetFullPath(r.Dir), StagePrefix + id);

    /// <summary>
    /// True only for a folder this app made for this very download: the expected name in the expected place, a real
    /// folder (not a link to somewhere else), with the marker inside. Anything else is left strictly alone.
    /// </summary>
    public static bool OwnsStage(Request r, string id)
    {
        try
        {
            var stage = new DirectoryInfo(StagePath(r, id));
            if (!stage.Exists || stage.Attributes.HasFlag(FileAttributes.ReparsePoint) || stage.LinkTarget is not null) return false;
            string mark = Path.Combine(stage.FullName, StageMark);
            return File.Exists(mark) && File.ReadAllText(mark).Trim() == id;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    /// <summary>Makes the working folder, or takes up the one this download left when it was paused. Returns its path.</summary>
    public static string MakeStage(Request r, string id)
    {
        string stage = StagePath(r, id);
        if (Directory.Exists(stage))
        {
            if (OwnsStage(r, id)) return stage;
            throw new IOException("Another folder already has the name this download needs for its temporary files.");
        }
        var made = Directory.CreateDirectory(stage);
        File.WriteAllText(Path.Combine(stage, StageMark), id);
        try { made.Attributes |= FileAttributes.Hidden; } catch (IOException) { }
        return stage;
    }

    /// <summary>Removes a download's working folder and what is in it, once it is proven to be that. True when nothing is left to remove.</summary>
    public static bool DeleteStage(Request r, string id)
    {
        if (!Directory.Exists(StagePath(r, id)))
        {
            // Gone, or only out of reach? With the drive unplugged or the share offline the folder is still there,
            // waiting; the cleanup stays owed until the place can be looked at.
            try { return Path.GetPathRoot(Path.GetFullPath(r.Dir)) is { Length: > 0 } drive && Directory.Exists(drive); }
            catch (Exception e) when (e is IOException or ArgumentException or NotSupportedException or UnauthorizedAccessException) { return false; }
        }
        if (!OwnsStage(r, id)) return true;   // not ours: nothing for us to do, and nothing we will touch
        for (int attempt = 0; attempt < 8; attempt++)
        {
            try { Directory.Delete(StagePath(r, id), true); return true; }
            // A just-stopped engine can hold its files a moment longer.
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(250); }
        }
        return false;
    }

    private static bool Leftover(string path) => path.EndsWith(".part", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".ytdl", StringComparison.OrdinalIgnoreCase)
        || Path.GetFileName(path).ToLowerInvariant() is StageMark or IdsFile or GotFile or FilterFile;

    /// <summary>In a working folder: each finished video's id and file name, kept across pauses (see MainViewModel.Run).</summary>
    public const string IdsFile = ".ids";
    /// <summary>In a working folder: the ids of a list's videos that are already in its folder, each with that folder.</summary>
    private const string GotFile = ".got", FilterFile = ".filter";
    /// <summary>Noted the moment a video has landed, so an app lost just then does not bring it a second time.</summary>
    public static void NoteGot(string stage, string id, string place)
    {
        try { File.AppendAllLines(Path.Combine(stage, GotFile), [id + "\t" + place]); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
    public static List<(string Id, string Place)> ReadGot(string stage)
    {
        var got = new List<(string, string)>();
        try { foreach (string line in File.ReadLines(Path.Combine(stage, GotFile))) if (line.Split('\t', 2) is [{ Length: > 0 } id, { Length: > 0 } place]) got.Add((id, place)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return got;
    }
    /// <summary>What ends the id in front of a followed list's file in the working folder.</summary>
    private const string IdEnd = "~~";
    /// <summary>The name such a file gets where it lands.</summary>
    private static string Bare(string name) => name.IndexOf(IdEnd, StringComparison.Ordinal) is > 0 and <= 40 and var at ? name[(at + IdEnd.Length)..] : name;
    /// <summary>The (id, file name) pairs a download has noted in its working folder.</summary>
    public static List<(string Id, string Name)> ReadIds(string stage, bool must = false)
    {
        var pairs = new List<(string, string)>();
        try { foreach (string line in File.ReadLines(Path.Combine(stage, IdsFile))) if (line.Split('\t', 2) is [{ Length: > 0 } id, { Length: > 0 } name]) pairs.Add((id, name)); }
        // (With "must", only a file that is not there says that nothing was finished; one that cannot be read is trouble.)
        catch (Exception e) when ((e is IOException or UnauthorizedAccessException) && (!must || e is FileNotFoundException or DirectoryNotFoundException)) { }
        return pairs;
    }
    public static void NoteIds(string stage, IEnumerable<(string Id, string Name)> pairs)
    {
        var lines = pairs.Select(p => p.Id + "\t" + p.Name).ToList();
        if (lines.Count == 0) return;
        try { File.AppendAllLines(Path.Combine(stage, IdsFile), lines); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// A finished download leaves its working folder: what was made there moves beside the user's other files under a
    /// name that is free ("Title (2).mp4" when "Title.mp4" is taken), so nothing already there is touched or mistaken
    /// for it. A list's videos stay together: the working folder itself becomes the list's folder, in one step.
    /// <paramref name="stop"/> is asked once, just before anything is made visible; after that the delivery is carried through.
    /// Returns what to open, or an error when nothing was made.
    /// </summary>
    public static (string? File, long Bytes, string? Error) Deliver(Request r, string id, string? announced, string? listName, Func<bool> stop, List<(string From, string To)> moved, HashSet<string>? only = null, Action<string, string>? landed = null, string? into = null, bool keep = false)
    {
        const string nothing = "The download engine finished, but there’s no file.";
        if (!OwnsStage(r, id)) return (null, 0, nothing);
        string stage = StagePath(r, id);
        // With "only", just the files the engine finished and named: what a failed video left half-made is not delivered.
        var made = Directory.EnumerateFiles(stage).Where(f => !Leftover(f) && (only is null || only.Contains(Path.GetFileName(f)))).ToList();
        if (made.Count == 0) return (null, 0, nothing);
        Directory.CreateDirectory(r.Dir);
        if (stop()) return (null, 0, "Canceled.");

        if (listName is not null)
        {
            string target = Path.Combine(r.Dir, Clean(listName));
            // A followed list's videos, and those of a list that did not all come, leave one by one, each noted the moment
            // it has landed, and only those the engine finished: whatever a failed video left half-made stays behind in
            // the working folder. It goes with that folder, or (keep) waits there for the next try to carry on from.
            if (only is not null)
            {
                bool fresh = false;   // (an empty folder is the only kind Directory.Delete takes)
                string New() { fresh = true; return NewFolder(target); }
                string place = into is not null && TryFolder(into, r.Dir) is { } own ? own : r.AddTo is { } before && TryFolder(before, r.Dir) is { } known ? known : New();
                // A folder just made for nothing (the first file could not be moved) does not stay: the next try would make "(2)".
                try
                {
                    foreach (string from in made)
                    {
                        // A later try, and the very file is there already (another row of this list brought it meanwhile): no "(2)" of it.
                        if (into is not null && Twin(from, place) is { } twin) { File.Delete(from); lock (moved) moved.Add((Path.GetFileName(from), twin)); landed?.Invoke(Path.GetFileName(from), place); continue; }
                        string to = MoveFree(from, Path.Combine(place, r.Marked ? Bare(Path.GetFileName(from)) : Path.GetFileName(from)), folder: false);
                        lock (moved) moved.Add((Path.GetFileName(from), to));
                        landed?.Invoke(Path.GetFileName(from), place);
                    }
                }
                catch (Exception) when (fresh) { try { Directory.Delete(place); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } throw; }
                if (!keep) DeleteStage(r, id);
                return (place, 0, null);
            }
            // The new videos of a list taken before go in beside the old ones, each under a free name: only into the
            // very folder this list went to last time (remembered, not guessed from the title), and only when it is a
            // real folder right inside the one chosen to save to.
            if (r.Adding && r.AddTo is { } addTo && TryFolder(addTo, r.Dir) is { } there)
            {
                foreach (string from in made) { string to = MoveFree(from, Path.Combine(there, Path.GetFileName(from)), folder: false); lock (moved) moved.Add((Path.GetFileName(from), to)); }
                DeleteStage(r, id);
                return (there, 0, null);
            }
            // The app's own small files go only once the folder has its new name: if it cannot be renamed (something holds
            // it open), it is still a working folder that Try again takes up.
            string home = MoveFree(stage, target, folder: true);
            foreach (string junk in Directory.EnumerateFiles(home).Where(Leftover)) TryDelete(junk);
            lock (moved) foreach (string from in made) moved.Add((Path.GetFileName(from), Path.Combine(home, Path.GetFileName(from))));
            try { new DirectoryInfo(home).Attributes &= ~FileAttributes.Hidden; } catch (IOException) { }
            return (home, 0, null);
        }

        string? main = null, largest = null; long most = -1;
        foreach (string from in made)
        {
            string to = MoveFree(from, Path.Combine(r.Dir, Path.GetFileName(from)), folder: false);
            long size = new FileInfo(to).Length;
            if (size > most) { most = size; largest = to; }
            if (announced is not null && string.Equals(Path.GetFileName(announced), Path.GetFileName(from), StringComparison.OrdinalIgnoreCase)) main = to;
        }
        DeleteStage(r, id);
        // Several loose files with no list behind them: the folder is the thing to open.
        if (made.Count > 1) return (r.Dir, 0, null);
        main ??= largest;
        return (main, main is not null && File.Exists(main) ? new FileInfo(main).Length : 0, null);
    }

    /// <summary>The same file where it is to land: under its own name or the free name it got there ("Title (2).mp4").</summary>
    private static string? Twin(string from, string place)
    {
        string stem = Path.GetFileNameWithoutExtension(from), ext = Path.GetExtension(from);
        try
        {
            return Directory.EnumerateFiles(place).FirstOrDefault(f => string.Equals(Path.GetExtension(f), ext, StringComparison.OrdinalIgnoreCase)
                && Path.GetFileNameWithoutExtension(f) is var name && name.StartsWith(stem, StringComparison.OrdinalIgnoreCase)
                && Regex.IsMatch(name[stem.Length..], @"^( \(\d+\))?$") && Same(from, f));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Two files with the very same contents.</summary>
    private static bool Same(string one, string two)
    {
        try
        {
            if (!File.Exists(two) || new FileInfo(one).Length != new FileInfo(two).Length) return false;
            using var a = File.OpenRead(one); using var b = File.OpenRead(two);
            byte[] x = new byte[1 << 16], y = new byte[1 << 16];
            for (int n; (n = a.ReadAtLeast(x, x.Length, throwOnEndOfStream: false)) > 0;)
                if (b.ReadAtLeast(y, y.Length, throwOnEndOfStream: false) != n || !x.AsSpan(0, n).SequenceEqual(y.AsSpan(0, n))) return false;
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Makes a folder under the wanted name, or the next free one.</summary>
    private static string NewFolder(string wanted)
    {
        for (int n = 1; ; n++)
        {
            string to = n == 1 ? wanted : $"{wanted} ({n})";
            if (!File.Exists(to) && !Directory.Exists(to)) return Directory.CreateDirectory(to).FullName;
        }
    }

    private static string? TryFolder(string folder, string parent)
    {
        try
        {
            var d = new DirectoryInfo(Path.GetFullPath(folder));
            if (!d.Exists || d.Attributes.HasFlag(FileAttributes.ReparsePoint) || d.LinkTarget is not null) return null;
            return string.Equals(d.Parent?.FullName.TrimEnd('\\'), Path.GetFullPath(parent).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ? d.FullName : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    /// <summary>A part cut here: only the clip leaves the working folder (the whole video it came from stays behind and goes with it).</summary>
    public static (string? File, long Bytes, string? Error) DeliverClip(Request r, string id, string clip, Func<bool> stop)
    {
        if (!OwnsStage(r, id) || !File.Exists(clip)) return (null, 0, "The download engine finished, but there’s no file.");
        Directory.CreateDirectory(r.Dir);
        if (stop()) return (null, 0, "Canceled.");
        string to = MoveFree(clip, Path.Combine(r.Dir, Path.GetFileName(clip)), folder: false);
        DeleteStage(r, id);
        return (to, new FileInfo(to).Length, null);
    }

    /// <summary>Moves to the wanted name, or the next free one. Never onto something that is there: if another download takes the name first, the next is tried.</summary>
    private static string MoveFree(string from, string wanted, bool folder)
    {
        string dir = Path.GetDirectoryName(wanted)!, name = folder ? Path.GetFileName(wanted) : Path.GetFileNameWithoutExtension(wanted), ext = folder ? "" : Path.GetExtension(wanted);
        for (int n = 1; ; n++)
        {
            string to = n == 1 ? wanted : Path.Combine(dir, $"{name} ({n}){ext}");
            if (File.Exists(to) || Directory.Exists(to)) continue;
            try { if (folder) Directory.Move(from, to); else File.Move(from, to, overwrite: false); return to; }
            catch (IOException) when (n < 500 && (File.Exists(to) || Directory.Exists(to))) { }   // taken in the meantime: try the next
        }
    }

    private static readonly string[] Reserved = ["CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"];
    /// <summary>A list's title as a folder name Windows accepts; "Playlist" when nothing usable is left of it.</summary>
    private static string Clean(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        string clean = new string(name.Select(c => Array.IndexOf(bad, c) >= 0 ? ' ' : c).ToArray()).Trim().TrimEnd('.', ' ');
        if (clean.Length > 100) clean = clean[..100].Trim().TrimEnd('.', ' ');
        if (clean.Length == 0) return "Playlist";
        return Reserved.Contains(clean.Split('.')[0], StringComparer.OrdinalIgnoreCase) ? "_" + clean : clean;
    }

    /// <summary>Clears what a crash can leave in the cache: link details no download still needs, and any private copy of a cookies file.</summary>
    public static void SweepCache(HashSet<string> needed, HashSet<string> rows, DateTime before)
    {
        try
        {
            // Small pictures of rows that are no longer in the list (the app was lost between a removal and its cleanup).
            // Only ones from before this start: a download begun a moment ago is writing its own right now.
            if (Directory.Exists(ThumbDir))
                foreach (string file in Directory.EnumerateFiles(ThumbDir, "*.jpg"))
                    if (!rows.Contains(Path.GetFileNameWithoutExtension(file)) && File.GetLastWriteTime(file) < before) TryDelete(file);
            foreach (string file in Directory.EnumerateFiles(CacheDir, "*.json")) if (!needed.Contains(file)) TryDelete(file);
            foreach (string file in Directory.EnumerateFiles(CacheDir, "cookies-*.txt")) TryDelete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public static void TryDelete(string? file)
    {
        try { if (!string.IsNullOrEmpty(file)) File.Delete(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>
/// Ties every engine process to this app: Windows ends them when the app goes, however it goes (closed, crashed, ended
/// from Task Manager). The app also stops them itself on the way out; this is the net under that. It holds from the
/// moment a process is adopted, which is right after it starts.
/// </summary>
internal static partial class Jobs
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Limits
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass, SchedulingClass;
        public ulong Io1, Io2, Io3, Io4, Io5, Io6;
        public nuint ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateJobObjectW")] private static partial nint CreateJobObject(nint attributes, nint name);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetInformationJobObject(nint job, int kind, ref Limits info, uint length);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool AssignProcessToJobObject(nint job, nint process);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool CloseHandle(nint handle);

    private static nint job;
    private static bool tried;
    private static readonly object gate = new();
    /// <summary>False when Windows would not set the job up or take a process into it; the app's own stop on close is then the only guard.</summary>
    public static bool Holding { get; private set; }

    /// <summary>The job, made when first wanted; 0 when Windows would not make it.</summary>
    public static nint Handle
    {
        get
        {
            lock (gate)
            {
                if (!tried)
                {
                    tried = true;
                    nint made = CreateJobObject(0, 0);
                    var limits = new Limits { LimitFlags = 0x2000 };   // end the job's processes when its last handle closes
                    if (made != 0 && SetInformationJobObject(made, 9, ref limits, (uint)Marshal.SizeOf<Limits>())) job = made;
                    else if (made != 0) CloseHandle(made);   // a job without the rule would promise what it cannot keep
                }
            }
            return job;
        }
    }

    public static void Adopt(Process p)
    {
        try
        {
            Holding = Handle != 0 && AssignProcessToJobObject(job, p.Handle);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { Holding = false; }
    }
}

public static class Net
{
    private static HttpClient? http, bare;
    /// <summary>For looking a link up early: keeps no cookies and goes nowhere but the address asked.</summary>
    public static HttpClient Bare => bare ??= new HttpClient(new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false, PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30) }) { Timeout = TimeSpan.FromSeconds(30) };
    /// <summary>Made on first use, so a start with nothing to fetch never loads the network stack.</summary>
    public static HttpClient Http => http ??= new HttpClient(new SocketsHttpHandler { PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30) }) { Timeout = TimeSpan.FromMinutes(5) };
}
