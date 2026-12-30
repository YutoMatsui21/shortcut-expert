namespace ShortcutExpert.Detection;

internal readonly record struct LaunchIdentity(string Value, bool Packaged, string AppId);

internal sealed record ShellLaunchItem(
    long Root,
    uint Process,
    int Left,
    int Top,
    int Right,
    int Bottom,
    StandardApp? App,
    StandardAppLaunchRoute Route,
    bool DoubleClick
)
{
    public LaunchIdentity? Identity { get; init; }

    internal bool Contains(NativeMethods.Point point) =>
        point.X >= Left && point.X < Right && point.Y >= Top && point.Y < Bottom;
}

// Explicit shell entries have their own input proof. A matching activation of an
// existing window is sufficient after the physical click has been released.
internal sealed class ShellLaunchClick
{
    internal const int ResultDeadlineMs = 2500;
    private const int MenuResultDeadlineMs = 5000;

    internal sealed record Press(
        ShellLaunchItem Item,
        nint Before,
        uint At,
        string Date,
        NativeMethods.Point Point = default,
        ShellTaskbarLaunch? Taskbar = null
    );

    internal sealed record Match(StandardAppLaunchProof Proof, string Date);

    private Press? press;
    private Press? firstClick;
    private Press? released;

    internal bool Waiting => released is not null;
    internal bool StartResultPending => released?.Item.Route == StandardAppLaunchRoute.StartClick;
    internal bool SearchResultPending => released?.Item.Route == StandardAppLaunchRoute.SearchClick;
    internal bool Pressed => press is not null;
    internal ShellLaunchItem? PressedItem => press?.Item;
    internal ShellTaskbarLaunch? Taskbar => (released ?? press)?.Taskbar;

    internal void Reset()
    {
        press = released = null;
        firstClick = null;
    }

    internal void Down(Press? value)
    {
        released = null;
        if (value?.Item != firstClick?.Item)
            firstClick = null;
        press = value;
    }

    internal void Up(
        ShellLaunchItem? item,
        uint at,
        uint doubleClickTime,
        int doubleClickWidth = 4,
        int doubleClickHeight = 4
    )
    {
        var pending = press;
        press = null;
        if (
            pending is null
            || item is null
            || item != pending.Item
            || !Within(at, pending.At, 1000)
        )
        {
            Reset();
            return;
        }
        if (
            item.DoubleClick
            && !SecondClick(pending, doubleClickTime, doubleClickWidth, doubleClickHeight)
        )
        {
            firstClick = pending;
            return;
        }
        firstClick = null;
        released = pending;
    }

    private bool SecondClick(Press next, uint limit, int width, int height) =>
        firstClick is { } previous
        && previous.Item == next.Item
        && Within(next.At, previous.At, limit)
        && Math.Abs((long)next.Point.X - previous.Point.X) <= width / 2
        && Math.Abs((long)next.Point.Y - previous.Point.Y) <= height / 2;

    internal Match? Foreground(
        nint target,
        StandardApp? app,
        uint at,
        Action<WindowDiagnosticReason>? diagnostic = null
    )
    {
        if (Expire(at, diagnostic) || released is not { Item.App: { } expected } pending)
            return null;
        if (expected != app || !ChangedForeground(pending, target))
            return null;
        Reset();
        return new(
            new(
                expected,
                pending.Item.Route,
                StandardAppLaunchResult.ForegroundConfirmed,
                unchecked((int)(at - pending.At))
            ),
            pending.Date
        );
    }

    private static bool ChangedForeground(Press pending, nint target) =>
        target != 0 && target != pending.Before;

    internal bool Expire(uint at, Action<WindowDiagnosticReason>? diagnostic)
    {
        if (released is not { } pending)
            return false;
        uint deadline = (uint)(
            StartResultPending || SearchResultPending ? MenuResultDeadlineMs : ResultDeadlineMs
        );
        if (Within(at, pending.At, deadline))
            return false;
        if (StartResultPending)
            diagnostic?.Invoke(WindowDiagnosticReason.StartMenuResultExpired);
        if (SearchResultPending)
            diagnostic?.Invoke(WindowDiagnosticReason.SearchResultExpired);
        Reset();
        return true;
    }

    private static bool Within(uint time, uint start, uint limit) =>
        unchecked(time - start) <= limit;
}

internal sealed class ShellTaskbarLaunch(
    LaunchIdentity identity,
    ShellTaskbarSlot slot,
    TaskbarWindowBaseline baseline,
    uint pressed,
    string date,
    IndependentTaskbarRoute route
)
{
    private readonly LaunchWindowResult outcome = new(baseline, pressed);
    private long releasedAt;
    internal LaunchIdentity Identity => identity;
    internal string Date => date;
    internal bool BaselineUsedShellGroup { get; init; }
    internal bool NeedsPin => baseline.Windows.Count == 0;
    internal bool VerifiedAtPress { get; init; }
    internal IReadOnlySet<TaskbarWindow> Known => baseline.Windows;
    internal long ReleasedAt => releasedAt;

    internal void Release(uint time, long at)
    {
        if (outcome.Release(time))
            releasedAt = at;
    }

    internal void Created(TaskbarWindow window, uint time) => outcome.Created(window, time);

    internal void Destroyed(nint window, uint time) => outcome.Destroyed(window, time);

    internal void Foreground(TaskbarWindow window, uint time) =>
        outcome.Foreground(window, false, time);

    internal void Visibility(TaskbarWindow window, bool matches, uint time) =>
        outcome.Visibility(window, matches, time);

    internal IndependentTaskbarProof? Confirm(
        TaskbarWindow active,
        TaskbarLaunchLayout layout,
        long now,
        bool pinConfirmed
    )
    {
        if (outcome.Result() is not { } result || result.Window != active)
            return null;
        if (!result.New)
            return baseline.Windows.Count == 1
                ? slot.Confirm(layout, (releasedAt, now), route, ShellTaskbarResult.ExistingWindow)
                : null;
        if (!NeedsPin)
            return
                VerifiedAtPress
                && pinConfirmed
                && !baseline.Hidden.Contains(active)
                && outcome.CreatedAfterRelease(active)
                ? slot.Confirm(
                    layout,
                    (releasedAt, now),
                    route,
                    ShellTaskbarResult.AdditionalWindow
                )
                : null;
        if (!pinConfirmed)
            return null;
        if (baseline.Hidden.Count == 1 && baseline.Hidden.Contains(active))
            return slot.Confirm(
                layout,
                (releasedAt, now),
                route,
                ShellTaskbarResult.ExistingWindow
            );
        return baseline.Hidden.Count == 0
            ? slot.Confirm(layout, (releasedAt, now), route, ShellTaskbarResult.NewWindow)
            : null;
    }
}
