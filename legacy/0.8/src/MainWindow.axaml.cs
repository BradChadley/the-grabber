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
    private readonly MainViewModel vm = new(Program.InitialState);

    public MainWindow()
    {
        Program.InitialState = null;
        InitializeComponent();
        DataContext = vm;
        // A check or a picture of the app opens behind whatever the person at the PC is doing, and takes no typing from them.
        if (Demo.On || Demo.Checking) ShowActivated = false;
        scrollDrag.Tick += ScrollDrag;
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
            if (e.PropertyName is nameof(MainViewModel.HasLink) or nameof(MainViewModel.HasCard) or nameof(MainViewModel.HasItems) or nameof(MainViewModel.More) or nameof(MainViewModel.Picking) or nameof(MainViewModel.HasError) or nameof(MainViewModel.Signing) or nameof(MainViewModel.HasUndoNote))
                if (WindowState == WindowState.Normal && SizeToContent != SizeToContent.Height) Refit();
        };
        Stage.Behind = Scroller; Stage.Edge = Edge; Stage.Rows = SheetScroll; Stage.Head = SheetHead; Stage.Moved = SheetMoved; Stage.Rested = SheetRested;
        // Back from maximized it would keep the height it had there.
        PropertyChanged += (_, e) => { if (e.Property == WindowStateProperty && e.OldValue is (WindowState.Maximized or WindowState.FullScreen) && WindowState == WindowState.Normal) Dispatcher.UIThread.Post(() => { if (WindowState == WindowState.Normal) Refit(); }, DispatcherPriority.Background); };
        PositionChanged += (_, _) => { if (WindowState == WindowState.Normal && Screens.ScreenFromWindow(this) is { } on) MaxHeight = Math.Max(MinHeight, on.WorkingArea.Height / on.Scaling - 48); };
        SettingsLink.PointerEntered += (_, _) => MakeRows();
        SizeChanged += (_, _) => { FitPage(ClientSize.Width); KeepOnScreen(); };
        FitPage(Width);
        if (Reveal.Still) Classes.Add("still");
        Activated += async (_, _) => { Notice.Hide(Handle); vm.Returned(); await LookAtClipboard(); };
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
        vm.Followed += (title, text) => Say(title, text);
        vm.Progress += share => { lastShare = share; Hook(); Taskbar.Set(Handle, share); };
        vm.Ended += Say;
        Opened += (_, _) =>
        {
            LinkBox.Focus();
            Dispatcher.UIThread.Post(() => { vm.LoadThumbs(); Program.Mark("ready"); Demo.Run(this, vm); }, DispatcherPriority.Background);
            // Well after the window is up and usable, so it costs the start nothing.
            DispatcherTimer.RunOnce(() => { vm.FreshenDaily(); vm.UpdateDaily(); }, TimeSpan.FromSeconds(4));
            DispatcherTimer.RunOnce(vm.FollowDue, TimeSpan.FromSeconds(8));
            vm.StartMine();
            DispatcherTimer.RunOnce(vm.ForgetLeft, TimeSpan.FromSeconds(6));
            // Links from the browser: the one this start was given, and any a later start hands over.
            if (!Demo.On && !Demo.Checking)
            {
                if (Program.Sent is { } sent) Dispatcher.UIThread.Post(() => Receive(sent), DispatcherPriority.Background);
                Browser.Listen(Receive);
            }
        };
        // A newer version that is downloaded goes in as the app closes; "Restart now" also opens the app again after.
        // Only after the list has been written for the last time, and only if that worked: otherwise the version waits
        // for the next close, and nothing is lost.
        bool restart = false;
        // Another program can hold the clipboard; that must never take the app (and its downloads) down.
        vm.Copy = async text => { try { if (Clipboard is not { } c) return false; await c.SetTextAsync(text); } catch (Exception) { return false; } await Leave(); return true; };
        vm.CopyFiles = async path => { try { if (Clipboard is not { } c || await StorageProvider.TryGetFileFromPathAsync(path) is not { } file) return false; await c.SetFilesAsync([file]); } catch (Exception) { return false; } await Leave(); return true; };
        // It stays on the clipboard after the app closes.
        async Task Leave() { try { if (Clipboard is { } c) await c.FlushAsync(); } catch (Exception) { } }
        vm.SetupShown += () => { if (settingsOpen) ShowSettings(false); Scroller.Offset = default; };
        vm.FrontWanted += () => { if (!Demo.Checking && TryGetPlatformHandle()?.Handle is { } handle) Native.BringUp(handle); };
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
        Native.DarkFrame(handle); Native.DarkGround(handle);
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
        double available = area.Width / scale;
        if (vm.SavedSize.Width < MinWidth) Width = Math.Clamp(available * 0.64, 880, 2460);
        Width = Math.Min(Width, Math.Max(MinWidth, available - 48));
        MaxHeight = Math.Max(MinHeight, area.Height / scale - 48);
        int x = area.X + (int)((area.Width - Width * scale) / 2);
        int y = area.Y + (int)Math.Max(24 * scale, (area.Height - 760 * scale) / 2);
        Position = new PixelPoint(x, y);
    }

    // Avalonia already accounts for Windows DPI. Grow the entire interface with the remaining logical width.
    private double pageScale = 1;
    private void FitPage(double width)
    {
        double scale = Math.Clamp(Math.Round(width / 1080, 2), 1, 2.6);
        PageBody.MaxWidth = Math.Clamp(width / scale - 180, 700, 1240);
        if (scale == pageScale) return;
        pageScale = scale;
        CanvasScale.LayoutTransform = new ScaleTransform(scale, scale);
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

    /// <summary>A quiet notice, only when the window is not the one in front, and never during a check.</summary>
    private void Say(string title, string text)
    {
        bool test = Environment.GetEnvironmentVariable("GRAB_NOTICE") is { Length: > 0 };   // a check asking to see the notice
        if (((IsActive || Demo.Checking) && !test) || Demo.On || Handle == 0) return;
        Hook();
        // Each notice has its own number, so this one's timer cannot take down a later one.
        int mine = Notice.Show(Handle, title, text);
        DispatcherTimer.RunOnce(() => Notice.Hide(Handle, mine), TimeSpan.FromSeconds(12));
    }

    /// <summary>A link sent from the browser: into the box, to be read. The window comes forward.</summary>
    private void Receive(string link)
    {
        ShowSettings(false);
        vm.FromBrowser(link);
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        LinkBox.Focus(); LinkBox.CaretIndex = vm.LinkText.Length;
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
        else if (Stage.Moving) e.Handled = true;
        // While Settings is open the screen behind it takes no shortcuts: no paste into the box, no Enter to download.
        else if (settingsOpen) { if (e.Key is Key.Enter && LinkBox.IsFocused || (e.Key is Key.V or Key.Z) && e.KeyModifiers == KeyModifiers.Control) e.Handled = true; }
        else if (SearchBox.IsFocused) { if (e.Key == Key.Escape) { if (vm.Query.Length > 0) vm.Query = ""; else LinkBox.Focus(); e.Handled = true; } }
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
                vm.Pasted(string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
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
    private void RetryClick(object? sender, RoutedEventArgs e) { if (vm.Retry()) LinkBox.Focus(); }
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
        foreach (var (text, value) in MainViewModel.SignInOptions)
        {
            var entry = new MenuItem { Header = text };
            entry.Click += async (_, _) =>
            {
                if (value != "file:") { vm.SetSignIn(value, here: !settingsOpen); return; }
                var picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Choose a cookies file (Netscape format)", AllowMultiple = false, FileTypeFilter = [new FilePickerFileType("Cookies file") { Patterns = ["*.txt"] }] });
                if (picked.FirstOrDefault()?.TryGetLocalPath() is { Length: > 0 } path) vm.SetSignIn("file:" + path);
            };
            menu.Items.Add(entry);
        }
        menu.ShowAt(anchor);
    }
    private void GoOnClick(object? sender, RoutedEventArgs e) => vm.GoOn();
    private void GoThereClick(object? sender, RoutedEventArgs e) => vm.GoThere();
    private void CopyFolderClick(object? sender, RoutedEventArgs e) => vm.CopyFolder();
    private void SayThereClick(object? sender, RoutedEventArgs e) => vm.SayThere();
    private void CancelSetupClick(object? sender, RoutedEventArgs e) => vm.CancelSetup();
    private void MySitesClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control anchor) return;
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        foreach (var (site, name, on) in vm.MySites)
        {
            var entry = new MenuItem { Header = name, ToggleType = MenuItemToggleType.CheckBox, IsChecked = on, StaysOpenOnClick = MyBrowser.Sites.Contains(site) };
            entry.Click += (_, _) => vm.SetMySite(site, entry.IsChecked);
            menu.Items.Add(entry);
        }
        menu.ShowAt(anchor);
    }

    // The extension's folder, dragged out of the steps and onto the browser's page.
    private PointerPressedEventArgs? tile;
    private void TilePressed(object? sender, PointerPressedEventArgs e) => tile = e.GetCurrentPoint(this).Properties.IsLeftButtonPressed ? e : null;
    private void TileReleased(object? sender, PointerReleasedEventArgs e) => tile = null;
    private async void TileMoved(object? sender, PointerEventArgs e)
    {
        if (tile is not { } start) return;
        var d = e.GetPosition(this) - start.GetPosition(this);
        if (Math.Abs(d.X) + Math.Abs(d.Y) < 6) return;
        tile = null;
        if (!vm.SetupLive) return;
        try
        {
            if (await StorageProvider.TryGetFolderFromPathAsync(vm.SetupFolder) is not { } folder) return;
            var data = new DataTransfer();
            data.Add(DataTransferItem.CreateFile(folder));
            await DragDrop.DoDragDropAsync(start, data, DragDropEffects.Copy);
        }
        catch (Exception) { }   // a drag that cannot be made is simply not made
    }
    private void OpenSignInClick(object? sender, RoutedEventArgs e) => vm.OpenSignIn();
    private void ShowSignInClick(object? sender, RoutedEventArgs e) => vm.ShowSignIn();
    private void CancelSignInClick(object? sender, RoutedEventArgs e) => vm.CancelSignIn();
    private async void ForgetSiteClick(object? sender, RoutedEventArgs e) { if ((sender as Control)?.DataContext is SignedInRow row) { if (sender is Button b) b.IsEnabled = false; await vm.ForgetSite(row.Of); } }
    private void PauseAllClick(object? sender, RoutedEventArgs e) => vm.PauseAll();
    private void ResumeAllClick(object? sender, RoutedEventArgs e) => vm.ResumeAll();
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
    private void PreviousClick(object? sender, RoutedEventArgs e) => TurnPage(-1);
    private void NextClick(object? sender, RoutedEventArgs e) => TurnPage(1);
    private void TurnPage(int delta)
    {
        vm.ChangePage(delta);
        Dispatcher.UIThread.Post(() => PageNavigation.BringIntoView(), DispatcherPriority.Loaded);
    }
    private void OlderClick(object? sender, RoutedEventArgs e) => vm.ShowOlder();
    private void FirstClick(object? sender, RoutedEventArgs e) { if ((sender as Control)?.DataContext is DownloadItem item) vm.First(item); }
    private void SecondClick(object? sender, RoutedEventArgs e) { if ((sender as Control)?.DataContext is DownloadItem item) vm.Second(item); }
    private void RemoveClick(object? sender, RoutedEventArgs e) { if ((sender as Control)?.DataContext is DownloadItem item) vm.Remove(item); }
    private void StartNextClick(object? sender, RoutedEventArgs e) { if ((sender as Control)?.DataContext is DownloadItem item) vm.StartNext(item); }
    private void SeenClick(object? sender, RoutedEventArgs e) => vm.ShowSeen();

    // ---- a row's menu --------------------------------------------------------------------------------------------

    /// <summary>Right-click on a row: what can be done with it, by its state.</summary>
    private void RowMenu(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not Control row || row.DataContext is not DownloadItem item || item.Gone) return;
        e.Handled = true;
        var menu = new MenuFlyout { Placement = PlacementMode.Pointer };
        void Add(string text, Action act) { var entry = new MenuItem { Header = text }; entry.Click += (_, _) => act(); menu.Items.Add(entry); }
        bool any = false;
        // (Also when the file has been moved since: then that is what it says.)
        if (item is { State: ItemState.Done, File: not null, ShowOpen: false }) { Add("Copy the file", () => vm.CopyFile(item)); any = true; }
        if (MainViewModel.Links(item.Req.Url).Length == 1)
        {
            Add("Copy the link", () => vm.CopyLink(item));
            Add("Open the page", () => vm.OpenPage(item));
            any = true;
        }
        if (item.State == ItemState.Done) { Add(item.ShowOpen ? "Open the folder" : "Show in folder", () => { if (item.ShowOpen) vm.First(item); else vm.ShowInFolder(item); }); any = true; }
        if (item is { State: ItemState.Failed, ShowFolder: true }) { Add("Open the folder", () => vm.ShowInFolder(item)); any = true; }
        if (item.State == ItemState.Queued && item.CanJump) { Add("Start next", () => vm.StartNext(item)); any = true; }
        if (item.State == ItemState.Queued) { Add("Move to the back of the line", () => vm.StartLast(item)); any = true; }
        if (any) menu.Items.Add(new Separator());
        if (item.State is ItemState.Done or ItemState.Failed && MainViewModel.Links(item.Req.Url).Length == 1) Add("Get it again", () => { vm.GetAgain(item); LinkBox.Focus(); Scroller.Offset = default; });
        Add(item.State is ItemState.Done or ItemState.Failed ? "Clear from the list" : "Cancel", () => vm.Remove(item));
        menu.ShowAt(row, true);
    }

    // ---- dragging a row: a finished one out as its file, a waiting one along the line ------------------------------

    private PointerPressedEventArgs? pressed;
    private DownloadItem? held;
    private Point pressedAt;
    private bool dragging;
    private Border? dropRow;
    private Point dragPoint;
    private readonly DispatcherTimer scrollDrag = new() { Interval = TimeSpan.FromMilliseconds(35) };

    private void TargetAtPointer()
    {
        Border? target = null;
        for (Visual? v = this.InputHitTest(dragPoint) as Visual; v != null; v = v.GetVisualParent())
            if (v is Border { DataContext: DownloadItem onto } b && b.Classes.Contains("item"))
            {
                if (onto != held && vm.CanMove(onto)) target = b;
                break;
            }
        if (dropRow == target) return;
        dropRow?.Classes.Remove("target");
        dropRow = target;
        dropRow?.Classes.Add("target");
    }

    private void ScrollDrag(object? sender, EventArgs e)
    {
        if (!dragging) return;
        double edge = 48 * pageScale;
        double delta = dragPoint.Y < edge * 2 ? -15 : dragPoint.Y > ClientSize.Height - edge ? 15 : 0;
        if (delta == 0) return;
        Scroller.Offset = new Vector(0, Math.Max(0, Scroller.Offset.Y + delta));
        TargetAtPointer();
    }

    private void RowPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control row || row.DataContext is not DownloadItem item || !e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) return;
        if (item.State != ItemState.Done && !vm.CanMove(item)) return;
        pressed = e; held = item; pressedAt = e.GetPosition(this); dragging = false;
    }

    private async void RowMoved(object? sender, PointerEventArgs e)
    {
        if (pressed is not { } start || held is not { } item || sender is not Control row || row.DataContext != item) return;
        var at = e.GetPosition(this);
        if (!dragging && Math.Abs(at.X - pressedAt.X) + Math.Abs(at.Y - pressedAt.Y) < 8) return;
        if (dragging && !vm.CanMove(item)) { EndRowDrag(row); e.Pointer.Capture(null); return; }
        if (item.State == ItemState.Done)
        {
            // Out of the app: the file itself, to the desktop, a folder, a chat. Copied, never moved away from where it is.
            pressed = null; held = null;
            try
            {
                if (MainViewModel.FileOf(item) is not { } path || await StorageProvider.TryGetFileFromPathAsync(path) is not { } file) return;
                var data = new DataTransfer();
                data.Add(DataTransferItem.CreateFile(file));
                await DragDrop.DoDragDropAsync(start, data, DragDropEffects.Copy);
            }
            catch (Exception) { }   // a drag that cannot be made is simply not made
            return;
        }
        if (!vm.CanMove(item) || !e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) { EndRowDrag(row); return; }
        if (!dragging) { dragging = true; e.Pointer.Capture(row); row.Classes.Add("lifted"); scrollDrag.Start(); }
        dragPoint = at;
        TargetAtPointer();
    }

    private void RowReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!dragging) { EndRowDrag(sender); return; }
        dragPoint = e.GetPosition(this);
        TargetAtPointer();
        var source = held;
        var target = dropRow?.DataContext as DownloadItem;
        EndRowDrag(sender);
        e.Pointer.Capture(null);
        if (source != null && target != null) vm.MoveQueued(source, target);
    }
    private void RowLost(object? sender, PointerCaptureLostEventArgs e) => EndRowDrag(sender);
    private void EndRowDrag(object? sender)
    {
        if (sender is Control row) row.Classes.Remove("lifted");
        scrollDrag.Stop();
        dropRow?.Classes.Remove("target"); dropRow = null;
        pressed = null; held = null; dragging = false;
    }
    private void OpenSaveDirClick(object? sender, RoutedEventArgs e) => vm.OpenSaveDir();
    private void OpenSoundDirClick(object? sender, RoutedEventArgs e) => vm.OpenSoundDir();
    private async void ChangeVideoDirClick(object? sender, RoutedEventArgs e) { if (await PickFolder(vm.SaveDir, "Where should videos go?") is { } path) vm.SaveDir = path; }
    private async void ChangeSoundDirClick(object? sender, RoutedEventArgs e) { if (await PickFolder(vm.SoundDir.Length > 0 ? vm.SoundDir : vm.SaveDir, "Where should sound go?") is { } path) vm.SoundDir = path; }
    private void BrowserClick(object? sender, RoutedEventArgs e) => vm.SetUpBrowser();
    private void FollowsClick(object? sender, RoutedEventArgs e) => vm.ShowFollows = !vm.ShowFollows;
    private void StopFollowClick(object? sender, RoutedEventArgs e) { if ((sender as Control)?.DataContext is FollowRow row) vm.StopFollowing(row); }
    private void LookNowClick(object? sender, RoutedEventArgs e) => vm.LookNow();
    private void Menu(object? sender, IEnumerable<(string Label, Action Act)> options)
    {
        if (sender is not Control anchor) return;
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        foreach (var (label, act) in options) { var entry = new MenuItem { Header = label }; entry.Click += (_, _) => act(); menu.Items.Add(entry); }
        menu.ShowAt(anchor);
    }
    private void NamesClick(object? sender, RoutedEventArgs e) => Menu(sender, MainViewModel.NamesOptions.Select(o => (o.Label, (Action)(() => vm.SetNames(o.Value)))));
    private void QualityClick(object? sender, RoutedEventArgs e) => Menu(sender, MainViewModel.QualityOptions.Select(o => (o.Label, (Action)(() => vm.SetQuality(o.Value)))));
    private void SubLangClick(object? sender, RoutedEventArgs e) => Menu(sender, vm.SubOptions.Select(o => (o.Label, (Action)(() => vm.SetSubLang(o.Code)))));
    private bool settingsOpen;
    private int sheetTurn;
    private void SettingsClick(object? sender, RoutedEventArgs e) => ShowSettings(!settingsOpen);
    private void ScrimPressed(object? sender, PointerPressedEventArgs e) { if (e.Source != Stage) return; e.Handled = true; if (!Sheet.Bounds.Contains(e.GetPosition(Stage))) ShowSettings(false); /* a press on the panel while it is still coming is not one beside it */ }

    /// <summary>
    /// The window is fitted to what is in it again. Everything from the window down is measured anew: a part measured
    /// alone would be given the limit it had before, find it has no room, and nobody would ask the window to grow.
    /// </summary>
    private void Refit()
    {
        SizeToContent = SizeToContent.Height;
        InvalidateMeasure();
        for (Control? c = Stage; c is not null && c != this; c = c.GetVisualParent() as Control) c.InvalidateMeasure();
        Scroller.InvalidateMeasure();
    }
    private void MakeRows() { if (SheetRows.Content is null && Resources["SettingsRows"] is Avalonia.Controls.Templates.IDataTemplate rows) SheetRows.Content = rows.Build(vm); }
    private void SheetMoved(double p)
    {
        // Dimmed by the color itself, not by making a black sheet see-through: that way costs a copy of the whole window.
        Scrim.Background = p > 0 ? new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Colors.Black, 0.55 * p) : null;
        if (p >= 1) SheetScroll.VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto;
        // Closed, it is switched off: Tab must not land on words nobody can see.
        if (p <= 0 && !settingsOpen) Sheet.IsEnabled = false;
    }

    /// <summary>Opens the Settings panel, or puts it away. How it moves is Stage's business.</summary>
    internal async void ShowSettings(bool open)
    {
        if (settingsOpen == open) return;
        settingsOpen = open; int mine = ++sheetTurn;
        SettingsLink.Classes.Set("open", open);
        SheetScroll.VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden;
        Sheet.IsHitTestVisible = false;
        if (!open) { LinkBox.Focus(); Stage.Go(false); return; }
        // The window's height is its own business: one that had been pulled to another height glides from there.
        bool refit = WindowState == WindowState.Normal && SizeToContent != SizeToContent.Height;
        if (refit && Stage.Progress <= 0) Stage.From = Stage.Bounds.Height;
        MakeRows();
        Sheet.IsEnabled = true;
        vm.ReadApp();
        // Laid out first, out of view, and the motion begun only on the frame after that: the first opening must not
        // lose its first steps to the work of making the rows.
        if (Stage.Progress <= 0 && !Reveal.Still)
        {
            Stage.Ready();
            if (refit) Refit();   // only now: the place already asks for the height it has
            for (int i = 0; i < 2; i++) { var next = new TaskCompletionSource(); RequestAnimationFrame(_ => next.TrySetResult()); await Task.WhenAny(next.Task, Task.Delay(120)); }
            if (mine != sheetTurn) return;   // sent back before it began
        }
        else if (refit) Refit();
        Stage.Go(true);
    }
    /// <summary>The panel has come to rest, open or closed.</summary>
    private async void SheetRested(double p)
    {
        if (p < 1 || !settingsOpen) return;
        Sheet.IsHitTestVisible = true;
        SheetClose.Focus();
        if (!Demo.On) await vm.ReadEngine();   // it starts programs to ask their versions: not while things move
    }
    private async void UpdateEngineClick(object? sender, RoutedEventArgs e) => await vm.UpdateEngine();
    private async void AppClick(object? sender, RoutedEventArgs e) => await vm.AppAction();

    /// <summary>The card's Change: the folder for the kind of file the chosen tile makes.</summary>
    private async void ChangeDirClick(object? sender, RoutedEventArgs e) { bool sound = vm.AudioOnly; if (await PickFolder(vm.CardDir, "Where should this go?") is { } path) vm.SetCardDir(path, sound); }
    private async Task<string?> PickFolder(string from, string title)
    {
        var start = await StorageProvider.TryGetFolderFromPathAsync(from);
        var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false, SuggestedStartLocation = start });
        return picked.FirstOrDefault()?.TryGetLocalPath() is { Length: > 0 } path ? path : null;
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
    /// Signing in with a browser of the app's own, from the press to the download, with a site made up here that keeps
    /// one cookie. Run on a desktop of its own (work/standin/own.ps1): the windows are real but never on screen, and the
    /// browser can reach nothing but this PC.
    /// </summary>
    private static async Task OwnCheck(MainViewModel vm, string link, Action<string> Note, Action<string> Snap)
    {
        bool sign = false, session = false; int asked = 0;
        using var site = new System.Net.HttpListener(); site.Prefixes.Add("http://127.0.0.1:47833/"); site.Start();
        _ = Task.Run(() =>
        {
            while (site.IsListening) try
                {
                    var c = site.GetContext();
                    if (c.Request.Url!.AbsolutePath == "/watch") { asked++; if (sign) c.Response.Headers.Add("Set-Cookie", "login=good-one; HttpOnly; Path=/" + (session ? "" : "; Max-Age=86400")); }
                    c.Response.Close();
                }
                catch (Exception) { }
        });
        string page = "http://127.0.0.1:47833/watch?v=1", key = "127.0.0.1", calls = Path.Combine(Environment.GetEnvironmentVariable("GRAB_PROFILES")!, "calls.txt"), home = Path.Combine(Engine.DataDir, "signin");
        async Task<bool> Until(Func<bool> ok, double s) { var w = System.Diagnostics.Stopwatch.StartNew(); while (!ok() && w.Elapsed.TotalSeconds < s) await Task.Delay(50); return ok(); }
        string Say() => $"card {vm.HasInfo} | error {vm.HasError} | open {vm.CanOpen} {vm.SignWord} | signing {vm.Signing} | {vm.Error}";
        async Task Read(string l) { vm.Clear(); await Task.Delay(300); vm.LinkText = l; await Until(() => vm.HasError || vm.HasInfo, 60); }
        async Task Press(bool good, bool short_ = false) { sign = good; session = short_; asked = 0; vm.OpenSignIn(); await Until(() => vm.Signing && asked > 0, 30); await Task.Delay(1500); }
        System.Diagnostics.Process? Window() => vm.OpenedForCheck;
        int Calls() => File.Exists(calls) ? File.ReadAllLines(calls).Length : 0;
        string browser = Environment.GetEnvironmentVariable("GRAB_PICK") is { Length: > 0 } b ? b : "chrome";
        vm.SetSignIn("");
        await Read(page); Note("1 off | " + Say());
        vm.SetSignIn(browser); await Read(page); Note("1 chosen | " + Say()); Snap("wants");
        await Press(false); Note("2 the window is open | " + Say() + " | " + vm.SigningText); Snap("signing");
        OwnBrowser.CloseWindow(Window()!); await Until(() => vm.HasError && !vm.IsReading, 60); Note("3 closed without signing in | " + Say()); Snap("again");
        await Press(true, true); OwnBrowser.CloseWindow(Window()!); await Until(() => vm.HasError && !vm.IsReading, 60); Note("4 a sign-in the site does not keep | " + Say());
        await Press(true); int before = Calls(); var w = System.Diagnostics.Stopwatch.StartNew(); OwnBrowser.CloseWindow(Window()!);
        Note($"5 signed in and closed, read by itself: {await Until(() => vm.HasInfo, 60)} in {w.ElapsedMilliseconds} ms |{vm.SignedText} | cookies files left {Directory.GetFiles(Engine.CacheDir, "cookies-*").Length}"); Snap("card");
        w.Restart(); await Read(page + "&again"); Note($"6 the next link just works: {vm.HasInfo} in {w.ElapsedMilliseconds} ms | list: {string.Join(", ", vm.SignInRows.Select(r => r.Name + " " + r.Detail))}");
        OwnBrowser.Stale(browser, key); w.Restart(); await Read(page + "&fresh"); Note($"6 and after a restart of the app (read back afresh): {vm.HasInfo} in {w.ElapsedMilliseconds} ms");
        vm.Pick(vm.Choices[^1]); vm.Download(); Note($"7 downloaded signed in: {await Until(() => vm.Items.Count > 0 && vm.Items[0].State == ItemState.Done, 120)} {vm.Items[0].Error} | cookies files left {Directory.GetFiles(Engine.CacheDir, "cookies-*").Length}");
        vm.Clear(); await Task.Delay(300); vm.FromBrowser(page + "&sent"); await Until(() => vm.HasError || vm.HasInfo, 60); Note("8 sent by a page: not read signed in | " + Say());
        vm.Retry(); Note($"8 Try again reads it: {await Until(() => vm.HasInfo, 60)}");
        // Opened again and left open: nothing else may start on the profile.
        File.WriteAllText(Path.Combine(Environment.GetEnvironmentVariable("GRAB_PROFILES")!, "refuse"), "");
        await Read(page + "&open"); Note("9 the sign-in has run out | " + Say()); File.Delete(Path.Combine(Environment.GetEnvironmentVariable("GRAB_PROFILES")!, "refuse"));
        await Press(true); var left = Window()!; await Read(page + "&while"); Note("9 another link while it is open | " + Say());
        vm.OpenSignIn(); await Until(() => vm.Signing, 20); Note($"9 pressing again finds the same window: {vm.Signing && Window()?.Id == left.Id}");
        OwnBrowser.CloseWindow(Window()!); Note($"9 closed, read by itself: {await Until(() => vm.HasInfo, 60)}");
        await vm.ForgetSite(vm.SignInRows[0].Of); Note($"10 forgotten: list {vm.SignInRows.Count}, left in the folder {Directory.GetFileSystemEntries(home).Length}");
        await Read(page + "&gone"); Note("10 the next link asks again | " + Say());
        await Press(true); vm.OpenSignIn(); vm.OpenSignIn(); vm.CancelSignIn(); Note("11 pressed again twice, then canceled | " + Say()); await Until(() => vm.SignInRows.Count == 0 && Directory.GetFileSystemEntries(home).Length == 0, 20);
        Note($"11 nothing of it is left: list {vm.SignInRows.Count}, folder {Directory.GetFileSystemEntries(home).Length}");
        await Press(true); vm.Clear(); Note($"12 cleared while the window is open: signing {vm.Signing}"); foreach (var r in vm.SignInRows.ToArray()) await vm.ForgetSite(r.Of); await Task.Delay(1500); Note($"12 forgotten while open: list {vm.SignInRows.Count}, folder {Directory.GetFileSystemEntries(home).Length}, box {vm.HasLink}");
        // Pressed and canceled before the window is even up.
            await Read(page + "&quick"); vm.OpenSignIn(); vm.CancelSignIn(); await Until(() => vm.SignInRows.Count == 0 && Directory.GetFileSystemEntries(home).Length == 0, 30);
            Note($"13 canceled at once: list {vm.SignInRows.Count}, folder {Directory.GetFileSystemEntries(home).Length} | " + Say());
            // A profile that is a link to somewhere else: never opened on, never removed through.
            string elsewhere = Path.Combine(Engine.DataDir, "elsewhere"); Directory.CreateDirectory(elsewhere); File.WriteAllText(Path.Combine(elsewhere, "keep.txt"), "x");
            using (var mk = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{Path.Combine(home, browser + "-127.0.0.1")}\" \"{elsewhere}\"") { CreateNoWindow = true, UseShellExecute = false })!) await mk.WaitForExitAsync();
            vm.OpenSignIn(); await Until(() => vm.HasError && !vm.Signing, 20); Note($"14 a linked folder: kept {File.Exists(Path.Combine(elsewhere, "keep.txt"))}, {Directory.GetFileSystemEntries(elsewhere).Length} inside | list: {string.Join(", ", vm.SignInRows.Select(r => r.Detail))} | " + Say());
            Directory.Delete(Path.Combine(home, browser + "-127.0.0.1")); vm.ForgetLeft(); await Until(() => vm.SignInRows.Count == 0, 10); Note($"14 removed at the next start: list {vm.SignInRows.Count}");
            // Forgotten while a download runs with it.
            await Press(true); OwnBrowser.CloseWindow(Window()!); await Until(() => vm.HasInfo, 60); vm.Pick(vm.Choices[^1]); int had = vm.Items.Count; vm.Download(); await Until(() => vm.Items.Count > had && vm.Items[0].State == ItemState.Running, 20);
            File.WriteAllText(Path.Combine(Environment.GetEnvironmentVariable("GRAB_PROFILES")!, "slow"), ""); await vm.ForgetSite(vm.SignInRows[0].Of);
            Note($"15 forgotten while downloading: row {vm.Items[0].State}, list {vm.SignInRows.Count}, folder {Directory.GetFileSystemEntries(home).Length}, cookies files left {Directory.GetFiles(Engine.CacheDir, "cookies-*").Length}");
        File.Delete(Path.Combine(Environment.GetEnvironmentVariable("GRAB_PROFILES")!, "slow")); var halted = vm.Items[0]; vm.First(halted);
        await Until(() => halted.State is ItemState.Done or ItemState.Failed, 60); Note($"16 resumed after that: {halted.State} {halted.Error}");
        site.Stop();
    }

    /// <summary>
    /// The user's own browser, from the first press to the download: a real browser on a profile made up for the check, on
    /// a desktop of its own, reaching nothing but this PC. work/standin/mine.mjs does what the user would do in it.
    /// </summary>
    private static async Task MineCheck(MainViewModel vm, Action<string> Note, Action<string> Snap, bool again)
    {
        string box = Environment.GetEnvironmentVariable("GRAB_PROFILES")!, refuse = Path.Combine(box, "refuse"), my = "my-" + Environment.GetEnvironmentVariable("GRAB_PICK");
        int asked = 0, turn = 0; string cookie = "login=good-one; Max-Age=86400";
        using var site = new System.Net.HttpListener(); site.Prefixes.Add("http://127.0.0.1:47833/"); site.Prefixes.Add("http://localhost:47833/"); site.Start();
        _ = Task.Run(() =>
        {
            while (site.IsListening) try
                {
                    var c = site.GetContext();
                    if (c.Request.Url!.AbsolutePath == "/watch") { asked++; if (cookie.Length > 0) c.Response.Headers.Add("Set-Cookie", cookie + "; HttpOnly; Path=/"); }
                    c.Response.Close();
                }
                catch (Exception) { }
        });
        string page = "http://127.0.0.1:47833/watch?v=1", other = "http://localhost:47833/watch?v=1";
        async Task<bool> Until(Func<bool> ok, double s) { var w = System.Diagnostics.Stopwatch.StartNew(); while (!ok() && w.Elapsed.TotalSeconds < s) await Task.Delay(20); return ok(); }
        async Task<string> Hand(string what) { string n = (++turn) + (again ? "b" : "a"), did = Path.Combine(box, "did-" + n); File.WriteAllText(Path.Combine(box, "want.part"), n + " " + what); File.Move(Path.Combine(box, "want.part"), Path.Combine(box, "want-" + n)); return await Until(() => File.Exists(did), 60) ? File.ReadAllText(did) : "the hand did not come"; }
        async Task Read(string l) { vm.Clear(); await Task.Delay(300); vm.LinkText = l; await Until(() => vm.HasError || vm.HasInfo, 60); }
        string Say() => $"card {vm.HasInfo}{vm.SignedText} | error {vm.HasError} | open {vm.CanOpen} {vm.SignWord} | setting up {vm.SettingUp} | waiting {vm.Signing} {vm.SigningText} | {vm.Error}";
        vm.Copy = _ => Task.FromResult(true);   // the clipboard is the user's, on whatever desktop this runs
        var t = System.Diagnostics.Stopwatch.StartNew();
        if (again)
        {
            Note($"20 the app opened again, the browser open with an older extension (0.9): connected {await Until(() => MyBrowser.Open(my), 30)}, now in its folder {File.ReadAllText(Path.Combine(MyBrowser.Extension, "manifest.json")).Split("\"version\": \"")[1][..3]}");
            t.Restart(); await Read(page + "&restarted"); Note($"20 read in {t.ElapsedMilliseconds} ms | " + Say());
            site.Stop(); return;
        }
        vm.SetSignIn("");
        await Read(page); Note("1 a site wants a sign-in | " + Say()); Snap("wants");
        if (my == "my-chrome") vm.OpenSignIn(); else vm.SetSignIn(my, here: true); await Until(() => vm.SettingUp, 10); await Task.Delay(900); Snap("setup");
        Note("2 pressed | " + Say() + $" | in the folder: {string.Join(", ", Directory.GetFiles(MyBrowser.Extension).Select(Path.GetFileName))}");
        int before2 = int.Parse((await Hand("count")).Split(' ')[0]); vm.GoThere(); await Task.Delay(3500); Note($"2 browsers before the address is pressed: {before2}, on the new tab: there {vm.SetupThere}"); bool there = false; _ = Task.Run(async () => { await Until(() => vm.SetupThere, 40); there = vm.SetupThere; });
        Note("2 the hand: " + await Hand("install " + page)); Note($"2 the steps came once it was on its extensions page: {there}, clipboard word: {vm.FolderWord}");
        Note($"3 connected: {await Until(() => vm.SetupDone, 30)}"); await Task.Delay(500); Snap("done");
        Note($"3 and the link read itself: {await Until(() => vm.HasInfo, 60)} | " + Say() + $" | Settings: {vm.SignInText} | {vm.MySitesText}");
        t.Restart(); await Read(page + "&2"); Note($"4 the next link: {t.ElapsedMilliseconds} ms | " + Say());
        vm.Pick(vm.Choices[^1]); vm.Download(); Note($"5 downloaded: {await Until(() => vm.Items.Count > 0 && vm.Items[0].State == ItemState.Done, 120)} {vm.Items[0].Error} | cookies files left {Directory.GetFiles(Engine.CacheDir, "cookies-*").Length}");
        cookie = "login=gone; Max-Age=86400"; Note("6 the hand: " + await Hand("go " + page));
        await Read(page + "&3"); Note("6 signed out there | " + Say()); Snap("visit");
        asked = 0; vm.OpenSignIn(); await Until(() => vm.Signing, 5); Note($"7 pressed, the page opened: {await Until(() => asked > 0, 20)} | " + Say()); Snap("visiting");
        await Task.Delay(4000); Note("7 still waiting: " + vm.Signing + " | " + Say());
        cookie = "login=good-one"; Note("7 the hand: " + await Hand("go " + page)); t.Restart();
        Note($"7 signed in there (for the session only), read by itself: {await Until(() => vm.HasInfo, 40)} in {t.ElapsedMilliseconds} ms | " + Say());
        await Read(other); Note("8 a site that is not on the list | " + Say());
        vm.OpenSignIn(); await Until(() => vm.Signing, 5); await Task.Delay(1500); Note("8 pressed | " + Say()); Snap("asks");
        cookie = "login=good-one; Max-Age=86400"; Note("8 the hand: " + await Hand("close")); Note($"8 the tab closed without a yes: {await Until(() => vm.HasError && !vm.Signing, 10)} | " + Say());
        await Hand("go " + other); vm.OpenSignIn(); await Until(() => vm.Signing, 5); await Task.Delay(1200); Note("9 the hand: " + await Hand("allow")); t.Restart();
        Note($"9 allowed, read by itself: {await Until(() => vm.HasInfo, 40)} in {t.ElapsedMilliseconds} ms | " + Say() + " | " + vm.MySitesText + " | tabs: " + await Hand("tabs"));
        vm.SetMySite("localhost", false); await Task.Delay(1500); Note("10 switched off: " + string.Join(",", vm.MySites.Where(s => s.Site is "localhost").Select(s => s.On)) + " listed, may see " + MyBrowser.MaySee(my, "localhost")); await Read(other + "&off"); Note("10 | " + Say());
        vm.OpenSignIn(); await Until(() => vm.Signing, 5); await Task.Delay(1000); vm.CancelSignIn(); await Task.Delay(800); Note("10 pressed and canceled | " + Say() + " | tabs: " + await Hand("tabs"));
        vm.SetMySite("127.0.0.1", false); await Task.Delay(300); await Read(page + "&off"); Note("11 a listed site switched off | " + Say());
        vm.OpenSignIn(); Note($"11 a press is a yes: {await Until(() => vm.HasInfo, 40)} | " + Say());
        Note("12 the helper ended by force: " + await Hand("bridge")); await Until(() => !MyBrowser.Open(my), 5); MyBrowser.Stale(my, "127.0.0.1");
        t.Restart(); await Read(page + "&5"); Note($"12 woken again: {t.ElapsedMilliseconds} ms | " + Say()); await Task.Delay(1500); Note("12 tabs: " + await Hand("tabs"));
        cookie = "login=good-one; Max-Age=86400"; await Hand("go " + page); MyBrowser.Stale(my, "127.0.0.1"); await Read(page + "&6");
        Note("13 the browser closed: " + await Hand("quit")); await Until(() => !MyBrowser.Open(my), 10);
        t.Restart(); await Read(page + "&7"); Note($"13 read with what it said a moment ago: {t.ElapsedMilliseconds} ms | " + Say() + " | " + vm.SignInText + " | browsers: " + await Hand("count"));
        MyBrowser.Stale(my, "127.0.0.1"); t.Restart(); await Read(page + "&8"); Note($"14 and when that is too old it is opened: {t.ElapsedMilliseconds} ms | " + Say()); Note("14 made-up cookies: " + MyBrowser.Jar(my, "127.0.0.1")?.Replace((char)10, ';')); await Task.Delay(3500); Note("14 browsers left open: " + await Hand("count"));
        MyBrowser.Stale(my, "127.0.0.1"); t.Restart(); string? err = null;
        async Task Alone() { MyBrowser.LeaveClosed(); try { await MyBrowser.ReadyAsync(my, "127.0.0.1", default); } catch (EngineException e) { err = e.Message; } }
        await Alone(); Note($"15 the app by itself leaves it closed: {err} | browsers: " + await Hand("count"));
        Note("16 the hand: " + await Hand("start")); Note($"16 opened by hand, connected: {await Until(() => MyBrowser.Open(my), 15)}");
        vm.Pick(vm.Choices[^1]); vm.Download(); await Until(() => vm.Items[0].State is ItemState.Done or ItemState.Failed, 60); Note("17 made-up cookies: " + MyBrowser.Jar(my, "127.0.0.1")?.Replace((char)10, ';')); Note($"17 one more download: {vm.Items[0].State} {vm.Items[0].Error} | memory: " + await Hand("memory"));
        Note("19 closed, and its helper gone: " + await Hand("cut")); await Until(() => !MyBrowser.Open(my), 10); MyBrowser.Stale(my, "127.0.0.1");
        await Read(page + "&9"); Note("19 | " + Say());
        vm.OpenSignIn(); await Until(() => vm.HasError && !vm.Signing && !vm.IsReading, 40); Note("19 pressed, it does not answer | " + Say());
        vm.OpenSignIn(); await Until(() => vm.SettingUp, 10); Note($"19 pressed again, the steps: {vm.SettingUp}"); vm.CancelSetup(); Note("19 canceled | " + Say());
        vm.OpenSignIn(); await Until(() => vm.SettingUp, 10); await Task.Delay(800); Note("19 the hand: " + await Hand("icon"));
        Note($"19 connected: {await Until(() => vm.SetupDone, 30)}, read by itself: {await Until(() => vm.HasInfo, 40)} | " + Say());
        // His case: the extension is off, the app gives up waiting and shows the steps, and then it is switched on.
        Note("21 the hand: " + await Hand("toggle off")); await Until(() => !MyBrowser.Open(my), 10); MyBrowser.Stale(my, "127.0.0.1");
        await Read(page + "&10"); Note("21 switched off | " + Say());
        vm.OpenSignIn(); await Until(() => vm.HasError && !vm.Signing && !vm.IsReading, 40); Note("21 pressed | " + Say());
        vm.OpenSignIn(); await Until(() => vm.SettingUp, 10); Note($"21 the steps: {vm.SettingUp}"); t.Restart();
        Note("21 the hand: " + await Hand("toggle on")); Note($"21 switched on: connected {await Until(() => MyBrowser.Open(my), 20)}, steps ended {await Until(() => !vm.SettingUp, 8)}, read by itself {await Until(() => vm.HasInfo, 20)} in {t.ElapsedMilliseconds} ms | " + Say());
        if (vm.SettingUp) vm.CancelSetup();
        // The connected one turns up by itself while the steps are in view: they stay, and "Go on" ends them.
        Note("22 the hand: " + await Hand("cut")); MyBrowser.Stale(my, "127.0.0.1"); await Read(page + "&11"); vm.OpenSignIn(); await Until(() => vm.HasError && !vm.Signing && !vm.IsReading, 40);
        vm.OpenSignIn(); await Until(() => vm.SettingUp, 10); await Task.Delay(900); Note($"22 the steps: {vm.SettingUp}, go on {vm.SetupBack}"); await Hand("start");
        Note($"22 it turns up: {await Until(() => MyBrowser.Open(my), 20)}"); await Task.Delay(1200); Note($"22 steps stay {vm.SettingUp}, go on {vm.SetupBack}"); Snap("back"); vm.GoOn();
        Note($"22 gone on: {await Until(() => !vm.SettingUp, 8)}, read by itself {await Until(() => vm.HasInfo, 20)} | " + Say());
        cookie = "login=good-one; Max-Age=86400"; await Hand("go " + page); Note("19 closed: " + await Hand("quit"));
        Note("18 cookies files left: " + Directory.GetFiles(Engine.CacheDir, "cookies-*").Length);
        site.Stop();
    }

    /// <summary>A whole list with a dead video in it, every way it can go (work/standin/dead.ps1: the real engine, made to fail).</summary>
    private static async Task DeadCheck(MainViewModel vm, string link, Action<string> Note, Action<string> Snap)
    {
        string box = Environment.GetEnvironmentVariable("LIST_BOX")!, root = vm.SaveDir;
        string[] ids = [.. vm.Entries.Select(x => x.Id)];
        async Task<bool> Until(Func<bool> ok, double s) { var w = System.Diagnostics.Stopwatch.StartNew(); while (!ok() && w.Elapsed.TotalSeconds < s) await Task.Delay(50); return ok(); }
        void Put(string name, string text) { string f = Path.Combine(box, name); if (text.Length == 0) File.Delete(f); else File.WriteAllText(f, text); }
        string Tree() => string.Join(" ; ", Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(root, f)).OrderBy(f => f));
        void Row(string n, DownloadItem i) { Note($"{n} | {i.State} | {i.Word}{i.Meta} | {i.Label} | got {i.Req.Got?.Length ?? 0} of {i.Req.Total} wants {i.SignInFailed} | {i.File?.Replace(root, "~")} | memory {Lists.Taken(i.Req.ListId).Count}"); Note("   on disk: " + Tree()); }
        bool Ended(DownloadItem i) => i.State is ItemState.Done or ItemState.Failed;
        async Task<DownloadItem> Get(string n, bool only = false, int pick = 0)
        {
            root = Path.Combine(Path.GetDirectoryName(box)!, "files", n); Directory.CreateDirectory(root); vm.SaveDir = root;
            vm.Clear(); await Task.Delay(300); vm.LinkText = link; await Until(() => vm.HasInfo, 60); vm.Pick(vm.Choices[^1]);
            vm.NewOnly = only;
            vm.Download(); return vm.Items[0];
        }
        void Fresh() { try { Directory.Delete(Lists.Dir, true); } catch (IOException) { } }
        vm.Clear();
        // 1: the second is dead, then tried again as dead as ever, then mended.
        Fresh(); Put("fail.txt", ids[1]); var i = await Get("1"); await Until(() => Ended(i), 90); Row("1 one is dead", i); await Task.Delay(400); Snap("1");
        vm.First(i); await Until(() => Ended(i), 60); Row("1 tried again, still dead", i);
        Put("fail.txt", ""); vm.First(i); await Until(() => Ended(i), 60); await Task.Delay(700); Row("1 tried again, it is back", i);
        // 2: nothing finishes.
        Fresh(); Put("fail.txt", "all"); i = await Get("2"); await Until(() => Ended(i), 60); Row("2 nothing finished", i);
        Put("fail.txt", ""); vm.First(i); await Until(() => Ended(i), 90); await Task.Delay(700); Row("2 tried again", i);
        // 3: the first is dead; cleared off the list, undone, tried again; its folder has been renamed meanwhile.
        Fresh(); Put("fail.txt", ids[0]); i = await Get("3"); await Until(() => Ended(i), 90); Row("3 the first is dead", i);
        vm.Remove(i); await Task.Delay(600); vm.Undo(); Row("3 cleared and undone", i);
        Directory.Move(i.File!, i.File! + " mine"); Put("fail.txt", ""); vm.First(i); await Until(() => Ended(i), 60); await Task.Delay(700); Row("3 its folder renamed, tried again", i);
        // 4: cleared for good: what came stays, the half-made goes.
        Fresh(); Put("fail.txt", ids[1]); i = await Get("4"); await Until(() => Ended(i), 90); MainViewModel.UndoSeconds = 1; vm.Remove(i); await Task.Delay(4500); Note("4 cleared for good | " + Tree()); MainViewModel.UndoSeconds = 60;
        // 5: a sign-in wanted; nothing is signed in. The row waits for one and goes by itself when one is picked.
        Fresh(); Put("fail.txt", ids[1]); Put("why.txt", "Sign in to confirm your age. Use --cookies"); i = await Get("5"); await Until(() => Ended(i), 90); Row("5 a sign-in wanted", i);
        Put("fail.txt", ""); Put("why.txt", ""); string jar = Path.Combine(box, "jar.txt"); File.WriteAllText(jar, "# Netscape HTTP Cookie File\n");
        vm.SetSignIn("file:" + jar); bool went = await Until(() => i.State == ItemState.Done, 60); await Task.Delay(700); Row($"5 one picked, gone by itself {went}", i); vm.SetSignIn("");
        // 6: paused in the second, resumed into its end; nothing is delivered while it is paused.
        Fresh(); Put("slow.txt", "300K"); Put("fail.txt", ids[1]); i = await Get("6"); await Until(() => i.Taken.Length > 0 || Ended(i), 120);
        Put("fail.txt", ""); Row("6 the first is in", i);
        vm.First(i); await Until(() => i.State == ItemState.Paused, 20); await Task.Delay(500); Row("6 paused", i); Put("slow.txt", "");
        Put("fail.txt", ids[1]); vm.First(i); await Until(() => Ended(i), 90); Row("6 resumed", i);
        // 7: canceled while the later try is under way, undone, resumed.
        Put("fail.txt", ""); Put("slow.txt", "100K"); vm.First(i); await Until(() => i.Fraction > 0.02 && i.Proc is not null, 20); await Task.Delay(2500); vm.Remove(i); await Until(() => i.State == ItemState.Paused, 20); await Task.Delay(400);
        Row("7 canceled in the later try", i); vm.Undo(); Put("slow.txt", ""); Row("7 undone", i); vm.First(i); await Until(() => Ended(i), 60); await Task.Delay(700); Row("7 resumed", i);
        // 8: only the new ones, one dead, after one of the list came before.
        Fresh(); Put("fail.txt", ids[1]); i = await Get("8"); await Until(() => Ended(i), 90); Row("8 a list with one dead", i);
        var later = await Get("8", only: true); Note($"8 only the new ones: {string.Join(",", later.Req.Ids ?? [])} joins {later.Req.AddTo?.Replace(root, "~")}");
        await Until(() => Ended(later), 60); Row("8 only the new, dead", later); Put("fail.txt", ""); vm.First(later); await Until(() => Ended(later), 60); await Task.Delay(700); Row("8 only the new, back", later);
        vm.First(i); await Until(() => Ended(i), 60); await Task.Delay(700); Row("8 the first row, tried again after that", i);
        // 9: only the new ones of a list never taken, one dead.
        Fresh(); Put("fail.txt", ids[0]); i = await Get("9"); i.Req.Adding = true; i.Req.Ids = ids; await Until(() => Ended(i), 90); Row("9 new ones, one dead", i);
        Put("fail.txt", ""); vm.First(i); await Until(() => Ended(i), 60); await Task.Delay(700); Row("9 tried again", i);
        // 10: lost in the middle of delivering: what is written in the working folder is believed.
        Fresh(); Put("fail.txt", ids[1]); i = await Get("10"); await Until(() => Ended(i), 90); i.Req.Got = null; i.File = null; i.Req.Playlist = false; Put("fail.txt", "");
        vm.First(i); await Until(() => Ended(i), 60); await Task.Delay(700); Row("10 forgotten by the list, tried again", i);
        // 11: many already came, with names of every kind: more than a command line holds.
        Fresh(); Put("fail.txt", ids[1]); i = await Get("11"); await Until(() => Ended(i), 90); i.Req.Got = [.. i.Req.Got ?? [], .. Enumerable.Range(0, 4000).Select(n => $"a&b'c\"\\é {n}")]; Put("fail.txt", "");
        vm.First(i); await Until(() => Ended(i), 90); await Task.Delay(700); Note($"11 | {i.State} {i.Word} {i.Error} | " + Tree());
        // 12: the folder cannot be written into halfway: the file is held open by something.
        Fresh(); Put("fail.txt", ids[1]); Put("slow.txt", ""); i = await Get("12"); await Until(() => i.Taken.Length > 0, 90);
        string stage = Engine.StagePath(i.Req, i.Id), made = Path.Combine(stage, i.Taken[0].Name); FileStream? hold = null; for (int go = 0; go < 100 && hold is null; go++) try { hold = new FileStream(made, FileMode.Open, FileAccess.Read, FileShare.Read); } catch (IOException) { await Task.Delay(20); }
        await Until(() => Ended(i), 60); Row($"12 held open {hold is not null}", i); hold?.Dispose(); vm.First(i); await Until(() => Ended(i), 60); Row("12 let go, tried again", i);
        // 13: one whole list with nothing wrong, as ever.
        Fresh(); Put("fail.txt", ""); i = await Get("13"); await Until(() => Ended(i), 90); await Task.Delay(700); Row("13 nothing wrong", i);
        // 14: queued unread beside another link, one dead.
        Fresh(); Put("fail.txt", ids[1]); root = Path.Combine(Path.GetDirectoryName(box)!, "files", "14"); Directory.CreateDirectory(root); vm.SaveDir = root;
        vm.Clear(); await Task.Delay(300); vm.LinkText = link + "\n" + link + "&x=1"; await Until(() => vm.HasInfo, 60); vm.Pick(vm.Choices[^1]); vm.Download(); var two = vm.Items.Take(2).ToArray(); vm.Remove(two[0]); i = two[1];
        await Until(() => Ended(i), 90); Row($"14 unread ({i.Title})", i); Put("fail.txt", ""); vm.First(i); await Until(() => Ended(i), 60); await Task.Delay(700); Row("14 tried again", i);
        // 15: kept over a restart (the saved row, read back as the next start does).
        Fresh(); Put("fail.txt", ids[1]); i = await Get("15"); await Until(() => Ended(i), 90); vm.SaveNow(); var back = new MainViewModel().Items.First(x => x.Id == i.Id); Row("15 read back", back);
        // 16: the dead one has left the list: nothing more to take is not a failure.
        Put("fail.txt", ""); Put("gone.txt", ids[1]); vm.First(i); await Until(() => Ended(i), 60); await Task.Delay(700); Row("16 the dead one left the list", i); Put("gone.txt", "");
        // 18: one video twice in a list, the second of the two still here from a try that was cut off.
        Fresh(); Put("fail.txt", ids[1]); i = await Get("18"); await Until(() => Ended(i), 90); string left = Engine.StagePath(i.Req, i.Id);
        File.WriteAllText(Path.Combine(left, "7 - the same again.mp3"), "whole"); Engine.NoteIds(left, [(ids[0], "7 - the same again.mp3")]);
        Put("fail.txt", ""); Put("gone.txt", ids[1]); vm.First(i); await Until(() => Ended(i), 60); await Task.Delay(700); Row("18 one video twice, then the dead one left the list", i); Put("gone.txt", "");
        // 19: nothing finished, half made, and then nothing left to take: the half made is never shown as a video.
        Fresh(); Put("fail.txt", "all"); i = await Get("19"); await Until(() => Ended(i), 60); File.WriteAllText(Path.Combine(Engine.StagePath(i.Req, i.Id), "1 - half.f137.mp4"), "junk");
        Put("fail.txt", ""); Put("gone.txt", ids[0] + "' & id!='" + ids[1]); vm.First(i); await Until(() => Ended(i), 60); await Task.Delay(700); Row("19 half made, nothing left", i); Put("gone.txt", "");
        // 20: a sign-in is wanted and the one chosen cannot be used: what came before that is delivered.
        Fresh(); Put("fail.txt", ids[1]); Put("why.txt", "Sign in to confirm your age. Use --cookies"); vm.SetSignIn("file:" + Path.Combine(box, "no such.txt")); i = await Get("20"); await Until(() => Ended(i), 90); Row("20 the sign-in cannot be used", i);
        vm.SetSignIn(""); Put("why.txt", "");
        // 21: the missing one came meanwhile under a free name, through another row.
        Fresh(); Put("fail.txt", ids[1]); i = await Get("21"); await Until(() => Ended(i), 90); File.WriteAllText(Path.Combine(i.File!, "2 - Installing Flamenco in 5 minutes.mp3"), "the user's own"); Put("fail.txt", "");
        later = await Get("21", only: true); await Until(() => Ended(later), 60); vm.First(i); await Until(() => Ended(i), 60); await Task.Delay(700); Row("21 it came under a free name meanwhile", i);
        // 22: 18 again, with the notes held by something: nothing is thrown away.
        Fresh(); Put("fail.txt", ids[1]); i = await Get("22"); await Until(() => Ended(i), 90); left = Engine.StagePath(i.Req, i.Id);
        File.WriteAllText(Path.Combine(left, "7 - the same again.mp3"), "whole"); Engine.NoteIds(left, [(ids[0], "7 - the same again.mp3")]);
        Put("fail.txt", ""); Put("gone.txt", ids[1]); using (new FileStream(Path.Combine(left, Engine.IdsFile), FileMode.Open, FileAccess.Read, FileShare.None)) { vm.First(i); await Until(() => Ended(i), 60); await Task.Delay(700); Row("22 the notes held", i); }
        vm.First(i); await Until(() => Ended(i), 60); await Task.Delay(700); Row("22 let go", i); Put("gone.txt", "");
        // 23: queued unread, a sign-in wanted, and the one chosen cannot be used.
        Fresh(); Put("fail.txt", ids[1]); Put("why.txt", "Sign in to confirm your age. Use --cookies"); vm.SetSignIn("file:" + Path.Combine(box, "no such.txt")); root = Path.Combine(Path.GetDirectoryName(box)!, "files", "23"); Directory.CreateDirectory(root); vm.SaveDir = root;
        vm.Clear(); await Task.Delay(300); vm.LinkText = link + "\n" + link + "&x=1"; await Until(() => vm.HasInfo, 60); vm.Pick(vm.Choices[^1]); vm.Download(); two = vm.Items.Take(2).ToArray(); vm.Remove(two[0]); i = two[1];
        await Until(() => Ended(i), 90); Row($"23 unread, the sign-in cannot be used ({i.Title})", i); vm.SetSignIn(""); Put("why.txt", "");
        // 24: paused with one finished and one half made; the half made one leaves the list before it is resumed.
        Fresh(); Put("slow.txt", "300K"); Put("fail.txt", ""); i = await Get("24"); await Until(() => i.Taken.Length > 0, 120); vm.First(i); await Until(() => i.State == ItemState.Paused, 20); await Task.Delay(500);
        File.WriteAllText(Path.Combine(Engine.StagePath(i.Req, i.Id), "2 - half.f137.mp4"), "junk"); Put("slow.txt", ""); Put("gone.txt", ids[1]); vm.First(i); await Until(() => Ended(i), 60); await Task.Delay(700); Row("24 resumed, the half made one has left the list", i); Put("gone.txt", "");
        // 25: places in the list have shifted since they were picked; and the folder renamed with nothing left to take.
        Fresh(); Put("fail.txt", ids[0]); i = await Get("25"); await Until(() => Ended(i), 90); i.Req.Items = "2"; i.Req.Ids = ids; Put("fail.txt", ""); vm.First(i); await Until(() => Ended(i), 60); await Task.Delay(700); Row("25 places shifted", i);
        Fresh(); Put("fail.txt", ids[1]); i = await Get("26"); await Until(() => Ended(i), 90); Directory.Move(i.File!, i.File! + " mine"); Put("fail.txt", ""); Put("gone.txt", ids[1]); vm.First(i); await Until(() => Ended(i), 60); await Task.Delay(700); Row("26 renamed, nothing left", i); Put("gone.txt", "");
        // 27: picked by place and by id, paused with the first in, the places shift, resumed.
        Fresh(); Put("slow.txt", "300K"); Put("fail.txt", ""); i = await Get("27"); i.Req.Items = "1,2"; i.Req.Ids = ids; await Until(() => i.Taken.Length > 0, 120); vm.First(i); await Until(() => i.State == ItemState.Paused, 20); await Task.Delay(500);
        Put("slow.txt", ""); i.Req.Items = "1"; vm.First(i); await Until(() => Ended(i), 60); await Task.Delay(700); Row("27 places shifted while paused", i);
        // 29: paused before any of it was in, and the places shift.
        Fresh(); Put("slow.txt", "100K"); i = await Get("29"); i.Req.Items = "1,2"; i.Req.Ids = ids; await Until(() => i.Fraction > 0.02, 60); vm.First(i); await Until(() => i.State == ItemState.Paused, 20); await Task.Delay(500);
        Put("slow.txt", ""); i.Req.Items = "1"; vm.First(i); await Until(() => Ended(i), 60); await Task.Delay(700); Row("29 paused before the first, places shifted", i);
        // 30: all of it finished in the working folder, and the site does not answer when it is resumed.
        Fresh(); Put("slow.txt", "300K"); i = await Get("30"); await Until(() => i.Taken.Length > 0, 120); vm.First(i); await Until(() => i.State == ItemState.Paused, 20); await Task.Delay(500); Put("slow.txt", "");
        left = Engine.StagePath(i.Req, i.Id); File.WriteAllText(Path.Combine(left, "2 - B.mp3"), "whole"); Engine.NoteIds(left, [(ids[1], "2 - B.mp3")]); Put("fail.txt", "all"); Put("why.txt", "Unable to download webpage: timed out");
        vm.First(i); await Until(() => Ended(i), 60); await Task.Delay(700); Row("30 all finished, the site does not answer", i); Put("fail.txt", ""); Put("why.txt", "");
        // 28: a first try leaves something half made, the second, signed in, brings everything.
        Fresh(); Put("fail.txt", ids[1]); Put("why.txt", "Sign in to confirm your age. Use --cookies"); vm.SetSignIn("file:" + jar); Put("once.txt", "1"); i = await Get("28"); await Until(() => Ended(i), 90); await Task.Delay(700); Row("28 the second try, signed in, brings it all", i); vm.SetSignIn(""); Put("why.txt", ""); Put("fail.txt", ""); Put("once.txt", "");
        // 31: as 8, and what the other row brought is not the same to the byte (the site handed out another cover picture).
        Fresh(); Put("fail.txt", ids[1]); i = await Get("31"); await Until(() => Ended(i), 90); Put("fail.txt", ""); later = await Get("31", only: true); await Until(() => Ended(later), 60);
        // 32: and when that file has been thrown away since, or was taken another way, it is taken.
        if (later.File is { } at31) foreach (string f in Directory.GetFiles(at31, "2 - *")) File.AppendAllText(f, "another cover");
        vm.First(i); await Until(() => Ended(i), 60); await Task.Delay(700); Row("31 brought by another row, not the same to the byte", i);
        Fresh(); Put("fail.txt", ids[1]); i = await Get("32"); await Until(() => Ended(i), 90); Put("fail.txt", ""); later = await Get("32", only: true); await Until(() => Ended(later), 60);
        if (later.File is { } at32) foreach (string f in Directory.GetFiles(at32, "2 - *")) File.Delete(f);
        vm.First(i); await Until(() => Ended(i), 60); await Task.Delay(700); Row("32 brought by another row, and thrown away since", i);
        Fresh(); Put("fail.txt", ids[1]); i = await Get("33"); await Until(() => Ended(i), 90); Put("fail.txt", ""); later = await Get("33", only: true); later.Req.Quality = "128K"; await Until(() => Ended(later), 60);
        vm.First(i); await Until(() => Ended(i), 60); await Task.Delay(700); Row("33 brought by another row another way", i);
        // 17: a reason a newer engine might mend: there is none newer, so it ends as it would have, with what came.
        Fresh(); Put("fail.txt", ids[1]); Put("why.txt", "Something odd"); i = await Get("17"); await Until(() => Ended(i), 120); Row("17 an odd reason", i); Put("why.txt", "");
    }

    /// <summary>The card that fills in, on real links and with the site's quick answer slow, missing or for a link that has gone.</summary>
    private static async Task FillCheck(MainWindow window, MainViewModel vm, string link, Action<string> Note, Action<string> Snap)
    {
        string box = Environment.GetEnvironmentVariable("LIST_BOX")!;
        var real = vm.AskGlance; var w = System.Diagnostics.Stopwatch.StartNew(); string last = ""; var lines = new List<string>(); var heights = new List<(double At, double H)>(); bool on = true;
        string Now() => $"card {vm.HasCard} filling {vm.Filling} shape {vm.ShowShape} info {vm.HasInfo} error {vm.HasError} | '{vm.Title}' by '{vm.DetailBy}' rest '{(vm.RestIn ? vm.DetailRest : "")}' picture {vm.PictureIn} | {string.Join(", ", vm.Choices.Select(c => (c.IsOn ? "*" : "") + (c.Known ? c.Label : "?") + (c.Sized ? " " + c.Sub : "")))} | {(vm.HasSeen ? vm.SeenText : "")} {(vm.ShowNew ? "list rows" : "")}";
        void Frame(TimeSpan _) { heights.Add((w.Elapsed.TotalMilliseconds, window.ClientSize.Height)); string n = Now(); if (n != last) { last = n; lines.Add($"   {w.ElapsedMilliseconds,5} ms {n}"); } if (on) window.RequestAnimationFrame(Frame); }
        window.RequestAnimationFrame(Frame);
        async Task<bool> Until(Func<bool> ok, double s) { var t = System.Diagnostics.Stopwatch.StartNew(); while (!ok() && t.Elapsed.TotalSeconds < s) await Task.Delay(20); return ok(); }
        void Say(string name)
        {
            Note(name); foreach (string l in lines) Note(l);
            // The way the window's height went: how far, how often it turned round, and the longest single step.
            int turns = 0; double way = 0, most = 0, dir = 0; for (int k = 1; k < heights.Count; k++) { double d = heights[k].H - heights[k - 1].H; if (Math.Abs(d) < 0.5) continue; if (dir * d < 0) turns++; dir = d; way += Math.Abs(d); most = Math.Max(most, Math.Abs(d)); }
            Note($"   height {heights.FirstOrDefault().H:0} to {heights.LastOrDefault().H:0}, way {way:0}, turns {turns}, longest step {most:0}, after the card was up {(heights.Where(h => h.At > 700).Select(h => h.H).DefaultIfEmpty(0).Max() - heights.Where(h => h.At > 700).Select(h => h.H).DefaultIfEmpty(0).Min()):0}");
        }
        async Task Paste(string text) { vm.Clear(); await Task.Delay(800); Begin(); vm.LinkText = text; }
        void Begin() { w.Restart(); heights.Clear(); lines.Clear(); last = ""; }
        async Task Done(string name) { await Until(() => vm.HasInfo || vm.HasError, 60); await Task.Delay(700); Say(name); }
        string video = "https://www.youtube.com/watch?v=aqz-KE-bpKQ", small = "https://youtu.be/jNQXAC9IVRw", vimeo = "https://vimeo.com/76979871";
        await Paste(video); foreach (int at in (int[])[60, 120, 200, 300, 450, 700]) { while (w.ElapsedMilliseconds < at) await Task.Delay(5); Snap("a" + at); } await Until(() => vm.HasInfo, 60); foreach (int at in (int[])[0, 80, 160, 400]) { await Task.Delay(at); Snap("b" + at); } await Done("1 a YouTube video");
        await Paste(small); await Done("2 a small one, fewer sizes"); Snap("small");
        await Paste(link); await Task.Delay(350); Snap("list-early"); await Done("3 a list"); Snap("list"); Note($"   toggles: new {vm.NewOnly}, following {vm.Following}, {vm.PickText}");
        await Paste(vimeo); await Done("4 Vimeo");
        await Paste("https://samplelib.com/lib/preview/mp4/sample-5s.mp4"); await Done("5 a site with no lookup, as before");
        vm.AskGlance = async (g, ct) => { await Task.Delay(6000, ct); return ("LATE", "LATE", ""); };
        await Paste(video); await Done("6 the lookup is slower than the read"); await Task.Delay(5000); Note("   later still: " + vm.Title);
        vm.AskGlance = (g, ct) => Task.FromResult(("", "", ""));
        await Paste(video); await Done("7 the lookup says nothing");
        vm.AskGlance = (g, ct) => throw new InvalidOperationException("x");
        await Paste(video); await Done("8 the lookup breaks");
        vm.AskGlance = real;
        await Paste("https://www.youtube.com/watch?v=aqz-KE-bpKz"); await Done("9 no such video"); Snap("error");
        await Paste(video); await Task.Delay(120); vm.LinkText = small; await Task.Delay(200); Snap("other"); await Done("10 another link while it fills in");
        await Paste(video); await Until(() => vm.HasInfo, 60); await Task.Delay(500); Begin(); vm.LinkText = small; await Done("11 another link over a full card");
        await Paste(video); await Task.Delay(400); vm.Clear(); await Task.Delay(900); Say("12 cleared while it fills in");
        await Paste(video); await Task.Delay(400); int rows = vm.Items.Count; vm.Download(); Note($"13 Download pressed early: rows {vm.Items.Count - rows}, enabled {window.FindControl<Button>("GoButton")!.IsEffectivelyEnabled}"); await Until(() => vm.HasInfo, 60); await Task.Delay(400); Note($"   then: enabled {window.FindControl<Button>("GoButton")!.IsEffectivelyEnabled}"); vm.Pick(vm.Choices[^1]); Note("   picked: " + vm.CardDir.Length + " " + string.Join(",", vm.Choices.Select(c => c.IsOn)));
        vm.Download(); await Task.Delay(120); Snap("gone"); await Task.Delay(700); Note("   downloading: " + (vm.Items.Count - rows) + " thumb " + (vm.Items[0].Thumb is not null) + " " + vm.Items[0].Title); var item = vm.Items[0]; await Until(() => item.State is ItemState.Done or ItemState.Failed, 90); Note("   " + item.State);
        await Paste(video); await Task.Delay(300); Snap("seen"); await Done("14 one grabbed before");
        await Paste(video + "\n" + small); await Done("15 two links");
        var types = new[] { video, small, link, vimeo, "https://www.youtube.com/shorts/aqz-KE-bpKQ?feature=share", "https://music.youtube.com/watch?v=aqz-KE-bpKQ&list=RDAMVM", "https://m.youtube.com/watch?app=desktop&v=aqz-KE-bpKQ&t=3s", "https://www.youtube.com/@name", "https://www.youtube.com/watch?v=short", "https://vimeo.com/76979871/abc123", "https://vimeo.com/channels/staffpicks", "https://notyoutube.com/watch?v=aqz-KE-bpKQ", "https://youtube.com.evil.io/watch?v=aqz-KE-bpKQ", "https://youtu.be/" };
        foreach (string t in types) Note($"16 {t} -> {Glance.For(t)?.Ask ?? "none"}");
        // 18: no such video, tried again by hand; and the same card again after that.
        await Paste("https://www.youtube.com/watch?v=aqz-KE-bpKz"); await Until(() => vm.HasError, 60); await Task.Delay(500); Begin(); vm.Retry(); await Done("18 no such video, tried again");
        await Paste(video); await Until(() => vm.HasInfo, 60); vm.LinkText = "https://www.youtube.com/watch?v=aqz-KE-bpKz"; await Until(() => vm.HasError, 60); await Task.Delay(700); Note("18 after a full card | " + Now()); vm.Clear(); await Task.Delay(700); vm.Undo(); await Task.Delay(100); Note("18 undone | " + Now()); await Until(() => vm.HasError, 60);
        // 17: the folder symbol of a list that did not all come.
        vm.Clear(); string home = Path.Combine(box, "A list"); Directory.CreateDirectory(home); var some = new DownloadItem { Title = "Cabin building, the whole series", Label = "Audio only", File = home, Error = "This video is private.", Req = new Request { Url = link, Dir = vm.SaveDir, Playlist = true, Got = ["a", "b", "c"], Total = 4 } };
        some.State = ItemState.Failed; vm.Items.Insert(0, some); some.Shown = true; await Task.Delay(700); Note($"17 folder {some.ShowFolder} '{some.FolderText}' | {some.Word}{some.Meta}"); Snap("some");
        Directory.Delete(home); some.Refresh(); Note($"   its folder gone: {some.ShowFolder}"); on = false;
        await Task.CompletedTask;
    }

    /// <summary>Copying, on a window station of its own (work/standin/copy.ps1): its clipboard is not the user's.</summary>
    private static async Task CopyCheck(MainViewModel vm, Action<string> Note, Action<string> Snap)
    {
        string box = Environment.GetEnvironmentVariable("LIST_BOX")!, hold = Path.Combine(box, "hold"), held = Path.Combine(box, "held"), file = Path.Combine(box, "a song.mp3");
        File.WriteAllText(file, "x");
        var i = new DownloadItem { Title = "A song", Label = "Audio only", Req = new Request { Url = "https://example.com/watch?v=1" }, File = file, Bytes = 9 << 20 };
        i.State = ItemState.Done; vm.Items.Insert(0, i); i.Shown = true; vm.Clear();
        async Task Try(string n, Action act)
        {
            string was = i.Meta; var w = System.Diagnostics.Stopwatch.StartNew(); act();
            while (i.Meta == was && w.Elapsed.TotalSeconds < 15) await Task.Delay(20);
            Note($"{n} | {w.ElapsedMilliseconds} ms | {i.Word}{i.Meta}"); await Task.Delay(300); Snap(n.Split(' ')[0]);
            await Task.Delay(5400); Note($"   after a moment | {i.Word}{i.Meta}");
        }
        async Task Hold(bool on) { if (on) File.WriteAllText(hold, ""); else File.Delete(hold); for (int go = 0; go < 100 && File.Exists(held) != on; go++) await Task.Delay(50); }
        await Try("1 the link", () => vm.CopyLink(i)); Note("   there: " + File.ReadAllText(Path.Combine(box, "there.txt")));
        await Try("2 the file", () => vm.CopyFile(i)); Note("   there: " + File.ReadAllText(Path.Combine(box, "there.txt")));
        await Hold(true); await Try("3 the file, the clipboard held", () => vm.CopyFile(i)); await Try("4 the link, the clipboard held", () => vm.CopyLink(i));
        async void Later() { await Task.Delay(700); await Hold(false); }
        Later(); await Try("5 the link, held a moment", () => vm.CopyLink(i)); Note("   there: " + File.ReadAllText(Path.Combine(box, "there.txt")));
        await Hold(true); vm.CopyLink(i); await Task.Delay(300); Later(); await Try("8 the link while held, then the file", () => vm.CopyFile(i)); Note("   there: " + File.ReadAllText(Path.Combine(box, "there.txt")));
        File.Move(file, file + ".moved"); await Try("6 the file has gone", () => vm.CopyFile(i)); File.Move(file + ".moved", file);
        await Try("7 the file, then the app closes", () => vm.CopyFile(i));
    }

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
        if (Environment.GetEnvironmentVariable("GRAB_SOUNDDIR") is { Length: > 0 } soundDir) { Directory.CreateDirectory(soundDir); vm.SoundDir = soundDir; Note($"sound to | {vm.SoundDirText}"); }
        if (Environment.GetEnvironmentVariable("GRAB_NAMES") is { Length: > 0 } names) { vm.SetNames(names); Note($"names | {vm.NamesText} | {vm.NamesExample}"); }
        string? act0 = Environment.GetEnvironmentVariable("GRAB_ACT");
        if (act0 == "signin")
        {
            // Every way a sign-in can come or change, with a stand-in engine (work/standin) and stand-in browser folders.
            string box = Environment.GetEnvironmentVariable("GRAB_PROFILES")!, calls = Path.Combine(box, "calls.txt"), good = Path.Combine(box, "good"), jar = Path.Combine(box, "jar.txt");
            string ff = Path.Combine(box, "Mozilla", "Firefox", "Profiles", "a.default", "cookies.sqlite");
            foreach (string f in new[] { ff }) { Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllText(f, "x"); }
            int Calls() => File.Exists(calls) ? File.ReadAllLines(calls).Length : 0;
            async Task<bool> Until(Func<bool> ok, double s) { var w = System.Diagnostics.Stopwatch.StartNew(); while (!ok() && w.Elapsed.TotalSeconds < s) await Task.Delay(50); return ok(); }
            async Task Fresh(string source) { vm.Clear(); vm.SetSignIn(source); File.Delete(good); await Task.Delay(300); vm.LinkText = link; await Until(() => vm.HasError || vm.HasInfo, 60); }
            string Say() => $"card {vm.HasInfo} | error {vm.HasError} | retry {vm.CanRetry} | change {vm.CanSignIn} | {vm.Error}";
            await Fresh(""); Note("1 off | " + Say()); await Task.Delay(500); Snap("off");
            File.WriteAllText(good, ""); vm.SetSignIn("firefox"); Note($"1 picking Firefox reads it by itself: {await Until(() => vm.HasInfo, 30)}");
            await Fresh("firefox"); Note("2 firefox | " + Say());
            int before = Calls(); await Task.Delay(12000); Note($"2 nothing changed for 12 s: {Calls() - before} tries");
            File.WriteAllText(good, ""); File.AppendAllText(ff, "signed in"); Note($"2 signing in reads it by itself: {await Until(() => vm.HasInfo, 30)}");
            await Fresh("firefox"); before = Calls(); var busy = System.Diagnostics.Stopwatch.StartNew();
            while (busy.Elapsed.TotalSeconds < 60) { File.AppendAllText(ff, "."); await Task.Delay(500); }
            Note($"3 a browser in use for 60 s: {(Calls() - before) / 2.0} tries (a try is a read signed out, then signed in) | {Say()}");
            File.WriteAllText(good, ""); File.AppendAllText(ff, "!"); vm.Returned(); await Task.Delay(8200); vm.Returned(); Note($"3 coming back to the window reads it: {await Until(() => vm.HasInfo, 20)}");
            await Fresh("firefox"); File.WriteAllText(good, ""); vm.Retry(); Note($"4 Try again reads it: {await Until(() => vm.HasInfo, 30)}");
            File.WriteAllText(jar, "# Netscape HTTP Cookie File\nbad"); await Fresh("file:" + jar); Note("5 file | " + Say());
            File.WriteAllText(jar, "# Netscape HTTP Cookie File\ngood-one"); Note($"5 a fresh file reads it by itself: {await Until(() => vm.HasInfo, 30)}");
            vm.Clear(); vm.SetSignIn("firefox"); await Fresh("firefox"); vm.SetSignIn(""); Note($"8 off promises nothing: {!vm.Error.Contains("by itself")}"); vm.Clear(); vm.SetSignIn("firefox"); File.Delete(good); await Task.Delay(300); vm.FromBrowser(link); await Until(() => vm.HasError, 60); before = Calls(); Note("8 sent by the browser | " + Say());
            File.WriteAllText(good, ""); File.AppendAllText(ff, "again"); await Task.Delay(12000); Note($"8 left alone when the sign-in changes: {Calls() == before && !vm.HasInfo}");
            vm.Clear(); vm.Undo(); await Until(() => vm.HasError, 60); Note($"8 undone, still not read signed in: {!vm.HasInfo && !File.ReadLines(calls).Skip(before).Any(l => l.Contains("--cookies"))} | " + Say());
            vm.Retry(); Note($"8 Try again reads it signed in: {await Until(() => vm.HasInfo, 30)}");
            string slow = Path.Combine(box, "slow"); File.WriteAllText(slow, "");
            await Fresh("firefox"); before = Calls(); busy.Restart(); while (busy.Elapsed.TotalSeconds < 60) { File.AppendAllText(ff, "."); await Task.Delay(500); }
            Note($"10 the same 60 s when each read takes 4 s: {(Calls() - before) / 2.0} tries | {Say()}");
            await Fresh("firefox"); await Task.Delay(8500); File.AppendAllText(ff, "x"); before = Calls(); await Until(() => Calls() > before, 20); vm.SetSignIn("file:" + jar);
            Note($"11 a good file picked while a try runs is tried: {await Until(() => vm.HasInfo, 40)}");
            File.Delete(slow); vm.Clear(); vm.SetSignIn("firefox");
            // A row queued unread, beside another, that then wants a sign-in.
            vm.Clear(); File.Delete(good); await Task.Delay(300); vm.LinkText = link + " " + link + "&t=1"; await Until(() => vm.HasInfo, 20); vm.Pick(vm.Choices[^1]); vm.Download();
            await Until(() => vm.Items.Count == 2 && vm.Items.All(i => i.State == ItemState.Failed), 90); Note("9 rows | " + string.Join(" , ", vm.Items.Select(i => i.State + " " + i.SignInFailed + i.Meta)));
            File.WriteAllText(good, ""); var gone = vm.Items[0]; vm.Remove(gone); vm.Remove(vm.Items.First(i => i != gone)); await Task.Delay(4000); vm.Undo(); vm.Undo(); await Task.Delay(4000); File.AppendAllText(ff, "undone");
            Note($"9 they go again by themselves, taken off and put back first: {await Until(() => vm.Items.All(i => i.State == ItemState.Done), 90)}");
            Note("9 rows after | " + string.Join(" , ", vm.Items.Select(i => $"{i.State} wants {i.SignInFailed} gone {i.Gone} try {i.SignInTry} {i.Error} {i.WaitNote}")));
            window.Close(); return;
        }
        if (act0 is "mine" or "mine-again") { await MineCheck(vm, Note, Snap, act0 == "mine-again"); window.Close(); return; }
        if (act0 == "own") { await OwnCheck(vm, link, Note, Snap); window.Close(); return; }
        if (act0 == "glide")
        {
            // How smoothly the window moves from a pasted link to "Reading the link", and from there to the card: the
            // longest waits between two frames, several times over (the first is a fresh start's).
            await Task.Delay(1500);
            var gaps = new List<(double At, double Gap)>(); var since = System.Diagnostics.Stopwatch.StartNew(); double before = -1; bool on = true;
            void Frame(TimeSpan _) { double now = since.Elapsed.TotalMilliseconds; if (before >= 0) gaps.Add((before, now - before)); before = now; if (on) window.RequestAnimationFrame(Frame); }
            window.RequestAnimationFrame(Frame);
            string Worst() => string.Join(", ", gaps.OrderByDescending(g => g.Gap).Take(3).OrderBy(g => g.At).Select(g => $"{g.Gap:0} at {g.At:0}"));
            for (int i = 0; i < 4; i++)
            {
                gaps.Clear(); since.Restart(); before = 0;
                vm.LinkText = link; double set = since.Elapsed.TotalMilliseconds;
                await Task.Delay(800);
                Note($"paste {i + 1} | setting it took {set:0} ms | longest waits (ms, at ms after the paste): {Worst()}");
                while (!vm.HasInfo && !vm.HasError && watch.Elapsed < TimeSpan.FromSeconds(200)) { gaps.Clear(); await Task.Delay(1); }
                since.Restart(); before = 0; gaps.Clear();
                await Task.Delay(700); Note($"card  {i + 1} | {Worst()}");
                vm.Clear(); await Task.Delay(900);
            }
            on = false; window.Close(); return;
        }
        if (act0 == "pipe")
        try
        {
            // The browser's hand-over: a grabber: link given to a second start reaches this one over the pipe.
            Browser.Listen(l => { vm.LinkText = l; Note($"pipe | arrived {watch.ElapsedMilliseconds} ms | {l}"); });
            await Task.Delay(500);
            var psi = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, "grabber:" + Uri.EscapeDataString(link)) { UseShellExecute = false };
            psi.Environment["GRAB_SENDTEST"] = "1";
            using (var second = System.Diagnostics.Process.Start(psi))
                if (second is not null)
                {
                    using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                    try { await second.WaitForExitAsync(limit.Token); Note($"pipe | second start ended with {second.ExitCode} after {watch.ElapsedMilliseconds} ms"); }
                    catch (OperationCanceledException) { second.Kill(); Note("pipe | second start did not end"); }
                }
            while (vm.LinkText != link && watch.Elapsed < TimeSpan.FromSeconds(20)) await Task.Delay(25);
            Note($"pipe | box has the link: {vm.LinkText == link} | parsed back: {Browser.LinkIn("grabber:" + Uri.EscapeDataString(link)) == link} | junk refused: {Browser.LinkIn("grabber:javascript%3Aalert(1)") is null}");
            bool made = Browser.Register(); bool points = Browser.Registered;
            Browser.Unregister(AppContext.BaseDirectory);
            Note($"link handler (check's own key) | made {made} | points here {points} | removed {!Browser.Registered} | listener trouble: {Browser.LastError ?? "none"}");
        }
        catch (Exception e) { Note("pipe check failed: " + e); window.Close(); return; }
        else vm.LinkText = link;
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
        if (Environment.GetEnvironmentVariable("GRAB_PICK") is { Length: > 0 } pick && vm.Choices.FirstOrDefault(c => c.Label == pick) is { } choice) vm.Pick(choice);
        if (Environment.GetEnvironmentVariable("GRAB_TYPE") is { Length: > 0 } type && Array.IndexOf(vm.TypeOptions, vm.TypeOptions.FirstOrDefault(o => o.Contains(type, StringComparison.OrdinalIgnoreCase))) is >= 0 and var option) { vm.SetType(option); Note($"type {vm.TypeText}"); }
        if (Environment.GetEnvironmentVariable("GRAB_QUALITY") is { Length: > 0 } quality) { vm.SetQuality(quality); Note($"quality | shown {vm.ShowQuality} | {vm.QualityText}"); }
        if (Environment.GetEnvironmentVariable("GRAB_SUBS") is { Length: > 0 } lang)
        {
            Note($"subtitles offered | {string.Join(", ", vm.SubOptions.Select(o => o.Code + "=" + o.Label))} | picked first {vm.SubText}");
            if ((vm.SubOptions.FirstOrDefault(o => o.Code == lang).Code ?? vm.SubOptions.FirstOrDefault(o => o.Code.StartsWith(lang, StringComparison.Ordinal)).Code) is { } code) vm.SetSubLang(code);
            vm.Subs = true; Note($"subtitles | {vm.SubText} | shown {vm.ShowSubs}");
        }
        if (act0 == "fill") { await FillCheck(window, vm, link, Note, Snap); window.Close(); return; }
        if (act0 is "dead" or "copy") { await (act0 == "dead" ? DeadCheck(vm, link, Note, Snap) : CopyCheck(vm, Note, Snap)); window.Close(); return; }
        if (act0 == "pipe") { Note($"card | {vm.Title}"); window.Close(); return; }
        if (act0 == "follow")
        {
            // Follow the list, then make it look as if its last video had just come out: Look now must queue it, alone.
            vm.Following = true; await Task.Delay(800);
            Note($"followed | {vm.Following} | {vm.FollowingText}");
            // GRAB_FORGET: how many of its last videos have "just come out" (1 unless it says).
            int gone = int.TryParse(Environment.GetEnvironmentVariable("GRAB_FORGET"), out int many) ? many : 1;
            Lists.Forget(Lists.Seen(vm.ListIdForCheck!), vm.Entries.TakeLast(gone).Select(x => x.Id).ToArray());
            vm.Clear();
            var look = System.Diagnostics.Stopwatch.StartNew();
            vm.LookNow();
            while (vm.Items.Count == 0 && look.Elapsed < TimeSpan.FromSeconds(60)) await Task.Delay(50);
            Note($"looked {look.ElapsedMilliseconds} ms | rows {vm.Items.Count} | {string.Join(" || ", vm.Items.Select(i => i.Title + " | " + i.Req.Ids?.Length + " id(s) | " + i.Meta))}");
            while (vm.Items.Any(i => i.State is not (ItemState.Done or ItemState.Failed)) && look.Elapsed < TimeSpan.FromSeconds(300)) await Task.Delay(100);
            foreach (var item in vm.Items) Note($"{item.State} | {item.Title} | {item.Word}{item.Meta} | {item.File}");
            vm.LookNow(); await Task.Delay(500);
            while (vm.FollowingText == "Checking now" && look.Elapsed < TimeSpan.FromSeconds(360)) await Task.Delay(100);
            while (vm.Items.Any(i => i.State is not (ItemState.Done or ItemState.Failed)) && look.Elapsed < TimeSpan.FromSeconds(400)) await Task.Delay(100);
            Note($"looked again | rows {vm.Items.Count} | {vm.FollowingText}");
            foreach (var item in vm.Items) Note($"{item.State} | {item.Title} | {item.Word}{item.Meta} | {item.File}");
            // More looks: a failed row holds its video. Each time it is cleared off, that is a no.
            for (int more = 3; more <= 4; more++)
            {
                vm.LookNow(); await Task.Delay(500);
                while ((vm.FollowingText == "Checking now" || vm.Items.Any(i => i.State is ItemState.Queued or ItemState.Running)) && look.Elapsed < TimeSpan.FromSeconds(460)) await Task.Delay(100);
                Note($"look {more} | rows {vm.Items.Count(i => !i.Gone)} | {string.Join(" , ", vm.Items.Where(i => !i.Gone).Select(i => i.State + " " + i.Title))}");
                MainViewModel.UndoSeconds = 1;
                if (more == 3) foreach (var gone1 in vm.Items.Where(i => i.State == ItemState.Failed).ToArray()) vm.Remove(gone1);
                await Task.Delay(3500);
            }
            window.Close(); return;
        }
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
        if (act0 == "queue" && vm.Items.Count > 2)
        {
            Note("lined up | " + string.Join(" || ", vm.Items.Select(i => i.Title + ": " + i.Meta + (i.CanJump ? " (can jump)" : ""))));
            var jump = vm.Items[0]; vm.StartNext(jump);
            Note($"started next: {jump.Title} | " + string.Join(" || ", vm.Items.Select(i => i.Title + ": " + i.Meta)));
            var order = new List<string>();
            async void Watch() { while (order.Count < vm.Items.Count && watch.Elapsed < TimeSpan.FromSeconds(600)) { foreach (var i in vm.Items) if (i.State == ItemState.Running && !order.Contains(i.Req.Url)) order.Add(i.Req.Url); await Task.Delay(50); } Note("started in this order: " + string.Join(" , ", order)); }
            Watch();
        }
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
        if (act == "seen")
        {
            // The same link again: the card has to say it was taken, and where.
            vm.LinkText = link; var again = System.Diagnostics.Stopwatch.StartNew();
            while (!vm.HasInfo && !vm.HasError && again.Elapsed < TimeSpan.FromSeconds(120)) await Task.Delay(25);
            Note($"read again | seen {vm.HasSeen} | {vm.SeenText} | file there {vm.SeenThere}");
            await Task.Delay(900); Snap("seen");
        }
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
    /// <summary>The window still fits itself to what is in it, after everything a person does to a window.</summary>
    private static async void Fitting(MainWindow window, MainViewModel vm, VideoInfo info)
    {
        await Task.Delay(1500);
        nint hwnd = window.TryGetPlatformHandle()!.Handle; string lines = "";
        string H() => $"{window.ClientSize.Height:0}";
        async Task Look(string what)
        {
            string at = H(), mode = window.SizeToContent.ToString(); double max = window.MaxHeight;
            double last = window.ClientSize.Height, jump = 0; bool watch = true;
            void Frame(TimeSpan _) { double h = window.ClientSize.Height; if (Math.Abs(h - last) > Math.Abs(jump)) jump = h - last; last = h; if (watch) window.RequestAnimationFrame(Frame); }
            window.RequestAnimationFrame(Frame);
            window.ShowSettings(true); await Task.Delay(1000); string open = H() + $" (biggest step {jump:0})"; jump = 0; watch = false; window.ShowSettings(false); await Task.Delay(1000); string closed = H();
            vm.LinkText = info.Url; vm.Show(info, null); await Task.Delay(900); string card = H();
            window.ShowSettings(true); await Task.Delay(1000); string over = H(); window.ShowSettings(false); await Task.Delay(1000);
            vm.Clear(); await Task.Delay(1300);
            lines += $"{what,-34} | {mode} max {max:0} | at rest {at} | Settings {open}, closed {closed} | a link's card {card}, Settings over it {over} | cleared {H()}\n";
        }
        await Look("fresh");
        Native.Move(hwnd, 30, 20, 0, 0); await Task.Delay(300); await Look("moved");
        Native.Show(hwnd, 3); await Task.Delay(600); Native.Show(hwnd, 9); await Task.Delay(600); await Look("maximized and restored");
        Native.Show(hwnd, 6); await Task.Delay(600); Native.Show(hwnd, 9); await Task.Delay(600); await Look("minimized and restored");
        Native.Show(hwnd, 3); await Task.Delay(600); window.ShowSettings(true); await Task.Delay(900); Native.Show(hwnd, 9); await Task.Delay(700); string within = H(); window.ShowSettings(false); await Task.Delay(1000); lines += $"restored with Settings open: {within}, closed {H()}\n"; await Look("after that");
        Native.Drag(hwnd, 0, 60); await Task.Delay(500); await Look("edge dragged 60 taller");
        Native.Drag(hwnd, 0, 200); await Task.Delay(500); await Look("edge dragged 200 taller");
        Native.Drag(hwnd, 0, -80); await Task.Delay(500); await Look("edge dragged 80 shorter");
        Native.Drag(hwnd, 60, 0); await Task.Delay(500); await Look("edge dragged wider");
        File.WriteAllText(Environment.GetEnvironmentVariable("GRAB_LOG") ?? Path.Combine(Engine.DataDir, "sheet.log"), lines);
        window.Close();
    }

    /// <summary>
    /// How Settings opens and closes: each frame's time and the window's height, and, a thousand times a second, the
    /// color of the window's own lower edge, so a moment of unpainted window is caught however short. Nothing but the
    /// app's own window is read.
    /// </summary>
    private static async void SheetMotion(MainWindow window)
    {
        await Task.Delay(1500);
        if (Shot is not null)
        {
            // The panel stopped at steps along the way, drawn.
            var stage = window.Find<Stage>("Stage")!;
            window.ShowSettings(true); await Task.Delay(900);
            foreach (int step in (int[])[4, 10, 18, 22, 26, 30, 36, 41, 44, 50, 60, 80, 95, 100])
            {
                stage.Progress = step / 100.0; await Task.Delay(250);
                using var picture = new RenderTargetBitmap(new PixelSize((int)window.ClientSize.Width, (int)window.ClientSize.Height), new Vector(96, 96));
                picture.Render(window); picture.Save(Shot.Replace(".png", $"-{step:000}.png"), PngBitmapEncoderOptions.Default);
            }
            window.Close(); return;
        }
        nint hwnd = window.TryGetPlatformHandle()!.Handle;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var frames = new List<(double At, double Height)>(); var odd = new List<(double At, int Height, uint Color)>(); bool on = true; string lines = "";
        void Frame(TimeSpan _) { frames.Add((clock.Elapsed.TotalMilliseconds, window.ClientSize.Height)); if (on) window.RequestAnimationFrame(Frame); }
        window.RequestAnimationFrame(Frame);
        // Points that are lit whenever the window is drawn (on the gear, whose place never moves): found once at rest.
        int wide = (int)(window.ClientSize.Width * window.RenderScaling); var lit = new List<(int X, int Y)>();
        static uint Most(uint c) => c == 0xFFFFFFFF ? 255 : Math.Max(c & 255, Math.Max(c >> 8 & 255, c >> 16 & 255));
        for (int y = 4; y < 40 && lit.Count < 4; y++) for (int x = wide - 180; x < wide - 4 && lit.Count < 4; x++) if (Most(Native.PixelOf(hwnd, x, y)) > 110) { lit.Add((x, y)); x += 25; }
        var blank = new List<(double At, int Height)>(); int looks = 0;
        var watch = new Thread(() =>
        {
            while (on)
            {
                int h = Native.HeightOf(hwnd); uint c = Native.PixelOf(hwnd, 12, h - 6); looks++;
                if (c != 0xFFFFFFFF && Most(c) > 40) lock (odd) odd.Add((clock.Elapsed.TotalMilliseconds, h, c));
                // The buttons gone dark: the window was shown with nothing drawn in it.
                if (lit.Count > 0 && lit.All(p => Most(Native.PixelOf(hwnd, p.X, p.Y)) < 60)) lock (odd) blank.Add((clock.Elapsed.TotalMilliseconds, h));
            }
        }) { IsBackground = true };
        watch.Start();
        for (int i = 0; i < 6; i++)
        {
            bool open = i % 2 == 0;
            frames.Clear(); lock (odd) { odd.Clear(); blank.Clear(); } looks = 0; clock.Restart();
            using var self = System.Diagnostics.Process.GetCurrentProcess(); var cpu = self.TotalProcessorTime;
            window.ShowSettings(open);
            double call = clock.Elapsed.TotalMilliseconds;
            await Task.Delay(1100);
            self.Refresh(); double used = (self.TotalProcessorTime - cpu).TotalMilliseconds;
            var f = frames.Where(x => x.At < 1000).ToArray();
            double jump = 0, jumpAt = 0, gap = 0, gapAt = 0; int turns = 0, sign = 0;
            for (int k = 1; k < f.Length; k++)
            {
                double d = f[k].Height - f[k - 1].Height, t = f[k].At - f[k - 1].At;
                if (Math.Abs(d) > Math.Abs(jump)) (jump, jumpAt) = (d, f[k].At);
                if (t > gap && f[k].At < 700) (gap, gapAt) = (t, f[k].At);
                if (d != 0) { if (sign != 0 && Math.Sign(d) != sign) turns++; sign = Math.Sign(d); }
            }
            lines += $"{(open ? "open " : "close")} {i / 2 + 1} | {window.WindowState} at {window.Position} active {window.IsActive} | height {f[0].Height:0} to {f[^1].Height:0} | biggest step {jump:0} px at {jumpAt:0} ms, turned back {turns} | longest wait {gap:0} ms at {gapAt:0} | frames {f.Count(x => x.At < 600)} in 600 ms | call {call:0} ms | processor {used:0} ms | BLANK {blank.Count} of {looks} looks ({lit.Count} points) {string.Join(" ", blank.Take(4).Select(o => $"{o.At:0}ms"))} | light {odd.Count} {string.Join(" ", odd.Take(3).Select(o => $"{o.At:0}ms {o.Height} {o.Color:X6}"))}\n"
                + "   " + string.Join(" ", f.Where((x, k) => k > 0 && x.At < 700).Select(x => $"{x.At:0}:{x.Height:0}")) + "\n";
        }
        // Pressed fast, in every rhythm: it always ends as it was last asked to.
        var sheet = window.Find<Border>("Sheet")!; var place = window.Find<Stage>("Stage")!;
        foreach (int wait in (int[])[0, 5, 20, 60, 150, 300])
        {
            for (int i = 0; i < 5; i++) { window.ShowSettings(i % 2 == 0); await Task.Delay(wait); }
            await Task.Delay(900); bool up = sheet.IsVisible && sheet.IsEnabled && place.Progress == 1 && sheet.Opacity == 1;
            window.ShowSettings(false); window.ShowSettings(true); window.ShowSettings(false); await Task.Delay(900);
            lines += $"toggled every {wait} ms | open at the end {up} | closed after {!sheet.IsVisible && !sheet.IsEnabled && place.Progress == 0 && !place.IsHitTestVisible} | height {window.ClientSize.Height:0}\n";
        }
        window.ShowSettings(true); window.ShowSettings(false); await Task.Delay(500); lines += $"sent back before it began | closed {!sheet.IsVisible && !sheet.IsEnabled}\n";
        on = false;
        File.WriteAllText(Environment.GetEnvironmentVariable("GRAB_LOG") ?? Path.Combine(Engine.DataDir, "sheet.log"), lines);
        window.Close();
    }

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
        info.VideoKey = "Youtube-k3Xample";
        info.SubLangs.AddRange([("en", "English", false), ("es", "Spanish", false), ("de", "German", true)]);
        if (State is "link" or "more" or "going" or "settings" or "undo" or "cleared" or "restored" or "hover" or "queue" or "search" or "following" or "seen" or "audio" or "subs") { vm.LinkText = info.Url; vm.Show(info, null); }
        if (State is "queue" or "search") { vm.DemoRows(); vm.DemoMore(State); }
        if (State == "following") { vm.DemoRows(); vm.DemoEngine(); vm.DemoMore(State); window.ShowSettings(true); }
        if (State == "seen") { vm.DemoRows(); vm.Items[0].File = null; vm.Items[0].Bytes = 412L << 20; vm.Items[0].State = ItemState.Done; vm.LinkText = info.Url; vm.Show(info, null); }
        if (State == "subs") { vm.More = true; vm.Subs = true; vm.SetSubLang("es"); }
        if (State == "audio") { vm.Pick(vm.Choices[^1]); vm.SetQuality("320K"); vm.More = true; }
        if (State == "more") { vm.More = true; vm.TrimLo = 0.18; vm.TrimHi = 0.66; }
        if (State == "going") vm.DemoRows();
        if (State is "signin" or "signing" or "again") vm.DemoSignIn(State);
        if (State == "signins") { vm.DemoEngine(); vm.DemoSignIn(State); window.ShowSettings(true); }
        if (State == "my-settings") { vm.DemoEngine(); vm.DemoMine(State); window.ShowSettings(true); }
        else if (State.StartsWith("my-", StringComparison.Ordinal)) vm.DemoMine(State);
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
            vm.Following = true;
            vm.Picking = true; vm.Toggle(vm.Entries[2]); vm.Toggle(vm.Entries[6]);
        }
        if (State == "hover") { vm.DemoRows(); Hover(window); return; }
        if (State == "fit") { Fitting(window, vm, info); return; }
        if (State is "sheet" or "sheet-full") { if (State == "sheet-full") { vm.LinkText = info.Url; vm.Show(info, null); vm.DemoRows(); } SheetMotion(window); return; }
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
