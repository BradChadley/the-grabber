using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace Grabber;

/// <summary>A site signed in to with a browser of the app's own (see OwnBrowser).</summary>
public sealed class SignedIn
{
    public string Site { get; set; } = "";
    public string Browser { get; set; } = "";
    public long When { get; set; }
    /// <summary>A link was read with it: the sign-in is known to work, or did when it was last used.</summary>
    public bool Proven { get; set; }
    /// <summary>Forgotten: never used again, and its folder is removed as soon as it can be.</summary>
    public bool Gone { get; set; }
}

/// <summary>A row under "Sign in with" in Settings.</summary>
public sealed class SignedInRow { public SignedIn Of { get; init; } = new(); public string Name { get; init; } = ""; public string Detail { get; init; } = ""; }

/// <summary>
/// Signing in with Chrome, Edge or Brave. Those lock their sign-ins so that only they can read them, and nothing here
/// gets around that: the user's own browser profile is never opened. Each site gets a small profile of its own in the
/// app's data folder. The user signs in there in an ordinary window of the browser, with nothing watching it, and closes
/// it. Later the browser itself is started on that profile, hidden, and asked for the site's cookies over a private pipe
/// (no port is opened, so no other program can ask). They are kept in memory and written to a file for one run of the
/// engine only.
/// </summary>
public static partial class OwnBrowser
{
    private static readonly (string Name, string Exe, string Folder, string ProgId)[] Kinds =
    [
        ("chrome", "chrome.exe", @"Google\Chrome\Application", "ChromeHTML"),
        ("edge", "msedge.exe", @"Microsoft\Edge\Application", "MSEdgeHTM"),
        ("brave", "brave.exe", @"BraveSoftware\Brave-Browser\Application", "BraveHTML"),
    ];
    public static bool Is(string source) => source is "chrome" or "edge" or "brave";
    public static string Named(string source) => source.Length == 0 ? "" : char.ToUpperInvariant(source[0]) + source[1..];

    // ---- which browsers there are ---------------------------------------------------------------------------------

    private static readonly Dictionary<string, string?> found = [];
    public static string? Exe(string name)
    {
        lock (found) if (found.TryGetValue(name, out var known) && (known is null || File.Exists(known))) return known;
        var kind = Kinds.First(k => k.Name == name);
        string? at = Demo.Checking && Environment.GetEnvironmentVariable("GRAB_MYEXE") is { Length: > 0 } standIn && Path.GetFileName(standIn).Equals(kind.Exe, StringComparison.OrdinalIgnoreCase) && File.Exists(standIn) ? standIn : null;
        if (at is null) try
        {
            foreach (var hive in (RegistryKey[])[Registry.CurrentUser, Registry.LocalMachine])
            {
                using var key = hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths\" + kind.Exe);
                if (key?.GetValue("") is string path && File.Exists(path = path.Trim('"')) && Path.GetFileName(path).Equals(kind.Exe, StringComparison.OrdinalIgnoreCase)) { at = path; break; }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException) { }
        at ??= ((Environment.SpecialFolder[])[Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.LocalApplicationData])
            .Select(f => Path.Combine(Environment.GetFolderPath(f), kind.Folder, kind.Exe)).FirstOrDefault(File.Exists);
        lock (found) found[name] = at;
        return at;
    }
    public static bool Has(string name) => Exe(name) is not null;

    /// <summary>The browser to offer when none was chosen: the one links open in, else the first there is. Null when there is none.</summary>
    public static string? Usual()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice");
            if (key?.GetValue("ProgId") is string id && Kinds.FirstOrDefault(k => id.StartsWith(k.ProgId, StringComparison.OrdinalIgnoreCase)) is { Name: { } name } && Has(name)) return name;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        return Kinds.Select(k => k.Name).FirstOrDefault(Has);
    }

    // ---- sites ----------------------------------------------------------------------------------------------------

    private static readonly Dictionary<string, string> same = new()
    {
        ["youtu.be"] = "youtube.com", ["youtube-nocookie.com"] = "youtube.com", ["redd.it"] = "reddit.com", ["twitter.com"] = "x.com", ["t.co"] = "x.com",
        ["fb.watch"] = "facebook.com", ["fb.com"] = "facebook.com", ["instagr.am"] = "instagram.com", ["dai.ly"] = "dailymotion.com", ["b23.tv"] = "bilibili.com", ["nico.ms"] = "nicovideo.jp",
    };
    private static readonly Dictionary<string, string> names = new()
    {
        ["youtube.com"] = "YouTube", ["reddit.com"] = "Reddit", ["x.com"] = "X", ["facebook.com"] = "Facebook", ["instagram.com"] = "Instagram", ["vimeo.com"] = "Vimeo",
        ["tiktok.com"] = "TikTok", ["twitch.tv"] = "Twitch", ["patreon.com"] = "Patreon", ["dailymotion.com"] = "Dailymotion", ["soundcloud.com"] = "SoundCloud", ["bilibili.com"] = "Bilibili", ["nicovideo.jp"] = "Niconico",
    };
    /// <summary>The site a link is on, as the part of its name a sign-in there covers ("old.reddit.com" and "redd.it" are "reddit.com").</summary>
    public static string Site(string link) => Uri.TryCreate(link, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? SiteOf(uri.IdnHost) : "";
    internal static string SiteOf(string host)
    {
        host = host.Trim('.').ToLowerInvariant();
        var parts = host.Split('.');
        if (parts.Length < 2 || parts.All(p => p.All(char.IsAsciiDigit)) || host.Contains(':')) return host;
        // "example.co.uk" is one name, not a part of "co.uk".
        bool second = parts[^2] is "co" or "com" or "org" or "net" or "ac" or "gov" or "edu" or "ne" or "or" or "go" or "gob";
        int keep = parts.Length > 2 && parts[^1].Length == 2 && second || parts.Length > 2 && shared.Contains(parts[^2] + "." + parts[^1]) ? 3 : 2;
        string site = string.Join('.', parts[^keep..]);
        return same.GetValueOrDefault(site, site);
    }
    public static IEnumerable<string> NamedSites => names.Keys;
    /// <summary>Hosts where each name in front is somebody else's site.</summary>
    private static readonly HashSet<string> shared = ["github.io", "gitlab.io", "blogspot.com", "netlify.app", "vercel.app", "pages.dev", "workers.dev", "herokuapp.com", "web.app", "firebaseapp.com", "neocities.org", "wordpress.com", "tumblr.com", "azurewebsites.net", "onrender.com", "fly.dev", "surge.sh", "glitch.me", "repl.co", "replit.app", "itch.io", "bandcamp.com"];
    public static string SiteName(string site) => names.GetValueOrDefault(site, site);

    /// <summary>Sites signed in to, as "browser|site". Kept in step with the saved list by MainViewModel.</summary>
    public static readonly HashSet<string> Known = [];
    public static bool Knows(string browser, string site) { lock (Known) return Known.Contains(browser + "|" + site); }

    private static readonly string Home = Path.Combine(Engine.DataDir, "signin");
    private static string Profile(string browser, string site)
    {
        if (!Is(browser)) throw new SignInTrouble(SignInTrouble.NoBrowser);   // never a name from a file that someone changed
        // A folder name from a host name: anything unusual in it, or a very long one, becomes a number instead.
        bool plain = site.Length is > 0 and < 60 && site.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-');
        string name = plain ? site : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(site)))[..24];
        return Path.Combine(Home, browser + "-" + name);
    }
    /// <summary>A folder that is a link to somewhere else is not the app's own: nothing is opened on it or removed through it.</summary>
    private static bool Linked(string dir) { var d = new DirectoryInfo(dir); return d.Exists && (d.Attributes.HasFlag(FileAttributes.ReparsePoint) || d.LinkTarget is not null); }
    private static void MustBeOwn(string profile) { if (Linked(Engine.DataDir) || Linked(Home) || Linked(profile)) throw new IOException("The sign-in folder is a link to somewhere else."); }

    // ---- the window the user signs in with ------------------------------------------------------------------------

    private static readonly string[] Quiet = ["--no-first-run", "--no-default-browser-check", "--disable-sync", "--allow-browser-signin=false", "--disable-background-mode", "--disable-features=msImplicitSignin"];
    // A check keeps everything outside this PC out of reach, so nothing can be signed in to.
    private static string[] Fence => Environment.GetEnvironmentVariable("GRAB_FENCE") is { Length: > 0 } && Demo.Checking ? ["--host-resolver-rules=MAP * ~NOTFOUND, EXCLUDE 127.0.0.1"] : [];

    /// <summary>For a check, what keeps the "everyday" browser on a profile of its own; nothing otherwise.</summary>
    internal static IEnumerable<string> CheckArguments => Demo.Checking && Environment.GetEnvironmentVariable("GRAB_MYPROFILE") is { Length: > 0 } p ? ["--user-data-dir=" + p, .. Quiet, "--host-resolver-rules=MAP * ~NOTFOUND, EXCLUDE 127.0.0.1, EXCLUDE localhost"] : [];

    private static IEnumerable<string> Arguments(string profile, IEnumerable<string> more) => ["--user-data-dir=" + profile, .. Quiet, .. Fence, .. more];
    private static ProcessStartInfo Command(string browser, string profile, IEnumerable<string> more)
    {
        var psi = new ProcessStartInfo(Exe(browser) ?? throw new SignInTrouble(SignInTrouble.NoBrowser)) { UseShellExecute = false, CreateNoWindow = true };
        foreach (string a in Arguments(profile, more)) psi.ArgumentList.Add(a);
        return psi;
    }

    /// <summary>
    /// The browser that is open on a profile, if one is (also one left open when the app was closed). Asked of the browser
    /// itself: the copy that holds a profile keeps a window of its own, named after the profile, for any later copy to find.
    /// </summary>
    private static Process? Open(string profile, string browser)
    {
        nint window = FindWindowEx(-3, 0, "Chrome_MessageWindow", profile);
        if (window == 0 || GetWindowThreadProcessId(window, out uint pid) == 0) return null;
        Process? p = null;
        try
        {
            p = Process.GetProcessById((int)pid);
            _ = p.Handle;   // held from here on: this process and no later one with its number
            if (!p.HasExited && p.ProcessName.Equals(Path.GetFileNameWithoutExtension(Kinds.First(k => k.Name == browser).Exe), StringComparison.OrdinalIgnoreCase) && FindWindowEx(-3, 0, "Chrome_MessageWindow", profile) == window) return p;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        p?.Dispose();
        return null;
    }

    /// <summary>Opens an ordinary window on the link, with the site's own profile; or shows the one already open on it.</summary>
    public static async Task<Process> OpenWindowAsync(string browser, string site, string link)
    {
        // Not while the profile is being read back or removed: the window would open in the hidden browser, or on nothing.
        await one.WaitAsync();
        try { Stale(browser, site); return await Task.Run(() => OpenWindow(Profile(browser, site), browser, link)); }
        finally { one.Release(); }
    }
    private static Process OpenWindow(string profile, string browser, string link)
    {
        MustBeOwn(profile);
        if (Open(profile, browser) is { } there) { Show(there); return there; }
        Directory.CreateDirectory(profile);
        var p = Engine.StartQuiet(Command(browser, profile, ["--new-window", new Uri(link).AbsoluteUri])) ?? throw new SignInTrouble(SignInTrouble.NoBrowser);
        // Until it has taken the profile for itself (a moment), nothing else of the app's may touch the profile.
        for (int go = 0; go < 200 && !p.HasExited; go++) { if (Open(profile, browser) is { } up) { up.Dispose(); break; } Thread.Sleep(50); }
        return p;
    }

    [LibraryImport("user32.dll", EntryPoint = "FindWindowExW", StringMarshalling = StringMarshalling.Utf16)] private static partial nint FindWindowEx(nint parent, nint after, string? className, string? title);
    [LibraryImport("user32.dll")] private static unsafe partial int EnumWindows(delegate* unmanaged<nint, nint, int> each, nint param);
    [LibraryImport("user32.dll")] private static partial uint GetWindowThreadProcessId(nint window, out uint pid);
    [LibraryImport("user32.dll")] private static partial int IsWindowVisible(nint window);
    [LibraryImport("user32.dll")] private static partial int PostMessageW(nint window, uint message, nint w, nint l);
    private static uint wanted;
    private static readonly List<nint> windows = [];
    [UnmanagedCallersOnly] private static int Each(nint window, nint _) { GetWindowThreadProcessId(window, out uint pid); if (pid == wanted && IsWindowVisible(window) != 0) windows.Add(window); return 1; }
    private static nint[] Windows(Process p)
    {
        lock (windows) { windows.Clear(); try { wanted = (uint)p.Id; } catch (InvalidOperationException) { return []; } unsafe { EnumWindows(&Each, 0); } return [.. windows]; }
    }
    public static void Show(Process p) { foreach (nint w in Windows(p).Take(1)) Native.BringUp(w); }
    /// <summary>Asks the window to close, as its own close button would.</summary>
    public static void CloseWindow(Process p) { foreach (nint w in Windows(p)) PostMessageW(w, 0x10, 0, 0); }

    /// <summary>
    /// Asks the window to close until it has: one that is still coming up has nothing to ask yet, and a browser may put a
    /// question of its own first. Ended outright if that does not do it and there is nothing in it to lose.
    /// </summary>
    public static async Task EndAsync(Process p, bool nothingToLose)
    {
        int asked = 0;
        for (int go = 0; go < 20; go++)
        {
            try { if (p.HasExited) return; } catch (InvalidOperationException) { return; }
            if (Windows(p).Length > 0 && (asked++ < 1 || nothingToLose)) CloseWindow(p);
            await Task.Delay(300);
        }
        if (nothingToLose) Engine.Kill(p);
    }

    // ---- reading a profile back -----------------------------------------------------------------------------------

    /// <summary>One browser is started on a profile at a time, and never while its folder is being removed.</summary>
    private static readonly SemaphoreSlim one = new(1);
    private static readonly Dictionary<string, string> jars = [];

    /// <summary>The site's cookies, as the engine's cookies file holds them, or null when they have not been read (see ReadyAsync).</summary>
    public static string? Jar(string browser, string site) { if (!Knows(browser, site)) return null; lock (jars) return jars.GetValueOrDefault(browser + "|" + site); }
    /// <summary>What was read of a site is let go of: its window was opened again, or it is to be read afresh.</summary>
    public static void Stale(string browser, string site) { lock (jars) jars.Remove(browser + "|" + site); }

    /// <summary>Sees to it that the site's cookies have been read. They are read once, and kept in memory while the app is open.</summary>
    public static async Task ReadyAsync(string browser, string site, CancellationToken ct = default)
    {
        if (!Is(browser) || !Knows(browser, site)) return;
        await one.WaitAsync(ct);
        try
        {
            if (Jar(browser, site) is not null || !Knows(browser, site)) return;
            string jar = await Task.Run(() => Read(browser, Profile(browser, site), site), ct);
            lock (jars) jars[browser + "|" + site] = jar;
        }
        finally { one.Release(); }
    }

    private static string Read(string browser, string profile, string site)
    {
        // Started on a profile whose window is open, the browser would only open a tab in that window.
        MustBeOwn(profile);
        if (Open(profile, browser) is { } open) { open.Dispose(); throw new SignInTrouble(SignInTrouble.StillOpen); }
        if (!Directory.Exists(profile)) return Head;
        Process? p = null;
        AnonymousPipeServerStream? to = null, from = null;
        try
        {
            // The browser is made inside the app's own job, so it cannot outlive the app, and is given the pipe's two ends
            // and nothing else.
            p = Engine.StartQuiet(() =>
            {
                to = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
                from = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
                nint a = to.ClientSafePipeHandle.DangerousGetHandle(), b = from.ClientSafePipeHandle.DangerousGetHandle();
                return Hidden(Exe(browser) ?? throw new SignInTrouble(SignInTrouble.NoBrowser), Arguments(profile, ["--headless=new", "--disable-background-networking", "--disable-component-update", "--remote-debugging-pipe", $"--remote-debugging-io-pipes={a},{b}", "about:blank"]), a, b);
            }, () => { to?.DisposeLocalCopyOfClientHandle(); from?.DisposeLocalCopyOfClientHandle(); }) ?? throw new SignInTrouble(SignInTrouble.NoBrowser);
            void Send(string json) { to!.Write(Encoding.UTF8.GetBytes(json + "\0")); to.Flush(); }
            var asked = Task.Run(() =>
            {
                Send("{\"id\":1,\"method\":\"Storage.getCookies\"}");
                var all = new List<byte>(); var buffer = new byte[16384];
                for (int n; (n = from!.Read(buffer)) > 0;)
                {
                    all.AddRange(buffer.AsSpan(0, n));
                    for (int end; (end = all.IndexOf(0)) >= 0; all.RemoveRange(0, end + 1))
                    {
                        using var doc = JsonDocument.Parse(all.GetRange(0, end).ToArray());
                        if (doc.RootElement.TryGetProperty("id", out _)) return doc.RootElement.TryGetProperty("result", out var result) ? Write(result, site) : null;
                    }
                }
                return null;   // it ended without a word: another copy has the profile, or the browser would not start
            });
            string? jar = null;
            try { if (asked.Wait(20000)) jar = asked.Result; } catch (AggregateException) { }
            try { Send("{\"id\":2,\"method\":\"Browser.close\"}"); } catch (Exception e) when (e is IOException or ObjectDisposedException) { }
            if (!p.WaitForExit(6000)) Engine.Kill(p);
            return jar ?? throw new SignInTrouble(SignInTrouble.Unread);
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or InvalidOperationException or UnauthorizedAccessException) { throw new SignInTrouble(SignInTrouble.Unread); }
        finally { Engine.Kill(p); p?.Dispose(); to?.Dispose(); from?.Dispose(); }
    }

    [StructLayout(LayoutKind.Sequential)] private struct StartInfo { public int Size; public nint R, Desktop, Title; public int X, Y, W, H, Cx, Cy, Fill, Flags; public short Show, N; public nint R2, In, Out, Err, List; }
    [StructLayout(LayoutKind.Sequential)] private struct Started { public nint Process, Thread; public int Pid, Tid; }
    [LibraryImport("kernel32.dll", SetLastError = true)] private static unsafe partial int CreateProcessW(char* app, char* line, nint a, nint b, int inherit, uint flags, nint env, char* dir, StartInfo* info, Started* made);
    [LibraryImport("kernel32.dll", SetLastError = true)] private static unsafe partial int InitializeProcThreadAttributeList(byte* list, int count, int flags, nuint* size);
    [LibraryImport("kernel32.dll", SetLastError = true)] private static unsafe partial int UpdateProcThreadAttribute(byte* list, uint flags, nuint what, void* value, nuint size, nint a, nint b);
    [LibraryImport("kernel32.dll")] private static unsafe partial void DeleteProcThreadAttributeList(byte* list);
    [LibraryImport("kernel32.dll")] private static partial int CloseHandle(nint handle);

    /// <summary>Starts the browser in the app's job from its first instant, with exactly two handles of the app's. Throws when that cannot be had: it is never started otherwise.</summary>
    private static unsafe Process Hidden(string exe, IEnumerable<string> arguments, nint to, nint from)
    {
        nint job = Jobs.Handle;
        if (job == 0) throw new InvalidOperationException();
        // (None of these can hold a quote, and none ends in a backslash.)
        string line = string.Join(' ', arguments.Prepend(exe).Select(a => "\"" + a + "\"")) + "\0";
        nuint size = 0;
        InitializeProcThreadAttributeList(null, 2, 0, &size);
        var room = new byte[size];
        var handles = stackalloc nint[2] { to, from };
        fixed (byte* list = room) fixed (char* text = line.ToCharArray()) fixed (char* app = exe)
        {
            if (InitializeProcThreadAttributeList(list, 2, 0, &size) == 0) throw new System.ComponentModel.Win32Exception();
            try
            {
                if (UpdateProcThreadAttribute(list, 0, 0x20002, handles, (nuint)(2 * sizeof(nint)), 0, 0) == 0   // the handles it inherits
                    || UpdateProcThreadAttribute(list, 0, 0x2000D, &job, (nuint)sizeof(nint), 0, 0) == 0) throw new System.ComponentModel.Win32Exception();   // the job it is made in
                StartInfo info = default; info.Size = sizeof(StartInfo); info.List = (nint)list;
                Started made;
                if (CreateProcessW(app, text, 0, 0, 1, 0x80000 | 0x08000000, 0, null, &info, &made) == 0) throw new System.ComponentModel.Win32Exception();
                try { var p = Process.GetProcessById(made.Pid); _ = p.Handle; return p; }
                finally { CloseHandle(made.Thread); CloseHandle(made.Process); }
            }
            finally { DeleteProcThreadAttributeList(list); }
        }
    }

    private const string Head = "# Netscape HTTP Cookie File\n";
    internal static string Write(JsonElement result, string site)
    {
        var text = new StringBuilder(Head);
        foreach (var c in result.GetProperty("cookies").EnumerateArray())
        {
            string Text(string name) => c.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            bool Yes(string name) => c.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
            string domain = Text("domain"), path = Text("path"), name = Text("name"), value = Text("value");
            // Only the site's own: not those of an account it was signed in to through, nor of anyone else on its pages.
            if (domain.Length == 0 || c.TryGetProperty("partitionKey", out _) || SiteOf(domain) != site) continue;
            if ((domain + path + name + value).Any(char.IsControl)) continue;
            long until = !Yes("session") && c.TryGetProperty("expires", out var x) && x.TryGetDouble(out double at) && at is > 0 and < 1e12 ? (long)at : 0;
            text.Append(Yes("httpOnly") ? "#HttpOnly_" : "").Append(domain).Append('\t').Append(domain.StartsWith('.') ? "TRUE" : "FALSE").Append('\t').Append(path.Length > 0 ? path : "/").Append('\t')
                .Append(Yes("secure") ? "TRUE" : "FALSE").Append('\t').Append(until.ToString(CultureInfo.InvariantCulture)).Append('\t').Append(name).Append('\t').Append(value).Append('\n');
        }
        return text.ToString();
    }

    // ---- letting go -----------------------------------------------------------------------------------------------

    /// <summary>Closes the site's window if it is open and removes its profile. False when it could not all be removed just now.</summary>
    public static async Task<bool> ForgetAsync(string browser, string site)
    {
        string profile = Profile(browser, site);
        await one.WaitAsync();
        try
        {
            Stale(browser, site);
            return await Task.Run(() =>
            {
                try { MustBeOwn(profile); } catch (IOException) { return false; }
                // (A moment is enough: whatever it holds is being removed.)
                if (Open(profile, browser) is { } p) using (p) { CloseWindow(p); if (!Ended(p, 4000)) Engine.Kill(p); Ended(p, 2000); }
                for (int go = 0; go < 20; go++)
                {
                    try { Directory.Delete(profile, true); return true; }
                    catch (DirectoryNotFoundException) { return true; }   // only this says it is not there: "does not exist" can also mean "may not look"
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(200); }
                }
                return false;
            });
        }
        finally { one.Release(); }

        static bool Ended(Process p, int ms) { try { return p.WaitForExit(ms); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { return true; } }
    }

    /// <summary>Uninstalling: every window of these profiles is closed and all of them removed. Nothing here may throw.</summary>
    public static void RemoveAll()
    {
        string home = Path.Combine(Engine.HomeDir, "signin");
        try
        {
            if (!Directory.Exists(home) || Linked(Engine.HomeDir) || Linked(home)) return;
            foreach (string dir in Directory.EnumerateDirectories(home))
                if (Path.GetFileName(dir).Split('-')[0] is var browser && Is(browser) && Open(dir, browser) is { } p) using (p) { Engine.Kill(p); p.WaitForExit(2000); }
        }
        catch (Exception) { }
        for (int go = 0; go < 15; go++)
            try { if (Directory.Exists(home)) Directory.Delete(home, true); return; }
            catch (Exception) { Thread.Sleep(200); }
    }
}

/// <summary>The sign-in could not be used, for a reason of the app's own making and in its own words.</summary>
public sealed class SignInTrouble(string words) : EngineException(words, words)
{
    public const string NoBrowser = "The browser you sign in with is not on this PC any more. Choose another way.";
    public const string StillOpen = "The sign-in window is still open. Close it, then try again.";
    public const string Unread = "The browser did not hand the sign-in over. Try again in a moment.";
    public const string Unusable = "The sign-in could not be used. Try again.";
    private static readonly string[] mine = ["my-chrome", "my-edge", "my-brave"];
    public static string Closed(string source) => MyBrowser.Named(source) + " is closed. This goes on once it is open.";
    public static string NoAnswer(string source) => MyBrowser.Named(source) + " did not hand the sign-in over. Try again in a moment.";
    public static bool Is(string? error) => error is NoBrowser or StillOpen or Unread or Unusable || error is not null && mine.Any(s => error == Closed(s) || error == NoAnswer(s));
}
