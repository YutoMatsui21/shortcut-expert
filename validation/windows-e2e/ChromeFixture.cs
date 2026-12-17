using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using static E2EWin32;

internal sealed partial class ChromeFixture(string route, string cli) : IDisposable
{
    private readonly DesktopProcess browser = new();
    internal nint Window { get; private set; }
    internal uint Id => browser.Id;

    internal string Route { get; } = route;

    internal static bool Supports(string action) =>
        action
            is "chrome-tab"
                or "chrome-tab-close"
                or "chrome-max"
                or "chrome-min"
                or "chrome-min-max";

    internal bool Start()
    {
        string? data = Environment.GetEnvironmentVariable("COACH_TEST_DATA_DIR");
        if (data == null || !Path.IsPathFullyQualified(data))
            return false;
        try
        {
            // The product intentionally rejects a nonempty data directory.
            // Both fresh siblings are removed with this run's private workspace.
            if (Directory.GetParent(data) is not { } parent)
                return false;
            string profile = Path.Join(parent.FullName, "browser-" + Guid.NewGuid().ToString("N"));
            if (!Launch(profile, StartsMaximized))
                return false;
            if (IsTabTrial)
                Environment.SetEnvironmentVariable("COACH_E2E_FIXTURE_PID", Id.ToString());
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private bool Launch(string profile, bool maximize)
    {
        if (!IsFreshProfile(profile))
            return false;
        if (ForcedProfile())
            return false;
        string exe = Path.Join(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            @"Google\Chrome\Application\chrome.exe"
        );
        if (!File.Exists(exe))
            return false;
        Directory.CreateDirectory(profile);
        string size = maximize
            ? "--start-maximized"
            : "--window-size=940,660 --window-position=110,90";
        string pages = IsTabTrial ? "about:blank about:blank" : "about:blank";
        return browser.Start(
            exe,
            $"--user-data-dir=\"{profile}\" --no-first-run --no-default-browser-check --incognito "
                + "--disable-extensions --disable-background-networking --disable-component-update --disable-sync "
                + $"--force-renderer-accessibility {size} --new-window {pages}"
        );
    }

    private static bool IsFreshProfile(string profile) =>
        Path.IsPathFullyQualified(profile) && !Directory.Exists(profile) && !profile.Contains('"');

    private static bool ForcedProfile()
    {
        const string policy = @"\Software\Policies\Google\Chrome";
        return new[] { "HKEY_LOCAL_MACHINE", "HKEY_CURRENT_USER" }.Any(hive =>
            Registry.GetValue(hive + policy, "UserDataDir", null) != null
        );
    }

    private long? idleSince;
    private TimeSpan baseline;

    internal bool Discover()
    {
        if (Id == 0 || browser.Exited)
            return false;
        using var instance = Process.GetProcessById((int)Id);
        Window = instance.MainWindowHandle;
        if (!OwnsWindow || !instance.WaitForInputIdle(0))
            return false;
        // Let first-run work drain before arming the product's short caption window.
        long now = Environment.TickCount64;
        var consumed = instance.TotalProcessorTime;
        if (idleSince == null || (consumed - baseline).TotalMilliseconds > 120)
        {
            idleSince = now;
            baseline = consumed;
        }
        return now - idleSince >= 700;
    }

    internal bool OwnsMain(nint window)
    {
        if (window == 0 || browser.Exited)
            return false;
        using var instance = Process.GetProcessById((int)Id);
        return instance.MainWindowHandle == window;
    }

    internal bool OwnsWindow
    {
        get
        {
            if (Window == 0 || browser.Exited || !IsWindowVisible(Window) || Cloaked(Window))
                return false;
            GetWindowThreadProcessId(Window, out var id);
            return id == Id;
        }
    }

    internal bool Stop() => browser.Stop();

    public void Dispose() => browser.Dispose();
}
