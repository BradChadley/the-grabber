using System.IO.Pipes;
using System.Text;
using Microsoft.Win32;

namespace Grabber;

/// <summary>
/// Links sent from the browser. A bookmark ("Grab it") opens a grabber: link; Windows starts The Grabber with it. If
/// the app is already open, that second start hands the link to the first over a pipe only this Windows user can
/// reach, and closes. The link only ever lands in the box to be read: nothing downloads without a click.
/// </summary>
internal static class Browser
{
    public const string Scheme = "grabber";
    // A check uses its own names for both, so it never reaches the real app or changes what grabber: links open.
    private static readonly string Key = @"Software\Classes\" + Scheme + (Demo.Checking ? "-check" : "");
    // Worked out on first use: a start with no link and no listener yet never loads the hashing code.
    private static string PipeName => pipeName ??= "TheGrabber-links-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(Environment.UserDomainName + "\\" + Environment.UserName)))[..16] + (Demo.Checking ? "-check" : "");

    private static string? pipeName;

    /// <summary>The web link inside a grabber: link, or null when it holds none.</summary>
    public static string? LinkIn(string arg)
    {
        if (!arg.StartsWith(Scheme + ":", StringComparison.OrdinalIgnoreCase)) return null;
        string rest = arg[(Scheme.Length + 1)..];
        if (rest.StartsWith("//", StringComparison.Ordinal)) rest = rest[2..];
        try { rest = Uri.UnescapeDataString(rest.TrimEnd('/')); } catch (UriFormatException) { return null; }
        return MainViewModel.Links(rest) is [{ } link] && Encoding.UTF8.GetByteCount(link) <= Most ? link : null;
    }

    /// <summary>The most a link may take, in bytes, at both ends of the pipe.</summary>
    private const int Most = 4096;

    /// <summary>
    /// Hands a link to the app that is already open: its length in two bytes, then the link, then one byte back that
    /// says it was taken. True only when the open app said so. Never waits more than a few seconds in all.
    /// </summary>
    public static bool Send(string link)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(link);
        if (bytes.Length is 0 or > Most) return false;
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            pipe.Connect(5000);
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            byte[] message = new byte[2 + bytes.Length];
            message[0] = (byte)(bytes.Length >> 8); message[1] = (byte)bytes.Length;
            bytes.CopyTo(message, 2);
            pipe.WriteAsync(message, limit.Token).AsTask().GetAwaiter().GetResult();
            pipe.FlushAsync(limit.Token).GetAwaiter().GetResult();
            var answer = new byte[1];
            return pipe.ReadAsync(answer, limit.Token).AsTask().GetAwaiter().GetResult() == 1 && answer[0] == 1;
        }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException or OperationCanceledException) { return false; }
    }

    /// <summary>The last thing that went wrong while listening, for checks.</summary>
    public static string? LastError;

    /// <summary>Listens for links from later starts for as long as the app runs. Each arrives on the window's thread.</summary>
    public static async void Listen(Action<string> arrived)
    {
        while (true)
        {
            try
            {
                // Off the window's thread from here on (only the finished link is handed to it), with a buffer, so a
                // sender's write never waits on the window.
                await using var pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, Most + 2, 1);
                await pipe.WaitForConnectionAsync().ConfigureAwait(false);
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                // Exactly the length said, no more and no less, within the time: anything else is turned away.
                var head = new byte[2];
                await pipe.ReadExactlyAsync(head, limit.Token).ConfigureAwait(false);
                int length = head[0] << 8 | head[1];
                string? link = null;
                if (length is > 0 and <= Most)
                {
                    var body = new byte[length];
                    await pipe.ReadExactlyAsync(body, limit.Token).ConfigureAwait(false);
                    if (MainViewModel.Links(Encoding.UTF8.GetString(body)) is [{ } one]) link = one;
                }
                await pipe.WriteAsync(new[] { (byte)(link is null ? 0 : 1) }, limit.Token).ConfigureAwait(false);
                await pipe.FlushAsync(limit.Token).ConfigureAwait(false);
                if (link is not null) Avalonia.Threading.Dispatcher.UIThread.Post(() => arrived(link));
            }
            catch (OperationCanceledException) { }
            // Whatever goes wrong here (another copy holds the name, the pipe broke) must never take the app down: an
            // error nobody catches ends a native app on the spot. It is noted for checks, and tried again in a while.
            catch (Exception e) { LastError = e.GetType().Name + ": " + e.Message; await Task.Delay(5000).ConfigureAwait(false); }
        }
    }

    /// <summary>The command line the handler runs: this very program, with the link.</summary>
    private static string? Command => Environment.ProcessPath is { } exe ? $"\"{Path.GetFullPath(exe)}\" \"%1\"" : null;

    /// <summary>The grabber: links open this app (for this Windows user only; no administrator needed).</summary>
    public static bool Register()
    {
        if (Environment.ProcessPath is not { } exe) return false;
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(Key);
            key.SetValue("", "URL:The Grabber");
            key.SetValue("URL Protocol", "");
            using (var icon = key.CreateSubKey("DefaultIcon")) icon.SetValue("", $"\"{exe}\",0");
            using (var command = key.CreateSubKey(@"shell\open\command")) command.SetValue("", Command!);
            return true;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException) { return false; }
    }

    /// <summary>The grabber: links point at this copy of the app.</summary>
    public static bool Registered
    {
        get
        {
            try { using var command = Registry.CurrentUser.OpenSubKey(Key + @"\shell\open\command"); return command?.GetValue("") is string line && Command is { } mine && line.Equals(mine, StringComparison.OrdinalIgnoreCase); }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException) { return false; }
        }
    }

    /// <summary>At uninstall: the grabber: links go too, when they point into the folder being removed.</summary>
    public static void Unregister(string appFolder)
    {
        try
        {
            using (var command = Registry.CurrentUser.OpenSubKey(Key + @"\shell\open\command"))
                // Only the very handler this copy of the app made, and only when it lives in the folder being removed.
                if (command?.GetValue("") is not string line || Command is not { } mine || !line.Equals(mine, StringComparison.OrdinalIgnoreCase)
                    || !Path.GetFullPath(Environment.ProcessPath!).StartsWith(Path.GetFullPath(appFolder).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return;
            Registry.CurrentUser.DeleteSubKeyTree(Key, false);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException or ArgumentException) { }
    }

    /// <summary>
    /// The page with the "Grab it" button, written beside the app's data and opened in the browser. The button is a
    /// bookmark: dragged to the bookmarks bar, a click on it sends the page being looked at to The Grabber.
    /// </summary>
    public static bool OpenPage()
    {
        if (!Register()) return false;
        string file = Path.Combine(Engine.DataDir, "grab-it.html");
        try
        {
            Directory.CreateDirectory(Engine.DataDir);
            File.WriteAllText(file, PageText);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file) { UseShellExecute = true })?.Dispose();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { return false; }
    }

    private const string Bookmark = "javascript:void(location.href='grabber:'+encodeURIComponent(location.href))";
    private const string Page = """
<!doctype html>
<html lang="en"><head><meta charset="utf-8"><title>Send links to The Grabber</title>
<meta name="color-scheme" content="dark">
<style>
html,body{margin:0;background:#0d0e11;color:#eceef1;font:15px/1.5 "Segoe UI Variable Text","Segoe UI",sans-serif}
main{min-height:100vh;display:flex;flex-direction:column;align-items:center;justify-content:center;text-align:center;padding:24px}
h1{font:300 40px/1.1 "Segoe UI Variable Display","Segoe UI",sans-serif;margin:0 0 8px}h1 em{font-style:normal;font-weight:700;color:#ff6b4a}
p{color:#8d939e;margin:0 0 28px}
a.grab{display:inline-flex;gap:10px;align-items:center;background:#ff6b4a;color:#1a0d09;font-weight:700;border-radius:10px;padding:13px 26px;text-decoration:none;cursor:grab}
a.grab svg{width:16px;height:16px;stroke:#1a0d09;fill:none;stroke-width:1.6;stroke-linecap:round;stroke-linejoin:round}
.steps{display:flex;gap:36px;margin-top:34px;color:#8d939e;font-size:14px}.steps b{display:block;color:#eceef1;font-weight:600;font-size:18px}
small{display:block;margin-top:30px;color:#5d636e;font-size:13px;max-width:460px}
</style></head><body><main>
<h1>Send links to <em>The Grabber</em></h1>
<p>Drag the button onto your bookmarks bar. On any video page, click it.</p>
<a class="grab" href="BOOKMARK" title="Grab it" onclick="return false"><svg viewBox="0 0 16 16"><path d="M8,1.5 L8,10 M4.5,6.8 L8,10.3 L11.5,6.8 M2.5,14 L13.5,14"/></svg>Grab it</a>
<div class="steps"><span><b>1</b>Drag it up</span><span><b>2</b>Open a video</span><span><b>3</b>Click Grab it</span></div>
<small>No bookmarks bar? Press Ctrl+Shift+B. The first time, the browser asks whether to open The Grabber. The link lands in the box and is read; nothing downloads until you say.</small>
</main></body></html>
""";
    internal static string PageText => Page.Replace("BOOKMARK", Bookmark, StringComparison.Ordinal);
}
