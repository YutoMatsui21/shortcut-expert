using System.Diagnostics;
using System.IO;
using static E2EWin32;
using Point = E2EWin32.Point;

internal static class ShellSurface
{
    internal const string Search = "SearchHost";
    internal const string Start = "StartMenuExperienceHost";
    internal const string Shell = "ShellExperienceHost";

    // A hidden SearchHost window can be foreground while Start is on screen.
    // Get the actual CoreWindow from the compositor rather than EnumWindows.
    internal static nint Menu(string host)
    {
        var seen = new HashSet<nint>();
        foreach (var display in Screen.AllScreens)
        {
            var bounds = display.WorkingArea;
            for (int x = bounds.Left + 64; x < bounds.Right; x += 128)
            for (int y = bounds.Top + 64; y < bounds.Bottom; y += 128)
            {
                var window = GetAncestor(WindowFromPhysicalPoint(new Point(x, y)), 2);
                if (
                    seen.Add(window)
                    && Owner(window) == host
                    && IsWindowVisible(window)
                    && !Cloaked(window)
                )
                    return window;
            }
        }
        return 0;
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
