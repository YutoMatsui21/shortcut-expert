using System.Diagnostics;
using System.IO;
using static E2EWin32;
using Point = E2EWin32.Point;

internal static class ShellSurface
{
    internal const string Search = "SearchHost";
    internal const string Start = "StartMenuExperienceHost";
    internal const string Shell = "ShellExperienceHost";

    // Check before creating any window. Showing the anchor can dismiss a
    // pre-existing Start or Search panel, even when all keys are already up.
    internal static string? ActivationProblem()
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        if (NonNeutralInputIssue(GetAsyncKeyState) is { } pressed)
            return pressed;
        uint quiet = LastInputTick();
        nint foreground = GetForegroundWindow();
        if (HasShellFocus(foreground) || !MenusClosed())
            return "preexisting-shell-surface";
        if (GetForegroundWindow() != foreground || LastInputTick() != quiet)
            return "input-not-neutral-or-interrupted";
        return NonNeutralInputIssue(GetAsyncKeyState);
    }

    private static bool HasShellFocus(nint window) =>
        Owner(window) is Start or Search or Shell or "ShellHost" || ShellSwitcher(window) != null;

    internal static bool MenusClosed() => Menu(Search) == 0 && Menu(Start) == 0;

    // A hidden SearchHost window can be foreground while Start is on screen.
    // Get the actual CoreWindow from the compositor rather than EnumWindows.
    internal static nint Menu(string host)
    {
        return SampleWindows().Distinct().FirstOrDefault(window => VisibleHost(window, host));
    }

    private static bool VisibleHost(nint window, string host) =>
        Owner(window) == host && IsWindowVisible(window) && !Cloaked(window);

    private static IEnumerable<nint> SampleWindows()
    {
        foreach (var display in Screen.AllScreens)
        {
            var bounds = display.WorkingArea;
            for (int x = bounds.Left + 64; x < bounds.Right; x += 128)
            for (int y = bounds.Top + 64; y < bounds.Bottom; y += 128)
                yield return GetAncestor(WindowFromPhysicalPoint(new Point(x, y)), 2);
        }
    }

    internal static string? Owner(nint window)
    {
        GetWindowThreadProcessId(window, out uint id);
        if (id == 0)
            return null;
        GetWindowThreadProcessId(GetShellWindow(), out uint explorer);
        if (id == explorer)
            return "explorer";
        try
        {
            using var process = Process.GetProcessById((int)id);
            if (process.ProcessName is not (Search or Start or Shell or "ShellHost"))
                return null;
            var apps =
                Path.Join(
                    Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                    "SystemApps"
                ) + Path.DirectorySeparatorChar;
            return
                process.MainModule?.FileName.StartsWith(apps, StringComparison.OrdinalIgnoreCase)
                == true
                ? process.ProcessName
                : null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
