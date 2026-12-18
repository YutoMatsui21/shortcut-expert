namespace ShortcutExpert.Detection;

internal sealed record ShellLaunchItem(
    long Root,
    uint Process,
    int Left,
    int Top,
    int Right,
    int Bottom,
    StandardApp App,
    StandardAppLaunchRoute Route,
    bool DoubleClick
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
        NativeMethods.Point Point = default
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
        if (released is not { } pending)
            return null;
        uint deadline = (uint)(
            StartResultPending || SearchResultPending ? MenuResultDeadlineMs : ResultDeadlineMs
        );
        if (!Within(at, pending.At, deadline))
        {
            if (StartResultPending)
                diagnostic?.Invoke(WindowDiagnosticReason.StartMenuResultExpired);
            if (SearchResultPending)
                diagnostic?.Invoke(WindowDiagnosticReason.SearchResultExpired);
            Reset();
            return null;
        }
        if (pending.Item.App != app || target == 0 || target == pending.Before)
            return null;
        Reset();
        return new(
            new(
                pending.Item.App,
                pending.Item.Route,
                StandardAppLaunchResult.ForegroundConfirmed,
                unchecked((int)(at - pending.At))
            ),
            pending.Date
        );
    }

    private static bool Within(uint time, uint start, uint limit) =>
        unchecked(time - start) <= limit;
}
