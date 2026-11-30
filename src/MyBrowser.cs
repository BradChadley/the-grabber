using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace Grabber;

/// <summary>
/// Signing in with the sign-ins the user already has in their everyday Chrome, Edge or Brave. A small extension there,
/// which the user puts in once, hands over the cookies of one site at a time when the app asks for them. The browser
/// itself decides which sites the extension may see. It talks to the app through the browser's own way of starting a
/// program for an extension (native messaging): the browser starts the bridge, a copy of this exe, which passes messages
/// between the browser and the app over a pipe only this Windows user can open. No port is open and no file of the
/// browser's is read.
/// </summary>
public static partial class MyBrowser
{
    // ---- names ----------------------------------------------------------------------------------------------------

    /// <summary>As a sign-in, "my-chrome" is the user's own Chrome; "chrome" is a separate window of it (see OwnBrowser).</summary>
    public static bool Is(string source) => source is "my-chrome" or "my-edge" or "my-brave";
    public static string Source(string browser) => "my-" + browser;
    public static string BrowserOf(string source) => source.StartsWith("my-", StringComparison.Ordinal) ? source[3..] : source;
    public static string Named(string source) => OwnBrowser.Named(BrowserOf(source));

    /// <summary>The extension's name to the browser: a digest of the key in its manifest, so it is the same on every PC.</summary>
    public const string Id = "gedejlickcoihmbogjlbjpppjonddhok";
    private const string Key = "MIIBIjANBgkqhkiG9w0BAQEFAAOCAQ8AMIIBCgKCAQEAt+n7X5SB5PuQ4BIITstLF25J++hDomD2YLxbfl7zMeCiSpZGWQ8emmuA0YZWONGdgLElVkoTTHNpL7Pd5BwEiPtlKAvk5Ck8PAcPrlos+1fXDBUIdA6HxWdBLjpl4sJhKjUdOE368NWFYBEDs0LNCIckfiWDnJOX311VbEInGXhduPWK2bTpyob6XHHY2b7j6TE5pDbm3gnsLZMetL7QW5Lbc+DnENxd3CwHXZK7y2Uw8PybQV7AatX4yLvRQJL37h5X/x5leqrUfSyoA+3ooadj3pszVR1RLAn5kUsmIoCqSBAsIXetN9EddvkqYZA+lTn8RjFDw1dHZ5PQvD4tUwIDAQAB";
    private static readonly string Host = "io.github.bradchadley.thegrabber" + (Demo.Checking ? ".check" : "");
    private static readonly string Dir = Path.Combine(Engine.DataDir, "browser");
    /// <summary>The folder the user gives to the browser.</summary>
    public static readonly string Extension = Path.Combine(Dir, "The Grabber");
    private static readonly string BridgeExe = Path.Combine(Dir, "TheGrabberBridge.exe");
    private static readonly string Pipe = "TheGrabber-mine-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(Environment.UserDomainName + "\\" + Environment.UserName + "\\" + Engine.DataDir.ToLowerInvariant())))[..20];
    public static string Address(string browser) => (browser == "edge" ? "edge" : "chrome") + "://extensions";

    /// <summary>The sites the extension may see from the start. Any other is asked for in the browser, once, when it is needed.</summary>
    public static readonly string[] Sites = [.. OwnBrowser.NamedSites, .. Demo.Checking ? ["127.0.0.1"] : Array.Empty<string>()];
    /// <summary>
    /// The site a link is on, as the extension is asked for it. One the app knows by name is the whole of it; any other is
    /// that very host (with or without www) and nothing beside or under it: "alice.example.org" may be another person's than "bob.example.org".
    /// </summary>
    public static string Site(string link)
    {
        string site = OwnBrowser.Site(link);
        if (site.Length == 0 || Sites.Contains(site)) return site;
        string host = new Uri(link).IdnHost.Trim('.').ToLowerInvariant();
        return Bare(host);
    }
    private static string Bare(string host) => host.StartsWith("www.", StringComparison.Ordinal) && host.Count(c => c == '.') > 1 ? host[4..] : host;
    private static bool Plain(string site) => !site.Contains('.') || site.All(c => char.IsAsciiDigit(c) || c == '.');
    /// <summary>A site known by name with all that is under it; any other as the host alone, with and without www.</summary>
    private static string[] Patterns(string site) => Plain(site) ? [$"*://{site}/*"] : Sites.Contains(site) ? [$"*://*.{site}/*"] : [$"*://{site}/*", $"*://www.{site}/*"];
    private static bool Covers(string site, string domain)
    {
        domain = domain.TrimStart('.');
        return domain == site || (Sites.Contains(site) ? domain.EndsWith("." + site, StringComparison.Ordinal) : domain == "www." + site);
    }
    private static string? SiteOfPattern(string pattern)
    {
        int at = pattern.IndexOf("://", StringComparison.Ordinal), end = pattern.LastIndexOf("/*", StringComparison.Ordinal);
        if (at < 0 || end <= at + 3) return null;
        string host = pattern[(at + 3)..end];
        return host.StartsWith("*.", StringComparison.Ordinal) ? host[2..] : host;
    }

    // ---- what is put on the PC ------------------------------------------------------------------------------------

    private static string Text(string name)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("ext." + name)!;
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }
    private static string Manifest()
    {
        string hosts = string.Join(", ", Sites.SelectMany(Patterns).Select(p => $"\"{p}\""));
        return Text("manifest.json").Replace("@KEY@", Key).Replace("@VERSION@", Version).Replace("@HOSTS@", hosts);
    }
    /// <summary>The extension's own version: it goes up only when something in it changed, so it is only then loaded anew.</summary>
    public const string Version = "1.1";

    /// <summary>
    /// The extension's folder, the bridge, and the browsers' note of where the bridge is (for this Windows user only).
    /// Written anew only where something is different. Throws when it cannot be.
    /// </summary>
    public static void Install() { lock (installing) Put(); }
    private static readonly object installing = new();
    private static void Put()
    {
        string exe = Environment.ProcessPath ?? throw new IOException();
        if (Linked(Engine.DataDir) || Linked(Dir) || Linked(Extension)) throw new IOException("The folder is a link to somewhere else.");
        Directory.CreateDirectory(Extension);
        Put(Path.Combine(Extension, "manifest.json"), Manifest());
        Put(Path.Combine(Extension, "bridge.js"), Text("bridge.js").Replace("@HOST@", Host).Replace("@VERSION@", Version));
        Put(Path.Combine(Extension, "page.html"), Text("page.html"));
        Put(Path.Combine(Extension, "page.js"), Text("page.js"));
        if (!File.Exists(Path.Combine(Extension, "icon.png"))) using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("ext.icon.png")!) using (var f = File.Create(Path.Combine(Extension, "icon.png"))) s.CopyTo(f);
        // The bridge is a copy: the browser keeps it running, and the app's own exe must be free to be replaced by an update.
        var mine = new FileInfo(exe); var its = new FileInfo(BridgeExe);
        if (!its.Exists || its.Length != mine.Length || its.LastWriteTimeUtc != mine.LastWriteTimeUtc)
        {
            string fresh = BridgeExe + ".new";
            File.Copy(exe, fresh, true);
            // One that is running cannot be written over, but it can be moved aside.
            if (its.Exists) { string old = BridgeExe + "." + Guid.NewGuid().ToString("N")[..8] + ".old"; File.Move(BridgeExe, old); }
            File.Move(fresh, BridgeExe);
        }
        foreach (string old in Directory.EnumerateFiles(Dir, "TheGrabberBridge.exe.*.old")) Engine.TryDelete(old);
        Put(Path.Combine(Dir, "bridge.txt"), Path.GetFullPath(exe) + "\n" + Pipe + "\n");
        string json = Path.Combine(Dir, "bridge.json");
        Put(json, $"{{\"name\":\"{Host}\",\"description\":\"The Grabber\",\"path\":\"{BridgeExe.Replace("\\", "\\\\")}\",\"type\":\"stdio\",\"allowed_origins\":[\"chrome-extension://{Id}/\"]}}");
        foreach (string home in Homes) { using var key = Registry.CurrentUser.CreateSubKey(home + Host); key.SetValue("", json); }
    }
    private static readonly string[] Homes = [@"Software\Google\Chrome\NativeMessagingHosts\", @"Software\Microsoft\Edge\NativeMessagingHosts\", @"Software\BraveSoftware\Brave-Browser\NativeMessagingHosts\"];
    private static void Put(string file, string text) { if (!File.Exists(file) || File.ReadAllText(file) != text) { File.WriteAllText(file + ".part", text); File.Move(file + ".part", file, true); } }
    private static bool Linked(string dir) { var d = new DirectoryInfo(dir); return d.Exists && (d.Attributes.HasFlag(FileAttributes.ReparsePoint) || d.LinkTarget is not null); }

    /// <summary>Uninstalling: the browsers no longer know of it, the bridges end, and what was put on the PC goes. Nothing here may throw.</summary>
    public static void RemoveAll()
    {
        string dir = Path.Combine(Engine.HomeDir, "browser"), json = Path.Combine(dir, "bridge.json");
        foreach (string home in Homes)
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(home + Host)) if (key?.GetValue("") is not string at || !at.Equals(json, StringComparison.OrdinalIgnoreCase)) continue;
                Registry.CurrentUser.DeleteSubKeyTree(home + Host, false);
            }
            catch (Exception) { }
        try
        {
            if (!Directory.Exists(dir) || Linked(Engine.HomeDir) || Linked(dir) || Linked(Path.Combine(dir, "The Grabber"))) return;
            foreach (var p in Process.GetProcessesByName("TheGrabberBridge")) using (p)
                try { if (PathOf(p.Id) is { } at && at.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase)) { p.Kill(); p.WaitForExit(2000); } } catch (Exception) { }
        }
        catch (Exception) { }
        // By name: someone may have pointed "Save to" inside it, and their videos are theirs.
        string inner = Path.Combine(dir, "The Grabber");
        for (int go = 0; go < 10; go++)
            try
            {
                if (!Directory.Exists(dir)) return;
                foreach (string f in (string[])["manifest.json", "bridge.js", "page.html", "page.js", "icon.png"]) { File.Delete(Path.Combine(inner, f)); File.Delete(Path.Combine(inner, f + ".part")); }
                foreach (string f in (string[])["TheGrabberBridge.exe", "TheGrabberBridge.exe.new", "bridge.txt", "bridge.txt.part", "bridge.json", "bridge.json.part"]) File.Delete(Path.Combine(dir, f));
                foreach (string f in Directory.EnumerateFiles(dir, "TheGrabberBridge.exe.*.old")) File.Delete(f);
                foreach (string d in (string[])[inner, dir]) if (Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d);
                return;
            }
            catch (Exception) { Thread.Sleep(200); }
    }

    // ---- the app's end: the browsers that are connected -----------------------------------------------------------

    private sealed class Link
    {
        public required NamedPipeServerStream Stream;
        public string Browser = "", Profile = "", Version = "";
        /// <summary>The browser's own process, which started the bridge.</summary>
        public int From;
        /// <summary>When it was put in, or its icon pressed: then the user means this profile.</summary>
        public long WantedAt;
        /// <summary>It was the icon, which only the user presses.</summary>
        public bool Pressed;
        public HashSet<string> Sites = [];
        public readonly SemaphoreSlim Writing = new(1);
        public readonly Dictionary<int, TaskCompletionSource<JsonElement>> Asked = [];
    }
    private static readonly List<Link> links = [];
    /// <summary>Connected, but another profile of the browser than the one that is used: nothing is asked of these.</summary>
    private static readonly List<Link> strangers = [];
    /// <summary>The one profile of each browser that is used ("my-chrome" and its number), so every run has the same account. Kept by MainViewModel.</summary>
    public static readonly Dictionary<string, string> Paired = [];
    private static string adopting = "";
    /// <summary>
    /// While the steps are in view, a profile the extension was just put in (or loaded again by hand) is the one from then
    /// on. One that merely happens to be open is not: it may be another account.
    /// </summary>
    public static void Adopt(string source) { lock (links) { adopting = source; since = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(); } }
    /// <summary>The connected profile is the one after all: the steps wait for no other. False when it has gone meanwhile.</summary>
    public static bool Accept(string source) { lock (links) { if (!links.Any(l => Source(l.Browser) == source)) return false; adopting = ""; return true; } }
    /// <summary>The profile the steps asked for has been taken.</summary>
    public static bool Adopted(string source) { lock (links) return adopting != source; }
    /// <summary>When the steps came into view: only what is done from then on says which profile is meant.</summary>
    private static long since;
    private static int asked;
    private static bool listening;

    /// <summary>A browser connected, or what it may see changed. Raised off the window's thread, as are the others.</summary>
    public static event Action<string>? Connected;
    public static event Action<string>? Gone;
    /// <summary>It still is an older version after it was told to load itself anew.</summary>
    public static event Action<string>? Old;
    /// <summary>The site's cookies changed in a browser that was asked to watch it.</summary>
    public static event Action<string, string>? Changed;
    /// <summary>The tab that asks about a site was closed without a yes.</summary>
    public static event Action<string, string>? Refused;

    public static bool Open(string source) { lock (links) return links.Any(l => Source(l.Browser) == source); }
    /// <summary>The sites a connected browser lets the extension see; null when it is not connected.</summary>
    public static HashSet<string>? Allowed(string source) { lock (links) { var mine = links.Where(l => Source(l.Browser) == source).ToArray(); return mine.Length == 0 ? null : [.. mine.SelectMany(l => l.Sites)]; } }

    /// <summary>What was allowed when the browser was last connected ("my-chrome|reddit.com"), and the sites switched off in Settings. Kept by MainViewModel.</summary>
    public static readonly HashSet<string> Remembered = [], Off = [];
    public static bool MaySee(string source, string site)
    {
        if (site.Length == 0) return false;
        lock (Remembered) if (Off.Contains(site)) return false;
        if (Allowed(source) is { } now) return now.Contains(site);
        lock (Remembered) return Remembered.Contains(source + "|" + site);
    }

    /// <summary>Starts taking bridges in. Does nothing the second time.</summary>
    public static void Listen()
    {
        lock (links) { if (listening) return; listening = true; }
        _ = Task.Run(async () =>
        {
            using var up = new EventWaitHandle(false, EventResetMode.ManualReset, "Local\\" + Pipe);
            while (true)
            {
                NamedPipeServerStream? pipe = null;
                try
                {
                    pipe = new NamedPipeServerStream(Pipe, PipeDirection.InOut, 16, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    var waiting = pipe.WaitForConnectionAsync();
                    up.Set();   // bridges that wait for the app try now
                    await waiting;
                    // Only the bridge itself is listened to.
                    if (GetNamedPipeClientProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out uint pid) == 0 || PathOf((int)pid) is not { } path || !path.Equals(Path.GetFullPath(BridgeExe), StringComparison.OrdinalIgnoreCase)) { await pipe.DisposeAsync(); continue; }
                    var link = new Link { Stream = pipe, From = Above((int)pid) }; pipe = null;
                    _ = Task.Run(() => Serve(link));
                }
                catch (Exception) { if (pipe is not null) await pipe.DisposeAsync(); await Task.Delay(2000); }
            }
        });
    }

    private static async Task Serve(Link link)
    {
        try
        {
            while (await ReadAsync(link.Stream) is { } bytes)
            {
                using var doc = JsonDocument.Parse(bytes);
                var m = doc.RootElement.Clone();
                if (m.ValueKind != JsonValueKind.Object) continue;
                if (m.TryGetProperty("hello", out _))
                {
                    string browser = Word(m, "browser");
                    string profile = Word(m, "profile");
                    // The browser it says it is in is the one that started it: no other program can set one up as a browser.
                    if (!OwnBrowser.Is(browser) || profile.Length is < 16 or > 64 || link.From == 0 || PathOf(link.From) is not { } by || OwnBrowser.Exe(browser) is not { } exe || !by.Equals(Path.GetFullPath(exe), StringComparison.OrdinalIgnoreCase)) break;
                    HashSet<string> sites = [];
                    if (m.TryGetProperty("origins", out var list) && list.ValueKind == JsonValueKind.Array)
                        foreach (var o in list.EnumerateArray()) if (o.ValueKind == JsonValueKind.String && SiteOfPattern(o.GetString()!) is { } s) sites.Add(Bare(s));
                    string source = Source(browser); bool used, first, replaced = false, taken = false;
                    lock (links)
                    {
                        link.Browser = browser; link.Profile = profile; link.Version = Word(m, "hello"); link.Sites = sites;
                        link.WantedAt = m.TryGetProperty("wanted", out var when) && when.ValueKind == JsonValueKind.Number && when.TryGetInt64(out long ms) ? ms : 0;
                        link.Pressed = m.TryGetProperty("pressed", out var icon) && icon.ValueKind == JsonValueKind.True;
                        if (adopting == source && link.WantedAt >= since && !(!link.Pressed && renewed.TryGetValue(browser + profile, out long told) && link.WantedAt - told is >= 0 and < 30000) && DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - link.WantedAt < 600000 && link.Version == Version) { adopting = ""; Paired[source] = profile; link.WantedAt = 0; taken = true; }
                        used = Paired.GetValueOrDefault(source) == profile && link.Version == Version;
                        first = used && !links.Contains(link);
                        // (Another one of it there, from before its extension was loaded anew, is the older.)
                        foreach (var other in links.Where(l => l != link && Source(l.Browser) == source).ToArray()) if (used) { links.Remove(other); if (other.Profile != profile) strangers.Add(other); replaced = true; }
                        links.Remove(link); strangers.Remove(link);
                        (used ? links : strangers).Add(link);
                    }
                    if (first) Fresh(source);
                    if (taken) await SendAsync(link, Message("taken"));
                    if (replaced) Gone?.Invoke(source);
                    // An older one loads itself anew from its folder, where the newer one was just put; once, whatever comes of it.
                    if (link.Version != Version) { if (renewed.TryAdd(browser + profile, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())) await SendAsync(link, Message("reload")); else Old?.Invoke(source); continue; }
                    if (used) Connected?.Invoke(source);
                }
                else if (m.TryGetProperty("id", out var id) && id.TryGetInt32(out int n)) 
                {
                    TaskCompletionSource<JsonElement>? who; lock (link.Asked) link.Asked.Remove(n, out who);
                    if (who is null) continue;
                    // Kept here and now, in the order things are said, so a change told of next is never overtaken by this.
                    if (Used(link) && who.Task.AsyncState is string s && m.TryGetProperty("cookies", out var said) && said.ValueKind == JsonValueKind.Array) lock (jars) jars[Source(link.Browser) + "|" + s] = (Write(said, s), Environment.TickCount64);
                    who.TrySetResult(m);
                }
                else if (Used(link) && Word(m, "changed") is { Length: > 0 } site) Changed?.Invoke(Source(link.Browser), site);
                // What was handed over is no longer how it is there.
                else if (Used(link) && Word(m, "moved") is { Length: > 0 } old) lock (jars) { string k = Source(link.Browser) + "|" + old; if (jars.TryGetValue(k, out var j)) jars[k] = (j.Text, long.MinValue / 2); }   // good for the run it was asked for, and no other
                else if (Used(link) && Word(m, "refused") is { Length: > 0 } no) Refused?.Invoke(Source(link.Browser), no);
            }
        }
        catch (Exception) { }   // whatever it says or does, a bridge can only end its own connection
        bool was; lock (links) { if (links.Contains(link)) { string s = Source(link.Browser); int pid = link.From; why[s] = Task.Run(() => Closing(s, pid)); } was = links.Remove(link); strangers.Remove(link); }
        lock (link.Asked) { foreach (var t in link.Asked.Values) t.TrySetCanceled(); link.Asked.Clear(); }
        await link.Stream.DisposeAsync();
        if (!was) return;
        Gone?.Invoke(Source(link.Browser));
    }
    /// <summary>
    /// Why a browser let go: it closed (then what it just said still holds), or the extension was switched off or taken out
    /// while the browser stayed (then nothing of it is used any more). Known within a few seconds of it.
    /// </summary>
    private static readonly Dictionary<string, Task<bool>> why = [];
    private static void Fresh(string source) { lock (links) why.Remove(source); Forget(source); }
    private static void Forget(string source) { lock (jars) foreach (string k in jars.Keys.Where(k => k.StartsWith(source + "|", StringComparison.Ordinal)).ToArray()) jars.Remove(k); }
    private static async Task<bool> Closing(string source, int pid)
    {
        for (int go = 0; go < 15; go++) { if (pid == 0) break; if (PathOf(pid) is null) return true; await Task.Delay(100); }
        if (!Open(source)) Forget(source);
        return false;
    }
    private static async Task<bool> OnlyClosed(string source) { Task<bool>? t; lock (links) why.TryGetValue(source, out t); return t is not null && await t; }
    private static bool Used(Link link) { lock (links) return links.Contains(link); }
    /// <summary>Profiles whose extension was told to load itself anew, and when: what that stirs up in it is not the user's doing.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> renewed = [];
    private static string Word(JsonElement m, string name) => m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static byte[] Message(string op, int id = 0, string? site = null, string? url = null, string? name = null)
    {
        using var to = new MemoryStream();
        using (var w = new Utf8JsonWriter(to))
        {
            w.WriteStartObject(); w.WriteString("op", op);
            if (id > 0) w.WriteNumber("id", id);
            if (site is not null) { w.WriteString("site", site); w.WriteStartArray("patterns"); foreach (string p in Patterns(site)) w.WriteStringValue(p); w.WriteEndArray(); w.WriteBoolean("whole", Sites.Contains(site) && !Plain(site)); }
            if (url is not null) w.WriteString("url", url);
            if (name is not null) w.WriteString("name", name);
            w.WriteEndObject();
        }
        return to.ToArray();
    }
    private static async Task SendAsync(Link link, byte[] message)
    {
        await link.Writing.WaitAsync();
        try { await link.Stream.WriteAsync(Framed(message)); }
        finally { link.Writing.Release(); }
    }
    private static Link[] Of(string source) { lock (links) return [.. links.Where(l => Source(l.Browser) == source).Reverse()]; }
    /// <summary>Tells every connected window of the browser something that has no answer.</summary>
    private static async Task TellAsync(string source, byte[] message)
    {
        foreach (var l in Of(source)) try { await SendAsync(l, message).WaitAsync(TimeSpan.FromSeconds(5)); } catch (Exception) { }
    }
    /// <summary>The browser asks the user, in a tab, whether the site's sign-in may be used. (Of several profiles, the one connected last.)</summary>
    public static async Task AskAsync(string source, string site) { AllowSetForegroundWindow(-1); if (Of(source).FirstOrDefault() is { } l) try { await SendAsync(l, Message("ask", site: site, name: OwnBrowser.SiteName(site))); } catch (Exception) { } }
    /// <summary>Opens a page in the user's browser and watches for its site being signed in to.</summary>
    public static async Task VisitAsync(string source, string site, string url) { AllowSetForegroundWindow(-1); if ((Of(source).FirstOrDefault(l => l.Sites.Contains(site)) ?? Of(source).FirstOrDefault()) is { } l) try { await SendAsync(l, Message("visit", site: site, url: url)); } catch (Exception) { } }
    public static Task ShowAsync(string source) { AllowSetForegroundWindow(-1); return TellAsync(source, Message("show")); }
    /// <summary>Nothing is waited for any more: the tab that asks closes, nothing is watched.</summary>
    public static Task QuietAsync(string source) => TellAsync(source, Message("quiet"));
    /// <summary>The permission for a site that was asked for in the browser is given back.</summary>
    public static Task ForgetAsync(string source, string site) => Sites.Contains(site) ? Task.CompletedTask : TellAsync(source, Message("forget", site: site));
    /// <summary>The tab that woke the extension closes.</summary>
    public static Task DoneAsync(string source) => TellAsync(source, Message("done"));

    // ---- the cookies ----------------------------------------------------------------------------------------------

    private static readonly Dictionary<string, (string Text, long At)> jars = [];
    public static string? Jar(string source, string site) { if (!MaySee(source, site)) return null; lock (jars) return jars.TryGetValue(source + "|" + site, out var j) ? j.Text : null; }
    /// <summary>What was read of a site is let go of.</summary>
    public static void Stale(string source, string site) { lock (jars) jars.Remove(source + "|" + site); }

    /// <summary>False where the app acts by itself (a followed list, a try of its own): then a closed browser is left closed.</summary>
    private static readonly AsyncLocal<bool> left = new();
    public static bool LeftClosed => left.Value;
    public static void LeaveClosed(bool on = true) => left.Value = on;

    /// <summary>
    /// Asks the browser for the site's cookies, afresh for every run: some sites change them by the minute. While the
    /// browser is closed nothing changes them, so then what it said in the last two minutes does, for what the user does themselves.
    /// </summary>
    public static async Task ReadyAsync(string source, string site, CancellationToken ct)
    {
        if (!MaySee(source, site)) return;
        bool woke = false;
        if (!Open(source))
        {
            // Only what the user is doing right now: a look at the link, and the download after it.
            if (!left.Value && await OnlyClosed(source)) lock (jars) if (jars.TryGetValue(source + "|" + site, out var j) && Environment.TickCount64 - j.At < 2 * 60000) return;
            if (left.Value) throw new SignInTrouble(SignInTrouble.Closed(source));
            if (!(woke = await WakeAsync(source, ct))) throw new SignInTrouble(SignInTrouble.NoAnswer(source));
        }
        try
        {
            if (Of(source).FirstOrDefault() is not { } link || await AskAsync(link, site, ct) is not { } answer) throw new SignInTrouble(SignInTrouble.NoAnswer(source));
            // The browser will not let it (any more): there is no sign-in to use.
            if (!answer.TryGetProperty("cookies", out var list) || list.ValueKind != JsonValueKind.Array) { Stale(source, site); return; }
        }
        finally { if (woke) await DoneAsync(source); }
    }

    private static async Task<JsonElement?> AskAsync(Link link, string site, CancellationToken ct)
    {
        int id = Interlocked.Increment(ref asked);
        var answer = new TaskCompletionSource<JsonElement>(site, TaskCreationOptions.RunContinuationsAsynchronously);
        lock (link.Asked) link.Asked[id] = answer;
        try { await SendAsync(link, Message("cookies", id, site)).WaitAsync(TimeSpan.FromSeconds(5), ct); return await answer.Task.WaitAsync(TimeSpan.FromSeconds(8), ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e) when (e is TimeoutException or IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException) { return null; }
        finally { lock (link.Asked) link.Asked.Remove(id); }
    }

    private static readonly SemaphoreSlim waking = new(1);
    /// <summary>
    /// The browser is closed, or the extension in it asleep: its own page is opened, which wakes it, and closes again.
    /// A browser that was closed closes with it.
    /// </summary>
    public static async Task<bool> WakeAsync(string source, CancellationToken ct)
    {
        Listen();
        await waking.WaitAsync(ct);
        try
        {
            if (Open(source)) return true;
            Start(source, $"chrome-extension://{Id}/page.html#wake");
            for (int go = 0; go < 240 && !Open(source); go++) await Task.Delay(50, ct);
            return Open(source);
        }
        finally { waking.Release(); }
    }
    /// <summary>
    /// A new tab with nothing in its address bar and the cursor there (measured: Chrome and Brave open a window for it,
    /// Edge a tab). Not about:blank: that stands in the bar, and what is pasted would land behind it.
    /// </summary>
    public static void NewTab(string source) => Start(source, (BrowserOf(source) == "edge" ? "edge" : "chrome") + "://newtab/");
    /// <summary>Opens an address in the user's own browser, as a click on a link would.</summary>
    public static void Start(string source, string address)
    {
        string exe = OwnBrowser.Exe(BrowserOf(source)) ?? throw new SignInTrouble(SignInTrouble.NoBrowser);
        var psi = new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe)! };
        foreach (string a in OwnBrowser.CheckArguments) psi.ArgumentList.Add(a);
        psi.ArgumentList.Add(address);
        try { Engine.StartQuiet(psi)?.Dispose(); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { throw new SignInTrouble(SignInTrouble.NoAnswer(source)); }
    }

    private static string Write(JsonElement cookies, string site)
    {
        var text = new StringBuilder("# Netscape HTTP Cookie File\n");
        foreach (var c in cookies.EnumerateArray())
        {
            if (c.ValueKind != JsonValueKind.Object) continue;
            bool Yes(string name) => c.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
            string domain = Word(c, "domain"), path = Word(c, "path"), name = Word(c, "name"), value = Word(c, "value");
            if (domain.Length == 0 || !Covers(site, domain) || (domain + path + name + value).Any(char.IsControl)) continue;
            long until = !Yes("session") && c.TryGetProperty("expirationDate", out var x) && x.TryGetDouble(out double at) && at is > 0 and < 1e12 ? (long)at : 0;
            // Of a site known by name, as the browser has it. Of any other, a cookie for a whole domain is written for the
            // allowed host alone, so it never goes along to another one under that domain.
            string[] to = Sites.Contains(site) || !domain.StartsWith('.') ? [domain] : domain == "." + site && !Plain(site) ? [site, "www." + site] : [domain[1..]];
            foreach (string host in to)
                text.Append(Yes("httpOnly") ? "#HttpOnly_" : "").Append(host).Append('\t').Append(host.StartsWith('.') ? "TRUE" : "FALSE").Append('\t').Append(path.Length > 0 ? path : "/").Append('\t')
                    .Append(Yes("secure") ? "TRUE" : "FALSE").Append('\t').Append(until.ToString(CultureInfo.InvariantCulture)).Append('\t').Append(name).Append('\t').Append(value).Append('\n');
        }
        return text.ToString();
    }

    // ---- is the browser on its extensions page? -------------------------------------------------------------------

    [LibraryImport("user32.dll")] private static unsafe partial int EnumWindows(delegate* unmanaged<nint, nint, int> each, nint param);
    [LibraryImport("user32.dll")] private static partial uint GetWindowThreadProcessId(nint window, out uint pid);
    [LibraryImport("user32.dll")] private static partial int IsWindowVisible(nint window);
    [LibraryImport("user32.dll")] private static unsafe partial int GetWindowTextW(nint window, char* text, int room);
    [LibraryImport("user32.dll")] private static unsafe partial int GetClassNameW(nint window, char* text, int room);
    [LibraryImport("user32.dll")] private static partial int IsIconic(nint window);
    [LibraryImport("user32.dll")] private static partial int GetWindowLongW(nint window, int what);
    private static string pageExe = "";
    private static bool onPage;
    [UnmanagedCallersOnly]
    private static unsafe int EachWindow(nint window, nint _)
    {
        // Windows come topmost first: the first that is the browser's own (not a dialog, not a picture held on top of all,
        // not put away) is the one the user was in last, and it alone decides. Another profile's window does not.
        const string Extensions = "Extensions", Class = "Chrome_WidgetWin_1";
        char* text = stackalloc char[32];
        if (IsWindowVisible(window) == 0 || IsIconic(window) != 0 || (GetWindowLongW(window, -20) & 0x88) != 0 || GetWindowLongW(window, -16) < 0) return 1;   // topmost, a tool window, or a popup such as "Restore pages?"
        int n = GetClassNameW(window, text, 32);
        if (!new ReadOnlySpan<char>(text, n).SequenceEqual(Class)) return 1;
        if ((n = GetWindowTextW(window, text, 32)) == 0) return 1;
        if (GetWindowThreadProcessId(window, out uint pid) == 0 || PathOf((int)pid) is not { } path || !path.Equals(pageExe, StringComparison.OrdinalIgnoreCase)) return 1;
        var title = new ReadOnlySpan<char>(text, n);
        onPage = title.StartsWith(Extensions) && n >= Extensions.Length + 3 && (title[Extensions.Length..].StartsWith(" - ") || title[Extensions.Length..].StartsWith(" and "));
        return 0;
    }
    /// <summary>
    /// The browser window the user was in last shows the extensions page, as far as the window's title says (English
    /// ones; elsewhere the user says so). Looked at only while the steps are in view, and nothing of it is kept.
    /// </summary>
    public static unsafe bool OnExtensions(string source)
    {
        if (OwnBrowser.Exe(BrowserOf(source)) is not { } exe) return false;
        pageExe = Path.GetFullPath(exe); onPage = false;
        EnumWindows(&EachWindow, 0);
        return onPage;
    }

    // ---- messages: four bytes of length, then the text, as the browsers themselves do it --------------------------

    private const int MostBytes = 8 << 20;
    private static byte[] Framed(byte[] message) { var all = new byte[message.Length + 4]; BitConverter.TryWriteBytes(all, message.Length); message.CopyTo(all, 4); return all; }
    private static async Task<byte[]?> ReadAsync(Stream from)
    {
        var head = new byte[4];
        if (await from.ReadAtLeastAsync(head, 4, throwOnEndOfStream: false) < 4) return null;
        int length = BitConverter.ToInt32(head);
        if (length is < 2 or > MostBytes) return null;
        var body = new byte[length];
        return await from.ReadAtLeastAsync(body, length, throwOnEndOfStream: false) < length ? null : body;
    }

    // ---- the bridge: what the browser starts ----------------------------------------------------------------------

    /// <summary>This start was made by the browser, for the extension.</summary>
    public static bool IsBridge(string[] args) => args.Any(a => a == $"chrome-extension://{Id}/");

    /// <summary>
    /// Passes messages between the browser (its standard input and output) and the app (the pipe), and ends when the
    /// browser does. While the app is closed it only waits to be told that it is there.
    /// </summary>
    public static int Bridge()
    {
        try
        {
            string[] Told() => File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "bridge.txt"));
            string name = Told()[1];
            using var input = Console.OpenStandardInput();
            using var output = Console.OpenStandardOutput();
            using var up = new EventWaitHandle(false, EventResetMode.ManualReset, "Local\\" + name);
            NamedPipeClientStream? pipe = null;
            byte[]? hello = null;
            var gate = new object();
            // What the browser says goes to the app if it is there; only the last hello is kept for when it comes.
            var reading = new Thread(() =>
            {
                try
                {
                    while (Next(input) is { } m)
                        lock (gate)
                        {
                            if (Encoding.UTF8.GetString(m, 0, Math.Min(m.Length, 12)).StartsWith("{\"hello\"", StringComparison.Ordinal)) hello = m;
                            try { pipe?.Write(Framed(m)); } catch (Exception) { }
                        }
                }
                catch (Exception) { }
                Environment.Exit(0);   // the browser let go: nothing is left to do, whatever is being waited for
            }, 128 << 10) { IsBackground = true };
            reading.Start();
            while (true)
            {
                up.Reset();
                long began = Environment.TickCount64;
                var made = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                try
                {
                    made.Connect(0);
                    // Only the app itself is told anything: the program at the other end is the one this bridge was made for.
                    if (GetNamedPipeServerProcessId(made.SafePipeHandle.DangerousGetHandle(), out uint pid) != 0 && PathOf((int)pid) is { } path && path.Equals(Told()[0], StringComparison.OrdinalIgnoreCase))
                    {
                        lock (gate) { if (hello is not null) made.Write(Framed(hello)); pipe = made; }
                        while (Next(made) is { } m) { output.Write(Framed(m)); output.Flush(); }
                    }
                }
                catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException or InvalidOperationException) { }
                lock (gate) pipe = null;
                made.Dispose();
                // Nothing the app asked for is waited for any more, however it ended.
                output.Write(Framed(Message("quiet"))); output.Flush();
                bool turnedAway = Environment.TickCount64 - began < 2000;
                up.WaitOne();
                Thread.Sleep(turnedAway ? 1500 : 50);   // (one that the app will not take is not to ask it all day long)
            }
        }
        catch (Exception) { return 1; }

        static byte[]? Next(Stream from)
        {
            var head = new byte[4];
            if (from.ReadAtLeast(head, 4, throwOnEndOfStream: false) < 4) return null;
            int length = BitConverter.ToInt32(head);
            if (length is < 2 or > MostBytes) return null;
            var body = new byte[length];
            return from.ReadAtLeast(body, length, throwOnEndOfStream: false) < length ? null : body;
        }
    }

    [LibraryImport("kernel32.dll")] private static partial int GetNamedPipeClientProcessId(nint pipe, out uint pid);
    [LibraryImport("kernel32.dll")] private static partial int GetNamedPipeServerProcessId(nint pipe, out uint pid);
    [LibraryImport("kernel32.dll")] private static partial nint OpenProcess(uint access, int inherit, int pid);
    [LibraryImport("kernel32.dll")] private static partial int CloseHandle(nint handle);
    [LibraryImport("kernel32.dll")] private static unsafe partial int QueryFullProcessImageNameW(nint process, uint flags, char* name, ref int size);
    [LibraryImport("user32.dll")] private static partial int AllowSetForegroundWindow(int pid);
    [LibraryImport("ntdll.dll")] private static unsafe partial int NtQueryInformationProcess(nint process, int what, nint* to, int size, out int had);
    /// <summary>The program that started a bridge: the browser, straight or through the cmd.exe it starts helpers with. 0 when it cannot be told.</summary>
    private static int Above(int pid)
    {
        int up = Parent(pid);
        return up != 0 && PathOf(up) is { } path && Path.GetFileName(path).Equals("cmd.exe", StringComparison.OrdinalIgnoreCase) ? Parent(up) : up;
    }
    private static unsafe int Parent(int pid)
    {
        nint p = OpenProcess(0x1000, 0, pid);
        if (p == 0) return 0;
        try { var about = stackalloc nint[6]; return NtQueryInformationProcess(p, 0, about, 6 * sizeof(nint), out _) == 0 ? (int)about[5] : 0; }
        finally { CloseHandle(p); }
    }
    private static unsafe string? PathOf(int pid)
    {
        nint p = OpenProcess(0x1000, 0, pid);
        if (p == 0) return null;
        try { var room = new char[1024]; int size = room.Length; fixed (char* c = room) return QueryFullProcessImageNameW(p, 0, c, ref size) != 0 ? new string(c, 0, size) : null; }
        finally { CloseHandle(p); }
    }
}
