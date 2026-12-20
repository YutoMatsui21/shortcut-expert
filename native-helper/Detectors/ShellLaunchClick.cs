namespace ShortcutExpert.Detection;

internal sealed record LaunchIdentity(string Value, bool Packaged);

internal readonly record struct LaunchForeground(
    nint Window,
    StandardApp? App,
    uint At,
    uint MatchedProcess = 0
);

internal sealed record ShellLaunchItem(
    long Root,
    uint Process,
    int Left,
    int Top,
    int Right,
    int Bottom,
    StandardApp? App,
    StandardAppLaunchRoute Route,
    bool DoubleClick,
    LaunchIdentity? Identity = null
)
{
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
        TaskbarWindowBaseline? Baseline = null
    );

    internal sealed record Match(IndependentProof Proof, string Date);

    private Press? press;
    private Press? firstClick;
    private Press? released;
    private uint releasedAt;
    private nint foregroundEvent;
    private readonly Dictionary<nint, uint> created = new();

    internal bool Waiting => released is not null;
    internal bool StartResultPending => released?.Item.Route == StandardAppLaunchRoute.StartClick;
    internal bool SearchResultPending => released?.Item.Route == StandardAppLaunchRoute.SearchClick;
    internal bool Pressed => press is not null;
    internal ShellLaunchItem? PressedItem => press?.Item;
    internal LaunchIdentity? PendingIdentity => released?.Item.Identity;

    internal void Reset()
    {
        press = released = null;
        firstClick = null;
        created.Clear();
        foregroundEvent = 0;
    }

    internal void Down(Press? value)
    {
        released = null;
        created.Clear();
        foregroundEvent = 0;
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
        releasedAt = at;
    }

    internal void Created(nint window, uint process, uint at)
    {
        if (
            PendingIdentity is null
            || process == 0
            || !Within(at, releasedAt, MenuResultDeadlineMs)
        )
            return;
        if (created.Count >= 32)
            Reset();
        else
            created.TryAdd(window, process);
    }

    internal void Destroyed(nint window) => created.Remove(window);

    internal void ObserveForeground(nint window, uint at)
    {
        if (PendingIdentity is not null && Within(at, releasedAt, MenuResultDeadlineMs))
            foregroundEvent = window;
    }

    internal bool ExistingActivation(LaunchForeground target) =>
        released is { } pending
        && Within(target.At, releasedAt, MenuResultDeadlineMs)
        && WasPresent(pending.Baseline, target);

    private bool IsNewWindow(nint window, uint process) =>
        created.TryGetValue(window, out uint owner) && owner == process;

    private bool SecondClick(Press next, uint limit, int width, int height) =>
        firstClick is { } previous
        && previous.Item == next.Item
        && Within(next.At, previous.At, limit)
        && Math.Abs((long)next.Point.X - previous.Point.X) <= width / 2
        && Math.Abs((long)next.Point.Y - previous.Point.Y) <= height / 2;

    internal Match? Foreground(
        LaunchForeground target,
        Action<WindowDiagnosticReason>? diagnostic = null
    )
    {
        if (released is not { } pending)
            return null;
        if (Expired(pending, target.At, diagnostic))
            return null;
        if (!NewForeground(pending, target) || Proof(pending, target) is not { } proof)
            return null;
        Reset();
        return new(proof, pending.Date);
    }

    private bool Expired(Press pending, uint at, Action<WindowDiagnosticReason>? diagnostic)
    {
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

    private static bool NewForeground(Press pending, LaunchForeground target) =>
        target.Window != 0 && target.Window != pending.Before;

    private IndependentProof? Proof(Press pending, LaunchForeground target)
    {
        var route = pending.Item.Route;
        long age = unchecked(target.At - pending.At);
        if (pending.Item.App is { } standard)
            return standard == target.App
                ? new StandardAppLaunchProof(
                    standard,
                    route,
                    StandardAppLaunchResult.ForegroundConfirmed,
                    age
                )
                : null;
        if (!GenericMatch(pending, target) || target.Window != foregroundEvent)
            return null;
        if (IsNewWindow(target.Window, target.MatchedProcess))
            return new AppLaunchProof(route, StandardAppLaunchResult.NewWindow, age);
        // A delayed CREATE is unknown, not evidence that the window already existed.
        if (WasPresent(pending.Baseline, target))
            Reset();
        return null;
    }

    private static bool WasPresent(TaskbarWindowBaseline? baseline, LaunchForeground target)
    {
        bool SameWindow(TaskbarWindow window) =>
            window.Handle == target.Window
            && (target.MatchedProcess == 0 || window.Process == target.MatchedProcess);
        return baseline is not null
            && (baseline.Windows.Any(SameWindow) || baseline.Hidden.Any(SameWindow));
    }

    private static bool GenericMatch(Press pending, LaunchForeground target) =>
        pending.Item.Route
            is StandardAppLaunchRoute.StartClick
                or StandardAppLaunchRoute.SearchClick
        && pending.Item.Identity is not null
        && target.App is null
        && target.MatchedProcess != 0;

    private static bool Within(uint time, uint start, uint limit) =>
        unchecked(time - start) <= limit;
}
