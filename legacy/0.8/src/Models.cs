using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia.Media.Imaging;

namespace Grabber;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }
    protected void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>One of the size tiles under a link.</summary>
public sealed class Choice : Observable
{
    private string label = ""; public string Label { get => label; set => Set(ref label, value); }
    public int Height { get; set; }
    /// <summary>What it is, and how big it would be, are known. (Not yet, on a card that is still being filled in.)</summary>
    private bool known = true, sized = true;
    public bool Known { get => known; set { if (Set(ref known, value)) Raise(nameof(Breathes)); } }
    public bool Breathes => !known && !Reveal.Still;
    public bool Sized { get => sized; set => Set(ref sized, value); }
    public long Bytes { get; set; }
    private string sub = ""; public string Sub { get => sub; set => Set(ref sub, value); }
    private bool isOn; public bool IsOn { get => isOn; set => Set(ref isOn, value); }
}

/// <summary>One video of a playlist, for picking which to take.</summary>
public sealed class Entry : Observable
{
    public int Number { get; init; }
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Length { get; init; } = "";
    private bool isOn = true; public bool IsOn { get => isOn; set => Set(ref isOn, value); }
}

public enum ItemState { Queued, Running, Finishing, Paused, Done, Failed }

/// <summary>One row of the Downloads list.</summary>
public sealed class DownloadItem : Observable
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public Request Req { get; init; } = new();
    public string Label { get; set; } = "";
    public DateTime When { get; set; } = DateTime.Now;
    public string? File { get; set; }
    public long Bytes { get; set; }
    public string? Error { get; set; }
    /// <summary>A link queued without being read first is shown by its address until the engine learns its name.</summary>
    public bool NeedsTitle;
    /// <summary>Canceled or removed: out of the queue and out of the saved list at once, even while its row folds away.</summary>
    public bool Gone;
    /// <summary>For a followed list's row taken off before its videos came: how often each had been asked for, for Undo.</summary>
    public Dictionary<string, int>? Asked;
    /// <summary>It failed for want of a sign-in, or because the sign-in could not be read: it goes again when that changes.</summary>
    public bool SignInFailed;
    /// <summary>It is being tried again because the sign-in changed.</summary>
    public bool SignInTry;
    /// <summary>The sign-in its run goes with, while it runs signed in.</summary>
    public string SignSource = "";
    /// <summary>Which choice of sign-in its run began with.</summary>
    public int SignInRound;
    public Follow? AskedOf;
    /// <summary>Counts the times the row has been taken off or put back, so a fold that was undone does not remove it.</summary>
    public int Leaving;
    /// <summary>The removal can no longer be undone: what the download had half-made is to be deleted.</summary>
    public bool Forgotten;
    /// <summary>How many clock ticks in a row the engine has had nothing left to download.</summary>
    public int Quiet;

    private string title = ""; public string Title { get => title; set => Set(ref title, value); }
    private string meta = ""; public string Meta { get => said is null ? meta : (Word.Length > 0 ? " · " : "") + said; private set { if (meta == value) return; meta = value; if (said is null) Raise(nameof(Meta)); } }
    /// <summary>Something just done with the row (its file copied), said in the place of its details for a moment.</summary>
    private string? said; private int saying;
    public void Say(string text)
    {
        int turn = ++saying; said = text; Raise(nameof(Meta));
        Avalonia.Threading.DispatcherTimer.RunOnce(() => { if (turn != saying) return; said = null; Raise(nameof(Meta)); }, TimeSpan.FromSeconds(5));
    }
    private string word = ""; public string Word { get => word; private set => Set(ref word, value); }
    private double fraction; public double Fraction { get => fraction; set { if (Set(ref fraction, value)) Raise(nameof(Bar)); } }
    private Bitmap? thumb; public Bitmap? Thumb { get => thumb; set => Set(ref thumb, value); }
    private bool shown; public bool Shown { get => shown; set => Set(ref shown, value); }
    /// <summary>The row fits what is typed in the list's search box (always, while it is empty).</summary>
    private bool hit = true; public bool Hit { get => hit; set => Set(ref hit, value); }
    /// <summary>A waiting row that is not first in line: it can be moved to the front.</summary>
    private bool canJump; public bool CanJump { get => canJump; private set => Set(ref canJump, value); }
    /// <summary>Its place among the waiting rows, 1 for next; 0 when it is not waiting.</summary>
    private int line;
    public void Line(int place)
    {
        line = place;
        CanJump = place > 1;
        if (state == ItemState.Queued && WaitNote is null) Meta = place <= 1 ? "Next in line" : $"Waiting, {Ordinal(place)} in line";
    }
    private static string Ordinal(int n) => n + (n % 100 is >= 11 and <= 13 ? "th" : (n % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" });
    private string first = "", second = "";
    public string First { get => first; private set => Set(ref first, value); }
    public string Second { get => second; private set => Set(ref second, value); }
    private bool isActive, isDone, isFailed, isUnsure, firstLoud, showPlay, showOpen, showFolder;
    private string crossText = "Cancel", folderText = "Show in folder";
    public string FolderText { get => folderText; private set => Set(ref folderText, value); }
    /// <summary>The first round button shows a play mark: Resume when paused, Play when finished as one file.</summary>
    public bool ShowPlay { get => showPlay; private set => Set(ref showPlay, value); }
    /// <summary>Finished as a folder (a list): the first button opens it.</summary>
    public bool ShowOpen { get => showOpen; private set => Set(ref showOpen, value); }
    /// <summary>Finished as one file: a folder button shows it in its folder.</summary>
    public bool ShowFolder { get => showFolder; private set => Set(ref showFolder, value); }
    /// <summary>What the cross does: Cancel while unfinished, otherwise it takes the row off the list (the file stays).</summary>
    public string CrossText { get => crossText; private set => Set(ref crossText, value); }
    /// <summary>The progress line shows.</summary>
    public bool IsActive { get => isActive; private set => Set(ref isActive, value); }
    public bool IsDone { get => isDone; private set => Set(ref isDone, value); }
    public bool IsFailed { get => isFailed; private set => Set(ref isFailed, value); }
    /// <summary>The first word is the thing to do next (Play, Resume, Try again), so it takes the color.</summary>
    public bool FirstLoud { get => firstLoud; private set => Set(ref firstLoud, value); }
    /// <summary>Working, with no way to say how far along: the whole line breathes instead of filling.</summary>
    public bool IsUnsure { get => isUnsure; private set { if (Set(ref isUnsure, value)) { Raise(nameof(Bar)); Raise(nameof(Breathes)); } } }
    public bool Breathes => isUnsure && !Reveal.Still;
    /// <summary>How much of the line is filled: all of it while there is no measure, otherwise the share done.</summary>
    public double Bar => isUnsure ? 1 : fraction;

    private ItemState state = ItemState.Queued;
    public ItemState State { get => state; set { state = value; Refresh(); } }

    // What the engine last said. Written by the reading thread, read by the window's clock a few times a second.
    private readonly object gate = new();
    private long fileDone, fileTotal, earlier, lastSample;
    public bool Reorderable => State is ItemState.Queued or ItemState.Paused;

    // A stalled transfer must not keep contributing its last speed indefinitely.
    internal (double Rate, long? Remaining) Transfer()
    {
        lock (gate)
        {
            bool running = State == ItemState.Running;
            double rate = running && cutAt < 0 && speed > 0 && double.IsFinite(speed) && Environment.TickCount64 - lastSample < 5000 ? speed : 0;
            if (Req.Playlist || IsList || count > 1 || Req.IsPart || State == ItemState.Finishing) return (rate, null);
            long size = Math.Max(Req.ExpectBytes, earlier + fileTotal);
            long left = size - earlier - fileDone;
            if (!running && Req.ExpectBytes > 0) left = (long)(Req.ExpectBytes * (1 - Fraction));
            return (rate, left > 0 ? left : null);
        }
    }
    private double speed;
    private int index, count;
    private string? nowTitle, announced, listName;
    private bool dirty;
    // A part fetched by the engine through ffmpeg: how far into the part it is, and how fast against playback.
    private double partAt, partPace;
    // A part cut here after a whole download: how far the cut is (below 0 while it has not started).
    private double cutAt = -1;
    private double speedSum; private int speedCount;
    private readonly List<(string Id, string Name)> taken = [];
    private string? lastFile;
    /// <summary>Each video the engine finished in this try, by id and file name, for remembering what a list has given.</summary>
    public (string Id, string Name)[] Taken { get { lock (gate) return [.. taken]; } }
    /// <summary>The usual speed while it downloaded, bytes a second (0 when it never said).</summary>
    public double UsualSpeed { get { lock (gate) return speedCount > 0 ? speedSum / speedCount : 0; } }
    /// <summary>Where finished videos' ids are noted for this download (in its working folder), while it runs.</summary>
    public volatile string? IdsPath;
    /// <summary>What a waiting row says instead of "Waiting for its turn" (the engine is being updated for it).</summary>
    public string? WaitNote;
    public Process? Proc;
    /// <summary>Set before the engine is stopped on purpose, so its exit is not read as a failure.</summary>
    public ItemState? StopFor;
    /// <summary>The last finished file the engine named, inside the working folder.</summary>
    public string? Announced { get { lock (gate) return announced; } }
    /// <summary>The link turned out to be a list of videos; its name, once the engine has said it.</summary>
    public string? ListName { get { lock (gate) return listName; } }
    /// <summary>How many videos the engine said there are (0 when it never did).</summary>
    public int Count { get { lock (gate) return count; } }
    public bool IsList { get { lock (gate) return count > 1 || listName is { Length: > 0 }; } }

    public void Feed(string line)
    {
        if (line.StartsWith(Engine.ProgressMark, StringComparison.Ordinal))
        {
            var p = line.Split('|');
            if (p.Length < 6) return;
            lock (gate)
            {
                long done = Long(p[2]), total = Long(p[3]); if (total == 0) total = Long(p[4]);
                lastSample = Environment.TickCount64;
                if (p[1] == "finished") { speed = 0; earlier += Math.Max(done, total); fileDone = fileTotal = 0; }
                else { fileDone = done; fileTotal = total; speed = double.TryParse(p[5], out var s) ? s : 0; if (speed > 0) { speedSum += speed; speedCount++; } }
                dirty = true;
            }
        }
        else if (line.StartsWith(Engine.TitleMark, StringComparison.Ordinal))
        {
            var p = line.Split('|', 4);
            if (p.Length < 4) return;
            string? name = Engine.Unquote(p[3]);
            lock (gate)
            {
                int.TryParse(p[1], out index); int.TryParse(p[2], out count); nowTitle = name;
                if (count > 1) { earlier = 0; fileDone = fileTotal = 0; }
                dirty = true;
            }
        }
        else if (line.StartsWith(Engine.ListMark, StringComparison.Ordinal))
        {
            string? name = Engine.Unquote(line[Engine.ListMark.Length..]);
            if (name is { Length: > 0 }) lock (gate) listName = name;
        }
        else if (line.StartsWith(Engine.FileMark, StringComparison.Ordinal))
        {
            string? path = Engine.Unquote(line[Engine.FileMark.Length..]);
            if (path is not null) lock (gate) { announced = path; lastFile = path; }
        }
        else if (line.StartsWith(Engine.IdMark, StringComparison.Ordinal))
        {
            string? id = Engine.Unquote(line[Engine.IdMark.Length..]);
            // The id is printed right after the file it belongs to.
            if (id is { Length: > 0 })
            {
                string? name;
                lock (gate) { name = lastFile is null ? null : Path.GetFileName(lastFile); if (name is not null) taken.Add((id, name)); lastFile = null; }
                // Into the working folder at once, so a crash or a pause later in the list cannot lose it.
                if (name is not null && IdsPath is { } ids) Engine.NoteIds(Path.GetDirectoryName(ids)!, [(id, name)]);
            }
        }
    }

    /// <summary>
    /// What ffmpeg says while it fetches a part for the engine ("... time=00:01:12.40 ... speed=1.87x ..."): how far
    /// into the part it is. It is the only measure there is in that mode; the byte count stays silent.
    /// </summary>
    public void FeedErr(string line)
    {
        int at = line.IndexOf("time=", StringComparison.Ordinal);
        if (at < 0 || !line.StartsWith("frame=", StringComparison.Ordinal) && !line.StartsWith("size=", StringComparison.Ordinal)) return;
        string clock = line[(at + 5)..].Split(' ', 2)[0];
        if (!TimeSpan.TryParse(clock, System.Globalization.CultureInfo.InvariantCulture, out var time)) return;
        double pace = 0;
        int sp = line.IndexOf("speed=", StringComparison.Ordinal);
        if (sp >= 0) double.TryParse(line[(sp + 6)..].Split('x', 2)[0].Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out pace);
        lock (gate) { partAt = time.TotalSeconds; partPace = pace; dirty = true; }
    }

    /// <summary>The cut of a part after a whole download has reached this share.</summary>
    public void CutTo(double share) { lock (gate) { cutAt = share; dirty = true; } }
    public bool Cutting { get { lock (gate) return cutAt >= 0; } }
    private static long Long(string s) => double.TryParse(s, out var d) ? (long)d : 0;

    /// <summary>Called on the window's thread: moves what the engine said onto the row.</summary>
    public void Tick()
    {
        if (state != ItemState.Running) return;
        long done, total, before; double rate, into, pace, cut; int at, of; string? name;
        lock (gate) { if (!dirty) return; dirty = false; done = fileDone; total = fileTotal; before = earlier; rate = speed; at = index; of = count; name = nowTitle; into = partAt; pace = partPace; cut = cutAt; }
        if (of <= 1 && name is { Length: > 0 } && NeedsTitle) { Title = name; NeedsTitle = false; }
        double part;
        double length = Req.PartLength;
        // A part downloaded whole: the bytes to come are the whole video's, not the part's.
        long expect = Req.Whole && Req.IsPart && Req.Length > 0 && length > 0 ? (long)(Req.ExpectBytes * Req.Length / length) : Req.ExpectBytes;
        long all = Math.Max(expect, before + total), have = before + done;
        // A part downloaded whole and cut here: one line for both, the download first, then the cut.
        double share = Req.Whole && Req.IsPart ? Math.Clamp(Req.CutShare, 0, 0.9) : 0;
        if (cut >= 0)
        {
            part = (1 - share) + share * cut;
            Meta = $"{part * 100:0}% · Cutting out the part";
        }
        else if (Req.IsPart && !Req.Whole && length > 0 && into > 0)
        {
            part = Math.Min(1, into / length);
            var text = $"{part * 100:0}% · {Words.Clock(into)} of {Words.Clock(length)}";
            if (pace > 0.05 && length > into) text += " · " + Words.Left((length - into) / pace);
            Meta = text;
        }
        else if (share > 0 && of <= 1 && all > 0)
        {
            double got = Math.Min(1, (double)have / all);
            part = (1 - share) * got;
            var text = $"{part * 100:0}% · {Words.Size(have)} of {Words.Size(all)}";
            if (rate > 0) text += $" · {Words.Size((long)rate)} a second";
            Meta = text;
        }
        else if (of > 1)
        {
            part = (at - 1 + (total > 0 ? (double)done / total : 0)) / of;
            Meta = $"Video {at} of {of} · {name}";
        }
        else if (all > 0)
        {
            part = Math.Min(1, (double)have / all);
            var text = $"{part * 100:0}% · {Words.Size(have)} of {Words.Size(all)}";
            if (rate > 0) { text += $" · {Words.Size((long)rate)} a second"; if (all > have) text += " · " + Words.Left((all - have) / rate); }
            Meta = text;
        }
        else { part = 0; Meta = have > 0 ? Words.Size(have) + " so far" : "Working"; }
        IsUnsure = part <= 0;
        if (part > 0) Fraction = Math.Min(part, 0.995);   // the last sliver is the finishing step
    }

    public void Refresh()
    {
        Raise(nameof(Reorderable));
        if (state != ItemState.Queued) { line = 0; CanJump = false; }
        IsActive = state is ItemState.Queued or ItemState.Running or ItemState.Finishing or ItemState.Paused;
        IsDone = state == ItemState.Done; IsFailed = state == ItemState.Failed;
        FirstLoud = state is ItemState.Done or ItemState.Failed or ItemState.Paused;

        IsUnsure = state is ItemState.Finishing || (state == ItemState.Running && Fraction <= 0);
        // A whole list ends up as a folder; there is nothing to "play", only to open.
        bool folder = state == ItemState.Done && File is { } path && Directory.Exists(path);
        ShowPlay = state == ItemState.Paused || state == ItemState.Done && !folder;
        // A list that did not all come: what did is a folder away, beside Try again.
        bool some = state == ItemState.Failed && Req.Playlist && File is not null;   // (whether it is still there is looked at when it is pressed)
        ShowOpen = folder; ShowFolder = state == ItemState.Done && !folder || some;
        FolderText = some ? "Open the folder" : "Show in folder";
        CrossText = state is ItemState.Done or ItemState.Failed ? "Clear from the list (your file stays)" : "Cancel";
        (First, Second) = state switch
        {
            ItemState.Done => folder ? ("Open folder", "Remove") : ("Play", "Show in folder"),
            ItemState.Failed => ("Try again", "Remove"),
            ItemState.Paused => ("Resume", "Cancel"),
            _ => ("Pause", "Cancel"),
        };
        Word = state switch { ItemState.Done => "Done", ItemState.Failed => (Req.Got?.Union(Req.Lent ?? []).Count() ?? 0) is not (> 0 and var got) ? "Didn’t work" : Req.Total > got ? $"{got} of {Req.Total} downloaded" : "Some are missing", _ => "" };
        switch (state)
        {
            case ItemState.Queued: Meta = WaitNote ?? (line > 1 ? $"Waiting, {Ordinal(line)} in line" : "Waiting for its turn"); break;
            case ItemState.Running: if (meta.Length == 0 || meta.StartsWith("Waiting", StringComparison.Ordinal) || meta.StartsWith("Paused", StringComparison.Ordinal) || meta.StartsWith("Finishing", StringComparison.Ordinal)) Meta = "Starting"; break;
            case ItemState.Finishing: Meta = "Finishing the file"; break;
            case ItemState.Paused: Meta = Fraction > 0 ? $"Paused at {Fraction * 100:0}%" : "Paused"; break;
            case ItemState.Done: Fraction = 1; Meta = " · " + string.Join(" · ", new[] { Label, Bytes > 0 ? Words.Size(Bytes) : "", Words.When(When) }.Where(s => s.Length > 0)); break;
            case ItemState.Failed: Meta = " · " + (Error ?? "The site didn’t say why"); break;
        }
    }

    /// <summary>The engine has finished every download it started and is now joining or converting.</summary>
    public bool AllDownloaded { get { lock (gate) return earlier > 0 && fileTotal == 0; } }
    /// <summary>More bytes arrived after the row said "finishing" (the sound follows the picture): it is downloading again.</summary>
    public bool Resumed { get { lock (gate) return dirty && (fileTotal > 0 || fileDone > 0); } }
    /// <summary>A fresh try starts its count over; the row keeps showing where it was until the engine reports.</summary>
    public void ResetProgress() { lock (gate) { fileDone = fileTotal = earlier = 0; speed = 0; dirty = false; announced = null; listName = null; index = count = 0; partAt = partPace = 0; cutAt = -1; speedSum = 0; speedCount = 0; taken.Clear(); lastFile = null; } }
}

/// <summary>Sizes, times and dates in plain words.</summary>
public static class Words
{
    public static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.0} GB",
        >= 10L << 20 => $"{bytes / (double)(1L << 20):0} MB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.#} MB",
        _ => $"{Math.Max(1, bytes >> 10)} KB",
    };
    public static string Left(double seconds) => seconds switch
    {
        < 60 => $"{Math.Max(1, (int)seconds)} sec left",
        < 3600 => $"{(int)(seconds / 60)} min left",
        _ => $"{(int)(seconds / 3600)} hr {(int)(seconds % 3600 / 60)} min left",
    };
    public static string Clock(double seconds)
    {
        int s = (int)Math.Round(seconds);
        return s >= 3600 ? $"{s / 3600}:{s % 3600 / 60:00}:{s % 60:00}" : $"{s / 60}:{s % 60:00}";
    }
    public static string Length(double seconds) => seconds switch
    {
        <= 0 => "",
        < 90 => $"{(int)seconds} sec",
        < 5400 => $"{(int)Math.Round(seconds / 60)} min",
        _ => $"{(int)(seconds / 3600)} hr {(int)(seconds % 3600 / 60)} min",
    };
    private static readonly string[] Months = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];
    public static string When(DateTime when)
    {
        var now = DateTime.Now; var ago = now - when;
        if (ago < TimeSpan.FromMinutes(1)) return "just now";
        if (ago < TimeSpan.FromHours(1)) return $"{(int)ago.TotalMinutes} min ago";
        if (when.Date == now.Date) return "today";
        if (when.Date == now.Date.AddDays(-1)) return "yesterday";
        return when.Year == now.Year ? $"{Months[when.Month - 1]} {when.Day}" : $"{Months[when.Month - 1]} {when.Day}, {when.Year}";
    }
    public static string Day(DateTime when) => when.Year == DateTime.Now.Year ? $"{Months[when.Month - 1]} {when.Day}" : $"{Months[when.Month - 1]} {when.Day}, {when.Year}";
    public static string Tall(int height) => height switch { >= 4320 => "8K", >= 2160 => "4K", _ => height + "p" };
}

public sealed class SavedItem
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Label { get; set; } = "";
    public string? File { get; set; }
    public string? Error { get; set; }
    public long Bytes { get; set; }
    public long When { get; set; }
    public int State { get; set; }
    public double Fraction { get; set; }
    public Request Req { get; set; } = new();
}

/// <summary>A list or channel that is followed: what to get of each new video, and when it was last looked at.</summary>
public sealed class Follow
{
    public string ListId { get; set; } = "";
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public int Height { get; set; }
    public string Label { get; set; } = "";
    public string Type { get; set; } = "mp4";
    public string Dir { get; set; } = "";
    public bool Subs { get; set; }
    public string SubLang { get; set; } = "en";
    public string Quality { get; set; } = "0";
    public string Names { get; set; } = "title";
    /// <summary>When it was last looked at (Unix seconds), and what that look found.</summary>
    public long Checked { get; set; }
    public int LastNew { get; set; }
    /// <summary>Why the last look found nothing (the list could not be read, its folder is gone), or null.</summary>
    public string? Problem { get; set; }
    /// <summary>How often each video that has not arrived yet was asked for. After Most tries it is let be.</summary>
    public Dictionary<string, int> Tries { get; set; } = [];
    public const int Most = 3;
    /// <summary>False for a list followed with 0.4.0, whose memory of what it held also took in videos it never got.</summary>
    public bool Mended { get; set; }
}

/// <summary>A followed list, as Settings shows it.</summary>
public sealed class FollowRow { public Follow Of { get; init; } = new(); public string Title { get; init; } = ""; public string Detail { get; init; } = ""; }

public sealed class Saved
{
    public string? SaveDir { get; set; }
    public int Pref { get; set; } = 1080;
    public string VideoType { get; set; } = "mp4";
    public string AudioType { get; set; } = "mp3";
    /// <summary>MP3's quality: "0" for the best variable one, or a bitrate ("320K", "192K", "128K").</summary>
    public string Mp3Quality { get; set; } = "0";
    /// <summary>Where sound-only files go; "" for the same folder as videos.</summary>
    public string? SoundDir { get; set; }
    /// <summary>How files are named: "title", "channel" (Channel - Title) or "date" (2026-11-28 - Title).</summary>
    public string Names { get; set; } = "title";
    /// <summary>The subtitles language picked last, by its code ("en", "es").</summary>
    public string SubLang { get; set; } = "en";
    public string SubName { get; set; } = "English";
    /// <summary>Lists and channels whose new videos come in by themselves (see MainViewModel "following").</summary>
    public List<Follow> Follows { get; set; } = [];
    public bool Subs { get; set; }
    public bool Sponsors { get; set; }
    /// <summary>Where a sign-in comes from when a site asks for one (see Engine.SignIn).</summary>
    public string SignIn { get; set; } = "";
    /// <summary>Sites signed in to with a browser of the app's own (see OwnBrowser).</summary>
    public List<SignedIn> SignIns { get; set; } = [];
    /// <summary>The user's own browsers that have the extension ("my-chrome"), what they let it see ("my-chrome|reddit.com"), and the sites switched off in Settings (see MyBrowser).</summary>
    public List<string> MyBrowsers { get; set; } = [];
    public List<string> MyMaySee { get; set; } = [];
    public Dictionary<string, string> MyProfiles { get; set; } = [];
    public List<string> MyOff { get; set; } = [];
    /// <summary>A separate sign-in window was chosen in Settings, by name: it is then what is offered.</summary>
    public bool Separate { get; set; }
    /// <summary>When the app last looked for a newer yt-dlp (it looks once a day).</summary>
    public long EngineChecked { get; set; }
    /// <summary>When the app last looked for a newer version of itself (it looks once a day).</summary>
    public long AppChecked { get; set; }
    /// <summary>Working folders of canceled downloads still to be removed, as "id|folder" (see MainViewModel.Owe).</summary>
    public List<string> Cleanup { get; set; } = [];
    /// <summary>Lists (by their id) for which only the videos not taken before are wanted.</summary>
    public List<string> NewOnly { get; set; } = [];
    /// <summary>How many downloads run at once.</summary>
    public int AtOnce { get; set; } = 3;
    /// <summary>The most one download may take of the line ("5M"), or "" for no limit.</summary>
    public string RateLimit { get; set; } = "";
    /// <summary>When the app last looked at deno and ffmpeg (once a day, and only when nothing is running).</summary>
    public long HelpersChecked { get; set; }
    /// <summary>How fast whole downloads have come in lately, bytes a second (0 = not known yet).</summary>
    public double LineSpeed { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public List<SavedItem> Items { get; set; } = [];
}

[JsonSourceGenerationOptions(WriteIndented = false, RespectNullableAnnotations = true)]
[JsonSerializable(typeof(Saved))]
[JsonSerializable(typeof(Follow))]
[JsonSerializable(typeof(SignedIn))]
internal sealed partial class SavedJson : JsonSerializerContext;

/// <summary>
/// Which videos of each playlist or channel have been taken, one small file per list (video ids, one to a line), so
/// "Only the new ones" can leave out what is already there. The ids are written only once a download was delivered.
/// </summary>
public static class Lists
{
    public static readonly string Dir = Path.Combine(Engine.DataDir, "lists");
    private static readonly object one = new();
    /// <summary>One file per list, named by a hash of its whole id (ids that differ only in case stay apart); the id itself is the first line.</summary>
    private static string FileFor(string listId, string ext = ".txt") =>
        Path.Combine(Dir, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(listId)))[..32].ToLowerInvariant() + ext);

    /// <summary>A list's memory read whole, or null when it could not be (or, with mustExist, when it is not there).</summary>
    public static HashSet<string>? Read(string listId, bool mustExist)
    {
        if (Store.Off) return [];
        var ids = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            string file = FileFor(listId);
            if (!System.IO.File.Exists(file)) return mustExist ? null : ids;
            foreach (string line in System.IO.File.ReadLines(file)) if (line.Trim() is { Length: > 0 } id && !id.StartsWith('#')) ids.Add(id);
            return ids;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public static HashSet<string> Taken(string? listId)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(listId) || Store.Off) return ids;
        try { foreach (string line in System.IO.File.ReadLines(FileFor(listId))) if (line.Trim() is { Length: > 0 } id && !id.StartsWith('#')) ids.Add(id); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return ids;
    }

    /// <summary>Notes ids for a list. False when they could not be written.</summary>
    public static bool Add(string? listId, IEnumerable<string> ids)
    {
        if (string.IsNullOrEmpty(listId) || Store.Off) return !string.IsNullOrEmpty(listId);
        lock (one)
            try
            {
                var have = Taken(listId);
                var fresh = ids.Where(id => id.Length > 0 && have.Add(id)).ToList();
                if (fresh.Count == 0) return true;
                Directory.CreateDirectory(Dir);
                string file = FileFor(listId);
                if (!System.IO.File.Exists(file)) fresh.Insert(0, "# " + listId);
                System.IO.File.AppendAllLines(file, fresh);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>A list's memory made anew with just these ids, in one step. False when it could not be written.</summary>
    public static bool Replace(string listId, IEnumerable<string> ids)
    {
        if (Store.Off) return true;
        lock (one)
            try
            {
                Directory.CreateDirectory(Dir);
                string file = FileFor(listId), part = file + ".part";
                System.IO.File.WriteAllLines(part, ids.Where(id => id.Length > 0).Distinct().Prepend("# " + listId));
                System.IO.File.Move(part, file, true);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Takes ids out of a list's memory, all or none of them. False when it could not be rewritten.</summary>
    public static bool Forget(string listId, IEnumerable<string> ids)
    {
        if (Store.Off) return true;
        lock (one)
            try
            {
                string file = FileFor(listId), part = file + ".part";
                var gone = ids.ToHashSet(StringComparer.Ordinal);
                System.IO.File.WriteAllLines(part, System.IO.File.ReadAllLines(file).Where(l => !gone.Contains(l.Trim())));
                System.IO.File.Move(part, file, true);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>The name under which the ids a followed list held when it was followed (and each later look) are kept.</summary>
    public static string Seen(string listId) => "seen|" + listId;

    /// <summary>The folder this list's videos went to last time in this save folder, or null. (One for each save folder.)</summary>
    public static string? Folder(string? listId, string saveDir)
    {
        if (string.IsNullOrEmpty(listId) || Store.Off) return null;
        try { return System.IO.File.ReadAllText(FileFor(listId + "|" + Path.GetFullPath(saveDir).TrimEnd('\\').ToLowerInvariant(), ".folder")).Trim() is { Length: > 0 } dir ? dir : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }
    public static void SetFolder(string? listId, string saveDir, string folder)
    {
        if (string.IsNullOrEmpty(listId) || Store.Off) return;
        lock (one)
            try { Directory.CreateDirectory(Dir); System.IO.File.WriteAllText(FileFor(listId + "|" + Path.GetFullPath(saveDir).TrimEnd('\\').ToLowerInvariant(), ".folder"), folder); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
    }
}

public static class Store
{
    private static readonly string FilePath = Path.Combine(Engine.DataDir, "state.json");
    /// <summary>Pictures of the app for checking it never read or write the real list.</summary>
    public static bool Off;

    private static readonly string Backup = FilePath + ".bak";

    private static Saved Read(string path)
    {
        using var stream = File.OpenRead(path);
        var data = JsonSerializer.Deserialize(stream, SavedJson.Default.Saved) ?? throw new JsonException();
        // Nullable annotations cover properties, but not the elements of collections.
        if (data.Items.Any(i => i is null || !Enum.IsDefined((ItemState)i.State)
                || i.When < DateTimeOffset.MinValue.ToUnixTimeSeconds() || i.When > DateTimeOffset.MaxValue.ToUnixTimeSeconds())
            || data.SignIns.Contains(null!) || data.Follows.Contains(null!) || data.Cleanup.Contains(null!)
            || data.MyBrowsers.Contains(null!) || data.MyMaySee.Contains(null!) || data.MyOff.Contains(null!)
            || data.MyProfiles.ContainsValue(null!) || data.NewOnly.Contains(null!))
            throw new JsonException();
        return data;
    }

    // Never turn an access failure into an empty session. Closing it would overwrite the real list.
    public static Saved Load(Func<string, bool>? confirm = null)
    {
        if (Off) return new Saved();
        bool damaged = false;
        try { return Read(FilePath); }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { return new Saved(); }
        catch (JsonException) { damaged = true; }

        Saved? previous = null;
        try { previous = Read(Backup); }
        catch (FileNotFoundException) when (!damaged) { return new Saved(); }
        catch (Exception e) when (e is FileNotFoundException or JsonException) { }
        string action = previous is null ? "Start with an empty list and default settings?" :
            "Restore the previous backup? Changes since that save may be missing.";
        string reason = damaged ? "The list and settings are damaged. The original will be kept in " + Engine.DataDir + "." :
            "The list and settings are missing.";
        if (confirm?.Invoke(reason + "\n\n" + action) != true) throw new OperationCanceledException();
        if (damaged) File.Move(FilePath, FilePath + ".damaged-" + Guid.NewGuid().ToString("N"));
        return previous ?? new Saved();
    }

    /// <summary>Writes the list and settings. False when they could not be written (a full drive, a folder that refuses).</summary>
    public static bool Save(Saved saved)
    {
        if (Off) return true;
        try
        {
            Directory.CreateDirectory(Engine.DataDir);
            string part = FilePath + ".part";
            using (var s = System.IO.File.Create(part)) JsonSerializer.Serialize(s, saved, SavedJson.Default.Saved);
            if (File.Exists(FilePath)) File.Replace(part, FilePath, Backup);
            else File.Move(part, FilePath);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
