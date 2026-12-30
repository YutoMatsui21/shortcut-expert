using static NativeMethods;
using Point = NativeMethods.Point;

namespace ShortcutExpert.Detection;

// Collects the extra evidence needed when a Shell item has no dedicated shortcut.
internal sealed class ShellTaskbarLaunchObserver(
    Func<TaskbarLaunchLayout?> layout,
    Func<long> clock,
    Func<Task<TaskbarPinInventory?>>? readPins = null,
    Func<TaskbarLaunchLayout?>? readAtPress = null
) : IDisposable
{
    private UiaWorker? pinWorker;
    private Task<TaskbarPinInventory?>? readingPins;
    private (long At, TaskbarPinInventory Inventory)? pins;
    private long readAt;
    private long nextRead;
    private long priorReleaseUntil;
    private readonly Dictionary<nint, long> invalidatedGroups = new();
    private long groupsInvalidatedAt = -1;

    internal string[]? StartCandidateIds()
    {
        var current = (readAtPress ?? layout)();
        if (current?.Fresh(clock()) != true || current.Snapshot is not { Error: null, Root: not 0 })
            return null;
        return current
            .Snapshot.Items.Take(10)
            .Select(item => ShellTaskbarSlot.AppId(item.Id))
            .OfType<string>()
            .ToArray();
    }

    internal bool OverButton(nint root, Point point) =>
        layout() is { } current
        && current.Snapshot.Root == (long)root
        && current.Snapshot.Hit(point) > 0;

    internal ShellLaunchItem? ShiftItem(nint root, Point point)
    {
        var before = (readAtPress ?? layout)();
        if (before is null || !ValidTray(before, root))
            return null;
        int slot = before.Snapshot.Hit(point);
        if (slot == 0)
            return null;
        var item = before.Snapshot.Items[slot - 1];
        return ShiftTarget(before, item);
    }

    private bool ValidTray(TaskbarLaunchLayout before, nint root) =>
        before.Snapshot.Root == (long)root && before.Fresh(clock());

    private ShellLaunchItem? ShiftTarget(TaskbarLaunchLayout before, TaskbarItem item)
    {
        var pins = CurrentRegistration();
        if (pins?.Resolve(item) is not { } identity)
            return null;
        return new(
            before.Snapshot.Root,
            before.Process,
            (int)item.X,
            (int)item.Y,
            (int)(item.X + item.W),
            (int)(item.Y + item.H),
            null,
            StandardAppLaunchRoute.TaskbarClick,
            false
        )
        {
            Identity = identity,
        };
    }

    internal ShellTaskbarLaunch? Begin(ShellLaunchItem item, uint time, string date)
    {
        if (clock() < priorReleaseUntil)
            return null;
        if (item.Identity is not { } identity || (readAtPress ?? layout)() is not { } before)
            return null;
        if (ShellTaskbarSlot.Bind(before, identity.AppId, clock()) is not { } slot)
            return null;
        var (baseline, usedShellGroup) = CaptureBaseline(identity);
        if (baseline is null)
            return null;
        var route = LaunchRoute(item.Route);
        var launch = new ShellTaskbarLaunch(identity, slot, baseline, time, date, route)
        {
            BaselineUsedShellGroup = usedShellGroup,
            VerifiedAtPress = VerifiedPin(identity),
        };
        return launch.NeedsPin && !launch.VerifiedAtPress ? null : launch;
    }

    private bool VerifiedPin(LaunchIdentity identity) =>
        CurrentRegistration()?.Verifies(identity) == true;

    private static IndependentTaskbarRoute LaunchRoute(StandardAppLaunchRoute route) =>
        route switch
        {
            StandardAppLaunchRoute.StartClick => IndependentTaskbarRoute.StartClick,
            StandardAppLaunchRoute.TaskbarClick => IndependentTaskbarRoute.TaskbarShiftClick,
            _ => IndependentTaskbarRoute.SearchClick,
        };

    private (TaskbarWindowBaseline? Baseline, bool UsedShellGroup) CaptureBaseline(
        LaunchIdentity identity
    )
    {
        bool usedShellGroup = false;
        var baseline = TaskbarLaunchWindows.Capture(
            (window, allowPossibleHiddenMember) =>
                LaunchIdentityWindow.BaselineMember(
                    window,
                    identity,
                    allowPossibleHiddenMember,
                    handle => Group(handle),
                    () => usedShellGroup = true
                )
        );
        return (baseline, usedShellGroup);
    }

    internal void Release(ShellTaskbarLaunch launch, uint time)
    {
        long at = clock();
        launch.Release(time, at);
        CompetingShellClick();
        nextRead = 0;
    }

    internal void CompetingShellClick() =>
        priorReleaseUntil = clock() + LaunchWindowResult.ResultDeadlineMs;

    internal void PollPins(bool active)
    {
        TakeRegistration();
        long at = clock();
        if (!active || readingPins is not null)
            return;
        if (at < nextRead)
            return;
        readAt = at;
        nextRead = at + 350;
        readingPins = readPins?.Invoke() ?? ReadPins();
    }

    private void TakeRegistration()
    {
        if (readingPins is not { IsCompleted: true } completed)
            return;
        pins =
            completed.IsCompletedSuccessfully && completed.Result is { } result
                ? (readAt, result)
                : null;
        if (pins is null)
            nextRead = clock() + 1000;
        readingPins = null;
    }

    private Task<TaskbarPinInventory?> ReadPins()
    {
        var worker = pinWorker ??= new("--taskbar-worker", 262144);
        return Task.Run(() => worker.Read<TaskbarPinInventory>("shell-launch-pins"));
    }

    private TaskbarPinInventory? CurrentRegistration(long after = -1) =>
        pins is { } sample && sample.At > after && clock() - sample.At is >= 0 and <= 750
            ? sample.Inventory
            : null;

    internal string? Group(nint window, long after = -1) =>
        pins is { } sample
        && sample.At
            > Math.Max(groupsInvalidatedAt, invalidatedGroups.GetValueOrDefault(window, -1))
        && CurrentRegistration(after) is { PresentedGroupsComplete: true } registration
        && TaskbarLaunchWindows.Identity(window) is { } identity
            ? registration.Group(identity)
            : null;

    internal void WindowChanged(Observer.WindowEvent notification)
    {
        if (
            !notification.IsWindow
            || notification.Kind is not (EVENT_OBJECT_CREATE or EVENT_OBJECT_DESTROY)
        )
            return;
        long at = clock();
        if (invalidatedGroups.Count >= 1024)
        {
            invalidatedGroups.Clear();
            groupsInvalidatedAt = at;
        }
        invalidatedGroups[notification.Window] = at;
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
        var registration = CurrentRegistration(launch.ReleasedAt);
        if (!GroupAllowsResult(registration, launch, window))
            return null;
        bool matches = ActiveTargetMatches(launch, target);
        if (GetForegroundWindow() != target || TaskbarLaunchWindows.Identity(target) != window)
            return null;
        launch.Visibility(window, matches, time);
        bool currentPin = registration?.Verifies(launch.Identity) == true;
        var proof = launch.Confirm(window, after, clock(), currentPin);
        if (proof is not null)
            priorReleaseUntil = 0;
        return proof;
    }

    private static bool GroupAllowsResult(
        TaskbarPinInventory? registration,
        ShellTaskbarLaunch launch,
        TaskbarWindow window
    ) =>
        (!launch.BaselineUsedShellGroup || registration?.PresentedGroupsComplete == true)
        && registration?.HasPresentedCompetitor(window, launch.Identity.AppId, launch.Known)
            != true;

    private bool ActiveTargetMatches(ShellTaskbarLaunch launch, nint window) =>
        LaunchIdentityWindow.Matches(
            window,
            launch.Identity,
            shellGroup: hwnd => Group(hwnd, launch.ReleasedAt)
        ) == true
        && StandardAppWindow.Identify(window) is null;

    public void Dispose()
    {
        pinWorker?.Dispose();
        pinWorker = null;
        readingPins = null;
        pins = null;
        nextRead = 0;
        priorReleaseUntil = 0;
        invalidatedGroups.Clear();
        groupsInvalidatedAt = -1;
    }
}
