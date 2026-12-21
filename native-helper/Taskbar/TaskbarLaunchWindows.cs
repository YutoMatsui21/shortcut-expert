using static NativeMethods;

namespace ShortcutExpert.Detection;

internal static class TaskbarLaunchWindows
{
    private const int ShellBaselineBudgetMs = 100;

    internal static TaskbarWindowBaseline? Capture() => CaptureCore(null);

    private static TaskbarWindowBaseline? CaptureCore(long? deadline)
    {
        nint foreground = GetForegroundWindow();
        if (foreground == 0)
            return null;
        var windows = new HashSet<TaskbarWindow>();
        var hidden = new HashSet<TaskbarWindow>();
        bool complete = EnumWindows(
            (window, _) =>
            {
                if (Environment.TickCount64 > deadline)
                    return false;
                if (Identity(window) is { } identity)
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

    internal static TaskbarWindowBaseline? Capture(Func<nint, bool, bool?> match)
    {
        long deadline = Environment.TickCount64 + ShellBaselineBudgetMs;
        if (
            CaptureCore(deadline) is not { } raw
            || Filter(raw.Windows, match, deadline, allowPossibleHiddenMember: false)
                is not { } visible
        )
            return null;
        if (visible.Count > 1)
            return null;
        var hidden = Filter(
            raw.Hidden,
            match,
            deadline,
            allowPossibleHiddenMember: visible.Count == 1
        );
        if (
            hidden is null
            || Environment.TickCount64 > deadline
            || GetForegroundWindow() != raw.Foreground
        )
            return null;
        return new(raw.Foreground, visible) { Hidden = hidden };
    }

    private static HashSet<TaskbarWindow>? Filter(
        HashSet<TaskbarWindow> windows,
        Func<nint, bool, bool?> match,
        long deadline,
        bool allowPossibleHiddenMember
    )
    {
        var matches = new HashSet<TaskbarWindow>();
        foreach (var window in windows)
        {
            if (Environment.TickCount64 > deadline)
                return null;
            var eligible = match(window.Handle, allowPossibleHiddenMember);
            if (eligible is null || eligible == true && Identity(window.Handle) != window)
                return null;
            if (eligible == true)
                matches.Add(window);
        }
        return matches;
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
