using static NativeMethods;

namespace ShortcutExpert.Detection;

internal static class TaskbarLaunchWindows
{
    internal static TaskbarWindowBaseline? Capture() => Capture(null);

    internal static TaskbarWindowBaseline? Capture(Func<nint, bool?>? match)
    {
        nint foreground = GetForegroundWindow();
        if (foreground == 0)
            return null;
        var windows = new HashSet<TaskbarWindow>();
        var hidden = new HashSet<TaskbarWindow>();
        long deadline = Environment.TickCount64 + 35;
        bool? Filter(nint window) => match is null ? true : match(window);
        bool OverBudget() => match is not null && Environment.TickCount64 > deadline;
        bool complete = EnumWindows(
            (window, _) =>
            {
                if (OverBudget())
                    return false;
                var eligible = Filter(window);
                if (eligible is null)
                    return false;
                if (eligible == true && Identity(window) is { } identity)
                {
                    var target = WasPresented(window) ? windows : hidden;
                    target.Add(identity);
                }
                return windows.Count + hidden.Count < 1024;
            },
            0
        );
        return complete && GetForegroundWindow() == foreground
            ? new(foreground, windows) { Hidden = hidden }
            : null;
    }

    private static bool WasPresented(nint window)
    {
        if (IsIconic(window))
            return true;
        // A desktop switch may remove a shell cloak without opening an app window.
        const int appCloak = 1;
        if (
            DwmGetWindowAttribute(window, DWMWA_CLOAKED, out int cloak, sizeof(int)) == 0
            && cloak != 0
        )
            return cloak != appCloak;
        return IsWindowVisible(window);
    }

    internal static TaskbarWindow? Identity(nint window)
    {
        uint thread = GetWindowThreadProcessId(window, out uint pid);
        return thread == 0 || pid == 0 ? null : new(window, pid, thread);
    }
}
