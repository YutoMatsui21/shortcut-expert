using System.Runtime.InteropServices;
using System.Text;
using static NativeMethods;

namespace ShortcutExpert.Detection;

internal static class LaunchIdentityWindow
{
    // Unknown desktop grouping for the same executable invalidates a cold-start baseline.
    internal static bool? Matches(
        nint window,
        LaunchIdentity identity,
        bool requireVisible = true,
        Func<nint, string?>? shellGroup = null
    )
    {
        if (requireVisible && !StandardAppWindow.IsVisibleRoot(window))
            return false;
        if (StandardAppWindow.ShellLaunchSurface(window))
            return false;
        string? image = StandardAppWindow.Image(window);
        if (!identity.Packaged)
            return MatchesDesktop(window, identity, image, shellGroup);
        if (!StandardAppWindow.Matches(image, @"System32\ApplicationFrameHost.exe"))
            return ProcessRegistration(window, identity.Value) == Registration.Match;
        return MatchesFrame(window, identity.Value, requireVisible);
    }

    internal static bool? BaselineMember(
        nint window,
        LaunchIdentity identity,
        bool allowPossibleHiddenMember,
        Func<nint, string?>? shellGroup = null,
        Action? usedShellGroup = null
    )
    {
        if (identity.Packaged && Matches(window, identity, requireVisible: false) == true)
            return true;
        string? image = StandardAppWindow.Image(window);
        if (!identity.Packaged && LaunchShellLink.Same(image, identity.Value))
            // In a switch baseline a possible hidden member cannot establish a new launch.
            return MatchesDesktop(window, identity, image, shellGroup, usedShellGroup)
                ?? (allowPossibleHiddenMember ? true : null);
        // An explicitly shared group can contain windows from a different executable.
        return SharesGroup(window, identity.AppId, shellGroup) ? null : false;
    }

    private static bool SharesGroup(nint window, string appId, Func<nint, string?>? shellGroup) =>
        (
            WindowLaunchRegistration.TryRead(window, out var group)
            && LaunchShellLink.Same(group, appId)
        ) || LaunchShellLink.Same(shellGroup?.Invoke(window), appId);

    private static bool? MatchesDesktop(
        nint window,
        LaunchIdentity identity,
        string? image,
        Func<nint, string?>? shellGroup,
        Action? usedShellGroup = null
    )
    {
        if (!LaunchShellLink.Same(image, identity.Value))
            return false;
        if (!WindowLaunchRegistration.TryRead(window, out var registered))
            return null;
        if (registered is not null)
            return LaunchShellLink.Same(registered, identity.AppId);
        return ProcessRegistration(window, identity.AppId) switch
        {
            Registration.Match => true,
            Registration.Different => false,
            Registration.Absent => MatchShellGroup(
                window,
                identity.AppId,
                shellGroup,
                usedShellGroup
            ),
            _ => null,
        };
    }

    private static bool? MatchShellGroup(
        nint window,
        string appId,
        Func<nint, string?>? shellGroup,
        Action? used
    )
    {
        if (shellGroup?.Invoke(window) is not { } group)
            return null;
        used?.Invoke();
        return LaunchShellLink.Same(group, appId);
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
                matched =
                    (!requireVisible || IsWindowVisible(child))
                    && ProcessRegistration(child, id) == Registration.Match;
                return !matched;
            },
            0
        );
        return matched;
    }

    private enum Registration
    {
        Unavailable,
        Absent,
        Match,
        Different,
    }

    private static Registration ProcessRegistration(nint window, string expected)
    {
        if (GetWindowThreadProcessId(window, out uint pid) == 0)
            return Registration.Unavailable;
        nint process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process == 0)
            return Registration.Unavailable;
        try
        {
            var id = new StringBuilder(256);
            uint length = (uint)id.Capacity;
            return GetApplicationUserModelId(process, ref length, id) switch
            {
                0 when id.ToString().Equals(expected, StringComparison.OrdinalIgnoreCase) =>
                    Registration.Match,
                0 => Registration.Different,
                15703 => Registration.Absent, // APPMODEL_ERROR_NO_APPLICATION
                _ => Registration.Unavailable,
            };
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
