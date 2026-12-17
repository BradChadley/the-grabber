using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace Grabber;

public sealed class MainViewModel : Observable
{
    private const int Keep = 200, FirstShown = 25;
    private int AtOnce => Math.Clamp(saved.AtOnce, 1, 6);
    private readonly Saved saved;
    /// <summary>The cleanups a past session left owing. Only these are paid at start; one owed since then belongs to its undo entry.</summary>
    private readonly string[] owedAtStart;
    private readonly DispatcherTimer clock, saver, typing, forgetter, followTimer;
    private CancellationTokenSource? reading;
    private VideoInfo? info;
    private string? usedLink;
    private bool closing;

    /// <summary>How far along everything in hand is, 0 to 1, or null when nothing is downloading. For the taskbar.</summary>
    public event Action<double?>? Progress;
    /// <summary>A download ended, well or badly, with nothing else still going. For the notice.</summary>
    public event Action<string, string>? Ended;

    public ObservableCollection<Choice> Choices { get; } = [];
    public ObservableCollection<Entry> Entries { get; } = [];
    public ObservableCollection<DownloadItem> Items { get; } = [];
    private readonly List<SavedItem> older = [];
    /// <summary>Downloads whose engine is alive, whether or not their row is still in the list.</summary>
    private readonly HashSet<DownloadItem> working = [];

    public MainViewModel(Saved? initial = null)
    {
        saved = initial ?? Store.Load();
        owedAtStart = [.. saved.Cleanup];
        saveDir = saved.SaveDir is { Length: > 0 } dir && Directory.Exists(dir) ? dir : Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        soundDir = saved.SoundDir is { Length: > 0 } sound && Directory.Exists(sound) ? sound : "";
        followTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMinutes(30) };
        followTimer.Tick += (_, _) => FollowDue();
        subs = saved.Subs; sponsors = saved.Sponsors;
        Engine.SignIn = saved.SignIn;
        saved.SignIns.RemoveAll(s => !OwnBrowser.Is(s.Browser) || s.Site.Length == 0);
        KnowSignIns(); SignInList();
        MyBrowser.Remembered.UnionWith(saved.MyMaySee); MyBrowser.Off.UnionWith(saved.MyOff); foreach (var (s, p) in saved.MyProfiles) MyBrowser.Paired[s] = p;
        Engine.RateLimit = saved.RateLimit;
        // Made stopped: each runs only while it has something to do, so an idle window does no work at all.
        clock = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
        clock.Tick += (_, _) => Tick();
        saver = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(600) };
        saver.Tick += (_, _) => { saver.Stop(); SaveNow(); };
        typing = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(220) };
        typing.Tick += (_, _) => { typing.Stop(); ReadLink(); };
        forgetter = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        forgetter.Tick += (_, _) => Forget();
        signInTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(3) };
        signInTimer.Tick += (_, _) => SignInTick();
        setupTimer.Tick += (_, _) => SetupTick();
        foreach (var s in saved.Items)
        {
            if (Items.Count >= FirstShown) { older.Add(s); continue; }
            Items.Add(FromSaved(s));
        }
    }

    private static DownloadItem FromSaved(SavedItem s)
    {
        var item = new DownloadItem { Id = s.Id, Req = s.Req, Label = s.Label, Title = s.Title, File = s.File, Bytes = s.Bytes, Error = s.Error, When = DateTimeOffset.FromUnixTimeSeconds(s.When).LocalDateTime, Shown = true, Fraction = s.Fraction };
        // (A list an older version saw fail can have half-made files in its working folder too.)
        if ((ItemState)s.State == ItemState.Failed && item.Req is { Playlist: true, Followed: false, IsPart: false }) item.Req.Got ??= [];
        // Anything that was mid-flight when the app last closed waits, paused, for a word from the user.
        var state = (ItemState)s.State;
        item.State = state is ItemState.Done or ItemState.Failed ? state : ItemState.Paused;
        return item;
    }

    // ---- the link box -------------------------------------------------------------------------------------------

    private string linkText = "";
    public string LinkText
    {
        get => linkText;
        set
        {
            if (!Set(ref linkText, value ?? "")) return;
            Raise(nameof(HasText));
            setupLink = null; setupHid = false;
            needsSignIn = false; CanSignIn = CanRetry = CanOpen = Signing = false; opened = null; justSigned = null; StopMine();
            fromBrowser = null;   // whatever is typed or pasted is the user's own (FromBrowser marks its link after this)
            readAgain = null;   // new text, new read: it may have its own one more try
            // New text in the box: the link that was cleared before it is no longer something to bring back.
            if (!undoing && linkText.Length > 0) foreach (var old in undo.Where(u => u.Text is not null).ToArray()) Forget(old);
            // What is shown belongs to the old text. It goes at once, not when the next read starts, so Download can
            // never act on a link that is no longer in the box.
            int links = Links(linkText).Length;
            bool reads = links == 1 && !Demo.On;
            swapping = HasCard && reads && Fillable(Links(linkText)[0]) is not null;
            typing.Stop(); Drop();
            HasError = CanGet = false;
            if (links == 0) { IsReading = false; HasLink = false; return; }
            // The card before the reading: the small stand-in must not open for a moment on the way.
            if (reads) BeginFill(Links(linkText)[0]);
            swapping = false;
            HasLink = true; IsReading = reads;
            typing.Start();
        }
    }
    public bool HasText => linkText.Length > 0;

    private string? clipLink;
    public string ClipShort => clipLink is null ? "" : Short(clipLink);
    private bool hasClip; public bool HasClip { get => hasClip; private set => Set(ref hasClip, value); }

    /// <summary>The window hands over what is on the clipboard each time it comes to the front.</summary>
    public void SeeClipboard(string? text)
    {
        var links = Links(text ?? "");
        string? link = links.Length == 1 ? links[0] : null;
        if (link is not null && (link == usedLink || link == linkText.Trim())) link = null;
        clipLink = link; Raise(nameof(ClipShort));
        HasClip = link is not null && !HasLink;
    }
    public void UseClipboard() { if (clipLink is not null) LinkText = clipLink; }

    /// <summary>The last link sent from the browser. Any page can send one, so it is never read with the sign-in.</summary>
    private string? fromBrowser;
    public void FromBrowser(string link) { if (link == linkText) { setupLink = null; needsSignIn = false; if (mine is not null) { StopMine(); ShowWants(); needsSignIn = false; } } LinkText = link; fromBrowser = link; }
    /// <summary>Pasted by hand: even the very link the browser sent is now the user's own, and is read again as such.</summary>
    public void Pasted(string text) { bool again = fromBrowser is not null && text == linkText; fromBrowser = null; if (again) { typing.Stop(); Drop(); HasError = false; ReadLink(); } else LinkText = text; }

    public static string[] Links(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
        .Where(w => (w.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || w.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) && Uri.TryCreate(w, UriKind.Absolute, out _))
        .DistinctBy(VideoIdentity).ToArray();

    // Recognize alternate video URLs without dropping meaningful query parameters on unknown sites.
    public static string VideoIdentity(string link)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return link;
        if (Glance.For(link) is { List: false, Key.Length: > 0 } video
            && !uri.Query.TrimStart('?').Split('&').Any(s => s.StartsWith("list=", StringComparison.Ordinal))) return video.Key;
        string host = uri.Host.ToLowerInvariant();
        var parts = uri.AbsolutePath.Trim('/').Split('/');
        if (host is "twitter.com" or "www.twitter.com" or "mobile.twitter.com" or "x.com" or "www.x.com"
            && parts.Length == 3 && parts[1] == "status" && parts[2].Length > 0 && parts[2].All(char.IsAsciiDigit))
            return "Twitter-" + parts[2];
        if (host is "instagram.com" or "www.instagram.com" && parts.Length == 2 && parts[0] is "p" or "reel" && parts[1].Length > 0)
            return "Instagram-" + parts[1];
        return link;
    }

    private static string Short(string link)
    {
        string s = link[(link.IndexOf("://", StringComparison.Ordinal) + 3)..];
        if (s.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) s = s[4..];
        return s.Length > 46 ? s[..45] + "…" : s;
    }

    // ---- what is under the link box -----------------------------------------------------------------------------

    private bool hasLink, isReading, hasInfo, hasError, more, canGet;
    /// <summary>A link is being read or is ready: the heading steps back to make room.</summary>
    public bool HasLink { get => hasLink; private set { if (Set(ref hasLink, value)) { Raise(nameof(NoLink)); Raise(nameof(IsBare)); HasClip = clipLink is not null && !value; } } }
    /// <summary>No link and no downloads: only the name and the box are on screen.</summary>
    public bool IsBare => !hasLink && Items.Count == 0;
    public bool NoLink => !hasLink;
    public bool IsReading { get => isReading; private set { bool was = isReading; isReading = value; if (!value) EndFill(); if (was != value) { Raise(nameof(IsReading)); Raise(nameof(Pulse)); Raise(nameof(ShowShape)); } } }
    /// <summary>The stand-in card breathes while a link is read, unless Windows has animations turned off.</summary>
    public bool Pulse => isReading && !Reveal.Still;
    public bool HasInfo { get => hasInfo; private set { if (Set(ref hasInfo, value)) Raise(nameof(HasCard)); } }

    // ---- a card that fills in as things become known ------------------------------------------------------------------

    private bool filling, fillList, restIn, pictureIn;
    private CancellationTokenSource? fill;
    private string fillKey = "";
    /// <summary>The card is up with places held for what the read is still to say.</summary>
    public bool Filling { get => filling; private set { if (Set(ref filling, value)) { Raise(nameof(HasCard)); Raise(nameof(ShowShape)); Raise(nameof(FillPulse)); Raise(nameof(TitleWaits)); } } }
    public bool HasCard => hasInfo || filling || swapping;
    /// <summary>One link gives way to another in the box: the card stays up in between.</summary>
    private bool swapping;
    /// <summary>The site can say something about this link at once, and it can be read. (Without the engine there is no read, only a reason.)</summary>
    private static Glance? Fillable(string link) => Engine.YtDlp is null || !Engine.HasFfmpeg || !Engine.HasDeno && Engine.NeedsDeno(link) ? null : Glance.For(link);
    /// <summary>The small stand-in for a link nothing can be known about before it is read.</summary>
    public bool ShowShape => isReading && !filling && !(Links(linkText) is [{ } one] && Fillable(one) is not null);
    public bool FillPulse => filling && !Reveal.Still;
    public bool TitleIn => title.Length > 0;
    public bool TitleWaits => filling && title.Length == 0;
    /// <summary>What only the read can say is there: length, sizes, how many.</summary>
    public bool RestIn { get => restIn; private set => Set(ref restIn, value); }
    public bool PictureIn { get => pictureIn; private set => Set(ref pictureIn, value); }
    private string detailBy = "", detailRest = "";
    public string DetailBy { get => detailBy; private set => Set(ref detailBy, value); }
    public string DetailRest { get => detailRest; private set => Set(ref detailRest, value); }
    /// <summary>The rows only a list has, held for one from the start.</summary>
    public bool ShowNew => filling ? fillList : CanNewOnly;
    public bool ShowPick => filling ? fillList : CanPick;
    private void ListRows() { Raise(nameof(ShowNew)); Raise(nameof(ShowPick)); }
    /// <summary>The site's quick answer; a check puts its own here.</summary>
    internal Func<Glance, CancellationToken, Task<(string Title, string By, string Picture)>> AskGlance = (g, ct) => g.AskAsync(ct);

    /// <summary>Opens the card for a link the site can say something about at once. Everything about it is a courtesy: the read goes its own way.</summary>
    private async void BeginFill(string link)
    {
        // A card that is ready is never taken back to one that is not.
        if (hasInfo || filling && fillKey == link || Fillable(link) is not { } glance) return;
        fill?.Cancel();
        var cts = fill = new CancellationTokenSource();
        fillKey = link; fillList = glance.List;
        Title = DetailBy = DetailRest = GoNote = Length = ""; PictureIn = RestIn = false;
        Entries.Clear(); Picking = false; newOnly = false; Raise(nameof(NewOnly)); Raise(nameof(Following)); Raise(nameof(PickText));
        if (glance.List) HasSeen = false; else LookForSeen(new VideoInfo { Url = link, VideoKey = glance.Key }, early: true);
        Choices.Clear();
        if (glance.List) foreach (var (label, height) in new[] { ("Best", Request.Best), ("1080p", 1080), ("720p", 720) }) Choices.Add(new Choice { Label = label, Height = height, Sized = false });
        else for (int i = 0; i < 3; i++) Choices.Add(new Choice { Height = -1, Known = false, Sized = false });
        Choices.Add(new Choice { Label = "Audio only", Height = 0, Sized = false });
        if (glance.List) Picked0().IsOn = true;
        Filling = true; ListRows();
        Raise(nameof(CardDir));
        try
        {
            // The picture of a YouTube video is known by its address: no need to wait for the words.
            Task early = glance.Picture.Length > 0 ? Picture(glance.Picture) : Task.CompletedTask;
            var (name, by, picture) = await AskGlance(glance, cts.Token);
            if (fill != cts || !filling) return;
            if (name.Length > 0) { DetailBy = by; Title = name; }
            await early;
            if (fill == cts && filling && !PictureIn && picture.Length > 0) await Picture(picture);
        }
        catch (Exception) { }   // what does not come early comes with the read

        async Task Picture(string at)
        {
            var got = await Thumbs.FetchAsync(at, cts.Token, Net.Bare);
            if (got is null) return;
            // One left from the try before goes, unless a row has it or it is being let go already (see Drop).
            if (fill == cts && filling && !PictureIn) { if (Thumb is { } was && was != lettingGo && !thumbGiven) { Thumb = null; was.Dispose(); } Thumb = got; thumbGiven = false; PictureIn = true; } else got.Dispose();
        }
    }
    private void EndFill() { if (!filling) return; fill?.Cancel(); fill = null; fillKey = ""; Filling = false; ListRows(); }
    /// <summary>The size picked last time, or the nearest one below it.</summary>
    private Choice Picked0() => Choices.FirstOrDefault(c => c.Height == saved.Pref) ?? Choices.Where(c => c.Height > 0 && c.Height <= saved.Pref).MaxBy(c => c.Height) ?? Choices[0];
    public bool HasError { get => hasError; private set => Set(ref hasError, value); }
    /// <summary>The engine is missing and the error offers to fetch it.</summary>
    public bool CanGet { get => canGet; private set => Set(ref canGet, value); }
    public bool More { get => more; set { if (Set(ref more, value)) Raise(nameof(MoreText)); } }
    public string MoreText => more ? "Fewer choices" : "More choices";

    private string error = "", title = "", detail = "", goNote = "", length = "";
    public string Error { get => error; private set => Set(ref error, value); }
    public string Title { get => title; private set { if (Set(ref title, value)) { Raise(nameof(TitleIn)); Raise(nameof(TitleWaits)); } } }
    public string Detail { get => detail; private set => Set(ref detail, value); }
    public string GoNote { get => goNote; private set => Set(ref goNote, value); }
    public string Length { get => length; private set => Set(ref length, value); }
    private Bitmap? thumb; public Bitmap? Thumb { get => thumb; private set => Set(ref thumb, value); }
    /// <summary>The picture now belongs to a row in the list, which keeps it.</summary>
    private bool thumbGiven;
    private Bitmap? lettingGo;

    private string saveDir;
    public string SaveDir { get => saveDir; set { if (Set(ref saveDir, value)) { saved.SaveDir = value; Raise(nameof(CardDir)); Raise(nameof(SoundDirText)); SaveSoon(); } } }

    private string soundDir;
    /// <summary>Where sound-only files go: "" for the videos' folder.</summary>
    public string SoundDir
    {
        get => soundDir;
        set
        {
            // The same folder as videos is no choice of its own: it stays "the same", and follows the videos' folder.
            string v = string.Equals(Path.GetFullPath(value ?? "").TrimEnd('\\'), Path.GetFullPath(saveDir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ? "" : value ?? "";
            if (Set(ref soundDir, v)) { saved.SoundDir = v; Raise(nameof(SoundDirText)); Raise(nameof(CardDir)); SaveSoon(); }
        }
    }
    private string SoundTo => soundDir.Length > 0 ? soundDir : saveDir;
    public string SoundDirText => soundDir.Length > 0 ? soundDir : "Same folder as videos";
    /// <summary>The card's own "Save to" row: the folder for what the chosen tile makes.</summary>
    public string CardDir => AudioOnly || filling && !fillList && saved.Pref == 0 ? SoundTo : saveDir;
    /// <summary>The card's Change: changes the folder for the kind the chosen tile makes.</summary>
    public void SetCardDir(string path, bool sound) { if (sound) SoundDir = path; else SaveDir = path; }

    private bool subs, sponsors, canTrim, canSubs, canSponsors;
    public bool Subs { get => subs; set { if (Set(ref subs, value)) { saved.Subs = value; SaveSoon(); } } }
    public bool Sponsors { get => sponsors; set { if (Set(ref sponsors, value)) { saved.Sponsors = value; SaveSoon(); } } }
    public bool CanTrim { get => canTrim; private set => Set(ref canTrim, value); }
    public bool CanSponsors { get => canSponsors; private set { if (Set(ref canSponsors, value)) Raise(nameof(ShowSponsors)); } }
    /// <summary>Sponsors are cut from whole videos only (their times belong to the whole video, not a part of it).</summary>
    public bool ShowSponsors => canSponsors && !Trimmed;
    /// <summary>Subtitles go into a video file, whole: not into sound-only files, and not into a cut-out part (their times would be off).</summary>
    public bool ShowSubs => canSubs && !AudioOnly && !Trimmed;

    private double trimLo, trimHi = 1, duration;
    public double TrimLo { get => trimLo; set { if (Set(ref trimLo, value)) Sizes(); } }
    public double TrimHi { get => trimHi; set { if (Set(ref trimHi, value)) Sizes(); } }
    public double Duration { get => duration; private set => Set(ref duration, value); }
    private bool Trimmed => canTrim && (trimLo > 0.0005 || trimHi < 0.9995);
    public string TrimText => info is null || !Trimmed ? "Whole video" : $"{Words.Clock(trimLo * info.Duration)} to {Words.Clock(trimHi * info.Duration)}";

    internal bool AudioOnly => Choices.FirstOrDefault(c => c.IsOn)?.Height == 0;
    public string TypeText => AudioOnly
        ? saved.AudioType switch { "m4a" => "M4A", "opus" => "Opus, smallest", "orig" => "As the site has it", _ => "MP3, plays everywhere" }
        : saved.VideoType switch { "orig" => "As the site has it, best quality", "webm" => "Smallest file (WebM)", _ => "MP4, plays everywhere" };
    public string[] TypeOptions => AudioOnly ? ["MP3, plays everywhere", "M4A", "Opus, smallest", "As the site has it"] : ["MP4, plays everywhere", "Smallest file (WebM)", "As the site has it, best quality"];
    public void SetType(int option)
    {
        if (AudioOnly) saved.AudioType = option switch { 1 => "m4a", 2 => "opus", 3 => "orig", _ => "mp3" };
        else saved.VideoType = option switch { 1 => "webm", 2 => "orig", _ => "mp4" };
        Raise(nameof(TypeText)); Raise(nameof(ShowQuality)); Sizes(); SaveSoon();
    }

    /// <summary>MP3's quality, shown when sound only is chosen as MP3.</summary>
    public bool ShowQuality => AudioOnly && saved.AudioType == "mp3";
    public static readonly (string Label, string Value)[] QualityOptions = [("Best (variable, about 245 kbps)", "0"), ("320 kbps", "320K"), ("192 kbps", "192K"), ("128 kbps", "128K")];
    public string QualityText => saved.Mp3Quality is { Length: > 1 } q && q != "0" ? q[..^1] + " kbps" : "Best (variable)";
    public void SetQuality(string value) { saved.Mp3Quality = value; Raise(nameof(QualityText)); Sizes(); SaveSoon(); }
    private int Kbps => saved.Mp3Quality is { Length: > 1 } q && int.TryParse(q[..^1], out int k) ? k : 0;

    // ---- subtitles in a chosen language ----------------------------------------------------------------------------

    private string subCode = "en", subName = "English";
    /// <summary>The languages this video has subtitles in, for the Change menu (machine-made ones say so).</summary>
    public (string Code, string Label)[] SubOptions => info is null ? [] : info.SubLangs.Select(l => (l.Code, l.Auto ? l.Name + " (machine-made)" : l.Name)).ToArray();
    public bool CanChangeSubs => info is { SubLangs.Count: > 1 };
    public string SubText => subName + ", built into the file";
    public void SetSubLang(string code)
    {
        if (info?.SubLangs.FirstOrDefault(l => l.Code == code) is not { Code: not null } lang) return;
        subCode = lang.Code; subName = lang.Name + (lang.Auto ? " (machine-made)" : "");
        saved.SubLang = lang.Code.EndsWith("-orig", StringComparison.Ordinal) ? lang.Code[..^5] : lang.Code; saved.SubName = lang.Name;
        Subs = true; Raise(nameof(SubText)); SaveSoon();
    }
    /// <summary>The track for a video just read: the language picked last if it has it, else English, else its first.</summary>
    private void PickSubs(VideoInfo read)
    {
        string want = saved.SubLang is { Length: > 0 } w ? w : "en", bare = want.Split('-')[0];
        static bool Of(string code, string lang) => code == lang || code.StartsWith(lang + "-", StringComparison.Ordinal);
        var langs = read.SubLangs;
        var pick = langs.FirstOrDefault(l => l.Code == want);
        if (pick.Code is null) pick = langs.FirstOrDefault(l => Of(l.Code, bare));
        if (pick.Code is null) pick = langs.FirstOrDefault(l => Of(l.Code, "en"));
        if (pick.Code is null && langs.Count > 0) pick = langs[0];
        if (pick.Code is null) { subCode = want; subName = saved.SubName is { Length: > 0 } n ? n : want; }
        else { subCode = pick.Code; subName = pick.Name + (pick.Auto ? " (machine-made)" : ""); }
        Raise(nameof(SubText)); Raise(nameof(CanChangeSubs));
    }

    /// <summary>Lets go of the link that was read: stops a read in flight, forgets its details, folds its card.</summary>
    private void Drop()
    {
        reading?.Cancel(); reading = null;
        if (info?.InfoFile is { } file) Engine.TryDelete(file);
        EndFill();
        info = null; HasInfo = false; More = false;
        if (Thumb is { } old)
        {
            bool mine = !thumbGiven;
            lettingGo = old;
            // The card is still folding away with the picture on it; let it finish before the picture is let go.
            DispatcherTimer.RunOnce(() => { if (Thumb == old) Thumb = null; if (mine) old.Dispose(); }, TimeSpan.FromMilliseconds(500));
        }
    }

    /// <summary>The user emptied the link box (Escape or Clear). Undo puts the link back.</summary>
    public void Clear()
    {
        string had = linkText.Trim();
        Reset();
        if (had.Length > 0) Push(new Undone { Text = had, Browser = fromBrowser == had, Note = "Cleared the link" });
    }

    private void Reset()
    {
        typing.Stop(); Drop();
        if (linkText.Length > 0) { linkText = ""; Raise(nameof(LinkText)); Raise(nameof(HasText)); }
        setupLink = null; setupHid = false;
        IsReading = HasError = CanGet = CanRetry = CanSignIn = CanOpen = Signing = needsSignIn = false; opened = null; justSigned = null; StopMine();
        HasLink = false;
    }

    // ---- trying again ---------------------------------------------------------------------------------------------

    private bool canRetry, canSignIn;
    /// <summary>The link could not be read: "Try again" is offered beside the reason.</summary>
    public bool CanRetry { get => canRetry; private set => Set(ref canRetry, value); }
    /// <summary>It is for want of a sign-in: "Change sign-in" is offered too.</summary>
    public bool CanSignIn { get => canSignIn; private set => Set(ref canSignIn, value); }
    /// <summary>"Try again": the link in the box is read once more. Pressed by hand, it may be read signed in even if the browser sent it.</summary>
    public bool Retry()
    {
        // A read of the app's own that is under way gives way to this one; the user's own is already what was asked for.
        if (Links(linkText).Length == 0 || (reading is not null && reading != quietRead)) return false;
        fromBrowser = null; readAgain = null; waits = 0;
        CanRetry = CanSignIn = CanOpen = CanGet = HasError = false; IsReading = Links(linkText).Length == 1;
        ReadLink();
        return true;
    }

    private bool needsSignIn;
    /// <summary>The sign-in the read under way goes with, "" while it is read signed out.</summary>
    private string readingWith = "";
    /// <summary>What the source looked like before the last try; null until it has been looked at.</summary>
    private string? lastStamp;
    /// <summary>Another sign-in was chosen, and what waits has not been tried with it yet.</summary>
    private bool sourceChanged;
    /// <summary>Counts the choices, so a look or a try begun with an earlier one is known for what it is.</summary>
    private int signInRound;
    /// <summary>The read that is the app's own try, while it runs.</summary>
    private CancellationTokenSource? quietRead;
    private static bool Waits(DownloadItem i) => i.SignInFailed && !i.Gone && i.State == ItemState.Failed;
    private bool Rereading => reading is not null && reading == quietRead;
    private bool Trying => Rereading || Items.Any(i => i.SignInTry && !i.Gone && i.State is (ItemState.Queued or ItemState.Running));
    private long lastTry;
    private int waits;
    private readonly DispatcherTimer signInTimer;
    /// <summary>While something waits on a sign-in: every few seconds its source's dates are looked at, nothing more.</summary>
    private async void SignInTick()
    {
        // While a try runs the watch goes on, so the waits keep growing and a change meanwhile is seen after it.
        if (closing || Engine.SignIn.Length == 0 || !(needsSignIn || Trying || Items.Any(Waits))) { StopWaiting(); return; }
        // (A look at an earlier choice, stuck on a share that is gone, does not hold this one up.)
        int round = signInRound; string? now;
        if (stamping == round || Rereading || !(needsSignIn || Items.Any(Waits))) return;
        stamping = round;
        try { now = await Task.Run(SignInSource.Stamp); }
        catch (Exception) { now = ""; }   // whatever a folder or file throws, the watch is not worth a crash
        finally { if (stamping == round) stamping = -1; }
        // What was found belongs to the choice it was looked up for.
        if (closing || round != signInRound || Rereading || !(needsSignIn || Items.Any(Waits))) return;
        if (sourceChanged) { SignInChanged(now); return; }
        if (now is null) { StopWaiting(); return; }   // nothing will change by itself: picking another sign-in starts the watch again
        if (lastStamp is null) { lastStamp = now; return; }   // "" too: a folder that can be looked at again is a change
        // A browser in use writes to its files all the time, so each try that changes nothing doubles the wait for the
        // next (8 seconds, up to 4 minutes). Coming back to the window starts over.
        if (now.Length == 0 || now == lastStamp || Environment.TickCount64 - lastTry < 8000L << Math.Min(waits, 5)) return;
        SignInChanged(now);
    }
    /// <summary>The next read is the app's own even though it shows itself (see ReadAgainNewer).</summary>
    private bool rereadQuiet;
    private int stamping = -1;
    /// <summary>The window came to the front, perhaps from signing in somewhere: what waits on it is looked at now.</summary>
    public void Returned() { if (mine is { Visit: true }) LookMine(); if (!signInTimer.IsEnabled) return; waits = 0; SignInTick(); }
    private void WaitForSignIn(string? asItWas = null)
    {
        if (Demo.On || closing || Engine.SignIn.Length == 0 || OwnBrowser.Is(Engine.SignIn) || MyBrowser.Is(Engine.SignIn) || signInTimer.IsEnabled) return;
        lastStamp = asItWas; lastTry = Environment.TickCount64; waits = 0;
        signInTimer.Start(); SignInTick();   // at once, so the first look is of the files as they were when it failed
    }
    private const string ByItself = " It’ll try again by itself.";
    private void StopWaiting()
    {
        signInTimer.Stop(); lastStamp = null; sourceChanged = false;
        if (Error.EndsWith(ByItself, StringComparison.Ordinal)) Error = Error[..^ByItself.Length];   // it no longer does
    }
    /// <summary>The sign-in changed: the link that waits on one is read again, quietly, and the rows that failed for want of one go again.</summary>
    private void SignInChanged(string? stamp)
    {
        lastStamp = stamp; lastTry = Environment.TickCount64; waits++; sourceChanged = false;
        foreach (var item in Items.Where(Waits).ToArray()) { item.SignInFailed = false; item.SignInTry = true; item.Error = null; item.Req.Retried = false; item.State = ItemState.Queued; }
        Pump(); SaveSoon();
        if (needsSignIn && reading is null) ReadLink(quiet: true);
    }

    /// <param name="quiet">A try of the app's own: the reason stays up until there is something better to show.</param>
    private async void ReadLink(bool quiet = false)
    {
        if (Demo.On) return;   // pictures of the app never touch the web
        MyBrowser.LeaveClosed(quiet || rereadQuiet); rereadQuiet = false;
        typing.Stop();   // whoever asked, there is one read per text, not one from the timer and one beside it
        var links = Links(linkText);
        if (links.Length == 0) { IsReading = false; HasLink = false; return; }
        // The same needs whether it is one link, several, or a list.
        if (Engine.YtDlp is null) { Fail("The download engine (yt-dlp) isn’t on this PC yet.", canGet: true); return; }
        if (!Engine.HasFfmpeg) { Fail("ffmpeg isn’t on this PC. The Grabber needs it to join the picture and sound.", canGet: true); return; }
        if (!Engine.HasDeno && links.Any(Engine.NeedsDeno)) { Fail("YouTube links need a helper (deno) that isn’t on this PC yet.", canGet: true); return; }
        if (links.Length > 1)
        {
            Show(new VideoInfo { Batch = links, Title = $"{links.Length} links", By = string.Join(", ", links.Select(l => new Uri(l).Host.Replace("www.", "")).Distinct().Take(3)) }, null);
            return;
        }
        reading?.Cancel();
        // "reading" names the one read that may show itself. Any newer text, or a newer read, takes the name away.
        var cts = reading = new CancellationTokenSource();
        quietRead = quiet ? cts : null;
        readingWith = "";
        int round = signInRound;
        needsSignIn = false;
        if (!quiet) { BeginFill(links[0]); IsReading = true; CanRetry = CanSignIn = CanOpen = false; }
        VideoInfo? read = null; Bitmap? picture = null, kept = null;
        Task<string?>? before = null;   // how the sign-in looked as the try with it began: a change while it runs is a change
        try
        {
            try { read = await Engine.ProbeAsync(links[0], cts.Token); }
            // The sign-in is used only when a site asks for one, never by default: everything else is read signed out.
            catch (EngineException e) when (Engine.SignIn.Length > 0 && Engine.WantsSignIn(e.Raw) && reading == cts && links[0] == fromBrowser)
            {
                throw new EngineException(Engine.CanSign(links[0]) ? "This link came from your browser, so The Grabber didn’t use your sign-in. Try again to read it signed in." : e.Message, e.Raw);
            }
            catch (EngineException e) when (Engine.CanSign(links[0]) && Engine.WantsSignIn(e.Raw) && reading == cts)
            {
                string source = readingWith = Engine.SignIn;
                before = Task.Run(SignInSource.Stamp);
                // Seen before the try, so a change during it counts. A share that does not answer is not waited for long.
                await Task.WhenAny(before, Task.Delay(1000, cts.Token));
                cts.Token.ThrowIfCancellationRequested();
                if (!before.IsCompletedSuccessfully) before = null;
                if (round != signInRound) throw new EngineException(Engine.OtherSignIn, e.Raw);   // it is read again with the new one
                read = await Engine.ProbeAsync(links[0], cts.Token, signIn: true, with: source);
            }
            // The picture is worth a short wait so the card arrives whole, but never holds it up for long.
            if (read.ThumbUrl.Length > 0 && reading == cts && !(filling && PictureIn))
            {
                var mine = read;
                var fetch = Thumbs.FetchAsync(read.ThumbUrl, cts.Token);
                if (await Task.WhenAny(fetch, Task.Delay(1200, cts.Token)) == fetch) picture = await fetch;
                else _ = fetch.ContinueWith(t => Dispatcher.UIThread.Post(() =>
                {
                    if (!t.IsCompletedSuccessfully || t.Result is not { } late) return;
                    if (reading == cts && info != mine) { kept?.Dispose(); kept = late; return; }   // here before the card is: it goes on it with the rest
                    if (info == mine && Thumb is null) { Thumb = late; thumbGiven = false; PictureIn = true; } else late.Dispose();
                }), TaskScheduler.Default);
            }
            // A YouTube channel's own link lists its tabs (Videos, Live, Shorts), not videos: it is read as its Videos tab,
            // so its videos can be chosen, and the ones not taken before found.
            if (read.Nested && reading == cts && ChannelVideos(links[0]) is { } videos)
            {
                Engine.TryDelete(read.InfoFile);
                try { read = await Engine.ProbeAsync(videos, cts.Token); read.Url = videos; }
                catch (EngineException) { }   // the tabs then stay as they were read
            }
            if (read.IsPlaylist && read.ListId is { } list) { var r = read; r.Taken = await Task.Run(() => Lists.Taken(list)); }
            if (reading != cts) throw new OperationCanceledException();
            if (picture is null) { picture = kept; kept = null; }
            Show(read, picture);
            if (read.SignIn) Prove(read.SignSource, OwnBrowser.Site(links[0]));
        }
        catch (OperationCanceledException) { Engine.TryDelete(read?.InfoFile); picture?.Dispose(); kept?.Dispose(); }
        catch (EngineException e)
        {
            // Signing in, in the user's own browser, is under way and this was only a look at whether it is done.
            if (reading == cts && quiet && mine is not null && Engine.WantsSignIn(e.Raw)) return;
            if (reading == cts && await ReadAgainNewer(e, cts)) return;
            if (reading == cts)
            {
                Fail(e.Message);
                // A link the browser sent waits for a press; the user's own is read again when the sign-in changes.
                CanSignIn = Engine.WantsSignIn(e.Raw) || Engine.CookieTrouble(e.Raw);
                needsSignIn = CanSignIn && links[0] != fromBrowser;
                if (CanSignIn) Offer(e, links[0]);
                if (needsSignIn)
                {
                    // Only here is it known that the app will try again, so only here is it said.
                    if (Engine.SignIn.Length > 0 && !OwnBrowser.Is(Engine.SignIn) && !MyBrowser.Is(Engine.SignIn)) Error = e.Message + ByItself;
                    WaitForSignIn(before is { IsCompletedSuccessfully: true } && round == signInRound ? before.Result : "");   // not known: one more try, a little later
                    if (round != signInRound && Engine.CanSign(links[0])) { sourceChanged = true; signInTimer.Start(); SignInTick(); }   // another was chosen while it was being read
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            if (reading == cts) Fail(e is System.ComponentModel.Win32Exception ? "The download engine couldn’t start." : "The Grabber couldn’t save to its own folder: " + Engine.CacheDir);
        }
        finally { if (reading == cts) { reading = null; if (quiet && mineAgain) LookMine(); } }   // a read that has ended is not "a read in flight"
    }

    /// <summary>A YouTube channel's link without a tab ("youtube.com/@name"), as the link to its Videos tab; otherwise null.</summary>
    private static string? ChannelVideos(string link)
    {
        if (!Engine.NeedsDeno(link) || !Uri.TryCreate(link, UriKind.Absolute, out var uri)) return null;
        var parts = uri.AbsolutePath.Trim('/').Split('/');
        bool channel = parts.Length == 1 && parts[0].StartsWith('@') || parts.Length == 2 && parts[0] is "channel" or "c" or "user";
        return channel ? $"{uri.Scheme}://{uri.Host}/{string.Join('/', parts)}/videos" : null;
    }

    private string readingText = "Reading the link";
    public string ReadingText { get => readingText; private set => Set(ref readingText, value); }
    /// <summary>The text whose read already had its one more try with a newer engine.</summary>
    private string? readAgain;

    /// <summary>
    /// A read that failed in a way a newer yt-dlp might fix (sites change, and an old engine is usually the first thing
    /// to break) is tried once more after the engine is brought up to date, as a download is. Only when nothing else
    /// is running, since the engine cannot be replaced while it works. True when the read was started again.
    /// </summary>
    private async Task<bool> ReadAgainNewer(EngineException e, CancellationTokenSource cts)
    {
        string text = linkText;
        if (readAgain == text || !Engine.MaybeEngine(e.Raw ?? e.Message) || working.Count > 0 || updating || engineBusy || probing || Demo.On) return false;
        engineBusy = true;
        try
        {
            string? have = await Engine.VersionAsync(), newest = await Engine.LatestVersionAsync();
            if (newest is null || (have == newest && Engine.OwnsYtDlp) || reading != cts || working.Count > 0) return false;
            // Spent only now, when an update is really tried: a look that could not be made leaves it for the next read.
            readAgain = text;
            ReadingText = "Updating the engine, then reading again";
            await Engine.InstallAsync(); Checked(); Engine.LookAgain();
        }
        catch (Exception x) when (x is EngineException or IOException or HttpRequestException or OperationCanceledException or System.ComponentModel.Win32Exception or UnauthorizedAccessException or InvalidDataException) { return false; }
        finally { engineBusy = false; ReadingText = "Reading the link"; }
        if (reading != cts || linkText != text) return true;   // the box changed meanwhile: that text has its own read
        reading = null; rereadQuiet = true;
        ReadLink();
        return true;
    }

    private void Fail(string message, bool canGet = false) { IsReading = false; Error = message; CanGet = canGet; CanRetry = !canGet; CanSignIn = CanOpen = false; HasError = true; }

    /// <summary>Fetches whichever part of the engine is missing, then reads the link that was waiting.</summary>
    public async Task GetEngine()
    {
        CanGet = false;
        string text = linkText;
        void Progress(string at) { if (linkText == text) Error = at; }   // another link has its own words
        try
        {
            if (Engine.YtDlp is null) { Progress("Getting yt-dlp from its makers"); await Engine.InstallAsync(); Engine.LookAgain(); }
            if (!Engine.HasFfmpeg)
            {
                Progress("Getting ffmpeg");
                await Engine.InstallFfmpegAsync(new Progress<double>(part => Progress($"Getting ffmpeg, {part * 100:0}%")));
            }
            if (!Engine.HasDeno)
            {
                Progress("Getting deno, which YouTube links need");
                try { await Engine.InstallDenoAsync(new Progress<double>(part => Progress($"Getting deno, which YouTube links need, {part * 100:0}%"))); }
                // Only YouTube needs it: a link from anywhere else goes ahead, and deno is asked for again when it matters.
                catch (Exception e) when ((e is HttpRequestException or IOException or OperationCanceledException or UnauthorizedAccessException or InvalidDataException) && !Links(linkText).Any(Engine.NeedsDeno)) { }
            }
            // Another link is there now, with a read of its own; only one that waits for this very thing is read.
            if (linkText != text && !(CanGet && HasError && reading is null && linkText.Length > 0)) return;
            HasError = false; IsReading = Links(linkText).Length == 1; ReadLink();
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException or UnauthorizedAccessException or InvalidDataException) { if (linkText == text) Fail("Couldn’t download it. Check your connection and try again.", canGet: true); }
    }

    internal void Show(VideoInfo read, Bitmap? picture)
    {
        info = read;
        Raise(nameof(SignedText));
        // Filled in as it stands when the card is up already; a picture that came early stays.
        bool filled = filling;
        fill?.Cancel(); fill = null;
        if (filled && PictureIn) { if (picture != Thumb) picture?.Dispose(); }
        else
        {
            if (Thumb is { } was && was != picture && was != lettingGo && !thumbGiven) { Thumb = null; was.Dispose(); }   // left from a try that failed
            Thumb = picture; thumbGiven = false;
        }
        PictureIn = Thumb is not null;
        Title = read.Title;
        Length = read.Batch is null && !read.IsPlaylist && read.Duration > 0 ? Words.Clock(read.Duration) : "";
        var heights = read.Video.Select(v => v.Height).Distinct().OrderByDescending(h => h).ToList();
        Detail = string.Join(" · ", new[]
        {
            read.By,
            read.IsPlaylist ? (read.Count > 0 ? $"Playlist of {read.Count}" : "Playlist") : Words.Length(read.Duration),
            heights.Count > 0 ? "up to " + Words.Tall(heights[0]) : "",
        }.Where(s => s.Length > 0));
        DetailBy = read.By;
        DetailRest = Detail[read.By.Length..];
        trimLo = 0; trimHi = 1; Raise(nameof(TrimLo)); Raise(nameof(TrimHi));
        Duration = read.Duration;
        CanTrim = read.Batch is null && !read.IsPlaylist && read.Duration > 2;
        canSubs = read.HasSubs || read.IsPlaylist || read.Batch is not null;
        PickSubs(read);
        LookForSeen(read);
        CanSponsors = read.Site.Contains("youtube", StringComparison.OrdinalIgnoreCase) || read.Batch is not null;

        Entries.Clear(); Picking = false;
        for (int i = 0; i < read.Entries.Count; i++) Entries.Add(new Entry { Number = i + 1, Id = read.Entries[i].Id, Title = read.Entries[i].Title, Length = read.Entries[i].Duration > 0 ? Words.Clock(read.Entries[i].Duration) : "" });
        // What this list has given before: the new ones are counted from the list just read, against a small file of ids.
        taken = read.Taken ?? [];
        Fresh = Entries.Count(e => !taken.Contains(e.Id));
        if (taken.Count > 0 && Entries.Count > 0 && !read.Nested) { Detail += Fresh == 0 ? " · none new" : $" · {Fresh} new"; DetailRest = Detail[read.By.Length..]; }
        newOnly = read.ListId is { } list && !read.Nested && Entries.Count > 0 && saved.NewOnly.Contains(list);
        if (newOnly) foreach (var e in Entries) e.IsOn = !taken.Contains(e.Id);
        Raise(nameof(NewOnly)); Raise(nameof(CanNewOnly)); Raise(nameof(NewText)); Raise(nameof(Following));
        Raise(nameof(CanPick)); Raise(nameof(PickText));

        var made = new List<Choice>();
        if (heights.Count == 0)
        {
            // Nothing read ahead (a playlist or several links), or a site that names no sizes: offer the usual steps.
            made.Add(new Choice { Label = "Best", Height = Request.Best });
            if (read.IsPlaylist || read.Batch is not null) { made.Add(new Choice { Label = "1080p", Height = 1080 }); made.Add(new Choice { Label = "720p", Height = 720 }); }
        }
        else
        {
            int top = heights[0];
            made.Add(new Choice { Label = top > 1080 ? "Best, " + Words.Tall(top) : Words.Tall(top), Height = top > 1080 ? Request.Best : top });
            foreach (int step in (int[])[1080, 720, 480, 360])
                if (made.Count < 3 && step < top && heights.FirstOrDefault(h => h <= step) is > 0 and var h && made.All(c => c.Height != h))
                    made.Add(new Choice { Label = Words.Tall(h), Height = h });
        }
        made.Add(new Choice { Label = "Audio only", Height = 0 });
        if (filled) Take(made); else { Choices.Clear(); foreach (var c in made) Choices.Add(c); }
        Picked0().IsOn = true;
        Raise(nameof(TypeText)); Raise(nameof(ShowQuality)); Raise(nameof(CardDir)); Sizes();
        RestIn = true;
        HasInfo = true;   // before the reading ends: the card that is up does not close in between
        ListRows();
        StopMine(keep: true); IsReading = false; HasError = CanRetry = CanSignIn = CanOpen = Signing = false; HasLink = true;
        ListRows();
    }

    /// <summary>
    /// The tiles just worked out go into the ones already on the card, so each fills in where it stands. The last is sound,
    /// and stays the last; the ones not needed go.
    /// </summary>
    private void Take(List<Choice> made)
    {
        foreach (var c in Choices) c.IsOn = false;
        while (Choices.Count > made.Count) Choices.RemoveAt(Choices.Count - 2);
        for (int i = 0; i < Choices.Count; i++) { Choices[i].Label = made[i].Label; Choices[i].Height = made[i].Height; Choices[i].Known = Choices[i].Sized = true; }
    }

    // ---- picking videos of a playlist ---------------------------------------------------------------------------

    public bool CanPick => Entries.Count > 1;

    // ---- only the new ones ---------------------------------------------------------------------------------------

    private HashSet<string> taken = [];
    private bool newOnly;
    /// <summary>How many videos of the list just read have not been taken before.</summary>
    public int Fresh { get; private set; }
    /// <summary>Offered for a list of videos; not for a channel read as its tabs (Videos, Shorts, Live), whose entries are lists.</summary>
    public bool CanNewOnly => Entries.Count > 0 && info is { ListId: not null, Nested: false };
    public string NewText => taken.Count == 0 ? "Nothing from this list yet" : Fresh == 0 ? "Nothing new since last time" : Fresh == Entries.Count ? $"All {Fresh} are new" : $"{Fresh} new of {Entries.Count}";
    /// <summary>Take only the videos of this list that were not taken before. Remembered for each list.</summary>
    public bool NewOnly
    {
        get => newOnly;
        set
        {
            if (!Set(ref newOnly, value) || info?.ListId is not { } list) return;
            saved.NewOnly.Remove(list);
            if (value) saved.NewOnly.Add(list);
            foreach (var e in Entries) e.IsOn = !value || !taken.Contains(e.Id);
            Raise(nameof(PickText)); Sizes(); SaveSoon();
        }
    }
    private bool picking;
    public bool Picking { get => picking; set { if (Set(ref picking, value)) Raise(nameof(PickLink)); } }
    public string PickLink => picking ? "Done choosing" : "Choose";
    private int Picked => Entries.Count(e => e.IsOn);
    public string PickText => Picked == Entries.Count ? $"All {Entries.Count}" : $"{Picked} of {Entries.Count}";
    public void Toggle(Entry entry) { entry.IsOn = !entry.IsOn; Raise(nameof(PickText)); Sizes(); }
    public void PickAll(bool on) { foreach (var e in Entries) e.IsOn = on; Raise(nameof(PickText)); Sizes(); }

    /// <summary>The chosen videos the way yt-dlp wants them: runs joined ("1-3,7"), or null for the whole list.</summary>
    private string? PickedItems()
    {
        if (Entries.Count == 0 || Picked == Entries.Count) return null;
        var parts = new List<string>(); int start = -1, last = -1;
        foreach (var e in Entries.Where(e => e.IsOn))
        {
            if (e.Number == last + 1) { last = e.Number; continue; }
            if (start > 0) parts.Add(start == last ? $"{start}" : $"{start}-{last}");
            start = last = e.Number;
        }
        if (start > 0) parts.Add(start == last ? $"{start}" : $"{start}-{last}");
        return string.Join(',', parts);
    }

    public void Pick(Choice choice)
    {
        if (choice.Height < 0) return;   // a place held on a card still being filled in
        foreach (var c in Choices) c.IsOn = c == choice;
        saved.Pref = choice.Height; SaveSoon();
        Raise(nameof(TypeText)); Raise(nameof(ShowQuality)); Raise(nameof(CardDir)); Sizes();
    }

    /// <summary>Works out each tile's size and the line beside the Download word.</summary>
    private void Sizes()
    {
        Raise(nameof(TrimText)); Raise(nameof(ShowSubs)); Raise(nameof(ShowSponsors));
        if (info is null) return;
        double part = Trimmed ? Math.Max(0.001, trimHi - trimLo) : 1;
        foreach (var c in Choices)
        {
            long bytes = 0;
            if (c.Height == 0) bytes = info.AudioBytes;
            else if (info.Video.Count > 0)
            {
                int cap = c.Height, at = info.Video.Where(v => v.Height <= cap).Select(v => v.Height).DefaultIfEmpty(0).Max();
                var fits = info.Video.Where(v => v.Height == at).ToList();
                // The same choice the engine will make: the common kind when MP4 is wanted and it exists at this size.
                var avc = fits.Where(v => v.Kind == Kinds.Avc).ToList();
                if (saved.VideoType == "mp4" && avc.Count > 0) fits = avc;
                // For the smallest file it takes the newest kind there is at this size (AV1, then VP9, and so on down).
                else if (saved.VideoType == "webm" && fits.Count > 0) { int newest = fits.Max(v => v.Kind); fits = fits.Where(v => v.Kind == newest).ToList(); }
                var stated = fits.Where(v => v.Exact).ToList();
                if (stated.Count > 0) fits = stated;
                // Among those, the engine takes the smoothest (most frames a second), then the fullest.
                var taken = fits.OrderByDescending(v => v.Fps).ThenByDescending(v => v.Bytes).FirstOrDefault();
                bytes = taken.Bytes;
                // The sound that goes with it: the kind the file type asks for when the site has it, else the fullest.
                // (One ready-made file already has its sound in it.)
                long voice = taken.Sound ? 0 : saved.VideoType switch { "webm" when info.OpusBytes > 0 => info.OpusBytes, "mp4" when info.AacBytes > 0 => info.AacBytes, _ => info.AudioBytes };
                if (bytes > 0) bytes += voice;
            }
            c.Bytes = (long)(bytes * part);
            // Sound as Opus is the site's own Opus when there is one; MP3 at a set bitrate is that bitrate for the length.
            if (c.Height == 0 && saved.AudioType == "opus" && info.OpusBytes > 0) c.Bytes = (long)(info.OpusBytes * part);
            if (c.Height == 0 && saved.AudioType == "mp3" && Kbps > 0 && info.Duration > 0) c.Bytes = (long)(info.Duration * part * Kbps * 125);
            string kind = c.Height == 0 ? (saved.AudioType switch { "m4a" => "M4A", "opus" => "Opus", "orig" => "Sound", _ => "MP3" }) : "Video";
            c.Sub = c.Bytes > 0 ? $"{kind} · {Words.Size(c.Bytes)}" : kind;
        }
        var on = Choices.FirstOrDefault(c => c.IsOn);
        if (on is null) return;
        // Video comes with its sound, so that goes unsaid; only sound alone is worth saying.
        string? sound = on.Height == 0 ? "sound only" : null;
        int videos = Entries.Count > 0 ? Picked : info.Count;
        if (Entries.Count > 0 && videos == 0) { GoNote = newOnly && Fresh == 0 ? "Nothing new in this list" : "No videos chosen"; return; }
        string lead = info.Batch is { } batch ? $"{batch.Length} downloads" : info.IsPlaylist && videos > 0 ? (videos == 1 ? "1 video" : $"{videos} videos") : on.Bytes > 0 ? "About " + Words.Size(on.Bytes) : "";
        GoNote = sound is null ? lead : lead.Length > 0 ? $"{lead}, {sound}" : "Sound only";
    }

    // ---- downloads ----------------------------------------------------------------------------------------------

    // Keep every transfer in the scheduler. Only construct row controls for one page at a time.
    private const int PageSize = 40;
    private int page, pages = 1;
    private IReadOnlyList<DownloadItem>? pageRows;
    public IReadOnlyList<DownloadItem> PageRows => pageRows ?? Items;
    public bool HasPages => pages > 1;
    public bool PreviousPage => page > 0;
    public bool NextPage => page + 1 < pages;
    public string PageText => $"Page {page + 1} of {pages}";

    public void ChangePage(int delta)
    {
        page = Math.Clamp(page + delta, 0, pages - 1);
        RefreshPage();
    }

    private void RefreshPage()
    {
        if (Items.Count <= PageSize && pageRows is null) return;
        int count = Matches.Count();
        pages = Math.Max(1, (count + PageSize - 1) / PageSize);
        page = Math.Min(page, pages - 1);
        var rows = Items.Count <= PageSize ? null : Matches.Skip(page * PageSize).Take(PageSize).ToArray();
        if (rows is null || pageRows is null || !pageRows.SequenceEqual(rows))
        {
            pageRows = rows;
            Raise(nameof(PageRows));
        }
        Raise(nameof(HasPages)); Raise(nameof(PreviousPage)); Raise(nameof(NextPage)); Raise(nameof(PageText));
    }

    public bool HasItems => Items.Count > 0;
    public bool HasOlder => older.Count > 0;
    public string OlderText => older.Count > 0 ? $"Show {older.Count} older" : "";
    private void ListChanged() { Raise(nameof(HasItems)); Raise(nameof(IsBare)); Raise(nameof(GrabbedCount)); Raise(nameof(ShowSearch)); QueueChanged(); }

    // ---- searching the list --------------------------------------------------------------------------------------

    private int status;
    public int Status
    {
        get => status;
        set { if (value >= 0 && Set(ref status, value)) FilterChanged(); }
    }
    private bool Filtering => status != 0 || !string.IsNullOrWhiteSpace(query);
    private void FilterChanged()
    {
        page = 0;
        if (Filtering && older.Count > 0) ShowOlder();
        foreach (var item in Items) item.Hit = Fits(item);
        Raise(nameof(ShowSearch)); QueueChanged();
    }

    private IEnumerable<DownloadItem> Matches => Items.Where(i => !i.Gone && i.Hit);
    private static bool EndedState(ItemState state) => state is ItemState.Done or ItemState.Failed;
    private static bool CanPause(DownloadItem i) => i.State is ItemState.Queued or ItemState.Running or ItemState.Finishing;
    public bool CanPauseAll => Matches.Any(i => i.State == ItemState.Queued || (CanPause(i) && i.StopFor is null));
    public bool CanResumeAll => Matches.Any(i => i.State == ItemState.Paused) || older.Any(o => !EndedState((ItemState)o.State));
    public int CompletedCount => Matches.Count(i => i.State == ItemState.Done) + older.Count(i => (ItemState)i.State == ItemState.Done);
    public int GrabbingCount => Matches.Count(i => i.State is ItemState.Running or ItemState.Finishing);
    public bool HasCompleted => CompletedCount > 0;
    public bool IsGrabbing => GrabbingCount > 0;
    public bool BothCounts => HasCompleted && IsGrabbing;
    public bool PlainHeading => !HasCompleted && !IsGrabbing;
    public string QueueSummary
    {
        get
        {
            int waiting = Matches.Count(i => i.State == ItemState.Queued);
            int paused = Matches.Count(i => i.State == ItemState.Paused) + older.Count(o => !EndedState((ItemState)o.State));
            int failed = Matches.Count(i => i.State == ItemState.Failed) + older.Count(o => (ItemState)o.State == ItemState.Failed);
            var parts = new List<string>();
            if (waiting > 0) parts.Add($"{waiting} waiting");
            if (paused > 0) parts.Add($"{paused} paused");
            if (failed > 0) parts.Add($"{failed} failed");
            return parts.Count == 0 && Filtering && PlainHeading ? "No matching downloads" : string.Join(" · ", parts);
        }
    }

    private string transferText = "";
    public string TransferText { get => transferText; private set => Set(ref transferText, value); }

    // All live rows count, including ones hidden by a search. Paused work has no completion time.
    public void UpdateTransfer()
    {
        double rate = 0, left = 0, longest = 0;
        bool known = true;
        foreach (var row in Items)
        {
            if (row.Gone || !CanPause(row)) continue;
            var t = row.Transfer();
            rate += t.Rate;
            if (t.Remaining is not long bytes) { known = false; continue; }
            left += bytes;
            if (row.State == ItemState.Running && t.Rate > 0) longest = Math.Max(longest, bytes / t.Rate);
            else if (row.State != ItemState.Queued) known = false;
        }
        TransferText = rate < 1 ? "" : $"Whole queue  ·  {Words.Size((long)rate)}/s" +
            (known && left > 0 ? $"  ·  about {Words.Left(Math.Max(longest, left / rate))}" : "  ·  time unknown");
    }

    private void QueueChanged()
    {
        if (status != 0) foreach (var item in Items) item.Hit = Fits(item);
        Raise(nameof(HasEnded)); Raise(nameof(HasManyFailed)); Raise(nameof(FoundText));
        RefreshPage(); UpdateTransfer();
        Raise(nameof(CompletedCount)); Raise(nameof(GrabbingCount)); Raise(nameof(HasCompleted));
        Raise(nameof(IsGrabbing)); Raise(nameof(BothCounts)); Raise(nameof(PlainHeading));
        Raise(nameof(CanPauseAll)); Raise(nameof(CanResumeAll)); Raise(nameof(QueueSummary));
    }

    private void Pause(DownloadItem item)
    {
        item.StopFor = ItemState.Paused;
        if (item.Proc is { } p) Engine.Kill(p);
        else if (!working.Contains(item)) item.State = ItemState.Paused;
    }

    public void PauseAll()
    {
        foreach (var item in Matches.Where(CanPause).ToArray()) Pause(item);
        Number(); SaveSoon();
    }

    public void ResumeAll()
    {
        if (older.Any(o => !EndedState((ItemState)o.State))) ShowOlder();
        foreach (var item in Matches.Where(i => i.State == ItemState.Paused && !working.Contains(i)).ToArray())
            item.State = ItemState.Queued;
        Pump(); SaveSoon();
    }

    private string query = "";
    /// <summary>What is typed in the list's search box: rows whose title has every word in it stay, the rest fold away.</summary>
    public string Query
    {
        get => query;
        set
        {
            if (!Set(ref query, value ?? "")) return;
            FilterChanged();
        }
    }
    private bool Fits(DownloadItem item)
    {
        if (status switch
        {
            1 => !CanPause(item),
            2 => item.State != ItemState.Paused,
            3 => item.State != ItemState.Done,
            4 => item.State != ItemState.Failed,
            _ => false
        }) return false;
        if (query.Length == 0) return true;
        foreach (string word in query.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            if (!item.Title.Contains(word, StringComparison.OrdinalIgnoreCase) && !item.Label.Contains(word, StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }
    /// <summary>The search box comes once the list is long.</summary>
    public bool ShowSearch => GrabbedCount > 3 || query.Length > 0 || status != 0;
    public string FoundText => !Filtering ? "" : $"{Items.Count(i => !i.Gone && i.Hit)} of {GrabbedCount}";
    /// <summary>How many downloads the list holds (those not shown yet included), for the search result total.</summary>
    public int GrabbedCount => Items.Count(i => !i.Gone) + older.Count;

    public void ShowOlder()
    {
        foreach (var s in older) Items.Add(FromSaved(s));
        older.Clear(); Raise(nameof(HasOlder)); Raise(nameof(OlderText)); Raise(nameof(HasManyFailed)); Raise(nameof(GrabbedCount));
        foreach (var item in Items) item.Hit = Fits(item);
        QueueChanged(); LoadThumbs();
    }

    public void Download()
    {
        if (info is null || !HasInfo || Choices.FirstOrDefault(c => c.IsOn) is not { Height: >= 0 } choice) return;
        if (Entries.Count > 0 && Picked == 0) return;   // nothing chosen from the list
        var read = info;
        // "Only the new ones" always names its videos by id, whatever share of the list they are: without them the
        // engine would take the whole list. Very many go in batches the engine's command line can hold.
        bool adding = newOnly && read.IsPlaylist;
        List<string[]?> batches = adding ? [.. Engine.Batches(Entries.Where(e => e.IsOn).Select(e => e.Id))] : [null];
        foreach (string url in read.Batch ?? [read.Url])
        foreach (var batch in batches)
        {
            var req = new Request
            {
                Url = url, InfoFile = read.InfoFile, Height = choice.Height, Dir = choice.Height == 0 ? SoundTo : saveDir,
                Type = choice.Height == 0 ? saved.AudioType : saved.VideoType,
                Quality = saved.Mp3Quality, Names = saved.Names, VideoKey = read.Batch is null && !read.IsPlaylist ? read.VideoKey : null,
                SubLang = subCode, SubExact = read.Batch is null && !read.IsPlaylist && read.SubLangs.Any(l => l.Code == subCode),
                Subs = subs && ShowSubs, Sponsors = sponsors && canSponsors && !Trimmed, Playlist = read.IsPlaylist,
                Start = Trimmed ? trimLo * read.Duration : 0, End = Trimmed && trimHi < 0.9995 ? trimHi * read.Duration : 0,
                ExpectBytes = choice.Bytes, Items = adding ? null : PickedItems(), Ids = adding ? batch : PickedItems() is null ? null : Entries.Where(e => e.IsOn).Select(e => e.Id).ToArray(), SignIn = read.SignIn,
                Length = read.Duration, Tall = TallFor(choice.Height), ListId = read.ListId, Adding = newOnly && read.IsPlaylist,
                AddTo = newOnly && read.IsPlaylist ? Lists.Folder(read.ListId, choice.Height == 0 ? SoundTo : saveDir) : null,
            };
            if (read is { IsPlaylist: true, Nested: false, Batch: null } && req.Ids is null) req.Listed = Entries.Count;
            if (req.IsPart) (req.Whole, req.CutShare) = PartPlan(req, choice.Bytes, read);
            string named = batches.Count > 1 ? $"{read.Title} ({batches.IndexOf(batch) + 1} of {batches.Count})" : read.Title;
            var item = new DownloadItem { Req = req, Label = choice.Label.StartsWith("Best", StringComparison.Ordinal) ? "Best" : choice.Label, Title = read.Batch is null ? named : Short(url), NeedsTitle = read.Batch is not null, Thumb = read.Batch is null ? Thumb : null };
            item.State = ItemState.Queued;
            Add(item);
            if (read.Batch is null && Thumb is { } picture) { thumbGiven = true; Thumbs.Keep(picture, item.Id); if (batch != batches[0]) item.Thumb = null; }
        }
        ListChanged();
        usedLink = read.Batch is null ? read.Url : null;
        // A followed list takes its new videos the way it was taken this time.
        if (read.ListId is { } followed && saved.Follows.FirstOrDefault(f => f.ListId == followed) is { } follow) Fill(follow, read, choice);
        // The details file now belongs to the download.
        info = null;
        Reset();
        Pump(); SaveSoon();
    }

    /// <summary>The tallest picture the site has at or under the size asked for.</summary>
    private int TallFor(int height) => height == 0 || info is null ? 0 : info.Video.Where(v => v.Height <= height).Select(v => v.Height).DefaultIfEmpty(0).Max();

    /// <summary>
    /// How a part is best taken. YouTube hands a part out at under twice playback speed (measured 1.86x, the same
    /// whether it is copied or made anew), so five minutes of it take nearly three minutes, while the whole video comes
    /// at the line's full speed (seven seconds for the whole ten minutes of the test video). So the whole video is
    /// downloaded and the part cut here whenever that is expected to be quicker, counting the cut: making an MP4's
    /// picture anew runs about ten times playback speed at 720p (28 s for five minutes) and slower as it grows. Other
    /// sites hand out parts at full speed, so there the engine fetches only the part, as before. Returns whether to take
    /// it whole, and what share of the wait the cut is expected to be.
    /// </summary>
    private (bool Whole, double CutShare) PartPlan(Request req, long partBytes, VideoInfo read)
    {
        double length = req.PartLength;
        // With sponsors cut out, the engine removes them from the whole video before any cut here, which would shift the
        // part; the engine's own way cuts the part first. So that combination stays with the engine.
        if (length <= 0 || read.Duration <= 0 || req.Sponsors || !read.Site.Contains("youtube", StringComparison.OrdinalIgnoreCase)) return (false, 0);
        double line = saved.LineSpeed > 1e5 ? saved.LineSpeed : 4e6;   // 4 MB a second until a download has measured the line
        if (Limit() is > 0 and var cap) line = Math.Min(line, cap);   // a speed limit slows the whole download too
        long whole = (long)(partBytes / Math.Max(0.001, length / read.Duration));
        double fetch = whole > 0 ? whole / line : read.Duration / 20;
        bool make = req.Height > 0 && req.Type == "mp4";
        double cut = make ? length * 0.1 * Math.Max(0.3, req.Tall * (double)req.Tall / (720.0 * 720.0)) : 1;
        bool better = fetch + cut < length / 1.8;
        return (better, better ? cut / (fetch + cut) : 0);
    }

    /// <summary>The speed limit in bytes a second, 0 for none.</summary>
    private double Limit() => saved.RateLimit is { Length: > 1 } r && double.TryParse(r[..^1], System.Globalization.CultureInfo.InvariantCulture, out double mb) ? mb * (1 << 20) : 0;

    private void Add(DownloadItem item)
    {
        item.Hit = Fits(item);
        page = 0;
        Items.Insert(0, item);
        // Detach the full collection at the first page boundary, then update once per batch.
        if (Items.Count == PageSize + 1) RefreshPage();
        // Open the row once it is on screen, so it grows into place instead of popping in.
        Dispatcher.UIThread.Post(() => item.Shown = true, DispatcherPriority.Background);
    }

    private void Pump()
    {
        if (Demo.On || closing) { QueueChanged(); return; }   // pictures of the app never start the engine
        // While the engine is being replaced nothing new starts: the swap needs every engine stopped.
        if (updating) { QueueChanged(); if (working.Count > 0) clock.Start(); else clock.Stop(); return; }
        // Oldest waiting first.
        for (int i = Items.Count - 1; i >= 0 && working.Count < AtOnce; i--)
            if (Items[i] is { State: ItemState.Queued, Gone: false, WaitNote: null } next && !working.Contains(next)
                // Two downloads of one list never run side by side: the second rechecks what the first took when its turn comes.
                && (next.Req.ListId is not { } listId || !working.Any(w => w.Req.ListId == listId))) _ = Run(next);
        if (working.Count > 0) clock.Start(); else clock.Stop();
        Number();
    }

    /// <summary>The waiting rows learn their place in line: the lowest on the list goes first.</summary>
    private void Number()
    {
        QueueChanged();
        int place = 0;
        for (int i = Items.Count - 1; i >= 0; i--)
            if (Items[i] is { State: ItemState.Queued, Gone: false, WaitNote: null } waiting && !working.Contains(waiting)) waiting.Line(++place);
    }

    /// <summary>A waiting row goes to the front of the line: just under the lowest waiting row, which is where the next one is taken from.</summary>
    public void StartNext(DownloadItem item)
    {
        if (item.Gone || item.State != ItemState.Queued) return;
        int last = -1;
        for (int i = Items.Count - 1; i >= 0; i--) if (Items[i] is { State: ItemState.Queued, Gone: false } w && w != item && !working.Contains(w)) { last = i; break; }
        int from = Items.IndexOf(item);
        if (last < 0 || from < 0 || from >= last) return;
        Items.Move(from, last);
        Pump(); SaveSoon();
    }

    /// <summary>A waiting row taken to the back of the line.</summary>
    public void StartLast(DownloadItem item)
    {
        if (item.Gone || item.State != ItemState.Queued) return;
        int first = -1;
        for (int i = 0; i < Items.Count; i++) if (Items[i] is { State: ItemState.Queued, Gone: false } w && w != item && !working.Contains(w)) { first = i; break; }
        int from = Items.IndexOf(item);
        if (first < 0 || from < 0 || from <= first) return;
        Items.Move(from, first);
        Pump(); SaveSoon();
    }

    public bool CanMove(DownloadItem item) => item.Reorderable && !item.Gone && item.Hit && item.WaitNote is null && !working.Contains(item);

    /// <summary>A waiting row dragged onto another waiting row takes its place in line.</summary>
    public void MoveQueued(DownloadItem item, DownloadItem onto)
    {
        if (item == onto || !CanMove(item) || !CanMove(onto)) return;
        int from = Items.IndexOf(item), to = Items.IndexOf(onto);
        if (from < 0 || to < 0) return;
        // Rotate only visible reorderable slots. Hidden rows keep their priority.
        int step = Math.Sign(to - from), slot = from;
        for (int i = from + step; i != to + step; i += step)
        {
            if (!CanMove(Items[i])) continue;
            Items.Move(slot, i);
            if (Math.Abs(i - slot) > 1) Items.Move(i - step, slot);
            slot = i;
        }
        Number(); SaveSoon();
    }

    private async Task Run(DownloadItem item)
    {
        working.Add(item);
        item.StopFor = null; item.ResetProgress(); item.WaitNote = null; item.SignInFailed = false; item.SignInRound = signInRound; item.SignSource = item.Req.SignIn ? Engine.SignIn : "";
        item.State = ItemState.Running;
        // A part the engine fetches through ffmpeg reports only through ffmpeg's own lines.
        bool part = item.Req.IsPart && !item.Req.Whole;
        string? error = null; int code = -1; bool done = false, cutting = false;
        try
        {
            // "Only the new ones" queued twice, or behind a followed list's own look: what was taken meanwhile is left out.
            if (item.Req is { Adding: true, ListId: { } adding, Ids: { Length: > 0 } wanted } && !item.Req.IsPart)
            {
                var have = await Task.Run(() => Lists.Taken(adding));
                if (wanted.Any(have.Contains))
                {
                    var left = wanted.Where(id => !have.Contains(id)).ToArray();
                    if (item.StopFor is not null || item.Gone || closing) throw new NothingLeft();   // paused or canceled meanwhile
                    // All of it is there already. A working folder left by a try that was cut off on its way out goes.
                    if (left.Length == 0) { Clean(item); item.Req.AddTo = Lists.Folder(adding, item.Req.Dir) ?? item.Req.AddTo; item.Req.Ids = left; done = true; item.File = Directory.Exists(item.Req.AddTo) ? item.Req.AddTo : item.Req.Dir; throw new NothingLeft(); }
                    item.Req.Ids = left; item.Req.Items = null;   // the ids alone pick them: places in the list can shift
                }
                item.Req.Items = null;
                // The folder an earlier download of this list just made is the one to join.
                if (Lists.Folder(adding, item.Req.Dir) is { } joined) item.Req.AddTo = joined;
            }
            // So is what another row has put in this very folder meanwhile, taken the same way ("Only the new ones", most
            // likely): only a file it wrote down, and that is still there.
            // (For this try alone: it is looked at anew each time.)
            item.Req.Lent = null;
            if (item.Req is { Got: { Length: > 0 } mine, ListId: { } same, Followed: false } && item.File is { } folder)
            {
                var others = Items.Where(o => o != item && !o.Gone && o.Req.ListId == same && o.Req.SameKind(item.Req)).SelectMany(o => o.Req.Landed ?? []).Select(l => l.Split('	', 2)).Where(l => l.Length == 2 && !mine.Contains(l[0]) && (item.Req.Ids is not { Length: > 0 } asked || asked.Contains(l[0]))).ToArray();
                if (others.Length > 0)
                {
                    var there = await Task.Run(() => others.Where(l => string.Equals(Path.GetDirectoryName(l[1]), folder, StringComparison.OrdinalIgnoreCase) && File.Exists(l[1])).Select(l => l[0]).Distinct().ToArray());
                    if (there.Length > 0) item.Req.Lent = there;
                }
            }
            bool again = await Task.Run(() => Directory.Exists(Engine.StagePath(item.Req, item.Id)));
            item.Req.Again = again;
            string stage = await Task.Run(() => Engine.MakeStage(item.Req, item.Id));
            bool useInfo = item.Req.InfoFile is { } f && File.Exists(f);
            item.IdsPath = Path.Combine(stage, Engine.IdsFile);
            // What an earlier try brought (written down there as it landed) is not taken twice.
            if (item.Req is { Followed: false, IsPart: false } && await Task.Run(() => Engine.ReadGot(stage)) is { Count: > 0 } before) Brought(item, before);
            while (item.StopFor is null && !item.Gone)
            {
                string? said = null, cookies = null;
                MyBrowser.LeaveClosed(item.Req.Followed || item.SignInTry);
                string source = Engine.SignIn;
                item.SignSource = item.Req.SignIn ? source : "";
                // A second try that cannot even begin must not cost a list what the first one finished.
                try
                {
                    if (item.Req.SignIn) { await Engine.SignInReady(source, item.Req.Url); if (item.StopFor is not null || item.Gone || closing) break; }
                    // Off the window's thread when a sign-in goes along: a cookies file can be on a share that is gone.
                    List<string> args;
                    if (item.Req.SignIn) (args, cookies) = await Task.Run(() => (Engine.DownloadArgs(item.Req, stage, useInfo, source, out string? c), c));
                    else args = Engine.DownloadArgs(item.Req, stage, useInfo, source, out cookies);
                    if (item.StopFor is not null || item.Gone || closing) break;
                    // The cookies file has gone, or cannot be read: said, instead of a run that is stopped without a word.
                    if (cookies is not null && source.StartsWith("file:", StringComparison.Ordinal) && !File.Exists(cookies)) throw new SignInTrouble(SignInTrouble.Unusable);
                    using var p = Engine.Start(args);
                    Engine.Using(cookies, p);
                    item.Proc = p;
                    try
                    {
                        (code, said) = await Task.Run(async () =>
                        {
                            string? err = null, wants = null;
                            var errors = Task.Run(async () =>
                            {
                                while (await p.StandardError.ReadLineAsync() is { } l)
                                    // An engine too old for the arguments it is given says so in its own words ("yt-dlp: error: no such option").
                                    if (l.StartsWith("ERROR", StringComparison.Ordinal) || l.StartsWith("yt-dlp: error:", StringComparison.Ordinal)) { err = l; if (wants is null && Engine.WantsSignIn(l)) wants = l; }
                                    else if (part) item.FeedErr(l);
                            });
                            while (await p.StandardOutput.ReadLineAsync() is { } line) item.Feed(line);
                            await errors; await p.WaitForExitAsync();
                            // In a list, a later error must not hide an earlier request to sign in: that one can be acted on.
                            return (p.ExitCode, wants ?? err);
                        });
                    }
                    finally { item.Proc = null; Engine.Kill(p); }
                }
                catch (EngineException e) when (code > 0) { error = e.Message; break; }
                finally { Engine.Done(cookies); }
                // What this try finished, by id, goes into the working folder: a later try (after a pause) starts its
                // own count, and these files are still there to be delivered.
                if (!item.Req.IsPart) item.Req.Total = Math.Max(item.Req.Total, item.Req.Ids is { Length: > 0 } picked ? picked.Length : item.Count);
                // A link queued unread that turned out to be a list is one from here on, whatever a further try gets to say.
                if (item.IsList && item.Req is { IsPart: false, Followed: false })
                {
                    item.Req.Playlist = true;
                    if (item.NeedsTitle && item.ListName is { Length: > 0 } called) { item.Title = called; item.NeedsTitle = false; item.Hit = Fits(item); QueueChanged(); }
                }
                if (code != 0) item.Req.Again = again = true;
                error ??= said;   // the first reason is the useful one
                if (code == 0 || item.StopFor is not null || item.Gone) break;
                // Subtitles the site would not hand over (it turns requests away now and then) are not worth the video:
                // it is taken without them, once, and the row says so.
                if (item.Req.Subs && said is not null && said.Contains("subtitles", StringComparison.OrdinalIgnoreCase))
                {
                    item.Req.Subs = false; item.Label += " · no subtitles"; error = null; item.ResetProgress(); continue;
                }
                // A link queued unread can turn out to want a sign-in; with one chosen in Settings, it gets one more try with it.
                if (!item.Req.SignIn && Engine.CanSign(item.Req.Url) && Engine.WantsSignIn(said)) { item.Req.SignIn = true; useInfo = false; error = null; item.ResetProgress(); continue; }
                // Saved link details go stale (addresses inside them expire). Only then is a fresh read worth one more try;
                // a full drive or a failed conversion would just fail the same way twice.
                if (!useInfo || !Engine.LooksStale(said)) break;
                useInfo = false; error = null; item.ResetProgress();
            }
            // From here on only the files the engine finished are delivered: a failed try can have left half-made ones.
            if (code != 0 && item.StopFor is null && !item.Gone && item.Req is { Followed: false, IsPart: false } && (item.IsList || item.Req.Playlist)) item.Req.Got ??= [];
            // A part taken whole is cut here, in its working folder, and only the clip is delivered.
            if (code == 0 && item.StopFor is null && !item.Gone && item.Req.IsPart && item.Req.Whole)
            {
                cutting = true;
                string? whole = await Task.Run(() => Made(item, stage));
                if (whole is null) error = "The download engine finished, but there’s no file.";
                else if (item.StopFor is null && !item.Gone)
                {
                    item.CutTo(0);
                    string clip = await Engine.CutAsync(item.Req, stage, whole, p => item.Proc = p, item.CutTo, () => item.StopFor is not null || item.Gone);
                    if (item.StopFor is null && !item.Gone)
                    {
                        var (file, bytes, problem) = await Task.Run(() => Engine.DeliverClip(item.Req, item.Id, clip, () => item.Gone));
                        if (problem is null) { item.File = file; item.Bytes = bytes; done = true; Learn(item); }
                        else error = problem;
                    }
                }
            }
            // A list's videos that did come are delivered even when one of them failed: one dead video must not hold back
            // the others. A followed list is then done; any other stays, to be tried again for what is missing.
            else if ((code == 0 || await Some(item, stage)) && item.StopFor is null && !item.Gone && !closing)
            {
                string? announced = item.Announced, list = item.IsList || item.Req.Playlist ? item.ListName ?? item.Title : null;
                // Every video finished in any try, read before the working folder is emptied or becomes the list's folder.
                // Tried before (also a moment ago, without a sign-in), paused, or tried by an older version: what lies in the working folder need not all be finished.
                if (again && list is not null && item.Req is { Followed: false, IsPart: false }) item.Req.Got ??= [];
                bool careful = !item.Req.Followed && (code != 0 || item.Req.Got is not null);
                var pairs = await Task.Run(() => Engine.ReadIds(stage, must: careful));
                // (Noted in the working folder as they finish; what this run saw itself stands in if that could not be read.)
                HashSet<string> had = [.. item.Req.Got ?? []];
                pairs = [.. pairs.Concat(item.Taken).Distinct()];
                // (What is still there has not been delivered, whatever is remembered of its id: a list can hold one video twice.)
                if (careful) { var all = pairs; pairs = await Task.Run(() => all.Where(p => File.Exists(Path.Combine(stage, p.Name))).ToList()); }
                bool followed = item.Req is { Followed: true, Adding: true, ListId: not null };
                string[] asked = followed ? item.Req.Ids ?? [] : [];
                // One by one: a followed list, one with videos missing, and a later try for those.
                bool missing = !followed && code != 0, each = followed || missing || item.Req.Got is not null && list is not null;
                bool Stop() => item.Gone || item.StopFor is not null || closing;
                // Each video counts as taken the moment its file is where it belongs, and not before.
                var arrivedIds = new HashSet<string>(StringComparer.Ordinal);
                var landed = new List<(string Id, string Place)>();
                void Landed(string name, string place)
                {
                    Lists.SetFolder(item.Req.ListId, item.Req.Dir, place);
                    if (!followed) lock (landed) landed.Add(("", place));
                    // One file, one video. A name noted for two says nothing about which it is: neither counts as taken,
                    // and at worst one comes a second time.
                    var named = pairs.Where(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)).Select(p => p.Id).Distinct().ToArray();
                    // (A name an earlier try used for a video that has been delivered since is the new one's.)
                    if (named.Length > 1 && named.Where(id => !had.Contains(id)).ToArray() is { Length: > 0 } unseen) named = unseen;
                    if (named is not [{ } id]) return;
                    arrivedIds.Add(id);
                    if (!followed) { lock (landed) landed.Add((id, place)); Engine.NoteGot(stage, id, place); }
                    if (item.Req.ListId is not null) for (int go = 0; go < 4 && !Lists.Add(item.Req.ListId, [id]); go++) Thread.Sleep(150);
                }
                // Cancel is honored up to the moment the files are made visible; from there the delivery is carried through.
                // Each file that reaches the folder is written down as it moves, so a list remembers it even when a
                // later move fails, and under whatever free name it got ("Title (2).mp4").
                var moved = new List<(string From, string To)>();
                string? file = null; long bytes = 0; string? problem = null;
                try
                {
                    // A later try that found nothing more to take (the missing ones left the list): what came before is all of it.
                    if (had.Count > 0 && !missing && pairs.Count == 0) { if (Stop()) problem = "Canceled."; else file = Directory.Exists(item.File) ? item.File : item.Req.Dir; }
                    else (file, bytes, problem) = await Task.Run(() => Engine.Deliver(item.Req, item.Id, announced, each ? list ?? item.Title : list, Stop, moved, each ? pairs.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase) : null, each ? Landed : null, had.Count > 0 ? item.File : null, keep: missing));
                }
                finally
                {
                    if (item.Req is { Followed: false, ListId: not null } && (item.Req.Adding || landed.Count > 0) && moved.Count > 0)
                    {
                        var place = moved.ToArray();
                        string[] fresh = [.. pairs.SelectMany(p => place.Where(m => string.Equals(m.From, p.Name, StringComparison.OrdinalIgnoreCase)).Select(m => p.Id + "	" + m.To))];
                        item.Req.Landed = [.. (item.Req.Landed ?? []).Union(fresh)];
                    }
                    if (landed.Count > 0)
                    {
                        Brought(item, landed);
                    }
                    if (!each && item.Req.ListId is { } listId && moved.Count > 0)
                    {
                        var arrived = moved.Select(m => m.From).ToHashSet(StringComparer.OrdinalIgnoreCase);
                        string dir = item.Req.Dir, home = file is not null && Directory.Exists(file) ? file : "";
                        await Task.Run(() =>
                        {
                            Lists.Add(listId, pairs.Where(p => arrived.Contains(p.Name)).Select(p => p.Id));
                            if (home.Length > 0) Lists.SetFolder(listId, dir, home);
                        });
                    }
                }
                // Everything had been finished by an earlier try, and this one only failed to say so (the site did not answer).
                if (missing && problem is null && item.Req is { Got.Length: > 0 and var came } && (item.Req.Ids is { Length: > 0 } picks ? picks.All(item.Req.Got!.Contains) : item.Req.Listed > 0 && came >= item.Req.Listed)) missing = false;
                if (missing)
                {
                    // Its reason stands. What came is in its folder, and Try again takes the rest there.
                    if (problem is not null && problem != "Canceled.") error = problem;
                }
                else if (problem is null)
                {
                    if (had.Count > 0 && item.Req.Got is { } all && all.Length + (item.Req.Lent?.Except(all).Count() ?? 0) is var here && here < item.Req.Total) { item.Label += $" · {here} of {item.Req.Total}"; item.Hit = Fits(item); Raise(nameof(FoundText)); }
                    item.File = file; item.Bytes = bytes; done = true;
                    if (asked.Count(arrivedIds.Contains) is var got && got < asked.Length) { item.Label += $" · {got} of {asked.Length}"; item.Hit = Fits(item); Raise(nameof(FoundText)); }
                    if (Directory.Exists(Engine.StagePath(item.Req, item.Id))) Clean(item);   // it could not be removed just now: it is owed
                    Learn(item);
                }
                // Nothing made and nothing announced, for a link that was queued unread: it was turned away as a plain file.
                else error = item.NeedsTitle && announced is null && item.Announced is null && !item.IsList ? Engine.NotMediaText : problem;
            }
        }
        catch (NothingLeft) { }
        catch (EngineException e) { error = e.Message; }
        catch (CutException e) { error = e.Message; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            error = e is System.ComponentModel.Win32Exception ? (cutting ? "ffmpeg couldn’t start." : "The download engine couldn’t start.") : "Couldn’t write to " + item.Req.Dir;
        }
        finally { working.Remove(item); item.IdsPath = null; }

        // Canceled: it rests, paused, with its working folder as it is, so Undo can bring it back and Resume can carry
        // on. The folder goes only when the cancel can no longer be undone.
        if (item.Gone && !done) { item.State = ItemState.Paused; if (item.Forgotten) Clean(item); }
        else if (done)
        {
            item.When = DateTime.Now; item.Error = null;
            item.State = ItemState.Done;
            Engine.TryDelete(item.Req.InfoFile); item.Req.InfoFile = null;
        }
        else if (item.StopFor == ItemState.Paused || closing) item.State = ItemState.Paused;
        // (A cut that failed here is ffmpeg's trouble, not the engine's.)
        else if (!item.Req.Retried && !closing && !cutting && Engine.MaybeEngine(error ?? Engine.Plain(null)))
        {
            // It may be the engine: sites change and an older yt-dlp stops working with them. It is brought up to date
            // and the download tried once more, by itself. Only once: a second failure stands.
            item.Req.Retried = true;
            retrying.Add((item, error));
            item.WaitNote = "Updating the engine, then trying again"; item.Error = null;
            item.State = ItemState.Queued;
            _ = UpdateThenRetry();
        }
        else Failed(item, error);
        if (item.State != ItemState.Queued) item.SignInTry = false;
        if (closing) return;
        Pump(); SaveSoon();
        Report();
        if (working.Count == 0) FreshenDaily();   // a newer engine that was waiting for a quiet moment has one now
        // One quiet word when the work is all in: said for the last thing to end, not for each of a batch.
        if (working.Count == 0 && !item.Gone && item.State is ItemState.Done or ItemState.Failed && !item.Gone)
            Ended?.Invoke(item.State == ItemState.Done ? "Download finished" : item.Req.Got is { Length: > 0 } ? "Some videos didn’t download" : "A download didn’t work", item.Title);
    }

    /// <summary>A list that ended badly, but with videos of it finished and not yet in its folder.</summary>
    private static async Task<bool> Some(DownloadItem item, string stage)
    {
        if (item.Req.IsPart) return false;
        if (item.Req is { Followed: true, Adding: true }) return item.Taken.Length > 0 || (await Task.Run(() => Engine.ReadIds(stage))).Count > 0;
        if (!item.IsList && !item.Req.Playlist) return false;
        var taken = item.Taken;
        return await Task.Run(() => Engine.ReadIds(stage).Concat(taken).Any(p => File.Exists(Path.Combine(stage, p.Name))));
    }

    /// <summary>Videos of a list that are in its folder although others of it did not come: remembered with the row.</summary>
    private static void Brought(DownloadItem item, IEnumerable<(string Id, string Place)> landed)
    {
        foreach (var (id, place) in landed)
        {
            item.File = place;
            if (id.Length > 0 && item.Req.Got?.Contains(id) is not true) item.Req.Got = [.. item.Req.Got ?? [], id];
        }
        item.Req.Playlist = true;   // it is one, also when it was queued unread
    }

    /// <summary>A row that did not work. One that wants a sign-in is told why, and waits for it to change.</summary>
    private void Failed(DownloadItem item, string? error)
    {
        Fail(item, error);
        if (closing || !Waits(item)) return;
        item.SignInTry = false;
        WaitForSignIn();
        if (item.SignInRound != signInRound) { sourceChanged = true; item.Error = Engine.OtherSignIn; }
    }

    private static void Fail(DownloadItem item, string? error)
    {
        item.WaitNote = null;
        item.Error = error is null ? Engine.Plain(null)
            : error.StartsWith("ERROR", StringComparison.Ordinal) ? Engine.Plain(error)
            : error.StartsWith("yt-dlp: error:", StringComparison.Ordinal) ? "The download engine is too old for this. You can update it in Settings." : error;
        item.SignInFailed = Engine.WantsSignIn(error) || Engine.CookieTrouble(error);
        item.State = ItemState.Failed;
    }

    /// <summary>
    /// The file a whole download made in its working folder: the one the engine named. When it named none (a try that
    /// found the file already whole), only a lone video or sound file there is taken; with several, none is guessed at.
    /// </summary>
    private static string? Made(DownloadItem item, string stage)
    {
        if (item.Announced is { } said && File.Exists(said)) return said;
        try
        {
            string[] media = [".mp4", ".webm", ".mkv", ".mov", ".m4a", ".mp3", ".opus", ".ogg", ".flac", ".wav"];
            var files = Directory.EnumerateFiles(stage).Where(f => media.Contains(Path.GetExtension(f).ToLowerInvariant()) && !Path.GetFileName(f).StartsWith('.')).Take(2).ToList();
            return files.Count == 1 ? files[0] : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>A whole download that went at the line's own pace teaches how fast the line is, for planning parts.</summary>
    private void Learn(DownloadItem item)
    {
        if (Engine.RateLimit.Length > 0 || (item.Req.IsPart && !item.Req.Whole) || item.UsualSpeed is not (> 1e5 and var speed)) return;
        saved.LineSpeed = saved.LineSpeed > 0 ? saved.LineSpeed * 0.7 + speed * 0.3 : speed;
    }

    // ---- one more try with a newer engine --------------------------------------------------------------------------

    private readonly List<(DownloadItem Item, string? Error)> retrying = [];
    private bool updating;

    /// <summary>
    /// Looks for a newer yt-dlp for the downloads that failed in a way a newer one might fix. With none newer they fail
    /// as they would have. With one, nothing new starts, the downloads still going finish, the engine is replaced, and
    /// those downloads go back in the queue for their one more try.
    /// </summary>
    private bool retryLooking;
    /// <summary>
    /// Waiting rows are not started (see Pump) and other downloads carry on, so nothing is held up while the engine
    /// is busy elsewhere. The queue is held only for the swap itself, a few seconds, once nothing is running. A row
    /// paused, canceled or removed while it waits drops out; with none left waiting, the update is let go.
    /// </summary>
    private async Task UpdateThenRetry()
    {
        if (retryLooking) return;
        retryLooking = true;
        bool newer = false;
        bool Waiting() => retrying.Any(r => r.Item is { State: ItemState.Queued, Gone: false });
        try
        {
            string? have = await Engine.VersionAsync(), newest = await Engine.LatestVersionAsync();
            newer = newest is not null && (have != newest || !Engine.OwnsYtDlp);
            if (newer)
            {
                while ((working.Count > 0 || reading is not null || engineBusy || probing) && !closing && Waiting()) await Task.Delay(400);
                if (closing || !Waiting()) { newer = false; return; }
                updating = engineBusy = true;
                try { await Engine.InstallAsync(); Checked(); } finally { updating = engineBusy = false; }
                Engine.LookAgain();
            }
        }
        catch (Exception e) when (e is EngineException or IOException or HttpRequestException or OperationCanceledException or System.ComponentModel.Win32Exception or UnauthorizedAccessException or InvalidDataException) { newer = false; }
        finally
        {
            retryLooking = false;
            foreach (var (item, error) in retrying.ToArray())
            {
                item.WaitNote = null;
                // Paused or taken off the list while it waited: it stays as the user left it (Undo brings it back paused).
                if (item.State != ItemState.Queued || item.Gone) continue;
                if (newer) { item.SignInTry = true; item.State = ItemState.Queued; }
                else Fail(item, error);
            }
            retrying.Clear();
            if (!closing) { Pump(); SaveSoon(); }
        }
    }

    // ---- many failed -----------------------------------------------------------------------------------------------

    public bool HasManyFailed => Matches.Count(i => i.State == ItemState.Failed) + older.Count(o => (ItemState)o.State == ItemState.Failed) > 1;
    /// <summary>Every matching row that did not work goes back in the queue, oldest first, those not yet shown too.</summary>
    public void TryAllAgain()
    {
        if (older.Any(o => (ItemState)o.State == ItemState.Failed)) ShowOlder();
        foreach (var item in Matches.Where(i => i.State == ItemState.Failed).ToArray()) { item.Error = null; item.Req.Retried = false; item.State = ItemState.Queued; }
        Pump(); SaveSoon();
    }

    private double share = -1;
    /// <summary>How far along everything in hand is, 0 to 1, or below 0 when nothing is downloading. The bar under the name shows it.</summary>
    public double Share { get => share; private set => Set(ref share, value); }
    private double? reported = -1;
    /// <summary>Tells the taskbar how far along the work in hand is, when that has moved by a whole percent.</summary>
    private void Report()
    {
        double? share = working.Count == 0 ? null : Math.Round(working.Average(i => i.State == ItemState.Finishing ? 1 : i.Fraction), 2);
        if (share == reported) return;
        reported = share; Share = share ?? -1; Progress?.Invoke(share);
    }

    private void Tick()
    {
        Report(); UpdateTransfer();
        foreach (var item in working)
        {
            if (item.State == ItemState.Finishing && (item.Resumed || item.Cutting)) item.State = ItemState.Running;
            if (item.State != ItemState.Running) continue;
            item.Tick();
            // A row queued unread learns its real title as it runs: it may now fit the search, or no longer.
            if (query.Length > 0 && Fits(item) != item.Hit) { item.Hit = !item.Hit; QueueChanged(); }
            // Between the picture and the sound the engine is briefly idle too. "Finishing" is said only when the
            // download is nearly whole, or the quiet has lasted (a second and a half) when there is no measure.
            item.Quiet = item.AllDownloaded && !item.IsList && !item.Req.Playlist && !item.Cutting ? item.Quiet + 1 : 0;
            if (item.Quiet > 0 && (item.Fraction > 0.97 || item.Quiet >= 6)) { item.Quiet = 0; item.State = ItemState.Finishing; }
        }
    }

    /// <summary>The first word on a row.</summary>
    public void First(DownloadItem item)
    {
        if (item.Gone) return;
        switch (item.State)
        {
            case ItemState.Done: Open(item.File, select: false); break;
            case ItemState.Failed: item.Error = null; item.Req.Retried = false; item.State = ItemState.Queued; Pump(); break;
            case ItemState.Paused: if (!working.Contains(item)) { item.State = ItemState.Queued; Pump(); } break;
            default:
                Pause(item);
                break;
        }
        Number();
        SaveSoon();
    }

    /// <summary>The page the download came from, in the browser. Only web addresses are ever opened this way.</summary>
    public void OpenPage(DownloadItem item)
    {
        if (Links(item.Req.Url) is not [{ } page]) return;
        try { Engine.StartQuiet(new ProcessStartInfo(page) { UseShellExecute = true })?.Dispose(); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException) { }
    }
    /// <summary>The row's link goes back into the box to be read and taken again.</summary>
    public void GetAgain(DownloadItem item) { if (Links(item.Req.Url).Length == 1) LinkText = item.Req.Url; }
    /// <summary>The finished file to copy, when it is one file that is still there.</summary>
    public static string? FileOf(DownloadItem item) => item.State == ItemState.Done && item.File is { } f && File.Exists(f) ? f : null;

    /// <summary>Puts a file on the clipboard, as a file; false when Windows would not take it.</summary>
    public Func<string, Task<bool>>? CopyFiles;
    /// <summary>
    /// The finished file onto the clipboard, as a file: pasting it in a folder or a chat puts the file there. The row
    /// says how it went, for a moment.
    /// </summary>
    public async void CopyFile(DownloadItem item)
    {
        try
        {
            if (item.File is not { } path) return;
            int turn = ++copyTurn;
            bool? done = await Task.Run(() => File.Exists(path)) ? await Put(CopyFiles, path, turn) : false;
            if (done is null || turn != copyTurn && done is false) return;
            string said = done is true ? "Copied the file" : await Task.Run(() => File.Exists(path)) ? NotCopied : "The file has been moved or deleted";
            if (turn == copyTurn) item.Say(said);
        }
        catch (Exception) { item.Say(NotCopied); }
    }
    public async void CopyLink(DownloadItem item)
    {
        try { if (await Put(Copy, item.Req.Url, ++copyTurn) is { } done) item.Say(done ? "Copied the link" : NotCopied); }
        catch (Exception) { item.Say(NotCopied); }
    }
    private const string NotCopied = "Couldn’t copy. Another program may be using the clipboard";
    private readonly SemaphoreSlim copying = new(1);
    private int copyTurn;
    /// <summary>
    /// Another program can hold the clipboard for a moment, so it is asked again, for a second or so at most. One at a
    /// time, and null when something newer was copied meanwhile: an older wish never overwrites a newer one.
    /// </summary>
    private async Task<bool?> Put(Func<string, Task<bool>>? copy, string what, int turn)
    {
        if (copy is null) return false;
        for (long until = Environment.TickCount64 + 1200; ;)
        {
            await copying.WaitAsync();
            try { if (turn != copyTurn) return null; if (await copy(what)) return true; }
            finally { copying.Release(); }
            if (turn != copyTurn) return null;
            if (Environment.TickCount64 > until) return false;
            await Task.Delay(120);
        }
    }

    /// <summary>A finished file, picked out in its folder.</summary>
    public void ShowInFolder(DownloadItem item)
    {
        if (item.Gone) return;
        if (item.State == ItemState.Done) Open(item.File, select: true);
        else if (item is { State: ItemState.Failed, ShowFolder: true }) OpenList(item);
    }
    private static async void OpenList(DownloadItem item)
    {
        // Off the window's thread: the folder can be on a share that is out of reach.
        string? at = item.File;
        if (await Task.Run(() => { bool there = Directory.Exists(at); if (there) Open(at, select: false); return there; })) return;
        item.Say("Its folder has been moved or deleted");
    }

    /// <summary>The second word on a row.</summary>
    public void Second(DownloadItem item)
    {
        if (item.Gone) return;
        if (item.State == ItemState.Done && item.Second != "Remove") { Open(item.File, select: true); return; }
        Remove(item);
    }

    /// <summary>
    /// Takes a row off the list. If it was still downloading, that is a cancel: its engine is stopped. Nothing is
    /// deleted yet, so Undo can bring the row back as it was; what it had half-made (its working folder, which holds
    /// only its own files) goes when the removal is forgotten. Finished files are never touched.
    /// </summary>
    public void Remove(DownloadItem item)
    {
        if (item.Gone) return;
        bool unfinished = item.State is not (ItemState.Done or ItemState.Failed);
        int at = TakeOff(item);
        Push(new Undone { Item = item, At = at, Note = (unfinished ? "Canceled " : "Removed ") + Quoted(item.Title) });
        // Written at once, not a moment later: the list without the row and the cleanup it is owed go to disk together,
        // so a start after a crash never finds the one without the other.
        Pump(); SaveNow();
    }

    /// <summary>Some rows are finished or failed: the list can be cleared of them.</summary>
    public bool HasEnded => Matches.Any(i => EndedState(i.State)) || older.Any(o => EndedState((ItemState)o.State));

    /// <summary>
    /// Clears matching finished and failed rows off the list, those not shown yet too; whatever is under way or paused
    /// stays. Downloaded files are never touched. One Undo (or Ctrl+Z) brings them all back where they were.
    /// </summary>
    public void ClearEnded()
    {
        if (older.Any(o => (ItemState)o.State is ItemState.Done or ItemState.Failed)) ShowOlder();
        var rows = Matches.Where(i => EndedState(i.State)).ToList();
        if (rows.Count == 0) return;
        var group = rows.Select(item => (item, TakeOff(item))).ToList();
        Push(new Undone { Group = group, Note = rows.Count == 1 ? "Cleared 1 from the list" : $"Cleared {rows.Count} from the list" });
        Pump(); SaveNow();
    }

    /// <summary>Takes a row off: it is stopped if running, its cleanup is owed, and it folds away. Returns its place among the rows that stay.</summary>
    private int TakeOff(DownloadItem item)
    {
        // From this line on the item cannot be started, saved or counted, though its row takes a moment to fold away.
        item.Gone = true;
        item.StopFor ??= ItemState.Paused;
        // A followed list's row cleared before its videos came is a no to them, written down with the removal itself
        // (Undo takes it back). A row that did finish says nothing about what it did not get.
        if (item.Req is { Followed: true, Ids: { } unwanted } && item.State != ItemState.Done && saved.Follows.FirstOrDefault(f => f.ListId == item.Req.ListId) is { } follow)
        {
            item.AskedOf = follow;
            item.Asked = unwanted.Distinct().ToDictionary(id => id, id => follow.Tries.GetValueOrDefault(id));
            foreach (string id in unwanted) follow.Tries[id] = Follow.Most;
        }
        Raise(nameof(GrabbedCount));
        if (item.Proc is { } p) Engine.Kill(p);
        // The cleanup is written down now and paid later: if the app is closed or lost before then, the next start pays it.
        if (item.State != ItemState.Done) Owe(item.Id, item.Req.Dir);
        // Its place among the rows that are staying (rows still folding away do not count).
        int at = Items.TakeWhile(i => i != item).Count(i => !i.Gone), leaving = ++item.Leaving;
        item.Shown = false;
        DispatcherTimer.RunOnce(() => { if (item.Gone && item.Leaving == leaving && Items.Remove(item)) ListChanged(); }, TimeSpan.FromMilliseconds(320));
        Raise(nameof(HasEnded));
        return at;
    }

    // ---- undo ---------------------------------------------------------------------------------------------------

    /// <summary>One thing that can be taken back: a link cleared from the box, or a row taken off the list.</summary>
    private sealed class Undone { public string? Text; /* the browser sent it: it still may not be read signed in */ public bool Browser; public DownloadItem? Item; public int At; public List<(DownloadItem Item, int At)>? Group; public string Note = ""; public long Born = Environment.TickCount64; }
    private readonly List<Undone> undo = [];
    private bool undoing;
    /// <summary>The entry the line under the link box is about.</summary>
    private Undone? noted;
    private long noteUntil;
    /// <summary>How long a removal can be taken back, how long the line that says so stays up, and how many are kept.</summary>
    internal static double UndoSeconds = 60, NoteSeconds = 7;
    private const int UndoKept = 10;

    public bool CanUndo => undo.Count > 0;
    private string undoNote = ""; public string UndoNote { get => undoNote; private set => Set(ref undoNote, value); }
    private bool hasUndoNote; public bool HasUndoNote { get => hasUndoNote; private set => Set(ref hasUndoNote, value); }

    private static string Quoted(string title) => "“" + (title.Length > 44 ? title[..43].TrimEnd() + "…" : title) + "”";

    private void Push(Undone entry)
    {
        // One cleared link at a time: an older one has been replaced by this one.
        if (entry.Text is not null) foreach (var old in undo.Where(u => u.Text is not null).ToArray()) Forget(old);
        undo.Add(entry);
        while (undo.Count > UndoKept) Forget(undo[0]);
        UndoNote = entry.Note; HasUndoNote = true; noted = entry;
        noteUntil = Environment.TickCount64 + (long)(NoteSeconds * 1000);
        forgetter.Start();
    }

    /// <summary>Takes back the last thing removed (Ctrl+Z, or the word Undo). True when a cleared link went back into the box.</summary>
    public bool Undo()
    {
        if (undo.Count == 0 || closing) return false;
        var last = undo[^1]; undo.RemoveAt(undo.Count - 1);
        HasUndoNote = false; noted = null;
        if (undo.Count == 0) forgetter.Stop();
        if (last.Text is { } text)
        {
            undoing = true;
            try { LinkText = text; if (last.Browser) fromBrowser = text; } finally { undoing = false; }
            return true;
        }
        // A clear-all comes back row by row, the last taken off first, so each finds its old place.
        if (last.Group is { } group) for (int g = group.Count - 1; g >= 0; g--) PutBack(group[g].Item, group[g].At);
        else if (last.Item is { } one) PutBack(one, last.At);
        if (Items.Any(Waits)) WaitForSignIn();   // a row that was waiting for a sign-in waits again
        Raise(nameof(HasEnded)); Raise(nameof(HasManyFailed)); Raise(nameof(FoundText)); Number();
        SaveNow();   // at once, for the same reason as in Remove: the row is back and its cleanup is no longer owed
        return false;
    }

    private void PutBack(DownloadItem item, int at)
    {
        if (!item.Gone || item.Forgotten) return;
        saved.Cleanup.Remove(item.Id + "|" + item.Req.Dir);
        // Only for the very follow it was taken from: the list may have been stopped and followed anew meanwhile.
        if (item.Asked is { } before && item.AskedOf is { } list) foreach (var (id, tries) in before) list.Tries[id] = tries;
        item.Asked = null; item.AskedOf = null;
        item.Gone = false; item.Leaving++; Raise(nameof(GrabbedCount));
        // Back as it was when finished or failed; anything unfinished comes back paused, so Resume carries on from
        // what it already has. One whose engine is still stopping is set to paused by its own run as it ends.
        if (item.State is not (ItemState.Done or ItemState.Failed) && !working.Contains(item)) item.State = ItemState.Paused;
        item.Hit = Fits(item);   // the search may have changed while it was away
        if (Items.Contains(item)) item.Shown = true;   // still folding away: it opens again from where it is
        else
        {
            // Back to its place among the rows that are staying.
            int index = 0, live = 0;
            while (index < Items.Count && live < at) { if (!Items[index].Gone) live++; index++; }
            Items.Insert(index, item);
            ListChanged();
            Dispatcher.UIThread.Post(() => { if (!item.Gone) item.Shown = true; }, DispatcherPriority.Background);
        }
    }

    /// <summary>Once a second while there is something to take back: lets go of what has become too old, and takes the line down.</summary>
    private void Forget()
    {
        long now = Environment.TickCount64;
        foreach (var old in undo.Where(u => now - u.Born > UndoSeconds * 1000).ToArray()) Forget(old);
        if (now > noteUntil || undo.Count == 0) HasUndoNote = false;
        if (undo.Count == 0) forgetter.Stop();
    }

    /// <summary>A removal that can no longer be taken back becomes final: now its half-made files, saved link details and small picture go.</summary>
    private void Forget(Undone entry)
    {
        undo.Remove(entry);
        // The line must never offer to undo one thing and take back another.
        if (noted == entry) { noted = null; HasUndoNote = false; }
        if (entry.Group is { } group) foreach (var (member, _) in group) Let(member);
        else if (entry.Item is { } one) Let(one);
    }

    /// <summary>One row's removal becomes final.</summary>
    private void Let(DownloadItem item)
    {
        if (!item.Gone || item.Forgotten) return;
        item.Forgotten = true;
        // An engine that is still stopping holds its files; its run cleans up as it ends (see Run).
        if (saved.Cleanup.Contains(item.Id + "|" + item.Req.Dir) && !working.Contains(item)) Clean(item);
        Engine.TryDelete(item.Req.InfoFile);
        Engine.TryDelete(Thumbs.PathFor(item.Id));
        if (Items.Remove(item)) ListChanged();
        // Its small picture leaves memory too, unless the card above still shows the same one.
        if (item.Thumb is { } picture) { item.Thumb = null; if (picture != Thumb) picture.Dispose(); }
    }

    /// <summary>
    /// A canceled download's working folder is owed a cleanup. The debt is written down first, so closing the app in the
    /// next moment cannot leave a hidden folder of half-made video behind with nothing to remember it.
    /// </summary>
    private void Owe(string id, string dir) { string debt = id + "|" + dir; if (!saved.Cleanup.Contains(debt)) saved.Cleanup.Add(debt); }
    private void Clean(DownloadItem item) => Pay(item.Id, item.Req.Dir);
    private void Pay(string id, string dir)
    {
        Owe(id, dir);
        _ = Task.Run(() => Engine.DeleteStage(new Request { Dir = dir }, id)).ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            if (t.IsCompletedSuccessfully && t.Result && saved.Cleanup.Remove(id + "|" + dir)) SaveSoon();
        }), TaskScheduler.Default);
    }
    /// <summary>At start: cleanups a past session did not get to.</summary>
    private void PayDebts()
    {
        foreach (string debt in owedAtStart)
        {
            int bar = debt.IndexOf('|');
            if (bar <= 0 || bar == debt.Length - 1) { saved.Cleanup.Remove(debt); continue; }
            Pay(debt[..bar], debt[(bar + 1)..]);
        }
    }

    private static void Open(string? path, bool select)
    {
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            if (select && File.Exists(path)) Engine.StartQuiet(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\""))?.Dispose();
            else if (File.Exists(path) || Directory.Exists(path)) Engine.StartQuiet(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
            else if (Path.GetDirectoryName(path) is { } dir && Directory.Exists(dir)) Engine.StartQuiet(new ProcessStartInfo(dir) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException) { }
    }
    public void OpenSaveDir() => Open(saveDir, select: false);
    public void OpenSoundDir() => Open(SoundTo, select: false);

    /// <summary>The grabber: links are made to open this app, and the page with the "Grab it" button opens in the browser.</summary>
    public void SetUpBrowser() { browserFailed = !Browser.OpenPage(); Raise(nameof(BrowserText)); }
    private bool browserFailed;
    public string BrowserText => browserFailed ? "Windows wouldn’t let The Grabber set it up" : Demo.On || !Browser.Registered ? "A bookmark that sends the page here" : "Set up. Click Grab it on a video page";

    private bool swept;
    private static readonly DateTime Started = DateTime.Now;
    /// <summary>Row pictures are read from disk after the window is up, off its thread; leftovers of a crash are cleared once.</summary>
    public void LoadThumbs()
    {
        var need = Items.Where(i => i.Thumb is null).ToArray();
        var cached = Items.Select(i => i.Req.InfoFile).Concat(older.Select(o => o.Req.InfoFile)).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (info?.InfoFile is { } current) cached.Add(current);
        bool sweep = !swept && !Demo.On; swept = true;
        var rows = Items.Select(i => i.Id).Concat(older.Select(o => o.Id)).ToHashSet();
        if (sweep) PayDebts();
        if (need.Length == 0 && !sweep) return;
        _ = Task.Run(() =>
        {
            if (sweep) Engine.SweepCache(cached, rows, Started);
            foreach (var item in need)
                if (Thumbs.Load(item.Id) is { } picture) Dispatcher.UIThread.Post(() => { if (item.Thumb is null && !item.Gone) item.Thumb = picture; else picture.Dispose(); }, DispatcherPriority.Background);
        });
    }

    internal System.Diagnostics.Process? OpenedForCheck => opened?.Window;
    internal void DemoSignIn(string state)
    {
        Engine.SignIn = "chrome"; Raise(nameof(SignInText));
        if (state == "signins")
        {
            saved.SignIns.Clear();
            foreach (string site in (string[])["reddit.com", "youtube.com"]) saved.SignIns.Add(new SignedIn { Site = site, Browser = "chrome", When = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), Proven = true });
            SignInList(); return;
        }
        LinkText = "https://www.reddit.com/r/woodworking/comments/1abc"; IsReading = false;
        if (state == "signing") { SigningText = "Sign in to Reddit in the Chrome window, then close it."; Signing = true; return; }
        Fail(""); CanSignIn = true; justSigned = state == "again" ? "reddit.com" : null; Offer(new EngineException(""), linkText);
    }
    internal void DemoEngine() { EngineText = "yt-dlp 2026.11.23, the newest"; HelpersText = "deno 2.9.8 · ffmpeg 9.0.2 (yours)"; }

    /// <summary>Made-up waiting rows, a long list, follows: for pictures of the app.</summary>
    internal void DemoMore(string state)
    {
        if (state == "queue")
        {
            foreach (string name in (string[])["First night", "The stove", "Wiring by lamplight"])
            {
                var row = new DownloadItem { Title = name, Label = "1080p", Shown = true, Req = new Request { ExpectBytes = 128L << 20 } };
                row.State = ItemState.Queued; Items.Insert(1, row);
            }
            ListChanged(); Number();
        }
        if (state == "search")
        {
            for (int i = 0; i < 7; i++) { var row = new DownloadItem { Title = (i % 2 == 0 ? "Night walk, part " : "Morning coffee, take ") + (i + 1), Label = "720p", Bytes = (40L + i) << 20, When = DateTime.Now.AddDays(-20 - i), Shown = true }; row.State = ItemState.Done; Items.Add(row); }
            ListChanged(); Query = "night";
        }
        if (state == "following")
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            saved.Follows.Add(new Follow { ListId = "a", Title = "Cabin build, the whole series", Height = 1080, Label = "1080p", Type = "mp4", Checked = now - 600, LastNew = 2 });
            saved.Follows.Add(new Follow { ListId = "b", Title = "@BlenderStudio", Height = Request.Best, Label = "Best", Type = "mp4", Checked = now - 900 });
            saved.Follows.Add(new Follow { ListId = "c", Title = "Lo-fi for late work", Height = 0, Label = "Audio only", Type = "mp3", Checked = now - 1200 });
            ShowFollows = true;
        }
    }

    /// <summary>Made-up rows for pictures of the app.</summary>
    internal void DemoRows()
    {
        Download();
        var going = Items[0]; going.State = ItemState.Running;
        going.Feed(Engine.ProgressMark + "downloading|139460608|531628032|NA|7130316");
        going.Tick();
        Share = going.Fraction;
        foreach (var (name, label, bytes, days, state) in new[] { ("Lo-fi mix for late work", "Audio only", 61L << 20, 1, ItemState.Done), ("Clip from a post on X", "720p", 9L << 20, 9, ItemState.Done), ("A talk that was taken down", "1080p", 0L, 10, ItemState.Failed), ("Live set, last summer", "Best", 0L, 12, ItemState.Failed) })
        {
            var row = new DownloadItem { Title = name, Label = label, Bytes = bytes, When = DateTime.Now.AddDays(-days), Shown = true, Error = "This video isn’t available." };
            row.State = state; Items.Add(row);
        }
        var held = new DownloadItem { Title = "Night drive, city lights, no talking", Label = "1080p", Shown = true, Fraction = 0.42 };
        held.State = ItemState.Paused; Items.Insert(1, held);
        ListChanged(); Raise(nameof(HasManyFailed));
    }

    // ---- settings -----------------------------------------------------------------------------------------------

    private string engineText = "Checking";
    public string EngineText { get => engineText; private set => Set(ref engineText, value); }
    private bool engineBusy;
    private string helpersText = "Checking";
    /// <summary>deno and ffmpeg, the engine's two helpers, with their versions.</summary>
    public string HelpersText { get => helpersText; private set => Set(ref helpersText, value); }
    public async Task ReadEngine()
    {
        if (engineBusy) return;
        _ = ReadHelpers();
        if (Engine.YtDlp is null) { EngineText = "yt-dlp isn’t on this PC"; return; }
        try { EngineText = await Engine.VersionAsync() is { } version ? "yt-dlp " + version : "yt-dlp didn’t answer"; }
        catch (OperationCanceledException) { EngineText = "yt-dlp didn’t answer"; }
        catch (Exception e) when (e is EngineException or IOException or System.ComponentModel.Win32Exception or InvalidOperationException) { EngineText = "yt-dlp couldn’t start"; }
    }
    private async Task ReadHelpers()
    {
        string? deno = Engine.HasDeno ? await Engine.DenoVersionAsync() : null, ffmpeg = Engine.HasFfmpeg ? await Engine.FfmpegVersionAsync() : null;
        string Say(string name, string? version, bool has, bool own) => !has ? name + " isn’t here yet" : name + " " + (version ?? "") + (own ? "" : " (yours)");
        HelpersText = Say("deno", deno, Engine.HasDeno, Engine.OwnsDeno) + " · " + Say("ffmpeg", ffmpeg, Engine.HasFfmpeg, Engine.OwnsFfmpeg);
    }

    /// <summary>Brings yt-dlp up to its makers' newest. Returns what happened in a few words, or null when it could not look.</summary>
    private async Task<string?> Freshen()
    {
        try
        {
            string? have = await Engine.VersionAsync(), newest = await Engine.LatestVersionAsync();
            if (newest is null) return null;
            // A copy found elsewhere on the PC is left alone: the app fetches its own and uses that from then on.
            bool quiet = working.Count == 0 && reading is null && !updating && !probing;
            // The helpers too, when they are the app's own and nothing is running (a running engine holds them open).
            // Counted as looked at only when they were; a busy day leaves them for the next quiet moment.
            if (quiet && await FreshenHelpers()) { saved.HelpersChecked = DateTimeOffset.UtcNow.ToUnixTimeSeconds(); SaveSoon(); }
            quiet = working.Count == 0 && reading is null && !updating && !probing;   // the helpers took a while: look again
            if (have == newest && Engine.OwnsYtDlp) { Checked(); return "the newest"; }
            // The engine cannot be replaced while it runs. Today's look is not counted as done, so it comes round
            // again the moment the last download ends.
            if (!quiet) return "a newer one will be installed when your downloads finish";
            await Engine.InstallAsync();
            Checked();
            return "just updated";
        }
        catch (Exception e) when (e is EngineException or IOException or HttpRequestException or OperationCanceledException or System.ComponentModel.Win32Exception or UnauthorizedAccessException or InvalidDataException) { return null; }
    }
    /// <summary>
    /// deno is replaced when its makers have a newer one; ffmpeg (170 MB, rebuilt daily by yt-dlp's makers) only once
    /// the app's copy is a month old. A deno or ffmpeg the user put on the PC is theirs and is left as it is. A failure
    /// here leaves the old one working and is tried again at the next look.
    /// </summary>
    /// <returns>True when both were looked at to the end; false leaves them due at the next quiet moment.</returns>
    private async Task<bool> FreshenHelpers()
    {
        bool Quiet() => working.Count == 0 && reading is null && !updating && !probing;
        bool whole = true;
        try
        {
            if (Engine.OwnsDeno && await Engine.LatestDenoAsync() is { } newest && await Engine.DenoVersionAsync() is { } have && have != newest)
            {
                if (Quiet()) await Engine.InstallDenoAsync(null); else whole = false;
            }
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException or UnauthorizedAccessException or InvalidDataException) { whole = false; }
        try
        {
            if (Engine.FfmpegOld)
            {
                if (Quiet()) await Engine.InstallFfmpegAsync(null); else whole = false;
            }
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException or UnauthorizedAccessException or InvalidDataException) { whole = false; }
        return whole;
    }

    private void Checked() { saved.EngineChecked = DateTimeOffset.UtcNow.ToUnixTimeSeconds(); SaveSoon(); }

    public async Task UpdateEngine()
    {
        if (engineBusy) return;
        engineBusy = true; EngineText = "Checking for updates";
        string? result = await Freshen();
        engineBusy = false;
        if (result is null) { EngineText = "Couldn’t check for updates"; return; }
        await ReadEngine(); EngineText += ", " + result;
    }

    /// <summary>Once a day, after the window is up, the app looks for a newer yt-dlp by itself: sites break old ones often.</summary>
    public async void FreshenDaily()
    {
        if (Demo.On || Demo.Checking || engineBusy || closing) return;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (now - saved.EngineChecked < 24 * 3600 && now - saved.HelpersChecked < 24 * 3600) return;
        engineBusy = true;
        await Freshen();
        engineBusy = false;
    }

    // The app's own version and updates (see Updates).
    private string appText = "Version " + Updates.Version, appWord = "";
    public string AppText { get => appText; private set => Set(ref appText, value); }
    /// <summary>The word beside the version: Check, Restart now, or nothing while it is busy or cannot update itself.</summary>
    public string AppWord { get => appWord; private set { if (Set(ref appWord, value)) Raise(nameof(HasAppWord)); } }
    public bool HasAppWord => appWord.Length > 0;
    private bool appBusy;
    /// <summary>The window closes the app so the waiting version can go in and the app open again.</summary>
    public event Action? RestartWanted;

    /// <summary>What the row says when Settings opens.</summary>
    public void ReadApp()
    {
        if (appBusy) return;
        if (Updates.Ready is { } ready) { AppText = $"Version {ready} installs when you close the app"; AppWord = "Restart now"; }
        else { if (!AppText.EndsWith("up to date", StringComparison.Ordinal)) AppText = "Version " + Updates.Version; AppWord = Updates.Installed ? "Check" : ""; }
    }

    /// <summary>The word beside the version was clicked.</summary>
    public async Task AppAction()
    {
        if (appBusy) return;
        if (Updates.Ready is not null)
        {
            // The new version opens with whatever list is on disk, so the list is written first, and has to have worked.
            if (!SaveNow()) { AppText = "Couldn’t save your list, so it didn’t restart"; return; }
            RestartWanted?.Invoke(); return;
        }
        AppText = "Checking for a newer version"; AppWord = "";
        await UpdateApp(quiet: false);
    }

    private async Task UpdateApp(bool quiet)
    {
        if (appBusy || !Updates.Installed) return;
        appBusy = true; AppWord = "";   // no word to click while it is looking
        try
        {
            string? ready = await Updates.GetAsync((version, percent) => Dispatcher.UIThread.Post(() => { if (appBusy) AppText = $"Downloading version {version}, {percent}%"; }));
            saved.AppChecked = DateTimeOffset.UtcNow.ToUnixTimeSeconds(); SaveSoon();
            appBusy = false;
            if (ready is null) AppText = $"Version {Updates.Version}, up to date";
            ReadApp();
        }
        // Whatever stopped it (no connection, GitHub turning requests away, a full drive), the app carries on as it is.
        catch (Exception)
        {
            appBusy = false; ReadApp(); if (!quiet) AppText = "Couldn’t check for a newer version";
            // A look that failed is tried again in an hour, not at every start.
            saved.AppChecked = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 23 * 3600; SaveSoon();
        }
    }

    /// <summary>Once a day, after the window is up, the app looks for a newer version of itself and downloads it quietly.</summary>
    public async void UpdateDaily()
    {
        if (Demo.On || Demo.Checking || closing || !Updates.Installed) return;
        if (DateTimeOffset.UtcNow.ToUnixTimeSeconds() - saved.AppChecked < 24 * 3600) return;
        await UpdateApp(quiet: true);
    }

    // How files are named.
    public static readonly (string Value, string Label)[] NamesOptions = [("title", "Title"), ("channel", "Channel - Title"), ("date", "Date - Title")];
    public string NamesText => saved.Names switch { "channel" => "Channel - Title", "date" => "Date - Title", _ => "Title" };
    public string NamesExample => saved.Names switch { "channel" => "Northline Outdoors - The stove.mp4", "date" => "2026-11-28 - The stove.mp4", _ => "The stove.mp4" };
    public void SetNames(string value) { saved.Names = value is "channel" or "date" ? value : "title"; Raise(nameof(NamesText)); Raise(nameof(NamesExample)); SaveSoon(); }

    // How many at once, and how fast each may go.
    public string AtOnceText => AtOnce == 1 ? "One at a time" : $"{AtOnce} at a time";
    public static readonly int[] AtOnceOptions = [1, 2, 3, 4, 5, 6];
    public void SetAtOnce(int count) { saved.AtOnce = Math.Clamp(count, 1, 6); Raise(nameof(AtOnceText)); SaveSoon(); Pump(); }
    public static readonly (string Label, string Value)[] RateOptions = [("No limit", ""), ("1 MB a second", "1M"), ("2 MB a second", "2M"), ("5 MB a second", "5M"), ("10 MB a second", "10M"), ("25 MB a second", "25M")];
    public string RateText => RateOptions.FirstOrDefault(o => o.Value == saved.RateLimit) is { Label: { } label } && saved.RateLimit.Length > 0 ? label + " for each download" : "No limit";
    /// <summary>Takes effect for downloads that start from now on.</summary>
    public void SetRate(string value) { Engine.RateLimit = saved.RateLimit = value; Raise(nameof(RateText)); SaveSoon(); }

    public string SignInText => Engine.SignInName + (MyBrowser.Is(Engine.SignIn) ? !saved.MyBrowsers.Contains(Engine.SignIn) ? "  ·  not connected" : MyBrowser.Open(Engine.SignIn) || Demo.On ? "  ·  connected" : "  ·  closed now" : "");
    /// <summary>Only browsers that are on the PC are offered.</summary>
    public static (string Text, string Value)[] SignInOptions => [
        .. ((string[])["chrome", "edge", "brave"]).Where(OwnBrowser.Has).Select(b => ("My " + OwnBrowser.Named(b), MyBrowser.Source(b))),
        .. SignInSource.HasFirefox ? new[] { ("My Firefox", "firefox") } : [],
        .. ((string[])["chrome", "edge", "brave"]).Where(OwnBrowser.Has).Select(b => ($"A separate {OwnBrowser.Named(b)} window", b)),
        ("A cookies file", "file:"), ("Off", "")];
    /// <summary>Where a sign-in comes from when a site asks for one: "" for none, a browser's name, or "file:" and a path.</summary>
    /// <param name="here">Chosen beside the link in the box: a press on it.</param>
    public void SetSignIn(string source, bool here = false)
    {
        if (mine is not null) { StopMine(); if (Signing) ShowWants(); }
        // The user's own browser has to have the extension first.
        // (Chosen once more while it does not answer: the steps again.)
        if (MyBrowser.Is(source) && (!saved.MyBrowsers.Contains(source) || Engine.SignIn == source && !MyBrowser.Open(source)) && !Demo.On)
        {
            if (here) fromBrowser = null;
            BeginSetup(source, here && Links(linkText) is [{ } now] ? now : null); return;
        }
        bool steps = SettingUp;
        EndSetup();
        if (steps) BackToLink();
        saved.Separate = OwnBrowser.Is(source);
        Engine.SignIn = saved.SignIn = source;
        Raise(nameof(SignInText)); RaiseMine(); SaveSoon();
        signInRound++;
        SignInList();
        // The offer in view is the new choice's. (What it cannot sign in to yet is not tried for nothing.)
        if (CanSignIn && Links(linkText) is [{ } shown])
        {
            if (source.Length == 0 || OwnBrowser.Is(source) || MyBrowser.Is(source)) Error = WantsText(shown);
            SetOffer(shown);
        }
        if ((OwnBrowser.Is(source) || MyBrowser.Is(source)) && !(needsSignIn && Links(linkText) is [{ } one] && Engine.CanSign(one)) && !Items.Any(i => Waits(i) && Engine.CanSign(i.Req.Url))) { StopWaiting(); return; }
        if (source.Length == 0) { StopWaiting(); return; }
        // Whatever was waiting for a sign-in has a new one to try (after the try under way, if there is one).
        if (Demo.On || closing || !(needsSignIn || Trying || Items.Any(Waits))) return;
        waits = 0; sourceChanged = true; lastStamp = null;
        signInTimer.Start(); SignInTick();
    }

    // ---- signing in with a browser of the app's own ----------------------------------------------------------------

    private bool canOpen, signing;
    /// <summary>"Sign in with Chrome" is offered under the reason.</summary>
    public bool CanOpen { get => canOpen; private set => Set(ref canOpen, value); }
    /// <summary>The sign-in window is open and the link in the box waits for it to be closed.</summary>
    public bool Signing { get => signing; private set => Set(ref signing, value); }
    private string signWord = ""; public string SignWord { get => signWord; private set => Set(ref signWord, value); }
    private string signingText = ""; public string SigningText { get => signingText; private set => Set(ref signingText, value); }
    /// <summary>Beside the card's details when the link was read signed in.</summary>
    public string SignedText => info is { SignIn: true } ? "  ·  signed in" : "";
    /// <summary>The window the link in the box waits for.</summary>
    private SigningIn? opened;
    /// <summary>The site whose sign-in window was just closed: if it still wants one, the sign-in did not last.</summary>
    private string? justSigned;

    private string? OfferedBrowser => OfferedMine ?? OfferedOwn;
    private static string? OfferedOwn => OwnBrowser.Is(Engine.SignIn) ? OwnBrowser.Has(Engine.SignIn) ? Engine.SignIn : null : Engine.SignIn.Length == 0 ? OwnBrowser.Usual() : null;
    private static string WantsText(string link) => OwnBrowser.SiteName(OwnBrowser.Site(link)) + " wants you signed in for this one.";

    /// <summary>The words and the button for a link that could not be read for want of a sign-in.</summary>
    private void Offer(EngineException e, string link)
    {
        SetOffer(link);
        if (!CanOpen || e is SignInTrouble || links0IsBrowsers(link)) return;
        if (OfferedMine is { } my)
        {
            string site = MyBrowser.Site(link);
            // It was read with what the browser has of the site, and that was not enough: the user is not signed in there.
            refused = readingWith == my ? my + "|" + site : null;
            Error = refused is null ? WantsText(link) : $"{OwnBrowser.SiteName(site)} didn’t accept the sign-in from {MyBrowser.Named(my)}. Are you signed in there?";
            if (refused is not null) SignWord = $"Open {OwnBrowser.SiteName(site)} in {MyBrowser.Named(my)}";
            return;
        }
        bool again = justSigned == OwnBrowser.Site(link);
        Error = again ? $"{OwnBrowser.SiteName(OwnBrowser.Site(link))} still wants you signed in. If you did sign in, check “keep me signed in” there this time." : WantsText(link);
        if (again) SignWord = "Sign in again";
        // A link the browser sent, on a site already signed in to: a press of Try again is all it takes.
        bool links0IsBrowsers(string l) => l == fromBrowser && Engine.CanSign(l);
    }
    private void SetOffer(string link)
    {
        string? browser = OfferedBrowser;
        CanOpen = browser is not null && OwnBrowser.Site(link).Length > 0;
        refused = wakeFailed = null;   // (the button says what it does: both go with the words on it)
        if (browser is not null) SignWord = MyBrowser.Is(browser) ? $"Use my {MyBrowser.Named(browser)} sign-in" : "Sign in with " + OwnBrowser.Named(browser);
        IsMine = browser is not null && MyBrowser.Is(browser);
    }

    /// <summary>A sign-in under way: its window, from the press to the close. There is never more than one for a site.</summary>
    private sealed class SigningIn { public string Browser = "", Site = ""; public System.Diagnostics.Process? Window; public bool Canceled, Known; }
    private readonly List<SigningIn> signings = [];
    private SignedIn? Kept(string browser, string site) => saved.SignIns.FirstOrDefault(s => s.Site == site && s.Browser == browser && !s.Gone);

    /// <summary>"Sign in with Chrome": a window of it opens on the link; once it is closed, the link is read again.</summary>
    public async void OpenSignIn()
    {
        if (OfferedMine is { } my) { OpenMine(my); return; }
        if (Demo.On || closing || Links(linkText) is not [{ } link] || OfferedOwn is not { } browser) return;
        string site = OwnBrowser.Site(link);
        if (site.Length == 0) return;
        // What the app does here is the user's press, so the link is theirs from now on, whoever sent it.
        fromBrowser = null; justSigned = null;
        reading?.Cancel(); reading = null; IsReading = false;
        if (Engine.SignIn != browser) { Engine.SignIn = saved.SignIn = browser; signInRound++; Raise(nameof(SignInText)); }
        // Its window is open already: this link waits for that one too.
        if (signings.FirstOrDefault(s => s.Browser == browser && s.Site == site) is { } under) { under.Canceled = false; Wait(under); ShowSignIn(); return; }
        var sign = new SigningIn { Browser = browser, Site = site, Known = Kept(browser, site) is not null };
        signings.Add(sign); Wait(sign);
        string? trouble = null;
        try
        {
            // One forgotten before and still to be removed goes first: it must never come back to life.
            if (saved.SignIns.FirstOrDefault(s => s.Site == site && s.Browser == browser && s.Gone) is { } last)
            {
                if (!await RemoveProfile(last)) throw new SignInTrouble("Couldn’t remove your old sign-in yet. Try again in a moment.");
                saved.SignIns.Remove(last);
            }
            // On the list, and the list on the disk, before there is anything to forget.
            if (!sign.Known)
            {
                var fresh = new SignedIn { Site = site, Browser = browser, When = DateTimeOffset.UtcNow.ToUnixTimeSeconds() };
                saved.SignIns.Add(fresh);
                if (!SaveNow()) { saved.SignIns.Remove(fresh); throw new SignInTrouble("The Grabber couldn’t save its list, so it didn’t open the browser."); }
                KnowSignIns(); SignInList();
            }
            sign.Window = await OwnBrowser.OpenWindowAsync(browser, site, link);
            if (sign.Canceled) await OwnBrowser.EndAsync(sign.Window, !sign.Known);
            await sign.Window.WaitForExitAsync();
        }
        catch (EngineException e) { trouble = e.Message; }
        // Whatever goes wrong with a window, it must not take the app down.
        catch (Exception) { if (sign.Window is null) trouble = OwnBrowser.Named(browser) + " wouldn’t open."; }
        // What was read of the site before is not what is there now.
        OwnBrowser.Stale(browser, site);
        bool shown = opened == sign;
        signings.Remove(sign); if (shown) opened = null;
        sign.Window?.Dispose();
        if (closing) return;
        if (!sign.Known && (sign.Canceled || trouble is not null)) await ForgetSite(Kept(browser, site));
        if (trouble is not null) { if (shown) { ShowWants(); if (HasError) Error = trouble; } return; }
        if (sign.Canceled) return;
        if (Kept(browser, site) is not { } kept) { if (shown) ShowWants(); return; }   // forgotten meanwhile
        kept.When = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        SignInList(); SaveSoon();
        if (Engine.SignIn != browser) { if (shown) ShowWants(); return; }   // another way was chosen meanwhile
        foreach (var item in Items.Where(i => Waits(i) && OwnBrowser.Site(i.Req.Url) == site).ToArray()) { item.SignInFailed = false; item.Error = null; item.Req.Retried = false; item.State = ItemState.Queued; }
        Pump(); SaveSoon();
        if (!shown || !Signing) return;
        Signing = false; justSigned = site; IsReading = true;
        ReadLink();
    }
    /// <summary>The link in the box waits for this window to be closed.</summary>
    private void Wait(SigningIn sign)
    {
        opened = sign;
        SigningText = $"Sign in to {OwnBrowser.SiteName(sign.Site)} in the {OwnBrowser.Named(sign.Browser)} window, then close it.";
        HasError = CanRetry = CanSignIn = CanOpen = needsSignIn = false; Signing = true;
    }
    /// <summary>The link in the box is back at wanting a sign-in, with what can be done about it.</summary>
    private void ShowWants()
    {
        Signing = IsReading = false;
        if (Links(linkText) is not [{ } link]) return;
        Error = WantsText(link); HasError = CanRetry = CanSignIn = true; needsSignIn = true; SetOffer(link);
    }
    public void ShowSignIn() { if (mine is { } m) { _ = MyBrowser.ShowAsync(m.Source); return; } if (opened?.Window is { } p) OwnBrowser.Show(p); }
    /// <summary>"Cancel": the window is asked to close, and the link is back where it was. A site that was never signed in to is forgotten again.</summary>
    public void CancelSignIn()
    {
        bool was = mine is not null;
        StopMine();
        if (opened is { } sign) { opened = null; sign.Canceled = true; if (sign.Window is { } p) _ = OwnBrowser.EndAsync(p, !sign.Known); }
        ShowWants();
        if (was) needsSignIn = false;   // it was canceled: it goes on with a press, not because the browser turns up
    }

    private void KnowSignIns() { lock (OwnBrowser.Known) { OwnBrowser.Known.Clear(); foreach (var s in saved.SignIns) if (!s.Gone) OwnBrowser.Known.Add(s.Browser + "|" + s.Site); } }
    /// <summary>A link was read with the site's sign-in: it works.</summary>
    private void Prove(string source, string site)
    {
        if (Kept(source, site) is not { Proven: false } found) return;
        found.Proven = true; SignInList(); SaveSoon();
    }

    /// <summary>The rows under "Sign in with" in Settings.</summary>
    public ObservableCollection<SignedInRow> SignInRows { get; } = [];
    public void SignInList()
    {
        SignInRows.Clear();
        foreach (var s in saved.SignIns.OrderBy(s => OwnBrowser.SiteName(s.Site), StringComparer.OrdinalIgnoreCase))
            SignInRows.Add(new SignedInRow { Of = s, Name = OwnBrowser.SiteName(s.Site), Detail = string.Join(" · ", new[] { s.Gone ? "Not used anymore, will be removed" : s.Proven ? "Signed in" : "Not used yet", s.Browser == Engine.SignIn ? "" : OwnBrowser.Named(s.Browser), Words.Day(DateTimeOffset.FromUnixTimeSeconds(s.When).LocalDateTime) }.Where(t => t.Length > 0)) });
    }
    /// <summary>"Forget": the site's sign-in, and everything the browser kept for it here, is removed, and whatever was using it is stopped.</summary>
    public async Task ForgetSite(SignedIn? site)
    {
        if (site is null || !saved.SignIns.Contains(site)) return;
        // Out of use first, and that on the disk, whatever becomes of the folder: it is removed at the next start if not now.
        bool before = site.Gone;
        site.Gone = true; KnowSignIns(); SaveNow();
        bool Of(string url) => OwnBrowser.Site(url) == site.Site;
        // A download that runs with it stops, paused, and its copy of the sign-in goes with it.
        var with = working.Where(i => i.SignSource == site.Browser && Of(i.Req.Url)).ToArray();
        foreach (var item in with) { item.StopFor ??= ItemState.Paused; Engine.Kill(item.Proc); }
        for (int go = 0; go < 300 && with.Any(working.Contains); go++) await Task.Delay(50);
        if (reading is not null && readingWith == site.Browser && Links(linkText) is [{ } link] && Of(link)) { reading.Cancel(); reading = null; ShowWants(); }
        // Whatever uses it is stopped first, whether or not its folder can then be removed. (One left over from an earlier
        // start may have left a copy nobody knows the owner of: it stays on the list until there is none at all.)
        bool stopped = await Engine.NoCopiesLeft(site.Browser, site.Site) && !with.Any(working.Contains) && !(before && Engine.AnyCopies);
        bool gone = await RemoveProfile(site) && stopped;
        if (gone) saved.SignIns.Remove(site);
        SignInList(); SaveSoon();
    }
    private static async Task<bool> RemoveProfile(SignedIn site)
    {
        try { return await OwnBrowser.ForgetAsync(site.Browser, site.Site); }
        catch (Exception e) when (e is EngineException or IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }
    /// <summary>A while after start: folders of forgotten sites that could not be removed at the time.</summary>
    public async void ForgetLeft()
    {
        foreach (var s in saved.SignIns.Where(s => s.Gone).ToArray()) if (await RemoveProfile(s) && !Engine.AnyCopies && !closing) { saved.SignIns.Remove(s); SignInList(); SaveSoon(); }
    }

    // ---- the user's own browser (see MyBrowser) --------------------------------------------------------------------

    /// <summary>What is offered first: the browser the user already has their sign-ins in, unless they chose another way.</summary>
    private string? OfferedMine
    {
        get
        {
            string s = Engine.SignIn;
            string? browser = MyBrowser.Is(s) ? MyBrowser.BrowserOf(s) : s.Length == 0 ? saved.MyBrowsers.Select(MyBrowser.BrowserOf).FirstOrDefault(OwnBrowser.Has) ?? OwnBrowser.Usual() : OwnBrowser.Is(s) && !saved.Separate ? s : null;
            return browser is not null && OwnBrowser.Has(browser) ? MyBrowser.Source(browser) : null;
        }
    }
    private bool isMine;
    /// <summary>The button is about the user's own browser: it carries the extension's sign.</summary>
    public bool IsMine { get => isMine; private set { if (Set(ref isMine, value)) Raise(nameof(IsOwn)); } }
    public bool IsOwn => !isMine;
    /// <summary>The browser and site that were tried and not enough ("my-chrome|reddit.com").</summary>
    private string? refused;

    /// <summary>The link in the box waits for something in the user's browser: a yes for the site, or signing in there.</summary>
    private sealed class Mine(string source, string site, bool visit) { public string Source => source; public string Site => site; public bool Visit => visit; public readonly CancellationTokenSource Over = new(); }
    private Mine? mine;
    private bool mineAgain; private long mineLooked;
    private bool showTab = true; public bool ShowTab { get => showTab; private set => Set(ref showTab, value); }
    private string showWord = "Show the window"; public string ShowWord { get => showWord; private set => Set(ref showWord, value); }
    /// <param name="keep">The read under way is the one that found it done.</param>
    private void StopMine(bool keep = false)
    {
        mineAgain = false; ShowTab = true; ShowWord = "Show the window";
        if (mine is not { } m) return;
        mine = null; m.Over.Cancel(); _ = MyBrowser.QuietAsync(m.Source);
        if (!keep && m.Visit && Rereading) { reading?.Cancel(); reading = null; }
    }
    private void WaitMine(Mine m, string text, bool tab)
    {
        mine = m; SigningText = text; ShowTab = tab; ShowWord = "Show the tab";
        HasError = CanRetry = CanSignIn = CanOpen = needsSignIn = IsReading = false; Signing = true;
    }

    /// <summary>"Use my Chrome sign-in": connects it the first time, asks it for the site, or opens the site in it, whichever is missing.</summary>
    private async void OpenMine(string source)
    {
        if (Demo.On || closing || Links(linkText) is not [{ } link]) return;
        string site = MyBrowser.Site(link), name = MyBrowser.Named(source);
        if (site.Length == 0) return;
        fromBrowser = null; justSigned = null;
        reading?.Cancel(); reading = null; IsReading = false;
        if (!saved.MyBrowsers.Contains(source) || wakeFailed == source) { BeginSetup(source, link); return; }
        bool visit = refused == source + "|" + site;
        Choose(source);
        // A press is a yes: one switched off before is back on.
        lock (MyBrowser.Remembered) MyBrowser.Off.Remove(site);
        saved.MyOff.Remove(site); RaiseMine(); SaveSoon();
        var m = new Mine(source, site, visit);
        bool woke = false;
        try
        {
            if (!visit && MyBrowser.Open(source) && MyBrowser.MaySee(source, site)) { Signing = false; HasError = false; IsReading = true; ReadLink(); return; }
            if (!MyBrowser.Open(source))
            {
                WaitMine(m, $"Opening {name}", false);
                woke = await MyBrowser.WakeAsync(source, m.Over.Token);
                if (mine != m || closing) return;
                if (!woke)
                {
                    StopMine(); ShowWants(); needsSignIn = false; wakeFailed = source; SignWord = $"Connect {name} again";
                    Error = NoReply(name); return;
                }
                // The yes may be there already: only a browser that is open can say.
                if (!visit && MyBrowser.MaySee(source, site)) { await MyBrowser.ReadyAsync(source, site, m.Over.Token); if (mine != m || closing) return; StopMine(); Signing = false; IsReading = true; ReadLink(); return; }
            }
            if (visit)
            {
                WaitMine(m, $"Sign in to {OwnBrowser.SiteName(site)} in {name}, and the link will be read by itself.", true);
                await MyBrowser.VisitAsync(source, site, link);
            }
            else
            {
                WaitMine(m, $"{name} is asking if The Grabber can use your {OwnBrowser.SiteName(site)} sign-in.", true);
                await MyBrowser.AskAsync(source, site);
            }
        }
        catch (EngineException e) { if (mine == m) { StopMine(); ShowWants(); Error = e.Message; } }
        catch (OperationCanceledException) when (mine != m) { }
        catch (Exception) { if (mine == m) { StopMine(); ShowWants(); Error = SignInTrouble.NoAnswer(source); } }
        finally { if (woke) _ = MyBrowser.DoneAsync(source); }
    }
    /// <summary>The sign-in is this one from now on.</summary>
    private void Choose(string source)
    {
        if (Engine.SignIn == source) return;
        Engine.SignIn = saved.SignIn = source; saved.Separate = false; signInRound++;
        StopWaiting(); SignInList(); Raise(nameof(SignInText)); RaiseMine(); SaveSoon();
    }
    /// <summary>The site is being signed in to in the user's browser: the link is read quietly, and shown once that works.</summary>
    private void LookMine()
    {
        if (closing || mine is not { Visit: true }) return;
        mineAgain = reading is not null;
        if (mineAgain) return;
        long since = Environment.TickCount64 - mineLooked;
        if (since < 2500) { if (!mineSoon) { mineSoon = true; DispatcherTimer.RunOnce(() => { mineSoon = false; LookMine(); }, TimeSpan.FromMilliseconds(2600 - since)); } return; }
        mineLooked = Environment.TickCount64;
        ReadLink(quiet: true);
    }
    private bool mineSoon;

    /// <summary>At start: browsers that have the extension are let in. Nothing is done when there are none.</summary>
    public async void StartMine()
    {
        if (Demo.On || closing || saved.MyBrowsers.Count == 0) return;
        HearMine();
        try { await Task.Run(MyBrowser.Install); } catch (Exception) { }   // it is as it was, then
        MyBrowser.Listen();
    }
    private bool hearing;
    private void HearMine()
    {
        if (hearing) return;
        hearing = true;
        void On(Action what) => Dispatcher.UIThread.Post(() => { if (!closing) try { what(); } catch (Exception) when (!Demo.Checking) { } });
        MyBrowser.Connected += s => On(() => MineConnected(s));
        // What waited for it there is back at the start: the browser was closed, or the extension started anew and forgot.
        MyBrowser.Gone += s => On(() => { Raise(nameof(SignInText)); Raise(nameof(SetupBack)); if (mine is { } m && m.Source == s && ShowTab) { StopMine(); ShowWants(); } });
        MyBrowser.Changed += (s, site) => On(() => { if (mine is { Visit: true } m && m.Source == s && m.Site == site) LookMine(); });
        MyBrowser.Old += s => On(() => { if (setupOf == s && !setupDone) SetupNote = $"Click the reload arrow on The Grabber there. {MyBrowser.Named(s)} still has an older version."; });
        MyBrowser.Refused += (s, site) => On(() => { if (mine is not { } m || m.Source != s || m.Site != site) return; if (!m.Visit) { mine = null; StopMine(); ShowWants(); } else { StopMine(); Signing = false; IsReading = true; rereadQuiet = true; ReadLink(); } });
    }
    private void MineConnected(string source)
    {
        if (MyBrowser.Allowed(source) is not { } sites) return;
        bool fresh = !saved.MyBrowsers.Contains(source);
        // One that connects by itself while it is not wanted (put in again by hand, say) is let in all the same.
        if (fresh) saved.MyBrowsers.Add(source);
        saved.MyProfiles.Clear(); foreach (var (s, p) in MyBrowser.Paired.ToArray()) saved.MyProfiles[s] = p;
        saved.MyMaySee.RemoveAll(s => s.StartsWith(source + "|", StringComparison.Ordinal)); saved.MyMaySee.AddRange(sites.Select(s => source + "|" + s));
        lock (MyBrowser.Remembered) { MyBrowser.Remembered.Clear(); MyBrowser.Remembered.UnionWith(saved.MyMaySee); }
        // One that was switched off while the browser was closed is given back now.
        foreach (string s in sites.Where(s => saved.MyOff.Contains(s) && !MyBrowser.Sites.Contains(s))) _ = MyBrowser.ForgetAsync(source, s);
        SaveSoon(); Raise(nameof(SignInText)); RaiseMine();
        // While the steps are in view, only a profile that was put in or pressed since ends them, not one that merely turns up.
        // The paired one turning up is offered, and goes on with a press: it may not be the one the steps are for.
        if (setupOf == source) { if (MyBrowser.Adopted(source)) SetupLanded(source); else Raise(nameof(SetupBack)); return; }
        if (mine is { Visit: false } m && m.Source == source)
        {
            if (!MyBrowser.MaySee(source, m.Site) || Links(linkText) is not [{ } wanted] || MyBrowser.Site(wanted) != m.Site) return;
            if (!ShowTab) return;   // OpenMine is waiting for this very moment and goes on itself
            StopMine(); Signing = false; IsReading = true; ReadLink(); FrontWanted?.Invoke(); return;
        }
        if (Engine.SignIn != source) return;
        foreach (var item in Items.Where(i => Waits(i) && SignInTrouble.Is(i.Error) && Engine.CanSign(i.Req.Url)).ToArray()) { item.SignInFailed = false; item.SignInTry = true; item.Error = null; item.Req.Retried = false; item.State = ItemState.Queued; }
        Pump();
        if (needsSignIn && reading is null && mine is null && refused is null && Links(linkText) is [{ } link] && Engine.CanSign(link)) ReadLink(quiet: true);
    }
    /// <summary>What waited for the browser goes on: the window may come back to the front.</summary>
    public event Action? FrontWanted;

    // Connecting it, the first time.
    private string? setupOf;
    /// <summary>Counts the beginnings, so one that was canceled cannot end the one after it.</summary>
    private int setupTurn;
    /// <summary>The steps came up because the browser had not answered.</summary>
    private bool setupAgain;
    /// <summary>The browser that was opened and did not answer: a second press shows the steps.</summary>
    private string? wakeFailed;
    /// <summary>The link the steps were begun for, by a press on it: the one link that goes on by itself when they are done.</summary>
    private string? setupLink;
    /// <summary>A reason under the box gave way to the steps, and comes back if they end without a result.</summary>
    private bool setupHid, setupWants;
    private bool settingUp, setupDone;
    public bool SettingUp { get => settingUp; private set { if (Set(ref settingUp, value)) Raise(nameof(SetupSteps)); } }
    /// <summary>The steps have become one line: it is connected.</summary>
    public bool SetupDone { get => setupDone; private set { if (Set(ref setupDone, value)) { Raise(nameof(SetupSteps)); Raise(nameof(SetupBack)); } } }
    public bool SetupSteps => settingUp && !setupDone;
    private string setupTitle = "", setupAddress = "", setupLanded = "";
    public string SetupTitle { get => setupTitle; private set => Set(ref setupTitle, value); }
    public string SetupAddress { get => setupAddress; private set => Set(ref setupAddress, value); }
    public string SetupLandedText { get => setupLanded; private set => Set(ref setupLanded, value); }
    private string folderWord = "Copy its address";
    public string FolderWord { get => folderWord; private set => Set(ref folderWord, value); }
    private const string AlreadyThere = "Already in your list? Click its icon in the puzzle menu, next to the address bar";
    private string setupNote = AlreadyThere; public string SetupNote { get => setupNote; private set => Set(ref setupNote, value); }
    /// <summary>Puts text on the clipboard; false when Windows would not take it.</summary>
    public Func<string, Task<bool>>? Copy;
    /// <summary>The steps are in view in the window: Settings makes room for them.</summary>
    public event Action? SetupShown;
    public string SetupFolder => MyBrowser.Extension;
    /// <summary>
    /// The address, pressed: a browser lets no program open this page, so the address goes on the clipboard and a new tab
    /// comes up, ready for it to be pasted. Not without it: what was on the clipboard before would be pasted there instead.
    /// </summary>
    public async void GoThere()
    {
        if (setupOf is not { } s || Demo.On) return;
        int turn = setupTurn;
        try
        {
            bool copied = Copy is not null && await Copy(MyBrowser.Address(MyBrowser.BrowserOf(s)));
            if (setupOf != s || turn != setupTurn || setupDone || closing) return;
            SetupUncopied = !copied;
            if (!copied) return;
            FolderWord = "Copy its address"; folderGiven = false;
            // A page that is still there from before is not an arrival: it has to be left first (a moment, by the new tab).
            leaving = MyBrowser.OnExtensions(s) ? Environment.TickCount64 + 2500 : 0;
            MyBrowser.NewTab(s);
        }
        catch (EngineException e) { if (setupOf == s && turn == setupTurn) { EndSetup(); Fail(e.Message); CanSignIn = true; } }
        catch (Exception) { if (setupOf == s && turn == setupTurn) SetupUncopied = true; }
    }
    private bool setupUncopied, folderGiven; private long leaving;
    /// <summary>The address could not be put on the clipboard: there is nothing to paste yet.</summary>
    public bool SetupUncopied { get => setupUncopied; private set { if (Set(ref setupUncopied, value)) Raise(nameof(SetupKeys)); } }
    public bool SetupKeys => !setupThere && !setupUncopied;
    public async void CopyFolder()
    {
        folderGiven = true;
        try { FolderWord = Copy is not null && await Copy(MyBrowser.Extension) ? "Copied" : "Copy its address"; }
        catch (Exception) { FolderWord = "Copy its address"; }
    }
    private async void BeginSetup(string source, string? link = null)
    {
        if (closing) return;
        string name = MyBrowser.Named(source);
        int turn = ++setupTurn;
        setupLink = link; setupAgain = wakeFailed == source;
        if (!Demo.On) { HearMine(); MyBrowser.Adopt(source); }   // before the steps are in view: whatever is done from then on counts
        ShowSetup(source);
        SetupShown?.Invoke();
        if (Demo.On) return;
        try
        {
            await Task.Run(MyBrowser.Install);
            if (setupOf != source || turn != setupTurn) return;
            MyBrowser.Listen();
            if (setupDone || closing) return;
            setupTimer.Start();
        }
        catch (EngineException e) { if (setupOf == source && turn == setupTurn) { EndSetup(); Fail(e.Message); CanSignIn = true; } }
        catch (Exception) { if (setupOf == source && turn == setupTurn) { EndSetup(); Fail($"The Grabber couldn’t set up the connection to {name} in its own folder."); CanSignIn = true; } }
    }
    // One step at a time: what is to be dropped on the browser's extensions page is not there before that page is.
    private bool setupThere, setupLive, setupSaid;
    /// <summary>The browser was on its extensions page: the steps to be done there are in view.</summary>
    public bool SetupThere { get => setupThere; private set { if (Set(ref setupThere, value)) { Raise(nameof(SetupGoing)); Raise(nameof(SetupKeys)); } } }
    public bool SetupGoing => !setupThere;
    /// <summary>It is there now: the tile can be dragged. On any other page it would only be opened as a folder.</summary>
    public bool SetupLive { get => setupLive; private set { if (!Set(ref setupLive, value)) return; Raise(nameof(SetupTileShare)); Raise(nameof(SetupAway)); } }
    public double SetupTileShare => setupLive ? 1 : 0.35;
    public bool SetupAway => setupThere && !setupLive;
    private readonly DispatcherTimer setupTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(350) };
    private void SetupTick()
    {
        if (setupOf is not { } s || setupDone || closing) { setupTimer.Stop(); return; }
        bool there = MyBrowser.OnExtensions(s);
        if (!there || Environment.TickCount64 > leaving) leaving = 0;
        SetupSee(there && leaving == 0);
    }
    private void SetupSee(bool there)
    {
        // The folder's address is the next thing to paste, so it is on the clipboard by the time it is.
        if (there && !folderGiven && !Demo.On) CopyFolder();
        if (there) { SetupThere = true; if (setupSaid) { setupSaid = false; Raise(nameof(SetupAwayText)); } }
        SetupLive = there;
        Raise(nameof(SetupAway));
    }
    /// <summary>The browser that was connected before is there (again): the steps need not be done for it.</summary>
    public bool SetupBack => setupOf is { } s && !setupDone && (Demo.On ? demoBack : MyBrowser.Open(s));
    private bool demoBack;
    public string SetupBackText => $"The {setupTitle} you connected is back";
    /// <summary>"Go on": with the one that is connected.</summary>
    public void GoOn() { if (setupOf is { } s && !setupDone && MyBrowser.Accept(s)) SetupLanded(s); }
    /// <summary>"I'm there": a browser whose window does not say so in English.</summary>
    public void SayThere()
    {
        // It brings the steps into view; the tile still waits to see the page itself, and Load unpacked works without.
        setupSaid = true; Raise(nameof(SetupAwayText));
        if (!setupThere) { SetupThere = true; if (!Demo.On && !folderGiven) CopyFolder(); }
        Raise(nameof(SetupAway));
    }
    public string SetupAwayText => setupSaid ? "Use Load unpacked instead" : "Go back to that page to drag";
    private static string NoReply(string name) => $"{name} didn’t answer. If it opened another profile, open the one you connected and try again.";
    private void ShowSetup(string source)
    {
        setupOf = source;
        string name = MyBrowser.Named(source);
        SetupTitle = name; SetupAddress = MyBrowser.Address(MyBrowser.BrowserOf(source)); SetupLandedText = $"{name} is connected";
        FolderWord = "Copy its address"; SetupNote = AlreadyThere; SetupDone = false;
        SetupUncopied = folderGiven = false; leaving = 0;
        setupSaid = false; SetupThere = SetupLive = false; Raise(nameof(SetupAway)); Raise(nameof(SetupAwayText));
        if (HasError) { setupHid = true; setupWants = CanSignIn; }
        HasError = false; SettingUp = true;
        Raise(nameof(SetupBack)); Raise(nameof(SetupBackText));
    }
    private void EndSetup() { setupTimer.Stop(); setupOf = null; setupLink = null; SettingUp = false; MyBrowser.Adopt(""); }
    private void BackToLink()
    {
        bool hid = setupHid; setupHid = false;
        if (!hid || HasInfo || IsReading || Links(linkText).Length == 0) return;
        if (!setupWants || Links(linkText).Length > 1) { HasError = true; return; }   // it was about something else: that is said again
        ShowWants();
        if (linkText.Trim() == fromBrowser) needsSignIn = false;
    }
    public void CancelSetup()
    {
        string? of = setupOf; bool again = setupAgain;
        EndSetup(); BackToLink();
        // Canceled: it goes on with a press, not because the browser turns up, and the press means what it meant before.
        needsSignIn = false;
        if (again && of is not null && CanOpen) { wakeFailed = of; SignWord = $"Connect {MyBrowser.Named(of)} again"; Error = NoReply(MyBrowser.Named(of)); }
    }
    private async void SetupLanded(string source)
    {
        if (setupDone) return;
        SetupDone = true;
        FrontWanted?.Invoke();
        await Task.Delay(1400);
        if (closing || setupOf != source) return;
        string? wanted = setupLink; wakeFailed = null;
        EndSetup();
        Choose(source);
        foreach (var item in Items.Where(i => Waits(i) && Engine.CanSign(i.Req.Url)).ToArray()) { item.SignInFailed = false; item.SignInTry = true; item.Error = null; item.Req.Retried = false; item.State = ItemState.Queued; }
        Pump();
        if (wanted is null || Links(linkText) is not [{ } link] || link != wanted || HasInfo || IsReading) { BackToLink(); return; }
        setupHid = false; refused = null;
        OpenMine(source);
    }

    // Which sites, in Settings.
    public bool HasMySites => MyBrowser.Is(Engine.SignIn) && saved.MyBrowsers.Contains(Engine.SignIn);
    public (string Site, string Name, bool On)[] MySites => [.. saved.MyMaySee.Where(s => s.StartsWith(Engine.SignIn + "|", StringComparison.Ordinal)).Select(s => s[(Engine.SignIn.Length + 1)..]).Distinct().Where(s => MyBrowser.Sites.Contains(s) || !saved.MyOff.Contains(s))
        .Select(s => (s, OwnBrowser.SiteName(s), !saved.MyOff.Contains(s))).OrderBy(s => s.Item2, StringComparer.OrdinalIgnoreCase)];
    public string MySitesText
    {
        get
        {
            var on = MySites.Where(s => s.On).Select(s => s.Name).ToArray();
            // The ones most people know first.
            string[] known = ["YouTube", "Reddit", "Instagram"];
            var first = known.Where(on.Contains).Concat(on.Except(known)).Take(3).ToArray();
            return siteTrouble.Length > 0 ? siteTrouble : on.Length == 0 ? "None" : on.Length <= 3 ? string.Join(", ", first) : $"{string.Join(", ", first)} and {on.Length - 3} more";
        }
    }
    private void RaiseMine() { Raise(nameof(HasMySites)); Raise(nameof(MySitesText)); }
    public async void SetMySite(string site, bool on)
    {
        if (on) { siteTrouble = ""; saved.MyOff.Remove(site); lock (MyBrowser.Remembered) MyBrowser.Off.Remove(site); RaiseMine(); SaveSoon(); return; }
        // Out of use first; then whatever runs with it stops.
        if (!saved.MyOff.Contains(site)) saved.MyOff.Add(site);
        lock (MyBrowser.Remembered) MyBrowser.Off.Add(site);
        // Whichever browser it was read with: the switch is for the site.
        string[] all = ["my-chrome", "my-edge", "my-brave"];
        foreach (string s in all) MyBrowser.Stale(s, site);
        bool kept = SaveNow();
        siteTrouble = kept ? "" : "Couldn’t save this. It’s off until you close The Grabber"; RaiseMine();
        bool Of(string url) => MyBrowser.Site(url) == site;
        var with = working.Where(i => MyBrowser.Is(i.SignSource) && Of(i.Req.Url)).ToArray();
        foreach (var item in with) { item.StopFor ??= ItemState.Paused; Engine.Kill(item.Proc); }
        if (reading is not null && MyBrowser.Is(readingWith) && Links(linkText) is [{ } link] && Of(link)) { reading.Cancel(); reading = null; ShowWants(); }
        for (int go = 0; go < 200 && with.Any(working.Contains); go++) await Task.Delay(50);
        bool clean = true;
        foreach (string s in all)
        {
            try { clean &= await Engine.NoCopiesLeft(s, site); } catch (Exception) { clean = false; }
            // One the browser was asked for is given back there too, and is off the list with it.
            await MyBrowser.ForgetAsync(s, site);
        }
        if (!clean) { siteTrouble = "Couldn’t remove a sign-in file yet"; RaiseMine(); }
    }
    private string siteTrouble = "";

    internal void DemoMine(string state)
    {
        saved.MyBrowsers.Clear(); saved.MyMaySee.Clear();
        Engine.SignIn = state == "my-settings" ? "my-chrome" : "";
        if (state == "my-settings") { saved.MyBrowsers.Add("my-chrome"); saved.MyMaySee.AddRange(MyBrowser.Sites.Select(s => "my-chrome|" + s)); Raise(nameof(SignInText)); RaiseMine(); return; }
        LinkText = "https://www.reddit.com/r/woodworking/comments/1abc"; IsReading = false;
        if (state == "my-back") { demoBack = true; ShowSetup("my-chrome"); return; }
        if (state is "my-setup" or "my-there" or "my-away") { ShowSetup("my-chrome"); if (state != "my-setup") { FolderWord = "Copied"; SetupSee(true); } if (state == "my-away") SetupSee(false); return; }
        if (state == "my-done") { ShowSetup("my-chrome"); SetupDone = true; return; }
        if (state == "my-asks") { WaitMine(new Mine("my-chrome", "reddit.com", false), "Chrome is asking if The Grabber can use your Reddit sign-in.", true); return; }
        if (state == "my-visit") readingWith = "my-chrome";
        Engine.SignIn = "my-chrome"; Fail(""); CanSignIn = true; Offer(new EngineException(""), linkText);
    }

    // ---- already grabbed ------------------------------------------------------------------------------------------

    private string seenText = "", seenFile = "";
    private bool hasSeen, seenThere;
    /// <summary>The link just read was taken before: when, how, and how big.</summary>
    public string SeenText { get => seenText; private set => Set(ref seenText, value); }
    public bool HasSeen { get => hasSeen; private set => Set(ref hasSeen, value); }
    /// <summary>The file from then is still where it went.</summary>
    public bool SeenThere { get => seenThere; private set => Set(ref seenThere, value); }
    public void ShowSeen() { if (seenFile.Length > 0) Open(seenFile, select: true); }

    /// <summary>On a drive of this PC, not on a share.</summary>
    private static bool Near(string path)
    {
        try { return !path.StartsWith(@"\\", StringComparison.Ordinal) && Path.GetPathRoot(path) is { Length: > 0 } root && new DriveInfo(root).DriveType is DriveType.Fixed or DriveType.Removable or DriveType.Ram; }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Looks through the list (those not shown yet too) for the same video finished before.</summary>
    private void LookForSeen(VideoInfo read, bool early = false)
    {
        HasSeen = SeenThere = false; seenFile = "";
        if (read.IsPlaylist) return;
        if (read.Batch is { } links)
        {
            var known = Items.Where(i => !i.Gone && i.State != ItemState.Failed).Select(i => i.Req)
                .Concat(older.Where(o => (ItemState)o.State != ItemState.Failed).Select(o => o.Req))
                .Where(r => !r.Playlist).Select(r => VideoIdentity(r.Url)).ToHashSet();
            int matches = links.Count(url => known.Contains(VideoIdentity(url)));
            if (matches > 0) { SeenText = matches == 1 ? "One link is already in your downloads" : $"{matches} links are already in your downloads"; HasSeen = true; }
            return;
        }
        var identity = VideoIdentity(read.Url);
        bool Same(Request r) => !r.Playlist && (read.VideoKey is { Length: > 0 } key && r.VideoKey == key || VideoIdentity(r.Url) == identity);
        var pending = Items.FirstOrDefault(i => !i.Gone && !EndedState(i.State) && Same(i.Req));
        if (pending is not null || older.Any(o => !EndedState((ItemState)o.State) && Same(o.Req)))
        {
            SeenText = pending?.State switch
            {
                ItemState.Running or ItemState.Finishing => "Already downloading this video",
                ItemState.Queued => "This video is already waiting in the queue",
                _ => "This video is paused in your downloads"
            };
            HasSeen = true;
            return;
        }
        var row = Items.FirstOrDefault(i => !i.Gone && i.State == ItemState.Done && Same(i.Req));
        (DateTime When, string Label, long Bytes, string? File)? found = row is not null ? (row.When, row.Label, row.Bytes, row.File)
            : older.FirstOrDefault(o => (ItemState)o.State == ItemState.Done && Same(o.Req)) is { } old ? (DateTimeOffset.FromUnixTimeSeconds(old.When).LocalDateTime, old.Label, old.Bytes, old.File) : null;
        if (found is not { } f) return;
        // Before the read only what can be looked at without waiting: a share that is out of reach would hold the window.
        if (early && f.File is { } far && !Near(far)) return;
        bool there = f.File is { } path && File.Exists(path);
        seenFile = there ? f.File! : "";
        SeenThere = there;
        string when = f.When.Date == DateTime.Today ? "today" : f.When.Date == DateTime.Today.AddDays(-1) ? "yesterday" : Words.Day(f.When);
        SeenText = string.Join(" · ", new[] { "Grabbed " + when, f.Label, f.Bytes > 0 ? Words.Size(f.Bytes) : "", there ? "" : "the file has moved" }.Where(t => t.Length > 0));
        HasSeen = true;
    }

    // ---- following lists ------------------------------------------------------------------------------------------

    public ObservableCollection<FollowRow> FollowRows { get; } = [];
    /// <summary>A followed list has new videos and they were queued: the window says so quietly.</summary>
    public event Action<string, string>? Followed;
    private CancellationTokenSource? looking;
    /// <summary>A look at the followed lists is under way (for Settings), and whether it is reading with the engine right now.</summary>
    private bool lookingNow, probing;

    /// <summary>The list on the card is followed: its new videos come in by themselves from now on.</summary>
    public bool Following
    {
        get => info?.ListId is { } list && saved.Follows.Any(f => f.ListId == list);
        set
        {
            if (info is not { ListId: { } list } read || value == Following) return;
            if (value && Choices.FirstOrDefault(c => c.IsOn) is { } choice)
            {
                // What the list holds today is not "new": only what comes after is fetched by itself. That has to be
                // written down before the list counts as followed, or a later look would take the whole list.
                if (!Lists.Replace(Lists.Seen(list), Entries.Select(e => e.Id))) { Raise(nameof(Following)); return; }
                var follow = new Follow { ListId = list, Url = read.Url, Title = read.Title, Checked = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), Mended = true };
                Fill(follow, read, choice);
                saved.Follows.Add(follow);
            }
            else saved.Follows.RemoveAll(f => f.ListId == list);
            Raise(nameof(Following)); FollowList(); SaveSoon();
        }
    }

    private void Fill(Follow f, VideoInfo read, Choice choice)
    {
        f.Height = choice.Height; f.Label = choice.Label.StartsWith("Best", StringComparison.Ordinal) ? "Best" : choice.Label;
        f.Type = choice.Height == 0 ? saved.AudioType : saved.VideoType; f.Dir = choice.Height == 0 ? SoundTo : saveDir;
        f.Subs = subs && ShowSubs; f.SubLang = saved.SubLang; f.Quality = saved.Mp3Quality; f.Names = saved.Names;
        if (read.Title.Length > 0) f.Title = read.Title;
    }

    public string FollowingText
    {
        get
        {
            int n = saved.Follows.Count;
            if (n == 0) return "Nothing yet. Turn on Follow on a list’s card";
            if (lookingNow) return "Checking now";
            long last = saved.Follows.Max(f => f.Checked);
            int fresh = saved.Follows.Where(f => f.Checked >= last - 3600).Sum(f => f.LastNew);
            string when = last == 0 ? "" : Words.When(DateTimeOffset.FromUnixTimeSeconds(last).LocalDateTime);
            return (n == 1 ? "1 list" : $"{n} lists") + (when.Length > 0 ? $", checked {when}" : "") + (fresh > 0 ? $", {fresh} new" : "");
        }
    }
    public bool HasFollows => saved.Follows.Count > 0;
    internal string? ListIdForCheck => info?.ListId;
    private bool showFollows;
    public bool ShowFollows { get => showFollows; set { if (Set(ref showFollows, value)) { Raise(nameof(FollowsLink)); if (value) FollowList(); } } }
    public string FollowsLink => showFollows ? "Hide them" : "See them";

    /// <summary>The rows under Following in Settings, made afresh when something changed.</summary>
    private void FollowList()
    {
        Raise(nameof(FollowingText)); Raise(nameof(HasFollows));
        if (saved.Follows.Count == 0) ShowFollows = false;
        if (!showFollows) { FollowRows.Clear(); return; }
        FollowRows.Clear();
        foreach (var f in saved.Follows)
        {
            string kind = f.Height == 0 ? "Audio only " + f.Type.ToUpperInvariant() : f.Label + " " + (f.Type == "orig" ? "" : f.Type.ToUpperInvariant());
            string news = f.Problem is { } trouble ? trouble : f.Checked == 0 ? "not checked yet" : f.LastNew > 0 ? $"{f.LastNew} new {Words.When(DateTimeOffset.FromUnixTimeSeconds(f.Checked).LocalDateTime)}" : "nothing new";
            FollowRows.Add(new FollowRow { Of = f, Title = f.Title, Detail = kind.Trim() + " · " + news });
        }
    }

    public void StopFollowing(FollowRow row) { saved.Follows.Remove(row.Of); Raise(nameof(Following)); FollowList(); SaveSoon(); }
    public void LookNow() => _ = FollowAll(force: true);
    /// <summary>A while after start and every half hour: lists not looked at for a day are looked at.</summary>
    public void FollowDue() { followTimer.Start(); _ = FollowAll(force: false); }

    /// <summary>
    /// Reads each followed list that is due (once a day), quietly: a flat read, the list's videos and nothing more. The
    /// videos not taken before and not there when it was followed are queued as one download, the way the list was
    /// taken, joining its folder from last time. The engine is only reached for while it is not being replaced, and
    /// each read has a deadline. A list stopped meanwhile, or the app closing, queues nothing.
    /// </summary>
    private async Task FollowAll(bool force)
    {
        if (lookingNow || Demo.On || Demo.Checking && !force || closing || Engine.YtDlp is null || saved.Follows.Count == 0) return;
        lookingNow = true; Raise(nameof(FollowingText));
        var cts = looking = new CancellationTokenSource();
        var news = new List<(string Title, int Count)>();
        bool Live(Follow f) => !closing && !cts.IsCancellationRequested && saved.Follows.Contains(f);
        try
        {
            foreach (var f in saved.Follows.ToArray())
            {
                if (!Live(f)) continue;
                long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                if (!force && now - f.Checked < 24 * 3600) continue;
                if (Engine.NeedsDeno(f.Url) && !Engine.HasDeno) continue;
                // A folder that is not there now (a drive unplugged): nothing is queued elsewhere, and nothing counts as seen.
                if (!Directory.Exists(f.Dir)) { f.Problem = "its folder is missing"; f.Checked = now - 23 * 3600; continue; }
                while ((updating || engineBusy) && !closing) await Task.Delay(1000, cts.Token);
                if (!Live(f)) continue;
                VideoInfo read;
                probing = true;
                try
                {
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                    limit.CancelAfter(TimeSpan.FromMinutes(3));
                    try { read = await Engine.ProbeAsync(f.Url, limit.Token); }
                    // A private list read signed in when it was followed is read signed in again.
                    catch (EngineException e) when (Engine.CanSign(f.Url) && Engine.WantsSignIn(e.Raw)) { MyBrowser.LeaveClosed(); read = await Engine.ProbeAsync(f.Url, limit.Token, signIn: true); }
                }
                catch (EngineException e) { f.Problem = "couldn’t be read: " + e.Message; f.Checked = now - 23 * 3600; continue; }   // tried again in an hour
                catch (OperationCanceledException) when (!cts.IsCancellationRequested) { f.Problem = "took too long to answer"; f.Checked = now - 23 * 3600; continue; }
                finally { probing = false; }
                if (!Live(f)) continue;
                // The list's memory has to be read whole: a memory that could not be read would make every old video new.
                // The "seen" one was written when the list was followed, so it is never missing.
                var taken = await Task.Run(() => Lists.Read(f.ListId, mustExist: false));
                var seen = await Task.Run(() => Lists.Read(Lists.Seen(f.ListId), mustExist: true));
                if (taken is null || seen is null) { f.Problem = "couldn’t read which videos you’ve seen"; f.Checked = now - 23 * 3600; continue; }
                // With 0.4.0 the memory also took in what a look had queued, arrived or not. Once, what its rows asked for and
                // never got is taken out of it again.
                if (!f.Mended)
                {
                    var asked = Items.Where(i => !i.Gone).Select(i => i.Req).Concat(older.Select(o => o.Req)).Where(r => r.Followed && r.ListId == f.ListId)
                        .SelectMany(r => r.Ids ?? []).Where(id => !taken.Contains(id)).ToHashSet();
                    if (asked.Count > 0 && !await Task.Run(() => Lists.Forget(Lists.Seen(f.ListId), asked))) { f.Problem = "couldn’t save which videos you’ve seen"; f.Checked = now - 23 * 3600; continue; }
                    seen.ExceptWith(asked); f.Mended = true;
                    if (!Live(f)) continue;
                }
                // A whole-list download of it still to finish (waiting, paused, not yet shown) takes every new video
                // itself; this look waits for it.
                var pending = Items.Where(i => !i.Gone && i.State is not (ItemState.Done or ItemState.Failed)).Select(i => i.Req)
                    .Concat(older.Where(o => (ItemState)o.State is not (ItemState.Done or ItemState.Failed)).Select(o => o.Req)).Where(r => r.ListId == f.ListId).ToList();
                // One that did not work, or was just taken off, can still be tried again or brought back: it counts too.
                var others = Items.Where(i => i.State != ItemState.Done).Select(i => i.Req).Concat(older.Where(o => (ItemState)o.State == ItemState.Failed).Select(o => o.Req))
                    .Concat(undo.SelectMany(u => u.Group?.Select(g => g.Item) ?? (u.Item is { } one ? [one] : [])).Where(i => i.State != ItemState.Done).Select(i => i.Req))
                    .Where(r => r.ListId == f.ListId).ToList();
                if (pending.Any(r => r.Ids is null)) { f.Checked = now - 23 * 3600; continue; }
                if (others.Any(r => r.Ids is null)) { f.Problem = "waiting for a download of it that didn’t finish"; f.Checked = now - 23 * 3600; continue; }
                var fresh = read.Entries.Select(e => e.Id).Where(id => id.Length > 0 && !taken.Contains(id) && !seen.Contains(id)).Distinct().ToList();
                // Already waiting from an earlier look (not yet taken): not queued twice.
                // Nor is what a failed row still holds (its Try again is for that), or one just taken off that Undo can bring
                // back. What has been asked for often enough is let be.
                var held = pending.Concat(others).SelectMany(r => r.Ids!).ToHashSet();
                foreach (string id in f.Tries.Keys.Where(taken.Contains).ToArray()) f.Tries.Remove(id);
                fresh.RemoveAll(id => held.Contains(id) || f.Tries.GetValueOrDefault(id) >= Follow.Most);
                if (!Live(f)) continue;
                f.Checked = now; f.LastNew = fresh.Count; f.Problem = null;
                if (read.Title.Length > 0) f.Title = read.Title;
                if (fresh.Count == 0) continue;
                // The row is in the list and on disk before its videos count as seen: a crash in between queues them
                // again next time instead of losing them. It picks the videos by their ids alone: places in a list shift.
                // All of a look's rows go in together, with nothing awaited between the last check and them.
                var rows = new List<DownloadItem>();
                foreach (var batch in Engine.Batches(fresh))
                {
                    var req = new Request
                    {
                        Url = f.Url, Height = f.Height, Type = f.Type, Dir = f.Dir, Subs = f.Subs, SubLang = f.SubLang, Quality = f.Quality, Names = f.Names,
                        Playlist = true, ListId = f.ListId, Adding = true, AddTo = Lists.Folder(f.ListId, f.Dir), Followed = true, Marked = true, Ids = batch,
                    };
                    var item = new DownloadItem { Req = req, Label = f.Label, Title = f.Title + (batch.Length == 1 ? ": 1 new" : $": {batch.Length} new") };
                    item.State = ItemState.Queued;
                    Add(item); rows.Add(item);
                }
                ListChanged();
                // Counted with the rows, in one write. They are not marked as seen: a video is done with when it has landed.
                foreach (string id in fresh) f.Tries[id] = f.Tries.GetValueOrDefault(id) + 1;
                SaveNow();
                news.Add((f.Title, fresh.Count));
                Pump();
                // The picture last, off the way of everything else (it has its own deadline).
                if (read.ThumbUrl.Length > 0 && await Thumbs.FetchAsync(read.ThumbUrl, cts.Token) is { } picture)
                {
                    // One row's picture: rows do not share one, since each lets go of its own.
                    if (rows[0].Gone) picture.Dispose(); else { rows[0].Thumb = picture; Thumbs.Keep(picture, rows[0].Id); }
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
        finally
        {
            lookingNow = false; if (looking == cts) looking = null;
            if (!closing) { FollowList(); SaveSoon(); FreshenDaily(); }   // an engine update put off for the look can go in now
        }
        if (news.Count > 0 && !closing)
        {
            int all = news.Sum(n => n.Count);
            Followed?.Invoke(news.Count == 1 ? $"{all} new from {news[0].Title}" : $"{all} new from {news.Count} lists", "The Grabber is downloading them");
        }
    }

    // ---- keeping -------------------------------------------------------------------------------------------------

    public void SaveSoon() { if (closing) return; saver.Stop(); saver.Start(); }

    private static SavedItem ToSaved(DownloadItem i) => new()
    {
        Id = i.Id, Title = i.Title, Label = i.Label, File = i.File, Error = i.Error, Bytes = i.Bytes, State = (int)i.State, Fraction = i.Fraction,
        When = new DateTimeOffset(i.When).ToUnixTimeSeconds(), Req = i.Req,
    };

    /// <summary>Whether the last write of the list and settings worked.</summary>
    public bool SavedOk { get; private set; } = true;

    public bool SaveNow()
    {
        // History has a limit; work in hand does not. Finished and failed rows past the limit leave the list, the
        // screen and the disk (their small pictures) together. Anything unfinished is always kept.
        int before = GrabbedCount;
        var live = Items.Where(i => !i.Gone).ToList();
        int room = Keep;
        var keep = new List<SavedItem>(Math.Min(live.Count + older.Count, Keep + 8));
        foreach (var item in live)
        {
            bool ended = item.State is ItemState.Done or ItemState.Failed;
            if (ended && room <= 0)
            {
                Items.Remove(item); Engine.TryDelete(Thumbs.PathFor(item.Id));
                if (item.State == ItemState.Failed) Clean(item);   // whatever it had half-made goes with it
                if (item.Thumb is { } picture && picture != Thumb) { item.Thumb = null; picture.Dispose(); }
                continue;
            }
            if (ended) room--;
            keep.Add(ToSaved(item));
        }
        var stay = new List<SavedItem>(older.Count);
        foreach (var s in older)
        {
            bool ended = (ItemState)s.State is ItemState.Done or ItemState.Failed;
            if (ended && room <= 0)
            {
                Engine.TryDelete(Thumbs.PathFor(s.Id));
                if ((ItemState)s.State == ItemState.Failed) Owe(s.Id, s.Req.Dir);   // paid at the next start
                continue;
            }
            if (ended) room--;
            keep.Add(s); stay.Add(s);
        }
        if (stay.Count != older.Count) { older.Clear(); older.AddRange(stay); Raise(nameof(HasOlder)); Raise(nameof(OlderText)); }
        if (keep.Count != before) ListChanged();
        saved.Items = keep;
        bool ok = Store.Save(saved);
        if (ok != SavedOk) { SavedOk = ok; Raise(nameof(SavedOk)); }
        return ok;
    }

    public void RememberSize(double width, double height) { saved.Width = width; saved.Height = height; }
    public (double Width, double Height) SavedSize => (saved.Width, saved.Height);

    /// <summary>
    /// On the way out: nothing new starts, every engine process is stopped (Windows also ends them with the app, see
    /// Jobs), and the list is written with the interrupted rows as they stand; they come back paused.
    /// </summary>
    public void Close()
    {
        followTimer.Stop(); signInTimer.Stop(); setupTimer.Stop(); looking?.Cancel();
        // Nothing can be taken back once the app is closed: every removal becomes final first, so its cleanup is in what is saved.
        foreach (var entry in undo.ToArray()) Forget(entry);
        closing = true;
        clock.Stop(); typing.Stop(); saver.Stop(); forgetter.Stop();
        reading?.Cancel(); fill?.Cancel(); fill = null;
        if (info?.InfoFile is { } file) Engine.TryDelete(file);
        foreach (var item in working) { item.StopFor ??= ItemState.Paused; Engine.Kill(item.Proc); }
        SaveNow();
    }
}

/// <summary>Thrown when a queued "only the new ones" has nothing left to take: it ends as done, with nothing run.</summary>
internal sealed class NothingLeft : Exception;

/// <summary>Small pictures for the rows: fetched once, shrunk, kept on disk beside the list.</summary>
public static class Thumbs
{
    public static string PathFor(string id) => Path.Combine(Engine.ThumbDir, id + ".jpg");

    public static async Task<Bitmap?> FetchAsync(string url, CancellationToken ct, HttpClient? by = null)
    {
        // A picture comes in 20 seconds or not at all, so a stalled one never holds anything up.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        ct = limit.Token;
        try
        {
            // A picture is small: anything past 8 MB is not one, and is not read.
            using var response = await (by ?? Net.Http).GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > 8 << 20) return null;
            await using var from = await response.Content.ReadAsStreamAsync(ct);
            using var into = new MemoryStream();
            var buffer = new byte[1 << 16]; int n;
            while ((n = await from.ReadAsync(buffer, ct)) > 0) { if (into.Length + n > 8 << 20) return null; into.Write(buffer, 0, n); }
            byte[] bytes = into.ToArray();
            return await Task.Run(() => { using var s = new MemoryStream(bytes); return Bitmap.DecodeToWidth(s, 336, BitmapInterpolationMode.MediumQuality); }, ct);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException or InvalidOperationException or ArgumentException or NotSupportedException) { return null; }
    }

    public static void Keep(Bitmap picture, string id) => _ = Task.Run(() =>
    {
        try { Directory.CreateDirectory(Engine.ThumbDir); picture.Save(PathFor(id), new JpegBitmapEncoderOptions { Quality = 86 }); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ObjectDisposedException) { }
    });

    public static Bitmap? Load(string id)
    {
        try { string p = PathFor(id); if (!File.Exists(p)) return null; using var s = File.OpenRead(p); return Bitmap.DecodeToWidth(s, 168, BitmapInterpolationMode.MediumQuality); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException) { return null; }
    }
}
