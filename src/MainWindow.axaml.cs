using Avalonia.Media;
using Avalonia.VisualTree;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace Grabber;

public partial class MainWindow : Window
{
    private readonly MainViewModel vm = new();

    public MainWindow()
    {
        InitializeComponent();
        DataContext = vm;
        // A check or a picture of the app opens behind whatever the person at the PC is doing, and takes no typing from them.
        if (Demo.On || Demo.Checking) ShowActivated = false;
        Boot();
        // The window is as tall as what is in it: short with only the name and the box, growing as a link's card or
        // the list of downloads eases in (it follows them frame by frame), up to nearly the height of the screen, past
        // which the page scrolls. Only the width is the user's to set, and only that is remembered.
        var (w, _) = vm.SavedSize;
        if (w >= MinWidth) Width = w;
        Place();
        vm.PropertyChanged += (_, e) =>
        {
            // A drag of the window's edge switches the fitting off; the next change on screen switches it back on.
            if (e.PropertyName is nameof(MainViewModel.HasLink) or nameof(MainViewModel.HasInfo) or nameof(MainViewModel.HasItems) or nameof(MainViewModel.More) or nameof(MainViewModel.Picking) or nameof(MainViewModel.HasError) or nameof(MainViewModel.HasUndoNote))
                if (WindowState == WindowState.Normal && SizeToContent != SizeToContent.Height) SizeToContent = SizeToContent.Height;
        };
        SizeChanged += (_, _) => KeepOnScreen();
        if (Reveal.Still) Classes.Add("still");
        Activated += async (_, _) => { Notice.Hide(Handle); await LookAtClipboard(); };
        // A link dragged from a browser can be dropped anywhere on the window.
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, (_, e) => { bool text = e.DataTransfer.Contains(DataFormat.Text); e.DragEffects = text ? DragDropEffects.Copy : DragDropEffects.None; LinkCard.Classes.Set("drop", text); });
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => LinkCard.Classes.Set("drop", false));
        AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            LinkCard.Classes.Set("drop", false);
            // Only links are taken: dropping an ordinary sentence leaves what is in the box alone.
            if (e.DataTransfer.TryGetText() is { Length: > 0 } text && MainViewModel.Links(text) is { Length: > 0 } links) { vm.LinkText = string.Join(' ', links); Activate(); LinkBox.Focus(); }
        });
        vm.Progress += share => { lastShare = share; Hook(); Taskbar.Set(Handle, share); };
        vm.Ended += (title, text) =>
        {
            // Said only when the window is not the one in front, and never during a check.
            bool test = Environment.GetEnvironmentVariable("GRAB_NOTICE") is { Length: > 0 };   // a check asking to see the notice
            if (((IsActive || Demo.Checking) && !test) || Demo.On || Handle == 0) return;
            Hook();
            // Each notice has its own number, so this one's timer cannot take down a later one.
            int mine = Notice.Show(Handle, title, text);
            DispatcherTimer.RunOnce(() => Notice.Hide(Handle, mine), TimeSpan.FromSeconds(12));
        };
        Opened += (_, _) =>
        {
            LinkBox.Focus();
            Dispatcher.UIThread.Post(() => { vm.LoadThumbs(); Program.Mark("ready"); Demo.Run(this, vm); }, DispatcherPriority.Background);
            // Well after the window is up and usable, so it costs the start nothing.
            DispatcherTimer.RunOnce(() => { vm.FreshenDaily(); vm.UpdateDaily(); }, TimeSpan.FromSeconds(4));
        };
        // A newer version that is downloaded goes in as the app closes; "Restart now" also opens the app again after.
        // Only after the list has been written for the last time, and only if that worked: otherwise the version waits
        // for the next close, and nothing is lost.
        bool restart = false;
        vm.RestartWanted += () => { restart = true; Close(); };
        Closed += (_, _) => { if (vm.SavedOk) Updates.ApplyOnExit(restart); };
        Closing += (_, _) => { Notice.Hide(Handle); Notice.Release(); Taskbar.Set(Handle, null); Taskbar.Release(); if (WindowState == WindowState.Normal) vm.RememberSize(Width, Height); vm.Close(); };
        AddHandler(KeyDownEvent, KeysDown, RoutingStrategies.Tunnel);
    }

    /// <summary>
    /// A start with no flash. Windows shows a new window before the app has drawn anything in it, as a plain white
    /// box (filmed: 5 frames, 83 ms). So the window is kept out of sight (Windows' "cloak", which still lets it be
    /// drawn) until its first frame is ready, then shown already dark and whole; the content then eases up out of the
    /// dark as the veil over it fades. With Windows' animations off, it simply appears. Pictures of the app skip all of this.
    /// </summary>
    private void Boot()
    {
        nint handle = Handle;
        if (Demo.On && Demo.Shot is not null || handle == 0) { Veil.IsVisible = false; return; }
        Native.DarkFrame(handle);
        bool hidden = Native.Cloak(handle, true);
        bool shown = false;
        void Show()
        {
            if (shown) return;
            shown = true;
            if (hidden) Native.Cloak(handle, false);
            if (Reveal.Still) { Veil.IsVisible = false; return; }
            // One frame with the veil in place after the window is in view, then it fades.
            RequestAnimationFrame(_ =>
            {
                Veil.Classes.Add("gone");
                DispatcherTimer.RunOnce(() => Veil.IsVisible = false, TimeSpan.FromMilliseconds(360));
            });
        }
        // Shown only once a frame has really been drawn (the renderer says so) and Windows has put it on screen.
        // Two, in fact: the window fits itself to its contents just after the first. (Counting frame callbacks was
        // not enough: one start in three still showed a white frame.)
        Opened += async (_, _) =>
        {
            try
            {
                if (Avalonia.Rendering.Composition.ElementComposition.GetElementVisual(this)?.Compositor is { } compositor)
                    for (int i = 0; i < 2; i++) await compositor.RequestCompositionBatchCommitAsync().Rendered;
            }
            catch (Exception e) when (e is InvalidOperationException or OperationCanceledException) { }
            Native.Flush();
            Show();
        };
        // Whatever happens, the window is never left out of sight.
        DispatcherTimer.RunOnce(Show, TimeSpan.FromSeconds(1.5));
    }

    /// <summary>
    /// Where the window opens: centered left to right, and at the height where the window would sit centered once it has
    /// grown. So the short window appears a little above the middle and grows down into it, instead of toward the edge.
    /// </summary>
    private void Place()
    {
        if (Screens.Primary is not { } screen) { WindowStartupLocation = WindowStartupLocation.CenterScreen; return; }
        var area = screen.WorkingArea; double scale = screen.Scaling;
        MaxHeight = Math.Max(MinHeight, area.Height / scale - 48);
        int x = area.X + (int)((area.Width - Width * scale) / 2);
        int y = area.Y + (int)Math.Max(24 * scale, (area.Height - 760 * scale) / 2);
        Position = new PixelPoint(x, y);
    }

    /// <summary>If growing would push the bottom off the screen, the window moves up just enough.</summary>
    private void KeepOnScreen()
    {
        if (WindowState != WindowState.Normal || Screens.ScreenFromWindow(this) is not { } screen) return;
        var area = screen.WorkingArea;
        MaxHeight = Math.Max(MinHeight, area.Height / screen.Scaling - 48);
        int bottom = Position.Y + (int)(Bounds.Height * screen.Scaling), over = bottom - (area.Y + area.Height - (int)(12 * screen.Scaling));
        if (over > 0) Position = new PixelPoint(Position.X, Math.Max(area.Y, Position.Y - over));
    }

    private bool hooked;
    private double? lastShare;
    private void Hook() { if (!hooked && Handle != 0) { hooked = true; Win32Properties.AddWndProcHookCallback(this, NoticeHook); } }
    private nint Handle => TryGetPlatformHandle() is { HandleDescriptor: "HWND" } handle ? handle.Handle : 0;

    /// <summary>A click on the "finished" notice brings the window forward.</summary>
    private nint NoticeHook(nint hwnd, uint message, nint wParam, nint lParam, ref bool handled)
    {
        // Explorer made the taskbar button anew (it restarted): the progress line has to be drawn again.
        if (message == Taskbar.Created) { Taskbar.Release(); Taskbar.Set(hwnd, lastShare); return 0; }
        if (message != Notice.Message) return 0;
        handled = true;
        if (Notice.IsClick(lParam)) { Notice.Hide(hwnd); if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal; Activate(); }
        else if (Notice.IsGone(lParam)) Notice.Hide(hwnd);
        return 0;
    }

    private async Task LookAtClipboard()
    {
        if (Demo.On) return;
        try { vm.SeeClipboard(Clipboard is { } clipboard ? await clipboard.TryGetTextAsync() : null); }
        catch (Exception e) when (e is InvalidOperationException or TimeoutException or System.Runtime.InteropServices.COMException) { vm.SeeClipboard(null); }
    }

    private async void KeysDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && settingsOpen) { ShowSettings(false); e.Handled = true; }
        // While Settings is open the screen behind it takes no shortcuts: no paste into the box, no Enter to download.
        else if (settingsOpen) { if (e.Key is Key.Enter && LinkBox.IsFocused || (e.Key is Key.V or Key.Z) && e.KeyModifiers == KeyModifiers.Control) e.Handled = true; }
        else if (e.Key == Key.Escape && vm.HasText) { vm.Clear(); LinkBox.Focus(); e.Handled = true; }
        else if (e.Key == Key.Enter && vm.HasInfo && LinkBox.IsFocused) { vm.Download(); e.Handled = true; }
        // Ctrl+Z belongs to the link box while there is text being worked on in it; otherwise it takes back the last
        // thing removed (a cleared link, a row taken off the list, a canceled download).
        else if (e.Key == Key.Z && e.KeyModifiers == KeyModifiers.Control && vm.CanUndo && !(LinkBox.IsFocused && vm.HasText)) { e.Handled = true; UndoLast(); }
        else if (e.Key == Key.V && e.KeyModifiers == KeyModifiers.Control)
        {
            // Ctrl+V anywhere in the window lands in the link box. Several links on separate lines are kept apart
            // (a one-line box would otherwise run them together).
            e.Handled = true;
            if (Clipboard is { } clipboard && await clipboard.TryGetTextAsync() is { Length: > 0 } text)
            {
                vm.LinkText = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                LinkBox.Focus(); LinkBox.CaretIndex = vm.LinkText.Length;
            }
        }
    }

    private void MinimizeClick(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void MaximizeClick(object? sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void CloseClick(object? sender, RoutedEventArgs e) => Close();
    private void ClearClick(object? sender, RoutedEventArgs e) { vm.Clear(); LinkBox.Focus(); }
    private void UndoClick(object? sender, RoutedEventArgs e) => UndoLast();
    private void UndoLast() { if (vm.Undo()) { LinkBox.Focus(); LinkBox.CaretIndex = vm.LinkText.Length; } }
    private void UseClipClick(object? sender, RoutedEventArgs e) => vm.UseClipboard();
    private async void GetEngineClick(object? sender, RoutedEventArgs e) => await vm.GetEngine();
    private void ChoiceClick(object? sender, RoutedEventArgs e) { if ((sender as Control)?.DataContext is Choice choice) vm.Pick(choice); }
    private void MoreClick(object? sender, RoutedEventArgs e) => vm.More = !vm.More;
    private void PickClick(object? sender, RoutedEventArgs e) => vm.Picking = !vm.Picking;
    private void PickAllClick(object? sender, RoutedEventArgs e) => vm.PickAll(true);
    private void PickNoneClick(object? sender, RoutedEventArgs e) => vm.PickAll(false);
    private void EntryClick(object? sender, RoutedEventArgs e) { if ((sender as Control)?.DataContext is Entry entry) vm.Toggle(entry); }

    private void SignInClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control anchor) return;
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        foreach (string option in MainViewModel.SignInOptions)
        {
            var entry = new MenuItem { Header = option };
            entry.Click += async (_, _) =>
            {
                if (option == "Off") vm.SetSignIn("");
                else if (option != "A cookies file") vm.SetSignIn(option.ToLowerInvariant());
                else
                {
                    var picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Choose a cookies file (Netscape format)", AllowMultiple = false, FileTypeFilter = [new FilePickerFileType("Cookies file") { Patterns = ["*.txt"] }] });
                    if (picked.FirstOrDefault()?.TryGetLocalPath() is { Length: > 0 } path) vm.SetSignIn("file:" + path);
                }
            };
            menu.Items.Add(entry);
        }
        menu.ShowAt(anchor);
    }
    private void TryAllClick(object? sender, RoutedEventArgs e) => vm.TryAllAgain();
    private void ClearAllClick(object? sender, RoutedEventArgs e) => vm.ClearEnded();
    private void FolderClick(object? sender, RoutedEventArgs e) { if ((sender as Control)?.DataContext is DownloadItem item) vm.ShowInFolder(item); }
    private void AtOnceClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control anchor) return;
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        foreach (int count in MainViewModel.AtOnceOptions)
        {
            var entry = new MenuItem { Header = count == 1 ? "One at a time" : $"{count} at a time" };
            entry.Click += (_, _) => vm.SetAtOnce(count);
            menu.Items.Add(entry);
        }
        menu.ShowAt(anchor);
    }
    private void RateClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control anchor) return;
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        foreach (var (label, value) in MainViewModel.RateOptions)
        {
            var entry = new MenuItem { Header = label };
            entry.Click += (_, _) => vm.SetRate(value);
            menu.Items.Add(entry);
        }
        menu.ShowAt(anchor);
    }
    private void DownloadClick(object? sender, RoutedEventArgs e) { vm.Download(); Scroller.Offset = default; }
    private void OlderClick(object? sender, RoutedEventArgs e) => vm.ShowOlder();
    private void FirstClick(object? sender, RoutedEventArgs e) { if ((sender as Control)?.DataContext is DownloadItem item) vm.First(item); }
    private void SecondClick(object? sender, RoutedEventArgs e) { if ((sender as Control)?.DataContext is DownloadItem item) vm.Second(item); }
    private void RemoveClick(object? sender, RoutedEventArgs e) { if ((sender as Control)?.DataContext is DownloadItem item) vm.Remove(item); }
    private void CopyLinkClick(object? sender, RoutedEventArgs e) { if ((sender as Control)?.DataContext is DownloadItem item && Clipboard is { } clipboard) _ = clipboard.SetTextAsync(item.Req.Url); }
    private void OpenSaveDirClick(object? sender, RoutedEventArgs e) => vm.OpenSaveDir();
    private bool settingsOpen;
    private void SettingsClick(object? sender, RoutedEventArgs e) => ShowSettings(!settingsOpen);
    private void ScrimPressed(object? sender, PointerPressedEventArgs e) { ShowSettings(false); e.Handled = true; }

    /// <summary>Eases the Settings panel in or out. It is always part of the window; only its look changes, so both ways are a glide.</summary>
    internal async void ShowSettings(bool open)
    {
        if (settingsOpen == open) return;
        settingsOpen = open;
        Scrim.Classes.Set("open", open); Sheet.Classes.Set("open", open); SettingsLink.Classes.Set("open", open);
        // Closed, the panel is only see-through, so it is switched off as well: Tab must not land on words nobody can
        // see. It is switched off once it has faded, so the fade does not show it grayed. Open, Tab stays inside it.
        if (!open)
        {
            LinkBox.Focus();
            // The rows leave the layout too, so a short window goes back to its own height.
            DispatcherTimer.RunOnce(() => { if (!settingsOpen) { Sheet.IsEnabled = false; SheetRows.IsVisible = false; } }, TimeSpan.FromMilliseconds(Reveal.Still ? 0 : 240));
            return;
        }
        // Made on first open, then kept: the rows are ready before the panel starts to ease in.
        if (SheetRows.Content is null && Resources["SettingsRows"] is Avalonia.Controls.Templates.IDataTemplate rows) SheetRows.Content = rows.Build(vm);
        SheetRows.IsVisible = true;
        Sheet.IsEnabled = true;
        SheetClose.Focus();
        vm.ReadApp();
        if (!Demo.On) await vm.ReadEngine();
    }
    private async void UpdateEngineClick(object? sender, RoutedEventArgs e) => await vm.UpdateEngine();
    private async void AppClick(object? sender, RoutedEventArgs e) => await vm.AppAction();

    private async void ChangeDirClick(object? sender, RoutedEventArgs e)
    {
        var start = await StorageProvider.TryGetFolderFromPathAsync(vm.SaveDir);
        var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Where should downloads go?", AllowMultiple = false, SuggestedStartLocation = start });
        if (picked.FirstOrDefault()?.TryGetLocalPath() is { Length: > 0 } path) vm.SaveDir = path;
    }

    private void TypeClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control anchor) return;
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        string[] options = vm.TypeOptions;
        for (int i = 0; i < options.Length; i++)
        {
            int option = i;
            var entry = new MenuItem { Header = options[i] };
            entry.Click += (_, _) => vm.SetType(option);
            menu.Items.Add(entry);
        }
        menu.ShowAt(anchor);
    }
}

/// <summary>
/// Pictures of the app for checking its look: GRAB_DEMO names a made-up state (nothing is read from the web or the
/// real list), GRAB_SHOT a file to draw the window into before closing.
/// </summary>
internal static class Demo
{
    public static readonly string? State = Environment.GetEnvironmentVariable("GRAB_DEMO");
    public static readonly string? Shot = Environment.GetEnvironmentVariable("GRAB_SHOT");
    public static bool On => State is not null;
    /// <summary>A real-link check is running the app (see Check): no notices, no update of its own.</summary>
    public static readonly bool Checking = Environment.GetEnvironmentVariable("GRAB_AUTO") is { Length: > 0 } || Environment.GetEnvironmentVariable("GRAB_UPDATE") is { Length: > 0 };

    /// <summary>
    /// The whole path as a person takes it, on a real link: GRAB_AUTO is the link, GRAB_DIR where the file goes,
    /// GRAB_PICK a tile's name, GRAB_LOG where the timings are written. Run with GRAB_DATA set, so the real list is untouched.
    /// </summary>
    private static async void Check(MainWindow window, MainViewModel vm, string link)
    {
        string log = Environment.GetEnvironmentVariable("GRAB_LOG") ?? Path.Combine(Engine.DataDir, "check.log");
        void Note(string line) { try { File.AppendAllText(log, line + "\n"); } catch (IOException) { } }
        void Snap(string name)
        {
            if (Shot is null) return;
            using var picture = new RenderTargetBitmap(new PixelSize((int)window.ClientSize.Width, (int)window.ClientSize.Height), new Vector(96, 96));
            picture.Render(window); picture.Save(Shot.Replace(".png", "-" + name + ".png"), PngBitmapEncoderOptions.Default);
        }
        var watch = System.Diagnostics.Stopwatch.StartNew();
        if (Environment.GetEnvironmentVariable("GRAB_DIR") is { Length: > 0 } dir) vm.SaveDir = dir;
        vm.LinkText = link;
        while (!vm.HasInfo && !vm.HasError && watch.Elapsed < TimeSpan.FromSeconds(120)) await Task.Delay(25);
        // GRAB_GET=1: when a part of the engine is missing, take the "Get it" offer, as a person would.
        if (vm.HasError && vm.CanGet && Environment.GetEnvironmentVariable("GRAB_GET") is { Length: > 0 })
        {
            Note($"offered {watch.ElapsedMilliseconds} ms | {vm.Error}");
            var getting = vm.GetEngine();
            while (!getting.IsCompleted) { await Task.Delay(1000); if (watch.Elapsed.Seconds % 10 == 0) Note("  " + vm.Error); }
            Note($"got it {watch.ElapsedMilliseconds} ms");
            while (!vm.HasInfo && !vm.HasError && watch.Elapsed < TimeSpan.FromSeconds(600)) await Task.Delay(25);
        }
        Note($"read {watch.ElapsedMilliseconds} ms | {(vm.HasInfo ? $"{vm.Title} | {vm.Detail} | {string.Join(", ", vm.Choices.Select(c => c.Label + " " + c.Sub))} | {vm.GoNote}" : "ERROR " + vm.Error)}");
        await Task.Delay(1500); Snap("read");
        if (!vm.HasInfo) { window.Close(); return; }
        string? act = Environment.GetEnvironmentVariable("GRAB_ACT") is { Length: > 0 } a ? a : null;
        if (act == "undo")
        {
            // Clear the box as Escape does, then take it back as Ctrl+Z does: the link has to be read again and shown.
            vm.Clear(); Note($"cleared | text '{vm.LinkText}' | card {vm.HasInfo} | {vm.UndoNote} | can undo {vm.CanUndo}");
            await Task.Delay(900); Snap("cleared");
            bool text = vm.Undo(); var back = System.Diagnostics.Stopwatch.StartNew();
            while (!vm.HasInfo && !vm.HasError && back.Elapsed < TimeSpan.FromSeconds(120)) await Task.Delay(25);
            Note($"undid the clear | went to the box {text} | text back {vm.LinkText == link} | card {vm.HasInfo} | can undo {vm.CanUndo}");
            if (!vm.HasInfo) { window.Close(); return; }
        }
        if (Environment.GetEnvironmentVariable("GRAB_TYPE") is { Length: > 0 } type && Array.IndexOf(vm.TypeOptions, vm.TypeOptions.FirstOrDefault(o => o.Contains(type, StringComparison.OrdinalIgnoreCase))) is >= 0 and var option) { vm.SetType(option); Note($"type {vm.TypeText}"); }
        if (Environment.GetEnvironmentVariable("GRAB_PICK") is { Length: > 0 } pick && vm.Choices.FirstOrDefault(c => c.Label == pick) is { } choice) vm.Pick(choice);
        Note($"chosen | {string.Join(", ", vm.Choices.Select(c => (c.IsOn ? "*" : "") + c.Label + " " + c.Sub))} | {vm.GoNote}");
        // GRAB_TRIM=1 takes the middle half; "0.4,0.45" takes that share of the video.
        if (Environment.GetEnvironmentVariable("GRAB_TRIM") is { Length: > 0 } trim)
        {
            var span = trim.Contains(',') ? trim.Split(',').Select(x => double.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray() : [0.25, 0.75];
            vm.TrimLo = span[0]; vm.TrimHi = span[1];
        }
        // GRAB_NEWONLY=1: switch on "Only new ones" for this list, as a person would.
        if (Environment.GetEnvironmentVariable("GRAB_NEWONLY") is { Length: > 0 }) { Note($"new | can {vm.CanNewOnly} | {vm.NewText} | {vm.Detail}"); vm.NewOnly = true; Note($"only new | {vm.PickText} | {vm.GoNote}"); }
        // GRAB_ITEMS=1,3: of a playlist, take only those videos (the way a person would untick the rest).
        if (Environment.GetEnvironmentVariable("GRAB_ITEMS") is { Length: > 0 } items && vm.Entries.Count > 0)
        {
            var want = items.Split(',').Select(int.Parse).ToHashSet();
            vm.Picking = true; vm.PickAll(false);
            foreach (var entry in vm.Entries.Where(e => want.Contains(e.Number))) vm.Toggle(entry);
            Note($"picked {vm.PickText} | {vm.GoNote}");
            await Task.Delay(700); Snap("picked");
        }
        // GRAB_ATONCE=1, GRAB_RATE=2M: the two Settings rows, as a person would set them.
        if (Environment.GetEnvironmentVariable("GRAB_ATONCE") is { Length: > 0 } atOnce) { vm.SetAtOnce(int.Parse(atOnce)); Note($"at once | {vm.AtOnceText}"); }
        if (Environment.GetEnvironmentVariable("GRAB_RATE") is { Length: > 0 } rate) { vm.SetRate(rate); Note($"speed limit | {vm.RateText}"); }
        if (Environment.GetEnvironmentVariable("GRAB_SPONSORS") is { Length: > 0 }) vm.Sponsors = true;
        vm.Download(); watch.Restart();
        if (vm.Items.Count > 0 && vm.Items[0].Req is { IsPart: true } asked) Note($"part | taken whole and cut here: {asked.Whole} | cut share {asked.CutShare:0.00}");
        bool first = true, snapped = false;
        var every = System.Diagnostics.Stopwatch.StartNew();
        string said = "";
        string Folder() => string.Join(", ", Directory.EnumerateFileSystemEntries(vm.SaveDir).Select(e => Directory.Exists(e) ? $"{Path.GetFileName(e)}\\ ({Directory.EnumerateFiles(e).Count()} files, {Directory.EnumerateFiles(e).Sum(f => new FileInfo(f).Length) >> 20} MB)" : Path.GetFileName(e)).DefaultIfEmpty("nothing"));
        while (vm.Items.Any(i => i.State is not (ItemState.Done or ItemState.Failed)) && watch.Elapsed < TimeSpan.FromSeconds(600))
        {
            await Task.Delay(25);
            // What the rows say, every few seconds while it changes: the progress a person would see.
            if (every.ElapsedMilliseconds > 4000 && string.Join(" || ", vm.Items.Select(i => i.Meta)) is var now && now != said) { every.Restart(); said = now; Note($"  {watch.ElapsedMilliseconds / 1000} s | {now}"); }
            if (first && vm.Items.Any(i => i.Fraction > 0)) { first = false; Note($"first bytes {watch.ElapsedMilliseconds} ms | {vm.Items[0].Meta}"); }
            if (!snapped && vm.Items.Any(i => i.Fraction > 0.3)) { snapped = true; Snap("going"); }
            // GRAB_ACT=pause: pause a third of the way in, wait, resume. GRAB_ACT=cancel: cancel there and list what is left behind.
            if (act is "pause" or "pausecut" or "undo" or "cancel" && vm.Items.FirstOrDefault(i => (act == "pausecut" ? i.Cutting && i.Fraction > 0.75 : i.Fraction > 0.3) && i.State == ItemState.Running) is { } target)
            {
                string what = act; act = null;
                if (what is "pause" or "pausecut")
                {
                    vm.First(target);
                    while (target.State != ItemState.Paused && watch.Elapsed < TimeSpan.FromSeconds(60)) await Task.Delay(25);
                    Note($"paused {watch.ElapsedMilliseconds} ms | {target.Meta} | {target.First} {target.Second}");
                    await Task.Delay(1500); Snap("paused");
                    vm.First(target); Note("resumed");
                }
                else if (what == "undo")
                {
                    // Cancel a third of the way in, look at what is kept, take the cancel back, resume to the end.
                    vm.Second(target); Note($"canceled {watch.ElapsedMilliseconds} ms | {vm.UndoNote}");
                    await Task.Delay(2500); Snap("canceled");
                    Note($"kept for undo: {Folder()} | rows {vm.Items.Count} | state {target.State}");
                    vm.Undo();
                    await Task.Delay(1200); Snap("undone");
                    Note($"undid the cancel | rows {vm.Items.Count} | {target.State} | {target.Meta} | {target.First} {target.Second} | picture {target.Thumb is not null}");
                    vm.First(target); Note("resumed");
                }
                else
                {
                    // A cancel that is not taken back: once it can no longer be undone (2 s here, a minute for real), nothing may be left.
                    MainViewModel.UndoSeconds = 2;
                    vm.Second(target); Note($"canceled {watch.ElapsedMilliseconds} ms");
                    await Task.Delay(1000);
                    Note("while it can still be undone: " + Folder());
                    await Task.Delay(6000);
                    Note("left in the folder: " + Folder());
                    Note("rows left: " + vm.Items.Count + " | can undo " + vm.CanUndo);
                    Note("small pictures left: " + (Directory.Exists(Engine.ThumbDir) ? Directory.EnumerateFiles(Engine.ThumbDir).Count() : 0) + " | link details left: " + Directory.EnumerateFiles(Engine.CacheDir, "*.json").Count());
                }
            }
        }
        foreach (var item in vm.Items) Note($"{item.State} {watch.ElapsedMilliseconds} ms | {item.Title} | {item.Word}{item.Meta} | {item.File}");
        // GRAB_ACT=clearall: clear the finished rows, let the undo run out (2 s here), and see the files are still there.
        if (act == "clearall")
        {
            MainViewModel.UndoSeconds = 2;
            vm.ClearEnded(); Note($"cleared | rows {vm.Items.Count(i => i.Shown)} | {vm.UndoNote} | count {vm.GrabbedCount}");
            await Task.Delay(6000);
            Note($"after the undo ran out | rows {vm.Items.Count} | files: {string.Join(", ", Directory.EnumerateFiles(vm.SaveDir).Select(Path.GetFileName))}");
        }
                // GRAB_ACT=tryall: with more than one failed, press "Try all again" and see them all go back and end again.
        if (act == "tryall")
        {
            Note($"try all shown {vm.HasManyFailed}");
            await Task.Delay(800); Snap("failed");
            vm.TryAllAgain();
            Note("after the press: " + string.Join(", ", vm.Items.Select(i => i.State + " " + i.Meta)));
            while (vm.Items.Any(i => i.State is not (ItemState.Done or ItemState.Failed)) && watch.Elapsed < TimeSpan.FromSeconds(600)) await Task.Delay(25);
            foreach (var item in vm.Items) Note($"again {item.State} {watch.ElapsedMilliseconds} ms | {item.Title} | {item.Word}{item.Meta}");
        }
        await Task.Delay(800); Snap("done");
        window.Close();
    }

    /// <summary>
    /// Opens and folds "More choices" eight times and notes how the frames came: how many, the longest wait between two,
    /// and how much processor time the whole thing took. This is the app's heaviest animation (the card re-lays out every frame).
    /// </summary>
    private static async void Motion(MainWindow window, MainViewModel vm)
    {
        await Task.Delay(1200);
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        var gaps = new List<double>(); TimeSpan? last = null; bool counting = true;
        void Frame(TimeSpan at) { if (last is { } before) gaps.Add((at - before).TotalMilliseconds); last = at; if (counting) window.RequestAnimationFrame(Frame); }
        var cpu = self.TotalProcessorTime; var watch = System.Diagnostics.Stopwatch.StartNew();
        window.RequestAnimationFrame(Frame);
        for (int i = 0; i < 8; i++) { vm.More = !vm.More; await Task.Delay(330); }
        counting = false; self.Refresh();
        double span = watch.Elapsed.TotalMilliseconds, used = (self.TotalProcessorTime - cpu).TotalMilliseconds;
        gaps.Sort();
        Program.Mark($"motion frames {gaps.Count} in {span:0} ms ({gaps.Count / span * 1000:0} a second), usual gap {gaps[gaps.Count / 2]:0.0} ms, 99th {gaps[(int)(gaps.Count * 0.99)]:0.0} ms, longest {gaps[^1]:0.0} ms, processor {used / span * 100:0}% of one core |");
        window.Close();
    }

    /// <summary>
    /// The app's own update, as a person would do it from Settings: GRAB_UPDATE names a file to write what happened to.
    /// It opens Settings, presses the word beside the version, waits for the answer, and closes; a version that was
    /// downloaded goes in as it closes.
    /// </summary>
    private static async void Update(MainWindow window, MainViewModel vm, string log)
    {
        void Note(string line) { try { File.AppendAllText(log, line + "\n"); } catch (IOException) { } }
        window.ShowSettings(true);
        await Task.Delay(600);
        Note($"opened | installed {Updates.Installed} | {vm.AppText} | word '{vm.AppWord}'");
        if (vm.AppWord == "Check")
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var asked = vm.AppAction();
            string last = "";
            while (!asked.IsCompleted && watch.Elapsed < TimeSpan.FromSeconds(300)) { await Task.Delay(50); if (vm.AppText != last) Note("  " + (last = vm.AppText)); }
            Note($"checked {watch.ElapsedMilliseconds} ms | {vm.AppText} | word '{vm.AppWord}' | ready {Updates.Ready}");
        }
        if (Shot is not null) { await Task.Delay(500); using var picture = new RenderTargetBitmap(new PixelSize((int)window.ClientSize.Width, (int)window.ClientSize.Height), new Vector(96, 96)); picture.Render(window); picture.Save(Shot, PngBitmapEncoderOptions.Default); }
        window.Close();
    }

    /// <summary>
    /// Films a hover on a finished row's cross, frame by frame, without touching the real mouse: the cross is put in its
    /// pointer-over state and drawn every 16 ms into GRAB_SHOT's folder (hover-00.png and on), then let go of the same way.
    /// </summary>
    private static async void Hover(MainWindow window)
    {
        await Task.Delay(900);
        var cross = window.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("x")).ElementAt(2);
        var pseudo = (Avalonia.Controls.IPseudoClasses)cross.Classes;
        string dir = Path.GetDirectoryName(Shot ?? "")!;
        async Task Film(string name, int count)
        {
            for (int i = 0; i < count; i++)
            {
                // The whole window, so the cross is seen over the real row behind it; cut to the cross afterward.
                using var picture = new RenderTargetBitmap(new PixelSize((int)window.ClientSize.Width, (int)window.ClientSize.Height), new Vector(96, 96));
                picture.Render(window);
                picture.Save(Path.Combine(dir, $"{name}-{i:00}.png"), PngBitmapEncoderOptions.Default);
                await Task.Delay(16);
            }
        }
        if (cross.TranslatePoint(new Point(0, 0), window) is { } at) File.WriteAllText(Path.Combine(dir, "at.txt"), $"{(int)at.X} {(int)at.Y}");
        pseudo.Set(":pointerover", true); await Film("hover", 24);
        pseudo.Set(":pointerover", false); await Film("leave", 24);
        window.Close();
    }

    public static void Run(MainWindow window, MainViewModel vm)
    {
        if (Environment.GetEnvironmentVariable("GRAB_UPDATE") is { Length: > 0 } log) { Update(window, vm, log); return; }
        if (Environment.GetEnvironmentVariable("GRAB_AUTO") is { Length: > 0 } link) { Check(window, vm, link); return; }
        if (State is null) return;
        var info = new VideoInfo { Url = "https://www.youtube.com/watch?v=k3Xample", Title = "Building a cabin in the woods, start to finish", By = "Northline Outdoors", Duration = 1541, Site = "Youtube", HasSubs = true, AudioBytes = 24L << 20 };
        info.Video.AddRange([(2160, 1900L << 20, Kinds.Vp9, true, 30, false), (1080, 507L << 20, Kinds.Avc, true, 30, false), (720, 190L << 20, Kinds.Avc, true, 30, false), (480, 90L << 20, Kinds.Avc, true, 30, false)]);
        if (State is "link" or "more" or "going" or "settings" or "undo" or "cleared" or "restored" or "hover") { vm.LinkText = info.Url; vm.Show(info, null); }
        if (State == "more") { vm.More = true; vm.TrimLo = 0.18; vm.TrimHi = 0.66; }
        if (State == "going") vm.DemoRows();
        if (State == "undo") { vm.DemoRows(); vm.Remove(vm.Items[1]); }
        if (State == "cleared") { vm.DemoRows(); vm.ClearEnded(); }
        if (State == "restored") { vm.DemoRows(); vm.ClearEnded(); vm.Undo(); }
        if (State == "settings-bare") { vm.DemoEngine(); window.ShowSettings(true); }
        if (State == "settings") { vm.DemoRows(); vm.DemoEngine(); window.ShowSettings(true); }
        if (State == "list")
        {
            var list = new VideoInfo { Url = "https://www.youtube.com/playlist?list=k3Xample", Title = "Cabin build, the whole series", By = "Northline Outdoors", Site = "Youtube", IsPlaylist = true, Count = 9 };
            string[] names = ["Picking the spot", "Clearing and leveling", "Footings and the floor", "Raising the walls", "The roof goes on", "Windows and the door", "Wiring by lamplight", "The stove", "First night"];
            for (int i = 0; i < names.Length; i++) list.Entries.Add(("id" + i, names[i], 600 + i * 137));
            list.ListId = "Youtube-k3Xample";
            vm.LinkText = list.Url; vm.Show(list, null);
            vm.Picking = true; vm.Toggle(vm.Entries[2]); vm.Toggle(vm.Entries[6]);
        }
        if (State == "hover") { vm.DemoRows(); Hover(window); return; }
        if (State == "motion") { vm.LinkText = info.Url; vm.Show(info, null); Motion(window, vm); }
        if (Shot is null) return;
        DispatcherTimer.RunOnce(() =>
        {
            var size = new PixelSize((int)window.ClientSize.Width, (int)window.ClientSize.Height);
            using var picture = new RenderTargetBitmap(size, new Vector(96, 96));
            picture.Render(window);
            picture.Save(Shot, PngBitmapEncoderOptions.Default);
            window.Close();
        }, TimeSpan.FromMilliseconds(1400));
    }
}
