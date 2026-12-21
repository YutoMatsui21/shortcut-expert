using static NativeMethods;

namespace ShortcutExpert.Detection;

// Collects the extra evidence needed when a Shell item has no dedicated shortcut.
internal sealed class ShellTaskbarLaunchObserver(
    Func<TaskbarLaunchLayout?> layout,
    Func<long> clock
)
{
    internal ShellTaskbarLaunch? Begin(ShellLaunchItem item, uint time, string date)
    {
        if (item.Identity is not { } identity || layout() is not { } before)
            return null;
        if (ShellTaskbarSlot.Bind(before, identity.AppId, clock()) is not { } slot)
            return null;
        var baseline = TaskbarLaunchWindows.Capture(window =>
            LaunchIdentityWindow.Matches(window, identity, requireVisible: false)
        );
        if (baseline is null)
            return null;
        var route =
            item.Route == StandardAppLaunchRoute.StartClick
                ? IndependentTaskbarRoute.StartClick
                : IndependentTaskbarRoute.SearchClick;
        return new(identity, slot, baseline, time, date, route);
    }

    internal void Release(ShellTaskbarLaunch launch, uint time) => launch.Release(time, clock());

    internal static void WindowEvent(ShellTaskbarLaunch launch, Observer.WindowEvent notification)
    {
        if (!notification.IsWindow)
            return;
        var (kind, window, _, source) = notification;
        if (kind == EVENT_OBJECT_DESTROY)
        {
            launch.Destroyed(window, notification.Time);
            return;
        }
        if (kind is not (EVENT_OBJECT_CREATE or EVENT_SYSTEM_FOREGROUND))
            return;
        if (
            TaskbarLaunchWindows.Identity(window) is not { } target
            || target.Thread != source.Thread
        )
            return;
        if (kind == EVENT_SYSTEM_FOREGROUND)
            launch.Foreground(target, notification.Time);
        else if (GetAncestor(window, GA_ROOT) == window)
            launch.Created(target, notification.Time);
    }

    internal IndependentTaskbarProof? Confirm(ShellTaskbarLaunch launch, uint time)
    {
        if (layout() is not { } after)
            return null;
        nint target = GetForegroundWindow();
        if (TaskbarLaunchWindows.Identity(target) is not { } window)
            return null;
        var matches =
            LaunchIdentityWindow.Matches(target, launch.Identity)
            && StandardAppWindow.Identify(target) is null;
        if (GetForegroundWindow() != target || TaskbarLaunchWindows.Identity(target) != window)
            return null;
        launch.Visibility(window, matches, time);
        return launch.Confirm(window, after, clock());
    }
}
