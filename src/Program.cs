using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace Grabber;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // Started by the browser, for its extension: only the bridge runs, and nothing of the app.
        if (MyBrowser.IsBridge(args)) return MyBrowser.Bridge();
        Updates.Startup();
        Mark("main");
        Store.Off = Demo.On;
        // One The Grabber at a time: a second start just brings the first to the front.
        // (A check runs on scratch data beside the real app, so it does not count as the one.)
        bool real = !Demo.On && !Demo.Checking;
        using var one = new Mutex(true, "Local\\TheGrabber-" + (Demo.On ? "demo" : Demo.Checking ? "check" : "app"), out bool mine);
        // A link sent from the browser ("Grab it"): handed to the open app if there is one, else read once this one is up.
        string? sent = args.Length == 0 ? null : args.Select(Browser.LinkIn).FirstOrDefault(l => l is not null);
        // A check of the hand-over: this start only passes its link to the check that started it.
        if (Demo.Checking && Environment.GetEnvironmentVariable("GRAB_SENDTEST") is { Length: > 0 }) return sent is not null && Browser.Send(sent) ? 0 : 3;
        if (!mine && real) { if (sent is not null) Browser.Send(sent); Native.ShowExisting("The Grabber"); return 0; }
        while (true)
        {
            try
            {
                InitialState = Store.Load(message => Native.MessageBoxW(0, message, "The Grabber", 0x134) == 6);
                break;
            }
            catch (OperationCanceledException) { return 0; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                string message = $"Couldn’t read the list and settings in {Engine.DataDir}. Check that the folder is available and try again.\n\n{e.Message}";
                if (Native.MessageBoxW(0, message, "The Grabber", 0x35) != 4) return 1;
            }
        }
        Sent = sent;
        Reveal.Still = !Native.AnimationsOn();
        // Drawn on the processor unless asked otherwise: for a window this small it is as smooth, opens sooner,
        // and leaves the graphics card's libraries (tens of MB) out of memory.
        var modes = Environment.GetEnvironmentVariable("GRAB_RENDER") == "gpu"
            ? new[] { Win32RenderingMode.AngleEgl, Win32RenderingMode.Software } : new[] { Win32RenderingMode.Software };
        return AppBuilder.Configure<App>().UsePlatformDetect()
            .With(new Win32PlatformOptions { RenderingMode = modes })
            .StartWithClassicDesktopLifetime(args);
    }

    /// <summary>The link this start was given by the browser, for the window to put in its box.</summary>
    public static string? Sent;
    internal static Saved? InitialState;

    /// <summary>With GRAB_TIMING set to a file, notes how long after the process began each stage was reached.</summary>
    public static void Mark(string stage)
    {
        if (Environment.GetEnvironmentVariable("GRAB_TIMING") is not { Length: > 0 } file) return;
        try
        {
            using var self = Process.GetCurrentProcess();
            File.AppendAllText(file, $"{stage} {(DateTime.Now - self.StartTime).TotalMilliseconds:0}\n");
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException) { }
    }
}

public sealed class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) desktop.MainWindow = new MainWindow();
        base.OnFrameworkInitializationCompleted();
    }
}

internal static partial class Native
{
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial int MessageBoxW(nint owner, string message, string caption, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "FindWindowW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint FindWindow(string? className, string title);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetForegroundWindow(nint window);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool ShowWindow(nint window, int how);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsIconic(nint window);
    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SystemParametersInfo(uint action, uint param, out int value, uint flags);

    // For a check of how the window fits itself (Demo.Fitting): what a person's hand on the window's edge sends.
    [LibraryImport("user32.dll")] private static partial nint SendMessageW(nint window, uint message, nint w, nint l);
    [LibraryImport("user32.dll")] private static partial int GetWindowRect(nint window, out Box box);
    [LibraryImport("user32.dll")] private static partial int SetWindowPos(nint window, nint after, int x, int y, int w, int h, uint flags);
    public static void Move(nint window, int dx, int dy, int dw, int dh) { GetWindowRect(window, out var b); SetWindowPos(window, 0, b.L + dx, b.T + dy, b.R - b.L + dw, b.B - b.T + dh, 0x14); }
    public static void Show(nint window, int how) => ShowWindow(window, how == 3 || how == 9 && !IsIconic(window) ? (how == 3 ? 3 : 4) : how == 9 ? 4 : 7);
    public static void Drag(nint window, int dw, int dh) { SendMessageW(window, 0x231, 0, 0); Move(window, 0, 0, dw, dh); SendMessageW(window, 0x232, 0, 0); }

    // For a check of the window's own motion (Demo.SheetMotion).
    [LibraryImport("user32.dll")] private static partial nint GetDC(nint window);
    [LibraryImport("user32.dll")] private static partial int ReleaseDC(nint window, nint dc);
    [LibraryImport("gdi32.dll")] private static partial uint GetPixel(nint dc, int x, int y);
    [StructLayout(LayoutKind.Sequential)] private struct Box { public int L, T, R, B; }
    [LibraryImport("user32.dll")] private static partial int GetClientRect(nint window, out Box box);
    public static int HeightOf(nint window) { GetClientRect(window, out var b); return b.B; }
    public static uint PixelOf(nint window, int x, int y) { nint dc = GetDC(window); uint c = GetPixel(dc, x, y); ReleaseDC(window, dc); return c; }

    [LibraryImport("gdi32.dll")] private static partial nint CreateSolidBrush(uint color);
    [LibraryImport("user32.dll", EntryPoint = "SetClassLongPtrW")] private static partial nint SetClassLongPtr(nint window, int what, nint value);
    /// <summary>
    /// Where the window has grown and the app has not drawn yet, Windows puts the page's color; left alone, the first
    /// growth shows white there (measured: 6 starts of 12). That only goes together with the second line: the window's
    /// class asks Windows to throw the whole picture away at every change of size, and with a color to fill it with, it
    /// would, so the window would go blank at each step of a glide. What is already drawn now stays.
    /// </summary>
    public static void DarkGround(nint window)
    {
        SetClassLongPtr(window, -26, GetClassLongPtr(window, -26) & ~3);   // not CS_HREDRAW, not CS_VREDRAW
        SetClassLongPtr(window, -10, CreateSolidBrush(0x110E0D));
    }
    [LibraryImport("user32.dll", EntryPoint = "GetClassLongPtrW")] private static partial nint GetClassLongPtr(nint window, int what);

    public static void BringUp(nint window) { if (IsIconic(window)) ShowWindow(window, 9); SetForegroundWindow(window); }
    public static void ShowExisting(string title)
    {
        nint window = FindWindow(null, title);
        if (window == 0) return;
        if (IsIconic(window)) ShowWindow(window, 9);   // restore
        SetForegroundWindow(window);
    }

    [LibraryImport("dwmapi.dll")] private static partial int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
    /// <summary>Keeps a window out of sight while still letting it be drawn (DWMWA_CLOAK). True when it worked.</summary>
    public static bool Cloak(nint window, bool on) { int value = on ? 1 : 0; return DwmSetWindowAttribute(window, 13, ref value, sizeof(int)) == 0; }
    [LibraryImport("dwmapi.dll")] private static partial int DwmFlush();
    /// <summary>Waits for Windows to put what was drawn on screen.</summary>
    public static void Flush() => DwmFlush();
    /// <summary>Asks Windows to draw the window's own edges dark (DWMWA_USE_IMMERSIVE_DARK_MODE).</summary>
    public static void DarkFrame(nint window) { int on = 1; DwmSetWindowAttribute(window, 20, ref on, sizeof(int)); }

    /// <summary>Windows' own "Animation effects" switch; when it is off, this app holds still too.</summary>
    public static bool AnimationsOn() => !SystemParametersInfo(0x1042, 0, out int on, 0) || on != 0;
}

/// <summary>The progress line Windows draws across the app's taskbar button.</summary>
internal static unsafe partial class Taskbar
{
    [LibraryImport("ole32.dll")] private static partial int CoCreateInstance(in Guid clsid, nint outer, uint context, in Guid iid, out nint made);
    [LibraryImport("user32.dll", EntryPoint = "RegisterWindowMessageW", StringMarshalling = StringMarshalling.Utf16)] private static partial uint RegisterWindowMessage(string name);
    private static nint list;
    /// <summary>The message Windows sends a window when its taskbar button has been made (again after Explorer restarts).</summary>
    public static readonly uint Created = RegisterWindowMessage("TaskbarButtonCreated");

    /// <summary>Null clears the line; otherwise 0 to 1. Called on the window's thread.</summary>
    public static void Set(nint window, double? share)
    {
        if (window == 0) return;
        if (list == 0)
        {
            if (share is null) return;   // nothing to clear and nothing to draw: not worth reaching for the taskbar
            // ITaskbarList3, called through its table directly: the app is compiled ahead of time, with no COM wrappers.
            if (CoCreateInstance(new Guid("56FDF344-FD6D-11d0-958A-006097C9A090"), 0, 1, new Guid("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf"), out nint made) != 0 || made == 0) return;
            if (((delegate* unmanaged[Stdcall]<nint, int>)(*(nint**)made)[3])(made) != 0) { Drop(made); return; }   // HrInit
            list = made;
        }
        var table = *(nint**)list;
        var state = (delegate* unmanaged[Stdcall]<nint, nint, int, int>)table[10];        // SetProgressState
        if (share is not { } part) { state(list, window, 0); return; }
        state(list, window, 2);
        ((delegate* unmanaged[Stdcall]<nint, nint, ulong, ulong, int>)table[9])(list, window, (ulong)(Math.Clamp(part, 0, 1) * 1000), 1000);   // SetProgressValue
    }

    private static void Drop(nint thing) => ((delegate* unmanaged[Stdcall]<nint, uint>)(*(nint**)thing)[2])(thing);   // Release
    /// <summary>Lets go of the taskbar; the next Set reaches for it afresh.</summary>
    public static void Release() { if (list != 0) { Drop(list); list = 0; } }
}

/// <summary>
/// A quiet Windows notice ("Download finished") for when the window is not in front. It is raised through a short-lived
/// icon by the clock, which is the way an app without an installer package can show one; it makes no sound.
/// </summary>
internal static unsafe partial class Notice
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Data
    {
        public uint Size; public nint Window; public uint Id, Flags, CallbackMessage; public nint Icon;
        public fixed char Tip[128];
        public uint State, StateMask;
        public fixed char Info[256];
        public uint Version;
        public fixed char InfoTitle[64];
        public uint InfoFlags; public Guid Item; public nint BalloonIcon;
    }
    [LibraryImport("shell32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool Shell_NotifyIconW(uint message, Data* data);
    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial uint ExtractIconExW(string file, int index, out nint large, out nint small, uint count);

    /// <summary>The window message Windows sends back when the notice is clicked or goes away.</summary>
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DestroyIcon(nint icon);

    public const uint Message = 0x8000 + 71;
    private static nint large, small;
    private static int shown;   // the number of the notice on screen, 0 for none
    private static int count;

    private static void Put(char* to, int room, string text) { var span = new Span<char>(to, room); span.Clear(); text.AsSpan(0, Math.Min(text.Length, room - 1)).CopyTo(span); }

    /// <summary>Shows a notice and returns its number, for hiding exactly this one later (0 when it could not be shown).</summary>
    public static int Show(nint window, string title, string text)
    {
        if (window == 0) return 0;
        Hide(window);
        if (small == 0 && Environment.ProcessPath is { } exe) ExtractIconExW(exe, 0, out large, out small, 1);
        var data = new Data { Size = (uint)sizeof(Data), Window = window, Id = 1, Flags = 0x1 | 0x2 | 0x4, CallbackMessage = Message, Icon = small, Version = 4 };
        Put(data.Tip, 128, "The Grabber");
        if (!Shell_NotifyIconW(0, &data)) return 0;   // add
        shown = ++count;
        Shell_NotifyIconW(4, &data);                // speak the current protocol, so clicks come back
        data.Flags = 0x10;                          // now the notice itself
        data.InfoFlags = 0x4 | 0x10 | 0x20;         // our own icon, no sound, large
        data.BalloonIcon = large;
        Put(data.InfoTitle, 64, title); Put(data.Info, 256, text);
        Shell_NotifyIconW(1, &data);
        return shown;
    }

    /// <summary>Takes the notice down: whichever is up, or only the one with this number.</summary>
    public static void Hide(nint window, int only = 0)
    {
        if (shown == 0 || window == 0 || (only != 0 && only != shown)) return;
        shown = 0;
        var data = new Data { Size = (uint)sizeof(Data), Window = window, Id = 1 };
        Shell_NotifyIconW(2, &data);
    }

    /// <summary>On the way out: the two icons taken from the exe are handed back.</summary>
    public static void Release()
    {
        if (large != 0) DestroyIcon(large);
        if (small != 0) DestroyIcon(small);
        large = small = 0;
    }

    public static bool IsClick(nint lParam) => ((int)lParam & 0xFFFF) == 0x405;
    public static bool IsGone(nint lParam) => ((int)lParam & 0xFFFF) == 0x404;
}
