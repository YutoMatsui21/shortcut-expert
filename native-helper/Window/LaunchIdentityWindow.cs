using System.Runtime.InteropServices;
using System.Text;
using static NativeMethods;

namespace ShortcutExpert.Detection;

internal static class LaunchIdentityWindow
{
    // Unknown desktop grouping for the same executable invalidates a cold-start baseline.
    internal static bool? Matches(nint window, LaunchIdentity identity, bool requireVisible = true)
    {
        if (
            (requireVisible && !StandardAppWindow.IsVisibleRoot(window))
            || StandardAppWindow.ShellLaunchSurface(window)
        )
            return false;
        string? image = StandardAppWindow.Image(window);
        if (!identity.Packaged)
            return MatchesDesktop(window, identity, image);
        if (!StandardAppWindow.Matches(image, @"System32\ApplicationFrameHost.exe"))
            return MatchesProcess(window, identity.Value);
        return MatchesFrame(window, identity.Value, requireVisible);
    }

    internal static bool? BaselineMember(
        nint window,
        LaunchIdentity identity,
        bool allowPossibleHiddenMember
    )
    {
        if (identity.Packaged && Matches(window, identity, requireVisible: false) == true)
            return true;
        string? image = StandardAppWindow.Image(window);
        if (!identity.Packaged && LaunchShellLink.Same(image, identity.Value))
            // In a switch baseline a possible hidden member cannot establish a new launch.
            return MatchesDesktop(window, identity, image)
                ?? (allowPossibleHiddenMember ? true : null);
        // An explicitly shared group can contain windows from a different executable.
        if (
            WindowLaunchRegistration.TryRead(window, out var group)
            && LaunchShellLink.Same(group, identity.AppId)
        )
            return null;
        return false;
    }

    private static bool? MatchesDesktop(nint window, LaunchIdentity identity, string? image)
    {
        if (!LaunchShellLink.Same(image, identity.Value))
            return false;
        if (!WindowLaunchRegistration.TryRead(window, out var registered))
            return null;
        if (registered is not null)
            return LaunchShellLink.Same(registered, identity.AppId);
        return MatchesProcess(window, identity.AppId) ? true : null;
    }

    private static bool MatchesFrame(nint window, string id, bool requireVisible)
    {
        bool matched = false;
        int budget = 32;
        EnumChildWindows(
            window,
            (child, _) =>
            {
                if (--budget < 0)
                    return false;
                matched = (!requireVisible || IsWindowVisible(child)) && MatchesProcess(child, id);
                return !matched;
            },
            0
        );
        return matched;
    }

    private static bool MatchesProcess(nint window, string expected)
    {
        if (GetWindowThreadProcessId(window, out uint pid) == 0)
            return false;
        nint process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process == 0)
            return false;
        try
        {
            var id = new StringBuilder(256);
            uint length = (uint)id.Capacity;
            return GetApplicationUserModelId(process, ref length, id) == 0
                && id.ToString().Equals(expected, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            CloseHandle(process);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetApplicationUserModelId(
        nint process,
        ref uint length,
        StringBuilder id
    );

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(nint window, Enumerate callback, nint context);
}
