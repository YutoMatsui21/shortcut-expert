using System.Text.Json;
using static NativeMethods;

namespace ShortcutExpert.Detection;

// Collects the extra evidence needed when a Shell item has no dedicated shortcut.
internal sealed class ShellTaskbarLaunchObserver(
    Func<TaskbarLaunchLayout?> layout,
    Func<long> clock
) : IDisposable
{
    private UiaWorker? pinWorker;
    private Task<bool>? readingPin;
    private long priorReleaseUntil;

    internal ShellTaskbarLaunch? Begin(ShellLaunchItem item, uint time, string date)
    {
        if (clock() < priorReleaseUntil || readingPin is { IsCompleted: false })
            return null;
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
        var launch = new ShellTaskbarLaunch(identity, slot, baseline, time, date, route);
        if (launch.NeedsPin)
            launch.PinAtPress = VerifyPin(identity);
        return launch;
    }

    internal void Release(ShellTaskbarLaunch launch, uint time)
    {
        long at = clock();
        launch.Release(time, at);
        priorReleaseUntil = at + LaunchWindowResult.ResultDeadlineMs;
        if (launch.PinAtPress is { } before && launch.PinCheck is null)
            launch.PinCheck = VerifyPin(launch.Identity, before);
    }

    private Task<bool> VerifyPin(LaunchIdentity identity, Task<bool>? before = null)
    {
        var worker = pinWorker ??= new("--taskbar-worker", 32);
        return readingPin = Task.Run(async () =>
        {
            if (before is not null && !await before.ConfigureAwait(false))
                return false;
            return await worker
                .Read<bool>("verify-pin " + JsonSerializer.Serialize(identity))
                .ConfigureAwait(false);
        });
    }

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
            LaunchIdentityWindow.Matches(target, launch.Identity) == true
            && StandardAppWindow.Identify(target) is null;
        if (GetForegroundWindow() != target || TaskbarLaunchWindows.Identity(target) != window)
            return null;
        launch.Visibility(window, matches, time);
        var proof = launch.Confirm(window, after, clock());
        if (proof is not null)
            priorReleaseUntil = 0;
        return proof;
    }

    public void Dispose()
    {
        pinWorker?.Dispose();
        pinWorker = null;
        readingPin = null;
        priorReleaseUntil = 0;
    }
}
