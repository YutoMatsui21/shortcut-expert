using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using static E2EWin32;
using static ShellTrial;

internal sealed class WindowsTool(ShellTrial trial, string route)
{
    private nint launched;
    private uint process;
    private bool opened,
        closed;
    private long foregroundDelayMs;
    private Dictionary<nint, uint>? hiddenExplorer;
    private bool reusedHiddenWindow;

    private static readonly string[] Tools = ["settings", "explorer", "task-manager"];

    internal static bool Supports(string name) => Tools.Contains(name);

    // Planning never grants permission. Re-read the same conditions at execution.
    internal static Dictionary<string, string> Blockers()
    {
        var blocked = new Dictionary<string, string>();
        foreach (string tool in Tools)
            if (Blocker(tool) is { } reason)
                blocked.Add(tool, reason);
        return blocked;
    }

    private static string? Blocker(string tool)
    {
        try
        {
            if (tool == "task-manager" && !CanManageTaskManager())
                return "task-manager-elevation-boundary";
            return HasExisting(tool) ? "existing-system-window" : null;
        }
        catch (Exception)
        {
            return "system-query-unavailable";
        }
    }

    internal object Report =>
        new
        {
            route,
            opened,
            closed,
            foregroundDelayMs,
            reusedHiddenWindow,
        };

    internal async Task Run()
    {
        if (Blocker(route) is { } reason)
        {
            trial.Stage = reason;
            throw new InvalidOperationException();
        }
        var key = route switch
        {
            "settings" => FixtureGesture.Shortcut("win+i", [0x5B, 0x49]),
            "explorer" => FixtureGesture.Shortcut("win+e", [0x5B, 0x45]),
            _ => FixtureGesture.Shortcut("ctrl+shift+esc", [0x11, 0x10, 0x1b]),
        };
        trial.Stage = "system-input";
        await trial.Input(trial.Anchor.Handle, key);
        await VerifyOpened();
    }

    internal async Task ClickSearch(nint source, FixtureGesture click)
    {
        if (ClickBlocker() is { } reason)
        {
            trial.Stage = reason;
            throw new InvalidOperationException();
        }
        trial.Stage = "search-standard-click";
        long before = Environment.TickCount64;
        await trial.Input(source, click);
        await VerifyOpened();
        foregroundDelayMs = Environment.TickCount64 - before;
    }

    private string? ClickBlocker()
    {
        if (route != "explorer")
            return Blocker(route);
        hiddenExplorer = new();
        bool safe = EnumWindows(
            (window, _) =>
            {
                if (!ExplorerClass(window))
                    return true;
                if (
                    !HasBinary(window, "explorer.exe")
                    || IsWindowVisible(window)
                    || IsIconic(window)
                    || CloakReason(window) != 0
                )
                    return false;
                GetWindowThreadProcessId(window, out uint owner);
                if (owner == 0)
                    return false;
                hiddenExplorer.Add(window, owner);
                return true;
            },
            0
        );
        return safe ? null : "existing-system-window";
    }

    private async Task VerifyOpened()
    {
        trial.Stage = "system-window-missing";
        await Until(IsNewForeground, 10_000);
        await Task.Delay(350);
        trial.Guard(launched);
        Require(IsLaunchedWindow());
        opened = true;
    }

    private static bool CanManageTaskManager()
    {
        // A medium integrity runner cannot close a high integrity Task Manager.
        // Never request elevation or leave a newly launched task behind.
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        const int tokenElevationType = 18;
        Require(
            GetTokenInformation(
                identity.Token,
                tokenElevationType,
                out var token,
                sizeof(int),
                out _
            ) && token is 1 or 2 or 3
        );
        return token is 1 or 2;
    }

    internal async Task Restore()
    {
        if (launched == 0)
            return;
        trial.Stage = "system-close";
        trial.Guard(launched);
        Require(IsLaunchedWindow());
        if (hiddenExplorer?.TryGetValue(launched, out uint previous) == true)
        {
            Require(process == previous);
            reusedHiddenWindow = true;
            await RehideExplorer();
        }
        else
            await trial.Input(launched, FixtureGesture.Shortcut("alt+f4", [0x12, 0x73]), true);
        trial.Stage = "system-restore";
        await Until(() => !IsWindowVisible(launched) || Cloaked(launched));
        await Until(() => GetForegroundWindow() == trial.Anchor.Handle);
        closed = true;
    }

    private async Task RehideExplorer()
    {
        try
        {
            await trial.Focus(launched);
        }
        finally
        {
            Require(IsLaunchedWindow());
            Require(ShowWindowAsync(launched, 0)); // SW_HIDE, returning this same HWND to its prior state.
        }
    }

    private static bool HasExisting(string tool)
    {
        if (tool == "explorer")
            return FindWindowW("CabinetWClass", null) != 0;
        if (tool == "task-manager")
            return TaskManagerRunning();
        // A suspended host may outlive normal closure. Do not reactivate
        // a live Settings window hidden by the shell on another desktop.
        bool found = false;
        Require(
            EnumWindows(
                (w, _) =>
                {
                    if (IsSettings(w) && ExistingSettings(IsWindowVisible(w), CloakReason(w)))
                        found = true;
                    return true;
                },
                0
            )
        );
        return found;
    }

    internal static bool ExistingSettings(bool visible, uint? cloak) =>
        visible || cloak is not (0 or 1); // unknown, DWM_CLOAKED_SHELL or INHERITED

    private static bool TaskManagerRunning()
    {
        var running = Process.GetProcessesByName("Taskmgr");
        foreach (var app in running)
            app.Dispose();
        return running.Length != 0;
    }

    private static bool Displayed(nint window) =>
        window != 0 && IsWindowVisible(window) && !Cloaked(window);

    private bool IsNewForeground()
    {
        var window = GetForegroundWindow();
        if (!Displayed(window) || !IsExpected(window))
            return false;
        GetWindowThreadProcessId(window, out process);
        if (process == 0)
            return false;
        launched = window;
        return true;
    }

    private bool IsLaunchedWindow()
    {
        GetWindowThreadProcessId(launched, out var id);
        return id == process && Displayed(launched) && IsExpected(launched);
    }

    private bool IsExpected(nint window) =>
        route switch
        {
            "settings" => IsSettings(window),
            "explorer" => ExplorerClass(window) && HasBinary(window, "explorer.exe"),
            _ => HasBinary(window, @"System32\Taskmgr.exe"),
        };

    private static bool ExplorerClass(nint window)
    {
        var name = new StringBuilder(80);
        return GetClassNameW(window, name, name.Capacity) != 0
            && name.ToString() == "CabinetWClass";
    }

    [DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(nint window, int command);

    [DllImport("advapi32.dll")]
    private static extern bool GetTokenInformation(
        nint token,
        int info,
        out int value,
        int bytes,
        out int length
    );

    private static bool IsSettings(nint window)
    {
        if (HasBinary(window, @"ImmersiveControlPanel\SystemSettings.exe"))
            return true;
        if (!HasBinary(window, @"System32\ApplicationFrameHost.exe"))
            return false;
        bool child = false;
        EnumChildWindows(
            window,
            (w, _) =>
            {
                child = HasBinary(w, @"ImmersiveControlPanel\SystemSettings.exe");
                return !child;
            },
            0
        );
        return child;
    }

    private static bool HasBinary(nint window, string expected)
    {
        GetWindowThreadProcessId(window, out var owner);
        if (owner == 0)
            return false;
        try
        {
            using var proc = Process.GetProcessById((int)owner);
            string file = Path.Join(
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                expected
            );
            return string.Equals(
                proc.MainModule?.FileName,
                file,
                StringComparison.OrdinalIgnoreCase
            );
        }
        catch (Exception)
        {
            return false;
        }
    }

    private delegate bool Visit(nint window, nint context);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(Visit handler, nint context);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(nint parent, Visit handler, nint context);
}
