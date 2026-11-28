using System.Reflection;
using Velopack;
using Velopack.Locators;
using Velopack.Sources;

[assembly: System.Runtime.Versioning.SupportedOSPlatform("windows")]

namespace Grabber;

/// <summary>
/// The app's own updates, through Velopack: it looks at the project's GitHub releases, downloads a newer version
/// quietly, and the new version goes in when the app closes. Only a copy put on the PC by the installer updates
/// itself; one run straight from a build folder just says its version.
/// </summary>
internal static class Updates
{
    public const string Repository = "https://github.com/BradChadley/the-grabber";
    /// <summary>The name the real app is installed under. A trial package under another name is not the owner of the user's data.</summary>
    public const string PackId = "TheGrabberApp";

    private static UpdateManager? manager;
    private static bool tried;
    private static readonly SemaphoreSlim one = new(1);

    private static UpdateManager? Manager
    {
        get
        {
            if (tried) return manager;
            tried = true;
            try
            {
                // GRAB_UPDATES names a folder or address to look in instead, for trying an update before it is published.
                var made = Environment.GetEnvironmentVariable("GRAB_UPDATES") is { Length: > 0 } other
                    ? new UpdateManager(other) : new UpdateManager(new GithubSource(Repository, null, false));
                if (made.IsInstalled && !made.IsPortable) manager = made;
            }
            catch (Exception) { }   // not an installed copy, or its install is damaged: it runs, it just does not update itself
            return manager;
        }
    }

    /// <summary>First thing at start: lets the installer's own errands (install, update, uninstall) run and end.</summary>
    public static void Startup() => VelopackApp.Build()
        .OnBeforeUninstallFastCallback(_ => Uninstalled())
        .Run();

    /// <summary>
    /// Uninstalling takes the engine, the list and the settings along; what was downloaded stays where it was saved.
    /// Only the real app does this. A trial package installed beside it (another name) leaves the user's folder alone,
    /// unless a check has pointed it at a stand-in folder (GRAB_HOME).
    /// </summary>
    private static void Uninstalled()
    {
        try
        {
            bool real = VelopackLocator.IsCurrentSet && VelopackLocator.Current.AppId == PackId;
            bool standIn = Environment.GetEnvironmentVariable("GRAB_HOME") is { Length: > 0 };
            if ((real || standIn) && Directory.Exists(Engine.HomeDir)) Directory.Delete(Engine.HomeDir, true);
        }
        catch (Exception) { }   // an uninstall is never held up by a file that would not go
    }

    public static bool Installed => Manager is not null;
    public static string Version => Manager?.CurrentVersion?.ToString()
        ?? (Assembly.GetExecutingAssembly().GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "");

    /// <summary>The newer version that is downloaded and waiting to go in, or null.</summary>
    public static string? Ready => Manager is { UpdatePendingRestart: { } pending } m && pending.Version > m.CurrentVersion ? pending.Version.ToString() : null;

    /// <summary>Looks for a newer version and downloads it. Returns the version now waiting to go in, or null when this one is the newest.</summary>
    public static async Task<string?> GetAsync(Action<string, int> progress)
    {
        if (Manager is not { } m) return null;
        await one.WaitAsync();
        try
        {
            if (Ready is { } already) return already;
            var found = await m.CheckForUpdatesAsync();
            if (found is null) return null;
            string version = found.TargetFullRelease.Version.ToString();
            await m.DownloadUpdatesAsync(found, percent => progress(version, percent));
            return Ready;
        }
        finally { one.Release(); }
    }

    private static bool armed;
    /// <summary>
    /// Hands the waiting version to the installer's helper, which puts it in once this app has closed. With
    /// <paramref name="restart"/> the app is opened again afterward. Does nothing when no version is waiting.
    /// </summary>
    public static void ApplyOnExit(bool restart)
    {
        if (armed || Manager is not { } m || Ready is null) return;
        try { m.WaitExitThenApplyUpdates(null, silent: true, restart: restart); armed = true; }
        catch (Exception) { }   // it stays downloaded and goes in at the next start instead
    }
}
